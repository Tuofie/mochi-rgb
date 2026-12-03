// Small helpers shared by the system-hardware part (GPU, RAM, CPU, Kraken, NZXT fans, cooler screen):
// where the vendor files are, a monotonic clock, Python-compatible URL/number formatting, and the
// "read slowly, refresh in the background" cache service.py used for its slow lookups.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Mochi
{
    public static class SysPaths
    {
        /// <summary>A file of the repo's vendor\ folder: next to the program, or in the source tree above it
        /// (native\bin\ while porting). Falls back to the first place, so a read fails with a clear path.</summary>
        public static string Vendor(string name) { return Find("vendor", name); }

        /// <summary>The cooler-screen designs (screens\), found the same way.</summary>
        public static string ScreensDir()
        {
            var dir = new DirectoryInfo(App.Here);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "screens"))) return Path.Combine(dir.FullName, "screens");
            return Path.Combine(App.Here, "screens");
        }

        static string Find(string folder, string name)
        {
            var dir = new DirectoryInfo(App.Here);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, folder, name);
                if (File.Exists(p)) return p;
            }
            return Path.Combine(App.Here, folder, name);
        }

        [DllImport("shell32.dll")] public static extern bool IsUserAnAdmin();
    }

    /// <summary>time.monotonic(): seconds that only go forward.</summary>
    public static class Mono
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        public static double Now { get { return clock.Elapsed.TotalSeconds; } }
    }

    public static class Py
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>str(float) the way Python writes it (1.0, 0.85, 1.6).</summary>
        public static string Float(double d)
        {
            if (d == Math.Floor(d) && Math.Abs(d) < 1e16) return d.ToString("0.0", Inv);
            return d.ToString("R", Inv);
        }

        /// <summary>str(value) for settings values (strings, numbers, booleans).</summary>
        public static string Str(object v)
        {
            if (v == null) return "None";
            if (v is bool) return (bool)v ? "True" : "False";
            if (v is double || v is float || v is decimal) return Float(Convert.ToDouble(v, Inv));
            return Convert.ToString(v, Inv);
        }

        static string Quote(string s, string safe, bool plus)
        {
            var sb = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(s ?? ""))
            {
                char c = (char)b;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "_.-~".IndexOf(c) >= 0
                    || (b < 128 && safe.IndexOf(c) >= 0)) sb.Append(c);
                else if (plus && c == ' ') sb.Append('+');
                else sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>urllib.parse.quote(s) (keeps '/').</summary>
        public static string QuotePath(string s) { return Quote(s, "/", false); }

        /// <summary>urllib.parse.urlencode(pairs): quote_plus on keys and values, in order.</summary>
        public static string UrlEncode(IEnumerable<KeyValuePair<string, object>> pairs)
        {
            return string.Join("&", pairs.Select(p => Quote(p.Key, "", true) + "=" + Quote(Str(p.Value), "", true)));
        }

        /// <summary>subprocess.list2cmdline: how Windows programs split their command line again.</summary>
        public static string CmdLine(IEnumerable<string> args)
        {
            var parts = new List<string>();
            foreach (var arg in args)
            {
                bool quote = arg.Length == 0 || arg.IndexOf(' ') >= 0 || arg.IndexOf('\t') >= 0;
                var sb = new StringBuilder();
                if (quote) sb.Append('"');
                int slashes = 0;
                foreach (var c in arg)
                {
                    if (c == '\\') { slashes++; continue; }
                    if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); slashes = 0; continue; }
                    sb.Append('\\', slashes); slashes = 0; sb.Append(c);
                }
                sb.Append('\\', quote ? slashes * 2 : slashes);
                if (quote) sb.Append('"');
                parts.Add(sb.ToString());
            }
            return string.Join(" ", parts);
        }

        /// <summary>round(x) in Python 3: halves go to the even neighbour.</summary>
        public static int Round(double x) { return (int)Math.Round(x, MidpointRounding.ToEven); }

        /// <summary>"OSError: ..." / "ValueError: ..." as the Python app reported delivery errors (diagnostics read the prefix).</summary>
        public static string ErrorName(Exception e)
        {
            if (e is IOException) return "OSError";
            if (e is ArgumentException || e is FormatException) return "ValueError";
            return e.GetType().Name;
        }
    }

    /// <summary>An ordered dict (Python keeps insertion order; URLs built from options depend on it).</summary>
    public class Pairs : List<KeyValuePair<string, object>>
    {
        public Pairs() { }
        public Pairs(IEnumerable<KeyValuePair<string, object>> items) : base(items) { }
        public bool Has(string k) { return FindIndex(p => p.Key == k) >= 0; }
        public object Get(string k) { int i = FindIndex(p => p.Key == k); return i >= 0 ? this[i].Value : null; }
        public string S(string k) { var v = Get(k); return v == null ? null : Py.Str(v); }
        public void Set(string k, object v)
        {
            int i = FindIndex(p => p.Key == k);
            if (i >= 0) this[i] = new KeyValuePair<string, object>(k, v); else Add(new KeyValuePair<string, object>(k, v));
        }
        public void Drop(string k) { RemoveAll(p => p.Key == k); }
        public void Merge(IEnumerable<KeyValuePair<string, object>> more) { foreach (var p in more) Set(p.Key, p.Value); }
        public Dictionary<string, object> ToDict() { var d = new Dictionary<string, object>(); foreach (var p in this) d[p.Key] = p.Value; return d; }
    }

    /// <summary>service.cached: slow things re-read at most every ttl seconds; once a value exists it's
    /// re-read in the background, so the window never waits for it.</summary>
    public static class SlowCache
    {
        static readonly Dictionary<string, Tuple<double, object>> hits = new Dictionary<string, Tuple<double, object>>();
        static readonly HashSet<string> refreshing = new HashSet<string>();

        public static object Get(string key, double ttl, Func<object> fn)
        {
            Tuple<double, object> hit;
            lock (hits) hits.TryGetValue(key, out hit);
            if (hit != null && Mono.Now - hit.Item1 < ttl) return hit.Item2;
            Func<object> load = () =>
            {
                object value;
                try { value = fn(); }
                catch (Exception) { value = hit != null ? hit.Item2 : null; }     // keep showing the last good value
                lock (hits) { hits[key] = Tuple.Create(Mono.Now, value); refreshing.Remove(key); }
                return value;
            };
            if (hit == null) return load();
            lock (hits)
            {
                if (!refreshing.Add(key)) return hit.Item2;
            }
            ThreadPool.QueueUserWorkItem(_ => load());
            return hit.Item2;
        }

        public static void Forget(string key) { lock (hits) hits.Remove(key); }
    }

    public static class SysCommonTests
    {
        [SelfTest]
        public static void Formatting()
        {
            var p = new Pairs();
            p.Set("bg", "/media/my photo.jpg"); p.Set("items", "/screens/a.html?x=1|/b"); p.Set("dim", 0.3);
            Check.That(Py.UrlEncode(p) == "bg=%2Fmedia%2Fmy+photo.jpg&items=%2Fscreens%2Fa.html%3Fx%3D1%7C%2Fb&dim=0.3",
                       "System: urlencode matches Python's quote_plus");
            Check.That(Py.QuotePath("a b+c.png") == "a%20b%2Bc.png", "System: quote keeps Python's safe characters");
            Check.That(Py.Float(1.0) == "1.0" && Py.Float(1.6) == "1.6" && Py.Float(0.85) == "0.85" && Py.Float(0) == "0.0",
                       "System: floats print like Python");
            Check.That(Py.Round(2.5) == 2 && Py.Round(3.5) == 4 && Py.Round(-0.5) == 0, "System: round() goes to even like Python 3");
            Check.That(Py.CmdLine(new[] { "C:\\Program Files\\x.exe", "--a=b c", "q\"x", "" }) == "\"C:\\Program Files\\x.exe\" \"--a=b c\" q\\\"x \"\"",
                       "System: command lines quoted like subprocess.list2cmdline");
            p.Set("bg", "x"); p.Drop("dim"); p.Set("z", 1);
            Check.That(string.Join(",", p.Select(x => x.Key)) == "bg,items,z", "System: ordered options keep their places");
        }
    }
}
