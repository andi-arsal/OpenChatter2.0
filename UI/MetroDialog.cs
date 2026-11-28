using System;
using System.Drawing;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Forms;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0.UI
{
    /// <summary>
    /// Pengganti MetroMessageBox. Bawaan MetroFramework memakai posisi tetap
    /// sehingga judulnya tertimpa pesan pada DPI tinggi.
    /// </summary>
    public class MetroDialog : MetroForm
    {
        private MetroDialog(string title, string message, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = title;
            Resizable = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ShadowType = MetroFormShadowType.AeroShadow;

            int width = S(520);
            var text = UiKit.Label(message, 10f, UiKit.Text);
            text.MaximumSize = new Size(width - S(48), 0);
            int textHeight = text.GetPreferredSize(new Size(width - S(48), 0)).Height;

            // Pesan panjang (mis. log engine) bisa digulung.
            var area = new Panel
            {
                BackColor = UiKit.Back,
                AutoScroll = true,
                Bounds = new Rectangle(S(22), S(70), width - S(44), Math.Min(S(260), textHeight + S(8)))
            };
            area.Controls.Add(text);
            Controls.Add(area);

            int top = area.Bottom + S(18);
            if (buttons == MessageBoxButtons.YesNo)
            {
                // "Tidak" ditambahkan lebih dulu agar mendapat fokus: Enter yang tidak sengaja
                // tidak boleh menghapus data.
                var no = AddButton("Tidak", DialogResult.No, width - S(122), top, true);
                AddButton("Ya", DialogResult.Yes, width - S(236), top, false);
                CancelButton = no;
            }
            else
            {
                CancelButton = AddButton("OK", DialogResult.OK, width - S(122), top, true);
            }
            ClientSize = new Size(width, top + S(52));

            var manager = UiKit.ApplyTheme(this);
            if (icon == MessageBoxIcon.Error)
                manager.Style = MetroColorStyle.Red;
            else if (icon == MessageBoxIcon.Warning)
                manager.Style = MetroColorStyle.Orange;
            manager.Update();
            UiKit.FadeIn(this);
        }

        private IButtonControl AddButton(string caption, DialogResult result, int x, int y, bool primary)
        {
            var button = UiKit.Button(caption, S(100), null);
            button.SetBounds(x, y, S(100), S(32));
            button.Highlight = primary;
            button.DialogResult = result;
            Controls.Add(button);
            if (primary)
                AcceptButton = button;
            return button;
        }

        public static DialogResult Show(IWin32Window owner, string message, string title,
            MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            using (var dialog = new MetroDialog(title, message, buttons, icon))
                return dialog.ShowDialog(owner);
        }
    }
}
