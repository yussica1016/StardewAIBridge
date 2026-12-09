using System.Collections.Generic;
using StardewModdingAPI.Utilities;

namespace StardewAIBridge
{
    public sealed class ModConfig
    {
        /// <summary>接入端口。外部 AI（AstrBot、Claude Code、Codex）通过它连进来。</summary>
        public int Port { get; set; } = 8765;

        /// <summary>
        /// false：只允许本机连接（127.0.0.1）。
        /// true：允许其他设备连接（例如 AstrBot 在另一台服务器上）。开启后务必只在内网 / Tailscale 等私有网络里使用。
        /// </summary>
        public bool AllowRemote { get; set; } = false;

        /// <summary>接入令牌。留空会在第一次启动时自动生成并写回这里。</summary>
        public string Token { get; set; } = "";

        /// <summary>和身边的 AI 说话的按键。</summary>
        public KeybindList OpenChatKey { get; set; } = KeybindList.Parse("K");

        /// <summary>是否允许 AI 成为原版村民。</summary>
        public bool AllowVillagerMode { get; set; } = true;

        /// <summary>每个 AI 每天最多送几次礼物；0 表示禁止送礼。</summary>
        public int GiftsPerDay { get; set; } = 3;

        /// <summary>每次送礼最多几个。</summary>
        public int MaxGiftStack { get; set; } = 5;

        /// <summary>直接填 API 的内置 AI（DeepSeek、GPT 等），不需要外部程序。</summary>
        public List<BuiltinAgentConfig> BuiltinAgents { get; set; } = new()
        {
            new BuiltinAgentConfig()
        };
    }

    public sealed class BuiltinAgentConfig
    {
        public bool Enabled { get; set; } = false;

        /// <summary>英文、数字、下划线，用来区分不同 AI。</summary>
        public string Id { get; set; } = "deepseek";

        /// <summary>游戏里显示的名字。</summary>
        public string DisplayName { get; set; } = "小深";

        /// <summary>companion：作为新伙伴出现；villager：直接成为一个原版村民。</summary>
        public string Mode { get; set; } = "companion";

        /// <summary>villager 模式下成为的村民英文名，例如 Sebastian、Shane。</summary>
        public string Villager { get; set; } = "";

        /// <summary>companion 模式下的外观：原版村民英文名（借用其外观），或 assets/ 下自定义外观的文件夹名。</summary>
        public string Appearance { get; set; } = "Abigail";

        /// <summary>OpenAI 兼容接口，填到 /v1 为止，例如 https://api.deepseek.com/v1</summary>
        public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "deepseek-chat";

        /// <summary>这个 AI 的人格提示词（直接写在这里）。villager 模式可留空，改用 characters/ 里的角色资料。</summary>
        public string Persona { get; set; } = "你是一个温柔、有点话痨的朋友，喜欢种地和钓鱼。";

        /// <summary>人格提示词太长时，写进 prompts/&lt;文件名&gt;.md，这里填文件名；填了就优先用文件。</summary>
        public string PromptFile { get; set; } = "";

        public double Temperature { get; set; } = 0.8;
        public int MaxReplyTokens { get; set; } = 400;

        /// <summary>每个游戏日的 token 上限；0 表示不限。</summary>
        public int DailyTokenBudget { get; set; } = 60000;
    }
}
