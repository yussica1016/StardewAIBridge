using System;
using System.Collections.Generic;
using System.Linq;
using StardewAIBridge.Agents;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Locations;

namespace StardewAIBridge.GameState
{
    /// <summary>
    /// 留意游戏里发生的事，告诉身边的 AI，让它可以主动说话。只读游戏状态。
    /// </summary>
    public sealed class Observer
    {
        private readonly AgentManager manager;

        /// <summary>几秒内拿到的东西合并成一句，例如“收了 防风草×12”。</summary>
        private readonly Dictionary<string, int> gained = new();
        private bool gainedFish;
        private DateTime gainedSinceUtc = DateTime.MinValue;

        private int deepestMineToday;
        private bool warnedStamina;
        private bool warnedHealth;

        public Observer(AgentManager manager, IModEvents events)
        {
            this.manager = manager;
            events.Player.InventoryChanged += OnInventoryChanged;
            events.Player.Warped += OnWarped;
            events.GameLoop.TimeChanged += OnTimeChanged;
            events.GameLoop.DayStarted += (_, _) =>
            {
                deepestMineToday = 0;
                warnedStamina = false;
                warnedHealth = false;
                gained.Clear();
            };
        }

        private void OnInventoryChanged(object? sender, InventoryChangedEventArgs e)
        {
            if (!e.IsLocalPlayer || manager.All().Count == 0)
                return;
            foreach (Item item in e.Added)
                Add(item, item.Stack);
            foreach (ItemStackSizeChange change in e.QuantityChanged)
                if (change.NewSize > change.OldSize)
                    Add(change.Item, change.NewSize - change.OldSize);
        }

        private void Add(Item item, int count)
        {
            if (gained.Count == 0)
                gainedSinceUtc = DateTime.UtcNow;
            gained[item.DisplayName] = gained.TryGetValue(item.DisplayName, out int n) ? n + count : count;
            if (item.Category == StardewValley.Object.FishCategory)
                gainedFish = true;
        }

        private void OnWarped(object? sender, WarpedEventArgs e)
        {
            if (!e.IsLocalPlayer)
                return;
            if (e.NewLocation is MineShaft mine && mine.mineLevel > deepestMineToday)
            {
                bool milestone = mine.mineLevel % 10 == 0 || deepestMineToday == 0;
                deepestMineToday = mine.mineLevel;
                manager.Observe($"玩家下到了矿井第 {mine.mineLevel} 层。", important: milestone);
            }
        }

        private void OnTimeChanged(object? sender, TimeChangedEventArgs e)
        {
            switch (e.NewTime)
            {
                case 1200: manager.Observe("到中午了。"); break;
                case 1800: manager.Observe("天快黑了。"); break;
                case 2200: manager.Observe("已经很晚了。"); break;
                case 2400: manager.Observe("过了午夜，玩家再不睡就要累倒了。", important: true); break;
            }
        }

        /// <summary>每秒调用一次。</summary>
        public void Tick()
        {
            if (!Context.IsWorldReady || manager.All().Count == 0)
                return;
            Farmer p = Game1.player;

            // 拿到的东西：停 5 秒没有新的就合并成一句
            if (gained.Count > 0 && (DateTime.UtcNow - gainedSinceUtc).TotalSeconds >= 5)
            {
                string list = string.Join("、", gained.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key}×{kv.Value}"));
                manager.Observe((gainedFish ? "玩家钓到了鱼，" : "玩家刚拿到了 ") + list + "。", important: gainedFish);
                gained.Clear();
                gainedFish = false;
            }

            if (!warnedStamina && p.Stamina < p.MaxStamina * 0.2f)
            {
                warnedStamina = true;
                manager.Observe("玩家体力快用完了。", important: true);
            }
            if (!warnedHealth && p.health < p.maxHealth * 0.25f)
            {
                warnedHealth = true;
                manager.Observe("玩家受伤了，血量很低。", important: true);
            }
            if (warnedHealth && p.health > p.maxHealth * 0.6f)
                warnedHealth = false;

            manager.CheckQuiet();
        }
    }
}
