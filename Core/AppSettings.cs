using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json;

namespace OpenChatter2._0.Core
{
    public enum WebSearchMode { Auto = 0, Always = 1, Off = 2 }

    /// <summary>Lokasi data aplikasi. Di LocalAppData agar tidak hilang saat publish/update.</summary>
    public static class AppPaths
    {
        public static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenChatter2.0");

        public static string SettingsFile { get { return Path.Combine(Root, "settings.json"); } }
        public static string HistoryFile { get { return Path.Combine(Root, "history.json"); } }
        public static string ImagesDir { get { return Path.Combine(Root, "images"); } }
        public static string EngineDir { get { return Path.Combine(Root, "engine"); } }
        public static string EngineLog { get { return Path.Combine(Root, "engine.log"); } }
        public static string DefaultModelsDir { get { return Path.Combine(Root, "models"); } }

        /// <summary>Lokasi settings.json versi lama (di samping exe).</summary>
        public static string LegacySettingsFile { get { return Path.Combine(Application.StartupPath, "settings.json"); } }
    }

    /// <summary>
    /// Penyesuaian per model. Nilai 0 / kosong berarti "ikuti pengaturan umum" atau bawaan server.
    /// </summary>
    public class ModelProfile
    {
        public const double DefaultTemperature = 0.7;

        public string SystemPrompt { get; set; } = "";
        public double Temperature { get; set; } = DefaultTemperature;
        /// <summary>0 = bawaan server.</summary>
        public double TopP { get; set; }
        /// <summary>0 = bawaan server.</summary>
        public int TopK { get; set; }
        /// <summary>0 = bawaan server (tanpa penalti).</summary>
        public double RepeatPenalty { get; set; }
        /// <summary>0 = otomatis.</summary>
        public int MaxTokens { get; set; }
        /// <summary>0 = ikuti pengaturan umum.</summary>
        public int ContextSize { get; set; }
        /// <summary>0 = ikuti pengaturan umum.</summary>
        public int Threads { get; set; }
        /// <summary>0 = ikuti pengaturan umum, 1 = GPU, 2 = CPU.</summary>
        public int Gpu { get; set; }
        public string LoraPath { get; set; } = "";
        public double LoraScale { get; set; } = 1.0;

        [JsonIgnore]
        public bool IsDefault
        {
            get
            {
                return string.IsNullOrWhiteSpace(SystemPrompt) && Temperature == DefaultTemperature && TopP == 0 &&
                       TopK == 0 && RepeatPenalty == 0 && MaxTokens == 0 && ContextSize == 0 && Threads == 0 &&
                       Gpu == 0 && string.IsNullOrWhiteSpace(LoraPath);
            }
        }

        public int EffectiveContext(AppSettings s) { return Math.Max(2048, ContextSize > 0 ? ContextSize : s.ContextSize); }
        public int EffectiveThreads(AppSettings s) { return Math.Max(1, Threads > 0 ? Threads : s.Threads); }
        public bool EffectiveGpu(AppSettings s) { return Gpu == 0 ? s.UseGpu : Gpu == 1; }

        /// <summary>Berubah = server harus dijalankan ulang agar berlaku.</summary>
        public string LaunchSignature(AppSettings s)
        {
            return string.Join("|", EffectiveContext(s), EffectiveThreads(s), EffectiveGpu(s),
                LoraPath ?? "", string.IsNullOrWhiteSpace(LoraPath) ? 0 : LoraScale);
        }
    }

    /// <summary>Cara asisten bertindak untuk jenis pesan tertentu.</summary>
    public class WhatsAppRule
    {
        public string Name { get; set; } = "";
        /// <summary>Dipisah koma; cocok sebagai kata utuh, tanpa membedakan huruf besar.</summary>
        public string Keywords { get; set; } = "";
        /// <summary>Uraian kapan aturan dipakai; dinilai oleh AI bila tidak ada kata kunci yang cocok.</summary>
        public string When { get; set; } = "";
        public string Instructions { get; set; } = "";
        /// <summary>Path file model; kosong = model WhatsApp umum.</summary>
        public string Model { get; set; } = "";
    }

