// Wallpapers in the app: the index job and its 10-minute watch, the picker, matching, Wallhaven (online.py), and
// the wallpaper parts of service.py.
//   GET  /api/wallpapers?o=&offset=&limit=   the picker: every picture for one screen shape, best match first
//   GET  /api/wallpaper-thumb?p=             a picture's preview (only pictures in your folders)
//   GET  /api/wallpaper-image?m=&small=      the picture on that screen shape now
//   POST /api/wallpaper          {action: restore|set|auto|shuffle|(match), orientation, path|online}
//   POST /api/wallpaper-source   {source, categories, add, remove}
//   /api/state "wallpaper"       {indexed, current, pins, source, folders, categories, genres, job}
// Services.Provide("wallpapers", WallpaperService): Running (index job busy), Count() (usable pictures, as
//   diagnostics' "Wallpaper library" check needs), Match() (match the screens to the main colour in the
//   background: the lighting part calls it for /api/lighting {apply_wallpaper} when match_wallpaper is on).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mochi
{
    public class WallpaperService
    {
        public bool Running { get { return WallpaperModule.JobRunning; } }
        public int Count() { return WallpaperModule.Count(); }
        public void Match() { new Thread(() => WallpaperModule.MatchWallpaper(null)) { IsBackground = true }.Start(); }
    }

    public class WallpaperModule : IModule
    {
        public int Order { get { return 70; } }
        static readonly object job = new object();
        static bool running; static int done, total;
        static Dictionary<string, string> current = new Dictionary<string, string>();
        static Tuple<DateTime, string, int> countCache;

        public static bool JobRunning { get { lock (job) return running; } }

        public static Rgb Color()
        {
            try { return Rgb.From(Store.Get("color") ?? "#FFB7C5"); } catch (FormatException) { return Rgb.Parse("#FFB7C5"); }
        }

        static Dictionary<string, object> Pins()
        {
            var p = Store.Get("wallpaper_pins") as Dictionary<string, object>;
            if (p == null) { p = new Dictionary<string, object>(); Store.Set("wallpaper_pins", p); }
            return p;
        }

        static object Job() { lock (job) return new Dictionary<string, object> { { "running", running }, { "done", done }, { "total", total } }; }

        public static int Count()
        {
            DateTime stamp;
            try { if (!File.Exists(Wallpapers.IndexFile)) return 0; stamp = File.GetLastWriteTimeUtc(Wallpapers.IndexFile); }
            catch (IOException) { return 0; }
            var key = string.Join("|", Wallpapers.Folders);
            var hit = countCache;
            if (hit != null && hit.Item1 == stamp && hit.Item2 == key) return hit.Item3;
            int n = Wallpapers.Usable().Count;
            countCache = Tuple.Create(stamp, key, n);
            return n;
        }

        /// <summary>Measure the new pictures in the chosen folders (in the background; progress for the window).</summary>
        static void IndexWallpapers()
        {
            lock (job) { if (running) return; running = true; done = 0; total = 0; }
            try
            {
                Wallpapers.Index((d, t) => { lock (job) { done = d; total = t; } });
                Wallpapers.MakeThumbs(null);
            }
            catch (Exception e) { App.Log("wallpaper index: " + e.Message); }
            finally { lock (job) running = false; countCache = null; }
        }

        static void StartIndex()
        {
            var t = new Thread(IndexWallpapers) { IsBackground = true, Name = "wallpaper index", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);      // WIC decoding
            t.Start();
        }

        /// <summary>How a wallpaper is found for (color, screen shape): your folders (null), or Wallhaven online.</summary>
        static Func<Rgb, string, string> WallSource()
        {
            if (Store.Get<string>("wallpaper_source", "folders") == "online")
            {
                var cats = Store.Get<string>("wallpaper_categories", "110");
                return (c, o) => Online.Pick(c, o, cats);
            }
            return null;
        }

        /// <summary>Matches the screens to the color, except screens whose picture you chose yourself.</summary>
        public static void MatchWallpaper(string only)
        {
            try
            {
                var keep = new HashSet<string>(Pins().Keys);
                if (only != null) foreach (var o in new[] { "portrait", "landscape" }) if (o != only) keep.Add(o);
                Wallpapers.ApplyForColor(Color(), keep, WallSource());
                RefreshState();
            }
            catch (Exception e) { App.Log("wallpaper: " + e.Message); }
        }

        static void RefreshState()
        {
            try { current = Wallpapers.CurrentByOrientation().Where(x => !string.IsNullOrEmpty(x.Value)).ToDictionary(x => x.Key, x => x.Value); }
            catch (Exception e) { App.Log("wallpaper state: " + e.Message); }
        }

        static string ImageType(string p)
        {
            switch (Path.GetExtension(p).ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                default: return "image/jpeg";
            }
        }

        static Reply File200(string file, string type, bool cache)
        {
            var r = new Reply { ContentType = type, Bytes = File.ReadAllBytes(file) };
            if (cache) r.Headers["Cache-Control"] = "max-age=86400";
            return r;
        }

        static Reply NotFound(string msg)
        {
            return new Reply { Status = 404, ContentType = "application/json", Bytes = Encoding.UTF8.GetBytes(Store.Json.Serialize(new { error = msg })) };
        }

        static object SourceState()
        {
            return new Dictionary<string, object>
            {
                { "source", Store.Get<string>("wallpaper_source", "folders") }, { "folders", Wallpapers.Folders },
                { "categories", Online.Genre(Store.Get<string>("wallpaper_categories", "All")) }, { "genres", Online.GenreNames },
                { "job", Job() }, { "indexed", Count() },
            };
        }

        /// <summary>Windows' folder picker (it opens on this PC's screen); the chosen folder, or null.</summary>
        static string PickFolder()
        {
            string chosen = null;
            var t = new Thread(() =>
            {
                using (var owner = new System.Windows.Forms.Form { TopMost = true, ShowInTaskbar = false, Opacity = 0 })
                using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose a folder with wallpapers for Mochi RGB", ShowNewFolderButton = false })
                {
                    owner.Show();
                    if (d.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK) chosen = d.SelectedPath;
                    owner.Close();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(TimeSpan.FromSeconds(900));
            return !string.IsNullOrEmpty(chosen) && Directory.Exists(chosen) ? chosen : null;
        }

        public void Start()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;   // wallhaven.cc and GitHub need TLS 1.2
            var stored = Store.Get("wallpaper_folders");
            List<string> folders;
            if (stored == null)                  // first start: Windows' own wallpapers
            {
                folders = Wallpapers.DefaultFolders();
                Store.Set("wallpaper_folders", folders.Cast<object>().ToList());
                Store.Save();
            }
            else folders = J.List(stored).Select(f => Convert.ToString(f)).ToList();
            Wallpapers.SetFolders(folders);
            new Thread(RefreshState) { IsBackground = true }.Start();     // show the pictures already on the screens
            StartIndex();                                                  // measure any new pictures (+ previews)
            new Thread(() =>
            {
                // Every 10 min: pictures added to the wallpaper folders since (downloads, new collections) get
                // measured, so colour matching can choose them.
                while (!App.Stopping.WaitOne(600 * 1000))
                {
                    try { if (!JobRunning && Wallpapers.Unmeasured() > 0) IndexWallpapers(); }
                    catch (Exception e) { App.Log("wallpaper watch: " + e.Message); }
                }
            }) { IsBackground = true, Name = "wallpaper watch" }.Start();

            Api.State("wallpaper", () => new Dictionary<string, object>
            {
                { "indexed", Count() }, { "current", current }, { "pins", Pins() },
                { "source", Store.Get<string>("wallpaper_source", "folders") }, { "folders", Wallpapers.Folders },
                { "categories", Online.Genre(Store.Get<string>("wallpaper_categories", "All")) },
                { "genres", Online.GenreNames }, { "job", Job() },
            });

            Api.Get("/api/wallpaper-image", r =>
            {
                string p;
                if (current.TryGetValue(r.Query["m"] ?? "", out p) && File.Exists(p))
                {
                    var th = Wallpapers.ThumbPath(p);
                    if (!string.IsNullOrEmpty(r.Query["small"]) && File.Exists(th)) return File200(th, "image/jpeg", false);
                    return File200(p, ImageType(p), false);
                }
                return NotFound("none");
            });

            Api.Get("/api/wallpapers", r =>
            {
                var o = r.Query["o"] ?? "landscape";
                int off = Math.Max(0, J.Int(r.Query["offset"], 0)), lim = Math.Max(0, Math.Min(120, J.Int(r.Query["limit"], 48)));
                if (Store.Get<string>("wallpaper_source", "folders") == "online")
                {
                    List<Online.Item> found;
                    try { found = Online.Search(Color(), o, Store.Get<string>("wallpaper_categories", "110")); }
                    catch (Exception e)
                    {
                        return new Reply { Status = 502, ContentType = "application/json",
                                           Bytes = Encoding.UTF8.GetBytes(Store.Json.Serialize(new { error = "Couldn't reach wallhaven.cc: " + e.Message })) };
                    }
                    return new Dictionary<string, object>
                    {
                        { "total", found.Count }, { "online", true },
                        { "items", found.Skip(off).Take(lim).Select(i => new { online = i.full, thumb = i.thumb, name = i.id + " · " + i.size }).ToList() },
                    };
                }
                var entries = Wallpapers.Usable();
                Wallpapers.MakeThumbs(entries);
                var pool = Wallpapers.Ranked(Color(), o, entries);
                return new Dictionary<string, object>
                {
                    { "total", pool.Count },
                    { "items", pool.Skip(off).Take(lim).Select(e => new { path = e.path, name = Path.GetFileNameWithoutExtension(e.path) }).ToList() },
                };
            });

            Api.Get("/api/wallpaper-thumb", r =>
            {
                var p = r.Query["p"] ?? "";
                if (p != "" && Wallpapers.Usable().Any(e => e.path == p) && File.Exists(p))
                {
                    var th = Wallpapers.ThumbPath(p);
                    return File.Exists(th) ? File200(th, "image/jpeg", true) : File200(p, ImageType(p), true);
                }
                return NotFound("none");
            });

            Api.Post("/api/wallpaper", r =>
            {
                var act = r.Str("action"); var o = r.Str("orientation");
                var pins = Pins();
                if (act == "restore")
                {
                    if (!File.Exists(Wallpapers.BackupFile))
                        throw new BadRequest("Mochi RGB hasn't changed your wallpapers, so there's nothing to restore");
                    var saved = J.Obj(Store.Json.DeserializeObject(File.ReadAllText(Wallpapers.BackupFile, Encoding.UTF8)));
                    Wallpapers.SetWallpapers(saved.Where(x => x.Value != null).ToDictionary(x => x.Key, x => Convert.ToString(x.Value)));
                    pins.Clear();
                }
                else if (act == "set")             // you picked this picture for that screen: keep it until you say otherwise
                {
                    if (o != "portrait" && o != "landscape") throw new BadRequest("Unknown screen");
                    string p;
                    if (!string.IsNullOrEmpty(r.Str("online"))) p = Online.Download(r.Str("online"));   // a Wallhaven picture from the picker
                    else
                    {
                        p = r.Str("path", "");
                        if (!Wallpapers.Usable().Any(e => e.path == p)) throw new BadRequest("That picture isn't in your wallpaper folders");
                    }
                    Wallpapers.SetOrientation(o, p);
                    pins[o] = p;
                }
                else if (act == "auto")            // back to matching that screen to the color
                {
                    if (o != null) pins.Remove(o);
                    MatchWallpaper(o);
                }
                else if (act == "shuffle")         // another good match for that screen
                {
                    if (o != null) pins.Remove(o);
                    var src = WallSource();
                    var p = src != null ? src(Color(), o) : Wallpapers.Pick(Color(), o, Wallpapers.Usable(), 12);
                    if (p != null) Wallpapers.SetOrientation(o, p);
                }
                else                               // "Match both screens to my color": your own picks are let go too
                {
                    pins.Clear();
                    MatchWallpaper(null);
                }
                Store.Set("wallpaper_pins", pins);
                Store.Save();
                RefreshState();
                return new Dictionary<string, object> { { "current", current }, { "pins", pins } };
            });

            Api.Post("/api/wallpaper-source", r =>
            {
                // Where pictures come from: your folders (add / remove) or Wallhaven online (and which kinds).
                var source = r.Str("source");
                if (source == "folders" || source == "online") Store.Set("wallpaper_source", source);
                var cat = r.Str("categories");
                if (cat != null && Online.Genres.ContainsKey(cat)) Store.Set("wallpaper_categories", cat);
                var before = J.List(Store.Get("wallpaper_folders")).Select(f => Convert.ToString(f)).ToList();
                var list = before.ToList();
                if (MediaUtil.Truthy(r.Body, "add"))
                {
                    var chosen = PickFolder();
                    if (chosen != null && !list.Any(f => f.Equals(chosen, StringComparison.OrdinalIgnoreCase))) list.Add(chosen);
                }
                var remove = r.Str("remove");
                if (!string.IsNullOrEmpty(remove)) list = list.Where(f => !f.Equals(remove, StringComparison.OrdinalIgnoreCase)).ToList();
                if (!list.SequenceEqual(before))
                {
                    Store.Set("wallpaper_folders", list.Cast<object>().ToList());
                    Wallpapers.SetFolders(list);
                    StartIndex();
                }
                Store.Save();
                countCache = null;
                return SourceState();
            });

            Services.Provide("wallpapers", new WallpaperService());
        }

        public void Stop() { }
    }

    /// <summary>Wallpapers from the internet that match your color, from Wallhaven (https://wallhaven.cc). Off by default.
    /// Wallhaven's search can filter by color and screen shape and needs no account. Only Safe-for-work pictures are
    /// asked for. The only thing sent is the search: one of Wallhaven's 29 search colors (the one closest to your
    /// Lighting color) and the screen shape. Downloads are kept in data\wallpapers\online (the 40 newest).</summary>
    public static class Online
    {
        public class Item { public string id, full, thumb, size; }

        static string Cache { get { return Path.Combine(App.Data, "wallpapers", "online"); } }
        const string ApiUrl = "https://wallhaven.cc/api/v1/search";
        const string Agent = "MochiRGB/2.0 (wallpaper matching)";
        const int Keep = 40;
        const int MaxBytes = 60 * 1024 * 1024;          // 4K PNGs can be large
        // Wallhaven's search colors (its API only accepts these)
        public static readonly string[] Palette = { "660000", "990000", "cc0000", "cc3333", "ea4c88", "993399", "663399", "333399", "0066cc",
            "0099cc", "66cccc", "77cc33", "669900", "336600", "666600", "999900", "cccc33", "ffff00",
            "ffcc33", "ff9900", "ff6600", "cc6633", "996633", "663300", "000000", "999999", "cccccc", "ffffff", "424153" };
        static readonly Dictionary<string, string> Ratios = new Dictionary<string, string> { { "landscape", "16x9,16x10,21x9" }, { "portrait", "9x16,10x16,9x18" } };
        // Quality first: Wallhaven's most-liked pictures at 4K; only if a colour + genre has none, its favourites at 1440p.
        static readonly string[][] Quality =
        {
            new[] { "sorting=toplist&topRange=1y", "3840x2160", "2160x3840" },
            new[] { "sorting=favorites", "3840x2160", "2160x3840" },
            new[] { "sorting=favorites", "2560x1440", "1440x2560" },
        };
        // Genre -> (Wallhaven categories general/anime/people, tag search). Safe-for-work only, always.
        public static readonly string[] GenreNames = { "All", "General", "Anime", "Nature", "Landscapes", "Mountains", "Forest", "Ocean",
            "Sunset", "Night", "Space", "Abstract", "Minimalist", "Cities", "Architecture", "Cars", "Motorcycles", "Games", "Fantasy",
            "Sci-fi", "Cyberpunk", "Digital art", "Pixel art", "Animals", "Flowers", "Movies & TV", "Technology", "Japan", "Rain", "Snow" };
        static readonly string[][] GenreRows =
        {
            new[] { "110", "" }, new[] { "100", "" }, new[] { "010", "" }, new[] { "100", "nature" }, new[] { "100", "landscape" },
            new[] { "100", "mountains" }, new[] { "100", "forest" }, new[] { "100", "sea" }, new[] { "100", "sunset" }, new[] { "100", "night" },
            new[] { "110", "space" }, new[] { "110", "abstract" }, new[] { "110", "minimalism" }, new[] { "100", "cityscape" },
            new[] { "100", "architecture" }, new[] { "100", "car" }, new[] { "100", "motorcycle" }, new[] { "110", "video games" },
            new[] { "110", "fantasy art" }, new[] { "110", "science fiction" }, new[] { "110", "cyberpunk" }, new[] { "110", "digital art" },
            new[] { "110", "pixel art" }, new[] { "100", "animals" }, new[] { "100", "flowers" }, new[] { "110", "movies" },
            new[] { "100", "technology" }, new[] { "110", "Japan" }, new[] { "110", "rain" }, new[] { "100", "snow" },
        };
        public static readonly Dictionary<string, string[]> Genres = GenreNames.Select((n, i) => new { n, i }).ToDictionary(x => x.n, x => GenreRows[x.i]);
        static readonly Dictionary<string, string> Legacy = new Dictionary<string, string> { { "110", "All" }, { "100", "General" }, { "010", "Anime" } };
        static readonly Regex FullUrl = new Regex(@"^https://w\.wallhaven\.cc/full/[0-9a-z]{2}/wallhaven-[0-9a-z]+\.(jpg|jpeg|png)$");
        static readonly Dictionary<string, Tuple<DateTime, List<Item>>> cache = new Dictionary<string, Tuple<DateTime, List<Item>>>();
        static readonly Dictionary<string, List<string>> recent = new Dictionary<string, List<string>>();
        static readonly Random rnd = new Random();

        /// <summary>What the setting held before genres ("110"...) or a genre name -> a genre name.</summary>
        public static string Genre(string g)
        {
            string l;
            if (g != null && Legacy.TryGetValue(g, out l)) return l;
            return g != null && Genres.ContainsKey(g) ? g : "All";
        }

        static double[] Hsv(string hx)
        {
            return Wallpapers.Hsv(Convert.ToInt32(hx.Substring(0, 2), 16) / 255.0, Convert.ToInt32(hx.Substring(2, 2), 16) / 255.0,
                                  Convert.ToInt32(hx.Substring(4, 2), 16) / 255.0);
        }

        /// <summary>The Wallhaven search color that best matches rgb: same hue first, then brightness. (Plain color
        /// distance sent a dark purple to Wallhaven's grey and gave grey wallpapers.) Greys, black and white go to the
        /// closest neutral.</summary>
        public static string Nearest(Rgb rgb)
        {
            var c = Wallpapers.Hsv(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);
            double h = c[0], s = c[1], v = c[2];
            if (s < 0.2 || v < 0.12)
                return Palette.Where(p => Hsv(p)[1] < 0.25).OrderBy(p => Math.Abs(Hsv(p)[2] - v)).First();
            return Palette.OrderBy(p =>
            {
                var q = Hsv(p);
                if (q[1] < 0.25) return 9.0;
                double dh = Math.Min(Math.Abs(h - q[0]), 1 - Math.Abs(h - q[0]));
                return dh * 4 + Math.Abs(v - q[2]) * 0.8 + Math.Abs(s - q[1]) * 0.4;
            }).First();
        }

        static Dictionary<string, object> GetJson(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = Agent; req.Accept = "application/json"; req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            using (var resp = req.GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return J.Obj(Store.Json.DeserializeObject(rd.ReadToEnd()));
        }

        /// <summary>Matching pictures for one screen shape, best first (cached for an hour).</summary>
        public static List<Item> Search(Rgb rgb, string orientation, string genre)
        {
            var color = Nearest(rgb);
            genre = Genre(genre);
            var row = Genres[genre];
            var key = color + "|" + orientation + "|" + genre;
            lock (cache)
            {
                Tuple<DateTime, List<Item>> hit;
                if (cache.TryGetValue(key, out hit) && (DateTime.UtcNow - hit.Item1).TotalSeconds < 3600) return hit.Item2;
            }
            var items = new List<Item>();
            string ratios;
            if (!Ratios.TryGetValue(orientation ?? "", out ratios)) ratios = Ratios["landscape"];
            foreach (var q in Quality)
            {
                var url = ApiUrl + "?colors=" + color + "&categories=" + row[0] + "&purity=100&order=desc&" + q[0]
                          + "&ratios=" + Uri.EscapeDataString(ratios) + "&atleast=" + (orientation == "portrait" ? q[2] : q[1]);
                if (row[1] != "") url += "&q=" + Uri.EscapeDataString(row[1]);
                object data;
                GetJson(url).TryGetValue("data", out data);
                items = J.List(data).Select(J.Obj)
                         .Where(d => FullUrl.IsMatch(Convert.ToString(d.ContainsKey("path") ? d["path"] : "")))
                         .Select(d => new Item
                         {
                             id = Convert.ToString(d["id"]), full = Convert.ToString(d["path"]),
                             thumb = Convert.ToString(J.Obj(d.ContainsKey("thumbs") ? d["thumbs"] : null).ContainsKey("small") ? J.Obj(d["thumbs"])["small"] : ""),
                             size = Convert.ToString(d.ContainsKey("resolution") ? d["resolution"] : ""),
                         }).ToList();
                if (items.Count >= 6) break;
            }
            lock (cache) cache[key] = Tuple.Create(DateTime.UtcNow, items);
            return items;
        }

        /// <summary>Saves one Wallhaven picture (only Wallhaven's own picture addresses are accepted).</summary>
        public static string Download(string fullUrl)
        {
            if (!FullUrl.IsMatch(fullUrl ?? "")) throw new BadRequest("That isn't a Wallhaven picture");
            Directory.CreateDirectory(Cache);
            var dest = Path.Combine(Cache, Path.GetFileName(new Uri(fullUrl).AbsolutePath));
            if (!File.Exists(dest))
            {
                var req = (HttpWebRequest)WebRequest.Create(fullUrl);
                req.UserAgent = Agent; req.Timeout = 60000; req.ReadWriteTimeout = 60000;
                byte[] data;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if (!(resp.ContentType ?? "").StartsWith("image/")) throw new IOException("Wallhaven didn't send a picture");
                    using (var s = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        var buf = new byte[65536]; int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > MaxBytes) throw new IOException("That picture is too large");
                        }
                        data = ms.ToArray();
                    }
                }
                var tmp = dest + ".part";
                File.WriteAllBytes(tmp, data);
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
                Tidy();
            }
            File.SetLastWriteTime(dest, DateTime.Now);       // newest first when tidying
            return dest;
        }

        static void Tidy()
        {
            foreach (var old in new DirectoryInfo(Cache).GetFiles().Where(f => !f.Name.EndsWith(".part"))
                                                       .OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep))
            {
                try { old.Delete(); } catch (IOException) { }
            }
        }

        /// <summary>One of the best matching pictures for that screen shape, not one shown recently; downloaded and ready.</summary>
        public static string Pick(Rgb rgb, string orientation, string genre)
        {
            var items = Search(rgb, orientation, genre).Take(12).ToList();
            if (items.Count == 0) return null;
            Item choice;
            lock (recent)
            {
                List<string> seen;
                if (!recent.TryGetValue(orientation ?? "", out seen)) recent[orientation ?? ""] = seen = new List<string>();
                var fresh = items.Where(i => !seen.Contains(i.id)).ToList();
                if (fresh.Count == 0) fresh = items;
                choice = fresh[rnd.Next(fresh.Count)];
                seen.Add(choice.id);
                if (seen.Count > 6) seen.RemoveRange(0, seen.Count - 6);
            }
            return Download(choice.full);
        }

        [SelfTest]
        public static void WallhavenColours()
        {
            Check.That(Nearest(new Rgb(255, 0, 0)) == "cc0000" && Nearest(new Rgb(128, 128, 128)) == "999999"
                       && Nearest(new Rgb(0, 0, 0)) == "000000" && Nearest(new Rgb(255, 255, 255)) == "ffffff",
                       "Online: nearest Wallhaven search colour");
            Check.That(Genre("010") == "Anime" && Genre("Space") == "Space" && Genre("nope") == "All" && Genres.Count == 30,
                       "Online: genres, and the setting's older values");
            bool refused = false;
            try { Download("https://evil.example/full/ab/wallhaven-1.jpg"); } catch (BadRequest) { refused = true; }
            Check.That(refused && FullUrl.IsMatch("https://w.wallhaven.cc/full/ab/wallhaven-abc123.jpg"),
                       "Online: only Wallhaven's own picture addresses are downloaded");
        }
    }
}
