using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Windows.Forms;
using MetroFramework;
using MetroFramework.Forms;

namespace OpenChatter2._0.Host
{
    /// <summary>
    /// MetroFramework memakai ukuran piksel tetap. Class ini menyesuaikan font judul dan
    /// tombol jendela MetroForm dengan skala layar. Isi jendela (WebView2) sudah menangani DPI sendiri.
    /// </summary>
    internal static class MetroDpi
    {
        public static float Factor { get; private set; } = 1f;

        public static int S(int value)
        {
            return (int)Math.Round(value * Factor);
        }

        /// <summary>Panggil setelah proses DPI-aware dan sebelum jendela Metro dibuat.</summary>
        public static void Initialize()
        {
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                Factor = graphics.DpiX / 96f;
            if (Factor > 1f)
                ScaleMetroFonts();
        }

        /// <summary>
        /// Font MetroFramework dibuat dalam satuan piksel dan tidak punya pengaturan publik,
        /// jadi pembuat font internalnya (versi 1.4.0) dibungkus dengan proxy.
        /// </summary>
        private static void ScaleMetroFonts()
        {
            try
            {
                var field = typeof(MetroFonts).GetField("FontResolver",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                object original = field?.GetValue(null);
                if (original == null)
                {
                    Trace.WriteLine("DPI: FontResolver MetroFramework tidak ditemukan.");
                    return;
                }
                field.SetValue(null, new FontScaler(field.FieldType, original, Factor).GetTransparentProxy());
            }
            catch (Exception ex) when (ex is FieldAccessException || ex is ArgumentException ||
                                       ex is TargetInvocationException || ex is TypeLoadException)
            {
                // Aplikasi tetap jalan, hanya judul yang tidak diperbesar.
                Trace.WriteLine("DPI: " + ex.Message);
            }
        }

        /// <summary>Tombol minimize/maximize/close dipatok 25x20 piksel sehingga ikonnya terpotong.</summary>
        public static void ScaleWindowButtons(MetroForm form)
        {
            if (Factor <= 1f)
                return;
            var buttons = new List<Control>();
            var arranging = false;
            Action arrange = () =>
            {
                if (arranging)
                    return;
                arranging = true;
                int right = form.ClientSize.Width - 5;
                foreach (var button in buttons)
                {
                    button.Size = new Size(S(25), S(20));
                    right -= button.Width;
                    button.Location = new Point(right, 6);
                }
                arranging = false;
            };

            // MetroForm menaruh ulang tombolnya setiap resize, jadi disusun lagi setelahnya.
            form.Shown += (s, e) =>
            {
                foreach (Control control in form.Controls)
                    if (control.GetType().Name == "MetroFormButton")
                        buttons.Add(control);
                buttons.Sort((a, b) => b.Left.CompareTo(a.Left)); // dari kanan: close, maximize, minimize
                foreach (var button in buttons)
                    button.LocationChanged += (x, y) => arrange();
                arrange();
            };
        }

        private sealed class FontScaler : RealProxy
        {
            private readonly object target;
            private readonly float factor;

            public FontScaler(Type contract, object target, float factor) : base(contract)
            {
                this.target = target;
                this.factor = factor;
            }

            public override IMessage Invoke(IMessage message)
            {
                var call = (IMethodCallMessage)message;
                var args = call.Args;
                // ResolveFont(string familyName, float size, FontStyle style, GraphicsUnit unit)
                if (args.Length == 4 && args[1] is float && args[3] is GraphicsUnit &&
                    (GraphicsUnit)args[3] == GraphicsUnit.Pixel)
                {
                    float size = (float)args[1];
                    // Judul MetroForm (24 px) digambar di kotak setinggi 40 px, jadi dibatasi
                    // agar ekor huruf tidak terpotong.
                    args[1] = size == 24f ? Math.Min(size * factor, 29f) : size * factor;
                }
                try
                {
                    object result = call.MethodBase.Invoke(target, args);
                    return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
                }
                catch (TargetInvocationException ex)
                {
                    return new ReturnMessage(ex.InnerException, call);
                }
            }
        }
    }
}
