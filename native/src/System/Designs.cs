// Cooler-screen designs (service.py): NZXT CAM's "Display Mode" list for the Kraken Elite (same names, same order),
// with Mochi on top and Mochi RGB's own extras at the end; the pictures saved in Mochi RGB; NZXT CAM's saved web
// integrations and GIFs; and the addresses the cooler shows.
//   kind      page (a design in screens\) | mochi (the Mochi app's page with your picture) | web (a web
//             integration saved in CAM) | color | liquid (the cooler's own liquid screen)
//   opts      what a mode starts with; the person's own choices are kept in settings "screen_options"
//   controls  what can be set
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Mochi
{
    public class ScreenMode
    {
        public string Id, Name, Kind = "page", Page; public Pairs Opts = new Pairs(); public List<string> Controls; public List<string> Styles = new List<string>();
        public bool NeedsBg, ImagesOnly, Extra;
    }

    public static class Designs
    {
        public static readonly string[] MetricKeys = { "cpu", "gpu", "liquid", "cpuload", "gpuload", "cpuclock", "gpuclock" };
        public static readonly string[] ColorKeys = { "num", "txt", "logoc" };
        static readonly string[] InfoStyles = { "radial", "full", "radial2" };     // CAM: Radial Fill, Full Fill, Radial Gradient
        public const string CamExe = @"C:\Program Files\NZXT CAM\NZXT CAM.exe";
        public static readonly Dictionary<string, string> MediaTypes = new Dictionary<string, string>
        {
            { ".png", "image/png" }, { ".jpg", "image/jpeg" }, { ".jpeg", "image/jpeg" }, { ".gif", "image/gif" }, { ".webp", "image/webp" },
            { ".bmp", "image/bmp" }, { ".mp4", "video/mp4" }, { ".webm", "video/webm" }, { ".mov", "video/quicktime" }, { ".m4v", "video/mp4" },
        };

        static ScreenMode M(string id, string name, string kind, string page, string opts, string controls, bool needsBg = false, bool extra = false, string styles = null, bool imagesOnly = false)
        {
            var m = new ScreenMode { Id = id, Name = name, Kind = kind ?? "page", Page = page, NeedsBg = needsBg, Extra = extra, ImagesOnly = imagesOnly,
                                     Controls = controls == "" ? new List<string>() : controls.Split(',').ToList() };
            if (opts != "") foreach (var kv in opts.Split(',')) { var p = kv.Split('='); m.Opts.Set(p[0], p[1].Replace(';', ',')); }
            if (styles != null) m.Styles = styles.Split(',').ToList();
            if (m.Controls.Contains("bg")) m.Controls.AddRange(ScreenFraming.Keys);
            return m;
        }

        public static readonly List<ScreenMode> Modes = new List<ScreenMode>
        {
            M("mochi", "Mochi", "mochi", null, "", "bg", imagesOnly: true),
            M("media", "Image/GIF", null, "media.html", "temps=0,dim=0", "bg,temps,dim", needsBg: true),
            M("single", "Single Infographic", null, "single.html", "show=liquid,style=radial", "show,style,logo,num,txt,logoc", styles: string.Join(",", InfoStyles)),
            M("single_gif", "Single Infographic + GIF", null, "single.html", "show=cpu,style=radial2", "show,style,bg,dim,logo,num,txt,logoc", needsBg: true, styles: string.Join(",", InfoStyles)),
            M("dual", "Dual Infographic", null, "duo.html", "a=cpu,b=gpu,style=rings", "a,b,logo,num,txt,logoc"),
            M("dual_gif", "Dual Infographic + GIF", null, "duo.html", "a=cpu,b=gpu,style=base,logo=1", "a,b,bg,dim,logo,num,txt,logoc", needsBg: true),
            M("triple", "Triple Infographic", null, "triple.html", "a=cpu,b=gpu,c=liquid,logo=1", "a,b,c,logo,num,txt,logoc"),
            M("triple_gif", "Triple Infographic + GIF", null, "triple.html", "a=cpu,b=gpu,c=liquid,logo=1", "a,b,c,bg,dim,logo,num,txt,logoc", needsBg: true),
            M("clock", "Clockface", null, "clock.html", "h24=0", "h24,bg,dim"),
            M("audio", "Audio Visual", null, "audio.html", "style=ring,logo=0", "style,logo,bg,dim", styles: "ring,bars"),
            M("web", "Web Integration", "web", null, "", "url"),
            M("carousel", "Carousel", null, "carousel.html", "items=triple;dual;clock,every=10", "items,every"),
            M("particles", "Particle Density", null, "particles.html", "a=cpuload,b=gpuload", "a,b,bg,dim"),
            M("stats", "System bars", null, "stats.html", "", "bg,dim,logo", extra: true),
            M("color", "Solid color", "color", null, "", "", extra: true),
            M("liquid_hw", "The cooler's own liquid screen", "liquid", null, "", "", extra: true),
        };
        public static ScreenMode Mode(string id) { return Modes.FirstOrDefault(m => m.Id == id); }
        public static readonly List<string> CarouselOk = Modes.Where(m => m.Page != null && m.Id != "carousel").Select(m => m.Id).ToList();

        public static string MediaDir { get { return Path.Combine(App.Data, "media"); } }
        static string Setting(string key, string fallback) { var v = Store.Get(key); return v == null ? fallback : Py.Str(v); }

        // ---------------------------------------------------------------- media saved in Mochi RGB
        /// <summary>A picture / GIF / video saved in Mochi RGB's media folder (only those can go behind a design).</summary>
        public static bool MediaOk(string name, bool imagesOnly = false)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            string type;
            if (!MediaTypes.TryGetValue(Path.GetExtension(name).ToLowerInvariant(), out type)) return false;
            return !(imagesOnly && type.StartsWith("video")) && File.Exists(Path.Combine(MediaDir, name));
        }

        public static string MediaUrl(string name, bool absolute = false)
        {
            return (absolute ? "http://127.0.0.1:" + App.Port : "") + "/media/" + Py.QuotePath(name);
        }

        /// <summary>The pictures saved in Mochi RGB, newest first (for the picture picker under the designs).</summary>
        public static List<Dictionary<string, object>> MediaList()
        {
            string[] names;
            try { names = Directory.GetFiles(MediaDir).Select(Path.GetFileName).Where(n => MediaOk(n)).ToArray(); }
            catch (Exception) { return new List<Dictionary<string, object>>(); }
            return names.OrderByDescending(n => File.GetLastWriteTimeUtc(Path.Combine(MediaDir, n))).Take(80)
                        .Select(n => new Dictionary<string, object> { { "name", n }, { "url", MediaUrl(n) }, { "video", MediaTypes[Path.GetExtension(n).ToLowerInvariant()].StartsWith("video") } }).ToList();
        }

        // ---------------------------------------------------------------- NZXT CAM's own files
        /// <summary>Web screens saved in NZXT CAM: [title, url].</summary>
        public static List<string[]> CamWebScreens()
        {
            var root = Environment.ExpandEnvironmentVariables(@"%APPDATA%\NZXT CAM\DataStorage");
            string best = null; DateTime bestTime = DateTime.MinValue;
            try
            {
                foreach (var p in Directory.EnumerateFiles(root, "userWebIntegrations.json", SearchOption.AllDirectories))
                    if (File.GetLastWriteTimeUtc(p) > bestTime) { best = p; bestTime = File.GetLastWriteTimeUtc(p); }
            }
            catch (Exception) { }
            if (best == null) return new List<string[]>();
            try
            {
                return J.List(Store.Json.DeserializeObject(File.ReadAllText(best))).Select(J.Obj).Where(i => !string.IsNullOrEmpty(i.ContainsKey("url") ? i["url"] as string : null))
                        .Select(i => new[] { string.IsNullOrEmpty(i.ContainsKey("title") ? i["title"] as string : null) ? (string)i["url"] : (string)i["title"], (string)i["url"] }).ToList();
            }
            catch (Exception) { return new List<string[]>(); }
        }

        public static List<string> CamGifs()
        {
            var folder = Environment.ExpandEnvironmentVariables(@"%APPDATA%\NZXT CAM\media\KrakenEliteV2");
            try
            {
                return Directory.GetFiles(folder).Where(p => Path.GetFileName(p).StartsWith("rotated-0-") && p.EndsWith(".gif"))
                                .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
            }
            catch (Exception) { return new List<string>(); }
        }

        public static List<string[]> WebIntegrations() { return SlowCache.Get("web_screens", 30, () => CamWebScreens()) as List<string[]> ?? new List<string[]>(); }

        /// <summary>Is the Mochi companion app's cooler page (port 8098) running on this PC? (checked once a minute)</summary>
        public static bool PcMochi()
        {
            var v = SlowCache.Get("pcmochi", 60, () =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(ScreenFraming.CompanionUrl);
                    req.Timeout = 500;
                    using (req.GetResponse()) { }
                    return true;
                }
                catch (Exception) { return false; }
            });
            return v is bool && (bool)v;
        }

        // ---------------------------------------------------------------- designs
        /// <summary>Your own picture in Mochi RGB's pictures (the last one you showed), for the '+ GIF' modes to start with.</summary>
        public static string YourPicture()
        {
            var p = Store.Get("screen_photo") as string;
            if (string.IsNullOrEmpty(p) && Setting("screen_mode", "web") == "custom") p = Store.Get("screen_value") as string;
            string name = "";
            try { name = Path.GetFileName(p ?? ""); } catch (ArgumentException) { }
            if (MediaOk(name)) return name;
            var pics = MediaList();
            return pics.Count > 0 ? (string)pics[0]["name"] : null;
        }

        static Dictionary<string, object> Chosen() { return J.Obj(Store.Get("screen_options")); }

        public static Pairs Options(string did)
        {
            var m = Mode(did) ?? Mode("mochi");
            var o = new Pairs(m.Opts);
            object mine;
            if (Chosen().TryGetValue(did ?? "", out mine)) o.Merge(J.Obj(mine));
            if (m.NeedsBg && !MediaOk(o.S("bg"), m.ImagesOnly)) o.Set("bg", YourPicture() ?? "");
            if (did == "web" && string.IsNullOrEmpty(o.S("url")))
                o.Set("url", WebIntegrations().Select(w => w[1]).FirstOrDefault() ?? "");
            return o;
        }

        static string Fail(string m) { throw new BadRequest(m); }

        /// <summary>Only known settings with sensible values reach a mode's address.</summary>
        public static Pairs Clean(string did, Dictionary<string, object> raw)
        {
            var m = Mode(did);
            if (m == null) throw new BadRequest("There's no screen mode '" + did + "'");
            var o = new Pairs();
            foreach (var kv in raw)
            {
                var k = kv.Key;
                var v = kv.Value == null ? "" : Py.Str(kv.Value);
                if (!m.Controls.Contains(k)) Fail("'" + m.Name + "' has no setting '" + k + "'");
                if ((k == "a" || k == "b" || k == "c" || k == "show") && !MetricKeys.Contains(v)) Fail("'" + v + "' isn't a reading Mochi RGB can show");
                if (k == "style" && !m.Styles.Contains(v)) Fail("'" + m.Name + "' has no style '" + v + "'");
                if (k == "logo" || k == "h24" || k == "temps") v = v.ToLowerInvariant() == "1" || v.ToLowerInvariant() == "true" ? "1" : "0";
                if (ColorKeys.Contains(k) && v != "") v = CheckHex(v).Substring(1);
                if (k == "bg" && v != "" && !MediaOk(v, m.ImagesOnly))
                    Fail("Pick a picture from Mochi RGB's pictures" + (m.ImagesOnly ? " (pictures and GIFs only here)" : ""));
                if (k == "bg" && v == "" && m.NeedsBg) Fail("'" + m.Name + "' needs a picture behind it");
                if (k == "dim") v = Py.Float(Math.Round(Math.Max(0.0, Math.Min(0.85, PyFloat(v))), 2));
                if (ScreenFraming.Frame.ContainsKey(k)) v = ScreenFraming.Normalize(k, v);
                if (k == "every") v = Math.Max(3, Math.Min(600, (int)PyFloat(v))).ToString();
                if (k == "items")
                {
                    var ids = v.Split(',').Where(CarouselOk.Contains).Distinct().ToList();
                    if (ids.Count == 0) Fail("Pick at least one screen for the carousel");
                    v = string.Join(",", ids);
                }
                if (k == "url" && !WebIntegrations().Any(w => w[1] == v)) Fail("Pick one of the web integrations saved in NZXT CAM");
                o.Set(k, v);
            }
            return o;
        }

        static double PyFloat(string v)
        {
            double d;
            if (!double.TryParse((v ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) throw new BadRequest("could not convert string to float: '" + v + "'");
            return d;
        }

        /// <summary>'#RRGGBB' in upper case, or a message for the user.</summary>
        public static string CheckHex(object value)
        {
            var v = Py.Str(value).Trim().ToUpperInvariant();
            if (!v.StartsWith("#")) v = "#" + v;
            if (!Regex.IsMatch(v, "^#[0-9A-F]{6}$")) throw new BadRequest("'" + v + "' isn't a hex color like #FFB7C5");
            return v;
        }

        /// <summary>The address the cooler shows for a page or Mochi mode, with its settings and the Lighting colours.</summary>
        public static string Url(string did) { return Url(did, Options(did)); }

        public static string Url(string did, Pairs o)
        {
            if (did == "mochi")
            {
                var bg = o.S("bg");
                if (!MediaOk(bg, true)) return ScreenFraming.CompanionUrl;
                var q = new Pairs(); q.Set("photo", MediaUrl(bg, true));
                foreach (var key in ScreenFraming.Keys) if (o.Has(key)) q.Set(key, o.Get(key));
                return ScreenFraming.CompanionUrl + "?" + Py.UrlEncode(q);
            }
            var m = Mode(did);
            var p = new Pairs(o);
            if (MediaOk(p.S("bg"))) p.Set("bg", MediaUrl(p.S("bg")));
            else { p.Drop("bg"); p.Drop("dim"); foreach (var key in ScreenFraming.Keys) p.Drop(key); }
            if (did == "carousel")
                p.Set("items", string.Join("|", (p.S("items") ?? "").Split(',').Where(CarouselOk.Contains).Select(i =>
                {
                    var u = Url(i); var marker = "127.0.0.1:" + App.Port; int at = u.IndexOf(marker);
                    return at >= 0 ? u.Substring(at + marker.Length) : u;
                })));
            p = new Pairs(p.Where(x => Py.Str(x.Value) != ""));
            p.Set("accent", Setting("color", "#FFB7C5").Substring(1)); p.Set("accent2", Setting("color2", "#A7D8F0").Substring(1));
            return "http://127.0.0.1:" + App.Port + "/screens/" + m.Page + "?" + Py.UrlEncode(p);
        }

        /// <summary>(screen_mode, screen_value) that puts a mode on the cooler.</summary>
        public static Tuple<string, string> Target(string did)
        {
            var m = Mode(did);
            if (m.Kind == "color") return Tuple.Create("color", (string)null);
            if (m.Kind == "liquid") return Tuple.Create("liquid", (string)null);
            if (m.Kind == "web")
            {
                var url = Options("web").S("url");
                if (string.IsNullOrEmpty(url)) throw new BadRequest("There are no web integrations saved in NZXT CAM yet");
                return Tuple.Create("web", url);
            }
            if (m.NeedsBg && !MediaOk(Options(did).S("bg"))) throw new BadRequest("'" + m.Name + "' needs a picture: add one with + Add");
            return Tuple.Create("web", Url(did));
        }

        /// <summary>Which mode an address shows (settings saved before modes had ids), or null.</summary>
        public static string Of(string url)
        {
            url = url ?? "";
            if (url.StartsWith(ScreenFraming.CompanionUrl)) return "mochi";
            if (!url.Contains(":" + App.Port + "/screens/")) return WebIntegrations().Any(w => w[1] == url) ? "web" : null;
            var page = url.Substring(url.IndexOf("/screens/") + 9).Split('?')[0];
            bool gif = url.Contains("bg=");
            var pages = new Dictionary<string, string>
            {
                { "single.html", gif ? "single_gif" : "single" }, { "duo.html", gif ? "dual_gif" : "dual" }, { "triple.html", gif ? "triple_gif" : "triple" },
                { "media.html", "media" }, { "clock.html", "clock" }, { "audio.html", "audio" }, { "carousel.html", "carousel" },
                { "particles.html", "particles" }, { "stats.html", "stats" },
            };
            string d; return pages.TryGetValue(page, out d) ? d : null;
        }

        public static string Current()
        {
            var mode = Setting("screen_mode", "web");
            if (mode == "color") return "color";
            if (mode == "liquid") return "liquid_hw";
            if (mode == "custom") return "media";
            if (mode != "web") return null;
            var d = Store.Get("screen_design") as string;
            return d != null && Mode(d) != null ? d : Of(Store.Get("screen_value") as string);
        }

        public static List<Dictionary<string, object>> Json(bool withMochi)
        {
            var o = new List<Dictionary<string, object>>();
            foreach (var m in Modes)
            {
                if (m.Id == "mochi" && !withMochi) continue;
                var opts = Options(m.Id);
                o.Add(new Dictionary<string, object>
                {
                    { "id", m.Id }, { "name", m.Name }, { "kind", m.Kind }, { "opts", opts.ToDict() }, { "controls", m.Controls }, { "styles", m.Styles },
                    { "extra", m.Extra }, { "needs_bg", m.NeedsBg }, { "images_only", m.ImagesOnly },
                    { "url", m.Page != null || m.Id == "mochi" ? Url(m.Id, opts) : (opts.S("url") ?? "") },
                });
            }
            return o;
        }

        [SelfTest]
        public static void Tests()
        {
            var keep = App.Data;
            App.Data = Path.Combine(Path.GetTempPath(), "mochi-selftest-designs-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(MediaDir);
                File.WriteAllBytes(Path.Combine(MediaDir, "demo photo.png"), new byte[1]);
                var frame = Clean("media", new Dictionary<string, object> { { "zoom", 450 }, { "frame_x", -9 }, { "frame_y", 70 } });
                Check.That(Py.UrlEncode(frame) == "zoom=300&frame_x=0&frame_y=70", "Designs: framing bounded, in the order given");
                bool bad = false; try { Clean("liquid_hw", new Dictionary<string, object> { { "zoom", "150" } }); } catch (BadRequest) { bad = true; }
                Check.That(bad, "Designs: framing only for picture modes");
                var c = Clean("dual_gif", new Dictionary<string, object> { { "num", "ff00aa" }, { "dim", "2" }, { "logo", true }, { "bg", "demo photo.png" } });
                Check.That(c.S("num") == "FF00AA" && c.S("dim") == "0.85" && c.S("logo") == "1", "Designs: colours, dim and switches cleaned");
                Check.That(Clean("carousel", new Dictionary<string, object> { { "items", "clock,nope,clock,dual" }, { "every", "1.9" } }).S("items") == "clock,dual"
                           && Clean("carousel", new Dictionary<string, object> { { "every", "1.9" } }).S("every") == "3", "Designs: carousel items and timing");
                var o = new Pairs(); o.Set("temps", "0"); o.Set("dim", "0"); o.Set("bg", "demo photo.png"); o.Set("zoom", "160"); o.Set("frame_x", "30"); o.Set("frame_y", "60");
                var media = Url("media", o);
                Check.That(media == "http://127.0.0.1:" + App.Port + "/screens/media.html?temps=0&dim=0&bg=%2Fmedia%2Fdemo%2520photo.png&zoom=160&frame_x=30&frame_y=60&accent=FFB7C5&accent2=A7D8F0",
                           "Designs: page address with options, picture and the Lighting colours");
                var mochi = Url("mochi", o);
                Check.That(mochi == "http://127.0.0.1:8098/?photo=http%3A%2F%2F127.0.0.1%3A" + App.Port + "%2Fmedia%2Fdemo%2520photo.png&zoom=160&frame_x=30&frame_y=60"
                           && ScreenFraming.CompanionScript(mochi).Contains("scale(1.6)"), "Designs: Mochi page gets the same crop");
                var dual = new Pairs(); dual.Set("a", "cpu"); dual.Set("bg", "gone.png"); dual.Set("dim", "0.3");
                Check.That(Url("dual", dual).Contains("duo.html?a=cpu&accent="), "Designs: a missing picture drops bg, dim and framing");
                Check.That(Of(media) == "media" && Of("http://127.0.0.1:" + App.Port + "/screens/duo.html?bg=x") == "dual_gif" && Of("http://127.0.0.1:8098/") == "mochi",
                           "Designs: which mode an address shows");
                Check.That(Url("carousel", Options("carousel")).Contains("items=%2Fscreens%2Ftriple.html"), "Designs: carousel lists its pages by path");
                Check.That(MediaOk("demo photo.png") && !MediaOk("..\\x.png") && !MediaOk("demo photo.png.exe") && MediaUrl("a b.png") == "/media/a%20b.png", "Designs: only saved pictures");
                Check.That(CheckHex("ffb7c5") == "#FFB7C5", "Designs: hex colours");
            }
            finally
            {
                try { Directory.Delete(App.Data, true); } catch (Exception) { }
                App.Data = keep;
            }
        }
    }
}
