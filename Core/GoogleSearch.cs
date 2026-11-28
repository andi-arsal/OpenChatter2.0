using System;
using System.Collections.Generic;
using System.Linq;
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
    }

    /// <summary>
    /// Google Programmable Search Engine (Custom Search JSON API).
    /// CATATAN: Google menghentikan API ini pada 1 Januari 2027. Jika perlu pindah penyedia,
    /// cukup ganti isi class ini selama SearchAsync tetap mengembalikan List&lt;SearchResult&gt;.
    /// </summary>
    public static class GoogleSearch
    {
        public static async Task<List<SearchResult>> SearchAsync(string query, string apiKey, string cx,
            CancellationToken ct)
        {
            string url = "https://www.googleapis.com/customsearch/v1?num=5" +
                         "&q=" + Uri.EscapeDataString(query) +
                         "&key=" + Uri.EscapeDataString(apiKey.Trim()) +
                         "&cx=" + Uri.EscapeDataString(cx.Trim());

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    using (var response = await Downloader.Http.GetAsync(url, timeout.Token))
                    {
                        string body = await response.Content.ReadAsStringAsync();
                        if (!response.IsSuccessStatusCode)
                        {
                            // Jangan pernah menampilkan URL di pesan error: berisi API key.
                            string message = null;
                            try { message = (string)JObject.Parse(body)["error"]?["message"]; }
                            catch (JsonException) { }
                            throw new InvalidOperationException("Google Search gagal (" +
                                (int)response.StatusCode + "): " + (message ?? response.ReasonPhrase));
                        }

                        var items = JObject.Parse(body)["items"] as JArray;
                        if (items == null)
                            return new List<SearchResult>();
                        return items.Take(5).Select(i => new SearchResult
                        {
                            Title = (string)i["title"] ?? "",
                            Snippet = ((string)i["snippet"] ?? "").Replace("\n", " "),
                            Link = (string)i["link"] ?? ""
                        }).ToList();
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Google Search tidak merespons (timeout).");
                }
            }
        }
    }
}
