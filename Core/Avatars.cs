using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Avatar 3D format VRM untuk panggilan suara. Bawaan aplikasi ada di folder avatars di samping exe;
    /// file milik pengguna ditaruh di folder avatars pada data aplikasi.
    /// </summary>
    public static class Avatars
    {
        private static readonly Regex SafeName = new Regex(@"^[\w\- .()]+\.vrm$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string BuiltInDir { get { return Path.Combine(Application.StartupPath, "avatars"); } }
        public static string UserDir { get { return Path.Combine(AppPaths.Root, "avatars"); } }

        public static List<string> List()
        {
            var names = new List<string>();
            foreach (string dir in new[] { UserDir, BuiltInDir })
            {
                try
                {
                    if (Directory.Exists(dir))
                        names.AddRange(Directory.GetFiles(dir, "*.vrm").Select(Path.GetFileName).Where(n => SafeName.IsMatch(n)));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Hanya nama file polos yang dilayani, jadi tidak ada path traversal.</summary>
        public static byte[] Read(string name)
        {
            if (string.IsNullOrEmpty(name) || !SafeName.IsMatch(name))
                return null;
            foreach (string dir in new[] { UserDir, BuiltInDir })
            {
                try
                {
                    string file = Path.Combine(dir, name);
                    if (File.Exists(file))
                        return File.ReadAllBytes(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return null;
        }
    }
}
