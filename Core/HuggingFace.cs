using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace OpenChatter2._0.Core
{
    public class HfFile
    {
        public string Path;
        public long Size;
        public string Sha256;
    }

    public class RecommendedModel
    {
        public string Name;
        public string Repo;
        public string File;
        public string MmProj;
        public double DownloadGb;
        public string Description;
    }

    public class LocalModel
    {
        public string Path;
        public string MmProjPath;
        public long Size;

        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }

        public override string ToString()
        {
            return Name + (MmProjPath != null ? "  [vision]" : "");
        }
    }

    public static class ModelCatalog
    {
        // Rekomendasi untuk Ryzen 5 6600H + Radeon 660M + RAM 16 GB.
        public static readonly RecommendedModel[] Recommended =
        {
            new RecommendedModel
            {
                Name = "Qwen3.5 4B  (disarankan)", Repo = "unsloth/Qwen3.5-4B-GGUF",
                File = "Qwen3.5-4B-Q4_K_M.gguf", MmProj = "mmproj-F16.gguf", DownloadGb = 3.2,
                Description = "Paling seimbang untuk pemakaian harian. Bisa membaca gambar."
            },
            new RecommendedModel
            {
                Name = "Qwen3.5 9B  (kualitas)", Repo = "unsloth/Qwen3.5-9B-GGUF",
                File = "Qwen3.5-9B-Q4_K_M.gguf", MmProj = "mmproj-F16.gguf", DownloadGb = 6.2,
                Description = "Lebih pintar tapi lebih lambat. Tutup aplikasi berat sebelum dipakai."
            },
            new RecommendedModel
            {
                Name = "Qwen3.5 2B  (ringan)", Repo = "unsloth/Qwen3.5-2B-GGUF",
                File = "Qwen3.5-2B-Q4_K_M.gguf", MmProj = "mmproj-F16.gguf", DownloadGb = 1.8,
                Description = "Tercepat dan hemat RAM, cocok sambil menjalankan Visual Studio."
            },
            new RecommendedModel
            {
                Name = "Gemma 4 E4B  (alternatif)", Repo = "unsloth/gemma-4-E4B-it-GGUF",
                File = "gemma-4-E4B-it-Q4_K_M.gguf", MmProj = "mmproj-F16.gguf", DownloadGb = 5.6,
                Description = "Model Google, pembanding untuk Qwen. Bisa membaca gambar."
            }
        };

        public static List<LocalModel> ScanLocal(string folder)
        {
            var result = new List<LocalModel>();
            if (!Directory.Exists(folder))
                return result;

            var all = Directory.GetFiles(folder, "*.gguf", SearchOption.AllDirectories);
            foreach (var group in all.GroupBy(System.IO.Path.GetDirectoryName))
            {
                var projectors = group.Where(IsProjector).ToList();
                var models = group.Where(f => !IsProjector(f) && !IsSecondarySplit(f)).ToList();
                foreach (string model in models)
                {
                    // Pasangkan mmproj hanya jika folder jelas milik satu repo / satu model,
                    // supaya projector model lain tidak ikut dipakai.
                    bool ownRepoFolder = System.IO.Path.GetFileName(group.Key).Contains("__");
                    result.Add(new LocalModel
                    {
                        Path = model,
                        MmProjPath = (ownRepoFolder || models.Count == 1) ? projectors.FirstOrDefault() : null,
                        Size = new FileInfo(model).Length
                    });
                }
            }
            return result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsProjector(string path)
        {
            return System.IO.Path.GetFileName(path).IndexOf("mmproj", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSecondarySplit(string path)
        {
            var m = Regex.Match(path, @"-(\d{5})-of-\d{5}\.gguf$", RegexOptions.IgnoreCase);
            return m.Success && m.Groups[1].Value != "00001";
        }
    }

    public static class HuggingFace
    {
        private static readonly Regex RepoPattern = new Regex(@"^[A-Za-z0-9][\w.\-]*/[A-Za-z0-9][\w.\-]*$");

        public static bool IsRepoId(string text)
        {
            return RepoPattern.IsMatch(text ?? "");
        }

        public static async Task<List<string>> SearchAsync(string query, CancellationToken ct)
        {
            string url = "https://huggingface.co/api/models?filter=gguf&sort=downloads&limit=40&search=" +
                         Uri.EscapeDataString(query);
            var array = JArray.Parse(await GetStringAsync(url, ct));
            return array.Select(m => (string)m["id"]).Where(IsRepoId).ToList();
        }

        public static async Task<List<HfFile>> ListGgufAsync(string repo, CancellationToken ct)
        {
            if (!IsRepoId(repo))
                throw new ArgumentException("Format repo harus pemilik/nama.");
            string url = "https://huggingface.co/api/models/" + repo + "/tree/main?recursive=true";
            var array = JArray.Parse(await GetStringAsync(url, ct));
            return array
                .Where(f => (string)f["type"] == "file" &&
                            ((string)f["path"]).EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                .Select(f => new HfFile
                {
                    Path = (string)f["path"],
                    Size = (long?)f["size"] ?? 0,
                    Sha256 = (string)f["lfs"]?["oid"]
                })
                .ToList();
        }

        /// <summary>Unduh satu model (termasuk bagian split dan mmproj bila diminta).</summary>
        public static async Task<string> DownloadModelAsync(string repo, string file, string mmproj,
            string modelsFolder, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            progress?.Report(new DownloadProgress { Status = "Mengambil daftar file..." });
            var files = await ListGgufAsync(repo, ct);

            var wanted = new List<HfFile>();
            var split = Regex.Match(file, @"^(.*)-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
            if (split.Success)
            {
                string prefix = split.Groups[1].Value + "-";
                string suffix = "-of-" + split.Groups[2].Value + ".gguf";
                wanted.AddRange(files.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal) &&
                                                 f.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                                     .OrderBy(f => f.Path, StringComparer.Ordinal));
            }
            else
            {
                wanted.AddRange(files.Where(f => f.Path == file));
            }
            if (wanted.Count == 0)
                throw new InvalidOperationException("File " + file + " tidak ditemukan di " + repo);

            if (mmproj != null)
            {
                var projector = files.FirstOrDefault(f => f.Path == mmproj);
                if (projector != null)
                    wanted.Add(projector);
            }

            string folder = Path.Combine(modelsFolder, repo.Replace("/", "__"));
            Directory.CreateDirectory(folder);

            long needed = wanted.Where(f => !IsComplete(folder, f)).Sum(f => f.Size);
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
            if (drive.AvailableFreeSpace < needed + (1L << 30))
                throw new IOException("Ruang disk tidak cukup. Dibutuhkan sekitar " +
                                      ((needed >> 30) + 2) + " GB kosong.");

            foreach (var item in wanted)
            {
                if (IsComplete(folder, item))
                    continue;
                string url = "https://huggingface.co/" + repo + "/resolve/main/" +
                             string.Join("/", item.Path.Split('/').Select(Uri.EscapeDataString));
                // Hanya nama file yang dipakai, agar path dari server tidak bisa keluar folder.
                await Downloader.DownloadAsync(url, Path.Combine(folder, Path.GetFileName(item.Path)),
                    item.Sha256, progress, ct);
            }
            return Path.Combine(folder, Path.GetFileName(wanted[0].Path));
        }

        private static bool IsComplete(string folder, HfFile file)
        {
            var info = new FileInfo(Path.Combine(folder, Path.GetFileName(file.Path)));
            return info.Exists && info.Length == file.Size;
        }

        private static async Task<string> GetStringAsync(string url, CancellationToken ct)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using (var response = await Downloader.Http.GetAsync(url, timeout.Token))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync();
                }
            }
        }
    }
}
