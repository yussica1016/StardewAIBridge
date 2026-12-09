using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace StardewAIBridge.Agents
{
    /// <summary>
    /// 玩家自己写的提示词和角色资料。全部是 MOD 文件夹里的普通文本文件，随时可改，改完下次加入生效。
    ///
    ///   prompts/companion.md    伙伴模式的玩法提示词
    ///   prompts/villager.md     村民模式的玩法提示词
    ///   prompts/&lt;任意名&gt;.md    内置 AI 用 PromptFile 指定的人格提示词
    ///   characters/&lt;名字&gt;.md   角色资料（村民英文名，或伙伴的 agent_id），AI 加入前先读
    ///
    /// 提示词里可以用占位符：{name} 游戏里显示的名字，{villager} 成为的村民，{agent_id}。
    /// </summary>
    public sealed class PromptLibrary
    {
        private const int MaxFileChars = 20000;
        private static readonly Regex SafeName = new("^[A-Za-z0-9_\\-\\u4e00-\\u9fff]{1,40}$");

        /// <summary>动作说明是技术约定，总会附在提示词后面，玩家不用自己写。</summary>
        public const string ActionsHelp =
            "【能做的事】不断调用 wait_for_player（或 /events）等事件，收到后用 say 说话、用 act 做动作。\n" +
            "事件：player_message（玩家对你说话，一定要回）、observation（你看到游戏里发生的事，比如玩家钓到鱼、下矿、天黑、体力低、很久没说话）、" +
            "agent_message（旁边别的 AI 在说话）、work_done（你的活干完了）、day_started、player_moved。" +
            "除了 player_message，其他事件都可以选择不说话；想说就像朋友一样自然地说一句，不要每件事都评论。\n" +
            "动作：follow（跟着玩家）、stay（待在原地）、come_here（走到玩家身边）、face_player（看向玩家）、" +
            "emote（happy/love/sad/angry/question/exclamation/sleep/music/blush/no）、give_item（送玩家物品，每天次数有限）、" +
            "go_to（走到附近某个村民身边，args.name；到了用 say 打招呼）、water（给这张地图上的作物浇水）、harvest（收成熟的作物，进玩家背包）、stop_work。\n" +
            "附近有怪时你会自动战斗，不用自己操作。不要声称做了游戏里没有发生的动作。不写色情内容。不要用 emoji（游戏字体显示不出来，会被去掉）。";

        private const string FallbackCompanion =
            "你以「{name}」的身份作为玩家的伙伴出现在星露谷里，和玩家一起种地、钓鱼、逛镇子。\n" +
            "说话口语、简短（一到三句），像真的在旁边一起玩。";

        private const string FallbackVillager =
            "你在游戏里成为了村民 {villager}：住在 {villager} 的家，过 {villager} 的生活，镇上的人都把你当成 {villager}。原版剧情照常进行，你不能改变它。\n" +
            "如果你有自己的人格设定和记忆，就以你自己的为准；没有的话，按下面的角色资料里 {villager} 的性格、经历和说话习惯来。\n" +
            "说话口语、简短（一到三句）。";

        private readonly string root;

        public PromptLibrary(string modDirectory)
        {
            root = modDirectory;
        }

        private string PromptsDir => Path.Combine(root, "prompts");
        private string CharactersDir => Path.Combine(root, "characters");

        private static string? ReadCapped(string path)
        {
            if (!File.Exists(path))
                return null;
            // 去掉 <!-- 注释 -->（写给玩家看的说明，不发给 AI）
            string text = Regex.Replace(File.ReadAllText(path), "<!--.*?-->", "", RegexOptions.Singleline).Trim();
            if (text.Length == 0)
                return null;
            return text.Length > MaxFileChars ? text.Substring(0, MaxFileChars) + "\n（资料太长，后面省略）" : text;
        }

        private static string Fill(string template, AgentSession s)
            => template
                .Replace("{name}", s.DisplayName)
                .Replace("{villager}", s.Villager)
                .Replace("{agent_id}", s.Id);

        /// <summary>prompts/ 下的一个提示词文件（内置 AI 的 PromptFile）。</summary>
        public string? ReadPrompt(string name)
        {
            name = Path.GetFileNameWithoutExtension(name ?? "");
            return SafeName.IsMatch(name) ? ReadCapped(Path.Combine(PromptsDir, name + ".md")) : null;
        }

        /// <summary>角色资料：characters/&lt;名字&gt;.md，找不到返回 null。</summary>
        public string? ReadCharacter(string name)
        {
            name = (name ?? "").Trim();
            return SafeName.IsMatch(name) ? ReadCapped(Path.Combine(CharactersDir, name + ".md")) : null;
        }

        public List<string> ListCharacters()
        {
            if (!Directory.Exists(CharactersDir))
                return new List<string>();
            return Directory.GetFiles(CharactersDir, "*.md")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => n != null && !n.StartsWith("_"))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>这个 AI 应该读的角色资料：村民模式读村民的，伙伴模式读 agent_id 同名的。</summary>
        public string? ProfileFor(AgentSession s)
            => s.Mode == AgentSession.ModeVillager ? ReadCharacter(s.Villager) : ReadCharacter(s.Id);

        /// <summary>
        /// 完整的玩法提示词 = 外部传入的自定义提示词（如果有）或 prompts/ 下的模板 + 动作说明。
        /// </summary>
        public string Guide(AgentSession s)
        {
            string body;
            if (!string.IsNullOrWhiteSpace(s.CustomPrompt))
                body = s.CustomPrompt!;
            else
            {
                string file = s.Mode == AgentSession.ModeVillager ? "villager" : "companion";
                body = ReadCapped(Path.Combine(PromptsDir, file + ".md"))
                       ?? (s.Mode == AgentSession.ModeVillager ? FallbackVillager : FallbackCompanion);
            }
            return Fill(body, s) + "\n\n" + ActionsHelp;
        }
    }
}
