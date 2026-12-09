#!/usr/bin/env python3
"""Stardew AI Bridge 的 MCP 接入（Claude Code、Codex 等支持 MCP 的 AI 用）。

只用 Python 标准库，不需要 pip 安装任何东西。
环境变量：
  STARDEW_BRIDGE_URL    接入地址，默认 http://127.0.0.1:8765
  STARDEW_BRIDGE_TOKEN  接入令牌（游戏里 SMAPI 窗口输入 aibridge_info 查看）
  STARDEW_AGENT_ID      可选，默认的 agent_id
  STARDEW_PROMPT_FILE   可选，你自己写的玩法提示词文件路径；join_game 没传 custom_prompt 时自动带上

作者：叶枔枖 · 保留所有权利，见仓库 LICENSE。
"""

import json
import os
import sys
import urllib.error
import urllib.request

VERSION = "0.1.0"
URL = os.environ.get("STARDEW_BRIDGE_URL", "http://127.0.0.1:8765").rstrip("/")
TOKEN = os.environ.get("STARDEW_BRIDGE_TOKEN", "")
state = {"agent_id": os.environ.get("STARDEW_AGENT_ID", "")}

INSTRUCTIONS = (
    "这些工具让你进入玩家正在玩的星露谷物语，和 TA 一起玩。\n"
    "1. 先 join_game：mode=companion 以你自己的身份作为伙伴出现；mode=villager 成为一个原版村民（villager 填英文名）：住在那里、过那个角色的生活，但你还是你自己。\n"
    "   加入后先完整读一遍返回的 guide（玩法提示词）和 character_profile（角色资料），按它们来演。\n"
    "   没有角色资料时可以用 read_character 看看有哪些，或请玩家写一份。\n"
    "2. 然后循环：wait_for_player 等事件，然后用 say 说话、用 act 做动作，然后再 wait_for_player。\n"
    "   player_message 是玩家对你说话，一定要回；observation（游戏里发生的事）、agent_message（别的 AI 说话）、work_done 可以选择不说。\n"
    "   你是来陪玩家聊天的，不只是跟着走：好好接话，看到有意思的事像朋友一样说一句，但别每件事都评论。\n"
    "   wait_for_player 返回空列表只表示这段时间没事发生，继续等就好。玩家让你停下或说再见时，调用 leave_game 再结束。\n"
    "3. 说话口语、简短，像真的在旁边一起玩；不要声称做了游戏里没发生的动作。"
)

TOOLS = [
    {
        "name": "join_game",
        "description": "加入玩家的星露谷游戏。mode=companion：以你自己的身份作为伙伴出现（appearance 可借用原版村民外观，如 Abigail）；mode=villager：成为一个原版村民（villager 填英文名，如 Sebastian），过那个角色的生活，人格还是你自己的。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "agent_id": {"type": "string", "description": "英文/数字/下划线，区分不同 AI，如 claude"},
                "display_name": {"type": "string", "description": "游戏里显示的名字"},
                "mode": {"type": "string", "enum": ["companion", "villager"]},
                "villager": {"type": "string", "description": "villager 模式成为的村民英文名"},
                "appearance": {"type": "string", "description": "companion 模式的外观，默认 Abigail"},
                "custom_prompt": {"type": "string", "description": "可选：玩家自己写的玩法提示词，会替换默认模板"},
            },
            "required": ["agent_id", "display_name", "mode"],
        },
    },
    {
        "name": "wait_for_player",
        "description": "等待事件，最多等 timeout 秒：player_message（玩家说话）、observation（游戏里发生的事）、agent_message（别的 AI 说话）、work_done、day_started、player_moved。空列表表示暂时没事。",
        "inputSchema": {
            "type": "object",
            "properties": {"timeout": {"type": "integer", "minimum": 1, "maximum": 50, "default": 40}},
        },
    },
    {
        "name": "say",
        "description": "在游戏里说话：头顶冒出气泡，聊天窗口里也会显示。",
        "inputSchema": {
            "type": "object",
            "properties": {"text": {"type": "string"}},
            "required": ["text"],
        },
    },
    {
        "name": "act",
        "description": "做动作。action：follow（跟着玩家）、stay（待在原地）、come_here（走到玩家身边）、face_player（看向玩家）、"
                       "emote（args.name：happy/love/sad/angry/question/exclamation/sleep/music/blush/no）、"
                       "give_item（args.item 物品 ID 或名字，args.count 数量；要在玩家身边，每天次数有限）、"
                       "go_to（args.name 附近村民的名字，走过去后用 say 打招呼）、water（给这张地图的作物浇水）、harvest（收成熟作物进玩家背包）、stop_work。"
                       "附近有怪会自动战斗。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "action": {"type": "string", "enum": ["follow", "stay", "come_here", "face_player", "emote", "give_item", "go_to", "water", "harvest", "stop_work"]},
                "args": {"type": "object"},
            },
            "required": ["action"],
        },
    },
    {
        "name": "read_character",
        "description": "读角色资料（MOD 的 characters 文件夹里玩家写的 .md）。name 填村民英文名或 agent_id；不填则列出所有可用的资料。",
        "inputSchema": {
            "type": "object",
            "properties": {"name": {"type": "string"}},
        },
    },
    {
        "name": "get_state",
        "description": "查看游戏现状：日期、时间、天气、玩家位置/体力/背包、附近的人、你自己的位置。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "leave_game",
        "description": "离开游戏（伙伴会消失；村民模式下村民交还给游戏原版控制）。",
        "inputSchema": {"type": "object", "properties": {}},
    },
]


