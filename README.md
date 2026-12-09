# Stardew AI Bridge · 星露谷 AI 同行

作者：叶枔枖 · **允许个人下载使用，禁止商用、禁止二改再发布**（见 LICENSE）

让你的 AI 进入星露谷物语，和你一起玩。两种身份：

| 身份 | 说明 |
|---|---|
| **伙伴**（companion） | 农场里多出一个新角色，代表这个 AI 本人。外观可以借用原版村民，也可以放自己的贴图 |
| **村民**（villager） | AI 成为一个原版村民：住在那里、过那个角色的生活，原版剧情照常进行。AI 有自己的人格（如 AstrBot 角色）就用自己的人格；没有就用村民原版性格 |

四种接入方式：

| 接入方式 | 适合 | 需要什么 |
|---|---|---|
| **内置 API** | DeepSeek、GPT 等只有 API 的模型 | 在 MOD 配置里填接口地址、密钥、模型和人格 |
| **AstrBot 插件** | 你自己的 AI（QQ 机器人里的角色） | 装 `astrbot_plugin_stardew_bridge`。**玩的就是你自己的 AI**：用它自己的人格、模型和你们的对话，游戏里的话会写回聊天记录 |
| **Claude Code** | Claude | 加一个 MCP 服务器 |
| **Codex** | GPT / Codex | 加一个 MCP 服务器 |

可以同时接入多个 AI。

> 当前版本 **V0.1（未编译测试）**。代码是在没有 .NET 和游戏文件的环境里写的，第一次编译可能需要小修。

---

## 一、安装 MOD

