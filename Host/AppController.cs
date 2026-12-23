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
    internal sealed partial class AppController : IDisposable
    {
        private const int MaxImageLength = 8 * 1024 * 1024;
        private static readonly Regex ImagePattern =
            new Regex(@"^data:image/(jpeg|png);base64,[A-Za-z0-9+/]+={0,2}$");
        private static readonly int[] ContextSizes = { 4096, 8192, 16384, 32768 };
        private static readonly double[] SpeechSpeeds = { 0.8, 0.9, 1.0, 1.1, 1.25, 1.4 };

        private readonly Form owner;
        private readonly Action<string, object> emit;
        private readonly LlamaEngine engine = new LlamaEngine();
        // Pustaka native sherpa-onnx dipakai bersama oleh suara (TTS) dan pengenalan suara (STT).
        private readonly SherpaRuntime sherpa = new SherpaRuntime(Path.Combine(AppPaths.Root, "tts"),
            Path.Combine(Application.StartupPath, "voice"));
        private readonly SpeechEngine speech;
        private readonly SpeechRecognizer recognizer;
        private MicRecorder mic;
        private CancellationTokenSource recognizing;
        private readonly ChatService chatService;
        private readonly ChatStore store;
        private AppSettings settings = AppSettings.Load();

        private Generation generation;
        private CancellationTokenSource download;
        private CancellationTokenSource loading;

        // Path hanya boleh berasal dari dialog Windows, bukan dari teks yang dikirim halaman.
        private string pickedModelsFolder;
        private string pickedServerPath;
        private string pickedLoraFile;

        private string statusState = "offline";
        // Disimpan sebagai fungsi agar teksnya ikut berubah saat bahasa diganti.
        private Func<string> statusText = () => L.T("status.offline");

        private class Generation
        {
            public Conversation Chat;
            public CancellationTokenSource Cancel = new CancellationTokenSource();
            public StringBuilder Answer = new StringBuilder();
            public string Status = "";
            public string Text = "";
            public List<ImageHit> Images;
        }

        public AppController(Form owner, Action<string, object> emit)
        {
            ImageFinder.Prune(TimeSpan.FromDays(60));
            this.owner = owner;
            this.emit = emit;
            L.Use(settings.Language);
            speech = new SpeechEngine(sherpa, Path.Combine(AppPaths.Root, "tts"),
                Path.Combine(Application.StartupPath, "voice"));
            recognizer = new SpeechRecognizer(sherpa, Path.Combine(AppPaths.Root, "stt"));
            chatService = new ChatService(engine, () => settings);
            store = new ChatStore(ChatStore.DefaultFolder);
            store.ImportLegacy(AppPaths.HistoryFile);
            engine.Crashed += () =>
            {
                if (owner.IsHandleCreated && !owner.IsDisposed)
                    owner.BeginInvoke(new Action(() => SetStatus("error", () => L.T("status.crashed"))));
            };
            StartWhatsApp();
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
                case "speech.install":
                    await InstallSpeechAsync();
                    return SpeechView();
                case "speech.prepare": return PrepareSpeech((string)args["text"]);
                case "speech.synthesize":
                    return await SynthesizeAsync((string)args["text"], (string)args["language"]);
                case "stt.install":
                    await InstallSttAsync((string)args["model"]);
                    return SttView();
                case "stt.start":
                    StartListening();
                    return null;
                case "stt.stop":
                    return await StopListeningAsync((bool?)args["cancel"] == true);
                case "settings.setSearchMode":
                    settings.SearchMode = (WebSearchMode)Math.Max(0, Math.Min(2, (int)args["mode"]));
                    settings.Save();
                    return null;
                case "settings.setAgent":
                    settings.AgentMode = (bool)args["on"];
                    settings.Save();
                    return null;
                case "open.agentFolder":
                    OpenFolder(string.IsNullOrWhiteSpace(settings.AgentFolder) ? AgentTools.DefaultWorkspace : settings.AgentFolder);
                    return null;
                case "settings.get": return SettingsView();
                case "settings.save":
                    await SaveSettingsAsync(args);
                    return SettingsView();
                case "profile.get": return ProfileView(FindModel((string)args["path"]));
                case "profile.save":
                    await SaveProfileAsync(args);
                    return ProfileView(FindModel((string)args["path"]));
                case "profile.reset":
                    await ResetProfileAsync(FindModel((string)args["path"]));
                    return ProfileView(FindModel((string)args["path"]));
                case "dialog.loraFile": return PickLoraFile();
                case "dialog.modelsFolder": return PickModelsFolder();
                case "dialog.serverPath": return PickServerPath();
                case "open.chatsFolder":
                    OpenFolder(store.Folder);
                    return null;
                case "open.modelsFolder":
                    OpenFolder(settings.EffectiveModelsFolder);
                    return null;
                case "avatar.list": return Avatars.List();
                case "open.avatarsFolder":
                    Directory.CreateDirectory(Avatars.UserDir);
                    OpenFolder(Avatars.UserDir);
                    return null;
                case "call.mode":
                    chatService.VoiceCall = (bool)args["on"];
                    return null;
                case "open.link":
                    OpenWebLink((string)args["url"]);
                    return null;
                default:
                    if (command != null && command.StartsWith("wa.", StringComparison.Ordinal))
                        return await HandleWhatsAppAsync(command, args);
                    throw new InvalidOperationException(L.T("err.unknownCommand", command));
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
                recommended = RecommendedView(),
                language = LanguageView(),
                engineBuild = LlamaEngine.Build,
                generatingChatId = generation?.Chat.Id
            };
        }

        private static object RecommendedView()
        {
            return ModelCatalog.Recommended.Select(m => new
            {
                name = m.Name + "  (" + L.T(m.TagKey) + ")", repo = m.Repo, file = m.File, mmproj = m.MmProj,
                gb = m.DownloadGb, description = L.T(m.DescriptionKey)
            }).ToList();
        }

        private static object LanguageView()
        {
            // Teks dikirim sebagai daftar pasangan agar kunci tidak diubah ke camelCase oleh serializer.
            return new
            {
                code = L.Current.Code,
                rtl = L.Current.RightToLeft,
                strings = L.Strings.Select(p => new[] { p.Key, p.Value }).ToList()
            };
        }

        /// <summary>Dipanggil sekali setelah halaman siap.</summary>
        public async Task ReloadAsync()
        {
            if (generation != null || loading != null)
                return;
            if (!File.Exists(LlamaEngine.ResolveServerPath(settings)))
            {
                string key = string.IsNullOrWhiteSpace(settings.CustomServerPath)
                    ? "status.engineMissing"
                    : "status.badServerPath";
                SetStatus("engine-missing", () => L.T(key));
                return;
            }
            var models = ScanModels();
            var model = models.FirstOrDefault(m => m.Path == settings.LastModel) ?? models.FirstOrDefault();
            if (model == null)
            {
                engine.Stop();
                SetStatus("no-model", () => L.T("models.none"));
                return;
            }
            await LoadModelAsync(model);
        }

        private async Task InstallEngineAsync()
        {
            if (download != null)
                throw new InvalidOperationException(L.T("err.downloadBusy"));
            if (!string.IsNullOrWhiteSpace(settings.CustomServerPath))
                throw new InvalidOperationException(L.T("err.clearServerPath"));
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
                    path = m.Path, name = m.Name, vision = m.MmProjPath != null, size = m.Size,
                    customized = !settings.ProfileFor(m.Path).IsDefault
                })
            };
        }

        private LocalModel FindModel(string path)
        {
            var model = ScanModels().FirstOrDefault(m => m.Path == path);
            if (model == null)
                throw new InvalidOperationException(L.T("err.modelNotFound"));
            return model;
        }

        private async Task LoadModelAsync(LocalModel model)
        {
            if (generation != null)
                throw new InvalidOperationException(L.T("err.stopBeforeSwitch"));
            if (loading != null)
                throw new InvalidOperationException(L.T("err.otherLoading"));

            loading = new CancellationTokenSource();
            SetStatus("loading", () => L.T("status.loading", model.Name));
            try
            {
                await engine.StartAsync(model, settings, loading.Token);
                settings.LastModel = model.Path;
                settings.Save();
                string suffix = (engine.HasVision ? " • vision" : "") + (engine.UsesGpu ? " • GPU" : " • CPU")
                    + (engine.Profile.IsDefault ? "" : " • " + L.T("profile.badge"));
                SetStatus("ready", () => L.T("status.ready") + suffix);
            }
            catch (OperationCanceledException)
            {
                SetStatus("offline", () => L.T("status.offline"));
            }
            catch (Exception)
            {
                SetStatus("error", () => L.T("status.loadFailed"));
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
                throw new InvalidOperationException(L.T("err.waitProcess"));
            if (engine.Model != null && engine.Model.Path == model.Path)
            {
                engine.Stop();
                SetStatus("offline", () => L.T("status.offline"));
            }
            waAssistant.ReleaseModel(model.Path);
            // Hanya file yang dipilih; mmproj dan file lain di folder dibiarkan.
            File.Delete(model.Path);
            settings.SetProfile(model.Path, new ModelProfile());
            settings.Save();
        }

        private async Task DownloadAsync(string repo, string file, string mmproj)
        {
            if (download != null)
                throw new InvalidOperationException(L.T("err.downloadBusy"));
            if (!HuggingFace.IsRepoId(repo) || string.IsNullOrEmpty(file))
                throw new ArgumentException(L.T("err.badRepoOrFile"));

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
            emit("toast", L.T("download.finished", Path.GetFileName(saved)));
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
            emit("download", new { active = true, status = L.T("download.preparing"), received = 0, total = 0, percent = 0, speed = 0 });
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

        // ------------------------------------------------------------------ suara

        private object SpeechView()
        {
            return new
            {
                supported = settings.TtsProvider == "online" || SpeechEngine.IsSupportedSystem,
                // Efektif: suara yang sedang dipilih siap dipakai (lokal terpasang, atau endpoint online sudah diisi).
                installed = settings.TtsProvider == "online" ? OnlineSpeech.IsConfigured(settings) : speech.IsInstalled,
                localInstalled = speech.IsInstalled,
                provider = settings.TtsProvider == "online" ? "online" : "local",
                online = new { url = settings.TtsUrl, hasKey = !string.IsNullOrEmpty(settings.TtsKey), model = settings.TtsModel, voice = settings.TtsVoice },
                voice = settings.SpeechVoice,
                voices = SpeechEngine.Voices,
                speed = settings.SpeechSpeed,
                speeds = SpeechSpeeds,
                autoRead = settings.SpeechAutoRead,
                licenseUrl = SpeechEngine.LicenseUrl
            };
        }

        /// <summary>Hanya dipanggil setelah pengguna menyetujui lisensi model di halaman.</summary>
        private async Task InstallSpeechAsync()
        {
            if (download != null)
                throw new InvalidOperationException(L.T("err.downloadBusy"));
            await RunDownloadAsync((progress, token) => speech.InstallAsync(progress, token));
            if (speech.IsInstalled)
                emit("toast", L.T("tts.installDone"));
        }

        private object PrepareSpeech(string text)
        {
            string clean = SpeechText.Clean(text);
            if (clean.Length == 0)
                throw new InvalidOperationException(L.T("tts.nothing"));
            string language = SpeechText.DetectLanguage(clean, L.Current.Code);
            // Server online menentukan sendiri bahasa yang didukung.
            if (settings.TtsProvider != "online" && !SpeechText.IsSupported(language))
                throw new InvalidOperationException(L.T("tts.unsupported"));
            return new { language, chunks = SpeechText.Split(clean, language) };
        }

        private async Task<object> SynthesizeAsync(string text, string language)
        {
            bool online = settings.TtsProvider == "online";
            if (string.IsNullOrWhiteSpace(text) || text.Length > 1000 || (!online && !SpeechText.IsSupported(language)))
                throw new ArgumentException(L.T("tts.nothing"));
            if (online)
            {
                byte[] audio = await OnlineSpeech.SynthesizeAsync(settings, text, language, settings.SpeechSpeed, CancellationToken.None);
                return new { audio = Convert.ToBase64String(audio) };
            }
            byte[] wave = await speech.SynthesizeAsync(text, language, settings.SpeechVoice, (float)settings.SpeechSpeed);
            return new { audio = Convert.ToBase64String(wave) };
        }

        // ------------------------------------------------------------------ suara masuk (STT)

        private object SttView()
        {
            var devices = new List<string>();
            try { devices = MicRecorder.Devices(); }
            catch (DllNotFoundException) { }
            return new
            {
                supported = SherpaRuntime.IsSupportedSystem,
                installed = recognizer.IsInstalled(settings.SttModel),
                model = settings.SttModel,
                models = SpeechRecognizer.Models.Select(m => new
                {
                    id = m.Id,
                    name = L.T(m.NameKey, (int)Math.Round(m.DownloadBytes / 1048576.0)),
                    mb = (int)Math.Round(m.DownloadBytes / 1048576.0),
                    installed = recognizer.IsInstalled(m.Id)
                }).ToList(),
                language = settings.SttLanguage,
                languages = L.All.Select(l => new { code = l.Code, name = l.Name }),
                device = settings.SttDevice,
                devices,
                autoSend = settings.SttAutoSend
            };
        }

        private async Task InstallSttAsync(string modelId)
        {
            if (download != null)
                throw new InvalidOperationException(L.T("err.downloadBusy"));
            var model = SpeechRecognizer.Find(modelId);
            await RunDownloadAsync((progress, token) => recognizer.InstallAsync(model.Id, progress, token));
            if (recognizer.IsInstalled(model.Id))
            {
                settings.SttModel = model.Id;
                settings.Save();
                emit("toast", L.T("stt.installDone"));
            }
        }

        /// <summary>Kode bahasa Whisper dari pengaturan; kosong berarti dideteksi otomatis.</summary>
        private string SttLanguageCode()
        {
            string value = settings.SttLanguage;
            if (value == "auto")
                return "";
            if (value != "ui" && L.All.Any(l => l.Code == value))
                return SpeechRecognizer.WhisperLanguage(value);
            return SpeechRecognizer.WhisperLanguage(L.Current.Code);
        }

        private void PostToPage(Action action)
        {
            // Perekam berjalan di thread lain, sedangkan WebView hanya boleh dipakai dari thread tampilan.
            if (owner.IsHandleCreated && !owner.IsDisposed)
                owner.BeginInvoke(action);
        }

        private void StartListening()
        {
            if (mic != null || recognizing != null)
                throw new InvalidOperationException(L.T("stt.busy"));
            if (!recognizer.IsInstalled(settings.SttModel))
                throw new InvalidOperationException(L.T("stt.notReady"));

            var recorder = new MicRecorder();
            recorder.Level += level => PostToPage(() =>
            {
                if (mic == recorder)
                    emit("stt.level", new { level, seconds = recorder.Seconds });
            });
            recorder.LimitReached += () => PostToPage(() =>
            {
                if (mic == recorder)
                    emit("stt.limit", new { minutes = MicRecorder.MaxSeconds / 60 });
            });
            try
            {
                recorder.Start(settings.SttDevice);
            }
            catch
            {
                recorder.Dispose();
                throw;
            }
            mic = recorder;
        }

        /// <returns>Teks hasil pengenalan, atau null bila dibatalkan.</returns>
        private async Task<object> StopListeningAsync(bool cancel)
        {
            var recorder = mic;
            if (recorder == null)
                throw new InvalidOperationException(L.T("stt.busy"));
            mic = null;
            float[] samples;
            float peak;
            try
            {
                samples = recorder.Stop();
                peak = recorder.Peak;
            }
            finally
            {
                recorder.Dispose();
            }
            if (cancel)
                return null;
            if (samples.Length < MicRecorder.SampleRate * 0.4)
                throw new InvalidOperationException(L.T("stt.tooShort"));
            if (peak < 0.0005f)
                throw new InvalidOperationException(L.T("stt.noSignal"));

            recognizing = new CancellationTokenSource();
            try
            {
                string text = await recognizer.RecognizeAsync(samples, settings.SttModel, SttLanguageCode(), recognizing.Token);
                if (text.Length == 0)
                    throw new InvalidOperationException(L.T("stt.noSpeech"));
                return new { text };
            }
            finally
            {
                recognizing.Dispose();
                recognizing = null;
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
                throw new ArgumentException(L.T("err.titleEmpty"));
            var chat = Find(id);
            chat.Title = title.Length > 80 ? title.Substring(0, 80) : title;
            chat.AutoTitle = false;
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
                throw new InvalidOperationException(L.T("err.busyOtherChat"));
            if (!engine.IsReady || loading != null)
                throw new InvalidOperationException(L.T("err.notReady"));
            if (image != null)
            {
                if (image.Length > MaxImageLength || !ImagePattern.IsMatch(image))
                    throw new ArgumentException(L.T("err.badImage"));
                if (!engine.HasVision)
                    throw new InvalidOperationException(L.T("image.noVision"));
            }
            if (text.Length == 0 && image == null)
                throw new ArgumentException(L.T("err.emptyMessage"));

            Conversation chat;
            if (string.IsNullOrEmpty(chatId))
            {
                chat = ChatStore.Create(L.T("app.newChat"));
                chat.AutoTitle = true; // judul asli dibuat AI setelah jawaban pertama
            }
            else
                chat = store.Get(chatId);

            // Bila aplikasi sempat mati saat menjawab, jaga urutan user/assistant tetap berselang-seling.
            var last = chat.Messages.LastOrDefault();
            if (last != null && last.Role == "user")
                chat.Messages.Add(new ChatMessage("assistant", "") { Note = L.T("note.noAnswer") });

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
                note = L.T("note.stopped");
            }
            catch (Exception ex)
            {
                // Batas teratas proses latar: error ditampilkan di chat, bukan menjatuhkan aplikasi.
                Trace.WriteLine(ex);
                note = ex is HttpRequestException || ex is IOException
                    ? L.T("note.connectionLost")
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
            if (current.Chat.AutoTitle)
                await TitleChatAsync(current.Chat);
        }

        /// <summary>
        /// Meminta model membuat judul. Server hanya melayani satu permintaan, jadi pesan yang dikirim
        /// sementara itu cukup menunggu di antrean sebentar.
        /// </summary>
        private async Task TitleChatAsync(Conversation source)
        {
            var question = source.Messages.FirstOrDefault(m => m.Role == "user");
            var answer = source.Messages.FirstOrDefault(m => m.Role == "assistant");
            string title = null;
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                    title = await chatService.GenerateTitleAsync(question?.Content, answer?.Content, timeout.Token);
            }
            catch (Exception ex)
            {
                // Model diganti/dimatikan di tengah jalan: judul bukan hal penting, pakai cadangan.
                Trace.WriteLine(ex);
            }

            try
            {
                var chat = Find(source.Id); // diambil ulang: bisa sudah diganti nama atau dihapus
                if (!chat.AutoTitle)
                    return;
                chat.Title = title ?? MakeTitle(question?.Content);
                chat.AutoTitle = false;
                store.Save(chat);
                emit("chat.titled", ChatSummary.From(chat));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException ||
                                       ex is UnauthorizedAccessException)
            {
                Trace.WriteLine(ex);
            }
        }

        private ChatMessage Finish(Generation current, string note)
        {
            string content = current.Answer.ToString().Trim();
            if (content.Length == 0 && note == null)
                note = L.T("note.emptyAnswer");
            var message = new ChatMessage("assistant", content) { Note = note, Images = current.Images };
            current.Chat.Messages.Add(message);
            current.Chat.UpdatedAt = DateTime.Now;
            try
            {
                store.Save(current.Chat);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                emit("toast", L.T("err.saveChat", ex.Message));
            }
            return message;
        }

        private static string MakeTitle(string text)
        {
            string line = (text ?? "").Split('\n')[0].Trim();
            if (line.Length == 0)
                return L.T("chat.imageTitle");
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

            public void Images(List<ImageHit> images)
            {
                generation.Images = images;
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
            return new
            {
                language = L.Current.Code,
                languages = L.All.Select(l => new { code = l.Code, name = l.Name }),
                searchMode = (int)settings.SearchMode,
                agent = settings.AgentMode,
                speech = SpeechView(),
                stt = SttView(),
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
                throw new InvalidOperationException(L.T("err.waitBeforeSave"));

            string before = EngineSignature();
            string folder = (string)args["modelsFolder"] ?? "";
            string server = (string)args["serverPath"] ?? "";
            if (folder != "" && folder != settings.EffectiveModelsFolder && folder != pickedModelsFolder)
                throw new ArgumentException(L.T("err.pickFolder"));
            if (server != "" && server != settings.CustomServerPath && server != pickedServerPath)
                throw new ArgumentException(L.T("err.pickServer"));

            settings.UseGpu = (bool)args["useGpu"];
            settings.EnableThinking = (bool)args["thinking"];
            int context = (int)args["contextSize"];
            if (ContextSizes.Contains(context))
                settings.ContextSize = context;
            settings.Threads = Math.Max(1, Math.Min(Environment.ProcessorCount, (int)args["threads"]));
            settings.ModelsFolder = folder == AppPaths.DefaultModelsDir ? "" : folder;
            settings.CustomServerPath = server;
            if (args["speechVoice"] != null)
            {
                int voice = (int)args["speechVoice"];
                if (SpeechEngine.Voices.Contains(voice))
                    settings.SpeechVoice = voice;
                double speed = (double)args["speechSpeed"];
                if (SpeechSpeeds.Contains(speed))
                    settings.SpeechSpeed = speed;
                settings.SpeechAutoRead = (bool)args["speechAutoRead"];
            }
            if (args["ttsProvider"] != null)
            {
                string provider = (string)args["ttsProvider"];
                string url = ((string)args["ttsUrl"] ?? "").Trim();
                Uri endpoint;
                if (provider == "online" && !OnlineSpeech.TryEndpoint(url, out endpoint))
                    throw new ArgumentException(L.T("tts.onlineBadUrl"));
                settings.TtsProvider = provider == "online" ? "online" : "local";
                settings.TtsUrl = url;
                settings.TtsModel = ((string)args["ttsModel"] ?? "").Trim();
                settings.TtsVoice = ((string)args["ttsVoice"] ?? "").Trim();
                string key = (string)args["ttsKey"];
                if (!string.IsNullOrEmpty(key)) // kosong = pertahankan yang tersimpan
                    settings.TtsKey = key.Trim();
                if ((bool?)args["ttsKeyClear"] == true)
                    settings.TtsKey = "";
            }
            if (args["sttModel"] != null)
            {
                string model = (string)args["sttModel"];
                if (SpeechRecognizer.Models.Any(m => m.Id == model))
                    settings.SttModel = model;
                string spoken = (string)args["sttLanguage"];
                if (spoken == "ui" || spoken == "auto" || L.All.Any(l => l.Code == spoken))
                    settings.SttLanguage = spoken;
                string device = (string)args["sttDevice"] ?? "";
                settings.SttDevice = device.Length == 0 || MicRecorder.Devices().Contains(device) ? device : "";
                settings.SttAutoSend = (bool)args["sttAutoSend"];
            }
            string language = (string)args["language"];
            bool languageChanged = language != L.Current.Code && L.All.Any(l => l.Code == language);
            if (languageChanged)
                settings.Language = language;
            settings.Save();

            if (languageChanged)
            {
                L.Use(language);
                emit("language", new { language = LanguageView(), recommended = RecommendedView() });
                emit("status", StatusView());
            }

            if (before != EngineSignature() || !engine.IsReady)
                await ReloadAsync();
            emit("models", ModelList());
        }

        private string EngineSignature()
        {
            return string.Join("|", settings.UseGpu, settings.ContextSize, settings.Threads,
                settings.EffectiveModelsFolder, settings.CustomServerPath);
        }

        private string PickModelsFolder()
        {
            using (var dialog = new FolderBrowserDialog { SelectedPath = settings.EffectiveModelsFolder })
                return dialog.ShowDialog(owner) == DialogResult.OK ? pickedModelsFolder = dialog.SelectedPath : null;
        }

        // ------------------------------------------------------------------ profil model

        private static readonly int[] GpuChoices = { 0, 1, 2 };

        private object ProfileView(LocalModel model)
        {
            var p = settings.ProfileFor(model.Path);
            return new
            {
                path = model.Path,
                name = model.Name,
                systemPrompt = p.SystemPrompt ?? "",
                temperature = p.Temperature,
                topP = p.TopP,
                topK = p.TopK,
                repeatPenalty = p.RepeatPenalty,
                maxTokens = p.MaxTokens,
                contextSize = p.ContextSize,
                threads = p.Threads,
                gpu = p.Gpu,
                loraPath = p.LoraPath ?? "",
                loraScale = p.LoraScale,
                contextSizes = ContextSizes,
                maxThreads = Environment.ProcessorCount,
                globalContext = settings.ContextSize,
                globalThreads = settings.Threads,
                globalGpu = settings.UseGpu,
                customized = !p.IsDefault
            };
        }

        private async Task SaveProfileAsync(JObject args)
        {
            if (generation != null || loading != null)
                throw new InvalidOperationException(L.T("err.waitBeforeSave"));
            var model = FindModel((string)args["path"]);

            string lora = ((string)args["loraPath"] ?? "").Trim();
            var old = settings.ProfileFor(model.Path);
            if (lora != "" && !string.Equals(lora, old.LoraPath, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(lora, pickedLoraFile, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L.T("err.pickLora"));
            if (lora != "" && (!File.Exists(lora) || lora.IndexOf('"') >= 0 ||
                               !lora.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(L.T("profile.loraMissing", lora));

            int context = (int)args["contextSize"];
            int threads = (int)args["threads"];
            int gpu = (int)args["gpu"];
            var profile = new ModelProfile
            {
                SystemPrompt = Clip(((string)args["systemPrompt"] ?? "").Trim(), 4000),
                Temperature = Clamp((double)args["temperature"], 0, 2, ModelProfile.DefaultTemperature),
                TopP = Clamp((double)args["topP"], 0, 1, 0),
                TopK = (int)Clamp((int)args["topK"], 0, 200, 0),
                RepeatPenalty = Clamp((double)args["repeatPenalty"], 0, 2, 0),
                MaxTokens = (int)Clamp((int)args["maxTokens"], 0, 32768, 0),
                ContextSize = ContextSizes.Contains(context) ? context : 0,
                Threads = threads >= 1 && threads <= Environment.ProcessorCount ? threads : 0,
                Gpu = GpuChoices.Contains(gpu) ? gpu : 0,
                LoraPath = lora,
                LoraScale = Clamp((double)args["loraScale"], 0, 2, 1.0)
            };

            string before = old.LaunchSignature(settings);
            settings.SetProfile(model.Path, profile);
            settings.Save();

            bool isCurrent = engine.Model != null && string.Equals(engine.Model.Path, model.Path, StringComparison.OrdinalIgnoreCase);
            if (isCurrent && engine.IsReady && before != profile.LaunchSignature(settings))
                await LoadModelAsync(model);
            else if (isCurrent && engine.IsReady)
            {
                engine.ApplyProfile(profile); // sampling & system prompt berlaku tanpa memuat ulang
                SetStatus("ready", () => L.T("status.ready") + (engine.HasVision ? " • vision" : "") +
                    (engine.UsesGpu ? " • GPU" : " • CPU") + (profile.IsDefault ? "" : " • " + L.T("profile.badge")));
            }
            emit("models", ModelList());
        }

        private async Task ResetProfileAsync(LocalModel model)
        {
            if (generation != null || loading != null)
                throw new InvalidOperationException(L.T("err.waitBeforeSave"));
            var old = settings.ProfileFor(model.Path);
            var fresh = new ModelProfile();
            string before = old.LaunchSignature(settings);
            settings.SetProfile(model.Path, fresh);
            settings.Save();
            bool isCurrent = engine.Model != null && string.Equals(engine.Model.Path, model.Path, StringComparison.OrdinalIgnoreCase);
            if (isCurrent && engine.IsReady && before != fresh.LaunchSignature(settings))
                await LoadModelAsync(model);
            else if (isCurrent && engine.IsReady)
                engine.ApplyProfile(fresh);
            emit("models", ModelList());
        }

        private static double Clamp(double value, double min, double max, double fallback)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Max(min, Math.Min(max, value));
        }

        private static string Clip(string text, int max)
        {
            return text.Length > max ? text.Substring(0, max) : text;
        }

        private string PickLoraFile()
        {
            using (var dialog = new OpenFileDialog { Filter = "LoRA (*.gguf)|*.gguf" })
                return dialog.ShowDialog(owner) == DialogResult.OK ? pickedLoraFile = dialog.FileName : null;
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

        private const string AuthorEmailLink = "mailto:andi.arsal@outlook.co.id";

        /// <summary>
        /// Hanya http/https, ditambah satu alamat email pembuat di halaman Tentang;
        /// teks dari model tidak boleh bisa membuka file atau protokol lain.
        /// </summary>
        public static void OpenWebLink(string url)
        {
            string target;
            if (url == AuthorEmailLink)
            {
                target = AuthorEmailLink;
            }
            else
            {
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return;
                target = uri.AbsoluteUri;
            }
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // Mis. belum ada aplikasi email di Windows.
                throw new InvalidOperationException(ex.Message, ex);
            }
        }

        private object StatusView()
        {
            return new
            {
                state = statusState,
                text = statusText(),
                vision = engine.IsReady && engine.HasVision
            };
        }

        private void SetStatus(string state, Func<string> text)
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
                Finish(running, L.T("note.closed"));
            // Engine dimatikan dulu, baru dibatalkan: koneksi streaming yang sudah putus
            // tidak mungkin menahan thread UI saat dibatalkan.
            DisposeWhatsApp();
            engine.Dispose();
            speech.Dispose();
            mic?.Dispose();
            recognizing?.Cancel();
            recognizer.Dispose();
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
