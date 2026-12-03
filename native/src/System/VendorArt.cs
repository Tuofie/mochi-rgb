// Original device pictures, read from the vendor apps already installed on this PC (vendor_art.py).
// Nothing is copied into Mochi RGB except into data\vendor_cache (local only): each picture is read in place
// (G HUB's device assets, SteelSeries GG's device images, PNY VelocityX's lighting page) together with where the
// lights sit on it. These pictures belong to Logitech, SteelSeries and PNY; a public release must not ship them.
// Provides Services "vendor_art": .For(Light) -> {src, w, h, by, overlays[, blend]} or null.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace Mochi
{
    public class VendorArt
    {
        static string Cache { get { return Path.Combine(App.Data, "vendor_cache"); } }

        public static int[] PngSize(byte[] head) { return new[] { ReadBE(head, 16), ReadBE(head, 20) }; }
        static int ReadBE(byte[] b, int at) { return b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]; }
        static int LE(byte[] b, int at, int n) { int v = 0; for (int i = n - 1; i >= 0; i--) v = v << 8 | b[at + i]; return v; }

        public static int[] WebpSize(byte[] d)
        {
            var tag = System.Text.Encoding.ASCII.GetString(d, 12, 4);
            if (tag == "VP8X") return new[] { 1 + LE(d, 24, 3), 1 + LE(d, 27, 3) };
            if (tag == "VP8L") { int b = LE(d, 21, 4); return new[] { (b & 0x3FFF) + 1, ((b >> 14) & 0x3FFF) + 1 }; }
            return new[] { LE(d, 26, 2) & 0x3FFF, LE(d, 28, 2) & 0x3FFF };
        }

        static int[] Size(string path)
        {
            var head = new byte[40];
            using (var f = File.OpenRead(path)) f.Read(head, 0, 40);
            return path.ToLowerInvariant().EndsWith(".webp") ? WebpSize(head) : PngSize(head);
        }

        static string pnpNames;

        /// <summary>Is a connected device's Windows name containing text (e.g. 'K/DA')? (G733 devices, read once)</summary>
        static bool WindowsDeviceNamed(string text)
        {
            if (pnpNames == null)
            {
                var names = new List<string>();
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%G733%' AND Present = TRUE"))
                        foreach (var o in s.Get()) names.Add(o["Name"] as string ?? "");
                }
                catch (Exception) { }
                pnpNames = string.Join("\n", names);
            }
            return pnpNames.ToLowerInvariant().Contains(text.ToLowerInvariant());
        }

        /// <summary>G HUB: the headset picture in your edition + the exact outline of each light zone.</summary>
        public static Dictionary<string, object> G733(Light dev)
        {
            string[] folders;
            try { folders = Directory.GetDirectories(@"C:\ProgramData\LGHUB\depots").Select(d => Path.Combine(d, "g733_0ab5")).Where(Directory.Exists).ToArray(); }
            catch (Exception) { return null; }
            if (folders.Length == 0) return null;
            var folder = folders[0];
            var edition = WindowsDeviceNamed("K/DA") ? "lol" : "black";       // the K/DA (League) edition
            string img = null, meta = null, ed = null;
            foreach (var e in new[] { edition, "black", "white", "blue", "lilac" })
            {
                img = Path.Combine(folder, "front_" + e + ".png"); meta = Path.Combine(folder, "metadata_" + e + ".json"); ed = e;
                if (File.Exists(img) && File.Exists(meta)) break;
                img = null;
            }
            if (img == null) return null;
            var wh = Size(img);
            var m = J.Obj(J.List(J.Obj(Store.Json.DeserializeObject(File.ReadAllText(meta)))["images"])[0]);
            double scale = (double)wh[0] / J.Num(J.Obj(m["origin"])["width"]);
            var overlays = new List<object>();
            var order = new Dictionary<string, int> { { "ZONE_TOP", 0 }, { "ZONE_BOTTOM", 1 } };
            foreach (var zo in J.List(m.ContainsKey("zones") ? m["zones"] : null))
            {
                var z = J.Obj(zo);
                int i; if (!order.TryGetValue(z["id"] as string ?? "", out i)) i = overlays.Count;
                foreach (var comp in J.List(z.ContainsKey("components") ? z["components"] : null))
                    foreach (var ro in J.List(J.Obj(comp).ContainsKey("renderings") ? J.Obj(comp)["renderings"] : null))
                    {
                        var r = J.Obj(ro);
                        if ((r.ContainsKey("type") ? r["type"] as string : null) != "path" || i >= dev.Zones.Count) continue;
                        var o = new Dictionary<string, object> { { "type", "path" }, { "d", r["d"] }, { "scale", scale }, { "led", dev.Zones[i].Start }, { "zone", dev.Zones[i].Name } };
                        var defs = J.Obj(r.ContainsKey("defs") ? r["defs"] : null);
                        var mask = defs.ContainsKey("mask") ? J.Obj(J.Obj(defs["mask"]).ContainsKey("circle") ? J.Obj(defs["mask"])["circle"] : null) : null;
                        var grad = defs.ContainsKey("gradient") ? J.Obj(defs["gradient"]) : null;
                        if (mask != null && mask.Count > 0 && grad != null && grad.Count > 0)      // G HUB's radial fade
                            o["fade"] = new Dictionary<string, object> { { "cx", mask["cx"] }, { "cy", mask["cy"] }, { "r", mask["r"] },
                                { "stops", J.List(grad.ContainsKey("stopColors") ? grad["stopColors"] : null).Select(s => (object)new[] { J.Obj(s)["offset"], J.Obj(s).ContainsKey("opacity") ? J.Obj(s)["opacity"] : 1 }).ToList() } };
                        overlays.Add(o);
                    }
            }
            // light editions: the colour tints the white plastic; black: the colour glows on it
            return new Dictionary<string, object> { { "src", img }, { "w", wh[0] }, { "h", wh[1] }, { "by", "Logitech G HUB" }, { "overlays", overlays },
                                                    { "blend", ed == "black" ? "screen" : "multiply" } };
        }

        /// <summary>The known GG photo, showing the left earcup with the microphone and cable.</summary>
        public static Dictionary<string, object> Arctis5(Light dev)
        {
            var img = @"C:\ProgramData\SteelSeries\GG\apps\engine\assets\loadoutImages\devices\arctis_5.webp";
            if (!File.Exists(img)) return null;
            var wh = Size(img);
            if (wh[0] == 329 && wh[1] == 500)
                return new Dictionary<string, object> { { "src", img }, { "w", 329 }, { "h", 500 }, { "by", "SteelSeries GG" }, { "overlays", new List<object>() } };
            return null;
        }

        /// <summary>VelocityX's RTX 40 lighting picture + its light-bar mask and LED positions.</summary>
        public static Dictionary<string, object> PnyGpuArt(Light dev)
        {
            var img = Path.Combine(Cache, "pny_4070ti.png");
            var maskPath = Path.Combine(Cache, "pny_4070ti_mask.svg");
            if (!(File.Exists(img) && File.Exists(maskPath)))
            {
                string src = null;
                var dir = new DirectoryInfo(App.Here);
                for (int k = 0; k < 4 && dir != null && src == null; k++, dir = dir.Parent)
                    if (Directory.Exists(Path.Combine(dir.FullName, "tools", "vx_res"))) src = Path.Combine(dir.FullName, "tools", "vx_res");
                if (src == null) return null;
                var a = Path.Combine(src, "styles_projects_led_4070ti-4070tisuper-4080-4080super-4090.png");
                var b = Path.Combine(src, "styles_projects_led_mask-4070ti-4070tisuper-4080-4080super-4090.svg");
                if (!(File.Exists(a) && File.Exists(b))) return null;
                Directory.CreateDirectory(Cache);
                File.Copy(a, img, true); File.Copy(b, maskPath, true);
            }
            var wh = Size(img);
            var paths = Regex.Matches(File.ReadAllText(maskPath), "d=\"([^\"]+)\"").Cast<Match>().Select(x => x.Groups[1].Value).ToList();
            double s = wh[0] / 898.0;                     // VelocityX lays its LEDs out on an 898-wide grid
            // Its light mask is drawn 20 grid units above where its SVG file puts it (measured on its picture).
            var xMask = new List<object> { new Dictionary<string, object> { { "d", paths[0] }, { "scale", s }, { "dy", -20 * s } } };
            var badge = paths.Count > 1 ? new List<object> { new Dictionary<string, object> { { "d", paths[1] }, { "scale", s }, { "dy", -20 * s } } } : new List<object>();
            // VelocityX's own 14-light preview: each arm of the X in thirds, inner to outer = LED 1, 2, 3, the badge in halves
            // (LED 3 left, LED 2 right). The middle fan hides the X's middle. Only the white slats take the colour.
            Func<double, double, object> rect = (x0, x1) => new object[] { x0 * s, 0, x1 * s, wh[1] };
            var hole = new object[] { 449.7 * s, 228 * s, 60 * s };
            var parts = new List<object[]>
            {
                new object[] { 0, xMask, rect(386.5, 511.5), hole }, new object[] { 1, xMask, rect(367, 386.5), null },
                new object[] { 1, xMask, rect(511.5, 531), null }, new object[] { 2, xMask, rect(0, 367), null }, new object[] { 2, xMask, rect(531, 898), null },
            };
            if (badge.Count > 0) { parts.Add(new object[] { 2, badge, rect(0, 399), null }); parts.Add(new object[] { 1, badge, rect(399, 898), null }); }
            var overlays = parts.Where(p => (int)p[0] < dev.Zones.Count).Select(p => (object)new Dictionary<string, object>
                { { "type", "region" }, { "clip", p[1] }, { "rect", p[2] }, { "hole", p[3] }, { "led", p[0] }, { "zone", dev.Zones[(int)p[0]].Name } }).ToList();
            return new Dictionary<string, object> { { "src", img }, { "w", wh[0] }, { "h", wh[1] }, { "by", "PNY VelocityX" }, { "overlays", overlays } };
        }

        public Dictionary<string, object> For(Light dev)
        {
            try
            {
                if (dev.Name.StartsWith("Logitech G733")) return G733(dev);
                if (dev.Name.StartsWith("SteelSeries Arctis 5")) return Arctis5(dev);
                if (dev.Kind == "gpu") return PnyGpuArt(dev);
            }
            catch (Exception) { }        // no picture is fine: Mochi's drawing is used
            return null;
        }

        [SelfTest]
        public static void Sizes()
        {
            var png = new byte[40]; png[18] = 0x03; png[19] = 0x82; png[23] = 0x64;
            var x = new byte[40]; System.Text.Encoding.ASCII.GetBytes("VP8X").CopyTo(x, 12); x[24] = 0x48; x[25] = 0x01; x[27] = 0xF3; x[28] = 0x01;
            Check.That(PngSize(png)[0] == 898 && PngSize(png)[1] == 100 && WebpSize(x)[0] == 329 && WebpSize(x)[1] == 500, "Vendor art: PNG and WebP sizes from their headers");
        }
    }
}
