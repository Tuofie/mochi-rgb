// The Mochi companion on the Kraken LCD, drawn by Mochi itself: no browser, no web server, no internet.
// A faithful port of PC Mochi's cooler page (cooler/index.html): the same photo framing, readings, NZXT logo, the pet
// with every animation (timings and easing curves copied from its CSS), speech bubbles, hearts and emoji props.
// Drawn with WPF off-screen on the CPU (never the graphics card the desktop runs on), compressed to Q565 and sent over
// the Kraken's USB link by KrakenWorker as before.
// PC Mochi (when running) shares what it knows through %LOCALAPPDATA%\MochiRGB\companion-state.json (words, outfit,
// notes, idle/gaming); Mochi writes what the screen shows to companion-live.json (PC Mochi's temperature notes).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Mochi
{
    /// <summary>Windows' own colour emoji (Segoe UI Emoji's COLR layers), drawn as vector shapes.</summary>
    public static class ColorEmoji
    {
        static GlyphTypeface face;
        static Dictionary<int, int[]> bases;          // glyph -> first layer, layer count
        static int[] layers;                          // glyph, palette index pairs
        static Color[] palette;

        static int U16(byte[] b, long o) { return (b[o] << 8) | b[o + 1]; }
        static long U32(byte[] b, long o) { return ((long)b[o] << 24) | ((long)b[o + 1] << 16) | ((long)b[o + 2] << 8) | b[o + 3]; }

        static void Load()
        {
            if (face != null) return;
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
            var b = File.ReadAllBytes(path);
            var tables = new Dictionary<string, long>();
            for (int i = 0, n = U16(b, 4); i < n; i++) tables[System.Text.Encoding.ASCII.GetString(b, 12 + 16 * i, 4)] = U32(b, 12 + 16 * i + 8);
            long colr = tables["COLR"], cpal = tables["CPAL"];
            int nb = U16(b, colr + 2); long bo = colr + U32(b, colr + 4), lo = colr + U32(b, colr + 8); int nl = U16(b, colr + 12);
            bases = new Dictionary<int, int[]>();
            for (int i = 0; i < nb; i++) bases[U16(b, bo + 6 * i)] = new[] { U16(b, bo + 6 * i + 2), U16(b, bo + 6 * i + 4) };
            layers = new int[nl * 2];
            for (int i = 0; i < nl; i++) { layers[2 * i] = U16(b, lo + 4 * i); layers[2 * i + 1] = U16(b, lo + 4 * i + 2); }
            int entries = U16(b, cpal + 2); long rec = cpal + U32(b, cpal + 8); int first = U16(b, cpal + 12);
            palette = new Color[entries];
            for (int i = 0; i < entries; i++) { long o = rec + 4 * (first + i); palette[i] = Color.FromArgb(b[o + 3], b[o + 2], b[o + 1], b[o]); }
            face = new GlyphTypeface(new Uri(path));
        }

        public static double Advance(int cp) { Load(); ushort g; return face.CharacterToGlyphMap.TryGetValue(cp, out g) ? face.AdvanceWidths[g] : 1; }

        /// <summary>The emoji at size em, its baseline origin at (0,0).</summary>
        public static Drawing Draw(int cp, double em)
        {
            Load();
            var d = new DrawingGroup();
            ushort g;
            if (!face.CharacterToGlyphMap.TryGetValue(cp, out g)) return d;
            int[] rec;
            if (!bases.TryGetValue(g, out rec)) { d.Children.Add(new GeometryDrawing(Brushes.Black, null, face.GetGlyphOutline(g, em, em))); return d; }
            for (int i = rec[0]; i < rec[0] + rec[1]; i++)
            {
                int pi = layers[2 * i + 1];
                var brush = new SolidColorBrush(pi == 0xFFFF || pi >= palette.Length ? Colors.Black : palette[pi]);
                d.Children.Add(new GeometryDrawing(brush, null, face.GetGlyphOutline((ushort)layers[2 * i], em, em)));
            }
            d.Freeze();
            return d;
        }
    }

    /// <summary>Text drawn glyph by glyph from a bundled font file (CSS letter-spacing and line-height: 1 boxes).</summary>
    public class FontFile
    {
        public readonly GlyphTypeface Face;
        public FontFile(string path) { Face = new GlyphTypeface(new Uri(path)); }

        public double Width(string s, double size, double spacing)
        {
            double w = 0;
            foreach (char c in s) { ushort g; w += (Face.CharacterToGlyphMap.TryGetValue(c, out g) ? Face.AdvanceWidths[g] * size : size / 2) + spacing; }
            return w;
        }

        /// <summary>Baseline of a line-height: 1 box whose top is at top (half-leading, like the browser).</summary>
        // Like Chromium: the font's ascent and descent are rounded to whole pixels, half-leading floored, the baseline
        // snapped to a pixel (measured: this lands every reading on the browser's pixel rows).
        double Asc(double size) { return Math.Round(Face.Baseline * size, MidpointRounding.AwayFromZero); }
        double Desc(double size) { return Math.Round((Face.Height - Face.Baseline) * size, MidpointRounding.AwayFromZero); }

        /// <summary>Baseline of a line-height: 1 box whose top is at top.</summary>
        public double Baseline(double top, double size) { return Math.Round(top + Math.Floor((size - Asc(size) - Desc(size)) / 2) + Asc(size), MidpointRounding.AwayFromZero); }

        /// <summary>Baseline in a line-height: normal box (this font has no line gap).</summary>
        public double NormalBaseline(double top, double size) { return Math.Round(top + Asc(size), MidpointRounding.AwayFromZero); }

        public void Add(GeometryGroup into, string s, double size, double spacing, double left, double baseline)
        {
            double x = left;
            foreach (char c in s)
            {
                ushort g;
                if (!Face.CharacterToGlyphMap.TryGetValue(c, out g)) { x += size / 2 + spacing; continue; }
                var geo = Face.GetGlyphOutline(g, size, size).Clone();
                geo.Transform = new TranslateTransform(x, baseline);
                into.Children.Add(geo);
                x += Face.AdvanceWidths[g] * size + spacing;
            }
        }
    }

    public sealed class PetScreen : IDisposable
    {
        public const int S = 640;
        const double Floor = 590, PetPx = 116, RoamA = 172, RoamB = 352, PetTop = Floor - PetPx;

        // ------------------------------------------------------------------------------------ timing
        public static readonly double[] Linear = null, Ease = { .25, .1, .25, 1 }, EaseIn = { .42, 0, 1, 1 }, EaseOut = { 0, 0, .58, 1 },
                                        EaseInOut = { .42, 0, .58, 1 }, Pop = { .34, 1.56, .64, 1 }, JumpCurve = { .3, .7, .4, 1 };

        /// <summary>CSS cubic-bezier(x1, y1, x2, y2) at x.</summary>
        public static double Curve(double[] e, double x)
        {
            if (e == null || x <= 0 || x >= 1) return x <= 0 ? 0 : x >= 1 ? 1 : x;
            double lo = 0, hi = 1, s = x;
            for (int i = 0; i < 24; i++)
            {
                s = (lo + hi) / 2;
                double bx = 3 * (1 - s) * (1 - s) * s * e[0] + 3 * (1 - s) * s * s * e[2] + s * s * s;
                if (bx < x) lo = s; else hi = s;
            }
            return 3 * (1 - s) * (1 - s) * s * e[1] + 3 * (1 - s) * s * s * e[3] + s * s * s;
        }

        /// <summary>A keyframe track (offset, value pairs) at progress p, the easing applied per segment like CSS.</summary>
        public static double Track(double p, double[] e, params double[] kv)
        {
            for (int i = 0; i + 3 < kv.Length; i += 2)
                if (p <= kv[i + 2] || i + 4 >= kv.Length)
                {
                    double span = kv[i + 2] - kv[i], u = span <= 0 ? 1 : Math.Max(0, Math.Min(1, (p - kv[i]) / span));
                    return kv[i + 1] + (kv[i + 3] - kv[i + 1]) * Curve(e, u);
                }
            return kv[1];
        }

        /// <summary>Progress of a CSS animation started at start, or -1 when it isn't running (no fill-mode).</summary>
        static double Phase(double t, double start, double dur, double delay = 0, double iters = double.PositiveInfinity, bool alternate = false)
        {
            double el = (t - start - delay) / dur;
            if (el < 0 || el >= iters) return -1;
            double it = Math.Floor(el), p = el - it;
            return alternate && ((long)it & 1) == 1 ? 1 - p : p;
        }

        class Tr        // a CSS transition
        {
            double from, to, start = -99, dur; readonly double[] ease;
            public Tr(double value, double dur, double[] ease) { from = to = value; this.dur = dur; this.ease = ease; }
            public double At(double t) { return from + (to - from) * Curve(ease, Math.Min(1, Math.Max(0, (t - start) / dur))); }
            /// <summary>Head for target from wherever it is now (newDur: a transition time set just before, like --walk).</summary>
            public void Set(double t, double target, double newDur = -1) { if (target == to && newDur < 0) return; from = At(t); to = target; start = t; if (newDur > 0) dur = newDur; }
        }

        class Slot { public string Name = ""; public double Start; public void Set(string n, double t) { if (n != Name) { Name = n; Start = t; } } }

        // -------------------------------------------------------------------------------- state
        readonly Random rnd = new Random();
        double T, t0, wakeAt;
        IEnumerator<double> life;
        readonly Dictionary<string, double> cls = new Dictionary<string, double>();
        readonly List<KeyValuePair<string, string>> queue = new List<KeyValuePair<string, string>>();
        double x = 260;
        readonly Tr left = new Tr(260, 2, Linear), flip = new Tr(1, .3, Ease), car = new Tr(0, .3, Ease), bubbleOp = new Tr(0, .25, Ease), bubbleScale = new Tr(.4, .4, Pop);
        readonly Slot bounce = new Slot(), bodyAnim = new Slot(), eyeAnim = new Slot(), armAnim = new Slot(), carAnim = new Slot();
        int sceneNumber; string lastScene = ""; List<string> sceneBag = new List<string>(); bool wasGaming;
        readonly Dictionary<string, object> state = new Dictionary<string, object>
        {
            // neutral words for when PC Mochi isn't sharing its own
            { "messages", new object[] { "Hi!", "Mwah!", "Have a great day" } }, { "special", new object[0] }, { "outfit", "" }, { "note", null }, { "now", null },
        };
        string outfit = ""; readonly HashSet<string> gear = new HashSet<string>();
        string shownNow = ""; double lastHot = -1e9;
        string[] readings = { "0", "0", "0" };
        bool readingsDirty = true;

        class Heart { public double Born, Left, Dx, Dy, Life; public Brush Fill; }
        readonly List<Heart> hearts = new List<Heart>();

        // bubble
        ImageSource bubbleImg; double bubbleX, bubbleY, bubbleW, bubbleH; bool bubbleOnLeft; string bubbleText = "";

        // drawing
        readonly FontFile mont500, mont700, mont800;
        readonly RenderTargetBitmap frame = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
        RenderTargetBitmap textLayer, baseLayer;
        readonly byte[] pixels = new byte[S * S * 4];
        readonly string photoArg; readonly int zoom, fx, fy;
        string photoPath; List<BitmapSource> photoFrames; List<double> photoDelays; double photoTotal;
        Brush skin; Brush carPaint;
        readonly Dictionary<string, ImageSource> props = new Dictionary<string, ImageSource>();
        readonly Dictionary<string, double> propWidth = new Dictionary<string, double>();
        ImageSource zzzImg; double zzzW, zzzH;
        double nextState, nextLive;
        readonly string shared;

        public static bool Handles(string url)
        {
            if (url == null || !url.StartsWith(ScreenFraming.CompanionUrl)) return false;
            var rest = url.Substring(ScreenFraming.CompanionUrl.Length);
            return rest == "" || rest.StartsWith("?") || rest.StartsWith("#") || rest.StartsWith("index.html");
        }

        public PetScreen(string url, string sharedDir = null)
        {
            var fonts = Path.Combine(App.Here, "assets", "fonts");
            mont500 = new FontFile(Path.Combine(fonts, "Montserrat-Medium.ttf"));
            mont700 = new FontFile(Path.Combine(fonts, "Montserrat-Bold.ttf"));
            mont800 = new FontFile(Path.Combine(fonts, "Montserrat-ExtraBold.ttf"));
            shared = sharedDir ?? Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "MochiRGB");
            var q = ScreenFraming.Query(url);
            photoArg = q.ContainsKey("photo") ? q["photo"][0] : null;
            Func<string, int> frameValue = k => int.Parse(ScreenFraming.Normalize(k, q.ContainsKey(k) ? q[k][0] : ScreenFraming.Frame[k][2].ToString()));
            zoom = frameValue("zoom"); fx = frameValue("frame_x"); fy = frameValue("frame_y");
            Tint();
            BuildProps();
            life = Life().GetEnumerator();
        }

        // ------------------------------------------------------------------------------ the photo
        /// <summary>Mochi RGB's own picture (?photo=http://127.0.0.1:port/media/name), else PC Mochi's cooler photo.</summary>
        string PhotoFile()
        {
            if (photoArg != null)
            {
                int m = photoArg.IndexOf("/media/", StringComparison.Ordinal);
                if (m >= 0 && System.Text.RegularExpressions.Regex.IsMatch(photoArg, @"^http://(127\.0\.0\.1|localhost):\d+/media/"))
                {
                    var name = Uri.UnescapeDataString(photoArg.Substring(m + 7).Split('?', '#')[0]);
                    if (Designs.MediaOk(name)) return Path.Combine(Designs.MediaDir, name);
                }
                return null;
            }
            var p = state.ContainsKey("photo") ? state["photo"] as string : null;
            return p != null && File.Exists(p) ? p : null;
        }

        void LoadPhoto()
        {
            var path = PhotoFile();
            if (path == photoPath && photoFrames != null) return;
            photoPath = path; photoFrames = new List<BitmapSource>(); photoDelays = new List<double>(); photoTotal = 0;
            if (path == null) return;
            try
            {
                BitmapDecoder dec;
                using (var fs = File.OpenRead(path)) dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (dec is GifBitmapDecoder && dec.Frames.Count > 1) ComposeGif(dec);
                else { photoFrames.Add(Oriented(dec.Frames[0])); photoDelays.Add(1); }
                photoTotal = photoDelays.Sum();
                // Framed and scaled once: drawing the full-size picture every frame was most of the work.
                if (photoFrames.Count <= 90) photoFrames = photoFrames.Select(Framed).ToList();
                baseLayer = null;
            }
            catch (Exception e) { App.Log("screen: picture " + Path.GetFileName(path) + ": " + e.Message); photoFrames.Clear(); photoDelays.Clear(); }
        }

        /// <summary>The browser turns photos the way the camera's EXIF note says.</summary>
        static BitmapSource Oriented(BitmapFrame f)
        {
            int o = 1;
            try { var md = f.Metadata as BitmapMetadata; var v = md != null ? md.GetQuery("/app1/ifd/{ushort=274}") : null; if (v != null) o = Convert.ToInt32(v); }
            catch (Exception) { }
            double angle = o == 3 ? 180 : o == 6 ? 90 : o == 8 ? 270 : 0;
            if (angle == 0) { f.Freeze(); return f; }
            var t = new TransformedBitmap(f, new RotateTransform(angle)); t.Freeze(); return t;
        }

        static T Meta<T>(BitmapFrame f, string q, T fallback)
        {
            try { var md = f.Metadata as BitmapMetadata; var v = md != null ? md.GetQuery(q) : null; return v != null ? (T)Convert.ChangeType(v, typeof(T)) : fallback; }
            catch (Exception) { return fallback; }
        }

        /// <summary>Animated GIF frames composed like a browser does (offsets, disposal, 10 ms delays become 100 ms).</summary>
        void ComposeGif(BitmapDecoder dec)
        {
            int w = Meta<int>(dec.Frames[0], "/logscrdesc/Width", dec.Frames[0].PixelWidth), h = Meta<int>(dec.Frames[0], "/logscrdesc/Height", dec.Frames[0].PixelHeight);
            try { var md = dec.Metadata; if (md != null) { w = Convert.ToInt32(md.GetQuery("/logscrdesc/Width")); h = Convert.ToInt32(md.GetQuery("/logscrdesc/Height")); } } catch (Exception) { }
            BitmapSource canvas = null;
            foreach (var f in dec.Frames.Take(300))   // shortcut: longer GIFs stop at 300 frames, raise if someone needs more
            {
                int l = Meta<int>(f, "/imgdesc/Left", 0), top = Meta<int>(f, "/imgdesc/Top", 0), disposal = Meta<int>(f, "/grctlext/Disposal", 0);
                double delay = Meta<int>(f, "/grctlext/Delay", 10) / 100.0;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                    if (canvas != null) dc.DrawImage(canvas, new Rect(0, 0, w, h));
                    dc.DrawImage(f, new Rect(l, top, f.PixelWidth, f.PixelHeight));
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv); rtb.Freeze();
                photoFrames.Add(rtb); photoDelays.Add(delay <= .01 ? .1 : delay);
                if (disposal == 2)
                {
                    var clear = new DrawingVisual();
                    using (var dc = clear.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                        dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(new Rect(l, top, f.PixelWidth, f.PixelHeight))));
                        dc.DrawImage(rtb, new Rect(0, 0, w, h));
                        dc.Pop();
                    }
                    var c2 = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); c2.Render(clear); c2.Freeze(); canvas = c2;
                }
                else if (disposal != 3) canvas = rtb;
            }
        }

        BitmapSource Framed(BitmapSource img)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen()) { dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, S, S)); DrawFramed(dc, img); }
            var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv); rtb.Freeze();
            return rtb;
        }

        void DrawFramed(DrawingContext dc, BitmapSource img)
        {
            if (img.PixelWidth == S && img.PixelHeight == S && img is RenderTargetBitmap) { dc.DrawImage(img, new Rect(0, 0, S, S)); return; }
            double w = img.PixelWidth, h = img.PixelHeight, s = Math.Max(S / w, S / h), dw = w * s, dh = h * s;
            double px = fx / 100.0, py = fy / 100.0;
            dc.PushTransform(new ScaleTransform(zoom / 100.0, zoom / 100.0, S * px, S * py));
            dc.DrawImage(img, new Rect((S - dw) * px, (S - dh) * py, dw, dh));
            dc.Pop();
        }

        void DrawPhoto(DrawingContext dc, double t)
        {
            if (photoFrames == null || photoFrames.Count == 0) return;
            var img = photoFrames[0];
            if (photoFrames.Count > 1)
            {
                double at = (t - t0) % photoTotal;
                for (int i = 0; i < photoDelays.Count; i++) { if (at < photoDelays[i]) { img = photoFrames[i]; break; } at -= photoDelays[i]; }
            }
            DrawFramed(dc, img);
        }

        // ------------------------------------------------------------------------- readings + logo
        static readonly double[][] Layout = { new double[] { 208, 195, 233, 37, 6 }, new double[] { 502, 218, 74, 24, 2 }, new double[] { 502, 360, 74, 24, 2 } };
        static readonly string[] Labels = { "CPU", "GPU", "Liquid" };

        void BuildTextLayer()
        {
            var readingsGeo = new GeometryGroup { FillRule = FillRule.Nonzero };
            for (int i = 0; i < 3; i++)
            {
                double cx = Layout[i][0], top = Layout[i][1], size = Layout[i][2], lsize = Layout[i][3], gap = Layout[i][4];
                string v = readings[i];
                double w = mont700.Width(v, size, -2), l = cx - w / 2;
                mont700.Add(readingsGeo, v, size, -2, l, mont700.Baseline(top, size));
                double d = .32 * size, dTop = top + .3 * d;
                mont500.Add(readingsGeo, "°", d, 0, l + w + .19 * d, mont500.Baseline(dTop, d));
                double lw = mont700.Width(Labels[i], lsize, 0);
                mont700.Add(readingsGeo, Labels[i], lsize, 0, cx - lw / 2, mont700.Baseline(top + size + gap, lsize));
            }
            var logoGeo = new GeometryGroup { FillRule = FillRule.Nonzero };
            double logoW = 10 + mont800.Width("NZXT", 43, 10);
            mont800.Add(logoGeo, "NZXT", 43, 10, S / 2.0 - logoW / 2 + 10, mont800.NormalBaseline(80, 43));
            readingsGeo.Freeze(); logoGeo.Freeze();

            var root = new ContainerVisual();
            var glow = new DrawingVisual { Effect = new BlurEffect { Radius = 3, KernelType = KernelType.Gaussian } };
            using (var dc = glow.RenderOpen()) dc.DrawGeometry(Brushes.Black, null, readingsGeo);
            var sharp = new DrawingVisual();
            using (var dc = sharp.RenderOpen())
            {
                foreach (var g in new Geometry[] { readingsGeo, logoGeo })
                    foreach (var o in new[] { new Vector(-1, -1), new Vector(1, -1), new Vector(-1, 1), new Vector(1, 1) })
                    { dc.PushTransform(new TranslateTransform(o.X, o.Y)); dc.DrawGeometry(Brushes.Black, null, g); dc.Pop(); }
                dc.DrawGeometry(Brushes.White, null, readingsGeo);
                dc.DrawGeometry(Brushes.White, null, logoGeo);
            }
            root.Children.Add(glow); root.Children.Add(sharp);
            var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root); rtb.Freeze();
            textLayer = rtb; readingsDirty = false; baseLayer = null;
        }

        /// <summary>CPU, GPU and liquid temperature from NZXT's web-integration shape (Monitoring.Data).</summary>
        public static double?[] Temperatures(IDictionary<string, object> data)
        {
            Func<object, object> first = list =>
            {
                var a = list as System.Collections.IEnumerable;
                if (a == null || list is string) return null;
                foreach (var o in a) { var d = o as IDictionary<string, object>; object v; return d != null && d.TryGetValue("temperature", out v) ? v : null; }
                return null;
            };
            object cpus, gpus, kr, liquid = null;
            data.TryGetValue("cpus", out cpus); data.TryGetValue("gpus", out gpus); data.TryGetValue("kraken", out kr);
            var kd = kr as IDictionary<string, object>; if (kd != null) kd.TryGetValue("liquidTemperature", out liquid);
            return new[] { first(cpus), first(gpus), liquid }.Select(o =>
            {
                double v;
                return o != null && double.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                       && !double.IsNaN(v) && !double.IsInfinity(v) ? v : (double?)null;
            }).ToArray();
        }

        public void Readings(IDictionary<string, object> data) { var v = Temperatures(data); Readings(v[0], v[1], v[2]); }

        public void Readings(double? cpu, double? gpu, double? liquid)
        {
            var values = new[] { cpu, gpu, liquid };
            for (int i = 0; i < 3; i++)
            {
                if (values[i] == null) continue;
                double v = values[i].Value;
                if (i == 0 && v >= 75 && T - lastHot > 600) { lastHot = T; queue.Insert(0, new KeyValuePair<string, string>("hot", null)); }
                var s = Math.Round(v, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);     // JS Math.round
                if (s != readings[i]) { readings[i] = s; readingsDirty = true; }
            }
        }

        // ----------------------------------------------------------------------------- PC Mochi
        void ReadShared()
        {
            try
            {
                var file = Path.Combine(shared, "companion-state.json");
                if (!File.Exists(file)) return;
                var s = J.Obj(Store.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file, System.Text.Encoding.UTF8)));
                foreach (var kv in s) state[kv.Key] = kv.Value;
                outfit = Str("outfit");
                Dress(); Tint();
                string now = Str("now");
                var nowKey = Str("nowId", "0") + "|" + now;
                if (now != "" && nowKey != shownNow)
                {
                    shownNow = nowKey;
                    var a = Str("nowAction");
                    queue.Insert(0, new KeyValuePair<string, string>(a == "cheer" ? "cheer" : a == "kiss" ? "kissSay" : "talk", now));
                }
                if (photoArg == null) LoadPhoto();
            }
            catch (Exception) { }      // half-written or unreadable: the next read gets it
        }

        void WriteLive()
        {
            try
            {
                Directory.CreateDirectory(shared);
                var tmp = Path.Combine(shared, "companion-live.json.tmp");
                File.WriteAllText(tmp, Store.Json.Serialize(new Dictionary<string, object>
                {
                    { "cpu", readings[0] }, { "gpu", readings[1] }, { "liquid", readings[2] }, { "bubble", bubbleTarget ? bubbleText : "" },
                    { "at", (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds },
                }));
                var dest = Path.Combine(shared, "companion-live.json");
                if (File.Exists(dest)) File.Replace(tmp, dest, null); else File.Move(tmp, dest);
            }
            catch (Exception) { }
        }

        string Str(string k, string fallback = "") { object v; return state.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : fallback; }
        List<string> List(string k)
        {
            object v; var a = state.TryGetValue(k, out v) ? v as System.Collections.IEnumerable : null;
            return a == null || v is string ? new List<string>() : a.Cast<object>().Where(o => o != null).Select(o => o.ToString()).ToList();
        }
        bool Flag(string k) { object v; return state.TryGetValue(k, out v) && v is bool && (bool)v; }

        void Dress()
        {
            var hats = List("headwear");
            var hat = hats.Count > 0 ? hats[sceneNumber % hats.Count] : "";
            var wearing = List("gearNow");
            gear.Clear();
            foreach (var g in new[] { "flower", "headset", "crown", "tuft", "beret", "bunny" }) if (g == hat || wearing.Contains(g)) gear.Add(g);
        }

        static string Mix(string a, string b, double t)
        {
            int p = Convert.ToInt32(a.Substring(1), 16), q = Convert.ToInt32(b.Substring(1), 16);
            var o = "#";
            foreach (var s in new[] { 16, 8, 0 }) o += ((int)Math.Round(((p >> s) & 255) * (1 - t) + ((q >> s) & 255) * t, MidpointRounding.AwayFromZero)).ToString("x2");
            return o;
        }

        static Color Hex(string h) { return (Color)ColorConverter.ConvertFromString(h); }
        static readonly Dictionary<string, Brush> brushes = new Dictionary<string, Brush>();
        static Brush B(string hex, double opacity = 1)
        {
            var key = hex + "/" + opacity;
            Brush b;
            if (!brushes.TryGetValue(key, out b)) { b = new SolidColorBrush(Hex(hex)) { Opacity = opacity }; b.Freeze(); brushes[key] = b; }
            return b;
        }

        void Tint()
        {
            var color = Str("bodyColor");
            if (!System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$")) color = "#ffc4e1";
            var carColor = Str("carColor");
            if (!System.Text.RegularExpressions.Regex.IsMatch(carColor, "^#[0-9a-fA-F]{6}$")) carColor = "#ffc4e1";
            var g = new LinearGradientBrush(Hex(Mix("#fffafd", color, .36)), Hex(Mix("#fff7fa", color, .82)), new Point(0, 0), new Point(0, 1));
            g.Freeze(); skin = g;
            carPaint = B(carColor);
        }

        // --------------------------------------------------------------------------- Mochi's life
        bool Has(string c) { return cls.ContainsKey(c); }
        void Add(string c) { if (!cls.ContainsKey(c)) cls[c] = T; }
        void Remove(string c) { cls.Remove(c); }
        double Rand() { return rnd.NextDouble(); }

        IEnumerable<double> Life()
        {
            while (true)
            {
                string act, text = null;
                if (queue.Count > 0) { act = queue[0].Key; text = queue[0].Value; queue.RemoveAt(0); } else act = Pick();
                if (act == "walk") Add("walking");
                sceneNumber++;
                Dress();
                foreach (var w in Act(act, text)) yield return w;
                Remove("walking");
                yield return .4;
            }
        }

        string Pick()
        {
            if (Flag("idle")) return "sleep";      // PC idle for 5+ minutes: Mochi naps too
            bool gaming = Flag("gaming");
            if (sceneBag.Count == 0 || wasGaming != gaming)
            {
                sceneBag = new List<string> { "walk", "wave", "dance", "drive", "jump", "kiss", "snack", "story", "stars", "doodle", "garden", "butterfly", gaming ? "cheer" : "idle" };
                wasGaming = gaming;
            }
            var choices = sceneBag.Where(s => s != lastScene).ToList();
            if (choices.Count == 0) choices = sceneBag;
            lastScene = choices[rnd.Next(choices.Count)];
            sceneBag.Remove(lastScene);
            return lastScene;
        }

        string Words()
        {
            var note = Str("note");
            if (note != "" && Rand() < .4) return note;
            var game = Str("game");
            if (Flag("gaming") && game != "" && Rand() < .4)
                return new[] { "Go go go!", "You got this in " + game + "!", game + " time!", "Mochi is cheering for you" }[rnd.Next(4)];
            var special = List("special");
            var pool = special.Count > 0 && Rand() < .5 ? special : List("messages");
            return pool.Count > 0 ? pool[rnd.Next(pool.Count)] : "";
        }

        IEnumerable<double> Act(string act, string text)
        {
            switch (act)
            {
                case "idle": yield return 3 + Rand() * 3; break;
                case "walk":
                    foreach (var w in WalkTo(RoamA + Rand() * (RoamB - RoamA), 2.6)) yield return w;
                    Remove("walking"); break;
                case "snack": foreach (var w in Prop("snacking", "Bubble tea break!")) yield return w; break;
                case "story": foreach (var w in Prop("reading", "One more page...")) yield return w; break;
                case "stars": foreach (var w in Prop("stargazing", "Make a wish!")) yield return w; break;
                case "doodle": foreach (var w in Prop("doodling", "A little drawing!")) yield return w; break;
                case "garden": foreach (var w in Prop("gardening", "Grow, little sprout!")) yield return w; break;
                case "butterfly": foreach (var w in Prop("butterfly", "Hello, butterfly!")) yield return w; break;
                case "drive":
                {
                    Add("driving");
                    yield return .5;
                    double far = x < 262 ? RoamB : RoamA;
                    foreach (var w in WalkTo(far, 2.2)) yield return w;
                    foreach (var w in WalkTo(far == RoamB ? RoamA : RoamB, 2.6)) yield return w;
                    foreach (var w in WalkTo(262, 1.4)) yield return w;
                    yield return .4;
                    Remove("driving"); break;
                }
                case "dance": Add("dancing"); yield return 4.5; Remove("dancing"); break;
                case "jump": Add("jumping"); Hearts(3); yield return 1.5; Remove("jumping"); break;
                case "sleep": Add("sleeping"); yield return 9; Remove("sleeping"); Add("jumping"); yield return .8; break;
                case "wave": Add("waving"); foreach (var w in Say(Words(), 4.5)) yield return w; Remove("waving"); break;
                case "kiss": Add("kissing"); Hearts(5); foreach (var w in Say("Mwah!", 2.6)) yield return w; Remove("kissing"); break;
                case "hot":
                    Add("hot");
                    foreach (var w in Say(new[] { "Phew, it's hot in here!", "CPU is working hard!", "Fanning the CPU..." }[rnd.Next(3)], 5)) yield return w;
                    yield return 2.5; Remove("hot"); break;
                case "cheer": Add("jumping"); Hearts(5); foreach (var w in Say(text ?? "Go go go!", 5)) yield return w; Remove("jumping"); break;
                case "kissSay": Add("kissing"); Hearts(6); foreach (var w in Say(text, 5)) yield return w; Remove("kissing"); break;
                case "talk": Add("waving"); foreach (var w in Say(text ?? Words(), 5.5)) yield return w; Remove("waving"); break;
                default: yield return 1; break;
            }
        }

        IEnumerable<double> Prop(string name, string text)
        {
            Add(name);
            foreach (var w in Say(text, 4.3)) yield return w;
            Remove(name);
        }

        IEnumerable<double> WalkTo(double target, double secs)
        {
            target = Math.Max(RoamA, Math.Min(RoamB, target));
            if (target < x) Add("faceLeft"); else Remove("faceLeft");
            left.Set(T, target, secs);
            x = target;
            yield return secs;
        }

        bool bubbleTarget;
        IEnumerable<double> Say(string text, double secs)
        {
            ShowBubble(text);
            yield return secs;
            bubbleTarget = false;
            bubbleOp.Set(T, 0); bubbleScale.Set(T, .4);
        }

        void Hearts(int n)
        {
            var colors = new[] { "#FF5E9C", "#FF8FB1", "#FF4D6D", "#FFB3C7", "#E77BFF", "#FF7AB8" };
            for (int i = 0; i < n; i++)
                hearts.Add(new Heart { Born = T + i * .2, Left = x + 45, Dx = (Rand() - .5) * 90, Dy = -50 - Rand() * 40, Life = 1.6 + Rand() * .6, Fill = B(colors[i % colors.Length]) });
        }

        // ----------------------------------------------------------------------------- the bubble
        static readonly Typeface SegoeUi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Typeface SegoeUiBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        static FormattedText Ft(string s, Typeface tf, double size, Brush b)
        {
#pragma warning disable 618
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
        }

        void ShowBubble(string text)
        {
            text = text ?? "";
            bool facingLeft = Has("faceLeft");
            // Room beside the pet and its prop, inside the round screen along the caption row (the page's numbers).
            double leftEdge = 108, rightEdge = 532, leftEnd = x - (facingLeft ? 44 : 14), rightStart = x + (facingLeft ? 130 : 159);
            double leftRoom = leftEnd - leftEdge, rightRoom = rightEdge - rightStart;
            bubbleOnLeft = leftRoom >= rightRoom;
            double maxW = Math.Max(29, Math.Min(170, bubbleOnLeft ? leftRoom : rightRoom)), inner = maxW - 28;
            var ink = B("#3a2c3a");
            double natural = Ft(text, SegoeUi, 17, ink).WidthIncludingTrailingWhitespace;
            var ft = Ft(text, SegoeUi, 17, ink);
            ft.MaxTextWidth = inner; ft.LineHeight = 18; ft.MaxLineCount = 3; ft.Trimming = TextTrimming.CharacterEllipsis; ft.TextAlignment = TextAlignment.Center;
            bubbleW = natural <= inner ? Math.Ceiling(natural) + 28 : maxW;
            int lines = Math.Max(1, (int)Math.Round(ft.Height / 18));
            bubbleH = lines * 18 + 16;
            bubbleX = bubbleOnLeft ? leftEnd - bubbleW : rightStart;
            bubbleY = Floor - 108;
            ft.MaxTextWidth = bubbleW - 28;

            const double pad = 24;
            var v = new DrawingVisual { Effect = new DropShadowEffect { Color = Colors.Black, Opacity = .35, BlurRadius = 12, ShadowDepth = 3, Direction = 270 } };
            using (var dc = v.RenderOpen())
            {
                double r = Math.Min(18, bubbleH / 2);
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(pad, pad, bubbleW, bubbleH), r, r);
            }
            var textV = new DrawingVisual();
            using (var dc = textV.RenderOpen()) dc.DrawText(ft, new Point(pad + 14, pad + 8));
            var root = new ContainerVisual(); root.Children.Add(v); root.Children.Add(textV);
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(bubbleW + 2 * pad), (int)Math.Ceiling(bubbleH + 2 * pad), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root); rtb.Freeze();
            bubbleImg = rtb; bubbleText = text; bubbleTarget = true;
            bubbleOp.Set(T, 1); bubbleScale.Set(T, 1);
        }

        // ---------------------------------------------------------------------- emoji props, zzz
        static readonly string[][] PropDefs =
        {   // class, emoji, top inside the pet box (bottom: 0 / 4% / 66% / 64% of 116 px)
            new[] { "snacking", "1F9CB", "0" }, new[] { "reading", "1F4D6", "4.64" }, new[] { "stargazing", "2B50", "76.56" },
            new[] { "doodling", "1F3A8", "0" }, new[] { "gardening", "1FAB4", "0" }, new[] { "butterfly", "1F98B", "74.24" },
        };

        void BuildProps()
        {
            var ui = new GlyphTypeface(new Uri(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf")));
            double baseline = (38 - ui.Height * 38) / 2 + ui.Baseline * 38;      // the line box is Segoe UI's (the emoji is a fallback glyph)
            foreach (var p in PropDefs)
            {
                int cp = Convert.ToInt32(p[1], 16);
                double w = ColorEmoji.Advance(cp) * 38;
                const double pad = 10;
                var v = new DrawingVisual { Effect = new DropShadowEffect { Color = Hex("#352437"), Opacity = 1, BlurRadius = 6, ShadowDepth = 2, Direction = 270 } };
                using (var dc = v.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w + 2 * pad, 38 + 2 * pad));
                    dc.PushTransform(new TranslateTransform(pad, pad + baseline));
                    dc.DrawDrawing(ColorEmoji.Draw(cp, 38));
                    dc.Pop();
                }
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(w + 2 * pad), (int)Math.Ceiling(38 + 2 * pad), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(v); rtb.Freeze();
                props[p[0]] = rtb; propWidth[p[0]] = w;
            }
            var z = Ft("z Z", SegoeUiBold, 22, Brushes.White);
            zzzW = z.WidthIncludingTrailingWhitespace; zzzH = 22 * new FontFamily("Segoe UI").LineSpacing;
            var zr = new ContainerVisual();
            var zg = new DrawingVisual { Effect = new BlurEffect { Radius = 5, KernelType = KernelType.Gaussian } };
            using (var dc = zg.RenderOpen()) dc.DrawGeometry(Brushes.Black, null, z.BuildGeometry(new Point(10, 10 + (zzzH - z.Height) / 2)));
            var zt = new DrawingVisual();
            using (var dc = zt.RenderOpen()) dc.DrawText(z, new Point(10, 10 + (zzzH - z.Height) / 2));
            zr.Children.Add(zg); zr.Children.Add(zt);
            var zb = new RenderTargetBitmap((int)Math.Ceiling(zzzW + 20), (int)Math.Ceiling(zzzH + 20), 96, 96, PixelFormats.Pbgra32);
            zb.Render(zr); zb.Freeze(); zzzImg = zb;
        }

        // ------------------------------------------------------------------------------- shapes
        static readonly Dictionary<string, Geometry> paths = new Dictionary<string, Geometry>();
        static Geometry P(string d)
        {
            Geometry g;
            if (!paths.TryGetValue(d, out g)) { g = Geometry.Parse("F1 " + d); g.Freeze(); paths[d] = g; }     // SVG fills non-zero
            return g;
        }
        static readonly Dictionary<string, Pen> pens = new Dictionary<string, Pen>();
        static Pen Pn(string hex, double w, double op = 1, bool round = false)
        {
            var key = hex + w + op + round; Pen p;
            if (!pens.TryGetValue(key, out p))
            {
                p = new Pen(B(hex, op), w);
                if (round) { p.StartLineCap = p.EndLineCap = PenLineCap.Round; p.LineJoin = PenLineJoin.Round; }
                p.Freeze(); pens[key] = p;
            }
            return p;
        }
        static void R(DrawingContext dc, double x, double y, double w, double h, double r, Brush f, Pen p = null) { dc.DrawRoundedRectangle(f, p, new Rect(x, y, w, h), r, r); }
        static void C(DrawingContext dc, double cx, double cy, double r, Brush f, Pen p = null) { dc.DrawEllipse(f, p, new Point(cx, cy), r, r); }
        static void El(DrawingContext dc, double cx, double cy, double rx, double ry, Brush f, Pen p = null) { dc.DrawEllipse(f, p, new Point(cx, cy), rx, ry); }
        static void Push(DrawingContext dc, Matrix m) { dc.PushTransform(new MatrixTransform(m)); }
        static Matrix About(Matrix inner, double ox, double oy) { var m = new Matrix(); m.Translate(-ox, -oy); m.Append(inner); m.Translate(ox, oy); return m; }
        static Matrix M(double tx = 0, double ty = 0, double rot = 0, double sx = 1, double sy = 1, bool rotateFirst = false)
        {   // CSS "translate() rotate() scale()" (or "rotate() translate()") as one matrix
            var m = new Matrix();
            m.Scale(sx, sy);
            if (rotateFirst) { m.Translate(tx, ty); m.Rotate(rot); }
            else { m.Rotate(rot); m.Translate(tx, ty); }
            return m;
        }

        const string HeartD = "M24 42C4 28 0 18 2 11 5 1 19-1 24 11 29-1 43 1 46 11 48 18 44 28 24 42Z";
        const string Sparkle = "M13 0Q15 11 26 13 15 15 13 26 11 15 0 13 11 11 13 0Z";

        Pen skinPen { get { return Pn("#000000", 2, .08); } }

        void DrawPetSvg(DrawingContext dc, double t)
        {
            // sparkles (always twinkling, from page load)
            foreach (var s in new[] { new[] { -24.0, 18, 0 }, new[] { 160.0, 4, .5 } })
            {
                double p = Phase(t, t0, 2.1, s[2]);
                if (p < 0) continue;
                double op = Track(p, EaseInOut, 0, 0, .3, 1, 1, 0), sc = Track(p, EaseInOut, 0, .5, .3, 1.1, 1, .5);
                if (op <= 0.001) continue;
                dc.PushOpacity(op); Push(dc, About(M(sx: sc, sy: sc), s[0] + 13, s[1] + 13));
                dc.PushTransform(new TranslateTransform(s[0], s[1])); dc.DrawGeometry(B("#fff6c8"), null, P(Sparkle)); dc.Pop();
                dc.Pop(); dc.Pop();
            }
            dc.PushOpacity(.28); El(dc, 85, 164, 52, 7, Brushes.Black); dc.Pop();

            // the body breathes (snores while asleep)
            bodyAnim.Set(Has("sleeping") ? "snore" : "breathe", Has("sleeping") ? cls["sleeping"] : t0);
            {
                bool snore = bodyAnim.Name == "snore";
                double p = Phase(t, bodyAnim.Start, snore ? 3 : 2.6);
                double sx = Track(p, EaseInOut, 0, 1, .5, snore ? 1.05 : 1.03, 1, 1), sy = Track(p, EaseInOut, 0, 1, .5, snore ? .93 : .96, 1, 1);
                Push(dc, About(M(sx: sx, sy: sy), 85, 158));
            }
            var pen = skinPen;
            dc.PushTransform(new RotateTransform(33, 44, 32)); R(dc, 24, 12, 40, 40, 10, skin, pen); dc.PushOpacity(.8); R(dc, 34, 22, 20, 20, 6, B("#ffb3c7")); dc.Pop(); dc.Pop();
            dc.PushTransform(new RotateTransform(57, 126, 32)); R(dc, 106, 12, 40, 40, 10, skin, pen); dc.PushOpacity(.8); R(dc, 116, 22, 20, 20, 6, B("#ffb3c7")); dc.Pop(); dc.Pop();
            { var m = new Matrix(); m.Scale(.55, .55); m.Rotate(18); m.Translate(118, 8); Push(dc, m); dc.DrawGeometry(B("#ff4d8a"), null, P(HeartD)); dc.Pop(); }
            // waving arm (origin: its left middle)
            armAnim.Set(Has("waving") ? "wave" : "", Has("waving") ? cls["waving"] : 0);
            double armRot = armAnim.Name == "wave" ? Track(Phase(t, armAnim.Start, .52), EaseInOut, 0, -20, .5, -60, 1, -20) : -20;
            dc.PushTransform(new RotateTransform(armRot, 130, 99)); R(dc, 130, 88, 34, 22, 11, skin, pen); dc.Pop();
            dc.PushTransform(new RotateTransform(20, 21, 102)); R(dc, 6, 92, 30, 20, 10, skin, pen); dc.Pop();
            var footPen = Pn("#704a64", 2, .12);
            R(dc, 42, 140, 30, 18, 9, skin, footPen); R(dc, 98, 140, 30, 18, 9, skin, footPen);
            R(dc, 15, 26, 140, 128, 62, skin, pen);
            dc.PushTransform(new RotateTransform(-20, 58, 48)); dc.PushOpacity(.55); R(dc, 41, 40, 34, 16, 8, Brushes.White); dc.Pop(); dc.Pop();
            dc.PushOpacity(.45); C(dc, 81, 42, 4.5, Brushes.White); dc.Pop();
            dc.PushOpacity(.35); R(dc, 51, 110, 68, 40, 20, Brushes.White); dc.Pop();
            dc.PushOpacity(.7); C(dc, 79, 58, 2, B("#ff8fb1")); C(dc, 87, 54, 2, B("#ff8fb1")); C(dc, 95, 58, 2, B("#ff8fb1")); dc.Pop();
            // eyes: blink; closed while kissing / asleep; looking up while stargazing
            Matrix eyeM;
            bool closed = Has("kissing") || Has("sleeping");
            if (Has("stargazing")) { eyeAnim.Set("", t); eyeM = M(ty: -3); }
            else if (closed) { eyeAnim.Set("", t); eyeM = M(sy: .12); }
            else
            {
                eyeAnim.Set("blink", t);
                double p = Phase(t, eyeAnim.Start, 4.4);
                eyeM = M(sy: Track(p, Ease, 0, 1, .58, 1, .60, .12, .62, 1, .92, 1, .94, .12, .96, 1, 1, 1));
            }
            foreach (var ex in new[] { 66.0, 104 })
            {
                Push(dc, About(eyeM, ex, 84));
                El(dc, ex, 84, 11, 15, B("#684b61")); El(dc, ex, 90, 7.2, 5.5, B("#c896c8")); C(dc, ex - 3, 78, 4.5, Brushes.White); C(dc, ex + 4, 88, 2.4, Brushes.White);
                dc.Pop();
            }
            dc.DrawGeometry(null, Pn("#684b61", 2.5, 1, true), P("M55 77l-6-4M54 83l-7-1M116 77l6-4M117 83l7-1"));
            dc.PushOpacity(.65); R(dc, 39, 98, 24, 13, 6.5, B("#ff8fb1")); R(dc, 109, 98, 24, 13, 6.5, B("#ff8fb1")); dc.Pop();
            if (Has("kissing")) C(dc, 85, 104, 6, B("#ff5e7e"), Pn("#684b61", 3));
            else dc.DrawGeometry(null, Pn("#684b61", 3, 1, true), P("M75 102q5 7 10 1q5 6 10-1"));

            bool hats = outfit == "";      // an outfit hides the hats (the page's CSS)
            if (gear.Contains("crown") && hats)
            {
                dc.DrawGeometry(B("#ffe9a8"), Pn("#e4bd78", 2), P("M56 22 L56 -4 L70 8 L85 -10 L100 8 L114 -4 L114 22Z")); C(dc, 85, 10, 5, B("#ff4d8a"));
            }
            if (gear.Contains("headset"))
            {
                dc.DrawGeometry(null, Pn("#d8bce9", 9, 1, true), P("M20 84 A66 66 0 0 1 150 84"));
                El(dc, 14, 92, 11, 17, B("#d8bce9")); El(dc, 156, 92, 11, 17, B("#d8bce9")); El(dc, 16, 96, 6, 9, B("#f8d5ee")); El(dc, 154, 96, 6, 9, B("#f8d5ee"));
            }
            if (gear.Contains("tuft") && hats) dc.DrawGeometry(B("#ffe0bc"), Pn("#e5b991", 2), P("M58 40Q62 25 87 19Q99 15 109 19Q103 29 91 31Q87 43 68 39Z"));
            if (gear.Contains("beret") && hats) { El(dc, 84, 18, 38, 14, B("#dcc7fa"), Pn("#bba0dd", 2)); dc.DrawGeometry(null, Pn("#bba0dd", 2, 1, true), P("M84 5L88 -3")); }
            if (gear.Contains("bunny") && hats)
            {
                var f = B("#ffe6f3"); var s = Pn("#e7acc9", 2);
                El(dc, 68, 9, 10, 21, f, s); El(dc, 99, 8, 10, 22, f, s);
                El(dc, 68, 8, 4, 13, B("#f8bcd8")); El(dc, 99, 7, 4, 13, B("#f8bcd8"));
                El(dc, 84, 25, 29, 9.5, f, s);
            }
            if (gear.Contains("flower"))
            {
                dc.PushTransform(new TranslateTransform(125, 44));
                var f = B("#ffd1ec"); var s = Pn("#f59ec8", 1);
                C(dc, 0, -7, 5.5, f, s); C(dc, 6.7, -2.2, 5.5, f, s); C(dc, 4, 5.7, 5.5, f, s); C(dc, -4, 5.7, 5.5, f, s); C(dc, -6.7, -2.2, 5.5, f, s);
                C(dc, 0, 0, 3.5, B("#ffe294"));
                dc.Pop();
            }
            if (outfit == "party" || outfit == "eid")
            {
                var m = new Matrix(); m.Rotate(-10); m.Translate(73, -38); Push(dc, m);
                dc.DrawGeometry(B("#7b6bff"), null, P("M28 10L52 66H4Z")); dc.DrawGeometry(B("#ffd24d"), null, P("M14 40l30-6v6l-34 8zM20 26l20-4v6l-22 5z")); C(dc, 28, 9, 9, B("#ffc4e1"));
                dc.Pop();
            }
            if (outfit == "eid" || outfit == "crescent")
            {
                dc.PushTransform(new TranslateTransform(-12, 0)); dc.DrawGeometry(B("#f3d27a"), null, P("M85 -26a18 18 0 1 0 14 30a15 15 0 1 1 -14 -30z")); dc.Pop();
                var m = new Matrix(); m.Translate(96, -30); m.Scale(.9, .9); Push(dc, m); dc.DrawGeometry(B("#f3d27a"), null, P(Sparkle)); dc.Pop();
            }
            if (outfit == "bow")
            {
                dc.PushTransform(new TranslateTransform(61, 4));
                dc.DrawGeometry(B("#ff4d8a"), null, P("M39 20C20-4 0 4 4 20 0 36 20 44 39 20ZM39 20C58-4 78 4 74 20 78 36 58 44 39 20Z")); C(dc, 39, 20, 8, B("#ff8fb8"));
                dc.Pop();
            }
            if (outfit == "flag" || outfit == "syflag")
            {
                var m = new Matrix(); m.Rotate(8); m.Translate(119, -50); Push(dc, m);
                R(dc, 4, 2, 4, 82, 0, B("#8a6a4a"));
                if (outfit == "flag") { R(dc, 8, 4, 14, 36, 0, B("#ef3340")); R(dc, 22, 4, 40, 12, 0, B("#00843d")); R(dc, 22, 16, 40, 12, 0, Brushes.White); R(dc, 22, 28, 40, 12, 0, B("#1a1a1a")); }
                else
                {
                    R(dc, 8, 4, 54, 12, 0, B("#007a3d")); R(dc, 8, 16, 54, 12, 0, Brushes.White); R(dc, 8, 28, 54, 12, 0, B("#1a1a1a"));
                    C(dc, 21, 22, 3.5, B("#ce1126")); C(dc, 35, 22, 3.5, B("#ce1126")); C(dc, 49, 22, 3.5, B("#ce1126"));
                }
                dc.Pop();
            }
            dc.Pop();     // body
        }

        void DrawCar(DrawingContext dc, double t)
        {
            bool driving = Has("driving");
            carAnim.Set(driving ? "drive" : "", driving ? cls["driving"] : 0);
            double rumble = driving ? Track(Phase(t, carAnim.Start, .25), EaseInOut, 0, 0, .5, 1.5, 1, 0) : 0;
            dc.PushTransform(new TranslateTransform(0, rumble));
            dc.DrawGeometry(carPaint, null, P("M14 58 Q14 40 34 38 L52 18 Q58 12 70 12 L112 12 Q124 12 130 20 L146 38 Q166 40 168 58 L168 66 Q168 72 160 72 L22 72 Q14 72 14 66Z"));
            dc.PushOpacity(.85); dc.DrawGeometry(B("#bfe8ff"), null, P("M58 22 L70 18 L108 18 L120 22 L134 38 L46 38Z")); dc.Pop();
            R(dc, 20, 52, 16, 7, 3, B("#fff3b0")); R(dc, 150, 52, 12, 7, 3, B("#f7a1b7"));
            dc.PushOpacity(.5); dc.DrawGeometry(null, Pn("#ffffff", 3), P("M30 44 Q90 50 156 44")); dc.Pop();
            dc.Pop();
            double spin = driving ? 360 * Phase(t, carAnim.Start, .5) : 0;
            foreach (var cx in new[] { 48.0, 134 })
            {
                dc.PushTransform(new RotateTransform(spin, cx, 74));
                C(dc, cx, 74, 13, B("#684b61")); C(dc, cx, 74, 5, B("#cccccc")); R(dc, cx - 1, 63, 2, 22, 0, B("#888888"));
                dc.Pop();
            }
        }

        Matrix Bouncer(double t)
        {
            // The page's cascade: jumping beats dancing beats walking; an animation that has ended leaves the plain look.
            string name = Has("jumping") ? "jump" : Has("dancing") ? "dance" : Has("walking") ? "hop" : "";
            bounce.Set(name, name == "jump" ? cls["jumping"] : name == "dance" ? cls["dancing"] : name == "hop" ? cls["walking"] : 0);
            var still = Has("driving") ? About(M(ty: -34.8, sx: .78, sy: .78), 58, 58) : Matrix.Identity;
            if (name == "hop")
            {
                double p = Phase(t, bounce.Start, .42);
                return About(M(ty: Track(p, EaseInOut, 0, 0, .5, -14, 1, 0), sx: Track(p, EaseInOut, 0, 1, .5, .97, 1, 1), sy: Track(p, EaseInOut, 0, 1, .5, 1.03, 1, 1)), 58, 58);
            }
            if (name == "dance")
            {
                double p = Phase(t, bounce.Start, .9);
                double rot = Track(p, EaseInOut, 0, -10, .25, 0, .5, 10, .75, 0, 1, -10), ty = Track(p, EaseInOut, 0, 0, .25, -10, .5, 0, .75, -10, 1, 0);
                return About(M(ty: ty, rot: rot, rotateFirst: true), 58, 116);
            }
            if (name == "jump")
            {
                double p = Phase(t, bounce.Start, .7, 0, 2);
                if (p < 0) return still;
                return About(M(ty: Track(p, JumpCurve, 0, 0, .4, -46, 1, 0), rot: Track(p, JumpCurve, 0, 0, .4, -8, 1, 0)), 58, 58);
            }
            return still;
        }

        void DrawPet(DrawingContext dc, double t)
        {
            flip.Set(t, Has("faceLeft") ? -1 : 1);
            car.Set(t, Has("driving") ? 1 : 0);
            dc.PushTransform(new TranslateTransform(left.At(t), PetTop));

            double carOp = car.At(t);
            if (carOp > .002)
            {
                dc.PushOpacity(carOp);
                var m = new Matrix(); m.Scale(PetPx * 1.52 / 180, PetPx * 1.52 / 180); m.Translate(-.26 * PetPx, PetPx * 1.14 - PetPx * 1.52 * .5); Push(dc, m);
                DrawCar(dc, t);
                dc.Pop(); dc.Pop();
            }

            dc.PushTransform(new ScaleTransform(flip.At(t), 1, 58, 58));
            Push(dc, Bouncer(t));
            dc.PushTransform(new ScaleTransform(PetPx / 170, PetPx / 170));
            DrawPetSvg(dc, t);
            dc.Pop(); dc.Pop(); dc.Pop();

            bool faceLeft = Has("faceLeft");
            foreach (var p in PropDefs)
            {
                string c = p[0]; double since;
                if (!cls.TryGetValue(c, out since)) continue;
                double w = propWidth[c], top = PetPx - 38 - double.Parse(p[2], CultureInfo.InvariantCulture), l = faceLeft ? .3 * PetPx - w : .7 * PetPx;
                Matrix m = Matrix.Identity; double ox = w / 2, oy = 19;
                if (c == "snacking") { double q = Phase(t, since, 1.5); double s = faceLeft ? -1 : 1; m = M(tx: Track(q, EaseInOut, 0, 0, .5, -14 * s, 1, 0), ty: Track(q, EaseInOut, 0, 0, .5, -22, 1, 0), rot: Track(q, EaseInOut, 0, 0, .5, -12 * s, 1, 0)); }
                else if (c == "reading") m = M(rot: Track(Phase(t, since, 1.8), EaseInOut, 0, 0, .5, -12, 1, 0));
                else if (c == "doodling") m = M(rot: Track(Phase(t, since, 1.6), EaseInOut, 0, 0, .5, -12, 1, 0));
                else if (c == "stargazing") { double q = Phase(t, since, 2, 0, double.PositiveInfinity, true); m = M(ty: Track(q, EaseInOut, 0, 0, 1, -14), sx: Track(q, EaseInOut, 0, 1, 1, 1.2), sy: Track(q, EaseInOut, 0, 1, 1, 1.2)); }
                else if (c == "gardening") { double q = Phase(t, since, 2, 0, double.PositiveInfinity, true); double s = Track(q, EaseInOut, 0, .8, 1, 1.12); m = M(sx: s, sy: s); oy = 38; }
                else if (c == "butterfly") { double q = Phase(t, since, 1.8); m = M(ty: Track(q, EaseInOut, 0, 0, .5, -18, 1, 0), rot: Track(q, EaseInOut, 0, 0, .5, 14, 1, 0)); }
                var mm = About(m, ox, oy); mm.Translate(l, top); Push(dc, mm);
                dc.DrawImage(props[c], new Rect(-10, -10, props[c].Width, props[c].Height));
                dc.Pop();
            }
            if (Has("sleeping"))
            {
                double q = Phase(t, cls["sleeping"], 2.4);
                double op = Track(q, EaseOut, 0, 0, .3, 1, 1, 0), tx = Track(q, EaseOut, 0, 0, 1, 26), ty = Track(q, EaseOut, 0, 0, 1, -40), s = Track(q, EaseOut, 0, .6, 1, 1.2);
                var mm = About(M(tx: tx, ty: ty, sx: s, sy: s), zzzW / 2, zzzH / 2); mm.Translate(.7 * PetPx, -.1 * PetPx);
                dc.PushOpacity(op); Push(dc, mm); dc.DrawImage(zzzImg, new Rect(-10, -10, zzzImg.Width, zzzImg.Height)); dc.Pop(); dc.Pop();
            }
            if (Has("hot"))
            {
                double since = cls["hot"];
                var drop = new PathGeometry(new[] { new PathFigure(new Point(0, 8.4), new PathSegment[] {
                    new ArcSegment(new Point(5, 0), new Size(5, 8.4), 0, false, SweepDirection.Clockwise, true),
                    new ArcSegment(new Point(10, 8.4), new Size(5, 8.4), 0, false, SweepDirection.Clockwise, true),
                    new ArcSegment(new Point(5, 14), new Size(5, 5.6), 0, false, SweepDirection.Clockwise, true),
                    new ArcSegment(new Point(0, 8.4), new Size(5, 5.6), 0, false, SweepDirection.Clockwise, true) }, true) });
                foreach (var d in new[] { new[] { .18, .18, 0 }, new[] { .74, .24, .6 } })
                {
                    double q = Phase(t, since, 1.2, d[2]);
                    if (q < 0) continue;
                    dc.PushOpacity(Track(q, EaseIn, 0, 0, .2, 1, 1, 0));
                    dc.PushTransform(new TranslateTransform(d[0] * PetPx, d[1] * PetPx + Track(q, EaseIn, 0, 0, 1, 26)));
                    dc.DrawGeometry(B("#7fd4ff"), null, drop);
                    dc.Pop(); dc.Pop();
                }
                double fw = .34 * PetPx, fh = fw * 50 / 40, fl = PetPx * 1.16 - fw, ft = .3 * PetPx;
                double rot = Track(Phase(t, since, .25, 0, double.PositiveInfinity, true), Ease, 0, -18, 1, 18);
                var fm = new Matrix(); fm.Scale(fw / 40, fh / 50); fm.Append(About(M(rot: rot), .2 * fw, .9 * fh)); fm.Translate(fl, ft);
                Push(dc, fm);
                dc.DrawGeometry(B("#ffd24d"), Pn("#e0a800", 2), P("M20 46 L8 6 Q20 -2 32 6 Z"));
                dc.DrawGeometry(null, Pn("#e0a800", 1.5), P("M20 46 L14 8 M20 46 L20 4 M20 46 L26 8"));
                dc.Pop();
            }
            dc.Pop();
        }

        void DrawHearts(DrawingContext dc, double t)
        {
            hearts.RemoveAll(h => t - h.Born > 2.6);
            const double k = 26 / 48.0;      // the 48 x 44 heart drawn in a 26 x 24 box
            foreach (var h in hearts)
            {
                if (t < h.Born) continue;
                double p = Math.Min(1, (t - h.Born) / h.Life);
                double op = Track(p, EaseOut, 0, 0, .15, 1, 1, 0), e = Curve(EaseOut, p), s = .5 + .6 * e;
                var m = new Matrix(); m.Scale(k, k); m.Translate(0, (24 - 44 * k) / 2);
                m.Append(About(M(tx: h.Dx * e, ty: h.Dy * e, sx: s, sy: s), 13, 12));
                m.Translate(h.Left, Floor - 110);
                dc.PushOpacity(op); Push(dc, m); dc.DrawGeometry(h.Fill, null, P(HeartD)); dc.Pop(); dc.Pop();
            }
        }

        void DrawBubble(DrawingContext dc, double t)
        {
            double op = bubbleOp.At(t);
            if (bubbleImg == null || op <= .002) return;
            double s = bubbleScale.At(t);
            dc.PushOpacity(op);
            dc.PushTransform(new ScaleTransform(s, s, bubbleOnLeft ? bubbleX + bubbleW : bubbleX, bubbleY + bubbleH / 2));
            dc.DrawImage(bubbleImg, new Rect(bubbleX - 24, bubbleY - 24, bubbleImg.Width, bubbleImg.Height));
            dc.Pop(); dc.Pop();
        }

        // ------------------------------------------------------------------------------- a frame
        // Frozen: shared by every drawing thread (the screen restarts on a new thread after USB or network hiccups).
        static readonly Geometry Round = Frozen(new EllipseGeometry(new Point(S / 2.0, S / 2.0), S / 2.0, S / 2.0));
        static Geometry Frozen(Geometry g) { g.Freeze(); return g; }

        /// <summary>The screen at time t (seconds on Mono's clock), as B,G,R,A bytes.</summary>
        public byte[] Render(double t)
        {
            if (t0 == 0) { t0 = t; wakeAt = t; nextState = t; nextLive = t + 1; }
            T = t;
            if (t >= nextState) { ReadShared(); if (photoFrames == null) LoadPhoto(); nextState = t + 4; }
            for (int guard = 0; guard < 20 && t >= wakeAt; guard++) { life.MoveNext(); wakeAt = t + life.Current; }
            if (readingsDirty) BuildTextLayer();
            if (t >= nextLive) { WriteLive(); nextLive = t + 1; }

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.Linear);   // layers and props are near 1:1 already; HighQuality only cost time
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, S, S));
                dc.PushClip(Round);
                if (photoFrames != null && photoFrames.Count > 1) { DrawPhoto(dc, t); dc.DrawImage(textLayer, new Rect(0, 0, S, S)); }
                else
                {
                    if (baseLayer == null)
                    {
                        var bv = new DrawingVisual();
                        using (var bdc = bv.RenderOpen()) { bdc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, S, S)); DrawPhoto(bdc, t); bdc.DrawImage(textLayer, new Rect(0, 0, S, S)); }
                        var b = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32); b.Render(bv); b.Freeze(); baseLayer = b;
                    }
                    dc.DrawImage(baseLayer, new Rect(0, 0, S, S));
                }
                DrawHearts(dc, t);
                DrawBubble(dc, t);
                DrawPet(dc, t);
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

        public void Dispose() { }

        [SelfTest]
        public static void Motion()
        {
            Check.That(Math.Abs(Curve(Ease, .5) - .8024) < .002 && Curve(Linear, .3) == .3 && Curve(EaseInOut, 0) == 0 && Curve(EaseInOut, 1) == 1,
                       "Pet screen: CSS easing curves");
            Check.That(Track(.25, Linear, 0, 0, .5, 10, 1, 0) == 5 && Track(.75, Linear, 0, 0, .5, 10, 1, 0) == 5 && Track(.6, Linear, 0, 1, .58, 1, .6, .12, 1, 1) == .12,
                       "Pet screen: keyframes per segment");
            Check.That(Phase(10, 0, .7, 0, 2) == -1 && Math.Abs(Phase(1.05, 0, .7, 0, 2) - .5) < 1e-9 && Math.Abs(Phase(3, 0, 2, 0, double.PositiveInfinity, true) - .5) < 1e-9
                       && Math.Abs(Phase(2.5, 0, 2, 0, double.PositiveInfinity, true) - .75) < 1e-9, "Pet screen: animation iterations and alternate");
            Check.That(Mix("#fffafd", "#ffc4e1", .36) == "#ffe7f3" && Handles("http://127.0.0.1:8098/?photo=x") && !Handles("http://127.0.0.1:47900/screens/clock.html"),
                       "Pet screen: tint and which page it draws");
            var temps = Temperatures(new Dictionary<string, object> { { "cpus", new[] { new Dictionary<string, object> { { "temperature", 60.2 } } } },
                { "gpus", new[] { new Dictionary<string, object> { { "temperature", null } } } }, { "kraken", new Dictionary<string, object> { { "liquidTemperature", 37.4 } } } });
            Check.That(temps[0] == 60.2 && temps[1] == null && temps[2] == 37.4, "Pet screen: readings from the monitoring data");
        }
    }
}
