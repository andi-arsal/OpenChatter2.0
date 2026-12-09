using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    public class ImageHit
    {
        /// <summary>Nama file di AppPaths.ImagesDir.</summary>
        public string File { get; set; }
        /// <summary>Halaman asal gambar.</summary>
        public string Link { get; set; }
        public string Title { get; set; }
    }

    /// <summary>
    /// Gambar untuk jawaban pencarian web: utama og:image dari halaman hasil, cadangan Wikipedia.
    /// Semua gambar diunduh dan disimpan lokal; halaman tidak pernah memuat gambar langsung dari situs lain.
    /// </summary>
    public static class ImageFinder
    {
        private const int MaxImages = 4;
        private const int MaxImageBytes = 3 * 1024 * 1024;
        private const int MinImageBytes = 4 * 1024;
        private const int MaxPageHead = 256 * 1024;
        private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan ImageTimeout = TimeSpan.FromSeconds(10);

        private static readonly Regex MetaTag = new Regex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MetaKey = new Regex(
            @"(?:property|name)\s*=\s*[""'](?:og:image(?::secure_url)?|twitter:image(?::src)?)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MetaContent = new Regex(@"content\s*=\s*(?:""([^""]*)""|'([^']*)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private class Candidate
        {
            public Uri Image;
            public string Link;
            public string Title;
        }

        /// <summary>Tidak pernah melempar kecuali dibatalkan; gagal berarti daftar kosong.</summary>
        public static async Task<List<ImageHit>> FindAsync(string query, List<SearchResult> results, CancellationToken ct)
        {
            var hits = new List<ImageHit>();
            try
            {
                Directory.CreateDirectory(AppPaths.ImagesDir);

                var fromPages = await Task.WhenAll(results.Take(5).Select(r => PageImageAsync(r, ct)));
                await Download(fromPages.Where(c => c != null).ToList(), hits, ct);

                if (hits.Count < MaxImages)
                    await Download((await WikipediaAsync(query, ct)).Take(MaxImages - hits.Count).ToList(), hits, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is WebException ||
                                       ex is System.Net.Http.HttpRequestException || ex is InvalidOperationException ||
                                       ex is OperationCanceledException || ex is Newtonsoft.Json.JsonException)
            {
                System.Diagnostics.Trace.WriteLine(ex);
            }
            return hits;
        }

        private static async Task<Candidate> PageImageAsync(SearchResult result, CancellationToken ct)
        {
            try
            {
                Uri page;
                if (!Uri.TryCreate(result.Link, UriKind.Absolute, out page))
                    return null;
                var response = await SafeHttp.GetAsync(page, MaxPageHead, PageTimeout,
                    type => type.Contains("html"), ct);
                if (response == null)
                    return null;
                string html = Encoding.UTF8.GetString(response.Bytes);
                int head = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
                if (head > 0)
                    html = html.Substring(0, head);

                foreach (Match tag in MetaTag.Matches(html))
                {
                    if (!MetaKey.IsMatch(tag.Value))
                        continue;
                    var content = MetaContent.Match(tag.Value);
                    string value = WebUtility.HtmlDecode(content.Groups[1].Success ? content.Groups[1].Value : content.Groups[2].Value).Trim();
                    Uri image;
                    if (value.Length > 0 && Uri.TryCreate(response.FinalUri, value, out image) &&
                        (image.Scheme == Uri.UriSchemeHttp || image.Scheme == Uri.UriSchemeHttps))
                        return new Candidate { Image = image, Link = result.Link, Title = result.Title };
                }
            }
            catch (Exception ex) when (IsNetworkFailure(ex, ct))
            {
            }
            return null;
        }

        private static async Task<List<Candidate>> WikipediaAsync(string query, CancellationToken ct)
        {
            var list = new List<Candidate>();
            string language = L.Current.Wikipedia;
            foreach (string wiki in language == "en" ? new[] { "en" } : new[] { language, "en" })
            {
                string url = "https://" + wiki + ".wikipedia.org/w/api.php?action=query&format=json&generator=search" +
                             "&gsrlimit=6&gsrsearch=" + Uri.EscapeDataString(query) +
                             "&prop=pageimages&piprop=thumbnail&pithumbsize=480&pilimit=6";
                try
                {
                    var response = await SafeHttp.GetAsync(new Uri(url), 256 * 1024, PageTimeout,
                        type => type.Contains("json"), ct);
                    if (response == null)
                        continue;
                    var pages = JObject.Parse(Encoding.UTF8.GetString(response.Bytes))["query"]?["pages"] as JObject;
                    if (pages == null)
                        continue;
                    foreach (var page in pages.Properties().Select(p => p.Value).OrderBy(p => (int?)p["index"] ?? 99))
                    {
                        string thumb = (string)page["thumbnail"]?["source"];
                        Uri image;
                        if (thumb != null && Uri.TryCreate(thumb, UriKind.Absolute, out image))
                            list.Add(new Candidate
                            {
                                Image = image,
                                Title = (string)page["title"],
                                Link = "https://" + wiki + ".wikipedia.org/?curid=" + (string)page["pageid"]
                            });
                    }
                }
                catch (Exception ex) when (IsNetworkFailure(ex, ct) || ex is Newtonsoft.Json.JsonException)
                {
                }
                if (list.Count > 0)
                    break;
            }
            return list;
        }

        private static async Task Download(List<Candidate> candidates, List<ImageHit> hits, CancellationToken ct)
        {
            var downloads = await Task.WhenAll(candidates.Select(c => DownloadOneAsync(c, ct)));
            foreach (var hit in downloads)
            {
                if (hit != null && hits.Count < MaxImages && !hits.Any(h => h.File == hit.File))
                    hits.Add(hit);
            }
        }

        private static async Task<ImageHit> DownloadOneAsync(Candidate candidate, CancellationToken ct)
        {
            try
            {
                var response = await SafeHttp.GetAsync(candidate.Image, MaxImageBytes, ImageTimeout,
                    type => type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || type == "application/octet-stream", ct);
                if (response == null || response.Bytes.Length < MinImageBytes)
                    return null;
                string extension = SniffExtension(response.Bytes);
                if (extension == null)
                    return null; // bukan gambar raster yang dikenal (SVG dan lainnya ditolak)

                string name;
                using (var sha = SHA1.Create())
                    name = BitConverter.ToString(sha.ComputeHash(response.Bytes)).Replace("-", "").Substring(0, 16).ToLowerInvariant();
                name += extension;
                string path = Path.Combine(AppPaths.ImagesDir, name);
                if (!System.IO.File.Exists(path))
                    System.IO.File.WriteAllBytes(path, response.Bytes);
                return new ImageHit { File = name, Link = candidate.Link, Title = candidate.Title ?? "" };
            }
            catch (Exception ex) when (IsNetworkFailure(ex, ct))
            {
                return null;
            }
        }

        /// <summary>Jenis gambar dari byte awal, bukan dari header server.</summary>
        private static string SniffExtension(byte[] b)
        {
            if (b.Length < 12)
                return null;
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
                return ".jpg";
            if (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
                return ".png";
            if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8')
                return ".gif";
            if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
                return ".webp";
            return null;
        }

        private static bool IsNetworkFailure(Exception ex, CancellationToken ct)
        {
            if (ex is OperationCanceledException)
                return !ct.IsCancellationRequested; // waktu habis per permintaan, bukan pembatalan pengguna
            return ex is IOException || ex is UnauthorizedAccessException || ex is WebException ||
                   ex is System.Net.Http.HttpRequestException || ex is InvalidOperationException ||
                   ex is UriFormatException || ex is System.Net.Sockets.SocketException;
        }

        /// <summary>Hapus gambar lama agar folder tidak membengkak.</summary>
        public static void Prune(TimeSpan maxAge)
        {
            try
            {
                if (!Directory.Exists(AppPaths.ImagesDir))
                    return;
                foreach (string file in Directory.GetFiles(AppPaths.ImagesDir))
                {
                    if (DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(file) > maxAge)
                        System.IO.File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
    }
}
