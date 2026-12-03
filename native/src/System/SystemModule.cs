// System hardware and cooling: the routes, /api/state keys, background loops and safety of service.py's Kraken,
// cooler-screen, cooling and GPU-fan parts.
//
// API:   POST /api/kraken {action: take|release}   POST /api/screen   POST /api/screen-brightness   POST /api/cooling
//        POST /api/upload (raw bytes, X-Filename, X-Purpose)   GET /api/lcd   GET /api/gif?i=   GET /api/media
//        GET /media/<name>   GET /screens/<file>   actions next-screen / prev-screen
// State: kraken, cooling, fans, gpu_fan_presets, gpu, fan_telemetry, cooling_components, temps, screen, designs,
//        pc_mochi, web_screens, gifs, screen_fps, cam_installed
// Services provided:
//   "kraken"  (KrakenService)  Worker, Owned, Take(automatic), Release(wait), NeedsRecovery(), ApplyScreen(), Quick(),
//             DesignsJson(withMochi), ScreenCheck(), CoolingCheck(), FirmwareCheck() (null when fine), InBootloader(),
//             RamCheck() (null when fine), Bootloader / RamStuck messages
//   "cooling" (CoolingService) Gpu, Cpu, Liquid, GpuTemp, BoardFans, Readings(), Components(), GpuFans
//   "vendor_art" (VendorArt)   For(Light) -> the device's original picture spec, or null
// Services used (dynamic, may be absent): "lighting".AddDevice(Light) / RemoveDevice(Light) for the Kraken ring and
//   NZXT fan lights, "lighting".Dark (why the lights are off; the Kraken isn't recovered while dark), "audio"
//   Acquire()/Samples()/Release() for the sound-visualizer screen.
// SAFETY: with --no-lights nothing here opens a device, a driver or NVML. On exit the GPU fans always go back to
// the driver's automatic control and the Kraken is released (and taken back on the next start).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Mochi
{
    public static class Presets
    {
        static double[][] P(params int[] v) { return Enumerable.Range(0, v.Length / 2).Select(i => new double[] { v[2 * i], v[2 * i + 1] }).ToArray(); }
        // pump curve by liquid °C (the cooler forces 100% at 60 °C itself)
        public static readonly Pairs Cooling = new Pairs
        {
            new KeyValuePair<string, object>("Quiet", P(20, 40, 35, 60, 40, 80, 45, 100)),
            new KeyValuePair<string, object>("Balanced", P(20, 60, 30, 75, 35, 85, 40, 100)),
            new KeyValuePair<string, object>("Performance", P(20, 80, 35, 100)),
        };
        public static readonly Pairs Fans = new Pairs
        {
            new KeyValuePair<string, object>("Silent", P(20, 20, 35, 25, 40, 40, 45, 70, 50, 100)),
            new KeyValuePair<string, object>("Balanced", P(20, 25, 35, 35, 40, 60, 45, 85, 50, 100)),
            new KeyValuePair<string, object>("Performance", P(20, 40, 35, 60, 40, 85, 45, 100)),
            new KeyValuePair<string, object>("Full speed", P(20, 100, 60, 100)),
        };
        // GPU fan % by GPU °C; "Auto" hands the fans back to the NVIDIA driver
        public static readonly Pairs GpuFans = new Pairs
        {
            new KeyValuePair<string, object>("Auto", null),
            new KeyValuePair<string, object>("Quiet", P(40, 30, 60, 38, 70, 55, 78, 80, 85, 100)),
            new KeyValuePair<string, object>("Balanced", P(35, 30, 55, 45, 65, 62, 75, 85, 82, 100)),
            new KeyValuePair<string, object>("Performance", P(30, 40, 50, 60, 60, 80, 70, 100)),
            new KeyValuePair<string, object>("Full speed", P(0, 100)),
        };
        // request field -> (settings key, presets)
        public static readonly Tuple<string, string, Pairs>[] Fields =
        {
            Tuple.Create("pump", "cooling", Cooling), Tuple.Create("fans", "fans", Fans), Tuple.Create("gpu_fans", "gpu_fans", GpuFans),
        };
        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string> { { "cooling", "Balanced" }, { "fans", "Balanced" }, { "gpu_fans", "Auto" } };
        public static string Get(string key) { var v = Store.Get(key) as string; return v ?? Defaults[key]; }
    }

    public class CoolingService
    {
        public volatile Dictionary<string, object> Gpu = new Dictionary<string, object>();   // GPU temperature / fan readings for the UI
        public volatile List<Dictionary<string, object>> BoardFans = new List<Dictionary<string, object>>();
        public double? Cpu;                     // CPU package temperature
        public GpuFans GpuFans;
        public int RadiatorFanCount;
        public KrakenService K;
        public object GpuTemp { get { object v; return Gpu.TryGetValue("temp", out v) ? v : null; } }
        public object Liquid { get { var w = K.Worker; return w != null ? w.Liquid : null; } }
        public List<Dictionary<string, object>> Readings() { return FanSensors.Telemetry(K.Worker, Gpu, BoardFans); }
        public List<Dictionary<string, object>> Components()
        {
            bool pny;
            lock (GpuAdapter.Live) pny = GpuAdapter.Live.Any(g => g.Name == "PNY RTX 4070 Ti");
            return FanSensors.Components(Readings(), RadiatorFanCount, pny);
        }
    }

    public class KrakenService
    {
        public const string Bootloader = "The Kraken is in its firmware loader (USB 1E71:3011 'BOOTarea'), so its screen and ring can't "
                                       + "respond. The pump keeps running safely. Shut the PC down, switch the power supply off for 15 "
                                       + "seconds, then start it again. If it still shows this, open NZXT CAM once to restore its firmware.";
        public const string RamStuck = RamAdapter.RAM_STUCK;
        readonly object gate = new object();
        public volatile KrakenWorker Worker;
        readonly List<Light> mine = new List<Light>();
        public bool ShuttingDown;

        public bool Owned { get { var w = Worker; return w != null && w.IsAlive; } }

        static Dictionary<string, object> C(string id, string label, string status, string message)
        {
            return new Dictionary<string, object> { { "id", id }, { "label", label }, { "status", status }, { "message", message } };
        }

        static bool Dark()
        {
            try
            {
                dynamic l = Services.Get("lighting");
                if (l == null) return false;
                object d = l.Dark;
                var c = d as System.Collections.ICollection;
                return c != null ? c.Count > 0 : d is bool && (bool)d;
            }
            catch (Exception) { return false; }
        }

        public static bool CamRunning() { return Process.GetProcessesByName("NZXT CAM").Length > 0; }

        static void CloseCam()
        {
            foreach (var p in Process.GetProcessesByName("NZXT CAM")) { try { p.Kill(); } catch (Exception) { } }
            Thread.Sleep(3000);
        }

        void DropDevices()
        {
            List<Light> drop;
            lock (mine) { drop = mine.ToList(); mine.Clear(); }
            foreach (var d in drop)
            {
                try { dynamic l = Services.Get("lighting"); if (l != null) l.RemoveDevice(d); }
                catch (Exception e) { App.Log("kraken: lighting couldn't drop " + d.Name + ": " + e.Message); }
            }
        }

        void AddDevice(Light d)
        {
            lock (mine) mine.Add(d);
            try
            {
                dynamic l = Services.Get("lighting");
                if (l == null) App.Log("kraken: no lighting engine yet for " + d.Name);
                else l.AddDevice(d);
            }
            catch (Exception e) { App.Log("kraken: lighting couldn't take " + d.Name + ": " + e.Message); }
        }

        public bool NeedsRecovery()
        {
            var w = Worker;
            return J.Bool(Store.Get("kraken_owned")) && !Dark() && !App.Stopping.WaitOne(0) && !ShuttingDown && (w == null || !w.IsAlive);
        }

        /// <summary>Take the cooler from NZXT CAM. automatic: a quiet recovery (false when not needed or CAM runs).</summary>
        public bool Take(bool automatic = false)
        {
            if (App.NoLights) throw new IOException("Mochi RGB was started with --no-lights: it doesn't touch the Kraken");
            lock (gate)
            {
                if (automatic && (!NeedsRecovery() || CamRunning())) return false;
                var old = Worker;
                if (old != null && old.IsAlive)
                {
                    if (old.StopFlag) throw new IOException("The Kraken is still releasing. Try again when it finishes.");
                    return false;
                }
                if (!automatic) CloseCam();
                if (old != null) DropDevices();
                var w = new KrakenWorker();
                w.FanCurve = (double[][])Presets.Fans.Get(Presets.Get("fans"));
                w.Start();
                Worker = w;
                if (!w.Ready.WaitOne(15000) || !w.IsAlive || !string.IsNullOrEmpty(w.Error))
                {
                    w.StopFlag = true;
                    throw new IOException(!string.IsNullOrEmpty(w.Error) ? w.Error : "The Kraken did not start. Check its USB connection.");
                }
                // The Kraken's own fan header follows the same curve as the case fans.
                w.Send("curves", Presets.Cooling.Get(Presets.Get("cooling")), Presets.Fans.Get(Presets.Get("fans")));
                ApplyScreen();
                w.Send("brightness", J.Int(Store.Get("screen_brightness"), 60));
                AddDevice(new KrakenRingAdapter(w));
                if (w.FanChannels.Count > 0) AddDevice(new FanLightsAdapter(w, w.FanChannels));
                if (!automatic) { Store.Set("kraken_owned", true); Store.Save(); }
                return true;
            }
        }

        public void Release(bool wait = false)
        {
            lock (gate)
            {
                var w = Worker;
                if (w != null)
                {
                    w.StopFlag = true;
                    DropDevices();
                    w.Join(wait ? -1 : 10000);
                    if (w.IsAlive && !App.Stopping.WaitOne(0)) throw new IOException("The Kraken is still releasing. Wait a moment, then try again.");
                    Worker = null;
                }
                Store.Set("kraken_owned", false);
                Store.Save();
            }
            // NZXT CAM is NOT opened here: every time it runs it switches its own "start with Windows" back on.
        }

        public static string OverlayUrl(string path, string kind, bool temps)
        {
            var page = Path.Combine(App.Data, "overlay.html");
            File.WriteAllText(page, Overlay.Html, Encoding.UTF8);
            var q = new Pairs();
            q.Set("bg", new Uri(Path.GetFullPath(path)).AbsoluteUri); q.Set("type", kind); q.Set("temps", temps ? "1" : "0");
            return new Uri(page).AbsoluteUri + "?" + Py.UrlEncode(q);
        }

        public static int[] GifSize(string path)
        {
            try
            {
                var head = new byte[10];
                using (var f = File.OpenRead(path)) if (f.Read(head, 0, 10) < 10) return null;
                return head[0] == 'G' && head[1] == 'I' && head[2] == 'F' ? new[] { head[6] | head[7] << 8, head[8] | head[9] << 8 } : null;
            }
            catch (Exception) { return null; }
        }

        public void ApplyScreen()
        {
            var w = Worker;
            if (w == null) return;
            var mode = Store.Get("screen_mode") as string ?? "web";
            var value = Store.Get("screen_value") as string;
            bool temps = J.Bool(Store.Get("screen_temps"), true);
            if (mode == "custom")
            {
                var low = (value ?? "").ToLowerInvariant();
                var kind = new[] { ".mp4", ".webm", ".mov", ".m4v" }.Any(low.EndsWith) ? "video" : "image";
                var size = GifSize(value);
                if (low.EndsWith(".gif") && !temps && size != null && size[0] == 640 && size[1] == 640) w.Send("screen", "gif", value);
                else w.Send("screen", "web", OverlayUrl(value, kind, temps));
            }
            else if (mode == "color") w.Send("screen", "color", Rgb.Parse(Store.Get("color") as string ?? "#FFB7C5"));
            else w.Send("screen", mode, value);
        }

        public List<Dictionary<string, object>> DesignsJson(bool withMochi) { return Designs.Json(withMochi); }

        /// <summary>The Kraken / screen part of the tray's quick state.</summary>
        public Dictionary<string, object> Quick()
        {
            bool pc = Designs.PcMochi();
            return new Dictionary<string, object>
            {
                { "kraken", Owned },
                { "screen", new Dictionary<string, object> { { "mode", Store.Get("screen_mode") }, { "value", Store.Get("screen_value") }, { "design", Designs.Current() } } },
                { "designs", Designs.Json(pc).Select(d => new Dictionary<string, object> { { "id", d["id"] }, { "name", d["name"] } }).ToList() },
                { "pc_mochi", pc }, { "liquid", Owned ? Worker.Liquid : null },
            };
        }

        public Dictionary<string, object> ScreenCheck()
        {
            var w = Worker;
            if (!J.Bool(Store.Get("kraken_owned"))) return C("screen", "Cooler screen", "unavailable", "Mochi is not controlling a cooler display.");
            if (w == null || !w.IsAlive || w.StopFlag) return C("screen", "Cooler screen", "warning", "The saved cooler display connection is unavailable.");
            if (!string.IsNullOrEmpty(w.Error)) return C("screen", "Cooler screen", "warning", "The cooler screen reported an error. Mochi will check it again.");
            var request = w.ScreenRequested; var delivery = w.ScreenDelivery;
            if (request == null || delivery == null || !ReferenceEquals(delivery.Item1, request))
                return C("screen", "Cooler screen", "pending", "Waiting for the cooler to receive the selected display.");
            if (request.Mode == "web" && Mono.Now - delivery.Item2 > 20) return C("screen", "Cooler screen", "warning", "The cooler stopped receiving new display frames.");
            return C("screen", "Cooler screen", "ok", "The cooler accepted the selected display.");
        }

        public Dictionary<string, object> CoolingCheck(CoolingService cooling)
        {
            var w = Worker;
            var readings = cooling.Readings();
            if (J.Bool(Store.Get("kraken_owned")) && (w == null || !w.IsAlive || w.StatusAt == null || Mono.Now - w.StatusAt.Value > FanSensors.FreshSeconds))
                return C("cooling", "Cooling telemetry", "warning", "The Kraken is not publishing current cooling readings.");
            if (readings.Count > 0) return C("cooling", "Cooling telemetry", "ok", readings.Count + " current readings from available sensors.");
            return C("cooling", "Cooling telemetry", "unavailable", "This PC has no cooling input Mochi can currently read.");
        }

        /// <summary>Read-only: the Kraken Elite re-enumerates as 1E71:3011 'BOOTarea' when it drops into its bootloader.</summary>
        public bool InBootloader()
        {
            if (App.NoLights) return false;
            var v = SlowCache.Get("kraken_boot", 30, () => Hid.Enumerate(0x1E71, 0x3011).Any(i => (i.Product ?? "").ToLowerInvariant().Contains("boot")));
            return v is bool && (bool)v;
        }

        public Dictionary<string, object> FirmwareCheck() { return InBootloader() ? C("kraken-firmware", "Kraken", "warning", Bootloader) : null; }

        public Dictionary<string, object> RamCheck()
        {
            var r = RamAdapter.Current;
            return r != null && r.Stuck ? C("memory", "RAM lights", "warning", RamStuck) : null;
        }
    }

    public class SystemModule : IModule
    {
        public int Order { get { return 20; } }
        readonly KrakenService kraken = new KrakenService();
        readonly CoolingService cooling = new CoolingService();

        static readonly Dictionary<string, object> Defaults = new Dictionary<string, object>
        {
            { "kraken_owned", false }, { "screen_mode", "web" }, { "screen_design", null }, { "screen_options", new Dictionary<string, object>() },
            { "screen_photo", null }, { "screen_temps", true }, { "screen_brightness", 60 }, { "cooling", "Balanced" }, { "fans", "Balanced" }, { "gpu_fans", "Auto" },
        };

        public void Start()
        {
            var have = Store.Snapshot();
            foreach (var d in Defaults) if (!have.ContainsKey(d.Key)) Store.Set(d.Key, d.Value);
            if (!have.ContainsKey("screen_value")) Store.Set("screen_value", "http://127.0.0.1:" + App.Port + "/screens/duo.html?accent=FFB7C5&accent2=A7D8F0");
            foreach (var f in Presets.Fields)
            {
                var cur = Store.Get(f.Item2) as string;
                if (cur == null || !f.Item3.Has(cur)) Store.Set(f.Item2, Presets.Defaults[f.Item2]);
            }
            cooling.K = kraken;
            cooling.RadiatorFanCount = FanSensors.RadiatorFanCount(Path.Combine(App.Data, "cooling-layout.json"));
            Services.Provide("kraken", kraken);
            Services.Provide("cooling", cooling);
            Services.Provide("vendor_art", new VendorArt());
            Routes();
            StateParts();
            Loop("board fans", BoardFanLoop);
            if (App.NoLights) return;
            Loop("gpu fans", GpuFanLoop);
            Loop("kraken", KrakenLoop);
        }

        static void Loop(string name, ThreadStart body)
        {
            new Thread(() => { try { body(); } catch (Exception e) { App.Log(name + ": " + e); } }) { IsBackground = true, Name = name }.Start();
        }

        public void Stop()
        {
            kraken.ShuttingDown = true;
            var f = cooling.GpuFans;
            if (f != null)
            {
                try { f.Auto(); } catch (Exception) { }        // never leave the GPU fans pinned once Mochi RGB stops
            }
            if (kraken.Worker != null)
            {
                try
                {
                    kraken.Release(true);
                    Store.Set("kraken_owned", true);           // next start takes the cooler back
                    Store.Save();
                }
                catch (Exception e) { App.Log("Kraken shutdown: " + e.Message); }
            }
        }

        // ---------------------------------------------------------------- loops
        void BoardFanLoop()
        {
            while (!App.Stopping.WaitOne(0))
            {
                cooling.BoardFans = FanSensors.BoardFans();
                App.Stopping.WaitOne(cooling.BoardFans.Count > 0 ? 5000 : 45000);
            }
        }

        /// <summary>Every 2 s: read the GPU, and drive its fans from the chosen curve (or leave them on auto).</summary>
        void GpuFanLoop()
        {
            try { cooling.GpuFans = new GpuFans(); }
            catch (Exception e) { App.Log("GPU fans: " + e.Message); return; }
            App.Log("GPU fans: " + cooling.GpuFans.Count + " found");
            while (!App.Stopping.WaitOne(0))
            {
                var f = cooling.GpuFans;
                var mode = Presets.Get("gpu_fans");
                try
                {
                    var temp = f.Temperature();
                    try { cooling.Cpu = CpuTemp.Get(); } catch (Exception) { cooling.Cpu = null; }
                    var curve = Presets.GpuFans.Get(mode) as double[][];
                    if (curve == null) { if (f.Manual) f.Auto(); }
                    else if (temp != null) f.SetSpeed(Hue2.Interp(curve, temp.Value));
                    cooling.Gpu = new Dictionary<string, object> { { "temp", temp }, { "fans", f.Status() }, { "mode", mode }, { "error", "" } };
                }
                catch (IOException e)
                {
                    var g = new Dictionary<string, object>(cooling.Gpu);
                    g["error"] = e.Message;
                    cooling.Gpu = g;
                }
                App.Stopping.WaitOne(2000);
            }
            try { cooling.GpuFans.Auto(); } catch (Exception) { }     // stopping: back to auto at once (Stop does it too)
        }

        void KrakenLoop()
        {
            // Give the lighting engine a moment to be there (it takes the ring and fan lights).
            for (int i = 0; i < 50 && Services.Get("lighting") == null && !App.Stopping.WaitOne(0); i++) Thread.Sleep(200);
            if (J.Bool(Store.Get("kraken_owned")))
            {
                try { kraken.Take(); } catch (Exception e) { App.Log("kraken: " + e.Message); }
            }
            double retryAt = 0, delay = 30;
            while (!App.Stopping.WaitOne(30000))
            {
                if (kraken.NeedsRecovery() && Mono.Now >= retryAt)
                {
                    bool recovered;
                    try { recovered = kraken.Take(true); }
                    catch (Exception e) { App.Log("Kraken recovery: " + e.Message); recovered = false; }
                    if (recovered) { App.Log("diagnostics: recovered the previously selected Kraken connection"); retryAt = 0; delay = 30; }
                    else { retryAt = Mono.Now + delay; delay = Math.Min(delay * 2, 120); }
                }
            }
        }

        // ---------------------------------------------------------------- API
        static Reply Bytes(int status, string type, byte[] b) { return new Reply { Status = status, ContentType = type, Bytes = b }; }
        static Reply NotFound(string error) { return Bytes(404, "application/json", Encoding.UTF8.GetBytes(Store.Json.Serialize(new { error = error }))); }

        void Routes()
        {
            Api.Post("/api/kraken", r =>
            {
                if (r.Str("action") == "take") kraken.Take(); else kraken.Release();
                return null;
            });
            Api.Post("/api/screen", r =>
            {
                App.Log(string.Format("screen: set by {0} ({1}): {2}", r.Context != null ? Convert.ToString(r.Context.Request.RemoteEndPoint) : "?",
                                      r.Headers != null ? r.Headers["User-Agent"] : "?", Encoding.UTF8.GetString(r.Raw.Take(200).ToArray())));
                return Screen(r.Body);
            });
            Api.Post("/api/screen-brightness", r =>
            {
                if (!r.Has("value")) throw new InvalidOperationException("'value'");
                Store.Set("screen_brightness", J.Int(r.Body["value"]));
                Store.Save();
                var w = kraken.Worker;
                if (w != null) w.Send("brightness", J.Int(Store.Get("screen_brightness")));
                return null;
            });
            Api.Post("/api/cooling", r => CoolingRoute(r.Body));
            Api.Post("/api/upload", Upload);
            Api.Get("/api/lcd", r =>
            {
                var w = kraken.Worker;
                var cap = w != null ? w.Capturer : null;
                var p = cap != null ? cap.Preview : null;
                return p != null ? (object)Bytes(200, "image/jpeg", Convert.FromBase64String(p)) : NotFound("no live screen");
            });
            Api.Prefix("GET", "/media/", r =>
            {
                var name = Uri.UnescapeDataString(r.Path.Substring("/media/".Length));
                if (Designs.MediaOk(name))
                    return Bytes(200, Designs.MediaTypes[Path.GetExtension(name).ToLowerInvariant()], File.ReadAllBytes(Path.Combine(Designs.MediaDir, name)));
                return NotFound("no such picture");
            });
            Api.Get("/api/media", r => Designs.MediaList());
            Api.Get("/api/gif", r =>
            {
                var gifs = Designs.CamGifs();
                int i = int.Parse(r.Query["i"] ?? "0");
                return i >= 0 && i < gifs.Count ? (object)Bytes(200, "image/gif", File.ReadAllBytes(gifs[i])) : NotFound("no such gif");
            });
            Api.Prefix("GET", "/screens/", r =>          // cooler screen designs
            {
                var root = Path.GetFullPath(SysPaths.ScreensDir());
                var full = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(r.Path.Substring("/screens/".Length)).Replace('/', '\\')));
                if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return NotFound("not found");
                var types = new Dictionary<string, string> { { ".html", "text/html" }, { ".js", "text/javascript" }, { ".css", "text/css" }, { ".svg", "image/svg+xml" },
                                                             { ".png", "image/png" }, { ".ico", "image/x-icon" }, { ".json", "application/json" }, { ".webmanifest", "application/manifest+json" } };
                string t;
                if (!types.TryGetValue(Path.GetExtension(full), out t)) t = "application/octet-stream";
                return Bytes(200, t + (t.StartsWith("text") ? "; charset=utf-8" : ""), File.ReadAllBytes(full));
            });
            Api.Action("next-screen", r => StepScreen(1));
            Api.Action("prev-screen", r => StepScreen(-1));
        }

        object Screen(Dictionary<string, object> b)
        {
            var design = b.ContainsKey("design") ? b["design"] as string : null;
            if (!string.IsNullOrEmpty(design))
            {
                // A Display Mode, optionally with new settings ({"design": "triple_gif", "options": {"bg": "photo.jpg"}})
                if (Designs.Mode(design) == null) throw new BadRequest("There's no screen mode '" + design + "'");
                if (design == "mochi" && !Designs.PcMochi()) throw new BadRequest("Mochi's screen needs the Mochi app running on this PC");
                if (b.ContainsKey("options") && b["options"] is Dictionary<string, object>)
                {
                    var opts = Designs.Clean(design, (Dictionary<string, object>)b["options"]);
                    var chosen = new Dictionary<string, object>(J.Obj(Store.Get("screen_options")));
                    var mine = new Pairs(J.Obj(chosen.ContainsKey(design) ? chosen[design] : null));
                    mine.Merge(opts);
                    chosen[design] = mine.ToDict();
                    Store.Set("screen_options", chosen);
                }
                var t = Designs.Target(design);
                Store.Set("screen_mode", t.Item1); Store.Set("screen_value", t.Item2); Store.Set("screen_design", design);
                if (new[] { "media", "single_gif", "dual_gif", "triple_gif", "mochi" }.Contains(design) && !string.IsNullOrEmpty(Designs.Options(design).S("bg")))
                    Store.Set("screen_photo", Path.Combine(Designs.MediaDir, Designs.Options(design).S("bg")));
            }
            else
            {
                foreach (var k in new[] { "screen_mode", "screen_value", "screen_temps" }) if (b.ContainsKey(k)) Store.Set(k, b[k]);
                bool gif = b.ContainsKey("gif") && b["gif"] != null;
                if (gif) { Store.Set("screen_mode", "gif"); Store.Set("screen_value", Designs.CamGifs()[J.Int(b["gif"], -1)]); }
                if (b.ContainsKey("screen_mode") || b.ContainsKey("screen_value") || gif)
                {
                    Store.Set("screen_design", Store.Get("screen_mode") as string == "web" ? Designs.Of(Store.Get("screen_value") as string) : null);
                    if (Store.Get("screen_mode") as string == "custom") Store.Set("screen_photo", Store.Get("screen_value"));
                }
            }
            Store.Save();
            kraken.ApplyScreen();
            return new Dictionary<string, object> { { "design", Designs.Current() }, { "url", Store.Get("screen_value") } };
        }

        object CoolingRoute(Dictionary<string, object> b)
        {
            var change = new Dictionary<string, object>();
            foreach (var f in Presets.Fields)
            {
                if (!b.ContainsKey(f.Item1)) continue;
                var v = b[f.Item1] as string;
                if (v == null || !f.Item3.Has(v)) throw new BadRequest("Choose a supported " + f.Item1.Replace('_', ' ') + " preset");
                change[f.Item2] = v;
            }
            if (change.Count == 0) return null;
            var previous = change.Keys.ToDictionary(k => k, k => Store.Get(k));
            foreach (var c in change) Store.Set(c.Key, c.Value);
            try { Store.Save(); }
            catch (Exception) { foreach (var p in previous) Store.Set(p.Key, p.Value); throw; }
            var w = kraken.Worker;
            if (w != null)
            {
                var fans = (double[][])Presets.Fans.Get(Presets.Get("fans"));
                w.FanCurve = fans;
                w.Send("curves", Presets.Cooling.Get(Presets.Get("cooling")), fans);
            }
            return null;
        }

        object Upload(Request r)
        {
            var name = Path.GetFileName(Uri.UnescapeDataString(r.Headers["X-Filename"] ?? "upload.bin"));
            Directory.CreateDirectory(Designs.MediaDir);
            var dest = Path.Combine(Designs.MediaDir, name);
            bool background = r.Headers["X-Purpose"] == "background";       // only saved, to go behind a design
            if (background && !Designs.MediaTypes.ContainsKey(Path.GetExtension(name).ToLowerInvariant()))
                throw new InvalidOperationException("Pictures, GIFs and videos only (PNG, JPG, GIF, WEBP, MP4, WEBM)");
            File.WriteAllBytes(dest, r.Raw);
            if (background) return new Dictionary<string, object> { { "ok", true }, { "name", name }, { "url", Designs.MediaUrl(name) } };
            if (Designs.MediaOk(name))            // shown as Image/GIF (the picture as it is)
            {
                var chosen = new Dictionary<string, object>(J.Obj(Store.Get("screen_options")));
                var media = new Pairs(J.Obj(chosen.ContainsKey("media") ? chosen["media"] : null));
                media.Set("bg", name);
                chosen["media"] = media.ToDict();
                Store.Set("screen_options", chosen);         // first: the address below is built from it
                Store.Set("screen_mode", "web"); Store.Set("screen_value", Designs.Url("media")); Store.Set("screen_design", "media"); Store.Set("screen_photo", dest);
            }
            else { Store.Set("screen_mode", "custom"); Store.Set("screen_value", dest); Store.Set("screen_design", null); Store.Set("screen_photo", dest); }
            Store.Save();
            kraken.ApplyScreen();
            return new Dictionary<string, object> { { "ok", true }, { "path", dest } };
        }

        /// <summary>CAM's Display Modes in CAM's order (Mochi first), each with the settings chosen for it; modes that can't
        /// show anything yet (no picture, no web integration, no Mochi app) are skipped.</summary>
        void StepScreen(int step)
        {
            Func<string, bool> ready = did =>
            {
                if (did == "mochi") return Designs.PcMochi();
                try { Designs.Target(did); return true; } catch (BadRequest) { return false; }
            };
            var ids = Designs.Modes.Where(m => !m.Extra && ready(m.Id)).Select(m => m.Id).ToList();
            var cur = Designs.Current();
            int i = ids.Contains(cur) ? ids.IndexOf(cur) : (step > 0 ? -1 : 0);
            var did2 = ids[((i + step) % ids.Count + ids.Count) % ids.Count];
            var t = Designs.Target(did2);
            Store.Set("screen_mode", t.Item1); Store.Set("screen_value", t.Item2); Store.Set("screen_design", did2);
            kraken.ApplyScreen();
            Store.Save();
        }

        void StateParts()
        {
            Api.State("kraken", () =>
            {
                var k = kraken.Worker;
                return new Dictionary<string, object>
                {
                    { "owned", k != null && k.IsAlive }, { "status", k != null ? k.Status : new Dictionary<string, object>() },
                    { "error", k != null ? k.Error : "" }, { "fans", k != null ? k.FanStatus : new List<Dictionary<string, object>>() },
                    { "screen", k != null ? k.Screen.ToJson() : null },
                };
            });
            Api.State("cooling", () => Presets.Cooling.Select(p => p.Key).ToList());
            Api.State("fans", () => Presets.Fans.Select(p => p.Key).ToList());
            Api.State("gpu_fan_presets", () => Presets.GpuFans.Select(p => p.Key).ToList());
            Api.State("gpu", () => cooling.Gpu);
            Api.State("fan_telemetry", () => cooling.Readings());
            Api.State("cooling_components", () => cooling.Components());
            Api.State("temps", () => new Dictionary<string, object> { { "cpu", cooling.Cpu }, { "gpu", cooling.GpuTemp }, { "liquid", cooling.Liquid } });
            Api.State("screen", () =>
            {
                var k = kraken.Worker;
                var cap = k != null ? k.Capturer : null;
                return new Dictionary<string, object> { { "mode", Store.Get("screen_mode") }, { "value", Store.Get("screen_value") }, { "design", Designs.Current() },
                                                        { "live", cap != null && cap.Preview != null } };
            });
            Api.State("designs", () => Designs.Json(Designs.PcMochi()));
            Api.State("pc_mochi", () => Designs.PcMochi());
            Api.State("web_screens", () => Designs.WebIntegrations());
            Api.State("gifs", () => { var g = SlowCache.Get("gifs", 30, () => Designs.CamGifs()) as List<string>; return g == null ? 0 : g.Count; });
            Api.State("screen_fps", () => { var k = kraken.Worker; return k != null ? k.Fps : null; });
            Api.State("cam_installed", () => File.Exists(Designs.CamExe));
        }

        [SelfTest]
        public static void PresetTests()
        {
            Check.That(string.Join(",", Presets.Cooling.Select(p => p.Key)) == "Quiet,Balanced,Performance"
                       && string.Join(",", Presets.GpuFans.Select(p => p.Key)) == "Auto,Quiet,Balanced,Performance,Full speed"
                       && Presets.GpuFans.Get("Auto") == null && ((double[][])Presets.Fans.Get("Full speed"))[1][0] == 60, "Cooling: presets as the Python app lists them");
            var u = KrakenService.OverlayUrl(Path.Combine(Path.GetTempPath(), "a b.gif"), "image", false);
            Check.That(u.StartsWith("file:///") && u.Contains("overlay.html?bg=file%3A%2F%2F%2F") && u.EndsWith("&type=image&temps=0"), "Screen: picture overlay page address");
            try { File.Delete(Path.Combine(App.Data, "overlay.html")); } catch (Exception) { }
        }
    }

    /// <summary>overlay.html: a picture or video on the Kraken screen with live readings (NZXT CAM's web screen interface).</summary>
    public static class Overlay
    {
        public const string Html = @"<!doctype html>
<html>
<head>
<meta charset=""utf-8"">
<title>Mochi RGB screen</title>
<style>
  /* The Kraken Elite screen: 640 x 640, round. */
  html, body { margin: 0; width: 640px; height: 640px; overflow: hidden; background: #000; }
  #bg { position: absolute; inset: 0; width: 640px; height: 640px; object-fit: cover; }
  #shade { position: absolute; inset: 0;
           background: radial-gradient(circle at 50% 45%, rgba(0,0,0,.15) 0, rgba(0,0,0,.45) 75%); }
  .reading { position: absolute; color: #fff; font-family: ""Segoe UI"", sans-serif; text-align: center;
             text-shadow: 0 2px 10px rgba(0,0,0,.7); transform: translate(-50%, -50%); }
  .reading b { display: block; font-weight: 800; line-height: .9; }
  .reading b::after { content: ""°""; font-size: .35em; vertical-align: top; margin-left: 2px; }
  .reading.none b::after { content: """"; }
  .reading span { display: block; font-weight: 700; }
  #cpu { left: 215px; top: 320px; } #cpu b { font-size: 190px; } #cpu span { font-size: 36px; }
  #gpu { left: 480px; top: 270px; } #gpu b { font-size: 80px; } #gpu span { font-size: 24px; }
  #liquid { left: 480px; top: 410px; } #liquid b { font-size: 80px; } #liquid span { font-size: 24px; }
  body.notemps .reading { display: none; }
</style>
</head>
<body>
<div id=""bgwrap""></div>
<div id=""shade""></div>
<div class=""reading none"" id=""cpu""><b>--</b><span>CPU</span></div>
<div class=""reading none"" id=""gpu""><b>--</b><span>GPU</span></div>
<div class=""reading none"" id=""liquid""><b>--</b><span>Liquid</span></div>
<script>
  // ?bg=<file url>&type=image|video&temps=0|1
  const q = new URLSearchParams(location.search);
  const bg = q.get('bg');
  if (bg) {
    const el = document.createElement(q.get('type') === 'video' ? 'video' : 'img');
    el.id = 'bg';
    el.src = bg;
    if (el.tagName === 'VIDEO') { el.autoplay = true; el.loop = true; el.muted = true; el.playsInline = true; }
    document.getElementById('bgwrap').appendChild(el);
  }
  if (q.get('temps') === '0') document.body.classList.add('notemps');

  function setReading(id, value) {
    const el = document.getElementById(id);
    const ok = typeof value === 'number' && isFinite(value);
    el.querySelector('b').textContent = ok ? Math.round(value) : '--';
    el.classList.toggle('none', !ok);
  }
  // Same interface NZXT CAM uses for web screens, so Mochi RGB can fill it in.
  window.nzxt = { v1: { onMonitoringDataUpdate: function (data) {
    setReading('cpu', data.cpus && data.cpus[0] && data.cpus[0].temperature);
    setReading('gpu', data.gpus && data.gpus[0] && data.gpus[0].temperature);
    setReading('liquid', data.kraken && data.kraken.liquidTemperature);
  } } };
</script>
</body>
</html>
";
    }
}
