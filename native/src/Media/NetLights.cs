// RGB lights on the home network (Wi-Fi): found by asking "who's there?", never changed (Python netlights.py).
// Each kind of light has its own way to be found (every question here only reads):
//   Yeelight (strips, bulbs)     its discovery call (UDP 1982), or the Xiaomi "hello" (UDP 54321) plus its LAN-control
//                                port 55443 (strips in Xiaomi Home often skip the discovery call)
//   ColoLight                    a status question on UDP 8900
//   Govee                        its LAN API scan (UDP 4001; needs "LAN Control" on in the Govee app)
//   LIFX                         GetService on UDP 56700
//   WiZ                          getSystemConfig on UDP 38899
//   TP-Link Kasa / Tapo-Kasa     get_sysinfo on UDP 9999 (colour bulbs and strips only)
//   Magic Home / Flux LED        its finder call on UDP 48899
//   Twinkly                      its discover call on UDP 5555
//   WLED, Nanoleaf (Wi-Fi panels), Philips Hue bridge, Elgato   Bonjour/mDNS (UDP 5353), the way phones find them
// Bluetooth-only lights aren't on the network, so they aren't listed. Replies come back to the asking socket, so no
// firewall rule or open port is needed.
// Services.Provide("netlights", NetLightsService): Discover() -> [{name, brand, model, ip, how, rgb}] (the hardware scan).
// Also here: SysInfo (sysinfo.py), Services.Provide("sysinfo", ...): Cpu() -> [load %, clock MHz] (either may be null).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Mochi
{
    public class NetLightsService { public List<Dictionary<string, object>> Discover() { return NetLights.Discover(); } }
    public class SysInfoService { public double?[] Cpu() { return SysInfo.Cpu(); } }

    public class MediaServicesModule : IModule
    {
        public int Order { get { return 10; } }
        public void Start()
        {
            Services.Provide("netlights", new NetLightsService());
            Services.Provide("sysinfo", new SysInfoService());
        }
        public void Stop() { }
    }

    public static class NetLights
    {
        const double Wait = 2.0;

        static IPAddress LocalIp()
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("192.0.2.1", 9);       // picks the network card that reaches the home network; sends nothing
                    return ((IPEndPoint)s.LocalEndPoint).Address;
                }
            }
            catch (SocketException) { return null; }
        }

        static Socket Udp(bool broadcast, bool multicast, int port = 0)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            if (port != 0)
            {
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                s.Bind(new IPEndPoint(IPAddress.Any, port));
            }
            else s.Bind(new IPEndPoint(IPAddress.Any, 0));
            if (broadcast) s.EnableBroadcast = true;
            if (multicast)
            {
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
                var ip = LocalIp();
                if (ip != null) s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
            }
            return s;
        }

        static void SendTo(Socket s, byte[] data, string host, int port)
        {
            try { s.SendTo(data, new IPEndPoint(IPAddress.Parse(host), port)); } catch (SocketException) { }
        }

        static void Broadcast(Socket s, byte[] data, int port)
        {
            var ip = LocalIp();
            var to = new List<string>();
            if (ip != null) { var b = ip.GetAddressBytes(); to.Add(b[0] + "." + b[1] + "." + b[2] + ".255"); }
            to.Add("255.255.255.255");
            foreach (var a in to) SendTo(s, data, a, port);
        }

        static void Collect(Socket s, Action<byte[], string> handle, double wait = Wait)
        {
            var until = DateTime.UtcNow.AddSeconds(wait);
            var buf = new byte[8192];
            try
            {
                while (DateTime.UtcNow < until)
                {
                    s.ReceiveTimeout = Math.Max(50, (int)(until - DateTime.UtcNow).TotalMilliseconds);
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int n;
                    try { n = s.ReceiveFrom(buf, ref from); }
                    catch (SocketException) { break; }
                    var data = new byte[n];
                    Array.Copy(buf, data, n);
                    try { handle(data, ((IPEndPoint)from).Address.ToString()); }
                    catch (Exception) { }               // one odd reply must not stop the search
                }
            }
            finally { s.Close(); }
        }

        static Dictionary<string, object> Light(string name, string brand, string ip, string how, bool rgb = true, string model = "")
        {
            return new Dictionary<string, object> { { "name", name }, { "brand", brand }, { "model", model ?? "" }, { "ip", ip }, { "how", how }, { "rgb", rgb } };
        }

        static Dictionary<string, object> Json(byte[] data) { return J.Obj(Store.Json.DeserializeObject(Encoding.UTF8.GetString(data))); }
        static string Str(Dictionary<string, object> d, string k) { var v = MediaUtil.Get(d, k); return v == null ? "" : Convert.ToString(v); }

        static readonly Dictionary<string, string> YeelightModels = new Dictionary<string, string>
        {
            { "stripe", "Yeelight Lightstrip" }, { "strip6", "Yeelight Lightstrip" }, { "color", "Yeelight Color Bulb" },
            { "colorc", "Yeelight Color Bulb" }, { "bslamp", "Yeelight Bedside Lamp" }, { "ceiling", "Yeelight Ceiling Light" },
            { "lamp", "Yeelight Lamp" }, { "mono", "Yeelight Bulb" }, { "ct_bulb", "Yeelight Bulb" },
        };

        static void Yeelight(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(false, true);
            SendTo(s, Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1982\r\nMAN: \"ssdp:discover\"\r\nST: wifi_bulb\r\n\r\n"),
                   "239.255.255.250", 1982);
            Collect(s, (data, ip) =>
            {
                var head = new Dictionary<string, string>();
                foreach (var line in Encoding.UTF8.GetString(data).Split(new[] { "\r\n" }, StringSplitOptions.None).Skip(1))
                {
                    int i = line.IndexOf(':');
                    if (i < 0) continue;
                    var v = line.Substring(i + 1).Trim();
                    if (v != "") head[line.Substring(0, i).Trim().ToLowerInvariant()] = v;
                }
                string loc, model, name, support;
                if (head.TryGetValue("location", out loc) && loc.Contains("yeelight"))
                {
                    head.TryGetValue("model", out model); head.TryGetValue("name", out name); head.TryGetValue("support", out support);
                    string label;
                    if (string.IsNullOrEmpty(name)) label = YeelightModels.TryGetValue(model ?? "", out label) ? label : "Yeelight light"; else label = name;
                    add(ip, Light(label, "Yeelight", ip, "Wi-Fi · Yeelight LAN control", (support ?? "").Contains("set_rgb"), model ?? ""));
                }
            });
        }

        /// <summary>Ask a light on the Yeelight LAN-control port for its state (read-only). null if it isn't one.</summary>
        static List<object> YeelightProps(string ip)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(ip, 55443, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(1000) || !c.Connected) return null;
                    c.EndConnect(ar);
                    var s = c.GetStream();
                    var q = Encoding.ASCII.GetBytes("{\"id\":1,\"method\":\"get_prop\",\"params\":[\"power\",\"rgb\",\"color_mode\",\"name\"]}\r\n");
                    s.Write(q, 0, q.Length);
                    var buf = new StringBuilder(); var chunk = new byte[2048];
                    var until = DateTime.UtcNow.AddSeconds(1.5);
                    while (DateTime.UtcNow < until)
                    {
                        c.ReceiveTimeout = Math.Max(50, (int)(until - DateTime.UtcNow).TotalMilliseconds);
                        int n = s.Read(chunk, 0, chunk.Length);
                        if (n <= 0) break;
                        buf.Append(Encoding.UTF8.GetString(chunk, 0, n));
                        foreach (var line in buf.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None))
                        {
                            try
                            {
                                var msg = J.Obj(Store.Json.DeserializeObject(line));
                                if (J.Int(MediaUtil.Get(msg, "id")) == 1 && MediaUtil.Get(msg, "result") is object[]) return J.List(msg["result"]);
                            }
                            catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Xiaomi-protocol devices answer a 'hello' with their id (no key needed). The ones with the Yeelight
        /// LAN-control port open are Yeelight lights; other Xiaomi devices (vacuums, purifiers) are left out.</summary>
        static void Xiaomi(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            var hello = new byte[32]; hello[0] = 0x21; hello[1] = 0x31; hello[2] = 0x00; hello[3] = 0x20;
            for (int i = 4; i < 32; i++) hello[i] = 0xFF;
            Broadcast(s, hello, 54321);
            var ips = new List<string>();
            Collect(s, (data, ip) => { if (data.Length == 32 && data[0] == 0x21 && data[1] == 0x31 && !ips.Contains(ip)) ips.Add(ip); });
            foreach (var ip in ips)
            {
                if (has(ip)) continue;
                var props = YeelightProps(ip);
                if (props == null) continue;
                bool rgb = props.Count > 1 && props[1] != null && Convert.ToString(props[1]) != "";
                var name = props.Count > 3 && props[3] != null && Convert.ToString(props[3]) != "" ? Convert.ToString(props[3]) : "Yeelight light";
                add(ip, Light(name, "Yeelight", ip, "Wi-Fi · Yeelight LAN control", rgb));
            }
        }

        static void Cololight(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var payload = new byte[30]; payload[16] = 1; payload[26] = 3; payload[27] = 2; payload[28] = 1; payload[29] = 1;   // "what's your state?"
            var pkt = Encoding.ASCII.GetBytes("SZ00").Concat(new byte[5]).Concat(new[] { (byte)payload.Length }).Concat(payload).ToArray();
            var s = Udp(true, false);
            Broadcast(s, pkt, 8900);
            Collect(s, (data, ip) =>
            {
                if (data.Length >= 42 && Encoding.ASCII.GetString(data, 0, 4) == "SZ00" && data[36] == 0x83)
                    add(ip, Light("ColoLight", "ColoLight", ip, "Wi-Fi · ColoLight local control"));
            });
        }

        static void Govee(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            Socket s;
            try { s = Udp(false, true, 4002); }       // Govee always answers on port 4002
            catch (SocketException) { return; }       // another Govee app on this PC owns the port
            SendTo(s, Encoding.ASCII.GetBytes("{\"msg\": {\"cmd\": \"scan\", \"data\": {\"account_topic\": \"reserve\"}}}"), "239.255.255.250", 4001);
            Collect(s, (data, ip) =>
            {
                var d = J.Obj(MediaUtil.Get(J.Obj(MediaUtil.Get(Json(data), "msg")), "data"));
                var sku = Str(d, "sku");
                if (sku != "")
                {
                    var at = Str(d, "ip") != "" ? Str(d, "ip") : ip;
                    add(at, Light("Govee " + sku, "Govee", at, "Wi-Fi · Govee LAN API", true, sku));
                }
            });
        }

        public static byte[] LifxGetService()
        {
            // GetService (message 2), tagged, to everyone; StateService (3) answers.
            var m = new List<byte>();
            m.AddRange(BitConverter.GetBytes((ushort)36)); m.AddRange(BitConverter.GetBytes((ushort)0x3400)); m.AddRange(BitConverter.GetBytes(0x4D4F4348u));
            m.AddRange(new byte[14]); m.Add(0); m.Add(1); m.AddRange(new byte[8]);
            m.AddRange(BitConverter.GetBytes((ushort)2)); m.AddRange(BitConverter.GetBytes((ushort)0));
            return m.ToArray();
        }

        static void Lifx(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            Broadcast(s, LifxGetService(), 56700);
            Collect(s, (data, ip) =>
            {
                if (data.Length >= 36 && BitConverter.ToUInt16(data, 32) == 3) add(ip, Light("LIFX light", "LIFX", ip, "Wi-Fi · LIFX LAN protocol"));
            });
        }

        static void Wiz(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            Broadcast(s, Encoding.ASCII.GetBytes("{\"method\":\"getSystemConfig\",\"params\":{}}"), 38899);
            Collect(s, (data, ip) =>
            {
                var module = Str(J.Obj(MediaUtil.Get(Json(data), "result")), "moduleName");
                if (module != "") add(ip, Light("WiZ light", "WiZ", ip, "Wi-Fi · WiZ local control", module.ToUpperInvariant().Contains("RGB"), module));
            });
        }

        /// <summary>TP-Link's XOR "encryption" (autokey, starting at 171).</summary>
        public static byte[] Kasa(byte[] data, bool decrypt)
        {
            int key = 171; var outB = new byte[data.Length];
            for (int i = 0; i < data.Length; i++)
            {
                if (decrypt) { outB[i] = (byte)(key ^ data[i]); key = data[i]; }
                else { key ^= data[i]; outB[i] = (byte)key; }
            }
            return outB;
        }

        static void KasaFind(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            Broadcast(s, Kasa(Encoding.ASCII.GetBytes("{\"system\":{\"get_sysinfo\":{}}}"), false), 9999);
            Collect(s, (data, ip) =>
            {
                var info = J.Obj(MediaUtil.Get(J.Obj(MediaUtil.Get(Json(Kasa(data, true)), "system")), "get_sysinfo"));
                if (MediaUtil.Truthy(info, "is_color"))
                    add(ip, Light(Str(info, "alias") != "" ? Str(info, "alias") : "Kasa light", "TP-Link Kasa", ip, "Wi-Fi · Kasa local control", true, Str(info, "model")));
            });
        }

        static void MagicHome(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            Broadcast(s, Encoding.ASCII.GetBytes("HF-A11ASSISTHREAD"), 48899);
            Collect(s, (data, ip) =>
            {
                var parts = Encoding.ASCII.GetString(data).Split(',');
                if (parts.Length >= 3 && parts[0].Count(c => c == '.') == 3)
                    add(parts[0], Light("Magic Home light", "Magic Home", parts[0], "Wi-Fi · Magic Home local control", true, parts[2].Trim()));
            });
        }

        static void Twinkly(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var s = Udp(true, false);
            Broadcast(s, new byte[] { 1 }.Concat(Encoding.ASCII.GetBytes("discover")).ToArray(), 5555);
            Collect(s, (data, ip) =>
            {
                if (data.Length > 6 && data[4] == 'O' && data[5] == 'K')
                {
                    int end = Array.IndexOf(data, (byte)0, 6); if (end < 0) end = data.Length;
                    var name = Encoding.UTF8.GetString(data, 6, end - 6);
                    add(ip, Light(name != "" ? name : "Twinkly lights", "Twinkly", ip, "Wi-Fi · Twinkly local control"));
                }
            });
        }

        static readonly string[][] Mdns =
        {
            new[] { "_wled._tcp.local", "WLED", "Wi-Fi · WLED" },
            new[] { "_nanoleafapi._tcp.local", "Nanoleaf", "Wi-Fi · Nanoleaf Open API" },
            new[] { "_hue._tcp.local", "Philips Hue", "Wi-Fi · Hue Bridge (its lights are on Zigbee)" },
            new[] { "_elg._tcp.local", "Elgato", "Wi-Fi · Elgato light" },
        };

        static byte[] QName(string name)
        {
            var b = new List<byte>();
            foreach (var p in name.Split('.')) { var e = Encoding.UTF8.GetBytes(p); b.Add((byte)e.Length); b.AddRange(e); }
            b.Add(0);
            return b.ToArray();
        }

        /// <summary>A DNS name at i (following compression pointers) and where the record continues.</summary>
        public static Tuple<string, int> ReadName(byte[] data, int i, int depth = 0)
        {
            var labels = new List<string>();
            while (depth < 20)
            {
                int n = data[i];
                if (n == 0) return Tuple.Create(string.Join(".", labels), i + 1);
                if ((n & 0xC0) == 0xC0)                // compressed: the rest of the name is elsewhere
                {
                    var rest = ReadName(data, ((n & 0x3F) << 8) | data[i + 1], depth + 1).Item1;
                    if (rest != "") labels.Add(rest);
                    return Tuple.Create(string.Join(".", labels), i + 2);
                }
                labels.Add(Encoding.UTF8.GetString(data, i + 1, n));
                i += 1 + n;
            }
            return Tuple.Create(string.Join(".", labels), i);
        }

        static int U16(byte[] d, int i) { return (d[i] << 8) | d[i + 1]; }

        public static void ParseMdns(byte[] data, string ip, Action<string, Dictionary<string, object>> add)
        {
            int qd = U16(data, 4), an = U16(data, 6), ns = U16(data, 8), ar = U16(data, 10);
            int i = 12;
            for (int k = 0; k < qd; k++) i = ReadName(data, i).Item2 + 4;
            for (int k = 0; k < an + ns + ar; k++)
            {
                var nm = ReadName(data, i); i = nm.Item2;
                int rtype = U16(data, i), ln = U16(data, i + 8);
                i += 10;
                var kind = Mdns.FirstOrDefault(m => m[0] == nm.Item1.ToLowerInvariant());
                if (rtype == 12 && kind != null)        // PTR: one device of that kind
                {
                    var inst = ReadName(data, i).Item1;
                    int cut = inst.IndexOf("._");
                    var label = cut >= 0 ? inst.Substring(0, cut) : inst;
                    if (label == "") label = kind[1];
                    add(ip, Light(label, kind[1], ip, kind[2], kind[1] != "Elgato" || label.ToLowerInvariant().Contains("strip")));
                }
                i += ln;
            }
        }

        static void MdnsFind(Action<string, Dictionary<string, object>> add, Func<string, bool> has)
        {
            var q = new List<byte> { 0, 0, 0, 0, 0, (byte)Mdns.Length, 0, 0, 0, 0, 0, 0 };
            foreach (var m in Mdns) { q.AddRange(QName(m[0])); q.AddRange(new byte[] { 0, 12, 0x80, 0x01 }); }   // PTR, unicast reply wanted
            var s = Udp(false, true);
            SendTo(s, q.ToArray(), "224.0.0.251", 5353);
            Collect(s, (data, ip) => ParseMdns(data, ip, add));
        }

        /// <summary>Every RGB light found on the home network in about 3 seconds: [{name, brand, model, ip, how, rgb}].</summary>
        public static List<Dictionary<string, object>> Discover()
        {
            var found = new Dictionary<string, Dictionary<string, object>>();
            Action<string, Dictionary<string, object>> add = (ip, d) => { lock (found) found[ip] = d; };
            Func<string, bool> has = ip => { lock (found) return found.ContainsKey(ip); };
            var finders = new Action<Action<string, Dictionary<string, object>>, Func<string, bool>>[]
                { Yeelight, Xiaomi, Cololight, Govee, Lifx, Wiz, KasaFind, MagicHome, Twinkly, MdnsFind };
            var jobs = finders.Select(f => new Thread(() => { try { f(add, has); } catch (Exception) { } }) { IsBackground = true }).ToList();
            foreach (var j in jobs) j.Start();
            foreach (var j in jobs) j.Join(TimeSpan.FromSeconds(Wait + 4));
            lock (found)
                return found.Values.Where(d => J.Bool(d["rgb"])).OrderBy(d => (string)d["brand"], StringComparer.Ordinal)
                            .ThenBy(d => (string)d["ip"], StringComparer.Ordinal).ToList();
        }

        [SelfTest]
        public static void Packets()
        {
            var plain = Encoding.ASCII.GetBytes("{\"system\":{\"get_sysinfo\":{}}}");
            var enc = Kasa(plain, false);
            Check.That(enc[0] == (171 ^ '{') && Kasa(enc, true).SequenceEqual(plain), "Network lights: Kasa scrambling both ways");
            var lifx = LifxGetService();
            Check.That(lifx.Length == 36 && lifx[0] == 36 && lifx[3] == 0x34 && lifx[32] == 2, "Network lights: LIFX GetService packet");
            // an mDNS answer: PTR _wled._tcp.local -> "Desk strip._wled._tcp.local" (the type name compressed)
            var ans = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0 };
            ans.AddRange(QName("_wled._tcp.local"));
            ans.AddRange(new byte[] { 0, 12, 0, 1, 0, 0, 0, 120 });
            var rdata = new List<byte> { 10 }; rdata.AddRange(Encoding.ASCII.GetBytes("Desk strip")); rdata.AddRange(new byte[] { 0xC0, 12 });
            ans.AddRange(new byte[] { 0, (byte)rdata.Count }); ans.AddRange(rdata);
            var got = new List<Dictionary<string, object>>();
            ParseMdns(ans.ToArray(), "192.168.1.5", (ip, d) => got.Add(d));
            Check.That(got.Count == 1 && (string)got[0]["name"] == "Desk strip" && (string)got[0]["brand"] == "WLED" && J.Bool(got[0]["rgb"]),
                       "Network lights: mDNS answers (with name compression)");
        }
    }

    /// <summary>CPU load and clock speed for the cooler screens, from Windows' own performance counters (no administrator,
    /// no driver): the same numbers Task Manager shows. Cpu() -> [load %, clock MHz]; either is null when Windows can't say.</summary>
    public static class SysInfo
    {
        [StructLayout(LayoutKind.Explicit)]
        struct PdhValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Double; }   // the union's double is 8-byte aligned

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhValue value);
        const uint FmtDouble = 0x00000200, FmtNoCap100 = 0x00008000;

        static readonly string[][] Counters =
        {
            new[] { "load", @"\Processor Information(_Total)\% Processor Utility" },      // Task Manager's CPU %
            new[] { "load", @"\Processor Information(_Total)\% Processor Time" },         // older Windows
            new[] { "perf", @"\Processor Information(_Total)\% Processor Performance" },  // speed vs. base, turbo included
            new[] { "base", @"\Processor Information(_Total)\Processor Frequency" },      // base speed, MHz
        };
        static readonly object gate = new object();
        static IntPtr query; static Dictionary<string, IntPtr> counters; static DateTime t; static bool failed;

        static double? Read(string key)
        {
            IntPtr h; PdhValue v;
            if (!counters.TryGetValue(key, out h) || PdhGetFormattedCounterValue(h, FmtDouble | FmtNoCap100, IntPtr.Zero, out v) != 0
                || (v.CStatus != 0 && v.CStatus != 1)) return null;
            return v.Double;
        }

        public static double?[] Cpu()
        {
            lock (gate)
            {
                if (failed) return new double?[] { null, null };
                try
                {
                    if (counters == null)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { failed = true; return new double?[] { null, null }; }
                        counters = new Dictionary<string, IntPtr>();
                        foreach (var c in Counters)
                        {
                            IntPtr h;
                            if (!counters.ContainsKey(c[0]) && PdhAddEnglishCounter(query, c[1], IntPtr.Zero, out h) == 0) counters[c[0]] = h;
                        }
                        PdhCollectQueryData(query);
                        t = DateTime.UtcNow;
                    }
                    var wait = 0.5 - (DateTime.UtcNow - t).TotalSeconds;     // rates need a moment between two samples
                    if (wait > 0) Thread.Sleep((int)(wait * 1000));
                    PdhCollectQueryData(query);
                    t = DateTime.UtcNow;
                    double? load = Read("load"), perf = Read("perf"), b = Read("base");
                    return new double?[]
                    {
                        load == null ? (double?)null : Math.Round(Math.Max(0.0, Math.Min(100.0, load.Value)), 1),
                        perf == null || b == null || b.Value == 0 ? (double?)null : Math.Round(b.Value * perf.Value / 100),
                    };
                }
                catch (Exception) { failed = true; return new double?[] { null, null }; }
            }
        }

        [SelfTest]
        public static void CpuCounters()
        {
            var c = Cpu();      // read-only Windows counters, no device involved
            Check.That(c.Length == 2 && (c[0] == null || (c[0] >= 0 && c[0] <= 100)), "System info: CPU load from Windows' counters (" + c[0] + " %, " + c[1] + " MHz)");
        }
    }
}
