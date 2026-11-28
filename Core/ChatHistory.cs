using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace OpenChatter2._0.Core
{
    public class ChatMessage
    {
        public string Role { get; set; }
        public string Content { get; set; }
        /// <summary>Data URI (data:image/jpeg;base64,...) atau null.</summary>
        public string Image { get; set; }

        public ChatMessage() { }

        public ChatMessage(string role, string content, string image = null)
        {
            Role = role;
            Content = content;
            Image = image;
        }
    }

    public static class ChatHistory
    {
        public static List<ChatMessage> Load()
        {
            try
            {
                if (File.Exists(AppPaths.HistoryFile))
                    return JsonConvert.DeserializeObject<List<ChatMessage>>(File.ReadAllText(AppPaths.HistoryFile))
                           ?? new List<ChatMessage>();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine("History: " + ex.Message);
            }
            return new List<ChatMessage>();
        }

        public static void Save(List<ChatMessage> messages)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(AppPaths.HistoryFile, JsonConvert.SerializeObject(messages));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine("History: " + ex.Message);
            }
        }
    }
}
