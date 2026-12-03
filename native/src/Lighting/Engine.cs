// The lighting engine (service.py's lighting half): one thread per device draws its frames, keeps them alive,
// hands effects to a device's own chip when it has them, flashes a zone for "Identify", goes dark while the PC
// sleeps / is locked / its screens are off (as chosen in Settings), retries and reconnects devices that stop
// answering, and finds devices plugged in later (every [Driver] in the app, every 30 s, only while missing).
//
// Provided as Services.Get("lighting") (this class):
//   Devices (List<Light>, lock Gate while reading), Bump() (resend colours), Rescan(bool logitechToo),
//   DeviceRows() / DeviceHistory() (Diagnostics rows, diagnostic_device_rows), QueueRecovery(name) -> bool,
//   AddDevice(Light) / RemoveDevice(Light) (the cooler part's ring and fan lights), SetSensor("gpu"|"liquid", °C),
//   SystemEvent("suspend"|"resume"|"display-off"|"display-on"|"lock"|"unlock"), Quick(), PhoneDevices(lookKeys),
//   FxStrips(names, n), ActionReply(), Dark (List<string>), Errors, TraySeen.
// Optional members a driver's Light may have (read by name; none of them is required):
//   KeyIds (ints: per-key light ids, Logitech numbering), KeyXY (each light's [x, y] on the board, 0..1),
//   HardwareEffects (strings) + HardwareZones(Dictionary<string, NativeSpec>) -> zone names the chip runs,
//   NzxtFans / NzxtRing (bool), Transport(bool replay) -> IDictionary<string, Delivery> (channel -> newest write),
//   Replay() -> int token (resend everything, deliveries answer with that token), WorkerStopped (bool), WorkerError.
// Uses: Services.Get("hw").Describe(Light) / Apply(Light, Dictionary<string, object>) to put back device settings
//   chosen in Mochi (settings "hw"), Services.Get("hw").Has(Light) for the device list; Services.Get("kraken").Quick()
//   (merged into /api/quick), .ApplyScreen() (screen shows the main colour); Services.Get("wallpapers").Match().
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mochi
{
    /// <summary>Optional members of a Light, read by name (drivers are ported in parallel; Light can't grow yet).</summary>
    public static class Duck
    {
        const BindingFlags Pub = BindingFlags.Public | BindingFlags.Instance;
        public static object Get(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            var p = t.GetProperty(name, Pub);
            if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o, null);
            var f = t.GetField(name, Pub);
            return f != null ? f.GetValue(o) : null;
        }
        public static bool Bool(object o, string name) { return J.Bool(Get(o, name)); }
        public static MethodInfo Method(object o, string name) { return o == null ? null : o.GetType().GetMethod(name, Pub); }
        public static object Call(object o, string name, params object[] args) { var m = Method(o, name); return m == null ? null : m.Invoke(o, args); }
        /// <summary>Does this device's class do something of its own here (not just Light's default)?</summary>
        public static bool Overrides(Light dev, string name)
        {
            var m = Method(dev, name);
            return m != null && m.DeclaringType != typeof(Light);
        }
        public static List<int> Ints(object o, string name)
        {
            var v = Get(o, name) as IEnumerable;
            return v == null ? null : v.Cast<object>().Select(x => Convert.ToInt32(x)).ToList();
        }
        public static List<double[]> Points(object o, string name)
        {
            var v = Get(o, name) as IEnumerable;
            return v == null ? null : v.Cast<object>().Select(p => J.List(p).Select(x => Convert.ToDouble(x)).ToArray()).ToList();
        }
    }

    public class LightLook { public string Effect; public Rgb C1, C2; public double Speed; public int Bright; }

    public class Rendered { public Rgb[] Frame, Preview; public bool Animated, Native; public NativeSpec Spec; }

    public class LightingEngine
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        /// <summary>Seconds on a steady clock (Python time.monotonic): Delivery.When uses it too.</summary>
        public static double Now() { return clock.Elapsed.TotalSeconds; }

        public static readonly HashSet<string> Inside = new HashSet<string> { "memory", "motherboard", "cooler", "fans", "gpu" };   // use case_brightness
        public static readonly string[] Order = { "gpu", "memory", "motherboard", "cooler", "fans", "keyboard", "mouse", "accessory", "microphone", "headset" };
        public static readonly string[] LookFields = { "effect", "color", "color2", "brightness", "speed", "off", "stars" };
        static readonly string[] ColourKeys = { "color", "color2", "leds" };
        public static readonly Dictionary<string, object> Defaults = new Dictionary<string, object>
        {
            { "effect", "Static" }, { "color", "#FFB7C5" }, { "color2", "#A7D8F0" }, { "speed", 1.0 }, { "brightness", 100 },
            { "case_brightness", 50 }, { "tune", new Dictionary<string, object>() }, { "disabled", new List<object>() },
            { "match_wallpaper", false }, { "power", true }, { "sleep_lights_off", true }, { "display_lights_off", false },
            { "lock_lights_off", false },
        };

        public readonly object Gate = new object();
        public List<Light> Devices = new List<Light>();
        public readonly Dictionary<string, string> Errors = new Dictionary<string, string>();
        readonly Dictionary<string, Rgb[]> frames = new Dictionary<string, Rgb[]>();
        readonly Dictionary<string, bool> approx = new Dictionary<string, bool>();
        readonly Dictionary<string, List<string>> natives = new Dictionary<string, List<string>>();
        readonly Dictionary<string, Tuple<string, double>> identify = new Dictionary<string, Tuple<string, double>>();
        readonly Dictionary<string, Probe> probes = new Dictionary<string, Probe>();
        readonly HashSet<string> dark = new HashSet<string>();
        readonly HealthMonitor health = new HealthMonitor();
        readonly List<Thread> threads = new List<Thread>();
        readonly Dictionary<MethodInfo, HashSet<string>> foundBy = new Dictionary<MethodInfo, HashSet<string>>();
        public int Version;                 // bumps when lighting settings change: every device sends its colours again
        public double T0 = Now();           // when the main effect started
        public double TraySeen;             // last time the tray icon asked for /api/quick (Now())

        // ------------------------------------------------------------------------------- settings helpers
        /// <summary>The settings with the lighting defaults filled in (S.s).</summary>
        public static Dictionary<string, object> Settings()
        {
            var s = new Dictionary<string, object>(Defaults);
            foreach (var kv in Store.Snapshot()) s[kv.Key] = kv.Value;
            return s;
        }

        public static object Get(IDictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v : null; }

        /// <summary>Python truthiness of a JSON value.</summary>
        public static bool Truthy(object v)
        {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            if (v is string) return ((string)v).Length > 0;
            if (v is IDictionary) return ((IDictionary)v).Count > 0;
            if (v is ICollection) return ((ICollection)v).Count > 0;
            if (v is IConvertible) { try { return Convert.ToDouble(v) != 0; } catch (Exception) { return true; } }
            return true;
        }

        static bool IsZero(object v) { return v != null && !(v is bool) && !(v is string) && v is IConvertible && J.Num(v, 1) == 0; }

        static Dictionary<string, object> D(object v) { return v as Dictionary<string, object> ?? new Dictionary<string, object>(); }

        public static Dictionary<string, object> TuneOf(Dictionary<string, object> s, string name) { return D(Get(D(Get(s, "tune")), name)); }

        public static List<Zone> DeviceZones(Light dev)
        {
            if (dev == null) return new List<Zone>();
            return dev.Zones != null && dev.Zones.Count > 0 ? dev.Zones : new List<Zone> { new Zone("All", 0, dev.Leds) };
        }

        public static string SingleZone(Light dev)
        {
            var zones = DeviceZones(dev);
            return zones.Count == 1 && zones[0].Start == 0 && zones[0].Count == dev.Leds ? zones[0].Name : null;
        }

        /// <summary>A zone that covers the whole device shares its controls, including settings from older builds.</summary>
        public static Dictionary<string, object> UnifiedTune(Light dev, Dictionary<string, object> tune)
        {
            var zones = D(Get(tune, "zones"));
            var zone = dev == null ? null : SingleZone(dev);
            if (zone == null || !zones.ContainsKey(zone)) return tune;
            var result = new Dictionary<string, object>(tune);
            foreach (var kv in D(zones[zone])) if (LookFields.Contains(kv.Key)) result[kv.Key] = kv.Value;
            var remaining = zones.Where(z => z.Key != zone).ToDictionary(z => z.Key, z => z.Value);
            if (remaining.Count > 0) result["zones"] = remaining; else result.Remove("zones");
            return result;
        }

        public static Dictionary<string, object> CleanTune(Dictionary<string, object> values)
        {
            return values.Where(kv => Truthy(kv.Value) || (kv.Key == "brightness" && IsZero(kv.Value))).ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        /// <summary>Effect settings for one zone: the first layer that sets a value wins, then the main look.</summary>
        public static LightLook Look(Dictionary<string, object> s, bool inside, params Dictionary<string, object>[] layers)
        {
            Func<string, object> get = k =>
            {
                foreach (var layer in layers)
                {
                    var v = Get(layer, k);
                    if (Truthy(v) || (k == "brightness" && IsZero(v))) return v;
                }
                return null;
            };
            var fx = get("effect") as string;
            if (!Effects.Valid(fx ?? "")) fx = Get(s, "effect") as string;
            var bright = get("brightness") ?? Get(s, inside ? "case_brightness" : "brightness");
            return new LightLook
            {
                Effect = Effects.Resolve(fx),                         // brand effects draw as their closest Mochi effect
                C1 = Rgb.Parse(Convert.ToString(get("color") ?? Get(s, "color"))),
                C2 = Rgb.Parse(Convert.ToString(get("color2") ?? Get(s, "color2"))),
                Speed = J.Num(get("speed") ?? Get(s, "speed"), 1.0),
                Bright = (int)Math.Round(J.Num(bright) * DimScale),
            };
        }

        /// <summary>The Mochi effect that draws a device's own built-in effect (for the window's preview of it).</summary>
        public static string NativeEq(string devName, string name)
        {
            Dictionary<string, Effects.Vendor> fx;
            if (Effects.VendorFx.TryGetValue(Effects.BrandApp(devName) ?? "", out fx))
                foreach (var v in fx) if (name == v.Key || v.Value.Natives.Contains(name)) return v.Value.Eq;
            return Effects.Exists(name) ? name : "Static";
        }

        public static List<int> KeyboardStarKeys(Light dev)
        {
            var ids = dev == null || dev.Name != "Logitech G715" ? null : Duck.Ints(dev, "KeyIds");
            if (ids == null) return new List<int>();
            return Enumerable.Range(0, ids.Count).Where(i => { var u = KbLayout.LogitechUsage(ids[i]); return u.HasValue && KbLayout.Pos.ContainsKey(u.Value); }).ToList();
        }

        /// <summary>Keep two-color NZXT patterns visible when both theme colors are the same.</summary>
        public static Rgb NzxtSecondary(string effect, Rgb primary, Rgb secondary)
        {
            if (!primary.Equals(secondary) || !new[] { "Fading", "Covering marquee", "Alternating", "Tai chi" }.Contains(effect)) return secondary;
            int peak = Math.Max(primary.R, Math.Max(primary.G, primary.B));
            if (peak == 0) return secondary;
            double gain = peak >= 180 ? 0.3 : Math.Min(255.0 / peak, 1.7 + 16.0 / peak);
            return new Rgb((int)Math.Round(primary.R * gain), (int)Math.Round(primary.G * gain), (int)Math.Round(primary.B * gain));
        }

        /// <summary>"#RRGGBB" in upper case, or a message for the user.</summary>
        public static string CheckHex(object v)
        {
            var s = Convert.ToString(v).Trim().ToUpperInvariant();
            if (!s.StartsWith("#")) s = "#" + s;
            if (!Regex.IsMatch(s, "^#[0-9A-F]{6}$")) throw new BadRequest("'" + s + "' isn't a hex color like #FFB7C5");
            return s;
        }

        /// <summary>What the window shows when a device can't take its colors right now.</summary>
        public static string FriendlyError(Exception e)
        {
            var text = e.Message;
            var low = text.ToLowerInvariant();
            if (low.Contains("firmware refused") || low.Contains("stopped answering")) return text;
            if (new[] { "asleep", "switched off", "is off", "no reply", "not reachable" }.Any(low.Contains))
                return "Asleep or switched off. Its lights come back when it wakes.";
            if (new[] { "could not open", "couldn't open", "not connected", "write failed", "refused", "error 2)" }.Any(low.Contains))
                return "Not connected. Mochi RGB reconnects as soon as it's back.";
            if (low.Contains("busy")) return "Busy: another program is using it. Retrying…";
            return text;
        }

        /// <summary>Give each LED a position 0..1 across the whole PC so waves flow device to device.</summary>
        public Dictionary<string, double[]> Layout(Dictionary<string, object> s)
        {
            var disabled = J.List(Get(s, "disabled")).Select(Convert.ToString).ToList();
            List<Light> devs;
            lock (Gate) devs = Devices.Where(d => !disabled.Contains(d.Name)).ToList();
            devs = devs.OrderBy(d => Array.IndexOf(Order, d.Kind) < 0 ? 99 : Array.IndexOf(Order, d.Kind)).ToList();
            double total = devs.Sum(d => Math.Max(1, Math.Min(d.Leds, 30)));
            if (total == 0) total = 1;
            var spans = new Dictionary<string, double[]>();
            double pos = 0;
            foreach (var d in devs)
            {
                int w = Math.Max(1, Math.Min(d.Leds, 30));
                spans[d.Name] = new[] { pos / total, (pos + w) / total };
                pos += w;
            }
            return spans;
        }

        // Screens off and locked only dim the lights (the PC is still on, someone may be nearby); sleep turns them off.
        static readonly HashSet<string> DimReasons = new HashSet<string> { "display", "lock" };
        public const double DimLevel = 0.15;
        /// <summary>Every brightness is multiplied by this (Look): DimLevel while dimmed, else 1.</summary>
        public static volatile string DimNow = "";
        public static double DimScale { get { return DimNow == "" ? 1 : DimLevel; } }

        /// <summary>True when the lights must be off (sleep); dimmed reasons only set DimScale.</summary>
        public bool IsDark(Dictionary<string, object> s)
        {
            lock (Gate)
            {
                // switched off in Settings meanwhile: that reason no longer dims the lights
                if (!J.Bool(Get(s, "display_lights_off"))) dark.Remove("display");
                if (!J.Bool(Get(s, "lock_lights_off"))) dark.Remove("lock");
                DimNow = string.Join(",", dark.Where(DimReasons.Contains).OrderBy(x => x));
                return dark.Any(r => !DimReasons.Contains(r));
            }
        }

        public List<string> Dark { get { lock (Gate) { IsDark(Settings()); return dark.OrderBy(x => x).ToList(); } } }

        // ------------------------------------------------------------------------------------- one frame
        static void Off(Light dev, bool hasHw)
        {
            dev.Native(null);
            if (hasHw) Duck.Call(dev, "HardwareZones", new Dictionary<string, NativeSpec>());
        }

        /// <summary>One frame for a device, zone by zone. Preview is null when the frame is exactly what the lights show,
        /// else Mochi's drawing of what the device's own chip is running (same colours and speed; the chip's own timing
        /// can't be read, so the window marks it approximate).</summary>
        public Rendered RenderDevice(Light dev, Dictionary<string, object> s, Dictionary<string, double[]> spans, double t)
        {
            var tune = UnifiedTune(dev, TuneOf(s, dev.Name));
            var ztunes = D(Get(tune, "zones"));
            var leds = J.List(Get(tune, "leds"));
            int n = Math.Max(1, dev.Leds);
            var zones = dev.Zones != null && dev.Zones.Count > 0 ? dev.Zones : new List<Zone> { new Zone("All", 0, n) };
            double[] span;
            if (!spans.TryGetValue(dev.Name, out span)) span = new[] { 0.0, 1.0 };
            double a = span[0], b = span[1];
            bool gam = dev.Gamma, inside = Inside.Contains(dev.Kind);
            bool nzxtFans = Duck.Bool(dev, "NzxtFans"), nzxtLighting = nzxtFans || Duck.Bool(dev, "NzxtRing");
            bool hasHw = Duck.Method(dev, "HardwareZones") != null;
            var hwEffects = hasHw ? new HashSet<string>(J.List(Duck.Get(dev, "HardwareEffects")).Select(Convert.ToString)) : new HashSet<string>();
            var frame = new Rgb[n];
            var hw = new Dictionary<string, NativeSpec>();
            var chip = new Dictionary<string, Dictionary<int, Rgb>>();   // lights a controller animates itself -> Mochi's drawing of it
            bool animated = false;
            Tuple<string, double> ident;
            lock (Gate) identify.TryGetValue(dev.Name, out ident);
            if (ident != null && Now() < ident.Item2)      // "Identify": only that zone flashes white, then everything goes back
            {
                var zone = zones.FirstOrDefault(z => z.Name == ident.Item1);
                if (zone != null && (int)(Now() * 3) % 2 == 0)
                    for (int i = 0; i < n; i++) frame[i] = zone.Start <= i && i < zone.Start + zone.Count ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0);
                Off(dev, hasHw);
                return new Rendered { Frame = frame, Animated = true };
            }
            var disabled = J.List(Get(s, "disabled")).Select(Convert.ToString);
            if (!J.Bool(Get(s, "power"), true) || disabled.Contains(dev.Name) || Truthy(Get(tune, "off")) || IsDark(s))
            {
                Off(dev, hasHw);
                return new Rendered { Frame = frame };
            }
            // A device's own built-in effect ("native:<name>"): handed to its chip once, no frames.
            var dfx = Get(tune, "effect") as string ?? "";
            // A brand effect ('Razer Synapse: Wave'), chosen for this device or as the main look: on that brand's
            // devices the real effect runs; everywhere else its closest Mochi effect is drawn.
            var main = Get(s, "effect") as string ?? "";
            var vfx = Effects.VendorEffects.ContainsKey(dfx) ? dfx : (dfx == "" && Effects.VendorEffects.ContainsKey(main) ? main : "");
            if (vfx != "")
            {
                var v = Effects.VendorEffects[vfx];
                if (Effects.BrandApp(dev.Name) == v.App)
                {
                    var own = dev.Natives ?? new string[0];
                    var hit = v.Natives.FirstOrDefault(own.Contains);
                    if (hit != null) dfx = "native:" + hit;
                }
            }
            string alias = null;
            if (dfx.StartsWith("native:") && dev.Aliases != null) dev.Aliases.TryGetValue(dfx.Substring(7), out alias);
            if (alias != null)       // this device's app draws that effect in software: Mochi draws the same
            {
                tune = new Dictionary<string, object>(tune);
                tune["effect"] = alias;
                dfx = "";
            }
            var groups = J.List(Get(tune, "groups")).OfType<Dictionary<string, object>>().Where(g => J.List(Get(g, "leds")).Count > 0).ToList();
            var keyXY = Duck.Points(dev, "KeyXY");
            var keyIds = Duck.Ints(dev, "KeyIds");
            if (dfx.StartsWith("native:") && (dev.Natives ?? new string[0]).Contains(dfx.Substring(7)))
            {
                var name = dfx.Substring(7);
                var eq = NativeEq(dev.Name, name);
                var L = Look(s, inside, tune);
                // A whole-device hardware effect cannot honor individual zone or LED overrides.
                if (ztunes.Count > 0 || leds.Any(Truthy) || groups.Count > 0 || L.Bright == 0 || !dev.AllowsNative(name, L.Bright, L.Speed))
                {
                    tune = new Dictionary<string, object>(tune);
                    tune["effect"] = eq;
                }
                else
                {
                    var c1 = Effects.Render("Static", 0, 0, L.C1, L.C1, 1, L.Bright, gam);
                    var c2 = Effects.Render("Static", 0, 0, L.C2, L.C2, 1, L.Bright, gam);
                    var spec = new NativeSpec { Effect = name, Color1 = c1, Color2 = c2, Speed = Math.Round(L.Speed, 2), Brightness = L.Bright };
                    dev.Native(spec);
                    var preview = Enumerable.Range(0, n).Select(i => Effects.Render(eq, t, keyXY != null && i < keyXY.Count ? keyXY[i][0] : (double)i / Math.Max(1, n - 1),
                                                                                    L.C1, L.C2, L.Speed, L.Bright, gam)).ToArray();
                    return new Rendered { Frame = Enumerable.Repeat(c1, n).ToArray(), Native = true, Preview = preview, Spec = spec };
                }
            }
            dev.Native(null);                       // back to Mochi's own effects
            var grouped = new HashSet<int>(groups.SelectMany(g => J.List(Get(g, "leds")).Select(x => J.Int(x))));
            foreach (var z in zones)
            {
                var zt = D(Get(ztunes, z.Name));
                if (Truthy(Get(zt, "off"))) continue;
                var L = Look(s, inside, zt, tune);
                bool zoneFx = Truthy(Get(zt, "effect")), devFx = Truthy(Get(tune, "effect"));
                // an effect that moves across lights becomes its closest match on a device with few lights
                var fx = Effects.ForDevice(L.Effect, zoneFx ? z.Count : n);
                var secondary = nzxtLighting ? NzxtSecondary(fx, L.C1, L.C2) : L.C2;
                // A port reserves 40 slots. Play its chosen pattern over the accessory's real LEDs so empty slots
                // cannot delay or hide the rear fan.
                bool perAccessory = nzxtFans && Effects.Spatial.Contains(fx) && (devFx || fx == "Loading");
                var stars = fx == "Starlight" ? Get(tune, "stars") : null;
                HashSet<int> starSet = null;
                if (stars is int && (int)stars > 0)
                {
                    var starKeys = KeyboardStarKeys(dev);
                    if (starKeys.Count > 0) starSet = Effects.StarKeys(starKeys, (int)stars, t * L.Speed);
                }
                bool zoneLeds = Enumerable.Range(z.Start, Math.Max(0, z.Count)).Any(i => i < leds.Count && Truthy(leds[i]));
                bool inGroup = grouped.Any(i => z.Start <= i && i < z.Start + z.Count);
                // The Kraken ring can run the confirmed native effects on its own.
                if (hasHw && hwEffects.Contains(fx) && L.Bright != 0 && dev.AllowsNative(fx, L.Bright, L.Speed) && !zoneLeds && !inGroup)
                {
                    hw[z.Name] = new NativeSpec { Effect = fx, Color1 = Effects.Render("Static", 0, 0, L.C1, L.C1, 1, L.Bright, gam),
                                                  Color2 = Effects.Render("Static", 0, 0, L.C2, L.C2, 1, L.Bright, gam),
                                                  Speed = Math.Round(L.Speed, 2), Brightness = L.Bright };
                    var drawn = new Dictionary<int, Rgb>();
                    for (int i = z.Start; i < Math.Min(n, z.Start + z.Count); i++)
                        drawn[i] = Effects.Render(fx, t, (double)(i - z.Start) / Math.Max(1, z.Count - 1), L.C1, L.C2, L.Speed, L.Bright, gam);
                    chip[z.Name] = drawn;
                }
                animated = animated || Effects.Animated.Contains(fx);
                for (int i = z.Start; i < Math.Min(n, z.Start + z.Count); i++)
                {
                    if (starSet != null && !starSet.Contains(i)) continue;
                    // keyboards: where the key really is on the board (waves go left to right, not in key-id order)
                    double pos = keyXY != null && i < keyXY.Count ? keyXY[i][0] : (double)i / Math.Max(1, n - 1);
                    double row = keyXY != null && i < keyXY.Count ? keyXY[i][1] : 0.5;
                    double x;
                    if (perAccessory) x = (double)(i - z.Start) / z.Count;
                    else if (zoneFx) x = keyXY != null ? pos : (double)(i - z.Start) / Math.Max(1, z.Count - 1);   // the zone's own effect runs along the zone
                    else if (devFx) x = pos;                                                                  // the device's own effect runs along the device
                    else x = a + (b - a) * pos;                                                               // the main effect flows across the whole PC
                    var own = i < leds.Count ? leds[i] as string : null;
                    frame[i] = Effects.Render(fx, t, x, !string.IsNullOrEmpty(own) ? Rgb.Parse(own) : L.C1, secondary, L.Speed, L.Bright, gam,
                                              keyIds != null && i < keyIds.Count ? keyIds[i] : (int?)null, row);
                }
            }
            // Groups: any set of LEDs / keys picked in the window, with their own effect and colors.
            foreach (var g in groups)
            {
                var idx = J.List(Get(g, "leds")).Select(x => J.Int(x)).Where(i => 0 <= i && i < n).ToList();
                if (idx.Count == 0) continue;
                if (Truthy(Get(g, "off"))) { foreach (var i in idx) frame[i] = new Rgb(0, 0, 0); continue; }
                var L = Look(s, inside, g, tune);
                var gfx = Effects.ForDevice(L.Effect, idx.Count);
                var secondary = nzxtLighting ? NzxtSecondary(gfx, L.C1, L.C2) : L.C2;
                animated = animated || Effects.Animated.Contains(gfx);
                var positions = idx.Select(i => keyXY != null && i < keyXY.Count ? keyXY[i] : new[] { (double)i, 0.5 }).ToList();
                double left = positions.Min(p => p[0]), right = positions.Max(p => p[0]);
                for (int k = 0; k < idx.Count; k++)
                {
                    int i = idx[k];
                    frame[i] = Effects.Render(gfx, t, (positions[k][0] - left) / Math.Max(1e-6, right - left), L.C1, secondary, L.Speed, L.Bright, gam,
                                              keyIds != null && i < keyIds.Count ? keyIds[i] : (int?)null, positions[k][1]);
                }
            }
            Rgb[] chipPreview = null;
            if (hasHw)
            {
                var running = Duck.Call(dev, "HardwareZones", hw) as IEnumerable;
                var names = running == null ? new List<string>() : running.Cast<object>().Select(Convert.ToString).Where(chip.ContainsKey).ToList();
                if (names.Count > 0)
                {
                    chipPreview = (Rgb[])frame.Clone();
                    foreach (var zn in names) foreach (var kv in chip[zn]) chipPreview[kv.Key] = kv.Value;
                }
            }
            return new Rendered { Frame = frame, Animated = animated, Preview = chipPreview };
        }

        // ---------------------------------------------------------------------------------- device loops
        Dictionary<string, Delivery> Transport(Light dev, bool replay)
        {
            var t = Duck.Call(dev, "Transport", replay) as IDictionary;
            if (t == null) return null;
            var d = new Dictionary<string, Delivery>();
            foreach (DictionaryEntry e in t) d[Convert.ToString(e.Key)] = e.Value as Delivery;
            return d;
        }

        void ReplayDispatched(Light dev, Observation observed)
        {
            if (Duck.Method(dev, "Replay") != null && Duck.Method(dev, "Transport") != null)
            {
                observed.Retry.Token = J.Int(Duck.Call(dev, "Replay"));
                observed.Retry.State = "awaiting_transport";
                observed.Retry.Deadline = Now() + 5;
            }
            else health.Finish(observed, null);
        }

        void RecordProbeTransport(Light dev, Probe probe)
        {
            var writes = Transport(dev, false);
            if (writes == null) return;
            foreach (var w in writes)
                if (w.Value != null && probe.Started <= w.Value.When && w.Value.When < probe.Ends)
                    probe.Transport[w.Key] = new Dictionary<string, object> { { "mode", w.Value.Mode }, { "error", w.Value.Error } };
        }

        static bool SameFrame(Rgb[] x, Rgb[] y) { return x != null && y != null && x.SequenceEqual(y); }

        /// <summary>Drives one device until Mochi RGB quits. If the device stops answering (unplugged, asleep, PC woke
        /// from sleep), it keeps retrying with a growing pause and reconnects it on its own.</summary>
        void DeviceLoop(Light dev)
        {
            Rgb[] lastSent = null;
            double lastTime = 0, nextFix = 0;
            int lastVersion = -1, fails = 0;
            Probe lastProbe = null;
            NativeSpec lastSpec = null;
            bool queuedTransport = Duck.Method(dev, "Transport") != null;
            bool canReconnect = Duck.Overrides(dev, "Reconnect");
            ReapplyHw(dev, 4);
            while (!App.Stopping.WaitOne(0))
            {
                Probe probe = null;
                Retry retry = null;
                bool retriedHandle = false;
                try
                {
                    Dictionary<string, object> s;
                    Dictionary<string, double[]> spans;
                    int version;
                    Observation observed;
                    bool affected = false;
                    s = Settings();
                    spans = Layout(s);
                    bool isDark = IsDark(s);
                    lock (Gate)
                    {
                        if (!Devices.Contains(dev)) return;
                        version = Version;
                        Probe candidate;
                        if (probes.TryGetValue(dev.Name, out candidate) && Now() < candidate.Ends && !isDark) probe = candidate;
                        observed = health.Of(dev);
                        if (queuedTransport && observed.Retry != null && observed.Retry.State == "awaiting_transport")
                            health.FollowTransport(observed, (Transport(dev, true) ?? new Dictionary<string, Delivery>()).Values.ToList());
                        if (observed.Retry != null && observed.Retry.State == "queued" && !isDark && probe == null)
                        {
                            retry = observed.Retry;
                            retry.State = "retrying";
                            affected = Errors.ContainsKey(dev.Name);
                        }
                    }
                    if (retry != null)
                    {
                        if (affected && canReconnect) { retriedHandle = true; dev.Reconnect(); }
                        dev.Native(null);
                    }
                    bool probeChanged = probe != lastProbe;
                    if (probeChanged) { dev.Native(null); lastProbe = probe; }
                    if (probe != null) s = probe.Settings(s, dev.Name);
                    bool on = !J.List(Get(s, "disabled")).Select(Convert.ToString).Contains(dev.Name);
                    double elapsed = probe != null ? Now() - probe.Started : Now() - T0;
                    var r = RenderDevice(dev, s, spans, elapsed);
                    if (r.Native)                           // the device's own chip runs the effect
                    {
                        bool changed = !r.Spec.Equals(lastSpec);
                        lastSpec = r.Spec;
                        lock (Gate)
                        {
                            if (!Devices.Contains(dev)) return;
                            frames[dev.Name] = r.Preview;
                            approx[dev.Name] = true;
                            if (!queuedTransport && (retry != null || changed)) observed.Success();
                            if (retry != null) ReplayDispatched(dev, observed);
                            if (probe != null) { probe.Record(r.Preview, probe.Samples == 0, "device effect"); RecordProbeTransport(dev, probe); }
                            if (fails > 0 || retry != null) { fails = 0; Errors.Remove(dev.Name); }
                        }
                        lastSent = null; lastVersion = version;
                        App.Stopping.WaitOne(100);
                        continue;
                    }
                    lastSpec = null;
                    bool dueKeepalive = dev.Keepalive.HasValue && Now() - lastTime > dev.Keepalive.Value;
                    bool send = r.Animated || !SameFrame(r.Frame, lastSent) || dueKeepalive || version != lastVersion || fails > 0 || probeChanged || retry != null;
                    if (send)
                    {
                        dev.Frame(r.Frame);
                        lastSent = r.Frame; lastTime = Now(); lastVersion = version;
                        if (fails > 0)
                        {
                            App.Log(dev.Name + ": back");
                            if (fails >= 3) ReapplyHw(dev, 4);       // it may have forgotten settings chosen in Mochi RGB
                        }
                        fails = 0;
                        lock (Gate) Errors.Remove(dev.Name);
                    }
                    lock (Gate)
                    {
                        if (!Devices.Contains(dev)) return;
                        frames[dev.Name] = r.Preview ?? r.Frame;
                        approx[dev.Name] = r.Preview != null;
                        if (send && !queuedTransport) observed.Success();
                        if (retry != null) ReplayDispatched(dev, observed);
                        if (probe != null)
                        {
                            probe.Record(r.Preview ?? r.Frame, send, r.Preview != null ? "mixed device effect" : "streamed frames");
                            RecordProbeTransport(dev, probe);
                        }
                    }
                    App.Stopping.WaitOne(r.Animated ? 1000 / Math.Max(1, dev.Fps) : on ? 50 : 250);
                }
                catch (Exception ex)
                {
                    var e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    fails++;
                    lock (Gate)
                    {
                        if (!Devices.Contains(dev)) return;
                        var observed = health.Of(dev);
                        observed.Failure();
                        Errors[dev.Name] = FriendlyError(e);
                        if (retry != null) health.Finish(observed, Errors[dev.Name]);
                        if (probe != null) probe.Error = Errors[dev.Name];
                    }
                    if (fails == 1) App.Log(dev.Name + ": " + e.GetType().Name + ": " + e.Message);
                    if (canReconnect && !retriedHandle && fails >= 3 && Now() >= nextFix && !App.Stopping.WaitOne(0)
                        && !IsDark(Settings()) && probe == null)
                    {
                        try { dev.Reconnect(); }                // the next frame that lands logs "back"
                        catch (Exception e2) { lock (Gate) Errors[dev.Name] = FriendlyError(e2); }    // still gone: try again a little later
                        nextFix = Now() + Math.Min(60, 5 * fails);
                    }
                    App.Stopping.WaitOne((int)(Math.Min(5.0, 0.5 * fails) * 1000));
                }
            }
        }

        /// <summary>Start driving a device (found by discovery, or the cooler part's ring and fans).</summary>
        public void AddDevice(Light dev)
        {
            if (dev.Kind == "memory" && !J.Bool(Store.Get("ram_seen")))
            {
                Store.Set("ram_seen", true);          // so Diagnostics can say so if the sticks later stop answering
                Store.Save();
            }
            var t = new Thread(() => DeviceLoop(dev)) { IsBackground = true, Name = "device " + dev.Name };
            lock (Gate)
            {
                Devices.Add(dev);
                threads.RemoveAll(x => !x.IsAlive);
                threads.Add(t);
                if (!App.NoLights) t.Start();       // --no-lights: listed, never sent anything
            }
            var reader = new Thread(() =>            // e.g. Logitech: asks the device for its effect list
            {
                for (int i = 0; i < 6; i++)
                {
                    var found = (dev.Natives ?? new string[0]).ToList();
                    if (found.Count > 0 || !Duck.Overrides(dev, "Native")) { lock (Gate) natives[dev.Name] = found; return; }
                    if (App.Stopping.WaitOne(20000)) return;          // asleep / off: ask again later
                }
                lock (Gate) natives[dev.Name] = new List<string>();
            }) { IsBackground = true, Name = "natives " + dev.Name };
            reader.Start();
        }

        /// <summary>Stop driving a device (the cooler part when it lets the Kraken go). Its owner closes it.</summary>
        public void RemoveDevice(Light dev)
        {
            lock (Gate)
            {
                Devices.Remove(dev);
                if (Devices.Any(d => d.Name == dev.Name)) return;
                frames.Remove(dev.Name); Errors.Remove(dev.Name); approx.Remove(dev.Name); natives.Remove(dev.Name); health.Records.Remove(dev.Name);
            }
        }

        public void Bump() { lock (Gate) Version++; }

        public void SetSensor(string name, double? value) { lock (Effects.Sensors) Effects.Sensors[name] = value; }

        /// <summary>Settings chosen in Mochi RGB that a device may forget (report rate, sidetone, equalizer): when it
        /// joins or comes back, put back any it lost. Only settings that differ are written.</summary>
        void ReapplyHw(Light dev, int delaySeconds)
        {
            if (App.NoLights) return;
            new Thread(() =>
            {
                var wanted = D(Get(D(Store.Get("hw")), dev.Name));
                if (wanted.Count == 0 || App.Stopping.WaitOne(delaySeconds * 1000)) return;
                dynamic hw = Services.Get("hw");
                if (hw == null) return;
                try
                {
                    lock (dev.Lock)
                    {
                        wanted = D(Get(D(Store.Get("hw")), dev.Name));
                        if (wanted.Count == 0 || App.Stopping.WaitOne(0)) return;
                        var now = new Dictionary<string, object>();
                        foreach (var x in (IEnumerable)hw.Describe(dev)) { var d = D(x); now[Convert.ToString(Get(d, "id"))] = Get(d, "value"); }
                        foreach (var w in wanted)
                            if (now.ContainsKey(w.Key) && !Equals(Convert.ToString(now[w.Key]), Convert.ToString(w.Value)))
                            {
                                hw.Apply(dev, new Dictionary<string, object> { { w.Key, w.Value } });
                                App.Log(dev.Name + ": put " + w.Key + " back to " + w.Value);
                            }
                    }
                }
                catch (Exception e) { App.Log(dev.Name + ": settings not checked (" + e.Message + ")"); }    // asleep: checked again when it comes back
            }) { IsBackground = true, Name = "hw " + dev.Name }.Start();
        }

        // ------------------------------------------------------------------------------------- discovery
        static string Label(MethodInfo m) { return ((DriverAttribute)m.GetCustomAttributes(typeof(DriverAttribute), false)[0]).Label; }

        void Join(MethodInfo driver, bool first)
        {
            var label = Label(driver);
            try
            {
                var found = (driver.Invoke(null, null) as IEnumerable ?? new object[0]).OfType<Light>().ToList();
                if (first) App.Log(label + ": " + found.Count + " found");
                lock (Gate)
                {
                    HashSet<string> names;
                    if (!foundBy.TryGetValue(driver, out names)) foundBy[driver] = names = new HashSet<string>();
                    foreach (var d in found) names.Add(d.Name);
                }
                foreach (var dev in found)
                {
                    bool have;
                    lock (Gate) have = Devices.Any(d => d.Name == dev.Name);
                    if (have) { try { dev.Dispose(); } catch (Exception) { } continue; }
                    AddDevice(dev);
                    if (!first) App.Log(dev.Name + " joined");
                }
            }
            catch (Exception ex)            // one bad device must not stop the rest
            {
                var e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                App.Log((first ? label : "rescan " + label) + ": " + e.Message);
            }
        }

        /// <summary>Everything reachable right now (Python adapters.discover). Nothing with --no-lights.</summary>
        public void Discover()
        {
            if (App.NoLights) { App.Log("lights: --no-lights, no devices are looked for"); return; }
            foreach (var d in Modules.Drivers()) { if (App.Stopping.WaitOne(0)) return; Join(d, true); }
        }

        /// <summary>Pick up devices that weren't there when Mochi RGB started: plugged in later, switched on later,
        /// asleep at start, or whose bus was busy. A driver whose devices are all here already isn't asked, so a PC
        /// where everything is present costs nothing. Wireless Logitech links are asked only with logitechToo.</summary>
        public void Rescan(bool logitechToo)
        {
            if (App.NoLights) return;
            foreach (var d in Modules.Drivers())
            {
                if (App.Stopping.WaitOne(0)) return;
                if (!logitechToo && Label(d).IndexOf("Logitech", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                lock (Gate)
                {
                    HashSet<string> names;
                    if (foundBy.TryGetValue(d, out names) && names.Count > 0 && names.All(n => Devices.Any(x => x.Name == n))) continue;
                }
                Join(d, false);
            }
        }

        public void Stop()
        {
            List<Thread> running; List<Light> devs;
            lock (Gate) { running = threads.ToList(); devs = Devices.ToList(); }
            // every device finishes the frame it is sending (a transfer cut in half can leave the RAM's SMBus stuck)
            foreach (var t in running) if (t.IsAlive) t.Join(10000);
            foreach (var d in devs)
            {
                var t = running.FirstOrDefault(x => x.Name == "device " + d.Name);
                if (t != null && t.IsAlive) { App.Log(d.Name + ": still sending at exit, left open"); continue; }
                try { d.Dispose(); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------------------------- system events
        /// <summary>Windows sleeps / wakes, the screens turn off / on, or the PC locks / unlocks: lights go dark for
        /// the reasons switched on in Settings.</summary>
        public void SystemEvent(string ev)
        {
            var s = Settings();
            string why = ev == "suspend" ? "sleep" : ev == "display-off" ? "display" : ev == "lock" ? "lock" : null;
            string back = ev == "resume" ? "sleep" : ev == "display-on" ? "display" : ev == "unlock" ? "lock" : null;
            lock (Gate)
            {
                if (why != null && J.Bool(Get(s, why == "sleep" ? "sleep_lights_off" : why == "display" ? "display_lights_off" : "lock_lights_off"), why == "sleep"))
                    dark.Add(why);
                else if (back != null)
                {
                    dark.Remove(back);
                    if (back == "sleep") dark.Remove("display");       // after sleep USB devices may have been reset
                }
                Version++;
                IsDark(s);
                RoomLights.Follow(DimNow != "");
                App.Log("system: " + ev + " -> lights " + (dark.Count > 0 ? "dark/dim (" + string.Join(", ", dark.OrderBy(x => x)) + ")" : "on"));
            }
        }

        // ---------------------------------------------------------------------------------- diagnostics
        public List<Dictionary<string, object>> DeviceRows()
        {
            var s = Settings();
            bool isDark = IsDark(s);
            lock (Gate)
            {
                var rows = new List<Dictionary<string, object>>();
                foreach (var dev in Devices)
                {
                    var observed = health.Of(dev);
                    var transport = Transport(dev, false);
                    string error; Errors.TryGetValue(dev.Name, out error);
                    bool stopped = false;
                    if (transport != null)
                    {
                        health.FollowTransport(observed, (Transport(dev, true) ?? new Dictionary<string, Delivery>()).Values.ToList());
                        if (Duck.Bool(dev, "WorkerStopped"))
                        {
                            error = error ?? (Duck.Get(dev, "WorkerError") as string) ?? "The NZXT lighting worker stopped.";
                            if (error == "") error = "The NZXT lighting worker stopped.";
                            stopped = true;
                        }
                    }
                    Probe probe;
                    bool paused = isDark || (probes.TryGetValue(dev.Name, out probe) && Now() < probe.Ends);
                    var row = health.Row(dev, error, paused, transport == null ? null : transport.Values);
                    if (stopped) row["actions"] = new List<string>();
                    rows.Add(row);
                }
                return rows;
            }
        }

        public List<Dictionary<string, object>> DeviceHistory() { lock (Gate) return health.History.ToList(); }

        public bool QueueRecovery(object name)
        {
            if (!(name is string)) throw new BadRequest("Choose a device to retry.");
            lock (Gate)
            {
                var dev = Devices.FirstOrDefault(d => d.Name == (string)name);
                if (dev == null) throw new BadRequest("That device is no longer available.");
                if (Duck.Bool(dev, "WorkerStopped")) throw new BadRequest("The cooler connection is unavailable. Mochi will retry it automatically.");
                return health.Request(dev);
            }
        }

        public Dictionary<string, object> StartProbe(Dictionary<string, object> body)
        {
            lock (Gate)
            {
                double now = Now();
                if (Get(body, "clear") is bool && (bool)body["clear"])
                {
                    foreach (var p in probes.Values) p.Ends = now;
                    return new Dictionary<string, object> { { "ok", true } };
                }
                var selected = Get(body, "effects") as Dictionary<string, object>;
                object seconds = body.ContainsKey("seconds") ? body["seconds"] : 3, brightness = body.ContainsKey("brightness") ? body["brightness"] : 35;
                if (selected == null || selected.Count < 1 || selected.Count > Devices.Count) throw new BadRequest("Choose one or more connected devices for the test");
                if (!(seconds is int || seconds is decimal || seconds is double) || J.Num(seconds) < 1.5 || J.Num(seconds) > 15)
                    throw new BadRequest("A lighting diagnosis can run for 1.5 to 15 seconds at a time");
                if (!(brightness is int) || (int)brightness < 1 || (int)brightness > 100) throw new BadRequest("Diagnostic brightness must be a whole number from 1 to 100");
                if (IsDark(Settings())) throw new InvalidOperationException("The PC has turned its lights off for the current Windows session state");
                foreach (var kv in selected)
                {
                    var dev = Devices.FirstOrDefault(d => d.Name == kv.Key);
                    var effect = kv.Value as string;
                    if (dev == null || effect == null) throw new BadRequest("Unknown device or effect: " + kv.Key);
                    bool supported = Effects.Valid(effect) || (effect.StartsWith("native:") && ((dev.Natives ?? new string[0]).Contains(effect.Substring(7))
                                                                                                 || (dev.Aliases != null && dev.Aliases.ContainsKey(effect.Substring(7)))));
                    if (!supported) throw new BadRequest(kv.Key + " does not advertise " + effect);
                }
                long run = Stopwatch.GetTimestamp();
                foreach (var kv in selected)
                    probes[kv.Key] = new Probe { Run = run, Effect = (string)kv.Value, Started = now, Ends = now + J.Num(seconds), Brightness = (int)brightness };
                return new Dictionary<string, object> { { "run", run }, { "seconds", seconds } };
            }
        }

        public Dictionary<string, object> ProbeStatus()
        {
            lock (Gate)
            {
                foreach (var dev in Devices) { Probe p; if (probes.TryGetValue(dev.Name, out p)) RecordProbeTransport(dev, p); }
                return probes.ToDictionary(p => p.Key, p => (object)p.Value.Summary());
            }
        }

        // ------------------------------------------------------------------------------- window data
        public Dictionary<string, object> Frames()
        {
            lock (Gate)
            {
                var gam = Devices.GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.First().Gamma);
                return frames.ToDictionary(f => f.Key, f => (object)f.Value.Select(c => Effects.ShownHex(c, !gam.ContainsKey(f.Key) || gam[f.Key])).ToList());
            }
        }

        /// <summary>'Name|Name' -> {name: [hex, ...]}: a row of `cells` lights of each effect right now, in the current
        /// colours and speed, drawn by the same code the devices get (previews of effects the window has no drawing of).</summary>
        public Dictionary<string, object> FxStrips(string names, string cells)
        {
            var list = (names ?? "").Split('|').Where(x => x != "" && Effects.Valid(x)).Take(80).ToList();
            int n;
            if (!int.TryParse(cells, out n)) n = 24;
            n = Math.Max(2, Math.Min(96, n));
            var s = Settings();
            double t = Now() - T0, sp = J.Num(Get(s, "speed"), 1);
            Rgb c1 = Rgb.Parse(Convert.ToString(Get(s, "color"))), c2 = Rgb.Parse(Convert.ToString(Get(s, "color2")));
            var result = new Dictionary<string, object>();
            foreach (var name in list)
                result[name] = Enumerable.Range(0, n).Select(i => Effects.ShownHex(Effects.Render(Effects.Resolve(name), t, (double)i / (n - 1), c1, c2, sp, 100, false), false)).ToList();
            return result;
        }

        /// <summary>The small state the tray icon and its quick panel need (lighting part; the cooler part adds its own).</summary>
        public Dictionary<string, object> Quick()
        {
            var s = Settings();
            var disabled = J.List(Get(s, "disabled")).Select(Convert.ToString).ToList();
            var q = new Dictionary<string, object>
            {
                { "power", J.Bool(Get(s, "power"), true) }, { "dark", Dark },
                { "effect", Get(s, "effect") }, { "color", Get(s, "color") }, { "color2", Get(s, "color2") }, { "speed", Get(s, "speed") },
                { "brightness", Get(s, "brightness") }, { "case_brightness", Get(s, "case_brightness") },
                { "groups", Effects.Groups }, { "two_colors", Effects.UsesTwoColors.OrderBy(x => x, StringComparer.Ordinal).ToList() },
                { "vendor_eq", Effects.VendorEffects.ToDictionary(v => v.Key, v => v.Value.Eq) },
                { "settings", new[] { "tray", "sleep_lights_off", "display_lights_off", "lock_lights_off", "battery_alerts" }.ToDictionary(k => k, k => Get(s, k)) },
                { "version", App.Version },
            };
            lock (Gate)
                q["devices"] = Devices.Select(d => (object)new Dictionary<string, object>
                {
                    { "name", d.Name }, { "kind", d.Kind }, { "on", !disabled.Contains(d.Name) },
                    { "error", Errors.ContainsKey(d.Name) ? Errors[d.Name] : "" },
                }).ToList();
            return q;
        }

        /// <summary>The phone page's devices (phone_quick_json): each with its look and its own overrides.</summary>
        public List<Dictionary<string, object>> PhoneDevices(IEnumerable<string> lookKeys)
        {
            var s = Settings();
            var disabled = J.List(Get(s, "disabled")).Select(Convert.ToString).ToList();
            var keys = lookKeys.ToList();
            lock (Gate)
                return Devices.Select(dev =>
                {
                    var tune = UnifiedTune(dev, TuneOf(s, dev.Name));
                    var overrides = keys.Where(tune.ContainsKey).ToDictionary(k => k, k => tune[k]);
                    var look = new[] { "effect", "color", "color2", "speed" }.ToDictionary(k => k, k => Get(s, k));
                    look["brightness"] = Get(s, Inside.Contains(dev.Kind) ? "case_brightness" : "brightness");
                    foreach (var o in overrides) look[o.Key] = o.Value;
                    return new Dictionary<string, object>
                    {
                        { "name", dev.Name }, { "kind", dev.Kind }, { "on", !disabled.Contains(dev.Name) && !Truthy(Get(tune, "off")) },
                        { "error", Errors.ContainsKey(dev.Name) }, { "look", look }, { "tune", overrides },
                        { "detailed", Truthy(Get(tune, "zones")) || Truthy(Get(tune, "groups")) || Truthy(Get(tune, "leds")) },
                        { "stars_max", KeyboardStarKeys(dev).Count },
                    };
                }).ToList();
        }

        /// <summary>What /api/action answers in the Python app (the window and phone read power / dark from it).</summary>
        public Dictionary<string, object> ActionReply()
        {
            var s = Settings();
            return new Dictionary<string, object>
            {
                { "power", J.Bool(Get(s, "power"), true) }, { "effect", Get(s, "effect") }, { "dark", Dark },
                { "case_brightness", Get(s, "case_brightness") }, { "brightness", Get(s, "brightness") },
            };
        }

        readonly Dictionary<string, Tuple<double, string>> links = new Dictionary<string, Tuple<double, string>>();

        string LinkOf(Light d)
        {
            lock (links)
            {
                Tuple<double, string> hit;
                if (links.TryGetValue(d.Name, out hit) && Now() - hit.Item1 < 30) return hit.Item2;
            }
            string text;
            try { text = d.Link ?? ""; } catch (Exception) { text = ""; }
            lock (links) links[d.Name] = Tuple.Create(Now(), text);
            return text;
        }

        static bool HasHw(Light d)
        {
            dynamic hw = Services.Get("hw");
            if (hw == null) return false;
            try { return (bool)hw.Has(d); } catch (Exception) { return false; }
        }

        /// <summary>The device list of GET /api/state.</summary>
        public List<Dictionary<string, object>> DeviceList()
        {
            var s = Settings();
            var tunes = D(Get(s, "tune"));
            var disabled = J.List(Get(s, "disabled")).Select(Convert.ToString).ToList();
            List<Light> devs;
            lock (Gate) devs = Devices.ToList();
            var linkText = devs.ToDictionary(d => d, LinkOf);           // slow reads first, never under the lock
            var hw = devs.ToDictionary(d => d, HasHw);
            lock (Gate)
                return devs.Select(d =>
                {
                    List<string> found;
                    if (!natives.TryGetValue(d.Name, out found)) found = new List<string>();
                    return new Dictionary<string, object>
                    {
                        { "name", d.Name }, { "kind", d.Kind }, { "leds", d.Leds },
                        { "zones", DeviceZones(d).Select(z => new object[] { z.Name, z.Start, z.Count }).ToList() },
                        { "keys", Duck.Ints(d, "KeyIds") ?? new List<int>() },
                        { "stars_max", KeyboardStarKeys(d).Count },
                        { "natives", found }, { "app", Effects.BrandApp(d.Name) },
                        { "device_effects", Effects.DeviceCatalog(d, found) },
                        { "art", null },
                        { "on", !disabled.Contains(d.Name) && !Truthy(Get(UnifiedTune(d, D(Get(tunes, d.Name))), "off")) },
                        { "error", Errors.ContainsKey(d.Name) ? Errors[d.Name] : "" },
                        { "link", linkText[d] }, { "approx", approx.ContainsKey(d.Name) && approx[d.Name] },
                        { "hw", hw[d] },
                    };
                }).ToList();
        }

        /// <summary>The settings as GET /api/state shows them: every device's look with whole-device zones folded in.</summary>
        public Dictionary<string, object> StateSettings()
        {
            var s = new Dictionary<string, object>(StateDefaults);
            s["setup_done"] = hadSettings;          // settings from before the welcome screen existed: that PC is set up
            foreach (var kv in Settings()) s[kv.Key] = kv.Value;
            var tones = new Dictionary<string, object>(D(Get(s, "tune")));
            List<Light> devs;
            lock (Gate) devs = Devices.ToList();
            foreach (var dev in devs) if (tones.ContainsKey(dev.Name)) tones[dev.Name] = UnifiedTune(dev, D(tones[dev.Name]));
            s["tune"] = tones;
            return s;
        }

        public void Identify(string name, string zone)
        {
            lock (Gate)
            {
                var dev = Devices.FirstOrDefault(d => d.Name == name);
                if (dev == null || dev.Zones == null || !dev.Zones.Any(z => z.Name == zone)) throw new BadRequest("Choose a zone of a connected device");
                identify[name] = Tuple.Create(zone, Now() + 4);
            }
        }

        // ------------------------------------------------------------- the names other parts call (Shell, Phone)
        public void ClearDark(string why) { lock (Gate) dark.Remove(why); }
        public List<Dictionary<string, object>> DiagnosticDevices() { return DeviceRows(); }
        public List<Dictionary<string, object>> DiagnosticHistory() { return DeviceHistory(); }
        public bool Recover(string device) { return QueueRecovery(device); }
        public void Rescan() { Rescan(true); }

        /// <summary>/api/quick: the lighting half plus the cooler part's (temps, kraken, screen, designs).</summary>
        public Dictionary<string, object> QuickAll()
        {
            var q = Quick();
            dynamic k = Services.Get("kraken");
            if (k != null)
            {
                try { foreach (KeyValuePair<string, object> kv in (IEnumerable<KeyValuePair<string, object>>)k.Quick()) q[kv.Key] = kv.Value; }
                catch (Exception e) { App.Log("quick: kraken: " + e.Message); }
            }
            // The tray panel reads temps.cpu/gpu/liquid; without them it shows "Mochi RGB isn't running".
            var temps = new Dictionary<string, object> { { "cpu", null }, { "gpu", null }, { "liquid", null } };
            dynamic cooling = Services.Get("cooling");
            if (cooling != null)
            {
                try { temps["cpu"] = cooling.Cpu; temps["gpu"] = cooling.GpuTemp; temps["liquid"] = cooling.Liquid; }
                catch (Exception e) { App.Log("quick: temps: " + e.Message); }
            }
            q["temps"] = temps;
            return q;
        }

        /// <summary>phone_quick_json: /api/quick with each device's look for the phone page.</summary>
        public Dictionary<string, object> PhoneQuick()
        {
            var q = QuickAll();
            q["devices"] = PhoneDevices(new[] { "effect", "color", "color2", "speed", "brightness", "stars" });
            return q;
        }

        /// <summary>Smoke-test the effect catalog in memory, including small-device fallbacks (app_diagnostics.effect_check).</summary>
        public static Dictionary<string, object> EffectCheck()
        {
            var names = Effects.Names.Concat(Effects.VendorEffects.Keys).Distinct().ToList();
            Rgb c1 = new Rgb(205, 105, 175), c2 = new Rgb(45, 155, 215);
            var failed = new List<string>();
            foreach (var name in names)
            {
                try
                {
                    var resolved = Effects.Resolve(name);
                    foreach (var count in new[] { 1, 2, 24, 118 })
                    {
                        var rendered = Effects.ForDevice(resolved, count);
                        if (!Effects.Exists(rendered)) throw new InvalidOperationException("Unknown renderer");
                        foreach (var tx in new[] { new[] { 0.0, 0.0 }, new[] { 0.53, 0.43 }, new[] { 2.4, 1.0 } })
                            Effects.Render(rendered, tx[0], tx[1], c1, c2, 1.0, 35, count != 2);
                    }
                }
                catch (Exception) { failed.Add(name); }        // isolate a broken renderer from the rest of the catalog
            }
            Func<string, string, Dictionary<string, object>> check = (status, message) => new Dictionary<string, object>
                { { "id", "effects" }, { "label", "Effect renderer" }, { "status", status }, { "message", message } };
            return failed.Count > 0
                ? check("error", failed.Count + " effect entries failed the preview check. First: " + failed[0] + ".")
                : check("ok", names.Count + " effect entries passed the in-memory render check.");
        }

        // Every service.DEFAULTS key, so GET /api/state shows them like the Python app even before they're saved.
        static readonly Dictionary<string, object> StateDefaults = new Dictionary<string, object>
        {
            { "wallpaper_source", "folders" }, { "wallpaper_folders", null }, { "wallpaper_categories", "110" },
            { "kraken_owned", false }, { "screen_mode", "web" },
            { "screen_value", "http://127.0.0.1:" + App.Port + "/screens/duo.html?accent=FFB7C5&accent2=A7D8F0" },
            { "screen_design", null }, { "screen_options", new Dictionary<string, object>() }, { "screen_photo", null },
            { "screen_temps", true }, { "screen_brightness", 60 }, { "cooling", "Balanced" }, { "fans", "Balanced" },
            { "gpu_fans", "Auto" }, { "wallpaper_pins", new Dictionary<string, object>() }, { "tray", true },
            { "battery_alerts", true }, { "phone", false }, { "phone_devices", new List<object>() }, { "hw", new Dictionary<string, object>() },
        };
        static readonly bool hadSettings = File.Exists(Store.File);
    }
}
