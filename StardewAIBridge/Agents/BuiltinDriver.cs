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

        public BuiltinDriver(AgentManager manager, IMonitor monitor, Func<ModConfig> config, ConcurrentQueue<Action> mainThread)
        {
            this.manager = manager;
            this.monitor = monitor;
            this.config = config;
            this.mainThread = mainThread;
            manager.OnBuiltinMessage = OnPlayerMessage;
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

        private void OnPlayerMessage(AgentSession s, string text)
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
                return;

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
                    "【回复格式】只输出一个 JSON 对象：{\"say\": \"你说的话\", \"emote\": \"happy|love|sad|angry|question|exclamation|sleep|music|blush|no 或留空\", \"action\": \"follow|stay|come_here|none\"}")
            };
            // 最后一条是玩家刚说的话，已经在 Log 里
            foreach (var (fromPlayer, t) in s.Log.Skip(Math.Max(0, s.Log.Count - 30)))
                messages.Add((fromPlayer ? "user" : "assistant", t));

            client.CompleteAsync(a.BaseUrl, a.ApiKey, a.Model, messages, a.Temperature, a.MaxReplyTokens, 60)
                .ContinueWith(t => mainThread.Enqueue(() =>
                {
                    busy.Remove(s.Id);
                    if (manager.FindSession(s.Id) != s)
                        return;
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
                    string say = json?["say"]?.ToString() ?? t.Result.Content.Trim();
                    if (string.IsNullOrWhiteSpace(say)) say = "……";
                    manager.Say(s.Id, say);

                    string emote = json?["emote"]?.ToString() ?? "";
                    if (emote.Length > 0)
                        manager.Act(s.Id, "emote", new JObject { ["name"] = emote });
                    string action = json?["action"]?.ToString() ?? "none";
                    if (action is "follow" or "stay" or "come_here")
                        manager.Act(s.Id, action, new JObject());
                }));
        }
    }
}
