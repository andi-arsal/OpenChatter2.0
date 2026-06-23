using System;
using System.IO;
using System.Windows.Forms;
using Newtonsoft.Json;

namespace OpenChatter2._0
{
    public partial class settings : Form
    {
        public settings()
        {
            InitializeComponent();
        }
        private void SaveSettings()
        {
            AppSettings settings = new AppSettings
            {
                GoogleAPIKey = txtAPIKey.Text, 
                GoogleCX = txtID.Text
            };

            string json = JsonConvert.SerializeObject(settings,Formatting.Indented);
            File.WriteAllText(Path.Combine( Application.StartupPath,"settings.json"
                ),json);

            DialogResult = DialogResult.OK;
            Close();
        }
        public class AppSettings
        {
            public string GoogleAPIKey { get; set; }
            public string GoogleCX { get; set; }
        }

        private void btnAcc_Click(object sender, EventArgs e)
        {
            SaveSettings();
        }

        private void settings_Load(object sender, EventArgs e)
        {
            try
            {
                string file = Path.Combine( Application.StartupPath,"settings.json");

                if (!File.Exists(file))
                    return;

                string json = File.ReadAllText(file);
                AppSettings settings = JsonConvert.DeserializeObject<AppSettings>(json);
                txtAPIKey.Text = settings.GoogleAPIKey;
                txtID.Text = settings.GoogleCX;
            }
            catch
            {
            }
        }
    }
}
