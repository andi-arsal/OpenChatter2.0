using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    public sealed class WhatsAppStatus
    {
        public bool Connected, LoggedIn, HasQr;
        public string Number = "";
    }

    /// <summary>
    /// Menjalankan whatsapp-bridge.exe (whatsapp-mcp\whatsapp-bridge) sebagai proses tersembunyi milik aplikasi
    /// dan berbicara dengannya lewat 127.0.0.1 dengan token. Sesi WhatsApp disimpan di folder data aplikasi.
    /// </summary>
    public sealed class WhatsAppBridge : IDisposable
    {
        private const string ExeName = "whatsapp-bridge.exe";

        private static readonly HttpClient Local = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        }) { Timeout = Timeout.InfiniteTimeSpan };

        private readonly Func<AppSettings> settings;
        private readonly ProcessJob job = new ProcessJob();
        private Process process;
        private Task starting;
        private string token;

        public WhatsAppBridge(Func<AppSettings> settings)
        {
            this.settings = settings;
        }

        public static string WorkDir { get { return Path.Combine(AppPaths.Root, "whatsapp"); } }
        public static string LogFile { get { return Path.Combine(WorkDir, "bridge.log"); } }
        public static bool HasSession { get { return File.Exists(Path.Combine(WorkDir, "store", "whatsapp.db")); } }

        /// <summary>True bila bridge seharusnya hidup (dimulai dan belum dihentikan pengguna).</summary>
        public bool Wanted { get; private set; }

        private bool Running { get { return process != null && !process.HasExited; } }

        /// <summary>Folder aplikasi (whatsapp\), lalu folder sumber saat pengembangan.</summary>
        public static string FindExe()
        {
            string start = AppDomain.CurrentDomain.BaseDirectory;
            string packaged = Path.Combine(start, "whatsapp", ExeName);
            if (File.Exists(packaged))
                return packaged;
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            {
                string built = Path.Combine(folder.FullName, "whatsapp-mcp", "whatsapp-bridge", ExeName);
                if (File.Exists(built))
                    return built;
            }
            return null;
        }

        /// <summary>Ubah nomor lokal (08xx, +62 8xx, 62 8xx) menjadi digit berkode negara; null bila tidak valid.</summary>
        public static string NormalizeNumber(string raw, string countryCode)
        {
            string digits = Regex.Replace(raw ?? "", "[^0-9]", "");
            if (digits.StartsWith("00", StringComparison.Ordinal))
                digits = digits.Substring(2);
            else if (digits.StartsWith("0", StringComparison.Ordinal))
                digits = countryCode + digits.Substring(1);
            else if (!digits.StartsWith(countryCode, StringComparison.Ordinal) && digits.Length <= 11)
                digits = countryCode + digits;
            return digits.Length < 9 || digits.Length > 15 ? null : digits;
        }

        /// <summary>Disimpan di folder data pengguna agar server MCP bisa memakai bridge yang sama.</summary>
        private string Token()
        {
            if (token != null)
                return token;
            string file = Path.Combine(WorkDir, "bridge.token");
            Directory.CreateDirectory(WorkDir);
            if (File.Exists(file))
            {
                string saved = File.ReadAllText(file).Trim();
                if (Regex.IsMatch(saved, "^[0-9A-F]{48}$"))
                    return token = saved;
            }
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            token = BitConverter.ToString(bytes).Replace("-", "");
            File.WriteAllText(file, token);
            return token;
        }

        private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, JObject body, int seconds)
        {
            var request = new HttpRequestMessage(method, "http://127.0.0.1:" + settings().WhatsApp.Port + "/api" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
            if (body != null)
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            using (request)
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
                return await Local.SendAsync(request, timeout.Token);
        }

        /// <summary>Null bila tidak ada bridge yang menjawab di port itu.</summary>
        public async Task<WhatsAppStatus> StatusAsync()
        {
            try
            {
                using (var response = await RequestAsync(HttpMethod.Get, "/status", null, 3))
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new InvalidOperationException(L.T("wa.portUsed", settings().WhatsApp.Port));
                    if (!response.IsSuccessStatusCode)
                        return null;
                    var json = JObject.Parse(await response.Content.ReadAsStringAsync());
                    return new WhatsAppStatus
                    {
                        Connected = (bool?)json["connected"] == true,
                        LoggedIn = (bool?)json["logged_in"] == true,
                        HasQr = (bool?)json["has_qr"] == true,
                        Number = (string)json["number"] ?? ""
                    };
                }
            }
            catch (HttpRequestException) { return null; }
            catch (OperationCanceledException) { return null; }
            catch (JsonException) { return null; }
        }

        public Task StartAsync()
        {
            Wanted = true;
            if (starting == null || starting.IsCompleted)
                starting = LaunchAsync();
            return starting;
        }

        private async Task LaunchAsync()
        {
            if (await StatusAsync() != null)
                return; // sudah berjalan
            if (!Running)
            {
                string exe = FindExe();
                if (exe == null)
                    throw new FileNotFoundException(L.T("wa.noExe"));
                Directory.CreateDirectory(WorkDir);

                var info = new ProcessStartInfo(exe)
                {
                    WorkingDirectory = WorkDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                info.EnvironmentVariables["WA_BRIDGE_PORT"] = settings().WhatsApp.Port.ToString();
                info.EnvironmentVariables["WA_BRIDGE_TOKEN"] = Token();

                var log = new StreamWriter(new FileStream(LogFile, FileMode.Create, FileAccess.Write,
                    FileShare.ReadWrite)) { AutoFlush = true };
                int lines = 0;
                bool closed = false;
                // Output harus tetap dibaca agar buffer tidak penuh; hanya awalnya yang disimpan.
                DataReceivedEventHandler write = (s, e) =>
                {
                    lock (log)
                        if (!closed && e.Data != null && lines++ < 400)
                            log.WriteLine(e.Data);
                };
                var started = new Process { StartInfo = info, EnableRaisingEvents = true };
                started.OutputDataReceived += write;
                started.ErrorDataReceived += write;
                started.Exited += (s, e) =>
                {
                    lock (log)
                    {
                        closed = true;
                        log.Dispose();
                    }
                };
                process?.Dispose();
                process = started;
                started.Start();
                job.Attach(started);
                started.BeginOutputReadLine();
                started.BeginErrorReadLine();
            }

            for (int i = 0; i < 50; i++)
            {
                if (await StatusAsync() != null)
                    return;
                if (!Running)
                    throw new InvalidOperationException(L.T("wa.bridgeExited", LogFile));
                await Task.Delay(200);
            }
            throw new InvalidOperationException(L.T("wa.bridgeSilent"));
        }

        public void Stop()
        {
            Wanted = false;
            var running = process;
            process = null;
            if (running == null)
                return;
            try
            {
                if (!running.HasExited)
                {
                    running.Kill();
                    running.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            running.Dispose();
        }

        /// <summary>
        /// Putuskan sesi (seperti Keluar di WhatsApp Web): perangkat dikeluarkan dari akun, bridge dihentikan,
        /// dan data sesi lokal dihapus agar QR baru muncul saat bridge dijalankan lagi.
        /// </summary>
        public async Task LogoutAsync()
        {
            bool removed = false;
            if (await StatusAsync() != null)
            {
                try
                {
                    using (var response = await RequestAsync(HttpMethod.Post, "/logout", null, 30))
                        removed = response.IsSuccessStatusCode;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { }
            }
            Stop();
            await Task.Delay(500);
            string store = Path.Combine(WorkDir, "store");
            try
            {
                foreach (string name in new[] { "whatsapp.db", "whatsapp.db-wal", "whatsapp.db-shm", "messages.db" })
                    File.Delete(Path.Combine(store, name));
            }
            catch (DirectoryNotFoundException) { }
            catch (IOException)
            {
                throw new InvalidOperationException(L.T("wa.storeLocked"));
            }
            if (!removed)
                throw new InvalidOperationException(L.T("wa.logoutLocalOnly"));
        }

        /// <summary>QR penautan sebagai PNG; null bila tidak ada.</summary>
        public async Task<byte[]> QrAsync()
        {
            try
            {
                using (var response = await RequestAsync(HttpMethod.Get, "/qr", null, 3))
                    return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync() : null;
            }
            catch (HttpRequestException) { return null; }
            catch (OperationCanceledException) { return null; }
        }

        /// <param name="recipient">Nomor berkode negara atau JID obrolan.</param>
        public async Task SendAsync(string recipient, string message)
        {
            var body = new JObject { ["recipient"] = recipient, ["message"] = message };
            try
            {
                using (var response = await RequestAsync(HttpMethod.Post, "/send", body, 30))
                {
                    string text = await response.Content.ReadAsStringAsync();
                    JObject json = null;
                    try { json = JObject.Parse(text); }
                    catch (JsonException) { }
                    if (!response.IsSuccessStatusCode || json == null || (bool?)json["success"] != true)
                        throw new InvalidOperationException(L.T("wa.sendFailed",
                            json != null ? (string)json["message"] : text.Trim()));
                }
            }
            catch (HttpRequestException) { throw new InvalidOperationException(L.T("wa.notRunning")); }
            catch (OperationCanceledException) { throw new InvalidOperationException(L.T("wa.bridgeSilent")); }
        }

        /// <summary>Pesan pribadi baru sesudah nomor urut tertentu; null bila bridge tidak menjawab.</summary>
        public async Task<JObject> InboxAsync(long after)
        {
            try
            {
                using (var response = await RequestAsync(HttpMethod.Get, "/inbox?after=" + after, null, 5))
                    return response.IsSuccessStatusCode
                        ? JObject.Parse(await response.Content.ReadAsStringAsync())
                        : null;
            }
            catch (HttpRequestException) { return null; }
            catch (OperationCanceledException) { return null; }
            catch (JsonException) { return null; }
        }

        public void Dispose()
        {
            Stop();
            job.Dispose();
        }
    }
}
