// Draws every effect and keeps every device fed. A device that stops answering is closed and found again by
// the next scan (every 30 s), so unplugging and replugging needs nothing from the user.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Mochi
{
    public class Look
    {
        public string Effect = "Static";          // Static, Breathing, Spectrum, Rainbow wave, Off
        public Rgb Color = new Rgb(0, 255, 102);
        public int Brightness = 100;               // 0..100
        public double Speed = 1.0;

        public static readonly string[] Effects = { "Static", "Breathing", "Spectrum", "Rainbow wave", "Off" };
    }

    public static class Effects
    {
        public static Rgb Hue(double h)
        {
            h = ((h % 1) + 1) % 1 * 6;
            int i = (int)h; double f = h - i;
            int q = (int)(255 * (1 - f)), t = (int)(255 * f);
            switch (i)
            {
                case 0: return new Rgb(255, t, 0);
                case 1: return new Rgb(q, 255, 0);
                case 2: return new Rgb(0, 255, t);
                case 3: return new Rgb(0, q, 255);
                case 4: return new Rgb(t, 0, 255);
                default: return new Rgb(255, 0, q);
            }
        }

        /// <summary>The colours of every light at time t (seconds).</summary>
        public static Rgb[] Render(Look look, int leds, double t)
        {
            var colors = new Rgb[leds];
            double k = look.Brightness / 100.0, s = Math.Max(0.1, look.Speed);
            for (int i = 0; i < leds; i++)
            {
                Rgb c;
                switch (look.Effect)
                {
                    case "Off": c = new Rgb(); break;
                    case "Breathing": c = look.Color.Scale((1 - Math.Cos(t * s * Math.PI)) / 2); break;
                    case "Spectrum": c = Hue(t * s / 10); break;
                    case "Rainbow wave": c = Hue(t * s / 5 - (double)i / Math.Max(1, Math.Min(leds, 24))); break;
                    default: c = look.Color; break;
                }
                colors[i] = c.Scale(k);
            }
            return colors;
        }
    }

    public class Engine
    {
        readonly Action<string> log;
        readonly List<ILight> lights = new List<ILight>();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        public Look Look = new Look();

        public Engine(Action<string> log) { this.log = log; }

        public List<ILight> Lights { get { lock (lights) return lights.ToList(); } }

        public void Start()
        {
            new Thread(ScanLoop) { IsBackground = true, Name = "device scan" }.Start();
        }

        public void Stop()
        {
            stop.Set();
            foreach (var l in Lights) Drop(l, null);
        }

        void ScanLoop()
        {
            do
            {
                List<string> have;
                lock (lights) have = lights.Select(l => l.Name).ToList();
                foreach (var d in Devices.Discover(log, have))
                {
                    lock (lights) lights.Add(d);
                    log(d.Name + " connected");
                    var light = d;
                    new Thread(() => Feed(light)) { IsBackground = true, Name = d.Name }.Start();
                }
            } while (!stop.WaitOne(30000));
        }

        void Feed(ILight light)
        {
            var t0 = DateTime.UtcNow;
            int delay = 1000 / Math.Max(1, light.Fps);
            while (!stop.WaitOne(delay))
            {
                try { light.Frame(Effects.Render(Look, light.Leds, (DateTime.UtcNow - t0).TotalSeconds)); }
                catch (Exception e) { Drop(light, e.Message); return; }
            }
        }

        void Drop(ILight light, string why)
        {
            lock (lights) lights.Remove(light);
            try { light.Dispose(); } catch (Exception) { }
            if (why != null) log(light.Name + " disconnected (" + why + "); Mochi will find it again");
        }
    }
}
