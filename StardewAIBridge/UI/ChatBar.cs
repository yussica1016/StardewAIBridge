using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace StardewAIBridge.UI
{
    /// <summary>
    /// 边玩边聊的输入框：不是菜单，不会暂停游戏。打字时键盘输入不会让角色乱动。
    /// </summary>
    public sealed class ChatBar
    {
        private readonly Action<string> onSend;
        private TextBox? box;
        private int openedTick;

        public bool Active { get; private set; }

        /// <summary>上次收起的时间（帧）。发送用的那个 Enter 不能马上又把输入框打开。</summary>
        public int ClosedTick { get; private set; } = -1000;

        public ChatBar(Action<string> onSend)
        {
            this.onSend = onSend;
        }

        public void Open()
        {
            box = new TextBox(Game1.content.Load<Texture2D>("LooseSprites\\textBox"), null, Game1.smallFont, Game1.textColor)
            {
                textLimit = 200,
                Text = ""
            };
            box.OnEnterPressed += _ => Submit();
            box.Selected = true;
            Game1.keyboardDispatcher.Subscriber = box;
            openedTick = Game1.ticks;
            Active = true;
        }

        public void Close()
        {
            Active = false;
            ClosedTick = Game1.ticks;
            if (box != null)
            {
                box.Selected = false;
                if (Game1.keyboardDispatcher.Subscriber == box)
                    Game1.keyboardDispatcher.Subscriber = null;
            }
        }

        private void Submit()
        {
            if (box == null)
                return;
            // 打开输入框的那个 Enter 可能被当成“发送”，忽略刚打开时的回车
            if (Game1.ticks - openedTick < 10)
                return;
            string text = box.Text.Trim();
            Close();
            if (text.Length > 0)
                onSend(text);
        }

        public void Update()
        {
            if (!Active || box == null)
                return;
            // 打开了别的菜单，或者输入焦点被抢走，就收起来
            if (Game1.activeClickableMenu != null || Game1.keyboardDispatcher.Subscriber != box)
            {
                Close();
                return;
            }
            if (Game1.ticks - openedTick < 10)
                box.Text = "";
        }

        public void Draw(SpriteBatch b)
        {
            if (!Active || box == null)
                return;
            int width = Math.Min(800, Game1.uiViewport.Width - 64);
            box.Width = width;
            box.Height = 48;
            box.X = (Game1.uiViewport.Width - width) / 2;
            box.Y = Game1.uiViewport.Height - 170;

            string hint = "和身边的 AI 说话（Enter 发送，Esc 取消）";
            Vector2 size = Game1.smallFont.MeasureString(hint);
            Utility.drawTextWithShadow(b, hint, Game1.smallFont, new Vector2(box.X + (width - size.X) / 2, box.Y - size.Y - 8), Color.White);
            box.Draw(b);
        }
    }
}
