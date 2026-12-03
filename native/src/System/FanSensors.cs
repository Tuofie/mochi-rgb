// Fan readings for the Cooling page (fan_sensors.py): tachometers already published to Windows (WMI, read only:
// never starts a monitoring provider), the Kraken / NZXT controller readings and the GPU fan channels.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;

namespace Mochi
{
    public static class FanSensors
    {
        public const double FreshSeconds = 15;

        static IEnumerable<ManagementBaseObject> Query(string ns, string wql)
        {
            var o = new List<ManagementBaseObject>();
            try
            {
                var opts = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(8), ReturnImmediately = false };
                using (var s = new ManagementObjectSearcher(new ManagementScope(ns), new ObjectQuery(wql), opts))
                    foreach (var m in s.Get()) o.Add(m);
            }
            catch (Exception) { }          // provider not installed / not running
            return o;
        }

        /// <summary>Current motherboard readings from an external provider, or an empty list.</summary>
        public static List<Dictionary<string, object>> BoardFans()
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (var provider in new[] { "LibreHardwareMonitor", "OpenHardwareMonitor" })
            {
                foreach (var m in Query("root\\" + provider, "SELECT Identifier, Name, Value, Parent FROM Sensor WHERE SensorType = 'Fan'"))
                {
                    var parent = m["Parent"] as string;
                    if (parent == null || !parent.StartsWith("/lpc/", StringComparison.OrdinalIgnoreCase) || m["Value"] == null) continue;
                    rows.Add(new Dictionary<string, object> { { "id", m["Identifier"] }, { "name", m["Name"] }, { "rpm", ToDouble(m["Value"]) }, { "detail", provider } });
                }
                if (rows.Count > 0) break;
            }
            if (rows.Count == 0)
            {
                // DMTF CIM_Tachometer: SensorType 5 is a tachometer. Revolutions per minute
                // may be expressed as RPM directly or revolutions with the per-minute rate.
                foreach (var m in Query("root\\Hardware", "SELECT * FROM NumericSensor WHERE SensorType = 5"))
                {
                    if (m["CurrentReading"] == null) continue;
                    int bu = Convert.ToInt32(m["BaseUnits"] ?? -1), ru = Convert.ToInt32(m["RateUnits"] ?? -1), um = Convert.ToInt32(m["UnitModifier"] ?? 99);
                    if (!((bu == 19 && ru == 0) || (bu == 38 && ru == 4)) || um < -6 || um > 6) continue;
                    rows.Add(new Dictionary<string, object> { { "id", m["DeviceID"] }, { "name", m["ElementName"] }, { "detail", "Windows tachometer" },
                                                              { "rpm", Convert.ToDouble(m["CurrentReading"]) * Math.Pow(10, um) } });
                }
            }
            return Clean(rows);
        }

        static object ToDouble(object v) { try { return Convert.ToDouble(v); } catch (Exception) { return null; } }

        public static List<Dictionary<string, object>> Clean(List<Dictionary<string, object>> rows)
        {
            var clean = new Pairs();
            foreach (var row in rows)
            {
                var key = row.ContainsKey("id") ? row["id"] as string : null;
                var name = row.ContainsKey("name") ? row["name"] as string : null;
                var rpm = Reading(row.ContainsKey("rpm") ? row["rpm"] : null);
                if (!string.IsNullOrEmpty(key) && name != null && name.Trim() != "" && rpm != null)
                {
                    var id = "board:" + key;
                    clean.Set(id, new Dictionary<string, object> { { "id", id }, { "name", name }, { "rpm", rpm }, { "detail", row.ContainsKey("detail") ? row["detail"] ?? "" : "" } });
                }
            }
            return clean.Select(p => (Dictionary<string, object>)p.Value).ToList();
        }

        public static int? Reading(object v)
        {
            if (v == null || v is bool || v is string) return null;
            double d;
            try { d = Convert.ToDouble(v); } catch (Exception) { return null; }
            if (double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > 100000) return null;
            return Py.Round(d);
        }

        /// <summary>One card per independent reading. An RGB device ID does not identify a tachometer.</summary>
        public static List<Dictionary<string, object>> Telemetry(KrakenWorker worker, Dictionary<string, object> gpu, List<Dictionary<string, object>> board)
        {
            var cards = new List<Dictionary<string, object>>();
            Action<string, string, object, object, string, bool> add = (id, name, rpm, pct, detail, pump) =>
            {
                int? r = Reading(rpm), p = Reading(pct);
                if (r != null || p != null)
                    cards.Add(new Dictionary<string, object> { { "id", id }, { "name", name }, { "rpm", r }, { "pct", p }, { "detail", detail }, { "pump", pump } });
            };
            double now = Mono.Now;
            if (worker != null && worker.IsAlive)
            {
                if (worker.StatusAt != null && now - worker.StatusAt.Value <= FreshSeconds)
                {
                    var st = worker.Status;
                    Func<string, object> g = k => st.ContainsKey(k) ? st[k] : null;
                    add("kraken:pump", "Kraken pump", g("pump_rpm"), g("pump_duty"), "", true);
                    add("kraken:radiator", "Kraken radiator fans", g("fan_rpm"), g("fan_duty"), "Radiator port", false);
                }
                if (worker.FanStatusAt != null && now - worker.FanStatusAt.Value <= FreshSeconds)
                {
                    int i = 0;
                    foreach (var port in worker.FanStatus)
                    {
                        i++;
                        var mode = port.ContainsKey("mode") ? port["mode"] as string : null;
                        if (mode == "none") continue;
                        add("nzxt:" + i, "NZXT controller port " + i, port["rpm"], port["duty"], mode == "DC" || mode == "PWM" ? mode : "", false);
                    }
                }
            }
            cards.AddRange(board ?? new List<Dictionary<string, object>>());
            if (gpu != null && string.IsNullOrEmpty(gpu.ContainsKey("error") ? gpu["error"] as string : null))
            {
                int i = 0;
                foreach (var pct in J.List(gpu.ContainsKey("fans") ? gpu["fans"] : null))
                {
                    i++;
                    add("gpu:" + i, "GPU fan " + i, null, pct, "Speed percentage", false);
                }
            }
            return cards;
        }

        /// <summary>Read the locally confirmed radiator layout, which the USB header cannot enumerate.</summary>
        public static int RadiatorFanCount(string path)
        {
            try
            {
                var layout = Store.Json.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
                var count = layout != null && layout.ContainsKey("radiator_fans") ? layout["radiator_fans"] : null;
                return count is int && (int)count >= 1 && (int)count <= 8 ? (int)count : 0;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>Show known physical fans alongside the available speed signals.</summary>
        public static List<Dictionary<string, object>> Components(List<Dictionary<string, object>> readings, int radiatorCount, bool pny4070Ti)
        {
            var channels = readings.Where(r => ((string)r["id"]).StartsWith("gpu:")).Select(r => r.ContainsKey("pct") ? r["pct"] : null).ToList();
            var components = new List<Dictionary<string, object>>();
            foreach (var row in readings)
            {
                var id = (string)row["id"];
                if (id == "kraken:radiator" && radiatorCount > 0)
                {
                    for (int i = 1; i <= radiatorCount; i++)
                    {
                        var c = new Dictionary<string, object>(row);
                        c["id"] = "kraken:radiator:" + i; c["name"] = "Radiator fan " + i; c["detail"] = "Shared Kraken radiator header"; c["shared"] = true;
                        components.Add(c);
                    }
                }
                else if (pny4070Ti && id.StartsWith("gpu:")) continue;
                else components.Add(row);
            }
            // PNY's RTX 4070 Ti variants have three fans. The driver exposes channel speeds,
            // without a mapping between those channels and individual fans.
            if (pny4070Ti)
                for (int i = 1; i <= 3; i++)
                    components.Add(new Dictionary<string, object> { { "id", "gpu:physical:" + i }, { "name", "GPU fan " + i }, { "detail", "GPU controller channels" },
                                                                    { "rpm", null }, { "pct", null }, { "channels", channels } });
            return components;
        }

        [SelfTest]
        public static void Tests()
        {
            var gpu = new Dictionary<string, object> { { "temp", 50 }, { "fans", new List<object> { 40, 41 } }, { "error", "" } };
            var board = Clean(new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "id", "/lpc/nct/fan/0" }, { "name", "CPU fan" }, { "rpm", 812.5 }, { "detail", "LibreHardwareMonitor" } },
                new Dictionary<string, object> { { "id", "/lpc/nct/fan/1" }, { "name", " " }, { "rpm", 900.0 } },
                new Dictionary<string, object> { { "id", "/lpc/nct/fan/2" }, { "name", "x" }, { "rpm", -1.0 } },
            });
            Check.That(board.Count == 1 && (string)board[0]["id"] == "board:/lpc/nct/fan/0" && (int)board[0]["rpm"] == 812, "Fans: board readings cleaned, rounded half to even");
            var cards = Telemetry(null, gpu, board);
            Check.That(cards.Count == 3 && (string)cards[1]["id"] == "gpu:1" && (int)cards[1]["pct"] == 40 && cards[1]["rpm"] == null, "Fans: GPU channels as cards");
            Check.That(Telemetry(null, new Dictionary<string, object> { { "fans", new List<object> { 40 } }, { "error", "x" } }, null).Count == 0, "Fans: no GPU cards while it reports an error");
            var comp = Components(new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "id", "kraken:radiator" }, { "name", "Kraken radiator fans" }, { "rpm", 900 }, { "pct", 40 }, { "detail", "Radiator port" }, { "pump", false } },
                cards[1], cards[2],
            }, 3, true);
            Check.That(comp.Count == 6 && (string)comp[2]["id"] == "kraken:radiator:3" && (bool)comp[0]["shared"] && (string)comp[3]["id"] == "gpu:physical:1"
                       && ((List<object>)comp[5]["channels"]).Count == 2, "Fans: radiator fans and the PNY card's three fans shown as parts");
            Check.That(Reading(true) == null && Reading(100001) == null && Reading(2.5) == 2 && Reading(double.NaN) == null, "Fans: readings validated like the Python");
        }
    }
}
