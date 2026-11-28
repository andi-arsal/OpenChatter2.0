using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using OpenChatter2._0.UI;

namespace OpenChatter2._0
{
    sealed class Program
    {
        static Mutex mutex;
        [STAThread]
        static void Main()
        {
            // Harus paling awal, sebelum jendela apa pun dibuat (termasuk MessageBox),
            // agar Windows tidak meregangkan tampilan sehingga buram.
            if (Environment.OSVersion.Version.Major >= 6)
                SetProcessDPIAware();

            bool createdNew;
            mutex = new Mutex(true, "OpenChatter2.0_mutex", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "Aplikasi sudah berjalan.",
                    "Informasi",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
            // GitHub, Hugging Face, dan Google butuh TLS 1.2 ke atas.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Dpi.Initialize();
            Application.Run(new MainForm());
            mutex.ReleaseMutex();
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
