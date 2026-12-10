using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Newtonsoft.Json;

namespace OpenChatter2._0.Core
{
    public class ChatMessage
    {
        public string Role { get; set; }
        public string Content { get; set; }
        /// <summary>Data URI (data:image/jpeg;base64,...) atau null.</summary>
        public string Image { get; set; }
        /// <summary>Keterangan untuk ditampilkan saja (error, dihentikan); tidak dikirim ke model.</summary>
        public string Note { get; set; }
        /// <summary>Gambar dari pencarian web (file di AppPaths.ImagesDir); hanya untuk ditampilkan.</summary>
        public List<ImageHit> Images { get; set; }

        public ChatMessage() { }

        public ChatMessage(string role, string content, string image = null)
        {
            Role = role;
            Content = content;
            Image = image;
        }
    }

    public class Conversation
    {
        public string Id { get; set; }
        public string Title { get; set; }
        /// <summary>True = judul masih sementara dan menunggu dibuat AI (belum diganti pengguna).</summary>
        public bool AutoTitle { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public List<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    }

    public class ChatSummary
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime UpdatedAt { get; set; }

        public static ChatSummary From(Conversation c)
        {
            return new ChatSummary { Id = c.Id, Title = c.Title, UpdatedAt = c.UpdatedAt };
        }
    }

    /// <summary>Satu file JSON per percakapan, secara default di Documents\OpenChatter\Chats.</summary>
    public class ChatStore
    {
        private static readonly Regex IdPattern = new Regex("^[a-f0-9]{32}$");
        private readonly Dictionary<string, ChatSummary> index = new Dictionary<string, ChatSummary>();

        public string Folder { get; }

        public static string DefaultFolder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "OpenChatter", "Chats");
            }
        }

        public ChatStore(string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                // File rusak atau asing dilewati, tidak dihapus.
                var conversation = Read(file);
                if (conversation != null && conversation.Id == Path.GetFileNameWithoutExtension(file))
                    index[conversation.Id] = ChatSummary.From(conversation);
            }
        }

        public List<ChatSummary> List()
        {
            return index.Values.OrderByDescending(s => s.UpdatedAt).ToList();
        }

        public static Conversation Create(string title)
        {
            return new Conversation
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
        }

        public Conversation Get(string id)
        {
            var conversation = index.ContainsKey(id ?? "") ? Read(PathFor(id)) : null;
            if (conversation == null)
                throw new InvalidOperationException(L.T("err.chatMissing"));
            return conversation;
        }

        public void Save(Conversation conversation)
        {
            string file = PathFor(conversation.Id);
            string temp = file + ".tmp";
            Directory.CreateDirectory(Folder);
            // Tulis ke file sementara dulu agar chat tidak rusak bila aplikasi mati di tengah jalan.
            File.WriteAllText(temp, JsonConvert.SerializeObject(conversation, Formatting.Indented));
            if (File.Exists(file))
                File.Replace(temp, file, null);
            else
                File.Move(temp, file);
            index[conversation.Id] = ChatSummary.From(conversation);
        }

        /// <summary>Chat dipindahkan ke Recycle Bin sehingga masih bisa dipulihkan.</summary>
        public void Delete(string id)
        {
            string file = PathFor(id);
            if (File.Exists(file))
                FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            index.Remove(id);
        }

        /// <summary>Memindahkan riwayat satu-chat dari versi sebelumnya.</summary>
        public void ImportLegacy(string historyFile)
        {
            if (!File.Exists(historyFile))
                return;
            try
            {
                var messages = JsonConvert.DeserializeObject<List<ChatMessage>>(File.ReadAllText(historyFile));
                DateTime updated = File.GetLastWriteTime(historyFile);

                // Diganti nama dulu, dengan nama unik, agar riwayat yang sama tidak terimpor dua kali.
                string imported = historyFile + ".imported-" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
                File.Move(historyFile, imported);

                if (messages != null && messages.Count > 0)
                {
                    var conversation = Create(L.T("chat.legacyTitle"));
                    conversation.Messages = messages;
                    conversation.UpdatedAt = updated;
                    Save(conversation);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("Impor riwayat lama gagal: " + ex.Message);
            }
        }

        private string PathFor(string id)
        {
            // ID berasal dari halaman web, jadi divalidasi agar tidak bisa keluar folder.
            if (!IdPattern.IsMatch(id ?? ""))
                throw new ArgumentException(L.T("err.badChatId"));
            return Path.Combine(Folder, id + ".json");
        }

        private static Conversation Read(string file)
        {
            try
            {
                var conversation = JsonConvert.DeserializeObject<Conversation>(File.ReadAllText(file));
                if (conversation == null || !IdPattern.IsMatch(conversation.Id ?? ""))
                    return null;
                if (conversation.Messages == null)
                    conversation.Messages = new List<ChatMessage>();
                return conversation;
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("Chat " + file + ": " + ex.Message);
                return null;
            }
        }
    }
}
