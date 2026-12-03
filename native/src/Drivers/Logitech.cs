// Logitech HID++ 2.0 lighting (logitech.py + adapters.G715Adapter / ZoneAdapter for Logitech): the G715 keyboard
// (per key, over its cable and/or the LIGHTSPEED receiver) and the G733 headset (and any other HID++ device with
// Logitech's colour-LED or RGB-effects feature).
// Long reports (ID 0x11, 20 bytes): [0x11, device index, feature index, fn<<4 | sw id, 16 bytes of parameters].
// Feature indexes come from IRoot.getFeature (feature index 0, function 0). Nothing is saved to a device.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Mochi
{
    /// <summary>One HID++ device at one index of one HID collection (logitech.HidppDevice).</summary>
    public class Hidpp
    {
        public const int Vid = 0x046D;
        public const byte SwId = 0x0D;
        public static readonly string[] FeatureNames = { "name", "color_led", "rgb_effects", "perkey" };
        static readonly int[] FeaturePages = { 0x0005, 0x8070, 0x8071, 0x8081 };

        public HidInfo Info;
        public readonly int Index;
        public readonly string Label;
        HidDevice dev;
        public readonly Dictionary<string, int?> Features = new Dictionary<string, int?>();
        public string Identity;                  // per-unit id + model id (hex), null if unknown
        public readonly object Gate = new object();

        public Hidpp(HidInfo info, int index, string label) { Info = info; Index = index; Label = label; }

        public string Key { get { return Info.Path + "|" + Index; } }

        // Links that a live light drives: a rescan never asks them again (a keyboard key scan would flicker its lights).
        static readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static void Claim(Hidpp d) { lock (busy) busy.Add(d.Key); }
        public static void Release(Hidpp d) { lock (busy) busy.Remove(d.Key); }
        public static HashSet<string> Busy() { lock (busy) return new HashSet<string>(busy, StringComparer.OrdinalIgnoreCase); }

        public Hidpp Open()
        {
            lock (Gate)
            {
                if (dev != null) return this;
                try { dev = new HidDevice(Info); }
                catch (IOException)
                {
                    if (Identity == null || !FindVerifiedPath()) throw;
                    return this;
                }
                if (Identity != null && DeviceIdentity() != Identity)
                {
                    Close();
                    throw new IOException(Label + ": device identity changed or could not be checked");
                }
            }
            return this;
        }

        /// <summary>Windows can renumber a moved device's path; its product id alone can't identify the unit.</summary>
        bool FindVerifiedPath()
        {
            foreach (var info in Hid.Enumerate(Vid, Info.Pid))
            {
                if (info.Path == Info.Path || info.OutLen != 20) continue;
                var probe = new Hidpp(info, Index, Label);
                try
                {
                    probe.Open();
                    if (probe.DeviceIdentity() == Identity)
                    {
                        Info = info; dev = probe.dev; probe.dev = null;
                        return true;
                    }
                }
                catch (IOException) { }
                finally { probe.Close(); }
            }
            return false;
        }

        public void Close() { lock (Gate) { if (dev != null) { dev.Dispose(); dev = null; } } }

        public static byte[] Message(int index, int feat, int fn, byte[] args)
        {
            var msg = new byte[20];
            msg[0] = 0x11; msg[1] = (byte)index; msg[2] = (byte)feat; msg[3] = (byte)((fn << 4) | SwId);
            Array.Copy(args ?? new byte[0], 0, msg, 4, Math.Min(16, (args ?? new byte[0]).Length));
            return msg;
        }

        /// <summary>A report read back: 1 = the answer to (feat, fn), -1 = an HID++ error for it, 0 = something else.</summary>
        public static int Match(byte[] r, int index, int feat, int fn)
        {
            if (r.Length < 5 || r[1] != index) return 0;
            if (r[2] == 0xFF && r[3] == feat && (r[4] & 0x0F) == SwId) return -1;
            if (r[2] == feat && r[3] == ((fn << 4) | SwId)) return 1;
            return 0;
        }

        /// <summary>One question and its answer (the 16 parameter bytes). Light frames and battery checks share the
        /// link, so one question at a time.</summary>
        public byte[] Request(int feat, int fn, byte[] args = null, int timeoutMs = 600)
        {
            lock (Gate)
            {
                if (dev == null) Open();
                if (dev == null) throw new IOException(Label + ": not connected");
                if (!dev.Write(Message(Index, feat, fn, args)))
                {
                    // The handle is gone (receiver unplugged / PC woke from sleep): drop it, so the next request opens a fresh one.
                    Close();
                    throw new IOException(Label + ": write failed");
                }
                var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < end)
                {
                    var r = dev.Read(150);
                    int m = Match(r, Index, feat, fn);
                    if (m < 0) throw new IOException(string.Format("{0}: HID++ error 0x{1:X2}", Label, r.Length > 5 ? r[5] : 0));
                    if (m > 0) { var p = new byte[16]; Array.Copy(r, 4, p, 0, Math.Min(16, r.Length - 4)); return p; }
                }
                throw new IOException(Label + ": no reply");
            }
        }

        public int? FeatureIndex(int page)
        {
            var r = Request(0x00, 0x0, new[] { (byte)(page >> 8), (byte)(page & 0xFF) });
            return r[0] == 0 ? (int?)null : r[0];
        }

        public Dictionary<string, int?> Discover()
        {
            for (int i = 0; i < FeatureNames.Length; i++)
            {
                try { Features[FeatureNames[i]] = FeatureIndex(FeaturePages[i]); }
                catch (IOException) { Features[FeatureNames[i]] = null; }
            }
            return Features;
        }

        public int? Feature(string name) { int? v; return Features.TryGetValue(name, out v) ? v : null; }

        public string DeviceName()
        {
            var idx = Feature("name");
            if (idx == null) return "";
            int n = Request(idx.Value, 0x0)[0];
            var name = new List<byte>();
            while (name.Count < n) name.AddRange(Request(idx.Value, 0x1, new[] { (byte)name.Count }).Take(n - name.Count));
            return Encoding.UTF8.GetString(name.ToArray()).Trim('\0', ' ');
        }

        /// <summary>HID++ Device Information's per-unit id and model id, read without changing anything.
        /// https://openlogi.org/hidpp/features/x0003-device-information</summary>
        public string DeviceIdentity()
        {
            byte[] reply;
            try
            {
                var index = FeatureIndex(0x0003);
                if (index == null) return null;
                reply = Request(index.Value, 0x0);
            }
            catch (IOException) { return null; }
            return IdentityOf(reply);
        }

        public static string IdentityOf(byte[] reply)
        {
            if (reply.Length < 13) return null;
            var unit = reply.Skip(1).Take(4).ToArray(); var model = reply.Skip(7).Take(6).ToArray();
            if (unit.All(b => b == 0) || unit.All(b => b == 0xFF) || model.All(b => b == 0) || model.All(b => b == 0xFF)) return null;
            return BitConverter.ToString(unit) + "/" + BitConverter.ToString(model);
        }

        // HID++ device types (feature 0x0005, getDeviceType) -> Mochi device kinds
        static readonly Dictionary<int, string> Types = new Dictionary<int, string>
        {
            { 0, "keyboard" }, { 2, "keyboard" }, { 3, "mouse" }, { 4, "mouse" }, { 5, "mouse" }, { 8, "headset" },
            { 14, "accessory" }, { 15, "microphone" }, { 16, "accessory" },
        };

        public string DeviceKind(string fallback)
        {
            var idx = Feature("name");
            try
            {
                string kind;
                return idx != null && Types.TryGetValue(Request(idx.Value, 0x2)[0], out kind) ? kind : fallback;
            }
            catch (IOException) { return fallback; }
        }

        static readonly int[,] Curve = { { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 },
                                         { 3778, 40 }, { 3751, 30 }, { 3717, 20 }, { 3675, 10 }, { 3606, 5 }, { 3300, 0 } };

        /// <summary>Battery percent from millivolts (single-cell Li-ion curve, as used for G533/G733).</summary>
        public static int VoltsToPercent(int mv)
        {
            if (mv >= Curve[0, 0]) return 100;
            for (int i = 0; i + 1 < Curve.GetLength(0); i++)
            {
                int v1 = Curve[i, 0], p1 = Curve[i, 1], v0 = Curve[i + 1, 0], p0 = Curve[i + 1, 1];
                if (v0 <= mv && mv <= v1) return (int)Math.Round(p0 + (p1 - p0) * (mv - v0) / (double)(v1 - v0), MidpointRounding.ToEven);
            }
            return 0;
        }

        /// <summary>{percent, charging, full[, mv]} or null. Tries Unified Battery (0x1004), Battery Status (0x1000),
        /// Battery Voltage (0x1001), then the headsets' voltage feature (0x1F20).</summary>
        public Dictionary<string, object> Battery()
        {
            foreach (var page in new[] { 0x1004, 0x1000, 0x1001, 0x1F20 })
            {
                var key = "bat_" + page.ToString("x4");
                if (!Features.ContainsKey(key))
                {
                    try { Features[key] = FeatureIndex(page); }
                    catch (IOException) { Features[key] = null; }
                }
                var idx = Features[key];
                if (idx == null) continue;
                if (page == 0x1004 || page == 0x1000)
                {
                    var r = Request(idx.Value, page == 0x1004 ? 0x1 : 0x0);
                    return new Dictionary<string, object> { { "percent", (int)r[0] }, { "charging", r[2] >= 1 && r[2] <= 3 }, { "full", r[2] == 3 } };
                }
                var v = Request(idx.Value, 0x0);
                int mv = v[0] << 8 | v[1];
                if (page == 0x1F20)          // headsets (G733): voltage only, Li-ion discharge curve
                    return new Dictionary<string, object> { { "percent", VoltsToPercent(mv) }, { "charging", v[2] == 3 || v[2] == 7 }, { "full", false }, { "mv", mv } };
                int pct = Math.Max(0, Math.Min(100, (int)Math.Round((mv - 3500) / (double)(4150 - 3500) * 100)));
                return new Dictionary<string, object> { { "percent", pct }, { "charging", (v[2] & 0x80) != 0 }, { "full", false } };
            }
            return null;
        }

        /// <summary>The device's own name (as G HUB shows it), keeping the names Mochi has always used for the G715
        /// and G733 (saved settings are kept under those names).</summary>
        public static string NiceName(Hidpp d, string fallback)
        {
            string n;
            try { n = d.DeviceName(); } catch (IOException) { n = ""; }
            if (string.IsNullOrEmpty(n)) return fallback;
            foreach (var model in new[] { "G715", "G733" }) if (n.ToUpperInvariant().Contains(model)) return "Logitech " + model;
            return n.ToLowerInvariant().StartsWith("logitech") ? n : "Logitech " + n;
        }

        /// <summary>(hid info, device index, label) for every long-report HID++ collection.</summary>
        public static List<Hidpp> Candidates()
        {
            var out_ = new List<Hidpp>();
            foreach (var info in Hid.Enumerate(Vid))
            {
                if (info.OutLen != 20) continue;
                if (info.Pid == 0xC547)                // LIGHTSPEED receiver: paired devices use 1..6
                    for (int i = 1; i <= 6; i++) out_.Add(new Hidpp(info, i, "receiver slot " + i));
                else                                   // wired / dongle-integrated devices
                    foreach (var i in new[] { 0xFF, 0x01 })
                        out_.Add(new Hidpp(info, i, (string.IsNullOrEmpty(info.Product) ? "0x" + info.Pid.ToString("x") : info.Product) + " idx 0x" + i.ToString("x")));
            }
            return out_;
        }

        [SelfTest]
        public static void Messages()
        {
            var m = Message(2, 0x0B, 0x1, new byte[] { 0x26, 1, 2, 3 });
            Check.That(m.Length == 20 && m[0] == 0x11 && m[1] == 2 && m[2] == 0x0B && m[3] == 0x1D && m[4] == 0x26 && m[7] == 3 && m[19] == 0,
                       "HID++: long report layout (fn << 4 | software id)");
            var ok = new byte[20]; ok[0] = 0x11; ok[1] = 2; ok[2] = 0x0B; ok[3] = 0x1D; ok[4] = 7;
            var err = new byte[20]; err[0] = 0x11; err[1] = 2; err[2] = 0xFF; err[3] = 0x0B; err[4] = 0x1D; err[5] = 0x02;
            var other = (byte[])ok.Clone(); other[1] = 3;
            Check.That(Match(ok, 2, 0x0B, 1) == 1 && Match(err, 2, 0x0B, 1) == -1 && Match(other, 2, 0x0B, 1) == 0
                       && Match(ok, 2, 0x0B, 2) == 0 && Match(new byte[3], 2, 0x0B, 1) == 0, "HID++: answers, errors and other reports told apart");
            var id = new byte[16]; id[1] = 0xAB; id[7] = 0x40; id[8] = 0x9B;
            Check.That(IdentityOf(id) == "AB-00-00-00/40-9B-00-00-00-00" && IdentityOf(new byte[16]) == null, "HID++: unit identity");
            Check.That(VoltsToPercent(4200) == 100 && VoltsToPercent(3811) == 50 && VoltsToPercent(3200) == 0 && VoltsToPercent(3794) == 45,
                       "HID++: battery voltage curve");
        }
    }

    /// <summary>logitech.LogitechLight: a device with zones running its own effects (G733: 0x8070, 2 zones; other
    /// keyboards / mice: 0x8071). Mochi shows colours with each zone's static effect; nothing is saved (persist = 0).</summary>
    public class LogitechZones
    {
        static readonly Dictionary<string, int> EffectIds = new Dictionary<string, int>
        {
            { "Static", 0x0001 }, { "Breathing", 0x000A }, { "Spectrum cycle", 0x0003 }, { "Rainbow wave", 0x0015 }, { "Off", 0x0000 },
        };
        // Logitech effect ids -> the names G HUB uses (in G HUB's order)
        public static readonly KeyValuePair<int, string>[] Names =
        {
            new KeyValuePair<int, string>(0x0001, "Static"), new KeyValuePair<int, string>(0x000A, "Breathing"),
            new KeyValuePair<int, string>(0x0003, "Color cycle"), new KeyValuePair<int, string>(0x0015, "Color wave"),
            new KeyValuePair<int, string>(0x0004, "Color wave"), new KeyValuePair<int, string>(0x000B, "Ripple"),
            new KeyValuePair<int, string>(0x0002, "Pulse"), new KeyValuePair<int, string>(0x0008, "Starlight"),
        };

        public readonly Hidpp D;
        readonly int feature, fnSet;
        public string Name, Kind = "headset";
        public Dictionary<int, Dictionary<int, int>> Zones = new Dictionary<int, Dictionary<int, int>>();   // zone -> {effect id: index}

        public LogitechZones(Hidpp d, int feature, int fnSet, string name) { D = d; this.feature = feature; this.fnSet = fnSet; Name = name; }

        public LogitechZones Load()
        {
            D.Open();
            if (D.Identity == null) D.Identity = D.DeviceIdentity();
            var zones = new Dictionary<int, Dictionary<int, int>>();
            for (int z = 0; z < 8; z++)
            {
                var effects = new Dictionary<int, int>();
                for (int e = 0; e < 12; e++)
                {
                    byte[] r;
                    try { r = D.Request(feature, fnSet == 0x1 ? 0x0 : 0x2, new byte[] { (byte)z, (byte)e, 0 }); }
                    catch (IOException) { break; }
                    effects[r[2] << 8 | r[3]] = e;
                }
                if (effects.Count == 0) break;
                zones[z] = effects;
            }
            Zones = zones;
            return this;
        }

        public void ApplyZone(int zone, string effect, Rgb rgb, int brightness)
        {
            Dictionary<int, int> effects;
            if (!Zones.TryGetValue(zone, out effects) || effects.Count == 0) return;
            var c = rgb.Scale(brightness / 100.0);
            int want;
            if (!EffectIds.TryGetValue(effect, out want)) want = 0x0001;
            int eid = effects.ContainsKey(want) ? want : (effect != "Off" ? 0x0001 : 0x0000);
            if (!effects.ContainsKey(eid)) return;
            D.Request(feature, fnSet, Command(zone, effects[eid], Params(eid, c, 1.0)));
        }

        public void Apply(string effect, Rgb rgb, int brightness) { foreach (var z in Zones.Keys.ToList()) ApplyZone(z, effect, rgb, brightness); }

        static byte[] Command(int zone, int index, byte[] p)
        {
            return new[] { (byte)zone, (byte)index }.Concat(p).Concat(new byte[] { 0 }).ToArray();
        }

        /// <summary>The effects every zone has, by their G HUB names.</summary>
        public string[] Natives
        {
            get
            {
                if (Zones.Count == 0) return new string[0];
                var sets = Zones.Values.Select(z => new HashSet<string>(Names.Where(n => z.ContainsKey(n.Key)).Select(n => n.Value))).ToList();
                return Names.Select(n => n.Value).Distinct().Where(n => sets.All(s => s.Contains(n))).ToArray();
            }
        }

        /// <summary>Run one of the device's own effects (by its G HUB name) on every zone that has it.</summary>
        public void ApplyNative(string name, Rgb rgb, double speed)
        {
            if (!Natives.Contains(name)) throw new IOException(Name + ": " + name + " is not available on every lighting zone");
            var ids = Names.Where(n => n.Value == name).Select(n => n.Key).ToList();
            foreach (var z in Zones)
            {
                var eid = ids.Where(z.Value.ContainsKey).Select(i => (int?)i).FirstOrDefault();
                if (eid != null) D.Request(feature, fnSet, Command(z.Key, z.Value[eid.Value], Params(eid.Value, rgb, speed)));
            }
        }

        public static byte[] Params(int eid, Rgb c, double speed)
        {
            Func<int, byte[]> ms = b =>
            {
                int v = Math.Max(500, Math.Min(60000, (int)(b / Math.Max(0.2, speed))));
                return new[] { (byte)(v >> 8), (byte)(v & 0xFF) };
            };
            var p = new byte[10];
            if (eid == 0x0001) { p[0] = c.R; p[1] = c.G; p[2] = c.B; p[3] = 0x02; }
            else if (eid == 0x000A) { p[0] = c.R; p[1] = c.G; p[2] = c.B; ms(4000).CopyTo(p, 3); p[6] = 100; }    // period, full intensity
            else if (eid == 0x0003) { ms(10000).CopyTo(p, 5); p[7] = 100; }                                      // one full colour cycle
            else if (eid == 0x0015 || eid == 0x0004) { ms(5000).CopyTo(p, 5); p[7] = 100; }
            else { p[0] = c.R; p[1] = c.G; p[2] = c.B; ms(3000).CopyTo(p, 5); p[7] = 100; }
            return p;
        }

        [SelfTest]
        public static void Effects()
        {
            Check.That(Params(0x0001, new Rgb(1, 2, 3), 1).SequenceEqual(new byte[] { 1, 2, 3, 2, 0, 0, 0, 0, 0, 0 }), "Logitech: static effect parameters");
            Check.That(Params(0x000A, new Rgb(1, 2, 3), 2).SequenceEqual(new byte[] { 1, 2, 3, 0x07, 0xD0, 0, 100, 0, 0, 0 }), "Logitech: breathing period at double speed");
            Check.That(Params(0x0003, new Rgb(), 100).Skip(5).Take(3).SequenceEqual(new byte[] { 0x01, 0xF4, 100 }), "Logitech: cycle period never under 500 ms");
            var l = new LogitechZones(null, 0, 3, "x");
            l.Zones = new Dictionary<int, Dictionary<int, int>>
            {
                { 0, new Dictionary<int, int> { { 1, 0 }, { 0x0A, 1 }, { 0x15, 2 } } },
                { 1, new Dictionary<int, int> { { 1, 0 }, { 0x0A, 1 }, { 0x04, 2 }, { 0x08, 3 } } },
            };
            Check.That(l.Natives.SequenceEqual(new[] { "Static", "Breathing", "Color wave" }), "Logitech: effects every zone has, by G HUB name");
        }
    }

    /// <summary>logitech.LogitechKeyboard: the G715, per key (0x8081) after taking software control (0x8071 fn 5).
    /// Effects are drawn by Mochi frame by frame; nothing is saved to the keyboard.</summary>
    public class LogitechKeyboard
    {
        public readonly Hidpp D;
        public readonly int RgbIdx, PerkeyIdx;
        public string Name;
        public List<int> Keys = new List<int>();
        bool claimed;
        DateTime claimedAt;
        int? onboardIdx;
        int fails;
        const int ClaimEvery = 20;   // seconds: take control again regularly (sleep, G HUB, a reset all drop it)

        public LogitechKeyboard(Hidpp d, int rgbIdx, int perkeyIdx, string name = "Logitech G715")
        {
            D = d; RgbIdx = rgbIdx; PerkeyIdx = perkeyIdx; Name = name;
        }

        public LogitechKeyboard Load()
        {
            D.Open();
            Claim();
            for (int zone = 0; zone < 256; zone++)          // which key ids the keyboard accepts
            {
                try { D.Request(PerkeyIdx, 0x1, new byte[] { (byte)zone, 0, 0, 0 }, 250); Keys.Add(zone); }
                catch (IOException) { }
            }
            return this;
        }

        void Claim()
        {
            // Onboard Profiles (0x8100): switch from 'onboard' (the keyboard plays its own stored lighting and ignores
            // software) to 'host' mode. G HUB normally does this; without G HUB nobody does.
            if (onboardIdx == null)
            {
                try { onboardIdx = D.FeatureIndex(0x8100) ?? 0; } catch (IOException) { onboardIdx = 0; }
            }
            if (onboardIdx != 0)
            {
                try { if (D.Request(onboardIdx.Value, 0x2)[0] != 0x02) D.Request(onboardIdx.Value, 0x1, new byte[] { 0x02 }); }
                catch (IOException) { }
            }
            D.Request(RgbIdx, 0x5, new byte[] { 0x01, 0x03, 0x06 });
            claimed = true;
            claimedAt = DateTime.UtcNow;
        }

        /// <summary>Four keys a request: [key, r, g, b] x 4.</summary>
        public static byte[] Batch(IList<int> keys, IList<Rgb> cols, int from)
        {
            var p = new List<byte>();
            for (int i = from; i < Math.Min(from + 4, keys.Count); i++) p.AddRange(new[] { (byte)keys[i], cols[i].R, cols[i].G, cols[i].B });
            return p.ToArray();
        }

        /// <summary>colors: one per key, or a single colour for all.</summary>
        public void Frame(Rgb[] colors)
        {
            D.Open();
            try
            {
                if (!claimed || (DateTime.UtcNow - claimedAt).TotalSeconds > ClaimEvery) Claim();
                var cols = colors.Length == Keys.Count ? colors : Enumerable.Repeat(colors.Length > 0 ? colors[0] : new Rgb(), Keys.Count).ToArray();
                for (int i = 0; i < Keys.Count; i += 4)
                {
                    try { D.Request(PerkeyIdx, 0x1, Batch(Keys, cols, i), 300); }
                    catch (IOException)
                    {   // one bad id in a batch: fall back to single keys
                        for (int k = i; k < Math.Min(i + 4, Keys.Count); k++)
                            D.Request(PerkeyIdx, 0x1, new[] { (byte)Keys[k], cols[k].R, cols[k].G, cols[k].B }, 300);
                    }
                }
                D.Request(PerkeyIdx, 0x7, new byte[16]);
            }
            catch (IOException)
            {
                claimed = false;                 // asleep / out of range: claim again next time
                if (++fails % 5 == 0) D.Close(); // still failing: start over with a fresh handle
                throw;
            }
            fails = 0;
        }

        public void Close() { D.Close(); }

        [SelfTest]
        public static void Batches()
        {
            var keys = new List<int> { 4, 5, 6, 7, 8 };
            var cols = keys.Select(k => new Rgb(k, k, k)).ToList();
            Check.That(Batch(keys, cols, 0).SequenceEqual(new byte[] { 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7 })
                       && Batch(keys, cols, 4).SequenceEqual(new byte[] { 8, 8, 8, 8 }), "G715: four keys a request");
        }
    }

    /// <summary>Finding Logitech devices (logitech.find_all / keyboard_links) and their lights.</summary>
    public static class Logitech
    {
        /// <summary>Other routes to the same keyboard, without scanning or changing their keys.</summary>
        public static List<LogitechKeyboard> KeyboardLinks(HashSet<string> known, List<int> keys, string identity)
        {
            var out_ = new List<LogitechKeyboard>();
            if (identity == null) return out_;
            var usedPaths = new HashSet<string>(known.Select(k => k.Substring(0, k.LastIndexOf('|'))), StringComparer.OrdinalIgnoreCase);   // one route per physical connection
            foreach (var d in Hidpp.Candidates())
            {
                if (known.Contains(d.Key) || (d.Info.Pid != 0xC547 && usedPaths.Contains(d.Info.Path))) continue;
                if (d.Info.Pid == 0x0AB5) continue;          // the G733 headset is never a keyboard route
                try
                {
                    d.Open();
                    var f = d.Discover();
                    if (d.Feature("rgb_effects") != null && d.Feature("perkey") != null && d.DeviceIdentity() == identity)
                    {
                        d.Identity = identity;
                        out_.Add(new LogitechKeyboard(d, f["rgb_effects"].Value, f["perkey"].Value) { Keys = new List<int>(keys) });
                        usedPaths.Add(d.Info.Path);
                    }
                    else d.Close();
                }
                catch (IOException) { d.Close(); }
            }
            return out_;
        }

        /// <summary>The G715 (cable and/or receiver) and other HID++ lights, with their effect lists loaded.
        /// skip: links already in use (never asked again: a key scan would flicker the keyboard). skipKeyboard: the
        /// keyboard already runs, so its connections are left alone. keyboardsOnly: just the keyboard's routes.</summary>
        public static List<object> FindAll(HashSet<string> skip, bool skipKeyboard, bool keyboardsOnly)
        {
            var out_ = new List<object>();
            skip = skip ?? new HashSet<string>();
            var skipPaths = skipKeyboard ? new HashSet<string>(skip.Select(k => k.Substring(0, k.LastIndexOf('|'))), StringComparer.OrdinalIgnoreCase)
                                         : new HashSet<string>();
            var kbPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // the wired keyboard answers on two indexes: use it once
            LogitechKeyboard known = null;
            foreach (var d in Hidpp.Candidates())
            {
                if (skip.Contains(d.Key) || skipPaths.Contains(d.Info.Path)) continue;
                if (d.Info.Pid != 0xC547 && kbPaths.Contains(d.Info.Path)) continue;
                try
                {
                    d.Open();
                    var f = d.Discover();
                    var name = d.Feature("rgb_effects") != null ? Hidpp.NiceName(d, "Logitech keyboard") : "";
                    if (name == "Logitech G715" && d.Feature("perkey") != null)
                    {
                        if (skipKeyboard) { d.Close(); continue; }
                        kbPaths.Add(d.Info.Path);
                        d.Identity = d.DeviceIdentity();
                        LogitechKeyboard kb;
                        if (known != null)
                        {
                            // Settings identify one G715 by name. Other units stay independent and are left alone
                            // until they can each have their own settings.
                            if (d.Identity == null || d.Identity != known.D.Identity) { d.Close(); continue; }
                            kb = new LogitechKeyboard(d, f["rgb_effects"].Value, f["perkey"].Value) { Keys = new List<int>(known.Keys) };
                        }
                        else kb = known = new LogitechKeyboard(d, f["rgb_effects"].Value, f["perkey"].Value).Load();
                        out_.Add(kb);
                    }
                    else if (keyboardsOnly) d.Close();
                    else if (d.Feature("rgb_effects") != null)
                    {
                        var light = new LogitechZones(d, f["rgb_effects"].Value, 0x1, name).Load();
                        light.Kind = d.DeviceKind("keyboard");
                        out_.Add(light);
                    }
                    else if (d.Feature("color_led") != null)
                    {
                        bool g733 = d.Info.Pid == 0x0AB5;          // the G733's own wireless dongle
                        var light = new LogitechZones(d, f["color_led"].Value, 0x3,
                                                      Hidpp.NiceName(d, g733 ? "Logitech G733" : "Logitech device")).Load();
                        light.Kind = d.DeviceKind(g733 ? "headset" : "accessory");
                        out_.Add(light);
                    }
                    else d.Close();
                }
                catch (IOException) { d.Close(); }
            }
            return out_;
        }

        [Driver("Logitech")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            G715 kb = null;
            foreach (var d in FindAll(Hidpp.Busy(), G715.Running, false))
            {
                var k = d as LogitechKeyboard;
                if (k != null)
                {
                    if (kb == null) { kb = new G715(k); found.Add(kb); }      // one keyboard entry; extra routes (cable + receiver) join it
                    else kb.AddRoute(k);
                }
                else found.Add(new LogitechZoneLight((LogitechZones)d));
            }
            return found;
        }
    }

    /// <summary>A Logitech device with fixed zones (G733 headset...): adapters.ZoneAdapter for Logitech.</summary>
    public class LogitechZoneLight : ZoneLight
    {
        public readonly LogitechZones Dev;
        // What G HUB offers zonal headsets / mice (HEADSET_RGB_ZONAL) beyond their own chip's effects
        static readonly string[] Zonal = { "Starlight", "Screen sampler", "Audio visualizer" };

        public Hidpp Hidpp { get { return Dev.D; } }
        public override string Link { get { return Links.Usb(Dev.D.Info); } }
        public override IEnumerable<HidInfo> Infos() { return new[] { Dev.D.Info }; }
        protected override bool Asleep { get { return Dev.Zones.Count == 0; } }

        public LogitechZoneLight(LogitechZones dev)
        {
            Dev = dev; Name = dev.Name; Kind = dev.Kind;
            var ids = dev.Zones.Count > 0 ? dev.Zones.Keys.OrderBy(z => z).Select(z => (int?)z).ToList() : new List<int?> { 0, 1 };
            SetZones(ids, null);
            Fps = 12;                    // one small write per zone: animations can run smoothly
            foreach (var n in Zonal) Aliases[n] = Ghub.Effects()[n];
            RefreshNatives();
            Hidpp.Claim(dev.D);
        }

        /// <summary>The device's own chip effects, plus the rest of G HUB's list for it (drawn by Mochi).</summary>
        void RefreshNatives()
        {
            var own = Dev.Natives;
            Natives = own.Length > 0 ? own.Concat(Aliases.Keys.Where(n => !own.Contains(n))).ToArray() : new string[0];
        }

        protected override void Load() { Dev.Load(); RefreshNatives(); }

        public override bool AllowsNative(string effect, int brightness, double speed)
        {
            return (effect != "Color cycle" && effect != "Color wave") || brightness == 100;
        }

        public override void Native(NativeSpec spec)
        {
            if (spec == null)
            {
                if (CurrentNative != null) { CurrentNative = null; Forget(); sentAt = DateTime.MinValue; }
                return;
            }
            if (spec.Equals(CurrentNative) && (DateTime.UtcNow - sentAt).TotalSeconds < Keepalive.Value) return;
            Dev.ApplyNative(spec.Effect, spec.Color1, spec.Speed);
            CurrentNative = spec; sentAt = DateTime.UtcNow;
        }

        protected override void Send(int? zone, Rgb c)
        {
            if (zone == null) Dev.Apply("Static", c, 100);
            else Dev.ApplyZone(zone.Value, "Static", c, 100);
        }

        /// <summary>A fresh link; the zones are asked again.</summary>
        public override void Reconnect()
        {
            Dev.D.Close();
            Dev.D.Open();
            if (Dev.Zones.Count == 0)
            {
                Load();
                if (Dev.Zones.Count == 0) throw new IOException("headset is off or asleep");
            }
            Forget();
        }

        public override void Dispose() { Hidpp.Release(Dev.D); Dev.D.Close(); }
    }

    /// <summary>adapters.G715Adapter: the G715 keyboard, per key, over every working route (cable and/or receiver).</summary>
    public class G715 : Light
    {
        static int running;
        /// <summary>A G715 is already lit: a rescan leaves its connections alone.</summary>
        public static bool Running { get { return Thread.VolatileRead(ref running) > 0; } }

        public LogitechKeyboard K;
        List<LogitechKeyboard> routes;                    // replaced, never changed in place (the look-out thread reads it)
        public List<int> KeyIds;                          // light i is key KeyIds[i]
        public List<double[]> KeyXY;                      // and sits here on the board (0..1, 0..1)
        public Hidpp Hidpp { get { return K.D; } }
        public List<LogitechKeyboard> Routes { get { return routes; } }
        readonly ManualResetEvent disposed = new ManualResetEvent(false);
        readonly List<double> times = new List<double>();
        const int LookEvery = 30;                         // seconds: look for a newly plugged-in cable (or the receiver after unplugging)

        public override string Link { get { return string.Join(" + ", routes.Select(k => Links.Usb(k.D.Info)).Distinct()); } }
        public override IEnumerable<HidInfo> Infos() { return routes.Select(k => k.D.Info).ToList(); }

        public G715(LogitechKeyboard kb)
        {
            K = kb; Name = kb.Name; Kind = "keyboard";
            Fps = 30;            // a frame takes ~100 ms over wireless; keep the pause after it short (~7-8 fps)
            Keepalive = 10;      // resend (and re-claim) even when nothing changed: the keyboard may have slept
            KeyIds = new List<int>(kb.Keys); Leds = KeyIds.Count; KeyXY = KbLayout.KeyPositions(KeyIds);
            routes = new List<LogitechKeyboard> { kb };
            Hidpp.Claim(kb.D);
            // G HUB's effects for this keyboard (its whole list). G HUB draws them in software and streams them per key,
            // so Mochi does the same (the keyboard's own onboard effects don't show while it's in host mode).
            Aliases = Ghub.Effects();
            Natives = Aliases.Keys.ToArray();
            Interlocked.Increment(ref running);
            // Looking for a newly plugged-in route asks several devices and can take ~20 s: its own thread, so
            // effects never freeze.
            new Thread(LookLoop) { IsBackground = true, Name = "G715 routes" }.Start();
        }

        public void AddRoute(LogitechKeyboard kb)
        {
            Hidpp.Claim(kb.D);
            routes = routes.Concat(new[] { kb }).ToList();
        }

        void LookLoop()
        {
            while (WaitHandle.WaitAny(new WaitHandle[] { disposed, App.Stopping }, LookEvery * 1000) == WaitHandle.WaitTimeout)
            {
                try
                {
                    var known = new HashSet<string>(routes.Select(k => k.D.Key), StringComparer.OrdinalIgnoreCase);
                    var fresh = Logitech.KeyboardLinks(known, K.Keys, K.D.Identity);
                    if (fresh.Count == 0) continue;
                    foreach (var k in fresh) AddRoute(k);
                    App.Log("G715: now using " + string.Join(", ", routes.Select(k => k.D.Label)));
                }
                catch (Exception) { }          // looking is best effort
            }
        }

        /// <summary>Find the keyboard again from scratch. One that was asleep or half-awake when Mochi started keeps
        /// failing on its old connection (HID++ error 0x02) until it's looked up again.</summary>
        public override void Reconnect()
        {
            var mine = K.D.Identity;
            foreach (var k in routes) Hidpp.Release(k.D);      // so the search may ask them again
            var fresh = Logitech.FindAll(null, false, true).OfType<LogitechKeyboard>().Where(kb => mine == null || kb.D.Identity == mine).ToList();
            if (fresh.Count == 0)
            {
                foreach (var k in routes) Hidpp.Claim(k.D);
                throw new IOException("Logitech G715: not reachable yet (asleep or switched off)");
            }
            var keys = new List<int>(fresh[0].Keys);
            if (!keys.SequenceEqual(KeyIds))        // set up half-asleep, its key list may have been wrong: use the real one
            {
                KeyIds = keys; Leds = keys.Count; KeyXY = KbLayout.KeyPositions(keys);
            }
            foreach (var kb in fresh) { kb.Keys = new List<int>(keys); Hidpp.Claim(kb.D); }
            var old = routes;
            K = fresh[0]; routes = fresh;
            foreach (var kb in old) kb.Close();
        }

        public override void Frame(Rgb[] colors)
        {
            var t0 = DateTime.UtcNow;
            int ok = 0; Exception lastError = null;
            foreach (var kb in routes.ToList())
            {
                try { kb.Frame(colors); ok++; }
                catch (IOException e)         // unplugged / asleep: drop that route, look again later
                {
                    lastError = e;
                    if (kb != K)
                    {
                        routes = routes.Where(k => k != kb).ToList();
                        Hidpp.Release(kb.D);
                        kb.Close();
                    }
                }
            }
            times.Add((DateTime.UtcNow - t0).TotalSeconds);
            if (times.Count >= 3000)          // a health line roughly every 10 minutes of animation
            {
                App.Log(string.Format("G715: {0} frames, avg {1:0} ms, max {2:0} ms over {3} route(s)",
                                      times.Count, times.Average() * 1000, times.Max() * 1000, routes.Count));
                times.Clear();
            }
            if (ok == 0) throw lastError ?? new IOException("keyboard not reachable");
        }

        public override void Dispose()
        {
            if (disposed.WaitOne(0)) return;
            disposed.Set();
            Interlocked.Decrement(ref running);
            foreach (var kb in routes) { Hidpp.Release(kb.D); kb.Close(); }
        }
    }
}
