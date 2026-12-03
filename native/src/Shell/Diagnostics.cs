// Local health checks and bounded diagnostics history (app_diagnostics.py), plus Svc: how the shell reaches parts
// ported elsewhere without compile-time links. Every call copes with the part (or the member) not being there.
//
// What the shell asks of other parts (all optional; a missing one shows as "unavailable" or is skipped):
//   lighting:  DiagnosticDevices() -> list of row dicts {name, status, message, actions...}
//              DiagnosticHistory() -> list (recoveries)      Recover(string device) -> bool (BadRequest for mistakes)
//              StartProbe(Dictionary body) -> object          ProbeStatus() -> object        (/api/diagnostics/effects)
//              EffectCheck() -> check dict                    Rescan()                       Bump() or a Version field
//              ClearDark(string why)  (dark "display"/"lock" when their setting goes off)    Devices (list)
//   kraken:    NeedsRecovery() -> bool, Recover() -> bool (automatic, like take_kraken(automatic=True))
//   scan / hw / lighting:  Scan(bool network) -> {items, sources}   (the hardware inventory)
//   any of lighting, kraken, cooling, phone, wallpapers, audio, hw:  HealthChecks() -> list of check dicts
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Mochi
{
    public static class Svc
    {
        static MethodInfo Find(object s, string method, int args)
        {
            return s.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args);
        }

        public static bool Has(string service, string method, int args = 0)
        {
            object s = Services.Get(service);
            return s != null && Find(s, method, args) != null;
        }

        /// <summary>service.method(args), or null when the part or the method isn't there. Its own errors come through.</summary>
        public static object Call(string service, string method, params object[] args)
        {
            object s = Services.Get(service);
            if (s == null) return null;
            var m = Find(s, method, args.Length);
            if (m == null) return null;
            try { return m.Invoke(m.IsStatic ? null : s, args); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }

        public static object Member(string service, string name)
        {
            object s = Services.Get(service);
            if (s == null) return null;
            var p = s.GetType().GetProperty(name);
            if (p != null) return p.GetValue(s, null);
            var f = s.GetType().GetField(name);
            return f != null ? f.GetValue(s) : null;
        }

        /// <summary>"Every device gets its colours again" (Python S.version += 1).</summary>
        public static void BumpLighting()
        {
            try
            {
                if (Has("lighting", "Bump")) { Call("lighting", "Bump"); return; }
                object s = Services.Get("lighting");
                if (s == null) return;
                var f = s.GetType().GetField("Version");
                if (f != null && f.FieldType == typeof(int)) lock (s) f.SetValue(s, (int)f.GetValue(s) + 1);
            }
            catch (Exception e) { App.Log("lighting refresh: " + e.Message); }
        }

        public static List<Dictionary<string, object>> Rows(object v)
        {
            return J.List(v).Select(o => o as Dictionary<string, object> ?? Store.Json.ConvertToType<Dictionary<string, object>>(o)).ToList();
        }
    }

    public class Diagnostics
    {
        public const int CheckInterval = 20, InventoryInterval = 120;
        readonly object gate = new object();
        readonly Stopwatch started = Stopwatch.StartNew();
        double? checkedAt;
        double lastScanAttempt = double.NegativeInfinity;
        string busy;
        List<Dictionary<string, object>> checks = new List<Dictionary<string, object>>();
        Dictionary<string, object> inventory = new Dictionary<string, object> { { "scan_at", null }, { "items", new List<object>() }, { "sources", new Dictionary<string, object>() } };
        bool inventoryError;
        readonly LinkedList<Dictionary<string, object>> events = new LinkedList<Dictionary<string, object>>();
        public Func<List<Dictionary<string, object>>> Collect = () => new List<Dictionary<string, object>>();
        public Func<Dictionary<string, object>> Discover = () => null;
        public Func<Dictionary<string, object>> EffectCheck = () => Check("effects", "Effect renderer", "unavailable", "The effects engine isn't running.");
        public Action<string> Log = App.Log;

        public static Dictionary<string, object> Check(string id, string label, string status, string message)
        {
            return new Dictionary<string, object> { { "id", id }, { "label", label }, { "status", status }, { "message", message } };
        }

        static double Now() { return (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; }
        double Mono() { return started.Elapsed.TotalSeconds; }

        public void Start(WaitHandle stop)
        {
            new Thread(() =>
            {
                do
                {
                    bool due;
                    lock (gate) due = Mono() - lastScanAttempt >= InventoryInterval;
                    try { Run(due ? "discover" : "check", false); } catch (Exception e) { Log("diagnostics: " + e.Message); }
                } while (!stop.WaitOne(CheckInterval * 1000));
            }) { IsBackground = true, Name = "Mochi diagnostics" }.Start();
        }

        /// <summary>One check or discovery at a time: false if one is already running.</summary>
        public bool Run(string action, bool background)
        {
            if (action != "check" && action != "discover") throw new BadRequest("Choose a diagnostics action");
            lock (gate)
            {
                if (busy != null) return false;
                busy = action;
                if (action == "discover") lastScanAttempt = Mono();
            }
            if (background) new Thread(() => Execute(action)) { IsBackground = true, Name = "Mochi diagnostic request" }.Start();
            else Execute(action);
            return true;
        }

        void Execute(string action)
        {
            try
            {
                if (action == "discover")
                {
                    try
                    {
                        var found = Discover();
                        if (found != null)
                        {
                            var inv = new Dictionary<string, object>(found);
                            inv["scan_at"] = Now();
                            lock (gate) { inventory = inv; inventoryError = false; }
                        }
                        else lock (gate) lastScanAttempt = double.NegativeInfinity;   // the scan part hadn't started yet: try on the next tick
                    }
                    catch (Exception) { lock (gate) inventoryError = true; }     // keep the last known inventory
                }
                Dictionary<string, object> inv2; bool failed;
                lock (gate) { inv2 = inventory; failed = inventoryError; }
                Dictionary<string, object> fx;
                try { fx = EffectCheck(); } catch (Exception) { fx = Check("effects", "Effect renderer", "error", "The effect preview check could not run."); }
                var list = new List<Dictionary<string, object>> { fx, InventoryCheck(inv2, failed) };
                try { list.AddRange(Collect()); }
                catch (Exception) { list.Add(Check("health", "App checks", "error", "Mochi could not complete the app health checks.")); }
                Publish(list);
            }
            finally { lock (gate) busy = null; }
        }

        public static Dictionary<string, object> InventoryCheck(Dictionary<string, object> inv, bool failed)
        {
            if (failed) return Check("inventory", "Hardware discovery", "warning", "The scan failed. The most recent results are kept below.");
            if (inv["scan_at"] == null) return Check("inventory", "Hardware discovery", "pending", "Waiting for the first local hardware scan.");
            object sources;
            if (inv.TryGetValue("sources", out sources) && J.Obj(sources).Values.Any(s => (s as string) == "partial" || (s as string) == "failed"))
                return Check("inventory", "Hardware discovery", "warning", "Some inventory sources could not finish. See the source details below.");
            object items; inv.TryGetValue("items", out items);
            return Check("inventory", "Hardware discovery", "ok", J.List(items).Count + " local hardware entries found.");
        }

        public void Publish(List<Dictionary<string, object>> list)
        {
            var now = Now();
            var changes = new List<string>();
            lock (gate)
            {
                var previous = checks.ToDictionary(c => (string)c["id"], c => (string)c["status"]);
                checks = list; checkedAt = now;
                foreach (var item in list)
                {
                    var status = (string)item["status"];
                    string before; previous.TryGetValue((string)item["id"], out before);
                    if (status == before) continue;
                    string message;
                    if (status == "warning" || status == "error") message = item["label"] + " needs attention. " + item["message"];
                    else if (status == "ok" && (before == "warning" || before == "error")) message = item["label"] + " recovered.";
                    else continue;
                    changes.Add(message);
                    events.AddFirst(new Dictionary<string, object> { { "at", now }, { "level", status }, { "message", message } });
                    while (events.Count > 24) events.RemoveLast();
                }
            }
            foreach (var m in changes) Log("diagnostics: " + m);
        }

        public Dictionary<string, object> Snapshot(List<Dictionary<string, object>> devices, object recoveries)
        {
            double? at; List<Dictionary<string, object>> list; Dictionary<string, object> inv; string b; List<Dictionary<string, object>> ev;
            lock (gate) { at = checkedAt; list = checks.ToList(); inv = new Dictionary<string, object>(inventory); b = busy; ev = events.ToList(); }
            var statuses = new HashSet<string>(list.Concat(devices).Select(r => { object s; return r.TryGetValue("status", out s) ? s as string : null; }));
            string status = statuses.Contains("error") ? "error"
                : statuses.Contains("warning") || statuses.Contains("attention") ? "warning"
                : at == null || statuses.Contains("pending") ? "pending" : "ok";
            return new Dictionary<string, object>
            {
                { "status", status }, { "checked_at", at }, { "busy", b }, { "checks", list }, { "devices", devices },
                { "inventory", inv }, { "events", ev }, { "recoveries", recoveries ?? new List<object>() },
                { "service", new Dictionary<string, object> { { "status", "ok" }, { "version", App.Version },
                    { "uptime", (long)Math.Round(Mono()) }, { "message", "Mochi RGB is responding." } } },
            };
        }

        [SelfTest]
        public static void Checks()
        {
            var d = new Diagnostics();
            var logged = new List<string>();
            d.Log = logged.Add;
            int calls = 0;
            d.Collect = () => { calls++; return new List<Dictionary<string, object>> { Check("x", "Thing", calls == 1 ? "warning" : "ok", "m") }; };
            d.Discover = () => { throw new IOException("scan broke"); };
            d.Run("discover", false);
            var s1 = d.Snapshot(new List<Dictionary<string, object>>(), null);
            Mochi.Check.That((string)s1["status"] == "warning" && ((List<Dictionary<string, object>>)s1["checks"]).Any(c => (string)c["id"] == "inventory" && (string)c["status"] == "warning"),
                       "Diagnostics: a failed scan is a warning and keeps the last inventory");
            d.Run("check", false);
            d.Run("check", false);
            Mochi.Check.That(logged.Count == 3 && logged[2] == "diagnostics: Thing recovered.", "Diagnostics: each status change is logged once");
            var s2 = d.Snapshot(new List<Dictionary<string, object>> { new Dictionary<string, object> { { "status", "attention" } } }, null);
            Mochi.Check.That((string)s2["status"] == "warning", "Diagnostics: a device needing attention makes the whole page a warning");
            Mochi.Check.That((string)new Diagnostics().Snapshot(new List<Dictionary<string, object>>(), null)["status"] == "pending", "Diagnostics: nothing checked yet is pending");
            bool refused = false;
            try { d.Run("format-disk", false); } catch (BadRequest) { refused = true; }
            Mochi.Check.That(refused, "Diagnostics: only check and discover are accepted");
            var inv = new Dictionary<string, object> { { "scan_at", 1.0 }, { "items", new List<object> { 1, 2 } }, { "sources", new Dictionary<string, object> { { "pnp", "ok" } } } };
            Mochi.Check.That((string)InventoryCheck(inv, false)["message"] == "2 local hardware entries found.", "Diagnostics: inventory count");
        }
    }
}
