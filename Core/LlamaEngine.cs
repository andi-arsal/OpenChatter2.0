using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Menjalankan llama.cpp (llama-server) sebagai proses tersembunyi milik aplikasi
    /// dan berbicara dengannya lewat 127.0.0.1 dengan API key acak.
    /// </summary>
    public sealed class LlamaEngine : IDisposable
    {
        // Versi dikunci supaya perilaku API tidak berubah tiba-tiba.
        // Untuk upgrade: ganti tag dan SHA-256 sesuai halaman rilis ggml-org/llama.cpp.
        public const string Build = "b12823";
        private const string ZipName = "llama-" + Build + "-bin-win-vulkan-x64.zip";
        private const string ZipSha256 = "57f0d96e28222142112cd47e49b6c3519b0df692caa837e2f7239456f1781110";
        private const string ZipUrl = "https://github.com/ggml-org/llama.cpp/releases/download/" + Build + "/" + ZipName;

        private static readonly HttpClient Local = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private readonly object logLock = new object();
        private readonly Queue<string> recentLog = new Queue<string>();
        private Process process;
        private StreamWriter logWriter;
        private IntPtr job;
        private string baseUrl;
        private string apiKey;
        private volatile bool ready;

        /// <summary>Terpicu jika server mati sendiri (bukan karena Stop).</summary>
        public event Action Crashed;

        public bool IsReady { get { return ready; } }
        public LocalModel Model { get; private set; }
        public bool HasVision { get; private set; }
        public int ContextSize { get; private set; }

        public static string ResolveServerPath(AppSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.CustomServerPath))
                return settings.CustomServerPath;
            return Path.Combine(AppPaths.EngineDir, Build, "llama-server.exe");
        }

        public static async Task InstallAsync(IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            string zip = Path.Combine(AppPaths.EngineDir, ZipName);
            await Downloader.DownloadAsync(ZipUrl, zip, ZipSha256, progress, ct);
            progress?.Report(new DownloadProgress { Status = "Mengekstrak engine...", Received = 1, Total = 1 });

            await Task.Run(() =>
            {
                string target = Path.Combine(AppPaths.EngineDir, Build);
                string temp = target + ".tmp";
                if (Directory.Exists(temp))
                    Directory.Delete(temp, true);
                ZipFile.ExtractToDirectory(zip, temp); // isi zip sudah diverifikasi lewat SHA-256
                if (Directory.Exists(target))
                    Directory.Delete(target, true);
                Directory.Move(temp, target);
                File.Delete(zip);
            }, ct);
        }

        public async Task StartAsync(LocalModel model, AppSettings settings, CancellationToken ct)
        {
            try
            {
                await LaunchAsync(model, model.MmProjPath, settings, ct);
            }
            catch (InvalidOperationException) when (model.MmProjPath != null && !ct.IsCancellationRequested)
            {
                // mmproj tidak cocok / kehabisan memori: coba lagi tanpa kemampuan gambar.
                await LaunchAsync(model, null, settings, ct);
            }
        }

        private async Task LaunchAsync(LocalModel model, string mmproj, AppSettings settings, CancellationToken ct)
        {
            Stop();
            string exe = ResolveServerPath(settings);
            if (!File.Exists(exe))
                throw new FileNotFoundException("llama-server.exe tidak ditemukan: " + exe);

            int port = FreePort();
            var keyBytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(keyBytes);
            apiKey = BitConverter.ToString(keyBytes).Replace("-", "");
            baseUrl = "http://127.0.0.1:" + port;
            int context = Math.Max(2048, settings.ContextSize);

            var args = new StringBuilder();
            args.Append("-m ").Append(Quote(model.Path));
            if (mmproj != null)
                args.Append(" --mmproj ").Append(Quote(mmproj));
            args.Append(" --host 127.0.0.1 --port ").Append(port);
            args.Append(" -c ").Append(context);
            args.Append(" -t ").Append(Math.Max(1, settings.Threads));
            // --cache-ram default 8 GB, terlalu besar untuk laptop 16 GB.
            args.Append(" --parallel 1 --cache-ram 512 --no-ui --jinja");
            args.Append(settings.UseGpu ? " -ngl 99" : " --device none");
            if (mmproj != null && !settings.UseGpu)
                args.Append(" --no-mmproj-offload");

            var info = new ProcessStartInfo(exe, args.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            // Lewat environment, supaya key tidak terlihat di daftar command line.
            info.EnvironmentVariables["LLAMA_API_KEY"] = apiKey;

            Directory.CreateDirectory(AppPaths.Root);
            lock (logLock)
            {
                recentLog.Clear();
                logWriter = new StreamWriter(AppPaths.EngineLog, false, Encoding.UTF8) { AutoFlush = true };
            }

            var started = new Process { StartInfo = info, EnableRaisingEvents = true };
            started.OutputDataReceived += (s, e) => AppendLog(e.Data);
            started.ErrorDataReceived += (s, e) => AppendLog(e.Data);
            started.Exited += (s, e) =>
            {
                if (process == started && ready)
                {
                    ready = false;
                    Crashed?.Invoke();
                }
            };
            process = started;
            started.Start();
            AttachToJob(started);
            started.BeginOutputReadLine();
            started.BeginErrorReadLine();

            try
            {
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (started.HasExited)
                        throw new InvalidOperationException("Engine gagal memuat model.\n" + LogTail(6));
                    if (clock.Elapsed > TimeSpan.FromMinutes(5))
                        throw new InvalidOperationException("Waktu memuat model habis.\n" + LogTail(6));
                    if (await IsHealthyAsync(ct))
                        break;
                    await Task.Delay(400, ct);
                }
            }
            catch
            {
                Stop();
                throw;
            }

            Model = model;
            HasVision = mmproj != null;
            ContextSize = context;
            ready = true;
        }

        private async Task<bool> IsHealthyAsync(CancellationToken ct)
        {
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(2000);
                    using (var response = await Local.GetAsync(baseUrl + "/health", timeout.Token))
                        return response.IsSuccessStatusCode;
                }
            }
            catch (HttpRequestException) { return false; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        }

        /// <summary>Streaming chat (format OpenAI). Callback dipanggil di thread pemanggil.</summary>
        public async Task StreamChatAsync(JArray messages, int maxTokens, bool thinking,
            Action<string> onContent, Action onReasoning, CancellationToken ct)
        {
            if (!ready)
                throw new InvalidOperationException("Model belum siap.");

            var body = new JObject
            {
                ["messages"] = messages,
                ["stream"] = true,
                ["max_tokens"] = maxTokens,
                ["temperature"] = 0.7,
                ["chat_template_kwargs"] = new JObject { ["enable_thinking"] = thinking }
            };

            using (var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1/chat/completions"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                try
                {
                    using (var response = await Local.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new InvalidOperationException(DescribeError(
                                await response.Content.ReadAsStringAsync(), response.StatusCode));

                        using (var stream = await response.Content.ReadAsStreamAsync())
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        using (ct.Register(() => stream.Dispose()))
                        {
                            string line;
                            while ((line = await reader.ReadLineAsync()) != null)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (!line.StartsWith("data:", StringComparison.Ordinal))
                                    continue;
                                string data = line.Substring(5).Trim();
                                if (data == "[DONE]")
                                    break;
                                var json = JObject.Parse(data);
                                if (json["error"] != null)
                                    throw new InvalidOperationException((string)json["error"]["message"]);
                                var choices = json["choices"] as JArray;
                                if (choices == null || choices.Count == 0)
                                    continue;
                                var delta = choices[0]["delta"];
                                if (delta == null)
                                    continue;
                                if (!string.IsNullOrEmpty((string)delta["reasoning_content"]))
                                    onReasoning?.Invoke();
                                string content = (string)delta["content"];
                                if (!string.IsNullOrEmpty(content))
                                    onContent(content);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ct.IsCancellationRequested && !(ex is OperationCanceledException))
                {
                    throw new OperationCanceledException(ct);
                }
            }
        }

        private static string DescribeError(string body, HttpStatusCode status)
        {
            try
            {
                var error = JObject.Parse(body)["error"];
                if ((string)error?["type"] == "exceed_context_size_error")
                    return "Percakapan melebihi ukuran konteks. Mulai chat baru atau naikkan 'Ukuran konteks' di Pengaturan.";
                return (string)error?["message"] ?? ("Engine error " + (int)status);
            }
            catch (JsonException)
            {
                return "Engine error " + (int)status;
            }
        }

        public void Stop()
        {
            ready = false;
            Model = null;
            var running = process;
            process = null;
            if (running != null)
            {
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
            lock (logLock)
            {
                logWriter?.Dispose();
                logWriter = null;
            }
        }

        public void Dispose()
        {
            Stop();
            if (job != IntPtr.Zero)
            {
                CloseHandle(job);
                job = IntPtr.Zero;
            }
        }

        private void AppendLog(string line)
        {
            if (line == null)
                return;
            lock (logLock)
            {
                logWriter?.WriteLine(line);
                recentLog.Enqueue(line);
                while (recentLog.Count > 30)
                    recentLog.Dequeue();
            }
        }

        private string LogTail(int count)
        {
            Thread.Sleep(150); // beri waktu output terakhir masuk
            lock (logLock)
            {
                var lines = recentLog.ToArray();
                int skip = Math.Max(0, lines.Length - count);
                return string.Join("\n", lines, skip, lines.Length - skip) + "\n\nLog lengkap: " + AppPaths.EngineLog;
            }
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static string Quote(string path)
        {
            return "\"" + path + "\""; // path Windows tidak boleh berisi tanda kutip
        }

        // ---- Job Object: llama-server ikut mati walau aplikasi crash / di-End Task ----

        private void AttachToJob(Process child)
        {
            if (job == IntPtr.Zero)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9, ref limits,
                    (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));
            }
            AssignProcessToJobObject(job, child.Handle);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
