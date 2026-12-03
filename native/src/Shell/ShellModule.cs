// The app shell: settings switches, start-with-Windows, other RGB apps, quitting, diagnostics, the update notice.
//   GET  /api/health                  {ok, version, devices, pid, root, data, stopping}   (startup.py / Setup / Stream Dock)
//   GET  /api/app   POST /api/app     {startup, block_vendors, version, data, admin} (+ done, after razer_wizard_off)
//   POST /api/settings                tray, sleep/display/lock_lights_off, battery_alerts, setup_done -> those keys
//   POST /api/quit                    App.Quit, logging who asked (User-Agent)
//   GET/POST /api/diagnostics         snapshot; POST {action: check|discover|recover|repair, device}
//   GET/POST /api/diagnostics/effects lighting probes (handled by the "lighting" part, see Diagnostics.cs)
//   /api/state keys: app, rivals, tray, admin, update, settings (all settings with the shell's defaults; a later
//                    module may register "settings" again to add its own, e.g. lighting's tune)
//   actions: "open" (the window), "quit"
// Provides: Services "diagnostics" (Diagnostics), "startup" (this ShellModule: RivalApps(), KeepRivalsOff(), Repair()).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Mochi
{
    public class ShellModule : IModule
    {
        public int Order { get { return 10; } }     // early: the window, tray and "settings" exist before the rest
        public static readonly Diagnostics Diag = new Diagnostics();
        public static readonly string[] Switches = { "tray", "sleep_lights_off", "display_lights_off", "lock_lights_off", "battery_alerts", "setup_done" };
        static bool hadSettings;
        static Dictionary<string, object> update = new Dictionary<string, object>();
        const string Latest = "https://api.github.com/repos/Tuofie/mochi-rgb/releases/latest";
        const string Download = "https://github.com/Tuofie/mochi-rgb/releases/latest";

        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        // -------------------------------------------------------------------------------- settings
        /// <summary>The shell's settings defaults (service.DEFAULTS). Settings saved before the welcome screen existed
        /// mean that PC is set up already.</summary>
        public static object Default(string key)
        {
            switch (key)
            {
                case "tray": case "sleep_lights_off": case "battery_alerts": return true;
                case "display_lights_off": case "lock_lights_off": return false;
                case "setup_done": return hadSettings;
            }
            return null;
        }

        public static bool Setting(string key) { var v = Store.Get(key); return v is bool ? (bool)v : (bool)Default(key); }

        /// <summary>Python's bool(): false, 0, "", null, [] and {} are off; anything else is on.</summary>
        public static bool Truthy(object v)
        {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            if (v is string) return ((string)v).Length > 0;
            if (v is int || v is long || v is decimal || v is double) return Convert.ToDouble(v) != 0;
            if (v is System.Collections.ICollection) return ((System.Collections.ICollection)v).Count > 0;
            return true;
        }

        /// <summary>Only the known switches, each as true/false. -> the keys changed.</summary>
        public static Dictionary<string, bool> ParseSwitches(Dictionary<string, object> body)
        {
            return Switches.Where(body.ContainsKey).ToDictionary(k => k, k => Truthy(body[k]));
        }

        static Dictionary<string, object> SwitchValues() { return Switches.ToDictionary(k => k, k => (object)Setting(k)); }

        static Dictionary<string, object> AllSettings()
        {
            var s = Store.Snapshot();
            foreach (var k in Switches) if (!(s.ContainsKey(k) && s[k] is bool)) s[k] = Default(k);
            return s;
        }

        // -------------------------------------------------------------------------------- app status
        static Dictionary<string, object> appCache; static DateTime appCacheAt;
        static readonly object appGate = new object();

        /// <summary>Start-with-Windows and other-apps-blocked flags for the Settings page (cached 30 s).</summary>
        public static Dictionary<string, object> AppStatus()
        {
            lock (appGate) if (appCache != null && DateTime.UtcNow - appCacheAt < TimeSpan.FromSeconds(30)) return appCache;
            bool startup;
            try { startup = Startup.StartupOn(); }
            catch (Exception) { lock (appGate) startup = appCache != null && (bool)appCache["startup"]; }
            var v = new Dictionary<string, object>
            {
                { "startup", startup }, { "block_vendors", File.Exists(Startup.BackupFile(App.Data)) }, { "version", App.Version },
                { "data", App.Data }, { "admin", Startup.IsAdmin() },
            };
            lock (appGate) { appCache = v; appCacheAt = DateTime.UtcNow; }
            return v;
        }

        static void ForgetAppStatus() { lock (appGate) appCache = null; }

        static List<string> rivals = new List<string>(); static DateTime rivalsAt;
        public List<string> RivalApps() { return Rivals(); }
        static List<string> Rivals()
        {
            lock (appGate) if (DateTime.UtcNow - rivalsAt < TimeSpan.FromSeconds(20)) return rivals;
            var now = Startup.RivalApps(Startup.RunningExes());
            lock (appGate) { rivals = now; rivalsAt = DateTime.UtcNow; }
            return now;
        }
        static void ForgetRivals() { lock (appGate) rivalsAt = DateTime.MinValue; }

        // -------------------------------------------------------------------------------- start
        public void Start()
        {
            hadSettings = File.Exists(Store.File);
            Services.Provide("diagnostics", Diag);
            Services.Provide("startup", this);
            Diag.Collect = HealthChecks;
            Diag.Discover = Discover;
            Diag.EffectCheck = () =>
            {
                var c = Svc.Call("lighting", "EffectCheck");
                return c != null ? Svc.Rows(new[] { c })[0] : Diagnostics.Check("effects", "Effect renderer", "unavailable", "The effects engine isn't running.");
            };

            Api.Get("/api/health", r => Health());
            Api.Get("/api/app", r => AppStatus());
            Api.Post("/api/app", r => PostApp(r.Body));
            Api.Post("/api/settings", r => PostSettings(r.Body));
            Api.Post("/api/quit", r =>
            {
                var who = r.Headers == null ? null : r.Headers["User-Agent"];   // the window and tray send different User-Agents than Setup
                App.Quit("by " + (string.IsNullOrEmpty(who) ? "an unnamed program" : who));
                return null;
            });
            Api.Get("/api/diagnostics", r => Snapshot());
            Api.Post("/api/diagnostics", r => { TooLarge(r); return PostDiagnostics(r.Body); });
            Api.Get("/api/diagnostics/effects", r => Svc.Call("lighting", "ProbeStatus") ?? new Dictionary<string, object>());
            Api.Post("/api/diagnostics/effects", r =>
            {
                TooLarge(r);
                if (!Svc.Has("lighting", "StartProbe", 1)) throw new BadRequest("Lighting isn't running, so there is nothing to test.");
                return Svc.Call("lighting", "StartProbe", r.Body);
            });
            Api.State("app", () => AppStatus());
            Api.State("rivals", () => Rivals());
            Api.State("tray", () => Tray.Shown);
            Api.State("admin", () => Startup.IsAdmin());
            Api.State("update", () => { lock (update) return new Dictionary<string, object>(update); });
            Api.State("settings", () => AllSettings());
            Api.Action("open", r => MainWindow.Open());
            Api.Action("quit", r => App.Quit("by the quit action"));

            MainWindow.Prepare();
            Diag.Start(App.Stopping);
            if (App.NoLights) return;           // a test copy (--no-lights, like --ui-only): no tray, no changes to this PC
            Tray.Start();
            new Thread(Housekeeping) { IsBackground = true, Name = "shell housekeeping" }.Start();
            new Thread(UpdateLoop) { IsBackground = true, Name = "update check" }.Start();
        }

        public void Stop() { Tray.Stop(); MainWindow.CloseAll(); }

        static void TooLarge(Request r) { if (r.Raw.Length > 16384) throw new BadRequest("The request is too large"); }

        // -------------------------------------------------------------------------------- routes
        static object Health()
        {
            return new Dictionary<string, object>
            {
                { "ok", true }, { "version", App.Version }, { "devices", J.List(Svc.Member("lighting", "Devices")).Count },
                { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                { "root", Startup.PathKey(App.Here) }, { "data", Startup.PathKey(App.Data) },
                { "stopping", App.Stopping.WaitOne(0) },
            };
        }

        static object PostApp(Dictionary<string, object> b)
        {
            if (b.ContainsKey("startup"))
                Startup.Run("schtasks", "/Change", "/TN", Startup.Task, Truthy(b["startup"]) ? "/ENABLE" : "/DISABLE");
            if (b.ContainsKey("block_vendors"))
            {
                if (Truthy(b["block_vendors"])) Startup.BlockVendors(App.Data, App.Log); else Startup.RestoreVendors(App.Data, App.Log);
                ForgetRivals();
            }
            if (b.ContainsKey("razer_wizard_off") && Truthy(b["razer_wizard_off"]))
            {
                var done = Startup.RemoveRazerWizard();
                foreach (var line in done) App.Log("razer wizard: " + line);
                ForgetAppStatus();
                var v = new Dictionary<string, object>(AppStatus());
                v["done"] = done;
                return v;
            }
            ForgetAppStatus();
            return AppStatus();
        }

        static object PostSettings(Dictionary<string, object> b)
        {
            // Simple on/off preferences from the Settings page, the tray menu and the welcome screen.
            var changed = ParseSwitches(b);
            foreach (var c in changed) Store.Set(c.Key, c.Value);
            try
            {
                if (!Setting("display_lights_off")) Svc.Call("lighting", "ClearDark", "display");
                if (!Setting("lock_lights_off")) Svc.Call("lighting", "ClearDark", "lock");
            }
            catch (Exception e) { App.Log("settings: " + e.Message); }
            Svc.BumpLighting();
            Store.Save();
            if (changed.ContainsKey("tray")) EnsureTray(true);
            return SwitchValues();
        }

        static Dictionary<string, object> Snapshot()
        {
            List<Dictionary<string, object>> rows;
            try { rows = Svc.Rows(Svc.Call("lighting", "DiagnosticDevices")); }
            catch (Exception e) { App.Log("diagnostics: device rows: " + e.Message); rows = new List<Dictionary<string, object>>(); }
            object history = null;
            try { history = Svc.Call("lighting", "DiagnosticHistory"); } catch (Exception) { }
            return Diag.Snapshot(rows, history);
        }

        static object PostDiagnostics(Dictionary<string, object> b)
        {
            object a; b.TryGetValue("action", out a);
            var action = a as string;
            if (action == "repair")
            {
                var result = RepairAll();
                var snap = Snapshot();
                snap["accepted"] = true;
                foreach (var kv in result) snap[kv.Key] = kv.Value;
                return snap;
            }
            bool accepted;
            if (action == "recover")
            {
                var device = b.ContainsKey("device") ? b["device"] as string : null;
                if (device == null) throw new BadRequest("Choose a device to retry.");
                if (!Svc.Has("lighting", "Recover", 1)) throw new BadRequest("That device is no longer available.");
                accepted = Truthy(Svc.Call("lighting", "Recover", device));
            }
            else accepted = Diag.Run(action, true);
            var s = Snapshot();
            s["accepted"] = accepted;
            return s;
        }

        // -------------------------------------------------------------------------------- checks
        static Dictionary<string, object> SettingsCheck()
        {
            if (!File.Exists(Store.File)) return Diagnostics.Check("settings", "Saved settings", "warning", "The settings file is missing.");
            try
            {
                var o = Store.Json.DeserializeObject(File.ReadAllText(Store.File));
                if (!(o is Dictionary<string, object>))
                    return Diagnostics.Check("settings", "Saved settings", "warning", "The settings file does not contain a settings object.");
            }
            catch (Exception) { return Diagnostics.Check("settings", "Saved settings", "warning", "Mochi could not read the saved settings file."); }
            return Diagnostics.Check("settings", "Saved settings", "ok", "The saved settings file is readable.");
        }

        /// <summary>app_health_checks: the shell's own checks, then whatever each other part reports about itself.</summary>
        static List<Dictionary<string, object>> HealthChecks()
        {
            var list = new List<Dictionary<string, object>> { SettingsCheck() };
            dynamic kraken = Services.Get("kraken"), cooling = Services.Get("cooling"), phone = Services.Get("phone"),
                    walls = Services.Get("wallpapers"), lighting = Services.Get("lighting");
            Action<string, Func<object>> add = (name, f) =>
            {
                try { var row = f() as Dictionary<string, object>; if (row != null) list.Add(row); }
                catch (Exception e) { App.Log("diagnostics: " + name + ": " + e.Message); }
            };
            if (kraken != null)
            {
                add("screen", () => kraken.ScreenCheck());
                if (cooling != null) add("cooling", () => kraken.CoolingCheck(cooling));
            }
            add("phone", () => phone != null && phone.Listening ? Diagnostics.Check("phone", "Phone control", "ok", "The paired-phone listener is running.")
                             : J.Bool(Store.Get("phone")) ? Diagnostics.Check("phone", "Phone control", "warning", "Phone control is enabled, but its listener did not start.")
                             : Diagnostics.Check("phone", "Phone control", "paused", "Phone control is off in Settings."));
            if (walls != null)
                add("wallpaper", () =>
                {
                    if (walls.Running) return Diagnostics.Check("wallpaper", "Wallpaper library", "pending", "Indexing local wallpapers.");
                    int count = walls.Count();
                    return Diagnostics.Check("wallpaper", "Wallpaper library", count > 0 ? "ok" : "unavailable",
                                             count > 0 ? count + " indexed pictures are available." : "No local pictures are indexed.");
                });
            if (kraken != null) add("kraken-firmware", () => kraken.FirmwareCheck());
            add("memory", () =>
            {
                bool ramLit = lighting != null && ((IEnumerable<Light>)lighting.Devices).Any(d => d.Kind == "memory");
                if (!ramLit && (J.Bool(Store.Get("ram_seen")) || CorsairRgbRam()))
                    return Diagnostics.Check("memory", "RAM lights", "warning", "Your Corsair RGB RAM is installed, but its lights "
                                             + "aren't answering. Shut the PC down fully (not Restart), then start it again.");
                return kraken != null ? kraken.RamCheck() : null;
            });
            var competitors = Rivals();
            list.Add(Diagnostics.Check("lighting-apps", "Other RGB apps", competitors.Count > 0 ? "warning" : "ok",
                competitors.Count > 0 ? "Running: " + string.Join(", ", competitors) + ". They may also control lights."
                                      : "No other known RGB control apps are running."));
            return list;
        }

        /// <summary>Windows lists Corsair RGB DDR5 sticks (Vengeance RGB CMH / Dominator CMT, CMP) in the hardware scan.</summary>
        static bool CorsairRgbRam()
        {
            dynamic scan = Services.Get("scan");
            object last = scan == null ? null : scan.Last;
            if (last is string) last = Store.Json.DeserializeObject((string)last);
            object items;
            if (last == null || !J.Obj(last).TryGetValue("items", out items)) return false;
            return J.List(items).Select(J.Obj).Any(i => Convert.ToString(Get(i, "kind")) == "memory"
                && Convert.ToString(Get(i, "brand")).Equals("corsair", StringComparison.OrdinalIgnoreCase)
                && new[] { "CMH", "CMT", "CMP" }.Any(p => Convert.ToString(Get(i, "id")).ToUpperInvariant().StartsWith(p)));
        }

        static object Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v : null; }

        static Dictionary<string, object> Discover()
        {
            // The scan part's Run(network): local only here; the Settings page asks for the network scan.
            return Svc.Has("scan", "Run", 1) ? J.Obj(Svc.Call("scan", "Run", false)) : null;
        }

        // -------------------------------------------------------------------------------- background
        /// <summary>Every 30 s; the tray and the other-apps choice every minute (and on the first tick), like run_service.</summary>
        static void Housekeeping()
        {
            int ticks = 0;
            while (!App.Stopping.WaitOne(30000))
            {
                ticks++;
                if (ticks == 1 || ticks % 2 == 0)
                {
                    EnsureTray(false);
                    RivalsOff();
                }
            }
        }

        static bool? tasksOk;
        static string lastTrayProblem;

        /// <summary>ensure_tray: the icon follows the "tray" setting (it lives in this program now), and once per run
        /// the sign-in task's settings are checked (no 72-hour limit, normal priority, on battery too).</summary>
        public static void EnsureTray(bool changed)
        {
            try
            {
                App.OnUi(() => { if (Setting("tray")) Tray.Show(); else Tray.Hide(); });
                if (tasksOk != true && !App.NoLights)
                {
                    tasksOk = Startup.FixTask(Exe);
                    if (tasksOk != true) Problem("startup tasks: couldn't update their settings");
                }
            }
            catch (Exception e) { Problem("tray: " + e.Message); }
        }

        static void Problem(string message) { if (lastTrayProblem != message) { App.Log(message); lastTrayProblem = message; } }

        /// <summary>You chose to keep other RGB apps from starting, but their updates switch them back on (Armoury
        /// Crate's Aura service, NZXT CAM's service): put that choice back whenever one of them is running again.</summary>
        public List<string> KeepRivalsOff() { return RivalsOff(); }
        static List<string> RivalsOff()
        {
            if (!File.Exists(Startup.BackupFile(App.Data))) return new List<string>();
            var running = Startup.RivalApps(Startup.RunningExes());
            if (running.Count == 0) return running;
            try
            {
                Startup.BlockVendors(App.Data, s => { });
                ForgetRivals();
                App.Log("diagnostics: other RGB apps were running again and were switched off: " + string.Join(", ", running));
            }
            catch (Exception e) { App.Log("diagnostics: couldn't switch other RGB apps off: " + e.Message); return new List<string>(); }
            return running;
        }

        static string RowStatus(Dictionary<string, object> r) { object s; return r.TryGetValue("status", out s) ? s as string : null; }
        static string RowName(Dictionary<string, object> r) { object s; return r.TryGetValue("name", out s) ? s as string : null; }
        static List<Dictionary<string, object>> DeviceRows()
        {
            try { return Svc.Rows(Svc.Call("lighting", "DiagnosticDevices")); } catch (Exception) { return new List<Dictionary<string, object>>(); }
        }
        static bool Fine(string status) { return status == "ready" || status == "paused"; }

        /// <summary>Diagnostics' "Fix everything": every repair Mochi RGB knows, safely, in one go.
        /// -> {"fixed": what actually changed, "needs_you": what's still wrong and what to do about it}.</summary>
        public Dictionary<string, object> Repair() { return RepairAll(); }
        static Dictionary<string, object> RepairAll()
        {
            var done = new List<string>();
            var before = DeviceRows().Where(r => RowName(r) != null).GroupBy(RowName).ToDictionary(g => g.Key, g => RowStatus(g.First()));
            var retried = new List<string>();
            foreach (var row in DeviceRows())
            {
                if (Fine(RowStatus(row)) || !J.List(row.ContainsKey("actions") ? row["actions"] : null).Contains("recover")) continue;
                try { if (Truthy(Svc.Call("lighting", "Recover", RowName(row)))) retried.Add(RowName(row)); }
                catch (BadRequest) { }
            }
            var stopped = RivalsOff();
            if (stopped.Count > 0) done.Add("Switched off other RGB apps fighting over the lights: " + string.Join(", ", stopped));
            string krakenNote = null;
            try
            {
                if (Truthy(Svc.Call("kraken", "NeedsRecovery")) && Truthy(Svc.Call("kraken", "Recover")))
                    done.Add("Reconnected the Kraken (screen, ring, pump and fans)");
            }
            catch (Exception e)
            {
                krakenNote = "The Kraken didn't reconnect yet: " + e.Message + ". Close NZXT CAM if it's open, then press Fix everything again.";
            }
            try
            {
                if (!App.NoLights && !Startup.TaskOk(Startup.QueryTask(Startup.Task), Exe) && Startup.QueryTask(Startup.Task) != null && Startup.FixTask(Exe))
                    done.Add("Repaired Mochi RGB's start-with-Windows tasks");
            }
            catch (Exception) { }
            try { Svc.Call("lighting", "Rescan"); } catch (Exception e) { App.Log("rescan: " + e.Message); }   // devices plugged in or switched on since
            Svc.BumpLighting();                                                                                  // every device gets its colours again
            var deadline = DateTime.UtcNow.AddSeconds(4);                                                        // give the retried devices a moment
            while (retried.Count > 0 && DateTime.UtcNow < deadline && !App.Stopping.WaitOne(0))
            {
                if (DeviceRows().Where(r => retried.Contains(RowName(r))).All(r => Fine(RowStatus(r)))) break;
                App.Stopping.WaitOne(250);
            }
            var rows = DeviceRows();
            foreach (var row in rows)
            {
                var name = RowName(row);
                if (name == null) continue;
                if (!before.ContainsKey(name)) done.Add("Found " + name + " again");
                else if (!Fine(before[name]) && Fine(RowStatus(row))) done.Add("Reconnected " + name);
            }
            var needs = rows.Where(r => !Fine(RowStatus(r)))
                            .Select(r => RowName(r) + ": " + (r.ContainsKey("message") && Truthy(r["message"]) ? r["message"] : "not responding")).ToList();
            if (krakenNote != null) needs.Add(krakenNote);
            foreach (var item in HealthChecks())
            {
                var st = (string)item["status"];
                if ((string)item["id"] == "lighting-apps" && st == "warning")
                    needs.Add(item["message"] + " Close them, or turn on 'Keep other RGB apps from starting' in Settings.");
                else if (st == "warning" || st == "error") needs.Add(item["label"] + ": " + item["message"]);
            }
            return new Dictionary<string, object> { { "fixed", done }, { "needs_you", needs } };
        }

        /// <summary>'v3.1.0' -> '3.1.0' when it's newer than this version, else null.</summary>
        public static string Newer(object tag, string current)
        {
            try
            {
                var v = Convert.ToString(tag).TrimStart('v', 'V').Split('.').Select(int.Parse).ToArray();
                var c = current.Split('.').Select(int.Parse).ToArray();
                for (int i = 0; i < Math.Max(v.Length, c.Length); i++)
                {
                    int a = i < v.Length ? v[i] : -1, b = i < c.Length ? c[i] : -1;     // Python tuples: longer wins on a tie
                    if (a != b) return a > b ? string.Join(".", v) : null;
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Every 6 h: is there a newer Mochi RGB? Only reads a version number; nothing is downloaded.</summary>
        static void UpdateLoop()
        {
            do
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var req = (HttpWebRequest)WebRequest.Create(Latest);
                    req.Accept = "application/vnd.github+json"; req.UserAgent = "MochiRGB"; req.Timeout = 15000;
                    string text;
                    using (var r = req.GetResponse())
                    using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    {
                        var buf = new char[1 << 20];
                        text = new string(buf, 0, rd.ReadBlock(buf, 0, buf.Length));
                    }
                    object tag;
                    J.Obj(Store.Json.DeserializeObject(text)).TryGetValue("tag_name", out tag);
                    var v = Newer(tag, App.Version);
                    lock (update)
                    {
                        update.Clear();
                        if (v != null) { update["version"] = v; update["url"] = Download; }
                    }
                    if (v != null) App.Log("update available: " + v);
                }
                catch (Exception) { }       // offline or no release yet: just try again later
            } while (!App.Stopping.WaitOne(TimeSpan.FromHours(6)));
        }

        [SelfTest]
        public static void SettingsChecks()
        {
            var b = Store.Json.Deserialize<Dictionary<string, object>>("{\"tray\":false,\"battery_alerts\":1,\"setup_done\":\"\",\"power\":false,\"sleep_lights_off\":null}");
            var s = ParseSwitches(b);
            Check.That(s.Count == 4 && !s["tray"] && s["battery_alerts"] && !s["setup_done"] && !s["sleep_lights_off"] && !s.ContainsKey("power"),
                       "Settings: only the known switches change, each read as on/off like Python's bool()");
            Check.That(Truthy("false") && !Truthy(0) && !Truthy(new List<object>()), "Settings: Python truthiness");
            Check.That((bool)Default("tray") && !(bool)Default("lock_lights_off"), "Settings: tray and sleep-off are on by default");
            Check.That(Newer("v3.1.0", "3.0.0") == "3.1.0" && Newer("3.0.0", "3.0.0") == null && Newer("v2.9", "3.0.0") == null
                       && Newer("3.0.0.1", "3.0.0") == "3.0.0.1" && Newer("latest", "3.0.0") == null, "Update check: only newer versions count");
        }
    }
}
