// Razer Chroma "extended matrix": the language shared by Razer's current mice, keyboards and accessories.
// Known models get their exact layout; any other Razer device is asked read-only questions ("who are you?",
// "do you have lights?") and lit with one colour if it answers. Nothing is ever saved to the device.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Mochi
{
    public class Razer : Light
    {
        public const int Vid = 0x1532;

        public class Model
        {
            public string Name, Kind; public int Rows, Cols; public bool Breathing;
            public Model(string name, string kind, int rows, int cols, bool breathing)
            { Name = name; Kind = kind; Rows = rows; Cols = cols; Breathing = breathing; }
        }

        public static readonly Dictionary<int, Model> Models = new Dictionary<int, Model>
        {
            { 0x0099, new Model("Razer Basilisk V3", "mouse", 1, 11, false) },
            { 0x0F1D, new Model("Razer Mouse Bungee V3 Chroma", "accessory", 1, 8, true) },
            // shortcut: Huntsman Mini layout from public protocol notes, not yet tried on a real one.
            { 0x0257, new Model("Razer Huntsman Mini", "keyboard", 5, 15, true) },
        };

        // The collection each known model answers on best (interface, usage page, usage), from devices.Razer.MODELS
        static readonly Dictionary<int, int[]> Preferred = new Dictionary<int, int[]>
        {
            { 0x0099, new[] { 3, 0x0C, 0x01 } }, { 0x0F1D, new[] { 0, 0x01, 0x02 } }, { 0x0257, new[] { 0, 0x01, 0x06 } },
        };

        static bool IsPreferred(HidInfo i)
        {
            int[] p;
            return Preferred.TryGetValue(i.Pid, out p) && i.Interface == p[0] && i.UsagePage == p[1] && i.Usage == p[2];
        }

        static readonly byte[] Transactions = { 0x1F, 0x3F, 0xFF };

        public HidDevice Dev;
        public readonly byte Transaction;
        public readonly Model Layout;
        public readonly bool Matrix;          // false: a model Mochi has no layout for: one colour for all of it
        Rgb? lastSolid;

        public override string Link { get { return Links.Usb(Dev.Info); } }
        public override IEnumerable<HidInfo> Infos() { return new[] { Dev.Info }; }

        Razer(HidDevice dev, byte transaction, Model model, bool matrix)
        {
            Dev = dev; Transaction = transaction; Layout = model; Matrix = matrix;
            Name = model.Name; Kind = model.Kind; Leds = model.Rows * model.Cols; Fps = matrix ? 25 : 10;
            if (model.Name == "Razer Basilisk V3")
                Zones = new List<Zone> { new Zone("Scroll wheel", 0, 1), new Zone("Logo", 1, 1), new Zone("Underglow", 2, Leds - 2) };
            else if (Kind == "keyboard") Zones = new List<Zone> { new Zone("Keys", 0, Leds) };
            else if (model.Cols > 1) Zones = new List<Zone> { new Zone("Left side", 0, Leds / 2), new Zone("Right side", Leds / 2, Leds - Leds / 2) };
            else Zones = new List<Zone> { new Zone("All", 0, 1) };
            Natives = model.Breathing ? new[] { "Static", "Breathing", "Spectrum", "Wave" } : new[] { "Static", "Spectrum", "Wave" };
            Aliases = new Dictionary<string, string> { { "Starlight", "Starlight" } };
            if (Kind == "mouse") Aliases["Reactive"] = "Mouse reactive";
            if (!model.Breathing) Aliases["Breathing"] = "Breathing";
            Wake();
        }

        void Wake()
        {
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

        /// <summary>One command and its answer; settings (hwsettings) share this channel, hence the lock.</summary>
        public byte[] Send(byte cls, byte cmd, byte size, byte[] args)
        {
            lock (Lock)
            {
                var reply = Ask(Dev, Transaction, cls, cmd, size, args);
                if (reply.Length == 0) throw new IOException(Name + ": not connected");
                return reply;
            }
        }

        static bool Ok(byte[] reply, byte cls, byte cmd)
        {
            return reply.Length > 8 && reply[1] == 0x02 && reply[7] == cls && reply[8] == cmd;
        }

        [Driver("Razer")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            foreach (var group in Hid.Enumerate(Vid).Where(i => i.FeatLen >= 91).GroupBy(i => i.Pid))
            {
                if (group.Any(HidDevice.InUse)) continue;
                foreach (var info in group.OrderBy(i => IsPreferred(i) ? 0 : 1).ThenBy(i => i.Interface))
                {
                    HidDevice dev = null;
                    try
                    {
                        dev = new HidDevice(info);
                        foreach (var t in Transactions)
                        {
                            if (!Ok(Ask(dev, t, 0x00, 0x81, 0x02, new byte[0]), 0x00, 0x81)) continue;            // firmware?
                            Model model;
                            bool known = Models.TryGetValue(info.Pid, out model);
                            bool lit = Ok(Ask(dev, t, 0x0F, 0x84, 0x03, new byte[] { 0, 0, 0 }), 0x0F, 0x84);    // lights?
                            if (!known && !lit) { App.Log(string.Format("Razer {0:X4} ({1}): answers, but has no lights", info.Pid, info.Product)); break; }
                            if (!known) model = new Model(string.IsNullOrEmpty(info.Product) ? string.Format("Razer device {0:X4}", info.Pid) : info.Product,
                                                          info.UsagePage == 1 && info.Usage == 6 ? "keyboard" : "accessory", 1, 1, false);
                            found.Add(new Razer(dev, t, model, known));
                            dev = null;
                            break;
                        }
                        // A known model on its own control channel that didn't answer the version query (the Basilisk V3
                        // can stay quiet there): use it like the Python app did, with the usual transaction id.
                        Model listed;
                        if (dev != null && Models.TryGetValue(info.Pid, out listed) && (IsPreferred(info) || !group.Any(IsPreferred)))
                        {
                            App.Log(listed.Name + ": no answer to the version query; using it anyway");
                            found.Add(new Razer(dev, 0x1F, listed, true));
                            dev = null;
                        }
                    }
                    catch (Exception e) { App.Log("Razer " + info.Pid.ToString("X4") + ": " + e.Message); }
                    finally { if (dev != null) dev.Dispose(); }
                    if (found.Any(f => ((Razer)f).Dev.Info.Pid == info.Pid)) break;
                }
            }
            return found;
        }

        public override void Reconnect()
        {
            lock (Lock)
            {
                try { Dev.Dispose(); } catch (Exception) { }
                var info = Hid.Enumerate(Vid, Dev.Info.Pid).FirstOrDefault(i => i.FeatLen >= 91 && i.Interface == Dev.Info.Interface
                                                                                && i.UsagePage == Dev.Info.UsagePage && i.Usage == Dev.Info.Usage);
                if (info == null) throw new IOException(Name + ": not connected");
                Dev = new HidDevice(info);
                CurrentNative = null;
                lastSolid = null;
                Wake();
            }
        }

        public override bool AllowsNative(string effect, int brightness, double speed)
        {
            return (effect != "Spectrum" && effect != "Wave") || brightness == 100;
        }

        public override void Native(NativeSpec spec)
        {
            if (spec == null) { CurrentNative = null; return; }        // the next frame switches back to custom mode
            if (spec.Equals(CurrentNative)) return;
            var c1 = spec.Color1; var c2 = spec.Color2;
            byte sp = (byte)Math.Max(1, Math.Min(255, (int)(0x28 / Math.Max(0.2, spec.Speed))));
            byte size; byte[] args;
            switch (spec.Effect)
            {
                case "Static": size = 0x09; args = new byte[] { 0, 0, 0x01, 0, 0, 0x01, c1.R, c1.G, c1.B }; break;
                case "Breathing": size = 0x0C; args = new byte[] { 0, 0, 0x02, 0x02, 0, 0x02, c1.R, c1.G, c1.B, c2.R, c2.G, c2.B }; break;
                case "Spectrum": size = 0x06; args = new byte[] { 0, 0, 0x03 }; break;
                case "Wave": size = 0x06; args = new byte[] { 0, 0, 0x04, 0x01, sp }; break;
                default: throw new ArgumentException(Name + " has no built-in " + spec.Effect);
            }
            lock (Lock)
            {
                Send(0x0F, 0x04, 0x03, new byte[] { 0, 0, 255 });
                var reply = Send(0x0F, 0x02, size, args);
                if (reply.Length > 8 && reply[7] == 0x0F && reply[8] == 0x02 && reply[1] >= 3 && reply[1] <= 5)
                    throw new IOException(string.Format("{0}: firmware refused {1} (status 0x{2:X2})", Name, spec.Effect, reply[1]));
            }
            CurrentNative = spec;
        }

        public override void Frame(Rgb[] colors)
        {
            lock (Lock)
            {
                if (!Matrix)
                {
                    var c = colors.Length > 0 ? colors[0] : new Rgb();
                    if (lastSolid.HasValue && lastSolid.Value.Equals(c)) return;
                    Send(0x0F, 0x02, 0x09, new byte[] { 0, 0, 0x01, 0, 0, 0x01, c.R, c.G, c.B });     // static colour
                    lastSolid = c;
                    return;
                }
                foreach (var packet in RowPackets(Layout, colors)) Send(0x0F, 0x03, (byte)packet.Length, packet);
                Send(0x0F, 0x02, 0x0C, new byte[] { 0, 0, 0x08 });                                  // show the frame
                CurrentNative = null;
            }
        }

        /// <summary>One custom-frame packet per matrix row: [0, 0, row, first, last, r, g, b, ...].</summary>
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

        public override void Dispose() { Dev.Dispose(); }

        [SelfTest]
        public static void Packets()
        {
            var r = Report(0x1F, 0x0F, 0x02, 0x09, new byte[] { 0, 0, 1, 0, 0, 1, 10, 20, 30 });
            byte crc = 0;
            for (int i = 3; i < 89; i++) crc ^= r[i];
            Check.That(r.Length == 91 && r[2] == 0x1F && r[6] == 9 && r[7] == 0x0F && r[8] == 0x02 && r[15] == 10 && r[89] == crc,
                       "Razer: report layout and checksum");
            var rows = RowPackets(Models[0x0257], Enumerable.Repeat(new Rgb(1, 2, 3), 75).ToArray()).ToList();
            Check.That(rows.Count == 5 && rows.Select(p => (int)p[2]).SequenceEqual(new[] { 0, 1, 2, 3, 4 })
                       && rows.All(p => p.Length == 50 && p[4] == 14 && p[5] == 1 && p[6] == 2 && p[49] == 3),
                       "Razer: Huntsman Mini gets one packet per row of 15 keys");
        }
    }

    /// <summary>Nollie 8-channel ARGB fan / strip controllers: 21 lights per 65-byte packet in green-red-blue
    /// order, packet number = part + channel * 6, then 0xFF shows the frame.</summary>
    public class Nollie8 : Light
    {
        // (vendor, product) -> (name, HID interface or -1 for any)
        public static readonly Dictionary<Tuple<int, int>, Tuple<string, int>> Models = new Dictionary<Tuple<int, int>, Tuple<string, int>>
        {
            { Tuple.Create(0x16D5, 0x2A08), Tuple.Create("Nollie8", 2) },
            { Tuple.Create(0x16D5, 0x1F01), Tuple.Create("Nollie8", -1) },
            { Tuple.Create(0x16D2, 0x1F01), Tuple.Create("Nollie8", -1) },
            { Tuple.Create(0x16D5, 0x2C08), Tuple.Create("Prism 8", 2) },
            { Tuple.Create(0x3A59, 0x92A8), Tuple.Create("Nollie8 Plus", 2) },
        };
        public const int Channels = 8;
        // The controller can't tell how many lights are plugged in (up to 126 a channel).
        // shortcut: 63 covers three typical fans per channel; raise it if a channel's last lights stay dark.
        public const int PerChannel = 63;

        HidDevice dev;
        public override string Link { get { return "Inside the PC · internal USB header · 8 fan / strip channels"; } }
        public override IEnumerable<HidInfo> Infos() { return new[] { dev.Info }; }

        Nollie8(HidDevice dev, string name)
        {
            this.dev = dev; Name = name; Kind = "fans"; Leds = Channels * PerChannel; Fps = 15; Keepalive = 2;
            for (int ch = 0; ch < Channels; ch++) Zones.Add(new Zone("Channel " + (ch + 1), ch * PerChannel, PerChannel));
        }

        static HidInfo Locate(KeyValuePair<Tuple<int, int>, Tuple<string, int>> m)
        {
            return Hid.Enumerate(m.Key.Item1, m.Key.Item2)
                      .FirstOrDefault(i => i.OutLen >= 65 && (m.Value.Item2 < 0 || i.Interface == m.Value.Item2));
        }

        [Driver("Nollie")]
        public static List<Light> Find()
        {
            var found = new List<Light>();
            if (App.NoLights) return found;
            foreach (var m in Models)
            {
                var info = Locate(m);
                if (info == null || HidDevice.InUse(info)) continue;
                try { found.Add(new Nollie8(new HidDevice(info), m.Value.Item1)); }
                catch (Exception e) { App.Log(m.Value.Item1 + ": " + e.Message); }
            }
            return found;
        }

        public override void Reconnect()
        {
            try { dev.Dispose(); } catch (Exception) { }
            var m = Models.First(x => x.Key.Item1 == dev.Info.Vid && x.Key.Item2 == dev.Info.Pid);
            var info = Locate(m);
            if (info == null) throw new IOException(Name + ": not connected");
            dev = new HidDevice(info);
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

        public override void Frame(Rgb[] colors)
        {
            for (int ch = 0; ch < Channels; ch++)
                foreach (var p in Packets(ch, colors.Skip(ch * PerChannel).Take(PerChannel).ToArray()))
                    if (!dev.Write(p)) throw new IOException(Name + ": not connected");
            if (!dev.Write(new byte[] { 0x00, 0xFF })) throw new IOException(Name + ": not connected");
        }

        public override void Dispose() { dev.Dispose(); }

        [SelfTest]
        public static void Layout()
        {
            var p = Packets(2, Enumerable.Repeat(new Rgb(10, 20, 30), 22).ToArray());
            Check.That(p.Count == 2 && p[0].Length == 65 && p[0][1] == 12 && p[1][1] == 13 && p[0][2] == 20 && p[0][3] == 10
                       && p[0][4] == 30 && p[0][64] == 30 && p[1][5] == 0, "Nollie8: 21 lights a packet, green-red-blue, packet = part + channel*6");
        }
    }
}
