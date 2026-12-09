using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Newtonsoft.Json.Linq;
using StardewAIBridge.GameState;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Monsters;
using StardewValley.TerrainFeatures;

namespace StardewAIBridge.Agents
{
    /// <summary>正在做的一件活：一串要处理的地块。</summary>
    public sealed class WorkTask
    {
        public string Kind { get; init; } = "water";
        public Queue<Vector2> Tiles { get; init; } = new();
        public int Done { get; set; }
        public int TicksOnCurrent { get; set; }
    }

    /// <summary>聊天、主动说话、AI 之间对话、干活、打怪。全部只在主线程调用。</summary>
    public sealed partial class AgentManager
    {
        /// <summary>玩家上次说话以后，AI 之间已经连续说了几句（防止两个 AI 无限互聊）。</summary>
        private int aiChain;
        private DateTime lastPlayerTalkUtc = DateTime.UtcNow;
        private DateTime lastQuietPushUtc = DateTime.MinValue;

        // ───────────── 聊天 ─────────────

        /// <summary>边玩边聊的输入框：说给身边所有 AI 听；身边没有 AI 时，说给所有 AI（像发消息）。</summary>
        public int PlayerSayToAll(string text)
        {
            GameLocation here = Game1.player.currentLocation;
            var near = All().Where(s => s.Npc?.currentLocation == here).ToList();
            bool remote = near.Count == 0;
            var targets = remote ? All() : near;

            Game1.player.showTextAboveHead(text.Length > 60 ? text.Substring(0, 58) + "…" : text);
            Game1.chatBox?.addMessage($"{Game1.player.Name}：{text}", Game1.textColor);

            foreach (AgentSession s in targets)
            {
                PlayerSend(s, text);
                if (remote)
                {
                    // 补一个标记，让 AI 知道玩家不在身边
                    s.Push(new JObject { ["type"] = "note", ["text"] = "上一条消息是玩家不在你身边时发来的（像发消息）。" });
                }
            }
            return targets.Count;
        }

        /// <summary>一个 AI 说的话，同一张地图上的其他 AI 也能听到。连续 AI 对话有上限，玩家一开口就重置。</summary>
        private void BroadcastAgentMessage(AgentSession speaker, string text)
        {
            aiChain++;
            if (aiChain > Math.Max(0, config().AiChatChainLimit))
                return;
            GameLocation? where = speaker.Npc?.currentLocation;
            if (where == null)
                return;
            foreach (AgentSession other in All())
            {
                if (other == speaker || other.Npc?.currentLocation != where)
                    continue;
                other.AddLog(false, $"（{speaker.DisplayName}说）{text}");
                var evt = new JObject
                {
                    ["type"] = "agent_message",
                    ["from"] = speaker.DisplayName,
                    ["text"] = text,
                    ["hint"] = "旁边的人在说话。可以接话，也可以不说（say 留空或不调用 say）。"
                };
                other.Push(evt);
                if (other.IsBuiltin)
                    OnBuiltinEvent?.Invoke(other, evt);
            }
        }

        /// <summary>内置 AI 收到「游戏里发生的事」或「别的 AI 说的话」时调用。</summary>
        public Action<AgentSession, JObject>? OnBuiltinEvent { get; set; }

        // ───────────── 主动说话：游戏里发生的事 ─────────────

        /// <summary>
        /// 把游戏里发生的事告诉身边的 AI，由 AI 自己决定要不要开口。
        /// important=false 的事受 ProactiveMinSeconds 限制，避免刷屏和烧 token。
        /// </summary>
        public void Observe(string text, bool important = false)
        {
            if (!Context.IsWorldReady)
                return;
            ModConfig cfg = config();
            if (!cfg.ProactiveTalk)
                return;
            DateTime now = DateTime.UtcNow;
            GameLocation here = Game1.player.currentLocation;
            foreach (AgentSession s in All())
            {
                if (s.Npc?.currentLocation != here)
                    continue;
                if (!important && (now - s.LastObservationUtc).TotalSeconds < cfg.ProactiveMinSeconds)
                    continue;
                s.LastObservationUtc = now;
                var evt = new JObject
                {
                    ["type"] = "observation",
                    ["text"] = text,
                    ["time"] = StateReader.FormatTime(Game1.timeOfDay),
                    ["hint"] = "这是你看到的事。想说就说一句，不想说就不说。"
                };
                s.Push(evt);
                if (s.IsBuiltin)
                    OnBuiltinEvent?.Invoke(s, evt);
            }
        }

        /// <summary>玩家很久没说话：提醒一次身边的 AI，可以主动搭话。</summary>
        public void CheckQuiet()
        {
            ModConfig cfg = config();
            if (!cfg.ProactiveTalk || cfg.QuietSeconds <= 0 || !Context.IsPlayerFree)
                return;
            DateTime now = DateTime.UtcNow;
            if ((now - lastPlayerTalkUtc).TotalSeconds < cfg.QuietSeconds || (now - lastQuietPushUtc).TotalSeconds < cfg.QuietSeconds)
                return;
            lastQuietPushUtc = now;
            Observe("你们已经有一阵子没说话了，玩家在忙自己的事。");
        }

        // ───────────── 走到村民身边 ─────────────

        private JObject GoToNpc(AgentSession s, string name)
        {
            name = name.Trim();
            NPC? me = s.Npc;
            if (me?.currentLocation == null)
                return Error("你现在不在游戏里。", 409);
            NPC? target = me.currentLocation.characters.FirstOrDefault(c =>
                c != me && (c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || c.displayName == name));
            if (target == null)
                return Error($"这里没有「{name}」。用 get_state 看看附近有谁。");
            s.Following = false;
            s.Work = null;
            PathTo(s, target.Tile, 2);
            return Ok(new JObject { ["walking_to"] = target.displayName, ["hint"] = "走到之后用 say 和 TA 说话；想回到玩家身边用 follow。" });
        }

