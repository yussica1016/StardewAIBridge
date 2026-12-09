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
                if (c >= '\u2600' && c <= '\u27BF')
                    continue; // 常见符号类 emoji（太阳、星星、爱心等）
                if (char.IsControl(c) && c != '\n')
                    continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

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
