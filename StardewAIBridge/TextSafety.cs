using System.Text;

namespace StardewAIBridge
{
    /// <summary>
    /// AI 写的字要先清理再显示：游戏字体里没有 emoji 等字形，画到聊天窗口时可能报错；
    /// 原版对话框里 $ # ^ @ % [ ] { } | 是指令符号，AI 碰巧写到会把对话弄乱。
    /// </summary>
    public static class TextSafety
    {
        /// <summary>去掉 emoji（代理对）、变体选择符、零宽字符和控制字符。</summary>
        public static string Clean(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsSurrogate(c))
                    continue; // emoji 等不在基本平面的字符
                if (c == '\uFE0F' || c == '\uFE0E' || c == '\u200D' || c == '\u200B' || c == '\u200C' || c == '\u2060')
                    continue; // 变体选择符、零宽字符
                if (IsEmojiLike(c))
                    continue; // 基本平面里的 emoji 和符号（太阳、星星、爱心、闹钟、箭头、方块等）
                if (char.IsControl(c) && c != '\n')
                    continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static bool IsEmojiLike(char c)
            => (c >= '\u2190' && c <= '\u21FF')   // 箭头
            || (c >= '\u2300' && c <= '\u23FF')   // 闹钟、沙漏、播放键等
            || (c >= '\u25A0' && c <= '\u27BF')   // 几何图形、杂项符号、装饰符号（✓✗✨❤ 等）
            || (c >= '\u2900' && c <= '\u297F')   // 补充箭头
            || (c >= '\u2B00' && c <= '\u2BFF')   // 星星、方块等
            || c == '\u3030' || c == '\u303D' || c == '\u3297' || c == '\u3299'
            || c == '\u2122' || c == '\u2139' || c == '\u203C' || c == '\u2049'
            || c == '\u00A9' || c == '\u00AE';

        /// <summary>放进原版对话框前用：再去掉对话指令符号，换行改成空格。</summary>
        public static string CleanForDialogue(string? text)
        {
            var sb = new StringBuilder();
            foreach (char c in Clean(text))
            {
                if ("$#^@%[]{}|*".IndexOf(c) >= 0)
                    continue;
                sb.Append(c == '\n' ? ' ' : c);
            }
            return sb.ToString().Trim();
        }
    }
}
