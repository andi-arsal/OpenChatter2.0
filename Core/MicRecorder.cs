using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenChatter2._0.Core
{
    /// <summary>
    /// Merekam mikrofon lewat Windows MME (winmm): mono, 16 kHz, 16-bit. Suara hanya ditampung di memori.
    /// Tidak memerlukan pustaka tambahan dan tidak memakai WebView, jadi izin WebView tetap tertutup.
    /// </summary>
    public sealed class MicRecorder : IDisposable
    {
        public const int SampleRate = 16000;
        private const int BufferCount = 4;
        private const int BufferBytes = SampleRate / 10 * 2; // 100 ms
        public const int MaxSeconds = 180;

        private const uint WaveMapper = 0xFFFFFFFF;
        private const uint CallbackEvent = 0x00050000;
        private const uint HeaderDone = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormat
        {
            public ushort Tag, Channels;
            public uint SamplesPerSec, AvgBytesPerSec;
            public ushort BlockAlign, BitsPerSample, Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength, BytesRecorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DeviceCaps
        {
            public ushort Mid, Pid;
            public uint DriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public uint Formats;
            public ushort Channels, Reserved;
        }

        [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveInGetDevCaps(UIntPtr device, ref DeviceCaps caps, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr handle);
        [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr handle);
        [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr handle);
        [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr handle);

        /// <summary>Daftar mikrofon; Windows memotong nama menjadi 31 karakter.</summary>
        public static List<string> Devices()
        {
            var names = new List<string>();
            uint count = waveInGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                var caps = new DeviceCaps();
                if (waveInGetDevCaps((UIntPtr)i, ref caps, (uint)Marshal.SizeOf(typeof(DeviceCaps))) == 0)
                    names.Add(caps.Name);
            }
            return names;
        }

        /// <summary>Terpicu tiap 100 ms dari thread lain; nilai 0..1.</summary>
        public event Action<float> Level;
        /// <summary>Terpicu sekali bila batas waktu rekaman tercapai (rekaman sudah berhenti menampung).</summary>
        public event Action LimitReached;

        private readonly object sync = new object();
        private readonly List<short[]> blocks = new List<short[]>();
        private readonly IntPtr[] headers = new IntPtr[BufferCount];
        private readonly GCHandle[] pins = new GCHandle[BufferCount];
        private readonly ManualResetEvent signal = new ManualResetEvent(false);
        private IntPtr handle;
        private Thread worker;
        private volatile bool stopping;
        private int samples;
        private int peak;
        private bool limitRaised;

        public double Seconds { get { lock (sync) return samples / (double)SampleRate; } }
        /// <summary>Puncak amplitudo 0..1; nol berarti mikrofon hanya memberi keheningan mutlak (biasanya diblokir izin).</summary>
        public float Peak { get { lock (sync) return peak / 32768f; } }

        /// <param name="device">Nama mikrofon dari Devices(); kosong untuk bawaan Windows.</param>
        public void Start(string device)
        {
            uint id = WaveMapper;
            if (!string.IsNullOrEmpty(device))
            {
                int index = Devices().IndexOf(device);
                if (index >= 0)
                    id = (uint)index;
            }

            var format = new WaveFormat
            {
                Tag = 1, Channels = 1, SamplesPerSec = SampleRate, AvgBytesPerSec = SampleRate * 2,
                BlockAlign = 2, BitsPerSample = 16, Size = 0
            };
            uint result = waveInOpen(out handle, id, ref format, signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent);
            if (result != 0)
                throw new InvalidOperationException(L.T("stt.micOpenFailed", result));

            int headerSize = Marshal.SizeOf(typeof(WaveHeader));
            for (int i = 0; i < BufferCount; i++)
            {
                pins[i] = GCHandle.Alloc(new byte[BufferBytes], GCHandleType.Pinned);
                headers[i] = Marshal.AllocHGlobal(headerSize);
                Marshal.StructureToPtr(new WaveHeader { Data = pins[i].AddrOfPinnedObject(), BufferLength = BufferBytes }, headers[i], false);
                waveInPrepareHeader(handle, headers[i], (uint)headerSize);
                waveInAddBuffer(handle, headers[i], (uint)headerSize);
            }

            worker = new Thread(Loop) { IsBackground = true, Name = "mic" };
            worker.Start();
            result = waveInStart(handle);
            if (result != 0)
            {
                Release();
                throw new InvalidOperationException(L.T("stt.micOpenFailed", result));
            }
        }

        private void Loop()
        {
            int headerSize = Marshal.SizeOf(typeof(WaveHeader));
            while (true)
            {
                signal.WaitOne(250);
                signal.Reset();
                bool finishing = stopping;
                for (int i = 0; i < BufferCount; i++)
                {
                    var header = (WaveHeader)Marshal.PtrToStructure(headers[i], typeof(WaveHeader));
                    if ((header.Flags & HeaderDone) == 0)
                        continue;
                    int bytes = (int)header.BytesRecorded;
                    if (bytes > 0)
                        Collect(pins[i], bytes);
                    // Sesudah berhenti, buffer tidak dimasukkan lagi agar tidak diproses dua kali.
                    if (!finishing)
                        waveInAddBuffer(handle, headers[i], (uint)headerSize);
                }
                if (finishing)
                    return;
            }
        }

        private void Collect(GCHandle pin, int bytes)
        {
            var block = new short[bytes / 2];
            Marshal.Copy(pin.AddrOfPinnedObject(), block, 0, block.Length);
            long sum = 0;
            int max = 0;
            foreach (short s in block)
            {
                int a = Math.Abs((int)s);
                max = Math.Max(max, a);
                sum += (long)s * s;
            }
            bool raiseLimit = false;
            lock (sync)
            {
                if (samples >= MaxSeconds * SampleRate)
                {
                    raiseLimit = !limitRaised;
                    limitRaised = true;
                }
                else
                {
                    blocks.Add(block);
                    samples += block.Length;
                    peak = Math.Max(peak, max);
                }
            }
            var level = Level;
            if (level != null && block.Length > 0)
                level((float)Math.Min(1.0, Math.Sqrt(sum / (double)block.Length) / 32768.0 * 8));
            var limit = LimitReached;
            if (raiseLimit && limit != null)
                limit();
        }

        /// <summary>Menghentikan rekaman dan mengembalikan seluruh suara (mono, 16 kHz, -1..1).</summary>
        public float[] Stop()
        {
            if (handle != IntPtr.Zero && !stopping)
            {
                stopping = true;
                waveInStop(handle);
                waveInReset(handle);   // mengembalikan semua buffer yang masih tertunda
                signal.Set();
                if (worker != null)
                    worker.Join(3000);
            }
            Release();

            lock (sync)
            {
                var result = new float[samples];
                int position = 0;
                foreach (short[] block in blocks)
                    foreach (short s in block)
                        result[position++] = s / 32768f;
                return result;
            }
        }

        private void Release()
        {
            int headerSize = Marshal.SizeOf(typeof(WaveHeader));
            if (handle != IntPtr.Zero)
            {
                waveInReset(handle);
                for (int i = 0; i < BufferCount; i++)
                    if (headers[i] != IntPtr.Zero)
                        waveInUnprepareHeader(handle, headers[i], (uint)headerSize);
                waveInClose(handle);
                handle = IntPtr.Zero;
            }
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(headers[i]);
                    headers[i] = IntPtr.Zero;
                }
                if (pins[i].IsAllocated)
                    pins[i].Free();
            }
        }

        public void Dispose()
        {
            stopping = true;
            signal.Set();
            if (worker != null)
                worker.Join(3000);
            Release();
            signal.Close();
        }
    }
}
