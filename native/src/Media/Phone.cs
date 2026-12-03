// Mochi RGB on your phone (Android and iPhone): a small web app served to your home network (Python phone.py and the
// phone parts of service.py).
//
// Off until you switch it on in Settings. Then:
//   * a second web server listens on port 47901 of this PC (the main one stays on this PC only),
//   * a phone pairs once with the 6-digit code shown in Settings and gets its own long random key,
//   * every request after that must carry the key; phones can be removed in Settings at any time.
// A paired phone can change whole-PC and per-device lighting, select an existing cooler screen, and read temperatures
// and a compact diagnostics summary. The companion only exposes the routes and fields listed here.
// Codes: single use, expire after 10 minutes, and 5 wrong tries throw the code away (a new one is made in Settings),
// so a code can't be guessed. Keys are stored only as a SHA-256 hash.
//
//   POST /api/phone {enable?, new_code?, remove?}   /api/state "phone"
// Services.Provide("phone", Phone): Listening (the network listener runs), Enabled (switched on in Settings).
// Uses, through this app's own API handlers (any part may own them): GET /api/quick (or lighting.PhoneQuick() when the
// lighting part offers it), GET /api/diagnostics, GET /api/fxstrips, POST /api/lighting /api/action /api/device
// /api/device-tune /api/screen.
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mochi
{
    public class Phone
    {
        public const int Port = 47901;
        const int CodeLife = 600, MaxTries = 5;
        const string FirewallRule = "Mochi RGB phone control";
        static readonly string[][] Static =     // the only files a phone can load
        {
            new[] { "/", "ui", "phone.html", "text/html; charset=utf-8" },
            new[] { "/phone.html", "ui", "phone.html", "text/html; charset=utf-8" },
            new[] { "/phone.js", "ui", "phone.js", "text/javascript; charset=utf-8" },
            new[] { "/fx.js", "ui", "fx.js", "text/javascript; charset=utf-8" },
            new[] { "/manifest.webmanifest", "ui", "phone.webmanifest", "application/manifest+json" },
            new[] { "/icon-180.png", "assets", "app_180.png", "image/png" },
            new[] { "/icon-192.png", "assets", "app_192.png", "image/png" },
            new[] { "/icon-512.png", "assets", "app_512.png", "image/png" },
        };
        public static readonly string[] LightingKeys = { "effect", "color", "color2", "speed", "brightness", "case_brightness" };
        public static readonly string[] DeviceLookKeys = { "effect", "color", "color2", "speed", "brightness", "stars" };
        static readonly string[] QuickKeys = LightingKeys.Concat(new[] { "power", "dark", "groups", "two_colors", "vendor_eq", "temps", "kraken", "version" }).ToArray();
        static readonly Regex Hex = new Regex(@"^#?[0-9a-fA-F]{6}\z");
        static readonly HashSet<string> Actions = new HashSet<string> { "on", "off", "toggle", "case-up", "case-down", "desk-up", "desk-down",
                                                                         "next-effect", "next-screen", "prev-screen" };
        static readonly RandomNumberGenerator rng = RandomNumberGenerator.Create();

        readonly object gate = new object();
        string code; DateTime codeUntil; int tries;
        TcpListener server;
        readonly Action save;
        Tuple<DateTime, object> networks;

        public Phone(Action save) { this.save = save; }

        public bool Listening { get { return server != null; } }
        public bool Enabled { get { return J.Bool(Store.Get("phone")); } }

        // ------------------------------------------------------------------------------- pairing
        static string HashKey(string key)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant();
        }

        static bool SameText(string a, string b)                // hmac.compare_digest: no early exit
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        static byte[] Random(int n) { var b = new byte[n]; rng.GetBytes(b); return b; }

        static int RandBelow(int n)
        {
            while (true)
            {
                uint x = BitConverter.ToUInt32(Random(4), 0);
                if (x < uint.MaxValue - uint.MaxValue % (uint)n) return (int)(x % (uint)n);      // no bias
            }
        }

        public string NewCode()
        {
            lock (gate)
            {
                code = RandBelow(1000000).ToString("D6");
                codeUntil = DateTime.UtcNow.AddSeconds(CodeLife); tries = 0;
                return code;
            }
        }

        static List<Dictionary<string, object>> Devices() { return J.List(Store.Get("phone_devices")).Select(J.Obj).ToList(); }

        /// <summary>The phone's new key, or null when the code is wrong, used or expired.</summary>
        public string Pair(object codeValue, object name)
        {
            var digits = Convert.ToString(codeValue ?? "").Trim();
            var candidate = digits.Length == 6 && digits.All(c => c >= '0' && c <= '9') ? digits : null;
            lock (gate)
            {
                bool ok = candidate != null && code != null && DateTime.UtcNow < codeUntil && SameText(candidate, code);
                if (!ok)
                {
                    tries++;
                    if (tries >= MaxTries) code = null;      // too many guesses: this code is gone
                    return null;
                }
                code = null;                                 // single use
            }
            var key = Convert.ToBase64String(Random(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');   // token_urlsafe(32)
            var label = (Convert.ToString(name ?? "Phone") ?? "").Trim();
            if (label == "") label = "Phone";
            if (label.Length > 40) label = label.Substring(0, 40);
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            var entry = new Dictionary<string, object>
            {
                { "id", BitConverter.ToString(Random(4)).Replace("-", "").ToLowerInvariant() }, { "name", label },
                { "hash", HashKey(key) }, { "added", now }, { "seen", now },
            };
            lock (gate)
            {
                var list = Devices().Cast<object>().ToList();
                list.Add(entry);
                Store.Set("phone_devices", list);
            }
            save();
            App.Log("phone paired: " + label);
            return key;
        }

        public Dictionary<string, object> CheckKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            var h = HashKey(key);
            foreach (var d in Devices())
            {
                if (SameText(Convert.ToString(MediaUtil.Get(d, "hash")), h))
                {
                    long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    if (now - J.Num(MediaUtil.Get(d, "seen")) > 60) d["seen"] = now;
                    return d;
                }
            }
            return null;
        }

        public void Remove(string id)
        {
            lock (gate) Store.Set("phone_devices", Devices().Where(d => Convert.ToString(MediaUtil.Get(d, "id")) != id).Cast<object>().ToList());
            save();
        }

        /// <summary>This PC's addresses a phone can use: the home network first, then Tailscale (100.x).</summary>
        public static List<string> Addresses()
        {
            var found = new List<string>();
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("192.0.2.1", 9);           // the address of the network the PC uses (no packet is sent)
                    found.Add(((IPEndPoint)s.LocalEndPoint).Address.ToString());
                }
            }
            catch (SocketException) { }
            try
            {
                foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()))
                    if (!found.Contains(ip) && !ip.StartsWith("127.") && !ip.StartsWith("169.254.")) found.Add(ip);
            }
            catch (SocketException) { }
            return found.OrderBy(ip => ip.StartsWith("100.")).ThenBy(ip => ip, StringComparer.Ordinal).ToList();
        }

        /// <summary>'Private' / 'Public' / 'DomainAuthenticated' for the networks this PC is on (phones can only connect over
        /// Private or domain networks). Checked once a minute at most.</summary>
        object NetworkKinds()
        {
            var hit = networks;
            if (hit != null && (DateTime.UtcNow - hit.Item1).TotalSeconds < 60) return hit.Item2;
            var outList = new List<object>();
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT InterfaceAlias, NetworkCategory FROM MSFT_NetConnectionProfile"))
                    foreach (ManagementObject o in q.Get())
                    {
                        int cat = Convert.ToInt32(o["NetworkCategory"]);
                        var names = new[] { "Public", "Private", "DomainAuthenticated" };
                        outList.Add(new Dictionary<string, object> { { "name", o["InterfaceAlias"] }, { "kind", cat >= 0 && cat < 3 ? names[cat] : cat.ToString() } });
                    }
            }
            catch (Exception) { }
            networks = Tuple.Create(DateTime.UtcNow, (object)outList);
            return outList;
        }

        public Dictionary<string, object> Status()
        {
            string live; DateTime until;
            lock (gate) { live = code != null && DateTime.UtcNow < codeUntil ? code : null; until = codeUntil; }
            bool on = Listening;
            return new Dictionary<string, object>
            {
                { "enabled", on }, { "port", Port }, { "addresses", Addresses() }, { "code", live },
                { "code_left", live != null ? Math.Max(0, (int)(until - DateTime.UtcNow).TotalSeconds) : 0 },
                { "devices", Devices().Select(d => new Dictionary<string, object> { { "id", MediaUtil.Get(d, "id") }, { "name", MediaUtil.Get(d, "name") },
                                                                                    { "added", MediaUtil.Get(d, "added") }, { "seen", MediaUtil.Get(d, "seen") } }).ToList() },
                { "networks", on ? NetworkKinds() : new List<object>() },
            };
        }

        // ------------------------------------------------------------------ what a phone may see and send
        static Dictionary<string, object> Only(object data, IEnumerable<string> keys)
        {
            var d = J.Obj(data); var o = new Dictionary<string, object>();
            foreach (var k in keys) if (d.ContainsKey(k)) o[k] = d[k];
            return o;
        }

        static bool IsNumber(object v)
        {
            if (v is int || v is long) return Math.Abs(Convert.ToDouble(v)) <= 10000;
            if (v is decimal || v is double) { double x = Convert.ToDouble(v); return !double.IsNaN(x) && !double.IsInfinity(x) && x >= -10000 && x <= 10000; }
            return false;
        }

        public static Dictionary<string, object> Look(Dictionary<string, object> body, string[] keys, bool inherit)
        {
            var changes = Only(body, keys);
            foreach (var kv in changes)
            {
                if (kv.Value == null && inherit) continue;
                bool valid;
                if (kv.Key == "color" || kv.Key == "color2") valid = kv.Value is string && Hex.IsMatch((string)kv.Value);
                else if (kv.Key == "effect") valid = kv.Value is string && ((string)kv.Value).Length > 0 && ((string)kv.Value).Length <= 128;
                else if (kv.Key == "stars") valid = kv.Value is int || kv.Value is long;
                else valid = IsNumber(kv.Value);
                if (!valid) throw new BadRequest("Choose a valid " + kv.Key.Replace('_', ' ') + ".");
            }
            return changes;
        }

        public static Dictionary<string, object> Quick(Dictionary<string, object> data)
        {
            var result = Only(data, QuickKeys);
            result["screen"] = Only(MediaUtil.Get(data, "screen"), new[] { "mode", "design" });
            result["designs"] = J.List(MediaUtil.Get(data, "designs")).Select(J.Obj).Where(r => Convert.ToString(MediaUtil.Get(r, "id")) != "web")
                                 .Select(r => (object)Only(r, new[] { "id", "name" })).ToList();
            result["devices"] = J.List(MediaUtil.Get(data, "devices")).Select(J.Obj).Select(row =>
            {
                var d = Only(row, new[] { "name", "kind", "on", "stars_max", "detailed" });
                var err = MediaUtil.Get(row, "error");
                d["error"] = err != null && !(err is bool && !(bool)err) && !(err is string && (string)err == "");
                d["tune"] = Only(MediaUtil.Get(row, "tune"), DeviceLookKeys);
                d["look"] = Only(MediaUtil.Get(row, "look"), DeviceLookKeys);
                return (object)d;
            }).ToList();
            return result;
        }

        public static Dictionary<string, object> StatusSummary(Dictionary<string, object> data)
        {
            var r = Only(data, new[] { "status", "checked_at" });
            r["checks"] = J.List(MediaUtil.Get(data, "checks")).Select(i => (object)Only(i, new[] { "label", "status" })).ToList();
            r["devices"] = J.List(MediaUtil.Get(data, "devices")).Select(i => (object)Only(i, new[] { "name", "status" })).ToList();
            return r;
        }

        // ------------------------------------------------- reaching the rest of the app (other parts own these)
        static object CallApi(string method, string path, Dictionary<string, object> body, NameValueCollection query)
        {
            var h = Api.Find(method, path);
            if (h == null) throw new IOException("no " + path);
            var res = h(new Request { Method = method, Path = path, Body = body ?? new Dictionary<string, object>(),
                                      Query = query ?? new NameValueCollection(), Headers = new NameValueCollection() });
            if (res is Reply) throw new IOException(path + " didn't answer with data");
            return res;
        }

        static Dictionary<string, object> QuickData()
        {
            var lighting = Services.Get("lighting");
            if (lighting != null)
            {
                try { return MediaUtil.Plain(lighting.PhoneQuick()); }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }       // that part has no phone view: the tray's one
            }
            return MediaUtil.Plain(CallApi("GET", "/api/quick", null, null));
        }

        // -------------------------------------------------------------------------- the network server
        public void Start()
        {
            lock (gate)
            {
                if (server != null) return;
                var l = new TcpListener(IPAddress.Any, Port);
                l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
                l.Start();
                server = l;
                new Thread(() => AcceptLoop(l)) { IsBackground = true, Name = "phone server" }.Start();
            }
            App.Log("phone control on: port " + Port);
        }

        public void Stop()
        {
            TcpListener l;
            lock (gate) { l = server; server = null; }
            if (l == null) return;
            try { l.Stop(); } catch (Exception) { }
            App.Log("phone control off");
        }

        void AcceptLoop(TcpListener l)
        {
            while (true)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); } catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(_ => { using (c) { try { Serve(c); } catch (Exception) { } } });
            }
        }

        static void Send(Stream s, int status, object body, string type = "application/json")
        {
            var bytes = body as byte[] ?? Encoding.UTF8.GetBytes(Store.Json.Serialize(body));
            var reason = status == 200 ? "OK" : status == 400 ? "Bad Request" : status == 401 ? "Unauthorized" : status == 403 ? "Forbidden"
                       : status == 404 ? "Not Found" : status == 413 ? "Payload Too Large" : "Service Unavailable";
            var head = "HTTP/1.0 " + status + " " + reason + "\r\nServer: MochiRGB\r\nContent-Type: " + type + "\r\nContent-Length: " + bytes.Length
                       + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(bytes, 0, bytes.Length);
        }

        static object Err(string m) { return new Dictionary<string, object> { { "error", m } }; }

        void Serve(TcpClient c)
        {
            c.ReceiveTimeout = 15000; c.SendTimeout = 15000;
            var s = c.GetStream();
            // the request head: at most 16 KB
            var head = new List<byte>();
            while (head.Count < 16384)
            {
                int b = s.ReadByte();
                if (b < 0) return;
                head.Add((byte)b);
                int n = head.Count;
                if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) { Send(s, 400, Err("bad request")); return; }
            string method = first[0], target = first[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int i = line.IndexOf(':');
                if (i > 0) headers[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            int q = target.IndexOf('?');
            string path = q >= 0 ? target.Substring(0, q) : target, query = q >= 0 ? target.Substring(q + 1) : "";
            string auth;
            headers.TryGetValue("Authorization", out auth);
            string key = auth != null && auth.StartsWith("Bearer ") ? auth.Substring(7).Trim() : null;
            if (method == "GET") Get(s, path, query, key);
            else if (method == "POST") Post(s, path, headers, key);
            else Send(s, 404, Err("not found"));
        }

        void Get(Stream s, string path, string query, string key)
        {
            var file = Static.FirstOrDefault(f => f[0] == path);
            if (file != null)
            {
                try { Send(s, 200, File.ReadAllBytes(Path.Combine(App.Here, file[1], file[2])), file[3]); }
                catch (IOException) { Send(s, 404, Err("not found")); }
                return;
            }
            if (path == "/api/quick" || path == "/api/status" || path == "/api/fxstrips")
            {
                if (CheckKey(key) == null) { Send(s, 401, Err("pair this phone first")); return; }
                try
                {
                    if (path == "/api/status") Send(s, 200, StatusSummary(MediaUtil.Plain(CallApi("GET", "/api/diagnostics", null, null))));
                    else if (path == "/api/quick") Send(s, 200, Quick(QuickData()));
                    else
                    {
                        // previews of effects the page has no drawing of
                        var qs = new NameValueCollection();
                        foreach (var part in query.Split('&'))
                        {
                            int eq = part.IndexOf('=');
                            if (eq <= 0) continue;
                            var k = Uri.UnescapeDataString(part.Substring(0, eq).Replace('+', ' '));
                            if (qs[k] == null) qs[k] = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                        }
                        var nq = new NameValueCollection { { "names", qs["names"] ?? "" }, { "n", qs["n"] ?? "14" } };
                        Send(s, 200, CallApi("GET", "/api/fxstrips", null, nq));
                    }
                }
                catch (BadRequest) { Send(s, 400, Err("bad request")); }
                catch (Exception) { Send(s, 503, Err("Mochi RGB could not complete that request.")); }
                return;
            }
            Send(s, 404, Err("not found"));
        }

        void Post(Stream s, string path, Dictionary<string, string> headers, string key)
        {
            Dictionary<string, object> body;
            string lenText;
            headers.TryGetValue("Content-Length", out lenText);
            int n;
            if (!int.TryParse(string.IsNullOrEmpty(lenText) ? "0" : lenText, out n) || n < 0) { Send(s, 400, Err("bad request")); return; }
            if (n > 16384) { Send(s, 413, Err("too large")); return; }
            var raw = new byte[n];
            int got = 0;
            while (got < n) { int r = s.Read(raw, got, n - got); if (r <= 0) break; got += r; }
            try
            {
                var text = Encoding.UTF8.GetString(raw, 0, got).Trim();
                body = Store.Json.DeserializeObject(text == "" ? "{}" : text) as Dictionary<string, object>;
                if (body == null) throw new FormatException();
            }
            catch (Exception) { Send(s, 400, Err("bad request")); return; }
            if (path == "/pair")
            {
                var newKey = Pair(MediaUtil.Get(body, "code") ?? "", MediaUtil.Get(body, "name") ?? "");
                if (newKey == null) Send(s, 403, Err("That code didn't work. Check Settings on the PC for the current code."));
                else Send(s, 200, new Dictionary<string, object> { { "key", newKey } });
                return;
            }
            if (CheckKey(key) == null) { Send(s, 401, Err("pair this phone first")); return; }
            try
            {
                Dictionary<string, object> clean;
                if (path == "/api/lighting") clean = Look(body, LightingKeys, false);
                else if (path == "/api/action")
                {
                    var a = MediaUtil.Get(body, "do") as string;
                    if (a == null || !Actions.Contains(a)) { Send(s, 400, Err("not allowed from a phone")); return; }
                    clean = new Dictionary<string, object> { { "do", a }, { "action", a } };    // "action": the native /api/action reads it
                }
                else if (path == "/api/device" || path == "/api/device-tune")
                {
                    var name = MediaUtil.Get(body, "name") as string;
                    var dev = J.List(MediaUtil.Get(QuickData(), "devices")).Select(J.Obj)
                               .FirstOrDefault(d => name != null && Convert.ToString(MediaUtil.Get(d, "name")) == name);
                    if (dev == null) throw new BadRequest("Select a connected device.");
                    if (path == "/api/device")
                    {
                        if (!(MediaUtil.Get(body, "on") is bool)) throw new BadRequest("Choose on or off.");
                        clean = new Dictionary<string, object> { { "name", name }, { "on", body["on"] } };
                    }
                    else
                    {
                        clean = Look(body, DeviceLookKeys, true);
                        if (clean.Count == 0) throw new BadRequest("Choose a lighting setting to change.");
                        if (clean.ContainsKey("stars"))
                        {
                            var stars = clean["stars"]; int limit = J.Int(MediaUtil.Get(dev, "stars_max"));
                            if (limit == 0 || stars == null || Convert.ToInt64(stars) < 0 || Convert.ToInt64(stars) > limit)
                                throw new BadRequest("Choose a star count for this keyboard.");
                        }
                        clean["name"] = name;
                    }
                }
                else if (path == "/api/screen")
                {
                    var design = MediaUtil.Get(body, "design") as string;
                    if (design == null || design == "web" || !J.List(MediaUtil.Get(QuickData(), "designs")).Select(J.Obj)
                                                                   .Any(d => Convert.ToString(MediaUtil.Get(d, "id")) == design))
                        throw new BadRequest("Choose a cooler screen preset.");
                    clean = new Dictionary<string, object> { { "design", design } };
                }
                else { Send(s, 404, Err("not found")); return; }
                if (path == "/api/action") Api.RunAction((string)clean["do"], new Request { Method = "POST", Path = path, Body = clean,
                                                         Query = new NameValueCollection(), Headers = new NameValueCollection() });
                else CallApi("POST", path, clean, null);
            }
            catch (BadRequest e) { Send(s, 400, Err(e.Message)); return; }
            catch (Exception e)
            {
                App.Log("phone " + path + ": " + (e.InnerException ?? e).Message);
                Send(s, 503, Err("Mochi RGB could not complete that request."));
                return;
            }
            try { Send(s, 200, Quick(QuickData())); }
            catch (Exception) { Send(s, 503, Err("Mochi RGB could not complete that request.")); }
        }

        /// <summary>Windows Firewall: let phones on a private (home) network reach port 47901 of this program. Added only
        /// when you switch phone control on; removed when you switch it off.</summary>
        public static void Firewall(bool on)
        {
            Func<string, Tuple<int, string>> run = args =>
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "advfirewall firewall " + args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    return Tuple.Create(p.HasExited ? p.ExitCode : -1, text);
                }
            };
            try
            {
                run("delete rule name=\"" + FirewallRule + "\"");
                if (on)
                {
                    var exe = Process.GetCurrentProcess().MainModule.FileName;
                    var r = run("add rule name=\"" + FirewallRule + "\" dir=in action=allow protocol=TCP localport=" + Port
                                + " program=\"" + exe + "\" profile=private,domain enable=yes");
                    if (r.Item1 != 0) App.Log("phone firewall rule: " + r.Item2.Trim());
                }
            }
            catch (Exception e) { App.Log("phone firewall rule: " + e.Message); }
        }

        // ---------------------------------------------------------------------------------- checks
        [SelfTest]
        public static void Pairing()
        {
            int saves = 0;
            var p = new Phone(() => saves++);
            var before = Store.Get("phone_devices");
            try
            {
                Store.Set("phone_devices", new List<object>());
                var c = p.NewCode();
                Check.That(c.Length == 6 && c.All(char.IsDigit), "Phone: the code has 6 digits");
                var wrong = c == "000000" ? "111111" : "000000";
                Check.That(p.Pair(wrong, "x") == null && p.Pair("12345", "x") == null && p.Pair(" " + c + "x", "x") == null,
                           "Phone: wrong or malformed codes are refused");
                var key = p.Pair(" " + c + " ", "  My phone  ");
                Check.That(key != null && key.Length == 43 && saves == 1 && p.CheckKey(key) != null && p.CheckKey(key + "x") == null
                           && (string)p.CheckKey(key)["name"] == "My phone" && !Store.Json.Serialize(Store.Get("phone_devices")).Contains(key),
                           "Phone: the right code pairs once; only a hash of the key is kept");
                Check.That(p.Pair(c, "again") == null, "Phone: a code works once");
                c = p.NewCode();
                for (int i = 0; i < 5; i++) p.Pair(c == "000000" ? "111111" : "000000", "x");
                Check.That(p.Pair(c, "x") == null, "Phone: 5 wrong tries throw the code away");
                p.NewCode();
                p.codeUntil = DateTime.UtcNow.AddSeconds(-1);
                Check.That(p.Pair(p.code, "x") == null && p.Status()["code"] == null, "Phone: codes expire");
                p.Remove((string)p.CheckKey(key)["id"]);
                Check.That(p.CheckKey(key) == null, "Phone: a removed phone's key stops working");
                Check.That(Enumerable.Range(0, 200).Select(_ => RandBelow(10)).Distinct().Count() == 10, "Phone: codes use every digit");
            }
            finally { if (before == null) Store.Remove("phone_devices"); else Store.Set("phone_devices", before); }
        }

        [SelfTest]
        public static void PhoneFilters()
        {
            var ok = Look(Store.Json.Deserialize<Dictionary<string, object>>("{\"color\":\"#00ff66\",\"speed\":1.5,\"brightness\":80,\"power\":true}"), LightingKeys, false);
            Check.That(ok.Count == 3 && !ok.ContainsKey("power"), "Phone: lighting changes keep only lighting keys");
            Func<string, bool> refused = json =>
            {
                try { Look(Store.Json.Deserialize<Dictionary<string, object>>(json), DeviceLookKeys, false); return false; }
                catch (BadRequest) { return true; }
            };
            Check.That(refused("{\"color\":\"red\"}") && refused("{\"speed\":true}") && refused("{\"brightness\":20000}")
                       && refused("{\"stars\":2.5}") && refused("{\"effect\":\"\"}") && !refused("{\"stars\":3}"),
                       "Phone: bad values are refused");
            Check.That(Look(Store.Json.Deserialize<Dictionary<string, object>>("{\"color\":null}"), DeviceLookKeys, true).Count == 1,
                       "Phone: null means 'inherit' for a device's own look");
            var quick = Quick(Store.Json.Deserialize<Dictionary<string, object>>(
                "{\"power\":true,\"settings\":{\"a\":1},\"designs\":[{\"id\":\"web\",\"name\":\"W\"},{\"id\":\"duo\",\"name\":\"Duo\",\"page\":\"x\"}]," +
                "\"devices\":[{\"name\":\"K\",\"kind\":\"keyboard\",\"error\":\"lost\",\"tune\":{\"color\":\"#ffffff\",\"zones\":{}},\"secret\":1}]}"));
            var dev = J.Obj(J.List(quick["devices"])[0]);
            Check.That(!quick.ContainsKey("settings") && J.List(quick["designs"]).Count == 1 && J.Obj(J.List(quick["designs"])[0]).Count == 2
                       && J.Bool(dev["error"]) && !dev.ContainsKey("secret") && J.Obj(dev["tune"]).Count == 1,
                       "Phone: a phone only sees the companion's fields");
        }
    }

    public class PhoneModule : IModule
    {
        public int Order { get { return 80; } }
        public static Phone Phone;

        public void Start()
        {
            Phone = new Phone(Store.Save);
            if (J.Bool(Store.Get("phone")))      // phone control was switched on: keep it on after a restart
            {
                try { Phone.Firewall(true); Phone.Start(); }
                catch (Exception e) { App.Log("phone control: " + e.Message); }
            }
            Api.State("phone", () => Phone.Status());
            Api.Post("/api/phone", r =>
            {
                // Only from this PC's own window (the main server listens on this PC only).
                if (r.Has("enable"))
                {
                    bool on = MediaUtil.Truthy(r.Body, "enable");
                    if (on)
                    {
                        Phone.Firewall(true);
                        try { Phone.Start(); }
                        catch (SocketException e) { throw new IOException("Port " + Phone.Port + " is in use by another program (" + e.Message + ")"); }
                        Phone.NewCode();
                    }
                    else { Phone.Stop(); Phone.Firewall(false); }
                    Store.Set("phone", on);
                    Store.Save();
                }
                if (MediaUtil.Truthy(r.Body, "new_code") && Phone.Listening) Phone.NewCode();
                if (MediaUtil.Truthy(r.Body, "remove")) Phone.Remove(Convert.ToString(r.Body["remove"]));
                return Phone.Status();
            });
            Services.Provide("phone", Phone);
        }

        public void Stop() { if (Phone != null) Phone.Stop(); }
    }
}