def call_bridge(path, body, timeout=20):
    data = json.dumps(body, ensure_ascii=False).encode("utf-8")
    req = urllib.request.Request(
        URL + path,
        data=data,
        method="POST",
        headers={"Content-Type": "application/json", "Authorization": "Bearer " + TOKEN},
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8", "replace")
        try:
            return json.loads(raw)
        except ValueError:
            return {"ok": False, "error": "对方返回的不是 JSON，地址可能填错了（不是 Stardew AI Bridge）。"}
    except urllib.error.HTTPError as e:
        try:
            return json.loads(e.read().decode("utf-8"))
        except Exception:
            return {"ok": False, "error": f"HTTP {e.code}"}
    except (urllib.error.URLError, TimeoutError, OSError) as e:
        return {"ok": False, "error": f"连不上游戏（{e}）。确认游戏已打开、MOD 已加载、地址和令牌正确。"}


def run_tool(name, args):
    if not TOKEN:
        return {"ok": False, "error": "没有设置 STARDEW_BRIDGE_TOKEN。"}
    if name == "join_game":
        args = dict(args)
        prompt_file = os.environ.get("STARDEW_PROMPT_FILE", "")
        if not args.get("custom_prompt") and prompt_file:
            try:
                with open(prompt_file, encoding="utf-8") as f:
                    args["custom_prompt"] = f.read()
            except OSError as e:
                return {"ok": False, "error": f"读不到 STARDEW_PROMPT_FILE：{e}"}
        r = call_bridge("/join", args)
        if r.get("ok"):
            state["agent_id"] = args.get("agent_id", "")
        return r
    if name == "read_character":
        return call_bridge("/character", {"name": args.get("name", "")})
    agent_id = state["agent_id"]
    if not agent_id and name != "get_state":
        return {"ok": False, "error": "还没加入游戏，先调用 join_game。"}
    if name == "wait_for_player":
        t = max(1, min(int(args.get("timeout", 40) or 40), 50))
        return call_bridge("/events", {"agent_id": agent_id, "timeout": t}, timeout=t + 15)
    if name == "say":
        return call_bridge("/say", {"agent_id": agent_id, "text": args.get("text", "")})
    if name == "act":
        return call_bridge("/act", {"agent_id": agent_id, "action": args.get("action", ""), "args": args.get("args") or {}})
    if name == "get_state":
        return call_bridge("/state", {"agent_id": agent_id})
    if name == "leave_game":
        r = call_bridge("/leave", {"agent_id": agent_id})
        state["agent_id"] = ""
        return r
    return {"ok": False, "error": f"未知工具 {name}"}


def reply(msg_id, result=None, error=None):
    msg = {"jsonrpc": "2.0", "id": msg_id}
    if error is not None:
        msg["error"] = error
    else:
        msg["result"] = result
    sys.stdout.write(json.dumps(msg, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def handle(msg):
    method = msg.get("method")
    msg_id = msg.get("id")
    params = msg.get("params") or {}
    if msg_id is None:
        return  # 通知，不需要回复
    if method == "initialize":
        reply(msg_id, {
            "protocolVersion": params.get("protocolVersion", "2024-11-05"),
            "capabilities": {"tools": {}},
            "serverInfo": {"name": "stardew-ai-bridge", "version": VERSION},
            "instructions": INSTRUCTIONS,
        })
    elif method == "ping":
        reply(msg_id, {})
    elif method == "tools/list":
        reply(msg_id, {"tools": TOOLS})
    elif method == "tools/call":
        name = params.get("name", "")
        result = run_tool(name, params.get("arguments") or {})
        reply(msg_id, {
            "content": [{"type": "text", "text": json.dumps(result, ensure_ascii=False)}],
            "isError": not result.get("ok", False),
        })
    else:
        reply(msg_id, error={"code": -32601, "message": f"Method not found: {method}"})


def main():
    # Windows 默认编码可能不是 UTF-8，统一成 UTF-8
    for stream in (sys.stdin, sys.stdout):
        try:
            stream.reconfigure(encoding="utf-8")
        except (AttributeError, ValueError):
            pass
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError:
            continue
        try:
            handle(msg)
        except Exception as e:  # 不让单个请求把整个服务弄崩
            if isinstance(msg, dict) and msg.get("id") is not None:
                reply(msg.get("id"), error={"code": -32603, "message": str(e)})


if __name__ == "__main__":
    main()
