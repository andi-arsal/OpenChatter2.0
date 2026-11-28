using System;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Controls;
using MetroFramework.Forms;
using OpenChatter2._0.Core;
using OpenChatter2._0.UI;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0
{
    public class settings : MetroForm
    {
        private static readonly int[] ContextSizes = { 4096, 8192, 16384, 32768 };

        private readonly AppSettings model;
        private MetroTextBox txtID, txtAPIKey, txtModels, txtServer;
        private MetroComboBox cmbContext, cmbThreads;
        private MetroToggle tglGpu, tglThink;
        private Label testResult;
        private MetroButton testButton;

        public settings(AppSettings model)
        {
            this.model = model;
            BuildUi();
            Scale(ScaleSize);
            UiKit.ApplyTheme(this);
            UiKit.FadeIn(this);
        }

        private void BuildUi()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Pengaturan";
            ClientSize = new Size(620, 590);
            Resizable = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ShadowType = MetroFormShadowType.AeroShadow;

            Section("Pencarian web (Google Programmable Search Engine)", 64);
            txtID = Field("PSE ID (CX)", model.GoogleCX, 96, 436);
            txtAPIKey = Field("API Key", model.GoogleAPIKey, 132, 436);
            txtAPIKey.PasswordChar = '●';

            testButton = UiKit.Button("Tes pencarian", 120, TestSearch);
            testButton.Location = new Point(164, 168);
            testResult = UiKit.Label("", 8.5f, UiKit.Muted);
            testResult.AutoSize = false;
            testResult.SetBounds(294, 168, 306, 34);

            var warning = UiKit.Label(
                "Perhatian: Google menghentikan Custom Search JSON API pada 1 Januari 2027.", 8.5f, Color.Orange);
            warning.Location = new Point(20, 208);

            Section("Engine llama.cpp", 236);
            AddLabel("Akselerasi GPU (Vulkan)", 270);
            tglGpu = Toggle(270, model.UseGpu);
            AddLabel("Mode berpikir (lebih lambat)", 304);
            tglThink = Toggle(304, model.EnableThinking);

            AddLabel("Ukuran konteks", 340);
            cmbContext = new MetroComboBox { Bounds = new Rectangle(190, 336, 120, 29) };
            foreach (int size in ContextSizes)
                cmbContext.Items.Add(size);
            if (!cmbContext.Items.Contains(model.ContextSize))
                cmbContext.Items.Add(model.ContextSize);
            cmbContext.SelectedItem = model.ContextSize;

            AddLabel("Thread CPU", 378);
            cmbThreads = new MetroComboBox { Bounds = new Rectangle(190, 374, 120, 29) };
            for (int i = 1; i <= Environment.ProcessorCount; i++)
                cmbThreads.Items.Add(i);
            cmbThreads.SelectedItem = Math.Max(1, Math.Min(Environment.ProcessorCount, model.Threads));

            txtModels = Field("Folder model", model.EffectiveModelsFolder, 418, 320);
            var browseModels = UiKit.Button("Pilih...", 82, (s, e) =>
            {
                using (var dialog = new FolderBrowserDialog { SelectedPath = txtModels.Text })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        txtModels.Text = dialog.SelectedPath;
            });
            browseModels.SetBounds(518, 418, 82, 28);

            txtServer = Field("llama-server.exe (opsional)", model.CustomServerPath, 454, 320);
            var browseServer = UiKit.Button("Pilih...", 82, (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Filter = "llama-server.exe|llama-server.exe" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        txtServer.Text = dialog.FileName;
            });
            browseServer.SetBounds(518, 454, 82, 28);

            var hint = UiKit.Label("Kosongkan path engine untuk memakai versi bawaan " + LlamaEngine.Build + ".",
                8.5f, UiKit.Muted);
            hint.Location = new Point(20, 492);

            var save = UiKit.Button("Simpan", 120, (s, e) => Apply());
            save.SetBounds(350, 534, 120, 34);
            save.Highlight = true;
            var cancel = UiKit.Button("Batal", 120, (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            cancel.SetBounds(480, 534, 120, 34);

            Controls.AddRange(new Control[]
            {
                testButton, testResult, warning, tglGpu, tglThink, cmbContext, cmbThreads,
                browseModels, browseServer, hint, save, cancel
            });
        }

        private MetroToggle Toggle(int y, bool value)
        {
            // Teks On/Off bawaan MetroToggle terpotong pada DPI tinggi, jadi pakai label sendiri.
            var toggle = new MetroToggle
            {
                Bounds = new Rectangle(190, y, 56, 20),
                DisplayStatus = false,
                Checked = value
            };
            var state = UiKit.Label(value ? "Aktif" : "Mati", 9f, UiKit.Muted);
            state.Location = new Point(254, y + 2);
            toggle.CheckedChanged += (s, e) => state.Text = toggle.Checked ? "Aktif" : "Mati";
            Controls.Add(state);
            return toggle;
        }

        private void Section(string text, int y)
        {
            var label = UiKit.Label(text, 11f, UiKit.Teal, FontStyle.Bold);
            label.Location = new Point(18, y);
            Controls.Add(label);
        }

        private void AddLabel(string text, int y)
        {
            var label = UiKit.Label(text, 9f, UiKit.Text);
            label.Location = new Point(20, y + 2);
            Controls.Add(label);
        }

        private MetroTextBox Field(string caption, string value, int y, int width)
        {
            AddLabel(caption, y + 3);
            // Semua field diakhiri dengan tepi kanan yang sejajar, kecuali yang punya tombol "Pilih...".
            var box = new MetroTextBox { Bounds = new Rectangle(600 - width - (width < 400 ? 90 : 0), y, width, 28) };
            box.Text = value ?? "";
            Controls.Add(box);
            return box;
        }

        private async void TestSearch(object sender, EventArgs e)
        {
            if (txtAPIKey.Text.Trim().Length == 0 || txtID.Text.Trim().Length == 0)
            {
                testResult.ForeColor = Color.Tomato;
                testResult.Text = "Isi CX dan API Key dulu.";
                return;
            }
            testButton.Enabled = false;
            testResult.ForeColor = UiKit.Muted;
            testResult.Text = "Menguji...";
            try
            {
                var results = await GoogleSearch.SearchAsync("llama.cpp", txtAPIKey.Text, txtID.Text,
                    CancellationToken.None);
                if (IsDisposed)
                    return;
                testResult.ForeColor = results.Count > 0 ? Color.LimeGreen : Color.Orange;
                testResult.Text = results.Count > 0
                    ? "Berhasil: " + results.Count + " hasil."
                    : "Terhubung, tapi 0 hasil. Cek konfigurasi situs PSE.";
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException ||
                                       ex is Newtonsoft.Json.JsonException)
            {
                if (IsDisposed)
                    return;
                testResult.ForeColor = Color.Tomato;
                testResult.Text = ex is HttpRequestException ? "Gagal terhubung ke Google." : ex.Message;
                new ToolTip().SetToolTip(testResult, testResult.Text);
            }
            testButton.Enabled = true;
        }

        private void Apply()
        {
            string server = txtServer.Text.Trim().Trim('"');
            if (server.Length > 0 && !File.Exists(server))
            {
                MetroDialog.Show(this, "File llama-server.exe tidak ditemukan.", "Pengaturan",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string folder = txtModels.Text.Trim();
            model.GoogleCX = txtID.Text.Trim();
            model.GoogleAPIKey = txtAPIKey.Text.Trim();
            model.UseGpu = tglGpu.Checked;
            model.EnableThinking = tglThink.Checked;
            model.ContextSize = (int)cmbContext.SelectedItem;
            model.Threads = (int)cmbThreads.SelectedItem;
            model.ModelsFolder = folder == AppPaths.DefaultModelsDir ? "" : folder;
            model.CustomServerPath = server;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