        // ───────────── 干活：浇水、收菜 ─────────────

        private JObject StartWork(AgentSession s, string kind)
        {
            ModConfig cfg = config();
            if (!cfg.AllowWork)
                return Error("玩家关闭了干活（AllowWork）。");
            NPC npc = s.Npc!;
            GameLocation loc = npc.currentLocation;
            Vector2 from = npc.Tile;

            if (kind == "water" && loc.IsOutdoors && Game1.isRaining)
                return Ok(new JObject { ["count"] = 0, ["hint"] = "在下雨，外面的作物不用浇水。" });

            var tiles = new List<Vector2>();
            foreach (var pair in loc.terrainFeatures.Pairs)
            {
                if (pair.Value is not HoeDirt dirt || dirt.crop == null || dirt.crop.dead.Value)
                    continue;
                bool need = kind == "water"
                    ? dirt.state.Value != HoeDirt.watered
                    : dirt.readyForHarvest();
                if (need)
                    tiles.Add(pair.Key);
            }
            if (tiles.Count == 0)
                return Ok(new JObject { ["count"] = 0, ["hint"] = kind == "water" ? "这里没有需要浇水的作物。" : "这里没有能收的作物。" });

            // 由近到远，最多 MaxWorkTiles 块
            var ordered = tiles.OrderBy(t => Vector2.Distance(t, from)).Take(Math.Max(1, cfg.MaxWorkTiles)).ToList();
            s.Following = false;
            s.Work = new WorkTask { Kind = kind, Tiles = new Queue<Vector2>(ordered) };
            return Ok(new JObject { ["count"] = ordered.Count, ["hint"] = "开始干活了。干完会收到 work_done 事件。" });
        }

        private void WorkTick(AgentSession s)
        {
            WorkTask? work = s.Work;
            NPC? npc = s.Npc;
            if (work == null || npc?.currentLocation == null)
                return;

            if (work.Tiles.Count == 0)
            {
                FinishWork(s, work);
                return;
            }

            Vector2 tile = work.Tiles.Peek();
            GameLocation loc = npc.currentLocation;
            work.TicksOnCurrent++;

            if (Vector2.Distance(npc.Tile, tile) > 1.6f)
            {
                // 每次 Tick 间隔 20 帧；走了 10 次还没到就直接站过去，防止卡住
                if (work.TicksOnCurrent > 10)
                    npc.setTileLocation(FreeTileNear(loc, tile));
                else if (!(ourControllers.TryGetValue(s.Id, out var c) && npc.controller == c))
                    PathTo(s, tile, 2);
                return;
            }

            work.Tiles.Dequeue();
            work.TicksOnCurrent = 0;
            if (loc.terrainFeatures.TryGetValue(tile, out TerrainFeature? tf) && tf is HoeDirt dirt && dirt.crop != null)
            {
                if (work.Kind == "water" && dirt.state.Value != HoeDirt.watered)
                {
                    dirt.state.Value = HoeDirt.watered;
                    loc.playSound("wateringCan");
                    work.Done++;
                }
                else if (work.Kind == "harvest" && dirt.readyForHarvest())
                {
                    // 收获物进玩家背包，和玩家自己收的一样；背包满了就停下
                    if (dirt.crop.harvest((int)tile.X, (int)tile.Y, dirt, null, false))
                        dirt.destroyCrop(true);
                    if (dirt.crop != null && dirt.readyForHarvest())
                    {
                        s.Work = null;
                        Observe("你在帮忙收菜，但玩家背包满了，收不下了。", important: true);
                        return;
                    }
                    work.Done++;
                }
            }
        }

        private void FinishWork(AgentSession s, WorkTask work)
        {
            s.Work = null;
            var evt = new JObject
            {
                ["type"] = "work_done",
                ["work"] = work.Kind == "water" ? "浇水" : "收菜",
                ["count"] = work.Done,
                ["hint"] = "活干完了，可以跟玩家说一声，然后 follow 回到玩家身边。"
            };
            s.Push(evt);
            if (s.IsBuiltin)
                OnBuiltinEvent?.Invoke(s, evt);
        }

        // ───────────── 自动打怪 ─────────────

        /// <summary>身边 2.5 格内有怪就打。LLM 来回太慢，所以这个由 MOD 自动做。</summary>
        private void CombatTick(AgentSession s)
        {
            ModConfig cfg = config();
            NPC? npc = s.Npc;
            if (!cfg.AutoCombat || npc?.currentLocation == null || npc.currentLocation != Game1.player.currentLocation)
                return;
            if (Game1.ticks - s.LastAttackTick < 40)
                return;

            Monster? target = npc.currentLocation.characters
                .OfType<Monster>()
                .Where(m => m.Health > 0 && Vector2.Distance(m.Tile, npc.Tile) <= 2.5f)
                .OrderBy(m => Vector2.Distance(m.Tile, npc.Tile))
                .FirstOrDefault();
            if (target == null)
                return;

            s.LastAttackTick = Game1.ticks;
            npc.faceGeneralDirection(target.Position, 0, false);
            int level = npc.currentLocation is StardewValley.Locations.MineShaft ms ? ms.mineLevel : 0;
            int min = cfg.CombatDamage + level / 10 * 3;
            npc.currentLocation.damageMonster(target.GetBoundingBox(), min, min + 6, false, Game1.player);
        }
    }
}
