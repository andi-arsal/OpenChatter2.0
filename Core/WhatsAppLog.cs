using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;

namespace OpenChatter2._0.Core
{
    public class WhatsAppLogEntry
    {
        public DateTime Time { get; set; }
        public string Number { get; set; }
        public string Name { get; set; }
        /// <summary>manual, test, atau assistant.</summary>
        public string Kind { get; set; }
        /// <summary>Nama aturan balasan yang dipakai, bila ada.</summary>
        public string Rule { get; set; }
        public string Model { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }
    }

    /// <summary>Riwayat 200 pengiriman terakhir. Isi pesan sengaja tidak disimpan.</summary>
    public static class WhatsAppLog
    {
        private const int Limit = 200;

        private static string FilePath { get { return Path.Combine(WhatsAppBridge.WorkDir, "log.json"); } }

        /// <summary>Terbaru di depan.</summary>
        public static List<WhatsAppLogEntry> Read()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonConvert.DeserializeObject<List<WhatsAppLogEntry>>(File.ReadAllText(FilePath))
                           ?? new List<WhatsAppLogEntry>();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("Riwayat WhatsApp: " + ex.Message);
            }
            return new List<WhatsAppLogEntry>();
        }

        public static void Add(string number, string name, string kind, string error,
            string rule = null, string model = null)
        {
            var entries = Read();
            entries.Insert(0, new WhatsAppLogEntry
            {
                Time = DateTime.Now, Number = number, Name = name, Kind = kind, Ok = error == null, Error = error, Rule = rule, Model = model
            });
            if (entries.Count > Limit)
                entries.RemoveRange(Limit, entries.Count - Limit);
            try
            {
                Directory.CreateDirectory(WhatsAppBridge.WorkDir);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(entries));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("Riwayat WhatsApp: " + ex.Message);
            }
        }
    }
}
