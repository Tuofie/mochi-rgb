// The desk lamps around the PC follow Mochi's dimming (screens off / PC locked): a ColoLight on the home Wi-Fi (its
// local UDP control, port 8900) and a Nanoleaf Essentials strip through Glass Home's Bluetooth bridge
// (http://127.0.0.1:52817; Bluetooth allows one owner, so Mochi asks the bridge instead of taking the strip).
// A lamp that is off stays off; a lamp Mochi dimmed gets its own brightness back. Missing lamps are skipped quietly.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Mochi
{
    public class RoomLightsModule : IModule
    {
        public int Order { get { return 52; } }
        public void Start() { RoomLights.Enabled = !App.NoLights; }
        public void Stop() { }
    }

    public static class RoomLights
    {
        public static volatile bool Enabled;      // off in self-tests and --no-lights: never touch real lamps there
        static volatile bool want;
        static readonly object gate = new object();
        static readonly Dictionary<string, int> saved = new Dictionary<string, int>();   // lamp -> brightness before dimming
        static List<string> coloIps;
        const string Bridge = "http://127.0.0.1:52817";

        /// <summary>Called on every system event; does the slow network work off the caller's thread.</summary>
        public static void Follow(bool dim)
        {
            if (!Enabled) return;
            want = dim;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (gate)
                {
                    bool d = want;     // a quick lock/unlock only applies the latest state
                    try { Colo(d); } catch (Exception e) { App.Log("room lights: ColoLight: " + e.Message); }
                    try { Nanoleaf(d); } catch (Exception e) { App.Log("room lights: Nanoleaf: " + e.Message); }
                }
            });
        }

        public static int Dimmed(int brightness) { return Math.Max(1, (int)Math.Round(brightness * LightingEngine.DimLevel)); }

        // ------------------------------------------------------------------------------ ColoLight (UDP 8900)
        static byte counter = 1;
        static byte[] Frame(byte[] body)
        {
            var payload = new byte[16].Concat(new[] { counter }).Concat(new byte[9]).Concat(body).ToArray();
            counter = (byte)(counter == 1 ? 2 : 1);
            return Encoding.ASCII.GetBytes("SZ00").Concat(new byte[5]).Concat(new[] { (byte)payload.Length }).Concat(payload).ToArray();
        }

        static byte[] Send(string ip, byte[] body, bool reply)
        {
            using (var u = new UdpClient())
            {
                u.Client.ReceiveTimeout = 1500;
                var f = Frame(body);
                u.Send(f, f.Length, ip, 8900);
                if (!reply) return null;
                var ep = new IPEndPoint(IPAddress.Any, 0);
                try { return u.Receive(ref ep); } catch (SocketException) { return null; }
            }
        }

        static void Colo(bool dim)
        {
            if (!dim && !saved.Keys.Any(k => k.StartsWith("colo "))) return;
            if (coloIps == null || coloIps.Count == 0)
            {
                dynamic net = Services.Get("netlights");
                if (net == null) return;
                coloIps = ((List<Dictionary<string, object>>)net.Discover())
                    .Where(l => (l.ContainsKey("brand") ? l["brand"] as string : "") == "ColoLight").Select(l => (string)l["ip"]).ToList();
            }
            foreach (var ip in coloIps)
            {
                var key = "colo " + ip;
                if (dim == saved.ContainsKey(key)) continue;                     // already where it should be
                var r = Send(ip, new byte[] { 3, 2, 1, 1 }, true);              // "what's your state?"
                if (r == null || r.Length < 56 || r[36] != 0x83) continue;
                bool on = r[40] == 0xCF && r[41] <= 100;
                if (dim)
                {
                    if (!on) continue;                                           // an off lamp stays off
                    saved[key] = r[41];
                    Send(ip, new byte[] { 4, 1, 3, 1, 0xCF, (byte)Dimmed(r[41]) }, false);
                }
                else
                {
                    // switched off meanwhile: leave it off. Above 90% this lamp can drop off Wi-Fi (Glass Home's limit)
                    if (on) Send(ip, new byte[] { 4, 1, 3, 1, 0xCF, (byte)Math.Max(1, Math.Min(90, saved[key])) }, false);
                    saved.Remove(key);
                }
            }
        }

        // ------------------------------------------------------------------------- Nanoleaf (Glass Home bridge)
        static Dictionary<string, object> Bridged(string path, string body)
        {
            var req = (HttpWebRequest)WebRequest.Create(Bridge + path);
            req.Timeout = req.ReadWriteTimeout = 8000;
            req.Proxy = null;
            if (body != null)
            {
                req.Method = "POST"; req.ContentType = "application/json";
                var b = Encoding.UTF8.GetBytes(body);
                using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            }
            try
            {
                using (var resp = req.GetResponse())
                using (var rd = new System.IO.StreamReader(resp.GetResponseStream()))
                    return J.Obj(Store.Json.Deserialize<Dictionary<string, object>>(rd.ReadToEnd()));
            }
            catch (WebException) { return null; }       // Glass Home's bridge isn't running: nothing to dim
        }

        static void Nanoleaf(bool dim)
        {
            const string key = "nanoleaf";
            if (dim)
            {
                var st = Bridged("/state", null);
                if (st == null || !J.Bool(Get(st, "connected")) || !J.Bool(Get(st, "on")) || saved.ContainsKey(key)) return;
                int b = J.Int(Get(st, "brightness"));
                if (b <= 0) return;
                saved[key] = b;
                Bridged("/set", "{\"brightness\":" + Dimmed(b) + "}");
            }
            else if (saved.ContainsKey(key))
            {
                var st = Bridged("/state", null);
                if (st == null || !J.Bool(Get(st, "connected"))) return;            // try again on the next event
                if (!J.Bool(Get(st, "on")) || Bridged("/set", "{\"brightness\":" + saved[key] + "}") != null) saved.Remove(key);
            }
        }

        static object Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v : null; }

        [SelfTest]
        public static void Dimming()
        {
            Check.That(Dimmed(100) == 15 && Dimmed(40) == 6 && Dimmed(3) == 1 && Dimmed(0) == 1, "Room lights: dim to 15%, never fully off");
            Check.That(!Enabled, "Room lights: self-tests never touch the real lamps");
        }
    }
}
