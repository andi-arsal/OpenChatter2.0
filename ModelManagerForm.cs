using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Controls;
using MetroFramework.Forms;
using OpenChatter2._0.Core;
using OpenChatter2._0.UI;
using static OpenChatter2._0.UI.Dpi;

namespace OpenChatter2._0
{
    /// <summary>Unduh model GGUF dari Hugging Face dan kelola model lokal.</summary>
    public class ModelManagerForm : MetroForm
    {
        private const int ContentWidth = 780;

        private readonly AppSettings settings;
        private readonly LlamaEngine engine;
        private CancellationTokenSource download;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

        private MetroTabControl tabs;
        private ListBox repoList, fileList, localList;
        private MetroTextBox searchBox;
        private MetroButton searchButton, downloadFileButton, cancelButton;
        private MetroProgressBar progressBar;
        private Label progressLabel, searchStatus;
        private readonly List<MetroButton> downloadButtons = new List<MetroButton>();
        private List<HfFile> repoFiles = new List<HfFile>();
        private string currentRepo;

        public string SelectedModelPath { get; private set; }

        public ModelManagerForm(AppSettings settings, LlamaEngine engine)
        {
            this.settings = settings;
            this.engine = engine;
            BuildUi();
            Scale(ScaleSize);
            UiKit.ApplyTheme(this);
            UiKit.FadeIn(this);
            RefreshLocal();
        }

        private void BuildUi()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Model Manager";
            ClientSize = new Size(ContentWidth + 40, 600);
            Resizable = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ShadowType = MetroFormShadowType.AeroShadow;

            tabs = new MetroTabControl { Bounds = new Rectangle(20, 62, ContentWidth, 462) };
            tabs.TabPages.Add(BuildRecommendedTab());
            tabs.TabPages.Add(BuildSearchTab());
            tabs.TabPages.Add(BuildLocalTab());
            tabs.SelectedIndex = 0;

            progressLabel = UiKit.Label("", 9f, UiKit.Muted);
            progressLabel.AutoSize = false;
            progressLabel.AutoEllipsis = true;
            progressLabel.SetBounds(20, 534, ContentWidth, 22);
            progressBar = new MetroProgressBar { Bounds = new Rectangle(20, 560, ContentWidth - 110, 22), Visible = false };
            cancelButton = UiKit.Button("Batal", 100, (s, e) => download?.Cancel());
            cancelButton.SetBounds(20 + ContentWidth - 100, 558, 100, 26);
            cancelButton.Visible = false;

            Controls.AddRange(new Control[] { tabs, progressLabel, progressBar, cancelButton });
        }

        private MetroTabPage NewPage(string title)
        {
            return new MetroTabPage { Text = title, Theme = MetroThemeStyle.Dark, UseCustomBackColor = true, BackColor = UiKit.Back };
        }

        private MetroTabPage BuildRecommendedTab()
        {
            var page = NewPage("Rekomendasi");
            var info = UiKit.Label(DeviceInfo(), 9f, UiKit.Teal);
            info.Location = new Point(4, 10);
            page.Controls.Add(info);

            int y = 38;
            foreach (var model in ModelCatalog.Recommended)
            {
                var card = new Panel { BackColor = UiKit.Surface, Bounds = new Rectangle(2, y, ContentWidth - 16, 82) };
                var name = UiKit.Label(model.Name, 11.5f, UiKit.Text, FontStyle.Bold);
                name.Location = new Point(14, 8);
                var description = UiKit.Label(model.Description, 9f, UiKit.Text);
                description.Location = new Point(15, 34);
                var detail = UiKit.Label(model.Repo + "  •  " + model.File + "  •  ±" +
                                         model.DownloadGb.ToString("0.0") + " GB", 8.25f, UiKit.Muted);
                detail.Location = new Point(15, 57);

                var selected = model;
                var button = UiKit.Button("Unduh", 110, async (s, e) =>
                    await DownloadAsync(selected.Repo, selected.File, selected.MmProj));
                button.SetBounds(card.Width - 124, 24, 110, 34);
                button.Highlight = true;
                downloadButtons.Add(button);

                card.Controls.AddRange(new Control[] { button, name, description, detail });
                page.Controls.Add(card);
                y += 92;
            }
            return page;
        }

