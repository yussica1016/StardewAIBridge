# 编译与测试清单

给负责编译测试的同学。代码是在没有 .NET 和游戏文件的环境里写的，**从来没编译过**，第一次编译大概率会有几处小错，属于正常情况。

## 0. 准备

- Windows，装好星露谷物语 1.6、SMAPI 4.x、.NET 6 SDK（或更新）
- 游戏语言设为**中文**；游戏选项里关闭「窗口不活动时暂停」

## 1. 编译

```powershell
cd StardewAIBridge
dotnet build
```

- 编译成功后，MOD 会自动复制到游戏的 `Mods\StardewAIBridge`（包括 `prompts`、`characters` 文件夹）
- **编译报错时**：把完整的报错（文件名、行号、错误信息）记下来。只是 API 名字对不上的（比如某个方法在 1.6 里改名了），可以直接查 SMAPI / 游戏源码修；改了什么请记录下来

容易出问题、需要重点看的地方（这些 API 写的时候没法核对）：

| 文件 | 用到的 API |
|---|---|
| `Agents/AgentManager.cs` | `new NPC(AnimatedSprite, Vector2, string, int, string, bool, Texture2D)`、`npc.displayName = ...`、`GameLocation.CanSpawnCharacterHere`、`Game1.warpCharacter(NPC, GameLocation, Vector2)`、`ItemRegistry.Exists / GetData`、`Utility.isFestivalDay(int, Season)` |
| `Agents/AgentManager.Life.cs` | `Crop.harvest(int, int, HoeDirt, JunimoHarvester, bool)`、`HoeDirt.destroyCrop(bool)`、`GameLocation.damageMonster(Rectangle, int, int, bool, Farmer)`、`Character.faceGeneralDirection` |
| `UI/ChatMenu.cs`、`UI/ChatBar.cs` | `TextBox` 构造和 `OnEnterPressed`、`Game1.keyboardDispatcher` |
| `GameState/Observer.cs` | `InventoryChangedEventArgs.QuantityChanged`、`StardewValley.Object.FishCategory` |

## 2. 启动

- [ ] SMAPI 窗口出现「AI 接入已开启：端口 8765」
- [ ] 输入 `aibridge_info`，能看到令牌
- [ ] 浏览器打开 `http://127.0.0.1:8765/health`，返回 `{"ok":true,...}`

## 3. 内置 API（最容易测，先测这个）

在 `Mods\StardewAIBridge\config.json` 的 `BuiltinAgents` 里填一个能用的接口（`Enabled: true`、`BaseUrl`、`ApiKey`、`Model`），进存档：

- [ ] 读档后，身边出现一个借用阿比盖尔外观的伙伴，聊天框提示「xx 加入了游戏」
- [ ] 按 **Enter**：屏幕下方出现输入框；打字时角色不乱走；Enter 发送；Esc 取消
- [ ] 发送后，伙伴头顶冒气泡回话，聊天框里也有
- [ ] 走到伙伴身边按 **K**：打开聊天窗口，能对话，Esc 关闭
- [ ] 右键点伙伴：同样打开聊天窗口，不报错
- [ ] 让它跟着你，然后触发一段过场动画或去节日：它不会跟进去，结束后再跟上
- [ ] 让它「跟着我」：换地图时它跟过来
- [ ] 钓到鱼 / 拿到东西 / 进矿井：它有时会主动说一句（同一个 AI 最多 90 秒一次）
- [ ] 在有作物的地里让它「帮我浇水」「帮我收菜」：它一块块走过去做，做完说一声；收的菜进玩家背包
- [ ] 进矿井，它身边有怪时会自动打
- [ ] 睡觉存档：存档正常，第二天早上它回到身边
- [ ] 退出到标题、再进存档：没有报错

## 4. 两个 AI 互相聊

在 `BuiltinAgents` 里再加一个（不同的 `Id`），两个都启用：

- [ ] 你说一句话，两个都回；它们之间会接几句，然后停下（最多 4 句）

## 5. 村民模式

一个内置 AI 设 `"Mode": "villager", "Villager": "Shane"`：

- [ ] 读档后不会多出新角色；走到谢恩身边按 K，回话的是谢恩
- [ ] 回话符合 `characters/Shane.md` 里的性格

## 6. 自定义小人

在 `Mods\StardewAIBridge\assets\test\` 放一张 `sprite.png`（64×128，可以先复制原版村民的），`Appearance` 设为 `test`：

- [ ] 伙伴用的是这张贴图

## 7. MCP（Claude Code / Codex / 反重力）

按 README 配好 `adapters/mcp/stardew_mcp.py`：

- [ ] `join_game` 成功，返回里有 `guide` 和 `character_profile`
- [ ] `wait_for_player` 能收到你在游戏里说的话
- [ ] `say`、`act`（follow、water、harvest、go_to）都有效

## 8. AstrBot 插件

把 `adapters/astrbot_plugin_stardew_bridge` 放进 AstrBot 插件目录，填好 `bridge_url`、`bridge_token`：

- [ ] 私聊 `/星露谷 绑定`、`/星露谷 加入`：游戏里出现伙伴
- [ ] 游戏里说话，它用机器人自己的人格回答
- [ ] 回到 QQ 私聊，它记得刚才在游戏里说过的话

## 测试结果怎么反馈

每一项记「通过 / 未通过 + 现象」，未通过的附上 SMAPI 窗口的报错（`Mods` 旁边的 `ErrorLogs\SMAPI-latest.txt`）。
