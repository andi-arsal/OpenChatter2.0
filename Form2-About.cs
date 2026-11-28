using System.Drawing;
using System.Windows.Forms;
using MetroFramework.Forms;
using OpenChatter2._0.Core;
using OpenChatter2._0.UI;

namespace OpenChatter2._0
{
    public class Form2_About : MetroForm
    {
        public Form2_About()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Tentang";
            ClientSize = new Size(480, 230);
            Resizable = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ShadowType = MetroFormShadowType.AeroShadow;

            var photo = new PictureBox
            {
                Image = Properties.Resources.Pi7_Tool_Pi7_Tool_arsal,
                SizeMode = PictureBoxSizeMode.Zoom,
                Bounds = new Rectangle(22, 68, 120, 130)
            };
            var title = UiKit.Label("Open Chatter 2.0", 15f, UiKit.Text, FontStyle.Bold);
            title.Location = new Point(158, 70);
            var subtitle = UiKit.Label("MetroFramework UI • llama.cpp " + LlamaEngine.Build +
                                       "\nModel: Hugging Face (GGUF)\nPencarian: Google PSE", 9.5f, UiKit.Muted);
            subtitle.Location = new Point(160, 108);
            var author = UiKit.Label("© 2026 Andi Arsal Nur Al Amin", 10f, UiKit.Teal);
            author.Location = new Point(160, 174);

            Controls.AddRange(new Control[] { photo, title, subtitle, author });
            Scale(Dpi.ScaleSize);
            UiKit.ApplyTheme(this);
            UiKit.FadeIn(this);
        }
    }
}
