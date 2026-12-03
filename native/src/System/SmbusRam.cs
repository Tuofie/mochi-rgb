// System hardware through PawnIO (a signed driver; its signed modules sit in vendor\*.bin). Needs administrator.
//   SmBus      the memory bus, only for the Corsair RAM lighting chips (smbus.py)
//   Ram        Corsair DDR5 RGB RAM, OpenRGB's CorsairDRAMController protocol (ram.py)
//   RamAdapter all sticks as one Light (adapters.RamAdapter)
//   CpuTemp    Intel CPU package temperature from its MSRs, HWiNFO's shared memory as a fallback (cpu_temp.py)
//
// SAFETY: this bus also reaches the RAM's SPD chips. Every transfer is one whole PawnIO transaction, taken
// only while holding the shared Global\Access_SMBUS.HTX mutex (other monitors use it too); only the lighting
// chip's temporary "direct" colour registers are ever written; RAM with the older (saved) protocol is refused.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Mochi
{
    /// <summary>One PawnIO handle with one signed module loaded.</summary>
    public class PawnIo : IDisposable
    {
        const string Lib = @"C:\Program Files\PawnIO\PawnIOLib.dll";
        [DllImport(Lib)] static extern int pawnio_open(out IntPtr h);
        [DllImport(Lib)] static extern int pawnio_load(IntPtr h, byte[] blob, UIntPtr size);
        [DllImport(Lib, CharSet = CharSet.Ansi)]
        static extern int pawnio_execute(IntPtr h, string name, ulong[] inp, UIntPtr inSize, [Out] ulong[] outp, UIntPtr outSize, out UIntPtr returned);
        [DllImport(Lib)] static extern int pawnio_close(IntPtr h);

        IntPtr h;

        /// <param name="openError">message for a failed open; {0} = the HRESULT</param>
        public PawnIo(string module, string openError, string loadError)
        {
            int hr;
            try { hr = pawnio_open(out h); }
            catch (DllNotFoundException) { throw new IOException("PawnIO isn't installed (" + Lib + ")"); }
            if (hr < 0) throw new IOException(string.Format(openError, hr));
            var blob = File.ReadAllBytes(SysPaths.Vendor(module));
            hr = pawnio_load(h, blob, (UIntPtr)blob.Length);
            if (hr < 0) { Dispose(); throw new IOException(string.Format(loadError, hr)); }
        }

        public int Execute(string fn, ulong[] inp, ulong[] outp)
        {
            if (h == IntPtr.Zero) throw new IOException("PawnIO is closed");
            UIntPtr n;
            return pawnio_execute(h, fn, inp, (UIntPtr)inp.Length, outp, (UIntPtr)outp.Length, out n);
        }

        public void Dispose()
        {
            if (h != IntPtr.Zero) { pawnio_close(h); h = IntPtr.Zero; }
        }
    }

    /// <summary>The shared memory-bus mutex, held for one transfer at a time.</summary>
    public class BusLock : IDisposable
    {
        // The memory bus is shared with hardware monitors (CPUID's SDK in the Stream Dock, HWiNFO, AIDA64, OpenRGB...).
        // They take turns through this named mutex. Writing while one of them reads garbles the transfer and can hang the
        // RAM's lighting chip (red until the next power-up), so every transfer waits for its turn.
        public const string Name = "Global\\Access_SMBUS.HTX";
        public const int WaitMs = 250;
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateMutexW(IntPtr sa, bool owner, string name);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool ReleaseMutex(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        IntPtr h;

        public BusLock(string name = Name)
        {
            h = CreateMutexW(IntPtr.Zero, false, name);
            if (h == IntPtr.Zero) throw new IOException("Couldn't open the shared memory-bus lock (" + Marshal.GetLastWin32Error() + ")");
        }

        public void Enter()
        {
            uint got = WaitForSingleObject(h, WaitMs);
            if (got != 0 && got != 0x80)          // WAIT_OBJECT_0, WAIT_ABANDONED (a monitor quit while holding it)
                throw new IOException("SMBus busy: another program is using the memory bus");
        }

        public void Exit() { ReleaseMutex(h); }

        public void Dispose() { if (h != IntPtr.Zero) { CloseHandle(h); h = IntPtr.Zero; } }
    }

    public class SmBus : IDisposable
    {
        public const int Read = 1, Write = 0;
        public const int ByteData = 2, WordData = 3, BlockData = 5;
        readonly BusLock busLock;
        readonly PawnIo io;
        readonly object gate = new object();      // closing waits for a transfer in flight: never half a transaction

        public SmBus()
        {
            busLock = new BusLock();
            try
            {
                io = new PawnIo("SmbusI801.bin", "PawnIO open failed (0x{0:X8}); run as administrator",
                                "PawnIO couldn't load the SMBus module (0x{0:X8})");
            }
            catch (Exception) { busLock.Dispose(); throw; }
        }

        /// <summary>Self-tests only: no mutex, no driver (the test overrides every transfer).</summary>
        protected SmBus(int selfTest) { }

        /// <summary>The 9 values ioctl_smbus_xfer takes: address, read/write, command, size, then 40 data bytes LE.</summary>
        public static ulong[] XferInput(int addr, int rw, int command, int size, byte[] data)
        {
            var inp = new ulong[9];
            inp[0] = (ulong)addr; inp[1] = (ulong)rw; inp[2] = (ulong)command; inp[3] = (ulong)size;
            var raw = new byte[Math.Max(40, data.Length)];
            Array.Copy(data, raw, data.Length);
            for (int i = 0; i < 5; i++) inp[4 + i] = BitConverter.ToUInt64(raw, i * 8);
            return inp;
        }

        public byte[] Xfer(int addr, int rw, int command, int size, byte[] data)
        {
            var inp = XferInput(addr, rw, command, size, data ?? new byte[0]);
            var outp = new ulong[5];
            int hr;
            lock (gate)
            {
                busLock.Enter();
                try { hr = io.Execute("ioctl_smbus_xfer", inp, outp); }
                finally { busLock.Exit(); }
            }
            if (hr < 0) throw new IOException(string.Format("SMBus transfer to 0x{0:X2} reg 0x{1:X2} failed", addr, command));
            return outp.SelectMany(BitConverter.GetBytes).ToArray();
        }

        public virtual byte ReadByteData(int addr, int reg) { return Xfer(addr, Read, reg, ByteData, null)[0]; }
        public virtual void WriteByteData(int addr, int reg, byte value) { Xfer(addr, Write, reg, ByteData, new[] { value }); }

        public static byte[] BlockPayload(byte[] data)
        {
            var d = data.Take(32).ToArray();
            return new[] { (byte)d.Length }.Concat(d).ToArray();
        }

        public virtual void WriteBlockData(int addr, int reg, byte[] data) { Xfer(addr, Write, reg, BlockData, BlockPayload(data)); }

        public void Dispose()
        {
            lock (gate) { if (io != null) io.Dispose(); if (busLock != null) busLock.Dispose(); }
        }
    }

    public static class Ram
    {
        public static readonly int[] Addresses = Enumerable.Range(0x58, 8).Concat(Enumerable.Range(0x18, 8)).ToArray();
        public const int RegResetBuffer = 0x0B, RegBinaryStart = 0x21, RegGetBinary = 0x40, RegChecksum = 0x42, RegDeviceInfo = 0x61;
        public const int RegColor1 = 0x31, RegColor2 = 0x32;

        // family -> (led count, reversed)   (from OpenRGB's CorsairDRAMDevices)
        public static readonly Dictionary<string, Tuple<int, bool>> Families = new Dictionary<string, Tuple<int, bool>>
        {
            { "Vengeance RGB DDR5", Tuple.Create(10, false) }, { "Dominator Platinum RGB DDR5", Tuple.Create(12, true) },
            { "Dominator Titanium RGB DDR5", Tuple.Create(12, true) }, { "Vengeance RGB RS DDR5", Tuple.Create(6, false) },
        };
        public static readonly Dictionary<int, string> Pids = new Dictionary<int, string>
        {
            { 0x0600, "Dominator Platinum RGB DDR5" }, { 0x0601, "Dominator Platinum RGB DDR5" },
            { 0x0800, "Dominator Titanium RGB DDR5" }, { 0x0801, "Dominator Titanium RGB DDR5" },
            { 0x0810, "Dominator Titanium RGB DDR5" }, { 0x0811, "Dominator Titanium RGB DDR5" },
            { 0x0700, "Vengeance RGB DDR5" }, { 0x0701, "Vengeance RGB DDR5" }, { 0x0900, "Vengeance RGB DDR5" },
            { 0x0901, "Vengeance RGB DDR5" }, { 0x0910, "Vengeance RGB DDR5" }, { 0x0911, "Vengeance RGB DDR5" },
            { 0x0B00, "Vengeance RGB RS DDR5" }, { 0x0B01, "Vengeance RGB RS DDR5" },
        };

        public static byte Crc8(IEnumerable<byte> data)
        {
            int crc = 0;
            foreach (var b in data)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? ((crc << 1) ^ 0x07) & 0xFF : (crc << 1) & 0xFF;
            }
            return (byte)crc;
        }

        /// <summary>Read-only check: does a Corsair lighting chip answer at this address?</summary>
        public static bool IsCorsair(SmBus bus, int addr)
        {
            try
            {
                var a = bus.ReadByteData(addr, 0x43);
                if (a != 0x1A && a != 0x1B && a != 0x1C) return false;
                var b = bus.ReadByteData(addr, 0x44);
                return b == 0x01 || b == 0x03 || b == 0x04;
            }
            catch (IOException) { return false; }
        }

        public static List<CorsairStick> Find(SmBus bus)
        {
            var sticks = new List<CorsairStick>();
            foreach (var addr in Addresses)
            {
                if (IsCorsair(bus, addr)) sticks.Add(new CorsairStick(bus, addr));
                Thread.Sleep(10);
            }
            return sticks;
        }
    }

    public class CorsairStick
    {
        public SmBus Bus;
        public readonly int Addr, Pid, Protocol, Leds;
        public readonly bool Reversed;
        public readonly byte[] Info;
        public readonly string Name;

        public CorsairStick(SmBus bus, int addr)
        {
            Bus = bus; Addr = addr;
            Info = ReadInfo();
            Pid = Info[2] | Info[3] << 8;
            Protocol = Info[28];
            string family;
            if (!Ram.Pids.TryGetValue(Pid, out family)) family = "Vengeance RGB DDR5";
            Leds = Ram.Families[family].Item1; Reversed = Ram.Families[family].Item2;
            int slot = Array.IndexOf(Ram.Addresses, addr) % 8 + 1;
            Name = "Corsair " + family + " (slot " + slot + ")";
        }

        byte[] ReadInfo()
        {
            Bus.WriteByteData(Addr, Ram.RegDeviceInfo, 0x00);
            Bus.WriteByteData(Addr, Ram.RegBinaryStart, 0x00);
            var data = new byte[32];
            for (int i = 0; i < 32; i++) data[i] = Bus.ReadByteData(Addr, Ram.RegGetBinary);
            if (Ram.Crc8(data) != Bus.ReadByteData(Addr, Ram.RegChecksum))
                throw new IOException(string.Format("RAM 0x{0:X2}: device info checksum mismatch", Addr));
            return data;
        }

        /// <summary>[led count, r, g, b per LED (in the stick's order), crc8].</summary>
        public static byte[] ColorPacket(int leds, bool reversed, Rgb[] colors)
        {
            if (colors.Length == 0) throw new InvalidOperationException("no colours for the RAM stick");
            var packet = new List<byte> { (byte)leds };
            for (int i = 0; i < leds; i++)
            {
                int j = reversed ? leds - 1 - i : i;
                var c = colors[j % colors.Length];
                packet.Add(c.R); packet.Add(c.G); packet.Add(c.B);
            }
            packet.Add(Ram.Crc8(packet));
            return packet.ToArray();
        }

        /// <summary>One colour per LED. Temporary (the direct buffer): nothing is saved on the stick.</summary>
        public void SetColors(Rgb[] colors)
        {
            if (Protocol < 4) throw new IOException("this RAM needs the older (saved) protocol; not used for safety");
            var packet = ColorPacket(Leds, Reversed, colors);
            Bus.WriteBlockData(Addr, Ram.RegColor1, packet.Take(32).ToArray());
            if (packet.Length > 32) Bus.WriteBlockData(Addr, Ram.RegColor2, packet.Skip(32).ToArray());
        }

        public void Apply(string effect, Rgb rgb, int brightness)
        {
            double k = effect != "Off" ? brightness / 100.0 : 0;
            SetColors(new[] { new Rgb((int)(rgb.R * k), (int)(rgb.G * k), (int)(rgb.B * k)) });
        }
    }

    /// <summary>All RAM sticks together: they share one SMBus, so one thread drives them.</summary>
    public class RamAdapter : Light
    {
        public const string RAM_STUCK = "RAM lights stopped answering. Shut the PC down fully (not Restart) to recover them.";
        public static RamAdapter Current;          // the one owner of the memory bus (diagnostics read .Stuck)

        public readonly List<CorsairStick> Sticks;
        SmBus bus;
        public bool Stuck;
        int bad;
        readonly string link;
        public override string Link { get { return link; } }

        public RamAdapter(List<CorsairStick> sticks, SmBus bus)
        {
            Sticks = sticks; this.bus = bus;
            Name = "Corsair RAM (" + sticks.Count + " sticks)"; Kind = "memory";
            Fps = 15;
            Gamma = false;        // Corsair's RAM chip curves colors itself (iCUE sends plain colors)
            Leds = sticks.Sum(s => s.Leds);
            int start = 0;
            for (int i = 0; i < sticks.Count; i++) { Zones.Add(new Zone("Stick " + (i + 1), start, sticks[i].Leds)); start += sticks[i].Leds; }
            link = "Inside the PC · memory bus (SMBus) · sticks at " + string.Join(", ", sticks.Select(s => string.Format("0x{0:X2}", s.Addr)));
            Current = this;
        }

        [Driver("Corsair RAM")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights || (Current != null && Current.bus != null)) return found;   // one owner of the bus only
            if (!SysPaths.IsUserAnAdmin()) throw new IOException("needs administrator (start Mochi RGB with its startup task)");
            var bus = new SmBus();
            List<CorsairStick> sticks;
            try { sticks = Ram.Find(bus); }
            catch (Exception) { bus.Dispose(); throw; }
            if (sticks.Count == 0) { bus.Dispose(); return found; }
            found.Add(new RamAdapter(sticks, bus));
            return found;
        }

        /// <summary>Other programs (ASUS / monitoring services) also use this SMBus, so a write can collide.
        /// Each stick gets a few quick retries; one stuck stick doesn't stop the other; and after a run
        /// of failures the bus connection is reopened.</summary>
        public override void Frame(Rgb[] colors)
        {
            lock (Lock)
            {
                if (bus == null) throw new IOException(Name + ": not connected");
                if (Stuck) throw new IOException(RAM_STUCK);           // don't keep hammering a chip that stopped answering
                int i = 0, failed = 0;
                Exception last = null;
                foreach (var s in Sticks)
                {
                    var part = colors.Skip(i).Take(s.Leds).ToArray();
                    i += s.Leds;
                    bool ok = false;
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try { s.SetColors(part); ok = true; break; }
                        catch (IOException e) { last = e; Thread.Sleep(4 * (attempt + 1)); }
                    }
                    if (!ok) failed++;
                }
                if (failed == 0) { bad = 0; return; }
                bad++;
                if (failed == Sticks.Count && bad >= 3 && !Sticks.Any(s => Ram.IsCorsair(bus, s.Addr)))
                {
                    Stuck = true;                    // busy would still answer reads; silence means the chips hung
                    throw new IOException(RAM_STUCK);
                }
                if (bad >= 5) { bad = 0; Reopen(); }
                if (failed == Sticks.Count)
                    throw new IOException("RAM lights busy (another program is using the memory bus): " + (last == null ? "" : last.Message));
            }
        }

        void Reopen()
        {
            try { bus.Dispose(); } catch (Exception) { }
            bus = new SmBus();
            foreach (var s in Sticks) s.Bus = bus;
        }

        public override void Dispose()
        {
            lock (Lock)                          // waits for the frame being sent: a transfer is never cut in half
            {
                if (bus != null) bus.Dispose();
                bus = null;
                if (Current == this) Current = null;
            }
        }
    }

    /// <summary>Intel CPU package temperature, read straight from the processor (IntelMSR module):
    ///   MSR 0x1A2 IA32_TEMPERATURE_TARGET  bits 23..16 = TjMax
    ///   MSR 0x1B1 IA32_PACKAGE_THERM_STATUS bits 22..16 = °C below TjMax.</summary>
    public class IntelCpuTemp
    {
        readonly PawnIo io;
        readonly object gate = new object();
        public readonly int TjMax;

        public IntelCpuTemp()
        {
            io = new PawnIo("IntelMSR.bin", "PawnIO open failed; needs administrator", "PawnIO couldn't load the IntelMSR module");
            int t = (int)((ReadMsr(0x1A2) >> 16) & 0xFF);
            TjMax = t != 0 ? t : 100;
        }

        public ulong ReadMsr(uint msr)
        {
            var outp = new ulong[1];        // the module takes exactly 1 value in and gives 1 out
            int hr;
            lock (gate) hr = io.Execute("ioctl_read_msr", new ulong[] { msr }, outp);
            if (hr < 0) throw new IOException(string.Format("reading MSR 0x{0:X} failed (0x{1:X8})", msr, hr));
            return outp[0];
        }

        public static int? FromStatus(ulong s, int tjmax)
        {
            if ((s & (1UL << 31)) == 0) return null;          // reading not valid
            return tjmax - (int)((s >> 16) & 0x7F);
        }

        public int? Package() { return FromStatus(ReadMsr(0x1B1), TjMax); }
    }

    public static class CpuTemp
    {
        static IntelCpuTemp reader;
        static bool failed;
        static readonly object gate = new object();

        /// <summary>Package temperature in °C from the CPU itself, or null.</summary>
        public static int? Read()
        {
            if (App.NoLights) return null;
            lock (gate)
            {
                if (failed) return null;
                try
                {
                    if (reader == null) reader = new IntelCpuTemp();
                    return reader.Package();
                }
                catch (IOException e)
                {
                    failed = true;
                    App.Log("CPU temperature: " + e.Message);
                    return null;
                }
            }
        }

        /// <summary>engine.cpu_temp: straight from the Intel CPU, else from HWiNFO if it's running.</summary>
        public static double? Get()
        {
            var v = Read();
            return v.HasValue ? (double)v.Value : HwInfo();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);
        [DllImport("kernel32.dll")] static extern IntPtr MapViewOfFile(IntPtr h, uint access, uint hi, uint lo, UIntPtr size);
        [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(IntPtr p);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        /// <summary>CPU temperature from HWiNFO's shared memory (HWiNFO running with 'Shared Memory Support'), or null.</summary>
        public static double? HwInfo()
        {
            IntPtr h = OpenFileMappingW(0x0004, false, "Global\\HWiNFO_SENS_SM2");      // FILE_MAP_READ
            if (h == IntPtr.Zero) return null;
            IntPtr view = MapViewOfFile(h, 0x0004, 0, 0, UIntPtr.Zero);
            try
            {
                if (view == IntPtr.Zero) return null;
                var head = new byte[44];
                Marshal.Copy(view, head, 0, 44);
                return ParseHwInfo(head, (off, n) => { var b = new byte[n]; Marshal.Copy(new IntPtr(view.ToInt64() + off), b, 0, n); return b; });
            }
            finally
            {
                if (view != IntPtr.Zero) UnmapViewOfFile(view);
                CloseHandle(h);
            }
        }

        public static double? ParseHwInfo(byte[] head, Func<long, int, byte[]> read)
        {
            if (BitConverter.ToUInt32(head, 0) != 0x53695748) return null;      // 'HWiS'
            uint rOff = BitConverter.ToUInt32(head, 32), rSize = BitConverter.ToUInt32(head, 36), rNum = BitConverter.ToUInt32(head, 40);
            string[] names = { "CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "CPU" };
            int bestRank = -1; double best = 0;
            for (uint i = 0; i < rNum; i++)
            {
                var e = read(rOff + (long)i * rSize, (int)rSize);
                if (BitConverter.ToUInt32(e, 0) != 1) continue;     // temperature
                var raw = e.Skip(12).Take(128).ToArray();
                int z = Array.IndexOf(raw, (byte)0);
                var label = Encoding.GetEncoding(28591).GetString(raw, 0, z < 0 ? raw.Length : z);
                double value = BitConverter.ToDouble(e, 12 + 128 + 128 + 16);
                int rank = Array.IndexOf(names, label);
                if (rank >= 0 && (bestRank < 0 || rank < bestRank)) { bestRank = rank; best = value; }
            }
            return bestRank >= 0 ? (double?)best : null;
        }
    }

    public static class SmbusRamTests
    {
        /// <summary>A pretend memory bus: records transfers, answers reads from a table. No driver involved.</summary>
        class FakeBus : SmBus
        {
            public FakeBus() : base(0) { }
            public List<string> Log = new List<string>();
            public Dictionary<int, byte> Regs = new Dictionary<int, byte>();
            public int InfoIndex;
            public byte[] InfoBytes = new byte[32];
            public override byte ReadByteData(int addr, int reg)
            {
                if (reg == Ram.RegGetBinary) return InfoBytes[InfoIndex++ % 32];
                if (reg == Ram.RegChecksum) return Ram.Crc8(InfoBytes);
                byte v; return Regs.TryGetValue(reg, out v) ? v : (byte)0;
            }
            public override void WriteByteData(int addr, int reg, byte value) { Log.Add(string.Format("b {0:X2} {1:X2} {2:X2}", addr, reg, value)); }
            public override void WriteBlockData(int addr, int reg, byte[] data)
            {
                Log.Add(string.Format("k {0:X2} {1:X2} ", addr, reg) + BitConverter.ToString(BlockPayload(data)));
            }
        }

        [SelfTest]
        public static void Transactions()
        {
            var inp = SmBus.XferInput(0x58, SmBus.Write, 0x31, SmBus.BlockData, new byte[] { 3, 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            Check.That(inp.Length == 9 && inp[0] == 0x58 && inp[1] == 0 && inp[2] == 0x31 && inp[3] == 5
                       && inp[4] == 0x0706050403020103UL && inp[5] == 0x0908UL && inp[6] == 0 && inp[8] == 0,
                       "SMBus: transfer input = addr, rw, command, size, 40 data bytes little-endian");
            Check.That(SmBus.BlockPayload(Enumerable.Range(0, 40).Select(i => (byte)i).ToArray()).Length == 33
                       && SmBus.BlockPayload(new byte[] { 9 })[0] == 1, "SMBus: block writes are [length] + at most 32 bytes");
            Check.That(BusLock.Name == "Global\\Access_SMBUS.HTX" && BusLock.WaitMs == 250, "SMBus: shared bus mutex name and wait");
            Check.That(Ram.Crc8(Encoding.ASCII.GetBytes("123456789")) == 0xF4, "RAM: crc8 is CRC-8/SMBUS (poly 0x07)");
            Check.That(Ram.Addresses.Length == 16 && Ram.Addresses[0] == 0x58 && Ram.Addresses[8] == 0x18, "RAM: addresses 0x58-0x5F then 0x18-0x1F");
        }

        [SelfTest]
        public static void Packets()
        {
            var p = CorsairStick.ColorPacket(10, false, new[] { new Rgb(1, 2, 3) });
            Check.That(p.Length == 32 && p[0] == 10 && p[1] == 1 && p[30] == 3 && p[31] == Ram.Crc8(p.Take(31)), "RAM: Vengeance packet = 10 LEDs + crc in one block");
            var rev = CorsairStick.ColorPacket(12, true, Enumerable.Range(0, 12).Select(i => new Rgb(i, 0, 0)).ToArray());
            Check.That(rev.Length == 38 && rev[1] == 11 && rev[34] == 0, "RAM: Dominator LEDs reversed, 38 bytes");

            var bus = new FakeBus();
            bus.InfoBytes[2] = 0x00; bus.InfoBytes[3] = 0x06; bus.InfoBytes[28] = 4;      // Dominator Platinum, protocol 4
            var stick = new CorsairStick(bus, 0x5A);
            Check.That(stick.Leds == 12 && stick.Reversed && stick.Name == "Corsair Dominator Platinum RGB DDR5 (slot 3)"
                       && bus.Log[0] == "b 5A 61 00" && bus.Log[1] == "b 5A 21 00", "RAM: info read, family and slot from the address");
            bus.Log.Clear();
            stick.SetColors(new[] { new Rgb(10, 20, 30) });
            Check.That(bus.Log.Count == 2 && bus.Log[0].StartsWith("k 5A 31 20-0C-0A-14-1E") && bus.Log[1].StartsWith("k 5A 32 06-"),
                       "RAM: colours go to the direct registers 0x31 then 0x32 only");
            bus.InfoBytes[28] = 3; bus.InfoIndex = 0;
            var old = new CorsairStick(bus, 0x58);
            bool refused = false;
            try { old.SetColors(new[] { new Rgb(1, 1, 1) }); } catch (IOException) { refused = true; }
            Check.That(refused, "RAM: the older (saved) protocol is never written");
            bus.Regs[0x43] = 0x1B; bus.Regs[0x44] = 0x03;
            Check.That(Ram.IsCorsair(bus, 0x58), "RAM: Corsair check reads 0x43/0x44");
        }

        [SelfTest]
        public static void Cpu()
        {
            Check.That(IntelCpuTemp.FromStatus(0x80000000UL | (25UL << 16), 100) == 75 && IntelCpuTemp.FromStatus(25UL << 16, 100) == null,
                       "CPU: package temperature = TjMax - readout, only when valid");
            var head = new byte[44];
            BitConverter.GetBytes(0x53695748u).CopyTo(head, 0);
            BitConverter.GetBytes(44u).CopyTo(head, 32); BitConverter.GetBytes(300u).CopyTo(head, 36); BitConverter.GetBytes(2u).CopyTo(head, 40);
            Func<string, double, byte[]> entry = (label, v) =>
            {
                var e = new byte[300]; BitConverter.GetBytes(1u).CopyTo(e, 0);
                Encoding.ASCII.GetBytes(label).CopyTo(e, 12); BitConverter.GetBytes(v).CopyTo(e, 284); return e;
            };
            var rows = new[] { entry("CPU", 50), entry("CPU Package", 61.5) };
            Check.That(CpuTemp.ParseHwInfo(head, (off, n) => rows[(off - 44) / 300]) == 61.5, "CPU: HWiNFO prefers 'CPU Package'");
        }
    }
}
