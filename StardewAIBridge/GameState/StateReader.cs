using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Newtonsoft.Json.Linq;
using StardewAIBridge.Agents;
using StardewModdingAPI;
using StardewValley;

namespace StardewAIBridge.GameState
{
    /// <summary>读取游戏状态给 AI 看。只读，只在主线程调用。</summary>
    public static class StateReader
    {
        public static string SeasonZh(string season) => season switch
        {
            "spring" => "春",
            "summer" => "夏",
            "fall" => "秋",
            "winter" => "冬",
            _ => season
        };

        public static string WeekdayZh(int day) => ((day - 1) % 7) switch
        {
            0 => "周一", 1 => "周二", 2 => "周三", 3 => "周四", 4 => "周五", 5 => "周六", _ => "周日"
        };

        public static string FormatTime(int time)
        {
            int h = time / 100, m = time % 100;
            return h >= 24 ? $"凌晨 {h - 24}:{m:00}" : $"{h}:{m:00}";
        }

        public static string WeatherZh()
        {
            if (Game1.isLightning) return "雷雨";
            if (Game1.isRaining) return "下雨";
            if (Game1.isSnowing) return "下雪";
            if (Game1.isDebrisWeather) return "刮风";
            return "晴";
        }

        public static string DateZh() => $"第{Game1.year}年{SeasonZh(Game1.currentSeason)}{Game1.dayOfMonth}日（{WeekdayZh(Game1.dayOfMonth)}）";

        public static JObject Read(AgentSession? agent)
        {
            if (!Context.IsWorldReady)
                return new JObject { ["ok"] = true, ["loaded"] = false, ["hint"] = "玩家还没进入存档。" };

            Farmer p = Game1.player;
            var inv = new JArray();
            foreach (Item? item in p.Items.Where(i => i != null).Take(12))
                inv.Add(new JObject { ["name"] = item!.DisplayName, ["id"] = item.QualifiedItemId, ["count"] = item.Stack });

            var nearby = new JArray();
            foreach (NPC npc in p.currentLocation.characters)
            {
                if (agent?.Npc == npc) continue;
                nearby.Add(new JObject
                {
                    ["name"] = npc.displayName,
                    ["distance"] = Math.Round(Vector2.Distance(npc.Tile, p.Tile), 1)
                });
            }

            var state = new JObject
            {
                ["ok"] = true,
                ["loaded"] = true,
                ["date"] = DateZh(),
                ["time"] = FormatTime(Game1.timeOfDay),
                ["weather"] = WeatherZh(),
                ["player"] = new JObject
                {
                    ["name"] = p.Name,
                    ["farm"] = p.farmName.Value,
                    ["location"] = p.currentLocation.DisplayName,
                    ["health"] = $"{p.health}/{p.maxHealth}",
                    ["stamina"] = $"{(int)p.Stamina}/{p.MaxStamina}",
                    ["money"] = p.Money,
                    ["holding"] = p.CurrentItem?.DisplayName,
                    ["inventory"] = inv
                },
                ["nearby"] = nearby
            };

            if (agent != null)
            {
                NPC? n = agent.Npc;
                state["you"] = new JObject
                {
                    ["display_name"] = agent.DisplayName,
                    ["mode"] = agent.Mode,
                    ["villager"] = agent.Mode == AgentSession.ModeVillager ? agent.Villager : null,
                    ["location"] = n?.currentLocation?.DisplayName,
                    ["same_place_as_player"] = n?.currentLocation == p.currentLocation,
                    ["distance_to_player"] = n?.currentLocation == p.currentLocation ? (JToken)Math.Round(Vector2.Distance(n!.Tile, p.Tile), 1) : JValue.CreateNull(),
                    ["following"] = agent.Following,
                    ["gifts_given_today"] = agent.GiftsToday
                };
            }
            return state;
        }

        /// <summary>给内置 AI 的一段文字版环境描述。</summary>
        public static string Describe(AgentSession agent)
        {
            if (!Context.IsWorldReady)
                return "玩家还没进入存档。";
            Farmer p = Game1.player;
            NPC? n = agent.Npc;
            string where = n?.currentLocation == p.currentLocation
                ? $"你们都在{p.currentLocation.DisplayName}，相距 {Math.Round(Vector2.Distance(n!.Tile, p.Tile))} 格"
                : $"玩家在{p.currentLocation.DisplayName}，你在{n?.currentLocation?.DisplayName ?? "未知"}";
            return $"{DateZh()} {FormatTime(Game1.timeOfDay)}，{WeatherZh()}。{where}。" +
                   $"玩家 {p.Name} 体力 {(int)p.Stamina}/{p.MaxStamina}，手里拿着 {p.CurrentItem?.DisplayName ?? "空手"}。" +
                   (agent.Following ? "你正跟着玩家。" : "你现在待在原地。");
        }
    }
}
