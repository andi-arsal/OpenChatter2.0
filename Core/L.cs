using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenChatter2._0.Core
{
    public class UiLanguage
    {
        public readonly string Code;
        /// <summary>Nama dalam bahasanya sendiri, untuk daftar pilihan.</summary>
        public readonly string Name;
        /// <summary>Nama dalam bahasa Inggris, untuk instruksi ke model.</summary>
        public readonly string EnglishName;
        public readonly string Wikipedia;
        public readonly bool RightToLeft;

        public UiLanguage(string code, string name, string englishName, string wikipedia, bool rightToLeft = false)
        {
            Code = code;
            Name = name;
            EnglishName = englishName;
            Wikipedia = wikipedia;
            RightToLeft = rightToLeft;
        }
    }

    /// <summary>
    /// Teks antarmuka. Satu file per bahasa di folder Lang (ditanam ke exe), format "kunci = teks",
    /// dengan {0}, {1} sebagai isian dan \n sebagai baris baru. Dipakai oleh C# dan halaman web.
    /// Kunci yang belum diterjemahkan memakai teks bahasa Indonesia.
    /// </summary>
    public static class L
    {
        public const string DefaultCode = "id";

        public static readonly UiLanguage[] All =
        {
            new UiLanguage("id", "Bahasa Indonesia", "Indonesian", "id"),
            new UiLanguage("ms", "Bahasa Melayu", "Malay", "ms"),
            new UiLanguage("en", "English", "English", "en"),
            new UiLanguage("de", "Deutsch", "German", "de"),
            new UiLanguage("es", "Español", "Spanish", "es"),
            new UiLanguage("fr", "Français", "French", "fr"),
            new UiLanguage("it", "Italiano", "Italian", "it"),
            new UiLanguage("tr", "Türkçe", "Turkish", "tr"),
            new UiLanguage("el", "Ελληνικά", "Greek", "el"),
            new UiLanguage("ru", "Русский", "Russian", "ru"),
            new UiLanguage("ar", "العربية", "Arabic", "ar", true),
            new UiLanguage("hi", "हिन्दी", "Hindi", "hi"),
            new UiLanguage("th", "ไทย", "Thai", "th"),
            new UiLanguage("zh-Hans", "简体中文", "Simplified Chinese", "zh"),
            new UiLanguage("zh-Hant", "繁體中文", "Traditional Chinese", "zh"),
            new UiLanguage("ja", "日本語", "Japanese", "ja"),
            new UiLanguage("ko", "한국어", "Korean", "ko")
        };

        private static Dictionary<string, string> fallback;
        private static Dictionary<string, string> strings;
        private static UiLanguage current = All[0];

        public static UiLanguage Current { get { return current; } }

        /// <summary>Semua teks bahasa yang dipakai (sudah digabung dengan cadangan).</summary>
        public static IDictionary<string, string> Strings
        {
            get
            {
                if (strings == null)
                    Use(current.Code);
                return strings;
            }
        }

        public static void Use(string code)
        {
            var language = All.FirstOrDefault(l => l.Code == code) ?? All[0];
            if (fallback == null)
                fallback = Load(DefaultCode);
            var merged = new Dictionary<string, string>(fallback);
            foreach (var pair in Load(language.Code))
                merged[pair.Key] = pair.Value;
            current = language;
            strings = merged;
        }

        public static string T(string key, params object[] args)
        {
            string text;
            if (!Strings.TryGetValue(key, out text))
                text = key;
            // Bukan string.Format: terjemahan boleh memuat kurung kurawal apa adanya.
            for (int i = 0; i < args.Length; i++)
                text = text.Replace("{" + i + "}", Convert.ToString(args[i]));
            return text;
        }

        private static Dictionary<string, string> Load(string code)
        {
            var result = new Dictionary<string, string>();
            using (var stream = typeof(L).Assembly.GetManifestResourceStream("lang/" + code + ".txt"))
            {
                if (stream == null)
                    return result;
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        int equals = line.IndexOf('=');
                        if (equals <= 0 || line[0] == '#')
                            continue;
                        result[line.Substring(0, equals).Trim()] =
                            line.Substring(equals + 1).Trim().Replace("\\n", "\n");
                    }
                }
            }
            return result;
        }
    }
}
