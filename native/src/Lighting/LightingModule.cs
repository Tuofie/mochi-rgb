// The lighting API (service.py's lighting routes) and the device discovery + 30 s rescan. The lights go dark while
// the PC sleeps, is locked or its screens are off through the "system" action, which the tray sends.
//   POST /api/lighting      {effect, color, color2, speed, brightness, case_brightness, match_wallpaper, apply_wallpaper}
//   POST /api/device        {name, on}
//   POST /api/device-tune   {name, zone?, effect/color/color2/speed/brightness/off/stars, led+led_color, paint{i: hex},
//                            group{leds, ...look}, ungroup[leds], reset}
//   POST /api/zone-label    {name, zone, label}           POST /api/identify {name, zone} -> {ok, seconds: 4}
//   GET  /api/frames        {device: ["RRGGBB", ...]}     GET  /api/fxstrips?names=A|B&n=24 -> {name: ["RRGGBB", ...]}
//   GET  /api/quick         tray / quick panel state (+ the cooler part's Quick())
//   GET  /api/state keys:   settings, effects, effect_groups, spatial, fallback, min_spatial, two_colors, vendor_eq,
//                           devices, dark
//   POST /api/action:       on, off, toggle, case-up, case-down, desk-up, desk-down, next-effect, system {event}
// Provides Services "lighting" (LightingEngine, see Engine.cs for its members).
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    public class LightingModule : IModule
    {
        public static LightingEngine Engine = new LightingEngine();
        System.Threading.Thread rescanThread;
        public int Order { get { return 20; } }      // after the shell (10): its "settings" state part is replaced by ours

        static Dictionary<string, object> D(object v) { return v as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        static object Get(IDictionary<string, object> d, string k) { return LightingEngine.Get(d, k); }
        static bool Truthy(object v) { return LightingEngine.Truthy(v); }

        static void Save() { Store.Save(); }

        static dynamic Svc(string name) { return Services.Get(name); }
        static void Call(string service, string method)
        {
            dynamic s = Svc(service);
            if (s == null) return;
            try
            {
                if (method == "Match") s.Match();
                else if (method == "ApplyScreen") s.ApplyScreen();
            }
            catch (Exception e) { App.Log("lighting: " + service + "." + method + ": " + e.Message); }
        }

        public void Start()
        {
            Services.Provide("lighting", Engine);
            var e = Engine;
            Api.Post("/api/lighting", r => { Lighting(r.Body); return null; });
            Api.Post("/api/device", r => { Device(r.Body); return null; });
            Api.Post("/api/device-tune", r =>
            {
                var name = Get(r.Body, "name") as string;
                if (string.IsNullOrEmpty(name)) throw new BadRequest("Select a device");
                lock (e.Gate)
                {
                    var dev = e.Devices.FirstOrDefault(d => d.Name == name);
                    Store.Set("tune", Tune(D(LightingEngine.Settings()["tune"]), dev, r.Body));
                    e.Version++;
                }
                Save();
                return null;
            });
            Api.Post("/api/zone-label", r =>
            {
                string name = Convert.ToString(Get(r.Body, "name") ?? ""), zone = Convert.ToString(Get(r.Body, "zone") ?? "");
                var label = Convert.ToString(Get(r.Body, "label") ?? "").Trim();
                if (label.Length > 40) label = label.Substring(0, 40);
                lock (e.Gate)
                {
                    var all = new Dictionary<string, object>(D(Store.Get("zone_labels")));
                    var labels = new Dictionary<string, object>(D(Get(all, name)));
                    if (label != "") labels[zone] = label; else labels.Remove(zone);
                    all[name] = labels;
                    Store.Set("zone_labels", all);
                }
                Save();
                return null;
            });
            Api.Post("/api/identify", r =>          // flash one zone for 4 s (which ARGB header is the GPU mount?)
            {
                e.Identify(Get(r.Body, "name") as string, Get(r.Body, "zone") as string);
                return new Dictionary<string, object> { { "ok", true }, { "seconds", 4 } };
            });
            Api.Get("/api/frames", r => e.Frames());
            Api.Get("/api/fxstrips", r => e.FxStrips(r.Query["names"] ?? "", r.Query["n"] ?? "24"));
            Api.Get("/api/quick", r =>
            {
                if (r.Headers["X-Mochi-Client"] == "tray") e.TraySeen = LightingEngine.Now();
                return e.QuickAll();                        // + temps, cooler and screen: the cooler part's half
            });
            // /api/diagnostics/effects is the shell's route; it calls ProbeStatus() / StartProbe(body) here.
            // Registered after the shell's (Order): the same keys with every device's look folded in.
            Api.State("settings", () => e.StateSettings());
            Api.State("effects", () => Effects.Names);
            Api.State("effect_groups", () => Effects.Groups);
            Api.State("spatial", () => Effects.Spatial.OrderBy(x => x, StringComparer.Ordinal).ToList());
            Api.State("fallback", () => Effects.Fallback);
            Api.State("min_spatial", () => Effects.MinSpatialLeds);
            Api.State("two_colors", () => Effects.UsesTwoColors.OrderBy(x => x, StringComparer.Ordinal).ToList());
            Api.State("vendor_eq", () => Effects.VendorEffects.ToDictionary(v => v.Key, v => v.Value.Eq));
            Api.State("devices", () => e.DeviceList());
            Api.State("dark", () => e.Dark);

            foreach (var a in new[] { "on", "off", "toggle", "case-up", "case-down", "desk-up", "desk-down", "next-effect" })
            {
                var act = a;
                Api.Action(act, r => { QuickAction(act); });
            }
            // Sent by the tray when Windows sleeps / wakes, the screens turn off / on, or the PC locks / unlocks.
            Api.Action("system", r => e.SystemEvent(r.Str("event", "")));

            rescanThread = new System.Threading.Thread(() =>
            {
                e.Discover();
                int ticks = 0;
                while (!App.Stopping.WaitOne(30000))
                {
                    ticks++;
                    try { e.Rescan(ticks % 2 == 0); }          // wireless Logitech links are asked once a minute
                    catch (Exception ex) { App.Log("rescan: " + ex.Message); }
                }
            }) { IsBackground = true, Name = "discovery" };
            rescanThread.Start();
        }

        public void Stop()
        {
            if (rescanThread != null) rescanThread.Join(5000);
            Engine.Stop();
        }

        // ----------------------------------------------------------------------------------- handlers
        static readonly string[] LightingKeys = { "effect", "color", "color2", "speed", "brightness", "case_brightness", "match_wallpaper" };

        public static void Lighting(Dictionary<string, object> b)
        {
            var e = Engine;
            b = new Dictionary<string, object>(b);
            foreach (var key in new[] { "color", "color2" }) if (b.ContainsKey(key)) b[key] = LightingEngine.CheckHex(b[key]);
            if (b.ContainsKey("effect") && !Effects.Valid(b["effect"] as string ?? ""))
                throw new BadRequest("'" + b["effect"] + "' isn't one of Mochi RGB's effects");
            foreach (var lim in new[] { Tuple.Create("speed", 0.1, 5.0), Tuple.Create("brightness", 0.0, 100.0), Tuple.Create("case_brightness", 0.0, 100.0) })
            {
                if (!b.ContainsKey(lim.Item1)) continue;
                double v;
                try { v = Convert.ToDouble(b[lim.Item1], System.Globalization.CultureInfo.InvariantCulture); }
                catch (Exception) { throw new BadRequest(lim.Item1 + " must be a number"); }
                if (lim.Item1 == "speed") b[lim.Item1] = Math.Max(lim.Item2, Math.Min(lim.Item3, v));
                else b[lim.Item1] = (int)Math.Max(lim.Item2, Math.Min(lim.Item3, Math.Truncate(v)));
            }
            lock (e.Gate)
            {
                foreach (var k in LightingKeys) if (b.ContainsKey(k)) Store.Set(k, b[k]);
                // the main colour is the colour of everything: drop per-device colours
                if (b.ContainsKey("color") || b.ContainsKey("color2")) Store.Set("tune", LinkedColours(D(LightingEngine.Settings()["tune"])));
                e.Version++;
                if (b.ContainsKey("effect")) e.T0 = LightingEngine.Now();
            }
            Save();
            var s = LightingEngine.Settings();
            if (J.Bool(Get(b, "apply_wallpaper")) && J.Bool(Get(s, "match_wallpaper"))) new System.Threading.Thread(() => Call("wallpapers", "Match")) { IsBackground = true }.Start();
            if (Convert.ToString(Get(s, "screen_mode")) == "color") Call("kraken", "ApplyScreen");
        }

        public static void Device(Dictionary<string, object> b)
        {
            var e = Engine;
            var name = Get(b, "name") as string;
            if (name == null) throw new BadRequest("Select a device");
            bool on = Truthy(Get(b, "on"));
            lock (e.Gate)
            {
                var s = LightingEngine.Settings();
                var dis = new SortedSet<string>(J.List(Get(s, "disabled")).Select(Convert.ToString), StringComparer.Ordinal);
                if (on) dis.Remove(name); else dis.Add(name);
                Store.Set("disabled", dis.Cast<object>().ToList());
                if (on)
                {
                    var dev = e.Devices.FirstOrDefault(d => d.Name == name);
                    var tunes = new Dictionary<string, object>(D(Get(s, "tune")));
                    var current = LightingEngine.UnifiedTune(dev, D(Get(tunes, name)));
                    if (Truthy(Get(current, "off")))
                    {
                        var cleaned = current.Where(kv => kv.Key != "off").ToDictionary(kv => kv.Key, kv => kv.Value);
                        tunes.Remove(name);
                        if (cleaned.Count > 0) tunes[name] = cleaned;
                        Store.Set("tune", tunes);
                    }
                }
                e.Version++;
            }
            Save();
        }

        /// <summary>Per-device looks without their own colours (device, zones, light groups and painted LEDs), so a new
        /// main colour reaches every light. Effects, speed and brightness chosen per device stay.</summary>
        public static Dictionary<string, object> LinkedColours(Dictionary<string, object> tunes)
        {
            Func<Dictionary<string, object>, Dictionary<string, object>> strip = null;
            strip = t =>
            {
                var r = t.Where(kv => kv.Key != "color" && kv.Key != "color2" && kv.Key != "leds").ToDictionary(kv => kv.Key, kv => kv.Value);
                if (Truthy(Get(r, "zones"))) r["zones"] = D(r["zones"]).ToDictionary(z => z.Key, z => (object)strip(D(z.Value)));
                if (Truthy(Get(r, "groups")))
                    r["groups"] = J.List(r["groups"]).Select(g => { var x = strip(D(g)); x["leds"] = Get(D(g), "leds"); return (object)x; }).ToList();
                return r;
            };
            return tunes.ToDictionary(kv => kv.Key, kv => (object)strip(D(kv.Value)));
        }

        static object TuneNumber(string key, object value)
        {
            if (value == null || (value is string && (string)value == "")) return null;
            double number;
            try { number = value is bool ? double.NaN : Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture); }
            catch (Exception) { number = double.NaN; }
            double lo = key == "speed" ? 0.1 : 0, hi = key == "speed" ? 5 : 100;
            if (!(lo <= number && number <= hi))
                throw new BadRequest(char.ToUpper(key[0]) + key.Substring(1) + " must be between " + lo + " and " + hi);
            return key == "speed" ? (object)number : (int)number;
        }

        static int LedIndex(Light dev, object value)
        {
            int i;
            if (value is string && ((string)value).Length > 0 && ((string)value).All(char.IsDigit) && int.TryParse((string)value, out i)) value = i;
            if (dev == null || !(value is int) || (int)value < 0 || (int)value >= dev.Leds) throw new BadRequest("Select an LED on this device");
            return (int)value;
        }

        /// <summary>One /api/device-tune change applied to every device's tunes -> the new tunes (nothing saved here).</summary>
        public static Dictionary<string, object> Tune(Dictionary<string, object> all, Light dev, Dictionary<string, object> b)
        {
            var name = (string)b["name"];
            var tune = new Dictionary<string, object>(all);
            var t = new Dictionary<string, object>(LightingEngine.UnifiedTune(dev, D(Get(tune, name))));
            var zone = Get(b, "zone") as string;
            if (b.ContainsKey("zone") && b["zone"] != null && (zone == null || !LightingEngine.DeviceZones(dev).Any(z => z.Name == zone)))
                throw new BadRequest("Select a zone on this device");
            bool wholeZone = zone != null && LightingEngine.SingleZone(dev) == zone;
            if (wholeZone) zone = null;
            if (Truthy(Get(b, "reset")))
            {
                if (zone != null)
                {
                    var zs = new Dictionary<string, object>(D(Get(t, "zones")));
                    zs.Remove(zone);
                    t["zones"] = zs.Count > 0 ? zs : null;
                }
                else if (wholeZone) t = t.Where(kv => !LightingEngine.LookFields.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
                else t = new Dictionary<string, object>();
            }
            var target = zone != null ? new Dictionary<string, object>(D(Get(D(Get(t, "zones")), zone))) : t;
            var fx = Get(b, "effect");
            if (Truthy(fx))
            {
                var f = fx as string;
                var nativeName = f != null && f.StartsWith("native:") ? f.Substring(7) : "";
                bool supported = nativeName != "" && zone == null && dev != null
                                 && ((dev.Natives ?? new string[0]).Contains(nativeName) || (dev.Aliases != null && dev.Aliases.ContainsKey(nativeName)));
                if (f == null || !(Effects.Valid(f) || supported)) throw new BadRequest("'" + fx + "' isn't an effect supported for this selection");
            }
            foreach (var key in new[] { "color", "color2", "effect" })
                if (b.ContainsKey(key)) target[key] = Truthy(b[key]) ? (key != "effect" ? LightingEngine.CheckHex(b[key]) : b[key]) : null;
            foreach (var key in new[] { "speed", "brightness" })
                if (b.ContainsKey(key)) target[key] = TuneNumber(key, b[key]);
            if (b.ContainsKey("stars"))
            {
                var stars = b["stars"];
                int limit = LightingEngine.KeyboardStarKeys(dev).Count;
                if (zone != null || limit == 0 || !(stars is int) || (int)stars < 0 || (int)stars > limit)
                    throw new BadRequest("Choose a valid Starlight count for the whole G715 keyboard");
                target["stars"] = (int)stars != 0 ? stars : null;
            }
            if (b.ContainsKey("off")) target["off"] = Truthy(b["off"]) ? (object)true : null;
            if (zone != null)
            {
                target = LightingEngine.CleanTune(target);
                var zs = new Dictionary<string, object>(D(Get(t, "zones")));
                if (target.Count > 0) zs[zone] = target; else zs.Remove(zone);
                t["zones"] = zs.Count > 0 ? zs : null;
            }
            // group: {"leds": [...], effect/color/color2/brightness/speed/off} -> those LEDs get their own look (newest
            // wins; an LED belongs to one group). ungroup: [leds] -> back.
            if (b.ContainsKey("group") || b.ContainsKey("ungroup"))
            {
                var g = b.ContainsKey("group") ? b["group"] as Dictionary<string, object> : new Dictionary<string, object>();
                var ungroup = b.ContainsKey("ungroup") ? b["ungroup"] : new List<object>();
                if (g == null || (g.ContainsKey("leds") && !(g["leds"] is System.Collections.IList)) || !(ungroup is System.Collections.IList))
                    throw new BadRequest("Provide a list of selected LEDs");
                var remove = new HashSet<int>(J.List(ungroup).Select(i => LedIndex(dev, i)));
                var selected = new HashSet<int>(J.List(Get(g, "leds")).Select(i => LedIndex(dev, i)));
                selected.ExceptWith(remove);
                var take = new HashSet<int>(selected.Concat(remove));
                var keep = new List<object>();
                foreach (var old in J.List(Get(t, "groups")).Select(D))
                {
                    var rest = J.List(Get(old, "leds")).Where(i => !take.Contains(J.Int(i))).ToList();
                    if (rest.Count > 0) { var o = new Dictionary<string, object>(old); o["leds"] = rest; keep.Add(o); }
                }
                if (selected.Count > 0)
                {
                    var clean = new Dictionary<string, object> { { "leds", selected.OrderBy(i => i).Cast<object>().ToList() } };
                    foreach (var key in new[] { "color", "color2" }) if (Truthy(Get(g, key))) clean[key] = LightingEngine.CheckHex(g[key]);
                    var gfx = Get(g, "effect");
                    if (Truthy(gfx))
                    {
                        if (!(gfx is string) || !Effects.Valid((string)gfx)) throw new BadRequest("Choose an effect for the selected LEDs");
                        clean["effect"] = gfx;
                    }
                    foreach (var key in new[] { "speed", "brightness" })
                    {
                        var v = TuneNumber(key, Get(g, key));
                        if (v != null) clean[key] = v;
                    }
                    if (Truthy(Get(g, "off"))) clean["off"] = true;
                    keep.Add(clean);
                }
                t["groups"] = keep.Count > 0 ? keep : null;
            }
            var paintRaw = b.ContainsKey("paint") ? b["paint"] : new Dictionary<string, object>();
            if (!(paintRaw is Dictionary<string, object>)) throw new BadRequest("Provide colors for the selected LEDs");
            var paint = new Dictionary<int, object>();
            foreach (var kv in (Dictionary<string, object>)paintRaw) paint[LedIndex(dev, kv.Key)] = kv.Value;
            if (b.ContainsKey("led")) paint[LedIndex(dev, b["led"])] = Get(b, "led_color");
            if (paint.Count > 0)
            {
                var leds = J.List(Get(t, "leds")).ToList();
                foreach (var p in paint)
                {
                    while (leds.Count < p.Key + 1) leds.Add(null);
                    leds[p.Key] = Truthy(p.Value) ? LightingEngine.CheckHex(p.Value) : null;
                }
                t["leds"] = leds.Any(Truthy) ? leds : null;
            }
            t = LightingEngine.CleanTune(t);
            if (t.Count > 0) tune[name] = t; else tune.Remove(name);
            return tune;
        }

        /// <summary>Quick actions (Stream Dock buttons, tray, phone): on, off, toggle, case-up/down, desk-up/down, next-effect.</summary>
        public static void QuickAction(string a)
        {
            var e = Engine;
            lock (e.Gate)
            {
                var s = LightingEngine.Settings();
                if (a == "on" || a == "off" || a == "toggle")
                    Store.Set("power", a == "toggle" ? !J.Bool(Get(s, "power"), true) : a == "on");
                else if (a == "case-up" || a == "case-down")
                    Store.Set("case_brightness", Math.Max(5, Math.Min(100, J.Int(Get(s, "case_brightness"), 50) + (a == "case-up" ? 15 : -15))));
                else if (a == "desk-up" || a == "desk-down")
                    Store.Set("brightness", Math.Max(5, Math.Min(100, J.Int(Get(s, "brightness"), 100) + (a == "desk-up" ? 15 : -15))));
                else if (a == "next-effect")
                {
                    var names = Effects.Names.Where(n => n != "Off").ToList();
                    int i = names.IndexOf(Get(s, "effect") as string);
                    Store.Set("effect", i >= 0 ? names[(i + 1) % names.Count] : names[0]);
                    e.T0 = LightingEngine.Now();
                }
                e.Version++;
            }
            Save();
        }

        // ------------------------------------------------------------------------------------ self-tests
        static Dictionary<string, object> Body(string json) { return Store.Json.Deserialize<Dictionary<string, object>>(json); }

        [SelfTest]
        public static void TuneEdits()
        {
            var dev = new TestLight("Desk strip", 12) { Zones = new List<Zone> { new Zone("Left side", 0, 6), new Zone("Right side", 6, 6) } };
            var all = new Dictionary<string, object>();
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"effect\":\"Comet\",\"color\":\"ff0000\",\"brightness\":40}"));
            var t = D(all["Desk strip"]);
            Check.That((string)t["effect"] == "Comet" && (string)t["color"] == "#FF0000" && (int)t["brightness"] == 40, "Tune: device look saved, colour cleaned");
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"zone\":\"Left side\",\"brightness\":0}"));
            Check.That(J.Int(D(D(D(all["Desk strip"])["zones"])["Left side"])["brightness"], -1) == 0, "Tune: a zone may be set to brightness 0");
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"paint\":{\"7\":\"#0000FF\"}}"));
            Check.That(J.List(D(all["Desk strip"])["leds"]).Count == 8 && (string)J.List(D(all["Desk strip"])["leds"])[7] == "#0000FF", "Tune: painted LEDs");
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"led\":7,\"led_color\":null}"));
            Check.That(!D(all["Desk strip"]).ContainsKey("leds"), "Tune: unpainting the last LED drops the list");
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"group\":{\"leds\":[1,2],\"effect\":\"Static\",\"color\":\"#00FF00\"}}"));
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"group\":{\"leds\":[2,3],\"off\":true}}"));
            var groups = J.List(D(all["Desk strip"])["groups"]).Select(D).ToList();
            Check.That(groups.Count == 2 && J.List(groups[0]["leds"]).Count == 1 && J.Int(J.List(groups[0]["leds"])[0]) == 1 && J.Bool(groups[1]["off"]),
                       "Tune: an LED belongs to one group, newest wins");
            int refused = 0;
            foreach (var bad in new[] { "{\"name\":\"Desk strip\",\"zone\":\"Nope\"}", "{\"name\":\"Desk strip\",\"speed\":9}",
                                        "{\"name\":\"Desk strip\",\"effect\":\"Banana\"}", "{\"name\":\"Desk strip\",\"led\":12,\"led_color\":\"#FFFFFF\"}",
                                        "{\"name\":\"Desk strip\",\"color\":\"pink\"}", "{\"name\":\"Desk strip\",\"stars\":2}",
                                        "{\"name\":\"Desk strip\",\"zone\":\"Left side\",\"effect\":\"native:Wave\"}" })
                try { Tune(all, dev, Body(bad)); } catch (BadRequest) { refused++; }
            Check.That(refused == 7, "Tune: wrong zones, numbers, effects, LEDs, colours and star counts are refused");
            all = Tune(all, dev, Body("{\"name\":\"Desk strip\",\"reset\":true}"));
            Check.That(!all.ContainsKey("Desk strip"), "Tune: reset forgets the device's look");
            // a zone covering the whole device shares the device's controls
            var mouse = new TestLight("Mouse", 1) { Zones = new List<Zone> { new Zone("All", 0, 1) } };
            var m = Tune(new Dictionary<string, object>(), mouse, Body("{\"name\":\"Mouse\",\"zone\":\"All\",\"color\":\"#123456\"}"));
            Check.That((string)D(m["Mouse"])["color"] == "#123456" && !D(m["Mouse"]).ContainsKey("zones"), "Tune: whole-device zone edits the device look");
            var old = new Dictionary<string, object> { { "zones", new Dictionary<string, object> { { "All", new Dictionary<string, object> { { "effect", "Fire" } } } } } };
            Check.That((string)LightingEngine.UnifiedTune(mouse, old)["effect"] == "Fire" && !LightingEngine.UnifiedTune(mouse, old).ContainsKey("zones"),
                       "Tune: whole-device zones from older builds are folded in");
            var linked = LinkedColours(new Dictionary<string, object> { { "X", new Dictionary<string, object> { { "color", "#111111" }, { "effect", "Fire" },
                { "zones", new Dictionary<string, object> { { "Z", new Dictionary<string, object> { { "color2", "#222222" }, { "speed", 2 } } } } },
                { "groups", new List<object> { new Dictionary<string, object> { { "leds", new List<object> { 1 } }, { "color", "#333333" } } } } } } });
            var lx = D(linked["X"]);
            Check.That(!lx.ContainsKey("color") && (string)lx["effect"] == "Fire" && !D(D(lx["zones"])["Z"]).ContainsKey("color2")
                       && J.List(D(J.List(lx["groups"])[0])["leds"]).Count == 1 && !D(J.List(lx["groups"])[0]).ContainsKey("color"),
                       "Lighting: a new main colour reaches every light, other choices stay");
        }

        [SelfTest]
        public static void EngineDecisions()
        {
            var e = new LightingEngine();
            var s = new Dictionary<string, object>(LightingEngine.Defaults);
            s["tune"] = new Dictionary<string, object>();
            var strip = new TestLight("Strip", 10, "fans") { Zones = new List<Zone> { new Zone("A", 0, 5), new Zone("B", 5, 5) } };
            var spans = new Dictionary<string, double[]> { { "Strip", new[] { 0.0, 1.0 } } };
            var r = e.RenderDevice(strip, s, spans, 0);
            var pink = Effects.Render("Static", 0, 0, Rgb.Parse("#FFB7C5"), Rgb.Parse("#A7D8F0"), 1, 50);
            Check.That(r.Frame.Length == 10 && r.Frame.All(c => c.Equals(pink)) && !r.Animated && !r.Native, "Engine: inside-the-case devices use the case brightness");
            s["power"] = false;
            Check.That(e.RenderDevice(strip, s, spans, 0).Frame.All(c => c.Equals(new Rgb(0, 0, 0))), "Engine: power off is dark");
            s["power"] = true;
            s["tune"] = new Dictionary<string, object> { { "Strip", new Dictionary<string, object> {
                { "zones", new Dictionary<string, object> { { "B", new Dictionary<string, object> { { "off", true } } } } },
                { "leds", new List<object> { "#0000FF" } } } } };
            r = e.RenderDevice(strip, s, spans, 0);
            Check.That(r.Frame[0].B > 0 && r.Frame[0].R == 0 && r.Frame[1].Equals(pink) && r.Frame[7].Equals(new Rgb(0, 0, 0)), "Engine: painted LEDs and zones switched off");
            // a device with its own Wave: handed to the chip, previewed as Rainbow wave
            var razer = new TestLight("Razer Basilisk V3", 11, "mouse") { Natives = new[] { "Static", "Spectrum", "Wave" } };
            s["tune"] = new Dictionary<string, object>();
            s["effect"] = "Razer Synapse: Wave";
            r = e.RenderDevice(razer, s, new Dictionary<string, double[]>(), 1);
            Check.That(r.Native && r.Spec.Effect == "Wave" && razer.NativeSent.Last() != null && r.Preview.Length == 11, "Engine: brand effects run on that brand's own chip");
            r = e.RenderDevice(strip, s, spans, 1);
            Check.That(!r.Native && r.Animated && !r.Frame[0].Equals(r.Frame[4]),"Engine: other devices draw the brand effect's Mochi match");
            s["tune"] = new Dictionary<string, object> { { "Razer Basilisk V3", new Dictionary<string, object> { { "effect", "native:Wave" }, { "brightness", 0 } } } };
            r = e.RenderDevice(razer, s, new Dictionary<string, double[]>(), 1);
            Check.That(!r.Native && razer.NativeSent.Last() == null, "Engine: a chip effect at brightness 0 is drawn instead (and the chip released)");
            // few lights: moving effects fall back
            s["effect"] = "Rainbow wave"; s["tune"] = new Dictionary<string, object>();
            var one = new TestLight("Puck", 1);
            var p0 = e.RenderDevice(one, s, new Dictionary<string, double[]>(), 0).Frame[0];
            Check.That(p0.R == 255 && p0.G == 0, "Engine: a one-light device shows Spectrum cycle for Rainbow wave");
            // dark while asleep, back on wake; screens-off only when chosen
            e.SystemEvent("display-off");
            Check.That(!e.IsDark(s), "Engine: screens off doesn't darken unless chosen");
            e.SystemEvent("suspend");
            Check.That(e.IsDark(s) && e.RenderDevice(strip, s, spans, 0).Frame.All(c => c.Equals(new Rgb(0, 0, 0))), "Engine: lights dark while the PC sleeps");
            e.SystemEvent("resume");
            Check.That(!e.IsDark(s), "Engine: lights back on wake");
            // locked (when chosen): dimmed, not off; back to full on unlock
            s["lock_lights_off"] = true; Store.Set("lock_lights_off", true);
            Func<Rgb, int> sum = c => c.R + c.G + c.B;
            var full = e.RenderDevice(strip, s, spans, 0).Frame[0];
            e.SystemEvent("lock");
            var dimmed = e.RenderDevice(strip, s, spans, 0).Frame[0];
            Check.That(!e.IsDark(s) && LightingEngine.DimScale < 1 && sum(dimmed) > 0 && sum(dimmed) * 3 < sum(full), "Engine: locked dims the lights instead of turning them off");
            e.SystemEvent("unlock");
            Check.That(!e.IsDark(s) && LightingEngine.DimScale == 1 && e.RenderDevice(strip, s, spans, 0).Frame[0].Equals(full), "Engine: unlocked is full brightness again");
            s.Remove("lock_lights_off"); Store.Remove("lock_lights_off");
            // identify flashes only that zone
            e.Devices.Add(strip);
            e.Identify("Strip", "B");
            var idf = e.RenderDevice(strip, s, spans, 0);
            Check.That(idf.Animated && idf.Frame.Take(5).All(c => c.Equals(new Rgb(0, 0, 0))), "Engine: Identify lights only the chosen zone");
            bool refused = false;
            try { e.Identify("Strip", "Nope"); } catch (BadRequest) { refused = true; }
            Check.That(refused, "Engine: Identify needs a real zone");
            // layout: inside-the-case first, waves flow device to device
            e.Devices.Add(new TestLight("Keys", 100, "keyboard"));
            var lay = e.Layout(s);
            Check.That(lay["Strip"][0] == 0 && Math.Abs(lay["Strip"][1] - 10.0 / 40) < 1e-9 && Math.Abs(lay["Keys"][1] - 1) < 1e-9, "Engine: layout spans (30 lights max per device)");
            Check.That(LightingEngine.FriendlyError(new System.IO.IOException("Razer: not connected")).StartsWith("Not connected")
                       && LightingEngine.FriendlyError(new Exception("device is asleep")).StartsWith("Asleep"), "Engine: friendly device errors");
            Check.That(LightingEngine.NzxtSecondary("Fading", new Rgb(100, 0, 0), new Rgb(100, 0, 0)).R > 100
                       && LightingEngine.NzxtSecondary("Static", new Rgb(100, 0, 0), new Rgb(100, 0, 0)).R == 100, "Engine: NZXT two-colour patterns stay visible");
            Check.That(LightingEngine.NativeEq("Razer Basilisk V3", "Spectrum") == "Spectrum cycle" && LightingEngine.NativeEq("Mystery", "Fire") == "Fire",
                       "Engine: a chip effect's preview uses its Mochi match");
            var look = LightingEngine.Look(s, false, new Dictionary<string, object> { { "brightness", 0 }, { "effect", "native:X" } });
            Check.That(look.Bright == 0 && look.Effect == "Rainbow wave", "Engine: brightness 0 overrides; unknown effects fall back to the main look");
        }
    }
}
