using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using OpenChatter2._0.Core;

namespace OpenChatter2._0.Host
{
    /// <summary>Logika aplikasi yang dipanggil halaman web lewat perintah, dan mengirim balik event.</summary>
    internal sealed class AppController : IDisposable
    {
        private const int MaxImageLength = 8 * 1024 * 1024;
        private static readonly Regex ImagePattern =
            new Regex(@"^data:image/(jpeg|png);base64,[A-Za-z0-9+/]+={0,2}$");
        private static readonly int[] ContextSizes = { 4096, 8192, 16384, 32768 };

        private readonly Form owner;
        private readonly Action<string, object> emit;
        private readonly LlamaEngine engine = new LlamaEngine();
        private readonly ChatService chatService;
        private readonly ChatStore store;
        private AppSettings settings = AppSettings.Load();

        private Generation generation;
        private CancellationTokenSource download;
        private CancellationTokenSource loading;

        // Path hanya boleh berasal dari dialog Windows, bukan dari teks yang dikirim halaman.
        private string pickedModelsFolder;
        private string pickedServerPath;

        private string statusState = "offline";
        private string statusText = "Offline";

        private class Generation
        {
            public Conversation Chat;
            public CancellationTokenSource Cancel = new CancellationTokenSource();
            public StringBuilder Answer = new StringBuilder();
            public string Status = "";
            public string Text = "";
        }

        public AppController(Form owner, Action<string, object> emit)
        {
            this.owner = owner;
            this.emit = emit;
            chatService = new ChatService(engine, () => settings);
            store = new ChatStore(ChatStore.DefaultFolder);
            store.ImportLegacy(AppPaths.HistoryFile);
            engine.Crashed += () =>
            {
                if (owner.IsHandleCreated && !owner.IsDisposed)
                    owner.BeginInvoke(new Action(() => SetStatus("error", "Engine berhenti, klik muat ulang")));
            };
        }

        public bool IsDownloading { get { return download != null; } }

        public async Task<object> HandleAsync(string command, JObject args)
        {
            switch (command)
            {
                case "init": return Init();
                case "chat.open": return OpenChat((string)args["id"]);
                case "chat.rename": return Rename((string)args["id"], (string)args["title"]);
                case "chat.delete": return Delete((string)args["id"]);
                case "chat.send": return Send((string)args["chatId"], (string)args["text"], (string)args["image"]);
                case "chat.stop":
                    generation?.Cancel.Cancel();
                    return null;
                case "models.list": return ModelList();
                case "models.reload":
                    await ReloadAsync();
                    return ModelList();
                case "model.load":
                    await LoadModelAsync(FindModel((string)args["path"]));
                    return ModelList();
                case "model.delete":
                    DeleteModel(FindModel((string)args["path"]));
                    return ModelList();
                case "engine.install":
                    await InstallEngineAsync();
                    return null;
                case "hf.search":
                    return await HuggingFace.SearchAsync(((string)args["query"] ?? "").Trim(), CancellationToken.None);
                case "hf.files":
                    return (await HuggingFace.ListGgufAsync((string)args["repo"], CancellationToken.None))
                        .Select(f => new { path = f.Path, size = f.Size }).ToList();
                case "download.start":
                    await DownloadAsync((string)args["repo"], (string)args["file"], (string)args["mmproj"]);
                    return ModelList();
                case "download.cancel":
                    download?.Cancel();
                    return null;
                case "settings.setSearchMode":
                    settings.SearchMode = (WebSearchMode)Math.Max(0, Math.Min(2, (int)args["mode"]));
                    settings.Save();
                    return null;
                case "settings.get": return SettingsView();
                case "settings.save":
                    await SaveSettingsAsync(args);
                    return SettingsView();
                case "settings.testSearch": return await TestSearchAsync(args);
                case "dialog.modelsFolder": return PickModelsFolder();
                case "dialog.serverPath": return PickServerPath();
                case "open.chatsFolder":
                    OpenFolder(store.Folder);
                    return null;
                case "open.modelsFolder":
                    OpenFolder(settings.EffectiveModelsFolder);
                    return null;
                case "open.link":
                    OpenWebLink((string)args["url"]);
                    return null;
                default:
                    throw new InvalidOperationException("Perintah tidak dikenal: " + command);
            }
        }

        // ------------------------------------------------------------------ awal

