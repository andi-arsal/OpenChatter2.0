using System;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using OpenChatter2._0.Core;
using OpenChatter2._0.Host;

namespace OpenChatter2._0
{
    sealed class Program
    {
        static Mutex mutex;
        [STAThread]
        static void Main()
        {
            // Harus paling awal, sebelum DLL yang ditanam dipakai.
            EmbeddedLibraries.Register();
            EnableHighDpi();

            bool createdNew;
            mutex = new Mutex(true, "OpenChatter2.0_mutex", out createdNew);
            if (!createdNew)
            {
                L.Use(AppSettings.Load().Language);
                MessageBox.Show(
                    L.T("dialog.alreadyRunning"),
                    L.T("dialog.info"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
            // GitHub, Hugging Face, dan Google butuh TLS 1.2 ke atas.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run();
            mutex.ReleaseMutex();
        }

        // Dipisah agar tipe WebView2 baru dimuat setelah resolver terpasang.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run()
        {
            MetroDpi.Initialize();
            Application.Run(new MainForm());
        }

        /// <summary>Per-monitor DPI (Windows 10 1703+), agar tetap tajam di monitor berskala beda.</summary>
        private static void EnableHighDpi()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) // PER_MONITOR_AWARE_V2
                    return;
            }
            catch (EntryPointNotFoundException) { }
            SetProcessDPIAware();
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
