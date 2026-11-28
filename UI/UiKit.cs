using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Components;
using MetroFramework.Controls;
using MetroFramework.Forms;

namespace OpenChatter2._0.UI
{
    public static class UiKit
    {
        public const MetroColorStyle Accent = MetroColorStyle.Teal;

        public static readonly Color Back = Color.FromArgb(17, 17, 17); // sama dengan latar tema Dark Metro
        public static readonly Color Surface = Color.FromArgb(34, 34, 34);
        public static readonly Color CodeBack = Color.FromArgb(10, 12, 16);
        public static readonly Color CodeHeader = Color.FromArgb(28, 32, 40);
        public static readonly Color UserBubble = Color.FromArgb(0, 96, 82);
        public static readonly Color Text = Color.FromArgb(236, 236, 236);
        public static readonly Color Muted = Color.FromArgb(150, 150, 150);
        public static readonly Color Teal = Color.FromArgb(0, 170, 173);

        /// <summary>Panggil setelah semua kontrol dibuat.</summary>
        public static MetroStyleManager ApplyTheme(MetroForm form)
        {
            var manager = new MetroStyleManager();
            manager.Owner = form;
            manager.Theme = MetroThemeStyle.Dark;
            manager.Style = Accent;
            form.StyleManager = manager;
            manager.Update();
            form.Disposed += (s, e) => manager.Dispose();
            try { form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (ArgumentException) { }
            if (Dpi.Factor > 1f)
                ScaleWindowButtons(form);
            return manager;
        }

        /// <summary>
        /// Tombol minimize/maximize/close MetroForm dipatok 25x20 piksel, sehingga ikonnya
        /// terpotong pada DPI tinggi. Ukurannya diskalakan dan posisinya disusun ulang.
        /// </summary>
        private static void ScaleWindowButtons(MetroForm form)
        {
            var buttons = new System.Collections.Generic.List<Control>();
            var arranging = false;
            Action arrange = () =>
            {
                if (arranging)
                    return;
                arranging = true;
                int right = form.ClientSize.Width - 5;
                // Urutan dari kanan: close, maximize, minimize (sama dengan urutan asli).
                buttons.Sort((a, b) => ((int)a.Tag).CompareTo((int)b.Tag));
                foreach (var button in buttons)
                {
                    button.Size = Dpi.S(25, 20);
                    right -= button.Width;
                    button.Location = new Point(right, 6);
                }
                arranging = false;
            };

            // MetroForm menaruh ulang tombolnya setiap resize, jadi disusun lagi setelahnya.
            form.Shown += (s, e) =>
            {
                var found = new System.Collections.Generic.List<Control>();
                foreach (Control control in form.Controls)
                    if (control.GetType().Name == "MetroFormButton")
                        found.Add(control);
                found.Sort((a, b) => b.Left.CompareTo(a.Left));
                for (int i = 0; i < found.Count; i++)
                {
                    found[i].Tag = i;
                    found[i].LocationChanged += (x, y) => arrange();
                    buttons.Add(found[i]);
                }
                arrange();
            };
        }

        public static MetroButton Button(string text, int width, EventHandler click)
        {
            var button = new MetroButton
            {
                Text = text,
                Size = new Size(width, 30),
                Theme = MetroThemeStyle.Dark,
                FontSize = MetroButtonSize.Medium
            };
            if (click != null)
                button.Click += click;
            return button;
        }

        public static Label Label(string text, float size, Color color, FontStyle style = FontStyle.Regular)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = color,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", size, style),
                UseMnemonic = false
            };
        }

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Animasi fade-in saat form dibuka.</summary>
        public static void FadeIn(Form form)
        {
            form.Opacity = 0;
            var timer = new Timer { Interval = 15 };
            timer.Tick += (s, e) =>
            {
                if (form.IsDisposed || form.Opacity >= 1)
                {
                    timer.Dispose();
                    return;
                }
                form.Opacity = Math.Min(1, form.Opacity + 0.08);
            };
            form.Shown += (s, e) => timer.Start();
        }

        /// <summary>Hanya http/https; teks dari model tidak boleh bisa membuka file atau protokol lain.</summary>
        public static void OpenWebLink(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(ex.Message, "Open Chatter"); }
        }

        /// <summary>Toast Metro yang meluncur dari pojok kanan bawah.</summary>
        public static void Toast(string title, string message)
        {
            var content = new Panel { BackColor = Back, Size = Dpi.S(360, 70) };
            var label = Label(message, 9.5f, Text);
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.Padding = new Padding(Dpi.S(8));
            content.Controls.Add(label);
            MetroTaskWindow.ShowTaskWindow(title, content, 4);
        }
    }

    /// <summary>Indikator koneksi dengan efek denyut.</summary>
    public class StatusDot : Control
    {
        private readonly Timer timer = new Timer { Interval = 40 };
        private Color color = Color.FromArgb(255, 68, 68);
        private double phase;

        public StatusDot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(22, 22); // diskalakan oleh panel induknya (Control.Scale)
            timer.Tick += (s, e) => { phase += 0.16; Invalidate(); };
            timer.Start();
        }

        public Color DotColor
        {
            get { return color; }
            set { color = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? UiKit.Back);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float wave = (float)(Math.Sin(phase) + 1) / 2f;
            float halo = (12 + wave * 9) * Dpi.Factor;
            float core = 10 * Dpi.Factor;
            using (var brush = new SolidBrush(Color.FromArgb((int)(90 - wave * 60), color)))
                e.Graphics.FillEllipse(brush, (Width - halo) / 2, (Height - halo) / 2, halo, halo);
            using (var brush = new SolidBrush(color))
                e.Graphics.FillEllipse(brush, (Width - core) / 2, (Height - core) / 2, core, core);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
