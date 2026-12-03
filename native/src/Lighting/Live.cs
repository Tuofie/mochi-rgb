// Live inputs for effects that answer the PC (live.py), as G HUB's and Synapse's do: which keys are being pressed,
// the screen's colours, and the sound playing. Each one only runs while an effect is using it, and stops by itself
// a few seconds after the last use. Nothing is recorded or sent anywhere: only the newest reading is kept in memory.
// The sound comes from Services.Get("audio"): Acquire(), Release(), Samples(int n) -> float[]/double[] or null
// (the shared loopback capture, audio_loop.shared() in the Python app).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mochi
{
    public static class Live
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static double Now() { return clock.Elapsed.TotalSeconds; }

        class Feed
        {
            readonly Action step, onStart, onStop; readonly int intervalMs;
            double used; Thread thread; readonly object gate = new object();
            public Feed(Action step, double interval, Action start = null, Action stop = null)
            { this.step = step; intervalMs = (int)(interval * 1000); onStart = start; onStop = stop; }

            public void Touch()
            {
                used = Now();
                lock (gate)
                {
                    if (thread != null && thread.IsAlive) return;
                    thread = new Thread(Run) { IsBackground = true, Name = "live feed" };
                    thread.Start();
                }
            }

            void Run()
            {
                try { if (onStart != null) onStart(); } catch (Exception) { }
                try
                {
                    while (Now() - used < 5 && !App.Stopping.WaitOne(0))
                    {
                        try { step(); } catch (Exception) { }          // one bad reading must not stop the feed
                        Thread.Sleep(intervalMs);
                    }
                }
                finally { try { if (onStop != null) onStop(); } catch (Exception) { } }
            }
        }

        // ------------------------------------------------------------------- keys being pressed (Echo Press)
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        static readonly double[] lastDown = Enumerable.Repeat(-1e9, 256).ToArray();     // HID usage -> last moment held down
        static double anyDown = -1e9, mouseLast;

        static readonly Feed keys = new Feed(() =>
        {
            double now = Now();
            foreach (var kv in KbLayout.VkToUsage)
                if ((GetAsyncKeyState(kv.Key) & 0x8000) != 0) { lastDown[kv.Value] = now; anyDown = now; }
        }, 1 / 60.0);

        /// <summary>Seconds since this key (null: any key) was last held down.</summary>
        public static double KeyAge(int? usage)
        {
            keys.Touch();
            double last = !usage.HasValue ? anyDown : usage.Value >= 0 && usage.Value < 256 ? lastDown[usage.Value] : -1e9;
            return Now() - last;
        }

        static readonly Feed mouse = new Feed(() =>
        {
            if (new[] { 1, 2, 4, 5, 6 }.Any(b => (GetAsyncKeyState(b) & 0x8000) != 0)) mouseLast = Now();
        }, 1 / 60.0);

        public static double MouseAge() { mouse.Touch(); return Now() - mouseLast; }

        // ------------------------------------------------------------- the screen's colours (Screen Sampler)
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BitmapInfo bmi, uint usage);

        [StructLayout(LayoutKind.Sequential)]
        struct BitmapInfo
        {
            public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public int[] Colors;
        }

        const int W = 32, H = 9;
        static Col[,] screen;                                      // rows (top first) of colours

        static readonly Feed screenFeed = new Feed(() =>
        {
            int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
            IntPtr src = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(src), bmp = CreateCompatibleBitmap(src, W, H), old = SelectObject(mem, bmp);
            try
            {
                SetStretchBltMode(mem, 4);                                         // HALFTONE: averages, no flicker
                StretchBlt(mem, 0, 0, W, H, src, 0, 0, sw, sh, 0x00CC0020);         // SRCCOPY
                var bmi = new BitmapInfo { Size = 40, Width = W, Height = -H, Planes = 1, BitCount = 32, Colors = new int[3] };   // top-down BGRA
                var buf = new byte[W * H * 4];
                if (GetDIBits(mem, bmp, 0, H, buf, ref bmi, 0) != 0)
                {
                    var rows = new Col[H, W];
                    for (int r = 0; r < H; r++)
                        for (int c = 0; c < W; c++)
                            rows[r, c] = new Col(buf[(r * W + c) * 4 + 2], buf[(r * W + c) * 4 + 1], buf[(r * W + c) * 4]);
                    screen = rows;
                }
            }
            finally { SelectObject(mem, old); DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, src); }
        }, 1 / 8.0);

        public static Col ScreenColour(double x, double y = 0.5)
        {
            screenFeed.Touch();
            var rows = screen;
            if (rows == null) return new Col(0, 0, 0);
            return rows[Math.Min(H - 1, Math.Max(0, (int)Math.Round(y * (H - 1)))), Math.Min(W - 1, Math.Max(0, (int)Math.Round(x * (W - 1))))];
        }

        // ------------------------------------------------------------- the sound playing (Audio Visualizer)
        const int N = 256, Bands = 16;
        static readonly double[] bands = new double[Bands];
        static readonly double[] hann = Enumerable.Range(0, N).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1))).ToArray();
        static readonly int[] edges = Enumerable.Range(0, Bands + 1).Select(i => Math.Max(1, (int)Math.Round(Math.Pow(N / 2 - 1, (double)i / Bands)))).ToArray();

        public static double[] Spectrum(IList<double> s)
        {
            var re = Enumerable.Range(0, N).Select(i => s[i] * hann[i]).ToArray();
            var im = new double[N];
            for (int i = 1, j = 0; i < N; i++)
            {
                int bit = N >> 1;
                while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
                j |= bit;
                if (i < j) { var tmp = re[i]; re[i] = re[j]; re[j] = tmp; }
            }
            for (int size = 2; size <= N; size *= 2)
            {
                int half = size / 2; double ang = -2 * Math.PI / size;
                for (int start = 0; start < N; start += size)
                    for (int k = 0; k < half; k++)
                    {
                        double wr = Math.Cos(ang * k), wi = Math.Sin(ang * k);
                        int a = start + k, b = start + k + half;
                        double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                    }
            }
            return Enumerable.Range(0, N / 2).Select(i => Math.Sqrt(re[i] * re[i] + im[i] * im[i])).ToArray();
        }

        static dynamic Loopback() { return Services.Get("audio"); }

        static readonly Feed audio = new Feed(() =>
        {
            double[] mags = null;
            var lb = Loopback();
            if (lb != null)
            {
                var raw = lb.Samples(N) as System.Collections.IEnumerable;
                var s = raw == null ? null : raw.Cast<object>().Select(v => Convert.ToDouble(v)).ToList();
                if (s != null && s.Count >= N) mags = Spectrum(s);
            }
            for (int b = 0; b < Bands; b++)
            {
                double m = 0;
                if (mags != null) for (int i = edges[b]; i < Math.Max(edges[b] + 1, edges[b + 1]); i++) m = Math.Max(m, mags[i]);
                double target = m > 0 ? Math.Max(0.0, Math.Min(1.0, (20 * Math.Log10(m) + 18) / 42)) : 0.0;
                bands[b] = target > bands[b] ? bands[b] + (target - bands[b]) * 0.6 : bands[b] * 0.85;
            }
        }, 1 / 20.0, () => { var lb = Loopback(); if (lb != null) lb.Acquire(); },
           () => { var lb = Loopback(); if (lb != null) lb.Release(); Array.Clear(bands, 0, Bands); });

        /// <summary>How loud the sound is at this place (bass on the left, treble on the right), 0..1.</summary>
        public static double AudioLevel(double x)
        {
            audio.Touch();
            return bands[Math.Min(Bands - 1, Math.Max(0, (int)(x * Bands)))];
        }

        [SelfTest]
        public static void Fft()
        {
            var tone = Enumerable.Range(0, N).Select(i => Math.Sin(2 * Math.PI * 20 * i / N)).ToList();
            var mags = Spectrum(tone);
            int peak = Array.IndexOf(mags, mags.Max());
            Check.That(peak == 20, "Live: the sound spectrum finds a pure tone in the right band");
            Check.That(edges[0] == 1 && edges[Bands] == N / 2 - 1 && edges.Zip(edges.Skip(1), (a, b) => a <= b).All(x => x),
                       "Live: sound bands go from bass to treble");
        }
    }
}
