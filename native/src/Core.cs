// The shared foundation every part of native Mochi plugs into:
//   Light    - the base class of every lit device (the Python Adapter, member for member)
//   Store    - settings, read from and written to the same data\settings.json the Python app used
//   Api      - the local API: each module registers its own routes, /api/state is assembled from parts
//   IModule  - every module is found and started automatically (no central list to edit)
//   SelfTest - every [SelfTest] method runs with MochiRGB.exe --selftest
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Mochi
{
    // ------------------------------------------------------------------------------------------- devices
    public struct Rgb
    {
        public byte R, G, B;
        public Rgb(int r, int g, int b) { R = Clamp(r); G = Clamp(g); B = Clamp(b); }
        static byte Clamp(int v) { return (byte)Math.Max(0, Math.Min(255, v)); }
        public Rgb Scale(double k) { return new Rgb((int)(R * k), (int)(G * k), (int)(B * k)); }
        public override string ToString() { return string.Format("#{0:X2}{1:X2}{2:X2}", R, G, B); }
        /// <summary>"#00ff66" or [0, 255, 102] (both forms appear in settings.json).</summary>
        public static Rgb From(object v)
        {
            var s = v as string;
            if (s != null) return Parse(s);
            var l = J.List(v);
            if (l.Count >= 3) return new Rgb(J.Int(l[0]), J.Int(l[1]), J.Int(l[2]));
            throw new FormatException("not a colour");
        }
        public static Rgb Parse(string hex)
        {
            hex = (hex ?? "").TrimStart('#');
            if (hex.Length != 6) throw new FormatException("colour must look like #00FF66");
            return new Rgb(Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16),
                           Convert.ToInt32(hex.Substring(4, 2), 16));
        }
    }

    public class Zone
    {
        public string Name; public int Start, Count;
        public Zone(string name, int start, int count) { Name = name; Start = start; Count = count; }
    }

    /// <summary>A built-in effect the device's own chip runs (Python: spec tuple).</summary>
    public class NativeSpec
    {
        public string Effect; public Rgb Color1, Color2; public double Speed; public int Brightness;
        public override bool Equals(object o)
        {
            var n = o as NativeSpec;
            return n != null && n.Effect == Effect && n.Color1.Equals(Color1) && n.Color2.Equals(Color2)
                   && n.Speed == Speed && n.Brightness == Brightness;
        }
        public override int GetHashCode() { return (Effect ?? "").GetHashCode() ^ Brightness; }
    }

    /// <summary>One lit device, as the effects engine sees it. Mirrors adapters.Adapter in the Python app.</summary>
    public abstract class Light : IDisposable
    {
        public string Name = "", Kind = "light";
        public virtual string Link { get { return ""; } }
        public int Leds = 1;
        public int Fps = 20;
        public double? Keepalive;          // seconds: re-send even if nothing changed
        public bool Gamma = true;          // false when the device's own chip already applies a colour curve
        public bool Streaming;             // colours must be re-sent all the time (no memory of their own)
        public List<Zone> Zones = new List<Zone>();
        public string[] Natives = new string[0];                         // the chip's own effects
        public Dictionary<string, string> Aliases = new Dictionary<string, string>();
        public readonly object Lock = new object();
        protected NativeSpec CurrentNative;

        public abstract void Frame(Rgb[] colors);
        /// <summary>Run a built-in effect (null: stop, the next frame takes over).</summary>
        public virtual void Native(NativeSpec spec) { }
        public virtual bool AllowsNative(string effect, int brightness, double speed) { return true; }
        /// <summary>Find the device again after it was unplugged or the PC slept; throw if it isn't there.</summary>
        public virtual void Reconnect() { throw new IOException(Name + ": not connected"); }
        /// <summary>The USB collections this device uses (the hardware scan matches them up).</summary>
        public virtual IEnumerable<HidInfo> Infos() { return new HidInfo[0]; }
        public IEnumerable<Tuple<int, int>> UsbIds() { return Infos().Where(i => i != null).Select(i => Tuple.Create(i.Vid, i.Pid)).Distinct(); }
        public virtual void Dispose() { }
    }

    /// <summary>A brand's driver: finds its devices. Every [Driver] class's Find is called by discovery.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class DriverAttribute : Attribute
    {
        public string Label;
        public DriverAttribute(string label) { Label = label; }
    }

    // ------------------------------------------------------------------------------------------ settings
    /// <summary>The app's settings: the same keys and file (data\settings.json) as the Python app, so an
    /// upgrade keeps everything. Values are plain JSON types (string, int/decimal, bool, ArrayList, dictionary).</summary>
    public static class Store
    {
        static readonly object gate = new object();
        static Dictionary<string, object> s = new Dictionary<string, object>();
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        public static string File { get { return Path.Combine(App.Data, "settings.json"); } }

        public static void Load()
        {
            lock (gate)
            {
                try
                {
                    if (System.IO.File.Exists(File))
                        s = Json.Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(File)) ?? s;
                }
                catch (Exception e)
                {
                    App.Log("settings unreadable, kept a copy and started fresh: " + e.Message);
                    try { System.IO.File.Copy(File, File + ".unreadable", true); } catch (IOException) { }
                }
            }
        }

        public static void Save()
        {
            lock (gate)
            {
                Directory.CreateDirectory(App.Data);
                var tmp = File + ".tmp";                 // write, then swap: a crash never leaves half a file
                System.IO.File.WriteAllText(tmp, Json.Serialize(s));
                if (System.IO.File.Exists(File)) System.IO.File.Replace(tmp, File, null);
                else System.IO.File.Move(tmp, File);
            }
        }

        public static object Get(string key) { lock (gate) { object v; return s.TryGetValue(key, out v) ? v : null; } }

        public static T Get<T>(string key, T fallback)
        {
            var v = Get(key);
            if (v == null) return fallback;
            try { return v is T ? (T)v : Json.ConvertToType<T>(v); }
            catch (Exception) { return fallback; }
        }

        public static void Set(string key, object value) { lock (gate) s[key] = value; }
        public static void Remove(string key) { lock (gate) s.Remove(key); }
        public static Dictionary<string, object> Snapshot() { lock (gate) return new Dictionary<string, object>(s); }
    }

    // ---------------------------------------------------------------------------------------------- api
    public class Request
    {
        public string Method, Path;
        public System.Collections.Specialized.NameValueCollection Query, Headers;
        public Dictionary<string, object> Body = new Dictionary<string, object>();
        public byte[] Raw = new byte[0];
        public HttpListenerContext Context;     // for handlers that stream or write the response themselves

        public string Str(string key, string fallback = null) { object v; return Body.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : fallback; }
        public bool Has(string key) { return Body.ContainsKey(key); }
    }

    /// <summary>A non-JSON answer (a picture, a page, a file).</summary>
    public class Reply
    {
        public int Status = 200; public string ContentType = "application/octet-stream"; public byte[] Bytes = new byte[0];
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        /// <summary>The handler already wrote and closed the response itself.</summary>
        public static readonly Reply Handled = new Reply();
    }

    /// <summary>A mistake in the request: answered with 400 and the message (not logged as an error).</summary>
    public class BadRequest : Exception { public BadRequest(string m) : base(m) { } }

    public static class Api
    {
        public delegate object Handler(Request r);
        static readonly Dictionary<string, Handler> routes = new Dictionary<string, Handler>();
        static readonly List<KeyValuePair<string, Handler>> prefixes = new List<KeyValuePair<string, Handler>>();
        static readonly Dictionary<string, Func<object>> stateParts = new Dictionary<string, Func<object>>();
        static readonly Dictionary<string, Action<Request>> actions = new Dictionary<string, Action<Request>>();

        public static void Get(string path, Handler h) { lock (routes) routes["GET " + path] = h; }
        public static void Post(string path, Handler h) { lock (routes) routes["POST " + path] = h; }
        /// <summary>Every path starting with prefix (e.g. "/media/").</summary>
        public static void Prefix(string method, string prefix, Handler h) { lock (routes) prefixes.Add(new KeyValuePair<string, Handler>(method + " " + prefix, h)); }
        /// <summary>One key of GET /api/state (the window's main poll).</summary>
        public static void State(string key, Func<object> part) { lock (routes) stateParts[key] = part; }
        /// <summary>One POST /api/action {"action": name} (tray, Stream Dock, phone, hotkeys).</summary>
        public static void Action(string name, Action<Request> a) { lock (routes) actions[name] = a; }

        public static Dictionary<string, object> BuildState()
        {
            List<KeyValuePair<string, Func<object>>> parts;
            lock (routes) parts = stateParts.ToList();
            var state = new Dictionary<string, object>();
            foreach (var p in parts)
            {
                try { state[p.Key] = p.Value(); }
                catch (Exception e) { App.Log("state " + p.Key + ": " + e.Message); }
            }
            return state;
        }

        public static void RunAction(string name, Request r)
        {
            Action<Request> a;
            lock (routes) if (!actions.TryGetValue(name ?? "", out a)) throw new BadRequest("unknown action " + name);
            a(r);
        }

        public static Handler Find(string method, string path)
        {
            lock (routes)
            {
                Handler h;
                if (routes.TryGetValue(method + " " + path, out h)) return h;
                var key = method + " " + path;
                var p = prefixes.Where(x => key.StartsWith(x.Key)).OrderByDescending(x => x.Key.Length).FirstOrDefault();
                return p.Value;
            }
        }

        static Api()
        {
            Get("/api/state", r => BuildState());
            // The window, tray and phone send {"do": name}; Stream Dock / --action send {"action": name}.
            Post("/api/action", r =>
            {
                RunAction(r.Str("do") ?? r.Str("action"), r);
                var lighting = Services.Get("lighting");            // the window's power switch reads "power" from the reply
                return lighting != null ? (object)lighting.ActionReply() : new { ok = true };
            });
        }
    }

    // ------------------------------------------------------------------------------------------ modules
    /// <summary>A part of the app with its own start and stop (lighting, cooler, sound...). Found automatically.</summary>
    public interface IModule
    {
        int Order { get; }      // lower starts first, stops last
        void Start();
        void Stop();
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class SelfTestAttribute : Attribute { }

    public static class Modules
    {
        static List<IModule> running = new List<IModule>();

        static IEnumerable<Type> Types()
        {
            try { return Assembly.GetExecutingAssembly().GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
        }

        public static void StartAll()
        {
            running = Types().Where(t => typeof(IModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                             .Select(t => (IModule)Activator.CreateInstance(t)).OrderBy(m => m.Order).ToList();
            foreach (var m in running)
            {
                try { m.Start(); App.Log("started " + m.GetType().Name); }
                catch (Exception e) { App.Log("couldn't start " + m.GetType().Name + ": " + e); }
            }
        }

        public static void StopAll()
        {
            foreach (var m in Enumerable.Reverse(running))
            {
                try { m.Stop(); } catch (Exception e) { App.Log("stopping " + m.GetType().Name + ": " + e.Message); }
            }
        }

        public static IEnumerable<MethodInfo> Drivers()
        {
            return Types().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                          .Where(m => m.GetCustomAttributes(typeof(DriverAttribute), false).Length > 0);
        }

        public static IEnumerable<MethodInfo> SelfTests()
        {
            return Types().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                          .Where(m => m.GetCustomAttributes(typeof(SelfTestAttribute), false).Length > 0);
        }
    }

    /// <summary>How parts of the app reach each other without compile-time links (they are ported in
    /// parallel): a part Provides itself under a name, others Get it (as dynamic) and must cope with null.</summary>
    public static class Services
    {
        static readonly Dictionary<string, object> all = new Dictionary<string, object>();
        public static void Provide(string name, object impl) { lock (all) all[name] = impl; }
        public static dynamic Get(string name) { lock (all) { object v; return all.TryGetValue(name, out v) ? v : null; } }
    }

    // ------------------------------------------------------------------------------------------ helpers
    public static class Check
    {
        public static int Failed;
        public static void That(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
            if (!ok) Failed++;
        }
    }

    public static class J
    {
        /// <summary>Plain JSON values (from Store or a request body) as the type you need.</summary>
        public static int Int(object v, int fallback = 0) { try { return v == null ? fallback : Convert.ToInt32(v); } catch (Exception) { return fallback; } }
        public static double Num(object v, double fallback = 0) { try { return v == null ? fallback : Convert.ToDouble(v); } catch (Exception) { return fallback; } }
        public static bool Bool(object v, bool fallback = false) { return v is bool ? (bool)v : fallback; }
        public static Dictionary<string, object> Obj(object v) { return v as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        public static List<object> List(object v) { var e = v as IEnumerable; return v is string || e == null ? new List<object>() : e.Cast<object>().ToList(); }
    }
}
