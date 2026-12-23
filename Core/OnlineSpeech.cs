using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Suara online lewat endpoint yang kompatibel dengan OpenAI (POST /audio/speech), misalnya server
    /// open-source Kokoro-FastAPI, Chatterbox, atau pembungkus Edge-TTS yang dijalankan sendiri.
    /// Teks yang dibacakan dikirim ke server itu. Alamat publik wajib https agar API key tidak bocor di jaringan.
    /// </summary>
    public static class OnlineSpeech
    {
        private const int MaxAudioBytes = 25 * 1024 * 1024;
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };

        public static bool IsConfigured(AppSettings s)
        {
            Uri uri;
            return s.TtsProvider == "online" && TryEndpoint(s.TtsUrl, out uri);
        }

        /// <summary>Alamat dasar (…/v1) atau alamat lengkap (…/audio/speech).</summary>
        public static bool TryEndpoint(string url, out Uri endpoint)
        {
            endpoint = null;
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return false;
            if (uri.Scheme == Uri.UriSchemeHttp && !IsLocalHost(uri.Host))
                return false; // http hanya untuk komputer sendiri atau jaringan lokal
            string path = uri.AbsolutePath.TrimEnd('/');
            if (!path.EndsWith("/audio/speech", StringComparison.OrdinalIgnoreCase))
                path += "/audio/speech";
            endpoint = new UriBuilder(uri) { Path = path, Query = "", Fragment = "" }.Uri;
            return true;
        }

        private static bool IsLocalHost(string host)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
                return true;
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip))
                return false;
            if (IPAddress.IsLoopback(ip))
                return true;
            if (ip.AddressFamily != AddressFamily.InterNetwork)
                return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>
        /// Pengaturan suara boleh satu nama ("jf_alpha") atau peta per bahasa
        /// ("ja=jf_alpha, en=af_bella, *=af_bella"; * = bahasa lainnya).
        /// </summary>
        public static string ResolveVoice(string setting, string language)
        {
            setting = (setting ?? "").Trim();
            if (setting.IndexOf('=') < 0)
                return setting;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in setting.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0)
                    map[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim();
            }
            string voice;
            if (map.TryGetValue(language ?? "", out voice) || map.TryGetValue("*", out voice))
                return voice;
            return "";
        }

        public static async Task<byte[]> SynthesizeAsync(AppSettings s, string text, string language, double speed, CancellationToken ct)
        {
            Uri endpoint;
            if (!TryEndpoint(s.TtsUrl, out endpoint))
                throw new InvalidOperationException(L.T("tts.onlineBadUrl"));

            var body = new Dictionary<string, object>
            {
                { "model", string.IsNullOrWhiteSpace(s.TtsModel) ? "tts-1" : s.TtsModel.Trim() },
                { "input", text },
                { "response_format", "mp3" },
                { "speed", speed },
            };
            string voice = ResolveVoice(s.TtsVoice, language);
            if (voice.Length > 0)
                body["voice"] = voice;

            using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
            {
                request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(s.TtsKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.TtsKey.Trim());
                try
                {
                    using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                        if (!response.IsSuccessStatusCode)
                        {
                            string detail = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 200));
                            throw new InvalidOperationException(L.T("tts.onlineFailed", (int)response.StatusCode, detail));
                        }
                        if (bytes.Length == 0 || bytes.Length > MaxAudioBytes)
                            throw new InvalidOperationException(L.T("tts.onlineEmpty"));
                        return bytes;
                    }
                }
                catch (HttpRequestException ex)
                {
                    throw new InvalidOperationException(L.T("tts.onlineUnreachable", ex.Message));
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException(L.T("tts.onlineTimeout"));
                }
            }
        }
    }
}
