using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Tool untuk mode Agent. File hanya boleh di folder kerja (tanpa hapus, tanpa menjalankan perintah);
    /// semua hasil adalah data tak tepercaya bagi model.
    /// </summary>
    public class AgentTools
    {
        private const int MaxFileBytes = 200 * 1024;
        private const int MaxPageBytes = 1024 * 1024;

        private readonly string workspace;
        private readonly int textBudget;

        public AgentTools(string workspace, int textBudget)
        {
            this.workspace = Path.GetFullPath(workspace);
            this.textBudget = textBudget;
            Directory.CreateDirectory(this.workspace);
        }

        public static string DefaultWorkspace
        {
            get { return Path.Combine(AppPaths.Root, "agent-workspace"); }
        }

        public const string Description =
            "web_search {\"query\": string} - search the web.\n" +
            "fetch_url {\"url\": string} - download a web page and return its text.\n" +
            "list_files {\"path\": string (optional)} - list files in the workspace.\n" +
            "read_file {\"path\": string} - read a text file from the workspace.\n" +
            "write_file {\"path\": string, \"content\": string} - create or overwrite a text file in the workspace.";

        /// <summary>Teks pendek untuk status/riwayat, contoh: "web_search: harga bitcoin".</summary>
        public static string Describe(string name, JObject args)
        {
            string target = (string)args["query"] ?? (string)args["url"] ?? (string)args["path"] ?? "";
            return name + (target.Length > 0 ? ": " + (target.Length > 80 ? target.Substring(0, 80) + "…" : target) : "");
        }

        /// <summary>Selalu mengembalikan teks; kegagalan dikembalikan sebagai "ERROR: ..." agar model bisa memperbaiki.</summary>
        public async Task<string> RunAsync(string name, JObject args, CancellationToken ct)
        {
            try
            {
                switch (name)
                {
                    case "web_search": return await SearchAsync((string)args["query"], ct);
                    case "fetch_url": return await FetchAsync((string)args["url"], ct);
                    case "list_files": return ListFiles((string)args["path"]);
                    case "read_file": return ReadFile((string)args["path"]);
                    case "write_file": return WriteFile((string)args["path"], (string)args["content"]);
                    default: return "ERROR: unknown tool '" + name + "'.";
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return "ERROR: timed out.";
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException ||
                                       ex is UnauthorizedAccessException || ex is System.Net.Http.HttpRequestException ||
                                       ex is ArgumentException || ex is FormatException || ex is InvalidCastException)
            {
                return "ERROR: " + ex.Message;
            }
        }

        private async Task<string> SearchAsync(string query, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(query))
                return "ERROR: missing 'query'.";
            var response = await WebSearch.SearchAsync(query, Math.Min(textBudget, 5000), ct);
            if (response.Results.Count == 0)
                return "No results.";
            var sb = new StringBuilder();
            for (int i = 0; i < response.Results.Count; i++)
            {
                var r = response.Results[i];
                sb.AppendLine("[" + (i + 1) + "] " + r.Title + (r.Date.Length > 0 ? " (" + r.Date + ")" : ""));
                sb.AppendLine(r.Link);
                sb.AppendLine(r.Snippet);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private async Task<string> FetchAsync(string url, CancellationToken ct)
        {
            Uri uri;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return "ERROR: 'url' must be an absolute http(s) URL.";

            string rejected = null;
            var response = await SafeHttp.GetAsync(uri, MaxPageBytes, TimeSpan.FromSeconds(20), type =>
            {
                bool ok = type.Length == 0 || type.StartsWith("text/") || type.Contains("json") ||
                          type.Contains("xml") || type.Contains("html");
                if (!ok)
                    rejected = type;
                return ok;
            }, ct);
            if (response == null)
                return rejected != null ? "ERROR: not a text page (" + rejected + ")." : "ERROR: page could not be loaded.";

            string body = Encoding.UTF8.GetString(response.Bytes);
            string text = response.ContentType.Contains("html") || body.TrimStart().StartsWith("<", StringComparison.Ordinal)
                ? HtmlToText(body) : body;
            return Clip(text, textBudget);
        }

        private static string HtmlToText(string html)
        {
            html = Regex.Replace(html, @"<(script|style|noscript|svg|head)\b[\s\S]*?</\1\s*>", " ", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<!--[\s\S]*?-->", " ");
            html = Regex.Replace(html, @"<(br|/p|/div|/li|/tr|/h[1-6])\b[^>]*>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<[^>]+>", " ");
            html = WebUtility.HtmlDecode(html);
            html = Regex.Replace(html, @"[ \t\f\v ]+", " ");
            html = Regex.Replace(html, @"\s*\n\s*", "\n");
            return html.Trim();
        }

        // ------------------------------------------------------------------ file

        private string Resolve(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative))
                throw new ArgumentException("missing 'path'.");
            string full = Path.GetFullPath(Path.Combine(workspace, relative.Trim().TrimStart('/', '\\')));
            string root = workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(full + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("path is outside the workspace.");
            return full;
        }

        private string ListFiles(string path)
        {
            string dir = string.IsNullOrWhiteSpace(path) ? workspace : Resolve(path);
            if (!Directory.Exists(dir))
                return "ERROR: folder not found.";
            var entries = Directory.EnumerateFileSystemEntries(dir).Take(200).Select(e =>
                (Directory.Exists(e) ? "[dir]  " : "[file] ") + e.Substring(workspace.Length).TrimStart('\\', '/')).ToList();
            return entries.Count == 0 ? "(empty)" : string.Join("\n", entries);
        }

        private string ReadFile(string path)
        {
            string file = Resolve(path);
            if (!File.Exists(file))
                return "ERROR: file not found.";
            if (new FileInfo(file).Length > MaxFileBytes)
                return "ERROR: file is larger than " + MaxFileBytes / 1024 + " KB.";
            return Clip(File.ReadAllText(file), textBudget);
        }

        private string WriteFile(string path, string content)
        {
            if (content == null)
                return "ERROR: missing 'content'.";
            if (Encoding.UTF8.GetByteCount(content) > MaxFileBytes)
                return "ERROR: content is larger than " + MaxFileBytes / 1024 + " KB.";
            string file = Resolve(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, content, new UTF8Encoding(false));
            return "OK: wrote " + content.Length + " characters to " + file.Substring(workspace.Length).TrimStart('\\', '/') + ".";
        }

        private static string Clip(string text, int max)
        {
            return text.Length <= max ? text : text.Substring(0, max) + "\n[... truncated]";
        }
    }
}
