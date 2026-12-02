// Mochi RGB, native: one Windows program (tray icon, lighting engine, Hypershift, local API) built from
// C# that Windows itself ships, so it needs nothing installed. Being ported from the Python service step by step.
//
//   MochiRGB.exe              run (tray icon)
//   MochiRGB.exe --selftest   check packet layouts and Hypershift logic, no hardware touched
//   MochiRGB.exe --list       list every HID device (read-only)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Mochi RGB")]
[assembly: AssemblyProduct("Mochi RGB")]
[assembly: AssemblyVersion("3.0.0.0")]

namespace Mochi
{
    public class Settings
    {
        public string Effect = "Static", Color = "#00FF66";
        public int Brightness = 100;
        public double Speed = 1.0;
        public HypershiftConfig Hypershift = new HypershiftConfig();
    }

    public static class App
    {
        public const string Version = "3.0.0-preview";
        // shortcut: the Python service still owns 47900; the native one moves there when the port is complete.
        public const int Port = 47910;
        public static readonly string Data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mochi RGB");
        static readonly string SettingsFile = Path.Combine(Data, "native-settings.json");
        static readonly object logLock = new object();
        public static Settings S = new Settings();
        public static Engine Engine;
        public static Hypershift Hyper;
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static void Log(string msg)
        {
            lock (logLock)
            {
                try
                {
                    Directory.CreateDirectory(Data);
                    File.AppendAllText(Path.Combine(Data, "native.log"),
                                       DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine);
                }
                catch (IOException) { }
            }
        }

        static void Load()
        {
            try { if (File.Exists(SettingsFile)) S = Json.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? S; }
            catch (Exception e) { Log("settings unreadable, using defaults: " + e.Message); }
            if (S.Hypershift == null) S.Hypershift = new HypershiftConfig();
        }

        public static void Save()
        {
            Directory.CreateDirectory(Data);
            var tmp = SettingsFile + ".tmp";               // write-then-swap: a crash never leaves half a file
            File.WriteAllText(tmp, Json.Serialize(S));
            if (File.Exists(SettingsFile)) File.Replace(tmp, SettingsFile, null); else File.Move(tmp, SettingsFile);
        }

        public static void ApplyLook()
        {
            Engine.Look = new Look { Effect = S.Effect, Color = Rgb.Parse(S.Color), Brightness = S.Brightness, Speed = S.Speed };
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Contains("--selftest") || args.Contains("--list")) AttachConsole(-1);   // print to the caller's console
            if (args.Contains("--selftest")) return Tests.Run();
            if (args.Contains("--list"))
            {
                foreach (var i in Hid.Enumerate().OrderBy(i => i.Vid).ThenBy(i => i.Pid)) Console.WriteLine(i);
                return 0;
            }
            bool first;
            using (new Mutex(true, "Global\\MochiRGB.Native", out first))
            {
                if (!first) return 0;                  // already running: one Mochi only
                Load();
                Log("Mochi RGB " + Version + " starting");
                Engine = new Engine(Log);
                ApplyLook();
                if (!args.Contains("--no-lights")) Engine.Start();
                Hyper = new Hypershift(S.Hypershift, Log);
                var server = new Server(Port, Log);
                server.Start();
                Application.EnableVisualStyles();
                using (var tray = Tray())
                {
                    Application.Run();
                    tray.Visible = false;
                }
                Hyper.Dispose();
                server.Stop();
                Engine.Stop();
                Log("Mochi RGB stopped (quit from the tray)");
            }
            return 0;
        }

