// ASUS Aura USB motherboard controller (board LEDs + RGB/ARGB headers), devices.AsusAura + adapters.AuraAdapter.
// Byte layouts follow OpenRGB's Aura USB controller. Mochi runs it in direct mode (0x40): nothing is saved to
// the controller, so unplugging power brings back the board's own lighting.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Mochi
{
    public class Aura : Light
    {
        public const int Vid = 0x0B05;
        // The four generations of ASUS's on-board Aura USB controller (same protocol; product ids as listed by
        // OpenRGB's Aura USB mainboard driver). The build PC has 0x19AF.
        public static readonly int[] Pids = { 0x19AF, 0x1AA6, 0x1939, 0x18F3 };
        public const int HeaderLeds = 60;
        // The chip's own effects; mode number = index + 1
        public static readonly string[] Modes = { "Static", "Breathing", "Flashing", "Spectrum cycle", "Rainbow",
            "Spectrum breathing", "Chase fade", "Spectrum chase fade", "Chase", "Spectrum chase", "Spectrum wave",
            "Chase rainbow pulse", "Random flicker" };

        public class ChipZone
        {
            public string Label; public int Channel, Start, Count;
            public ChipZone(string label, int channel, int start, int count) { Label = label; Channel = channel; Start = start; Count = count; }
        }

        HidInfo info;
        HidDevice dev;
        public string Version = "";
        List<ChipZone> chip = new List<ChipZone>();
        int boardLeds, headers;

        public override string Link
        {
            get { return Links.Usb(info) + (headers > 0 ? " · " + headers + " ARGB header" + (headers != 1 ? "s" : "") : ""); }
        }
        public override IEnumerable<HidInfo> Infos() { return new[] { info }; }

        static HidInfo Locate()
        {
            foreach (var pid in Pids)
            {
                var infos = Hid.Enumerate(Vid, pid);
                var best = infos.FirstOrDefault(i => i.UsagePage == 0xFF72 && i.Usage == 0xA1)
                           ?? infos.FirstOrDefault(i => i.OutLen == 65 && i.UsagePage >= 0xFF00);
                if (best != null) return best;
            }
            return null;
        }

        [Driver("ASUS")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            var info = Locate();
            if (info == null || HidDevice.InUse(info)) return found;
            try { found.Add(new Aura(info)); }
            catch (Exception e) { App.Log("ASUS: " + e.Message); }
            return found;
        }

        Aura(HidInfo info)
        {
            this.info = info;
            Name = "ASUS motherboard"; Kind = "motherboard"; Fps = 30; Keepalive = 2; Natives = Modes;
            dev = new HidDevice(info);
            try { Connect(); DirectMode(); }
            catch { dev.Dispose(); throw; }
        }

        byte[] Ask(byte cmd, byte reply)
        {
            dev.Write(new byte[] { 0xEC, cmd });
            for (int i = 0; i < 10; i++)
            {
                var r = dev.Read(300);
                if (r.Length > 1 && r[0] == 0xEC && r[1] == reply) return r;
            }
            throw new IOException(string.Format("ASUS Aura: no reply to 0x{0:X2}", cmd));
        }

        void Connect()
        {
            var fw = Ask(0x82, 0x02);
            var raw = fw.Skip(2).Take(16).TakeWhile(b => b != 0).ToArray();
            Version = Encoding.ASCII.GetString(raw);
            var table = Ask(0xB0, 0x30).Skip(4).Take(60).ToArray();
            if (table.Length < 0x1E) throw new IOException("ASUS Aura: short configuration table");
            dev.Write(new byte[] { 0xEC, 0x52, 0x53, 0x00, 0x01 });       // same init OpenRGB sends
            chip = Layout(Version, table);
            var board = chip.FirstOrDefault(z => z.Label == "Motherboard");
            boardLeds = board != null ? board.Count : 0;
            headers = chip.Count(z => z.Label != "Motherboard");
            Leds = boardLeds + HeaderLeds * headers;
            Zones = new List<Zone>();
            if (boardLeds > 0) Zones.Add(new Zone("Motherboard", 0, boardLeds));
            for (int i = 0; i < headers; i++) Zones.Add(new Zone("ARGB header " + (i + 1), boardLeds + i * HeaderLeds, HeaderLeds));
            App.Log(string.Format("ASUS Aura: firmware {0}, {1} board LEDs ({2} RGB headers), {3} ARGB headers",
                                  Version, table[0x1B], table[0x1D], table[0x02]));
        }

        /// <summary>The chip's zones from its configuration table: (label, effect channel, first LED, LED count).</summary>
        public static List<ChipZone> Layout(string version, byte[] table)
        {
            int argb = table[0x02], total = table[0x1B];
            bool ar32 = version.StartsWith("AULA3-AR32");
            var zones = new List<ChipZone>();
            int start = 0, channel = 0;
            if (total > 0)
            {
                int mb = ar32 ? argb : 0;
                if (!ar32) channel++;
                zones.Add(new ChipZone("Motherboard", mb, start, total));
                start += total;
            }
            for (int i = 0; i < argb; i++) { zones.Add(new ChipZone("ARGB header " + (i + 1), channel, start, 1)); channel++; start++; }
            return zones;
        }

        public static byte[] EffectPacket(int channel, int mode) { return new byte[] { 0xEC, 0x35, (byte)channel, 0, 0, (byte)mode }; }

        /// <summary>One colour on the board LEDs [start, start+count) (they take a colour for the colour modes).</summary>
        public static byte[] ColorPacket(int start, int count, Rgb c)
        {
            int mask = ((1 << count) - 1) << start;
            var buf = new byte[65];
            buf[0] = 0xEC; buf[1] = 0x36; buf[2] = (byte)(mask >> 8); buf[3] = (byte)(mask & 0xFF);
            for (int k = 0; k < count; k++) { int o = 5 + 3 * (start + k); buf[o] = c.R; buf[o + 1] = c.G; buf[o + 2] = c.B; }
            return buf;
        }

        /// <summary>Direct-mode colours: 20 LEDs a packet, the last one flagged 0x80 on the channel byte.</summary>
        public static List<byte[]> DirectPackets(int channel, Rgb[] colors)
        {
            var packets = new List<byte[]>();
            for (int start = 0; start < colors.Length; start += 20)
            {
                int n = Math.Min(20, colors.Length - start);
                bool last = start + 20 >= colors.Length;
                var buf = new byte[65];
                buf[0] = 0xEC; buf[1] = 0x40; buf[2] = (byte)(channel | (last ? 0x80 : 0)); buf[3] = (byte)start; buf[4] = (byte)n;
                for (int i = 0; i < n; i++) { var c = colors[start + i]; buf[5 + 3 * i] = c.R; buf[6 + 3 * i] = c.G; buf[7 + 3 * i] = c.B; }
                packets.Add(buf);
            }
            return packets;
        }

        void Write(byte[] data)
        {
            if (!(dev.Write(data) || dev.Write(data)))           // one quick retry for a busy bus
                throw new IOException("ASUS Aura: write failed (not connected)");
        }

        void DirectMode() { foreach (var z in chip) Write(EffectPacket(z.Channel, 0xFF)); }      // effect: direct

        public override void Reconnect()
        {
            try { dev.Dispose(); } catch (Exception) { }
            var again = Locate();
            if (again == null) throw new IOException("ASUS Aura: not connected");
            info = again;
            dev = new HidDevice(again);
            Connect();
            CurrentNative = null;
            DirectMode();
        }

        public override void Native(NativeSpec spec)
        {
            if (spec == null)
            {
                if (CurrentNative != null) { DirectMode(); CurrentNative = null; }     // back to direct mode for Mochi's own effects
                return;
            }
            if (spec.Equals(CurrentNative)) return;
            int mode = Array.IndexOf(Modes, spec.Effect) + 1;
            if (mode == 0) throw new ArgumentException("ASUS motherboard has no built-in " + spec.Effect);
            foreach (var z in chip)
            {
                Write(EffectPacket(z.Channel, mode));
                if (z.Start + z.Count <= 16) Write(ColorPacket(z.Start, z.Count, spec.Color1));
            }
            CurrentNative = spec;
        }

        static Rgb[] Slice(Rgb[] colors, int start, int count)
        {
            return colors.Skip(start).Take(count).ToArray();
        }

        public override void Frame(Rgb[] colors)
        {
            if (boardLeds > 0) foreach (var p in DirectPackets(0x04, Slice(colors, 0, boardLeds))) Write(p);
            for (int i = 0; i < headers; i++)
                foreach (var p in DirectPackets(i, Slice(colors, boardLeds + i * HeaderLeds, HeaderLeds))) Write(p);
        }

        public override void Dispose() { dev.Dispose(); }

        [SelfTest]
        public static void Packets()
        {
            var table = new byte[60];
            table[0x02] = 3; table[0x1B] = 7;
            var z = Layout("AULA3-6K75", table);
            Check.That(z.Count == 4 && z[0].Label == "Motherboard" && z[0].Channel == 0 && z[0].Count == 7
                       && z[1].Channel == 1 && z[1].Start == 7 && z[3].Channel == 3 && z[3].Start == 9,
                       "Aura: board then ARGB headers on their own channels");
            var ar = Layout("AULA3-AR32-0207", table);
            Check.That(ar[0].Channel == 3 && ar[1].Channel == 0, "Aura: AR32 chips put the board after the headers");
            var d = DirectPackets(2, Enumerable.Repeat(new Rgb(1, 2, 3), 45).ToArray());
            Check.That(d.Count == 3 && d[0][2] == 2 && d[1][3] == 20 && d[2][2] == 0x82 && d[2][4] == 5
                       && d[0][5] == 1 && d[0][64] == 3 && d.All(p => p.Length == 65 && p[0] == 0xEC && p[1] == 0x40),
                       "Aura: direct packets of 20 LEDs, last one flagged");
            var c = ColorPacket(2, 3, new Rgb(9, 8, 7));
            Check.That(c[1] == 0x36 && c[2] == 0 && c[3] == 0x1C && c[11] == 9 && c[19] == 7 && c[20] == 0,
                       "Aura: colour packet mask and LED offsets");
            Check.That(EffectPacket(1, 0xFF).SequenceEqual(new byte[] { 0xEC, 0x35, 1, 0, 0, 0xFF }), "Aura: effect packet (direct)");
        }
    }
}
