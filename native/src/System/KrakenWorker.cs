// The Kraken worker (engine.KrakenWorker): owns the Kraken and the NZXT fan controller once NZXT CAM is closed.
// All cooler access happens on its threads: the main one (live status, pump/fan curves, the LCD) and a light thread
// (ring, fan RGB, fan speeds) so the lights keep updating while a screen frame goes over USB. The rest of the app
// sends commands through a queue and reads the public fields. Also the two Lights it feeds (adapters.py):
// KrakenRingAdapter and FanLightsAdapter.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace Mochi
{
    /// <summary>(mode, monotonic time, transport error or null) of the last light write.</summary>
    public class KrakenDelivery
    {
        public readonly string Mode, Error; public readonly double Time;
        public KrakenDelivery(string mode, double time, string error) { Mode = mode; Time = time; Error = error; }
        public object[] ToJson() { return new object[] { Mode, Time, Error }; }
    }

    /// <summary>A screen selection (mode, value); compared by identity, as the Python tuples were.</summary>
    public class ScreenRequest
    {
        public readonly string Mode; public readonly object Value;
        public ScreenRequest(string mode, object value) { Mode = mode; Value = value; }
        public object[] ToJson() { return new[] { Mode, Value is Rgb ? new[] { (int)((Rgb)Value).R, ((Rgb)Value).G, ((Rgb)Value).B } : Value }; }
    }

    /// <summary>Published together: (built-in effect, direct frame).</summary>
    public class RingOutput
    {
        public readonly HwEffect Hw; public readonly Rgb[] Colors;
        public RingOutput(HwEffect hw, Rgb[] colors) { Hw = hw; Colors = colors; }
    }

    public class KrakenWorker
    {
        readonly BlockingCollection<Tuple<string, object[]>> q = new BlockingCollection<Tuple<string, object[]>>();
        readonly Thread thread;
        public volatile Dictionary<string, object> Status = new Dictionary<string, object>();
        public double? StatusAt;
        public volatile string Error = "";
        public double? Fps;                                     // live screen frames per second (for the window)
        public volatile ScreenRequest Screen = new ScreenRequest("none", null);
        public volatile ScreenRequest ScreenRequested;           // the latest selection, including ones waiting in the queue
        public volatile Tuple<ScreenRequest, double> ScreenDelivery;   // after a completed cooler write
        public volatile bool StopFlag;
        public volatile RingOutput Ring = new RingOutput(null, null);
        public volatile Dictionary<int, Rgb[]> FanFrame;         // {channel: colors}
        public volatile Capturer Capturer;                       // its .Preview feeds the app
        public Dictionary<int, HwEffect> FanHw = new Dictionary<int, HwEffect>();      // built-in fan effects
        public List<int> FanChannels = new List<int>();         // fan-controller channels with lights attached
        public Dictionary<int, List<int>> FanAccessories = new Dictionary<int, List<int>>();
        public volatile List<Dictionary<string, object>> FanStatus = new List<Dictionary<string, object>>();   // 3 fan ports
        public double? FanStatusAt;
        public volatile double[][] FanCurve;                     // [(liquid °C, duty %)] for the case fans
        public volatile KrakenDelivery RingDelivery;
        public readonly ConcurrentDictionary<int, KrakenDelivery> FanDelivery = new ConcurrentDictionary<int, KrakenDelivery>();
        public volatile int RingReplay, FanReplay;
        public volatile Tuple<int, KrakenDelivery> RingReplayDelivery;
        public readonly ConcurrentDictionary<int, Tuple<int, KrakenDelivery>> FanReplayDelivery = new ConcurrentDictionary<int, Tuple<int, KrakenDelivery>>();
        public readonly ManualResetEvent Ready = new ManualResetEvent(false);

        public KrakenWorker() { thread = new Thread(Run) { IsBackground = true, Name = "kraken" }; }

        public void Start() { thread.Start(); }
        public bool IsAlive { get { return thread.IsAlive; } }
        public bool Join(int ms) { if (ms < 0) { thread.Join(); return true; } return thread.Join(ms); }
        public object Liquid { get { object v; var s = Status; return s != null && s.TryGetValue("liquid", out v) ? v : null; } }

        public void Send(string cmd, params object[] args)
        {
            if (cmd == "screen")
            {
                var r = new ScreenRequest((string)args[0], args[1]); ScreenRequested = r; args = new object[] { r };
                // Who changed the screen (it restarts the drawing): the first few callers, without line numbers.
                App.Log("screen: requested via " + string.Join(" < ", new System.Diagnostics.StackTrace(1, false).GetFrames().Take(5)
                        .Select(f => f.GetMethod()).Where(m => m != null).Select(m => m.DeclaringType.Name + "." + m.Name)));
            }
            q.Add(Tuple.Create(cmd, args));
        }

        bool DeliverLight(string mode, Action write, int? channel)
        {
            var previous = channel == null ? RingDelivery : (FanDelivery.ContainsKey(channel.Value) ? FanDelivery[channel.Value] : null);
            double now = Mono.Now;
            if (previous != null && previous.Mode == mode && previous.Error != null && now - previous.Time < 1) return false;
            string error = null;
            try { write(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is ArgumentException)) throw;
                error = Py.ErrorName(e) + ": " + e.Message;
                App.Log((channel == null ? "ring" : "fan RGB channel " + (channel + 1)) + " (" + mode + "): " + error);
            }
            var result = new KrakenDelivery(mode, Mono.Now, error);
            if (channel == null) RingDelivery = result; else FanDelivery[channel.Value] = result;
            return error == null;
        }

        bool ReopenFanController(FanController fc)
        {
            FanStatusAt = null;
            try
            {
                fc.Reopen();
                if (!SameAccessories(fc.Accessories(50, 4), FanAccessories))
                    throw new IOException("RGB accessories changed. Release and take Kraken control again to refresh channels.");
            }
            catch (IOException e)
            {
                fc.Close();
                App.Log("fan controller reconnect: " + e.Message);
                return false;
            }
            App.Log("fan controller reconnected");
            return true;
        }

        static bool SameAccessories(Dictionary<int, List<int>> a, Dictionary<int, List<int>> b)
        {
            return a.Count == b.Count && a.All(x => b.ContainsKey(x.Key) && b[x.Key].SequenceEqual(x.Value));
        }

        void Lights(Kraken k, FanController fc)
        {
            Rgb[] sentRing = null;
            HwEffect sentRingHw = null;
            var sentFans = new Dictionary<int, Rgb[]>();
            var sentFanHw = new Dictionary<int, HwEffect>();
            int lastRingReplay = 0, lastFanReplay = 0;
            double lastFan = 0, nextFanRetry = 0, fanRetryDelay = 5;
            double? fanFailedSince = null;
            int ringCount = 0;
            double tCount = Mono.Now;
            while (!StopFlag)
            {
                double tick = Mono.Now;
                int ringReplay = RingReplay, fanReplay = FanReplay;
                if (ringReplay != lastRingReplay) { sentRing = null; sentRingHw = null; lastRingReplay = ringReplay; }
                if (fanReplay != lastFanReplay) { sentFans.Clear(); sentFanHw.Clear(); lastFanReplay = fanReplay; }
                var output = Ring;
                var ringHw = output.Hw; var ring = output.Colors;
                var fans = FanFrame;
                Dictionary<int, HwEffect> fanHw;
                lock (FanHw) fanHw = new Dictionary<int, HwEffect>(FanHw);
                if (Mono.Now - tCount >= 600)       // a health line every 10 minutes is plenty
                {
                    App.Log(string.Format("ring: {0:0.0} updates/s", ringCount / (Mono.Now - tCount)) + (ringHw != null ? " (built-in " + ringHw.Effect + ")" : ""));
                    ringCount = 0; tCount = Mono.Now;
                }
                try
                {
                    var beforeRing = RingDelivery;
                    // Built-in effects: sent once, then the chip animates on its own (smooth, like CAM).
                    if (ringHw != null && !ringHw.Equals(sentRingHw))
                    {
                        if (DeliverLight(ringHw.Effect, () => k.RingEffect(ringHw.Effect, ringHw.Colors, ringHw.Speed), null)) { sentRingHw = ringHw; ringCount++; }
                    }
                    else if (ringHw == null)
                    {
                        if (sentRingHw != null) sentRing = null;
                        sentRingHw = null;
                        if (ring != null && !ReferenceEquals(ring, sentRing))
                            if (DeliverLight("Direct frame", () => k.RingDirect(ring), null)) { sentRing = ring; ringCount++; }
                    }
                    var rrd = RingReplayDelivery;
                    if (ringReplay != 0 && !ReferenceEquals(RingDelivery, beforeRing) && (rrd == null || rrd.Item1 != ringReplay))
                        RingReplayDelivery = Tuple.Create(ringReplay, RingDelivery);
                    if (fc != null)
                    {
                        foreach (var kv in fanHw)
                        {
                            int ch = kv.Key; var hw = kv.Value;
                            HwEffect was;
                            sentFanHw.TryGetValue(ch, out was);
                            if (hw != null && !hw.Equals(was))
                            {
                                KrakenDelivery beforeFan; FanDelivery.TryGetValue(ch, out beforeFan);
                                if (DeliverLight(hw.Effect, () => fc.ChannelEffect(ch, hw.Effect, hw.Colors, hw.Speed), ch)) sentFanHw[ch] = hw;
                                NoteFanReplay(fanReplay, ch, beforeFan);
                            }
                        }
                        foreach (var ch in sentFanHw.Keys.ToList())
                        {
                            HwEffect hw;
                            if (!fanHw.TryGetValue(ch, out hw) || hw == null) { sentFanHw.Remove(ch); sentFans.Remove(ch); }
                        }
                    }
                    if (fc != null && fans != null)
                    {
                        foreach (var kv in fans)
                        {
                            int ch = kv.Key; var cols = kv.Value;
                            HwEffect hw; Rgb[] was;
                            fanHw.TryGetValue(ch, out hw);
                            sentFans.TryGetValue(ch, out was);
                            if (cols != null && cols.Length > 0 && hw == null && !ReferenceEquals(cols, was))
                            {
                                KrakenDelivery beforeFan; FanDelivery.TryGetValue(ch, out beforeFan);
                                if (DeliverLight("Direct frame", () => fc.ChannelDirect(ch, cols, cols.Length), ch)) sentFans[ch] = cols;
                                NoteFanReplay(fanReplay, ch, beforeFan);
                            }
                        }
                        var active = new HashSet<int>(fans.Keys.Concat(fanHw.Keys));
                        if (active.Count > 0 && active.All(ch => { KrakenDelivery d; return FanDelivery.TryGetValue(ch, out d) && (d.Error ?? "").StartsWith("OSError:"); }))
                        {
                            if (fanFailedSince == null) fanFailedSince = tick;
                            if (tick - fanFailedSince.Value >= 2 && tick >= nextFanRetry)
                            {
                                if (ReopenFanController(fc))
                                {
                                    sentFans.Clear(); sentFanHw.Clear(); FanDelivery.Clear();
                                    fanFailedSince = null; fanRetryDelay = 5;
                                }
                                nextFanRetry = tick + fanRetryDelay;
                                fanRetryDelay = Math.Min(60, fanRetryDelay * 2);
                            }
                        }
                        else { fanFailedSince = null; fanRetryDelay = 5; }
                    }
                    if (fc != null && Mono.Now - lastFan > 2)
                    {
                        var result = fc.Status(2);
                        if (result.Count > 0) { FanStatus = result; FanStatusAt = Mono.Now; }
                        var liquid = Liquid;
                        var curve = FanCurve;
                        if (curve != null && liquid != null)
                        {
                            double duty = Hue2.Interp(curve, Convert.ToDouble(liquid));
                            for (int port = 0; port < 3; port++) fc.SetDuty(port, duty);
                        }
                        lastFan = Mono.Now;
                    }
                }
                catch (Exception e)
                {
                    App.Log("lights: " + Py.ErrorName(e) + ": " + e.Message);
                    Thread.Sleep(1000);
                }
                Thread.Sleep(Math.Max(1, (int)((0.02 - (Mono.Now - tick)) * 1000)));
            }
        }

        void NoteFanReplay(int fanReplay, int ch, KrakenDelivery before)
        {
            KrakenDelivery now; FanDelivery.TryGetValue(ch, out now);
            Tuple<int, KrakenDelivery> was; FanReplayDelivery.TryGetValue(ch, out was);
            if (fanReplay != 0 && !ReferenceEquals(now, before) && (was == null ? 0 : was.Item1) != fanReplay)
                FanReplayDelivery[ch] = Tuple.Create(fanReplay, now);
        }

        /// <summary>For http pages (like the Mochi screen on port 8098): wait until it answers.</summary>
        static void WaitForPage(string url, Func<bool> cancelled, int limit = 90)
        {
            if (!url.StartsWith("http")) return;
            double end = Mono.Now + limit;
            while (Mono.Now < end && !cancelled())
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 2000;
                    using (req.GetResponse()) { }
                    return;
                }
                catch (Exception) { Thread.Sleep(2000); }
            }
            if (!cancelled()) App.Log("screen page " + url + " didn't answer in " + limit + " s");
        }

        /// <summary>Windows' ERROR_DEVICE_NOT_CONNECTED (1167): the USB device this handle was opened on is gone.</summary>
        public static bool Gone(Exception e) { return e is IOException && (e.HResult & 0xFFFF) == 1167; }

        void Run()
        {
            Kraken k = null;
            FanController fc = null;
            WebRenderer renderer = null;
            Thread lights = null;
            bool streaming = false;
            double lastStatus = 0, lastData = 0;
            try
            {
                var found = Kraken.Find();
                if (found.Count == 0) { Error = "Kraken not found"; return; }
                k = found[0];
                App.Log("kraken: " + k.Connect());
                try
                {
                    var fcs = FanController.Find();
                    if (fcs.Count > 0)
                    {
                        fc = fcs[0].Open();
                        FanAccessories = fc.Accessories();
                        FanChannels = FanAccessories.Where(a => a.Value.Count > 0).Select(a => a.Key).ToList();
                    }
                }
                catch (IOException e)
                {
                    if (fc != null) fc.Close();
                    App.Log("fan controller initialization: " + e.Message);
                    fc = null;
                }
                k.RingChannel();
                // Everything that asks the devices questions happens before the light thread starts.
                App.Log("kraken: LCD orientation byte " + k.Orientation + ", accessories " + Describe(k.Accessories())
                        + (fc != null ? ", fan controller " + Describe(FanAccessories) : ""));
                Ready.Set();
                // Ring + fan lights + fan speeds run in their own thread, so they keep updating
                // while a screen frame is going over USB.
                var kk = k; var ff = fc;
                lights = new Thread(() => Lights(kk, ff)) { IsBackground = true, Name = "kraken lights" };
                lights.Start();
                int retries = 0, gone = 0;
                var capMs = new List<int>();
                double tWindow = Mono.Now;
                byte[] nextRgbx = null;
                bool q565 = true;               // compressed live stream, like NZXT CAM
                int q565Frames = 0, sentSeq = 0;
                Action stopCapture = () =>
                {
                    var c = Capturer;
                    if (c != null) c.StopAndJoin(3000);
                    Capturer = null;
                };
                while (!StopFlag)
                {
                    Tuple<string, object[]> item;
                    string cmd = q.TryTake(out item, streaming ? 1 : 500) ? item.Item1 : null;
                    var args = item != null ? item.Item2 : null;
                    try
                    {
                        if (cmd == "curves") k.SetCurves((double[][])args[0], (double[][])args[1]);
                        else if (cmd == "brightness") k.SetBrightness(Convert.ToInt32(args[0]));
                        else if (cmd == "screen")
                        {
                            var req = (ScreenRequest)args[0];
                            if (!ReferenceEquals(req, ScreenRequested)) continue;
                            nextRgbx = null; sentSeq = 0; Fps = null;
                            stopCapture();
                            if (renderer != null) { renderer.Dispose(); renderer = null; }
                            if (streaming) { k.StopStream(); streaming = false; }
                            if (!ReferenceEquals(req, Screen)) retries = 0;
                            Screen = req;
                            if (req.Mode == "web")
                            {
                                var url = (string)req.Value;
                                if (!DesignScreen.Native(url))      // drawn by Mochi itself: no page to wait for
                                    WaitForPage(url, () => StopFlag || !ReferenceEquals(req, ScreenRequested));
                                if (StopFlag || !ReferenceEquals(req, ScreenRequested)) continue;
                                if (q565)
                                {
                                    k.StartQ565();                // the capturer owns its own hidden browser
                                    var c = new Capturer(url, this);
                                    Capturer = c;
                                    c.Start();
                                    renderer = null;
                                }
                                else
                                {
                                    renderer = new WebRenderer(url, 640, 0, null);
                                    Thread.Sleep(1500);
                                    k.StartStream();
                                }
                                streaming = true;
                                q565Frames = 0;
                            }
                            else if (req.Mode == "gif") k.ShowGif((string)req.Value);
                            else if (req.Mode == "color") k.ShowColor((Rgb)req.Value);
                            else if (req.Mode == "liquid") k.ShowLiquidTemp();
                            if (req.Mode == "gif" || req.Mode == "color" || req.Mode == "liquid") ScreenDelivery = Tuple.Create(req, Mono.Now);
                        }
                        else if (cmd == "stop") break;

                        double now = Mono.Now;
                        if (now - lastStatus > 2)
                        {
                            Status = k.Status();
                            StatusAt = Mono.Now;
                            lastStatus = now;
                        }
                        if (streaming)
                        {
                            if (!q565)
                            {
                                if (!renderer.Alive()) throw new IOException("screen renderer exited");
                                if (now - lastData > 2) { Monitoring.Inject(renderer, this); lastData = now; }
                            }
                            if (q565)
                            {
                                // The capturer draws + compresses frames non-stop; here we only send the newest one,
                                // so drawing and USB run at the same time.
                                var c = Capturer;
                                if (c == null) throw new IOException("screen capture isn't running");
                                if (c.Error != null) throw new IOException("screen capture: " + c.Error);
                                var frame = c.Latest;
                                int seq = c.Seq;
                                if (seq == sentSeq || frame == null) { Thread.Sleep(2); continue; }
                                sentSeq = seq;
                                try { k.Q565Begin(frame); }
                                catch (IOException e)
                                {
                                    // Mochi's own screens need Q565 (every Kraken Elite V2 takes it): never fall back to a browser.
                                    if (q565Frames == 0 && !DesignScreen.Native((string)Screen.Value))
                                    {
                                        App.Log("screen: Q565 streaming refused (" + e.Message + "); using the slower image mode");
                                        stopCapture();
                                        q565 = false; nextRgbx = null;
                                        renderer = new WebRenderer((string)Screen.Value, 640, 0, null);
                                        Thread.Sleep(1500);
                                        k.StopStream();
                                        k.StartStream();
                                        continue;
                                    }
                                    throw;
                                }
                                k.Q565Finish();
                                ScreenDelivery = Tuple.Create(Screen, Mono.Now);
                                q565Frames++;
                                retries = 0;
                                Error = "";
                                if (q565Frames % 60 == 0)
                                {
                                    var fm = k.FrameMs.Skip(Math.Max(0, k.FrameMs.Count - 60)).ToList();
                                    List<int> cm;
                                    lock (c.CapMs) cm = c.CapMs.Skip(Math.Max(0, c.CapMs.Count - 60)).ToList();
                                    var st = k.Steps.Skip(Math.Max(0, k.Steps.Count - 60)).ToList();
                                    var avg = Enumerable.Range(0, 4).Select(i => st.Sum(v => v[i]) / Math.Max(1, st.Count)).ToArray();
                                    double fps = 60 / Math.Max(0.001, Mono.Now - tWindow);
                                    Fps = Math.Round(fps, 1);           // shown in the window
                                    if (q565Frames % 6000 == 0 || q565Frames == 60)     // log ~every 10 minutes
                                        App.Log(string.Format("screen: {0:0.0} fps (draw {1} ms, send {2} ms, in parallel; ack {3} ms, usb {4} ms, finish {5} ms, {6} KB)",
                                                              fps, cm.Sum() / Math.Max(1, cm.Count), fm.Sum() / Math.Max(1, fm.Count), avg[0], avg[1], avg[2], avg[3]));
                                    k.FrameMs.Clear(); lock (c.CapMs) c.CapMs.Clear(); k.Steps.Clear(); tWindow = Mono.Now;
                                }
                                continue;
                            }
                            if (nextRgbx == null) nextRgbx = renderer.FrameRgbx();
                            k.StreamBegin(nextRgbx);
                            double tCap = Mono.Now;
                            nextRgbx = renderer.FrameRgbx();      // drawn while the cooler receives the last one
                            capMs.Add((int)((Mono.Now - tCap) * 1000));
                            k.StreamFinish();
                            ScreenDelivery = Tuple.Create(Screen, Mono.Now);
                            q565Frames++;
                            retries = 0;
                            if (capMs.Count >= 40)
                            {
                                var fm = k.FrameMs.Skip(Math.Max(0, k.FrameMs.Count - 40)).ToList();
                                App.Log(string.Format("screen: capture {0} ms, cooler {1} ms per frame (image slots), {2:0.0} fps",
                                                      capMs.Sum() / capMs.Count, fm.Sum() / Math.Max(1, fm.Count), 40 / Math.Max(0.001, Mono.Now - tWindow)));
                                var st = k.Steps.Skip(Math.Max(0, k.Steps.Count - 40)).ToList();
                                if (st.Count > 0)
                                {
                                    var avg = Enumerable.Range(0, 4).Select(i => st.Sum(v => v[i]) / st.Count).ToArray();
                                    App.Log(string.Format("screen steps ms: slot {0}, open {1}, usb {2}, show {3}", avg[0], avg[1], avg[2], avg[3]));
                                }
                                capMs.Clear(); k.FrameMs.Clear(); tWindow = Mono.Now; k.Steps.Clear();
                            }
                        }
                        Error = "";
                    }
                    catch (Exception e)          // never let the screen kill the cooler thread
                    {
                        Error = e.Message;
                        App.Log("kraken: " + Py.ErrorName(e) + ": " + e.Message);
                        // The Kraken left USB (it re-enumerates now and then): this handle is dead for good. End the
                        // thread so the 30 s watchdog (SystemModule) finds it again and re-applies screen, curves and lights.
                        if (Gone(e) && ++gone >= 3) { App.Log("kraken: the device left USB; reconnecting"); break; }
                        if (!Gone(e)) gone = 0;
                        if ((streaming || renderer != null) && Screen != null && Screen.Mode == "web" && retries < 5)
                        {
                            retries++;
                            stopCapture();
                            // The hidden browser died or stalled: start it again with the same screen.
                            try { if (renderer != null) renderer.Dispose(); } catch (Exception) { }
                            renderer = null; streaming = false;
                            try { k.StopStream(); } catch (IOException) { }
                            if (ReferenceEquals(Screen, ScreenRequested)) q.Add(Tuple.Create("screen", new object[] { Screen }));
                        }
                        if (ReferenceEquals(Screen, ScreenRequested)) Thread.Sleep(2000);
                    }
                }
            }
            catch (Exception e)
            {
                Error = e.Message;
                App.Log("kraken thread stopped: " + Py.ErrorName(e) + ": " + e.Message);
            }
            finally
            {
                Ready.Set();
                // Stop the light thread BEFORE closing the devices it writes to.
                StopFlag = true;
                if (lights != null) lights.Join(3000);
                var cap = Capturer;
                if (cap != null) cap.StopAndJoin(3000);
                try { if (renderer != null) renderer.Dispose(); } catch (Exception) { }
                if (k != null)
                {
                    try { k.StopStream(); }
                    finally { k.Close(); }
                }
                if (fc != null) fc.Close();
            }
        }

        static string Describe(Dictionary<int, List<int>> acc)
        {
            return "{" + string.Join(", ", acc.Select(a => a.Key + ": [" + string.Join(", ", a.Value) + "]")) + "}";
        }
    }

    /// <summary>The Kraken's light ring. Frames go to the Kraken worker thread (it owns the device).</summary>
    public class KrakenRingAdapter : Light
    {
        public readonly KrakenWorker W;
        HwEffect ringHw;
        public override string Link { get { return "Inside the PC · internal USB header · the cooler's pump head"; } }

        public KrakenRingAdapter(KrakenWorker worker)
        {
            W = worker; Name = "NZXT Kraken ring"; Kind = "cooler"; Leds = 24;
            Fps = 5;                    // Mochi's own looks reach this ring as one steady colour (Kraken.RingDirect)
            Keepalive = 2;
            Zones = new List<Zone> { new Zone("Ring", 0, 24) };
            // The ring ignores per-LED frames (checked on the cooler), so every effect its chip has runs on the chip
            Natives = Hue2.Names.Where(n => n != "Fixed").ToArray();
            Aliases = new Dictionary<string, string> { { "Tai chi", "Tai chi" }, { "Water cooler", "Water cooler" }, { "Loading", "Loading" } };
        }

        public override void Frame(Rgb[] colors) { W.Ring = new RingOutput(ringHw, (Rgb[])colors.Clone()); }

        /// <summary>Always on the chip: drawn by Mochi the effect could only be one colour (a rainbow can't be dimmed there).</summary>
        public override bool AllowsNative(string effect, int brightness, double speed) { return Natives.Contains(effect); }

        /// <summary>{zone: (effect, colors, speed)} zones that run one of NZXT's built-in effects -> the zones taken.</summary>
        public IEnumerable<string> HardwareZones(Dictionary<string, NativeSpec> hw)      // the lighting engine's type (it calls this by name)
        {
            if (CurrentNative == null)
            {
                NativeSpec s;
                ringHw = hw != null && hw.TryGetValue("Ring", out s) && s != null
                    ? new HwEffect(s.Effect, Hue2.Palette2(s.Effect, s.Color1, s.Color2), s.Speed) : null;
            }
            return ringHw != null && hw != null ? (IEnumerable<string>)hw.Keys.ToList() : new string[0];
        }

        public override void Native(NativeSpec spec)
        {
            CurrentNative = spec;
            if (spec == null) { ringHw = null; return; }
            ringHw = new HwEffect(spec.Effect, Hue2.Palette2(spec.Effect, spec.Color1, spec.Color2), spec.Speed);
            W.Ring = new RingOutput(ringHw, null);
        }
    }

    /// <summary>The fans and strips on the NZXT controller's RGB channels: one zone per accessory it reports.</summary>
    public class FanLightsAdapter : Light
    {
        public const int PerChannel = 40;
        public readonly KrakenWorker W;
        public readonly List<int> Channels;
        public readonly Dictionary<string, int> ZoneChannel = new Dictionary<string, int>();
        public readonly List<Tuple<string, int>> FanModels = new List<Tuple<string, int>>();
        readonly string link;
        public override string Link { get { return link; } }

        public FanLightsAdapter(KrakenWorker worker, List<int> channels)
        {
            W = worker; Channels = channels; Name = "NZXT fans & strips"; Kind = "fans"; Fps = 15; Keepalive = 2;
            Leds = PerChannel * channels.Count;
            int n = 0;
            var acc = worker.FanAccessories ?? new Dictionary<int, List<int>>();
            for (int i = 0; i < channels.Count; i++)
            {
                int ch = channels[i], offset = i * PerChannel;
                List<int> ids;
                if (!acc.TryGetValue(ch, out ids) || ids == null || ids.Count == 0) ids = new List<int> { 0 };
                foreach (var aid in ids)
                {
                    n++;
                    Tuple<string, int> m;
                    if (!Hue2.Accessories.TryGetValue(aid, out m)) m = Tuple.Create("RGB device", 8);
                    string model = m.Item1;
                    int count = Math.Min(m.Item2, PerChannel - (offset - i * PerChannel));
                    bool fan = new[] { "F120", "F140", "F360", "Aer" }.Any(model.Contains);
                    if (fan) for (int j = 0; j < (aid == 0x1D ? 3 : 1); j++) FanModels.Add(Tuple.Create(model, ch + 1));
                    var zone = fan ? "Fan " + n + " · " + model : model + " (" + n + ")";
                    Zones.Add(new Zone(zone, offset, count));
                    ZoneChannel[zone] = ch;
                    offset += count;
                }
            }
            link = "Inside the PC · internal USB header · " + Zones.Count + " fans / strips on " + channels.Count
                   + " channel" + (channels.Count != 1 ? "s" : "") + " of the NZXT controller";
            // The six-port 1E71:2011's native preset transport is not established.
            // Keep saved preset choices usable through the same direct RGB path as manual colors.
            foreach (var name in Hue2.Names.Where(x => x != "Fixed").Concat(new[] { "Tai chi", "Water cooler", "Loading" })) Aliases[name] = name;
        }

        public override void Frame(Rgb[] colors)
        {
            W.FanFrame = Channels.Select((ch, i) => new { ch, i })
                                 .ToDictionary(x => x.ch, x => colors.Skip(x.i * PerChannel).Take(PerChannel).ToArray());
        }
    }

    public static class KrakenWorkerTests
    {
        [SelfTest]
        public static void DeviceGone()
        {
            Check.That(KrakenWorker.Gone(new IOException("The device is not connected.", unchecked((int)0x8007048F)))
                       && !KrakenWorker.Gone(new IOException("Kraken write failed for 2a04")) && !KrakenWorker.Gone(new InvalidOperationException("x")),
                       "Kraken: a device that left USB ends the thread so the watchdog reconnects it");
        }

        [SelfTest]
        public static void Adapters()
        {
            var w = new KrakenWorker();
            w.FanAccessories = new Dictionary<int, List<int>> { { 0, new List<int> { 0x1D, 0x13 } }, { 1, new List<int>() }, { 2, new List<int> { 0x09 } } };
            var f = new FanLightsAdapter(w, new List<int> { 0, 2 });
            Check.That(f.Leds == 80 && f.Zones.Count == 3 && f.Zones[0].Name == "Fan 1 · F360 RGB Core" && f.Zones[0].Count == 24
                       && f.Zones[1].Start == 24 && f.Zones[1].Count == 16 && f.Zones[2].Name == "Underglow 300 mm (3)" && f.Zones[2].Start == 40
                       && f.FanModels.Count == 4 && f.ZoneChannel["Underglow 300 mm (3)"] == 2, "NZXT fans: one zone per accessory, capped at 40 a channel");
            f.Frame(Enumerable.Range(0, 80).Select(i => new Rgb(i, 0, 0)).ToArray());
            Check.That(w.FanFrame[2][0].R == 40 && w.FanFrame[0].Length == 40, "NZXT fans: frame split per channel for the worker");
            var r = new KrakenRingAdapter(w);
            r.Native(new NativeSpec { Effect = "Fading", Color1 = new Rgb(1, 0, 0), Color2 = new Rgb(0, 0, 1), Speed = 1 });
            Check.That(w.Ring.Hw != null && w.Ring.Hw.Colors.Length == 2 && !r.Natives.Contains("Fixed") && r.AllowsNative("Pulse", 50, 1)
                       && !r.AllowsNative("Tai chi", 100, 1), "Kraken ring: chip effects with their palette; Mochi-only effects drawn as one colour");
            r.Native(null);
            r.Frame(new[] { new Rgb(9, 9, 9) });
            Check.That(w.Ring.Hw == null && w.Ring.Colors.Length == 1, "Kraken ring: frames handed to the worker");
            var req = new ScreenRequest("color", new Rgb(1, 2, 3));
            Check.That(Store.Json.Serialize(req.ToJson()) == "[\"color\",[1,2,3]]", "Kraken: screen selection as [mode, value] JSON");
        }
    }
}
