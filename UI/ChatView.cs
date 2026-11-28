using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0.UI
{
    /// <summary>
    /// Daftar chat dengan scroll halus buatan sendiri. AutoScroll bawaan WinForms rusak
    /// untuk konten di atas 32.767 piksel, jadi posisi dihitung manual.
    /// </summary>
    public class ChatView : Control, IMessageFilter
    {
        private static int Spacing { get { return S(14); } }
        private static int ScrollWidth { get { return S(12); } }
        private const int WM_MOUSEWHEEL = 0x020A;

        private readonly List<MessageBubble> bubbles = new List<MessageBubble>();
        private readonly Timer animation = new Timer { Interval = 15 };
        private readonly Panel welcome;
        private float scroll;
        private float target;
        private int contentHeight;
        private bool follow = true;
        private bool dragging;
        private bool layingOut;
        private int dragOffset;

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        public ChatView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiKit.Back;

            welcome = new Panel { BackColor = UiKit.Back, Size = S(520, 90) };
            var title = UiKit.Label("Open Chatter", 20f, UiKit.Text, FontStyle.Bold);
            var sub = UiKit.Label("Chatbot AI lokal dengan llama.cpp • model dari Hugging Face", 10f, UiKit.Muted);
            title.AutoSize = sub.AutoSize = false;
            title.TextAlign = sub.TextAlign = ContentAlignment.MiddleCenter;
            title.SetBounds(0, 0, S(520), S(46));
            sub.SetBounds(0, S(50), S(520), S(26));
            welcome.Controls.Add(title);
            welcome.Controls.Add(sub);
            Controls.Add(welcome);

            animation.Tick += (s, e) => Animate();
            Application.AddMessageFilter(this);
        }

        public MessageBubble Add(bool isUser, bool animate)
        {
            welcome.Visible = false;
            var bubble = new MessageBubble(isUser) { Slide = animate ? 1f : 0f };
            bubble.SetMaxWidth(BubbleWidth());
            bubble.LayoutChanged += Relayout;
            bubbles.Add(bubble);
            Controls.Add(bubble);
            bubble.CreateControl();
            follow = true;
            Relayout();
            animation.Start();
            return bubble;
        }

        public void Clear()
        {
            foreach (var bubble in bubbles)
            {
                Controls.Remove(bubble);
                bubble.Dispose();
            }
            bubbles.Clear();
            scroll = target = 0;
            follow = true;
            welcome.Visible = true;
            Relayout();
        }

        public void ScrollToEnd()
        {
            follow = true;
            Relayout();
        }

        private int MaxScroll { get { return Math.Max(0, contentHeight - Height); } }

        private int BubbleWidth()
        {
            return Math.Max(S(220), (int)((Width - ScrollWidth - S(8)) * 0.9));
        }

        private void Relayout()
        {
            if (layingOut || IsDisposed)
                return;
            layingOut = true;
            int total = S(8);
            foreach (var bubble in bubbles)
                total += bubble.Height + Spacing;
            contentHeight = total;
            if (follow)
            {
                target = MaxScroll;
                animation.Start();
            }
            Position();
            layingOut = false;
        }

        private void Position()
        {
            target = Math.Max(0, Math.Min(MaxScroll, target));
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            welcome.Location = new Point((Width - welcome.Width) / 2, Math.Max(0, (Height - welcome.Height) / 2));

            SuspendLayout();
            int y = S(8) - (int)scroll;
            foreach (var bubble in bubbles)
            {
                float ease = bubble.Slide * bubble.Slide;
                int left = bubble.IsUser ? Width - ScrollWidth - S(8) - bubble.Width : S(4);
                left += (int)(ease * S(bubble.IsUser ? 70 : -70));
                int top = y + (int)(ease * S(18));
                bool visible = top + bubble.Height > -50 && top < Height + 50;
                if (visible)
                    bubble.Location = new Point(left, top);
                bubble.Visible = visible;
                y += bubble.Height + Spacing;
            }
            ResumeLayout(false);
            Invalidate();
        }

        private void Animate()
        {
            bool busy = false;
            foreach (var bubble in bubbles)
            {
                if (bubble.Slide > 0)
                {
                    bubble.Slide = Math.Max(0, bubble.Slide - 0.075f);
                    busy = true;
                }
            }
            if (Math.Abs(target - scroll) > 0.5f)
            {
                scroll += (target - scroll) * 0.28f;
                if (Math.Abs(target - scroll) < 1.5f)
                    scroll = target;
                busy = true;
            }
            Position();
            if (!busy)
                animation.Stop();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (animation == null)
                return;
            int width = BubbleWidth();
            layingOut = true;
            foreach (var bubble in bubbles)
                bubble.SetMaxWidth(width);
            layingOut = false;
            Relayout();
        }

        public bool PreFilterMessage(ref Message m)
        {
            // RichTextBox menelan event roda mouse, jadi ditangkap di sini.
            if (m.Msg != WM_MOUSEWHEEL || !Visible || !IsHandleCreated)
                return false;
            var hovered = FromChildHandle(WindowFromPoint(Cursor.Position));
            if (hovered == null || (hovered != this && !Contains(hovered)))
                return false;
            // Biarkan blok kode panjang menggulung isinya sendiri.
            var box = hovered as TextBox;
            if (box != null && (box.ScrollBars & ScrollBars.Vertical) != 0 && box.Focused)
                return false;
            int delta = unchecked((short)((long)m.WParam >> 16));
            ScrollBy(-delta);
            return true;
        }

        private void ScrollBy(float amount)
        {
            target = Math.Max(0, Math.Min(MaxScroll, target + amount));
            follow = target >= MaxScroll - 4;
            animation.Start();
        }

        private Rectangle Thumb()
        {
            if (MaxScroll == 0)
                return Rectangle.Empty;
            int size = Math.Max(S(32), (int)((long)Height * Height / contentHeight));
            int top = (int)((Height - size) * (scroll / MaxScroll));
            return new Rectangle(Width - S(7), top, S(6), size);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            var thumb = Thumb();
            if (thumb.IsEmpty)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = UiKit.Rounded(thumb, S(3)))
            using (var brush = new SolidBrush(dragging ? UiKit.Teal : Color.FromArgb(75, 75, 75)))
                e.Graphics.FillPath(brush, path);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.X < Width - ScrollWidth || MaxScroll == 0)
                return;
            var thumb = Thumb();
            if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
            {
                dragging = true;
                dragOffset = e.Y - thumb.Top;
            }
            else
            {
                ScrollBy(e.Y < thumb.Top ? -Height * 0.9f : Height * 0.9f);
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging)
                return;
            int range = Math.Max(1, Height - Thumb().Height);
            scroll = target = Math.Max(0, Math.Min(MaxScroll, (e.Y - dragOffset) * (float)MaxScroll / range));
            follow = target >= MaxScroll - 4;
            Position();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                animation.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
