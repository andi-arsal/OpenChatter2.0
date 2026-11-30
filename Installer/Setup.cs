using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Open Chatter Setup")]
[assembly: AssemblyProduct("Open Chatter")]
[assembly: AssemblyCompany("Andi Arsal Nur")]
[assembly: AssemblyCopyright("Copyright \u00A9 2026 Andi Arsal Nur Al Amin.")]
[assembly: AssemblyVersion("1.0.0.0")]

/*
 * Installer Open Chatter (tanpa alat pihak ketiga), dengan pola yang sama seperti installer LLArchiver.
 *   OpenChatter-Setup.exe                 -> wizard (UAC otomatis, default: Program Files\Open Chatter)
 *   OpenChatter-Setup.exe /S              -> instal senyap dengan pengaturan default
 *       /D=C:\folder                      -> folder tujuan
 *       /user                             -> instal per-pengguna (tanpa administrator, %LocalAppData%\Programs)
 *       /NODESKTOP /NOSTARTMENU           -> lewati ikon desktop / menu Start
 *       /lang=id|en                       -> bahasa installer
 *   Uninstall.exe /uninstall [/S]         -> hapus instalasi
 */
namespace OpenChatter.Setup
{
	// ====================================================================
	static class Program
	{
		[STAThread]
		static int Main(string[] args)
		{
			Options o = Options.Parse(args);
			Lang.Init(o.Lang);
			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(false);

			// instal untuk semua pengguna (Program Files, HKLM) butuh administrator -> minta UAC sekali
			if (!o.PerUser && !Util.IsAdmin())
				return Util.RelaunchElevated(args);

			if (o.Uninstall) return Uninstaller.Run(o);
			if (o.Silent) return Installer.RunSilent(o);
			// splash 1 detik, lalu jendela wizard
			using (SplashForm splash = new SplashForm()) splash.ShowDialog();
			Application.Run(new SetupForm(o));
			return 0;
		}
	}

	// ====================================================================
	class Options
	{
		public bool Silent, PerUser, Uninstall, NoDesktop, NoStartMenu;
		public string Dir, Lang, TmpDir;

		public static Options Parse(string[] args)
		{
			Options o = new Options();
			foreach (string a in args)
			{
				string u = a.ToUpperInvariant();
				if (u == "/S" || u == "/SILENT" || u == "/VERYSILENT") o.Silent = true;
				else if (u == "/USER") o.PerUser = true;
				else if (u == "/UNINSTALL") o.Uninstall = true;
				else if (u == "/NODESKTOP") o.NoDesktop = true;
				else if (u == "/NOSTARTMENU") o.NoStartMenu = true;
				else if (u.StartsWith("/D=")) o.Dir = a.Substring(3).Trim('"');
				else if (u.StartsWith("/LANG=")) o.Lang = a.Substring(6).Trim('"').ToLowerInvariant();
				else if (u.StartsWith("/_TMP=")) o.TmpDir = a.Substring(6).Trim('"');
			}
			return o;
		}
	}

	// ====================================================================
	static class Lang
	{
		static bool id;
		public static void Init(string forced)
		{
			if (forced == "id") id = true;
			else if (forced == "en") id = false;
			else id = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "id";
		}
		public static string T(string indonesian, string english) { return id ? indonesian : english; }
	}

	// ====================================================================
	static class Util
	{
		[DllImport("shell32.dll")]
		static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

		public static bool IsAdmin()
		{
			try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
			catch (Exception) { return false; }
		}

		static string Quote(string s)
		{
			return s.IndexOf(' ') >= 0 && !s.StartsWith("\"") ? "\"" + s + "\"" : s;
		}

