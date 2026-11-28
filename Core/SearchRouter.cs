using System;
using System.Text.RegularExpressions;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Aturan pencarian otomatis, tiga lapis:
    /// 1) kata kunci yang jelas butuh info terkini, 2) model sendiri meminta pencarian
    /// lewat penanda [[CARI: ...]], 3) model mengaku tidak tahu.
    /// </summary>
    public static class SearchRouter
    {
        public const string Marker = "[[CARI:";

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        private static readonly Regex Fresh = new Regex(
            @"\b(terbaru|terkini|hari ini|saat ini|barusan|kemarin|minggu ini|bulan ini|tahun ini|" +
            @"berita|harga|kurs|cuaca|klasemen|skor (pertandingan|akhir)|jadwal (rilis|pertandingan|tayang)|" +
            @"cari(kan)? (di )?(internet|web|google)|latest|newest|today|yesterday|right now|" +
            @"this (week|month|year)|news|price of|weather)\b", Options);

        private static readonly Regex Unsure = new Regex(
            @"(saya\s+)?tidak\s+(tahu|mengetahui|mengenal|familiar)\b|" +
            @"(tidak|belum)\s+(memiliki|punya|mempunyai|ada|menemukan)\s+(informasi|data)|" +
            @"batas(an)?\s+(data\s+)?(pengetahuan|pelatihan|latihan)|(data|basis)\s+(latih|pelatihan|pengetahuan)\s+saya|" +
            @"knowledge\s+cut-?off|my\s+training\s+data|" +
            @"i\s+(do\s+not|don't)\s+(know|have\s+(any\s+)?(information|data|details))|" +
            @"i('m|\s+am)\s+not\s+(aware|familiar)", Options);

        private static readonly Regex MarkerAnywhere = new Regex(@"\[\[?\s*CARI\s*:\s*(?<q>[^\]\r\n]*)\]?\]?", Options);

        public static bool NeedsFreshInfo(string text, DateTime today)
        {
            // Teks panjang / berisi kode biasanya bahan tempelan, bukan pertanyaan berita.
            if (string.IsNullOrWhiteSpace(text) || text.Length > 400 || text.Contains("```"))
                return false;
            if (Fresh.IsMatch(text))
                return true;
            // Menyebut tahun berjalan atau tahun lalu.
            return Regex.IsMatch(text, @"\b(" + (today.Year - 1) + "|" + today.Year + @")\b");
        }

        public static bool LooksUnsure(string answer)
        {
            return !string.IsNullOrEmpty(answer) && answer.Length < 900 && Unsure.IsMatch(answer);
        }

        public static bool TryExtractMarker(string answer, out string query)
        {
            var match = MarkerAnywhere.Match(answer ?? "");
            query = match.Success ? match.Groups["q"].Value.Trim() : null;
            return match.Success;
        }

        /// <summary>True selama awal jawaban masih mungkin berupa penanda, sehingga belum boleh ditampilkan.</summary>
        public static bool MayBeMarker(string partial)
        {
            string head = (partial ?? "").TrimStart();
            if (head.Length <= Marker.Length)
                return Marker.StartsWith(head, StringComparison.OrdinalIgnoreCase);
            return head.StartsWith(Marker, StringComparison.OrdinalIgnoreCase);
        }

        public static string AutoInstruction()
        {
            return "Jika pertanyaan membutuhkan informasi terbaru (peristiwa, harga, versi, jadwal, jabatan), " +
                   "atau menyebut nama/istilah yang tidak kamu kenal dengan pasti, JANGAN menebak. " +
                   "Balas HANYA satu baris dengan format " + Marker + " kata kunci pencarian]] tanpa teks lain. " +
                   "Untuk pertanyaan umum, obrolan, coding, hitungan, atau penulisan, jawab langsung seperti biasa.";
        }
    }
}
