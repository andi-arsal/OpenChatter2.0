using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// DLL native sherpa-onnx dan ONNX Runtime, dipakai bersama oleh suara (TTS) dan pengenalan suara (STT).
    /// Tidak ikut di dalam exe: ada di folder "voice" bawaan installer, atau diunduh dengan versi dan
    /// SHA-256 yang dikunci. Class ini tidak boleh memakai tipe dari sherpa-onnx.dll.
    /// </summary>
    public sealed class SherpaRuntime
    {
        // Versi harus sama dengan sherpa-onnx.dll yang tertanam di exe (lihat packages.config).
        public const string Version = "2.0.3";
        private const string Url =
            "https://api.nuget.org/v3-flatcontainer/org.k2fsa.sherpa.onnx.runtime.win-x64/" + Version +
            "/org.k2fsa.sherpa.onnx.runtime.win-x64." + Version + ".nupkg";
        private const string Sha256 = "81700a55c167e09500ee0f528bfc333e97f052faffe58bc8be78779ad90dc3cf";

        private static readonly string[] Files = { "onnxruntime.dll", "sherpa-onnx-c-api.dll" };
        private static readonly object Lock = new object();
        private static bool loaded;

        private readonly string root;
        private readonly string bundled;

        /// <param name="root">Folder unduhan (LocalAppData).</param>
        /// <param name="bundled">Folder "voice" bawaan installer; boleh tidak ada.</param>
        public SherpaRuntime(string root, string bundled)
        {
            this.root = root;
            this.bundled = bundled;
        }

        public static bool IsSupportedSystem
        {
            get { return RuntimeInformation.ProcessArchitecture == Architecture.X64; }
        }

        private static string Name { get { return "runtime-" + Version; } }

        private static bool Complete(string folder)
        {
            return Files.All(f => File.Exists(Path.Combine(folder, f)));
        }

        public string Folder
        {
            get
            {
                if (bundled != null && Complete(Path.Combine(bundled, Name)))
                    return Path.Combine(bundled, Name);
                return Path.Combine(root, Name);
            }
        }

        public bool IsInstalled { get { return Complete(Folder); } }

        public async Task InstallAsync(IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            if (!IsSupportedSystem)
                throw new InvalidOperationException(L.T("tts.unsupportedSystem"));
            if (IsInstalled)
                return;
            Directory.CreateDirectory(root);
            string package = Path.Combine(root, "runtime.nupkg");
            await Downloader.DownloadAsync(Url, package, Sha256, progress, ct);
            await Task.Run(() => Extract(package), ct);
            File.Delete(package);
            if (!IsInstalled)
                throw new InvalidDataException(L.T("tts.incomplete"));
        }

        private void Extract(string package)
        {
            string target = Path.Combine(root, Name);
            string temp = target + ".tmp";
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            using (var zip = ZipFile.OpenRead(package))
            {
                foreach (string name in Files)
                {
                    var entry = zip.GetEntry("runtimes/win-x64/native/" + name);
                    if (entry == null)
                        throw new InvalidDataException(L.T("tts.incomplete"));
                    entry.ExtractToFile(Path.Combine(temp, name));
                }
            }
            if (Directory.Exists(target))
                Directory.Delete(target, true);
            Directory.Move(temp, target);
        }

        /// <summary>Memuat DLL native sekali per proses. Dengan path lengkap, onnxruntime dulu: Windows punya onnxruntime.dll sendiri di System32.</summary>
        public void EnsureLoaded()
        {
            lock (Lock)
            {
                if (loaded)
                    return;
                foreach (string name in Files)
                {
                    if (LoadLibraryEx(Path.Combine(Folder, name), IntPtr.Zero, 0x00000008) == IntPtr.Zero)
                        throw new InvalidOperationException(L.T("tts.loadFailed", name));
                }
                loaded = true;
            }
        }

        /// <summary>
        /// Pustaka menerima path sebagai ANSI. Dengan folder kerja dipindah sementara, model cukup dirujuk
        /// dengan nama file, sehingga nama pengguna berhuruf non-Latin tidak merusaknya. Folder kerja milik
        /// seluruh proses, jadi pemuatan model (suara maupun pengenalan) dijalankan satu per satu.
        /// </summary>
        public static T InFolder<T>(string folder, Func<T> action)
        {
            lock (Lock)
            {
                string previous = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = folder;
                    return action();
                }
                finally
                {
                    Environment.CurrentDirectory = previous;
                }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
    }
}
