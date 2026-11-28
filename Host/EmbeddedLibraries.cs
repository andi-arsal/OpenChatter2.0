using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenChatter2._0.Host
{
    /// <summary>
    /// Semua DLL ditanam di dalam exe. DLL .NET dimuat langsung dari memori.
    /// WebView2Loader.dll adalah DLL native yang hanya bisa dimuat dari file,
    /// jadi diekstrak ke LocalAppData saat pertama dijalankan.
    ///
    /// Class ini tidak boleh memakai tipe dari DLL yang ditanam.
    /// </summary>
    internal static class EmbeddedLibraries
    {
        private static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>();

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string name = new AssemblyName(args.Name).Name;
                lock (Loaded)
                {
                    Assembly assembly;
                    if (Loaded.TryGetValue(name, out assembly))
                        return assembly;
                    byte[] bytes = Read("lib/" + name + ".dll");
                    if (bytes == null)
                        return null;
                    assembly = Assembly.Load(bytes);
                    Loaded[name] = assembly;
                    return assembly;
                }
            };
        }

        /// <summary>Menulis WebView2Loader.dll yang sesuai arsitektur proses dan mengembalikan foldernya.</summary>
        public static string ExtractWebView2Loader(string root)
        {
            string architecture;
            switch (RuntimeInformation.ProcessArchitecture)
            {
                case Architecture.X86: architecture = "x86"; break;
                case Architecture.Arm64: architecture = "arm64"; break;
                default: architecture = "x64"; break;
            }
            byte[] bytes = Read("native/" + architecture + "/WebView2Loader.dll");
            if (bytes == null)
                throw new FileNotFoundException("WebView2Loader.dll (" + architecture + ") tidak tertanam di aplikasi.");

            string folder = Path.Combine(root, "native", architecture);
            string file = Path.Combine(folder, "WebView2Loader.dll");
            Directory.CreateDirectory(folder);

            // Isi dibandingkan agar file lama atau yang diubah pihak lain diganti.
            if (!File.Exists(file) || !File.ReadAllBytes(file).SequenceEqual(bytes))
                File.WriteAllBytes(file, bytes);
            return folder;
        }

        public static byte[] Read(string resourceName)
        {
            using (var stream = typeof(EmbeddedLibraries).Assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    return null;
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }
    }
}
