using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OpenChatter2._0.Core
{
    public class DownloadProgress
    {
        public string Status;
        public long Received;
        public long Total;
        public double BytesPerSecond;

        public int Percent
        {
            get { return Total > 0 ? (int)Math.Min(100, Received * 100 / Total) : 0; }
        }
    }

    /// <summary>Unduhan besar: bisa dilanjutkan (file .part) dan diverifikasi SHA-256.</summary>
    public static class Downloader
    {
        public static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenChatter/2.0");
            return client;
        }

        public static async Task DownloadAsync(string url, string destination, string sha256,
            IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string part = destination + ".part";
            long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
            string name = Path.GetFileName(destination);

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (existing > 0)
                    request.Headers.Range = new RangeHeaderValue(existing, null);

                using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    // 416 = file .part sudah lengkap, langsung verifikasi.
                    if (!(existing > 0 && (int)response.StatusCode == 416))
                    {
                        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                            throw new InvalidOperationException("Akses ditolak. Repo ini kemungkinan 'gated' (butuh persetujuan di Hugging Face).");
                        response.EnsureSuccessStatusCode();

                        bool resumed = response.StatusCode == HttpStatusCode.PartialContent;
                        if (!resumed)
                            existing = 0;
                        long total = existing + (response.Content.Headers.ContentLength ?? 0);

                        using (var input = await response.Content.ReadAsStreamAsync())
                        using (var output = new FileStream(part, resumed ? FileMode.Append : FileMode.Create,
                            FileAccess.Write, FileShare.None, 1 << 16, true))
                        using (ct.Register(() => input.Dispose()))
                        {
                            var buffer = new byte[1 << 16];
                            long received = existing;
                            var clock = Stopwatch.StartNew();
                            long lastReport = 0;
                            try
                            {
                                int read;
                                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                                {
                                    await output.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                                    received += read;
                                    if (clock.ElapsedMilliseconds - lastReport > 200)
                                    {
                                        lastReport = clock.ElapsedMilliseconds;
                                        progress?.Report(new DownloadProgress
                                        {
                                            Status = "Mengunduh " + name,
                                            Received = received,
                                            Total = total,
                                            BytesPerSecond = (received - existing) / Math.Max(0.1, clock.Elapsed.TotalSeconds)
                                        });
                                    }
                                }
                            }
                            catch (Exception) when (ct.IsCancellationRequested)
                            {
                                throw new OperationCanceledException(ct);
                            }
                            if (total > existing && received < total)
                                throw new IOException("Unduhan terputus. Klik unduh lagi untuk melanjutkan.");
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(sha256))
            {
                progress?.Report(new DownloadProgress { Status = "Memverifikasi " + name, Received = 1, Total = 1 });
                string actual = await Task.Run(() => HashFile(part), ct);
                if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(part);
                    throw new InvalidDataException("Checksum tidak cocok untuk " + name + ". File dihapus, silakan unduh ulang.");
                }
            }

            if (File.Exists(destination))
                File.Delete(destination);
            File.Move(part, destination);
        }

        private static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
