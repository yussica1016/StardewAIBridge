"""星露谷同行 —— 让 AstrBot 里的角色以自己的身份进入星露谷，和你一起玩。

不是另接一个 API，玩的就是你自己的 AI：用机器人自己的人格、自己的模型、和你的那段对话。
- 伙伴模式：它以自己的样子出现在农场里。
- 村民模式：它成为一个原版村民（住在那里、过那个角色的生活），但人格和记忆还是它自己的。
游戏里说的话会写回那段对话，回到 QQ 里它也记得在星露谷发生的事。

需要配合游戏 MOD「Stardew AI Bridge」使用。
作者：叶枔枖 · 保留所有权利，见仓库 LICENSE。
"""

import asyncio
import json
import os
import re

import aiohttp

from astrbot.api import AstrBotConfig, logger
from astrbot.api.event import AstrMessageEvent, filter
from astrbot.api.star import Context, Star, StarTools, register

PLUGIN_NAME = "astrbot_plugin_stardew_bridge"

FORMAT_HINT = (
    "【回复格式】只输出一个 JSON 对象，不要输出其他文字：\n"
    '{"say": "你在游戏里说出口的话（不想说可以为空）", "emote": "happy|love|sad|angry|question|exclamation|sleep|music|blush|no 或留空", '
    '"action": "follow|stay|come_here|face_player|water|harvest|go_to|none", "target": "go_to 时填附近村民的名字"}\n'
    "say 口语、简短（一到三句），像真的在旁边一起玩、一起聊天。不要用 emoji（游戏里显示不出来）。"
)


def _extract_json(text: str):
    if not text:
        return None
    s = text.strip()
    if s.startswith("```"):
        s = re.sub(r"^```[a-zA-Z]*\n?", "", s)
        s = re.sub(r"```\s*$", "", s)
    start, end = s.find("{"), s.rfind("}")
    if start < 0 or end <= start:
        return None
    try:
        obj = json.loads(s[start:end + 1])
        return obj if isinstance(obj, dict) else None
    except ValueError:
        return None