        private MetroTabPage BuildSearchTab()
        {
            var page = NewPage("Cari di Hugging Face");
            searchBox = new MetroTextBox { Bounds = new Rectangle(2, 12, ContentWidth - 140, 28) };
            searchButton = UiKit.Button("Cari", 110, async (s, e) => await SearchAsync());
            searchButton.SetBounds(ContentWidth - 126, 12, 110, 28);
            searchBox.KeyDown += async (s, e) =>
            {
                if (e.KeyCode != Keys.Enter)
                    return;
                e.SuppressKeyPress = true;
                await SearchAsync();
            };

            searchStatus = UiKit.Label("Ketik kata kunci (mis. qwen gguf) atau repo lengkap pemilik/nama.", 9f, UiKit.Muted);
            searchStatus.AutoSize = false;
            searchStatus.AutoEllipsis = true;
            searchStatus.SetBounds(2, 48, ContentWidth - 16, 20);

            repoList = NewList(new Rectangle(2, 74, 370, 300));
            repoList.SelectedIndexChanged += async (s, e) =>
            {
                if (repoList.SelectedItem != null)
                    await ShowFilesAsync((string)repoList.SelectedItem);
            };
            fileList = NewList(new Rectangle(382, 74, ContentWidth - 398, 300));

            downloadFileButton = UiKit.Button("Unduh file terpilih", 180, async (s, e) =>
            {
                int index = fileList.SelectedIndex;
                if (index < 0 || currentRepo == null)
                    return;
                var projector = repoFiles
                    .Where(f => Path.GetFileName(f.Path).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Path.IndexOf("F16", StringComparison.OrdinalIgnoreCase) >= 0)
                    .FirstOrDefault();
                await DownloadAsync(currentRepo, Models()[index].Path, projector?.Path);
            });
            downloadFileButton.SetBounds(ContentWidth - 196, 382, 180, 30);
            downloadFileButton.Highlight = true;
            downloadButtons.Add(downloadFileButton);

            var hint = UiKit.Label("Untuk RAM 16 GB: pilih Q4_K_M dengan ukuran di bawah ±6 GB.", 9f, UiKit.Muted);
            hint.Location = new Point(2, 388);

            page.Controls.AddRange(new Control[]
            {
                searchBox, searchButton, searchStatus, repoList, fileList, downloadFileButton, hint
            });
            return page;
        }

        private MetroTabPage BuildLocalTab()
        {
            var page = NewPage("Model lokal");
            localList = NewList(new Rectangle(2, 12, ContentWidth - 16, 360));
            localList.DoubleClick += (s, e) => UseSelected();

            var use = UiKit.Button("Gunakan", 120, (s, e) => UseSelected());
            use.SetBounds(2, 382, 120, 30);
            use.Highlight = true;
            var delete = UiKit.Button("Hapus", 100, (s, e) => DeleteSelected());
            delete.SetBounds(130, 382, 100, 30);
            var open = UiKit.Button("Buka folder model", 150, (s, e) =>
            {
                Directory.CreateDirectory(settings.EffectiveModelsFolder);
                Process.Start("explorer.exe", "\"" + settings.EffectiveModelsFolder + "\"");
            });
            open.SetBounds(238, 382, 150, 30);
            var refresh = UiKit.Button("Segarkan", 100, (s, e) => RefreshLocal());
            refresh.SetBounds(396, 382, 100, 30);

            page.Controls.AddRange(new Control[] { localList, use, delete, open, refresh });
            return page;
        }