		public static int RelaunchElevated(string[] args)
		{
			try
			{
				List<string> q = new List<string>();
				foreach (string a in args) q.Add(Quote(a));
				ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", q.ToArray()));
				psi.UseShellExecute = true;
				psi.Verb = "runas";
				Process.Start(psi);
				return 0;
			}
			catch (Win32Exception)
			{
				MessageBox.Show(Lang.T("Instalasi dibatalkan: dibutuhkan izin administrator.\n\nUntuk memasang tanpa administrator, jalankan dengan parameter /user.",
					"Setup cancelled: administrator permission is required.\n\nTo install without administrator rights, run with the /user parameter."),
					"Open Chatter Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return 1;
			}
		}

		public static void NotifyShell() { try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch (Exception) { } }

		static void SetProp(object com, string name, object value)
		{
			com.GetType().InvokeMember(name, BindingFlags.SetProperty, null, com, new object[] { value });
		}

		public static void CreateShortcut(string lnkPath, string target, string args, string workDir, string description, string icon)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
			Type t = Type.GetTypeFromProgID("WScript.Shell");
			object sh = Activator.CreateInstance(t);
			object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnkPath });
			SetProp(lnk, "TargetPath", target);
			SetProp(lnk, "Arguments", args ?? "");
			SetProp(lnk, "WorkingDirectory", workDir);
			SetProp(lnk, "Description", description);
			SetProp(lnk, "IconLocation", icon);
			lnk.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
		}

		public const string FileList = "uninstall.files";

		/// <summary>True hanya bila pintasan menunjuk file di dalam folder instalasi ini.</summary>
		public static bool ShortcutPointsInto(string lnkPath, string dir)
		{
			try
			{
				Type t = Type.GetTypeFromProgID("WScript.Shell");
				object sh = Activator.CreateInstance(t);
				object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnkPath });
				string target = lnk.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, lnk, null) as string;
				if (string.IsNullOrEmpty(target)) return false;
				string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
				return Path.GetFullPath(target).StartsWith(root, StringComparison.OrdinalIgnoreCase);
			}
			catch (Exception) { return false; }
		}

		public static string SafeCombine(string root, string rel)
		{
			string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
			string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Path tidak valid: " + rel);
			return full;
		}

		public static string FormatSize(long b)
		{
			if (b >= 1048576) return (b / 1048576.0).ToString("0.0") + " MB";
			return (b / 1024.0).ToString("0") + " KB";
		}

		public static bool SamePath(string a, string b)
		{
			try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
			catch (Exception) { return false; }
		}

		/// <summary>WebView2 Runtime terdaftar lewat Edge Update, untuk semua pengguna atau pengguna ini.</summary>
		public static bool HasWebView2()
		{
			const string client = @"\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
			string[] keys = { @"SOFTWARE\WOW6432Node" + client, @"SOFTWARE" + client };
			foreach (RegistryKey hive in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
				foreach (string key in keys)
				{
					try
					{
						using (RegistryKey k = hive.OpenSubKey(key))
						{
							string version = k == null ? null : k.GetValue("pv") as string;
							if (!string.IsNullOrEmpty(version) && version != "0.0.0.0") return true;
						}
					}
					catch (Exception) { }
				}
			return false;
		}

		/// <summary>Tampilan registry 32-bit, tempat installer lama (32-bit) mencatat pemasangan semua pengguna.</summary>
		public static RegistryKey Machine32() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32); }

		public static RegistryKey Hive(bool perUser) { return perUser ? Registry.CurrentUser : Registry.LocalMachine; }

		public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenChatter";
	}
	// ====================================================================
	// ====================================================================
	class InstallPlan
	{
		public string Dir;
		public bool PerUser, Desktop, StartMenu;
	}

	static class Installer
	{
		public static string DefaultDir(bool perUser)
		{
			string existing = ExistingDir(perUser);
			if (existing != null) return existing;
			if (perUser) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Open Chatter");
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Open Chatter");
		}

		public static string ExistingDir(bool perUser)
		{
			string dir = RegisteredDir(Util.Hive(perUser));
			if (dir == null && !perUser) dir = RegisteredDir(Util.Machine32());
			return dir;
		}

		static string RegisteredDir(RegistryKey hive)
		{
			try
			{
				using (RegistryKey k = hive.OpenSubKey(Util.UninstallKey))
				{
					if (k == null) return null;
					string d = k.GetValue("InstallLocation") as string;
					return !string.IsNullOrEmpty(d) && Directory.Exists(d) ? d : null;
				}
			}
			catch (Exception) { return null; }
		}

		public static string StartMenuDir(bool perUser)
		{
			string programs = Environment.GetFolderPath(perUser ? Environment.SpecialFolder.Programs : Environment.SpecialFolder.CommonPrograms);
			return Path.Combine(programs, "Open Chatter 2.0");
		}

		public static string DesktopLink(bool perUser)
		{
			string desk = Environment.GetFolderPath(perUser ? Environment.SpecialFolder.DesktopDirectory : Environment.SpecialFolder.CommonDesktopDirectory);
			return Path.Combine(desk, "Open Chatter 2.0.lnk");
		}

		/// <summary>Daftar proses OpenChatter2.0.exe yang berjalan dari folder tujuan.</summary>
		public static List<Process> RunningFrom(string dir)
		{
			List<Process> l = new List<Process>();
			string exe = Path.Combine(dir, "OpenChatter2.0.exe");
			foreach (Process p in Process.GetProcessesByName("OpenChatter2.0"))
			{
				try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) l.Add(p); }
				catch (Exception) { }
			}
			return l;
		}

		/// <summary>True jika aplikasi sudah tertutup. Mencoba menutup dengan sopan dulu.</summary>
		public static bool EnsureClosed(string dir, bool silent)
		{
			for (int attempt = 0; attempt < 3; attempt++)
			{
				List<Process> run = RunningFrom(dir);
				if (run.Count == 0) return true;
				if (!silent)
				{
					DialogResult r = MessageBox.Show(Lang.T("Open Chatter sedang berjalan. Tutup aplikasinya agar pemasangan bisa dilanjutkan.\n\nTekan OK untuk menutupnya otomatis, atau Batal untuk kembali.",
						"Open Chatter is running. It must be closed to continue.\n\nPress OK to close it automatically, or Cancel to go back."),
						"Open Chatter Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
					if (r != DialogResult.OK) return false;
				}
				foreach (Process p in run) { try { p.CloseMainWindow(); } catch (Exception) { } }
				Thread.Sleep(1500);
				foreach (Process p in RunningFrom(dir)) { try { p.Kill(); } catch (Exception) { } }
				Thread.Sleep(500);
			}
			return RunningFrom(dir).Count == 0;
		}

		public static void Install(InstallPlan p, Action<int, string> progress)
		{
			string exe = Path.Combine(p.Dir, "OpenChatter2.0.exe");
			Directory.CreateDirectory(p.Dir);

			// 1) salin file dari payload.llarchive
			Payload.ExtractAll(
				delegate(PayloadEntry e)
				{
					string dest = Util.SafeCombine(p.Dir, e.Path);
					Directory.CreateDirectory(Path.GetDirectoryName(dest));
					return new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
				},
				delegate(PayloadEntry e, long done, long total)
				{
					progress((int)(total == 0 ? 0 : done * 80 / total), Lang.T("Menyalin ", "Copying ") + e.Path);
				});

			// 2) uninstaller = salinan installer ini
			progress(82, Lang.T("Menulis uninstaller", "Writing uninstaller"));
			string unins = Path.Combine(p.Dir, "Uninstall.exe");
			using (Stream small = Assembly.GetExecutingAssembly().GetManifestResourceStream("uninstaller.exe"))
			{
				if (small != null)
					using (FileStream o = new FileStream(unins, FileMode.Create, FileAccess.Write, FileShare.None)) small.CopyTo(o);
				else if (!Util.SamePath(Application.ExecutablePath, unins)) File.Copy(Application.ExecutablePath, unins, true);
			}
			// Daftar file untuk uninstaller; digabung dengan daftar lama agar sisa versi sebelumnya ikut terhapus.
			string list = Path.Combine(p.Dir, Util.FileList);
			List<string> owned = new List<string>(File.Exists(list) ? File.ReadAllLines(list) : new string[0]);
			foreach (string name in Payload.Names())
				if (!owned.Exists(delegate(string x) { return string.Equals(x, name, StringComparison.OrdinalIgnoreCase); })) owned.Add(name);
			File.WriteAllLines(list, owned.ToArray(), new UTF8Encoding(false));
			string uninsArgs = "/uninstall" + (p.PerUser ? " /user" : "");

			// 3) pintasan
			progress(86, Lang.T("Membuat pintasan", "Creating shortcuts"));
			if (p.StartMenu)
			{
				string sm = StartMenuDir(p.PerUser);
				Util.CreateShortcut(Path.Combine(sm, "Open Chatter 2.0.lnk"), exe, "", p.Dir, "Open Chatter", exe + ",0");
				Util.CreateShortcut(Path.Combine(sm, Lang.T("Hapus Open Chatter", "Uninstall Open Chatter") + ".lnk"), unins, uninsArgs, p.Dir, "Uninstall Open Chatter", unins + ",0");
			}
			if (p.Desktop) Util.CreateShortcut(DesktopLink(p.PerUser), exe, "", p.Dir, "Open Chatter", exe + ",0");

			// 4) registrasi di Apps & Features
			progress(92, Lang.T("Mendaftarkan aplikasi", "Registering application"));
			string ver = "1.0";
			try { ver = FileVersionInfo.GetVersionInfo(exe).FileVersion; } catch (Exception) { }
			long size = 0;
			try { foreach (string f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories)) size += new FileInfo(f).Length; } catch (Exception) { }
			using (RegistryKey k = Util.Hive(p.PerUser).CreateSubKey(Util.UninstallKey))
			{
				k.SetValue("DisplayName", "Open Chatter");
				k.SetValue("DisplayVersion", ver);
				k.SetValue("Publisher", "Andi Arsal Nur Al Amin");
				k.SetValue("InstallLocation", p.Dir);
				k.SetValue("DisplayIcon", exe + ",0");
				k.SetValue("UninstallString", "\"" + unins + "\" " + uninsArgs);
				k.SetValue("QuietUninstallString", "\"" + unins + "\" " + uninsArgs + " /S");
				k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
				k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
				k.SetValue("NoModify", 1, RegistryValueKind.DWord);
				k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
			}
			// Buang catatan lama di registry 32-bit agar aplikasi tidak tercantum dua kali.
			if (!p.PerUser && Environment.Is64BitProcess)
				using (RegistryKey old = Util.Machine32()) old.DeleteSubKeyTree(Util.UninstallKey, false);

			Util.NotifyShell();
			progress(100, Lang.T("Selesai", "Done"));
		}

		public static int RunSilent(Options o)
		{
			try
			{
				InstallPlan p = new InstallPlan();
				p.PerUser = o.PerUser;
				p.Dir = Path.GetFullPath(string.IsNullOrEmpty(o.Dir) ? DefaultDir(o.PerUser) : o.Dir);
				p.Desktop = !o.NoDesktop;
				p.StartMenu = !o.NoStartMenu;
				if (!EnsureClosed(p.Dir, true)) return 2;
				Install(p, delegate(int pct, string msg) { });
				return 0;
			}
			catch (Exception) { return 1; }
		}
	}

	// ====================================================================
	static class Uninstaller
	{
		static string Q(string s) { return "\"" + s + "\""; }

		public static int Run(Options o)
		{
			// tahap 1: salin diri ke folder sementara (agar Uninstall.exe sendiri bisa ikut terhapus), lalu jalankan di sana
			if (string.IsNullOrEmpty(o.TmpDir))
			{
				string dir = Path.GetDirectoryName(Application.ExecutablePath);
				string tmp = Path.Combine(Path.GetTempPath(), "openchatter-unins-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
				File.Copy(Application.ExecutablePath, tmp, true);
				string args = "/uninstall /_tmp=" + Q(dir) + (o.PerUser ? " /user" : "") + (o.Silent ? " /S" : "");
				Process.Start(tmp, args);
				return 0;
			}
			return Perform(o);
		}

		static int Perform(Options o)
		{
			string dir = o.TmpDir;
			string self = Application.ExecutablePath;
			try
			{
				// pengaman: hanya hapus jika memang folder instalasi Open Chatter yang terdaftar
				string reg = Installer.ExistingDir(o.PerUser);
				if (reg == null || !Util.SamePath(reg, dir) || !File.Exists(Path.Combine(dir, "Uninstall.exe")))
				{
					if (!o.Silent) MessageBox.Show(Lang.T("Instalasi Open Chatter yang terdaftar tidak ditemukan.", "No registered Open Chatter installation was found."), "Open Chatter", MessageBoxButtons.OK, MessageBoxIcon.Information);
					return 1;
				}

				if (!o.Silent && MessageBox.Show(Lang.T("Hapus Open Chatter dari komputer ini?", "Remove Open Chatter from this computer?"), "Open Chatter", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
					return 0;
				if (!Installer.EnsureClosed(dir, o.Silent)) return 2;

				// file
				List<string> failed = new List<string>();
				List<string> dirs = new List<string>();
				string list = Path.Combine(dir, Util.FileList);
				IEnumerable<string> names = File.Exists(list) ? (IEnumerable<string>)File.ReadAllLines(list) : Payload.Names();
				string rootDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
				foreach (string name in names)
				{
					if (name.Trim().Length == 0) continue;
					try
					{
						string f = Util.SafeCombine(dir, name);
						if (File.Exists(f)) File.Delete(f);
						// semua folder di antara file dan folder instalasi dicatat; hanya yang kosong yang dihapus
						for (string d = Path.GetDirectoryName(f); d != null && d.Length > rootDir.Length; d = Path.GetDirectoryName(d))
							if (!dirs.Contains(d)) dirs.Add(d);
					}
					catch (Exception) { failed.Add(name); }
				}
				try { File.Delete(list); } catch (Exception) { }
				try { File.Delete(Path.Combine(dir, "Uninstall.exe")); } catch (Exception) { }
				dirs.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
				foreach (string d in dirs) { try { if (Directory.Exists(d) && Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d); } catch (Exception) { } }
				try { if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch (Exception) { }

				// pintasan
				string sm = Installer.StartMenuDir(o.PerUser);
				try
				{
					if (Directory.Exists(sm))
					{
						foreach (string f in Directory.GetFiles(sm, "*.lnk")) if (Util.ShortcutPointsInto(f, dir)) File.Delete(f);
						if (Directory.GetFileSystemEntries(sm).Length == 0) Directory.Delete(sm);
					}
				}
				catch (Exception) { }
				try { string dl = Installer.DesktopLink(o.PerUser); if (File.Exists(dl) && Util.ShortcutPointsInto(dl, dir)) File.Delete(dl); } catch (Exception) { }

				// registry
				try { Util.Hive(o.PerUser).DeleteSubKeyTree(Util.UninstallKey, false); } catch (Exception) { }
				if (!o.PerUser) { try { using (RegistryKey old = Util.Machine32()) old.DeleteSubKeyTree(Util.UninstallKey, false); } catch (Exception) { } }
				Util.NotifyShell();

				// data aplikasi (opsional). Chat di Documents\OpenChatter tidak pernah dihapus.
				string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenChatter2.0");
				if (!o.Silent && Directory.Exists(data) &&
					MessageBox.Show(Lang.T("Hapus juga data aplikasi: pengaturan, engine llama.cpp, dan model AI yang sudah diunduh (bisa beberapa GB)?\n\n" + data + "\n\nChat Anda di folder Documents tidak akan dihapus.",
						"Also remove application data: settings, the llama.cpp engine, and downloaded AI models (possibly several GB)?\n\n" + data + "\n\nYour chats in the Documents folder will not be removed."),
						"Open Chatter", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
				{
					try { Directory.Delete(data, true); }
					catch (Exception ex)
					{
						MessageBox.Show(Lang.T("Sebagian data tidak bisa dihapus:\n", "Some data could not be removed:\n") + ex.Message, "Open Chatter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					}
				}

				if (!o.Silent)
					MessageBox.Show(failed.Count == 0
						? Lang.T("Open Chatter berhasil dihapus.", "Open Chatter was removed successfully.")
						: Lang.T("Open Chatter dihapus, tetapi beberapa file tidak bisa dihapus (sedang dipakai):\n", "Open Chatter was removed, but some files could not be deleted (in use):\n") + string.Join("\n", failed.ToArray()),
						"Open Chatter", MessageBoxButtons.OK, MessageBoxIcon.Information);
				return 0;
			}
			finally
			{
				// hapus salinan sementara ini setelah proses keluar
				try
				{
					ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q " + Q(self));
					psi.CreateNoWindow = true;
					psi.WindowStyle = ProcessWindowStyle.Hidden;
					psi.UseShellExecute = false;
					Process.Start(psi);
				}
				catch (Exception) { }
			}
		}

	}

	// ====================================================================
	/// <summary>Warna aksen sama dengan aplikasi (diambil dari ikon logo) serta gaya kontrol datar.</summary>
	static class Accent
	{
		public static readonly Color Main = Color.FromArgb(0, 128, 132);          // teal, sama dengan aplikasi
		public static readonly Color Highlight = Color.FromArgb(72, 214, 196);    // teal muda
		static readonly Color Hover = Color.FromArgb(226, 246, 245);
		static readonly Color Pressed = Color.FromArgb(196, 236, 233);
		static readonly Color Border = Color.FromArgb(214, 214, 214);

		public static void StyleButton(Button b, bool primary)
		{
			b.FlatStyle = FlatStyle.Flat;
			b.UseVisualStyleBackColor = false;
			b.Cursor = Cursors.Hand;
			b.FlatAppearance.BorderSize = 1;
			if (primary)
			{
				// tombol utama: warna aksen; abu-abu saat tidak aktif
				EventHandler paint = delegate
				{
					b.BackColor = b.Enabled ? Main : Color.FromArgb(225, 225, 225);
					b.ForeColor = Color.White;
					b.FlatAppearance.BorderColor = b.BackColor;
				};
				b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 150, 154);
				b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 98, 101);
				b.EnabledChanged += paint;
				paint(b, EventArgs.Empty);
			}
			else
			{
				b.BackColor = Color.White;
				b.FlatAppearance.BorderColor = Border;
				b.FlatAppearance.MouseOverBackColor = Hover;
				b.FlatAppearance.MouseDownBackColor = Pressed;
			}
		}

		/// <summary>Kotak centang datar berwarna aksen.</summary>
		public static void StyleCheck(CheckBox c)
		{
			bool hover = false;
			c.MouseEnter += delegate { hover = true; c.Invalidate(); };
			c.MouseLeave += delegate { hover = false; c.Invalidate(); };
			c.GotFocus += delegate { c.Invalidate(); };
			c.LostFocus += delegate { c.Invalidate(); };
			c.Paint += delegate(object sender, PaintEventArgs e)
			{
				Graphics g = e.Graphics;
				Color back = c.Parent != null ? c.Parent.BackColor : SystemColors.Control;
				g.Clear(back);
				int size = Math.Max(12, (int)Math.Round(c.Font.GetHeight(g) * 0.85f));
				Rectangle box = new Rectangle(1, (c.ClientSize.Height - size) / 2, size, size);
				using (SolidBrush b = new SolidBrush(c.Checked ? Main : Color.White)) g.FillRectangle(b, box);
				using (Pen p = new Pen(c.Checked || hover || c.Focused ? Main : Color.FromArgb(96, 96, 96), Math.Max(1f, size / 12f)))
					g.DrawRectangle(p, box);
				if (c.Checked)
				{
					g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
					using (Pen p = new Pen(Color.White, size / 7f))
						g.DrawLines(p, new PointF[] {
							new PointF(box.X + size * 0.2f, box.Y + size * 0.52f),
							new PointF(box.X + size * 0.42f, box.Y + size * 0.74f),
							new PointF(box.X + size * 0.82f, box.Y + size * 0.28f) });
					g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
				}
				int x = box.Right + size / 2;
				TextRenderer.DrawText(g, c.Text, c.Font, new Rectangle(x, 0, c.ClientSize.Width - x, c.ClientSize.Height), SystemColors.ControlText,
					TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
			};
		}

		/// <summary>Garis gradasi aksen.</summary>
		public static void FillGradient(Graphics g, RectangleF r)
		{
			if (r.Width <= 0 || r.Height <= 0) return;
			using (System.Drawing.Drawing2D.LinearGradientBrush b = new System.Drawing.Drawing2D.LinearGradientBrush(
				new RectangleF(r.X, r.Y, r.Width + 1, r.Height + 1), Main, Highlight, 0f))
				g.FillRectangle(b, r);
		}
	}

	/// <summary>Progress bar datar bergradasi; nilai 0-100 bergerak halus.</summary>
	class AccentProgressBar : Control
	{
		float shown;
		int target;
		readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

		public AccentProgressBar()
		{
			SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
				ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
			timer.Interval = 15;
			timer.Tick += delegate
			{
				shown += (target - shown) * 0.25f;
				if (Math.Abs(target - shown) < 0.5f) { shown = target; timer.Stop(); }
				Invalidate();
			};
		}

		public int Value
		{
			get { return target; }
			set
			{
				target = Math.Max(0, Math.Min(100, value));
				if (target < shown) { shown = target; Invalidate(); }
				else timer.Start();
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing) timer.Dispose();
			base.Dispose(disposing);
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			e.Graphics.Clear(Color.FromArgb(222, 222, 222));
			Accent.FillGradient(e.Graphics, new RectangleF(0, 0, Width * shown / 100f, Height));
		}
	}

	// ====================================================================
	/// <summary>Splash tanpa bingkai (gambar PNG tertanam) yang tampil 1 detik sebelum wizard.</summary>
	class SplashForm : Form
	{
		public SplashForm()
		{
			AutoScaleMode = AutoScaleMode.None;
			FormBorderStyle = FormBorderStyle.None;
			StartPosition = FormStartPosition.CenterScreen;
			ShowInTaskbar = false;
			TopMost = true;
			BackColor = Color.White;
			float k = DpiScale();
			ClientSize = new Size((int)(462 * k), (int)(190 * k));   // 1/2 dari ukuran gambar asli (924 x 380)

			Image img = LoadImage();

			PictureBox pb = new PictureBox();
			pb.Dock = DockStyle.Fill;
			pb.SizeMode = PictureBoxSizeMode.Zoom;   // proporsi asli gambar dipertahankan
			pb.BackColor = Color.White;
			pb.Image = img;
			Controls.Add(pb);
			Paint += delegate(object sender, PaintEventArgs e) { e.Graphics.DrawRectangle(Pens.Silver, 0, 0, Width - 1, Height - 1); };

			System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
			t.Interval = 1000;   // tepat 1 detik
			t.Tick += delegate { t.Stop(); Close(); };
			Shown += delegate { t.Start(); };
		}

		/// <summary>Gambar splash tertanam; null bila tidak bisa dibaca.</summary>
		public static Image LoadImage()
		{
			try
			{
				Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("splash.png");
				if (s != null) using (s) return Image.FromStream(new MemoryStream(ReadAll(s)));
			}
			catch (Exception) { }
			return null;
		}

		static byte[] ReadAll(Stream s)
		{
			MemoryStream ms = new MemoryStream();
			byte[] b = new byte[81920]; int n;
			while ((n = s.Read(b, 0, b.Length)) > 0) ms.Write(b, 0, n);
			return ms.ToArray();
		}

		static float DpiScale()
		{
			using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
		}
	}

	// ====================================================================
	class SetupForm : Form
	{
		readonly Options opt;
		Panel header, bottom, content;
		Label lblTitle, lblSub;
		Button btnBack, btnNext, btnCancel;
		Panel[] pages = new Panel[4];
		int page = 0;
		readonly bool hasLicense = Payload.ReadText("LICENSE.txt").Length > 0;
		bool installing, installed;
		float k = 1f;   // faktor DPI (semua ukuran dihitung dari nilai dasar 96 dpi)

		// halaman 0
		Label lblWelcome; TextBox txtLicense; CheckBox chkAccept;
		// halaman 1
		Label lblPick, lblNote, lblRuntime; GroupBox grpTasks;
		TextBox txtDir; Button btnBrowse; Label lblSpace, lblMode;
		CheckBox chkDesktop, chkStart;
		// halaman 2
		AccentProgressBar bar; Label lblStatus;
		// halaman 3
		Label lblDone; CheckBox chkRun;
		string installedDir;

		int S(int v) { return (int)Math.Round(v * k); }

		public SetupForm(Options o)
		{
			opt = o;
			using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
			AutoScaleMode = AutoScaleMode.None;   // tata letak dihitung sendiri (mengikuti DPI dan ukuran jendela)
			Font = new Font("Segoe UI", 9F);
			Text = "Open Chatter Setup";
			FormBorderStyle = FormBorderStyle.FixedDialog;
			MaximizeBox = false;
			StartPosition = FormStartPosition.CenterScreen;
			Size = new Size(S(640), S(480));   // ukuran jendela 640 x 480
			try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

			// --- kerangka (header atas, tombol bawah, isi di tengah) ---
			header = new Panel(); header.Dock = DockStyle.Top; header.Height = S(66); header.BackColor = Color.White;
			lblTitle = new Label(); lblTitle.AutoSize = false; lblTitle.Font = new Font("Segoe UI", 13F, FontStyle.Bold);
			lblSub = new Label(); lblSub.AutoSize = false; lblSub.ForeColor = SystemColors.GrayText;
			header.Controls.Add(lblTitle); header.Controls.Add(lblSub);
			Panel line1 = new Panel(); line1.Dock = DockStyle.Top; line1.Height = S(3);
			line1.Paint += delegate(object sender, PaintEventArgs e) { Accent.FillGradient(e.Graphics, line1.ClientRectangle); };
			line1.Resize += delegate { line1.Invalidate(); };
			lblTitle.ForeColor = Accent.Main;

			content = new Panel(); content.Dock = DockStyle.Fill;
			Panel line2 = new Panel(); line2.Dock = DockStyle.Bottom; line2.Height = 1; line2.BackColor = SystemColors.ControlDark;
			bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = S(54);
			btnBack = new Button(); btnBack.Click += delegate { Go(page - 1); };
			btnNext = new Button(); btnNext.Click += NextClick;
			btnCancel = new Button(); btnCancel.Click += delegate { Close(); };
			bottom.Controls.Add(btnBack); bottom.Controls.Add(btnNext); bottom.Controls.Add(btnCancel);
			// urutan: isi dulu, lalu garis & panel tepi (yang ditambahkan belakangan menempel paling luar)
			Controls.Add(content); Controls.Add(line2); Controls.Add(bottom); Controls.Add(line1); Controls.Add(header);
			AddSideImage();

			BuildPage0(); BuildPage1(); BuildPage2(); BuildPage3();
			Accent.StyleButton(btnNext, true);
			foreach (Button b in new Button[] { btnBack, btnCancel, btnBrowse }) Accent.StyleButton(b, false);
			foreach (CheckBox c in new CheckBox[] { chkAccept, chkDesktop, chkStart, chkRun }) Accent.StyleCheck(c);
			content.Resize += delegate { LayoutAll(); };
			header.Resize += delegate { LayoutAll(); };
			bottom.Resize += delegate { LayoutAll(); };
			Go(hasLicense ? 0 : 1);
			LayoutAll();
			FormClosing += OnClosing;
		}

		// panel gambar di tepi kiri: gambar splash diputar 90 derajat berlawanan arah jarum jam
		void AddSideImage()
		{
			Image img = SplashForm.LoadImage();
			if (img == null) return;

			Panel side = new Panel();
			side.Dock = DockStyle.Left;
			side.Width = S(128);
			side.BackColor = Color.White;
			side.Padding = new Padding(S(12), S(14), S(12), S(14));

			PictureBox pb = new PictureBox();
			pb.Dock = DockStyle.Fill;
			pb.SizeMode = PictureBoxSizeMode.Zoom;
			pb.Image = CropAndRotate(img);
			side.Controls.Add(pb);

			Panel line = new Panel(); line.Dock = DockStyle.Left; line.Width = 1; line.BackColor = SystemColors.ControlDark;
			// ditambahkan paling akhir agar menempel paling kiri setinggi jendela
			Controls.Add(line); Controls.Add(side);
		}

		static Image CropAndRotate(Image source)
		{
			// buang ruang putih di sekeliling logo (perbandingan terhadap gambar asli 924 x 380)
			float sx = source.Width / 924f, sy = source.Height / 380f;
			Rectangle crop = Rectangle.Round(new RectangleF(72 * sx, 110 * sy, 780 * sx, 160 * sy));
			Bitmap result = new Bitmap(crop.Width, crop.Height);
			using (Graphics g = Graphics.FromImage(result))
			{
				g.Clear(Color.White);
				g.DrawImage(source, new Rectangle(0, 0, crop.Width, crop.Height), crop, GraphicsUnit.Pixel);
			}
			result.RotateFlip(RotateFlipType.Rotate270FlipNone);   // 270 searah jarum jam = 90 berlawanan
			return result;
		}

		Panel NewPage()
		{
			Panel p = new Panel(); p.Dock = DockStyle.Fill; p.Visible = false; content.Controls.Add(p); return p;
		}

		void BuildPage0()
		{
			Panel p = pages[0] = NewPage();
			lblWelcome = new Label(); lblWelcome.AutoSize = false;
			lblWelcome.Text = Lang.T("Baca dan setujui persyaratan lisensi berikut untuk melanjutkan.",
				"Please read and accept the following license terms to continue.");
			txtLicense = new TextBox();
			txtLicense.Multiline = true; txtLicense.ReadOnly = true; txtLicense.ScrollBars = ScrollBars.Vertical; txtLicense.BackColor = Color.White;
			string license = Payload.ReadText("LICENSE.txt");
			string voiceLicense = Payload.ReadText("voice/Supertonic-3-OpenRAIL-M.txt");
			if (voiceLicense.Length > 0)
			{
				string line = new string('=', 44);
				license = Lang.T(
					"PERSETUJUAN INI MENCAKUP DUA LISENSI:\n1. Open Chatter (MIT).\n2. Model suara Supertonic 3 (BigScience OpenRAIL-M, di bawah).\n" +
					"Dengan melanjutkan, Anda setuju untuk mematuhi batasan pemakaian pada pasal 5 dan Attachment A lisensi model suara, " +
					"dan meneruskannya kepada siapa pun yang Anda beri model itu.\n",
					"THIS AGREEMENT COVERS TWO LICENSES:\n1. Open Chatter (MIT).\n2. The Supertonic 3 voice model (BigScience OpenRAIL-M, below).\n" +
					"By continuing you agree to comply with the use-based restrictions in paragraph 5 and Attachment A of the voice model license, " +
					"and to pass them on to anyone you give the model to.\n") +
					"\n" + line + "\n1. Open Chatter\n" + line + "\n\n" + license +
					"\n\n" + line + "\n2. " + Lang.T("Model suara Supertonic 3", "Supertonic 3 voice model") + "\n" + line + "\n\n" +
					Payload.ReadText("voice/NOTICE.txt") + "\n\n" + voiceLicense;
			}
			txtLicense.Text = license.Replace("\r\n", "\n").Replace("\n", "\r\n");
			txtLicense.Select(0, 0);
			chkAccept = new CheckBox();
			chkAccept.Text = voiceLicense.Length > 0
				? Lang.T("Saya menerima kedua lisensi, termasuk batasan pemakaian model suara.", "I accept both licenses, including the voice model use restrictions.")
				: Lang.T("Saya menerima persyaratan lisensi di atas.", "I accept the license terms above.");
			chkAccept.CheckedChanged += delegate { UpdateButtons(); };
			p.Controls.Add(lblWelcome); p.Controls.Add(txtLicense); p.Controls.Add(chkAccept);
		}

		void BuildPage1()
		{
			Panel p = pages[1] = NewPage();
			lblPick = new Label(); lblPick.AutoSize = false;
			lblPick.Text = Lang.T("Pasang Open Chatter di folder berikut:", "Install Open Chatter to the following folder:");
			txtDir = new TextBox();
			txtDir.Text = Installer.DefaultDir(opt.PerUser);
			if (!string.IsNullOrEmpty(opt.Dir)) txtDir.Text = opt.Dir;
			txtDir.TextChanged += delegate { UpdateSpace(); };
			btnBrowse = new Button();
			btnBrowse.Text = Lang.T("Telusuri...", "Browse...");
			btnBrowse.Click += BrowseClick;
			lblSpace = new Label(); lblSpace.AutoSize = false; lblSpace.ForeColor = SystemColors.GrayText;
			lblMode = new Label(); lblMode.AutoSize = false; lblMode.ForeColor = Color.DarkGreen;

			grpTasks = new GroupBox();
			grpTasks.Text = Lang.T("Tugas tambahan", "Additional tasks");
			chkDesktop = new CheckBox(); chkDesktop.Checked = !opt.NoDesktop;
			chkDesktop.Text = Lang.T("Buat ikon di Desktop", "Create a Desktop shortcut");
			chkStart = new CheckBox(); chkStart.Checked = !opt.NoStartMenu;
			chkStart.Text = Lang.T("Buat pintasan di menu Start", "Create Start Menu shortcuts");
			grpTasks.Controls.Add(chkDesktop); grpTasks.Controls.Add(chkStart);

			lblNote = new Label(); lblNote.AutoSize = false; lblNote.ForeColor = SystemColors.GrayText;
			lblNote.Text = opt.PerUser
				? Lang.T("Mode per-pengguna: dipasang hanya untuk akun Anda (tanpa administrator).", "Per-user mode: installed for your account only (no administrator needed).")
				: Lang.T("Dipasang untuk semua pengguna komputer ini (membutuhkan izin administrator).", "Installed for all users of this computer (requires administrator permission).");
			p.Controls.Add(lblPick); p.Controls.Add(txtDir); p.Controls.Add(btnBrowse); p.Controls.Add(lblSpace);
			p.Controls.Add(lblMode); p.Controls.Add(grpTasks); p.Controls.Add(lblNote);

			lblRuntime = new Label(); lblRuntime.AutoSize = false; lblRuntime.ForeColor = Color.FromArgb(160, 90, 0);
			lblRuntime.Text = Util.HasWebView2() ? "" : Lang.T(
				"Microsoft Edge WebView2 Runtime belum terdeteksi. Aplikasi memerlukannya dan akan menawarkan halaman unduhannya.",
				"Microsoft Edge WebView2 Runtime was not detected. The app needs it and will offer its download page.");
			p.Controls.Add(lblRuntime);
		}

		void BuildPage2()
		{
			Panel p = pages[2] = NewPage();
			lblStatus = new Label(); lblStatus.AutoSize = false;
			bar = new AccentProgressBar();
			p.Controls.Add(lblStatus); p.Controls.Add(bar);
		}

		void BuildPage3()
		{
			Panel p = pages[3] = NewPage();
			lblDone = new Label(); lblDone.AutoSize = false; lblDone.Font = new Font("Segoe UI", 10F);
			chkRun = new CheckBox(); chkRun.Checked = true;
			chkRun.Text = Lang.T("Jalankan Open Chatter sekarang", "Launch Open Chatter now");
			p.Controls.Add(lblDone); p.Controls.Add(chkRun);
		}

		// -------- tata letak (mengikuti ukuran jendela dan DPI) --------
		void LayoutAll()
		{
			int W = content.ClientSize.Width, H = content.ClientSize.Height;
			if (W <= 0 || H <= 0) return;
			int m = S(20);                 // margin kiri/kanan
			int fw = W - 2 * m;            // lebar isi

			// header
			lblTitle.SetBounds(S(24), S(6), header.ClientSize.Width - S(48), S(32));
			lblSub.SetBounds(S(26), S(38), header.ClientSize.Width - S(52), S(22));

			// tombol bawah (rata kanan)
			int bw = S(96), bh = S(30), gap = S(8), by = (bottom.ClientSize.Height - bh) / 2;
			int right = bottom.ClientSize.Width - S(20);
			btnCancel.SetBounds(right - bw, by, bw, bh);
			btnNext.SetBounds(right - 2 * bw - gap, by, bw, bh);
			btnBack.SetBounds(right - 3 * bw - 2 * gap, by, bw, bh);

			// halaman 0 - lisensi
			lblWelcome.SetBounds(m, S(12), fw, S(22));
			txtLicense.SetBounds(m, S(40), fw, H - S(40) - S(46));
			chkAccept.SetBounds(m, H - S(36), fw, S(24));

			// halaman 1 - lokasi
			lblPick.SetBounds(m, S(12), fw, S(22));
			int browseW = S(100);
			txtDir.SetBounds(m, S(38), fw - browseW - S(10), S(26));
			btnBrowse.SetBounds(m + fw - browseW, S(36), browseW, S(30));
			lblSpace.SetBounds(m, S(72), fw, S(20));
			lblMode.SetBounds(m, S(94), fw, S(20));
			grpTasks.SetBounds(m, S(122), fw, S(86));
			chkDesktop.SetBounds(S(16), S(24), fw - S(32), S(24));
			chkStart.SetBounds(S(16), S(50), fw - S(32), S(24));
			lblNote.SetBounds(m, S(220), fw, S(40));
			lblRuntime.SetBounds(m, S(262), fw, S(40));

			// halaman 2 - proses
			lblStatus.SetBounds(m, S(56), fw, S(22));
			bar.SetBounds(m, S(86), fw, S(24));

			// halaman 3 - selesai
			lblDone.SetBounds(m, S(36), fw, S(80));
			chkRun.SetBounds(m, S(130), fw, S(24));
		}

		// -------- navigasi --------
		void Go(int n)
		{
			page = n;
			for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == n;
			string[] titles = {
				Lang.T("Lisensi", "License"),
				Lang.T("Pilih lokasi pemasangan", "Choose install location"),
				Lang.T("Memasang...", "Installing..."),
				Lang.T("Pemasangan selesai", "Setup complete")
			};
			lblTitle.Text = "Open Chatter";
			lblSub.Text = titles[n] + "  -  " + Lang.T("oleh Andi Arsal Nur Al Amin", "by Andi Arsal Nur Al Amin");
			if (n == 1) UpdateSpace();
			UpdateButtons();
		}

		void UpdateButtons()
		{
			btnBack.Text = Lang.T("< Kembali", "< Back");
			btnCancel.Text = Lang.T("Batal", "Cancel");
			btnBack.Visible = page == 1 && hasLicense;
			btnCancel.Visible = page < 2;
			btnNext.Enabled = true;
			switch (page)
			{
				case 0: btnNext.Text = Lang.T("Lanjut >", "Next >"); btnNext.Enabled = chkAccept.Checked; break;
				case 1: btnNext.Text = Lang.T("Pasang", "Install"); break;
				case 2: btnNext.Text = Lang.T("Pasang", "Install"); btnNext.Enabled = false; break;
				case 3: btnNext.Text = Lang.T("Selesai", "Finish"); break;
			}
			AcceptButton = btnNext;
		}

		void NextClick(object sender, EventArgs e)
		{
			if (page == 0) Go(1);
			else if (page == 1) StartInstall();
			else if (page == 3)
			{
				if (chkRun.Checked && installedDir != null)
				{
					try { Process.Start(new ProcessStartInfo(Path.Combine(installedDir, "OpenChatter2.0.exe")) { WorkingDirectory = installedDir, UseShellExecute = true }); }
					catch (Exception) { }
				}
				Close();
			}
		}

		void OnClosing(object sender, FormClosingEventArgs e)
		{
			if (installing) { e.Cancel = true; return; }
			if (page < 2 && !installed && e.CloseReason == CloseReason.UserClosing)
			{
				if (MessageBox.Show(Lang.T("Batalkan pemasangan Open Chatter?", "Cancel the Open Chatter setup?"), "Open Chatter Setup",
					MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
			}
		}

		void BrowseClick(object sender, EventArgs e)
		{
			using (FolderBrowserDialog f = new FolderBrowserDialog())
			{
				f.Description = Lang.T("Pilih folder tujuan pemasangan", "Select the destination folder");
				try { string cur = Path.GetFullPath(txtDir.Text); f.SelectedPath = Directory.Exists(cur) ? cur : Path.GetDirectoryName(cur); } catch (Exception) { }
				if (f.ShowDialog(this) == DialogResult.OK)
				{
					string chosen = f.SelectedPath;
					// bila memilih folder yang sudah ada, pasang di dalam subfolder Open Chatter agar tidak mengotori folder lain
					if (!string.Equals(Path.GetFileName(chosen.TrimEnd('\\')), "Open Chatter", StringComparison.OrdinalIgnoreCase) && Directory.Exists(chosen) && Directory.GetFileSystemEntries(chosen).Length > 0)
						chosen = Path.Combine(chosen, "Open Chatter");
					txtDir.Text = chosen;
				}
			}
		}

		void UpdateSpace()
		{
			long need = 0;
			try { need = Payload.TotalBytes(); } catch (Exception) { }
			string free = "";
			try
			{
				string root = Path.GetPathRoot(Path.GetFullPath(txtDir.Text));
				DriveInfo di = new DriveInfo(root);
				free = "   " + Lang.T("Ruang kosong: ", "Free space: ") + Util.FormatSize(di.AvailableFreeSpace);
			}
			catch (Exception) { }
			lblSpace.Text = Lang.T("Dibutuhkan sekitar ", "About ") + Util.FormatSize(need) + Lang.T(" ruang disk.", " of disk space is required.") + free;
			string existing = Installer.ExistingDir(opt.PerUser);
			lblMode.Text = existing != null && Util.SamePath(existing, txtDir.Text)
				? Lang.T("Open Chatter sudah terpasang di folder ini. Pemasangan akan memperbaruinya.", "Open Chatter is already installed here. Setup will update it.")
				: "";
		}

		// -------- pemasangan --------
		void StartInstall()
		{
			InstallPlan p = new InstallPlan();
			try
			{
				p.Dir = Path.GetFullPath(txtDir.Text.Trim());
				if (Path.GetPathRoot(p.Dir).TrimEnd('\\').Length == p.Dir.TrimEnd('\\').Length) throw new ArgumentException();
			}
			catch (Exception)
			{
				MessageBox.Show(Lang.T("Folder tujuan tidak valid. Pilih folder (bukan akar drive).", "Invalid destination folder. Choose a folder (not a drive root)."), "Open Chatter Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}
			p.PerUser = opt.PerUser; p.Desktop = chkDesktop.Checked; p.StartMenu = chkStart.Checked;

			if (Directory.Exists(p.Dir) && Directory.GetFileSystemEntries(p.Dir).Length > 0 && !File.Exists(Path.Combine(p.Dir, "OpenChatter2.0.exe")))
				if (MessageBox.Show(Lang.T("Folder tujuan sudah berisi file lain. Lanjutkan memasang di sini?", "The destination folder already contains other files. Install here anyway?"),
					"Open Chatter Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

			if (!Installer.EnsureClosed(p.Dir, false)) return;

			installing = true;
			Go(2);
			bar.Value = 0;
			Thread t = new Thread(delegate()
			{
				Exception err = null;
				try
				{
					Installer.Install(p, delegate(int pct, string msg)
					{
						BeginInvoke((MethodInvoker)delegate { bar.Value = Math.Max(0, Math.Min(100, pct)); lblStatus.Text = msg; });
					});
				}
				catch (Exception ex) { err = ex; }
				BeginInvoke((MethodInvoker)delegate { InstallFinished(p, err); });
			});
			t.IsBackground = true;
			t.Start();
		}

		void InstallFinished(InstallPlan p, Exception err)
		{
			installing = false;
			if (err != null)
			{
				MessageBox.Show(Lang.T("Pemasangan gagal:\n\n", "Setup failed:\n\n") + err.Message, "Open Chatter Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
				Go(1);
				return;
			}
			installed = true;
			installedDir = p.Dir;
			lblDone.Text = Lang.T("Open Chatter berhasil dipasang di:\n", "Open Chatter was installed successfully to:\n") + p.Dir;
			Go(3);
		}
	}
}
