using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using OpenChatter2._0.Core;
using OpenChatter2._0.Host;
using static OpenChatter2._0.Host.MetroDpi;

namespace OpenChatter2._0
{
    /// <summary>
    /// Jendela berisi WebView2: menyajikan halaman dari dalam exe dan menjembatani pesannya.
    /// </summary>
    public class MainForm : Form
    {
        // Bilah judul memakai bingkai bawaan Windows (tombol minimize/maximize/close asli, termasuk
        // menu Snap Layouts Windows 11 di tombol maximize); DWM hanya mewarnainya gelap agar serasi.
        private const int DwmUseImmersiveDarkModeOld = 19;
        private const int DwmUseImmersiveDarkMode = 20;
        private const int DwmBorderColor = 34;
        private const int DwmCaptionColor = 35;
        private const int DwmTextColor = 36;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static int Colorref(int r, int g, int b) { return r | (g << 8) | (b << 16); }

        private void StyleTitleBar()
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(Handle, DwmUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(Handle, DwmUseImmersiveDarkModeOld, ref on, sizeof(int));
                // Windows 11 (build 22000+): warna judul sama dengan latar aplikasi. Di Windows 10 diabaikan.
                int caption = Colorref(17, 17, 17), text = Colorref(236, 236, 236), border = Colorref(63, 63, 63);
                DwmSetWindowAttribute(Handle, DwmCaptionColor, ref caption, sizeof(int));
                DwmSetWindowAttribute(Handle, DwmTextColor, ref text, sizeof(int));
                DwmSetWindowAttribute(Handle, DwmBorderColor, ref border, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StyleTitleBar();
        }

        // Alamat semu; semua permintaan dijawab dari resource di dalam exe, tanpa server lokal.
        private const string Origin = "https://openchatter.localhost/";

        private const string ContentSecurityPolicy =
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; " +
            "connect-src 'self' blob:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };

        private readonly WebView2 web = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(17, 17, 17)
        };

        private AppController controller;
        private bool pageReady;

        private static MessageBoxOptions ReadingOrder
        {
            get
            {
                return L.Current.RightToLeft
                    ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign
                    : 0;
            }
        }

        public MainForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Open Chatter 2.0";
            BackColor = Color.FromArgb(17, 17, 17);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (ArgumentException) { }

