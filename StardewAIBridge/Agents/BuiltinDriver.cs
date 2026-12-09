using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using StardewAIBridge.GameState;
using StardewAIBridge.UI;
using StardewModdingAPI;
using StardewValley;

namespace StardewAIBridge.Agents
{
    /// <summary>直接填 API 的内置 AI（DeepSeek、GPT 等）：MOD 自己调接口，不需要外部程序。</summary>
    public sealed class BuiltinDriver
    {
        private readonly AgentManager manager;
        private readonly IMonitor monitor;
        private readonly Func<ModConfig> config;
        private readonly ConcurrentQueue<Action> mainThread;
        private readonly ChatClient client = new();
        private readonly Dictionary<string, (int day, int tokens)> usage = new();
        private readonly HashSet<string> busy = new();

        /// <summary>正在想上一句时玩家又说话了：想完再回，不能把玩家的话丢掉。</summary>
        private readonly HashSet<string> pendingPlayer = new();

        public BuiltinDriver(AgentManager manager, IMonitor monitor, Func<ModConfig> config, ConcurrentQueue<Action> mainThread)
        {
            this.manager = manager;
            this.monitor = monitor;
            this.config = config;
            this.mainThread = mainThread;
            manager.OnBuiltinMessage = (s, _) => Respond(s, null);
            manager.OnBuiltinEvent = OnEvent;
        }

        private BuiltinAgentConfig? ConfigFor(string id)
            => config().BuiltinAgents.FirstOrDefault(a => a.Enabled && a.Id == id);

        /// <summary>读档后，让所有启用的内置 AI 加入游戏。</summary>
        public void JoinAll()
        {
            foreach (BuiltinAgentConfig a in config().BuiltinAgents.Where(a => a.Enabled))
            {
                if (string.IsNullOrWhiteSpace(a.ApiKey) || string.IsNullOrWhiteSpace(a.BaseUrl) || string.IsNullOrWhiteSpace(a.Model))
                {
                    monitor.Log($"内置 AI {a.Id} 没填 BaseUrl / ApiKey / Model，跳过。", LogLevel.Warn);
                    continue;
                }
                JObject r = manager.Join(new JObject
                {
                    ["agent_id"] = a.Id,
                    ["display_name"] = a.DisplayName,
                    ["mode"] = a.Mode,
                    ["villager"] = a.Villager,
                    ["appearance"] = a.Appearance,
                    ["_builtin"] = true
                });
                if (r["ok"]?.Value<bool>() != true)
                    monitor.Log($"内置 AI {a.Id} 加入失败：{r["error"]}", LogLevel.Warn);
            }
        }

        private int TodayOrdinal() => Game1.year * 112 + Game1.dayOfMonth + Game1.seasonIndex * 28;

        /// <summary>游戏里发生了事 / 别的 AI 说话 / 活干完了：可以说，也可以不说。</summary>
        private void OnEvent(AgentSession s, JObject evt)
        {
            string type = evt["type"]?.ToString() ?? "";
            string desc = type switch
            {
                "agent_message" => $"旁边的 {evt["from"]} 说：「{evt["text"]}」",
                "work_done" => $"你刚帮玩家{evt["work"]}，处理了 {evt["count"]} 块地，活干完了。",
                _ => $"游戏里：{evt["text"]}"
            };
            Respond(s, $"（{desc}想说就说一句，不想说就让 say 为空。）");
        }

        /// <summary>
        /// 调接口让内置 AI 回应。eventText 为 null 表示回应玩家刚说的话（已在 Log 里）；
        /// 否则是一件可以选择不回应的事。
        /// </summary>
        private void Respond(AgentSession s, string? eventText)
        {
            BuiltinAgentConfig? a = ConfigFor(s.Id);
            if (a == null)
                return;
            ChatMenu? menu = Game1.activeClickableMenu as ChatMenu;

            int today = TodayOrdinal();
            if (!usage.TryGetValue(s.Id, out var u) || u.day != today)
                u = (today, 0);
            usage[s.Id] = u;
            if (a.DailyTokenBudget > 0 && u.tokens >= a.DailyTokenBudget)
            {
                menu?.ShowStatus("今天的 API 用量到上限了（DailyTokenBudget）。");
                return;
            }
            if (!busy.Add(s.Id))
            {
                if (eventText == null)
                    pendingPlayer.Add(s.Id); // 玩家的话排队，想完上一句再回
                return; // 事件就不叠加了
            }

            string? persona = string.IsNullOrWhiteSpace(a.PromptFile)
                ? a.Persona
                : manager.Prompts.ReadPrompt(a.PromptFile) ?? a.Persona;
            string? profile = manager.Prompts.ProfileFor(s);

            var messages = new List<(string, string)>
            {
                ("system",
                    (string.IsNullOrWhiteSpace(persona) ? "" : "【你的人格】\n" + persona + "\n\n") +
                    "【玩法】\n" + manager.Guide(s) + "\n\n" +
                    (profile == null ? "" : "【角色资料】\n" + profile + "\n\n") +
                    "【此刻】" + StateReader.Describe(s) + "\n\n" +
                    "【回复格式】只输出一个 JSON 对象：{\"say\": \"你说的话（可以为空）\", \"emote\": \"happy|love|sad|angry|question|exclamation|sleep|music|blush|no 或留空\", \"action\": \"follow|stay|come_here|water|harvest|none\"}")
            };
            // 最后一条是玩家刚说的话，已经在 Log 里
            foreach (var (fromPlayer, t) in s.Log.Skip(Math.Max(0, s.Log.Count - 30)))
                messages.Add((fromPlayer ? "user" : "assistant", t));
            if (eventText != null)
                messages.Add(("user", eventText));

            client.CompleteAsync(a.BaseUrl, a.ApiKey, a.Model, messages, a.Temperature, a.MaxReplyTokens, 60)
                .ContinueWith(t => mainThread.Enqueue(() =>
                {
                    busy.Remove(s.Id);
                    if (manager.FindSession(s.Id) != s)
                        return;
                    if (pendingPlayer.Remove(s.Id))
                        mainThread.Enqueue(() => Respond(s, null));
                    if (t.IsFaulted)
                    {
                        monitor.Log($"内置 AI {s.Id} 请求失败：{t.Exception?.GetBaseException().Message}", LogLevel.Warn);
                        if (Game1.activeClickableMenu is ChatMenu m && m.AgentId == s.Id)
                            m.ShowStatus("没连上，再说一次试试。（详细错误在 SMAPI 窗口）");
                        return;
                    }

                    var cur = usage.TryGetValue(s.Id, out var uu) && uu.day == TodayOrdinal() ? uu : (TodayOrdinal(), 0);
                    usage[s.Id] = (cur.Item1, cur.Item2 + t.Result.TotalTokens);

                    JObject? json = JsonExtract.TryParseObject(t.Result.Content);
                    string say = json != null ? json["say"]?.ToString() ?? "" : t.Result.Content.Trim();
                    if (string.IsNullOrWhiteSpace(say))
                    {
                        if (eventText == null)
                            say = "……"; // 玩家跟它说话，总要有点反应
                    }
                    if (!string.IsNullOrWhiteSpace(say))
                        manager.Say(s.Id, say);

                    string emote = json?["emote"]?.ToString() ?? "";
                    if (emote.Length > 0)
                        manager.Act(s.Id, "emote", new JObject { ["name"] = emote });
                    string action = json?["action"]?.ToString() ?? "none";
                    if (action is "follow" or "stay" or "come_here" or "water" or "harvest")
                        manager.Act(s.Id, action, new JObject());
                }));
        }
    }
}
