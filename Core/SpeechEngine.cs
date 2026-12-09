using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SherpaOnnx;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Teks ke suara offline: model Supertonic 3 (int8) lewat sherpa-onnx.
    /// Model dan DLL native tidak ikut di dalam exe. Installer menaruhnya di folder "voice" di sebelah
    /// aplikasi (lisensi disetujui saat pemasangan). Tanpa folder itu, misalnya bila hanya exe yang disalin,
    /// file diunduh atas persetujuan pengguna. Versi dan SHA-256 dikunci. Model berlisensi OpenRAIL-M.
    /// </summary>
    public sealed class SpeechEngine : IDisposable
    {
        public const string LicenseUrl = "https://huggingface.co/Supertone/supertonic-3/raw/main/LICENSE";
        /// <summary>Suara yang diperkirakan wanita (dari tinggi nadanya); 0 adalah bawaan.</summary>
        public static readonly int[] Voices = { 0, 1, 2, 3 };

        private const string ModelName = "sherpa-onnx-supertonic-3-tts-int8-2026-05-11";
        private const string ModelUrl =
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/" + ModelName + ".tar.bz2";
        private const string ModelSha256 = "82fa96f91c4ef8abaae3a14a3f4153facf88bed821d1f7331cec2700f432c427";
        private static readonly string[] ModelFiles =
        {
            "duration_predictor.int8.onnx", "text_encoder.int8.onnx", "vector_estimator.int8.onnx",
            "vocoder.int8.onnx", "tts.json", "unicode_indexer.bin", "voice.bin"
        };

        private readonly string root;
        private readonly string bundled;
        private readonly SherpaRuntime runtime;
        // Pustaka native dipakai satu per satu.
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private object tts; // OfflineTts; bertipe object agar class bisa dimuat tanpa menyentuh DLL
        private bool disposed;

        /// <param name="root">Folder unduhan (LocalAppData).</param>
        /// <param name="bundled">Folder "voice" bawaan installer; boleh tidak ada.</param>
        public SpeechEngine(SherpaRuntime runtime, string root, string bundled = null)
        {
            this.runtime = runtime;
            this.root = root;
            this.bundled = bundled;
        }

        private static bool Complete(string folder, string[] names)
        {
            return names.All(f => File.Exists(Path.Combine(folder, f)));
        }

        private string Resolve(string name, string[] required)
        {
            if (bundled != null && Complete(Path.Combine(bundled, name), required))
                return Path.Combine(bundled, name);
            return Path.Combine(root, name);
        }

        private string ModelFolder { get { return Resolve(ModelName, ModelFiles); } }

        public static bool IsSupportedSystem { get { return SherpaRuntime.IsSupportedSystem; } }

        public bool IsInstalled
        {
            get { return Complete(ModelFolder, ModelFiles) && runtime.IsInstalled; }
        }

        // ------------------------------------------------------------------ pemasangan

        public async Task InstallAsync(IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            if (!IsSupportedSystem)
                throw new InvalidOperationException(L.T("tts.unsupportedSystem"));
            Directory.CreateDirectory(root);
            await runtime.InstallAsync(progress, ct);

            if (!Complete(ModelFolder, ModelFiles))
            {
                string archive = Path.Combine(root, "model.tar.bz2");
                await Downloader.DownloadAsync(ModelUrl, archive, ModelSha256, progress, ct);
                progress?.Report(new DownloadProgress { Status = L.T("tts.extracting"), Received = 1, Total = 1 });
                await Task.Run(() => ExtractModel(ct), ct);
                File.Delete(archive);
            }

            if (!IsInstalled)
                throw new InvalidDataException(L.T("tts.incomplete"));
        }

        private void ExtractModel(CancellationToken ct)
        {
            string temp = Path.Combine(root, "model.tmp");
            DeleteIfExists(temp);
            Directory.CreateDirectory(temp);

            // .NET Framework tidak bisa membuka .tar.bz2; dipakai tar bawaan Windows 10 ke atas.
            // Isi arsip sudah diverifikasi lewat SHA-256. Nama relatif aman untuk path berhuruf non-Latin.
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"),
                "-xf model.tar.bz2 -C model.tmp")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = root
            };
            if (!File.Exists(info.FileName))
                throw new InvalidOperationException(L.T("tts.noTar"));
            using (var process = Process.Start(info))
            using (ct.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } }))
            {
                process.WaitForExit();
                ct.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                    throw new InvalidDataException(L.T("tts.incomplete"));
            }

            string target = Path.Combine(root, ModelName);
            DeleteIfExists(target);
            Directory.Move(Path.Combine(temp, ModelName), target);
            DeleteIfExists(temp);
        }

        private static void DeleteIfExists(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        // ------------------------------------------------------------------ pembuatan suara

        /// <summary>Membuat suara untuk satu potongan teks; hasilnya file WAV 16-bit di memori.</summary>
        public async Task<byte[]> SynthesizeAsync(string text, string language, int voice, float speed)
        {
            if (!IsInstalled)
                throw new InvalidOperationException(L.T("tts.notInstalled"));
            await gate.WaitAsync();
            try
            {
                if (disposed)
                    throw new OperationCanceledException();
                return await Task.Run(() => Synthesize(text, language, voice, speed));
            }
            finally
            {
                gate.Release();
            }
        }

        // Dipisah agar tipe sherpa-onnx baru dimuat saat benar-benar dipakai.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private byte[] Synthesize(string text, string language, int voice, float speed)
        {
            if (tts == null)
                tts = Load();
            var generation = new OfflineTtsGenerationConfig();
            generation.Sid = Voices.Contains(voice) ? voice : Voices[0];
            generation.NumSteps = 8;
            generation.Speed = Math.Max(0.7f, Math.Min(1.6f, speed));
            generation.Extra["lang"] = language;
            var audio = ((OfflineTts)tts).GenerateWithConfig(text, generation, null);
            float[] samples = audio.Samples;
            if (samples == null || samples.Length == 0)
                throw new InvalidOperationException(L.T("tts.noAudio"));
            return ToWave(samples, audio.SampleRate);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private object Load()
        {
            runtime.EnsureLoaded();

            var config = new OfflineTtsConfig();
            // Pustaka menerima path sebagai ANSI. Dengan folder kerja dipindah sementara, cukup nama file,
            // sehingga nama pengguna berhuruf non-Latin tidak merusaknya.
            config.Model.Supertonic.DurationPredictor = "duration_predictor.int8.onnx";
            config.Model.Supertonic.TextEncoder = "text_encoder.int8.onnx";
            config.Model.Supertonic.VectorEstimator = "vector_estimator.int8.onnx";
            config.Model.Supertonic.Vocoder = "vocoder.int8.onnx";
            config.Model.Supertonic.TtsJson = "tts.json";
            config.Model.Supertonic.UnicodeIndexer = "unicode_indexer.bin";
            config.Model.Supertonic.VoiceStyle = "voice.bin";
            // Sedikit thread saja: pada uji, lebih banyak thread tidak mempercepat, dan model chat juga butuh CPU.
            config.Model.NumThreads = 2;
            config.Model.Provider = "cpu";

            OfflineTts created = SherpaRuntime.InFolder(ModelFolder, () => new OfflineTts(config));
            if (created.NumSpeakers <= Voices.Max())
            {
                created.Dispose();
                throw new InvalidOperationException(L.T("tts.loadFailed", ModelName));
            }
            return created;
        }

        private static byte[] ToWave(float[] samples, int sampleRate)
        {
            using (var memory = new MemoryStream(44 + samples.Length * 2))
            using (var writer = new BinaryWriter(memory))
            {
                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + samples.Length * 2);
                writer.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
                writer.Write(16);
                writer.Write((short)1);  // PCM
                writer.Write((short)1);  // mono
                writer.Write(sampleRate);
                writer.Write(sampleRate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(samples.Length * 2);
                foreach (float sample in samples)
                    writer.Write((short)(Math.Max(-1f, Math.Min(1f, sample)) * 32767));
                writer.Flush();
                return memory.ToArray();
            }
        }

        public void Dispose()
        {
            // Bila sedang membuat suara, pustaka dibiarkan: proses akan berakhir.
            // Membuang objek native saat dipakai thread lain bisa membuat aplikasi crash.
            if (!gate.Wait(0))
            {
                disposed = true;
                return;
            }
            disposed = true;
            DisposeNative();
            gate.Release();
        }

        private void DisposeNative()
        {
            if (tts != null)
                ((IDisposable)tts).Dispose();
            tts = null;
        }
    }
}
