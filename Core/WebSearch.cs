using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    public class SearchResult
    {
        public string Title;
        public string Snippet;
        public string Link;
        /// <summary>Tanggal terbit (yyyy-MM-dd) bila diketahui, selain itu kosong.</summary>
        public string Date;
    }

    public class SearchResponse
    {
        public string Provider;
        public List<SearchResult> Results;
        /// <summary>Diisi bila hasil berasal dari cadangan.</summary>
        public string Warning;
    }

    /// <summary>
    /// Pencarian web tanpa API key. Utama: Parallel Search MCP (layanan pihak ketiga, bukan open source,
    /// batas pemakaian tanpa akun tidak dipublikasikan). Cadangan: Wikipedia (bahasa antarmuka, lalu en).
    /// Hasil pencarian adalah data tak tepercaya.
    /// </summary>
    public static class WebSearch
    {
        private static string parallelUrl = "https://mcp.parallel.ai/mcp";
        private const string ProtocolVersion = "2025-06-18";
        private const int MaxResults = 5;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

        private static bool connected;
        private static string sessionId;

        /// <param name="snippetBudget">Batas total karakter semua cuplikan, disesuaikan dengan konteks model.</param>
        /// <returns>Daftar hasil bisa kosong. InvalidOperationException jika semua penyedia gagal.</returns>
        public static async Task<SearchResponse> SearchAsync(string query, int snippetBudget, CancellationToken ct)
        {
            int snippetLength = Math.Max(250, snippetBudget / MaxResults);
            string problem;
            try
            {
                var results = await WithTimeout(token => SearchParallelAsync(query, snippetLength, token), ct);
                if (results.Count > 0)
                    return new SearchResponse { Provider = "Parallel", Results = results };
                problem = L.T("search.parallelEmpty");
            }
            catch (Exception ex) when (IsSearchFailure(ex))
            {
                problem = L.T("search.providerFailed", "Parallel", Describe(ex));
            }

            try
            {
                string language = L.Current.Wikipedia;
                var results = await WithTimeout(
                    token => SearchWikipediaAsync(language, query, snippetLength, token), ct);
                if (results.Count == 0 && language != "en")
                    results = await WithTimeout(token => SearchWikipediaAsync("en", query, snippetLength, token), ct);
                return new SearchResponse
                {
                    Provider = "Wikipedia",
                    Results = results,
                    Warning = L.T("search.fallback", problem)
                };
            }
            catch (Exception ex) when (IsSearchFailure(ex))
            {
                throw new InvalidOperationException(L.T("search.allFailed", problem,
                    L.T("search.providerFailed", "Wikipedia", Describe(ex))));
            }
        }

        private static async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(Timeout);
                try
                {
                    return await action(timeout.Token);
                }
                catch (Exception ex) when (timeout.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested(); // dibatalkan pengguna
                    throw new TimeoutException(L.T("search.timeout"), ex);
                }
            }
        }

        private static bool IsSearchFailure(Exception ex)
        {
            return ex is InvalidOperationException || ex is HttpRequestException || ex is IOException ||
                   ex is WebException || ex is TimeoutException || ex is JsonException;
        }

        private static string Describe(Exception ex)
        {
            return ex is InvalidOperationException || ex is TimeoutException ? ex.Message
                : ex is JsonException ? L.T("search.badReply")
                : L.T("search.network");
        }

        // ------------------------------------------------------------------ Parallel (MCP Streamable HTTP)

        private static async Task<List<SearchResult>> SearchParallelAsync(string query, int snippetLength,
            CancellationToken ct)
        {
            JObject reply;
            try
            {
                reply = await CallSearchToolAsync(query, ct);
            }
            catch (SessionExpiredException)
            {
                connected = false;
                reply = await CallSearchToolAsync(query, ct);
            }

            var result = reply["result"] as JObject;
            if (result == null)
                throw new InvalidOperationException(L.T("search.rejected"));

            var content = result["content"] as JArray;
            string text = content == null
                ? ""
                : string.Concat(content.OfType<JObject>().Select(c => Text(c["text"])));
            if (Text(result["isError"]) == "True")
            {
                // Teks error dari server tidak diteruskan ke tampilan; cukup dikenali jenisnya.
                throw new InvalidOperationException(text.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0
                    ? L.T("search.rateLimit")
                    : L.T("search.rejected"));
            }

            var data = result["structuredContent"] as JObject ?? ParseJson(text);
            var items = data["results"] as JArray;
            if (items == null)
                throw new InvalidOperationException(L.T("search.badReply"));

            return Collect(items.OfType<JObject>().Select(item =>
            {
                var excerpts = item["excerpts"] as JArray;
                return new SearchResult
                {
                    Title = Text(item["title"]),
                    Link = Text(item["url"]),
                    Date = Text(item["publish_date"]),
                    Snippet = excerpts == null ? "" : string.Join("\n", excerpts.Select(Text))
                };
            }), snippetLength);
        }

        private class SessionExpiredException : Exception
        {
        }

        private static async Task<JObject> CallSearchToolAsync(string query, CancellationToken ct)
        {
            if (!connected)
            {
                sessionId = null;
                await PostAsync(Request(1, "initialize", new JObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "OpenChatter", ["version"] = "2.0" }
                }), ct);
                await PostAsync(new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct);
                connected = true;
            }

            // Hanya query yang dikirim. session_id dan client_model bersifat opsional, jadi tidak disertakan.
            return await PostAsync(Request(2, "tools/call", new JObject
            {
                ["name"] = "web_search",
                ["arguments"] = new JObject
                {
                    ["objective"] = query,
                    ["search_queries"] = new JArray(query)
                }
            }), ct);
        }

        private static JObject Request(int id, string method, JObject parameters)
        {
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
        }

        /// <summary>Mengirim satu pesan JSON-RPC. Untuk notifikasi (tanpa id) mengembalikan null.</summary>
        private static async Task<JObject> PostAsync(JObject message, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, parallelUrl))
            {
                request.Content = new StringContent(message.ToString(Formatting.None), Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                if (sessionId != null)
                {
                    request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
                    request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
                }

                using (var response = await Downloader.Http.SendAsync(request, ct))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound && sessionId != null && connected)
                        throw new SessionExpiredException();
                    if ((int)response.StatusCode == 429)
                        throw new InvalidOperationException(L.T("search.rateLimit"));
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("HTTP " + (int)response.StatusCode);

                    IEnumerable<string> values;
                    if (response.Headers.TryGetValues("Mcp-Session-Id", out values))
                        sessionId = values.FirstOrDefault();

                    if (message["id"] == null)
                        return null;

                    string body = await response.Content.ReadAsStringAsync();
                    var type = response.Content.Headers.ContentType;
                    if (type == null || type.MediaType != "text/event-stream")
                        return ParseJson(body);

                    int id = (int)message["id"];
                    foreach (string line in body.Split('\n'))
                    {
                        if (!line.StartsWith("data:", StringComparison.Ordinal) || line.Substring(5).Trim().Length == 0)
                            continue;
                        var candidate = ParseJson(line.Substring(5));
                        if (Text(candidate["id"]) == id.ToString())
                            return candidate;
                    }
                    throw new InvalidOperationException(L.T("search.badReply"));
                }
            }
        }

        // ------------------------------------------------------------------ Wikipedia

        private static async Task<List<SearchResult>> SearchWikipediaAsync(string language, string query,
            int snippetLength, CancellationToken ct)
        {
            string url = "https://" + language + ".wikipedia.org/w/api.php?action=query&format=json&formatversion=2" +
                         "&generator=search&gsrlimit=" + MaxResults + "&prop=extracts%7Cinfo&exintro=1&explaintext=1" +
                         "&exlimit=" + MaxResults + "&exchars=1200&inprop=url&gsrsearch=" + Uri.EscapeDataString(query);
            using (var response = await Downloader.Http.GetAsync(url, ct))
            {
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException("HTTP " + (int)response.StatusCode);
                var data = ParseJson(await response.Content.ReadAsStringAsync());
                if (data["error"] != null)
                    throw new InvalidOperationException(L.T("search.rejected"));
                var pages = (data["query"] as JObject)?["pages"] as JArray;
                if (pages == null)
                    return new List<SearchResult>();

                return Collect(pages.OfType<JObject>().OrderBy(p => (int?)p["index"] ?? 0)
                    .Select(page => new SearchResult
                    {
                        Title = Text(page["title"]),
                        Link = Text(page["fullurl"]),
                        Date = "",
                        Snippet = Text(page["extract"])
                    }), snippetLength);
            }
        }

        // ------------------------------------------------------------------ perapian hasil

        private static JObject ParseJson(string json)
        {
            // Tanggal dibiarkan sebagai teks apa adanya.
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        private static string Text(JToken token)
        {
            var value = token as JValue;
            return value?.Value == null ? "" : value.Value.ToString();
        }

        /// <summary>Buang link yang bukan http/https dan hasil kembar, lalu rapikan teksnya.</summary>
        private static List<SearchResult> Collect(IEnumerable<SearchResult> items, int snippetLength)
        {
            var results = new List<SearchResult>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                Uri uri;
                if (!Uri.TryCreate(item.Link, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    continue;

                // Judul masuk ke daftar sumber yang dirender sebagai markdown: kurung dan tag dinetralkan.
                string title = Shorten(Flatten(item.Title).Replace('[', '(').Replace(']', ')')
                    .Replace('<', '(').Replace('>', ')'), 150);
                if (title.Length == 0)
                    title = uri.Host;

                string address = Uri.UnescapeDataString(uri.Host + uri.PathAndQuery).Replace(' ', '_').TrimEnd('/');
                string sameTitle = uri.Host + "|" + title;
                if (seen.Contains(address) || seen.Contains(sameTitle))
                    continue;
                seen.Add(address);
                seen.Add(sameTitle);

                results.Add(new SearchResult
                {
                    Title = title,
                    Link = uri.AbsoluteUri,
                    Date = Regex.IsMatch(item.Date ?? "", @"^\d{4}-\d{2}-\d{2}$") ? item.Date : "",
                    Snippet = Shorten(CleanSnippet(item.Snippet), snippetLength)
                });
                if (results.Count == MaxResults)
                    break;
            }
            return results;
        }

        /// <summary>Buang gambar, alamat link, dan baris menu navigasi agar cuplikan berisi teksnya.</summary>
        private static string CleanSnippet(string text)
        {
            var kept = new StringBuilder();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = Regex.Replace(raw, @"!\[[^\]]*\]\([^)]*\)", " ");
                bool hadLink = Regex.IsMatch(line, @"\]\([^)]*\)");
                if (hadLink && Regex.Replace(line, @"\[[^\]]*\]\([^)]*\)", " ")
                        .Split(new[] { ' ', '\t', '*', '|', '-', '#' }, StringSplitOptions.RemoveEmptyEntries).Length < 3)
                    continue;
                line = Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");
                kept.Append(line).Append(' ');
            }
            // Cuplikan tidak boleh bisa menutup blok <search_results> di prompt.
            return Flatten(Regex.Replace(kept.ToString(), @"</?\s*search_results[^>]*>", " ",
                RegexOptions.IgnoreCase));
        }

        private static string Flatten(string text)
        {
            return Regex.Replace(text ?? "", @"\s+", " ").Trim();
        }

        private static string Shorten(string text, int length)
        {
            if (text.Length <= length)
                return text;
            int cut = text.LastIndexOf(' ', length);
            if (cut < length / 2)
                cut = char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
            return text.Substring(0, cut) + "…";
        }
    }
}
