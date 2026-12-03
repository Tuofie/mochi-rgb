// Draw web pages (the cooler-screen designs, the Mochi companion page, NZXT CAM web integrations) on the Kraken LCD.
// Ports screen.py, screen_proc.py, screen_framing.py and engine.Capturer.
//
// Exactly as the Python app does it: Microsoft Edge (already installed and signed) renders the page invisibly
// (--headless=new) at 640x640; frames come over Edge's local DevTools connection (a WebSocket on 127.0.0.1); each
// frame is compressed to Q565 inside the page by assets\q565.js. WebView2 can't render without a window, and the
// Python app needed nothing else, so Edge it is. The Python app ran this in its own process only to keep it off
// Python's single interpreter lock; here it is a thread of its own.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Mochi
{
    public static class ScreenFraming
    {
        public const string CompanionUrl = "http://127.0.0.1:8098/";
        // key -> (low, high, default)
        public static readonly string[] Keys = { "zoom", "frame_x", "frame_y" };
        public static readonly Dictionary<string, int[]> Frame = new Dictionary<string, int[]>
        {
            { "zoom", new[] { 100, 300, 100 } }, { "frame_x", new[] { 0, 100, 50 } }, { "frame_y", new[] { 0, 100, 50 } },
        };

        public static string Normalize(string key, object value)
        {
            var r = Frame[key];
            int number;
            if (value is int || value is long) number = Convert.ToInt32(value);
            else if (value is double || value is decimal) number = (int)Convert.ToDouble(value);
            else if (value is string && int.TryParse(((string)value).Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                                                     System.Globalization.CultureInfo.InvariantCulture, out number)) { }
            else throw new BadRequest("Choose a valid picture framing value");
            return Math.Max(r[0], Math.Min(r[1], number)).ToString();
        }

        static Dictionary<string, List<string>> ParseQs(string query)
        {
            var o = new Dictionary<string, List<string>>();
            foreach (var part in (query ?? "").Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                var k = Uri.UnescapeDataString(part.Substring(0, eq).Replace('+', ' '));
                var v = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                if (v == "") continue;                     // parse_qs drops blank values
                if (!o.ContainsKey(k)) o[k] = new List<string>();
                o[k].Add(v);
            }
            return o;
        }

        /// <summary>An address's query (?a=1&b=2) like Python's parse_qs.</summary>
        public static Dictionary<string, List<string>> Query(string url)
        {
            int q = (url ?? "").IndexOf('?');
            if (q < 0) return new Dictionary<string, List<string>>();
            var rest = url.Substring(q + 1);
            int hash = rest.IndexOf('#');
            return ParseQs(hash >= 0 ? rest.Substring(0, hash) : rest);
        }

        /// <summary>Apply framing to the companion's photo layer while leaving the pet and readings in place.</summary>
        public static string CompanionScript(string url)
        {
            if (!(url ?? "").StartsWith("http://127.0.0.1:8098/")) return null;
            var rest = url.Substring("http://127.0.0.1:8098".Length);
            int hash = rest.IndexOf('#');
            if (hash >= 0) rest = rest.Substring(0, hash);
            int q = rest.IndexOf('?');
            var path = q >= 0 ? rest.Substring(0, q) : rest;
            if (path != "/") return null;
            var query = ParseQs(q >= 0 ? rest.Substring(q + 1) : "");
            if (!query.ContainsKey("photo") || !Keys.Any(query.ContainsKey)) return null;
            int[] v = new int[3];
            try
            {
                for (int i = 0; i < 3; i++)
                    v[i] = int.Parse(Normalize(Keys[i], query.ContainsKey(Keys[i]) ? query[Keys[i]][0] : Frame[Keys[i]][2].ToString()));
            }
            catch (BadRequest) { return null; }
            int zoom = v[0], x = v[1], y = v[2];
            var css = string.Format("#photo {{ object-position: {0}% {1}%; transform-origin: {0}% {1}%; transform: scale({2}); }}", x, y, Py.Float(zoom / 100.0));
            return "(() => {\n" +
                   "      if (location.origin !== 'http://127.0.0.1:8098' || location.pathname !== '/') return;\n" +
                   "      const install = () => {\n" +
                   "        if (document.getElementById('mochi-rgb-photo-frame')) return;\n" +
                   "        const style = document.createElement('style');\n" +
                   "        style.id = 'mochi-rgb-photo-frame';\n" +
                   "        style.textContent = " + Store.Json.Serialize(css) + ";\n" +
                   "        document.head.append(style);\n" +
                   "      };\n" +
                   "      if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', install, { once: true });\n" +
                   "      else install();\n" +
                   "    })()";
        }
    }

    /// <summary>Just enough of the Chrome DevTools Protocol to drive Edge on this PC.</summary>
    public class Cdp : IDisposable
    {
        readonly ClientWebSocket ws = new ClientWebSocket();
        int nextId;
        public const int TimeoutMs = 10000;

        public Cdp(string url)
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeoutMs)) ws.ConnectAsync(new Uri(url), cts.Token).Wait();
            }
            catch (Exception e) { throw new IOException("Edge refused the DevTools connection: " + Inner(e).Message); }
        }

        static Exception Inner(Exception e) { var a = e as AggregateException; return a != null && a.InnerException != null ? a.InnerException : e; }

        void Send(string text)
        {
            var data = Encoding.UTF8.GetBytes(text);
            try
            {
                using (var cts = new CancellationTokenSource(TimeoutMs))
                    ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, cts.Token).Wait();
            }
            catch (Exception e) { throw new IOException("Edge closed the connection: " + Inner(e).Message); }
        }

        string Recv()
        {
            var buf = new byte[1 << 16];
            using (var ms = new MemoryStream())
            {
                try
                {
                    using (var cts = new CancellationTokenSource(TimeoutMs))
                        while (true)
                        {
                            var r = ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token).Result;
                            if (r.MessageType == WebSocketMessageType.Close) throw new IOException("Edge closed the connection");
                            ms.Write(buf, 0, r.Count);
                            if (r.EndOfMessage) break;
                        }
                }
                catch (IOException) { throw; }
                catch (Exception e) { throw new IOException("Edge closed the connection: " + Inner(e).Message); }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public Dictionary<string, object> Call(string method, Dictionary<string, object> p = null)
        {
            nextId++;
            Send(Store.Json.Serialize(new Dictionary<string, object> { { "id", nextId }, { "method", method }, { "params", p ?? new Dictionary<string, object>() } }));
            while (true)
            {
                var msg = Store.Json.Deserialize<Dictionary<string, object>>(Recv());
                if (msg != null && msg.ContainsKey("id") && J.Int(msg["id"]) == nextId)
                {
                    if (msg.ContainsKey("error")) throw new IOException(Store.Json.Serialize(msg["error"]));
                    return J.Obj(msg.ContainsKey("result") ? msg["result"] : null);
                }
            }
        }

        public void Dispose()
        {
            try { ws.Abort(); } catch (Exception) { }
            ws.Dispose();
        }
    }

    public class WebRenderer : IDisposable
    {
        public static readonly string[] EdgePaths =
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe"),
        };
        public const int DefaultPort = 9333;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetUserDefaultLocaleName(StringBuilder buf, int n);

        public Cdp Ws;
        int port;
        readonly bool temporaryProfile, direct;
        readonly string profileDir, profile;
        readonly Process proc;
        public readonly int Size;
        bool q565Ready;
        string global;

        /// <summary>Windows' regional format as Edge writes it ('en_AE'), or null.</summary>
        public static string UserLocale()
        {
            var b = new StringBuilder(85);
            try
            {
                if (GetUserDefaultLocaleName(b, 85) == 0) return null;
                var v = b.ToString();
                return v.Replace("-", "").All(char.IsLetterOrDigit) && v.Replace("-", "").Length > 0 ? v.Replace("-", "_") : null;
            }
            catch (Exception) { return null; }
        }

        public static List<string> EdgeArgs(string profile, int port, int size, string locale, string url)
        {
            // --max-old-space-size: the page makes ~1 MB of short-lived data per frame and a hidden browser
            // rarely tidies up on its own (it reached 900 MB); a ceiling makes it clean up as it goes.
            // Edge passes the Windows regional format the same way (--ms-user-locale); one --js-flags
            // replaces the other, so it is kept here (dates and times on the screen stay in your format).
            var flags = "--max-old-space-size=192" + (locale != null ? " --ms-user-locale=" + locale : "");
            return new List<string> { "--headless=new", "--remote-debugging-port=" + port, "--user-data-dir=" + profile,
                                      "--window-size=" + size + "," + size, "--hide-scrollbars", "--mute-audio", "--no-first-run",
                                      "--disable-extensions", "--js-flags=" + flags,
                                      // drawn on the CPU: GPU screenshots stall the graphics card the desktop (and mouse cursor) runs on
                                      "--disable-gpu", url };
        }

        /// <param name="port">0 and profile null: a fresh instance independent of previous LCD pages</param>
        public WebRenderer(string url, int size = 640, int port = DefaultPort, string profile = "renderer")
        {
            var edge = EdgePaths.FirstOrDefault(File.Exists);
            if (edge == null) throw new IOException("Microsoft Edge isn't installed (the cooler screen draws its pages with it)");
            this.port = port;
            temporaryProfile = profile == null;
            profileDir = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "MochiRGB");
            this.profile = Path.Combine(profileDir, profile ?? "lcd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(this.profile);
            var args = EdgeArgs(this.profile, port, size, UserLocale(), url);
            direct = !SysPaths.IsUserAnAdmin();
            ProcessStartInfo psi;
            if (direct) psi = new ProcessStartInfo(edge, Py.CmdLine(args));
            else       // Chrome won't start from an elevated process, so launch it with normal user rights.
                psi = new ProcessStartInfo("runas", Py.CmdLine(new[] { "/trustlevel:0x20000", Py.CmdLine(new[] { edge }.Concat(args)) }));
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            proc = Process.Start(psi);
            for (int i = 0; i < 50 && Ws == null; i++)
            {
                try
                {
                    if (this.port == 0)
                        this.port = int.Parse(File.ReadAllLines(Path.Combine(this.profile, "DevToolsActivePort"))[0].Trim());
                    var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + this.port + "/json");
                    req.Timeout = 1000;
                    string body;
                    using (var resp = req.GetResponse())
                    using (var rd = new StreamReader(resp.GetResponseStream())) body = rd.ReadToEnd();
                    var page = Store.Json.Deserialize<List<object>>(body).Select(J.Obj).First(p => (p.ContainsKey("type") ? p["type"] as string : null) == "page");
                    Ws = new Cdp((string)page["webSocketDebuggerUrl"]);
                }
                catch (Exception) { Thread.Sleep(200); }
            }
            if (Ws == null) { Dispose(); throw new IOException("Edge didn't start"); }
            Ws.Call("Emulation.setDeviceMetricsOverride", new Dictionary<string, object> { { "width", size }, { "height", size }, { "deviceScaleFactor", 1 }, { "mobile", false } });
            var script = ScreenFraming.CompanionScript(url);
            if (script != null)
            {
                Ws.Call("Page.addScriptToEvaluateOnNewDocument", new Dictionary<string, object> { { "source", script } });
                Ws.Call("Runtime.evaluate", new Dictionary<string, object> { { "expression", script } });
            }
            Size = size;
        }

        public void Evaluate(string js) { Ws.Call("Runtime.evaluate", new Dictionary<string, object> { { "expression", js } }); }

        /// <summary>One frame as R,G,B,0 bytes (the Kraken's image format), for the older image-slot mode.</summary>
        public byte[] FrameRgbx()
        {
            var png = Convert.FromBase64String((string)Ws.Call("Page.captureScreenshot", new Dictionary<string, object> { { "format", "png" } })["data"]);
            using (var src = new Bitmap(new MemoryStream(png)))
            using (var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, Size, Size);
                var data = bmp.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var bgra = new byte[Size * Size * 4];
                try { for (int y = 0; y < Size; y++) Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), bgra, y * Size * 4, Size * 4); }
                finally { bmp.UnlockBits(data); }
                return BgraToRgbx(bgra);
            }
        }

        public static byte[] BgraToRgbx(byte[] bgra)
        {
            var o = new byte[bgra.Length];
            for (int i = 0; i < bgra.Length; i += 4) { o[i] = bgra[i + 2]; o[i + 1] = bgra[i + 1]; o[i + 2] = bgra[i]; }
            return o;
        }

        void PrepareQ565()
        {
            Evaluate(File.ReadAllText(Path.Combine(App.Here, "assets", "q565.js"), Encoding.UTF8));
            // A handle to the page's global object: each frame is then handed to the encoder as an argument.
            // Pasting the ~300 KB picture into the code of every call made the page compile (and keep) a new script per frame.
            global = (string)J.Obj(Ws.Call("Runtime.evaluate", new Dictionary<string, object> { { "expression", "globalThis" } })["result"])["objectId"];
            q565Ready = true;
        }

        /// <summary>One 640x640 frame compressed as Q565 (the format NZXT CAM streams), encoded inside the page:
        /// about 170-240 KB instead of 1.6 MB. jpeg: the captured picture (base64), for the live preview.</summary>
        public byte[] FrameQ565(int turns, out string jpeg)
        {
            if (!q565Ready) PrepareQ565();
            // JPEG at high quality: much faster to capture than PNG, and the difference disappears
            // once the frame is reduced to the screen's 16-bit colour.
            jpeg = (string)Ws.Call("Page.captureScreenshot", new Dictionary<string, object> { { "format", "jpeg" }, { "quality", 93 }, { "optimizeForSpeed", true } })["data"];
            Dictionary<string, object> r = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    r = Ws.Call("Runtime.callFunctionOn", new Dictionary<string, object>
                    {
                        { "objectId", global },
                        { "functionDeclaration", "function (b, t) { return Q565.frame(b, 'image/jpeg', t); }" },
                        { "arguments", new object[] { new Dictionary<string, object> { { "value", jpeg } }, new Dictionary<string, object> { { "value", turns & 3 } } } },
                        { "awaitPromise", true }, { "returnByValue", true },
                    });
                    break;
                }
                catch (IOException)
                {
                    if (attempt == 1) throw;
                    PrepareQ565();        // the page reloaded (its old global object is gone)
                }
            }
            if (r.ContainsKey("exceptionDetails"))
            {
                q565Ready = false;       // e.g. the page navigated: load the encoder again next frame
                throw new IOException("Q565 encoding failed in the renderer");
            }
            return Convert.FromBase64String((string)J.Obj(r["result"])["value"]);
        }

        public bool Alive()
        {
            // Launched through runas we hold no handle to Edge; a dead browser shows up as a failed frame.
            if (!direct) return true;
            try { return !proc.HasExited; } catch (Exception) { return false; }
        }

        public void Dispose()
        {
            try
            {
                if (Ws != null)
                {
                    try { Ws.Call("Browser.close"); } catch (IOException) { }
                    Ws.Dispose();
                }
            }
            finally
            {
                if (direct && proc != null)
                {
                    try { if (!proc.HasExited) proc.Kill(); proc.WaitForExit(2000); } catch (Exception) { }
                }
                if (temporaryProfile && string.Equals(Path.GetDirectoryName(Path.GetFullPath(profile)), Path.GetFullPath(profileDir), StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < 3; i++)     // the browser can briefly retain its profile files while exiting
                    {
                        try { if (Directory.Exists(profile)) Directory.Delete(profile, true); break; }
                        catch (IOException) { Thread.Sleep(100); }
                        catch (UnauthorizedAccessException) { Thread.Sleep(100); }
                    }
                }
            }
        }
    }

    /// <summary>Live readings in NZXT CAM's web-integration format (load as 0..1, clocks in MHz).</summary>
    public static class Monitoring
    {
        public static Dictionary<string, object> Data(object liquid)
        {
            var cpu = CpuLoad.Read();
            var g = GpuReadings.Stats();
            Func<double?, object> frac = v => v == null ? null : (object)Math.Round(v.Value / 100, 3);
            return new Dictionary<string, object>
            {
                { "cpus", new[] { new Dictionary<string, object> { { "temperature", CpuTemp.Get() }, { "load", frac(cpu.Item1) }, { "frequency", cpu.Item2 } } } },
                { "gpus", new[] { new Dictionary<string, object> { { "temperature", GpuReadings.Temp() }, { "load", frac(g.Item1) }, { "frequency", g.Item2 } } } },
                { "kraken", new Dictionary<string, object> { { "liquidTemperature", liquid } } },
            };
        }

        /// <summary>engine.inject_temps: the older image-slot mode gives the page temperatures directly.</summary>
        public static void Inject(WebRenderer r, KrakenWorker w)
        {
            var cpu = CpuTemp.Get();
            var data = new Dictionary<string, object>
            {
                { "cpus", cpu != null ? new object[] { new Dictionary<string, object> { { "temperature", cpu } } } : new object[0] },
                { "gpus", new[] { new Dictionary<string, object> { { "temperature", GpuReadings.Temp() } } } },
                { "kraken", new Dictionary<string, object> { { "liquidTemperature", w.Liquid } } },
            };
            r.Evaluate("window.nzxt && window.nzxt.v1 && window.nzxt.v1.onMonitoringDataUpdate(" + Store.Json.Serialize(data) + ")");
        }
    }

    /// <summary>Draws and compresses the screen page non-stop in its own thread (it never waits on the lighting
    /// threads), keeping the newest frame for the Kraken thread to send and for the window's live preview.</summary>
    public class Capturer
    {
        public readonly string Url;
        readonly KrakenWorker w;
        public volatile byte[] Latest;
        public volatile string Preview;        // base64 JPEG
        public volatile int Seq;
        public const double MinFrameS = 1 / 12.0;
        public volatile bool Stop;
        public volatile string Error;
        public readonly List<int> CapMs = new List<int>();
        readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        readonly Thread thread;

        public Capturer(string url, KrakenWorker worker)
        {
            Url = url; w = worker;
            thread = new Thread(Run) { IsBackground = true, Name = "cooler screen" };
            thread.SetApartmentState(ApartmentState.STA);       // WPF draws the native screens
        }

        public const double NativeFrameS = 1 / 20.0;

        /// <summary>The Mochi companion drawn by Mochi itself (PetScreen): no browser at all.</summary>
        [StructLayout(LayoutKind.Sequential)] struct PowerThrottling { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool SetThreadInformation(IntPtr thread, int infoClass, ref PowerThrottling info, int size);

        void RunNative()
        {
            INativeScreen pet = null;
            try
            {
                // Windows runs a windowless app's threads as EcoQoS (efficiency cores on hybrid CPUs): ~3x slower
                // drawing here, so this one thread opts out (ThreadPowerThrottling, execution speed not throttled).
                var pt = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = 0 };
                SetThreadInformation(GetCurrentThread(), 3, ref pt, Marshal.SizeOf(pt));
                pet = DesignScreen.Create(Url);
                Dictionary<string, object> data = null;
                new Thread(() =>
                {
                    while (Running)
                    {
                        try { data = Monitoring.Data(w.Liquid); } catch (Exception) { }
                        Thread.Sleep(1500);
                    }
                }) { IsBackground = true, Name = "cooler screen readings" }.Start();
                double last = Mono.Now, nextPreview = 0, drawS = 0, encodeS = 0;
                while (Running)
                {
                    var d = data; data = null;
                    if (d != null) pet.Readings(d);
                    double now = Mono.Now;
                    var px = pet.Render(now);
                    double drawn = Mono.Now;
                    Latest = Q565.Encode(px, DesignScreen.S, DesignScreen.S);
                    drawS += drawn - now; encodeS += Mono.Now - drawn;
                    if (now >= nextPreview) { Preview = pet.Jpeg(); nextPreview = now + .5; }
                    Seq++;
                    if (Seq % 600 == 0)
                    {
                        if (Seq % 12000 == 0 || Seq == 600) App.Log(string.Format("screen (native): render {0:0.0} ms, encode {1:0.0} ms", drawS / .6, encodeS / .6));
                        drawS = encodeS = 0;
                    }
                    var spare = NativeFrameS - (Mono.Now - last);
                    if (spare > 0) Thread.Sleep((int)(spare * 1000));
                    var after = Mono.Now;
                    lock (CapMs)
                    {
                        CapMs.Add((int)((after - last) * 1000));
                        if (CapMs.Count > 200) CapMs.RemoveRange(0, 100);
                    }
                    last = after;
                }
            }
            catch (Exception e) { if (Running) { Error = Py.ErrorName(e) + ": " + e.Message; App.Log("screen (native): " + e); } }
            finally
            {
                if (pet != null) pet.Dispose();
                if (Running && Error == null) Error = "OSError: screen drawing ended";
            }
        }

        public void Start() { thread.Start(); }

        public void StopAndJoin(int ms) { Stop = true; thread.Join(ms); }

        bool Running { get { return !Stop && !w.StopFlag; } }

        void Temps()
        {
            while (Running)
            {
                try { pending.Enqueue(Store.Json.Serialize(Monitoring.Data(w.Liquid))); }
                catch (Exception) { break; }
                Thread.Sleep(1500);
            }
        }

        /// <summary>The sound visualizer: what the PC plays, about 15 times a second (only while it shows).
        /// Uses the "audio" part's shared loopback (Acquire / Samples / Release), if it is there.</summary>
        void Audio()
        {
            dynamic lb = Services.Get("audio");
            if (lb == null) return;
            try
            {
                lb.Acquire();
                try
                {
                    while (Running)
                    {
                        object s = lb.Samples();
                        if (s != null) pending.Enqueue(Store.Json.Serialize(new Dictionary<string, object> { { "audio", s } }));
                        Thread.Sleep(66);
                    }
                }
                finally { lb.Release(); }
            }
            catch (Exception e) { App.Log("screen sound: " + e.Message); }
        }

        void Run()
        {
            if (DesignScreen.Native(Url)) { RunNative(); return; }
            WebRenderer r = null;
            try
            {
                r = new WebRenderer(Url, 640, 0, null);
                new Thread(Temps) { IsBackground = true }.Start();
                if (Url.Contains("audio.html")) new Thread(Audio) { IsBackground = true }.Start();
                Thread.Sleep(1000);
                var last = Mono.Now;
                while (Running)
                {
                    var lines = new List<string>();
                    string line;
                    while (pending.TryDequeue(out line)) lines.Add(line);
                    // Sound updates arrive faster than frames: only the newest one is worth drawing.
                    int newestSound = lines.FindLastIndex(l => l.StartsWith("{\"audio\""));
                    for (int i = 0; i < lines.Count; i++)
                    {
                        if (lines[i].StartsWith("{\"audio\"") && i != newestSound) continue;
                        r.Evaluate("window.nzxt && window.nzxt.v1 && window.nzxt.v1.onMonitoringDataUpdate(" + lines[i] + ")");
                    }
                    string jpeg;
                    var q = r.FrameQ565(0, out jpeg);
                    if (!Running) break;
                    Latest = q; Preview = jpeg;
                    Seq++;
                    var spare = MinFrameS - (Mono.Now - last);        // at most ~12 fps: smooth for the pet, light on CPU and USB
                    if (spare > 0) Thread.Sleep((int)(spare * 1000));
                    var now = Mono.Now;
                    lock (CapMs)
                    {
                        CapMs.Add((int)((now - last) * 1000));
                        if (CapMs.Count > 200) CapMs.RemoveRange(0, 100);
                    }
                    last = now;
                }
            }
            catch (Exception e) { if (Running) Error = Py.ErrorName(e) + ": " + e.Message; }
            finally
            {
                if (r != null) try { r.Dispose(); } catch (Exception) { }
                if (Running && Error == null) Error = "OSError: screen process ended";
            }
        }
    }

    public static class ScreenTests
    {
        [SelfTest]
        public static void Framing()
        {
            Check.That(ScreenFraming.Normalize("zoom", "450") == "300" && ScreenFraming.Normalize("frame_x", -9) == "0"
                       && ScreenFraming.Normalize("frame_y", " 70 ") == "70", "Screen: framing values kept in range");
            bool bad = false; try { ScreenFraming.Normalize("zoom", "invalid"); } catch (BadRequest) { bad = true; }
            Check.That(bad, "Screen: framing refuses non-numbers");
            var script = ScreenFraming.CompanionScript("http://127.0.0.1:8098/?photo=http%3A%2F%2F127.0.0.1%3A47900%2Fmedia%2Fa.png&zoom=160&frame_x=30&frame_y=60");
            Check.That(script != null && script.Contains("#photo") && script.Contains("transform: scale(1.6)") && script.Contains("object-position: 30% 60%"),
                       "Screen: companion photo framing script");
            Check.That(ScreenFraming.CompanionScript("http://127.0.0.1:47900/screens/media.html?bg=a&zoom=160") == null
                       && ScreenFraming.CompanionScript("https://example.com/?photo=a&zoom=200") == null
                       && ScreenFraming.CompanionScript("http://127.0.0.1:8098/?photo=a") == null, "Screen: framing script only for the companion's photo");
            var z = ScreenFraming.CompanionScript("http://127.0.0.1:8098/?photo=a&zoom=100");
            Check.That(z.Contains("scale(1.0)") && z.Contains("50% 50%"), "Screen: framing defaults like Python");
        }

        [SelfTest]
        public static void Renderer()
        {
            var a = WebRenderer.EdgeArgs(@"C:\p", 0, 640, "en_AE", "http://x/");
            Check.That(a[0] == "--headless=new" && a[1] == "--remote-debugging-port=0" && a.Contains("--window-size=640,640") && a.Contains("--disable-gpu")
                       && a[8] == "--js-flags=--max-old-space-size=192 --ms-user-locale=en_AE" && a.Last() == "http://x/",
                       "Screen: hidden Edge started with the Python app's switches");
            Check.That(Py.CmdLine(new[] { "/trustlevel:0x20000", Py.CmdLine(new[] { "C:\\e dge.exe", "--js-flags=a b" }) })
                       == "/trustlevel:0x20000 \"\\\"C:\\e dge.exe\\\" \\\"--js-flags=a b\\\"\"", "Screen: elevated start goes through runas with normal rights");
            var px = WebRenderer.BgraToRgbx(new byte[] { 1, 2, 3, 255, 9, 8, 7, 255 });
            Check.That(px.SequenceEqual(new byte[] { 3, 2, 1, 0, 7, 8, 9, 0 }), "Screen: image-slot frames are R,G,B,0");
        }
    }
}
