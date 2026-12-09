using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace StardewAIBridge.UI
{
    /// <summary>
    /// 和 AI 聊天的窗口。打开时单人游戏的时间会暂停。
    /// </summary>
    public sealed class ChatMenu : IClickableMenu
    {
        private const int MenuWidth = 1040;
        private const int MenuHeight = 620;
        private const int PortraitSize = 256;
        private const int Pad = 32;

        private readonly NPC npc;
        private readonly string targetName;
        private readonly Action<string> onSend;
        private readonly string playerName;
        private readonly List<(bool fromPlayer, string text)> log = new();

        private TextBox textBox = null!;
        private ClickableTextureComponent sendButton = null!;
        private int portraitIndex;
        private bool waiting;
        private bool inputLocked;
        private string? statusLine;
        private int scrollFromBottom;
        private int ticks;

        /// <summary>这个窗口对应的 AI 编号。</summary>
        public string AgentId { get; }

        public ChatMenu(string agentId, NPC npc, string targetName, string playerName, IEnumerable<(bool fromPlayer, string text)> history, string portrait, Action<string> onSend)
        {
            AgentId = agentId;
            this.npc = npc;
            this.targetName = targetName;
            this.playerName = playerName;
            this.onSend = onSend;
            log.AddRange(history);
            portraitIndex = PortraitIndex(portrait);
            Layout();
        }

        public static int PortraitIndex(string portrait) => portrait switch
        {
            "happy" => 1,
            "sad" => 2,
            "unique" => 3,
            "love" => 4,
            "angry" => 5,
            _ => 0
        };

        private void Layout()
        {
            width = Math.Min(MenuWidth, Game1.uiViewport.Width - 64);
            height = Math.Min(MenuHeight, Game1.uiViewport.Height - 64);
            xPositionOnScreen = (Game1.uiViewport.Width - width) / 2;
            yPositionOnScreen = (Game1.uiViewport.Height - height) / 2;

            string oldText = textBox?.Text ?? "";
            textBox = new TextBox(Game1.content.Load<Texture2D>("LooseSprites\\textBox"), null, Game1.smallFont, Game1.textColor)
            {
                X = xPositionOnScreen + Pad + PortraitSize + Pad,
                Y = yPositionOnScreen + height - Pad - 48,
                Width = width - PortraitSize - Pad * 3 - 80,
                Height = 48,
                Text = oldText,
                textLimit = 200,
                Selected = !inputLocked
            };
            textBox.OnEnterPressed += _ => TrySend();
            if (!inputLocked)
                Game1.keyboardDispatcher.Subscriber = textBox;

            sendButton = new ClickableTextureComponent(
                new Rectangle(textBox.X + textBox.Width + 12, textBox.Y - 8, 64, 64),
                Game1.mouseCursors,
                Game1.getSourceRectForStandardTileSheet(Game1.mouseCursors, 46),
                1f);
        }

        private void TrySend()
        {
            if (waiting || inputLocked)
                return;
            string text = textBox.Text.Trim();
            if (text.Length == 0)
                return;
            textBox.Text = "";
            log.Add((true, text));
            scrollFromBottom = 0;
            waiting = true;
            statusLine = null;
            onSend(text);
        }

        /// <summary>收到 AI 说的话。</summary>
        public void AddLine(string text, string portrait)
        {
            waiting = false;
            portraitIndex = PortraitIndex(portrait);
            log.Add((false, text));
            scrollFromBottom = 0;
        }

        /// <summary>在记录下方显示一行提示（例如对方不在线、请求失败）。</summary>
        public void ShowStatus(string? message, bool stopWaiting = true)
        {
            if (stopWaiting)
                waiting = false;
            statusLine = message;
        }

        /// <summary>对方不想聊了：保留窗口，但不能再发。</summary>
        public void LockInput(string message)
        {
            inputLocked = true;
            textBox.Selected = false;
            if (Game1.keyboardDispatcher.Subscriber == textBox)
                Game1.keyboardDispatcher.Subscriber = null;
            statusLine = message;
        }

        public override void update(GameTime time)
        {
            base.update(time);
            ticks++;
            // 打开窗口的那个按键可能被当成文字输进来，前两帧清掉
            if (ticks <= 2)
                textBox.Text = "";
            if (!inputLocked)
                textBox.Update();
        }

        public override void receiveLeftClick(int x, int y, bool playSound = true)
        {
            if (sendButton.containsPoint(x, y))
            {
                TrySend();
                return;
            }
            if (!inputLocked)
            {
                textBox.Selected = true;
                Game1.keyboardDispatcher.Subscriber = textBox;
            }
        }

        public override void receiveKeyPress(Keys key)
        {
            // 只用 Esc 关闭，避免打字时按到 E 之类的菜单键把窗口关掉
            if (key == Keys.Escape)
                exitThisMenu();
        }

        public override void receiveScrollWheelAction(int direction)
        {
            scrollFromBottom = Math.Max(0, scrollFromBottom + (direction > 0 ? 1 : -1));
        }

        public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
        {
            Layout();
        }

        protected override void cleanupBeforeExit()
        {
            if (Game1.keyboardDispatcher.Subscriber == textBox)
                Game1.keyboardDispatcher.Subscriber = null;
            base.cleanupBeforeExit();
        }

        public override void draw(SpriteBatch b)
        {
            b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.5f);
            drawTextureBox(b, xPositionOnScreen, yPositionOnScreen, width, height, Color.White);

            // 头像和名字
            int px = xPositionOnScreen + Pad;
            int py = yPositionOnScreen + Pad;
            Texture2D? portraitTex = null;
            try { portraitTex = npc.Portrait; } catch { /* 没有头像的角色 */ }
            if (portraitTex != null)
            {
                int cols = Math.Max(1, portraitTex.Width / 64);
                int idx = Math.Min(portraitIndex, cols * Math.Max(1, portraitTex.Height / 64) - 1);
                var src = new Rectangle(idx % cols * 64, idx / cols * 64, 64, 64);
                b.Draw(portraitTex, new Rectangle(px, py, PortraitSize, PortraitSize), src, Color.White);
            }
            else
            {
                npc.Sprite?.draw(b, new Vector2(px + PortraitSize / 2 - 32, py + PortraitSize / 2 - 64), 0.88f);
            }
            string name = targetName;
            Vector2 nameSize = Game1.dialogueFont.MeasureString(name);
            Utility.drawTextWithShadow(b, name, Game1.dialogueFont,
                new Vector2(px + (PortraitSize - nameSize.X) / 2, py + PortraitSize + 12), Game1.textColor);

            // 聊天记录
            SpriteFont font = Game1.smallFont;
            int logX = px + PortraitSize + Pad;
            int logY = yPositionOnScreen + Pad;
            int logW = width - PortraitSize - Pad * 3;
            int logH = height - Pad * 2 - 48 - 24;
            int lineH = font.LineSpacing;

            var lines = new List<(string text, Color color)>();
            foreach (var (fromPlayer, text) in log)
            {
                string who = fromPlayer ? playerName : targetName;
                string wrapped = Game1.parseText($"{who}：{text}", font, logW);
                Color color = fromPlayer ? Game1.textColor * 0.75f : Game1.textColor;
                foreach (string l in wrapped.Split('\n'))
                    lines.Add((l, color));
                lines.Add(("", color));
            }
            if (waiting)
                lines.Add(($"{targetName}在想" + new string('.', 1 + ticks / 20 % 3), Game1.textShadowColor));
            if (statusLine != null)
                foreach (string l in Game1.parseText(statusLine, font, logW).Split('\n'))
                    lines.Add((l, Color.DarkRed));

            int visible = Math.Max(1, logH / lineH);
            int maxScroll = Math.Max(0, lines.Count - visible);
            scrollFromBottom = Math.Min(scrollFromBottom, maxScroll);
            int startIdx = Math.Max(0, lines.Count - visible - scrollFromBottom);
            for (int i = 0; i < visible && startIdx + i < lines.Count; i++)
            {
                var (text, color) = lines[startIdx + i];
                b.DrawString(font, text, new Vector2(logX, logY + i * lineH), color);
            }

            // 输入框
            textBox.Draw(b);
            if (inputLocked)
                b.Draw(Game1.fadeToBlackRect, new Rectangle(textBox.X, textBox.Y, textBox.Width, textBox.Height), Color.Black * 0.3f);
            sendButton.draw(b, waiting || inputLocked ? Color.Gray : Color.White, 0.88f);

            drawMouse(b);
        }
    }
}
