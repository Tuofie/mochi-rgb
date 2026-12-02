// Lighting drivers, organised by brand. Every driver is Mochi's own code, written from each brand's
// published protocol facts. Nothing is ever saved to a device: unplugging it brings its own lighting back.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Mochi
{
    public struct Rgb
    {
        public byte R, G, B;
        public Rgb(int r, int g, int b) { R = Clamp(r); G = Clamp(g); B = Clamp(b); }
        static byte Clamp(int v) { return (byte)Math.Max(0, Math.Min(255, v)); }
        public Rgb Scale(double k) { return new Rgb((int)(R * k), (int)(G * k), (int)(B * k)); }
        public override string ToString() { return string.Format("#{0:X2}{1:X2}{2:X2}", R, G, B); }
        public static Rgb Parse(string hex)
        {
            hex = (hex ?? "").TrimStart('#');
            if (hex.Length != 6) throw new FormatException("colour must look like #00FF66");
            return new Rgb(Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16),
                           Convert.ToInt32(hex.Substring(4, 2), 16));
        }
    }

    public class Zone
    {
        public string Name; public int Start, Count;
        public Zone(string name, int start, int count) { Name = name; Start = start; Count = count; }
    }

    /// <summary>One lit device. Mochi draws every effect and sends whole frames.</summary>
    public interface ILight : IDisposable
    {
        string Name { get; }
        string Kind { get; }
        int Leds { get; }
        int Fps { get; }
        List<Zone> Zones { get; }
        void Frame(Rgb[] colors);
    }

    // ---------------------------------------------------------------------------------------------- Razer
    /// <summary>Razer Chroma's "extended matrix" language, shared by its current mice, keyboards and accessories.</summary>
    public class Razer : ILight
    {
        public const int Vid = 0x1532;

        public class Model
        {
            public string Name, Kind; public int Rows, Cols;
            public Model(string name, string kind, int rows, int cols) { Name = name; Kind = kind; Rows = rows; Cols = cols; }
        }

        // Known layouts. Other Razer devices are still found by asking them (see Probe).
        public static readonly Dictionary<int, Model> Models = new Dictionary<int, Model>
        {
            { 0x0099, new Model("Razer Basilisk V3", "mouse", 1, 11) },
            { 0x0F1D, new Model("Razer Mouse Bungee V3 Chroma", "accessory", 1, 8) },
            // shortcut: Huntsman Mini layout from public protocol notes, not yet tried on a real one.
            { 0x0257, new Model("Razer Huntsman Mini", "keyboard", 5, 15) },
        };

        static readonly byte[] Transactions = { 0x1F, 0x3F, 0xFF };

        readonly HidDevice dev;
        readonly byte transaction;
        readonly Model model;
        readonly bool matrix;          // false: a Razer Mochi has no layout for: one colour for the whole device
        Rgb? lastSolid;
        readonly List<Zone> zones;

        public string Name { get { return model.Name; } }
        public string Kind { get { return model.Kind; } }
        public int Leds { get { return model.Rows * model.Cols; } }
        public int Fps { get { return matrix ? 25 : 10; } }
        public List<Zone> Zones { get { return zones; } }

        Razer(HidDevice dev, byte transaction, Model model, bool matrix)
        {
            this.dev = dev; this.transaction = transaction; this.model = model; this.matrix = matrix;
            zones = new List<Zone> { new Zone(model.Kind == "keyboard" ? "Keys" : "All", 0, Leds) };
            Send(0x00, 0x04, 0x02, new byte[] { 0, 0 });          // normal mode (Synapse leaves "driver mode")
            Send(0x0F, 0x04, 0x03, new byte[] { 0, 0, 255 });     // full brightness: Mochi scales colours itself
        }

        public static byte[] Report(byte transaction, byte cls, byte cmd, byte size, byte[] args)
        {
            var buf = new byte[91];
            buf[2] = transaction; buf[6] = size; buf[7] = cls; buf[8] = cmd;
            Array.Copy(args, 0, buf, 9, Math.Min(args.Length, 80));
            byte crc = 0;
            for (int i = 3; i < 89; i++) crc ^= buf[i];
            buf[89] = crc;
            return buf;
        }

        static byte[] Ask(HidDevice dev, byte transaction, byte cls, byte cmd, byte size, byte[] args)
        {
            Thread.Sleep(2);
            if (!dev.SetFeature(Report(transaction, cls, cmd, size, args))) return new byte[0];
            Thread.Sleep(5);
            return dev.GetFeature(0);
        }

        byte[] Send(byte cls, byte cmd, byte size, byte[] args)
        {
            var reply = Ask(dev, transaction, cls, cmd, size, args);
            if (reply.Length == 0) throw new System.IO.IOException(Name + ": not connected");
            return reply;
        }

        static bool Ok(byte[] reply, byte cls, byte cmd)
        {
            return reply.Length > 8 && reply[1] == 0x02 && reply[7] == cls && reply[8] == cmd;
        }

        /// <summary>"Who are you?": only read-only questions. A device that answers the lighting question
        /// gets lit even if Mochi has never seen its model.</summary>
        public static List<ILight> Find(Action<string> log)
        {
            var found = new List<ILight>();
            foreach (var group in Hid.Enumerate(Vid).Where(i => i.FeatLen >= 91).GroupBy(i => i.Pid))
            {
                if (group.Any(HidDevice.InUse)) continue;
                foreach (var info in group.OrderBy(i => i.Interface))
                {
                    HidDevice dev = null;
                    try
                    {
                        dev = new HidDevice(info);
                        foreach (var t in Transactions)
                        {
                            if (!Ok(Ask(dev, t, 0x00, 0x81, 0x02, new byte[0]), 0x00, 0x81)) continue;   // firmware
                            Model model;
                            bool known = Models.TryGetValue(info.Pid, out model);
                            bool lit = Ok(Ask(dev, t, 0x0F, 0x84, 0x03, new byte[] { 0, 0, 0 }), 0x0F, 0x84); // brightness
                            if (!known && !lit) { log(string.Format("Razer {0:X4}: answers, but has no lights", info.Pid)); break; }
                            if (!known) model = new Model(string.Format("Razer device {0:X4}", info.Pid),
                                                          info.UsagePage == 1 && info.Usage == 6 ? "keyboard" : "accessory", 1, 1);
                            found.Add(new Razer(dev, t, model, known));
                            dev = null;
                            break;
                        }
                    }
                    catch (Exception e) { log("Razer " + info.Pid.ToString("X4") + ": " + e.Message); }
                    finally { if (dev != null) dev.Dispose(); }
                    if (found.Any(f => ((Razer)f).dev.Info.Pid == info.Pid)) break;
                }
            }
            return found;
        }

        public void Frame(Rgb[] colors)
        {
            if (!matrix)
            {
                var c = colors.Length > 0 ? colors[0] : new Rgb();
                if (lastSolid.HasValue && lastSolid.Value.Equals(c)) return;
                Send(0x0F, 0x02, 0x09, new byte[] { 0, 0, 0x01, 0, 0, 0x01, c.R, c.G, c.B });     // static colour
                lastSolid = c;
                return;
            }
            foreach (var packet in FramePackets(colors)) Send(0x0F, 0x03, (byte)(packet.Length), packet);
            Send(0x0F, 0x02, 0x0C, new byte[] { 0, 0, 0x08 });                                  // show the frame
        }

        /// <summary>One custom-frame packet per matrix row: [0, 0, row, first, last, r, g, b, ...].</summary>
        public IEnumerable<byte[]> FramePackets(Rgb[] colors)
        {
            return RowPackets(model, colors);
        }

        public static IEnumerable<byte[]> RowPackets(Model model, Rgb[] colors)
        {
            for (int row = 0; row < model.Rows; row++)
            {
                var p = new byte[5 + model.Cols * 3];
                p[2] = (byte)row; p[4] = (byte)(model.Cols - 1);
                for (int c = 0; c < model.Cols; c++)
                {
                    int i = row * model.Cols + c;
                    if (i >= colors.Length) break;
                    p[5 + 3 * c] = colors[i].R; p[6 + 3 * c] = colors[i].G; p[7 + 3 * c] = colors[i].B;
                }
                yield return p;
            }
        }

        public void Dispose() { dev.Dispose(); }
    }

    // ---------------------------------------------------------------------------------------------- Nollie
    /// <summary>Nollie 8-channel ARGB fan / strip controllers: 21 lights per 65-byte packet in green-red-blue
    /// order, packet number = part + channel * 6, then 0xFF shows the frame.</summary>
    public class Nollie8 : ILight
    {
        // (vendor, product) -> (name, HID interface or -1 for any)
        public static readonly Dictionary<Tuple<int, int>, Tuple<string, int>> Models =
            new Dictionary<Tuple<int, int>, Tuple<string, int>>
        {
            { Tuple.Create(0x16D5, 0x2A08), Tuple.Create("Nollie8", 2) },
            { Tuple.Create(0x16D5, 0x1F01), Tuple.Create("Nollie8", -1) },
            { Tuple.Create(0x16D2, 0x1F01), Tuple.Create("Nollie8", -1) },
            { Tuple.Create(0x16D5, 0x2C08), Tuple.Create("Prism 8", 2) },
            { Tuple.Create(0x3A59, 0x92A8), Tuple.Create("Nollie8 Plus", 2) },
        };
        public const int Channels = 8;
        // The controller can't tell how many lights are plugged in (up to 126 a channel).
        // shortcut: 63 covers three typical fans per channel; a per-channel count setting comes with the UI port.
        public const int PerChannel = 63;

        readonly HidDevice dev;
        readonly string name;
        readonly List<Zone> zones = new List<Zone>();

        public string Name { get { return name; } }
        public string Kind { get { return "fans"; } }
        public int Leds { get { return Channels * PerChannel; } }
        public int Fps { get { return 15; } }
        public List<Zone> Zones { get { return zones; } }

        Nollie8(HidDevice dev, string name)
        {
            this.dev = dev; this.name = name;
            for (int ch = 0; ch < Channels; ch++) zones.Add(new Zone("Channel " + (ch + 1), ch * PerChannel, PerChannel));
        }

        public static List<ILight> Find(Action<string> log)
        {
            var found = new List<ILight>();
            foreach (var m in Models)
            {
                var info = Hid.Enumerate(m.Key.Item1, m.Key.Item2)
                              .FirstOrDefault(i => i.OutLen >= 65 && (m.Value.Item2 < 0 || i.Interface == m.Value.Item2));
                if (info == null || HidDevice.InUse(info)) continue;
                try { found.Add(new Nollie8(new HidDevice(info), m.Value.Item1)); }
                catch (Exception e) { log(m.Value.Item1 + ": " + e.Message); }
            }
            return found;
        }

        public static List<byte[]> Packets(int channel, Rgb[] colors)
        {
            var packets = new List<byte[]>();
            for (int part = 0; part * 21 < colors.Length; part++)
            {
                var buf = new byte[65];
                buf[1] = (byte)(part + channel * 6);
                for (int i = 0; i < 21 && part * 21 + i < colors.Length; i++)
                {
                    var c = colors[part * 21 + i];
                    buf[2 + 3 * i] = c.G; buf[3 + 3 * i] = c.R; buf[4 + 3 * i] = c.B;
                }
                packets.Add(buf);
            }
            return packets;
        }

        public void Frame(Rgb[] colors)
        {
            for (int ch = 0; ch < Channels; ch++)
            {
                var part = colors.Skip(ch * PerChannel).Take(PerChannel).ToArray();
                foreach (var p in Packets(ch, part))
                    if (!dev.Write(p)) throw new System.IO.IOException(name + ": not connected");
            }
            if (!dev.Write(new byte[] { 0x00, 0xFF })) throw new System.IO.IOException(name + ": not connected");
        }

        public void Dispose() { dev.Dispose(); }
    }

    public static class Devices
    {
        /// <summary>Every brand driver, one at a time; one failing brand never stops the others.</summary>
        public static readonly List<Func<Action<string>, List<ILight>>> Brands =
            new List<Func<Action<string>, List<ILight>>> { Razer.Find, Nollie8.Find };

        public static List<ILight> Discover(Action<string> log, ICollection<string> skip)
        {
            var all = new List<ILight>();
            foreach (var brand in Brands)
            {
                try
                {
                    foreach (var d in brand(log))
                    {
                        if (skip.Contains(d.Name)) d.Dispose();
                        else all.Add(d);
                    }
                }
                catch (Exception e) { log("discovery: " + e.Message); }
            }
            return all;
        }
    }
}
