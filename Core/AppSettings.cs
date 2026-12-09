using System;
using System.IO;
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

    public class AppSettings
    {
        /// <summary>Kode bahasa antarmuka, lihat L.All.</summary>
        public string Language { get; set; } = L.DefaultCode;
        public int SpeechVoice { get; set; } = 0;
        public double SpeechSpeed { get; set; } = 1.0;
        public bool SpeechAutoRead { get; set; } = false;
        public string SttModel { get; set; } = "small";
        /// <summary>"ui" = bahasa antarmuka, "auto" = deteksi otomatis, atau kode bahasa (lihat L.All).</summary>
        public string SttLanguage { get; set; } = "ui";
        public string SttDevice { get; set; } = "";
        public bool SttAutoSend { get; set; } = false;
        public WebSearchMode SearchMode { get; set; } = WebSearchMode.Auto;
        public bool AgentMode { get; set; } = false;
        /// <summary>Folder kerja agent; kosong = AgentTools.DefaultWorkspace.</summary>
        public string AgentFolder { get; set; } = "";
        public string ModelsFolder { get; set; } = "";
        public string LastModel { get; set; } = "";
        public string CustomServerPath { get; set; } = "";
        public bool UseGpu { get; set; } = true;
        public bool EnableThinking { get; set; } = false;
        public int ContextSize { get; set; } = 8192;
        public int Threads { get; set; } = 6;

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
