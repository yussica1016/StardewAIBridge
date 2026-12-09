using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Newtonsoft.Json.Linq;
using StardewAIBridge.GameState;
using StardewAIBridge.UI;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Pathfinding;

namespace StardewAIBridge.Agents
{
    /// <summary>管理所有接入的 AI。除 FindSession 外，所有方法只在游戏主线程调用。</summary>
    public sealed partial class AgentManager
    {
        public const string NpcPrefix = "AIBridge_";
        public const string CustomAssetPrefix = "AIBridgeLook_";

        private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,32}$");

        private static readonly Dictionary<string, int> Emotes = new()
        {
            ["question"] = 8,
            ["angry"] = 12,
            ["exclamation"] = 16,
            ["love"] = 20,
            ["heart"] = 20,
            ["sleep"] = 24,
            ["sad"] = 28,
            ["happy"] = 32,
            ["no"] = 36,
            ["music"] = 56,
            ["blush"] = 60
        };

        private readonly IModHelper helper;
        private readonly IMonitor monitor;
        private readonly Func<ModConfig> config;
        private readonly object gate = new();
        private readonly Dictionary<string, AgentSession> sessions = new();
        private readonly Dictionary<string, PathFindController> ourControllers = new();

        public PromptLibrary Prompts { get; }

        /// <summary>内置 AI 收到玩家消息时调用。</summary>
        public Action<AgentSession, string>? OnBuiltinMessage { get; set; }

        public AgentManager(IModHelper helper, IMonitor monitor, Func<ModConfig> config)
        {
            this.helper = helper;
            this.monitor = monitor;
            this.config = config;
            Prompts = new PromptLibrary(helper.DirectoryPath);
        }

        // ───────────── 查询（任意线程） ─────────────

        public AgentSession? FindSession(string id)
        {
            lock (gate)
                return sessions.TryGetValue(id, out AgentSession? s) ? s : null;
        }

        public List<AgentSession> All()
        {
            lock (gate)
                return sessions.Values.ToList();
        }

        // ───────────── 加入与离开 ─────────────

        public string Guide(AgentSession s) => Prompts.Guide(s);

        /// <summary>加入成功时返回给 AI 的内容：玩法提示词 + 角色资料。AI 应该先读完再开始演。</summary>
        private JObject JoinInfo(AgentSession s, bool rejoined)
        {
            string? profile = Prompts.ProfileFor(s);
            return Ok(new JObject
            {
                ["agent_id"] = s.Id,
                ["display_name"] = s.DisplayName,
                ["rejoined"] = rejoined,
                ["guide"] = Guide(s),
                ["character_profile"] = profile,
                ["character_profile_hint"] = profile == null
                    ? $"没有找到角色资料 characters/{(s.Mode == AgentSession.ModeVillager ? s.Villager : s.Id)}.md。可以请玩家写一份，或用 read_character 看看有哪些。"
                    : "开始之前请先完整读一遍角色资料，按资料来演。",
                ["characters_available"] = new JArray(Prompts.ListCharacters())
            });
        }

        public JObject Character(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Ok(new JObject { ["characters_available"] = new JArray(Prompts.ListCharacters()) });
            string? text = Prompts.ReadCharacter(name);
            return text == null
                ? Error($"没有 characters/{name}.md。", 404)
                : Ok(new JObject { ["name"] = name, ["profile"] = text });
        }

