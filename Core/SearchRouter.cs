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

        // Kata kunci "butuh info terkini" untuk bahasa antarmuka lainnya.
        private static readonly Regex FreshWords = new Regex(
            @"(?<!\p{L})(" +
            // Melayu, Jerman, Spanyol, Prancis, Italia, Turki
            @"cuaca|berita|terkini|neueste[nrs]?|aktuell(e|en|er|es)?|heute|nachrichten|wetter|wechselkurs|" +
            @"últim[oa]s?|hoy|noticias|precio|actualmente|dernières?|derniers?|aujourd['’]hui|actualités|météo|actuel(le)?|" +
            @"ultim[eoia]|oggi|notizie|prezzo|attuale|attualmente|bugün|güncel|haber(ler)?|fiyat[ıi]?|hava durumu|döviz|" +
            // Rusia, Yunani, Arab
            @"сегодня|новости|последн(ий|яя|ие|юю)|курс|погода|цена|сейчас|" +
            @"σήμερα|νέα|ειδήσεις|τιμή|καιρός|τελευταί(α|ος|ο)|" +
            @"اليوم|أخبار|آخر|أحدث|سعر|الطقس|حالياً|حاليا" +
            @")(?!\p{L})", Options);

        // Bahasa tanpa spasi antarkata atau dengan tanda gabung: tanpa batas kata.
        private static readonly Regex FreshScripts = new Regex(
            "今天|今日|最新|新闻|新聞|价格|價格|天气|天氣|汇率|匯率|目前|现在|現在|" +
            "ニュース|価格|天気|為替|" +
            "오늘|최신|뉴스|가격|날씨|환율|현재|" +
            "วันนี้|ล่าสุด|ข่าว|ราคา|อากาศ|ปัจจุบัน|" +
            "आज|ताज़ा|ताजा|नवीनतम|समाचार|कीमत|मौसम|वर्तमान", Options);

        public static bool NeedsFreshInfo(string text, DateTime today)
        {
            // Teks panjang / berisi kode biasanya bahan tempelan, bukan pertanyaan berita.
            if (string.IsNullOrWhiteSpace(text) || text.Length > 400 || text.Contains("```"))
                return false;
            if (Fresh.IsMatch(text) || FreshWords.IsMatch(text) || FreshScripts.IsMatch(text))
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
            return "If the question needs up-to-date information (events, prices, versions, schedules, who holds " +
                   "an office), or mentions a name or term you do not know for certain, do NOT guess. " +
                   "Reply with ONLY one line in the form " + Marker + " search keywords]] and nothing else. " +
                   "For general questions, small talk, coding, math, or writing, answer directly as usual.";
        }
    }
}
