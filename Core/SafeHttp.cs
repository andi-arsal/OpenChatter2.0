using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace OpenChatter2._0.Core
{
    public class SafeResponse
    {
        public byte[] Bytes;
        public string ContentType;
        public Uri FinalUri;
    }

    /// <summary>
    /// GET untuk alamat yang berasal dari web (hasil pencarian, pilihan model). Menolak localhost dan
    /// jaringan privat, memeriksa ulang setiap redirect, dan membatasi ukuran serta waktu.
    /// </summary>
    public static class SafeHttp
    {
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenChatter/2.0");
            return client;
        }

        /// <returns>Null bila kode HTTP bukan sukses atau tipe isi ditolak <paramref name="typeAllowed"/>.</returns>
        /// <exception cref="InvalidOperationException">Alamat tidak boleh diakses.</exception>
        public static async Task<SafeResponse> GetAsync(Uri uri, int maxBytes, TimeSpan timeout,
            Func<string, bool> typeAllowed, CancellationToken ct)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linked.CancelAfter(timeout);
                // Redirect diikuti manual agar setiap tujuan diperiksa ulang.
                for (int hop = 0; hop < 4; hop++)
                {
                    CheckScheme(uri);
                    await EnsurePublicHostAsync(uri);
                    using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                    using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token))
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400 && response.Headers.Location != null)
                        {
                            uri = new Uri(uri, response.Headers.Location);
                            continue;
                        }
                        if (!response.IsSuccessStatusCode)
                            return null;
                        string type = response.Content.Headers.ContentType?.MediaType ?? "";
                        if (!typeAllowed(type))
                            return null;

                        using (var stream = await response.Content.ReadAsStreamAsync())
                        {
                            var buffer = new byte[maxBytes];
                            int total = 0, read;
                            while (total < buffer.Length &&
                                   (read = await stream.ReadAsync(buffer, total, buffer.Length - total, linked.Token)) > 0)
                                total += read;
                            Array.Resize(ref buffer, total);
                            return new SafeResponse { Bytes = buffer, ContentType = type, FinalUri = uri };
                        }
                    }
                }
                return null;
            }
        }

        private static void CheckScheme(Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("only http(s) addresses are allowed.");
        }

        private static async Task EnsurePublicHostAsync(Uri uri)
        {
            IPAddress literal;
            IPAddress[] addresses = IPAddress.TryParse(uri.Host, out literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(uri.Host);
            foreach (var ip in addresses)
            {
                if (IsPrivate(ip))
                    throw new InvalidOperationException("access to local or private network addresses is blocked.");
            }
        }

        private static bool IsPrivate(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
    }
}