        private object Init()
        {
            return new
            {
                chats = store.List(),
                chatsFolder = store.Folder,
                models = ModelList(),
                settings = SettingsView(),
                status = StatusView(),
                recommended = ModelCatalog.Recommended.Select(m => new
                {
                    name = m.Name, repo = m.Repo, file = m.File, mmproj = m.MmProj,
                    gb = m.DownloadGb, description = m.Description
                }),
                engineBuild = LlamaEngine.Build,
                generatingChatId = generation?.Chat.Id
            };
        }

        /// <summary>Dipanggil sekali setelah halaman siap.</summary>
        public async Task ReloadAsync()
        {
            if (generation != null || loading != null)
                return;
            if (!File.Exists(LlamaEngine.ResolveServerPath(settings)))
            {
                SetStatus("engine-missing", string.IsNullOrWhiteSpace(settings.CustomServerPath)
                    ? "Engine belum terpasang"
                    : "Path llama-server tidak valid");
                return;
            }
            var models = ScanModels();
            var model = models.FirstOrDefault(m => m.Path == settings.LastModel) ?? models.FirstOrDefault();
            if (model == null)
            {
                engine.Stop();
                SetStatus("no-model", "Belum ada model");
                return;
            }
            await LoadModelAsync(model);
        }

        private async Task InstallEngineAsync()
        {
            if (download != null)
                throw new InvalidOperationException("Masih ada unduhan lain yang berjalan.");
            if (!string.IsNullOrWhiteSpace(settings.CustomServerPath))
                throw new InvalidOperationException("Kosongkan path llama-server di Pengaturan untuk memakai engine bawaan.");
            await RunDownloadAsync((progress, token) => LlamaEngine.InstallAsync(progress, token));
            await ReloadAsync();
        }

        // ------------------------------------------------------------------ model

        private List<LocalModel> ScanModels()
        {
            return ModelCatalog.ScanLocal(settings.EffectiveModelsFolder);
        }

        private object ModelList()
        {
            var memory = new MemoryStatus();
            bool known = GlobalMemoryStatusEx(memory);
            return new
            {
                current = engine.Model?.Path ?? settings.LastModel,
                loaded = engine.IsReady ? engine.Model?.Path : null,
                ramTotal = known ? memory.TotalPhys / 1073741824.0 : 0,
                ramFree = known ? memory.AvailPhys / 1073741824.0 : 0,
                items = ScanModels().Select(m => new
                {
                    path = m.Path, name = m.Name, vision = m.MmProjPath != null, size = m.Size
                })
            };
        }

        private LocalModel FindModel(string path)
        {
            var model = ScanModels().FirstOrDefault(m => m.Path == path);
            if (model == null)
                throw new InvalidOperationException("Model tidak ditemukan.");
            return model;
        }

        private async Task LoadModelAsync(LocalModel model)
        {
            if (generation != null)
                throw new InvalidOperationException("Hentikan jawaban yang sedang berjalan sebelum mengganti model.");
            if (loading != null)
                throw new InvalidOperationException("Model lain sedang dimuat.");

            loading = new CancellationTokenSource();
            SetStatus("loading", "Memuat " + model.Name + "...");
            try
            {
                await engine.StartAsync(model, settings, loading.Token);
                settings.LastModel = model.Path;
                settings.Save();
                SetStatus("ready", "Siap" + (engine.HasVision ? " • vision" : "") + (settings.UseGpu ? " • GPU" : " • CPU"));
            }
            catch (OperationCanceledException)
            {
                SetStatus("offline", "Offline");
            }
            catch (Exception)
            {
                SetStatus("error", "Gagal memuat model");
                throw;
            }
            finally
            {
                loading = null;
                emit("models", ModelList());
            }
        }

        private void DeleteModel(LocalModel model)
        {
            if (generation != null || loading != null || download != null)
                throw new InvalidOperationException("Tunggu proses yang berjalan selesai.");
            if (engine.Model != null && engine.Model.Path == model.Path)
            {
                engine.Stop();
                SetStatus("offline", "Offline");
            }
            // Hanya file yang dipilih; mmproj dan file lain di folder dibiarkan.
            File.Delete(model.Path);
        }

