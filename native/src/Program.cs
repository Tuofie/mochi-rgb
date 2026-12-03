// Mochi RGB, native: one Windows program built from the C# that Windows itself ships, so it needs nothing
// installed. Every part of the app is an IModule (found automatically) that registers its own API routes.
//
//   MochiRGB.exe                       run (tray icon, window on demand)
//   MochiRGB.exe --selftest            every [SelfTest] check, no hardware touched
//   MochiRGB.exe --list                every HID device (read-only)
//   options: --port N (default 47900)  --data DIR (default .\data)  --no-lights (never talk to devices)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Mochi RGB")]
[assembly: AssemblyProduct("Mochi RGB")]
[assembly: AssemblyVersion("3.0.0.0")]

namespace Mochi
{
    public static class App
    {
        public const string Version = "3.0.2";
        public static int Port = 47900;
        public static string Here = AppDomain.CurrentDomain.BaseDirectory;
        public static string Data = Path.Combine(Here, "data");
        /// <summary>--no-lights: the app runs, but no module may send anything to a device.</summary>
        public static bool NoLights;
        public static string[] Args = new string[0];
        public static readonly ManualResetEvent Stopping = new ManualResetEvent(false);
        static readonly object logLock = new object();
        static SynchronizationContext ui;

        public static void Log(string msg)
        {
            lock (logLock)
            {
                try
                {
                    Directory.CreateDirectory(Data);
                    var file = Path.Combine(Data, "service.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 2000000) { File.Copy(file, file + ".1", true); File.WriteAllText(file, ""); }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine);
                }
                catch (Exception) { }           // logging must never stop the app
            }
        }

        [SelfTest]
        public static void LogAfterRotation()
        {
            var keep = Data;
            Data = Path.Combine(Path.GetTempPath(), "mochi-logtest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Data);
                File.WriteAllText(Path.Combine(Data, "service.log.1"), "old");
                Log("hello");
                Check.That(File.Exists(Path.Combine(Data, "service.log")), "Log: writes even when only the rotated log exists");
            }
            finally { try { Directory.Delete(Data, true); } catch (Exception) { } Data = keep; }
        }

        /// <summary>Quit cleanly from any thread (tray, window, API).</summary>
        public static void Quit(string why)
        {
            Log("quit requested: " + why);
            Stopping.Set();
            if (ui != null) ui.Post(_ => Application.ExitThread(), null);
        }

        /// <summary>Run on the UI thread (windows, tray, hooks).</summary>
        public static void OnUi(Action a) { if (ui != null) ui.Post(_ => a(), null); else a(); }

        static string Arg(string name)
        {
            int i = Array.IndexOf(Args, name);
            return i >= 0 && i + 1 < Args.Length ? Args[i + 1] : null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            Args = args;
            if (Arg("--port") != null) Port = int.Parse(Arg("--port"));
            if (Arg("--data") != null) Data = Path.GetFullPath(Arg("--data"));
            NoLights = args.Contains("--no-lights");
            if (args.Contains("--selftest") || args.Contains("--list")) AttachConsole(-1);   // print to the caller's console
            if (args.Contains("--selftest")) return SelfTests();
            if (args.Contains("--list"))
            {
                foreach (var i in Hid.Enumerate().OrderBy(i => i.Vid).ThenBy(i => i.Pid)) Console.WriteLine(i);
                return 0;
            }
            if (Arg("--action") != null)
            {
                // Start menu / Stream Dock: start Mochi first if it isn't running (Shell\Startup.cs, found by name
                // so this file still builds with only some parts).
                var startup = Type.GetType("Mochi.Startup");
                var ensure = startup == null ? null : startup.GetMethod("EnsureRunning");
                if (ensure != null)
                {
                    try { ensure.Invoke(null, new object[] { System.Reflection.Assembly.GetExecutingAssembly().Location, Port, 30 }); }
                    catch (Exception e) { Log("--action: couldn't start Mochi: " + (e.InnerException ?? e).Message); }
                }
                return Remote(Arg("--action"));
            }
            bool first;
            using (new Mutex(true, "Global\\MochiRGB.Native." + Port, out first))
            {
                if (!first) { Remote("open"); return 0; }             // already running: show its window instead
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                ui = SynchronizationContext.Current;
                Store.Load();
                Log("service starting (admin=" + new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) + ") pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                    + " version=" + Version + " port=" + Port + (NoLights ? " no-lights" : ""));
                Log(string.Format("service starting (native) pid={0} version={1} root={2} port={3}",
                                  System.Diagnostics.Process.GetCurrentProcess().Id, Version, Here, Port));
                var server = new Server(Port);
                try { server.Start(); }
                catch (HttpListenerException e) { Log("cannot listen on port " + Port + ": " + e.Message); return 1; }
                try
                {
                    Modules.StartAll();
                    Application.Run();
                }
                catch (Exception e) { Log("service crashed:\n" + e); throw; }
                finally
                {
                    Stopping.Set();
                    Modules.StopAll();
                    server.Stop();
                    Log("service stopped");
                    // Everything is handed back and saved. Leftovers (a device read still pending, a browser view) once kept
                    // the process alive for over 45 s, so Setup gave up on an upgrade: end now.
                    System.Diagnostics.Process.GetCurrentProcess().Kill();
                }
            }
            return 0;
        }

        /// <summary>MochiRGB.exe --action next-headset: ask the running app (Stream Dock buttons, shortcuts).</summary>
        static int Remote(string action)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + "/api/action");
                req.Method = "POST"; req.ContentType = "application/json"; req.Headers["X-Mochi"] = "1"; req.Timeout = 5000;
                var body = Encoding.UTF8.GetBytes(Store.Json.Serialize(new Dictionary<string, object> { { "action", action } }));
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using (req.GetResponse()) { }
                return 0;
            }
            catch (WebException) { return 1; }
        }

        static int SelfTests()
        {
            foreach (var t in Modules.SelfTests())
            {
                try { t.Invoke(null, null); }
                catch (Exception e) { Check.That(false, t.DeclaringType.Name + "." + t.Name + " crashed: " + (e.InnerException ?? e).Message); }
            }
            Console.WriteLine(Check.Failed == 0 ? "all checks passed" : Check.Failed + " failed");
            return Check.Failed == 0 ? 0 : 1;
        }
    }

    /// <summary>The local API and the window's pages, for this PC only. Changes need the X-Mochi header,
    /// which websites can't send without a preflight that is never allowed.</summary>
    public class Server
    {
        HttpListener http = new HttpListener();
        readonly int port;
        static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".html", "text/html; charset=utf-8" }, { ".js", "text/javascript; charset=utf-8" }, { ".css", "text/css; charset=utf-8" },
            { ".png", "image/png" }, { ".jpg", "image/jpeg" }, { ".jpeg", "image/jpeg" }, { ".gif", "image/gif" },
            { ".webp", "image/webp" }, { ".svg", "image/svg+xml" }, { ".ico", "image/x-icon" }, { ".json", "application/json" },
            { ".webmanifest", "application/manifest+json" }, { ".mp4", "video/mp4" }, { ".webm", "video/webm" },
        };

        public Server(int port) { this.port = port; }

        public void Start()
        {
            http.Prefixes.Add("http://127.0.0.1:" + port + "/");
            http.Prefixes.Add("http://localhost:" + port + "/");
            try { http.Start(); }
            catch (HttpListenerException)
            {
                // Without administrator rights Windows only lets a program listen on "localhost".
                http = new HttpListener();
                http.Prefixes.Add("http://localhost:" + port + "/");
                http.Start();
            }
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

        public void Stop() { try { http.Close(); } catch (Exception) { } }      // Close, not Stop: frees the port at once

        public static void SendJson(HttpListenerContext ctx, int status, object body)
        {
            Send(ctx, status, "application/json", Encoding.UTF8.GetBytes(Store.Json.Serialize(body)), null);
        }

        public static void Send(HttpListenerContext ctx, int status, string type, byte[] bytes, Dictionary<string, string> headers)
        {
            try
            {
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = type;
                ctx.Response.Headers["Cache-Control"] = "no-store";
                if (headers != null) foreach (var h in headers) ctx.Response.Headers[h.Key] = h.Value;
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
            catch (Exception) { }          // the window went away mid-answer
        }

        void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var path = req.Url.AbsolutePath;
            try
            {
                var host = (req.Headers["Host"] ?? "").Split(':')[0];
                if (host != "localhost" && host != "127.0.0.1") { SendJson(ctx, 403, new { error = "forbidden" }); return; }
                if (req.HttpMethod == "POST" && req.Headers["X-Mochi"] != "1") { SendJson(ctx, 403, new { error = "forbidden" }); return; }
                var handler = Api.Find(req.HttpMethod, path);
                if (handler == null && req.HttpMethod == "GET" && !path.StartsWith("/api/")) { StaticFile(ctx, path); return; }
                if (handler == null) { SendJson(ctx, 404, new { error = "unknown endpoint " + path }); return; }
                var r = new Request { Method = req.HttpMethod, Path = path, Query = QueryOf(req.RawUrl), Headers = req.Headers, Context = ctx };
                if (req.HttpMethod == "POST")
                {
                    if (req.ContentLength64 > 200 * 1024 * 1024) { SendJson(ctx, 413, new { error = "The request is too large" }); return; }
                    using (var ms = new MemoryStream()) { req.InputStream.CopyTo(ms); r.Raw = ms.ToArray(); }
                    var type = req.ContentType ?? "";
                    if (r.Raw.Length > 0 && (type.Contains("json") || type == ""))
                    {
                        try { r.Body = Store.Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(r.Raw)) ?? r.Body; }
                        catch (Exception) { if (type.Contains("json")) throw new BadRequest("The request isn't valid JSON"); }
                    }
                }
                var result = handler(r);
                if (result == Reply.Handled) return;
                var reply = result as Reply;
                if (reply != null) Send(ctx, reply.Status, reply.ContentType, reply.Bytes, reply.Headers);
                else SendJson(ctx, 200, result ?? new { ok = true });
            }
            catch (BadRequest e) { SendJson(ctx, 400, new { error = e.Message }); }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                App.Log(path + ": " + inner);
                SendJson(ctx, 500, new { error = inner.Message });
            }
        }

        /// <summary>The window's pages: ui\ and assets\ next to the program, nothing outside them.</summary>
        static void StaticFile(HttpListenerContext ctx, string path)
        {
            if (path == "/" || path == "") path = "/index.html";
            var rel = Uri.UnescapeDataString(path).TrimStart('/').Replace('/', '\\');
            string root = rel.StartsWith("assets\\") ? App.Here : Path.Combine(App.Here, "ui");
            var full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                SendJson(ctx, 404, new { error = "not found" });
                return;
            }
            string type;
            Send(ctx, 200, Types.TryGetValue(Path.GetExtension(full), out type) ? type : "application/octet-stream",
                 File.ReadAllBytes(full), null);
        }

        // HttpListener's QueryString decodes with the system code page, which garbles non-ASCII paths (an em dash, accents).
        public static System.Collections.Specialized.NameValueCollection QueryOf(string rawUrl)
        {
            int q = rawUrl.IndexOf('?');
            return System.Web.HttpUtility.ParseQueryString(q < 0 ? "" : rawUrl.Substring(q + 1), System.Text.Encoding.UTF8);
        }
    }

    public static class CoreTests
    {
        [SelfTest]
        public static void QueryIsUtf8()
        {
            var q = Server.QueryOf("/api/wallpaper-thumb?p=" + Uri.EscapeDataString(@"C:\Pics — Ünï\a b.png") + "&x=1");
            Check.That(q["p"] == @"C:\Pics — Ünï\a b.png" && q["x"] == "1" && Server.QueryOf("/api/x")["p"] == null, "Server: query values are UTF-8 (em dash paths)");
        }

        [SelfTest]
        public static void Routes()
        {
            Api.Get("/api/selftest", r => "x");
            Api.Prefix("GET", "/selftest/", r => "y");
            Check.That(Api.Find("GET", "/api/selftest") != null && Api.Find("POST", "/api/selftest") == null
                       && Api.Find("GET", "/selftest/a.png") != null, "API: exact and prefix routes");
            Api.State("selftest", () => 5);
            Api.State("broken", () => { throw new InvalidOperationException("x"); });
            var st = Api.BuildState();
            Check.That(J.Int(st["selftest"]) == 5 && !st.ContainsKey("broken"), "API: one broken state part doesn't break /api/state");
        }

        [SelfTest]
        public static void JsonHelpers()
        {
            var o = Store.Json.Deserialize<Dictionary<string, object>>("{\"a\":1,\"b\":[1,2],\"c\":{\"d\":true},\"e\":1.5}");
            Check.That(J.Int(o["a"]) == 1 && J.List(o["b"]).Count == 2 && J.Bool(J.Obj(o["c"])["d"]) && J.Num(o["e"]) == 1.5
                       && J.List("str").Count == 0, "JSON helpers read Python settings values");
        }
    }
}
