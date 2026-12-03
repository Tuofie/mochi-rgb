// Software lighting effects (effects.py), drawn frame by frame and synced across every device.
// Each effect is a function (t, x, color, color2, speed, key, y) -> colour where
//   t      seconds since the effect started
//   x      position of the LED along the whole PC, 0.0 .. 1.0
//   color  main color, color2 second color
//   speed  0.25 (slow) .. 3.0 (fast)
//   key/y  on keyboards: the Logitech per-key light id (null elsewhere) and the light's row (0 top .. 1 bottom)
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    /// <summary>A colour while it's being worked out (0..255 doubles, like the Python tuples).</summary>
    public struct Col
    {
        public double R, G, B;
        public Col(double r, double g, double b) { R = r; G = g; B = b; }
        public static Col Of(Rgb c) { return new Col(c.R, c.G, c.B); }
        public double Max { get { return Math.Max(R, Math.Max(G, B)); } }
        public double this[int i] { get { return i == 0 ? R : i == 1 ? G : B; } }
    }

    public static class Effects
    {
        public delegate Col Fx(double t, double x, Col c, Col c2, double s, int? key, double y);

        static readonly Col[] Pastels = { new Col(255, 183, 197), new Col(255, 203, 164), new Col(255, 241, 168), new Col(181, 234, 215),
                                          new Col(167, 216, 240), new Col(201, 182, 228), new Col(224, 187, 228) };
        static readonly Col Black = new Col(0, 0, 0);
        /// <summary>{"gpu": °C, "liquid": °C}: filled in by whoever reads the sensors (for the Temperature effects).</summary>
        public static readonly Dictionary<string, double?> Sensors = new Dictionary<string, double?> { { "gpu", null }, { "liquid", null } };

        // Python's % (always the sign of the divisor) and int()
        public static double Mod(double a, double m) { return a - m * Math.Floor(a / m); }

        public static Col Hsv(double h, double s = 1.0, double v = 1.0)
        {
            h = Mod(h, 1.0);
            if (s == 0) return new Col(v * 255, v * 255, v * 255);
            int i = (int)(h * 6.0);
            double f = h * 6.0 - i, p = v * (1 - s), q = v * (1 - s * f), u = v * (1 - s * (1 - f));
            double r, g, b;
            switch (i % 6)
            {
                case 0: r = v; g = u; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = u; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = u; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return new Col(r * 255, g * 255, b * 255);
        }

        /// <summary>colorsys.rgb_to_hsv on 0..1 values.</summary>
        static void ToHsv(double r, double g, double b, out double h, out double s, out double v)
        {
            double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
            v = mx;
            if (mn == mx) { h = 0; s = 0; return; }
            s = (mx - mn) / mx;
            double rc = (mx - r) / (mx - mn), gc = (mx - g) / (mx - mn), bc = (mx - b) / (mx - mn);
            if (r == mx) h = bc - gc;
            else if (g == mx) h = 2.0 + rc - bc;
            else h = 4.0 + gc - rc;
            h = Mod(h / 6.0, 1.0);
        }

        public static Col Mix(Col a, Col b, double k) { return new Col(a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k); }
        public static Col Scale(Col c, double k) { return new Col(c.R * k, c.G * k, c.B * k); }
        static double Clamp(double v, double lo = 0.0, double hi = 1.0) { return Math.Max(lo, Math.Min(hi, v)); }
        static double Hash(double n) { var v = Math.Sin(n * 12.9898) * 43758.5453; return v - Math.Floor(v); }

        static Col Starlight(double t, double x, Col c, Col c2, double s)
        {
            long seed = (long)(x * 997) * 7919;
            double phase = Mod(t * s * 0.6 + (seed % 1000) / 1000.0, 1);
            double tw = Math.Pow(Math.Max(0.0, Math.Sin(Math.PI * phase)), 6);
            return Mix(Scale(c, .06), seed % 3 == 0 ? c2 : c, tw);
        }

        /// <summary>Blue when cold, green in the middle, red when hot.</summary>
        static Col Heat(double? v, double cold, double hot)
        {
            if (v == null) return new Col(120, 120, 120);
            double k = Clamp((v.Value - cold) / (hot - cold));
            return k < 0.5 ? Mix(new Col(0, 120, 255), new Col(0, 255, 80), k * 2) : Mix(new Col(0, 255, 80), new Col(255, 20, 0), k * 2 - 1);
        }

        static Col Sensor(string name, double cold, double hot)
        {
            double? v;
            lock (Sensors) v = Sensors[name];
            return Heat(v, cold, hot);
        }

        /// <summary>Rotate a fixed-size set of physical keys (a fresh seeded generator, never shared state).</summary>
        public static HashSet<int> StarKeys(IList<int> keys, int count, double elapsed)
        {
            var rng = new Random((int)(elapsed * 1.25));
            var pool = keys.ToList();
            int n = Math.Min(pool.Count, count);
            for (int i = 0; i < n; i++)
            {
                int j = i + rng.Next(pool.Count - i);
                var tmp = pool[i]; pool[i] = pool[j]; pool[j] = tmp;
            }
            return new HashSet<int>(pool.Take(n));
        }

        // ------------------------------------------------------------------------------------- the list
        public static readonly List<string> Names = new List<string>();                 // list(EFFECTS), in order
        static readonly Dictionary<string, Fx> All = new Dictionary<string, Fx>();
        public static readonly HashSet<string> Keyed = new HashSet<string> { "Echo press", "Screen sampler", "Audio visualizer" };
        public static readonly Dictionary<string, List<string>> Groups = new Dictionary<string, List<string>>();
        public static readonly HashSet<string> Animated = new HashSet<string>();
        public static readonly HashSet<string> Spatial = new HashSet<string> { "Rainbow wave", "Color wave", "Gradient", "Comet", "Marquee",
            "Covering marquee", "Alternating", "Super rainbow", "Tai chi", "Water cooler", "Loading", "Wings", "Visor", "Rain",
            "Spiral rainbow", "Sequential", "Stack", "Police", "G tide" };
        public const int MinSpatialLeds = 6;
        // Effects that move ACROSS lights, shown as their closest time-based match on devices with few lights.
        public static readonly Dictionary<string, string> Fallback = new Dictionary<string, string>
        {
            { "Rainbow wave", "Spectrum cycle" }, { "Super rainbow", "Spectrum cycle" }, { "Spiral rainbow", "Spectrum cycle" },
            { "Color wave", "Fading" }, { "Gradient", "Static" }, { "Comet", "Pulse" }, { "Marquee", "Flash" },
            { "Covering marquee", "Color shift" }, { "Alternating", "Color shift" }, { "Tai chi", "Fading" },
            { "Water cooler", "Ocean" }, { "Loading", "Pulse" }, { "Wings", "Pulse" }, { "Rain", "Starlight" },
            { "Sequential", "Color shift" }, { "Stack", "Color shift" }, { "Police", "Strobing" }, { "G tide", "Color shift" },
        };
        public static readonly HashSet<string> UsesTwoColors = new HashSet<string> { "Color wave", "Gradient", "Starlight", "Fading",
            "Covering marquee", "Alternating", "Tai chi", "Color shift", "Color pulse", "Visor", "Rain", "Sequential", "Stack", "Strobing",
            "Smooth star", "Smooth wave", "Pulsar point", "G tide", "G-3 series", "Echo press", "Audio visualizer" };

        // Each brand's own app and its effects: name -> (closest Mochi effect for other devices, names this effect
        // has on the brand's devices). On that brand's devices the real effect runs.
        public static readonly List<KeyValuePair<string, string>> Brands = new List<KeyValuePair<string, string>>
        {
            P("Logitech", "Logitech G HUB"), P("Razer", "Razer Synapse"), P("ASUS", "ASUS Aura"), P("PNY", "PNY VelocityX"),
            P("HyperX", "HyperX NGENUITY"), P("SteelSeries", "SteelSeries GG"), P("NZXT", "NZXT CAM"), P("Corsair", "iCUE"),
        };
        static KeyValuePair<string, string> P(string a, string b) { return new KeyValuePair<string, string>(a, b); }

        public class Vendor { public string Eq; public string[] Natives; public Vendor(string eq, params string[] n) { Eq = eq; Natives = n; } }
        public static readonly Dictionary<string, Dictionary<string, Vendor>> VendorFx = new Dictionary<string, Dictionary<string, Vendor>>();
        public class VendorEffect { public string Eq, App; public string[] Natives; }
        public static readonly Dictionary<string, VendorEffect> VendorEffects = new Dictionary<string, VendorEffect>();

        static readonly Dictionary<string, string> SoftwareModels = new Dictionary<string, string>
        {
            { "HyperX QuadCast S", "HyperX NGENUITY" }, { "SteelSeries Arctis 5", "SteelSeries GG" },
        };
        static readonly HashSet<string> NzxtModels = new HashSet<string> { "NZXT Kraken ring", "NZXT fans & strips" };

        static void Add(string name, Fx fx) { Names.Add(name); All[name] = fx; }

        static Effects()
        {
            Add("Static", (t, x, c, c2, s, k, y) => c);
            Add("Breathing", (t, x, c, c2, s, k, y) => Scale(c, 0.5 - 0.5 * Math.Cos(2 * Math.PI * t * s / 4)));
            Add("Pulse", (t, x, c, c2, s, k, y) => Scale(c, Math.Max(0.0, 1 - Mod(t * s / 1.5, 1) * 2.5)));
            Add("Heartbeat", (t, x, c, c2, s, k, y) =>
            {
                double p = Mod(t * s, 1.2);
                double kk = Math.Max(Math.Exp(-Math.Pow(p - 0.1, 2) / 0.002), 0.7 * Math.Exp(-Math.Pow(p - 0.35, 2) / 0.003));
                return Scale(c, 0.08 + 0.92 * kk);
            });
            Add("Flash", (t, x, c, c2, s, k, y) => Mod(t * s * 2, 1) < 0.15 ? c : Black);
            Add("Spectrum cycle", (t, x, c, c2, s, k, y) => Hsv(t * s / 10));
            Add("Rainbow wave", (t, x, c, c2, s, k, y) => Hsv(x - t * s / 6));
            Add("Color wave", (t, x, c, c2, s, k, y) => Mix(c, c2, 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x * 1.5 - t * s / 3))));
            Add("Gradient", (t, x, c, c2, s, k, y) => Mix(c, c2, x));
            Add("Comet", (t, x, c, c2, s, k, y) =>
            {
                double d = Mod(t * s / 2.5, 1.2) - x;
                return 0 <= d ? Scale(c, Math.Max(0.0, 1 - d * 6)) : Black;
            });
            Add("Starlight", (t, x, c, c2, s, k, y) => Starlight(t, x, c, c2, s));
            Add("Fire", (t, x, c, c2, s, k, y) =>
            {
                double n = (Math.Sin(x * 23 + t * s * 7) + Math.Sin(x * 51 - t * s * 11) + Math.Sin(t * s * 5 + x * 7)) / 3;
                double kk = 0.55 + 0.45 * n;
                return new Col(255 * kk, 90 * kk * kk, 10 * Math.Pow(kk, 3));
            });
            Add("Candle", (t, x, c, c2, s, k, y) =>
                Scale(c, Math.Max(0.2, 0.7 + 0.3 * Math.Sin(t * 9 * s + Math.Sin(t * 23 * s) * 2) * Math.Sin(t * 3.1 * s))));
            Add("Aurora", (t, x, c, c2, s, k, y) =>
            {
                double a = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x * 0.8 + t * s / 12));
                double b = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x * 1.7 - t * s / 9));
                return Scale(Mix(new Col(20, 255, 160), new Col(120, 80, 255), a), 0.35 + 0.65 * b);
            });
            Add("Ocean", (t, x, c, c2, s, k, y) => Mix(new Col(0, 40, 120), new Col(0, 200, 220), 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x * 2 - t * s / 5))));
            Add("Mochi pastels", (t, x, c, c2, s, k, y) =>
            {
                double pos = Mod(t * s / 4 + x * 2, Pastels.Length);
                int i = (int)pos;
                return Mix(Pastels[i], Pastels[(i + 1) % Pastels.Length], pos - i);
            });
            Add("Police", (t, x, c, c2, s, k, y) =>
            {
                bool side = x < 0.5;
                bool on = (int)(t * s * 4) % 2 == (side ? 0 : 1);
                return on ? (side ? new Col(255, 0, 0) : new Col(0, 40, 255)) : Black;
            });
            Add("Off", (t, x, c, c2, s, k, y) => Black);
            // NZXT CAM style
            Add("Fading", (t, x, c, c2, s, k, y) => Mix(c, c2, 0.5 - 0.5 * Math.Cos(2 * Math.PI * t * s / 6)));
            Add("Marquee", (t, x, c, c2, s, k, y) => Mod(Math.Floor(x * 16 - t * s * 2), 3) == 0 ? c : Black);
            Add("Covering marquee", (t, x, c, c2, s, k, y) =>
            {
                double p = Mod(t * s / 3, 2);
                Col a = p < 1 ? c : c2, b = p < 1 ? c2 : c;
                return x < Mod(p, 1) ? a : b;
            });
            Add("Alternating", (t, x, c, c2, s, k, y) => ((int)(x * 8) + (int)(t * s * 1.5)) % 2 == 0 ? c : c2);
            Add("Super rainbow", (t, x, c, c2, s, k, y) => Hsv(x * 3 - t * s / 2));
            Add("Rainbow pulse", (t, x, c, c2, s, k, y) =>
            {
                double p = t * s / 1.5;
                return Scale(Hsv((int)p * 0.17), Math.Max(0.0, 1 - Mod(p, 1) * 2.5));
            });
            Add("Tai chi", (t, x, c, c2, s, k, y) => Mix(c2, c, Clamp(Math.Sin(2 * Math.PI * (x - t * s / 4)) * 3 + 0.5)));
            Add("Water cooler", (t, x, c, c2, s, k, y) =>
                Mix(new Col(0, 90, 255), new Col(220, 240, 255), Math.Pow(Math.Max(0.0, Math.Sin(2 * Math.PI * (x * 3 - t * s / 2))), 8)));
            Add("Loading", (t, x, c, c2, s, k, y) => x <= Mod(t * s / 3, 1.15) ? c : Scale(c, 0.05));
            Add("Wings", (t, x, c, c2, s, k, y) =>
            {
                double e = Mod(t * s / 2, 1.3) - Math.Abs(x - 0.5) * 2;
                return e >= 0 ? Scale(c, Math.Max(0.0, 1 - e * 4)) : Black;
            });
            Add("Liquid temperature", (t, x, c, c2, s, k, y) => Sensor("liquid", 25, 40));
            // iCUE style
            Add("Color shift", (t, x, c, c2, s, k, y) =>
            {
                double p = Mod(t * s / 4, 1);
                if (p < 0.4) return c;
                if (p < 0.5) return Mix(c, c2, (p - 0.4) * 10);
                if (p < 0.9) return c2;
                return Mix(c2, c, (p - 0.9) * 10);
            });
            Add("Color pulse", (t, x, c, c2, s, k, y) =>
            {
                double p = Mod(t * s / 1.5, 2);
                return Scale(p < 1 ? c : c2, Math.Sin(Math.PI * Mod(p, 1)));
            });
            Add("Visor", (t, x, c, c2, s, k, y) =>
            {
                double pos = 0.5 - 0.5 * Math.Cos(2 * Math.PI * t * s / 3);
                return Mix(Scale(c2, 0.15), c, Math.Pow(Math.Max(0.0, 1 - Math.Abs(x - pos) * 5), 1.5));
            });
            Add("Rain", (t, x, c, c2, s, k, y) =>
            {
                int lane = (int)(x * 40);
                double p = Mod(t * s * (0.6 + 0.5 * Hash(lane)) + Hash(lane + 99), 1);
                return Mix(Scale(c2, 0.1), c, Math.Max(0.0, 1 - p * 4));
            });
            Add("Spiral rainbow", (t, x, c, c2, s, k, y) => Hsv(Mod(x * 5, 1) + t * s / 4));
            Add("Sequential", (t, x, c, c2, s, k, y) =>
            {
                double p = Mod(t * s / 3, 2);
                double fill = Math.Floor(Mod(p, 1) * 12) / 12;
                double pos = p < 1 ? x : 1 - x;
                return pos < fill ? (p < 1 ? c : c2) : (p < 1 ? c2 : c);
            });
            Add("Stack", (t, x, c, c2, s, k, y) =>
            {
                const int n = 10;
                double p = Mod(t * s / 6, 1) * n;
                int stacked = (int)p;
                double room = 1 - (double)stacked / n;
                if (x >= room) return c;
                double head = Mod(p, 1) * room;
                return Math.Abs(x - head) < 0.5 / n ? c : Scale(c2, 0.08);
            });
            Add("Strobing", (t, x, c, c2, s, k, y) =>
            {
                int q = (int)(t * s * 8);
                return q % 2 == 0 ? ((q / 2) % 2 == 0 ? c : c2) : Black;
            });
            Add("Temperature", (t, x, c, c2, s, k, y) => Sensor("gpu", 35, 80));
            // Logitech G HUB style: G HUB draws these in its own code, so these are Mochi RGB's versions of them.
            Add("Smooth star", (t, x, c, c2, s, k, y) =>
            {
                long seed = (long)(x * 991) * 104729;
                double phase = Mod(t * s * 0.25 + (seed % 997) / 997.0, 1);
                return Mix(Scale(c2, 0.12), c, Math.Pow(Math.Sin(Math.PI * phase), 3));
            });
            Add("Smooth wave", (t, x, c, c2, s, k, y) =>
            {
                double kk = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x - t * s / 8));
                return Mix(c, c2, kk * kk * (3 - 2 * kk));
            });
            Add("Pulsar point", (t, x, c, c2, s, k, y) =>
                Mix(Scale(c2, 0.1), c, Math.Max(0.0, 1 - Mod(t * s / 2 - Math.Abs(x - 0.5) * 2, 1) * 4)));
            Add("Neon", (t, x, c, c2, s, k, y) =>
            {
                double hue = new[] { 0.92, 0.78, 0.5 }[(int)Mod((int)(x * 6 + t * s / 3), 3)];
                return Scale(Hsv(hue, 0.9, 1), 0.85 + 0.15 * Math.Sin(t * 37 + x * 50));
            });
            Add("Outer space", (t, x, c, c2, s, k, y) =>
            {
                double neb = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (x * 0.7 + t * s / 20));
                var b = Mix(new Col(10, 0, 40), new Col(60, 20, 140), neb);
                var star = Starlight(t * 0.5, x, new Col(255, 255, 255), new Col(180, 200, 255), s);
                return new Col(Math.Max(b.R, star.R * 0.6), Math.Max(b.G, star.G * 0.6), Math.Max(b.B, star.B * 0.6));
            });
            Add("G tide", (t, x, c, c2, s, k, y) =>
            {
                double level = 0.5 + 0.45 * Math.Sin(2 * Math.PI * t * s / 6);
                return x < level + Math.Sin(2 * Math.PI * (x * 2 - t * s / 3)) * 0.06 ? c : Scale(c2, 0.25);
            });
            Add("G-3 series", (t, x, c, c2, s, k, y) =>
            {
                var bands = new[] { c, c2, Mix(c, c2, 0.5) };
                double p = Mod(x * 3 - t * s / 2, 3);
                return Mix(bands[(int)p], bands[((int)p + 1) % 3], p - (int)p);
            });
            Add("Remind me of", (t, x, c, c2, s, k, y) =>
            {
                double h, sat, v;
                ToHsv(Clamp(c.R / 255), Clamp(c.G / 255), Clamp(c.B / 255), out h, out sat, out v);
                return Hsv(h + 0.08 * Math.Sin(2 * Math.PI * (t * s / 10 + x)), Math.Max(0.4, sat), Math.Max(0.5, v));
            });
            // Effects that answer the PC.
            Add("Echo press", (t, x, c, c2, s, k, y) =>
            {
                int? usage = k.HasValue ? KbLayout.LogitechUsage(k.Value) : null;
                double age = Live.KeyAge(usage.HasValue || !k.HasValue ? usage : -1);
                return Mix(Scale(c2, 0.12), c, Math.Max(0.0, 1 - age * s / 1.6));
            });
            Add("Mouse reactive", (t, x, c, c2, s, k, y) => Scale(c, Math.Max(0.0, 1 - Live.MouseAge() * s / 1.6)));
            Add("Screen sampler", (t, x, c, c2, s, k, y) => Live.ScreenColour(x, k.HasValue ? y : 0.5));
            Add("Audio visualizer", (t, x, c, c2, s, k, y) =>
            {
                double level = Live.AudioLevel(x);
                if (!k.HasValue) return Scale(Mix(c2, c, level), 0.08 + 0.92 * level);   // a light on its own: brighter when louder
                return 1 - y <= level * 1.15 ? Mix(c2, c, 1 - y) : Black;                 // keyboards: bars rise from the bottom row
            });
            var ghub = Ghub.Available();
            foreach (var name in ghub)          // G HUB's own animations, when G HUB is installed on this PC
            {
                var n = name;
                Add(n, (t, x, c, c2, s, k, y) => { var v = Ghub.Get(n).Colour(t * s / SpeedScale, k, x, y); return new Col(v[0], v[1], v[2]); });
                Keyed.Add(n);
            }
            Groups["Mochi"] = L("Static", "Breathing", "Pulse", "Heartbeat", "Flash", "Spectrum cycle", "Rainbow wave",
                "Color wave", "Gradient", "Comet", "Starlight", "Fire", "Candle", "Aurora", "Ocean", "Mochi pastels", "Police", "Off");
            Groups["NZXT CAM"] = L("Fading", "Marquee", "Covering marquee", "Alternating", "Super rainbow", "Rainbow pulse",
                "Tai chi", "Water cooler", "Loading", "Wings", "Liquid temperature");
            Groups["iCUE"] = L("Color shift", "Color pulse", "Visor", "Rain", "Spiral rainbow", "Sequential", "Stack", "Strobing", "Temperature");
            foreach (var n in Names) if (n != "Static" && n != "Gradient" && n != "Off") Animated.Add(n);

            // G HUB's whole lighting list (its effect_prefabs.json): presets, animations and signature effects
            var g = new Dictionary<string, Vendor>
            {
                { "Fixed", new Vendor("Static", "Fixed", "Static") }, { "Breathing", new Vendor("Breathing", "Breathing") },
                { "Color cycle", new Vendor("Spectrum cycle", "Color cycle") }, { "Color wave", new Vendor("Rainbow wave", "Color wave") },
                { "Starlight", new Vendor("Starlight") }, { "Echo press", new Vendor("Echo press") },
                { "Screen sampler", new Vendor("Screen sampler") }, { "Audio visualizer", new Vendor("Audio visualizer") },
            };
            foreach (var n in ghub) g[n] = new Vendor(n);
            foreach (var n in new[] { "Smooth star", "Smooth wave", "Pulsar point", "G-3 series", "Remind me of", "Neon", "Outer space", "G tide" })
                g[n] = new Vendor(n);
            VendorFx["Logitech G HUB"] = g;
            VendorFx["Razer Synapse"] = new Dictionary<string, Vendor>
            {
                { "Static", new Vendor("Static", "Static") }, { "Breathing", new Vendor("Breathing", "Breathing") },
                { "Spectrum", new Vendor("Spectrum cycle", "Spectrum") }, { "Wave", new Vendor("Rainbow wave", "Wave") },
                { "Reactive", new Vendor("Mouse reactive", "Reactive") }, { "Starlight", new Vendor("Starlight", "Starlight") },
                { "Fire", new Vendor("Fire") }, { "Audio meter", new Vendor("Audio visualizer") },
                { "Ambient awareness", new Vendor("Screen sampler") },
            };
            VendorFx["ASUS Aura"] = new Dictionary<string, Vendor>
            {
                { "Static", new Vendor("Static", "Static") }, { "Breathing", new Vendor("Breathing", "Breathing") },
                { "Flashing", new Vendor("Flash", "Flashing") }, { "Spectrum cycle", new Vendor("Spectrum cycle", "Spectrum cycle") },
                { "Rainbow", new Vendor("Rainbow wave", "Rainbow") }, { "Spectrum breathing", new Vendor("Rainbow pulse", "Spectrum breathing") },
                { "Chase fade", new Vendor("Comet", "Chase fade") }, { "Spectrum chase fade", new Vendor("Super rainbow", "Spectrum chase fade") },
                { "Chase", new Vendor("Marquee", "Chase") }, { "Spectrum chase", new Vendor("Spiral rainbow", "Spectrum chase") },
                { "Spectrum wave", new Vendor("Rainbow wave", "Spectrum wave") },
                { "Chase rainbow pulse", new Vendor("Rainbow pulse", "Chase rainbow pulse") },
                { "Random flicker", new Vendor("Starlight", "Random flicker") },
            };
            VendorFx["PNY VelocityX"] = new Dictionary<string, Vendor>
            {
                { "Static", new Vendor("Static", "Static") }, { "Breath", new Vendor("Breathing", "Breath") },
                { "Cycle", new Vendor("Spectrum cycle", "Cycle") }, { "Flash", new Vendor("Flash", "Flash") },
            };
            VendorFx["HyperX NGENUITY"] = new Dictionary<string, Vendor>
            {
                { "Solid", new Vendor("Static") }, { "Breathing", new Vendor("Breathing") }, { "Cycle", new Vendor("Spectrum cycle") },
                { "Blink", new Vendor("Flash") },
            };
            VendorFx["SteelSeries GG"] = new Dictionary<string, Vendor>
            {
                { "Steady", new Vendor("Static") }, { "ColorShift", new Vendor("Color shift") }, { "Breathe", new Vendor("Breathing") },
            };
            foreach (var app in VendorFx)
            {
                foreach (var fx in app.Value)
                    VendorEffects[app.Key + ": " + fx.Key] = new VendorEffect { Eq = fx.Value.Eq, App = app.Key, Natives = fx.Value.Natives };
                if (!Groups.ContainsKey(app.Key)) Groups[app.Key] = app.Value.Keys.Select(n => app.Key + ": " + n).ToList();
            }
        }

        static List<string> L(params string[] names) { return names.ToList(); }

        public static string BrandApp(string deviceName)
        {
            foreach (var b in Brands) if ((deviceName ?? "").StartsWith(b.Key, StringComparison.Ordinal)) return b.Value;
            return null;
        }

        /// <summary>A brand effect ('Razer Synapse: Wave') -> the Mochi effect that draws it elsewhere.</summary>
        public static string Resolve(string effect)
        {
            VendorEffect v;
            return effect != null && VendorEffects.TryGetValue(effect, out v) ? v.Eq : effect;
        }

        public static bool Valid(string effect) { return effect != null && (All.ContainsKey(effect) || VendorEffects.ContainsKey(effect)); }
        public static bool Exists(string effect) { return effect != null && All.ContainsKey(effect); }

        /// <summary>Does this Mochi effect make sense on a device (or zone) with `leds` lights?</summary>
        public static bool Suits(string effect, int leds) { return !Fallback.ContainsKey(effect ?? "") || leds >= MinSpatialLeds; }
        /// <summary>The effect actually shown on a device with `leds` lights.</summary>
        public static string ForDevice(string effect, int leds) { return Suits(effect, leds) ? effect : Fallback[effect]; }

        /// <summary>Exact chip modes first, followed by app-defined effects implemented for its model.</summary>
        public static List<Dictionary<string, object>> DeviceCatalog(Light dev, IEnumerable<string> advertised)
        {
            var aliases = dev.Aliases ?? new Dictionary<string, string>();
            var ghub = new HashSet<string>(Ghub.Available());
            var catalog = new List<Dictionary<string, object>>();
            foreach (var key in advertised.Concat(aliases.Keys).Distinct())
            {
                string source = "controller", fallback = null;
                if (aliases.TryGetValue(key, out fallback)) source = ghub.Contains(fallback) ? "installed animation" : "software";
                catalog.Add(new Dictionary<string, object> { { "id", "native:" + key }, { "name", key }, { "source", source }, { "fallback", fallback } });
            }
            string app;
            if (SoftwareModels.TryGetValue(dev.Name, out app))
                foreach (var key in VendorFx[app].Keys)
                    catalog.Add(new Dictionary<string, object> { { "id", app + ": " + key }, { "name", key }, { "source", "software" } });
            if (NzxtModels.Contains(dev.Name))
            {
                var existing = new HashSet<string>(catalog.Select(e => (string)e["name"]));
                foreach (var key in Groups["NZXT CAM"].Concat(new[] { "Stack" }).Where(k => !existing.Contains(k)))
                    catalog.Add(new Dictionary<string, object> { { "id", key }, { "name", key }, { "source", "software" } });
            }
            if (dev.Name.StartsWith("Corsair RAM", StringComparison.Ordinal))
                foreach (var key in new[] { "Static" }.Concat(Groups["iCUE"]))
                    catalog.Add(new Dictionary<string, object> { { "id", key }, { "name", key }, { "source", "software" } });
            if (catalog.Count == 0)
                catalog.Add(new Dictionary<string, object> { { "id", "Static" }, { "name", "Static" }, { "source", "direct color" } });
            return catalog;
        }

        // ------------------------------------------------------------------------------------ rendering
        public const double GammaValue = 2.2;     // LEDs are linear; without this, pastels look almost white
        public const double SpeedScale = 1.6;      // "1.00x" plays at the tempo of the original NZXT / iCUE / Razer effects
        public const double LedSaturation = 1.3;   // tuned by eye on the dev PC: Mochi pink #FFB7C5 reads as pastel pink
        static readonly int[] Lut = Enumerable.Range(0, 256).Select(i => (int)Math.Round(255 * Math.Pow(i / 255.0, GammaValue))).ToArray();
        static readonly int[] ToScreen = Enumerable.Range(0, 256).Select(i => (int)Math.Round(255 * Math.Pow(i / 255.0, 1 / GammaValue))).ToArray();

        /// <summary>Push a color a little further from white; LEDs wash pastels out. White stays white.</summary>
        static Col LedColor(Col c)
        {
            double m = c.Max;
            return new Col(Math.Max(0.0, m - (m - c.R) * LedSaturation), Math.Max(0.0, m - (m - c.G) * LedSaturation),
                           Math.Max(0.0, m - (m - c.B) * LedSaturation));
        }

        /// <summary>One LED's color.
        /// gamma=true  for LEDs driven straight by PWM: the 2.2 curve applied here, then dimmed by scaling LED power (keeps the hue).
        /// gamma=false for devices whose own chip already applies a curve: the plain color, dimmed so that after their
        ///             curve the light power matches the gamma=true devices.</summary>
        public static Rgb Render(string name, double t, double x, Rgb color, Rgb color2, double speed, double brightness,
                                 bool gamma = true, int? key = null, double y = 0.5)
        {
            Fx fn;
            if (name == null || !All.TryGetValue(name, out fn)) fn = All["Static"];
            Col raw = fn(t, x, Col.Of(color), Col.Of(color2), speed * SpeedScale, key, y);
            var c = LedColor(raw);
            double k = Math.Max(0.0, Math.Min(1.0, brightness / 100));
            if (gamma)
            {
                // Correct hue/saturation with the 2.2 curve, but keep how bright the colour is (linearly): a dark
                // green like #064E3B stays a visible deep green instead of going black.
                double m = c.Max;
                if (m <= 0) return new Rgb(0, 0, 0);
                double level = m / 255 * k;
                Func<double, int> g = v => (int)Math.Round(Lut[Math.Max(0, Math.Min(255, (int)(v / m * 255)))] * level);
                return new Rgb(g(c.R), g(c.G), g(c.B));
            }
            double kk = Math.Pow(k, 1 / GammaValue);
            Func<double, int> f = v => (int)Math.Round(Math.Max(0, Math.Min(255, v)) * kk);
            return new Rgb(f(c.R), f(c.G), f(c.B));
        }

        /// <summary>An LED's colour as the screen should show it. Frames are LED power (PWM-driven lights get the 2.2
        /// curve), so they go back through the screen's curve; then the push away from white that LEDs need is undone.</summary>
        public static string ShownHex(Rgb c, bool gamma = true)
        {
            int[] v = gamma ? new[] { ToScreen[c.R], ToScreen[c.G], ToScreen[c.B] } : new int[] { c.R, c.G, c.B };
            int m = v.Max();
            if (m > 0) for (int i = 0; i < 3; i++) v[i] = (int)Math.Round(m - (m - v[i]) / LedSaturation);
            return string.Format("{0:X2}{1:X2}{2:X2}", v[0], v[1], v[2]);
        }

        // ----------------------------------------------------------------------------------- self-tests
        [SelfTest]
        public static void Rendering()
        {
            var pink = Rgb.Parse("#FFB7C5"); var blue = Rgb.Parse("#A7D8F0");
            Check.That(Names.Count >= 49 && Names.Take(3).SequenceEqual(new[] { "Static", "Breathing", "Pulse" }) && Exists("Temperature"),
                       "Effects: every effect is listed, in the window's order");
            var white = Render("Static", 0, 0, new Rgb(255, 255, 255), blue, 1, 100);
            Check.That(white.R == 255 && white.G == 255 && white.B == 255, "Effects: white stays white");
            var p = Render("Static", 0, 0, pink, blue, 1, 100);
            Check.That(p.R == 255 && p.G < 183 && p.B < 197 && p.G > 0, "Effects: pastels pushed away from white for LEDs");
            var half = Render("Static", 0, 0, new Rgb(255, 0, 0), blue, 1, 50);
            Check.That(half.R == 128 && half.G == 0, "Effects: gamma devices dim by LED power (keeps the hue)");
            var plain = Render("Static", 0, 0, new Rgb(255, 0, 0), blue, 1, 50, false);
            Check.That(plain.R == (int)Math.Round(255 * Math.Pow(0.5, 1 / 2.2)), "Effects: chip-curve devices get the plain colour, dimmed");
            Check.That(Render("Off", 1, 0.5, pink, blue, 1, 100).Equals(new Rgb(0, 0, 0)) && Render("Static", 0, 0, pink, blue, 1, 0).Equals(new Rgb(0, 0, 0)),
                       "Effects: Off and brightness 0 are dark");
            Check.That(Render("Breathing", 0, 0, pink, blue, 1, 100).Equals(new Rgb(0, 0, 0)), "Effects: Breathing starts dark");
            var red = Render("Spectrum cycle", 0, 0, pink, blue, 1, 100);
            Check.That(red.R == 255 && red.G == 0 && red.B == 0, "Effects: Spectrum cycle starts at red");
            Check.That(Render("Police", 0, 0.1, pink, blue, 1, 100).R == 255 && Render("Police", 0, 0.9, pink, blue, 1, 100).Equals(new Rgb(0, 0, 0)),
                       "Effects: Police flashes one side at a time");
            var w0 = Render("Rainbow wave", 0, 0, pink, blue, 1, 100); var w1 = Render("Rainbow wave", 0, 0.5, pink, blue, 1, 100);
            Check.That(!w0.Equals(w1), "Effects: waves differ along the lights");
            Check.That(Render("Marquee", 0.3, 0.2, pink, blue, 1, 100).Equals(Render("Marquee", 0.3, 0.2, pink, blue, 1, 100)), "Effects: deterministic");
            int drawn = 0;          // the effects that answer the PC start live feeds: left out here
            foreach (var n in Names.Where(n => !Keyed.Contains(n) && n != "Mouse reactive"))
                for (double t = 0; t < 20; t += 0.7) { Render(n, t, Mod(t * 0.37, 1), pink, blue, 1.3, 80); Render(n, t, 0.5, pink, blue, 0.1, 5, false); drawn++; }
            Check.That(drawn > 1000, "Effects: every effect draws at any time, speed and brightness");
            Check.That(Valid("Razer Synapse: Wave") && Resolve("Razer Synapse: Wave") == "Rainbow wave" && !Valid("native:Wave") && !Valid(""),
                       "Effects: brand effects resolve to Mochi effects");
            Check.That(BrandApp("Razer Basilisk V3") == "Razer Synapse" && BrandApp("Mystery") == null, "Effects: brand app by device name");
            Check.That(ForDevice("Rainbow wave", 3) == "Spectrum cycle" && ForDevice("Rainbow wave", 6) == "Rainbow wave" && ForDevice("Fire", 1) == "Fire",
                       "Effects: moving effects fall back on devices with few lights");
            Check.That(Groups.Keys.Take(3).SequenceEqual(new[] { "Mochi", "NZXT CAM", "iCUE" }) && Groups.ContainsKey("Razer Synapse")
                       && Groups["Razer Synapse"][0] == "Razer Synapse: Static", "Effects: groups, one per brand app");
            Check.That(ShownHex(new Rgb(255, 255, 255)) == "FFFFFF" && ShownHex(new Rgb(0, 0, 0)) == "000000"
                       && ShownHex(new Rgb(128, 128, 128)) == "BABABA" && ShownHex(new Rgb(128, 128, 128), false) == "808080",
                       "Effects: window colours undo the LED curve");
            var keys = Enumerable.Range(0, 50).ToList();
            var a = StarKeys(keys, 5, 2.0); var b = StarKeys(keys, 5, 2.1); var c3 = StarKeys(keys, 5, 9.0);
            Check.That(a.Count == 5 && a.SetEquals(b) && StarKeys(keys, 99, 0).Count == 50, "Effects: Starlight keys hold for a moment, never more than there are");
            Check.That(Mod(-0.25, 1) == 0.75 && Mod(5, 3) == 2, "Effects: Python-style modulo");
            Sensors["gpu"] = 80;
            var hot = Render("Temperature", 0, 0, pink, blue, 1, 100);
            Sensors["gpu"] = null;
            Check.That(hot.R > 200 && hot.B == 0 && Render("Temperature", 0, 0, pink, blue, 1, 100).R == Render("Temperature", 0, 0, pink, blue, 1, 100).G,
                       "Effects: Temperature is red when hot, grey without a reading");
        }
    }
}
