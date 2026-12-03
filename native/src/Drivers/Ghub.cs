// Logitech G HUB's own lighting animations (Verticool, Red White and Blue, Contrastic, Ocean Wave, Lightning...),
// read from G HUB's install on this PC and played key by key, the way G HUB plays them (ghub.py).
// Nothing of G HUB's is copied into Mochi: on a PC without G HUB these simply aren't offered, and nothing needs it.
// Provides Services "ghub" (GhubService: Available(), Colour(name, t, key, x, y), Effects()).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Mochi
{
    public static class Ghub
    {
        public static string Dir = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetEnvironmentVariable("ProgramFiles")
                                                ?? @"C:\Program Files", @"LGHUB\data\lighting\effects");
        static readonly Dictionary<string, string> LegacyFiles = new Dictionary<string, string>
        {
            { "Verticool", "verticool.json" }, { "Red white and blue", "redwhiteblue.json" }, { "Contrastic", "contrastic.json" },
            { "Ocean wave", "oceanwave.json" }, { "Lightning", "lightning.json" },
        };
        // shortcut: G HUB doesn't document the unit of a keyframe's "length"; 1/30 s gives its tempos (a Lightning
        // flash lasts 3 units = 0.1 s). If an animation plays visibly faster or slower than in G HUB, retune this.
        public const double Tick = 1.0 / 30;
        static readonly string[] Cosmetic = { "PERKEY_COSMETIC", "PERKEY_COSMETIC_2", "PERKEY_COSMETIC_3", "PERKEY_COSMETIC_4" };

        static readonly object gate = new object();
        static Dictionary<string, Animation> cache;          // name -> animation, read once

        static Dictionary<string, object> ReadJson(string path)
        {
            return Store.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        }

        /// <summary>Which definitions the installed G HUB build assigns to this device class.</summary>
        static List<Dictionary<string, object>> Prefabs(string deviceType)
        {
            try
            {
                var rows = J.List(ReadJson(Path.Combine(Path.GetDirectoryName(Dir), "effect_prefabs.json"))["list"]);
                return rows.OfType<Dictionary<string, object>>()
                           .Where(r => J.List(r.ContainsKey("deviceSupport") ? r["deviceSupport"] : null).Contains(deviceType)).ToList();
            }
            catch (Exception) { return new List<Dictionary<string, object>>(); }
        }

        static Dictionary<string, Animation> Load()
        {
            lock (gate)
            {
                if (cache != null) return cache;
                var records = Prefabs("KEYBOARD_RGB_PER_KEY");
                var knownCase = LegacyFiles.Keys.ToDictionary(k => k.ToLowerInvariant(), k => k);
                var candidates = records.Count == 0 ? new Dictionary<string, string>(LegacyFiles) : new Dictionary<string, string>();
                foreach (var row in records)
                {
                    var name = row.ContainsKey("name") ? row["name"] as string : null;
                    var file = row.ContainsKey("infoPath") ? row["infoPath"] as string : null;
                    if ((row.ContainsKey("type") ? row["type"] as string : null) == "KEYFRAME" && name != null && file != null)
                    {
                        string k;
                        candidates[knownCase.TryGetValue(name.ToLowerInvariant(), out k) ? k : name] = file;
                    }
                }
                var found = new Dictionary<string, Animation>();
                foreach (var c in candidates)
                {
                    if (c.Value.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || !c.Value.ToLowerInvariant().EndsWith(".json")) continue;
                    try { found[c.Key] = new Animation(ReadJson(Path.Combine(Dir, c.Value))); }
                    catch (Exception) { }      // a file this build can't read: that animation isn't offered
                }
                return cache = found;
            }
        }

        public static List<string> Available() { return Load().Keys.ToList(); }

        public static Animation Get(string name) { Animation a; return Load().TryGetValue(name, out a) ? a : null; }

        /// <summary>Every effect in G HUB's list for Logitech devices: G HUB's name -> the effect Mochi draws for it
        /// (effects.VENDOR["Logitech G HUB"], in its order).</summary>
        public static Dictionary<string, string> Effects()
        {
            var d = new Dictionary<string, string>
            {
                { "Fixed", "Static" }, { "Breathing", "Breathing" }, { "Color cycle", "Spectrum cycle" }, { "Color wave", "Rainbow wave" },
                { "Starlight", "Starlight" }, { "Echo press", "Echo press" }, { "Screen sampler", "Screen sampler" },
                { "Audio visualizer", "Audio visualizer" },
            };
            foreach (var n in Available()) d[n] = n;
            foreach (var n in new[] { "Smooth star", "Smooth wave", "Pulsar point", "G-3 series", "Remind me of", "Neon", "Outer space", "G tide" })
                d[n] = n;
            return d;
        }

        /// <summary>A Logitech per-key light id -> its slot|code in G HUB's animation data, or null.</summary>
        public static string SlotKey(int kid, Dictionary<string, double[]> colors)
        {
            var u = KbLayout.LogitechUsage(kid);
            if (u != null) return "PERKEY_KEYBOARD|" + u.Value;
            foreach (var slot in Cosmetic)                 // edge / underglow lights keep their ids in G HUB too
                if (colors.ContainsKey(slot + "|" + kid)) return slot + "|" + kid;
            return null;
        }

        public class Animation
        {
            class KeyFrame { public double Seconds; public Dictionary<string, double[]> Colors; public string Curve; }
            readonly List<KeyFrame> frames = new List<KeyFrame>();
            readonly List<int> order;
            readonly List<double> ends = new List<double>();
            public readonly double Total;
            readonly List<KeyValuePair<double[], string>> keys;
            readonly Dictionary<string, string> near = new Dictionary<string, string>();

            public Animation(Dictionary<string, object> json)
            {
                var info = J.Obj(json["keyframeInfo"]);
                double speed = J.Num(info.ContainsKey("speed") ? info["speed"] : null, 0);
                speed = (speed == 0 ? 100 : speed) / 100;
                if (speed <= 0) throw new FormatException("Invalid animation speed");
                var map = J.Obj(info["keyframeMap"]);
                foreach (var k in map.Keys.OrderBy(k => int.Parse(k)))
                {
                    var frame = J.Obj(map[k]);
                    var colors = new Dictionary<string, double[]>();
                    foreach (var slot in J.Obj(J.Obj(frame["lightingSlots"])["infoMap"]))
                    {
                        var perKey = J.Obj(J.Obj(slot.Value).ContainsKey("perKeyMap") ? J.Obj(slot.Value)["perKeyMap"] : null);
                        foreach (var code in J.Obj(perKey.ContainsKey("colorCodeMap") ? perKey["colorCodeMap"] : null))
                        {
                            var c = J.Obj(code.Value);
                            var rgb = Rgb.Parse(c.ContainsKey("hex") ? c["hex"] as string : "#000000");
                            colors[slot.Key + "|" + int.Parse(code.Key)] = new double[] { rgb.R, rgb.G, rgb.B };
                        }
                    }
                    int length = Math.Max(1, J.Int(frame.ContainsKey("length") ? frame["length"] : null, 1));
                    frames.Add(new KeyFrame { Seconds = length * Tick / speed, Colors = colors, Curve = frame.ContainsKey("curveType") ? frame["curveType"] as string : null });
                }
                int n = frames.Count;
                if (n == 0) throw new FormatException("Animation contains no keyframes");
                var direction = info.ContainsKey("direction") ? info["direction"] as string : "CYCLE";
                if (direction == "BOUNCE") order = Enumerable.Range(0, n).Concat(Enumerable.Range(1, Math.Max(0, n - 2)).Reverse()).ToList();
                else if (direction == "RANDOM" && n > 1)
                {
                    // shortcut: a repeatable order, never repeating a keyframe at once (not the same sequence as Python's random).
                    var rng = new Random(7);
                    order = new List<int> { 0 };
                    while (order.Count < 240) { int next = rng.Next(n); if (next != order[order.Count - 1]) order.Add(next); }
                }
                else order = Enumerable.Range(0, n).ToList();
                double total = 0;
                foreach (var i in order) { total += frames[i].Seconds; ends.Add(total); }
                Total = total;
                // Lights that aren't Logitech keys (other devices): the keyboard key nearest to their place
                var placed = frames[0].Colors.Keys.Where(k => k.StartsWith("PERKEY_KEYBOARD|"))
                                    .Select(k => new { k, u = int.Parse(k.Substring(k.IndexOf('|') + 1)) })
                                    .Where(x => KbLayout.Pos.ContainsKey(x.u)).Select(x => new KeyValuePair<double[], string>(KbLayout.Pos[x.u], x.k)).ToList();
                double w = placed.Count > 0 ? placed.Max(p => p.Key[0]) : 1, h = placed.Count > 0 ? placed.Max(p => p.Key[1]) : 1;
                if (w == 0) w = 1;
                if (h == 0) h = 1;
                keys = placed.Select(p => new KeyValuePair<double[], string>(new[] { p.Key[0] / w, p.Key[1] / h }, p.Value)).ToList();
            }

            string Nearest(double x, double y)
            {
                if (keys.Count == 0) return null;
                var cell = Math.Round(x, 2) + "," + Math.Round(y, 1);
                lock (near)
                {
                    string k;
                    if (!near.TryGetValue(cell, out k))
                        near[cell] = k = keys.OrderBy(p => Math.Pow(p.Key[0] - x, 2) + Math.Pow((p.Key[1] - y) * 0.4, 2)).First().Value;
                    return k;
                }
            }

            /// <summary>The colour of one light at time t (key: a Logitech key id, or null with its place x, y),
            /// interpolated with the installed keyframe's curve.</summary>
            public double[] Colour(double t, int? key, double x, double y)
            {
                double tt = ((t % Total) + Total) % Total;
                int i = ends.FindIndex(e => e > tt);
                if (i < 0) i = order.Count - 1;
                var f = frames[order[i]];
                double k = (tt - (ends[i] - f.Seconds)) / f.Seconds;
                var a = f.Colors; var b = frames[order[(i + 1) % order.Count]].Colors;
                if (f.Curve == "NONE") k = 0;
                else if (f.Curve == "INCIRC") k = 1 - Math.Sqrt(Math.Max(0, 1 - k * k));
                else if (f.Curve == "OUTINBACK")
                {
                    // Standard back easing. G HUB doesn't publish its exact curve coefficients.
                    const double c = 1.70158;
                    double q = 2 * k - 1;
                    k = k < .5 ? (q * q * ((c + 1) * q + c) + 1) / 2 : (1 + q * q * ((c + 1) * q - c)) / 2;
                }
                var slot = key.HasValue ? SlotKey(key.Value, a) : null;
                if (slot == null) slot = Nearest(x, y);
                double[] ca, cb;
                if (slot == null || !a.TryGetValue(slot, out ca)) ca = new double[3];
                if (slot == null || !b.TryGetValue(slot, out cb)) cb = ca;
                return new[] { ca[0] + (cb[0] - ca[0]) * k, ca[1] + (cb[1] - ca[1]) * k, ca[2] + (cb[2] - ca[2]) * k };
            }
        }

        [SelfTest]
        public static void Animations()
        {
            var json = Store.Json.Deserialize<Dictionary<string, object>>(@"{""keyframeInfo"": {""speed"": 100, ""direction"": ""BOUNCE"",
              ""keyframeMap"": {
                ""0"": {""length"": 3, ""lightingSlots"": {""infoMap"": {""PERKEY_KEYBOARD"": {""perKeyMap"": {""colorCodeMap"": {""4"": {""hex"": ""#000000""}}}}}}},
                ""1"": {""length"": 3, ""lightingSlots"": {""infoMap"": {""PERKEY_KEYBOARD"": {""perKeyMap"": {""colorCodeMap"": {""4"": {""hex"": ""#FF0000""}}}}}}},
                ""2"": {""length"": 3, ""curveType"": ""NONE"", ""lightingSlots"": {""infoMap"": {""PERKEY_KEYBOARD"": {""perKeyMap"": {""colorCodeMap"": {""4"": {""hex"": ""#00FF00""}}}}}}}}}}");
            var a = new Animation(json);
            Check.That(Math.Abs(a.Total - 0.4) < 1e-9, "G HUB: bounce plays 0,1,2,1 (4 keyframes of 0.1 s)");
            var mid = a.Colour(0.05, 0x01, 0, 0);
            Check.That(Math.Abs(mid[0] - 127.5) < 1e-6 && mid[1] == 0, "G HUB: key A blends between keyframes");
            Check.That(a.Colour(0.25, 0x01, 0, 0)[1] == 255, "G HUB: a NONE curve holds its colour");
            Check.That(a.Colour(0.05, null, 0.5, 0.5)[0] > 0, "G HUB: a light that isn't a key takes the nearest key's colour");
            Check.That(Effects()["Fixed"] == "Static" && Effects().ContainsKey("G tide"), "G HUB: the effect list (works without G HUB installed)");
        }
    }

    public class GhubService : IModule
    {
        public int Order { get { return 5; } }
        public void Start() { Services.Provide("ghub", this); }
        public void Stop() { }
        public List<string> Available() { return Ghub.Available(); }
        public Dictionary<string, string> Effects() { return Ghub.Effects(); }
        /// <summary>[r, g, b] (0..255, fractional) or null when that animation isn't installed.</summary>
        public double[] Colour(string name, double t, int? key, double x, double y)
        {
            var a = Ghub.Get(name);
            return a == null ? null : a.Colour(t, key, x, y);
        }
    }
}
