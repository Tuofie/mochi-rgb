// In-memory delivery observations (device_health.py) and short-lived effect tests (lighting_diag.py).
// The engine owns synchronization with its lock. Times: "wall" = Unix seconds (shown in the window),
// "mono" = LightingEngine.Now() (seconds on a steady clock).
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    /// <summary>One lighting write as the cooler's worker reports it: (mode, when on the steady clock, error or null).</summary>
    public class Delivery
    {
        public string Mode, Error; public double When;
        public int Token;          // replay deliveries: the replay request (Replay()) this write answered
        public Delivery(string mode, double when, string error, int token = 0) { Mode = mode; When = when; Error = error; Token = token; }
    }

    public class Retry
    {
        public double RequestedAt, Deadline; public string State = "queued"; public int? Token;
    }

    public class Observation
    {
        public Light Adapter; public double? LastSuccess, LastError; public Retry Retry;
        public static double Wall() { return (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; }

        public void Success()
        {
            double now = Wall();
            if (LastSuccess == null || now - LastSuccess >= 10 || (LastError != null && LastError >= LastSuccess)) LastSuccess = now;
        }

        public void Failure()
        {
            double now = Wall();
            if (LastError == null || now - LastError >= 10 || (LastSuccess != null && LastSuccess >= LastError)) LastError = now;
        }
    }

    public class HealthMonitor
    {
        public readonly Dictionary<string, Observation> Records = new Dictionary<string, Observation>();
        public readonly LinkedList<Dictionary<string, object>> History = new LinkedList<Dictionary<string, object>>();   // newest first, 40 kept

        public Observation Of(Light dev)
        {
            Observation o;
            if (!Records.TryGetValue(dev.Name, out o) || o.Adapter != dev) Records[dev.Name] = o = new Observation { Adapter = dev };
            return o;
        }

        public bool Request(Light dev)
        {
            var row = Of(dev);
            double now = LightingEngine.Now();
            if (row.Retry != null && now - row.Retry.RequestedAt < 2) return false;
            if (row.Retry != null && (row.Retry.State == "queued" || row.Retry.State == "retrying" || row.Retry.State == "awaiting_transport")) return false;
            row.Retry = new Retry { RequestedAt = now };
            Add(dev, "queued", "Retry queued for the current look.");
            return true;
        }

        public void Add(Light dev, string status, string message)
        {
            History.AddFirst(new Dictionary<string, object> { { "device", dev.Name }, { "at", Observation.Wall() }, { "status", status }, { "message", message } });
            while (History.Count > 40) History.RemoveLast();
        }

        public void Finish(Observation row, string error)
        {
            row.Retry.State = error != null ? "failed" : "sent";
            Add(row.Adapter, row.Retry.State, error ?? "Current look accepted by the lighting transport.");
        }

        /// <summary>reads: each channel's newest replay delivery (null: nothing yet).</summary>
        public void FollowTransport(Observation row, List<Delivery> reads)
        {
            var pending = row.Retry;
            if (pending == null || pending.State != "awaiting_transport") return;
            var fresh = reads.Where(r => r != null && r.Token == pending.Token).ToList();
            var error = fresh.Select(w => w.Error).FirstOrDefault(e => !string.IsNullOrEmpty(e));
            if (error != null || (fresh.Count > 0 && fresh.Count == reads.Count)) Finish(row, error);
            else if (LightingEngine.Now() >= pending.Deadline) Finish(row, "The lighting worker did not report a fresh delivery.");
        }

        public Dictionary<string, object> Row(Light dev, string error, bool paused, IEnumerable<Delivery> transport = null)
        {
            var observed = Of(dev);
            double? lastSuccess = observed.LastSuccess, lastError = observed.LastError;
            if (transport != null)
            {
                double wall = Observation.Wall(), mono = LightingEngine.Now();
                foreach (var sent in transport)
                {
                    if (sent == null) continue;
                    double stamp = wall - Math.Max(0.0, mono - sent.When);
                    if (!string.IsNullOrEmpty(sent.Error))
                    {
                        error = error ?? sent.Error;
                        lastError = Math.Max(lastError ?? stamp, stamp);
                    }
                    else lastSuccess = Math.Max(lastSuccess ?? stamp, stamp);
                }
            }
            var active = observed.Retry != null ? observed.Retry.State : null;
            string status, message;
            if (active == "queued") { status = "queued"; message = "Retry queued. Waiting for normal lighting control."; }
            else if (active == "retrying") { status = "retrying"; message = "Retrying the current look."; }
            else if (active == "awaiting_transport") { status = "awaiting_transport"; message = "Waiting for the lighting worker to report delivery."; }
            else if (paused) { status = "paused"; message = "System lighting is paused."; }
            else if (!string.IsNullOrEmpty(error)) { status = "attention"; message = error; }
            else if (lastSuccess == null) { status = "idle"; message = "No lighting delivery has been observed yet."; }
            else { status = "ready"; message = "The lighting transport accepted its last update."; }
            bool busy = active == "queued" || active == "retrying" || active == "awaiting_transport";
            return new Dictionary<string, object>
            {
                { "name", dev.Name }, { "kind", dev.Kind }, { "status", status }, { "message", message },
                { "last_success", lastSuccess }, { "last_error", lastError },
                { "actions", paused || busy ? new List<string>() : new List<string> { "recover" } },
            };
        }

        [SelfTest]
        public static void Rows()
        {
            var m = new HealthMonitor();
            var dev = new TestLight("Desk strip", 10);
            Check.That((string)m.Row(dev, null, false)["status"] == "idle", "Health: nothing sent yet is idle");
            m.Of(dev).Success();
            Check.That((string)m.Row(dev, null, false)["status"] == "ready" && (string)m.Row(dev, "Not connected.", false)["status"] == "attention"
                       && (string)m.Row(dev, "x", true)["status"] == "paused" && ((List<string>)m.Row(dev, "x", true)["actions"]).Count == 0,
                       "Health: ready, attention and paused rows");
            Check.That(m.Request(dev) && !m.Request(dev) && (string)m.Row(dev, null, false)["status"] == "queued" && m.History.Count == 1,
                       "Health: one retry at a time, recorded in the history");
            m.Of(dev).Retry.State = "retrying";
            m.Finish(m.Of(dev), null);
            Check.That(m.Of(dev).Retry.State == "sent" && (string)m.History.First.Value["status"] == "sent", "Health: a finished retry is recorded");
            var other = new TestLight("Desk strip", 10);
            Check.That(m.Of(other).LastSuccess == null, "Health: a reconnected device starts a fresh record");
            m.Of(other).Retry = new Retry { State = "awaiting_transport", Token = 3, Deadline = LightingEngine.Now() + 5 };
            m.FollowTransport(m.Of(other), new List<Delivery> { new Delivery("Direct frame", LightingEngine.Now(), null, 2), null });
            Check.That(m.Of(other).Retry.State == "awaiting_transport", "Health: an older cooler write doesn't answer the retry");
            m.FollowTransport(m.Of(other), new List<Delivery> { new Delivery("Direct frame", LightingEngine.Now(), "OSError: gone", 3), null });
            Check.That(m.Of(other).Retry.State == "failed", "Health: a cooler write error ends the retry as failed");
        }
    }

    /// <summary>A short effect test on chosen devices (Diagnostics), using the normal device loop, never saved.</summary>
    public class Probe
    {
        public long Run; public string Effect; public double Started, Ends; public int Brightness = 35;
        public int Samples, Submissions; public string Error = "", PathName = ""; public bool Changed, Lit;
        string[] first;
        public readonly Dictionary<string, object> Transport = new Dictionary<string, object>();

        /// <summary>The test always has valid contrasting colors, even when the saved effect is off or overrides a zone.</summary>
        public Dictionary<string, object> Settings(Dictionary<string, object> saved, string name)
        {
            var s = new Dictionary<string, object>(saved);
            s["power"] = true; s["color"] = "#AD76DA"; s["color2"] = "#367DC4"; s["speed"] = 1.0;
            s["brightness"] = Brightness; s["case_brightness"] = Brightness; s["disabled"] = new List<object>();
            s["tune"] = new Dictionary<string, object> { { name, new Dictionary<string, object> { { "effect", Effect } } } };
            return s;
        }

        public void Record(Rgb[] frame, bool sent, string path)
        {
            Samples++;
            Submissions += sent ? 1 : 0;
            PathName = path;
            Lit |= frame.Any(c => c.R > 0 || c.G > 0 || c.B > 0);
            var now = frame.Select(c => c.ToString()).ToArray();
            if (first == null) first = now;
            else if (!Changed) Changed = !now.SequenceEqual(first);
        }

        public Dictionary<string, object> Summary()
        {
            return new Dictionary<string, object>
            {
                { "run", Run }, { "effect", Effect }, { "brightness", Brightness }, { "active", LightingEngine.Now() < Ends },
                { "samples", Samples }, { "submissions", Submissions }, { "driver_error", Error }, { "path", PathName },
                { "preview_changes", Changed }, { "preview_lit", Lit }, { "transport", new Dictionary<string, object>(Transport) },
            };
        }
    }

    /// <summary>A device that only remembers what it was sent (self-tests: no hardware).</summary>
    public class TestLight : Light
    {
        public readonly List<Rgb[]> Sent = new List<Rgb[]>();
        public readonly List<NativeSpec> NativeSent = new List<NativeSpec>();
        public bool Fail;
        public TestLight(string name, int leds, string kind = "accessory") { Name = name; Leds = leds; Kind = kind; }
        public override void Frame(Rgb[] colors) { if (Fail) throw new System.IO.IOException(Name + ": not connected"); Sent.Add(colors); }
        public override void Native(NativeSpec spec) { NativeSent.Add(spec); }
    }
}
