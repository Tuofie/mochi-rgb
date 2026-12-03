// Colour-matched wallpapers for each monitor (Python wallpapers.py).
//   SetFolders()  the folders to take pictures from (Windows' own wallpapers to start with)
//   Index()       measures the main colour, palette and orientation of every new picture in those folders, with
//                 Windows' own image decoders (WIC: JPEG/PNG/BMP/WEBP, and HEIF/AVIF when their Store extensions
//                 are installed). Kept in data\wallpapers.json in the Python app's format, so each picture is
//                 measured once and the existing index is reused as it is.
//   Pick()        the best matching picture for a colour and an orientation (CIELAB palette scoring)
//   ApplyForColor() sets a matching picture on each monitor (portrait/landscape), IDesktopWallpaper
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mochi
{
    /// <summary>One entry of data\wallpapers.json (field names as the Python app wrote them).</summary>
    public class WallPic
    {
        public string path, orientation;
        public int w, h;
        public double[] avg, dom;
        public double colorful;
        public List<PalCell> pal;
        public bool unreadable;
        public double? mtime;

        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>();
            d["path"] = path;
            if (unreadable)
            {
                d["orientation"] = "unreadable"; d["unreadable"] = true; d["pal"] = null; d["mtime"] = mtime;
                return d;
            }
            d["w"] = w; d["h"] = h; d["orientation"] = orientation; d["avg"] = avg; d["dom"] = dom;
            d["colorful"] = colorful;
            d["pal"] = pal == null ? null : pal.Select(p => (object)new Dictionary<string, object> { { "lab", p.lab }, { "w", p.w } }).ToList();
            return d;
        }
    }

    public class PalCell { public double[] lab; public double w; }

    public static class Wallpapers
    {
        public static readonly string WindowsFolder = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Web", "Wallpaper");
        public static string IndexFile { get { return Path.Combine(App.Data, "wallpapers.json"); } }
        public static string BackupFile { get { return Path.Combine(App.Data, "wallpaper_backup.json"); } }
        public static string Thumbs { get { return Path.Combine(App.Data, "thumbs"); } }
        static readonly string[] Exts = { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".webp", ".avif" };
        static List<string> folders = new List<string>();
        static readonly Random rnd = new Random();

        public static List<string> Folders { get { lock (rnd) return folders.ToList(); } }

        /// <summary>First start: Windows' own wallpapers (on every PC); people add their own folders in the window.</summary>
        public static List<string> DefaultFolders()
        {
            return Directory.Exists(WindowsFolder) ? new List<string> { WindowsFolder } : new List<string>();
        }

        public static void SetFolders(IEnumerable<string> list)
        {
            var clean = list.Where(f => !string.IsNullOrEmpty(f)).Select(NormPath).ToList();
            lock (rnd) folders = clean;
        }

        /// <summary>os.path.normpath for Windows paths: one kind of slash, no "." / ".." parts, no trailing slash.</summary>
        static string NormPath(string p)
        {
            try { p = Path.GetFullPath(p.Replace('/', '\\')); } catch (Exception) { return p; }
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }

        static bool Inside(string path)
        {
            var p = path.ToLowerInvariant();
            return Folders.Any(f => p.StartsWith(f.ToLowerInvariant() + "\\"));
        }

        // ------------------------------------------------------------------------------- the index
        static readonly object indexLock = new object();
        static DateTime loadedStamp;
        static List<WallPic> loaded = new List<WallPic>();

        /// <summary>The measured pictures; read from disk only when the file changed (~9 MB at 11,000 pictures).
        /// Callers must not change the entries in place.</summary>
        public static List<WallPic> LoadIndex()
        {
            lock (indexLock)
            {
                try
                {
                    if (!File.Exists(IndexFile)) return new List<WallPic>();
                    var stamp = File.GetLastWriteTimeUtc(IndexFile);
                    if (stamp != loadedStamp)
                    {
                        loaded = Store.Json.Deserialize<List<WallPic>>(File.ReadAllText(IndexFile, Encoding.UTF8)) ?? new List<WallPic>();
                        loaded.RemoveAll(e => e == null || e.path == null);
                        loadedStamp = stamp;
                    }
                    return loaded;
                }
                catch (Exception e)
                {
                    App.Log("wallpaper index unreadable: " + e.Message);
                    return new List<WallPic>();
                }
            }
        }

        static void SaveIndex(IEnumerable<WallPic> entries)
        {
            Directory.CreateDirectory(App.Data);
            var tmp = IndexFile + ".tmp";
            File.WriteAllText(tmp, Store.Json.Serialize(entries.Select(e => e.ToJson()).ToList()), new UTF8Encoding(false));
            lock (indexLock)
            {
                if (File.Exists(IndexFile)) File.Replace(tmp, IndexFile, null); else File.Move(tmp, IndexFile);
            }
        }

        /// <summary>Measured pictures that are in the chosen folders.</summary>
        public static List<WallPic> Usable()
        {
            return LoadIndex().Where(e => !e.unreadable && e.orientation != null && Inside(e.path)).ToList();
        }

        static IEnumerable<string> Walk(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                string[] files, subs;
                try { files = Directory.GetFiles(dir); subs = Directory.GetDirectories(dir); }
                catch (Exception) { continue; }                 // no access / unplugged drive: skip that folder
                foreach (var f in files) yield return f;
                for (int i = subs.Length - 1; i >= 0; i--) stack.Push(subs[i]);   // top-down, in name order
            }
        }

        static IEnumerable<string> Pictures()
        {
            foreach (var root in Folders)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var f in Walk(root))
                    if (Exts.Contains(Path.GetExtension(f).ToLowerInvariant())) yield return f;
            }
        }

        /// <summary>Python os.path.getmtime: seconds since 1970 as a double.</summary>
        static double MTime(string path)
        {
            return (File.GetLastWriteTimeUtc(path) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks / 1e7;
        }

        /// <summary>New, measured before palettes existed, or unreadable last time but changed since (finished downloading).</summary>
        static bool NeedsMeasuring(WallPic e, string path)
        {
            if (e == null) return true;
            if (e.unreadable)
            {
                try { return !File.Exists(path) ? false : e.mtime == null || Math.Abs(MTime(path) - e.mtime.Value) > 1e-3; }
                catch (Exception) { return false; }
            }
            return e.pal == null;
        }

        /// <summary>How many pictures in the chosen folders aren't measured yet (new since the last index).</summary>
        public static int Unmeasured()
        {
            var old = ByPath(LoadIndex());
            return Pictures().Count(p => { WallPic e; old.TryGetValue(p, out e); return NeedsMeasuring(e, p); });
        }

        static Dictionary<string, WallPic> ByPath(IEnumerable<WallPic> list)
        {
            var d = new Dictionary<string, WallPic>();
            foreach (var e in list) d[e.path] = e;
            return d;
        }

        /// <summary>sources.csv files next to downloaded collections say each picture's screen shape.</summary>
        static Dictionary<string, string> CsvOrientations()
        {
            var found = new Dictionary<string, string>();
            foreach (var root in Folders)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var f in Walk(root))
                {
                    if (!Path.GetFileName(f).Equals("sources.csv", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        foreach (var row in ReadCsv(File.ReadAllText(f, Encoding.UTF8)))
                        {
                            string name, o;
                            row.TryGetValue("Filename", out name); row.TryGetValue("Orientation", out o);
                            found[name ?? ""] = o ?? "";
                        }
                    }
                    catch (Exception) { }
                }
            }
            return found;
        }

        /// <summary>csv.DictReader: the first row names the columns; quoted fields may hold commas, quotes and newlines.</summary>
        public static List<Dictionary<string, string>> ReadCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>(); var cell = new StringBuilder(); bool quoted = false, any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else cell.Append(c);
                    continue;
                }
                if (c == '"') { quoted = true; any = true; }
                else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); any = true; }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    if (any || cell.Length > 0) { row.Add(cell.ToString()); rows.Add(row); }
                    row = new List<string>(); cell.Clear(); any = false;
                }
                else { cell.Append(c); any = true; }
            }
            if (any || cell.Length > 0) { row.Add(cell.ToString()); rows.Add(row); }
            var outRows = new List<Dictionary<string, string>>();
            if (rows.Count == 0) return outRows;
            var head = rows[0];
            if (head.Count > 0) head[0] = head[0].TrimStart('\uFEFF');
            foreach (var r in rows.Skip(1))
            {
                var d = new Dictionary<string, string>();
                for (int k = 0; k < head.Count; k++) d[head[k]] = k < r.Count ? r[k] : null;
                outRows.Add(d);
            }
            return outRows;
        }

        /// <summary>Measure every new picture in the chosen folders (ones already measured are skipped).</summary>
        public static List<WallPic> Index(Action<int, int> progress)
        {
            var old = ByPath(LoadIndex());
            var todo = Pictures().Where(p => { WallPic e; old.TryGetValue(p, out e); return NeedsMeasuring(e, p); }).ToList();
            if (todo.Count > 0)
            {
                var orient = CsvOrientations();
                Directory.CreateDirectory(Thumbs);
                for (int i = 0; i < todo.Count; i++)
                {
                    if (App.Stopping.WaitOne(0)) break;
                    var p = todo[i];
                    var th = ThumbPath(p);
                    Measured v = null;
                    try { v = Analyze(p, File.Exists(th) ? null : th); }
                    catch (Exception) { }               // unreadable (or still downloading): not retried until the file changes
                    if (v == null)
                    {
                        try { old[p] = new WallPic { path = p, orientation = "unreadable", unreadable = true, mtime = MTime(p) }; }
                        catch (Exception) { }
                    }
                    else
                    {
                        string o;
                        if (!orient.TryGetValue(Path.GetFileName(p), out o) || string.IsNullOrEmpty(o)) o = v.H > v.W ? "portrait" : "landscape";
                        old[p] = new WallPic { path = p, w = v.W, h = v.H, orientation = o, avg = v.Avg, dom = v.Dom, colorful = v.Colorful, pal = v.Pal };
                    }
                    if (progress != null && i % 20 == 0) progress(i + 1, todo.Count);
                    if (i % 100 == 0) SaveIndex(old.Values);
                }
            }
            var entries = old.Values.Where(e => File.Exists(e.path)).ToList();
            SaveIndex(entries);
            return entries;
        }

        // ---------------------------------------------------------------------------- measuring
        public class Measured { public int W, H; public double[] Avg, Dom; public double Colorful; public List<PalCell> Pal; }

        /// <summary>JavaScript's Math.round (halves go up), so numbers match what the Edge-measured index holds.</summary>
        static double JsRound(double x) { return Math.Floor(x + 0.5); }

        static BitmapSource Scale(BitmapSource src, int w, int h)
        {
            BitmapSource s = new TransformedBitmap(src, new ScaleTransform((double)w / src.PixelWidth, (double)h / src.PixelHeight));
            if (s.Format != PixelFormats.Bgra32) s = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
            var px = new byte[s.PixelWidth * s.PixelHeight * 4];
            s.CopyPixels(px, s.PixelWidth * 4, 0);
            var b = BitmapSource.Create(s.PixelWidth, s.PixelHeight, 96, 96, PixelFormats.Bgra32, null, px, s.PixelWidth * 4);
            b.Freeze();
            return b;
        }

        /// <summary>Decode with WIC, make the picker's preview (360 wide, or 480 high for portrait) and measure a
        /// 64-pixel-wide copy, exactly as the Python app's measuring page did with a canvas.</summary>
        public static Measured Analyze(string path, string thumbOut)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.None);
                BitmapSource f = FirstFrame(dec);
                int w = f.PixelWidth, h = f.PixelHeight;
                if (w <= 0 || h <= 0) return null;
                bool port = h > w;
                int tw = port ? (int)JsRound(480.0 * w / h) : 360, th = port ? 480 : (int)JsRound(360.0 * h / w);
                var thumb = Scale(f, Math.Max(1, tw), Math.Max(1, th));
                if (thumbOut != null) SaveJpeg(thumb, thumbOut);
                int sh = Math.Max(1, (int)JsRound(64.0 * h / w));
                var small = Scale(thumb, 64, sh);
                var px = new byte[small.PixelWidth * small.PixelHeight * 4];
                small.CopyPixels(px, small.PixelWidth * 4, 0);
                var m = MeasurePixels(px);
                m.W = w; m.H = h;
                return m;
            }
        }

        /// <summary>The first picture in a file, typed as BitmapSource: naming BitmapFrame needs System.Xaml, which the build doesn't reference.</summary>
        static BitmapSource FirstFrame(BitmapDecoder dec) { return (BitmapSource)((System.Collections.IList)typeof(BitmapDecoder).GetProperty("Frames").GetValue(dec, null))[0]; }

        static void SaveJpeg(BitmapSource img, string dest)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                var tmp = dest + ".part";
                using (var bmp = ToDrawing(img))
                {
                    // WPF's own encoders need BitmapFrame (System.Xaml, not referenced): GDI+ writes the JPEG instead
                    var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
                    var ep = new System.Drawing.Imaging.EncoderParameters(1);
                    ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                    bmp.Save(tmp, codec, ep);
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
            }
            catch (Exception) { }           // previews are a nicety; the full pictures still work
        }

        /// <summary>BGRA pixels as a GDI+ bitmap, flattened onto black (JPEG has no transparency).</summary>
        static System.Drawing.Bitmap ToDrawing(BitmapSource img)
        {
            int w = img.PixelWidth, h = img.PixelHeight;
            var px = new byte[w * h * 4];
            img.CopyPixels(px, w * 4, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                int a = px[i + 3];
                if (a != 255) { px[i] = (byte)(px[i] * a / 255); px[i + 1] = (byte)(px[i + 1] * a / 255); px[i + 2] = (byte)(px[i + 2] * a / 255); px[i + 3] = 255; }
            }
            var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
            bmp.UnlockBits(data);
            return bmp;
        }

        static double Lin(double c) { return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        static double Fl(double t) { return t > 0.008856 ? Math.Pow(t, 1.0 / 3) : 7.787 * t + 16.0 / 116; }

        /// <summary>sRGB (0-1) -> CIELAB, the same formula the measuring page uses.</summary>
        public static double[] Lab(double r01, double g01, double b01)
        {
            double r = Lin(r01), g = Lin(g01), b = Lin(b01);
            double x = Fl((r * 0.4124 + g * 0.3576 + b * 0.1805) / 0.95047), y = Fl(r * 0.2126 + g * 0.7152 + b * 0.0722),
                   z = Fl((r * 0.0193 + g * 0.1192 + b * 0.9505) / 1.08883);
            return new[] { 116 * y - 16, 500 * (x - y), 200 * (y - z) };
        }

        /// <summary>The measuring page's maths on BGRA pixels: average colour, the strongest of 24 hue bins, how colourful,
        /// and the palette (how much of the picture is each colour, in CIELAB cells).</summary>
        public static Measured MeasurePixels(byte[] bgra)
        {
            int n = bgra.Length / 4;
            var bins = new double[24, 4];
            double ar = 0, ag = 0, ab = 0;
            var cells = new Dictionary<string, double[]>();
            var order = new List<double[]>();
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bool clear = bgra[i + 3] == 0;              // a canvas reads fully transparent pixels as black
                double r = clear ? 0 : bgra[i + 2] / 255.0, gg = clear ? 0 : bgra[i + 1] / 255.0, b = clear ? 0 : bgra[i] / 255.0;
                ar += r; ag += gg; ab += b;
                double mx = Math.Max(r, Math.Max(gg, b)), mn = Math.Min(r, Math.Min(gg, b)), s = mx > 0 ? (mx - mn) / mx : 0;
                if (!(mx < 0.15 || s < 0.2))
                {
                    double hue;
                    if (mx == mn) hue = 0;
                    else if (mx == r) hue = ((gg - b) / (mx - mn) + 6) % 6;
                    else if (mx == gg) hue = (b - r) / (mx - mn) + 2;
                    else hue = (r - gg) / (mx - mn) + 4;
                    int k = (int)Math.Floor(hue / 6 * 24) % 24;
                    double wgt = s * mx;
                    bins[k, 0] += r * wgt; bins[k, 1] += gg * wgt; bins[k, 2] += b * wgt; bins[k, 3] += wgt;
                }
                var lab = Lab(r, gg, b);
                var key = JsRound(lab[0] / 12) + "," + JsRound(lab[1] / 14) + "," + JsRound(lab[2] / 14);
                double[] cell;
                if (!cells.TryGetValue(key, out cell)) { cell = new double[4]; cells[key] = cell; order.Add(cell); }
                cell[0] += lab[0]; cell[1] += lab[1]; cell[2] += lab[2]; cell[3]++;
            }
            int best = 0;
            for (int k = 1; k < 24; k++) if (bins[k, 3] > bins[best, 3]) best = k;
            double bw = bins[best, 3];
            var m = new Measured
            {
                Avg = new[] { ar / n, ag / n, ab / n },
                Dom = bw > 0 ? new[] { bins[best, 0] / bw, bins[best, 1] / bw, bins[best, 2] / bw } : null,
                Colorful = bw / n,
            };
            m.Pal = order.OrderByDescending(c => c[3]).Take(10).Select(c => new PalCell
            {
                lab = new[] { JsRound(c[0] / c[3] * 10) / 10, JsRound(c[1] / c[3] * 10) / 10, JsRound(c[2] / c[3] * 10) / 10 },
                w = JsRound(c[3] / n * 1000) / 1000,
            }).ToList();
            return m;
        }

        // ------------------------------------------------------------------------------ matching
        /// <summary>Python colorsys.rgb_to_hsv (0-1 in, 0-1 out).</summary>
        public static double[] Hsv(double r, double g, double b)
        {
            double maxc = Math.Max(r, Math.Max(g, b)), minc = Math.Min(r, Math.Min(g, b));
            if (minc == maxc) return new[] { 0.0, 0.0, maxc };
            double s = (maxc - minc) / maxc, rc = (maxc - r) / (maxc - minc), gc = (maxc - g) / (maxc - minc), bc = (maxc - b) / (maxc - minc);
            double h = r == maxc ? bc - gc : g == maxc ? 2.0 + rc - bc : 4.0 + gc - rc;
            h = h / 6.0 % 1.0;
            if (h < 0) h += 1.0;
            return new[] { h, s, maxc };
        }

        /// <summary>0 = the picture's colourful part is all your colour, 1+ = nothing like it. Hue counts most (it's what
        /// people call 'the colour'), then lightness (neon vs dark), and a picture needs enough of the colour to count.</summary>
        public static double PaletteDistance(List<PalCell> pal, Rgb rgb)
        {
            var lab = Lab(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);
            double L = lab[0], hue = Math.Atan2(lab[2], lab[1]);
            double colourful = 0, match = 0;
            foreach (var p in pal)
            {
                if (p == null || p.lab == null || p.lab.Length < 3) continue;
                double L2 = p.lab[0], a2 = p.lab[1], b2 = p.lab[2];
                double c2 = Math.Sqrt(a2 * a2 + b2 * b2);
                if (c2 < 10) continue;                   // greys, black, white: background, not colour
                colourful += p.w;
                double dh = Math.Abs(Math.Atan2(b2, a2) - hue);
                dh = Math.Min(dh, 2 * Math.PI - dh) * 180 / Math.PI;
                match += p.w * Math.Min(1, c2 / 30) * Math.Exp(-Math.Pow(dh / 22, 2) - 0.5 * Math.Pow((L - L2) / 55, 2));
            }
            if (colourful < 0.02) return 1.2;
            double purity = match / colourful;           // how much of the colourful part is your colour
            double amount = Math.Min(1, match / 0.2);    // 20% of the picture in your colour is plenty
            return 1 - (0.55 * purity + 0.45 * amount);
        }

        public static double Distance(WallPic e, Rgb rgb)
        {
            var hsv = Hsv(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);
            double h = hsv[0], s = hsv[1], v = hsv[2];
            if (s >= 0.15 && e.pal != null && e.pal.Count > 0) return PaletteDistance(e.pal, rgb);
            if (s < 0.15)        // white / grey / black chosen: prefer calm, low-color pictures near that brightness
            {
                if (e.avg == null || e.avg.Length < 3) return 9;
                var a = Hsv(e.avg[0], e.avg[1], e.avg[2]);
                return a[1] * 2 + Math.Abs(a[2] - v);
            }
            if (e.dom == null || e.dom.Length < 3) return 9;
            var d = Hsv(e.dom[0], e.dom[1], e.dom[2]);
            double dh = Math.Min(Math.Abs(h - d[0]), 1 - Math.Abs(h - d[0]));
            return dh * 6 + (1 - Math.Min(1, e.colorful * 3)) * 0.6 + Math.Abs(s - d[1]) * 0.3;
        }

        public static string Pick(Rgb rgb, string orientation, List<WallPic> entries, int top = 8)
        {
            var pool = (entries ?? Usable()).Where(e => e.orientation == orientation).ToList();
            if (pool.Count == 0) return null;
            var scored = pool.Select((e, i) => new { d = Distance(e, rgb), i, e }).OrderBy(x => x.d).ThenBy(x => x.i).ToList();
            double best = scored[0].d;
            var close = scored.Take(top).Where(x => x.d <= best + 0.1).ToList();   // variety, but only among real matches
            lock (rnd) return close[rnd.Next(close.Count)].e.path;
        }

        /// <summary>Every picture for that screen shape, best match for the color first.</summary>
        public static List<WallPic> Ranked(Rgb rgb, string orientation, List<WallPic> entries)
        {
            return (entries ?? Usable()).Where(e => e.orientation == orientation)
                                        .Select((e, i) => new { d = Distance(e, rgb), i, e })
                                        .OrderBy(x => x.d).ThenBy(x => x.i).Select(x => x.e).ToList();
        }

        // ------------------------------------------------------------------------------ previews
        public static string ThumbPath(string path)
        {
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path));
                return Path.Combine(Thumbs, BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() + ".jpg");
            }
        }

        static int thumbJob;

        /// <summary>Makes the missing previews in the background. Safe to call often.</summary>
        public static void MakeThumbs(List<WallPic> entries)
        {
            if (Interlocked.CompareExchange(ref thumbJob, 1, 0) != 0) return;
            var t = new Thread(() =>
            {
                try
                {
                    Directory.CreateDirectory(Thumbs);
                    foreach (var e in (entries ?? LoadIndex()).Where(e => !e.unreadable).ToList())
                    {
                        if (App.Stopping.WaitOne(0)) break;
                        var th = ThumbPath(e.path);
                        if (File.Exists(th)) continue;
                        try { MakeThumb(e.path, th); } catch (Exception) { }
                    }
                }
                catch (Exception) { }        // previews are a nicety; the full pictures still work
                finally { Interlocked.Exchange(ref thumbJob, 0); }
            }) { IsBackground = true, Name = "wallpaper previews", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        static void MakeThumb(string src, string dst)
        {
            using (var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                BitmapSource f = FirstFrame(BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.None));
                int w = 360, h = (int)(f.PixelHeight * 360.0 / f.PixelWidth);
                if (f.PixelHeight > f.PixelWidth) { h = 480; w = (int)(f.PixelWidth * 480.0 / f.PixelHeight); }
                SaveJpeg(Scale(f, Math.Max(1, w), Math.Max(1, h)), dst);
            }
        }

        // ------------------------------------------------- Windows per-monitor wallpaper (IDesktopWallpaper)
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDesktopWallpaper
        {
            void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
            uint GetMonitorDevicePathCount();
            RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
            void SetBackgroundColor(uint color);
            uint GetBackgroundColor();
            void SetPosition(int position);
        }

        /// <summary>The wallpaper object is apartment-threaded: every call runs on its own short STA thread.</summary>
        static T Desktop<T>(Func<IDesktopWallpaper, T> f)
        {
            T result = default(T); Exception err = null;
            var t = new Thread(() =>
            {
                object o = null;
                try
                {
                    o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")));
                    result = f((IDesktopWallpaper)o);
                }
                catch (Exception e) { err = e; }
                finally { if (o != null) Marshal.ReleaseComObject(o); }
            }) { IsBackground = true, Name = "wallpaper" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (!t.Join(30000)) throw new IOException("Windows didn't answer about the wallpapers");
            if (err != null) throw new IOException(err.Message, err);
            return result;
        }

        static List<KeyValuePair<string, string>> Monitors(IDesktopWallpaper w)
        {
            var outList = new List<KeyValuePair<string, string>>();
            uint n = w.GetMonitorDevicePathCount();
            for (uint i = 0; i < n; i++)
            {
                var mid = w.GetMonitorDevicePathAt(i);
                RECT r;
                try { r = w.GetMonitorRECT(mid); }
                catch (COMException) { continue; }       // monitor not attached
                int width = r.Right - r.Left, height = r.Bottom - r.Top;
                outList.Add(new KeyValuePair<string, string>(mid, height > width ? "portrait" : "landscape"));
            }
            return outList;
        }

        public static Dictionary<string, string> CurrentWallpapers()
        {
            return Desktop(w => Monitors(w).ToDictionary(m => m.Key, m => w.GetWallpaper(m.Key)));
        }

        public static Dictionary<string, string> CurrentByOrientation()
        {
            return Desktop(w =>
            {
                var d = new Dictionary<string, string>();
                foreach (var m in Monitors(w)) d[m.Value] = w.GetWallpaper(m.Key);
                return d;
            });
        }

        /// <summary>choice: {monitor_id: path}</summary>
        public static void SetWallpapers(Dictionary<string, string> choice)
        {
            Desktop(w =>
            {
                w.SetPosition(4);                       // DWPOS_FILL
                foreach (var c in choice) w.SetWallpaper(c.Key, c.Value);
                return 0;
            });
        }

        /// <summary>Before Mochi RGB changes a wallpaper for the first time: remember the current ones, so
        /// 'Restore my old wallpapers' can always put them back.</summary>
        public static void EnsureBackup()
        {
            if (File.Exists(BackupFile)) return;
            try
            {
                var current = CurrentWallpapers();
                Directory.CreateDirectory(App.Data);
                File.WriteAllText(BackupFile, Store.Json.Serialize(current), new UTF8Encoding(false));
            }
            catch (IOException) { }
        }

        /// <summary>Sets a matching picture on every monitor whose orientation is not in `keep` (screens you chose
        /// yourself). source(rgb, orientation) gives a picture for a screen shape (default: your folders).</summary>
        public static Dictionary<string, string> ApplyForColor(Rgb rgb, ICollection<string> keep, Func<Rgb, string, string> source)
        {
            var entries = Usable();
            source = source ?? ((c, o) => Pick(c, o, entries) ?? Pick(c, "landscape", entries));
            EnsureBackup();
            var mons = Desktop(w => Monitors(w));
            var chosen = new Dictionary<string, string>();
            foreach (var m in mons)
            {
                if (keep.Contains(m.Value)) continue;
                var p = source(rgb, m.Value);
                if (p != null) chosen[m.Key] = Path.GetFullPath(p);
            }
            if (chosen.Count > 0) SetWallpapers(chosen);
            return chosen;
        }

        /// <summary>Puts one picture on every monitor of that shape (portrait or landscape).</summary>
        public static bool SetOrientation(string orientation, string path)
        {
            EnsureBackup();
            var full = Path.GetFullPath(path);
            return Desktop(w =>
            {
                w.SetPosition(4);
                bool done = false;
                foreach (var m in Monitors(w))
                    if (m.Value == orientation) { w.SetWallpaper(m.Key, full); done = true; }
                return done;
            });
        }

        // --------------------------------------------------------------------------------- checks
        static WallPic Fake(string path, string o, params double[][] pal)
        {
            return new WallPic { path = path, orientation = o, w = 1, h = 1, avg = new[] { 0.5, 0.5, 0.5 },
                                 pal = pal.Select(p => new PalCell { lab = new[] { p[0], p[1], p[2] }, w = p[3] }).ToList() };
        }

        [SelfTest]
        public static void PaletteMath()
        {
            var red = Lab(1, 0, 0); var white = Lab(1, 1, 1);
            Check.That(Math.Abs(red[0] - 53.24) < 0.1 && Math.Abs(red[1] - 80.09) < 0.2 && Math.Abs(red[2] - 67.20) < 0.2
                       && Math.Abs(white[0] - 100) < 0.1 && Math.Abs(white[1]) < 0.1 && Math.Abs(white[2]) < 0.1,
                       "Wallpapers: sRGB -> CIELAB as the measuring page computes it");
            var r = new Rgb(255, 0, 0);
            var allRed = new List<PalCell> { new PalCell { lab = new[] { 53.2, 80.1, 67.2 }, w = 0.6 } };
            var allBlue = new List<PalCell> { new PalCell { lab = new[] { 32.3, 79.2, -107.9 }, w = 0.6 } };
            var greys = new List<PalCell> { new PalCell { lab = new[] { 50.0, 1.0, 1.0 }, w = 1 } };
            Check.That(PaletteDistance(allRed, r) < 0.01 && PaletteDistance(allBlue, r) > 0.9 && PaletteDistance(greys, r) == 1.2,
                       "Wallpapers: palette distance (same colour ~0, other hue ~1, greys 1.2)");
            var h = Hsv(0.2, 0.4, 0.8); var h2 = Hsv(0.8, 0.2, 0.4);
            Check.That(Math.Abs(h[0] - 0.6111) < 1e-3 && Math.Abs(h[1] - 0.75) < 1e-9 && Math.Abs(h[2] - 0.8) < 1e-9
                       && Math.Abs(h2[0] - 0.9444) < 1e-3, "Wallpapers: HSV as Python's colorsys");
            // a picture that is all pure red, 64 x 2
            var px = new byte[64 * 2 * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i + 2] = 255; px[i + 3] = 255; }
            var m = MeasurePixels(px);
            Check.That(m.Dom != null && Math.Abs(m.Dom[0] - 1) < 1e-9 && m.Dom[1] == 0 && Math.Abs(m.Colorful - 1) < 1e-9
                       && m.Pal.Count == 1 && m.Pal[0].w == 1 && Math.Abs(m.Pal[0].lab[0] - 53.2) < 0.05,
                       "Wallpapers: measuring an all-red picture (dominant colour, colourfulness, palette)");
            Check.That(JsRound(2.5) == 3 && JsRound(-2.5) == -2, "Wallpapers: rounding as JavaScript does");
        }

        [SelfTest]
        public static void PickAndIndexFormat()
        {
            var list = new List<WallPic>
            {
                Fake(@"C:\w\red.jpg", "landscape", new[] { 53.0, 80.0, 67.0, 0.5 }),
                Fake(@"C:\w\blue.jpg", "landscape", new[] { 32.0, 79.0, -108.0, 0.5 }),
                Fake(@"C:\w\redtall.jpg", "portrait", new[] { 53.0, 80.0, 67.0, 0.5 }),
            };
            Check.That(Pick(new Rgb(255, 0, 0), "landscape", list) == @"C:\w\red.jpg"
                       && Pick(new Rgb(0, 0, 255), "landscape", list) == @"C:\w\blue.jpg"
                       && Pick(new Rgb(0, 0, 255), "portrait", list) == @"C:\w\redtall.jpg"
                       && Pick(new Rgb(0, 0, 255), "square", list) == null, "Wallpapers: pick the closest colour for the screen shape");
            Check.That(Ranked(new Rgb(0, 0, 255), "landscape", list)[0].path == @"C:\w\blue.jpg", "Wallpapers: ranked best first");
            var json = "[{\"path\": \"D:\\\\a.png\", \"w\": 1080, \"h\": 1920, \"orientation\": \"portrait\", \"avg\": [0.25, 0.1, 0.0], " +
                       "\"dom\": null, \"colorful\": 0.2, \"pal\": [{\"lab\": [0.1, 0.5, 0.2], \"w\": 0.457}]}," +
                       "{\"path\": \"D:\\\\b.avif\", \"orientation\": \"unreadable\", \"unreadable\": true, \"pal\": null, \"mtime\": 1712345678.5}]";
            var read = Store.Json.Deserialize<List<WallPic>>(json);
            var back = Store.Json.Serialize(read.Select(e => e.ToJson()).ToList());
            Check.That(read[0].h == 1920 && read[0].pal[0].w == 0.457 && read[0].dom == null && read[1].unreadable
                       && read[1].mtime == 1712345678.5 && !back.Contains("\"w\":0,") && back.Contains("\"unreadable\":true")
                       && back.Contains("\"lab\":[0.1,0.5,0.2]"), "Wallpapers: the Python index is read and written in the same format");
            // hashlib.sha1("abc".encode()).hexdigest(), the Python app's preview name for a picture at "abc"
            Check.That(Path.GetFileName(ThumbPath("abc")) == "a9993e364706816aba3e25717850c26c9cd0d89d.jpg",
                       "Wallpapers: preview names are the SHA-1 of the path");
            var csv = ReadCsv("\uFEFFFilename,Orientation\r\n\"a, b.jpg\",portrait\r\nc.jpg,landscape\r\n");
            Check.That(csv.Count == 2 && csv[0]["Filename"] == "a, b.jpg" && csv[1]["Orientation"] == "landscape", "Wallpapers: sources.csv");
        }

        [SelfTest]
        public static void DecodeWithWic()
        {
            // a 200 x 100 picture, left half red, right half blue, saved as PNG and measured like a real one
            var px = new byte[200 * 100 * 4];
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 200; x++)
                {
                    int i = (y * 200 + x) * 4;
                    if (x < 100) px[i + 2] = 255; else px[i] = 255;
                    px[i + 3] = 255;
                }
            var dir = Path.Combine(Path.GetTempPath(), "mochi-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, "t.png"); var thumb = Path.Combine(dir, "t.jpg");
                using (var bmp = ToDrawing(BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgra32, null, px, 800)))
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                var m = Analyze(file, thumb);
                Check.That(m != null && m.W == 200 && m.H == 100 && File.Exists(thumb) && m.Colorful > 0.4
                           && m.Pal.Count >= 2 && m.Pal[0].w > 0.3 && m.Pal[1].w > 0.3,
                           "Wallpapers: WIC decodes, measures and makes the preview");
                bool bad = false;
                File.WriteAllText(Path.Combine(dir, "x.jpg"), "not a picture");
                try { Analyze(Path.Combine(dir, "x.jpg"), null); } catch (Exception) { bad = true; }
                Check.That(bad, "Wallpapers: a broken file is refused (marked unreadable)");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }
    }
}