        static NotifyIcon Tray()
        {
            var ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mochi.ico");
            var tray = new NotifyIcon
            {
                Icon = File.Exists(ico) ? new Icon(ico) : SystemIcons.Application,
                Text = "Mochi RGB", Visible = true, ContextMenuStrip = new ContextMenuStrip(),
            };
            var menu = tray.ContextMenuStrip.Items;
            foreach (var fx in Look.Effects)
            {
                var name = fx;
                menu.Add(name, null, (s, e) => { S.Effect = name; ApplyLook(); Save(); });
            }
            menu.Add(new ToolStripSeparator());
            menu.Add("Quit Mochi RGB", null, (s, e) => Application.ExitThread());
            return tray;
        }
    }

    /// <summary>The local API (this PC only). Changes need the X-Mochi header, which websites can't send.</summary>
    public class Server
    {
        readonly HttpListener http = new HttpListener();
        readonly Action<string> log;
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public Server(int port, Action<string> log)
        {
            this.log = log;
            http.Prefixes.Add("http://localhost:" + port + "/");
        }

        public void Start()
        {
            http.Start();
            new Thread(() =>
            {
                while (http.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = http.GetContext(); } catch (Exception) { return; }
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                }
            }) { IsBackground = true, Name = "api" }.Start();
        }

        public void Stop() { try { http.Stop(); } catch (Exception) { } }

        void Send(HttpListenerContext ctx, int status, object body)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(body));
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        void Handle(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;
                var host = (req.Headers["Host"] ?? "").Split(':')[0];
                if (host != "localhost" && host != "127.0.0.1") { Send(ctx, 403, new { error = "forbidden" }); return; }
                if (req.HttpMethod == "POST" && req.Headers["X-Mochi"] != "1") { Send(ctx, 403, new { error = "forbidden" }); return; }
                var body = new Dictionary<string, object>();
                if (req.HttpMethod == "POST")
                {
                    if (req.ContentLength64 > 65536) { Send(ctx, 413, new { error = "too large" }); return; }
                    using (var r = new StreamReader(req.InputStream, Encoding.UTF8))
                        body = Json.Deserialize<Dictionary<string, object>>(r.ReadToEnd()) ?? body;
                }
                Send(ctx, 200, Route(req.HttpMethod, req.Url.AbsolutePath, body));
            }
            catch (ArgumentException e) { Send(ctx, 400, new { error = e.Message }); }
            catch (FormatException e) { Send(ctx, 400, new { error = e.Message }); }
            catch (Exception e) { log("api: " + e); Send(ctx, 500, new { error = e.Message }); }
        }

        object Route(string method, string path, Dictionary<string, object> b)
        {
            var s = App.S;
            switch (method + " " + path)
            {
                case "GET /api/health":
                    return new { ok = true, version = App.Version, pid = System.Diagnostics.Process.GetCurrentProcess().Id };
                case "GET /api/devices":
                    return App.Engine.Lights.Select(l => new
                    {
                        name = l.Name, kind = l.Kind, leds = l.Leds,
                        zones = l.Zones.Select(z => new { name = z.Name, start = z.Start, count = z.Count }),
                    });
                case "GET /api/look":
                    return new { effect = s.Effect, color = s.Color, brightness = s.Brightness, speed = s.Speed, effects = Look.Effects };
                case "POST /api/look":
                    if (b.ContainsKey("effect"))
                    {
                        var fx = Convert.ToString(b["effect"]);
                        if (!Look.Effects.Contains(fx)) throw new ArgumentException("unknown effect " + fx);
                        s.Effect = fx;
                    }
                    if (b.ContainsKey("color")) s.Color = Rgb.Parse(Convert.ToString(b["color"])).ToString();
                    if (b.ContainsKey("brightness")) s.Brightness = Math.Max(0, Math.Min(100, Convert.ToInt32(b["brightness"])));
                    if (b.ContainsKey("speed")) s.Speed = Math.Max(0.1, Math.Min(5, Convert.ToDouble(b["speed"])));
                    App.ApplyLook();
                    App.Save();
                    return Route("GET", "/api/look", null);
                case "GET /api/hypershift":
                    return s.Hypershift;
                case "POST /api/hypershift":
                    var cfg = Json.ConvertToType<HypershiftConfig>(b);
                    var buttons = new[] { "Right", "Middle", "Back", "Forward" };
                    if (!buttons.Contains(cfg.ShiftButton))       // never Left: you'd lose your main click
                        throw new ArgumentException("the shift button must be Right, Middle, Back or Forward");
                    foreach (var a in (cfg.Normal ?? new Dictionary<string, string>()).Values
                                      .Concat((cfg.Shifted ?? new Dictionary<string, string>()).Values))
                        Validate(a);
                    s.Hypershift = cfg;
                    App.Hyper.Logic.Config = cfg;
                    App.Save();
                    return cfg;
                default:
                    throw new ArgumentException("unknown endpoint " + path);
            }
        }

        static void Validate(string action)
        {
            if (string.IsNullOrEmpty(action) || action == "none" || action.StartsWith("text:") || action.StartsWith("run:")) return;
            if (action.StartsWith("keys:") || action.StartsWith("media:")) { Actions.ParseKeys(action.Substring(action.IndexOf(':') + 1)); return; }
            throw new ArgumentException("unknown action " + action);
        }
    }
}
