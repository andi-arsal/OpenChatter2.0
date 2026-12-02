using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SherpaOnnx;

namespace OpenChatter2._0.Core
{
    public sealed class SttFile
    {
        public string Name;
        public long Size;
        public string Sha256;
        public string Url;
    }

    public sealed class SttModel
    {
        public string Id;
        public string NameKey;
        public string Prefix;      // awalan nama file model, mis. "small"
        public SttFile[] Files;

        public long DownloadBytes { get { return Files.Sum(f => f.Size); } }
    }

    /// <summary>
    /// Suara ke teks offline: OpenAI Whisper (int8) lewat sherpa-onnx, dengan Silero VAD untuk membuang keheningan.
    /// Tidak ikut di dalam exe; diunduh dari Hugging Face dan GitHub dengan revisi dan SHA-256 yang dikunci.
    /// Rekaman hanya ada di memori dan tidak pernah disimpan atau dikirim ke mana pun.
    /// </summary>
    public sealed class SpeechRecognizer : IDisposable
    {
        public const int SampleRate = 16000;
        private const int Threads = 3; // lebih banyak thread tidak mempercepat pada uji, dan model chat juga butuh CPU
        private const float MaxChunkSeconds = 28f; // Whisper memproses jendela 30 detik

        private const string VadFile = "silero_vad.onnx";
        private static readonly SttFile Vad = new SttFile
        {
            Name = VadFile,
            Size = 643854,
            Sha256 = "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6",
            Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx"
        };

        private const string BaseRevision = "bb53ee204431c90d314c1cc08d28d23e5b7927cc";
        private const string SmallRevision = "8f3c18b358db4d1f2fc1eae49d75cd20989e4309";
        private const string TokensSha256 = "b34b360dbb493e781e479794586d661700670d65564001f23024971d1f2fa126";

        private static string HuggingFace(string size, string revision, string file)
        {
            return "https://huggingface.co/csukuangfj/sherpa-onnx-whisper-" + size + "/resolve/" + revision + "/" + file;
        }

        public static readonly SttModel[] Models =
        {
            new SttModel
            {
                Id = "base", NameKey = "stt.modelBase", Prefix = "base",
                Files = new[]
                {
                    new SttFile { Name = "base-encoder.int8.onnx", Size = 29120534,
                        Sha256 = "0b8fb1304b6109976038efff5ace81720e00386f3ff6b54ee8c75291ca0a1e11",
                        Url = HuggingFace("base", BaseRevision, "base-encoder.int8.onnx") },
                    new SttFile { Name = "base-decoder.int8.onnx", Size = 130672026,
                        Sha256 = "9759d217388a01b3a4c7c15533201067b48ae819c4daafc8624e64b9409dc02d",
                        Url = HuggingFace("base", BaseRevision, "base-decoder.int8.onnx") },
                    new SttFile { Name = "base-tokens.txt", Size = 816730, Sha256 = TokensSha256,
                        Url = HuggingFace("base", BaseRevision, "base-tokens.txt") }
                }
            },
            new SttModel
            {
                Id = "small", NameKey = "stt.modelSmall", Prefix = "small",
                Files = new[]
                {
                    new SttFile { Name = "small-encoder.int8.onnx", Size = 112442483,
                        Sha256 = "4cbe7b22fa9026b843b60a68640c747de05bafb1a11b57edc0e66c232d9f33a9",
                        Url = HuggingFace("small", SmallRevision, "small-encoder.int8.onnx") },
                    new SttFile { Name = "small-decoder.int8.onnx", Size = 262226114,
                        Sha256 = "acad50b5c782696e91b55914cc5ab4f756f1532f76e22aa6fc615f39fb69a8ee",
                        Url = HuggingFace("small", SmallRevision, "small-decoder.int8.onnx") },
                    new SttFile { Name = "small-tokens.txt", Size = 816730, Sha256 = TokensSha256,
                        Url = HuggingFace("small", SmallRevision, "small-tokens.txt") }
                }
            }
        };

        public static SttModel Find(string id)
        {
            return Models.FirstOrDefault(m => m.Id == id) ?? Models.First(m => m.Id == "small");
        }

        /// <summary>Kode bahasa Whisper untuk bahasa antarmuka aplikasi.</summary>
        public static string WhisperLanguage(string uiCode)
        {
            switch (uiCode)
            {
                case "zh-Hans":
                case "zh-Hant": return "zh";
                default: return uiCode;
            }
        }

