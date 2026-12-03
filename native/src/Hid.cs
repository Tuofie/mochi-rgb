// Windows HID access with no outside libraries: SetupAPI to find devices, hid.dll for their details and
// feature reports, overlapped file I/O (with timeouts) for input/output reports.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Mochi
{
    public class HidInfo
    {
        public string Path, Product = "";
        public int Vid, Pid, Interface = -1, UsagePage, Usage, InLen, OutLen, FeatLen;

        public override string ToString()
        {
            return string.Format("{0:X4}:{1:X4} if{2} page {3:X4}/{4:X2} in{5} out{6} feat{7} {8}",
                Vid, Pid, Interface, UsagePage, Usage, InLen, OutLen, FeatLen, Product);
        }
    }

    /// <summary>Where a device sits in Windows' device tree (hid_win.route in the Python app).</summary>
    public class RouteInfo { public string Bus = "usb"; public bool BuiltIn; public int Hubs; }

    public static partial class Hid
    {
        [StructLayout(LayoutKind.Sequential)]
        struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct Attributes { public int Size; public ushort Vid, Pid, Version; }

        [StructLayout(LayoutKind.Sequential)]
        struct Caps
        {
            public ushort Usage, UsagePage, InLen, OutLen, FeatLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] internal static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] internal static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int i, ref InterfaceData d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData d, IntPtr detail, int size,
                                                           out int needed, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp,
                                                         uint flags, IntPtr template);
        [DllImport("kernel32.dll")] internal static extern bool CancelIoEx(SafeFileHandle h, IntPtr o);

        const uint READ = 0x80000000, WRITE = 0x40000000, SHARE = 3, OPEN_EXISTING = 3, OVERLAPPED = 0x40000000;

        internal static SafeFileHandle Open(string path, bool rw)
        {
            var h = CreateFile(path, rw ? READ | WRITE : 0, SHARE, IntPtr.Zero, OPEN_EXISTING, OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return h;
        }

        /// <summary>Every HID collection on the PC, optionally only one maker's. Only reads descriptors.</summary>
        public static List<HidInfo> Enumerate(int vid = -1, int pid = -1)
        {
            var found = new List<HidInfo>();
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);   // present | interface
            if (set == new IntPtr(-1)) return found;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new InterfaceData { Size = Marshal.SizeOf(typeof(InterfaceData)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int needed;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out needed, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(needed);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, needed, out needed, IntPtr.Zero)) continue;
                        path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                    var info = Describe(path);
                    if (info != null && (vid < 0 || info.Vid == vid) && (pid < 0 || info.Pid == pid)) found.Add(info);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        static HidInfo Describe(string path)
        {
            using (var h = Open(path, false))          // no-access handle: works even for keyboards and mice
            {
                if (h == null) return null;
                var a = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)) };
                if (!HidD_GetAttributes(h, ref a)) return null;
                var info = new HidInfo { Path = path, Vid = a.Vid, Pid = a.Pid };
                var m = Regex.Match(path, "mi_([0-9a-f]{2})", RegexOptions.IgnoreCase);
                if (m.Success) info.Interface = Convert.ToInt32(m.Groups[1].Value, 16);
                IntPtr p;
                if (HidD_GetPreparsedData(h, out p))
                {
                    Caps c;
                    if (HidP_GetCaps(p, out c) == 0x110000)
                    {
                        info.UsagePage = c.UsagePage; info.Usage = c.Usage;
                        info.InLen = c.InLen; info.OutLen = c.OutLen; info.FeatLen = c.FeatLen;
                    }
                    HidD_FreePreparsedData(p);
                }
                var name = new byte[256];
                if (HidD_GetProductString(h, name, name.Length))
                    info.Product = Encoding.Unicode.GetString(name).TrimEnd('\0');
                return info;
            }
        }
    }

    /// <summary>An open HID collection. Every call has a timeout, so an unplugged device can't hang Mochi.</summary>
    public class HidDevice : IDisposable
    {
        public readonly HidInfo Info;
        readonly SafeFileHandle handle;
        readonly FileStream stream;      // null when Windows only lets us use feature reports (keyboards, mice)

        // Collections Mochi already drives: a rescan never opens them again, so two threads never mix packets.
        // Counted: devices on one wireless receiver share a path, and closing one mustn't free the others.
        static readonly Dictionary<string, int> inUse = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public static bool InUse(HidInfo info) { lock (inUse) return inUse.ContainsKey(info.Path); }

        static void Count(string path, int by)
        {
            lock (inUse)
            {
                int n; inUse.TryGetValue(path, out n); n += by;
                if (n > 0) inUse[path] = n; else inUse.Remove(path);
            }
        }

        [SelfTest]
        public static void InUseCounts()
        {
            var a = new HidInfo { Path = @"\\?\test#shared" };
            Count(a.Path, 1); Count(a.Path, 1); Count(a.Path, -1);
            bool still = InUse(a); Count(a.Path, -1);
            Check.That(still && !InUse(a), "HID: a shared receiver path stays in use until its last device closes");
        }

        public HidDevice(HidInfo info)
        {
            Info = info;
            handle = Hid.Open(info.Path, true);
            if (handle != null && (info.InLen > 0 || info.OutLen > 0))
            {
                // Feature-only collections (e.g. the Basilisk V3's control channel) refuse streams: "Incorrect function".
                try { stream = new FileStream(handle, FileAccess.ReadWrite, 1, true); }
                catch (Exception) { }
            }
            else if (handle == null) handle = Hid.Open(info.Path, false);
            if (handle == null) throw new IOException(info.Product + ": couldn't open the device");
            Count(info.Path, 1);
        }

        static byte[] Pad(byte[] data, int size)
        {
            var buf = new byte[Math.Max(size, 1)];
            Array.Copy(data, buf, Math.Min(data.Length, buf.Length));
            return buf;
        }

        /// <summary>Output report: data[0] is the report id; padded to the device's report length.</summary>
        public bool Write(byte[] data, int timeoutMs = 500)
        {
            if (stream == null) return false;
            var buf = Pad(data, Info.OutLen);
            var ar = stream.BeginWrite(buf, 0, buf.Length, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { Hid.CancelIoEx(handle, IntPtr.Zero); return false; }
            try { stream.EndWrite(ar); return true; }
            catch (IOException) { return false; }
        }

        public byte[] Read(int timeoutMs)
        {
            if (stream == null) return new byte[0];
            var buf = new byte[Math.Max(Info.InLen, 1)];
            var ar = stream.BeginRead(buf, 0, buf.Length, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { Hid.CancelIoEx(handle, IntPtr.Zero); return new byte[0]; }
            try { int n = stream.EndRead(ar); Array.Resize(ref buf, n); return buf; }
            catch (IOException) { return new byte[0]; }
        }

        public bool SetFeature(byte[] data)
        {
            var buf = Pad(data, Info.FeatLen);
            return Hid.HidD_SetFeature(handle, buf, buf.Length);
        }

        public byte[] GetFeature(byte reportId)
        {
            var buf = new byte[Math.Max(Info.FeatLen, 1)];
            buf[0] = reportId;
            return Hid.HidD_GetFeature(handle, buf, buf.Length) ? buf : new byte[0];
        }

        int closed;
        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref closed, 1) == 1) return;
            Count(Info.Path, -1);
            if (stream != null) stream.Dispose();
            handle.Dispose();
        }
    }
}
