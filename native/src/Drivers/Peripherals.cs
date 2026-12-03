// HyperX QuadCast S, SteelSeries Arctis 5 and Corsair's fan / strip hubs (devices.py + their adapters.py parts),
// plus ZoneLight: the shared logic of adapters.ZoneAdapter (devices with a few fixed zones, shown in the colour of
// their part of the frame; the Logitech headsets in Logitech.cs use it too).
// Every command here is temporary: nothing is written to device memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Mochi
{
    /// <summary>HyperX QuadCast S: two zones (top/bottom). It has no built-in effects, so every effect is drawn by
    /// Mochi and the colours must be re-sent often.</summary>
    public class QuadCast : Light
    {
        public static readonly int[][] Ids =
        {
            new[] { 0x03F0, 0x028C }, new[] { 0x03F0, 0x0294 }, new[] { 0x03F0, 0x0F8B }, new[] { 0x03F0, 0x068C },
            new[] { 0x03F0, 0x048C }, new[] { 0x03F0, 0x0D8B }, new[] { 0x0951, 0x171F },
        };

        HidInfo info;
        HidDevice dev;
        public override string Link { get { return Links.Usb(info); } }
        public override IEnumerable<HidInfo> Infos() { return new[] { info }; }

        static HidInfo Locate()
        {
            foreach (var id in Ids)
            {
                var i = Hid.Enumerate(id[0], id[1]).FirstOrDefault(x => x.Interface == 0 && x.FeatLen >= 65);
                if (i != null) return i;
            }
            return null;
        }

        [Driver("HyperX")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            var info = Locate();
            if (info == null || HidDevice.InUse(info)) return found;
            try { found.Add(new QuadCast(info)); }
            catch (Exception e) { App.Log("HyperX: " + e.Message); }
            return found;
        }

        QuadCast(HidInfo info)
        {
            this.info = info;
            Name = "HyperX QuadCast S"; Kind = "microphone"; Leds = 2; Fps = 20; Keepalive = 1.0; Streaming = true;
            Zones = new List<Zone> { new Zone("Top", 0, 1), new Zone("Bottom", 1, 1) };
            dev = new HidDevice(info);
        }

        /// <summary>The "apply" register (never 0x53: that one saves), then both colours.</summary>
        public static byte[][] Packets(Rgb top, Rgb bottom)
        {
            var reg = new byte[65];
            reg[1] = 0x04; reg[2] = 0xF2; reg[8] = 0x00; reg[9] = 0x01;
            var col = new byte[65];
            col[1] = 0x81; col[2] = top.R; col[3] = top.G; col[4] = top.B;
            col[5] = 0x81; col[6] = bottom.R; col[7] = bottom.G; col[8] = bottom.B;
            return new[] { reg, col };
        }

        public override void Frame(Rgb[] colors)
        {
            var top = colors.Length > 0 ? colors[0] : new Rgb();
            var bottom = colors.Length > 1 ? colors[1] : top;
            if (dev == null) dev = new HidDevice(info);
            var p = Packets(top, bottom);
            if (!(dev.SetFeature(p[0]) && dev.SetFeature(p[1])))
            {
                Close();
                throw new IOException("QuadCast refused the colors");
            }
        }

        void Close() { if (dev != null) { dev.Dispose(); dev = null; } }

        public override void Reconnect()
        {
            Close();
            var again = Locate();
            if (again == null) throw new IOException("HyperX QuadCast S: not connected");
            info = again;
        }

        public override void Dispose() { Close(); }

        [SelfTest]
        public static void Layout()
        {
            var p = Packets(new Rgb(1, 2, 3), new Rgb(4, 5, 6));
            Check.That(p[0].Length == 65 && p[0][1] == 0x04 && p[0][2] == 0xF2 && p[0][9] == 0x01 && p[0].Count(b => b != 0) == 3,
                       "QuadCast: apply register (not save)");
            Check.That(p[1].Take(9).SequenceEqual(new byte[] { 0, 0x81, 1, 2, 3, 0x81, 4, 5, 6 }), "QuadCast: top and bottom colours");
        }
    }

    /// <summary>adapters.ZoneAdapter: a few fixed zones, each shown in the colour of its part of the frame.</summary>
    public abstract class ZoneLight : Light
    {
        protected List<int?> ZoneIds;
        protected Rgb?[] last;
        protected DateTime sentAt = DateTime.MinValue, triedLoad = DateTime.MinValue;

        protected ZoneLight() { Fps = 2; Keepalive = 15; }       // resend every 15 s: a headset switched on later picks the colours up

        protected void SetZones(List<int?> ids, Dictionary<int, string> labels)
        {
            ZoneIds = ids;
            Leds = ids.Count;
            last = new Rgb?[ids.Count];
            Zones = ids.Select((z, i) =>
            {
                string label;
                if (!z.HasValue) label = "Lights";
                else if (labels == null || !labels.TryGetValue(z.Value, out label)) label = "Light zone " + (i + 1);
                return new Zone(label, i, 1);
            }).ToList();
        }

        /// <summary>Wireless devices may be off at start: true until their zones are known.</summary>
        protected virtual bool Asleep { get { return false; } }
        protected virtual void Load() { }
        protected abstract void Send(int? zone, Rgb c);
        protected void Forget() { last = new Rgb?[ZoneIds.Count]; }

        public override void Frame(Rgb[] colors)
        {
            if (colors.Length == 0) return;
            if (Asleep)
            {
                // The headset was off/asleep when Mochi started: ask it for its zones again (at most every 15 s),
                // and keep reporting it as asleep until it answers.
                if ((DateTime.UtcNow - triedLoad).TotalSeconds < 15) throw new IOException("headset is off or asleep");
                triedLoad = DateTime.UtcNow;
                Load();
                if (Asleep) throw new IOException("headset is off or asleep");
                Forget();
            }
            bool resend = (DateTime.UtcNow - sentAt).TotalSeconds > Keepalive.Value;
            for (int i = 0; i < ZoneIds.Count; i++)
            {
                var c = colors[Math.Min(i, colors.Length - 1)];
                if (!last[i].HasValue || !last[i].Value.Equals(c) || resend)
                {
                    Send(ZoneIds[i], c);
                    last[i] = c;
                }
            }
            if (resend) sentAt = DateTime.UtcNow;
        }
    }

    /// <summary>SteelSeries Arctis 5: left and right earcup.</summary>
    public class Arctis5 : ZoneLight
    {
        public const int Vid = 0x1038;
        public static readonly int[] Pids = { 0x12AA, 0x1250 };
        public const int ReportSize = 37;       // logical size of report 0x06, before Windows HID pads to the collection's length
        static readonly int[] RetryDelaysMs = { 0, 35, 100 };
        // The direct-colour report keeps the headset's 50/200/200 ms timing bytes: let each transaction settle
        // (0.55 s apart in the Python app; Light.Fps is whole frames a second, so the rest of the gap is waited here).
        const int GapMs = 550;

        HidInfo info;
        HidDevice dev;
        DateTime lastSent = DateTime.MinValue;
        public override string Link { get { return Links.Usb(info); } }
        public override IEnumerable<HidInfo> Infos() { return new[] { info }; }

        static List<HidInfo> Ports(int pid)
        {
            var infos = Hid.Enumerate(Vid, pid).Where(i => i.Interface == 5 && i.OutLen >= ReportSize).ToList();
            var preferred = infos.Where(i => i.UsagePage == 0x0C && i.Usage == 1).ToList();      // the 12AA revision's Consumer Control collection
            return preferred.Count > 0 ? preferred : infos;
        }

        [Driver("SteelSeries")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            foreach (var pid in Pids)
            {
                var info = Ports(pid).FirstOrDefault();
                if (info == null) continue;
                if (!HidDevice.InUse(info)) found.Add(new Arctis5(info));
                break;
            }
            return found;
        }

        Arctis5(HidInfo info)
        {
            this.info = info;
            Name = "SteelSeries Arctis 5"; Kind = "headset";
            SetZones(new List<int?> { 0, 1 }, new Dictionary<int, string> { { 0, "Left earcup" }, { 1, "Right earcup" } });
        }

        void Close() { if (dev != null) { dev.Dispose(); dev = null; } }

        /// <summary>Unplugged and plugged back (maybe into another port): find the headset's interface again.</summary>
        void Reopen()
        {
            Close();
            var matches = Ports(info.Pid);
            var same = matches.FirstOrDefault(i => string.Equals(i.Path, info.Path, StringComparison.OrdinalIgnoreCase));
            if (same == null && matches.Count == 1) same = matches[0];
            if (same == null) throw new IOException("SteelSeries Arctis 5: not connected");
            info = same;
        }

        /// <summary>One earcup's colour (zone 0 left, 1 right): the six-packet sequence of OpenRGB's Arctis 5 driver
        /// (SteelSeriesArctis5Controller::SetColor). The headset keeps its old colour unless the whole sequence
        /// arrives: two set-up packets, the colour, the zone, zone select, then apply. Each packet is padded to the
        /// interface's output report (Windows rejects shorter ones).</summary>
        public static List<byte[]> Sequence(int zone, Rgb c, int outLen)
        {
            var reports = new[]
            {
                new byte[] { 0x06, 0x81, 0x43, 0x01, 0x22 },
                new byte[] { 0x06, 0x81, 0x43, 0x01, 0x23 },
                new byte[] { 0x06, 0x8A, 0x42, 0x00, 0x20, 0x41, 0x00, c.R, c.G, c.B, 0xFF, 0x32, 0xC8, 0xC8 },
                new byte[] { 0x06, 0x8A, 0x42, 0x00, 0x20, 0x41, 0x08, (byte)zone, 0x01 },
                new byte[] { 0x06, 0x8A, 0x42, 0x00, 0x20, 0x60, (byte)zone },
                new byte[] { 0x06, 0x8A, 0x42, 0x00, 0x20, 0x05 },
            };
            return reports.Select(r => { var b = new byte[Math.Max(outLen, r.Length)]; Array.Copy(r, b, r.Length); return b; }).ToList();
        }

        protected override void Send(int? zone, Rgb c)
        {
            int z = zone ?? 0;
            int wait = GapMs - (int)(DateTime.UtcNow - lastSent).TotalMilliseconds;
            if (wait > 0 && wait <= GapMs) Thread.Sleep(wait);
            Exception error = null;
            foreach (var delay in RetryDelaysMs)
            {
                try
                {
                    if (delay > 0) { Thread.Sleep(delay); Reopen(); }
                    if (dev == null) dev = new HidDevice(info);
                    var seq = Sequence(z, c, info.OutLen);
                    for (int i = 0; i < seq.Count; i++)
                        if (!dev.Write(seq[i]))
                            throw new IOException(string.Format("Arctis 5 write failed at report {0}/{1} ({2})", i + 1, seq.Count, Zones[z].Name));
                    lastSent = DateTime.UtcNow;
                    return;
                }
                catch (IOException e) { Close(); error = e; }     // a partial transaction can't be resumed mid-sequence
            }
            lastSent = DateTime.UtcNow;
            throw error;
        }

        public override void Reconnect() { Reopen(); Forget(); }
        public override void Dispose() { Close(); }

        [SelfTest]
        public static void Packets()
        {
            var s = Sequence(1, new Rgb(10, 20, 30), 39);
            Check.That(s.Count == 6 && s.All(p => p.Length == 39 && p[0] == 0x06), "Arctis 5: six reports, padded to the output length");
            Check.That(s[0][4] == 0x22 && s[1][4] == 0x23 && s[2][7] == 10 && s[2][8] == 20 && s[2][9] == 30 && s[2][10] == 0xFF
                       && s[2][11] == 0x32 && s[3][7] == 1 && s[3][8] == 1 && s[4][5] == 0x60 && s[4][6] == 1 && s[5][5] == 0x05,
                       "Arctis 5: set-up, colour, zone, select, apply");
        }
    }

    /// <summary>Corsair's RGB hubs for LL / QL / SP RGB fans and LED strips: Lighting Node Pro, Lighting Node Core,
    /// Commander Pro and the Obsidian 1000D's built-in hub. All speak the same lighting protocol (OpenRGB's
    /// CorsairLightingNodeController, liquidctl): per channel, the red, green and blue values of up to 50 LEDs a
    /// packet, then commit. Only lighting commands are ever sent: fan speeds are never touched.
    /// shortcut: written from the protocol, not yet tried on a real hub (none on the build PC).</summary>
    public class CorsairNode : Light
    {
        public const int Vid = 0x1B1C;
        public static readonly Dictionary<int, Tuple<string, int>> Models = new Dictionary<int, Tuple<string, int>>
        {
            { 0x0C0B, Tuple.Create("Corsair Lighting Node Pro", 2) }, { 0x0C1A, Tuple.Create("Corsair Lighting Node Core", 1) },
            { 0x0C10, Tuple.Create("Corsair Commander Pro", 2) }, { 0x1D00, Tuple.Create("Corsair Obsidian 1000D", 2) },
        };
        // The hub can't tell how many fans are plugged in (iCUE asks you): 64 lights covers four LL fans per channel.
        public const int PerChannel = 64;
        const byte Software = 0x02, Direct = 0x32, Commit = 0x33, PortState = 0x38;

        HidInfo info;
        HidDevice dev;
        readonly int channels;
        public override string Link
        {
            get { return "Inside the PC · internal USB header · " + channels + " fan / strip channel" + (channels != 1 ? "s" : ""); }
        }
        public override IEnumerable<HidInfo> Infos() { return new[] { info }; }

        static HidInfo Locate(int pid) { return Hid.Enumerate(Vid, pid).FirstOrDefault(i => i.OutLen >= 64); }

        [Driver("Corsair fans")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            foreach (var m in Models)
            {
                var info = Locate(m.Key);
                if (info == null || HidDevice.InUse(info)) continue;
                try { found.Add(new CorsairNode(info, m.Value.Item1, m.Value.Item2)); }
                catch (Exception e) { App.Log(m.Value.Item1 + ": " + e.Message); }
            }
            return found;
        }

        CorsairNode(HidInfo info, string name, int channels)
        {
            this.info = info; this.channels = channels;
            Name = name; Kind = "fans"; Fps = 20; Keepalive = 2;       // the hub goes back to its own rainbow when it hears nothing for a while
            Leds = PerChannel * channels;
            for (int ch = 0; ch < channels; ch++) Zones.Add(new Zone("Channel " + (ch + 1), ch * PerChannel, PerChannel));
            dev = new HidDevice(info);
        }

        /// <summary>One channel: "this channel follows the PC", then each colour plane in chunks of 50 LEDs.
        /// Each packet is report id 0 + the 64-byte command.</summary>
        public static List<byte[]> ChannelPackets(int channel, Rgb[] colors)
        {
            var packets = new List<byte[]> { new byte[] { 0x00, PortState, (byte)channel, Software } };
            for (int plane = 0; plane < 3; plane++)
                for (int start = 0; start < colors.Length; start += 50)
                {
                    int n = Math.Min(50, colors.Length - start);
                    var p = new byte[6 + n];
                    p[1] = Direct; p[2] = (byte)channel; p[3] = (byte)start; p[4] = (byte)n; p[5] = (byte)plane;
                    for (int i = 0; i < n; i++)
                    {
                        var c = colors[start + i];
                        p[6 + i] = plane == 0 ? c.R : plane == 1 ? c.G : c.B;
                    }
                    packets.Add(p);
                }
            return packets;
        }

        public static readonly byte[] CommitPacket = { 0x00, Commit, 0xFF };

        void Send(byte[] p)
        {
            if (!dev.Write(p)) throw new IOException(Name + ": write failed (not connected)");
            dev.Read(50);                                 // every packet is answered; stay in step
        }

        public override void Frame(Rgb[] colors)
        {
            for (int ch = 0; ch < channels; ch++)
                foreach (var p in ChannelPackets(ch, colors.Skip(ch * PerChannel).Take(PerChannel).ToArray())) Send(p);
            Send(CommitPacket);
        }

        public override void Reconnect()
        {
            try { dev.Dispose(); } catch (Exception) { }
            var again = Locate(info.Pid);
            if (again == null) throw new IOException(Name + ": not connected");
            info = again;
            dev = new HidDevice(again);
        }

        public override void Dispose() { dev.Dispose(); }

        [SelfTest]
        public static void Packets()
        {
            var colors = Enumerable.Range(0, 64).Select(i => new Rgb(i, 100 + i, 200)).ToArray();
            var p = ChannelPackets(1, colors);
            Check.That(p.Count == 7 && p[0].SequenceEqual(new byte[] { 0, 0x38, 1, 0x02 }), "Corsair node: port state then 2 chunks x 3 planes");
            Check.That(p[1][1] == 0x32 && p[1][2] == 1 && p[1][3] == 0 && p[1][4] == 50 && p[1][5] == 0 && p[1][6] == 0 && p[1][55] == 49
                       && p[2][3] == 50 && p[2][4] == 14 && p[2][6] == 50 && p[3][5] == 1 && p[3][6] == 100 && p[5][5] == 2 && p[5][6] == 200,
                       "Corsair node: direct packets (channel, start, count, plane, values)");
            Check.That(CommitPacket.SequenceEqual(new byte[] { 0, 0x33, 0xFF }), "Corsair node: commit");
        }
    }
}