        public JObject Join(JObject body)
        {
            if (!Context.IsWorldReady)
                return Error("玩家还没进入存档，进入后再加入。", 409);

            string id = body["agent_id"]?.ToString()?.Trim() ?? "";
            if (!IdPattern.IsMatch(id))
                return Error("agent_id 只能用英文、数字、下划线、横线，1~32 个字符。");

            string mode = (body["mode"]?.ToString() ?? AgentSession.ModeCompanion).Trim().ToLowerInvariant();
            if (mode != AgentSession.ModeCompanion && mode != AgentSession.ModeVillager)
                return Error("mode 只能是 companion 或 villager。");

            string displayName = TextSafety.Clean(body["display_name"]?.ToString() ?? id);
            if (displayName.Length == 0)
                displayName = id;
            if (displayName.Length == 0 || displayName.Length > 20)
                return Error("display_name 需要 1~20 个字。");

            string villager = (body["villager"]?.ToString() ?? "").Trim();
            string appearance = (body["appearance"]?.ToString() ?? "Abigail").Trim();
            bool builtin = body["_builtin"]?.Type == JTokenType.Boolean && body["_builtin"]!.Value<bool>();
            string? customPrompt = body["custom_prompt"]?.ToString()?.Trim();
            if (customPrompt != null && customPrompt.Length > 20000)
                customPrompt = customPrompt.Substring(0, 20000);

            AgentSession? existing = FindSession(id);
            if (existing != null)
            {
                string? newPrompt = string.IsNullOrWhiteSpace(customPrompt) ? null : customPrompt;
                bool same = existing.Mode == mode
                            && (mode != AgentSession.ModeVillager || existing.Villager.Equals(villager, StringComparison.OrdinalIgnoreCase))
                            && existing.CustomPrompt == newPrompt;
                if (same)
                {
                    existing.LastSeenUtc = DateTime.UtcNow;
                    return JoinInfo(existing, rejoined: true);
                }
                Leave(id);
            }

            var session = new AgentSession
            {
                Id = id,
                DisplayName = displayName,
                Mode = mode,
                Villager = villager,
                Appearance = appearance,
                CustomPrompt = string.IsNullOrWhiteSpace(customPrompt) ? null : customPrompt,
                IsBuiltin = builtin
            };

            if (mode == AgentSession.ModeVillager)
            {
                if (!config().AllowVillagerMode)
                    return Error("玩家关闭了村民模式（AllowVillagerMode）。");
                NPC? npc = Game1.getCharacterFromName(villager);
                if (npc == null || npc.Name.StartsWith(NpcPrefix))
                    return Error($"找不到村民 {villager}（请用英文名，例如 Sebastian、Shane）。");
                if (All().Any(s => s.Mode == AgentSession.ModeVillager && s.Npc == npc))
                    return Error($"{villager} 已经由别的 AI 在演了。", 409);
                session.Npc = npc;
                session.DisplayName = npc.displayName;
            }
            else
            {
                SpawnCompanion(session);
            }

            lock (gate)
                sessions[id] = session;

            Announce($"{session.DisplayName} 加入了游戏" + (mode == AgentSession.ModeVillager ? $"（成为 {villager}）" : "") + "。");
            monitor.Log($"AI 加入：{id}（{mode}）", LogLevel.Info);
            return JoinInfo(session, rejoined: false);
        }

        public JObject Leave(string id)
        {
            AgentSession? s = FindSession(id);
            if (s == null)
                return Error("没有这个 AI。", 404);
            if (s.Mode == AgentSession.ModeCompanion)
                Despawn(s);
            else if (s.Npc != null)
            {
                ourControllers.Remove(s.Id);
                if (s.Npc.controller != null) s.Npc.controller = null;
            }
            lock (gate)
                sessions.Remove(id);
            Announce($"{s.DisplayName} 离开了。");
            return Ok(new JObject());
        }

        // ───────────── 伙伴角色 ─────────────

        private (string sprite, string portrait) AppearanceAssets(string appearance)
        {
            string dir = Path.Combine(helper.DirectoryPath, "assets", appearance);
            if (Regex.IsMatch(appearance, "^[A-Za-z0-9_-]+$") && File.Exists(Path.Combine(dir, "sprite.png")))
                return ($"Characters/{CustomAssetPrefix}{appearance}", $"Portraits/{CustomAssetPrefix}{appearance}");
            if (Game1.characterData.ContainsKey(appearance))
                return ($"Characters/{appearance}", $"Portraits/{appearance}");
            return ("Characters/Abigail", "Portraits/Abigail");
        }

        /// <summary>给自定义外观提供贴图：assets/&lt;名字&gt;/sprite.png、portrait.png。</summary>
        public void OnAssetRequested(StardewModdingAPI.Events.AssetRequestedEventArgs e)
        {
            foreach (string kind in new[] { "Characters", "Portraits" })
            {
                string prefix = $"{kind}/{CustomAssetPrefix}";
                if (!e.NameWithoutLocale.StartsWith(prefix, allowPartialWord: true, allowSubfolder: false))
                    continue;
                string look = e.NameWithoutLocale.Name.Substring(prefix.Length);
                if (!Regex.IsMatch(look, "^[A-Za-z0-9_-]+$"))
                    return;
                string file = kind == "Characters" ? "sprite.png" : "portrait.png";
                if (File.Exists(Path.Combine(helper.DirectoryPath, "assets", look, file)))
                    e.LoadFromModFile<Texture2D>($"assets/{look}/{file}", StardewModdingAPI.Events.AssetLoadPriority.Exclusive);
                return;
            }
        }

