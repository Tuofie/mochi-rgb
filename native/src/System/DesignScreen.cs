// Mochi RGB's own cooler-screen designs (screens\*.html), drawn by Mochi itself: no browser, no web server, no internet.
// Each page is ported as it lays out in the browser (positions, fonts, line boxes and colours measured against it):
// Single / Dual / Triple Infographic, Image/GIF, Clockface, System bars, Particle Density, Audio Visual and Carousel,
// with the picture behind, the NZXT logo, the Lighting colours and the live readings.
// Drawn with WPF off-screen on the CPU, like PetScreen; Capturer.RunNative sends the frames.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Mochi
{
    /// <summary>A cooler screen Mochi draws itself: 640 x 640 frames as B,G,R,A bytes.</summary>
    public interface INativeScreen : IDisposable
    {
        void Readings(IDictionary<string, object> data);
        byte[] Render(double t);
        string Jpeg();
    }

    public sealed class DesignScreen : INativeScreen
    {
        public const int S = 640;
        static readonly Regex PageRx = new Regex(@"^http://127\.0\.0\.1:(\d+)/screens/(single|duo|triple|media|clock|stats|particles|audio|carousel)\.html(\?|#|$)");
        static readonly Regex VideoRx = new Regex(@"\.(mp4|webm|mov|m4v)([?#]|$)", RegexOptions.IgnoreCase);

        /// <summary>Does Mochi draw this address itself (else the browser does)?</summary>
        public static bool Native(string url) { return PetScreen.Handles(url) || Handles(url); }

        public static INativeScreen Create(string url) { return PetScreen.Handles(url) ? (INativeScreen)new PetScreen(url) : new DesignScreen(url); }

        public static bool Handles(string url)
        {
            var m = PageRx.Match(url ?? "");
            if (!m.Success) return false;
            var q = ScreenFraming.Query(url);
            var bg = Arg(q, "bg", null);
            // shortcut: video backgrounds stay on the browser (WPF can't decode video off-screen), port them if videos get used
            if (bg != null && VideoRx.IsMatch(bg)) return false;
            return m.Groups[2].Value != "carousel" || Items(q).All(i => Handles("http://127.0.0.1:" + m.Groups[1].Value + i));
        }

        static string Arg(Dictionary<string, List<string>> q, string k, string fallback)
        {
            List<string> v;
            return q.TryGetValue(k, out v) && v.Count > 0 && v[0] != "" ? v[0] : fallback;
        }

        static IEnumerable<string> Items(Dictionary<string, List<string>> q) { return (Arg(q, "items", "") ?? "").Split('|').Where(u => u.StartsWith("/screens/")); }

        // ------------------------------------------------------------------------------ readings
        sealed class Metric { public string Label, Unit; public int Digits; public double Lo, Hi; }
        static Metric Mx(string label, string unit, int digits, double lo, double hi) { return new Metric { Label = label, Unit = unit, Digits = digits, Lo = lo, Hi = hi }; }
        static readonly Dictionary<string, Metric> Metrics = new Dictionary<string, Metric>
        {
            { "cpu", Mx("CPU", "°", 0, 25, 100) }, { "gpu", Mx("GPU", "°", 0, 25, 90) }, { "liquid", Mx("Liquid", "°", 1, 20, 45) },
            { "cpuload", Mx("CPU load", "%", 0, 0, 100) }, { "gpuload", Mx("GPU load", "%", 0, 0, 100) },
            { "cpuclock", Mx("CPU clock", "GHz", 2, .8, 6) }, { "gpuclock", Mx("GPU clock", "GHz", 2, .2, 3.2) },
        };
        static Metric Mt(string k) { Metric m; return Metrics.TryGetValue(k ?? "", out m) ? m : Metrics["cpu"]; }

        readonly Dictionary<string, double?> data = Metrics.Keys.ToDictionary(k => k, k => (double?)null);
        string Text(string k) { var v = data[k]; return v == null ? "--" : v.Value.ToString("F" + Mt(k).Digits, CultureInfo.InvariantCulture); }
        double Frac(string k) { var m = Mt(k); var v = data[k]; return v == null ? 0 : Math.Max(0, Math.Min(1, (v.Value - m.Lo) / (m.Hi - m.Lo))); }
        string Pick(string k, string d) { var v = Arg(q, k, d); return Metrics.ContainsKey(v) ? v : d; }

        static IDictionary<string, object> First(IDictionary<string, object> d, string k)
        {
            object v; var list = d.TryGetValue(k, out v) ? v as System.Collections.IEnumerable : null;
            if (list == null || v is string) return null;
            foreach (var o in list) return o as IDictionary<string, object>;
            return null;
        }

        static double? Val(IDictionary<string, object> d, string k)
        {
            object o; double v;
            return d != null && d.TryGetValue(k, out o) && o != null && !(o is bool)
                   && double.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                   && !double.IsNaN(v) && !double.IsInfinity(v) ? v : (double?)null;
        }

        /// <summary>NZXT CAM's monitoring data (load 0..1, clocks in MHz); a missing value keeps the last one, like the pages.</summary>
        public void Readings(IDictionary<string, object> d)
        {
            if (page == "carousel") { lastData = d; foreach (var s in new[] { cur, prev }) if (s != null) s.Screen.Readings(d); return; }
            var c = First(d, "cpus"); var g = First(d, "gpus");
            object kr; d.TryGetValue("kraken", out kr);
            Func<double?, double?> load = v => v == null ? null : v <= 1 ? v * 100 : v;
            Func<double?, double?> ghz = v => v == null ? null : v / 1000;
            if (c != null) { Put("cpu", Val(c, "temperature")); Put("cpuload", load(Val(c, "load"))); Put("cpuclock", ghz(Val(c, "frequency"))); }
            if (g != null) { Put("gpu", Val(g, "temperature")); Put("gpuload", load(Val(g, "load"))); Put("gpuclock", ghz(Val(g, "frequency"))); }
            var kd = kr as IDictionary<string, object>;
            if (kd != null) Put("liquid", Val(kd, "liquidTemperature"));
            fresh = true;
        }
        void Put(string k, double? v) { if (v != null) data[k] = v; }

        static readonly Dictionary<string, object> Demo = new Dictionary<string, object>
        {
            { "cpus", new[] { new Dictionary<string, object> { { "temperature", 54.0 }, { "load", .37 }, { "frequency", 5300.0 } } } },
            { "gpus", new[] { new Dictionary<string, object> { { "temperature", 46.0 }, { "load", .62 }, { "frequency", 2610.0 } } } },
            { "kraken", new Dictionary<string, object> { { "liquidTemperature", 32.4 } } },
        };

        // -------------------------------------------------------------------------------- colours
        static Color Lift(Color c)
        {
            int m = Math.Max(c.R, Math.Max(c.G, c.B));
            if (m == 0 || m >= 205) return c;
            Func<byte, byte> up = v => (byte)Math.Min(255, R(v * 205.0 / m));
            return Color.FromRgb(up(c.R), up(c.G), up(c.B));
        }

        static Color? Hex(string s)
        {
            s = (s ?? "").Replace("#", "");
            int n;
            if (s.Length < 6 || !int.TryParse(s.Substring(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n)) return null;
            return Color.FromRgb((byte)(n >> 16), (byte)(n >> 8), (byte)n);
        }

        Color? Param(string k) { var v = Arg(q, k, ""); return Regex.IsMatch(v, "^[0-9a-fA-F]{6}$") ? Hex(v) : null; }

        void SetColors(string ca, string cb)
        {
            a = Lift(Hex(ca) ?? Color.FromRgb(0xFF, 0xB7, 0xC5)); b = Lift(Hex(cb) ?? Color.FromRgb(0xA7, 0xD8, 0xF0));
            colorKey = a.ToString() + b;
        }

        /// <summary>On the cooler the page followed Mochi RGB's Lighting colours every 4 s; read here without a web request.</summary>
        void LiveColors()
        {
            try
            {
                var s = LightingEngine.Settings();
                object c1, c2; s.TryGetValue("color", out c1); s.TryGetValue("color2", out c2);
                var one = c1 as string;
                if (!string.IsNullOrEmpty(one)) SetColors(one, string.IsNullOrEmpty(c2 as string) ? one : (string)c2);
            }
            catch (Exception) { }
        }

        static SolidColorBrush Sb(Color c, double alpha = 1)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)R(alpha * c.A), c.R, c.G, c.B));
            b.Freeze(); return b;
        }

        static double R(double v) { return Math.Round(v, MidpointRounding.AwayFromZero); }
        static double Fixed1(double v) { return R(v * 10) / 10; }
        static double Wrap(double v) { return v - Math.Floor(v); }

        // ---------------------------------------------------------------------------------- state
        readonly string page, style = "", port;
        readonly Dictionary<string, List<string>> q;
        readonly bool demo, live, logo, media, h24;
        readonly double dim;
        readonly ScreenPicture pic;
        Color a, b; string colorKey = "";
        readonly Color? numC, txtC, logoC;
        readonly FontFile suv400, suv600, suv700, suv700t, mont500, mont700, mont700t, mont800;
        readonly RenderTargetBitmap frame = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
        byte[] pixels = new byte[S * S * 4];
        double t0 = -1, nextColors, simT = -1;
        bool demoDone, fresh, quiet;
        RenderTargetBitmap textLayer; string textKey;
        readonly Dictionary<string, Tuple<string, BitmapSource>> layers = new Dictionary<string, Tuple<string, BitmapSource>>();
        readonly Random rnd = new Random();
        static readonly Rect Full = new Rect(0, 0, S, S);
        static readonly Geometry Round = Frozen(new EllipseGeometry(new Point(S / 2.0, S / 2.0), S / 2.0, S / 2.0));
        static readonly Geometry TankClip = Frozen(new EllipseGeometry(new Point(320, 320), 280, 280));
        static Geometry Frozen(Geometry g) { g.Freeze(); return g; }

        string What { get { return Pick("show", "cpu"); } }

        public DesignScreen(string url)
        {
            var m = PageRx.Match(url ?? "");
            if (!m.Success) throw new ArgumentException("Not a Mochi design: " + url);
            port = m.Groups[1].Value; page = m.Groups[2].Value;
            q = ScreenFraming.Query(url);
            demo = Arg(q, "demo", "") == "1";
            live = !demo && Arg(q, "live", "") != "0";
            if (page == "carousel")
            {
                items = Items(q).ToList();
                double every;
                this.every = Math.Max(3, double.TryParse(Arg(q, "every", "10"), NumberStyles.Float, CultureInfo.InvariantCulture, out every) ? every : 10);
                return;
            }
            style = Arg(q, "style", page == "audio" ? "ring" : page == "duo" ? "rings" : "radial");
            logo = Arg(q, "logo", "") == "1";
            h24 = Arg(q, "h24", "0") == "1";
            SetColors(Arg(q, "accent", "FFB7C5"), Arg(q, "accent2", "A7D8F0"));
            numC = Param("num"); txtC = Param("txt"); logoC = Param("logoc");

            var bg = Arg(q, "bg", null);
            media = bg != null;
            if (media)
            {
                double d;
                dim = Math.Max(0, Math.Min(.85, double.TryParse(Arg(q, "dim", "0.35"), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : .35));
                int at = bg.IndexOf("/media/", StringComparison.Ordinal);
                var name = at >= 0 ? Uri.UnescapeDataString(bg.Substring(at + 7).Split('?', '#')[0]) : null;
                Func<string, int> fv = k => int.Parse(ScreenFraming.Normalize(k, Arg(q, k, ScreenFraming.Frame[k][2].ToString())));
                if (name != null && Designs.MediaOk(name)) pic = ScreenPicture.Load(Path.Combine(Designs.MediaDir, name), fv("zoom"), fv("frame_x"), fv("frame_y"));
            }

            const string Suv = "Segoe UI Variable Display";
            suv400 = FontFile.Installed(Suv, FontWeights.Normal); suv600 = FontFile.Installed(Suv, FontWeights.SemiBold);
            suv700 = FontFile.Installed(Suv, FontWeights.Bold); suv700t = suv700.Tabular();
            var fonts = Path.Combine(App.Here, "assets", "fonts");
            mont500 = new FontFile(Path.Combine(fonts, "Montserrat-Medium.ttf")); mont700 = new FontFile(Path.Combine(fonts, "Montserrat-Bold.ttf"));
            mont700t = mont700.Tabular(); mont800 = new FontFile(Path.Combine(fonts, "Montserrat-ExtraBold.ttf"));

            if (page == "particles")
                sides = new[] { new Side { Key = Pick("a", "cpuload"), X0 = 0 }, new Side { Key = Pick("b", "gpuload"), X0 = 320 } };
            if (page == "audio")
            {
                Bars = style == "bars" ? 32 : 64;
                level = new double[Bars]; peak = new double[Bars];
                edges = Enumerable.Range(0, Bars + 1).Select(i => (int)Math.Max(1, R(Math.Pow(N / 2 - 1, (double)i / Bars)))).ToArray();
                if (!demo) { Loopback.Shared.Acquire(); listening = true; }
            }
        }

        // ------------------------------------------------------------------------------ a frame
        public byte[] Render(double t)
        {
            if (t0 < 0) { t0 = t; nextSwitch = t + every; }
            if (page == "carousel") return Carousel(t);
            if (demo && !demoDone && t - t0 >= .05) { demoDone = true; Readings(Demo); }      // the page's setTimeout(50)
            if (fresh) { fresh = false; Paint(t); }
            if (live && t >= nextColors) { nextColors = t + 4; LiveColors(); }
            if (page == "audio") Sound(t);
            if (page == "particles") Particles(t);
            string date, time = page == "clock" ? Clock(out date) : (date = "");
            var key = colorKey + "|" + string.Join(",", data.Values) + "|" + time + date + quiet;
            if (key != textKey) { textLayer = Bake(Words(time, date)); textKey = key; }

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.Linear);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, Full);
                dc.PushClip(Round);
                Background(dc, t);
                Mid(dc, t);
                dc.DrawImage(textLayer, Full);
                dc.Pop();
            }
            frame.Clear();
            frame.Render(dv);
            frame.CopyPixels(pixels, S * 4, 0);
            return pixels;
        }

        /// <summary>The last frame as JPEG (base64) for the window's live preview.</summary>
        public string Jpeg()
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(S, S, 96, 96, PixelFormats.Bgra32, null, pixels, S * 4)));
            using (var ms = new MemoryStream()) { enc.Save(ms); return Convert.ToBase64String(ms.ToArray()); }
        }

        public void Dispose()
        {
            if (listening) { listening = false; Loopback.Shared.Release(); }
            if (cur != null) cur.Screen.Dispose();
            if (prev != null) prev.Screen.Dispose();
        }

        /// <summary>Simulation steps at the browser's 60 per second since the last frame.</summary>
        int Steps(double t)
        {
            if (simT < 0 || t - simT > .1) simT = t - 1 / 60.0;
            int n = (int)((t - simT) * 60);
            simT += n / 60.0;
            return n;
        }

        // ------------------------------------------------------------------- CSS transitions
        sealed class Tr
        {
            double from, to, start = -1e9; readonly double dur;
            public Tr(double dur) { this.dur = dur; }
            public double At(double t) { return from + (to - from) * PetScreen.Curve(PetScreen.Ease, Math.Max(0, Math.Min(1, (t - start) / dur))); }
            public void Set(double t, double v) { if (v == to) return; from = At(t); to = v; start = t; }
        }
        readonly Tr fill = new Tr(1.4), arc = new Tr(1.2);
        readonly Tr[] bars = { new Tr(1), new Tr(1), new Tr(1) };
        const double Span = 2 * Math.PI * 250 * .75;
        static readonly string[] StatKeys = { "cpu", "gpu", "liquid" };

        /// <summary>What the pages set on every reading (gauges move from where they are).</summary>
        void Paint(double t)
        {
            if (page == "single" && style == "full") fill.Set(t, Fixed1(8 + Frac(What) * 84));
            if (page == "single" && style == "radial2") arc.Set(t, Fixed1(Span * Math.Max(.004, Frac(What))));
            if (page == "stats")
                for (int i = 0; i < 3; i++)
                {
                    var m = Mt(StatKeys[i]); var v = data[StatKeys[i]];
                    bars[i].Set(t, v == null ? 0 : Math.Max(4, Math.Min(100, (v.Value - m.Lo) / (m.Hi - m.Lo) * 100)));
                }
        }

        // -------------------------------------------------------------------------- background
        BitmapSource blobs; string blobKey;

        void Background(DrawingContext dc, double t)
        {
            dc.DrawRectangle(Sb(Color.FromRgb(5, 6, 10)), null, Full);
            if (media)
            {
                if (pic != null) pic.Draw(dc, t - t0);
                var dimB = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = new Point(320, 294.4), GradientOrigin = new Point(320, 294.4), RadiusX = 471, RadiusY = 471 };
                dimB.GradientStops.Add(new GradientStop(Color.FromArgb(140, 0, 0, 0), 0)); dimB.GradientStops.Add(new GradientStop(Colors.Black, .95));
                dimB.Freeze();
                dc.PushOpacity(dim); dc.DrawRectangle(dimB, null, Full); dc.Pop();
                return;
            }
            if (blobKey != colorKey) { blobs = Blobs(); blobKey = colorKey; }
            // drift: 14 s ease-in-out alternate, rotate(25deg) scale(1.1) about the middle
            double el = (t - t0) / 14, p = Wrap(el); if (((long)Math.Floor(el) & 1) == 1) p = 1 - p;
            double e = PetScreen.Curve(PetScreen.EaseInOut, p);
            dc.PushTransform(new RotateTransform(25 * e, 320, 320));
            dc.PushTransform(new ScaleTransform(1 + .1 * e, 1 + .1 * e, 320, 320));
            dc.DrawImage(blobs, new Rect(-128, -128, 896, 896));
            dc.Pop(); dc.Pop();
        }

        /// <summary>The two soft colour clouds (.bg), blurred once at quarter size: they're smooth, so nothing is lost.</summary>
        BitmapSource Blobs()
        {
            const double k = .25;
            var dv = new DrawingVisual { Effect = Blur(30 * k) };
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(k, k));
                dc.DrawRectangle(Cloud(b, .40, new Point(627.2, 672), 919.2), null, new Rect(0, 0, 896, 896));
                dc.DrawRectangle(Cloud(a, .45, new Point(268.8, 268.8), 887), null, new Rect(0, 0, 896, 896));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap((int)(896 * k), (int)(896 * k), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv); rtb.Freeze();
            return rtb;
        }

        static Brush Cloud(Color c, double alpha, Point at, double r)
        {
            var g = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = at, GradientOrigin = at, RadiusX = r, RadiusY = r };
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)R(alpha * 255), c.R, c.G, c.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), .55));
            g.Freeze(); return g;
        }

        static BlurEffect Blur(double sigma) { return new BlurEffect { Radius = 3 * sigma, KernelType = KernelType.Gaussian }; }

        BitmapSource Layer(string name, string key, Func<Visual> build)
        {
            Tuple<string, BitmapSource> c;
            if (layers.TryGetValue(name, out c) && c.Item1 == key) return c.Item2;
            var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(build()); rtb.Freeze();
            layers[name] = Tuple.Create(key, (BitmapSource)rtb);
            return rtb;
        }

        // --------------------------------------------------------- what moves under the text
        void Mid(DrawingContext dc, double t)
        {
            switch (page)
            {
                case "single":
                    if (style == "full") Tank(dc, t);
                    else if (style == "radial2") { double len = arc.At(t); dc.DrawImage(Layer("arc", colorKey + R(len * 2), () => ArcVisual(len)), Full); }
                    else dc.DrawImage(Ring("ring", 560, Fixed1(Frac(What) * 83.3) / 100), new Rect(40, 40, 560, 560));
                    break;
                case "duo":
                    if (style == "base")
                    {
                        var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 235), EndPoint = new Point(0, 445) };
                        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0)); g.GradientStops.Add(new GradientStop(Color.FromArgb(204, 255, 255, 255), .5));
                        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
                        dc.DrawRectangle(g, null, new Rect(319, 235, 2, 210));
                    }
                    else
                    {
                        dc.DrawImage(Ring("r1", 270, Fixed1(Frac(Pick("a", "cpu")) * 83.3) / 100), new Rect(37, 185, 270, 270));
                        dc.DrawImage(Ring("r2", 270, Fixed1(Frac(Pick("b", "gpu")) * 83.3) / 100), new Rect(333, 185, 270, 270));
                    }
                    break;
                case "clock": ClockFace(dc); break;
                case "stats":
                {
                    var w = bars.Select(x => Fixed1(x.At(t))).ToArray();
                    dc.DrawImage(Layer("stats", colorKey + string.Join(",", w), () => StatsVisual(w)), Full);
                    break;
                }
                case "particles":
                {
                    var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 150), EndPoint = new Point(0, 490) };
                    g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0)); g.GradientStops.Add(new GradientStop(Color.FromArgb(89, 255, 255, 255), .5));
                    g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
                    dc.DrawImage(canvasBmp, Full);
                    dc.DrawRectangle(g, null, new Rect(319, 150, 2, 340));
                    break;
                }
                case "audio": Sound(dc, t); break;
            }
        }

        /// <summary>.ring: conic gradient from 210deg (accent to accent 2 over the value, faint track to 300deg) under a dark disc.</summary>
        BitmapSource Ring(string slot, int size, double p)
        {
            Tuple<string, BitmapSource> c;
            var key = colorKey + p + media;
            if (layers.TryGetValue(slot, out c) && c.Item1 == key) return c.Item2;
            var px = new byte[size * size * 4];
            double r = size / 2.0, trackA = media ? .18 : .08, discA = media ? .5 : 1;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double dx = x + .5 - r, dy = y + .5 - r, d = Math.Sqrt(dx * dx + dy * dy), cov = Math.Min(1, r - d + .5);
                    if (cov <= 0) continue;
                    double f = Wrap((Math.Atan2(dx, -dy) * 180 / Math.PI - 210) / 360);
                    double cr = 0, cg = 0, cb = 0, ca = 0;
                    if (f < p) { double u = f / p; cr = a.R + (b.R - a.R) * u; cg = a.G + (b.G - a.G) * u; cb = a.B + (b.B - a.B) * u; ca = 1; }
                    else if (f < .833) { cr = cg = cb = 255 * trackA; ca = trackA; }
                    double da = discA * Math.Max(0, Math.Min(1, (.87 * r - d) / (.01 * r)));      // #07080e 86%, transparent 87%
                    int i = (y * size + x) * 4;
                    px[i] = (byte)R(cov * (14 * da + cb * (1 - da)));
                    px[i + 1] = (byte)R(cov * (8 * da + cg * (1 - da)));
                    px[i + 2] = (byte)R(cov * (7 * da + cr * (1 - da)));
                    px[i + 3] = (byte)R(cov * 255 * (da + ca * (1 - da)));
                }
            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, px, size * 4);
            bmp.Freeze();
            layers[slot] = Tuple.Create(key, bmp);
            return bmp;
        }

        static readonly Geometry Wave = Frozen(Geometry.Parse("M0 20 Q 75 2 150 20 T 300 20 T 450 20 T 600 20 T 750 20 T 900 20 T 1050 20 T 1200 20 V 40 H 0 Z"));

        /// <summary>Full fill: the circle fills like liquid, two waves drifting on top.</summary>
        void Tank(DrawingContext dc, double t)
        {
            dc.PushClip(TankClip);
            dc.DrawRectangle(media ? Sb(Colors.Black, .22) : Sb(Colors.White, .06), null, new Rect(40, 40, 560, 560));
            dc.DrawEllipse(null, new Pen(Sb(Colors.White, .12), 5), new Point(320, 320), 277.5, 277.5);
            double h = 560 * fill.At(t) / 100, top = 600 - h, tt = t - t0;
            dc.PushOpacity(.9);
            if (h > 0)
            {
                var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 600), EndPoint = new Point(0, top) };
                g.GradientStops.Add(new GradientStop(Color.FromRgb((byte)R(a.R * .7), (byte)R(a.G * .7), (byte)R(a.B * .7)), 0));
                g.GradientStops.Add(new GradientStop(a, .55)); g.GradientStops.Add(new GradientStop(b, 1));
                dc.DrawRectangle(g, null, new Rect(40, top, 560, h));
            }
            var wave = Sb(b);
            foreach (var w in new[] { new[] { 30, -560 * Wrap(tt / 3.2), 1 }, new[] { 38, -560 * (1 - Wrap(tt / 5.1)), .45 } })
            {
                var m = new Matrix(); m.Scale(1120 / 1200.0, w[0] / 40); m.Translate(40 + w[1], top + 1 - w[0]);
                dc.PushOpacity(w[2]); dc.PushTransform(new MatrixTransform(m)); dc.DrawGeometry(wave, null, Wave); dc.Pop(); dc.Pop();
            }
            dc.Pop(); dc.Pop();
        }

        static Geometry ArcGeo(double r, double startDeg, double sweepDeg)
        {
            Func<double, Point> at = deg => new Point(320 + r * Math.Cos(deg * Math.PI / 180), 320 + r * Math.Sin(deg * Math.PI / 180));
            var f = new PathFigure(at(startDeg), new PathSegment[] { new ArcSegment(at(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true) }, false);
            var g = new PathGeometry(new[] { f }); g.Freeze(); return g;
        }

        static Pen RoundPen(Brush b, double w) { var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

        /// <summary>Radial Gradient: a 270deg arc (SVG circle with a dash, rotated 135deg) with ticks, the value glowing.</summary>
        Visual ArcVisual(double len)
        {
            var root = new ContainerVisual();
            var track = new DrawingVisual();
            using (var dc = track.RenderOpen()) dc.DrawGeometry(null, RoundPen(Sb(Colors.White, media ? .28 : .12), 22), ArcGeo(250, 135, 270));
            root.Children.Add(track);
            var val = ArcGeo(250, 135, len / 250 * 180 / Math.PI);
            if (len > .05)
            {
                var glow = new DrawingVisual { Effect = Blur(5) };                 // drop-shadow(0 0 10px var(--a))
                using (var dc = glow.RenderOpen()) dc.DrawGeometry(null, RoundPen(Sb(a), 22), val);
                root.Children.Add(glow);
            }
            var top = new DrawingVisual();
            using (var dc = top.RenderOpen())
            {
                // the gradient's box (0,1) -> (1,0) turns with the circle: accent 2 at the top, accent at the bottom
                var g = new LinearGradientBrush(b, a, new Point(320, 320 - 353.55), new Point(320, 320 + 353.55)) { MappingMode = BrushMappingMode.Absolute };
                if (len > .05) dc.DrawGeometry(null, RoundPen(g, 22), val);
                var tick = RoundPen(Sb(Colors.White, .35), 3);
                for (int i = 0; i < 28; i++)
                {
                    double an = (135 + i * 270 / 27.0) * Math.PI / 180;
                    dc.DrawLine(tick, new Point(320 + 214 * Math.Cos(an), 320 + 214 * Math.Sin(an)), new Point(320 + 226 * Math.Cos(an), 320 + 226 * Math.Sin(an)));
                }
            }
            root.Children.Add(top);
            return root;
        }

        const double StatsTop = 193.21875, RowH = 52.1875;     // the browser's layout units (1/64 px)

        Visual StatsVisual(double[] w)
        {
            var root = new ContainerVisual();
            for (int i = 0; i < 3; i++)
            {
                double row = StatsTop + 61 + i * (RowH + 18);
                var rect = new Rect(236, row + (RowH - 26) / 2, 178, 26);
                var track = new DrawingVisual();
                using (var dc = track.RenderOpen()) dc.DrawRoundedRectangle(Sb(Colors.White, .08), null, rect, 13, 13);
                root.Children.Add(track);
                double iw = 178 * w[i] / 100, rr = Math.Min(13, iw / 2);
                if (iw <= 0) continue;
                var inner = new Rect(236, rect.Y, iw, 26);
                var bar = new ContainerVisual { Clip = new RectangleGeometry(rect, 13, 13) };
                var glow = new DrawingVisual { Effect = Blur(10) };                // box-shadow 0 0 20px var(--a)
                using (var dc = glow.RenderOpen()) dc.DrawRoundedRectangle(Sb(a), null, inner, rr, rr);
                var fillV = new DrawingVisual();
                using (var dc = fillV.RenderOpen())
                    dc.DrawRoundedRectangle(new LinearGradientBrush(b, a, new Point(236, 0), new Point(236 + iw, 0)) { MappingMode = BrushMappingMode.Absolute }, null, inner, rr, rr);
                bar.Children.Add(glow); bar.Children.Add(fillV);
                root.Children.Add(bar);
            }
            return root;
        }

        // ------------------------------------------------------------------------------ clock
        string Clock(out string date)
        {
            var n = DateTime.Now;
            int h = n.Hour; if (!h24) { h %= 12; if (h == 0) h = 12; }
            if (culture == null)
                try { var l = WebRenderer.UserLocale(); culture = l != null ? new CultureInfo(l.Replace("_", "-")) : CultureInfo.CurrentCulture; }      // Windows' regional format, as Edge had it
                catch (Exception) { culture = CultureInfo.CurrentCulture; }
            date = n.ToString(DatePattern(culture), culture).ToUpper(culture);
            return h + ":" + n.Minute.ToString("00");
        }
        CultureInfo culture;

        /// <summary>The browser's weekday long, day numeric, month short: the long date without its year.</summary>
        static string DatePattern(CultureInfo c)
        {
            // shortcut: built from the long date pattern, so a locale whose browser wording differs (punctuation) may differ slightly
            var p = Regex.Replace(c.DateTimeFormat.LongDatePattern, @"[\s,./-]*y+[\s,./-]*", " ").Trim(' ', ',');
            p = Regex.Replace(p.Replace("MMMM", "MMM"), "(?<!d)dd(?!d)", "d");
            return p.Contains("dddd") ? p : "dddd, " + p;
        }

        void ClockFace(DrawingContext dc)
        {
            var n = DateTime.Now;
            double s = (n.Second + n.Millisecond / 1000.0) / 60;
            if (s > 0)
            {
                // seconds ring: conic accent 0..s, masked to the outer band (transparent 93%, opaque 94% of 300 px)
                double r0 = 280.5, r1 = 300, sweep = s * 360;
                Func<double, double, Point> at = (r, deg) => new Point(320 + r * Math.Sin(deg * Math.PI / 180), 320 - r * Math.Cos(deg * Math.PI / 180));
                Geometry g = sweep >= 359.9
                    ? (Geometry)new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(320, 320), r1, r1), new EllipseGeometry(new Point(320, 320), r0, r0))
                    : new PathGeometry(new[] { new PathFigure(at(r1, 0), new PathSegment[] {
                        new ArcSegment(at(r1, sweep), new Size(r1, r1), 0, sweep > 180, SweepDirection.Clockwise, true), new LineSegment(at(r0, sweep), true),
                        new ArcSegment(at(r0, 0), new Size(r0, r0), 0, sweep > 180, SweepDirection.Counterclockwise, true) }, true) });
                dc.PushOpacity(.9); dc.DrawGeometry(Sb(a), null, g); dc.Pop();
            }
            Brush small = Sb(Colors.White, .35), big = Sb(a);
            for (int i = 0; i < 60; i++)
            {
                dc.PushTransform(new RotateTransform(i * 6, 320, 320));
                dc.DrawRoundedRectangle(i % 5 == 0 ? big : small, null, new Rect(318, 34, 4, i % 5 == 0 ? 34 : 22), 2, 2);
                dc.Pop();
            }
        }

        // -------------------------------------------------------------------------- particles
        sealed class Part { public double X, Y, A, V, R, Life, Max; }
        sealed class Side { public string Key; public double X0, Shown = .3; public readonly List<Part> Parts = new List<Part>(); }
        Side[] sides;
        byte[] canvas;
        WriteableBitmap canvasBmp;

        Part Spawn(Side s)
        {
            return new Part { X = s.X0 + 20 + rnd.NextDouble() * 280, Y = 60 + rnd.NextDouble() * 520, A = rnd.NextDouble() * Math.PI * 2,
                              V = .3 + rnd.NextDouble(), R = 1 + rnd.NextDouble() * 2.4, Max = 120 + rnd.NextDouble() * 200 };
        }

        void Particles(double t)
        {
            for (int step = Steps(t); step > 0; step--)
            {
                double tt = (t - t0 - (step - 1) / 60.0) * 1000 / 1500;
                for (int n = 0; n < 2; n++)
                {
                    var s = sides[n];
                    double lv = demo ? .45 + .3 * Math.Sin(tt + n * 2) : Frac(s.Key);
                    s.Shown += (lv - s.Shown) * .05;
                    int want = (int)R(20 + s.Shown * 200); double speed = .5 + s.Shown * 3;
                    while (s.Parts.Count < want) s.Parts.Add(Spawn(s));
                    if (s.Parts.Count > want) s.Parts.RemoveRange(want, s.Parts.Count - want);
                    for (int i = 0; i < s.Parts.Count; i++)
                    {
                        var p = s.Parts[i];
                        p.A += .01 * speed; p.X += Math.Cos(p.A) * p.V * speed; p.Y += Math.Sin(p.A) * p.V * speed; p.Life++;
                        double dx = p.X - 320, dy = p.Y - 320;
                        if (p.Life > p.Max || p.X < s.X0 || p.X > s.X0 + 320 || dx * dx + dy * dy > 320 * 320) s.Parts[i] = Spawn(s);
                    }
                }
            }
            // the canvas: additive ("lighter") dots, then laid over the background like the page's canvas
            if (canvas == null) { canvas = new byte[S * S * 4]; canvasBmp = new WriteableBitmap(S, S, 96, 96, PixelFormats.Pbgra32, null); }
            Array.Clear(canvas, 0, canvas.Length);
            for (int n = 0; n < 2; n++)
                foreach (var p in sides[n].Parts)
                {
                    double al = .85 * Math.Min(1, Math.Min(p.Life / 25, (p.Max - p.Life) / 35));
                    if (al > 0) Dot(p.X, p.Y, p.R, n == 0 ? a : b, al);
                }
            canvasBmp.WritePixels(new Int32Rect(0, 0, S, S), canvas, S * 4, 0);
        }

        void Dot(double cx, double cy, double r, Color c, double alpha)
        {
            int x0 = Math.Max(0, (int)(cx - r - 1)), x1 = Math.Min(S - 1, (int)(cx + r + 1)), y0 = Math.Max(0, (int)(cy - r - 1)), y1 = Math.Min(S - 1, (int)(cy + r + 1));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x + .5 - cx, dy = y + .5 - cy, k = alpha * Math.Min(1, r - Math.Sqrt(dx * dx + dy * dy) + .5);
                    if (k <= 0) continue;
                    int i = (y * S + x) * 4;
                    canvas[i] = Add(canvas[i], c.B * k); canvas[i + 1] = Add(canvas[i + 1], c.G * k);
                    canvas[i + 2] = Add(canvas[i + 2], c.R * k); canvas[i + 3] = Add(canvas[i + 3], 255 * k);
                }
        }
        static byte Add(byte v, double d) { double s = v + d + .5; return s >= 255 ? (byte)255 : (byte)s; }

        // ------------------------------------------------------------------------------ sound
        const int N = 256;
        int Bars; double[] level, peak; int[] edges;
        double[] samples; double heard = -9; bool listening;
        readonly double[] re = new double[N], im = new double[N], mag = new double[N / 2];
        static readonly double[] Hann = Enumerable.Range(0, N).Select(i => .5 - .5 * Math.Cos(2 * Math.PI * i / (N - 1))).ToArray();

        void Spectrum(double[] s)
        {
            for (int i = 0; i < N; i++) { re[i] = (i < s.Length ? s[i] : 0) * Hann[i]; im[i] = 0; }
            for (int i = 1, j = 0; i < N; i++)
            {
                int bit = N >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit;
                if (i < j) { var x = re[i]; re[i] = re[j]; re[j] = x; }
            }
            for (int len = 2; len <= N; len <<= 1)
            {
                double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
                for (int i = 0; i < N; i += len)
                {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int p = i + k, q2 = p + len / 2;
                        double tr = re[q2] * cr - im[q2] * ci, ti = re[q2] * ci + im[q2] * cr;
                        re[q2] = re[p] - tr; im[q2] = im[p] - ti; re[p] += tr; im[p] += ti;
                        double nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr;
                    }
                }
            }
            for (int i = 0; i < N / 2; i++) mag[i] = Math.Sqrt(re[i] * re[i] + im[i] * im[i]);
        }

        /// <summary>What the PC plays (Loopback, [] while silent) as bars on a log scale, smoothed like the page at 60 per second.</summary>
        void Sound(double t)
        {
            if (listening) { var s = Loopback.Shared.Samples(); if (s != null) { samples = s; heard = t; } }
            bool silent = samples == null || samples.Length == 0 || t - heard > .6;
            if (demo)
            {
                double tt = t - t0;
                samples = Enumerable.Range(0, N).Select(i => .35 * Math.Sin(i * (.08 + .02 * Math.Sin(tt))) * (.6 + .4 * Math.Sin(tt * 2.1))
                                                             + .18 * Math.Sin(i * .6 + tt * 3) + .08 * Math.Sin(i * 1.9)).ToArray();
            }
            bool hear = !silent || demo;
            quiet = silent && !demo;
            if (hear) Spectrum(samples);
            for (int step = Steps(t); step > 0; step--)
                for (int bb = 0; bb < Bars; bb++)
                {
                    double m = 0;
                    if (hear) for (int k = edges[bb]; k <= Math.Max(edges[bb], edges[bb + 1] - 1); k++) m = Math.Max(m, mag[k]);
                    double target = m > 0 ? Math.Max(0, Math.Min(1, (20 * Math.Log10(m) + 18) / 42)) : 0;
                    level[bb] = target > level[bb] ? level[bb] + (target - level[bb]) * .6 : level[bb] * .86;
                    peak[bb] = Math.Max(level[bb], peak[bb] - .012);
                }
        }

        void Sound(DrawingContext dc, double t)
        {
            if (style == "bars")
            {
                double w = 560.0 / Bars;
                var aB = Sb(a);
                for (int i = 0; i < Bars; i++)
                {
                    double h = 8 + level[i] * 300, x = 40 + i * w;
                    var g = new LinearGradientBrush(b, a, new Point(0, 470), new Point(0, 470 - h)) { MappingMode = BrushMappingMode.Absolute };
                    dc.DrawRoundedRectangle(g, null, new Rect(x + 2, 470 - h, w - 4, h), 4, 4);
                    dc.DrawRectangle(aB, null, new Rect(x + 2, 470 - 8 - peak[i] * 300 - 6, w - 4, 3));
                }
                return;
            }
            double bass = (level[0] + level[1] + level[2] + level[3]) / 4, rr = 132 + bass * 26, tt = t - t0;
            var glow = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = new Point(320, 320), GradientOrigin = new Point(320, 320), RadiusX = rr, RadiusY = rr };
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, a.R, a.G, a.B), 20 / rr)); glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, a.R, a.G, a.B), 1));
            dc.DrawEllipse(glow, null, new Point(320, 320), rr, rr);
            for (int i = 0; i < Bars; i++)
            {
                double an = (double)i / Bars * Math.PI * 2 - Math.PI / 2 + tt * .15, len = 10 + level[i] * 150, cx = Math.Cos(an), cy = Math.Sin(an);
                var g = new LinearGradientBrush(b, a, new Point(320 + cx * rr, 320 + cy * rr), new Point(320 + cx * (rr + len), 320 + cy * (rr + len))) { MappingMode = BrushMappingMode.Absolute };
                dc.DrawLine(RoundPen(g, 7), new Point(320 + cx * (rr + 6), 320 + cy * (rr + 6)), new Point(320 + cx * (rr + 6 + len), 320 + cy * (rr + 6 + len)));
            }
        }

        // ------------------------------------------------------------------------------- text
        /// <summary>Glyph shapes to fill, each with its CSS text-shadow (0 none, 1 .outline, 2 the NZXT logo's).</summary>
        sealed class Ink
        {
            public readonly List<Tuple<GeometryGroup, Brush, int>> Parts = new List<Tuple<GeometryGroup, Brush, int>>();
            public double Text(FontFile f, string s, double size, double sp, double left, double baseline, Brush fill, int shadow)
            {
                var g = new GeometryGroup { FillRule = FillRule.Nonzero };
                f.Add(g, s, size, sp, left, baseline);
                Parts.Add(Tuple.Create(g, fill, shadow));
                return f.Width(s, size, sp);
            }
        }

        /// <summary>One centred line (text-align: center; the width includes the last letter-spacing, as in the browser).</summary>
        static void Center(Ink ink, FontFile f, string s, double size, double sp, double cx, double lineTop, double lineHeight, Brush fill, int shadow)
        {
            ink.Text(f, s, size, sp, cx - f.Width(s, size, sp) / 2, f.LineBaseline(lineTop, lineHeight, size), fill, shadow);
        }

        /// <summary>A centred line of plain and &lt;b&gt; runs in turn (Segoe UI Variable, line-height normal).</summary>
        void Runs(Ink ink, double cx, double lineTop, double size, Brush plain, Brush bold, params string[] parts)
        {
            double w = 0;
            for (int i = 0; i < parts.Length; i++) w += (i % 2 == 0 ? suv400 : suv700).Width(parts[i], size, 0);
            double x = cx - w / 2, baseline = suv400.LineBaseline(lineTop, suv400.Normal(size), size);
            for (int i = 0; i < parts.Length; i++) x += ink.Text(i % 2 == 0 ? suv400 : suv700, parts[i], size, 0, x, baseline, i % 2 == 0 ? plain : bold, 0);
        }

        /// <summary>A .num line (line-height .9) with its unit (Mochi.html): ° small at the top, % and GHz smaller and raised.</summary>
        void NumUnit(Ink ink, string key, FontFile nf, FontFile uf, double size, double sp, double cx, double lineTop, Brush numB, Brush unitB, int shadow)
        {
            var m = Mt(key); string v = Text(key); bool deg = m.Unit == "°";
            double us = (deg ? .45 : .3) * size, margin = deg ? 0 : .08 * us;
            double wn = nf.Width(v, size, sp), wu = uf.Width(m.Unit, us, sp), left = cx - (wn + margin + wu) / 2;
            double baseline = nf.ContentTop(lineTop, .9 * size, size) + nf.Asc(size);
            ink.Text(nf, v, size, sp, left, R(baseline), numB, shadow);
            ink.Text(uf, m.Unit, us, sp, left + wn + margin, deg ? uf.LineBaseline(lineTop, .9 * us, us) : R(baseline - .9 * us), unitB, shadow);
        }

        /// <summary>NZXT CAM's reading (Triple Infographic, Image/GIF): the number centred on x, its ° beside it, the label under.</summary>
        void Reading(Ink ink, string key, double x, double y, double size, double labelSize, double gap, FontFile nf, Brush numB, Brush labelB, bool canBeLong)
        {
            var m = Mt(key); string v = Text(key); bool deg = m.Unit == "°";
            if (canBeLong && m.Unit == "GHz") size *= .62;
            double us = .3 * size, margin = .08 * us, wn = nf.Width(v, size, -2), wu = deg ? 0 : mont700.Width(m.Unit, us, -2);
            double left = x - (wn + (deg ? 0 : margin + wu)) / 2, baseline = nf.ContentTop(y, size, size) + nf.Asc(size);
            ink.Text(nf, v, size, -2, left, R(baseline), numB, 1);
            if (deg) { double d = .32 * size; ink.Text(mont500, "°", d, -2, left + wn + .19 * d, mont500.Baseline(y + .3 * d, d), numB, 1); }
            else ink.Text(mont700, m.Unit, us, -2, left + wn + margin, R(baseline - .9 * us), numB, 1);
            Center(ink, mont700, m.Label, labelSize, 0, x, y + size + gap, labelSize, labelB, 1);
        }

        string[] SubRuns()
        {
            var unit = Mt(What).Unit;
            var kin = unit == "°" ? new[] { "cpu", "gpu", "liquid" } : unit == "%" ? new[] { "cpuload", "gpuload" } : new[] { "cpuclock", "gpuclock" };
            var parts = new List<string>();
            foreach (var k in kin.Where(k => k != What && data[k] != null))
            {
                var m = Mt(k);
                parts.Add((parts.Count > 0 ? "   " : "") + Regex.Replace(m.Label, " (load|clock)$", "") + " ");
                parts.Add(Text(k) + (m.Unit == "°" ? "°" : " " + m.Unit));
            }
            return parts.ToArray();
        }

        /// <summary>Every word and number of the design, placed where the page puts them.</summary>
        Ink Words(string time, string date)
        {
            var ink = new Ink();
            Brush white = Brushes.White, numB = numC != null ? Sb(numC.Value) : white, txtB = txtC != null ? Sb(txtC.Value) : null;
            Brush labelB = txtB ?? Sb(Colors.White, media ? .85 : .6), aB = Sb(a), bB = Sb(b);
            switch (page)
            {
                case "single":
                {
                    var m = Mt(What);
                    double size = m.Unit == "GHz" ? 168 : 230, L = .9 * size, labelTop, numTop, subTop;
                    var sub = style == "radial" ? SubRuns() : new string[0];
                    if (style == "radial2") { numTop = 320 - (L + 18 + 14 + 46) / 2; subTop = numTop + L + 18; labelTop = subTop + 14; }
                    else { labelTop = 320 - (46 + 10 + L + 18 + (sub.Length > 0 ? 35 : 0)) / 2; numTop = labelTop + 56; subTop = numTop + L + 18; }
                    Center(ink, suv600, m.Label.ToUpperInvariant(), 34, 6, 320, labelTop, 46, labelB, 0);
                    NumUnit(ink, What, suv700t, suv700, size, 0, 320, numTop, numB, aB, 1);
                    if (sub.Length > 0) Runs(ink, 320, subTop, 26, Sb(Colors.White, .72), bB, sub);
                    break;
                }
                case "duo":
                {
                    string ka = Pick("a", "cpu"), kb = Pick("b", "gpu");
                    if (style == "base")
                        foreach (var c in new[] { Tuple.Create(ka, 179.5), Tuple.Create(kb, 460.5) })
                        {
                            double size = Mt(c.Item1).Unit == "GHz" ? 104 : 150, L = .9 * size, top = 235 + (210 - (L + 8 + 42)) / 2;
                            NumUnit(ink, c.Item1, mont700t, mont700, size, -3, c.Item2, top, numB, numB, 1);
                            Center(ink, mont700, Mt(c.Item1).Label, 34, 0, c.Item2, top + L + 8, 42, txtB ?? white, 1);
                        }
                    else
                    {
                        foreach (var c in new[] { Tuple.Create(ka, 172.0), Tuple.Create(kb, 468.0) })
                        {
                            double size = Mt(c.Item1).Unit == "GHz" ? 76 : 108, L = .9 * size, top = 320 - (L + 38) / 2;
                            NumUnit(ink, c.Item1, suv700t, suv700, size, 0, c.Item2, top, numB, aB, 1);
                            Center(ink, suv600, Mt(c.Item1).Label.ToUpperInvariant(), 22, 6, c.Item2, top + L + 8, 30, labelB, 0);
                        }
                        if (ka != "liquid" && kb != "liquid") Runs(ink, 320, 516, 24, Sb(Colors.White, .75), bB, "Liquid ", Text("liquid"), "°");
                    }
                    break;
                }
                case "triple":
                case "media":
                {
                    if (page == "media" && Arg(q, "temps", "0") != "1") break;
                    var keys = page == "media" ? new[] { "cpu", "gpu", "liquid" } : new[] { Pick("a", "cpu"), Pick("b", "gpu"), Pick("c", "liquid") };
                    double[][] lay = { new double[] { 208, 195, 233, 37 }, new double[] { 502, 218, 74, 24 }, new double[] { 502, 360, 74, 24 } };
                    for (int i = 0; i < 3; i++)
                        Reading(ink, keys[i], lay[i][0], lay[i][1], lay[i][2], lay[i][3], page == "triple" && i == 0 ? 8 : 4,
                                page == "triple" ? mont700t : mont700, numB, txtB ?? white, page == "triple");
                    break;
                }
                case "clock":
                    Center(ink, suv700t, time, 170, -4, 320, 179.5, 170, white, 0);
                    Center(ink, suv400, date, 30, 2, 320, 359.5, 40, Sb(Colors.White, .7), 0);
                    Runs(ink, 320, 425.5, 26, Sb(Colors.White, .75), bB, "CPU ", Text("cpu") + "°", "   GPU ", Text("gpu") + "°", "   Liquid ", Text("liquid") + "°");
                    break;
                case "stats":
                {
                    Center(ink, suv700, "SYSTEM", 26, 10, 320, StatsTop, 35, aB, 0);
                    string[] labels = { "CPU", "GPU", "LIQ" };
                    for (int i = 0; i < 3; i++)
                    {
                        double row = StatsTop + 61 + i * (RowH + 18);
                        ink.Text(suv600, labels[i], 22, 4, 90, suv600.LineBaseline(row + (RowH - 30) / 2, 30, 22), labelB, 0);
                        var s = Text(StatKeys[i]) + "°";
                        ink.Text(suv700t, s, 58, 0, 550 - suv700t.Width(s, 58, 0), suv700t.LineBaseline(row, 52.2, 58), numB, 0);
                    }
                    break;
                }
                case "particles":
                    foreach (var s in sides)
                    {
                        var m = Mt(s.Key);
                        double size = m.Unit == "GHz" ? 68 : 96, L = .9 * size, top = 320 - (L + 38) / 2, cx = s.X0 == 0 ? 196 : 444;
                        NumUnit(ink, s.Key, suv700t, suv700, size, 0, cx, top, numB, aB, 1);
                        Center(ink, suv600, m.Label.ToUpperInvariant(), 22, 4, cx, top + L + 8, 30, labelB, 0);
                    }
                    break;
                case "audio":
                    if (quiet) Center(ink, suv700, "PLAY SOMETHING", 22, 8, 320, 305, 30, Sb(Colors.White, .6), 0);
                    break;
            }
            if (logo)
            {
                double w = 10 + mont800.Width("NZXT", 43, 10);      // text-indent 10px
                ink.Text(mont800, "NZXT", 43, 10, (S - w) / 2 + 10, mont800.Baseline(80, 43), logoC != null ? Sb(logoC.Value) : white, 2);
            }
            return ink;
        }

        /// <summary>The words with their shadows, drawn once per change (blurs are the slow part).</summary>
        static RenderTargetBitmap Bake(Ink ink)
        {
            var root = new ContainerVisual();
            foreach (var kind in new[] { 1, 2 })
            {
                var all = new GeometryGroup { FillRule = FillRule.Nonzero };
                foreach (var p in ink.Parts) if (p.Item3 == kind) all.Children.Add(p.Item1);
                if (all.Children.Count == 0) continue;
                all.Freeze();
                // .outline: four 2 px black copies + 0 0 8px rgba(0,0,0,.6); the logo: four 1 px + 0 2px 10px rgba(0,0,0,.5)
                var soft = new DrawingVisual { Effect = Blur(kind == 1 ? 4 : 5) };
                using (var dc = soft.RenderOpen())
                {
                    dc.PushTransform(new TranslateTransform(0, kind == 1 ? 0 : 2));
                    dc.DrawGeometry(Sb(Colors.Black, kind == 1 ? .6 : .5), null, all);
                    dc.Pop();
                }
                var hard = new DrawingVisual();
                double o = kind == 1 ? 2 : 1;
                using (var dc = hard.RenderOpen())
                    foreach (var v in new[] { new Vector(-o, -o), new Vector(o, -o), new Vector(-o, o), new Vector(o, o) })
                    { dc.PushTransform(new TranslateTransform(v.X, v.Y)); dc.DrawGeometry(Brushes.Black, null, all); dc.Pop(); }
                root.Children.Add(soft); root.Children.Add(hard);
            }
            var fills = new DrawingVisual();
            using (var dc = fills.RenderOpen()) foreach (var p in ink.Parts) dc.DrawGeometry(p.Item2, null, p.Item1);
            root.Children.Add(fills);
            var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root); rtb.Freeze();
            return rtb;
        }

        // ---------------------------------------------------------------------------- carousel
        sealed class Slide { public DesignScreen Screen; public double Shown; public int Frame; }
        readonly List<string> items;
        readonly double every = 10;
        Slide cur, prev;
        int shownCount;
        double nextSwitch;
        IDictionary<string, object> lastData;

        /// <summary>The designs in turn, each new one fading in over 0.8 s as the old fades out (two iframes over black).</summary>
        byte[] Carousel(double t)
        {
            if (items.Count == 0) { Array.Clear(pixels, 0, pixels.Length); for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; return pixels; }
            if (cur == null || (items.Count > 1 && t >= nextSwitch))
            {
                if (cur != null) { nextSwitch += every; if (prev != null) prev.Screen.Dispose(); }
                var url = "http://127.0.0.1:" + port + items[shownCount++ % items.Count];
                if (demo) url += (url.Contains("?") ? "&" : "?") + "demo=1";
                prev = cur;
                cur = new Slide { Screen = new DesignScreen(url), Shown = t, Frame = cur == null ? 1 : 1 - cur.Frame };
                if (lastData != null) cur.Screen.Readings(lastData);
            }
            double e = PetScreen.Curve(PetScreen.Ease, Math.Min(1, (t - cur.Shown) / .8));
            var pc = cur.Screen.Render(t);
            if (e >= 1 && prev != null) { prev.Screen.Dispose(); prev = null; }
            if (prev == null && e >= 1) { Buffer.BlockCopy(pc, 0, pixels, 0, pixels.Length); return pixels; }
            var pp = prev != null ? prev.Screen.Render(t) : null;
            // the iframe later in the page lies on top: frame 1 over frame 0
            bool newOnTop = cur.Frame == 1;
            double top = newOnTop ? e : 1 - e, under = newOnTop ? 1 - e : e;
            byte[] topPx = newOnTop ? pc : pp, underPx = newOnTop ? pp : pc;
            if (prev == null) under = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if ((i & 3) == 3) { pixels[i] = 255; continue; }
                double v = (topPx != null ? topPx[i] * top : 0) + (underPx != null ? underPx[i] * under * (1 - top) : 0);
                pixels[i] = (byte)Math.Min(255, v + .5);
            }
            return pixels;
        }

        [SelfTest]
        public static void Tests()
        {
            Check.That(Handles("http://127.0.0.1:47900/screens/single.html?show=cpu") && Handles("http://127.0.0.1:47900/screens/clock.html")
                       && !Handles("http://127.0.0.1:47900/screens/media.html?bg=%2Fmedia%2Fa.mp4") && !Handles("https://example.com/screens/clock.html")
                       && !Handles("http://127.0.0.1:8098/") && Native("http://127.0.0.1:8098/"),
                       "Cooler designs: which pages Mochi draws itself");
            Check.That(Handles("http://127.0.0.1:47900/screens/carousel.html?items=%2Fscreens%2Fclock.html%7C%2Fscreens%2Fduo.html")
                       && !Handles("http://127.0.0.1:47900/screens/carousel.html?items=%2Fscreens%2Fmedia.html%3Fbg%3D%252Fmedia%252Fa.webm"),
                       "Cooler designs: a carousel is drawn natively only if all its designs are");
            Check.That(Lift(Color.FromRgb(0x20, 0x10, 0)) == Color.FromRgb(205, 103, 0) && Lift(Colors.Black) == Colors.Black
                       && Lift(Color.FromRgb(0xFF, 0xB7, 0xC5)) == Color.FromRgb(0xFF, 0xB7, 0xC5), "Cooler designs: dark Lighting colours brightened");
        }
    }
}
