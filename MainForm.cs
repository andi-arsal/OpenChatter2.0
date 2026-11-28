using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Animation;
using MetroFramework.Controls;
using MetroFramework.Forms;
using OpenChatter2._0.Core;
using OpenChatter2._0.UI;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0
{
    public class MainForm : MetroForm
    {
        private const int Side = 18;
        private const int ComposerHeight = 76;
        private const int PreviewHeight = 92;

        private readonly LlamaEngine engine = new LlamaEngine();
        private readonly ChatService chat;
        private readonly List<ChatMessage> history = ChatHistory.Load();
        private readonly ToolTip tips = new ToolTip();

        private AppSettings settings = AppSettings.Load();
        private CancellationTokenSource generation;
        private CancellationTokenSource loading;
        private bool fillingModels;
        private bool busy;
        private string pendingImage;

        private Panel topBar, composer, previewPanel, inputHost;
        private MetroComboBox modelCombo, searchCombo;
        private MetroButton newChatButton, modelsButton, reloadButton, settingsButton, aboutButton, imageButton, sendButton;
        private MetroProgressSpinner spinner;
        private MetroProgressBar loadingBar;
        private StatusDot statusDot;
        private Label statusLabel;
        private PictureBox previewImage;
        private TextBox input;
        private ChatView chatView;

        public MainForm()
        {
            chat = new ChatService(engine, () => settings);
            BuildUi();
            UiKit.ApplyTheme(this);
            UiKit.FadeIn(this);
            engine.Crashed += () =>
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() => SetStatus("Engine berhenti, klik Muat ulang", Color.Tomato, false)));
            };
        }

        // ------------------------------------------------------------------ UI

        private void BuildUi()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Open Chatter 2.0";
            // Jangan sampai lebih besar dari layar (1080p pada 150% hanya muat sekitar 1280x680).
            var screen = Screen.PrimaryScreen.WorkingArea.Size;
            Size = new Size(Math.Min(S(1040), screen.Width * 94 / 100), Math.Min(S(720), screen.Height * 94 / 100));
            MinimumSize = new Size(Math.Min(S(860), screen.Width), Math.Min(S(560), screen.Height));
            Padding = new Padding(S(20), S(60), S(20), S(20));
            StartPosition = FormStartPosition.CenterScreen;
            ShadowType = MetroFormShadowType.AeroShadow;

            topBar = new Panel { BackColor = UiKit.Back };
            newChatButton = UiKit.Button("+  Chat baru", 100, (s, e) => NewChat());
            modelCombo = new MetroComboBox { Width = 260, FontSize = MetroComboBoxSize.Small };
            modelCombo.SelectedIndexChanged += async (s, e) =>
            {
                if (!fillingModels)
                    await LoadSelectedModelAsync();
            };
            reloadButton = UiKit.Button("↻", 32, async (s, e) => await ReloadModelsAsync());
            modelsButton = UiKit.Button("Model Manager", 112, async (s, e) => await OpenModelManagerAsync());
            spinner = new MetroProgressSpinner { Size = new Size(22, 22), Speed = 1.5f, Value = 65, Visible = false, UseSelectable = false };
            statusDot = new StatusDot();
            statusLabel = UiKit.Label("Offline", 9f, Color.Tomato, FontStyle.Bold);
            statusLabel.AutoSize = false;
            statusLabel.AutoEllipsis = true;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            settingsButton = UiKit.Button("Pengaturan", 90, async (s, e) => await OpenSettingsAsync());
            aboutButton = UiKit.Button("Tentang", 70, (s, e) =>
            {
                using (var about = new Form2_About())
                    about.ShowDialog(this);
            });
            topBar.Controls.AddRange(new Control[]
            {
                newChatButton, modelCombo, reloadButton, modelsButton, spinner, statusDot, statusLabel,
                settingsButton, aboutButton
            });
            tips.SetToolTip(reloadButton, "Muat ulang daftar model dan engine");

            loadingBar = new MetroProgressBar
            {
                ProgressBarStyle = ProgressBarStyle.Marquee,
                Visible = false,
                Height = 4,
                HideProgressText = true
            };

            chatView = new ChatView();

            previewPanel = new Panel { BackColor = UiKit.Back, Height = 0, Visible = false };
            previewImage = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(0, 6, 110, 80), BackColor = UiKit.Surface };
            var removeImage = UiKit.Button("✕", 30, (s, e) => SetPendingImage(null));
            removeImage.Location = new Point(118, 6);
            previewPanel.Controls.Add(previewImage);
            previewPanel.Controls.Add(removeImage);

            composer = new Panel { BackColor = UiKit.Back };
            imageButton = UiKit.Button("Gambar", 70, (s, e) => PickImage());
            searchCombo = new MetroComboBox { Width = 118, FontSize = MetroComboBoxSize.Small };
            searchCombo.Items.AddRange(new object[] { "Web: Otomatis", "Web: Selalu", "Web: Mati" });
            searchCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)settings.SearchMode));
            searchCombo.SelectedIndexChanged += (s, e) =>
            {
                settings.SearchMode = (WebSearchMode)searchCombo.SelectedIndex;
                SaveSettings();
            };
            tips.SetToolTip(searchCombo, "Otomatis: mencari hanya jika butuh info terbaru. Query dikirim ke Google.");

            inputHost = new Panel { BackColor = UiKit.Surface, Padding = new Padding(10, 8, 6, 6) };
            input = new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                Dock = DockStyle.Fill,
                BackColor = UiKit.Surface,
                ForeColor = UiKit.Text,
                Font = new Font("Segoe UI", 10.5f),
                ScrollBars = ScrollBars.None
            };
            input.TextChanged += (s, e) => { UpdateSendButton(); LayoutUi(); };
            input.KeyDown += InputKeyDown;
            inputHost.Controls.Add(input);

            sendButton = UiKit.Button("Kirim", 84, async (s, e) => await SendOrStopAsync());
            sendButton.Highlight = true;
            composer.Controls.AddRange(new Control[] { imageButton, searchCombo, inputHost, sendButton });

            // Ukuran tombol dan kontrol di dalam panel diskalakan sekali di sini;
            // posisinya diatur LayoutUi.
            topBar.Scale(ScaleSize);
            composer.Scale(ScaleSize);
            previewPanel.Scale(ScaleSize);
            loadingBar.Height = S(4);

            Controls.Add(chatView);
            Controls.Add(topBar);
            Controls.Add(loadingBar);
            Controls.Add(previewPanel);
            Controls.Add(composer);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutUi();
        }

        private void LayoutUi()
        {
            if (composer == null)
                return;
            int side = S(Side);
            int width = ClientSize.Width - side * 2;

            topBar.SetBounds(side, S(62), width, S(36));
            int x = 0;
            foreach (var control in new Control[] { newChatButton, modelCombo, reloadButton, modelsButton })
            {
                control.Location = new Point(x, S(3));
                x += control.Width + S(6);
            }
            aboutButton.Location = new Point(width - aboutButton.Width, S(3));
            settingsButton.Location = new Point(aboutButton.Left - settingsButton.Width - S(6), S(3));
            spinner.Location = new Point(x + S(4), S(7));
            statusDot.Location = new Point(x + S(4), S(7));
            statusLabel.SetBounds(x + S(30), S(6), Math.Max(0, settingsButton.Left - x - S(36)), S(24));
            loadingBar.SetBounds(side, S(101), width, S(4));

            // Kotak input membesar mengikuti jumlah baris.
            int lines = input.GetLineFromCharIndex(input.TextLength) + 1;
            int wanted = lines * input.Font.Height + S(20);
            int boxHeight = Math.Max(S(40), Math.Min(S(150), wanted));
            var bars = wanted > S(150) ? ScrollBars.Vertical : ScrollBars.None;
            if (input.ScrollBars != bars)
                input.ScrollBars = bars;
            int composerHeight = S(ComposerHeight - 40) + boxHeight;

            composer.SetBounds(side, ClientSize.Height - composerHeight - S(6), width, composerHeight);
            int bottom = composerHeight - S(18);
            imageButton.SetBounds(0, bottom - S(34), S(70), S(34));
            searchCombo.Location = new Point(S(76), bottom - S(32));
            sendButton.SetBounds(width - S(84), bottom - S(40), S(84), S(40));
            inputHost.SetBounds(S(200), bottom - boxHeight, Math.Max(S(100), width - S(292)), boxHeight);

            previewPanel.SetBounds(side + S(200), composer.Top - previewPanel.Height, width - S(200), previewPanel.Height);
            int chatTop = S(110);
            int chatBottom = previewPanel.Visible ? previewPanel.Top : composer.Top;
            chatView.SetBounds(side, chatTop, width, Math.Max(S(50), chatBottom - chatTop - S(4)));
        }

        private void SetStatus(string text, Color color, bool working)
        {
            statusLabel.Text = text;
            statusLabel.ForeColor = color;
            statusDot.DotColor = color;
            statusDot.Visible = !working;
            spinner.Visible = working;
            loadingBar.Visible = working;
            tips.SetToolTip(statusLabel, text);
        }

        private void UpdateSendButton()
        {
            sendButton.Text = busy ? "Stop" : "Kirim";
            sendButton.Enabled = busy || (engine.IsReady && loading == null &&
                                          (input.Text.Trim().Length > 0 || pendingImage != null));
        }

        private void SetBusy(bool value)
        {
            busy = value;
            newChatButton.Enabled = modelCombo.Enabled = reloadButton.Enabled =
                modelsButton.Enabled = settingsButton.Enabled = !value;
            UpdateSendButton();
        }

        private DialogResult Ask(string message, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return MetroDialog.Show(this, message, "Open Chatter", buttons, icon);
        }

        private void SaveSettings()
        {
            try { settings.Save(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Gagal menyimpan pengaturan: " + ex.Message, Color.Orange, false);
            }
        }

        // ------------------------------------------------------------------ siklus hidup

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Style = UiKit.Accent;
            LayoutUi();
            foreach (var message in history)
                ShowMessage(message, false);
            UpdateSendButton();
            input.Focus();

            if (await EnsureEngineAsync())
            {
                await ReloadModelsAsync();
                if (modelCombo.Items.Count == 0)
                    await OpenModelManagerAsync();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel)
                return;
            generation?.Cancel();
            loading?.Cancel();
            engine.Dispose();
        }

        private async Task<bool> EnsureEngineAsync()
        {
            if (File.Exists(LlamaEngine.ResolveServerPath(settings)))
                return true;
            if (!string.IsNullOrWhiteSpace(settings.CustomServerPath))
            {
                SetStatus("Path llama-server tidak valid", Color.Tomato, false);
                return false;
            }
            if (Ask("Engine llama.cpp (" + LlamaEngine.Build + ", Vulkan, ±38 MB) belum terpasang.\n" +
                    "Unduh sekarang dari GitHub?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                SetStatus("Engine belum terpasang, klik ↻", Color.Tomato, false);
                return false;
            }

            loading = new CancellationTokenSource();
            SetBusy(true);
            sendButton.Enabled = false;
            try
            {
                SetStatus("Mengunduh engine...", Color.Gold, true);
                var progress = new Progress<DownloadProgress>(p =>
                {
                    if (loading != null)
                        statusLabel.Text = p.Status + (p.Total > 1 ? "  " + p.Percent + "%" : "");
                });
                await LlamaEngine.InstallAsync(progress, loading.Token);
                SetStatus("Engine terpasang", Color.Gold, false);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (IsDisposed)
                    return false;
                SetStatus("Gagal memasang engine", Color.Tomato, false);
                Ask("Gagal mengunduh engine:\n" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                loading = null;
                if (!IsDisposed)
                    SetBusy(false);
            }
        }

        private async Task ReloadModelsAsync()
        {
            if (!await EnsureEngineAsync())
                return;

            List<LocalModel> models;
            try { models = ModelCatalog.ScanLocal(settings.EffectiveModelsFolder); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Folder model tidak bisa dibaca: " + ex.Message, Color.Tomato, false);
                return;
            }

            fillingModels = true;
            modelCombo.Items.Clear();
            foreach (var model in models)
                modelCombo.Items.Add(model);
            int index = models.FindIndex(m => m.Path == settings.LastModel);
            modelCombo.SelectedIndex = models.Count == 0 ? -1 : Math.Max(0, index);
            fillingModels = false;

            if (models.Count == 0)
            {
                engine.Stop();
                SetStatus("Belum ada model", Color.Tomato, false);
                UpdateSendButton();
                return;
            }
            await LoadSelectedModelAsync();
        }

        private async Task LoadSelectedModelAsync()
        {
            var model = modelCombo.SelectedItem as LocalModel;
            if (model == null || loading != null)
                return;

            loading = new CancellationTokenSource();
            var token = loading.Token;
            SetBusy(true);
            sendButton.Enabled = false;
            SetStatus("Memuat " + model.Name + "...", Color.Gold, true);
            try
            {
                await engine.StartAsync(model, settings, token);
                settings.LastModel = model.Path;
                SaveSettings();
                SetStatus("Siap" + (engine.HasVision ? " • vision" : "") + (settings.UseGpu ? " • GPU" : " • CPU"),
                    Color.FromArgb(57, 255, 20), false);
                if (model.MmProjPath != null && !engine.HasVision)
                    UiKit.Toast("Open Chatter", "Model dimuat tanpa dukungan gambar (mmproj gagal dimuat).");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    SetStatus("Gagal memuat model", Color.Tomato, false);
                    Ask(ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                loading = null;
                if (!IsDisposed)
                {
                    SetBusy(false);
                    input.Focus();
                }
            }
        }

        private async Task OpenModelManagerAsync()
        {
            string chosen;
            using (var manager = new ModelManagerForm(settings, engine))
            {
                manager.ShowDialog(this);
                chosen = manager.SelectedModelPath;
            }
            if (chosen != null)
            {
                settings.LastModel = chosen;
                SaveSettings();
            }
            var current = engine.Model?.Path;
            if (chosen != null || current == null || !File.Exists(current))
                await ReloadModelsAsync();
            else
                RefreshModelList(current);
        }

        private void RefreshModelList(string selectedPath)
        {
            var models = ModelCatalog.ScanLocal(settings.EffectiveModelsFolder);
            fillingModels = true;
            modelCombo.Items.Clear();
            foreach (var model in models)
                modelCombo.Items.Add(model);
            modelCombo.SelectedIndex = models.FindIndex(m => m.Path == selectedPath);
            fillingModels = false;
        }

        private async Task OpenSettingsAsync()
        {
            string before = EngineSignature();
            using (var dialog = new settings(settings))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
            }
            SaveSettings();
            if (before != EngineSignature() || !engine.IsReady)
                await ReloadModelsAsync();
        }

        private string EngineSignature()
        {
            return string.Join("|", settings.UseGpu, settings.ContextSize, settings.Threads,
                settings.EffectiveModelsFolder, settings.CustomServerPath);
        }

        // ------------------------------------------------------------------ chat

        private MessageBubble ShowMessage(ChatMessage message, bool animate)
        {
            var bubble = chatView.Add(message.Role == "user", animate);
            if (message.Image != null)
            {
                var image = DecodeImage(message.Image);
                if (image != null)
                    bubble.SetImage(image);
            }
            bubble.SetMarkdown(message.Content);
            return bubble;
        }

        private void NewChat()
        {
            if (history.Count == 0)
                return;
            if (Ask("Hapus data chat?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            history.Clear();
            ChatHistory.Save(history);
            chatView.Clear();
        }

        private async void InputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.A)
            {
                input.SelectAll();
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.KeyCode == Keys.V && Clipboard.ContainsImage())
            {
                e.SuppressKeyPress = true;
                using (var image = Clipboard.GetImage())
                {
                    if (image != null)
                        SetPendingImage(EncodeImage(image));
                }
            }
            else if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                if (!busy && sendButton.Enabled)
                    await SendOrStopAsync();
            }
        }

        private async Task SendOrStopAsync()
        {
            if (busy)
            {
                generation?.Cancel();
                return;
            }
            string text = input.Text.Trim();
            if (!engine.IsReady || (text.Length == 0 && pendingImage == null))
                return;
            if (pendingImage != null && !engine.HasVision &&
                Ask("Model ini tidak bisa membaca gambar. Kirim teksnya saja?\n(Pilih model berlabel [vision].)",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            if (!engine.HasVision && text.Length == 0)
                return;

            var question = new ChatMessage("user", text, engine.HasVision ? pendingImage : null);
            history.Add(question);
            ShowMessage(question, true);
            input.Clear();
            SetPendingImage(null);

            var bubble = chatView.Add(false, true);
            bubble.SetTyping(true);

            var answer = new StringBuilder();
            var output = new BubbleOutput(bubble);
            generation = new CancellationTokenSource();
            SetBusy(true);
            string error = null;
            bool stopped = false;
            try
            {
                await chat.AnswerAsync(history, settings.SearchMode, output, answer, generation.Token);
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException ||
                                       ex is IOException || ex is Newtonsoft.Json.JsonException)
            {
                Trace.WriteLine(ex);
                error = ex is HttpRequestException || ex is IOException
                    ? "Koneksi ke engine llama.cpp terputus. Klik ↻ untuk memuat ulang."
                    : ex.Message;
            }
            finally
            {
                output.Dispose();
                generation.Dispose();
                generation = null;
            }
            if (IsDisposed)
                return;

            string final = answer.ToString().Trim();
            if (final.Length > 0)
                history.Add(new ChatMessage("assistant", final));
            else
                history.Remove(question); // jaga urutan user/assistant tetap berselang-seling

            string shown = final;
            if (stopped)
                shown += "\n\n*(dihentikan)*";
            if (error != null)
                shown += "\n\n> ⚠ " + error;
            if (shown.Trim().Length == 0)
                shown = "> Model tidak memberikan jawaban. Coba lagi.";
            bubble.SetMarkdown(shown.Trim());
            ChatHistory.Save(history);
            SetBusy(false);
            input.Focus();
        }

        /// <summary>Membatasi render ulang saat streaming agar UI tetap lancar.</summary>
        private sealed class BubbleOutput : IChatOutput, IDisposable
        {
            private readonly MessageBubble bubble;
            private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 90 };
            private string pending;

            public BubbleOutput(MessageBubble bubble)
            {
                this.bubble = bubble;
                timer.Tick += (s, e) => Flush();
                timer.Start();
            }

            public void Status(string text)
            {
                pending = null;
                bubble.SetStatus(text);
            }

            public void Update(string markdown)
            {
                pending = markdown;
            }

            private void Flush()
            {
                if (pending == null || bubble.IsDisposed)
                    return;
                string text = pending;
                pending = null;
                bubble.SetMarkdown(text);
            }

            public void Dispose()
            {
                timer.Dispose();
            }
        }

        // ------------------------------------------------------------------ gambar

        private void PickImage()
        {
            using (var dialog = new OpenFileDialog { Filter = "Gambar|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    using (var image = Image.FromFile(dialog.FileName))
                        SetPendingImage(EncodeImage(image));
                }
                catch (Exception ex) when (ex is OutOfMemoryException || ex is IOException || ex is ArgumentException)
                {
                    Ask("File gambar tidak bisa dibuka.", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void SetPendingImage(string dataUri)
        {
            bool wasVisible = pendingImage != null;
            pendingImage = dataUri;
            previewImage.Image?.Dispose();
            previewImage.Image = dataUri == null ? null : DecodeImage(dataUri);
            UpdateSendButton();

            if (dataUri == null)
            {
                previewPanel.Visible = false;
                previewPanel.Height = 0;
                LayoutUi();
            }
            else if (!wasVisible)
            {
                previewPanel.Visible = true;
                previewPanel.Height = S(PreviewHeight);
                LayoutUi();
                // Pratinjau meluncur dari bawah dengan animasi MetroFramework.
                var destination = previewPanel.Location;
                previewPanel.Location = new Point(destination.X, destination.Y + S(40));
                composer.BringToFront();
                new MoveAnimation().Start(previewPanel, destination, TransitionType.EaseOutExpo, 18);
            }
        }

        /// <summary>Perkecil ke maksimal 1280 px supaya hemat konteks dan memori.</summary>
        private static string EncodeImage(Image source)
        {
            float scale = Math.Min(1f, 1280f / Math.Max(source.Width, source.Height));
            using (var bitmap = new Bitmap(Math.Max(1, (int)(source.Width * scale)),
                Math.Max(1, (int)(source.Height * scale))))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source, 0, 0, bitmap.Width, bitmap.Height);
                }
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Jpeg);
                    return "data:image/jpeg;base64," + Convert.ToBase64String(stream.ToArray());
                }
            }
        }

        private static Image DecodeImage(string dataUri)
        {
            try
            {
                var bytes = Convert.FromBase64String(dataUri.Substring(dataUri.IndexOf(',') + 1));
                using (var stream = new MemoryStream(bytes))
                using (var image = Image.FromStream(stream))
                    return new Bitmap(image);
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                return null;
            }
        }
    }
}