        private async Task DownloadAsync(string repo, string file, string mmproj)
        {
            if (download != null)
                throw new InvalidOperationException("Masih ada unduhan lain yang berjalan.");
            if (!HuggingFace.IsRepoId(repo) || string.IsNullOrEmpty(file))
                throw new ArgumentException("Repo atau file tidak valid.");

            // Tanpa mmproj yang disebut, pilih projector F16 dari repo bila ada (untuk gambar).
            if (mmproj == null)
            {
                var files = await HuggingFace.ListGgufAsync(repo, CancellationToken.None);
                mmproj = files.Where(f => Path.GetFileName(f.Path).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Path.IndexOf("F16", StringComparison.OrdinalIgnoreCase) >= 0)
                    .FirstOrDefault()?.Path;
            }

            string saved = null;
            await RunDownloadAsync(async (progress, token) =>
                saved = await HuggingFace.DownloadModelAsync(repo, file, mmproj,
                    settings.EffectiveModelsFolder, progress, token));
            if (saved == null)
                return;
            emit("toast", Path.GetFileName(saved) + " selesai diunduh.");
            if (!engine.IsReady && generation == null && loading == null &&
                File.Exists(LlamaEngine.ResolveServerPath(settings)))
                await LoadModelAsync(FindModel(saved));
        }

