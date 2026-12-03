// Hardware inventory and lighting control status for devices Windows reports (scan.py).
// Mochi reads USB HID descriptors with zero access, Windows' component inventory (WMI) and, when asked, lights on
// the home network. It sends no lighting commands. Each row has its source, confidence, how it reaches the PC
// and a status:
//   working      a matching lighting device is running in Mochi
//   supported    a known direct model, without a running device
//   detected     inventory only, with no confirmed lighting provider
// API: GET /api/scan (the last scan; one without the network if none ran yet), POST /api/scan (a full scan, network
// included), /api/state "scan". Provides Services "scan" (ScanModule: Last, Run(bool network)).
// Uses Services "lighting" (.Devices: the running lights) and "netlights" (.Discover() -> [{name, brand, ip, how}]),
// both optional. OpenRGB isn't asked: Mochi doesn't depend on other apps.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mochi
{
    public static class Scan
    {
        // Brands that make RGB gear, by USB vendor id.
        public static readonly Dictionary<int, string> Brands = new Dictionary<int, string>
        {
            { 0x046D, "Logitech" }, { 0x1532, "Razer" }, { 0x1B1C, "Corsair" }, { 0x1038, "SteelSeries" }, { 0x0951, "HyperX" },
            { 0x03F0, "HP" }, { 0x0B05, "ASUS" }, { 0x1E71, "NZXT" }, { 0x1462, "MSI" }, { 0x048D, "Gigabyte (ITE)" },
            { 0x1044, "Gigabyte" }, { 0x2516, "Cooler Master" }, { 0x264A, "Thermaltake" }, { 0x3842, "EVGA" }, { 0x0CF2, "Lian Li" },
            { 0x1E7D, "Roccat" }, { 0x258A, "Glorious" }, { 0x31E3, "Wooting" }, { 0x04D9, "Ducky" }, { 0x0FD9, "Elgato" },
            { 0x3434, "Keychron" }, { 0x2433, "Asetek" }, { 0x1A2C, "Redragon" }, { 0x320F, "Glorious" }, { 0x0738, "Mad Catz" },
            { 0x1EA7, "Sharkoon" }, { 0x2EA8, "Lian Li" }, { 0x3633, "Endgame Gear" },
        };

        static long K(int vid, int pid) { return ((long)vid << 16) | (uint)pid; }

        // Models Mochi drives: (vendor, product) -> (model, the name it has in the Devices list).
        // null name: a shared receiver whose connected peripheral is identified by a running device.
        public static readonly Dictionary<long, string[]> Supported = BuildSupported();
        static readonly HashSet<long> QuadcastIds = new HashSet<long>(QuadCast.Ids.Select(i => K(i[0], i[1])));

        static Dictionary<long, string[]> BuildSupported()
        {
            var s = new Dictionary<long, string[]>
            {
                { K(0x0B05, 0x19AF), new[] { "ASUS Aura motherboard lighting", "ASUS motherboard" } },
                { K(0x1532, 0x0099), new[] { "Razer Basilisk V3", "Razer Basilisk V3" } },
                { K(0x1532, 0x0F1D), new[] { "Razer Mouse Bungee V3 Chroma", "Razer Mouse Bungee V3 Chroma" } },
                { K(0x1532, 0x0257), new[] { "Razer Huntsman Mini", "Razer Huntsman Mini" } },
                { K(0x16D5, 0x2A08), new[] { "Nollie8 (fan lights)", "Nollie8" } }, { K(0x16D5, 0x1F01), new[] { "Nollie8 (fan lights)", "Nollie8" } },
                { K(0x16D2, 0x1F01), new[] { "Nollie8 (fan lights)", "Nollie8" } }, { K(0x16D5, 0x2C08), new[] { "Prism 8 (fan lights)", "Prism 8" } },
                { K(0x3A59, 0x92A8), new[] { "Nollie8 Plus (fan lights)", "Nollie8 Plus" } },
                { K(0x1038, 0x12AA), new[] { "SteelSeries Arctis 5", "SteelSeries Arctis 5" } },
                { K(0x1038, 0x1250), new[] { "SteelSeries Arctis 5", "SteelSeries Arctis 5" } },
                { K(0x046D, 0x0AB5), new[] { "Logitech G733 headset", "Logitech G733" } },
                { K(0x046D, 0xC547), new[] { "Logitech LIGHTSPEED receiver", null } },
                { K(0x046D, 0xC347), new[] { "Logitech G715 keyboard", "Logitech G715" } },
                { K(0x1E71, 0x3012), new[] { "NZXT Kraken Elite (screen, pump, ring)", "NZXT Kraken ring" } },
                { K(0x1E71, 0x2011), new[] { "NZXT RGB & Fan Controller", "NZXT fans & strips" } },
            };
            foreach (var m in CorsairNode.Models) s[K(0x1B1C, m.Key)] = new[] { m.Value.Item1 + " (fan lights)", m.Value.Item1 };     // Corsair fan / strip hubs
            foreach (var pid in new[] { 0x1AA6, 0x1939, 0x18F3 }) s[K(0x0B05, pid)] = new[] { "ASUS Aura motherboard lighting", "ASUS motherboard" };
            foreach (var q in QuadCast.Ids) s[K(q[0], q[1])] = new[] { "HyperX QuadCast S", "HyperX QuadCast S" };
            return s;
        }

        // Receivers, hubs and dongles that have no lights of their own.
        static readonly HashSet<long> Quiet = new HashSet<long> { K(0x046D, 0xC52B), K(0x046D, 0xC539), K(0x046D, 0xC53A), K(0x046D, 0xC548), K(0x1532, 0x0094) };
        static readonly Dictionary<long, string> WorkerDevices = new Dictionary<long, string> { { K(0x1E71, 0x3012), "cooler" }, { K(0x1E71, 0x2011), "fans" } };

        static readonly Dictionary<string, string> GpuVendors = new Dictionary<string, string>
        {
            { "196E", "PNY" }, { "1043", "ASUS" }, { "1462", "MSI" }, { "1458", "Gigabyte" }, { "3842", "EVGA" }, { "19DA", "Zotac" },
            { "1569", "Palit" }, { "10B0", "Gainward" }, { "1B4C", "Galax / KFA2" }, { "1682", "XFX" }, { "1DA2", "Sapphire" },
            { "148C", "PowerColor" }, { "1849", "ASRock" }, { "10DE", "NVIDIA" }, { "1002", "AMD" },
        };

        /// <summary>Graphics cards, memory sticks and the motherboard, as Windows reports them (no admin).</summary>
        static Dictionary<string, List<Dictionary<string, string>>> WindowsParts()
        {
            var parts = new Dictionary<string, List<Dictionary<string, string>>>();
            var queries = new[]
            {
                new[] { "gpu", "SELECT Name, PNPDeviceID FROM Win32_VideoController", "Name,PNPDeviceID" },
                new[] { "ram", "SELECT Manufacturer, PartNumber, Capacity, DeviceLocator FROM Win32_PhysicalMemory", "Manufacturer,PartNumber,Capacity,DeviceLocator" },
                new[] { "board", "SELECT Manufacturer, Product FROM Win32_BaseBoard", "Manufacturer,Product" },
            };
            foreach (var q in queries)
            {
                try
                {
                    var rows = new List<Dictionary<string, string>>();
                    using (var s = new ManagementObjectSearcher(new ObjectQuery(q[1])) { Options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(40) } })
                        foreach (ManagementBaseObject o in s.Get())
                            rows.Add(q[2].Split(',').ToDictionary(p => p, p => o[p] == null ? "" : Convert.ToString(o[p]).Trim()));
                    parts[q[0]] = rows;
                }
                catch (Exception) { }
            }
            return parts;
        }

        /// <summary>The name of a PNY RTX 4070 Ti / 4080 / 4090 (the boards with Mochi's GPU light controller), or null
        /// (pny_gpu.pny_card: nothing is sent unless the card's maker, its PCI subsystem, is PNY).</summary>
        static string PnyCard(List<Dictionary<string, string>> gpus)
        {
            foreach (var g in gpus)
            {
                var pnp = g["PNPDeviceID"].ToUpperInvariant();
                if (pnp.Contains("VEN_10DE") && SubVendor(pnp) == "196E" && Regex.IsMatch(g["Name"], "RTX 40(70 Ti|80|90)", RegexOptions.IgnoreCase))
                    return g["Name"];
            }
            return null;
        }

        static string SubVendor(string pnp)
        {
            int i = pnp.IndexOf("SUBSYS_", StringComparison.Ordinal);
            return i >= 0 && pnp.Length >= i + 15 ? pnp.Substring(i + 11, 4) : "";
        }

        static Dictionary<string, object> Item(string source, string confidence, string name, string brand, string kind, string status,
                                               string id, string link, string note = null, bool withDevice = false, string device = null)
        {
            var d = new Dictionary<string, object>
            {
                { "source", source }, { "confidence", confidence }, { "name", name }, { "brand", brand }, { "kind", kind },
                { "status", status }, { "id", id },
            };
            if (withDevice || device != null) d["device"] = device;
            d["link"] = link;
            if (note != null) d["note"] = note;
            return d;
        }

        public static Dictionary<string, object> Run(IList<Light> devs, bool network)
        {
            return Run(devs, network, null, null);
        }

        /// <summary>hidItems / parts given: a test with no Windows behind it.</summary>
        public static Dictionary<string, object> Run(IList<Light> devs, bool network, List<HidInfo> hidItems,
                                                     Dictionary<string, List<Dictionary<string, string>>> parts)
        {
            var have = new Dictionary<string, Light>();
            foreach (var d in devs) if (!have.ContainsKey(d.Name)) have[d.Name] = d;
            var found = new List<Dictionary<string, object>>();
            var seen = new HashSet<long>();
            var listed = new HashSet<string>();
            var sources = new Dictionary<string, string> { { "usb", "ok" }, { "windows", "ok" }, { "network", "skipped" } };
            Action<Dictionary<string, object>> add = item =>
            {
                var dn = item.ContainsKey("device") ? item["device"] as string : null;
                if (dn != null) listed.Add(dn);
                found.Add(item);
            };
            Func<HidInfo, string> usbLink = info =>
            {
                try { return Links.Usb(info); }
                catch (Exception) { sources["usb"] = "partial"; return "USB HID"; }
            };
            Func<Light, string> linkOf = d => { try { return d.Link; } catch (Exception) { return ""; } };

            // 1. Windows HID descriptors. A running device supplies the paired peripheral's identity.
            if (hidItems == null)
            {
                try { hidItems = Hid.Enumerate(); }
                catch (Exception) { hidItems = new List<HidInfo>(); sources["usb"] = "failed"; }
            }
            var usbIds = new Dictionary<string, HashSet<long>>();
            foreach (var d in devs)
            {
                HashSet<long> ids;
                try { ids = new HashSet<long>(d.UsbIds().Select(t => K(t.Item1, t.Item2))); } catch (Exception) { ids = new HashSet<long>(); }
                usbIds[d.Name] = ids;
            }
            // The mic can also advertise an ancillary HID product id with no lighting reports.
            var quadcastLighting = new HashSet<long>(hidItems.Where(i => QuadcastIds.Contains(K(i.Vid, i.Pid)) && i.Interface == 0 && i.FeatLen >= 65)
                                                             .Select(i => K(i.Vid, i.Pid)));
            foreach (var info in hidItems)
            {
                var key = K(info.Vid, info.Pid);
                if (seen.Contains(key) || Quiet.Contains(key)) continue;
                string brand; if (!Brands.TryGetValue(info.Vid, out brand)) brand = "USB HID";
                var usbId = string.Format("{0:X4}:{1:X4}", info.Vid, info.Pid);
                string[] sup;
                if (Supported.TryGetValue(key, out sup))
                {
                    string model = sup[0], shownAs = sup[1];
                    if (QuadcastIds.Contains(key))
                    {
                        brand = "HyperX";
                        if (!quadcastLighting.Contains(key))
                        {
                            if (quadcastLighting.Count == 0 && !found.Any(f => (string)f["name"] == model))
                                add(Item("usb", "inventory", model, brand, "usb", "detected", usbId, usbLink(info),
                                         "Windows did not expose the microphone's lighting interface."));
                            continue;
                        }
                    }
                    seen.Add(key);
                    if (shownAs == null)
                    {
                        var users = devs.Where(d => usbIds[d.Name].Contains(key)).ToList();
                        foreach (var d in users)
                            if (!listed.Contains(d.Name))
                            {
                                var l = linkOf(d);
                                add(Item("usb", "adapter", d.Name, brand, "usb", "working", usbId, string.IsNullOrEmpty(l) ? usbLink(info) : l, null, true, d.Name));
                            }
                        if (users.Count == 0)
                            add(Item("usb", "inventory", model, brand, "usb", "detected", usbId, usbLink(info), "Switch on the paired peripheral to identify it."));
                        continue;
                    }
                    Light dev;
                    have.TryGetValue(shownAs, out dev);
                    string workerKind;
                    bool workerMatch = dev != null && WorkerDevices.TryGetValue(key, out workerKind) && dev.Kind == workerKind;
                    if (dev != null && !usbIds[dev.Name].Contains(key) && !workerMatch) dev = null;
                    if (dev != null && listed.Contains(dev.Name)) continue;
                    if (dev != null && (key == K(0x046D, 0xC347) || key == K(0x046D, 0x0AB5))) model = dev.Name;
                    var link = dev != null ? linkOf(dev) : "";
                    add(Item("usb", dev != null ? "adapter" : "exact_model", model, brand, "usb", dev != null ? "working" : "supported", usbId,
                             string.IsNullOrEmpty(link) ? usbLink(info) : link, null, true, dev != null ? dev.Name : null));
                }
                else
                {
                    var name = (info.Product ?? "").Trim();
                    if (name.Length == 0 || info.Vid == 0) continue;      // unnamed and virtual HID collections rarely identify a peripheral
                    seen.Add(key);
                    if (Brands.ContainsKey(info.Vid) && !name.ToLowerInvariant().StartsWith(brand.Split(' ')[0].ToLowerInvariant())) name = brand + " " + name;
                    add(Item("usb", "inventory", name, brand, "usb", "detected", usbId, usbLink(info)));
                }
            }

            if (parts == null) parts = WindowsParts();
            if (parts.Count < 3) sources["windows"] = parts.Count > 0 ? "partial" : "failed";
            List<Dictionary<string, string>> rows;

            // 2. Graphics card(s)
            string pnyName = null;
            var gpuDev = devs.FirstOrDefault(d => d.Kind == "gpu");
            var gpus = parts.TryGetValue("gpu", out rows) ? rows : new List<Dictionary<string, string>>();
            foreach (var g in gpus)
            {
                var pnp = g["PNPDeviceID"].ToUpperInvariant();
                if (!pnp.StartsWith("PCI\\") || pnp.Contains("VEN_1414")) continue;       // skip Microsoft's virtual adapters
                var sub = SubVendor(pnp);
                string maker; if (!GpuVendors.TryGetValue(sub, out maker)) maker = "";
                var name = g["Name"].Length > 0 ? g["Name"] : "Graphics card";
                if (maker == "PNY" && pnyName == null) pnyName = PnyCard(gpus) ?? "";
                bool eligible = maker == "PNY" && pnp.Contains("VEN_10DE") && name == pnyName;
                var dev = eligible ? gpuDev : null;
                var status = dev != null ? "working" : eligible ? "supported" : "detected";
                add(Item("windows", dev != null ? "adapter" : eligible ? "exact_model" : "inventory",
                         maker.Length > 0 && !name.Contains(maker) ? maker + " " + name : name, maker.Length > 0 ? maker : "GPU", "gpu", status, sub,
                         dev != null ? linkOf(dev) : "Inside the PC · graphics card slot",
                         status == "supported" ? "Lighting uses the signed driver from PNY VelocityX." : "", true, dev != null ? dev.Name : null));
                if (eligible) pnyName = "";      // the direct adapter controls one matching card
            }

            // 3. Windows' memory list doesn't identify the matching SMBus lighting controller.
            foreach (var m in parts.TryGetValue("ram", out rows) ? rows : new List<Dictionary<string, string>>())
            {
                long bytes; long.TryParse(m["Capacity"], out bytes);
                long size = bytes / (1L << 30);
                var brand = m["Manufacturer"].Length > 0 ? m["Manufacturer"] : "Memory";
                var name = (brand + " " + m["PartNumber"]).Trim() + (size > 0 ? " · " + size + " GB" : "")
                           + (m["DeviceLocator"].Length > 0 ? " (" + m["DeviceLocator"] + ")" : "");
                add(Item("windows", "inventory", name, brand, "memory", "detected", m["PartNumber"], "Inside the PC · memory slot",
                         "Windows reports this slot. Lighting is unverified."));
            }

            // 4. Motherboard
            var aura = found.FirstOrDefault(f => (string)f["source"] == "usb" && (string)f["name"] == "ASUS Aura motherboard lighting");
            var boards = parts.TryGetValue("board", out rows) ? rows : new List<Dictionary<string, string>>();
            foreach (var bd in boards)
            {
                string maker = bd["Manufacturer"], product = bd["Product"];
                bool asus = maker.ToLowerInvariant().Contains("asus");
                if (aura != null && asus && product.Length > 0 && boards.Count == 1) aura["name"] = "ASUS " + product + " · Aura lighting";
                else
                {
                    var brand = asus ? "ASUS" : maker;
                    var name = (brand + " " + product).Trim();
                    add(Item("windows", "inventory", name.Length > 0 ? name : "Motherboard", brand.Length > 0 ? brand : "Motherboard", "motherboard",
                             "detected", product, "Inside the PC · the motherboard", "Windows reports the board model. Lighting is unverified."));
                }
            }

            // 5. RGB lights on the home network (only asked who they are)
            if (network)
            {
                var net = Services.Get("netlights");
                if (net == null) sources["network"] = "unavailable";
                else
                {
                    try
                    {
                        foreach (var n in (IEnumerable)net.Discover())
                        {
                            var o = J.Obj(n);
                            Func<string, string> s = k => o.ContainsKey(k) ? Convert.ToString(o[k]) : "";
                            add(Item("network", "inventory", s("name"), s("brand"), "network", "detected", s("ip"), s("how") + " · " + s("ip")));
                        }
                        sources["network"] = "ok";
                    }
                    catch (Exception) { sources["network"] = "failed"; }
                }
            }

            // Running devices whose identity can't be inferred from an inventory row.
            foreach (var d in devs)
                if (!listed.Contains(d.Name))
                    add(Item("adapter", "adapter", d.Name, "Mochi RGB", d.Kind, "working", null, linkOf(d), null, true, d.Name));
            foreach (var f in found.Where(f => (string)f["source"] == "adapter")) f.Remove("id");    // Python's adapter rows have no id

            var order = new Dictionary<string, int> { { "working", 0 }, { "supported", 1 }, { "detected", 2 } };
            var sorted = found.OrderBy(f => order[(string)f["status"]]).ThenBy(f => (string)f["kind"] == "network" ? 1 : 0)
                              .ThenBy(f => (string)f["kind"] != "usb" ? 1 : 0).ThenBy(f => (string)f["name"], StringComparer.Ordinal).ToList();
            return new Dictionary<string, object>
            {
                { "items", sorted }, { "counts", order.Keys.ToDictionary(k => k, k => sorted.Count(f => (string)f["status"] == k)) },
                { "openrgb", false }, { "network", network }, { "sources", sources },
            };
        }

        [SelfTest]
        public static void Inventory()
        {
            var hid = new List<HidInfo>
            {
                new HidInfo { Path = "x1", Vid = 0x1532, Pid = 0x0099, Product = "Razer Basilisk V3" },
                new HidInfo { Path = "x2", Vid = 0x1532, Pid = 0x0099, Product = "Razer Basilisk V3" },
                new HidInfo { Path = "x3", Vid = 0x046D, Pid = 0xC52B, Product = "USB Receiver" },
                new HidInfo { Path = "x4", Vid = 0x3434, Pid = 0x0001, Product = "K2 Pro" },
                new HidInfo { Path = "x5", Vid = 0x03F0, Pid = 0x028C, Interface = 1, Product = "QuadCast S" },
                new HidInfo { Path = "x6", Vid = 0x0B05, Pid = 0x19AF, Product = "AURA LED Controller" },
            };
            var parts = new Dictionary<string, List<Dictionary<string, string>>>
            {
                { "gpu", new List<Dictionary<string, string>> { new Dictionary<string, string> { { "Name", "NVIDIA GeForce RTX 4070 Ti" },
                    { "PNPDeviceID", @"PCI\VEN_10DE&DEV_2782&SUBSYS_5193196E&REV_A1\4&1" } } } },
                { "ram", new List<Dictionary<string, string>>() },
                { "board", new List<Dictionary<string, string>> { new Dictionary<string, string> { { "Manufacturer", "ASUSTeK COMPUTER INC." }, { "Product", "TUF GAMING Z790-PLUS WIFI" } } } },
            };
            var r = Run(new List<Light>(), false, hid, parts);
            var items = (List<Dictionary<string, object>>)r["items"];
            Func<string, Dictionary<string, object>> by = n => items.FirstOrDefault(i => (string)i["name"] == n);
            Check.That(items.Count == 5 && by("Razer Basilisk V3") != null && (string)by("Razer Basilisk V3")["status"] == "supported",
                       "Scan: a known model shows once, as supported (no running device)");
            Check.That(by("Keychron K2 Pro") != null && by("HyperX QuadCast S") != null && (string)by("HyperX QuadCast S")["status"] == "detected",
                       "Scan: other brands named by maker; a QuadCast without its lighting interface is only detected");
            Check.That(by("ASUS TUF GAMING Z790-PLUS WIFI · Aura lighting") != null && by("PNY NVIDIA GeForce RTX 4070 Ti") != null
                       && (string)by("PNY NVIDIA GeForce RTX 4070 Ti")["status"] == "supported", "Scan: board names the Aura row; a PNY card is supported");
            var counts = (Dictionary<string, int>)r["counts"];
            Check.That(counts["supported"] == 3 && counts["detected"] == 2 && (string)items[0]["status"] == "supported"
                       && (string)((Dictionary<string, string>)r["sources"])["windows"] == "ok", "Scan: counts and order");
        }
    }

    public class ScanModule : IModule
    {
        public int Order { get { return 60; } }
        readonly object gate = new object();
        Dictionary<string, object> last;
        public object Last { get { return last; } }

        static List<Light> Devices()
        {
            var out_ = new List<Light>();
            try
            {
                var lighting = Services.Get("lighting");
                if (lighting == null) return out_;
                foreach (var d in ((IEnumerable)lighting.Devices).Cast<object>().ToList())
                {
                    var l = d as Light;
                    if (l != null) out_.Add(l);
                }
            }
            catch (Exception) { }
            return out_;
        }

        public object Run(bool network)
        {
            lock (gate)
            {
                var report = Scan.Run(Devices(), network);
                // Keep the results of a deliberate network scan on the Settings page.
                if (network || last == null || !J.Bool(last["network"])) last = report;
                return report;
            }
        }

        public void Start()
        {
            Services.Provide("scan", this);
            Api.Get("/api/scan", r => last ?? Run(false));
            Api.Post("/api/scan", r => Run(true));
            Api.State("scan", () => last);
            // A first inventory once the devices had time to be found (read-only: Windows' lists, no device is opened).
            new Thread(() =>
            {
                if (App.Stopping.WaitOne(15000)) return;
                try { if (last == null) Run(false); } catch (Exception e) { App.Log("hardware scan: " + e.Message); }
            }) { IsBackground = true, Name = "scan" }.Start();
        }

        public void Stop() { }
    }
}