            var screen = Screen.PrimaryScreen.WorkingArea.Size;
            Size = new Size(Math.Min(S(1180), screen.Width * 94 / 100),
                            Math.Min(S(780), screen.Height * 94 / 100));
            MinimumSize = new Size(Math.Min(S(800), screen.Width), Math.Min(S(640), screen.Height));
            Controls.Add(web);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(
                    EmbeddedLibraries.ExtractWebView2Loader(AppPaths.Root));
                var environment = await CoreWebView2Environment.CreateAsync(
                    null, Path.Combine(AppPaths.Root, "WebView2"));
                await web.EnsureCoreWebView2Async(environment);
                controller = new AppController(this, Emit);
                Configure(web.CoreWebView2);
                web.CoreWebView2.Navigate(Origin + "index.html");
            }
            catch (WebView2RuntimeNotFoundException)
            {
                if (MessageBox.Show(this, L.T("dialog.webview2Missing"), Text, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, ReadingOrder) == DialogResult.Yes)
                    AppController.OpenWebLink("https://developer.microsoft.com/microsoft-edge/webview2/");
                Close();
            }
            catch (Exception ex)
            {
                // Tanpa WebView2 tidak ada tampilan sama sekali, jadi error ditunjukkan lalu keluar.
                MessageBox.Show(this, L.T("dialog.startFailed") + "\n" + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, ReadingOrder);
                Close();
            }
        }

        private void Configure(CoreWebView2 core)
        {
            var options = core.Settings;
            options.AreBrowserAcceleratorKeysEnabled = false;
            options.IsZoomControlEnabled = false;
            options.IsStatusBarEnabled = false;
            options.IsGeneralAutofillEnabled = false;
            options.IsPasswordAutosaveEnabled = false;
#if !DEBUG
            options.AreDevToolsEnabled = false;
#endif
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += ServeResource;
            core.WebMessageReceived += OnMessage;
            core.ContextMenuRequested += FilterContextMenu;
            core.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;

            // Halaman aplikasi tidak boleh berpindah; link web dibuka di browser biasa.
            core.NavigationStarting += (s, e) =>
            {
                if (e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
                    return;
                e.Cancel = true;
                if (e.IsUserInitiated)
                    AppController.OpenWebLink(e.Uri);
            };
            core.NewWindowRequested += (s, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated)
                    AppController.OpenWebLink(e.Uri);
            };
            core.ProcessFailed += (s, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    BeginInvoke(new Action(() => core.Reload()));
            };
        }

        private static readonly System.Text.RegularExpressions.Regex CachedImageName =
            new System.Text.RegularExpressions.Regex(@"^[0-9a-f]{16}\.(jpg|png|gif|webp)$");

        /// <summary>Hanya nama yang dibuat ImageFinder yang dilayani, jadi tidak ada path traversal.</summary>
        private static byte[] ReadCachedImage(string name)
        {
            if (!CachedImageName.IsMatch(name))
                return null;
            try
            {
                string file = Path.Combine(AppPaths.ImagesDir, name);
                return File.Exists(file) ? File.ReadAllBytes(file) : null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        private void ServeResource(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            string path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            byte[] bytes = path.StartsWith("img/", StringComparison.Ordinal) ? ReadCachedImage(path.Substring(4))
                : path.StartsWith("avatars/", StringComparison.Ordinal) ? Avatars.Read(Uri.UnescapeDataString(path.Substring(8)))
                : EmbeddedLibraries.Read("web/" + path);
            var environment = web.CoreWebView2.Environment;
            if (bytes == null)
            {
                e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            string type;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".html": type = "text/html; charset=utf-8"; break;
                case ".css": type = "text/css; charset=utf-8"; break;
                case ".js": type = "application/javascript; charset=utf-8"; break;
                case ".jpg":
                case ".jpeg": type = "image/jpeg"; break;
                case ".png": type = "image/png"; break;
                case ".gif": type = "image/gif"; break;
                case ".webp": type = "image/webp"; break;
                case ".vrm": type = "model/gltf-binary"; break;
                default: type = "application/octet-stream"; break;
            }
            e.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                "Content-Type: " + type + "\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store" +
                "\r\nContent-Security-Policy: " + ContentSecurityPolicy);
        }

        private async void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase) || controller == null)
                return;

            int id = 0;
            try
            {
                var request = JObject.Parse(e.WebMessageAsJson);
                id = (int)request["id"];
                string command = (string)request["command"];

                if (command == "ready")
                {
                    Post(new { type = "reply", id, ok = true });
                    // Engine hanya dinyalakan sekali; reload halaman tidak memulai ulang model.
                    if (!pageReady)
                    {
                        pageReady = true;
                        try
                        {
                            await controller.ReloadAsync();
                        }
                        catch (Exception ex)
                        {
                            // Balasan sudah terkirim, jadi kegagalan dikirim sebagai event.
                            Trace.WriteLine(ex);
                            Emit("error", ex.Message);
                        }
                    }
                    return;
                }
                var data = await controller.HandleAsync(command, request["args"] as JObject ?? new JObject());
                Post(new { type = "reply", id, ok = true, data });
            }
            catch (OperationCanceledException)
            {
                Post(new { type = "reply", id, ok = false, cancelled = true, error = L.T("err.cancelled") });
            }
            catch (Exception ex)
            {
                // Batas jembatan: setiap kegagalan dikembalikan ke halaman sebagai pesan.
                Trace.WriteLine(ex);
                Post(new { type = "reply", id, ok = false, error = ex.Message });
            }
        }

        private void Emit(string name, object data)
        {
            Post(new { type = "event", name, data });
        }

        private void Post(object message)
        {
            if (IsDisposed || Disposing || web.IsDisposed || web.CoreWebView2 == null)
                return;
            web.CoreWebView2.PostWebMessageAsJson(JsonConvert.SerializeObject(message, Json));
        }

        /// <summary> Klik kanan hanya untuk edit teks: potong, salin, tempel, pilih semua.</summary>
        private static void FilterContextMenu(object sender, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            string[] allowed = { "undo", "redo", "cut", "copy", "paste", "selectAll" };
            if (!e.ContextMenuTarget.IsEditable && !e.ContextMenuTarget.HasSelection)
            {
                e.Handled = true;
                return;
            }
            for (int i = e.MenuItems.Count - 1; i >= 0; i--)
                if (!allowed.Contains(e.MenuItems[i].Name))
                    e.MenuItems.RemoveAt(i);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && controller != null && controller.IsDownloading &&
                MessageBox.Show(this, L.T("dialog.closeDownloading"), Text, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, ReadingOrder) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
            if (!e.Cancel)
            {
                controller?.Dispose();
                controller = null;
            }
        }
    }
}