1. 安装 [SMAPI](https://smapi.io/) 4.x 和 .NET 6 SDK。
2. 编译 `StardewAIBridge/StardewAIBridge.csproj`（`dotnet build`），MOD 会自动复制到游戏的 `Mods` 文件夹。
3. 启动游戏。SMAPI 窗口会显示「AI 接入已开启」，输入 `aibridge_info` 查看**接入令牌**。
4. **游戏语言设为中文**（英文字体没有中文字形）；在游戏「选项」里**关闭「窗口不活动时暂停」**，否则你切到别的窗口时，AI 等不到游戏响应。

`Mods/StardewAIBridge/config.json`：

| 字段 | 说明 |
|---|---|
| `Port` | 接入端口，默认 8765 |
| `AllowRemote` | 默认 false 只允许本机。机器人在另一台服务器上时改 true，**只在内网或 Tailscale 里用** |
| `Token` | 接入令牌，自动生成。不要发给别人 |
| `ChatBarKey` | 边玩边聊的输入框，默认 Enter |
| `OpenChatKey` | 和某个 AI 认真长聊的窗口，默认 K |
| `ProactiveTalk` / `ProactiveMinSeconds` | AI 是否主动说话、同一个 AI 两次主动说话至少隔几秒（默认 90） |
| `QuietSeconds` | 你多少秒没说话就提醒 AI 可以搭话（默认 300，0 关闭） |
| `AiChatChainLimit` | 你说一句后，AI 之间最多连续接几句（默认 4） |
| `AllowWork` / `MaxWorkTiles` | 是否允许 AI 干活、一次最多几块地 |
| `AutoCombat` / `CombatDamage` | 自动打怪、基础伤害 |
| `AllowVillagerMode` | 是否允许 AI 成为原版村民 |
| `GiftsPerDay` / `MaxGiftStack` | AI 每天最多送几次礼物、每次几个 |
| `BuiltinAgents` | 内置 API 的 AI 列表，见下文 |

## 二、怎么玩

**聊天是核心，AI 不只是跟着你走：**

- **边玩边聊**：按 **Enter**，屏幕下方出现输入框，打字后 Enter 发送，**游戏不暂停**。身边所有 AI 都听得到；身边没有 AI 时，就像给它们发消息。
- **认真长聊**：走到某个 AI 身边按 **K**，打开聊天窗口（窗口打开时游戏暂停）。
- **它会主动说话**：你钓到鱼、下到新的矿层、天黑了、体力快没了、你们很久没说话……AI 会看到，自己决定要不要说一句。频率有上限，不会刷屏。
- **几个 AI 会互相聊**：同一张地图上，一个 AI 说话，别的 AI 也听得到，可以接话。你说一句话之后 AI 之间最多连续接几句（可设置），防止它们一直聊下去。
- **和村民打招呼**：AI 可以走到附近的村民身边说两句。

**也能一起干活：**

- 跟着你、待在原地、走到你身边、做表情、送你东西（每天次数有限）。
- **浇水、收菜**：AI 走到每块地去做，收的菜进你的背包。下雨天外面不用浇。
- **自动打怪**：身边有怪就打（这个由 MOD 自动做，因为等 AI 想好就来不及了）。
- 你睡觉时伙伴会暂时离开地图（防止写进存档），第二天早上回到你身边。
- SMAPI 命令：`aibridge_list` 查看谁在线，`aibridge_kick <agent_id>` 让某个 AI 离开。

## 三、提示词和角色资料（自己写）

AI 不知道怎么演，就是因为没有提示词。这里的提示词**全部由你自己写**，都是 MOD 文件夹里的普通文本文件，改完让 AI 重新加入就生效：

| 文件 | 作用 |
|---|---|
| `prompts/companion.md` | 伙伴模式「在星露谷里怎么玩」 |
| `prompts/villager.md` | 村民模式「在星露谷里怎么玩」 |
| `prompts/<任意名>.md` | 内置 AI 的人格提示词（配置里 `PromptFile` 填文件名） |
| `characters/<名字>.md` | **角色资料**：AI 加入游戏时先完整读一遍再开始演 |

- 村民模式读 `characters/<村民英文名>.md`（例如 `Shane.md`），伙伴模式读 `characters/<agent_id>.md`。
- `characters/_模板.md` 是空白模板（性格、经历、人际关系、喜好、说话方式、原版剧情、雷区），复制一份改名就能写。
- 自带一份示例 `characters/Shane.md`。
- 提示词里可以用 `{name}`、`{villager}`、`{agent_id}`；`<!-- -->` 里的注释不会发给 AI。
- 每种接入方式也可以**直接传自己的提示词**，替换模板：AstrBot 插件配置 `custom_prompt`，Claude Code / Codex 用环境变量 `STARDEW_PROMPT_FILE` 或 `join_game` 的 `custom_prompt` 参数。
- 能做哪些动作的说明会自动附在提示词后面，不用自己写。

## 四、接入方式

### 1. 内置 API（DeepSeek、GPT 等）

在 `config.json` 的 `BuiltinAgents` 里填：

```json
{
  "Enabled": true,
  "Id": "deepseek",
  "DisplayName": "小深",
  "Mode": "companion",
  "Villager": "",
  "Appearance": "Abigail",
  "BaseUrl": "https://api.deepseek.com/v1",
  "ApiKey": "sk-...",
  "Model": "deepseek-chat",
  "Persona": "你是……（写这个 AI 的人格；村民模式可留空，改用角色资料）",
  "PromptFile": "",
  "DailyTokenBudget": 60000
}
```

人格很长的话写进 `prompts/<文件名>.md`，`PromptFile` 填文件名。读档后它会自动加入。任何兼容 OpenAI `/chat/completions` 的接口都可以。

### 2. AstrBot 插件

1. 把 `adapters/astrbot_plugin_stardew_bridge` 放进 AstrBot 的 `data/plugins/`，重启或在面板里重载。
2. 插件配置：填 `bridge_url`、`bridge_token`，选身份（伙伴或村民）。
3. 想自己定义怎么演：填 `custom_prompt`；`read_profile` 开着时会先读角色资料。
4. 在**和机器人的私聊**里发 `/星露谷 绑定`。之后它在游戏里用的就是你们私聊的人格、模型和聊天记录。
5. 进入存档后发 `/星露谷 加入`；`/星露谷 离开` 退出；`/星露谷 状态` 查看。

两种身份都是你自己的 AI 在玩：伙伴模式以它自己的样子出现；村民模式它成为那个村民，但人格、记忆、和你的关系都还是它自己的。

游戏里的对话会以 `[星露谷 · 日期 时间 · 地点]` 开头写回这段聊天记录（可在配置里关掉），所以回到 QQ 里它也记得。

**机器人在服务器上、游戏在自己电脑上**：MOD 配置 `AllowRemote: true`，两台机器都连上 Tailscale，`bridge_url` 填 `http://<电脑的 Tailscale IP>:8765`。

### 3. Claude Code

需要 Python 3（不用装任何包）。

```bash
claude mcp add stardew \
  -e STARDEW_BRIDGE_URL=http://127.0.0.1:8765 \
  -e STARDEW_BRIDGE_TOKEN=<接入令牌> \
  -- python /完整路径/adapters/mcp/stardew_mcp.py
```

想用自己写的提示词，再加 `-e STARDEW_PROMPT_FILE=/完整路径/我的提示词.md`。

然后对 Claude 说：「进星露谷陪我玩，用 companion 身份，一直等我说话，我说再见再退出。」

### 4. Codex

在 `~/.codex/config.toml` 里加：

```toml
[mcp_servers.stardew]
command = "python"
args = ["/完整路径/adapters/mcp/stardew_mcp.py"]
env = { STARDEW_BRIDGE_URL = "http://127.0.0.1:8765", STARDEW_BRIDGE_TOKEN = "<接入令牌>" }
tool_timeout_sec = 90
```

然后对 Codex 说同样的话。

### 5. 反重力（Antigravity）等其他支持 MCP 的客户端

在客户端的 MCP 配置里加一个 stdio 服务器（大多数客户端用这个 JSON 格式）：

```json
{
  "mcpServers": {
    "stardew": {
      "command": "python",
      "args": ["/完整路径/adapters/mcp/stardew_mcp.py"],
      "env": {
        "STARDEW_BRIDGE_URL": "http://127.0.0.1:8765",
        "STARDEW_BRIDGE_TOKEN": "<接入令牌>"
      }
    }
  }
}
```

> Claude Code 和 Codex 是「你让它玩它才玩」：它会循环调用 `wait_for_player` 等你说话，会话结束它就离开。

## 五、给 AI 一个自己的小人（自己上传贴图）

MOD 不自带贴图，你可以给每个 AI 放自己的小人。在 `Mods/StardewAIBridge/assets/<外观名>/` 放：

| 文件 | 格式 |
|---|---|
| `sprite.png` | 行走图，和原版村民 `Characters/xxx.png` 一样：每格 16×32 像素，至少 4 行 × 4 列（宽 64、高 128）。第 1 行朝下走、第 2 行朝右、第 3 行朝上、第 4 行朝左，每行 4 帧 |
| `portrait.png` | 头像（可选），和原版 `Portraits/xxx.png` 一样：每格 64×64，第一格是普通表情 |

然后把 `appearance` 设成 `<外观名>`（只能用英文、数字、下划线、横线）。不放贴图就借用原版村民的外观（填村民英文名，默认 Abigail）。

最简单的做法：把原版某个村民的贴图解包出来，在上面改。

## 六、接入接口（给开发者）

所有请求都是 `POST` + JSON，请求头带 `Authorization: Bearer <令牌>`。

| 接口 | 请求体 | 说明 |
|---|---|---|
| `/health` | — | 不需要令牌，检查 MOD 是否在运行 |
| `/join` | `agent_id, display_name, mode(companion/villager), villager?, appearance?, custom_prompt?` | 加入，返回玩法提示词 `guide` 和角色资料 `character_profile` |
| `/character` | `name?` | 读角色资料；不传 name 列出所有资料 |
| `/events` | `agent_id, timeout(≤50)` | 长轮询：`player_message`（玩家说话）、`observation`（游戏里发生的事）、`agent_message`（别的 AI 说话）、`work_done`、`day_started`、`player_moved`、`note` |
| `/say` | `agent_id, text` | 说话 |
| `/act` | `agent_id, action, args` | `follow` `stay` `come_here` `face_player` `emote{name}` `give_item{item,count}` `go_to{name}` `water` `harvest` `stop_work` |
| `/state` | `agent_id?` | 日期、时间、天气、玩家状态和背包、附近的人、AI 自己的位置 |
| `/agents` | — | 已接入的 AI |
| `/leave` | `agent_id` | 离开 |

## 七、安全

- 默认只监听本机；令牌校验用固定时间比较。
- AI 只能做上表里的动作，不能改存档、不能拿走玩家的东西；送礼有每日次数和数量上限。
- 伙伴角色不会写进存档。

## 已知限制（V0.1）

- 村民模式下让村民跟着你，会打乱 TA 当天的日程，第二天恢复。
- 伙伴角色没有原版对话数据：右键点伙伴会直接打开聊天窗口（和按 K 一样），不能用原版方式送礼给伙伴。
- 过场动画和节日里 AI 不会跟进去（那是临时地图），结束后会回到你身边。
- 只支持单人游戏 / 房主。
- 和其他用 Enter 打开输入框的 MOD 一起装时，把其中一个的 `ChatBarKey` 改掉；如果别的 MOD 也在控制某个村民，别让这里的 AI 用村民模式成为同一个村民。
- AI 浇水、收菜是直接改地块状态，不会播放拿水壶的动画。
- 钓鱼、下矿、挖矿还不能让 AI 自己做（计划中）。
