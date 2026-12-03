// Glue between the parts that were ported separately: the /api/state keys that combine several parts,
// Windows notifications ("notify"), and the wireless battery watch (service.battery_loop).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Mochi
{
    public class Notifier
    {
        /// <summary>A Windows notification from the tray icon; logged when there's no icon (e.g. --no-lights).</summary>
        public void Notify(string title, string text)
        {
            App.Log("notice: " + title + ": " + text);
            App.OnUi(() =>
            {
                var t = Type.GetType("Mochi.TrayIcon");
                var current = t == null ? null : t.GetField("Current").GetValue(null);
                if (current != null) t.GetMethod("Notify").Invoke(current, new object[] { title, text });
            });
        }
    }

    public class IntegrationModule : IModule
    {
        public int Order { get { return 90; } }
        static readonly Dictionary<string, object> battery = new Dictionary<string, object>();
        Thread watch;

        public void Start()
        {
            Services.Provide("notify", new Notifier());
            Api.State("build", () => UiBuild());
            Api.State("battery", () => { lock (battery) return new Dictionary<string, object>(battery); });
            Api.State("photos", () => Directory.Exists(Path.Combine(App.Here, "ui", "devices")));
            Api.State("photo_board", () => ScanItems().Any(i => (Str(i, "kind") == "usb" || Str(i, "kind") == "motherboard")
                                                                && Str(i, "name").ToUpperInvariant().Contains("Z790-PLUS")));
            Api.State("missing", () => Missing());
            if (App.NoLights) return;
            watch = new Thread(BatteryLoop) { IsBackground = true, Name = "battery" };
            watch.Start();
        }

        public void Stop() { }

        /// <summary>Changes whenever the window's files change: an open window reloads itself to pick the update up.</summary>
        static string UiBuild()
        {
            try
            {
                var dir = Path.Combine(App.Here, "ui");
                var newest = Directory.GetFiles(dir).Max(f => File.GetLastWriteTimeUtc(f));
                return ((long)(newest - new DateTime(1970, 1, 1)).TotalSeconds).ToString();
            }
            catch (Exception) { return App.Version; }
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }

        static List<Dictionary<string, object>> ScanItems()
        {
            var scan = Services.Get("scan");
            if (scan == null) return new List<Dictionary<string, object>>();
            object last = scan.Last;
            var json = last as string ?? Store.Json.Serialize(last);      // the scan keeps its last result as JSON text
            var obj = J.Obj(Store.Json.Deserialize<Dictionary<string, object>>(json));
            object items;
            return obj.TryGetValue("items", out items) ? J.List(items).Select(J.Obj).ToList() : new List<Dictionary<string, object>>();
        }

        /// <summary>A PNY card the scan found whose lights didn't answer (only PNY GPUs have a driver here).</summary>
        static object Missing()
        {
            var lighting = Services.Get("lighting");
            if (lighting != null && ((IEnumerable<Light>)lighting.Devices).Any(d => d.Kind == "gpu")) return new object[0];
            return ScanItems().Where(i => Str(i, "kind") == "gpu" && Str(i, "status") == "supported" && Str(i, "brand") == "PNY")
                              .Select(i => new { name = Str(i, "name"), why = "GPU lights didn't answer" }).ToList();
        }

        /// <summary>Every minute: battery of the wireless Logitech devices; warn at 20 / 10 / 5 %.</summary>
        static void BatteryLoop()
        {
            var warned = new Dictionary<string, int>();
            while (!App.Stopping.WaitOne(TimeSpan.FromSeconds(60)))
            {
                var lighting = Services.Get("lighting"); var hw = Services.Get("hw");
                if (lighting == null || hw == null) continue;
                List<Light> devices;
                try { devices = ((IEnumerable<Light>)lighting.Devices).ToList(); } catch (Exception) { continue; }
                foreach (var dev in devices)
                {
                    Dictionary<string, object> b;
                    try { b = J.Obj(Store.Json.ConvertToType<Dictionary<string, object>>(Store.Json.Serialize((object)hw.Battery(dev)))); }
                    catch (Exception) { continue; }
                    if (!b.ContainsKey("percent")) continue;
                    b["t"] = (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                    lock (battery) battery[dev.Name] = b;
                    int pct = J.Int(b["percent"]), level;
                    if (!warned.TryGetValue(dev.Name, out level)) level = 101;
                    if (J.Bool(b.ContainsKey("charging") ? b["charging"] : null) || pct > 25) { warned[dev.Name] = 101; continue; }
                    foreach (var limit in Warnings(pct, level))
                    {
                        var n = Services.Get("notify");
                        if (n != null) n.Notify(dev.Name, "Battery " + pct + "% · charge it soon");
                        App.Log("battery: " + dev.Name + " at " + pct + "%");
                        warned[dev.Name] = limit;
                    }
                }
            }
        }

        /// <summary>The one warning due now (the lowest threshold crossed since the last warning), or none.</summary>
        public static IEnumerable<int> Warnings(int pct, int lastWarned)
        {
            foreach (var limit in new[] { 5, 10, 20 })
                if (pct <= limit && limit < lastWarned) { yield return limit; yield break; }
        }

        [SelfTest]
        public static void BatteryWarnings()
        {
            Check.That(Warnings(18, 101).SequenceEqual(new[] { 20 }) && !Warnings(18, 20).Any() && Warnings(9, 20).SequenceEqual(new[] { 10 })
                       && Warnings(4, 101).SequenceEqual(new[] { 5 }) && !Warnings(30, 101).Any(), "Battery: warn once at 20, 10 and 5 %");
        }
    }
}