        private readonly SherpaRuntime runtime;
        private readonly string root;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private object recognizer; // OfflineRecognizer; object agar class bisa dimuat tanpa menyentuh DLL
        private string loadedModel, loadedLanguage;
        private bool disposed;
        private readonly Timer idle;
        private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2);

        public SpeechRecognizer(SherpaRuntime runtime, string root)
        {
            this.runtime = runtime;
            this.root = root;
            // Model Whisper memakai ratusan MB RAM; dilepas bila lama tidak dipakai.
            idle = new Timer(_ => ReleaseWhenIdle(), null, Timeout.Infinite, Timeout.Infinite);
        }

        private void ReleaseWhenIdle()
        {
            if (!gate.Wait(0))
                return; // sedang dipakai; pemakaian berikutnya menjadwalkan ulang
            try
            {
                DisposeNative();
            }
            finally
            {
                gate.Release();
            }
        }

        private string ModelFolder(SttModel model) { return Path.Combine(root, "whisper-" + model.Id); }

        private static bool Present(string folder, SttFile file)
        {
            var info = new FileInfo(Path.Combine(folder, file.Name));
            return info.Exists && info.Length == file.Size;
        }

        public bool IsInstalled(string modelId)
        {
            var model = Find(modelId);
            return runtime.IsInstalled && Present(root, Vad) && model.Files.All(f => Present(ModelFolder(model), f));
        }

        // ------------------------------------------------------------------ pemasangan

        public async Task InstallAsync(string modelId, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            if (!SherpaRuntime.IsSupportedSystem)
                throw new InvalidOperationException(L.T("tts.unsupportedSystem"));
            var model = Find(modelId);
            await runtime.InstallAsync(progress, ct);
            Directory.CreateDirectory(ModelFolder(model));
            if (!Present(root, Vad))
                await Downloader.DownloadAsync(Vad.Url, Path.Combine(root, Vad.Name), Vad.Sha256, progress, ct);
            foreach (var file in model.Files.Where(f => !Present(ModelFolder(model), f)))
                await Downloader.DownloadAsync(file.Url, Path.Combine(ModelFolder(model), file.Name), file.Sha256, progress, ct);
            if (!IsInstalled(modelId))
                throw new InvalidDataException(L.T("tts.incomplete"));
        }

        // ------------------------------------------------------------------ pengenalan

