using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenChatter2._0.Core
{
    /// <summary>Menyiapkan jawaban (markdown) untuk dibacakan: dibersihkan, dikenali bahasanya, dipotong per kalimat.</summary>
    public static class SpeechText
    {
        private const int MaxLength = 20000;

        /// <summary>Bahasa Supertonic 3 yang juga ada di antarmuka aplikasi.</summary>
        private static readonly HashSet<string> Supported = new HashSet<string>
        {
            "id", "en", "de", "es", "fr", "it", "tr", "el", "ru", "ar", "hi", "ja", "ko"
        };

        public static bool IsSupported(string language)
        {
            return language != null && Supported.Contains(language);
        }

        // ------------------------------------------------------------------ pembersihan

        public static string Clean(string markdown)
        {
            string text = (markdown ?? "").Replace("\r\n", "\n");
            if (text.Length > MaxLength)
                text = text.Substring(0, MaxLength);

            // Blok kode (termasuk yang belum ditutup) tidak enak didengar.
            text = Regex.Replace(text, @"(?ms)^\s*(```|~~~).*?(^\s*\1[^\n]*$|\z)", " ");

            var lines = text.Split('\n').ToList();
            // Daftar sumber hasil pencarian beserta judulnya, mis. "**Sumber:**" lalu "[1] Judul - https://...".
            var source = new Regex(@"^\s*\[\d+\]\s.*https?://");
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                if (!source.IsMatch(lines[i]))
                    continue;
                lines.RemoveAt(i);
                int header = i - 1;
                while (header >= 0 && lines[header].Trim().Length == 0)
                    header--;
                if (header >= 0 && Regex.IsMatch(lines[header].Trim(), @"^\*\*[^*]{1,40}\*\*$") &&
                    (i >= lines.Count || !source.IsMatch(lines[i])) && !lines.Take(header).Any(source.IsMatch))
                    lines.RemoveAt(header);
            }

            var result = new StringBuilder();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.StartsWith(">", StringComparison.Ordinal))
                    continue; // keterangan aplikasi (header pencarian, peringatan)
                if (Regex.IsMatch(line, @"^\|?[\s:|-]+\|?$"))
                    continue; // garis pemisah tabel atau garis horizontal
                if (line.StartsWith("|", StringComparison.Ordinal))
                    line = string.Join(", ", line.Trim('|').Split('|').Select(c => c.Trim()).Where(c => c.Length > 0));

                line = Regex.Replace(line, @"!\[[^\]]*\]\([^)]*\)", " ");
                line = Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");
                line = Regex.Replace(line, @"https?://\S+|www\.\S+", " ");
                line = Regex.Replace(line, @"</?[A-Za-z][^>]*>", " ");
                line = Regex.Replace(line, @"\[\d+(\s*,\s*\d+)*\]", ""); // rujukan [1]
                line = Regex.Replace(line, @"^(#{1,6}\s+|[-*+]\s+)", "");
                line = Regex.Replace(line, @"\*{1,3}|`|~~|__", "");
                line = line.Replace('_', ' ');
                line = RemoveSymbols(line);
                line = Regex.Replace(line, @"\s+", " ").Trim();
                line = Regex.Replace(line, @"\s+([.,;:!?])", "$1");
                if (!line.Any(char.IsLetterOrDigit))
                    continue;
                // Judul dan butir daftar diberi titik agar ada jeda.
                if (".!?:;,。！？：；、…؟।".IndexOf(line[line.Length - 1]) < 0)
                    line += ".";
                result.Append(line).Append('\n');
            }
            return result.ToString().Trim();
        }

        /// <summary>Membuang emoji dan simbol hiasan.</summary>
        private static string RemoveSymbols(string line)
        {
            var kept = new StringBuilder(line.Length);
            foreach (char c in line)
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == UnicodeCategory.Surrogate || category == UnicodeCategory.OtherSymbol ||
                    c == '️' || c == '‍')
                    continue;
                kept.Append(c);
            }
            return kept.ToString();
        }

        // ------------------------------------------------------------------ pengenalan bahasa

        private static readonly Dictionary<string, HashSet<string>> CommonWords = new Dictionary<string, string>
        {
            { "id", "yang dan di ke dari ini itu dengan untuk tidak adalah saya anda akan bisa pada juga atau karena sudah apa halo silakan" },
            { "en", "the and is are of to in that it you for with this not be have as on can your what hello" },
            { "de", "der die das und ist nicht ich du sie ein eine mit für auf zu den es auch wird kann hallo" },
            { "es", "el la los las y es en que de un una para con no por se del como está hola puede" },
            { "fr", "le la les et est des une un que de pour avec ne pas dans vous je ce sur qui bonjour" },
            { "it", "il lo la gli le e è che di un una per con non sono nel come anche ciao questo della" },
            { "tr", "ve bir bu için ile değil olarak daha çok ne de da gibi ama olan merhaba size ben sen" }
        }.ToDictionary(p => p.Key, p => new HashSet<string>(p.Value.Split(' ')));

        /// <param name="uiLanguage">Bahasa antarmuka, dipakai bila teksnya tidak cukup jelas.</param>
        /// <returns>Kode bahasa; bisa kode yang tidak didukung ("zh", "th", "ms").</returns>
        public static string DetectLanguage(string text, string uiLanguage)
        {
            var counts = new Dictionary<string, int>();
            Action<string> count = key => counts[key] = (counts.ContainsKey(key) ? counts[key] : 0) + 1;
            foreach (char c in text ?? "")
            {
                if (c >= 0x3040 && c <= 0x30FF) count("kana");
                else if (c >= 0x4E00 && c <= 0x9FFF || c >= 0x3400 && c <= 0x4DBF) count("han");
                else if (c >= 0xAC00 && c <= 0xD7AF || c >= 0x1100 && c <= 0x11FF) count("ko");
                else if (c >= 0x0E00 && c <= 0x0E7F) count("th");
                else if (c >= 0x0600 && c <= 0x06FF || c >= 0x0750 && c <= 0x077F) count("ar");
                else if (c >= 0x0400 && c <= 0x04FF) count("ru");
                else if (c >= 0x0370 && c <= 0x03FF || c >= 0x1F00 && c <= 0x1FFF) count("el");
                else if (c >= 0x0900 && c <= 0x097F) count("hi");
                else if (char.IsLetter(c)) count("latin");
            }
            if (counts.ContainsKey("kana"))
            {
                // Kanji dan kana sama-sama bagian dari teks Jepang.
                counts["ja"] = counts["kana"] + (counts.ContainsKey("han") ? counts["han"] : 0);
                counts.Remove("kana");
                counts.Remove("han");
            }
            if (counts.Count == 0)
                return Fallback(uiLanguage);

            // Aksara Latin dihitung per huruf, jadi aksara CJK diberi bobot lebih agar istilah Latin tidak menang.
            string script = counts.OrderByDescending(p => p.Value * (p.Key == "ja" || p.Key == "ko" || p.Key == "han" ? 2 : 1))
                .First().Key;
            if (script == "han")
                return "zh";
            if (script != "latin")
                return script;

            var words = Regex.Matches((text ?? "").ToLowerInvariant(), @"\p{L}+").Cast<Match>().Select(m => m.Value).ToList();
            var best = CommonWords.Select(p => new { p.Key, Score = words.Count(p.Value.Contains) })
                .OrderByDescending(p => p.Score).ThenByDescending(p => p.Key == uiLanguage).First();
            if (best.Score == 0 || best.Score < 2 && words.Count > 6)
                return Fallback(uiLanguage);
            // Melayu dan Indonesia berbagi banyak kata; hormati pilihan antarmuka.
            return best.Key == "id" && uiLanguage == "ms" ? "ms" : best.Key;
        }

        private static string Fallback(string uiLanguage)
        {
            if (uiLanguage == "ms")
                return "ms";
            return CommonWords.ContainsKey(uiLanguage ?? "") ? uiLanguage : "en";
        }

        // ------------------------------------------------------------------ pemotongan

        /// <summary>
        /// Memotong menjadi bagian pendek. Bagian pertama dibuat singkat supaya suara cepat mulai;
        /// bagian berikutnya digabung agar intonasinya mengalir.
        /// </summary>
        public static List<string> Split(string text, string language)
        {
            int target = language == "ja" ? 90 : 200;
            int limit = language == "ja" ? 130 : 300;

            var sentences = new List<string>();
            foreach (string part in Regex.Split(text ?? "", @"(?<=[.!?؟।…])\s+|(?<=[。！？])|\n+"))
            {
                string rest = part.Trim();
                while (rest.Length > limit)
                {
                    int cut = rest.LastIndexOfAny(new[] { ',', ';', ':', '、', '，', '،' }, limit - 1);
                    if (cut < limit / 3)
                        cut = rest.LastIndexOf(' ', limit - 1);
                    if (cut < limit / 3)
                        cut = limit - 1;
                    sentences.Add(rest.Substring(0, cut + 1).Trim());
                    rest = rest.Substring(cut + 1).Trim();
                }
                if (rest.Any(char.IsLetterOrDigit))
                    sentences.Add(rest);
            }

            var chunks = new List<string>();
            foreach (string sentence in sentences)
            {
                int last = chunks.Count - 1;
                int allowed = last == 0 ? 40 : target;
                if (last >= 0 && (chunks[last].Length + sentence.Length + 1 <= allowed ||
                                  last == 0 && chunks[0].Length < 25 && chunks[0].Length + sentence.Length < limit))
                    chunks[last] += (language == "ja" ? "" : " ") + sentence;
                else
                    chunks.Add(sentence);
            }
            return chunks;
        }
    }
}
