using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;
using StardewValley;

namespace StardewAIBridge.Agents
{
    /// <summary>一个接入游戏的 AI。</summary>
    public sealed class AgentSession
    {
        public const string ModeCompanion = "companion";
        public const string ModeVillager = "villager";

        public string Id { get; init; } = "";
        public string DisplayName { get; set; } = "";

        /// <summary>companion 或 villager。</summary>
        public string Mode { get; init; } = ModeCompanion;

        /// <summary>villager 模式下成为的村民英文名。</summary>
        public string Villager { get; init; } = "";

        /// <summary>companion 模式下的外观。</summary>
        public string Appearance { get; init; } = "Abigail";

        /// <summary>加入时传入的自定义玩法提示词；为空则用 prompts/ 下的模板。</summary>
        public string? CustomPrompt { get; init; }

        /// <summary>由 MOD 内置 API 驱动（不需要外部程序）。</summary>
        public bool IsBuiltin { get; init; }

        /// <summary>游戏里对应的角色（伙伴，或 AI 成为的那个村民）。只在主线程访问。</summary>
        public NPC? Npc { get; set; }

        public bool Following { get; set; }

        /// <summary>正在做的活（浇水、收菜），null 表示没在干活。只在主线程访问。</summary>
        public WorkTask? Work { get; set; }

        /// <summary>上次推送「游戏里发生了什么」的时间，用来限制主动说话的频率。</summary>
        public DateTime LastObservationUtc { get; set; } = DateTime.MinValue;

        public int LastAttackTick { get; set; }
        public int GiftsToday { get; set; }

        /// <summary>最后一次来取消息的时间，用来判断外部 AI 是否在线。</summary>
        public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

        /// <summary>聊天记录（主线程访问）。</summary>
        public List<(bool fromPlayer, string text)> Log { get; } = new();

        /// <summary>等外部 AI 来取的事件（任意线程）。</summary>
        private readonly ConcurrentQueue<JObject> inbox = new();
        private readonly SemaphoreSlim signal = new(0);

        public bool IsOnline => IsBuiltin || (DateTime.UtcNow - LastSeenUtc).TotalSeconds < 90;

        public void Push(JObject evt)
        {
            if (inbox.Count > 200 && inbox.TryDequeue(out _)) { /* 太多就丢掉最旧的 */ }
            inbox.Enqueue(evt);
            signal.Release();
        }

        /// <summary>长轮询：有事件立即返回，否则最多等 timeoutSeconds 秒。</summary>
        public async System.Threading.Tasks.Task<JArray> WaitEvents(int timeoutSeconds, CancellationToken ct)
        {
            LastSeenUtc = DateTime.UtcNow;
            if (inbox.IsEmpty)
            {
                try
                {
                    await signal.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 0, 50)), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 忽略
                }
            }
            var list = new JArray();
            while (inbox.TryDequeue(out JObject? e))
                list.Add(e);
            // 让信号量计数与队列大致同步
            while (signal.CurrentCount > inbox.Count && signal.Wait(0)) { }
            LastSeenUtc = DateTime.UtcNow;
            return list;
        }

        public void AddLog(bool fromPlayer, string text)
        {
            Log.Add((fromPlayer, text));
            if (Log.Count > 100)
                Log.RemoveRange(0, Log.Count - 100);
        }
    }
}