        /// <param name="samples">Mono, 16 kHz, -1..1.</param>
        /// <param name="language">Kode Whisper, atau kosong untuk deteksi otomatis.</param>
        /// <returns>Teks; kosong bila tidak ada ucapan.</returns>
        public async Task<string> RecognizeAsync(float[] samples, string modelId, string language, CancellationToken ct)
        {
            if (!IsInstalled(modelId))
                throw new InvalidOperationException(L.T("stt.notReady"));
            await gate.WaitAsync(ct);
            try
            {
                if (disposed)
                    throw new OperationCanceledException();
                return await Task.Run(() => Recognize(samples, Find(modelId), language ?? "", ct), ct);
            }
            finally
            {
                idle.Change(IdleLimit, Timeout.InfiniteTimeSpan);
                gate.Release();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private string Recognize(float[] samples, SttModel model, string language, CancellationToken ct)
        {
            Normalize(samples);
            var chunks = Segment(samples);
            if (chunks.Count == 0)
                return "";
            var engine = Prepare(model, language);

            var parts = new List<string>();
            foreach (float[] chunk in chunks)
            {
                ct.ThrowIfCancellationRequested();
                using (var stream = engine.CreateStream())
                {
                    // Bawaan 6 token per detik memotong bahasa yang butuh banyak token (mis. Hindi, Arab).
                    stream.SetOption("max_tokens_per_second", "20");
                    stream.AcceptWaveform(SampleRate, chunk);
                    engine.Decode(stream);
                    string text = stream.Result.Text.Trim();
                    if (text.Length > 0)
                        parts.Add(text);
                }
            }
            // Bahasa tanpa spasi antarkata disambung langsung.
            bool joined = language == "ja" || language == "zh";
            return string.Join(joined ? "" : " ", parts).Trim();
        }

        /// <summary>Suara pelan dinaikkan agar pendeteksi ucapan dan model bekerja baik; suara kuat dibiarkan.</summary>
        private static void Normalize(float[] samples)
        {
            float peak = 0;
            foreach (float s in samples)
                peak = Math.Max(peak, Math.Abs(s));
            if (peak < 0.0001f || peak >= 0.3f)
                return;
            float gain = Math.Min(8f, 0.6f / peak);
            for (int i = 0; i < samples.Length; i++)
                samples[i] *= gain;
        }

        /// <summary>Membuang keheningan lalu menggabung ucapan menjadi potongan sampai 28 detik.</summary>
        private List<float[]> Segment(float[] samples)
        {
            var config = new VadModelConfig();
            config.SileroVad.Model = VadFile;
            config.SileroVad.Threshold = 0.5f;
            config.SileroVad.MinSilenceDuration = 0.5f;
            config.SileroVad.MinSpeechDuration = 0.25f;
            config.SileroVad.MaxSpeechDuration = 25f;
            config.SampleRate = SampleRate;
            config.NumThreads = 1;
            runtime.EnsureLoaded();
            var detector = SherpaRuntime.InFolder(root, () => new VoiceActivityDetector(config, 120f));

            var segments = new List<float[]>();
            try
            {
                const int window = 512;
                var buffer = new float[window];
                for (int offset = 0; offset < samples.Length; offset += window)
                {
                    int count = Math.Min(window, samples.Length - offset);
                    if (count < window)
                        Array.Clear(buffer, 0, window);
                    Array.Copy(samples, offset, buffer, 0, count);
                    detector.AcceptWaveform(buffer);
                    Drain(detector, segments);
                }
                detector.Flush();
                Drain(detector, segments);
            }
            finally
            {
                detector.Dispose();
            }

            var chunks = new List<float[]>();
            var current = new List<float>();
            int gap = (int)(0.15 * SampleRate);
            foreach (float[] segment in segments)
            {
                if (current.Count > 0 && current.Count + gap + segment.Length > MaxChunkSeconds * SampleRate)
                {
                    chunks.Add(current.ToArray());
                    current.Clear();
                }
                if (current.Count > 0)
                    current.AddRange(new float[gap]);
                current.AddRange(segment);
            }
            if (current.Count > 0)
                chunks.Add(current.ToArray());
            return chunks;
        }

        private static void Drain(VoiceActivityDetector detector, List<float[]> segments)
        {
            while (!detector.IsEmpty())
            {
                segments.Add(detector.Front().Samples);
                detector.Pop();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private OfflineRecognizer Prepare(SttModel model, string language)
        {
            runtime.EnsureLoaded();
            var config = new OfflineRecognizerConfig();
            // Path model dikirim ke pustaka sebagai ANSI; dengan folder kerja dipindah cukup nama file.
            config.ModelConfig.Whisper.Encoder = model.Prefix + "-encoder.int8.onnx";
            config.ModelConfig.Whisper.Decoder = model.Prefix + "-decoder.int8.onnx";
            config.ModelConfig.Whisper.Language = language;
            config.ModelConfig.Whisper.Task = "transcribe";
            config.ModelConfig.Tokens = model.Prefix + "-tokens.txt";
            config.ModelConfig.NumThreads = Threads;
            config.ModelConfig.Provider = "cpu";
            config.DecodingMethod = "greedy_search";

            if (recognizer != null && loadedModel == model.Id)
            {
                if (loadedLanguage != language)
                {
                    SherpaRuntime.InFolder(ModelFolder(model), () => { ((OfflineRecognizer)recognizer).SetConfig(config); return 0; });
                    loadedLanguage = language;
                }
                return (OfflineRecognizer)recognizer;
            }
            DisposeNative();
            recognizer = SherpaRuntime.InFolder(ModelFolder(model), () => new OfflineRecognizer(config));
            loadedModel = model.Id;
            loadedLanguage = language;
            return (OfflineRecognizer)recognizer;
        }

        public void Dispose()
        {
            // Bila sedang mengenali, pustaka dibiarkan: proses akan berakhir. Membuang objek native
            // yang sedang dipakai thread lain bisa membuat aplikasi crash.
            if (!gate.Wait(0))
            {
                disposed = true;
                return;
            }
            disposed = true;
            idle.Dispose();
            DisposeNative();
            gate.Release();
        }

        private void DisposeNative()
        {
            if (recognizer != null)
                ((IDisposable)recognizer).Dispose();
            recognizer = null;
        }
    }
}
