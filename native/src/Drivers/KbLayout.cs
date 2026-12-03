// Where each key sits on a keyboard, and how Windows / Logitech / G HUB number the keys (kblayout.py).
// Keys are named by their HID usage (the standard USB keyboard code: A = 0x04, Esc = 0x29 ...).
// Pos gives each key's centre on a standard full-size board, in key widths (x) and rows (y).
// Provides Services "kblayout" (KbLayoutService: Pos, LogitechUsage, KeyPositions, VkToUsage) for the effects.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    public static class KbLayout
    {
        // (row y, [(HID usage or 0 for a gap, width in keys), ...]) on a standard ANSI full-size board
        static readonly double[][][] Rows =
        {
            R(0.0, 0x29, 1, 0, 1, 0x3A, 1, 0x3B, 1, 0x3C, 1, 0x3D, 1, 0, .5, 0x3E, 1, 0x3F, 1, 0x40, 1, 0x41, 1, 0, .5,
              0x42, 1, 0x43, 1, 0x44, 1, 0x45, 1, 0, .25, 0x46, 1, 0x47, 1, 0x48, 1),
            R(1.25, 0x35, 1, 0x1E, 1, 0x1F, 1, 0x20, 1, 0x21, 1, 0x22, 1, 0x23, 1, 0x24, 1, 0x25, 1, 0x26, 1, 0x27, 1,
              0x2D, 1, 0x2E, 1, 0x2A, 2, 0, .25, 0x49, 1, 0x4A, 1, 0x4B, 1, 0, .25, 0x53, 1, 0x54, 1, 0x55, 1, 0x56, 1),
            R(2.25, 0x2B, 1.5, 0x14, 1, 0x1A, 1, 0x08, 1, 0x15, 1, 0x17, 1, 0x1C, 1, 0x18, 1, 0x0C, 1, 0x12, 1, 0x13, 1,
              0x2F, 1, 0x30, 1, 0x31, 1.5, 0, .25, 0x4C, 1, 0x4D, 1, 0x4E, 1, 0, .25, 0x5F, 1, 0x60, 1, 0x61, 1, 0x57, 1),
            R(3.25, 0x39, 1.75, 0x04, 1, 0x16, 1, 0x07, 1, 0x09, 1, 0x0A, 1, 0x0B, 1, 0x0D, 1, 0x0E, 1, 0x0F, 1, 0x33, 1,
              0x34, 1, 0x28, 2.25, 0, 3.5, 0x5C, 1, 0x5D, 1, 0x5E, 1),
            R(4.25, 0xE1, 2.25, 0x1D, 1, 0x1B, 1, 0x06, 1, 0x19, 1, 0x05, 1, 0x11, 1, 0x10, 1, 0x36, 1, 0x37, 1, 0x38, 1,
              0xE5, 2.75, 0, 1.25, 0x52, 1, 0, 1.25, 0x59, 1, 0x5A, 1, 0x5B, 1, 0x58, 1),
            R(5.25, 0xE0, 1.25, 0xE3, 1.25, 0xE2, 1.25, 0x2C, 6.25, 0xE6, 1.25, 0xE7, 1.25, 0x65, 1.25, 0xE4, 1.25, 0, .25,
              0x50, 1, 0x51, 1, 0x4F, 1, 0, .25, 0x62, 2, 0x63, 1),
        };

        static double[][] R(double y, params double[] pairs)
        {
            var row = new List<double[]> { new[] { y } };
            for (int i = 0; i < pairs.Length; i += 2) row.Add(new[] { pairs[i], pairs[i + 1] });
            return row.ToArray();
        }

        /// <summary>HID usage -> (x, y) centre in key widths / rows.</summary>
        public static readonly Dictionary<int, double[]> Pos = BuildPos();

        static Dictionary<int, double[]> BuildPos()
        {
            var pos = new Dictionary<int, double[]>();
            foreach (var row in Rows)
            {
                double x = 0, y = row[0][0];
                foreach (var k in row.Skip(1))
                {
                    if (k[0] != 0) pos[(int)k[0]] = new[] { x + k[1] / 2, y };
                    x += k[1];
                }
            }
            pos[0x64] = new[] { 1.75, 4.25 };       // ISO: the extra key left of Z
            pos[0x32] = new[] { 13.25, 3.25 };      // ISO: the # key beside Enter
            return pos;
        }

        /// <summary>A Logitech per-key light id -> HID usage, or null for lights that aren't keys (logo, edges, media).
        /// Logitech numbers keys 3 below their HID usage (A = 0x01 is HID 0x04, Esc = 0x26 is HID 0x29): the G715
        /// answers to 0x00..0x4F and 0x61..0x6F, and 0x50..0x60 (HID 0x53..0x63) is exactly the number pad it lacks.</summary>
        public static int? LogitechUsage(int kid)
        {
            if (kid >= 0x01 && kid <= 0x62) return kid + 3;
            if (kid >= 0x68 && kid <= 0x6F) return kid + 0x78;     // the eight modifier keys 0x68..0x6F (HID 0xE0..0xE7)
            return null;
        }

        static bool Known(int? u) { return u.HasValue && Pos.ContainsKey(u.Value); }

        /// <summary>Each light's place on the board, (x, y) both 0..1, in the order of ids. Lights that aren't keys
        /// (edge strips, logo, media keys) go along the top edge, spread evenly, so effects still flow over them.</summary>
        public static List<double[]> KeyPositions(IList<int> ids, Func<int, int?> usageOf = null)
        {
            usageOf = usageOf ?? LogitechUsage;
            var known = ids.Select(usageOf).Where(Known).Select(u => Pos[u.Value]).ToList();
            if (known.Count == 0)
                return ids.Select((k, i) => new[] { i / (double)Math.Max(1, ids.Count - 1), 0.5 }).ToList();
            double x0 = known.Min(p => p[0]), x1 = known.Max(p => p[0]), y1 = known.Max(p => p[1]);
            var others = ids.Where(k => !Known(usageOf(k))).ToList();
            var out_ = new List<double[]>();
            foreach (var k in ids)
            {
                var u = usageOf(k);
                if (Known(u))
                {
                    var p = Pos[u.Value];
                    out_.Add(new[] { (p[0] - x0) / Math.Max(1e-6, x1 - x0), p[1] / Math.Max(1e-6, y1) });
                }
                else out_.Add(new[] { others.IndexOf(k) / (double)Math.Max(1, others.Count - 1), 0.0 });
            }
            return out_;
        }

        /// <summary>Windows virtual-key code -> HID usage (which key was pressed, for effects that answer key presses).</summary>
        public static readonly Dictionary<int, int> VkToUsage = BuildVk();

        static Dictionary<int, int> BuildVk()
        {
            var m = new Dictionary<int, int>();
            for (int i = 0; i < 26; i++) m[0x41 + i] = 0x04 + i;      // A..Z
            for (int i = 0; i < 9; i++) m[0x31 + i] = 0x1E + i;       // 1..9
            m[0x30] = 0x27;
            for (int i = 0; i < 12; i++) m[0x70 + i] = 0x3A + i;      // F1..F12
            for (int i = 0; i < 9; i++) m[0x61 + i] = 0x59 + i;       // numpad 1..9
            m[0x60] = 0x62;
            int[] rest = { 0x0D, 0x28, 0x1B, 0x29, 0x08, 0x2A, 0x09, 0x2B, 0x20, 0x2C, 0xBD, 0x2D, 0xBB, 0x2E, 0xDB, 0x2F,
                           0xDD, 0x30, 0xDC, 0x31, 0xBA, 0x33, 0xDE, 0x34, 0xC0, 0x35, 0xBC, 0x36, 0xBE, 0x37, 0xBF, 0x38,
                           0x14, 0x39, 0x2C, 0x46, 0x91, 0x47, 0x13, 0x48, 0x2D, 0x49, 0x24, 0x4A, 0x21, 0x4B, 0x2E, 0x4C,
                           0x23, 0x4D, 0x22, 0x4E, 0x27, 0x4F, 0x25, 0x50, 0x28, 0x51, 0x26, 0x52, 0x90, 0x53, 0x6F, 0x54,
                           0x6A, 0x55, 0x6D, 0x56, 0x6B, 0x57, 0x6E, 0x63, 0xE2, 0x64, 0x5D, 0x65,
                           0xA2, 0xE0, 0xA0, 0xE1, 0xA4, 0xE2, 0x5B, 0xE3, 0xA3, 0xE4, 0xA1, 0xE5, 0xA5, 0xE6, 0x5C, 0xE7 };
            for (int i = 0; i < rest.Length; i += 2) m[rest[i]] = rest[i + 1];
            return m;
        }

        [SelfTest]
        public static void Layout()
        {
            Check.That(Pos.Count == Pos.Values.Select(p => p[0] + "," + p[1]).Distinct().Count(), "kblayout: no two keys share a place");
            Check.That(Pos[0x29][0] == 0.5 && Pos[0x29][1] == 0 && Pos[0x2C][0] == 3.75 + 6.25 / 2 && Pos[0x2C][1] == 5.25,
                       "kblayout: Esc and Space sit where a full-size board has them");
            Check.That(VkToUsage.Values.All(Pos.ContainsKey), "kblayout: every Windows key has a place");
            Check.That(LogitechUsage(0x68) == 0xE0 && LogitechUsage(160) == null && LogitechUsage(0) == null
                       && LogitechUsage(0x01) == 0x04 && LogitechUsage(0x26) == 0x29 && LogitechUsage(0x4F) == 0x52,
                       "kblayout: Logitech key ids -> HID usages (A, Esc, Up, modifiers)");
            var g715 = Enumerable.Range(0x00, 0x50).Concat(Enumerable.Range(0x61, 0x0F)).ToList();
            Check.That(g715.Where(k => k != 0x00 && k != 0x2F && k != 0x61 && !(k >= 0x63 && k <= 0x67)).All(k => Known(LogitechUsage(k))),
                       "kblayout: every G715 key id has a place");
            var xy = KeyPositions(g715);
            Func<int, double[]> at = k => xy[g715.IndexOf(k)];
            Check.That(at(0x26)[0] < at(0x37)[0] && at(0x37)[0] < at(0x42)[0] && at(0x26)[1] == 0,
                       "kblayout: Esc, F1, F12 left to right on the top row");
        }
    }

    /// <summary>KbLayout for other parts (reached through Services "kblayout").</summary>
    public class KbLayoutService : IModule
    {
        public int Order { get { return 5; } }
        public void Start() { Services.Provide("kblayout", this); }
        public void Stop() { }
        public double[] Pos(int usage) { double[] p; return KbLayout.Pos.TryGetValue(usage, out p) ? p : null; }
        public int? LogitechUsage(int kid) { return KbLayout.LogitechUsage(kid); }
        public List<double[]> KeyPositions(IList<int> ids) { return KbLayout.KeyPositions(ids); }
        public int? VkToUsage(int vk) { int u; return KbLayout.VkToUsage.TryGetValue(vk, out u) ? u : (int?)null; }
    }
}