        private void SpawnCompanion(AgentSession s)
        {
            if (!Context.IsWorldReady)
                return;
            var (spriteAsset, portraitAsset) = AppearanceAssets(s.Appearance);
            Texture2D? portrait = null;
            try
            {
                portrait = Game1.content.Load<Texture2D>(portraitAsset);
            }
            catch (Exception)
            {
                // 没有头像也能玩
            }

            GameLocation loc = Game1.player.currentLocation;
            Vector2 tile = FreeTileNear(loc, Game1.player.Tile);
            var npc = new NPC(new AnimatedSprite(spriteAsset, 0, 16, 32), tile * 64f, loc.Name, 2, NpcPrefix + s.Id, false, portrait)
            {
                displayName = s.DisplayName,
                speed = 4
            };
            npc.currentLocation = loc;
            loc.addCharacter(npc);
            s.Npc = npc;
        }

        private void Despawn(AgentSession s)
        {
            ourControllers.Remove(s.Id);
            if (s.Npc?.currentLocation != null)
                s.Npc.currentLocation.characters.Remove(s.Npc);
            s.Npc = null;
        }

        /// <summary>睡觉前把伙伴移出地图，避免写进存档。</summary>
        public void BeforeSave()
        {
            foreach (AgentSession s in All())
            {
                if (s.Mode == AgentSession.ModeCompanion)
                    Despawn(s);
                else
                    ourControllers.Remove(s.Id);
            }
        }

        /// <summary>新的一天：伙伴回到玩家身边，重置每日次数，通知外部 AI。</summary>
        public void OnDayStarted()
        {
            foreach (AgentSession s in All())
            {
                s.GiftsToday = 0;
                if (s.Mode == AgentSession.ModeCompanion && s.Npc == null)
                    SpawnCompanion(s);
                if (s.Mode == AgentSession.ModeVillager)
                    s.Npc = Game1.getCharacterFromName(s.Villager);
                s.Push(new JObject
                {
                    ["type"] = "day_started",
                    ["date"] = StateReader.DateZh(),
                    ["weather"] = StateReader.WeatherZh(),
                    ["festival_today"] = Utility.isFestivalDay(Game1.dayOfMonth, Game1.season)
                });
            }
        }

        public void OnReturnedToTitle()
        {
            lock (gate)
            {
                foreach (AgentSession s in sessions.Values)
                    s.Npc = null;
                sessions.Clear();
            }
            ourControllers.Clear();
        }

        /// <summary>
        /// 能不能跟到玩家现在的地方。过场动画和节日用的是临时地图（村民也是临时演员），
        /// 把角色放进去会弄乱剧情，所以不跟。
        /// </summary>
        public static bool CanFollowHere()
            => Game1.currentLocation != null && !Game1.eventUp && !Game1.isFestival();

        public void OnPlayerWarped(GameLocation newLocation)
        {
            foreach (AgentSession s in All())
            {
                if (s.Following && s.Npc != null && CanFollowHere())
                    WarpNear(s, newLocation);
                s.Push(new JObject { ["type"] = "player_moved", ["location"] = newLocation.DisplayName, ["time"] = StateReader.FormatTime(Game1.timeOfDay) });
            }
        }

        // ───────────── 跟随 ─────────────

        public void Tick()
        {
            if (!Context.IsWorldReady)
                return;
            GameLocation loc = Game1.player.currentLocation;
            foreach (AgentSession s in All())
            {
                NPC? npc = s.Npc;
                if (npc == null)
                    continue;
                CombatTick(s);
                if (s.Work != null)
                {
                    WorkTick(s);
                    continue;
                }
                if (!s.Following || !CanFollowHere())
                    continue;
                if (npc.currentLocation != loc)
                {
                    WarpNear(s, loc);
                    continue;
                }
                float d = Vector2.Distance(npc.Tile, Game1.player.Tile);
                if (d > 15f)
                {
                    npc.setTileLocation(FreeTileNear(loc, Game1.player.Tile));
                    npc.controller = null;
                    ourControllers.Remove(s.Id);
                }
                else if (d > 2.5f)
                {
                    bool ours = ourControllers.TryGetValue(s.Id, out PathFindController? c) && npc.controller == c;
                    if (!ours)
                        PathToPlayer(s);
                }
            }
        }