        private async Task RunDownloadAsync(Func<IProgress<DownloadProgress>, CancellationToken, Task> work)
        {
            download = new CancellationTokenSource();
            var current = download;
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (download == current)
                    emit("download", new
                    {
                        active = true, status = p.Status, received = p.Received, total = p.Total,
                        percent = p.Percent, speed = p.BytesPerSecond
                    });
            });
            emit("download", new { active = true, status = "Menyiapkan unduhan...", received = 0, total = 0, percent = 0, speed = 0 });
            try
            {
                await work(progress, current.Token);
            }
            finally
            {
                download = null;
                current.Dispose();
                emit("download", new { active = false });
            }
        }

        // ------------------------------------------------------------------ chat

        private Conversation Find(string id)
        {
            // Chat yang sedang dijawab memakai objek yang sama, agar perubahan tidak saling menimpa.
            return generation != null && generation.Chat.Id == id ? generation.Chat : store.Get(id);
        }

        private object OpenChat(string id)
        {
            var chat = Find(id);
            bool active = generation != null && generation.Chat == chat;
            return new
            {
                chat,
                generating = active ? new { status = generation.Status, text = generation.Text } : null
            };
        }

        private object Rename(string id, string title)
        {
            title = (title ?? "").Trim();
            if (title.Length == 0)
                throw new ArgumentException("Judul tidak boleh kosong.");
            var chat = Find(id);
            chat.Title = title.Length > 80 ? title.Substring(0, 80) : title;
            store.Save(chat);
            return store.List();
        }

        private object Delete(string id)
        {
            if (generation != null && generation.Chat.Id == id)
            {
                generation.Cancel.Cancel();
                generation.Chat = null; // jangan disimpan lagi setelah dibatalkan
                store.Delete(id);
                emit("generation.discarded", id);
            }
            else
            {
                store.Delete(id);
            }
            return store.List();
        }

        private object Send(string chatId, string text, string image)
        {
            text = (text ?? "").Trim();
            if (generation != null)
                throw new InvalidOperationException("Model masih menjawab di chat lain. Tunggu atau hentikan dulu.");
            if (!engine.IsReady || loading != null)
                throw new InvalidOperationException("Model belum siap.");
            if (image != null)
            {
                if (image.Length > MaxImageLength || !ImagePattern.IsMatch(image))
                    throw new ArgumentException("Gambar tidak valid atau terlalu besar.");
                if (!engine.HasVision)
                    throw new InvalidOperationException("Model ini tidak bisa membaca gambar. Pilih model berlabel [vision].");
            }
            if (text.Length == 0 && image == null)
                throw new ArgumentException("Pesan kosong.");

            var chat = string.IsNullOrEmpty(chatId) ? ChatStore.Create(MakeTitle(text)) : store.Get(chatId);

            // Bila aplikasi sempat mati saat menjawab, jaga urutan user/assistant tetap berselang-seling.
            var last = chat.Messages.LastOrDefault();
            if (last != null && last.Role == "user")
                chat.Messages.Add(new ChatMessage("assistant", "") { Note = "Tidak ada jawaban." });

            var message = new ChatMessage("user", text, image);
            chat.Messages.Add(message);
            chat.UpdatedAt = DateTime.Now;
            store.Save(chat);

            generation = new Generation { Chat = chat };
            var running = RunAsync(generation);
            return new { summary = ChatSummary.From(chat), message };
        }

        private async Task RunAsync(Generation current)
        {
            // Beri kesempatan balasan chat.send sampai ke halaman sebelum event pertama.
            await Task.Yield();
            string id = current.Chat.Id;
            string note = null;
            var output = new ThrottledOutput(current, id, emit);
            try
            {
                await chatService.AnswerAsync(current.Chat.Messages, settings.SearchMode, output,
                    current.Answer, current.Cancel.Token);
            }
            catch (OperationCanceledException)
            {
                note = "Dihentikan.";
            }
            catch (Exception ex)
            {
                // Batas teratas proses latar: error ditampilkan di chat, bukan menjatuhkan aplikasi.
                Trace.WriteLine(ex);
                note = ex is HttpRequestException || ex is IOException
                    ? "Koneksi ke engine llama.cpp terputus. Klik muat ulang."
                    : ex.Message;
            }
            finally
            {
                output.Dispose();
            }

            if (generation != current)
                return; // aplikasi sedang ditutup
            generation = null;
            current.Cancel.Dispose();
            if (current.Chat == null)
                return; // chat sudah dihapus

            var answer = Finish(current, note);
            emit("generation.done", new { chatId = id, message = answer, summary = ChatSummary.From(current.Chat) });
        }

        private ChatMessage Finish(Generation current, string note)
        {
            string content = current.Answer.ToString().Trim();
            if (content.Length == 0 && note == null)
                note = "Model tidak memberikan jawaban. Coba lagi.";
            var message = new ChatMessage("assistant", content) { Note = note };
            current.Chat.Messages.Add(message);
            current.Chat.UpdatedAt = DateTime.Now;
            try
            {
                store.Save(current.Chat);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                emit("toast", "Chat gagal disimpan: " + ex.Message);
            }
            return message;
        }

        private static string MakeTitle(string text)
        {
            string line = (text ?? "").Split('\n')[0].Trim();
            if (line.Length == 0)
                return "Chat gambar";
            return line.Length > 48 ? line.Substring(0, 48).TrimEnd() + "…" : line;
        }

        /// <summary>Membatasi event streaming (±12 kali per detik) agar halaman tetap lancar.</summary>
        private sealed class ThrottledOutput : IChatOutput, IDisposable
        {
            private readonly Generation generation;
            private readonly string chatId;
            private readonly Action<string, object> emit;
            private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 80 };
            private bool pending;

            public ThrottledOutput(Generation generation, string chatId, Action<string, object> emit)
            {
                this.generation = generation;
                this.chatId = chatId;
                this.emit = emit;
                timer.Tick += (s, e) => Flush();
                timer.Start();
            }

            public void Status(string text)
            {
                pending = false;
                generation.Status = text;
                generation.Text = "";
                emit("generation.status", new { chatId, text });
            }

            public void Update(string markdown)
            {
                generation.Status = "";
                generation.Text = markdown;
                pending = true;
            }

            private void Flush()
            {
                if (!pending)
                    return;
                pending = false;
                emit("generation.update", new { chatId, text = generation.Text });
            }

            public void Dispose()
            {
                timer.Dispose();
            }
        }

        // ------------------------------------------------------------------ pengaturan

        private object SettingsView()
        {
            // API key tidak pernah dikirim ke halaman; cukup tandanya saja.
            return new
            {
                cx = settings.GoogleCX,
                hasApiKey = !string.IsNullOrEmpty(settings.GoogleAPIKey),
                searchMode = (int)settings.SearchMode,
                useGpu = settings.UseGpu,
                thinking = settings.EnableThinking,
                contextSize = settings.ContextSize,
                contextSizes = ContextSizes,
                threads = settings.Threads,
                maxThreads = Environment.ProcessorCount,
                modelsFolder = settings.EffectiveModelsFolder,
                serverPath = settings.CustomServerPath
            };
        }

        private async Task SaveSettingsAsync(JObject args)
        {
            if (generation != null || loading != null || download != null)
                throw new InvalidOperationException("Tunggu jawaban atau unduhan selesai sebelum menyimpan.");

            string before = EngineSignature();
            string folder = (string)args["modelsFolder"] ?? "";
            string server = (string)args["serverPath"] ?? "";
            if (folder != "" && folder != settings.EffectiveModelsFolder && folder != pickedModelsFolder)
                throw new ArgumentException("Pilih folder model lewat tombol Pilih.");
            if (server != "" && server != settings.CustomServerPath && server != pickedServerPath)
                throw new ArgumentException("Pilih llama-server.exe lewat tombol Pilih.");

            settings.GoogleCX = ((string)args["cx"] ?? "").Trim();
            string key = ((string)args["apiKey"] ?? "").Trim();
            if ((bool?)args["clearApiKey"] == true)
                settings.GoogleAPIKey = "";
            else if (key.Length > 0)
                settings.GoogleAPIKey = key;

            settings.UseGpu = (bool)args["useGpu"];
            settings.EnableThinking = (bool)args["thinking"];
            int context = (int)args["contextSize"];
            if (ContextSizes.Contains(context))
                settings.ContextSize = context;
            settings.Threads = Math.Max(1, Math.Min(Environment.ProcessorCount, (int)args["threads"]));
            settings.ModelsFolder = folder == AppPaths.DefaultModelsDir ? "" : folder;
            settings.CustomServerPath = server;
            settings.Save();

            if (before != EngineSignature() || !engine.IsReady)
                await ReloadAsync();
            emit("models", ModelList());
        }

        private string EngineSignature()
        {
            return string.Join("|", settings.UseGpu, settings.ContextSize, settings.Threads,
                settings.EffectiveModelsFolder, settings.CustomServerPath);
        }

        private async Task<object> TestSearchAsync(JObject args)
        {
            string cx = ((string)args["cx"] ?? "").Trim();
            string key = ((string)args["apiKey"] ?? "").Trim();
            if (key.Length == 0)
                key = settings.GoogleAPIKey ?? "";
            if (cx.Length == 0 || key.Length == 0)
                throw new InvalidOperationException("Isi CX dan API Key dulu.");
            try
            {
                var results = await GoogleSearch.SearchAsync("llama.cpp", key, cx, CancellationToken.None);
                return new
                {
                    ok = results.Count > 0,
                    text = results.Count > 0
                        ? "Berhasil: " + results.Count + " hasil."
                        : "Terhubung, tapi 0 hasil. Cek konfigurasi situs PSE."
                };
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("Gagal terhubung ke Google.");
            }
        }

        private string PickModelsFolder()
        {
            using (var dialog = new FolderBrowserDialog { SelectedPath = settings.EffectiveModelsFolder })
                return dialog.ShowDialog(owner) == DialogResult.OK ? pickedModelsFolder = dialog.SelectedPath : null;
        }

        private string PickServerPath()
        {
            using (var dialog = new OpenFileDialog { Filter = "llama-server.exe|llama-server.exe" })
                return dialog.ShowDialog(owner) == DialogResult.OK ? pickedServerPath = dialog.FileName : null;
        }

        // ------------------------------------------------------------------ lain-lain

        private static void OpenFolder(string folder)
        {
            Directory.CreateDirectory(folder);
            Process.Start("explorer.exe", "\"" + folder + "\"");
        }

        /// <summary>Hanya http/https; teks dari model tidak boleh bisa membuka file atau protokol lain.</summary>
        public static void OpenWebLink(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return;
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }

        private object StatusView()
        {
            return new
            {
                state = statusState,
                text = statusText,
                vision = engine.IsReady && engine.HasVision
            };
        }

        private void SetStatus(string state, string text)
        {
            statusState = state;
            statusText = text;
            emit("status", StatusView());
        }

        /// <summary>Dipanggil saat jendela ditutup: jawaban yang belum selesai tetap disimpan.</summary>
        public void Dispose()
        {
            var running = generation;
            generation = null;
            if (running?.Chat != null)
                Finish(running, "Dihentikan karena aplikasi ditutup.");
            // Engine dimatikan dulu, baru dibatalkan: koneksi streaming yang sudah putus
            // tidak mungkin menahan thread UI saat dibatalkan.
            engine.Dispose();
            running?.Cancel.Cancel();
            download?.Cancel();
            loading?.Cancel();
        }

        [StructLayout(LayoutKind.Sequential)]
        private class MemoryStatus
        {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus status);
    }
}
