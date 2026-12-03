// NZXT Kraken Elite V2 (1E71:3012): status, pump/fan curves, the LCD and the light ring; and the NZXT RGB & Fan
// Controller (1E71:2011): 3 fan ports and RGB channels. Ports kraken.py and nzxt_fans.py.
//
// Protocol follows liquidctl's kraken3.py / SmartDevice2 drivers and OpenRGB's Hue 2 code. HID commands go through
// Hid.cs; images go over the cooler's bulk endpoint through Windows' built-in WinUSB driver (winusb.dll).
// NZXT CAM must be closed: it keeps the devices to itself while it runs.
// SAFETY: a Q565 frame's bulk data is only sent after the cooler acknowledged 36 01 (streaming unacknowledged can
// drop it into its bootloader); every HID read and write has a timeout.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Mochi
{
    public class Hue2Effect
    {
        public int Mode, Modifier, Colors; public int[] Intervals;
        public Hue2Effect(int mode, int[] intervals, int modifier, int colors) { Mode = mode; Intervals = intervals; Modifier = modifier; Colors = colors; }
    }

    /// <summary>A built-in chip effect as the Kraken thread sends it: (effect, palette, speed). Compared by value.</summary>
    public class HwEffect
    {
        public readonly string Effect; public readonly Rgb[] Colors; public readonly double Speed;
        public HwEffect(string effect, Rgb[] colors, double speed) { Effect = effect; Colors = colors; Speed = speed; }
        public override bool Equals(object o)
        {
            var h = o as HwEffect;
            return h != null && h.Effect == Effect && h.Speed == Speed && h.Colors.SequenceEqual(Colors);
        }
        public override int GetHashCode() { return (Effect ?? "").GetHashCode(); }
    }

    public static class Hue2
    {
        static readonly int[] Palette = { 350, 300, 250, 150, 80 }, Pulse = { 25, 20, 15, 7, 4 }, Fixed = { 50, 50, 50, 50, 50 };
        // 1E71:3012 uses the 64-byte Hue 2 2023 protocol, not the 512-byte 2024 Plus protocol.
        // OpenRGB's SendEffect2023 encodings and liquidctl's colour counts. Values: mode, five intervals, modifier, palette size.
        public static readonly string[] Names = { "Fixed", "Fading", "Spectrum cycle", "Marquee", "Covering marquee", "Alternating",
                                                  "Pulse", "Breathing", "Candle", "Starlight", "Rainbow wave", "Super rainbow", "Rainbow pulse" };
        public static readonly Dictionary<string, Hue2Effect> Effects = new Dictionary<string, Hue2Effect>
        {
            { "Fixed", new Hue2Effect(0x00, Fixed, 0x00, 1) },            // one steady colour: how Mochi's own looks reach the ring
            { "Fading", new Hue2Effect(0x01, new[] { 80, 60, 40, 20, 10 }, 0x08, 2) },
            { "Spectrum cycle", new Hue2Effect(0x02, Palette, 0x00, 0) },
            { "Marquee", new Hue2Effect(0x03, Fixed, 0x00, 1) },
            { "Covering marquee", new Hue2Effect(0x04, Fixed, 0x00, 2) },
            { "Alternating", new Hue2Effect(0x05, new[] { 1600, 1300, 1000, 800, 600 }, 0x00, 2) },
            { "Pulse", new Hue2Effect(0x06, Pulse, 0x08, 1) },
            { "Breathing", new Hue2Effect(0x07, new[] { 40, 30, 20, 10, 4 }, 0x08, 1) },
            { "Candle", new Hue2Effect(0x08, Fixed, 0x00, 1) },
            { "Starlight", new Hue2Effect(0x09, Pulse, 0x00, 1) },
            { "Rainbow wave", new Hue2Effect(0x0B, Palette, 0x00, 0) },
            { "Super rainbow", new Hue2Effect(0x0C, Palette, 0x00, 0) },
            { "Rainbow pulse", new Hue2Effect(0x0D, Palette, 0x00, 0) },
        };
        public const string RingSteady = "Fixed";      // the chip effect that shows one steady colour on the ring

        public static Rgb[] Palette2(string effect, Rgb c1, Rgb c2) { return new[] { c1, c2 }.Take(Effects[effect].Colors).ToArray(); }

        /// <summary>One Hue 2 2023 native effect report.</summary>
        public static byte[] EffectPacket(int ch, string effect, Rgb[] colors, double speed = 1.0)
        {
            Hue2Effect e;
            if (!Effects.TryGetValue(effect ?? "", out e)) throw new ArgumentException("no NZXT effect " + effect);
            double tempo = Math.Max(.25, Math.Min(3, speed));
            double[] tempos = { .25, .5, 1, 2, 3 };
            int hw = 0;
            for (int i = 0; i < 4; i++)
            {
                if (tempo <= tempos[i + 1])
                {
                    double low = tempos[i], high = tempos[i + 1], slow = e.Intervals[i], fast = e.Intervals[i + 1];
                    hw = Py.Round(slow + (fast - slow) * ((tempo - low) / (high - low)));
                    break;
                }
            }
            colors = colors.Take(e.Colors).ToArray();
            if (colors.Length != e.Colors) throw new ArgumentException(effect + " needs " + e.Colors + " colors");
            var buf = new byte[64];
            buf[0] = 0x2A; buf[1] = 0x04; buf[2] = (byte)(1 << ch); buf[3] = (byte)(1 << ch); buf[4] = (byte)e.Mode;
            buf[5] = (byte)(hw & 0xFF); buf[6] = (byte)(hw >> 8);
            for (int i = 0; i < colors.Length; i++) { buf[7 + 3 * i] = colors[i].G; buf[8 + 3 * i] = colors[i].R; buf[9 + 3 * i] = colors[i].B; }
            buf[0x37] = 0x00; buf[0x38] = (byte)colors.Length; buf[0x39] = (byte)e.Modifier; buf[0x3A] = 0x08; buf[0x3B] = 0x03;
            return buf;
        }

        /// <summary>40 duty values, one per °C from 20 to 59, linearly interpolated.</summary>
        public static int[] Curve(double[][] points, int lo, int hi)
        {
            var o = new int[40];
            for (int t = 20; t < 60; t++)
            {
                double d = points[0][1];
                if (t <= points[0][0]) d = points[0][1];
                else if (t >= points[points.Length - 1][0]) d = points[points.Length - 1][1];
                else
                    for (int i = 0; i + 1 < points.Length; i++)
                        if (points[i][0] <= t && t <= points[i + 1][0])
                        { d = points[i][1] + (points[i + 1][1] - points[i][1]) * (t - points[i][0]) / (points[i + 1][0] - points[i][0]); break; }
                o[t - 20] = Math.Max(lo, Math.Min(hi, Py.Round(d)));
            }
            return o;
        }

        /// <summary>engine._interp: duty at temperature t on a curve.</summary>
        public static double Interp(double[][] points, double t)
        {
            if (t <= points[0][0]) return points[0][1];
            for (int i = 0; i + 1 < points.Length; i++)
                if (points[i][0] <= t && t <= points[i + 1][0])
                    return points[i][1] + (points[i + 1][1] - points[i][1]) * (t - points[i][0]) / (points[i + 1][0] - points[i][0]);
            return points[points.Length - 1][1];
        }

        // NZXT HUE 2 accessory ids -> (name, LEDs). From the HUE 2 accessory list used by CAM (zones.py).
        public static readonly Dictionary<int, Tuple<string, int>> Accessories = new Dictionary<int, Tuple<string, int>>
        {
            { 0x01, Tuple.Create("HUE+ LED strip", 10) }, { 0x02, Tuple.Create("Aer RGB 1", 8) }, { 0x04, Tuple.Create("LED strip 300 mm", 10) },
            { 0x05, Tuple.Create("LED strip 250 mm", 8) }, { 0x06, Tuple.Create("LED strip 200 mm", 6) }, { 0x08, Tuple.Create("Cable comb", 14) },
            { 0x09, Tuple.Create("Underglow 300 mm", 15) }, { 0x0A, Tuple.Create("Underglow 200 mm", 10) }, { 0x0B, Tuple.Create("Aer RGB 2 120 mm", 8) },
            { 0x0C, Tuple.Create("Aer RGB 2 140 mm", 8) }, { 0x10, Tuple.Create("Kraken X3 ring", 8) }, { 0x11, Tuple.Create("Kraken X3 logo", 1) },
            { 0x13, Tuple.Create("F120 RGB", 18) }, { 0x14, Tuple.Create("F140 RGB", 18) }, { 0x15, Tuple.Create("F120 RGB Duo", 20) },
            { 0x16, Tuple.Create("F140 RGB Duo", 20) }, { 0x17, Tuple.Create("F120 RGB Core", 8) }, { 0x18, Tuple.Create("F140 RGB Core", 8) },
            { 0x19, Tuple.Create("F120 RGB Core", 8) }, { 0x1A, Tuple.Create("F140 RGB Core", 8) }, { 0x1D, Tuple.Create("F360 RGB Core", 24) },
            { 0x1E, Tuple.Create("Kraken ring", 24) },
        };
    }

    /// <summary>The Kraken's WinUSB bulk endpoint, where screen images go.</summary>
    public class Bulk : IDisposable
    {
        public const byte Ep = 0x02;
        public const int Chunk = 64 * 1024;
        const int ErrorIoPending = 997;
        [DllImport("winusb.dll", SetLastError = true)] static extern bool WinUsb_Initialize(SafeFileHandle h, out IntPtr usb);
        [DllImport("winusb.dll")] static extern bool WinUsb_Free(IntPtr usb);
        [DllImport("winusb.dll")] static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte ep, uint policy, uint len, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)] static extern bool WinUsb_WritePipe(IntPtr usb, byte ep, IntPtr buf, uint len, out uint done, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_WritePipe")] static extern bool WinUsb_WritePipeAsync(IntPtr usb, byte ep, IntPtr buf, uint len, IntPtr done, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true)] static extern bool WinUsb_GetOverlappedResult(IntPtr usb, IntPtr ov, out uint done, bool wait);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEventW(IntPtr sa, bool manual, bool initial, string name);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // SetupAPI, to find the interface by the GUID its driver registered.
        [StructLayout(LayoutKind.Sequential)] struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int i, ref InterfaceData d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData d, IntPtr detail, int size, out int needed, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        readonly SafeFileHandle file;
        readonly IntPtr usb;
        readonly List<IntPtr[]> pending = new List<IntPtr[]>();     // {buffer, overlapped, event}

        /// <summary>Device path of the Kraken's WinUSB interface (MI_00).</summary>
        public static string WinUsbPath()
        {
            var guids = new List<string>();
            using (var k = Registry.LocalMachine.OpenSubKey(string.Format(@"SYSTEM\CurrentControlSet\Enum\USB\VID_{0:X4}&PID_{1:X4}&MI_00", Kraken.Vid, Kraken.Pid)))
            {
                if (k == null) throw new IOException("Kraken WinUSB interface not found");
                foreach (var inst in k.GetSubKeyNames())
                {
                    using (var p = k.OpenSubKey(inst + @"\Device Parameters"))
                    {
                        if (p == null) continue;
                        foreach (var name in new[] { "DeviceInterfaceGUIDs", "DeviceInterfaceGUID" })
                        {
                            var v = p.GetValue(name);
                            if (v is string[]) guids.AddRange((string[])v);
                            else if (v is string) guids.Add((string)v);
                        }
                    }
                }
            }
            string want = string.Format("vid_{0:x4}&pid_{1:x4}", Kraken.Vid, Kraken.Pid);
            foreach (var text in guids)
            {
                Guid g;
                try { g = new Guid(text); } catch (FormatException) { continue; }
                IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x02 | 0x10);      // present | interface
                if (set == new IntPtr(-1)) continue;
                try
                {
                    for (int i = 0; ; i++)
                    {
                        var d = new InterfaceData { Size = Marshal.SizeOf(typeof(InterfaceData)) };
                        if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                        int needed;
                        SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out needed, IntPtr.Zero);
                        IntPtr buf = Marshal.AllocHGlobal(Math.Max(needed, 8));
                        try
                        {
                            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                            if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, needed, out needed, IntPtr.Zero)) continue;
                            var path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                            if (path.ToLowerInvariant().Contains(want)) return path;
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            throw new IOException("Kraken WinUSB interface not found");
        }

        public Bulk()
        {
            var path = WinUsbPath();
            file = CreateFileW(path, 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (file.IsInvalid) throw new IOException("Kraken screen is busy (error " + Marshal.GetLastWin32Error() + "); is NZXT CAM still running?");
            if (!WinUsb_Initialize(file, out usb))
            {
                int err = Marshal.GetLastWin32Error();
                file.Dispose();
                throw new IOException("WinUSB init failed (error " + err + ")");
            }
            uint timeout = 5000;
            WinUsb_SetPipePolicy(usb, Ep, 0x03, 4, ref timeout);      // PIPE_TRANSFER_TIMEOUT
        }

        public int Write(byte[] data)
        {
            var h = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                uint done;
                if (!WinUsb_WritePipe(usb, Ep, h.AddrOfPinnedObject(), (uint)data.Length, out done, IntPtr.Zero))
                    throw new IOException("bulk write failed (error " + Marshal.GetLastWin32Error() + ")");
                return (int)done;
            }
            finally { h.Free(); }
        }

        /// <summary>Queue data as many 64 KB transfers at once (no gaps between them); finish with Wait().</summary>
        public void WriteAsync(byte[] data)
        {
            pending.Clear();
            for (int off = 0; off < data.Length; off += Chunk)
            {
                int n = Math.Min(Chunk, data.Length - off);
                IntPtr buf = Marshal.AllocHGlobal(n);
                Marshal.Copy(data, off, buf, n);
                IntPtr ov = Marshal.AllocHGlobal(32);                 // OVERLAPPED (x64): hEvent at offset 24
                for (int i = 0; i < 32; i += 8) Marshal.WriteInt64(ov, i, 0);
                IntPtr ev = CreateEventW(IntPtr.Zero, true, false, null);
                Marshal.WriteIntPtr(ov, 24, ev);
                bool ok = WinUsb_WritePipeAsync(usb, Ep, buf, (uint)n, IntPtr.Zero, ov);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                pending.Add(new[] { buf, ov, ev });
                if (!ok && err != ErrorIoPending)
                {
                    try { Wait(); } catch (IOException) { }
                    throw new IOException("bulk write failed (error " + err + ")");
                }
            }
        }

        public void Wait()
        {
            bool failed = false;
            foreach (var p in pending)
            {
                uint done;
                if (!WinUsb_GetOverlappedResult(usb, p[1], out done, true)) failed = true;
                CloseHandle(p[2]);
                Marshal.FreeHGlobal(p[1]);
                Marshal.FreeHGlobal(p[0]);
            }
            pending.Clear();
            if (failed) throw new IOException("bulk write failed");
        }

        public void Dispose()
        {
            try { Wait(); } catch (IOException) { }
            WinUsb_Free(usb);
            file.Dispose();
        }
    }

    public class Kraken
    {
        public const int Vid = 0x1E71, Pid = 0x3012;
        public const int LcdSize = 640, LcdMemoryKb = 24320;
        public static readonly byte[] BulkMagic = { 0x12, 0xFA, 0x01, 0xE8, 0xAB, 0xCD, 0xEF, 0x98, 0x76, 0x54, 0x32, 0x10 };
        static readonly byte[] PumpSel = { 0x01, 0x01, 0x00 }, FanSel = { 0x02, 0x01, 0x01 };
        // Balanced curves by liquid temperature (°C -> duty %). The firmware forces the pump to 100% at 60 °C on its own.
        public static readonly double[][] PumpCurve = { new double[] { 20, 50 }, new double[] { 30, 60 }, new double[] { 35, 70 }, new double[] { 40, 85 }, new double[] { 45, 100 } };
        public static readonly double[][] FanCurve = { new double[] { 20, 25 }, new double[] { 30, 35 }, new double[] { 35, 50 }, new double[] { 40, 70 }, new double[] { 45, 90 }, new double[] { 50, 100 } };
        public const string Name = "NZXT Kraken Elite V2";

        static readonly object hidLock = new object();    // the ring thread and the screen share the Kraken's HID link
        public HidInfo Info;
        HidDevice dev;
        public int Brightness = 100, Orientation;
        int? ringCh;
        public int RingLeds = 24;

        // live screen
        Bulk bulk;
        int slot, frameKb;
        bool fast, useAsync;
        HashSet<int> made = new HashSet<int>();
        public List<int> FrameMs = new List<int>();
        public List<int[]> Steps = new List<int[]>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        long tBegin, tAck;
        int size;

        public Kraken(HidInfo info) { Info = info; }

        public static List<Kraken> Find()
        {
            var infos = Hid.Enumerate(Vid, Pid).Where(i => i.UsagePage == 0xFF00 && i.OutLen >= 64).ToList();
            return infos.Count > 0 ? new List<Kraken> { new Kraken(infos[0]) } : new List<Kraken>();
        }

        // -- HID plumbing -------------------------------------------------------
        public Kraken Open()
        {
            if (dev == null)
            {
                dev = new HidDevice(Info);
                if (!dev.Write(new byte[] { 0x10, 0x01 }))
                {
                    dev.Dispose(); dev = null;
                    throw new IOException("Kraken is busy; NZXT CAM is probably still running");
                }
                Drain();
            }
            return this;
        }

        public void Close() { if (dev != null) { dev.Dispose(); dev = null; } }

        void Drain()
        {
            lock (hidLock)
                for (int i = 0; i < 256; i++)       // replies to light updates pile up unread; bounded in case of a flood
                    if (dev.Read(5).Length == 0) break;
        }

        void Write(byte[] data)
        {
            lock (hidLock)
                if (dev == null || !dev.Write(data)) throw new IOException("Kraken write failed for " + Hex(data, 2));
        }

        static string Hex(byte[] d, int n) { return BitConverter.ToString(d.Take(n).ToArray()).Replace("-", "").ToLowerInvariant(); }

        byte[] Ask(params byte[] data)
        {
            lock (hidLock)
            {
                Drain();
                Write(data);
                var deadline = Mono.Now + 2.0;
                while (Mono.Now < deadline)
                {
                    var r = dev.Read(250);
                    if (r.Length >= 2 && r[0] == (byte)(data[0] + 1) && r[1] == data[1]) return r;
                }
                throw new IOException("Kraken: no reply to " + Hex(data, 2));
            }
        }

        // -- info ---------------------------------------------------------------
        public string Connect()
        {
            Open();
            Write(new byte[] { 0x70, 0x02, 0x01, 0xB8, 0x01 });
            Write(new byte[] { 0x70, 0x01 });
            var fw = Ask(0x10, 0x01);
            LcdInfo();
            var s = Status();
            return string.Format("firmware {0}.{1}.{2}, liquid {3:0.0} °C, pump {4} rpm ({5}%), fan {6} rpm ({7}%)",
                                 fw[0x11], fw[0x12], fw[0x13], s["liquid"], s["pump_rpm"], s["pump_duty"], s["fan_rpm"], s["fan_duty"]);
        }

        byte[] LcdInfo()
        {
            var r = Ask(0x30, 0x01);
            Brightness = r[0x18]; Orientation = r[0x1A];
            return r;
        }

        public static Dictionary<string, object> ParseStatus(byte[] r)
        {
            return new Dictionary<string, object>
            {
                { "liquid", r[15] + r[16] / 10.0 }, { "pump_rpm", r[18] << 8 | r[17] }, { "pump_duty", (int)r[19] },
                { "fan_rpm", r[24] << 8 | r[23] }, { "fan_duty", (int)r[25] },
            };
        }

        public Dictionary<string, object> Status()
        {
            lock (hidLock) Drain();
            return ParseStatus(Ask(0x74, 0x01));
        }

        // -- cooling ------------------------------------------------------------
        public static byte[] CurvePacket(bool pump, double[][] points)
        {
            return new byte[] { 0x72 }.Concat(pump ? PumpSel : FanSel)
                   .Concat(Hue2.Curve(points, pump ? 20 : 0, 100).Select(v => (byte)v)).ToArray();
        }

        public void SetCurves(double[][] pump, double[][] fan)
        {
            Write(CurvePacket(true, pump ?? PumpCurve));
            Thread.Sleep(200);
            Write(CurvePacket(false, fan ?? FanCurve));
        }

        // -- screen -------------------------------------------------------------
        public void SetBrightness(int value)
        {
            LcdInfo();
            Write(new byte[] { 0x30, 0x02, 0x01, (byte)Math.Max(0, Math.Min(100, value)), 0, 0, 1, (byte)Orientation });
        }

        public void ShowLiquidTemp() { Ask(0x38, 0x01, 0x02, 0x00); }

        public static byte[] BulkHeader(int kind, int length)
        {
            return BulkMagic.Concat(new byte[] { (byte)kind, 0, 0, 0 }).Concat(BitConverter.GetBytes((uint)length)).ToArray();
        }

        public static int SizeKb(int payload) { return (20 + payload + 1023) / 1024; }

        void Upload(int kind, byte[] payload)
        {
            int kb = SizeKb(payload.Length);
            if (kb > LcdMemoryKb) throw new IOException("file is too big for the Kraken screen (24 MB max)");
            Ask(0x36, 0x03);
            // Simplest safe layout: clear every bucket, then use bucket 0 at offset 0.
            Ask(0x38, 0x01, 0x02, 0x00);
            for (int i = 0; i < 16; i++) Ask(0x32, 0x02, (byte)i);
            var r = Ask(0x32, 0x01, 0x00, 0x01, 0x00, 0x00, (byte)(kb & 0xFF), (byte)(kb >> 8), 0x01);
            if (r[14] != 0x01) throw new IOException("Kraken refused the screen memory setup");
            Ask(0x36, 0x01, 0x00);
            var b = new Bulk();
            try
            {
                b.Write(BulkHeader(kind, payload.Length));
                b.Write(payload);
            }
            finally { b.Dispose(); }
            Write(new byte[] { 0x36, 0x02 });
            Ask(0x38, 0x01, 0x04, 0x00);
        }

        /// <summary>Prepare two image slots so live frames can swap without flicker.</summary>
        public void StartStream()
        {
            Ask(0x36, 0x03);
            Ask(0x38, 0x01, 0x02, 0x00);
            for (int i = 0; i < 16; i++) Ask(0x32, 0x02, (byte)i);
            frameKb = SizeKb(LcdSize * LcdSize * 4);
            slot = 0;
            bulk = new Bulk();
            fast = true;          // buckets made once and refilled; falls back if the cooler objects
            useAsync = true;      // frame sent as queued 64 KB pieces
            made = new HashSet<int>();
            FrameMs = new List<int>();
        }

        void MakeSlot(int s)
        {
            int start = s * frameKb;
            Ask(0x32, 0x02, (byte)s);
            var r = Ask(0x32, 0x01, (byte)s, (byte)(s + 1), (byte)(start & 0xFF), (byte)(start >> 8), (byte)(frameKb & 0xFF), (byte)(frameKb >> 8), 0x01);
            if (r[14] != 0x01) throw new IOException("Kraken refused the frame slot");
        }

        // -- Q565 live streaming (how NZXT CAM does web screens on the 2024 Elite) ---------------
        // Per frame: 36 01 00 01 08 -> wait for 37 01 (never send the bulk without this answer:
        // streaming unacknowledged can drop the cooler into its bootloader), then the 20-byte header
        // with format 08 and the payload length, then the Q565 payload, then 36 02.
        public void StartQ565()
        {
            bulk = new Bulk();
            FrameMs = new List<int>();
            Steps = new List<int[]>();
        }

        public void Q565Begin(byte[] payload)
        {
            if (payload.Length > 1200000) throw new IOException("Q565 frame too big");
            tBegin = clock.ElapsedMilliseconds;
            Ask(0x36, 0x01, 0x00, 0x01, 0x08);
            tAck = clock.ElapsedMilliseconds;
            bulk.Write(BulkHeader(0x08, payload.Length));
            bulk.WriteAsync(payload);
            size = payload.Length;
        }

        public void Q565Finish()
        {
            bulk.Wait();
            long t4 = clock.ElapsedMilliseconds;
            Write(new byte[] { 0x36, 0x02 });
            long t5 = clock.ElapsedMilliseconds;
            FrameMs.Add((int)(t5 - tBegin));
            Steps.Add(new[] { (int)(tAck - tBegin), (int)(t4 - tAck), (int)(t5 - t4), size / 1024 });   // ack, transfer, finish, KB
        }

        /// <summary>Start sending a frame; the PC can draw the next one until StreamFinish().</summary>
        public void StreamBegin(byte[] rgbx)
        {
            long t0 = clock.ElapsedMilliseconds;
            int s = slot;
            if (!fast || !made.Contains(s)) { MakeSlot(s); made.Add(s); }
            try { Ask(0x36, 0x01, (byte)s); }
            catch (IOException)
            {
                if (!fast) throw;
                fast = false;           // this firmware wants a fresh bucket every frame
                MakeSlot(s);
                Ask(0x36, 0x01, (byte)s);
            }
            bulk.Write(BulkHeader(0x02, rgbx.Length));
            if (useAsync)
            {
                try { bulk.WriteAsync(rgbx); }
                catch (IOException) { useAsync = false; bulk.Write(rgbx); }      // driver didn't like queued pieces
            }
            else bulk.Write(rgbx);
            tBegin = t0;
        }

        public void StreamFinish()
        {
            long t3 = clock.ElapsedMilliseconds;
            bulk.Wait();
            long t4 = clock.ElapsedMilliseconds;
            Write(new byte[] { 0x36, 0x02 });
            Ask(0x38, 0x01, 0x04, (byte)slot);
            slot = 1 - slot;
            long t5 = clock.ElapsedMilliseconds;
            FrameMs.Add((int)(t5 - tBegin));
            Steps.Add(new[] { 0, 0, (int)(t4 - t3), (int)(t5 - t4) });
        }

        public void StopStream()
        {
            if (bulk != null) { bulk.Dispose(); bulk = null; }
        }

        // -- light ring (NZXT Hue 2, 2023 protocol; from OpenRGB) ---------------
        /// <summary>{channel: [accessory ids]} from the device list reply.</summary>
        public Dictionary<int, List<int>> Accessories()
        {
            var r = Ask(0x20, 0x03);
            var o = new Dictionary<int, List<int>>();
            for (int ch = 0; ch < 2; ch++) o[ch] = Enumerable.Range(0, 6).Select(i => (int)r[0x0F + 6 * ch + i]).Where(i => i != 0).ToList();
            return o;
        }

        public int RingChannel()
        {
            if (ringCh == null)
            {
                var acc = Accessories();
                ringCh = acc.Where(a => a.Value.Contains(0x1E)).Select(a => (int?)a.Key).FirstOrDefault() ?? 0;
                RingLeds = 24;
            }
            return ringCh.Value;
        }

        /// <summary>The average colour of a frame (round() like Python).</summary>
        public static Rgb Average(Rgb[] colors)
        {
            int n = Math.Max(1, colors.Length);
            return new Rgb(Py.Round(colors.Sum(c => (double)c.R) / n), Py.Round(colors.Sum(c => (double)c.G) / n), Py.Round(colors.Sum(c => (double)c.B) / n));
        }

        /// <summary>The ring in the colour of Mochi's frame. This cooler ignores per-LED frames (22 10 / 22 11 / 22 A0):
        /// seen on the ring 2026-11-30, solid red, green and a rainbow sent that way never showed, while its own
        /// effects (2A 04) did. So the frame goes to the chip as one steady colour, the average.</summary>
        public void RingDirect(Rgb[] colors)
        {
            var avg = Average(colors);
            Write(Hue2.EffectPacket(RingChannel(), Hue2.RingSteady, Enumerable.Repeat(avg, Hue2.Effects[Hue2.RingSteady].Colors).ToArray()));
        }

        /// <summary>Hand an effect to the ring's own chip: perfectly smooth, like NZXT CAM.</summary>
        public void RingEffect(string effect, Rgb[] colors, double speed) { Write(Hue2.EffectPacket(RingChannel(), effect, colors, speed)); }

        public static void CheckGif(byte[] data)
        {
            if (data.Length < 10 || data[0] != 'G' || data[1] != 'I' || data[2] != 'F') throw new IOException("not a GIF file");
            int w = BitConverter.ToUInt16(data, 6), h = BitConverter.ToUInt16(data, 8);
            if (w != LcdSize || h != LcdSize) throw new IOException(string.Format("GIF is {0}x{1}; the Kraken screen needs {2}x{2}", w, h, LcdSize));
        }

        public void ShowGif(string path)
        {
            var data = File.ReadAllBytes(path);
            CheckGif(data);
            Upload(0x01, data);
        }

        /// <summary>Fill the screen with one solid colour (RGBA, 4 bytes per pixel).</summary>
        public void ShowColor(Rgb rgb)
        {
            var px = new byte[LcdSize * LcdSize * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = rgb.R; px[i + 1] = rgb.G; px[i + 2] = rgb.B; }
            Upload(0x02, px);
        }
    }

    /// <summary>NZXT RGB & Fan Controller (1E71:2011): 3 fan ports and RGB channels.
    /// Fans follow liquidctl's SmartDevice2 driver; lights follow OpenRGB's Hue 2 'legacy' direct mode.</summary>
    public class FanController
    {
        public const int Vid = 0x1E71, Pid = 0x2011, FanCount = 3;
        public const string Name = "NZXT RGB & Fan Controller";
        public HidInfo Info;
        HidDevice dev;

        public FanController(HidInfo info) { Info = info; }

        public static List<FanController> Find()
        {
            return Hid.Enumerate(Vid, Pid).Where(i => i.OutLen >= 64).Select(i => new FanController(i)).ToList();
        }

        public FanController Open()
        {
            if (dev == null)
            {
                dev = new HidDevice(Info);
                try
                {
                    Write(new byte[] { 0x60, 0x02, 0x01, 0xE8, 0x01, 0x01, 0xE8, 0x01 });
                    Write(new byte[] { 0x60, 0x03 });
                }
                catch (IOException) { Close(); throw; }
            }
            return this;
        }

        public FanController Reopen()
        {
            Close();
            var matches = Find();
            var known = matches.FirstOrDefault(d => string.Equals(d.Info.Path, Info.Path, StringComparison.OrdinalIgnoreCase));
            if (known == null && matches.Count == 1) known = matches[0];
            if (known == null) throw new IOException("Previously used NZXT fan controller is unavailable");
            Info = known.Info;
            return Open();
        }

        public void Close() { if (dev != null) { dev.Dispose(); dev = null; } }

        void Write(byte[] data)
        {
            if (dev == null) throw new IOException("Fan controller is disconnected");
            if (!dev.Write(data)) throw new IOException("Fan controller write failed for " + BitConverter.ToString(data.Take(2).ToArray()).Replace("-", "").ToLowerInvariant());
        }

        byte[] Ask(byte[] cmd, byte[] reply, int timeoutMs, int attempts)
        {
            Write(cmd);
            for (int i = 0; i < attempts; i++)
            {
                var r = dev.Read(timeoutMs);
                if (r.Length >= 2 && r[0] == reply[0] && r[1] == reply[1]) return r;
            }
            throw new IOException("fan controller: no reply to " + BitConverter.ToString(cmd.Take(2).ToArray()).Replace("-", "").ToLowerInvariant());
        }

        public static List<Dictionary<string, object>> ParseStatus(byte[] r)
        {
            if (r.Length < 43 || r[0] != 0x67 || r[1] != 0x02) return null;
            var modes = new[] { "none", "DC", "PWM" };
            return Enumerable.Range(0, FanCount).Select(i => new Dictionary<string, object>
            {
                { "rpm", r[24 + 2 * i] | r[25 + 2 * i] << 8 }, { "duty", (int)r[40 + i] }, { "mode", r[16 + i] < 3 ? modes[r[16 + i]] : "?" },
            }).ToList();
        }

        public List<Dictionary<string, object>> Status(int timeoutMs = 300)
        {
            if (dev == null) return new List<Dictionary<string, object>>();
            for (int i = 0; i < 20; i++)
            {
                var r = dev.Read(timeoutMs);
                if (r.Length == 0 && timeoutMs <= 2) break;         // worker checks for queued telemetry without pausing RGB
                var s = ParseStatus(r);
                if (s != null) return s;
            }
            return new List<Dictionary<string, object>>();
        }

        public static byte[] DutyPacket(int fan, double duty)
        {
            var buf = new byte[64];
            buf[0] = 0x62; buf[1] = 0x01; buf[2] = (byte)(1 << fan);
            buf[3 + fan] = (byte)Math.Max(0, Math.Min(100, (int)duty));
            return buf;
        }

        /// <summary>fan 0-2, duty 0-100 %.</summary>
        public void SetDuty(int fan, double duty) { if (dev != null) dev.Write(DutyPacket(fan, duty)); }

        public Dictionary<int, List<int>> Accessories(int timeoutMs = 300, int attempts = 20)
        {
            var r = Ask(new byte[] { 0x20, 0x03 }, new byte[] { 0x21, 0x03 }, timeoutMs, attempts);
            if (r.Length < 51) throw new IOException("Truncated accessory report from NZXT fan controller");
            var o = new Dictionary<int, List<int>>();
            for (int ch = 0; ch < 6; ch++) o[ch] = r.Skip(0x0F + 6 * ch).Take(6).Where(a => a != 0).Select(a => (int)a).ToList();
            return o;
        }

        /// <summary>Let the controller run one of NZXT's own effects on a channel (smooth, like CAM).</summary>
        public void ChannelEffect(int ch, string effect, Rgb[] colors, double speed)
        {
            Write(Hue2.EffectPacket(ch, effect, colors, speed));
            Thread.Sleep(10);
        }

        public static List<byte[]> DirectPackets(int ch, Rgb[] colors, int count)
        {
            if (ch < 0 || ch >= 6 || count < 1 || count > 40 || colors == null || colors.Length == 0)
                throw new ArgumentException("Invalid NZXT RGB channel or pixel count");
            var grb = new List<byte>();
            for (int i = 0; i < count; i++) { var c = colors[i % colors.Length]; grb.Add(c.G); grb.Add(c.R); grb.Add(c.B); }
            var o = new List<byte[]>();
            for (int group = 0; group < 2; group++)
            {
                var chunk = grb.Skip(60 * group).Take(60).ToArray();
                if (chunk.Length > 0) o.Add(new byte[] { 0x22, (byte)(0x10 | group), (byte)(1 << ch), 0x00 }.Concat(chunk).ToArray());
            }
            o.Add(new byte[] { 0x22, 0xA0, (byte)(1 << ch), 0x00, 0x01, 0x00, 0x00, 0x28, 0x00, 0x00, 0x80, 0x00, 0x32, 0x00, 0x00, 0x01 });
            return o;
        }

        public void ChannelDirect(int ch, Rgb[] colors, int count) { foreach (var p in DirectPackets(ch, colors, count)) Write(p); }
    }

    public static class KrakenTests
    {
        static string Hex(IEnumerable<byte> b) { return BitConverter.ToString(b.ToArray()).Replace("-", " ").ToLowerInvariant(); }
        static readonly Rgb Red = new Rgb(255, 0, 0), Blue = new Rgb(0, 0, 255);

        [SelfTest]
        public static void Hue2Packets()
        {
            var d = Hue2.EffectPacket(1, "Rainbow wave", new[] { Red, Blue });
            Check.That(d.Length == 64 && Hex(d.Take(7)) == "2a 04 02 02 0b fa 00" && d.Skip(7).Take(48).All(b => b == 0)
                       && Hex(d.Skip(55).Take(5)) == "00 00 00 08 03", "Hue 2: rainbow wave packet (as liquidctl / OpenRGB)");
            var pulse = Hue2.EffectPacket(0, "Pulse", new[] { Red });
            Check.That(Hex(pulse.Take(10)) == "2a 04 01 01 06 0f 00 00 ff 00" && Hex(pulse.Skip(55).Take(5)) == "00 01 08 08 03",
                       "Hue 2: pulse = modifier 08, one colour, GRB order");
            Check.That(Hex(Hue2.EffectPacket(0, "Starlight", new[] { Red, Blue }).Skip(55).Take(5)) == "00 01 00 08 03", "Hue 2: starlight takes one colour");
            Check.That(Hue2.EffectPacket(0, "Breathing", new[] { Red }, 0.1)[5] == 40 && Hue2.EffectPacket(0, "Breathing", new[] { Red }, 9)[5] == 4
                       && Hue2.EffectPacket(0, "Alternating", new[] { Red, Blue }, 0.75)[5] == (1150 & 0xFF), "Hue 2: speed interpolated between the five rates");
            bool threw = false;
            try { Hue2.EffectPacket(0, "Fading", new[] { Red }); } catch (ArgumentException) { threw = true; }
            Check.That(threw, "Hue 2: an effect gets exactly its number of colours");
            var avg = Kraken.Average(new[] { new Rgb(255, 0, 255), new Rgb(1, 0, 1) });
            Check.That(Hex(Hue2.EffectPacket(1, Hue2.RingSteady, new[] { avg }).Take(10)) == "2a 04 02 02 00 32 00 00 80 80",
                       "Kraken: a frame reaches the ring as its steady chip colour (average, GRB)");
        }

        [SelfTest]
        public static void CoolingAndScreen()
        {
            var balanced = new[] { new double[] { 20, 60 }, new double[] { 30, 75 }, new double[] { 35, 85 }, new double[] { 40, 100 } };
            var c = Hue2.Curve(balanced, 20, 100);
            Check.That(c.Length == 40 && c[0] == 60 && c[5] == 68 && c[15] == 85 && c[39] == 100, "Kraken: pump curve, one duty per °C 20-59");
            var p = Kraken.CurvePacket(true, balanced);
            var f = Kraken.CurvePacket(false, new[] { new double[] { 20, 0 }, new double[] { 60, 0 } });
            Check.That(p.Length == 44 && Hex(p.Take(4)) == "72 01 01 00" && Hex(f.Take(4)) == "72 02 01 01" && f[4] == 0,
                       "Kraken: curve packets 72 + pump / fan selector + 40 duties");
            Check.That(Hue2.Interp(balanced, 32.5) == 80 && Hue2.Interp(balanced, 10) == 60 && Hue2.Interp(balanced, 90) == 100, "Cooling: curve interpolation");
            Check.That(Hex(Kraken.BulkHeader(0x08, 0x012345)) == "12 fa 01 e8 ab cd ef 98 76 54 32 10 08 00 00 00 45 23 01 00",
                       "Kraken: 20-byte bulk header, kind then length LE");
            Check.That(Kraken.SizeKb(640 * 640 * 4) == 1601 && Kraken.SizeKb(1004) == 1 && Kraken.SizeKb(1005) == 2, "Kraken: screen memory in whole KB");
            var st = new byte[64]; st[15] = 31; st[16] = 4; st[17] = 0x10; st[18] = 0x0A; st[19] = 70; st[23] = 0x20; st[24] = 3; st[25] = 40;
            var s = Kraken.ParseStatus(st);
            Check.That(Math.Abs((double)s["liquid"] - 31.4) < 1e-9 && (int)s["pump_rpm"] == 0x0A10 && (int)s["fan_rpm"] == 0x0320 && (int)s["fan_duty"] == 40,
                       "Kraken: status reply parsed");
            var gif = new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x80, 0x02, 0x80, 0x02 };
            bool ok = true; try { Kraken.CheckGif(gif); } catch (IOException) { ok = false; }
            gif[6] = 0x81; bool refused = false; try { Kraken.CheckGif(gif); } catch (IOException) { refused = true; }
            Check.That(ok && refused, "Kraken: only 640x640 GIFs go to the screen");
        }

        [SelfTest]
        public static void FanControllerPackets()
        {
            var ps = FanController.DirectPackets(2, new[] { new Rgb(1, 2, 3) }, 24);
            Check.That(ps.Count == 3 && Hex(ps[0].Take(7)) == "22 10 04 00 02 01 03" && ps[0].Length == 64 && ps[1].Length == 16
                       && Hex(ps[1].Take(4)) == "22 11 04 00" && Hex(ps[2].Take(4)) == "22 a0 04 00", "NZXT fans: direct frame in GRB, 20 LEDs a packet, then apply");
            var d = FanController.DutyPacket(1, 55.7);
            Check.That(Hex(d.Take(6)) == "62 01 02 00 37 00" && FanController.DutyPacket(0, 150)[3] == 100, "NZXT fans: duty packet per port");
            var r = new byte[64]; r[0] = 0x67; r[1] = 0x02; r[16] = 2; r[17] = 0; r[18] = 5; r[24] = 0xE8; r[25] = 0x03; r[40] = 50;
            var s = FanController.ParseStatus(r);
            Check.That(s.Count == 3 && (int)s[0]["rpm"] == 1000 && (int)s[0]["duty"] == 50 && (string)s[0]["mode"] == "PWM"
                       && (string)s[1]["mode"] == "none" && (string)s[2]["mode"] == "?", "NZXT fans: status report parsed");
            bool threw = false; try { FanController.DirectPackets(6, new[] { Red }, 8); } catch (ArgumentException) { threw = true; }
            Check.That(threw, "NZXT fans: bad channel refused before anything is sent");
        }
    }
}