    /// <summary>WhatsApp API (whatsapp-bridge lokal) dan asisten balas otomatis.</summary>
    public class WhatsAppSettings
    {
        public bool Enabled { get; set; }
        public int Port { get; set; } = 8091;
        public string CountryCode { get; set; } = "62";
        /// <summary>Asisten membalas obrolan pribadi yang masuk. Mati kecuali dinyalakan pengguna.</summary>
        public bool Assistant { get; set; }
        public string Instructions { get; set; } = "";
        /// <summary>Model untuk balasan WhatsApp; kosong = model yang sedang dipakai aplikasi.</summary>
        public string Model { get; set; } = "";
        /// <summary>Diperiksa berurutan; aturan pertama yang cocok dipakai.</summary>
        public List<WhatsAppRule> Rules { get; set; } = new List<WhatsAppRule>();
        /// <summary>True = hanya membalas nomor di AllowList.</summary>
        public bool OnlyAllowed { get; set; }
        public string AllowList { get; set; } = "";
        public string IgnoreList { get; set; } = "";
        /// <summary>Asisten diam di obrolan itu selama ini setelah pemilik membalas sendiri.</summary>
        public int PauseMinutes { get; set; } = 30;
        public int MaxPerHour { get; set; } = 15;
    }

    public class AppSettings
    {
        /// <summary>Kode bahasa antarmuka, lihat L.All.</summary>
        public string Language { get; set; } = L.DefaultCode;
        public int SpeechVoice { get; set; } = 0;
        public double SpeechSpeed { get; set; } = 1.0;
        public bool SpeechAutoRead { get; set; } = false;
        /// <summary>"local" = Supertonic di komputer ini; "online" = endpoint kompatibel OpenAI.</summary>
        public string TtsProvider { get; set; } = "local";
        public string TtsUrl { get; set; } = "";
        public string TtsKey { get; set; } = "";
        public string TtsModel { get; set; } = "";
        /// <summary>Satu nama suara, atau peta per bahasa seperti "ja=jf_alpha, *=af_bella".</summary>
        public string TtsVoice { get; set; } = "";
        public string SttModel { get; set; } = "small";
        /// <summary>"ui" = bahasa antarmuka, "auto" = deteksi otomatis, atau kode bahasa (lihat L.All).</summary>
        public string SttLanguage { get; set; } = "ui";
        public string SttDevice { get; set; } = "";
        public bool SttAutoSend { get; set; } = false;
        public WebSearchMode SearchMode { get; set; } = WebSearchMode.Auto;
        public bool AgentMode { get; set; } = false;
        public WhatsAppSettings WhatsApp { get; set; } = new WhatsAppSettings();
        /// <summary>Folder kerja agent; kosong = AgentTools.DefaultWorkspace.</summary>
        public string AgentFolder { get; set; } = "";
        public string ModelsFolder { get; set; } = "";
        public string LastModel { get; set; } = "";
        public string CustomServerPath { get; set; } = "";
        public bool UseGpu { get; set; } = true;
        public bool EnableThinking { get; set; } = false;
        public int ContextSize { get; set; } = 8192;
        public int Threads { get; set; } = 6;
        /// <summary>Profil kustom per model, kuncinya path file model.</summary>
        public Dictionary<string, ModelProfile> Profiles { get; set; } = new Dictionary<string, ModelProfile>();

        /// <summary>Profil model; model tanpa profil memakai nilai bawaan (tidak pernah null).</summary>
        public ModelProfile ProfileFor(string modelPath)
        {
            if (modelPath != null && Profiles != null)
            {
                var pair = Profiles.FirstOrDefault(p => string.Equals(p.Key, modelPath, StringComparison.OrdinalIgnoreCase));
                if (pair.Value != null)
                    return pair.Value;
            }
            return new ModelProfile();
        }

        public void SetProfile(string modelPath, ModelProfile profile)
        {
            if (Profiles == null)
                Profiles = new Dictionary<string, ModelProfile>();
            foreach (var key in Profiles.Keys.Where(k => string.Equals(k, modelPath, StringComparison.OrdinalIgnoreCase)).ToList())
                Profiles.Remove(key);
            if (!profile.IsDefault)
                Profiles[modelPath] = profile;
        }

        [JsonIgnore]
        public string EffectiveModelsFolder
        {
            get { return string.IsNullOrWhiteSpace(ModelsFolder) ? AppPaths.DefaultModelsDir : ModelsFolder; }
        }

        public static AppSettings Load()
        {
            string file = File.Exists(AppPaths.SettingsFile) ? AppPaths.SettingsFile : AppPaths.LegacySettingsFile;
            if (!File.Exists(file))
                return new AppSettings();
            try
            {
                return JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(file)) ?? new AppSettings();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(L.T("err.settingsRead", ex.Message), "Open Chatter");
                return new AppSettings();
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(AppPaths.SettingsFile, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
    }
}
