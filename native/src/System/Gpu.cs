// PNY RTX 40-series GPU: lights (the way PNY VelocityX does it) and fans (NVIDIA NVML). Ports pny_gpu.py,
// gpu.py, adapters.GpuAdapter, and the GPU / CPU readings of engine.py and sysinfo.py.
//
// Lights - PNY's own signed NVpower_wrapper.dll, as called by VelocityX:
//     Nvpower_Initialize(), Nvpower_GetPhysicalGPUs(&count)
//     Nvpower_I2CWriteEx_many(gpu_index, speed_khz, address, register, data, length)
//     Nvpower_I2CReadEx_many (gpu_index, speed_khz, address, register, data, length)
//   The light controller sits at I2C address 0x60 (VelocityX layout "4090": 4070 Ti / 4080 / 4090 boards):
//     register 0x02  write effect {mode, brightness, speed, direction, R, G, B}
//                    write one LED {mode, 255, led_id, 0, R, G, B}      (led_id 0..2)
//     register 0x82  read effect,  register 0x83  read static color  (write 7 zeros first)
//   Modes: Off 0, Breath 2, Cycle 3, Wave 4, Flash 5, Static 6.
//   SAFETY: nothing is ever sent unless Windows says the card's maker (PCI subsystem) is PNY.
// Fans - nvml.dll from the NVIDIA driver (signed): speed per fan, and back to automatic (always on exit).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Mochi
{
    static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] public static extern IntPtr GetProcAddress(IntPtr mod, string name);
        [DllImport("kernel32.dll")] public static extern bool FreeLibrary(IntPtr mod);

        public static T Fn<T>(IntPtr mod, string name) where T : class
        {
            var p = GetProcAddress(mod, name);
            if (p == IntPtr.Zero) throw new IOException(name + " not available");
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }
    }

    public class PnyGpu
    {
        public const int Addr = 0x60, RegEffect = 0x02, RegReadMode = 0x82, RegReadStatic = 0x83, LedCount = 3;
        public static readonly string[] ModeNames = { "Off", "Breath", "Cycle", "Wave", "Flash", "Static" };
        public static readonly int[] ModeCodes = { 0, 2, 3, 4, 5, 6 };
        // Speed byte ranges VelocityX allows per mode (bigger = faster).
        public static readonly Dictionary<string, int[]> SpeedRange = new Dictionary<string, int[]>
        {
            { "Breath", new[] { 230, 255 } }, { "Cycle", new[] { 77, 255 } }, { "Wave", new[] { 64, 255 } }, { "Flash", new[] { 178, 255 } },
        };
        static readonly object i2c = new object();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CountFn(out int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2CFn(int index, int speed, int addr, int reg, [In, Out] byte[] data, int len);

        readonly IntPtr mod;
        readonly I2CFn write, read;
        public string Name = "PNY RTX 4070 Ti";
        public readonly int Index;

        static List<Tuple<string, string>> cards;

        /// <summary>(name, PNP id) of the graphics cards Windows reports (read once).</summary>
        public static List<Tuple<string, string>> Cards()
        {
            if (cards == null)
            {
                var list = new List<Tuple<string, string>>();
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController"))
                        foreach (ManagementObject o in s.Get())
                            list.Add(Tuple.Create(((o["Name"] as string) ?? "").Trim(), ((o["PNPDeviceID"] as string) ?? "").ToUpperInvariant()));
                }
                catch (Exception) { }
                cards = list;
            }
            return cards;
        }

        /// <summary>A PNY RTX 4070 Ti / 4080 / 4090 (the boards with this light controller)? The light chip is reached
        /// over the card's I2C bus; on any other card a different chip could sit at that address.</summary>
        public static bool IsPnyBoard(string name, string pnp)
        {
            int at = pnp.IndexOf("SUBSYS_");
            string sub = at >= 0 ? pnp.Substring(at + 7).PadRight(8).Substring(4, 4).Trim() : "";
            return pnp.Contains("VEN_10DE") && sub == "196E" && Regex.IsMatch(name, "RTX 40(70 Ti|80|90)", RegexOptions.IgnoreCase);
        }

        public static string PnyCard()
        {
            var c = Cards().FirstOrDefault(x => IsPnyBoard(x.Item1, x.Item2));
            return c == null ? null : c.Item1;
        }

        /// <summary>One file out of a .NET single-file app (VelocityX.exe), read only, or null.</summary>
        public static byte[] Bundled(byte[] data, string wanted)
        {
            // The marker every .NET single-file host carries (dotnet/runtime: bundle_marker_t::signature);
            // the 8 bytes before it hold where the bundle's table of files starts.
            var sig = new byte[] { 0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
                                   0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae };
            int at = IndexOf(data, sig);
            if (at < 8) return null;
            long pos = BitConverter.ToInt64(data, at - 8);
            if (pos <= 0) return null;
            int p;
            uint major = BitConverter.ToUInt32(data, (int)pos);
            int count = BitConverter.ToInt32(data, (int)pos + 8);
            Text(data, (int)pos + 12, out p);
            if (major >= 2) p += 8 * 4 + 8;                              // deps.json / runtimeconfig.json spans, flags
            for (int i = 0; i < count; i++)
            {
                long off = BitConverter.ToInt64(data, p), size = BitConverter.ToInt64(data, p + 8);
                p += 16;
                long packed = 0;
                if (major >= 6) { packed = BitConverter.ToInt64(data, p); p += 8; }
                p += 1;                                                  // file type
                var path = Text(data, p, out p);
                if (path.Replace("\\", "/").Split('/').Last().ToLowerInvariant() == wanted.ToLowerInvariant())
                {
                    var raw = new byte[packed != 0 ? packed : size];
                    Array.Copy(data, off, raw, 0, raw.Length);
                    if (packed == 0) return raw;
                    using (var z = new DeflateStream(new MemoryStream(raw), CompressionMode.Decompress))
                    using (var ms = new MemoryStream()) { z.CopyTo(ms); return ms.ToArray(); }
                }
            }
            return null;
        }

        static string Text(byte[] data, int p, out int next)
        {
            int n = 0, shift = 0;
            while (true)
            {
                byte b = data[p++];
                n |= (b & 0x7F) << shift;
                shift += 7;
                if (b < 0x80) break;
            }
            next = p + n;
            return Encoding.UTF8.GetString(data, p, n);
        }

        static int IndexOf(byte[] data, byte[] sig)
        {
            for (int i = 0; i + sig.Length <= data.Length; i++)
            {
                if (data[i] != sig[0]) continue;
                int j = 1;
                while (j < sig.Length && data[i + j] == sig[j]) j++;
                if (j == sig.Length) return i;
            }
            return -1;
        }

        /// <summary>PNY's own signed NVpower_wrapper.dll: next to Mochi RGB, or taken once from the PNY VelocityX
        /// installed on this PC (it lives inside VelocityX.exe). It is never shipped with Mochi RGB.</summary>
        public static string DllPath()
        {
            var local = SysPaths.Vendor("NVpower_wrapper.dll");
            var cached = Path.Combine(App.Data, "vendor_cache", "NVpower_wrapper.dll");
            foreach (var p in new[] { local, cached }) if (File.Exists(p)) return p;
            string[] unpacked = new string[0];          // VelocityX unpacks its files here each time it runs
            try
            {
                var tmp = Path.Combine(Environment.GetEnvironmentVariable("TEMP") ?? "", ".net", "VelocityX");
                if (Directory.Exists(tmp)) unpacked = Directory.GetDirectories(tmp).Select(d => Path.Combine(d, "NVpower_wrapper.dll")).Where(File.Exists).ToArray();
            }
            catch (Exception) { }
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files", Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? "" })
            {
                if (root == "") continue;
                var exe = Path.Combine(root, "PNY", "VelocityX", "VelocityX.exe");
                if (!File.Exists(exe)) continue;
                byte[] dll = null;
                try { dll = Bundled(File.ReadAllBytes(exe), "NVpower_wrapper.dll"); }
                catch (Exception) { dll = null; }
                if (dll == null && unpacked.Length > 0) dll = File.ReadAllBytes(unpacked[0]);
                if (dll != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cached));
                    File.WriteAllBytes(cached, dll);
                    return cached;
                }
            }
            throw new IOException("PNY GPU lights need PNY VelocityX installed (Mochi RGB uses its light driver)");
        }

        public PnyGpu(int index = 0, string card = null)
        {
            mod = Native.LoadLibraryW(DllPath());
            if (mod == IntPtr.Zero) throw new IOException("PNY GPU library couldn't load (error " + Marshal.GetLastWin32Error() + ")");
            write = Native.Fn<I2CFn>(mod, "Nvpower_I2CWriteEx_many");
            read = Native.Fn<I2CFn>(mod, "Nvpower_I2CReadEx_many");
            if (card != null) Name = "PNY " + card.Replace("NVIDIA ", "").Replace("GeForce ", "").Trim();
            if (Native.Fn<InitFn>(mod, "Nvpower_Initialize")() != 0) throw new IOException("PNY GPU library did not start");
            int n;
            if (Native.Fn<CountFn>(mod, "Nvpower_GetPhysicalGPUs")(out n) != 0 || n <= index) throw new IOException("no NVIDIA GPU found");
            Index = index;
            ReadEffect();      // proves the light controller answers
        }

        public static List<PnyGpu> Find()
        {
            var card = PnyCard();
            if (card == null) return new List<PnyGpu>();      // not a PNY RTX 40 board: never touch the card's I2C bus
            try { return new List<PnyGpu> { new PnyGpu(0, card) }; }
            catch (IOException) { return new List<PnyGpu>(); }
        }

        public void Unload()
        {
            var p = Native.GetProcAddress(mod, "Nvpower_Unload");
            if (p != IntPtr.Zero) ((InitFn)Marshal.GetDelegateForFunctionPointer(p, typeof(InitFn)))();
        }

        public static byte[] Clamp(int[] data) { return data.Select(v => (byte)Math.Max(0, Math.Min(255, v))).ToArray(); }

        void Write(int reg, int[] data, int speed = 100)
        {
            var buf = Clamp(data);
            int rc;
            lock (i2c) rc = write(Index, speed, Addr, reg, buf, buf.Length);
            if (rc != 0) throw new IOException("GPU light write failed (" + rc + ")");
        }

        byte[] Read(int reg, int n = 7)
        {
            Write(reg, new int[n]);
            var buf = new byte[n];
            int rc;
            lock (i2c) rc = read(Index, 100, Addr, reg, buf, n);
            if (rc != 0) throw new IOException("GPU light read failed (" + rc + ")");
            return buf;
        }

        public Dictionary<string, object> ReadEffect()
        {
            var r = Read(RegReadMode);
            int i = Array.IndexOf(ModeCodes, (int)r[1]);
            return new Dictionary<string, object> { { "mode", i >= 0 ? ModeNames[i] : string.Format("0x{0:X2}", r[1]) },
                                                    { "brightness", (int)r[2] }, { "speed", (int)r[3] }, { "direction", (int)r[4] } };
        }

        public Rgb ReadStatic() { var r = Read(RegReadStatic); return new Rgb(r[2], r[3], r[4]); }

        public static int[] EffectPacket(string mode, Rgb color, int brightness, int? speed, int direction)
        {
            if (speed == null)
            {
                int[] range;
                speed = SpeedRange.TryGetValue(mode, out range) ? (range[0] + range[1]) / 2 : 0;
            }
            return new[] { ModeCodes[Array.IndexOf(ModeNames, mode)], brightness, speed.Value, direction, color.R, color.G, color.B };
        }

        public void SetEffect(string mode, Rgb color, int brightness = 255, int? speed = null, int direction = 0)
        {
            Write(RegEffect, EffectPacket(mode, color, brightness, speed, direction));
        }

        /// <summary>{mode, brightness, led, 0, R, G, B}, as VelocityX's firmware-lighting page sends it (400 kHz).</summary>
        public static int[] LedPacket(int led, Rgb color, int brightness, string mode)
        {
            int code;
            switch (mode) { case "Breath": code = 2; break; case "Cycle": code = 3; break; case "Wave": code = 4; break; case "Flash": code = 5; break; default: code = 6; break; }
            return new[] { code, brightness, led, 0, color.R, color.G, color.B };
        }

        /// <summary>One LED: this is what the card actually shows; the whole-card command above only changes a
        /// stored setting on this board.</summary>
        public void SetLed(int led, Rgb color, int brightness = 255, string mode = "Static")
        {
            Write(RegEffect, LedPacket(led, color, brightness, mode), 400);
        }
    }

    /// <summary>gpu.py: the same light chip reached through nvapi64.dll's I2C calls (OpenRGB's PNY Epic-X layout:
    /// address 0x60 on port 1, 7-byte mode block). Kept for probing; the lights use PnyGpu.</summary>
    public class NvI2C
    {
        public const int Port = 1;
        [StructLayout(LayoutKind.Sequential)]
        public struct NV_I2C_INFO_V3
        {
            public uint version, displayMask;
            public byte bIsDDCPort, i2cDevAddress;
            public IntPtr pbI2cRegAddress;
            public uint regAddrSize;
            public IntPtr pbData;
            public uint cbSize, i2cSpeed;
            public int i2cSpeedKhz;
            public byte portId;
            public uint bIsPortIdSet;
        }
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface")] static extern IntPtr QueryInterface(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn([Out] IntPtr[] gpus, out uint n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2CFn(IntPtr gpu, ref NV_I2C_INFO_V3 info, ref uint unknown);
        readonly I2CFn write, read;
        readonly IntPtr gpu;

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p;
            try { p = QueryInterface(id); } catch (DllNotFoundException) { throw new IOException("nvapi64.dll not found"); }
            if (p == IntPtr.Zero) throw new IOException(string.Format("NvAPI function 0x{0:X8} not available", id));
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public NvI2C()
        {
            var init = Fn<InitFn>(0x0150E828);
            var en = Fn<EnumFn>(0xE5AC921F);
            write = Fn<I2CFn>(0x283AC65A);
            read = Fn<I2CFn>(0x4D7B0709);
            if (init() != 0) throw new IOException("NvAPI_Initialize failed");
            var gpus = new IntPtr[64];
            uint n;
            if (en(gpus, out n) != 0 || n == 0) throw new IOException("no NVIDIA GPU found");
            gpu = gpus[0];
        }

        public static NV_I2C_INFO_V3 Info(IntPtr reg, IntPtr buf, int size)
        {
            return new NV_I2C_INFO_V3
            {
                version = (uint)Marshal.SizeOf(typeof(NV_I2C_INFO_V3)) | (3u << 16), i2cDevAddress = PnyGpu.Addr << 1,
                pbI2cRegAddress = reg, regAddrSize = 1, pbData = buf, cbSize = (uint)size, i2cSpeed = 0xFFFF, i2cSpeedKhz = 0,
                portId = Port, bIsPortIdSet = 1,
            };
        }

        byte[] Call(I2CFn fn, int reg, byte[] data, string what)
        {
            var hReg = GCHandle.Alloc(new[] { (byte)reg }, GCHandleType.Pinned);
            var hBuf = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var info = Info(hReg.AddrOfPinnedObject(), hBuf.AddrOfPinnedObject(), data.Length);
                uint unk = 0;
                int status = fn(gpu, ref info, ref unk);
                if (status != 0) throw new IOException(string.Format("I2C {0} of 0x{1:X2} failed (NvAPI status {2})", what, reg, status));
                return data;
            }
            finally { hReg.Free(); hBuf.Free(); }
        }

        public byte[] Read(int reg, int size) { return Call(read, reg, new byte[size], "read"); }
        public void Write(int reg, byte[] data) { Call(write, reg, (byte[])data.Clone(), "write"); }

        /// <summary>Probe: "mode block .., static block .." (gpu.PnyGpu.connect).</summary>
        public string Describe()
        {
            return "mode block " + BitConverter.ToString(Read(PnyGpu.RegReadMode, 7)).Replace("-", " ").ToLowerInvariant()
                   + ", static block " + BitConverter.ToString(Read(PnyGpu.RegReadStatic, 7)).Replace("-", " ").ToLowerInvariant();
        }
    }

    /// <summary>NVIDIA NVML fan control. Setting speeds needs administrator rights.</summary>
    public class GpuFans
    {
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr h);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetNumFans(IntPtr h, out uint n);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMinMaxFanSpeed(IntPtr h, out uint lo, out uint hi);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr h, int sensor, out uint t);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr h, [Out] uint[] u);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr h, int type, out uint mhz);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed_v2(IntPtr h, uint fan, out uint pct);
        [DllImport("nvml.dll")] static extern int nvmlDeviceSetFanSpeed_v2(IntPtr h, uint fan, uint pct);
        [DllImport("nvml.dll")] static extern int nvmlDeviceSetDefaultFanSpeed_v2(IntPtr h, uint fan);

        readonly IntPtr h;
        public readonly int Count, Min, Max;
        public bool Manual;

        public GpuFans(int index = 0)
        {
            // The driver's own copy in System32, loaded by full path (never one found elsewhere on the search path).
            var path = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32", "nvml.dll");
            if (Native.LoadLibraryW(path) == IntPtr.Zero) throw new IOException("NVIDIA NVML isn't available (error " + Marshal.GetLastWin32Error() + ")");
            if (nvmlInit_v2() != 0) throw new IOException("NVIDIA NVML did not start");
            if (nvmlDeviceGetHandleByIndex_v2((uint)index, out h) != 0) throw new IOException("no NVIDIA GPU");
            uint c;
            nvmlDeviceGetNumFans(h, out c);
            Count = (int)c;
            uint lo, hi;
            if (nvmlDeviceGetMinMaxFanSpeed(h, out lo, out hi) == 0) { Min = (int)lo; Max = (int)hi; }
            else { Min = 30; Max = 100; }
        }

        public int? Temperature() { uint t; return nvmlDeviceGetTemperature(h, 0, out t) == 0 ? (int?)t : null; }

        /// <summary>How busy the GPU is, 0..100 % (NVML utilization: gpu, memory).</summary>
        public int? Load() { var u = new uint[2]; return nvmlDeviceGetUtilizationRates(h, u) == 0 ? (int?)u[0] : null; }

        /// <summary>Graphics clock right now, MHz.</summary>
        public int? Clock() { uint c; return nvmlDeviceGetClockInfo(h, 0, out c) == 0 ? (int?)c : null; }

        public List<int> Status()
        {
            var o = new List<int>();
            for (uint i = 0; i < Count; i++) { uint s; nvmlDeviceGetFanSpeed_v2(h, i, out s); o.Add((int)s); }
            return o;
        }

        public static int Clamp(double pct, int min, int max) { return Math.Max(min, Math.Min(max, (int)pct)); }

        public void SetSpeed(double pct)
        {
            int v = Clamp(pct, Min, Max);
            for (uint i = 0; i < Count; i++)
            {
                int rc = nvmlDeviceSetFanSpeed_v2(h, i, (uint)v);
                if (rc != 0) throw new IOException("GPU fan speed refused (NVML " + rc + "; needs administrator)");
            }
            Manual = true;
        }

        /// <summary>Back to the NVIDIA driver's own automatic control.</summary>
        public void Auto()
        {
            for (uint i = 0; i < Count; i++) nvmlDeviceSetDefaultFanSpeed_v2(h, i);
            Manual = false;
        }
    }

    /// <summary>engine.gpu_temp / gpu_stats: one shared NVML reader, nvidia-smi only as a fallback.</summary>
    public static class GpuReadings
    {
        static object nvml;          // null: not tried, false: failed, GpuFans: open
        static readonly object gate = new object();

        static GpuFans Open()
        {
            lock (gate)
            {
                if (nvml == null)
                {
                    try { nvml = new GpuFans(); }
                    catch (Exception) { nvml = false; }
                }
                return nvml as GpuFans;
            }
        }

        public static double? Temp()
        {
            if (App.NoLights) return null;
            var n = Open();
            if (n != null)
            {
                var t = n.Temperature();
                if (t != null) return t.Value;
            }
            try
            {
                var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=temperature.gpu --format=csv,noheader")
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    var outp = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch (Exception) { } return null; }
                    return double.Parse(outp.Result.Trim().Split('\n')[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>(GPU load %, GPU clock MHz), or nulls without an NVIDIA card.</summary>
        public static Tuple<int?, int?> Stats()
        {
            if (App.NoLights) return Tuple.Create<int?, int?>(null, null);
            var n = Open();
            return n == null ? Tuple.Create<int?, int?>(null, null) : Tuple.Create(n.Load(), n.Clock());
        }
    }

    /// <summary>sysinfo.py: CPU load and clock from Windows' own performance counters (what Task Manager shows).</summary>
    public static class CpuLoad
    {
        [StructLayout(LayoutKind.Sequential)] struct Value { public uint CStatus; public double DoubleValue; }
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string src, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, out Value v);
        static readonly string[][] Counters =
        {
            new[] { "load", @"\Processor Information(_Total)\% Processor Utility" },      // Task Manager's CPU %
            new[] { "load", @"\Processor Information(_Total)\% Processor Time" },         // older Windows
            new[] { "perf", @"\Processor Information(_Total)\% Processor Performance" },  // speed vs. base, turbo included
            new[] { "base", @"\Processor Information(_Total)\Processor Frequency" },      // base speed, MHz
        };
        static IntPtr q;
        static Dictionary<string, IntPtr> c;
        static double t;
        static bool failed;
        static readonly object gate = new object();

        static double? Get(string key)
        {
            IntPtr h;
            Value v;
            if (!c.TryGetValue(key, out h) || PdhGetFormattedCounterValue(h, 0x200 | 0x8000, IntPtr.Zero, out v) != 0
                || (v.CStatus != 0 && v.CStatus != 1)) return null;
            return v.DoubleValue;
        }

        /// <summary>(load %, clock MHz); either null when Windows can't say.</summary>
        public static Tuple<double?, int?> Read()
        {
            lock (gate)
            {
                if (failed) return Tuple.Create<double?, int?>(null, null);
                if (c == null)
                {
                    if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) { failed = true; return Tuple.Create<double?, int?>(null, null); }
                    c = new Dictionary<string, IntPtr>();
                    foreach (var k in Counters)
                    {
                        IntPtr h;
                        if (!c.ContainsKey(k[0]) && PdhAddEnglishCounterW(q, k[1], IntPtr.Zero, out h) == 0) c[k[0]] = h;
                    }
                    PdhCollectQueryData(q);
                    t = Mono.Now;
                }
                double wait = 0.5 - (Mono.Now - t);          // rates need a moment between two samples
                if (wait > 0) System.Threading.Thread.Sleep((int)(wait * 1000));
                PdhCollectQueryData(q);
                t = Mono.Now;
                double? load = Get("load"), perf = Get("perf"), bas = Get("base");
                return Tuple.Create(load == null ? null : (double?)Math.Round(Math.Max(0, Math.Min(100, load.Value)), 1),
                                    perf == null || bas == null || bas == 0 ? null : (int?)Py.Round(bas.Value * perf.Value / 100));
            }
        }
    }

    /// <summary>PNY GPU front lights: its 3 LEDs, each set on its own (VelocityX firmware-lighting).</summary>
    public class GpuAdapter : Light
    {
        public static readonly List<GpuAdapter> Live = new List<GpuAdapter>();
        public PnyGpu G;
        readonly Rgb?[] sent = new Rgb?[3];
        double last;
        public override string Link { get { return "Inside the PC · the graphics card's own I²C bus, through the NVIDIA driver"; } }

        public GpuAdapter(PnyGpu g)
        {
            G = g; Name = g.Name; Kind = "gpu"; Leds = 3; Fps = 10; Keepalive = 3;
            Zones = new List<Zone> { new Zone("LED 1", 0, 1), new Zone("LED 2", 1, 1), new Zone("LED 3", 2, 1) };
            // VelocityX's effects. Its firmware modes don't show on this board, so (like VelocityX's own
            // software effects) Mochi draws them on the three LEDs.
            Aliases = new Dictionary<string, string> { { "Static", "Static" }, { "Breath", "Breathing" }, { "Cycle", "Spectrum cycle" }, { "Flash", "Flash" } };
            Natives = new[] { "Static", "Breath", "Cycle", "Flash" };
            lock (Live) Live.Add(this);
        }

        [Driver("PNY GPU")]
        public static List<Light> Find()
        {
            lock (Live) if (App.NoLights || Live.Count > 0) return new List<Light>();    // one owner of the card's I2C bus
            return PnyGpu.Find().Select(g => (Light)new GpuAdapter(g)).ToList();
        }

        public override void Frame(Rgb[] colors)
        {
            lock (Lock)
            {
                bool refresh = Mono.Now - last > Keepalive.Value;
                for (int i = 0; i < Math.Min(3, colors.Length); i++)
                {
                    var c = colors[i];
                    if (refresh || !sent[i].HasValue || !sent[i].Value.Equals(c))
                    {
                        G.SetLed(i, c);
                        sent[i] = c;
                    }
                }
                last = Mono.Now;
            }
        }

        /// <summary>A driver update or GPU reset leaves NVIDIA's old handles dead: reload them, like a fresh start.</summary>
        public override void Reconnect()
        {
            lock (Lock)
            {
                try { G.Unload(); } catch (Exception) { }      // already gone
                var again = PnyGpu.Find();
                if (again.Count == 0) throw new IOException(Name + ": not reachable yet (graphics driver still restarting)");
                G = again[0];
                for (int i = 0; i < 3; i++) sent[i] = null;
            }
        }

        public override void Dispose() { lock (Live) Live.Remove(this); }
    }

    public static class GpuTests
    {
        [SelfTest]
        public static void Packets()
        {
            Check.That(string.Join(",", PnyGpu.LedPacket(2, new Rgb(10, 20, 30), 255, "Static")) == "6,255,2,0,10,20,30"
                       && PnyGpu.LedPacket(0, new Rgb(1, 1, 1), 255, "Breath")[0] == 2, "PNY GPU: one-LED packet {mode, 255, led, 0, R, G, B}");
            Check.That(string.Join(",", PnyGpu.EffectPacket("Cycle", new Rgb(1, 2, 3), 255, null, 0)) == "3,255,166,0,1,2,3"
                       && PnyGpu.EffectPacket("Static", new Rgb(0, 0, 0), 9, null, 0)[2] == 0, "PNY GPU: effect packet, speed in the middle of VelocityX's range");
            Check.That(PnyGpu.Clamp(new[] { -5, 300, 7 }).SequenceEqual(new byte[] { 0, 255, 7 }), "PNY GPU: bytes clamped like the Python");
            Check.That(PnyGpu.IsPnyBoard("NVIDIA GeForce RTX 4070 Ti", @"PCI\VEN_10DE&DEV_2782&SUBSYS_13D4196E&REV_A1\4&1")
                       && !PnyGpu.IsPnyBoard("NVIDIA GeForce RTX 4070 Ti", @"PCI\VEN_10DE&DEV_2782&SUBSYS_88881043&REV_A1")
                       && !PnyGpu.IsPnyBoard("NVIDIA GeForce RTX 4060", @"PCI\VEN_10DE&DEV_2882&SUBSYS_13D4196E")
                       && !PnyGpu.IsPnyBoard("Intel UHD", @"PCI\VEN_8086&DEV_A780&SUBSYS_196E"),
                       "PNY GPU: lights only on a PNY-made RTX 4070 Ti / 4080 / 4090");
            Check.That(GpuFans.Clamp(57.9, 30, 100) == 57 && GpuFans.Clamp(5, 30, 100) == 30 && GpuFans.Clamp(120, 30, 100) == 100,
                       "GPU fans: speed truncated and kept in the card's range");
            Check.That(Marshal.SizeOf(typeof(NvI2C.NV_I2C_INFO_V3)) == 64 && (NvI2C.Info(IntPtr.Zero, IntPtr.Zero, 7).version >> 16) == 3,
                       "NvAPI: NV_I2C_INFO_V3 is 64 bytes, version 3");
        }

        [SelfTest]
        public static void Bundle()
        {
            // A tiny single-file bundle (format v6) holding one compressed file, built here in memory.
            var content = Encoding.ASCII.GetBytes("hello from the bundle");
            byte[] packed;
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionMode.Compress, true)) z.Write(content, 0, content.Length);
                packed = ms.ToArray();
            }
            var b = new List<byte>(new byte[16]);                     // filler
            int fileAt = b.Count; b.AddRange(packed);
            int header = b.Count;
            b.AddRange(BitConverter.GetBytes(6u)); b.AddRange(BitConverter.GetBytes(0u)); b.AddRange(BitConverter.GetBytes(1));
            b.Add(2); b.AddRange(Encoding.ASCII.GetBytes("id"));
            b.AddRange(new byte[40]);
            b.AddRange(BitConverter.GetBytes((long)fileAt)); b.AddRange(BitConverter.GetBytes((long)content.Length));
            b.AddRange(BitConverter.GetBytes((long)packed.Length)); b.Add(1);
            var name = Encoding.ASCII.GetBytes("x/NVpower_wrapper.dll"); b.Add((byte)name.Length); b.AddRange(name);
            b.AddRange(BitConverter.GetBytes((long)header));
            b.AddRange(new byte[] { 0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
                                    0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae });
            var got = PnyGpu.Bundled(b.ToArray(), "nvpower_wrapper.DLL");
            Check.That(got != null && Encoding.ASCII.GetString(got) == "hello from the bundle", "PNY GPU: driver read out of a .NET single-file bundle");
        }
    }
}
