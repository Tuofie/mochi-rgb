// Q565: the compressed 16-bit image format NZXT CAM streams to the Kraken 2024 Elite screen (assets\q565.js, in C#
// for screens Mochi draws itself). Format (seritools/q565, used by CAM):
//   "q565", width u16 LE, height u16 LE, ops..., 0xFF
//   INDEX 00iiiiii | DIFF 01rrggbb | LUMA 100ggggg rrrrbbbb | DIFF_INDEXED 101gggrr bbiiiiii | RUN 11nnnnnn
//   LITERAL 0xFE lo hi | END 0xFF. Colour array: 64 x u16, slot = (lo + hi) & 63.
using System;
using System.Linq;

namespace Mochi
{
    public static class Q565
    {
        static int Sx5(int v) { v &= 31; return v >= 16 ? v - 32 : v; }
        static int Sx6(int v) { v &= 63; return v >= 32 ? v - 64 : v; }

        /// <summary>Pixels as B,G,R,A bytes (WPF / GDI order), opaque.</summary>
        public static byte[] Encode(byte[] bgra, int W, int H)
        {
            int n = W * H;
            var o = new byte[9 + n * 3];
            o[0] = 0x71; o[1] = 0x35; o[2] = 0x36; o[3] = 0x35;
            o[4] = (byte)W; o[5] = (byte)(W >> 8); o[6] = (byte)H; o[7] = (byte)(H >> 8);
            int k = 8, prev = 0, run = 0;
            var arr = new int[64];
            for (int i = 0; i < n; i++)
            {
                int p = i << 2;
                int px = ((bgra[p + 2] & 0xF8) << 8) | ((bgra[p + 1] & 0xFC) << 3) | (bgra[p] >> 3);
                if (px == prev)
                {
                    if (++run == 62) { o[k++] = 0xFD; run = 0; }
                    continue;
                }
                if (run != 0) { o[k++] = (byte)(0xC0 | (run - 1)); run = 0; }
                int pr = prev >> 11, pg = (prev >> 5) & 63, pb = prev & 31;
                prev = px;
                int s = ((px & 255) + (px >> 8)) & 63;
                if (arr[s] == px) { o[k++] = (byte)s; continue; }
                int r = px >> 11, g = (px >> 5) & 63, b = px & 31;
                int dr = Sx5(r - pr), dg = Sx6(g - pg), db = Sx5(b - pb);
                if (dr >= -2 && dr <= 1 && dg >= -2 && dg <= 1 && db >= -2 && db <= 1)
                {
                    o[k++] = (byte)(0x40 | ((dr + 2) << 4) | ((dg + 2) << 2) | (db + 2));
                    continue;
                }
                arr[s] = px;
                int rg = dr - dg, bg = db - dg;
                if (dg >= -16 && dg <= 15 && rg >= -8 && rg <= 7 && bg >= -8 && bg <= 7)
                {
                    o[k++] = (byte)(0x80 | (dg + 16));
                    o[k++] = (byte)(((rg + 8) << 4) | (bg + 8));
                    continue;
                }
                bool done = false;
                for (int j = 0; j < 64; j++)
                {
                    if (j == s) continue;      // arr[s] now holds px itself
                    int e = arr[j];
                    int er = Sx5(r - (e >> 11)), eg = Sx6(g - ((e >> 5) & 63)), eb = Sx5(b - (e & 31));
                    if (er >= -2 && er <= 1 && eg >= -4 && eg <= 3 && eb >= -2 && eb <= 1)
                    {
                        o[k++] = (byte)(0xA0 | ((eg + 4) << 2) | (er + 2));
                        o[k++] = (byte)(((eb + 2) << 6) | j);
                        done = true;
                        break;
                    }
                }
                if (done) continue;
                o[k++] = 0xFE; o[k++] = (byte)px; o[k++] = (byte)(px >> 8);
            }
            if (run != 0) o[k++] = (byte)(0xC0 | (run - 1));
            o[k++] = 0xFF;
            var result = new byte[k];
            Buffer.BlockCopy(o, 0, result, 0, k);
            return result;
        }

        /// <summary>Only for the self-test: RGB565 pixels back out.</summary>
        public static ushort[] Decode(byte[] buf)
        {
            int W = buf[4] | (buf[5] << 8), H = buf[6] | (buf[7] << 8);
            var px = new ushort[W * H]; var arr = new int[64];
            int o = 8, i = 0, prev = 0;
            Action<int, bool> put = (v, store) => { prev = v & 0xFFFF; px[i++] = (ushort)prev; if (store) arr[((prev & 255) + (prev >> 8)) & 63] = prev; };
            Func<int, int, int, int> mk = (r, g, b) => ((r & 31) << 11) | ((g & 63) << 5) | (b & 31);
            while (o < buf.Length)
            {
                int t = buf[o++];
                if (t == 0xFF) break;
                if (t == 0xFE) { put(buf[o] | (buf[o + 1] << 8), true); o += 2; }
                else if ((t & 0xC0) == 0xC0) { for (int c = (t & 63) + 1; c > 0; c--) px[i++] = (ushort)prev; }
                else if ((t & 0xC0) == 0x00) put(arr[t & 63], false);
                else if ((t & 0xC0) == 0x40) put(mk((prev >> 11) + ((t >> 4) & 3) - 2, ((prev >> 5) & 63) + ((t >> 2) & 3) - 2, (prev & 31) + (t & 3) - 2), false);
                else if ((t & 0xE0) == 0x80)
                {
                    int t2 = buf[o++], dg = (t & 31) - 16;
                    put(mk((prev >> 11) + dg + (t2 >> 4) - 8, ((prev >> 5) & 63) + dg, (prev & 31) + dg + (t2 & 15) - 8), true);
                }
                else
                {
                    int t2 = buf[o++], e = arr[t2 & 63];
                    put(mk((e >> 11) + (t & 3) - 2, ((e >> 5) & 63) + ((t >> 2) & 7) - 4, (e & 31) + (t2 >> 6) - 2), true);
                }
            }
            return px;
        }

        [SelfTest]
        public static void RoundTrip()
        {
            const int W = 64, H = 48;
            var rnd = new Random(7); var bgra = new byte[W * H * 4];
            for (int i = 0; i < W * H; i++)
            {
                int y = i / W;     // runs, gradients and noise: every op gets used
                byte v = (byte)(y < 10 ? 40 : y < 25 ? (i % W) * 4 : rnd.Next(256));
                bgra[i * 4] = v; bgra[i * 4 + 1] = (byte)(y < 25 ? v / 2 : rnd.Next(256)); bgra[i * 4 + 2] = (byte)(255 - v); bgra[i * 4 + 3] = 255;
            }
            var back = Decode(Encode(bgra, W, H));
            bool same = Enumerable.Range(0, W * H).All(i => back[i] == (((bgra[i * 4 + 2] & 0xF8) << 8) | ((bgra[i * 4 + 1] & 0xFC) << 3) | (bgra[i * 4] >> 3)));
            Check.That(same, "Q565: native encoder round-trips every pixel");
        }
    }
}