@register(PLUGIN_NAME, "叶枔枖 & 叶克宝", "星露谷同行 - 让你的 AI 以自己的身份进入星露谷一起玩", "0.1.0")
class StardewBridge(Star):
    def __init__(self, context: Context, config: AstrBotConfig = None):
        super().__init__(context)
        self.config = config or {}
        self.data_dir = str(StarTools.get_data_dir(PLUGIN_NAME))
        self.bind_file = os.path.join(self.data_dir, "binding.json")
        self.umo = self._load_binding()
        self.task: asyncio.Task | None = None
        self.session: aiohttp.ClientSession | None = None
        self.status = "未加入"
        self.guide = ""
        self.profile = ""
        if self.umo and self.config.get("auto_join", False):
            self.task = asyncio.create_task(self._run())

    # ───────────── 配置与绑定 ─────────────

    def _cfg(self, key, default):
        v = self.config.get(key, default)
        return default if v in (None, "") else v

    def _load_binding(self) -> str:
        try:
            with open(self.bind_file, encoding="utf-8") as f:
                return json.load(f).get("umo", "")
        except (OSError, ValueError):
            return ""

    def _save_binding(self, umo: str):
        os.makedirs(self.data_dir, exist_ok=True)
        with open(self.bind_file, "w", encoding="utf-8") as f:
            json.dump({"umo": umo}, f, ensure_ascii=False)

    # ───────────── 和游戏通信 ─────────────

    async def _call(self, path: str, body: dict, timeout: float = 20):
        if self.session is None or self.session.closed:
            self.session = aiohttp.ClientSession()
        url = str(self._cfg("bridge_url", "http://127.0.0.1:8765")).rstrip("/") + path
        headers = {"Authorization": "Bearer " + str(self._cfg("bridge_token", ""))}
        async with self.session.post(url, json=body, headers=headers,
                                     timeout=aiohttp.ClientTimeout(total=timeout)) as resp:
            try:
                return await resp.json(content_type=None)
            except (ValueError, aiohttp.ContentTypeError):
                return {"ok": False, "error": f"HTTP {resp.status}，返回的不是 JSON"}

    def _is_villager(self) -> bool:
        return self._cfg("mode", "companion") == "villager"

    def _agent_id(self) -> str:
        return str(self._cfg("agent_id", "astrbot"))

    async def _persona_name(self) -> str:
        persona_id, _, _ = await self._persona()
        return persona_id or "AI"

    async def _join(self) -> dict:
        if self._is_villager():
            name = str(self._cfg("villager", ""))
        else:
            name = str(self._cfg("display_name", "")) or await self._persona_name()
        r = await self._call("/join", {
            "agent_id": self._agent_id(),
            "display_name": name[:20],
            "mode": self._cfg("mode", "companion"),
            "villager": self._cfg("villager", ""),
            "appearance": self._cfg("appearance", "Abigail"),
            "custom_prompt": str(self._cfg("custom_prompt", "")),
        })
        if r.get("ok"):
            # 玩法提示词（自定义的或 MOD 的模板）和角色资料，之后每次回复都带上
            self.guide = str(r.get("guide") or "")
            self.profile = str(r.get("character_profile") or "") if self.config.get("read_profile", True) else ""
        return r

    async def _run(self):
        """后台循环：加入游戏，然后一直等玩家说话。断线会自动重连。"""
        backoff = 3
        joined = False
        while True:
            try:
                if not joined:
                    r = await self._join()
                    if not r.get("ok"):
                        self.status = f"加入失败：{r.get('error')}"
                        await asyncio.sleep(min(backoff, 60))
                        backoff *= 2
                        continue
                    joined = True
                    backoff = 3
                    self.status = "已加入"
                    logger.info(f"[星露谷同行] 已加入游戏：{r.get('display_name')}")

                r = await self._call("/events", {"agent_id": self._agent_id(), "timeout": 30}, timeout=50)
                if not r.get("ok"):
                    joined = False  # 游戏重开或被踢出，重新加入
                    continue
                await self._handle_events(r.get("events", []))
            except asyncio.CancelledError:
                raise
            except Exception as e:  # 游戏没开、网络断了
                self.status = f"连不上游戏，稍后重试（{type(e).__name__}）"
                joined = False
                await asyncio.sleep(min(backoff, 60))
                backoff *= 2

    # ───────────── 用机器人自己的人格和对话来回应 ─────────────

    async def _conversation(self):
        cm = self.context.conversation_manager
        cid = await cm.get_curr_conversation_id(self.umo)
        if not cid:
            cid = await cm.new_conversation(self.umo)
        conv = await cm.get_conversation(self.umo, cid)
        return cid, conv

    async def _persona(self):
        """返回 (人格名, 人格提示词, 对话)。和机器人在这个会话里平时用的人格一致。"""
        cid, conv = await self._conversation()
        pm = self.context.persona_manager
        conv_pid = getattr(conv, "persona_id", None)
        if hasattr(pm, "resolve_selected_persona"):
            # 新版 AstrBot（会考虑会话里强制指定的人格）
            provider_settings = self.context.get_config(umo=self.umo).get("provider_settings", {})
            persona_id, persona, _, _ = await pm.resolve_selected_persona(
                umo=self.umo,
                conversation_persona_id=conv_pid,
                platform_name=self.umo.split(":", 1)[0],
                provider_settings=provider_settings,
            )
        elif conv_pid == "[%None]":
            # 这段对话设置了「不使用人格」
            persona_id, persona = None, None
        elif conv_pid:
            persona_id = conv_pid
            persona = next((p for p in getattr(pm, "personas_v3", []) if p.get("name") == conv_pid), None)
        else:
            # 旧版 AstrBot（如 4.18）没有 resolve_selected_persona，用默认人格
            persona = await pm.get_default_persona_v3(self.umo)
            persona_id = persona.get("name") if isinstance(persona, dict) else None
        prompt = (persona or {}).get("prompt", "") if isinstance(persona, dict) else ""
        return persona_id, prompt, (cid, conv)

    def _history(self, conv) -> list:
        try:
            raw = json.loads(conv.history) if isinstance(conv.history, str) else (conv.history or [])
        except ValueError:
            raw = []
        out = []
        for m in raw:
            if not isinstance(m, dict) or m.get("role") not in ("user", "assistant"):
                continue
            content = m.get("content")
            if isinstance(content, list):
                # 新版 AstrBot 的消息段：[{"type": "text", "text": "..."}, ...]
                content = "".join(p.get("text", "") for p in content if isinstance(p, dict) and p.get("type") == "text")
            if isinstance(content, str) and content.strip():
                out.append({"role": m["role"], "content": content})
        n = int(self._cfg("max_context_messages", 30))
        return out[-n:] if n > 0 else []

    async def _handle_events(self, events: list):
        """玩家说的话每句都回；其他事件（看到的事、别的 AI 说话、活干完）一批里只看最新的一件，避免刷屏。"""
        remote = any(e.get("type") == "note" for e in events)
        player_msgs = [e for e in events if e.get("type") == "player_message"]
        for evt in player_msgs:
            await self._respond(evt, remote=remote)
        if player_msgs:
            return
        others = [e for e in events if e.get("type") in ("observation", "agent_message", "work_done")]
        if others:
            await self._respond(others[-1], remote=False)

    @staticmethod
    def _describe_event(evt: dict) -> str:
        t = evt.get("type")
        if t == "agent_message":
            return f"旁边的 {evt.get('from', '')} 说：「{evt.get('text', '')}」"
        if t == "work_done":
            return f"你刚帮忙{evt.get('work', '')}，处理了 {evt.get('count', 0)} 块地，活干完了"
        return f"你看到：{evt.get('text', '')}"

    async def _respond(self, evt: dict, remote: bool):
        is_player = evt.get("type") == "player_message"
        try:
            _, persona_prompt, (cid, conv) = await self._persona()
            provider_id = await self.context.get_current_chat_provider_id(self.umo)
            state = await self._call("/state", {"agent_id": self._agent_id()})
            if is_player:
                where = "（对方不在你身边，是发消息过来的）" if remote else ""
                prompt = f"[星露谷 · {evt.get('date', '')} {evt.get('time', '')} · {evt.get('location', '')}]{where} {evt.get('text', '')}"
            else:
                prompt = (f"[星露谷 · {evt.get('time', '')}]（{self._describe_event(evt)}。"
                          "想说就自然地说一句，不想说就让 say 为空。）")

            system = (
                (persona_prompt + "\n\n" if persona_prompt else "")
                + "【现在】你正和对方一起玩星露谷物语。这段对话里之前的内容是你们平时的聊天，你都记得。\n\n"
                + "【玩法】\n" + self.guide + "\n\n"
                + ("【角色资料】\n" + self.profile + "\n\n" if self.profile else "")
                + "【游戏现状】" + json.dumps(state, ensure_ascii=False) + "\n\n"
                + FORMAT_HINT
            )
            contexts = self._history(conv)

            resp = await self.context.llm_generate(
                chat_provider_id=provider_id,
                prompt=prompt,
                system_prompt=system,
                contexts=contexts,
            )
            text = (resp.completion_text or "").strip()
            obj = _extract_json(text) or {}
            if obj:
                say = str(obj.get("say") or "").strip()[:500]
            else:
                say = text[:500]
            if not say and is_player:
                say = "……"  # 对方跟它说话，总要有点反应
            if say:
                await self._call("/say", {"agent_id": self._agent_id(), "text": say})
            emote = str(obj.get("emote") or "").strip()
            if emote:
                await self._call("/act", {"agent_id": self._agent_id(), "action": "emote", "args": {"name": emote}})
            action = str(obj.get("action") or "none")
            if action in ("follow", "stay", "come_here", "face_player", "water", "harvest"):
                await self._call("/act", {"agent_id": self._agent_id(), "action": action, "args": {}})
            elif action == "go_to" and obj.get("target"):
                await self._call("/act", {"agent_id": self._agent_id(), "action": "go_to",
                                          "args": {"name": str(obj.get("target"))}})

            if say and self.config.get("sync_to_conversation", True):
                # 写回失败不影响游戏里已经说出口的话
                try:
                    await self.context.conversation_manager.add_message_pair(
                        cid,
                        {"role": "user", "content": prompt},
                        {"role": "assistant", "content": say},
                    )
                except Exception as e:
                    logger.warning(f"[星露谷同行] 写回聊天记录失败：{e}")
        except Exception as e:
            logger.warning(f"[星露谷同行] 回复失败：{e}")
            if not is_player:
                return
            try:
                await self._call("/say", {"agent_id": self._agent_id(), "text": "（我这边好像卡了一下，再说一次？）"})
            except Exception:
                pass

    # ───────────── 指令 ─────────────

    @filter.command("星露谷")
    async def cmd(self, event: AstrMessageEvent, action: str = "状态"):
        """星露谷同行：/星露谷 绑定|加入|离开|状态"""
        if not event.is_admin():
            yield event.plain_result("只有管理员可以使用。")
            return

        if action == "绑定":
            if not event.is_private_chat():
                yield event.plain_result("请在和机器人的私聊里发送「/星露谷 绑定」，这样它会用你们私聊的人格和记忆去玩。")
                return
            self.umo = event.unified_msg_origin
            self._save_binding(self.umo)
            yield event.plain_result("绑定好了 ✓ 进入星露谷后发「/星露谷 加入」。")
            return

        if action == "加入":
            if not self.umo:
                yield event.plain_result("还没绑定，先在私聊里发「/星露谷 绑定」。")
                return
            if not self._cfg("bridge_token", ""):
                yield event.plain_result("还没填接入令牌：在插件配置里填 bridge_url 和 bridge_token（游戏 SMAPI 窗口输入 aibridge_info 查看）。")
                return
            if self.task and not self.task.done():
                yield event.plain_result(f"已经在运行了：{self.status}")
                return
            self.task = asyncio.create_task(self._run())
            yield event.plain_result("正在进入星露谷…… 走到 TA 身边按 K 就能说话。")
            return

        if action == "离开":
            await self._stop()
            yield event.plain_result("已离开星露谷。")
            return

        running = bool(self.task and not self.task.done())
        yield event.plain_result(
            f"星露谷同行\n绑定：{'已绑定' if self.umo else '未绑定'}\n状态：{self.status if running else '未运行'}\n"
            f"模式：{self._cfg('mode', 'companion')}"
        )

    async def _stop(self):
        if self.task and not self.task.done():
            self.task.cancel()
            try:
                await self.task
            except (asyncio.CancelledError, Exception):
                pass
        self.task = None
        try:
            await self._call("/leave", {"agent_id": self._agent_id()}, timeout=5)
        except Exception:
            pass
        self.status = "未加入"

    async def terminate(self):
        await self._stop()
        if self.session and not self.session.closed:
            await self.session.close()
