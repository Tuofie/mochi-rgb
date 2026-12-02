// MochiRGB.exe --selftest: byte layouts and Hypershift decisions, checked without touching any device.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    public static class Tests
    {
        static int failed;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
            if (!ok) failed++;
        }

        public static int Run()
        {
            // Razer report: transaction, size, class, command, args, XOR checksum of bytes 3..88
            var r = Razer.Report(0x1F, 0x0F, 0x02, 0x09, new byte[] { 0, 0, 1, 0, 0, 1, 10, 20, 30 });
            byte crc = 0;
            for (int i = 3; i < 89; i++) crc ^= r[i];
            Check(r.Length == 91 && r[2] == 0x1F && r[6] == 9 && r[7] == 0x0F && r[8] == 0x02 && r[15] == 10 && r[89] == crc,
                  "Razer report layout and checksum");

            var mini = Razer.Models[0x0257];
            var rows = Razer.RowPackets(mini, Enumerable.Repeat(new Rgb(1, 2, 3), 75).ToArray()).ToList();
            Check(rows.Count == 5 && rows.Select(p => (int)p[2]).SequenceEqual(new[] { 0, 1, 2, 3, 4 })
                  && rows.All(p => p.Length == 50 && p[4] == 14 && p[5] == 1 && p[6] == 2 && p[49] == 3),
                  "Huntsman Mini: one packet per row of 15 keys");

            var nollie = Nollie8.Packets(2, Enumerable.Repeat(new Rgb(10, 20, 30), 22).ToArray());
            Check(nollie.Count == 2 && nollie[0].Length == 65 && nollie[0][1] == 12 && nollie[1][1] == 13
                  && nollie[0][2] == 20 && nollie[0][3] == 10 && nollie[0][4] == 30 && nollie[0][64] == 30
                  && nollie[1][5] == 0, "Nollie8: 21 lights a packet, green-red-blue, packet = part + channel*6");

            var off = Effects.Render(new Look { Effect = "Off" }, 3, 1);
            var half = Effects.Render(new Look { Color = new Rgb(200, 100, 0), Brightness = 50 }, 1, 0)[0];
            Check(off.All(c => c.R == 0 && c.G == 0 && c.B == 0) && half.R == 100 && half.G == 50,
                  "Effects: Off is dark, brightness scales the colour");

            var cfg = new HypershiftConfig
            {
                Enabled = true, ShiftButton = "Back",
                Normal = new Dictionary<string, string> { { "Forward", "media:playpause" } },
                Shifted = new Dictionary<string, string> { { "Forward", "keys:ctrl+c" }, { "WheelUp", "media:volumeup" } },
            };
            var h = new HypershiftLogic(cfg);
            var a = h.On("Forward", true); var b = h.On("Forward", false);
            Check(a.Item1 && a.Item2 == "media:playpause" && b.Item1 && b.Item2 == null, "Hypershift: normal layer remaps and swallows");
            var s1 = h.On("Back", true); var s2 = h.On("Forward", true); h.On("Forward", false);
            var s3 = h.On("WheelUp", true); h.On("Back", false);
            var s4 = h.On("WheelUp", true);
            Check(s1.Item1 && s1.Item2 == null && s2.Item2 == "keys:ctrl+c" && s3.Item2 == "media:volumeup" && !s4.Item1,
                  "Hypershift: holding the shift button switches layers, letting go switches back");
            var left = h.On("Left", true);
            Check(!left.Item1 && left.Item2 == null, "Hypershift: unmapped buttons work as usual");
            cfg.Enabled = false;
            Check(!h.On("Forward", true).Item1, "Hypershift: off means nothing changes");

            Check(Actions.ParseKeys("ctrl+shift+esc").SequenceEqual(new ushort[] { 0x11, 0x10, 0x1B })
                  && Actions.ParseKeys("f5")[0] == 0x74, "Keys: combos and function keys");
            bool threw = false;
            try { Actions.ParseKeys("ctrl+banana"); } catch (FormatException) { threw = true; }
            Check(threw, "Keys: unknown names are refused");

            Console.WriteLine(failed == 0 ? "all checks passed" : failed + " failed");
            return failed == 0 ? 0 : 1;
        }
    }
}