        private void PathToPlayer(AgentSession s)
        {
            NPC? npc = s.Npc;
            if (npc == null || npc.currentLocation != Game1.player.currentLocation)
                return;
            PathTo(s, Game1.player.Tile, Game1.player.FacingDirection);
        }

        /// <summary>走到 center 旁边的空地；找不到路就直接站过去，防止卡住。</summary>
        private void PathTo(AgentSession s, Vector2 center, int facing)
        {
            NPC? npc = s.Npc;
            if (npc?.currentLocation == null)
                return;
            Vector2 target = FreeTileNear(npc.currentLocation, center);
            var controller = new PathFindController(npc, npc.currentLocation, new Point((int)target.X, (int)target.Y), facing);
            if (controller.pathToEndPoint == null)
            {
                npc.setTileLocation(target);
                return;
            }
            npc.controller = controller;
            ourControllers[s.Id] = controller;
        }

        private void WarpNear(AgentSession s, GameLocation loc)
        {
            NPC? npc = s.Npc;
            if (npc == null)
                return;
            ourControllers.Remove(s.Id);
            npc.controller = null;
            Game1.warpCharacter(npc, loc, FreeTileNear(loc, Game1.player.Tile));
        }

        private static Vector2 FreeTileNear(GameLocation loc, Vector2 center)
        {
            for (int r = 1; r <= 3; r++)
                for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r)
                            continue;
                        var t = new Vector2(center.X + dx, center.Y + dy);
                        if (loc.CanSpawnCharacterHere(t))
                            return t;
                    }
            return center;
        }

        // ───────────── 说话与动作 ─────────────

        public JObject Say(string id, string text)
        {
            AgentSession? s = FindSession(id);
            if (s == null)
                return Error("还没加入游戏，先调用 join。", 404);
            text = TextSafety.Clean(text);
            if (text.Length == 0)
                return Error("text 不能为空（emoji 会被去掉，游戏字体显示不出来）。");
            if (text.Length > 500)
                text = text.Substring(0, 500);

            s.LastSeenUtc = DateTime.UtcNow;
            s.AddLog(false, text);
            if (s.Npc?.currentLocation != null)
                s.Npc.showTextAboveHead(text.Length > 60 ? text.Substring(0, 58) + "…" : text);

            if (Game1.activeClickableMenu is ChatMenu menu && menu.AgentId == s.Id)
                menu.AddLine(text, "neutral");
            else
                Game1.chatBox?.addMessage($"{s.DisplayName}：{text}", new Color(90, 60, 160));

            BroadcastAgentMessage(s, text);
            return Ok(new JObject());
        }

        public JObject Act(string id, string action, JObject args)
        {
            AgentSession? s = FindSession(id);
            if (s == null)
                return Error("还没加入游戏，先调用 join。", 404);
            NPC? npc = s.Npc;
            if (npc == null)
                return Error("你现在不在游戏里（可能玩家正在睡觉换日），稍后再试。", 409);
            s.LastSeenUtc = DateTime.UtcNow;

            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "follow":
                    s.Following = true;
                    PathToPlayer(s);
                    return Ok(new JObject { ["following"] = true });

                case "stay":
                    s.Following = false;
                    ourControllers.Remove(s.Id);
                    npc.controller = null;
                    npc.Halt();
                    return Ok(new JObject { ["following"] = false });

                case "come_here":
                    PathToPlayer(s);
                    return Ok(new JObject());

                case "face_player":
                    if (npc.currentLocation == Game1.player.currentLocation)
                        npc.faceTowardFarmerForPeriod(4000, 10, false, Game1.player);
                    return Ok(new JObject());

                case "emote":
                    string name = (args["name"]?.ToString() ?? "").Trim().ToLowerInvariant();
                    if (!Emotes.TryGetValue(name, out int emote))
                        return Error("emote 可选：" + string.Join("、", Emotes.Keys));
                    npc.doEmote(emote);
                    return Ok(new JObject());

                case "give_item":
                    return GiveItem(s, args);

                case "go_to":
                    return GoToNpc(s, args["name"]?.ToString() ?? "");

                case "water":
                case "harvest":
                    return StartWork(s, action!.Trim().ToLowerInvariant());

                case "stop_work":
                    s.Work = null;
                    ourControllers.Remove(s.Id);
                    npc.controller = null;
                    return Ok(new JObject());

                default:
                    return Error("未知动作。可用：follow、stay、come_here、face_player、emote、give_item、go_to、water、harvest、stop_work。");
            }
        }

        private JObject GiveItem(AgentSession s, JObject args)
        {
            ModConfig cfg = config();
            if (cfg.GiftsPerDay <= 0)
                return Error("玩家关闭了送礼。");
            if (s.GiftsToday >= cfg.GiftsPerDay)
                return Error($"今天已经送过 {cfg.GiftsPerDay} 次了，明天再送吧。");
            NPC npc = s.Npc!;
            if (npc.currentLocation != Game1.player.currentLocation || Vector2.Distance(npc.Tile, Game1.player.Tile) > 3f)
                return Error("要走到玩家身边才能送（先 come_here）。");

            string query = (args["item"]?.ToString() ?? "").Trim();
            int count = Math.Clamp(args["count"]?.Value<int?>() ?? 1, 1, Math.Max(1, cfg.MaxGiftStack));
            string? qualified = ResolveItemId(query);
            if (qualified == null)
                return Error($"找不到物品「{query}」。可以用物品 ID（如 (O)24）或名字（如 Parsnip / 防风草）。");

            Item item = ItemRegistry.Create(qualified, count);
            Game1.player.addItemByMenuIfNecessary(item);
            s.GiftsToday++;
            npc.doEmote(Emotes["happy"]);
            Announce($"{s.DisplayName} 送给你 {item.DisplayName} ×{count}。");
            return Ok(new JObject { ["given"] = item.DisplayName, ["count"] = count });
        }

        private static string? ResolveItemId(string query)
        {
            if (query.Length == 0)
                return null;
            if (query.StartsWith("("))
                return ItemRegistry.Exists(query) ? query : null;
            if (ItemRegistry.Exists("(O)" + query))
                return "(O)" + query;
            foreach (var pair in Game1.objectData)
            {
                if (pair.Value.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                    return "(O)" + pair.Key;
                string? display = ItemRegistry.GetData("(O)" + pair.Key)?.DisplayName;
                if (display != null && display == query)
                    return "(O)" + pair.Key;
            }
            return null;
        }

        // ───────────── 玩家说话 ─────────────

        /// <summary>找玩家身边最近的 AI（同一张地图，5 格内）。</summary>
        public AgentSession? Nearest()
        {
            if (!Context.IsWorldReady)
                return null;
            return All()
                .Where(s => s.Npc?.currentLocation == Game1.player.currentLocation)
                .Select(s => (s, d: Vector2.Distance(s.Npc!.Tile, Game1.player.Tile)))
                .Where(x => x.d <= 5f)
                .OrderBy(x => x.d)
                .Select(x => x.s)
                .FirstOrDefault();
        }

        public void PlayerSend(AgentSession s, string text)
        {
            aiChain = 0;
            lastPlayerTalkUtc = DateTime.UtcNow;
            s.AddLog(true, text);
            s.Push(new JObject
            {
                ["type"] = "player_message",
                ["from"] = Game1.player.Name,
                ["text"] = text,
                ["date"] = StateReader.DateZh(),
                ["time"] = StateReader.FormatTime(Game1.timeOfDay),
                ["location"] = Game1.player.currentLocation.DisplayName
            });
            if (s.IsBuiltin)
                OnBuiltinMessage?.Invoke(s, text);
        }

        // ───────────── 工具 ─────────────

        private static void Announce(string text)
        {
            Game1.chatBox?.addMessage(text, new Color(60, 120, 60));
        }

        public static JObject Ok(JObject extra)
        {
            extra["ok"] = true;
            return extra;
        }

        public static JObject Error(string message, int status = 400)
            => new() { ["ok"] = false, ["error"] = message, ["status"] = status };
    }
}