        private static ListBox NewList(Rectangle bounds)
        {
            return new ListBox
            {
                Bounds = bounds,
                BackColor = UiKit.Surface,
                ForeColor = UiKit.Text,
                BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.5f),
                IntegralHeight = false,
                HorizontalScrollbar = true
            };
        }

        private List<HfFile> Models()
        {
            return repoFiles
                .Where(f => Path.GetFileName(f.Path).IndexOf("mmproj", StringComparison.OrdinalIgnoreCase) < 0)
                .ToList();
        }

        private async Task SearchAsync()
        {
            string query = searchBox.Text.Trim();
            if (query.Length == 0)
                return;
            repoList.Items.Clear();
            fileList.Items.Clear();
            repoFiles.Clear();
            currentRepo = null;
            if (HuggingFace.IsRepoId(query))
            {
                repoList.Items.Add(query);
                repoList.SelectedIndex = 0;
                return;
            }
            searchStatus.Text = "Mencari...";
            searchButton.Enabled = false;
            try
            {
                var repos = await HuggingFace.SearchAsync(query, lifetime.Token);
                foreach (var repo in repos)
                    repoList.Items.Add(repo);
                searchStatus.Text = repos.Count + " repo ditemukan (diurutkan dari paling banyak diunduh).";
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    searchStatus.Text = "Gagal mencari: " + ex.Message;
            }
            finally
            {
                if (!IsDisposed)
                    searchButton.Enabled = true;
            }
        }

        private async Task ShowFilesAsync(string repo)
        {
            currentRepo = repo;
            fileList.Items.Clear();
            repoFiles = new List<HfFile>();
            searchStatus.Text = "Mengambil daftar file " + repo + "...";
            try
            {
                var files = await HuggingFace.ListGgufAsync(repo, lifetime.Token);
                if (IsDisposed || currentRepo != repo)
                    return;
                repoFiles = files;
                foreach (var file in Models())
                    fileList.Items.Add((file.Size / 1073741824.0).ToString("0.00") + " GB   " + file.Path);
                searchStatus.Text = repo + ": " + fileList.Items.Count + " file GGUF.";
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    searchStatus.Text = "Gagal membaca repo: " + ex.Message;
            }
        }

        private async Task DownloadAsync(string repo, string file, string mmproj)
        {
            if (download != null)
                return;
            download = new CancellationTokenSource();
            SetDownloading(true);
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (IsDisposed || download == null)
                    return;
                progressBar.Value = p.Percent;
                progressLabel.Text = p.Status + (p.Total > 1
                    ? string.Format("  •  {0:0.00} / {1:0.00} GB  •  {2:0.0} MB/s",
                        p.Received / 1073741824.0, p.Total / 1073741824.0, p.BytesPerSecond / 1048576.0)
                    : "");
            });
            try
            {
                string path = await HuggingFace.DownloadModelAsync(repo, file, mmproj,
                    settings.EffectiveModelsFolder, progress, download.Token);
                download = null;
                if (IsDisposed)
                    return;
                progressLabel.Text = "Selesai: " + Path.GetFileName(path);
                RefreshLocal();
                SelectedModelPath = path;
                UiKit.Toast("Unduhan selesai", Path.GetFileName(path) + " siap dipakai.");
                tabs.SelectedIndex = 2;
                SelectLocal(path);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed)
                    progressLabel.Text = "Unduhan dibatalkan. Bisa dilanjutkan dengan klik Unduh lagi.";
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    progressLabel.Text = "Gagal: " + ex.Message;
                    MetroDialog.Show(this, ex.Message, "Unduhan gagal", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            finally
            {
                download = null;
                if (!IsDisposed)
                    SetDownloading(false);
            }
        }

        private void SetDownloading(bool value)
        {
            progressBar.Visible = cancelButton.Visible = value;
            if (value)
                progressBar.Value = 0;
            foreach (var button in downloadButtons)
                button.Enabled = !value;
        }

        private void RefreshLocal()
        {
            localList.Items.Clear();
            try
            {
                foreach (var model in ModelCatalog.ScanLocal(settings.EffectiveModelsFolder))
                    localList.Items.Add(model);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                progressLabel.Text = ex.Message;
            }
        }

        private void SelectLocal(string path)
        {
            for (int i = 0; i < localList.Items.Count; i++)
                if (((LocalModel)localList.Items[i]).Path == path)
                    localList.SelectedIndex = i;
        }

        private void UseSelected()
        {
            var model = localList.SelectedItem as LocalModel;
            if (model == null)
                return;
            SelectedModelPath = model.Path;
            Close();
        }

        private void DeleteSelected()
        {
            var model = localList.SelectedItem as LocalModel;
            if (model == null || download != null)
                return;
            if (MetroDialog.Show(this, "Hapus file model ini dari disk?\n" + model.Path, "Hapus model",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            if (engine.Model != null && engine.Model.Path == model.Path)
                engine.Stop();
            try
            {
                // Hanya file yang dipilih; mmproj dan file lain di folder dibiarkan.
                File.Delete(model.Path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                progressLabel.Text = "Gagal menghapus: " + ex.Message;
            }
            if (SelectedModelPath == model.Path)
                SelectedModelPath = null;
            RefreshLocal();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (download != null)
            {
                if (MetroDialog.Show(this, "Unduhan masih berjalan. Batalkan dan tutup?", "Model Manager",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                download?.Cancel();
            }
            lifetime.Cancel();
            base.OnFormClosing(e);
        }

        [StructLayout(LayoutKind.Sequential)]
        private class MemoryStatus
        {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus status);

        private static string DeviceInfo()
        {
            var memory = new MemoryStatus();
            if (!GlobalMemoryStatusEx(memory))
                return "Rekomendasi untuk Ryzen 5 6600H + Radeon 660M, RAM 16 GB.";
            return string.Format("RAM untuk Windows: {0:0.0} GB  •  Bebas sekarang: {1:0.0} GB  •  " +
                                 "Butuh RAM ≈ ukuran unduhan + 1,5 GB",
                memory.TotalPhys / 1073741824.0, memory.AvailPhys / 1073741824.0);
        }
    }
}
