using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using MetroFramework;

namespace OpenChatter2._0.UI
{
    /// <summary>
    /// Penskalaan DPI. Semua ukuran di kode ditulis untuk 96 DPI (100%),
    /// lalu dikalikan faktor layar lewat S() atau Control.Scale().
    /// </summary>
    public static class Dpi
    {
        public static float Factor { get; private set; } = 1f;

        /// <summary>Panggil setelah SetProcessDPIAware dan sebelum kontrol apa pun dibuat.</summary>
        public static void Initialize()
        {
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                Factor = graphics.DpiX / 96f;
            if (Factor > 1f)
                ScaleMetroFonts();
        }

        public static int S(int value)
        {
            return (int)Math.Round(value * Factor);
        }

        public static Size S(int width, int height)
        {
            return new Size(S(width), S(height));
        }

        public static SizeF ScaleSize
        {
            get { return new SizeF(Factor, Factor); }
        }

        /// <summary>
        /// MetroFramework membuat font dalam satuan piksel sehingga tidak mengikuti DPI,
        /// dan tidak menyediakan pengaturan publik untuk itu. Pembuat font internalnya
        /// dibungkus dengan proxy yang mengalikan ukuran piksel dengan faktor DPI.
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
                var proxy = new FontScaler(field.FieldType, original, Factor);
                field.SetValue(null, proxy.GetTransparentProxy());
            }
            catch (Exception ex) when (ex is FieldAccessException || ex is ArgumentException ||
                                       ex is TargetInvocationException || ex is TypeLoadException)
            {
                // Aplikasi tetap jalan, hanya font Metro yang tidak diperbesar.
                Trace.WriteLine("DPI: " + ex.Message);
            }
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
                    // Judul MetroForm (24 px) digambar di kotak setinggi 40 px yang tidak bisa
                    // diubah, jadi dibatasi agar ekor huruf seperti "g" tidak terpotong.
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
