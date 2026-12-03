// Device settings beyond lighting (hwsettings.py): mouse sensitivity (DPI) stages, polling / report rate, the
// scroll wheel, keyboard brightness, headset sidetone and equalizer.
//
// Each setting is read from the device itself and every change is read back, so the window shows what the device
// reports, not what a slider says. A change's answer records how far it got:
//   sent -> acknowledged (the device answered OK) -> reported (the value it reports now) -> ok (it matches the request)
//
// Only commands checked against a published source AND read back from a real device are used:
//   Razer     Razer's HID protocol as documented by the OpenRazer project (a GET is its SET | 0x80, same layout)
//   Logitech  HID++ 2.0 features as Solaar uses them; a device gets a setting only if its own feature list has it
// Devices not listed here get no commands at all.
//
// Provides Services "hw" (HwService):
//   Describe(Light) -> List<Dictionary> settings (null: Mochi knows no settings for it)
//   Apply(Light, Dictionary<string,object> {id: value}) -> List of {id, requested, reported, sent, acknowledged, ok}
//   Change(Light, id, value, restore) -> one such result;  ProfileValues(settings list, values) -> validated values
//   Has(Light) -> bool;  Battery(Light) -> {percent, charging, full[, mv]} or null;  Hidpp(Light) -> the HID++ link or null
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace Mochi
{
    /// <summary>The device doesn't have this setting.</summary>
    public class Unsupported : IOException { public Unsupported(string m) : base(m) { } }

    public interface IHwProvider
    {
        List<Dictionary<string, object>> Describe();
        /// <summary>Write one setting and read it back: (requested, reported).</summary>
        object[] Write(string sid, object value);
        object[] Restore(string sid, object value);
    }

    public static class HwSettings
    {
        static int Signed(byte b) { return b > 127 ? b - 256 : b; }

        public static int Int(object v, int lo, int hi, string what)
        {
            int n;
            if (v is bool || v == null) throw new BadRequest(what + " must be a whole number");
            if (v is string) { if (!int.TryParse(((string)v).Trim(), out n)) throw new BadRequest(what + " must be a whole number"); }
            else
            {
                double d;
                try { d = Convert.ToDouble(v); } catch (Exception) { throw new BadRequest(what + " must be a whole number"); }
                if (d != Math.Floor(d) || double.IsInfinity(d) || Math.Abs(d) > int.MaxValue) throw new BadRequest(what + " must be a whole number");
                n = (int)d;
            }
            if (n < lo || n > hi) throw new BadRequest(string.Format("{0} must be between {1} and {2}", what, lo, hi));
            return n;
        }

        public static Dictionary<string, object> DpiStages(object value, int lo, int hi, int step, int maximum)
        {
            var dict = value as IDictionary<string, object>;
            var stages = dict != null && dict.ContainsKey("stages") && !(dict["stages"] is string) ? dict["stages"] as IEnumerable : null;
            var list = stages == null ? null : stages.Cast<object>().ToList();
            if (list == null || list.Count < 1 || list.Count > maximum)
                throw new BadRequest(string.Format("Between 1 and {0} DPI stages are required", maximum));
            var clean = new List<int[]>();
            foreach (var stage in list)
            {
                var pair = stage is IEnumerable && !(stage is string) ? ((IEnumerable)stage).Cast<object>().ToList() : null;
                object ox = stage, oy = stage;
                if (pair != null && pair.Count == 2) { ox = pair[0]; oy = pair[1]; }
                else if (pair != null) throw new BadRequest("DPI must be a whole number");
                int x = Int(ox, lo, hi, "DPI"), y = Int(oy, lo, hi, "DPI");
                if ((x - lo) % step != 0 || (y - lo) % step != 0) throw new BadRequest("DPI goes in steps of " + step);
                clean.Add(new[] { x, y });
            }
            return new Dictionary<string, object>
            {
                { "active", Int(dict.ContainsKey("active") ? dict["active"] : 1, 1, clean.Count, "The active stage") }, { "stages", clean },
            };
        }

        static Dictionary<string, object> Obj(object v) { return v as Dictionary<string, object> ?? new Dictionary<string, object>(); }

        /// <summary>Validate imported or saved values against the current device's advertised controls before writing.</summary>
        public static Dictionary<string, object> ProfileValues(Dictionary<string, Dictionary<string, object>> settings, IDictionary<string, object> values)
        {
            if (values == null || values.Count == 0) throw new BadRequest("Choose at least one setting");
            var clean = new Dictionary<string, object>();
            foreach (var kv in values)
            {
                Dictionary<string, object> x;
                if (!settings.TryGetValue(kv.Key, out x)) x = new Dictionary<string, object>();
                var kind = x.ContainsKey("type") ? x["type"] as string : null;
                var label = x.ContainsKey("label") ? (string)x["label"] : kv.Key;
                object value = kv.Value;
                var asList = value is IEnumerable && !(value is string) && !(value is IDictionary) ? ((IEnumerable)value).Cast<object>().ToList() : null;
                if (kind == "stages")
                    value = DpiStages(value, J.Int(x["min"]), J.Int(x["max"]), J.Int(x["step"]), J.Int(x["max_stages"]));
                else if (kind == "bands" && asList != null && asList.Count == J.List(x["freqs"]).Count)
                    value = asList.Select(g => Int(g, J.Int(x["min"]), J.Int(x["max"]), label)).ToList();
                else if (kind == "range")
                {
                    int v = Int(value, J.Int(x["min"]), J.Int(x["max"]), label);
                    if ((v - J.Int(x["min"])) % J.Int(x.ContainsKey("step") ? x["step"] : 1, 1) != 0) throw new BadRequest(label + " has an unsupported increment");
                    value = v;
                }
                else if (kind == "choice" && (value is int || value is long) && J.List(x["choices"]).Any(c => J.Int(J.List(c)[0]) == Convert.ToInt32(value)))
                    value = Convert.ToInt32(value);
                else if (kind != "toggle" || !(value is bool))
                    throw new BadRequest("Unsupported setting or value: " + label);
                clean[kv.Key] = value;
            }
            return clean;
        }

        /// <summary>Same value, compared the way JSON sees it (lists of numbers, nested objects).</summary>
        public static bool Same(object a, object b) { return Store.Json.Serialize(a) == Store.Json.Serialize(b); }

        static readonly ConditionalWeakTable<Light, IHwProvider> providers = new ConditionalWeakTable<Light, IHwProvider>();
        static readonly IHwProvider none = new NoProvider();
        class NoProvider : IHwProvider
        {
            public List<Dictionary<string, object>> Describe() { return null; }
            public object[] Write(string s, object v) { return null; }
            public object[] Restore(string s, object v) { return null; }
        }

        /// <summary>The settings provider for a light, or null when Mochi knows no safe commands for it.</summary>
        public static IHwProvider Provider(Light dev)
        {
            if (dev == null) return null;
            var p = providers.GetValue(dev, d =>
            {
                var razer = d as Razer;
                if (razer != null && RazerMouse.Models.ContainsKey(d.Name)) return new RazerMouse(razer);
                var kb = d as G715;
                if (kb != null) return new LogitechHw(() => kb.Routes.Select(r => r.D).ToList(), d.Name, d.Kind);
                var z = d as LogitechZoneLight;
                if (z != null) return new LogitechHw(() => new List<Hidpp> { z.Hidpp }, d.Name, d.Kind);
                return none;
            });
            return p == none ? null : p;
        }

        /// <summary>Write one setting and read it back -> {id, requested, reported, sent, acknowledged, ok}.</summary>
        public static Dictionary<string, object> Change(IHwProvider p, string sid, object value, bool restore)
        {
            var r = restore ? p.Restore(sid, value) : p.Write(sid, value);
            return new Dictionary<string, object>
            {
                { "id", sid }, { "requested", r[0] }, { "reported", r[1] }, { "sent", true }, { "acknowledged", true }, { "ok", Same(r[0], r[1]) },
            };
        }

        [SelfTest]
        public static void Validation()
        {
            var st = DpiStages(Store.Json.Deserialize<Dictionary<string, object>>("{\"active\":2,\"stages\":[800,[1600,1650]]}"), 100, 26000, 50, 5);
            Check.That(Same(st, new Dictionary<string, object> { { "active", 2 }, { "stages", new[] { new[] { 800, 800 }, new[] { 1600, 1650 } } } }),
                       "Hardware settings: DPI stages (one value or x/y)");
            Func<Action, bool> refused = a => { try { a(); return false; } catch (BadRequest) { return true; } };
            Check.That(refused(() => DpiStages(Store.Json.Deserialize<Dictionary<string, object>>("{\"stages\":[825]}"), 100, 26000, 50, 5))
                       && refused(() => DpiStages(Store.Json.Deserialize<Dictionary<string, object>>("{\"stages\":[]}"), 100, 26000, 50, 5))
                       && refused(() => DpiStages(Store.Json.Deserialize<Dictionary<string, object>>("{\"active\":3,\"stages\":[800]}"), 100, 26000, 50, 5))
                       && refused(() => Int(true, 0, 10, "x")) && refused(() => Int(1.5m, 0, 10, "x")) && Int(4.0, 0, 10, "x") == 4 && Int("7", 0, 10, "x") == 7,
                       "Hardware settings: bad DPI and numbers are refused");
            var settings = new Dictionary<string, Dictionary<string, object>>
            {
                { "rate", new Dictionary<string, object> { { "type", "choice" }, { "label", "Polling rate" }, { "choices", new[] { new object[] { 125, "125 Hz" }, new object[] { 1000, "1000 Hz" } } } } },
                { "sidetone", new Dictionary<string, object> { { "type", "range" }, { "label", "Sidetone" }, { "min", 0 }, { "max", 100 }, { "step", 1 } } },
                { "eq", new Dictionary<string, object> { { "type", "bands" }, { "label", "Equalizer" }, { "min", -12 }, { "max", 12 }, { "freqs", new[] { 32, 64 } } } },
                { "scroll_free", new Dictionary<string, object> { { "type", "toggle" }, { "label", "Free-spin" } } },
            };
            var ok = ProfileValues(settings, Store.Json.Deserialize<Dictionary<string, object>>("{\"rate\":1000,\"sidetone\":40,\"eq\":[-3,5],\"scroll_free\":true}"));
            Check.That(Same(ok["eq"], new[] { -3, 5 }) && (int)ok["rate"] == 1000 && (bool)ok["scroll_free"], "Hardware settings: profile values pass");
            Check.That(refused(() => ProfileValues(settings, Store.Json.Deserialize<Dictionary<string, object>>("{\"rate\":500}")))
                       && refused(() => ProfileValues(settings, Store.Json.Deserialize<Dictionary<string, object>>("{\"eq\":[1]}")))
                       && refused(() => ProfileValues(settings, Store.Json.Deserialize<Dictionary<string, object>>("{\"scroll_free\":1}")))
                       && refused(() => ProfileValues(settings, Store.Json.Deserialize<Dictionary<string, object>>("{\"dpi\":1}"))),
                       "Hardware settings: profile values outside the device's controls are refused");
        }
    }

    /// <summary>Razer mice. Sensitivity, its stages and the scroll wheel are saved in the mouse (Razer's 'VARSTORE').</summary>
    public class RazerMouse : IHwProvider
    {
        public class Spec { public int DpiMin, DpiMax, Stages; public int[] Rates; public bool Scroll; }
        // exact model -> what it has (Razer's spec sheet; OpenRazer's per-model table)
        public static readonly Dictionary<string, Spec> Models = new Dictionary<string, Spec>
        {
            { "Razer Basilisk V3", new Spec { DpiMin = 100, DpiMax = 26000, Rates = new[] { 125, 500, 1000 }, Stages = 5, Scroll = true } },
        };
        static readonly Dictionary<int, byte> Rates = new Dictionary<int, byte> { { 1000, 0x01 }, { 500, 0x02 }, { 125, 0x08 } };
        const byte VarStore = 0x01;
        const int DpiStep = 50;
        static readonly Dictionary<string, byte> ScrollIds = new Dictionary<string, byte>   // SET ids; GET = id | 0x80
        {
            { "scroll_free", 0x14 }, { "scroll_accel", 0x16 }, { "smart_reel", 0x17 },
        };

        readonly Razer a;
        readonly Spec m;
        public RazerMouse(Razer razer) { a = razer; m = Models[razer.Name]; }

        /// <summary>One command. The reply must echo it (the lighting thread shares the interface); busy -> ask again.</summary>
        byte[] Cmd(byte cls, byte cmd, byte size, params byte[] args)
        {
            lock (a.Lock)
            {
                for (int i = 0; i < 6; i++)
                {
                    Thread.Sleep(2);
                    if (!a.Dev.SetFeature(Razer.Report(a.Transaction, cls, cmd, size, args))) throw new IOException(a.Name + ": not connected");
                    Thread.Sleep(6);
                    var rep = a.Dev.GetFeature(0);
                    if (rep.Length >= 9 + size && rep[7] == cls && rep[8] == cmd)
                    {
                        if (rep[1] == 0x02) return rep.Skip(9).Take(size).ToArray();
                        if (rep[1] == 0x05) throw new Unsupported(a.Name + " doesn't have this setting");
                        if (rep[1] == 0x03 || rep[1] == 0x04) throw new IOException(string.Format("{0} refused the change (status 0x{1:x2})", a.Name, rep[1]));
                    }
                    Thread.Sleep(20);
                }
            }
            throw new IOException(a.Name + ": no answer");
        }

        int[] Dpi() { var d = Cmd(0x04, 0x85, 0x07, VarStore); return new[] { d[1] << 8 | d[2], d[3] << 8 | d[4] }; }

        /// <summary>The DPI stages reply: active stage, then 7 bytes a stage (number, x, y, 2 spare).</summary>
        public static Tuple<int, List<int[]>> ParseStages(byte[] d, int maximum)
        {
            int n = Math.Min(d[2], maximum);
            var stages = Enumerable.Range(0, n).Select(k => new[] { d[4 + 7 * k] << 8 | d[5 + 7 * k], d[6 + 7 * k] << 8 | d[7 + 7 * k] }).ToList();
            return Tuple.Create((int)d[1], stages);
        }

        public static byte[] StagesArgs(int active, List<int[]> stages)
        {
            var args = new List<byte> { VarStore, (byte)active, (byte)stages.Count };
            for (int k = 0; k < stages.Count; k++)
            {
                int x = stages[k][0], y = stages[k][1];
                args.AddRange(new[] { (byte)(k + 1), (byte)(x >> 8), (byte)(x & 0xFF), (byte)(y >> 8), (byte)(y & 0xFF), (byte)0, (byte)0 });
            }
            return args.ToArray();
        }

        Dictionary<string, object> ReadDpi()
        {
            var s = ParseStages(Cmd(0x04, 0x86, 0x26, VarStore), m.Stages);
            if (s.Item1 < 1 || s.Item1 > s.Item2.Count) throw new IOException("The mouse did not report a valid active DPI stage");
            return new Dictionary<string, object> { { "active", s.Item1 }, { "stages", s.Item2 }, { "now", Dpi() } };
        }

        Dictionary<string, object> ApplyDpi(Dictionary<string, object> config)
        {
            var stages = ((IEnumerable)config["stages"]).Cast<object>().Select(o => ((IEnumerable)o).Cast<object>().Select(J.Int).ToArray()).ToList();
            Cmd(0x04, 0x06, 0x26, StagesArgs(J.Int(config["active"]), stages));
            var now = ((IEnumerable)config["now"]).Cast<object>().Select(J.Int).ToArray();
            int x = now[0], y = now[1];
            Cmd(0x04, 0x05, 0x07, VarStore, (byte)(x >> 8), (byte)(x & 0xFF), (byte)(y >> 8), (byte)(y & 0xFF), 0, 0);
            return ReadDpi();
        }

        public object[] Restore(string sid, object value)
        {
            if (sid != "stages") return Write(sid, value);
            // A temporary hardware DPI can differ from the configured active stage.
            var cfg = value as Dictionary<string, object>;
            if (cfg == null || !cfg.ContainsKey("now")) throw new BadRequest("The saved sensitivity can't be put back");
            return new object[] { value, ApplyDpi(cfg) };
        }

        int? Rate()
        {
            var code = Cmd(0x00, 0x85, 0x01)[0];
            foreach (var r in Rates) if (r.Value == code) return r.Key;
            return null;
        }

        bool Flag(string sid) { return Cmd(0x02, (byte)(ScrollIds[sid] | 0x80), 0x02, VarStore)[1] != 0; }

        public List<Dictionary<string, object>> Describe()
        {
            var out_ = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "id", "stages" }, { "type", "stages" }, { "label", "Sensitivity (DPI)" }, { "min", m.DpiMin },
                    { "max", m.DpiMax }, { "step", DpiStep }, { "max_stages", m.Stages }, { "saved", "device" }, { "confirm", true },
                    { "value", ReadDpi() }, { "note", "The DPI button behind the wheel steps through these stages." } },
                new Dictionary<string, object> { { "id", "rate" }, { "type", "choice" }, { "label", "Polling rate" }, { "value", Rate() },
                    { "saved", "mochi" }, { "choices", m.Rates.OrderBy(h => h).Select(h => new object[] { h, h + " Hz" }).ToList() } },
            };
            if (m.Scroll)
            {
                out_.Add(new Dictionary<string, object> { { "id", "scroll_free" }, { "type", "toggle" }, { "label", "Free-spin scroll wheel" },
                    { "saved", "device" }, { "value", Flag("scroll_free") }, { "note", "Off: the wheel clicks as it turns." } });
                out_.Add(new Dictionary<string, object> { { "id", "smart_reel" }, { "type", "toggle" }, { "label", "Smart-reel" },
                    { "saved", "device" }, { "value", Flag("smart_reel") }, { "note", "Switches to free-spin by itself when you flick the wheel." } });
                out_.Add(new Dictionary<string, object> { { "id", "scroll_accel" }, { "type", "toggle" }, { "label", "Scroll acceleration" },
                    { "saved", "device" }, { "value", Flag("scroll_accel") }, { "note", "Fast turns scroll further." } });
            }
            var fw = Cmd(0x00, 0x81, 0x02);
            out_.Add(new Dictionary<string, object> { { "id", "firmware" }, { "type", "info" }, { "label", "Firmware" }, { "value", fw[0] + "." + fw[1] } });
            return out_;
        }

        public object[] Write(string sid, object value)
        {
            if (sid == "stages")
            {
                var want = HwSettings.DpiStages(value, m.DpiMin, m.DpiMax, DpiStep, m.Stages);
                want["now"] = ((List<int[]>)want["stages"])[(int)want["active"] - 1];
                var before = ReadDpi();
                if (HwSettings.Same(want, before)) return new object[] { want, before };
                Dictionary<string, object> after;
                try
                {
                    after = ApplyDpi(want);
                    if (!HwSettings.Same(after, want)) throw new IOException("The mouse reported different DPI settings");
                }
                catch (IOException error)
                {
                    bool restored;
                    try { restored = HwSettings.Same(ApplyDpi(before), before); } catch (IOException) { restored = false; }
                    throw new IOException(error.Message + ". " + (restored ? "Previous DPI restored." : "Could not verify that previous DPI was restored."), error);
                }
                return new object[] { want, after };
            }
            if (sid == "rate")
            {
                int hz = HwSettings.Int(value, 0, 100000, "Polling rate");
                if (!m.Rates.Contains(hz)) throw new BadRequest("The " + a.Name + " runs at " + string.Join(", ", m.Rates.Select(r => r + " Hz")));
                Cmd(0x00, 0x05, 0x01, Rates[hz]);
                return new object[] { hz, Rate() };
            }
            if (ScrollIds.ContainsKey(sid) && m.Scroll)
            {
                if (!(value is bool)) throw new BadRequest("Scroll settings must be on or off");
                bool on = (bool)value;
                Cmd(0x02, ScrollIds[sid], 0x02, VarStore, (byte)(on ? 1 : 0));
                return new object[] { on, Flag(sid) };
            }
            throw new Unsupported("The " + a.Name + " has no '" + sid + "' setting");
        }

        [SelfTest]
        public static void Stages()
        {
            var d = new byte[0x26];
            d[1] = 2; d[2] = 2;
            d[3] = 1; d[4] = 0x03; d[5] = 0x20; d[6] = 0x03; d[7] = 0x20;      // stage 1: 800 x 800
            d[10] = 2; d[11] = 0x06; d[12] = 0x40; d[13] = 0x06; d[14] = 0x72; // stage 2: 1600 x 1650
            var s = ParseStages(d, 5);
            Check.That(s.Item1 == 2 && s.Item2.Count == 2 && s.Item2[0][0] == 800 && s.Item2[1][1] == 1650, "Razer DPI: stages reply parsed");
            var args = StagesArgs(2, s.Item2);
            Check.That(args.Length == 17 && args[0] == 1 && args[1] == 2 && args[2] == 2 && args[3] == 1 && args[4] == 0x03 && args[10] == 2
                       && args.Skip(3).Take(14).SequenceEqual(d.Skip(3).Take(14)), "Razer DPI: stages written in the layout they are read");
        }
    }

    /// <summary>Logitech HID++ 2.0 devices: each setting only when the device's own feature list has its feature.</summary>
    public class LogitechHw : IHwProvider
    {
        const int ReportRate = 0x8060, Brightness = 0x8040, Sidetone = 0x8300, Equalizer = 0x8310, Firmware = 0x0003;
        readonly Func<List<Hidpp>> links;
        readonly string name, kind;
        Hidpp d, failed;
        readonly Dictionary<int, int?> idx = new Dictionary<int, int?>();

        public LogitechHw(Func<List<Hidpp>> links, string name, string kind) { this.links = links; this.name = name; this.kind = kind; }

        /// <summary>The first route that answers (a keyboard may be on its cable and on the receiver).</summary>
        Hidpp Link()
        {
            var all = links().Where(l => l != null).ToList();
            if (d != null && all.Contains(d)) return d;
            Exception last = null;
            d = null;
            idx.Clear();
            foreach (var link in all.OrderBy(l => l == failed ? 1 : 0))
            {
                try { link.FeatureIndex(0x0001); d = link; failed = null; return link; }
                catch (IOException e) { last = e; }
            }
            throw last ?? new IOException(name + ": not connected");
        }

        int? F(int page)
        {
            var link = Link();
            if (!idx.ContainsKey(page))
            {
                try { idx[page] = link.FeatureIndex(page); }           // null: the device hasn't got it
                catch (IOException) { failed = link; d = null; throw; }
            }
            return idx[page];
        }

        byte[] Req(int page, int fn, params byte[] args)
        {
            var i = F(page);
            if (i == null) throw new Unsupported("The " + name + " has no such setting");
            try { return d.Request(i.Value, fn, args); }
            catch (IOException) { failed = d; d = null; throw; }
        }

        /// <summary>The equalizer's band count, gain range and band frequencies.</summary>
        Tuple<int, int, int, List<int>> Eq()
        {
            var info = Req(Equalizer, 0);
            int count = info[0], rng = info[1];
            int lo = Signed(info[3]) != 0 ? Signed(info[3]) : -rng, hi = Signed(info[4]) != 0 ? Signed(info[4]) : rng;
            var freqs = new List<int>();
            for (int g = 0; g < (count + 6) / 7; g++)
            {
                var r = Req(Equalizer, 1, (byte)(g * 7));
                for (int b = 0; b < 7; b++) if (g * 7 + b < count) freqs.Add(r[2 * b + 1] << 8 | r[2 * b + 2]);
            }
            return Tuple.Create(count, lo, hi, freqs);
        }

        static int Signed(byte b) { return b > 127 ? b - 256 : b; }

        List<int> Gains(int count) { return Req(Equalizer, 2, 0x00).Take(count).Select(Signed).ToList(); }

        public List<Dictionary<string, object>> Describe()
        {
            var out_ = new List<Dictionary<string, object>>();
            if (F(ReportRate) != null)
            {
                int mask = Req(ReportRate, 0)[0];
                var rates = Enumerable.Range(1, 8).Where(ms => (mask >> (ms - 1) & 1) != 0).OrderByDescending(ms => ms);
                out_.Add(new Dictionary<string, object> { { "id", "report_rate" }, { "type", "choice" }, { "label", "Report rate" }, { "saved", "mochi" },
                    { "value", (int)Req(ReportRate, 1)[0] }, { "choices", rates.Select(ms => new object[] { ms, (int)Math.Round(1000.0 / ms) + " Hz" }).ToList() } });
            }
            if (F(Brightness) != null)
            {
                var info = Req(Brightness, 0);
                int hi = info[0] << 8 | info[1], lo = info[4] << 8 | info[5];
                var r = Req(Brightness, 1);
                out_.Add(new Dictionary<string, object> { { "id", "hw_brightness" }, { "type", "range" },
                    { "label", (kind.Length > 0 ? char.ToUpper(kind[0]) + kind.Substring(1).ToLowerInvariant() : kind) + "'s own brightness" },
                    { "min", lo }, { "max", hi }, { "step", 1 }, { "unit", hi == 100 ? "%" : "" }, { "saved", "device" }, { "value", r[0] << 8 | r[1] },
                    { "note", "The same setting as its brightness key. Mochi RGB's brightness works on top of it." } });
            }
            if (F(Sidetone) != null)
                out_.Add(new Dictionary<string, object> { { "id", "sidetone" }, { "type", "range" }, { "label", "Sidetone (hear your own voice)" },
                    { "min", 0 }, { "max", 100 }, { "step", 1 }, { "unit", "%" }, { "saved", "mochi" }, { "value", (int)Req(Sidetone, 0)[0] } });
            if (F(Equalizer) != null)
            {
                var eq = Eq();
                out_.Add(new Dictionary<string, object> { { "id", "eq" }, { "type", "bands" }, { "label", "Equalizer" }, { "freqs", eq.Item4 },
                    { "min", eq.Item2 }, { "max", eq.Item3 }, { "step", 1 }, { "unit", "dB" }, { "saved", "mochi" }, { "value", Gains(eq.Item1) } });
            }
            Dictionary<string, object> b;
            try { b = Link().Battery(); } catch (IOException) { b = null; }
            if (b != null)
                out_.Add(new Dictionary<string, object> { { "id", "battery" }, { "type", "info" }, { "label", "Battery" },
                    { "value", b["percent"] + "%" + ((bool)b["charging"] ? " · charging" : "") } });
            if (F(Firmware) != null)
            {
                int n = Req(Firmware, 0)[0];
                for (int e = 0; e < n; e++)
                {
                    var r = Req(Firmware, 1, (byte)e);
                    if ((r[0] & 0x0F) == 0)            // the main firmware (not the bootloader / radio)
                    {
                        var fw = Encoding.UTF8.GetString(r, 1, 3).Trim('\0', ' ');
                        out_.Add(new Dictionary<string, object> { { "id", "firmware" }, { "type", "info" }, { "label", "Firmware" },
                            { "value", string.Format("{0} {1:X2}.{2:X2} build {3:X4}", fw, r[4], r[5], r[6] << 8 | r[7]).Trim() } });
                        break;
                    }
                }
            }
            return out_;
        }

        public object[] Restore(string sid, object value) { return Write(sid, value); }

        public object[] Write(string sid, object value)
        {
            if (sid == "report_rate")
            {
                int mask = Req(ReportRate, 0)[0];
                int ms = HwSettings.Int(value, 1, 8, "Report rate");
                if ((mask >> (ms - 1) & 1) == 0) throw new BadRequest("The " + name + " can't report every " + ms + " ms");
                Req(ReportRate, 2, (byte)ms);
                return new object[] { ms, (int)Req(ReportRate, 1)[0] };
            }
            if (sid == "hw_brightness")
            {
                var info = Req(Brightness, 0);
                int v = HwSettings.Int(value, info[4] << 8 | info[5], info[0] << 8 | info[1], "Brightness");
                Req(Brightness, 2, (byte)(v >> 8), (byte)(v & 0xFF));
                var r = Req(Brightness, 1);
                return new object[] { v, r[0] << 8 | r[1] };
            }
            if (sid == "sidetone")
            {
                int v = HwSettings.Int(value, 0, 100, "Sidetone");
                Req(Sidetone, 1, (byte)v);
                return new object[] { v, (int)Req(Sidetone, 0)[0] };
            }
            if (sid == "eq")
            {
                var eq = Eq();
                var list = value is IEnumerable && !(value is string) && !(value is IDictionary) ? ((IEnumerable)value).Cast<object>().ToList() : null;
                if (list == null || list.Count != eq.Item1) throw new BadRequest("The equalizer has " + eq.Item1 + " bands");
                var gains = list.Select(g => HwSettings.Int(g, eq.Item2, eq.Item3, "A band")).ToList();
                Req(Equalizer, 3, new byte[] { 0x02 }.Concat(gains.Select(g => (byte)(g & 0xFF))).ToArray());
                return new object[] { gains, Gains(eq.Item1) };
            }
            throw new Unsupported("The " + name + " has no '" + sid + "' setting");
        }
    }

    public class HwService : IModule
    {
        public int Order { get { return 5; } }
        public void Start() { Services.Provide("hw", this); }
        public void Stop() { }

        public bool Has(Light dev) { return HwSettings.Provider(dev) != null; }

        /// <summary>The device's settings as it reports them now, or null when Mochi has none for it.</summary>
        public object Describe(Light dev)
        {
            var p = HwSettings.Provider(dev);
            if (p == null) return null;
            lock (dev.Lock) return p.Describe();
        }

        public object Change(Light dev, string sid, object value, bool restore)
        {
            var p = HwSettings.Provider(dev);
            if (p == null) throw new BadRequest("Mochi RGB has no settings for " + (dev == null ? "this device" : dev.Name));
            lock (dev.Lock) return HwSettings.Change(p, sid, value, restore);
        }

        /// <summary>Write several settings, each read back.</summary>
        public object Apply(Light dev, Dictionary<string, object> values)
        {
            var p = HwSettings.Provider(dev);
            if (p == null) throw new BadRequest("Mochi RGB has no settings for " + (dev == null ? "this device" : dev.Name));
            lock (dev.Lock) return values.Select(kv => HwSettings.Change(p, kv.Key, kv.Value, false)).ToList();
        }

        /// <summary>Validate saved / imported profile values against Describe's list.</summary>
        public object ProfileValues(object settings, Dictionary<string, object> values)
        {
            var byId = J.List(settings).OfType<Dictionary<string, object>>().ToDictionary(x => (string)x["id"], x => x);
            return HwSettings.ProfileValues(byId, values);
        }

        /// <summary>The Logitech HID++ link behind a light (battery checks, "is it wireless"), or null.</summary>
        public Hidpp Hidpp(Light dev)
        {
            var kb = dev as G715;
            if (kb != null) return kb.Hidpp;
            var z = dev as LogitechZoneLight;
            return z != null ? z.Hidpp : null;
        }

        public object Battery(Light dev)
        {
            var link = Hidpp(dev);
            return link == null ? null : link.Battery();
        }

        public object Caps(string name) { return Capabilities.ForDevice(name); }
    }
}
