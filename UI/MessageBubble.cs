using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Controls;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0.UI
{
    /// <summary>Satu pesan: avatar + gelembung berisi teks, blok kode, gambar, atau status.</summary>
    public class MessageBubble : Control
    {
        private static int AvatarSize { get { return S(36); } }
        private static int Gap { get { return S(10); } }
        private static int Pad { get { return S(12); } }

        private static Image aiAvatar;

        private readonly bool isUser;
        private readonly List<SegmentView> views = new List<SegmentView>();
        private readonly Timer dots = new Timer { Interval = 40 };
        private MetroProgressSpinner spinner;
        private Label statusLabel;
        private PictureBox picture;
        private Image image;
        private string plainText = "";
        private bool typing;
        private double phase;
        private int maxWidth = S(600);
        private Rectangle bubble;

        /// <summary>Terpicu saat tinggi berubah sehingga daftar chat perlu ditata ulang.</summary>
        public event Action LayoutChanged;

        public bool IsUser { get { return isUser; } }
        /// <summary>Sisa animasi masuk: 1 = baru muncul, 0 = di posisi akhir.</summary>
        public float Slide;

        public MessageBubble(bool isUser)
        {
            this.isUser = isUser;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiKit.Back;
            dots.Tick += (s, e) => { phase += 0.22; Invalidate(); };
            if (aiAvatar == null)
            {
                var stream = typeof(MessageBubble).Assembly.GetManifestResourceStream("OpenChatter.ai.jpeg");
                if (stream != null)
                    aiAvatar = Image.FromStream(stream);
            }
        }

        private Color Fill { get { return isUser ? UiKit.UserBubble : UiKit.Surface; } }

        public void SetImage(Image value)
        {
            image = value;
            if (image == null)
                return;
            float scale = Math.Min(1f, (float)S(240) / Math.Max(image.Width, image.Height));
            picture = new PictureBox
            {
                Image = image,
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size((int)(image.Width * scale), (int)(image.Height * scale)),
                Cursor = Cursors.Hand,
                BackColor = Fill
            };
            picture.Click += (s, e) => ImagePreviewForm.ShowImage(FindForm(), image);
            Controls.Add(picture);
            Arrange();
        }

        public void SetMarkdown(string markdown)
        {
            plainText = markdown ?? "";
            ClearStatus();
            SetTyping(false);

            // Pesan pengguna ditampilkan apa adanya; hanya jawaban AI yang diformat.
            var segments = isUser
                ? new List<Segment> { new Segment { Text = plainText } }
                : Markdown.Split(plainText);
            if (isUser && plainText.Length == 0)
                segments.Clear();

            for (int i = 0; i < segments.Count; i++)
            {
                if (i < views.Count && views[i].IsCode != segments[i].IsCode)
                    RemoveViewsFrom(i);
                if (i >= views.Count)
                {
                    SegmentView view = segments[i].IsCode ? (SegmentView)new CodeView() : new TextView(Fill, isUser);
                    view.HeightChanged += Arrange;
                    views.Add(view);
                    Controls.Add(view.Control);
                }
                views[i].SetSegment(segments[i]);
            }
            RemoveViewsFrom(segments.Count);
            Arrange();
        }

        public void SetStatus(string text)
        {
            SetTyping(false);
            if (spinner == null)
            {
                spinner = new MetroProgressSpinner
                {
                    Size = S(18, 18),
                    Theme = MetroThemeStyle.Dark,
                    Style = UiKit.Accent,
                    Speed = 1.5f,
                    Value = 60,
                    UseCustomBackColor = true,
                    BackColor = Fill,
                    UseSelectable = false
                };
                statusLabel = UiKit.Label("", 9f, UiKit.Muted, FontStyle.Italic);
                statusLabel.AutoSize = false;
                statusLabel.AutoEllipsis = true;
                Controls.Add(spinner);
                Controls.Add(statusLabel);
            }
            statusLabel.Text = text;
            RemoveViewsFrom(0);
            Arrange();
        }

        public void SetTyping(bool value)
        {
            typing = value;
            dots.Enabled = value;
            Arrange();
        }

        public void SetMaxWidth(int width)
        {
            if (maxWidth == width)
                return;
            maxWidth = width;
            Arrange();
        }

        private void ClearStatus()
        {
            if (spinner == null)
                return;
            Controls.Remove(spinner);
            Controls.Remove(statusLabel);
            spinner.Dispose();
            statusLabel.Dispose();
            spinner = null;
            statusLabel = null;
        }

        private void RemoveViewsFrom(int index)
        {
            while (views.Count > index)
            {
                var view = views[views.Count - 1];
                views.RemoveAt(views.Count - 1);
                Controls.Remove(view.Control);
                view.Control.Dispose();
            }
        }

        private bool arranging;

        private void Arrange()
        {
            if (arranging)
                return;
            arranging = true;

            int available = Math.Max(S(160), maxWidth - AvatarSize - Gap);
            int inner = available - Pad * 2;
            if (isUser)
                inner = Math.Min(inner, MeasureUserWidth(inner));

            int y = Pad;
            int left = (isUser ? 0 : AvatarSize + Gap) + Pad;
            if (picture != null)
            {
                picture.Location = new Point(left, y);
                y += picture.Height + S(8);
            }
            if (spinner != null)
            {
                spinner.Location = new Point(left, y + S(2));
                statusLabel.SetBounds(left + S(26), y, inner - S(26), S(22));
                y += S(28);
            }
            if (typing)
                y += S(22);
            foreach (var view in views)
            {
                view.SetWidth(inner);
                view.Control.Location = new Point(left, y);
                y += view.Control.Height + S(6);
            }
            y += Pad - (views.Count > 0 ? S(6) : 0);

            int bubbleWidth = typing && views.Count == 0 && spinner == null ? S(76) : inner + Pad * 2;
            bubble = new Rectangle(isUser ? 0 : AvatarSize + Gap, 0, bubbleWidth, Math.Max(AvatarSize, y));

            var size = new Size(isUser ? bubble.Width + Gap + AvatarSize : AvatarSize + Gap + available, bubble.Height);
            bool changed = size != Size;
            Size = size;
            arranging = false;
            Invalidate();
            if (changed)
                LayoutChanged?.Invoke();
        }

        private int MeasureUserWidth(int limit)
        {
            int width = picture?.Width ?? S(24);
            if (plainText.Length > 0)
            {
                using (var font = new Font("Segoe UI", 10.5f))
                {
                    var measured = TextRenderer.MeasureText(plainText, font, new Size(limit, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    width = Math.Max(width, measured.Width + S(12));
                }
            }
            return Math.Min(limit, width);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var path = UiKit.Rounded(new Rectangle(bubble.X, bubble.Y, bubble.Width - 1, bubble.Height - 1), S(10)))
            using (var brush = new SolidBrush(Fill))
                g.FillPath(brush, path);

            var avatar = new Rectangle(isUser ? Width - AvatarSize : 0, 0, AvatarSize, AvatarSize);
            if (!isUser && aiAvatar != null)
            {
                using (var clip = new GraphicsPath())
                {
                    clip.AddEllipse(avatar);
                    var state = g.Save();
                    g.SetClip(clip);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(aiAvatar, avatar);
                    g.Restore(state);
                }
            }
            else
            {
                using (var brush = new SolidBrush(Color.FromArgb(0, 104, 164)))
                    g.FillEllipse(brush, avatar);
                using (var font = new Font("Segoe UI", 9f, FontStyle.Bold))
                    TextRenderer.DrawText(g, isUser ? "U" : "AI", font, avatar, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            if (typing)
            {
                int baseY = bubble.Y + Pad + S(8) + (spinner != null ? S(28) : 0);
                for (int i = 0; i < 3; i++)
                {
                    float wave = (float)Math.Max(0, Math.Sin(phase - i * 0.8));
                    using (var brush = new SolidBrush(Color.FromArgb(100 + (int)(wave * 155), 200, 200, 200)))
                        g.FillEllipse(brush, bubble.X + S(18) + i * S(15), baseY - wave * S(6), S(8), S(8));
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                dots.Dispose();
                image?.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ segmen

        private abstract class SegmentView
        {
            public abstract bool IsCode { get; }
            public abstract Control Control { get; }
            public event Action HeightChanged;
            public abstract void SetSegment(Segment segment);
            public abstract void SetWidth(int width);
            protected void RaiseHeightChanged() { HeightChanged?.Invoke(); }
        }

        private class TextView : SegmentView
        {
            private const int EM_REQUESTRESIZE = 0x0441;
            private const int WM_SETREDRAW = 0x000B;

            private readonly RichTextBox box;
            private readonly bool plain;
            private string current;

            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

            public TextView(Color back, bool plain)
            {
                this.plain = plain;
                box = new RichTextBox
                {
                    BorderStyle = BorderStyle.None,
                    ReadOnly = true,
                    ScrollBars = RichTextBoxScrollBars.None,
                    BackColor = back,
                    ForeColor = UiKit.Text,
                    Font = new Font("Segoe UI", 10.5f),
                    DetectUrls = true,
                    TabStop = false,
                    Height = S(22),
                    Width = S(200)
                };
                box.LinkClicked += (s, e) => UiKit.OpenWebLink(e.LinkText);
                box.ContentsResized += (s, e) =>
                {
                    int height = e.NewRectangle.Height + S(3);
                    if (box.Height == height)
                        return;
                    box.Height = height;
                    RaiseHeightChanged();
                };
                var menu = new ContextMenuStrip();
                menu.Items.Add("Salin", null, (s, e) =>
                {
                    string text = box.SelectionLength > 0 ? box.SelectedText : box.Text;
                    if (text.Length > 0)
                        Clipboard.SetText(text);
                });
                box.ContextMenuStrip = menu;
                box.Disposed += (s, e) => menu.Dispose();
            }

            public override bool IsCode { get { return false; } }
            public override Control Control { get { return box; } }

            public override void SetSegment(Segment segment)
            {
                if (segment.Text == current)
                    return;
                current = segment.Text;
                var handle = box.Handle;
                SendMessage(handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero); // cegah kedip saat streaming
                if (plain)
                    box.Text = current;
                else
                    box.Rtf = Markdown.ToRtf(current, UiKit.Text);
                SendMessage(handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                box.Invalidate();
                Resize();
            }

            public override void SetWidth(int width)
            {
                if (box.Width == width)
                    return;
                box.Width = width;
                Resize();
            }

            private void Resize()
            {
                if (box.IsHandleCreated)
                    SendMessage(box.Handle, EM_REQUESTRESIZE, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private class CodeView : SegmentView
        {
            private static int HeaderHeight { get { return S(30); } }

            [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
            private static extern int SetWindowTheme(IntPtr handle, string application, string idList);

            private bool themed;

            private readonly Panel panel;
            private readonly Label language;
            private readonly MetroButton copy;
            private readonly TextBox code;
            private readonly Timer reset = new Timer { Interval = 2000 };

            public CodeView()
            {
                panel = new Panel { BackColor = UiKit.CodeHeader, Width = S(200), Height = S(60) };
                language = UiKit.Label("", 8.5f, UiKit.Muted);
                language.Location = new Point(S(10), S(7));
                copy = UiKit.Button("Salin", S(76), null);
                copy.Height = S(24);
                copy.FontSize = MetroButtonSize.Small;
                code = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    WordWrap = false,
                    BorderStyle = BorderStyle.None,
                    BackColor = UiKit.CodeBack,
                    ForeColor = Color.FromArgb(205, 225, 245),
                    Font = new Font("Consolas", 10f),
                    MaxLength = 0
                };
                copy.Click += (s, e) =>
                {
                    if (code.TextLength == 0)
                        return;
                    Clipboard.SetText(code.Text);
                    copy.Text = "Tersalin ✓";
                    copy.Highlight = true;
                    reset.Start();
                };
                reset.Tick += (s, e) =>
                {
                    reset.Stop();
                    copy.Text = "Salin";
                    copy.Highlight = false;
                };
                panel.Controls.Add(language);
                panel.Controls.Add(copy);
                panel.Controls.Add(code);
                panel.Disposed += (s, e) => reset.Dispose();
            }

            public override bool IsCode { get { return true; } }
            public override Control Control { get { return panel; } }

            public override void SetSegment(Segment segment)
            {
                language.Text = string.IsNullOrEmpty(segment.Language) ? "kode" : segment.Language;
                string text = segment.Text.Replace("\n", "\r\n");
                if (code.Text == text)
                    return;
                code.Text = text;
                Layout();
            }

            public override void SetWidth(int width)
            {
                if (panel.Width == width)
                    return;
                panel.Width = width;
                Layout();
            }

            private void Layout()
            {
                var rows = code.Lines;
                string longest = "";
                foreach (string row in rows)
                    if (row.Length > longest.Length)
                        longest = row;
                // Scrollbar hanya ditampilkan bila memang diperlukan.
                bool wide = TextRenderer.MeasureText(longest, code.Font).Width > panel.Width - S(20);
                int needed = Math.Max(1, rows.Length) * code.Font.Height + S(12) +
                             (wide ? SystemInformation.HorizontalScrollBarHeight : 0);
                bool tall = needed > S(380);
                int height = Math.Min(S(380), needed);
                var bars = wide ? (tall ? ScrollBars.Both : ScrollBars.Horizontal)
                                : (tall ? ScrollBars.Vertical : ScrollBars.None);
                if (code.ScrollBars != bars)
                    code.ScrollBars = bars;
                if (!themed && code.IsHandleCreated)
                {
                    themed = true;
                    SetWindowTheme(code.Handle, "DarkMode_Explorer", null);
                }
                code.SetBounds(S(8), HeaderHeight + S(4), Math.Max(S(20), panel.Width - S(12)), height);
                copy.Location = new Point(panel.Width - copy.Width - S(6), S(3));
                int total = HeaderHeight + height + S(8);
                if (panel.Height == total)
                    return;
                panel.Height = total;
                panel.BackColor = UiKit.CodeBack;
                language.BackColor = UiKit.CodeBack;
                RaiseHeightChanged();
            }
        }
    }

    public class ImagePreviewForm : Form
    {
        public static void ShowImage(Form owner, Image image)
        {
            using (var form = new ImagePreviewForm())
            {
                form.FormBorderStyle = FormBorderStyle.None;
                form.StartPosition = FormStartPosition.Manual;
                form.Bounds = owner.Bounds;
                form.BackColor = Color.Black;
                form.ShowInTaskbar = false;
                form.KeyPreview = true;
                var view = new PictureBox { Dock = DockStyle.Fill, Image = image, SizeMode = PictureBoxSizeMode.Zoom };
                view.Click += (s, e) => form.Close();
                form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
                form.Controls.Add(view);
                UiKit.FadeIn(form);
                form.ShowDialog(owner);
                view.Image = null;
            }
        }
    }
}
