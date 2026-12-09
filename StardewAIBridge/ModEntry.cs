using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using StardewAIBridge.Agents;
using StardewAIBridge.Bridge;
using StardewAIBridge.GameState;
using StardewAIBridge.UI;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace StardewAIBridge
{
    public sealed class ModEntry : Mod
    {
        private ModConfig config = null!;
        private AgentManager manager = null!;
        private BuiltinDriver builtin = null!;
        private ChatBar chatBar = null!;
        private Observer observer = null!;
        private HttpBridge? bridge;
        private readonly ConcurrentQueue<Action> mainThread = new();
        private readonly CancellationTokenSource shutdown = new();

        public override void Entry(IModHelper helper)
        {
            config = helper.ReadConfig<ModConfig>();
            if (string.IsNullOrWhiteSpace(config.Token))
            {
                config.Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                helper.WriteConfig(config);
            }

            manager = new AgentManager(helper, Monitor, () => config);
            builtin = new BuiltinDriver(manager, Monitor, () => config, mainThread);
            observer = new Observer(manager, helper.Events);
            chatBar = new ChatBar(text =>
            {
                if (manager.PlayerSayToAll(text) == 0)
                    Game1.addHUDMessage(new HUDMessage("还没有 AI 加入游戏。", HUDMessage.error_type));
            });
            helper.Events.Display.RenderedHud += (_, e) => chatBar.Draw(e.SpriteBatch);
            helper.Events.Input.ButtonPressed += OnButtonPressed;

            helper.Events.Content.AssetRequested += (_, e) => manager.OnAssetRequested(e);
            helper.Events.GameLoop.SaveLoaded += (_, _) => builtin.JoinAll();
            helper.Events.GameLoop.DayStarted += (_, _) => manager.OnDayStarted();
            helper.Events.GameLoop.DayEnding += (_, _) => manager.BeforeSave();
            helper.Events.GameLoop.Saving += (_, _) => manager.BeforeSave();
            helper.Events.GameLoop.ReturnedToTitle += (_, _) => manager.OnReturnedToTitle();
            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            helper.Events.Player.Warped += (_, e) =>
            {
                if (e.IsLocalPlayer) manager.OnPlayerWarped(e.NewLocation);
            };
            helper.Events.Input.ButtonsChanged += OnButtonsChanged;
            helper.Events.GameLoop.GameLaunched += (_, _) => StartBridge();

            helper.ConsoleCommands.Add("aibridge_info", "显示接入地址和令牌（只在自己电脑上看，不要发给别人）。", (_, _) => PrintInfo());
            helper.ConsoleCommands.Add("aibridge_list", "列出已接入的 AI。", (_, _) => PrintAgents());
            helper.ConsoleCommands.Add("aibridge_kick", "让某个 AI 离开：aibridge_kick <agent_id>", (_, args) =>
            {
                if (args.Length == 1) Monitor.Log(manager.Leave(args[0])["ok"]?.Value<bool>() == true ? "已离开。" : "没有这个 AI。", LogLevel.Info);
            });
        }

        private void StartBridge()
        {
            try
            {
                bridge = new HttpBridge(config.Token, HandleRequest, msg => Monitor.Log(msg, LogLevel.Trace));
                bridge.Start(config.AllowRemote, config.Port);
                Monitor.Log($"AI 接入已开启：端口 {config.Port}（{(config.AllowRemote ? "允许其他设备" : "仅本机")}）。输入 aibridge_info 查看令牌。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"AI 接入开启失败（端口 {config.Port} 可能被占用）：{ex.Message}", LogLevel.Error);
            }
        }

        private void PrintInfo()
        {
            string host = config.AllowRemote ? "<这台电脑的内网或 Tailscale IP>" : "127.0.0.1";
            Monitor.Log($"接入地址：http://{host}:{config.Port}", LogLevel.Info);
            Monitor.Log($"令牌：{config.Token}", LogLevel.Info);
        }

        private void PrintAgents()
        {
            var all = manager.All();
            if (all.Count == 0)
                Monitor.Log("还没有 AI 接入。", LogLevel.Info);
            foreach (AgentSession s in all)
                Monitor.Log($"{s.Id}：{s.DisplayName}（{s.Mode}{(s.IsBuiltin ? "，内置" : "")}，{(s.IsOnline ? "在线" : "离线")}）", LogLevel.Info);
        }

        // ───────────── HTTP 路由 ─────────────

        private Task<JObject> OnMain(Func<JObject> func)
        {
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            mainThread.Enqueue(() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return WithTimeout(tcs.Task);
        }

        private static async Task<JObject> WithTimeout(Task<JObject> task)
        {
            Task done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            if (done == task)
                return await task.ConfigureAwait(false);
            return AgentManager.Error("游戏没有响应（窗口可能最小化或暂停了）。", 503);
        }

        private async Task<JObject> HandleRequest(string method, string path, JObject body)
        {
            body.Remove("_builtin"); // 只允许 MOD 内部使用
            string id = body["agent_id"]?.ToString() ?? "";

            switch (path)
            {
                case "/health":
                    return new JObject { ["ok"] = true, ["name"] = "Stardew AI Bridge", ["version"] = ModManifest.Version.ToString() };

                case "/join":
                    return await OnMain(() => manager.Join(body)).ConfigureAwait(false);

                case "/leave":
                    return await OnMain(() => manager.Leave(id)).ConfigureAwait(false);

                case "/state":
                    return await OnMain(() => StateReader.Read(manager.FindSession(id))).ConfigureAwait(false);

                case "/agents":
                    return await OnMain(() => new JObject
                    {
                        ["ok"] = true,
                        ["agents"] = new JArray(manager.All().Select(s => new JObject
                        {
                            ["agent_id"] = s.Id,
                            ["display_name"] = s.DisplayName,
                            ["mode"] = s.Mode,
                            ["online"] = s.IsOnline
                        }))
                    }).ConfigureAwait(false);

                case "/events":
                {
                    AgentSession? s = manager.FindSession(id);
                    if (s == null)
                        return AgentManager.Error("还没加入游戏，先调用 join。", 404);
                    int timeout = body["timeout"]?.Value<int?>() ?? 25;
                    JArray events = await s.WaitEvents(timeout, shutdown.Token).ConfigureAwait(false);
                    return new JObject { ["ok"] = true, ["events"] = events };
                }

                case "/character":
                    return await OnMain(() => manager.Character(body["name"]?.ToString() ?? "")).ConfigureAwait(false);

                case "/say":
                    return await OnMain(() => manager.Say(id, body["text"]?.ToString() ?? "")).ConfigureAwait(false);

                case "/act":
                    return await OnMain(() => manager.Act(id, body["action"]?.ToString() ?? "", body["args"] as JObject ?? new JObject())).ConfigureAwait(false);

                default:
                    return AgentManager.Error("没有这个接口。", 404);
            }
        }

        // ───────────── 游戏内 ─────────────

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            while (mainThread.TryDequeue(out Action? action))
            {
                try { action(); }
                catch (Exception ex) { Monitor.Log($"处理请求出错：{ex}", LogLevel.Error); }
            }
            chatBar.Update();
            if (e.IsMultipleOf(20))
                manager.Tick();
            if (e.IsOneSecond)
                observer.Tick();
        }

        /// <summary>边玩边聊打字时，键盘不控制角色；Esc 收起输入框。</summary>
        private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
        {
            if (!chatBar.Active)
            {
                // 右键（使用键）点伙伴：打开聊天窗口，不走原版的对话 / 送礼逻辑（伙伴没有原版数据，原版逻辑可能出错）
                if (Context.IsPlayerFree && e.Button.IsActionButton()
                    && Game1.currentLocation?.isCharacterAtTile(e.Cursor.GrabTile) is NPC npc
                    && npc.Name.StartsWith(AgentManager.NpcPrefix))
                {
                    AgentSession? owner = manager.All().FirstOrDefault(a => a.Npc == npc);
                    if (owner != null)
                    {
                        Helper.Input.Suppress(e.Button);
                        OpenChat(owner);
                    }
                }
                return;
            }
            if (e.Button == SButton.Escape)
            {
                chatBar.Close();
                Helper.Input.Suppress(e.Button);
                return;
            }
            if (e.Button.TryGetKeyboard(out _))
                Helper.Input.Suppress(e.Button);
        }

        private void OnButtonsChanged(object? sender, ButtonsChangedEventArgs e)
        {
            if (chatBar.Active || !Context.IsPlayerFree || Game1.ticks - chatBar.ClosedTick < 15)
                return;

            if (config.ChatBarKey.JustPressed() && manager.All().Count > 0)
            {
                Helper.Input.SuppressActiveKeybinds(config.ChatBarKey);
                chatBar.Open();
                return;
            }

            if (!config.OpenChatKey.JustPressed())
                return;
            AgentSession? s = manager.Nearest();
            if (s == null)
                return; // 身边没有 AI，不拦截按键
            Helper.Input.SuppressActiveKeybinds(config.OpenChatKey);
            OpenChat(s);
        }

        private void OpenChat(AgentSession s)
        {
            // 别的 AI 说的话在 Log 里记为环境消息（「（xx说）…」），聊天窗口里不显示成玩家的话
            var history = s.Log.Where(l => !(l.fromPlayer && l.text.StartsWith("（") && l.text.Contains("说）"))).ToList();
            ChatMenu? menu = null;
            menu = new ChatMenu(s.Id, s.Npc!, s.DisplayName, Game1.player.Name, history, "neutral", text =>
            {
                manager.PlayerSend(s, text);
                if (!s.IsOnline)
                    menu!.ShowStatus($"{s.DisplayName} 现在没连着，消息会留着，等 TA 回来就能看到。", stopWaiting: false);
            });
            Game1.activeClickableMenu = menu;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                shutdown.Cancel();
                bridge?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
