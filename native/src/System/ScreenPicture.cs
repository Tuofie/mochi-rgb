// A picture or animated GIF behind a cooler screen, placed the way the pages did it in the browser: object-fit cover,
// object-position frame_x% frame_y%, scale(zoom) from that same point, the photo turned by its EXIF note, GIF frames
// composed with their offsets and disposal. Used by PetScreen and DesignScreen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mochi
{
    public sealed class ScreenPicture
    {
        const int S = 640;
        readonly List<BitmapSource> frames = new List<BitmapSource>();
        readonly List<double> delays = new List<double>();
        double total;
        readonly double zoom, fx, fy;

        public bool Animated { get { return frames.Count > 1; } }

        ScreenPicture(double zoom, double fx, double fy) { this.zoom = zoom; this.fx = fx; this.fy = fy; }

        /// <summary>The picture at path framed for the 640 px screen (zoom 100..300, fx / fy 0..100 %), or null when it can't be read.</summary>
        public static ScreenPicture Load(string path, double zoom = 100, double fx = 50, double fy = 50)
        {
            if (path == null) return null;
            var p = new ScreenPicture(zoom, fx, fy);
            try
            {
                BitmapDecoder dec;
                using (var fs = File.OpenRead(path)) dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (dec is GifBitmapDecoder && dec.Frames.Count > 1) p.ComposeGif(dec);
                else { p.frames.Add(Oriented(dec.Frames[0])); p.delays.Add(1); }
                p.total = p.delays.Sum();
                // Framed and scaled once: drawing the full-size picture every frame was most of the work.
                if (p.frames.Count <= 90) for (int i = 0; i < p.frames.Count; i++) p.frames[i] = p.Framed(p.frames[i]);
                return p.frames.Count > 0 ? p : null;
            }
            catch (Exception e) { App.Log("screen: picture " + Path.GetFileName(path) + ": " + e.Message); return null; }
        }

        /// <summary>Draws the picture over the whole screen; t: seconds since the screen started (GIF timing).</summary>
        public void Draw(DrawingContext dc, double t)
        {
            var img = frames[0];
            if (frames.Count > 1)
            {
                double at = ((t % total) + total) % total;
                for (int i = 0; i < delays.Count; i++) { if (at < delays[i]) { img = frames[i]; break; } at -= delays[i]; }
            }
            DrawFramed(dc, img);
        }

        /// <summary>The browser turns photos the way the camera's EXIF note says.</summary>
        static BitmapSource Oriented(BitmapFrame f)
        {
            int o = 1;
            try { var md = f.Metadata as BitmapMetadata; var v = md != null ? md.GetQuery("/app1/ifd/{ushort=274}") : null; if (v != null) o = Convert.ToInt32(v); }
            catch (Exception) { }
            double angle = o == 3 ? 180 : o == 6 ? 90 : o == 8 ? 270 : 0;
            if (angle == 0) { f.Freeze(); return f; }
            var t = new TransformedBitmap(f, new RotateTransform(angle)); t.Freeze(); return t;
        }

        static T Meta<T>(BitmapFrame f, string q, T fallback)
        {
            try { var md = f.Metadata as BitmapMetadata; var v = md != null ? md.GetQuery(q) : null; return v != null ? (T)Convert.ChangeType(v, typeof(T)) : fallback; }
            catch (Exception) { return fallback; }
        }

        /// <summary>Animated GIF frames composed like a browser does (offsets, disposal, 10 ms delays become 100 ms).</summary>
        void ComposeGif(BitmapDecoder dec)
        {
            int w = Meta<int>(dec.Frames[0], "/logscrdesc/Width", dec.Frames[0].PixelWidth), h = Meta<int>(dec.Frames[0], "/logscrdesc/Height", dec.Frames[0].PixelHeight);
            try { var md = dec.Metadata; if (md != null) { w = Convert.ToInt32(md.GetQuery("/logscrdesc/Width")); h = Convert.ToInt32(md.GetQuery("/logscrdesc/Height")); } } catch (Exception) { }
            BitmapSource canvas = null;
            foreach (var f in dec.Frames.Take(300))   // shortcut: longer GIFs stop at 300 frames, raise if someone needs more
            {
                int l = Meta<int>(f, "/imgdesc/Left", 0), top = Meta<int>(f, "/imgdesc/Top", 0), disposal = Meta<int>(f, "/grctlext/Disposal", 0);
                double delay = Meta<int>(f, "/grctlext/Delay", 10) / 100.0;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                    if (canvas != null) dc.DrawImage(canvas, new Rect(0, 0, w, h));
                    dc.DrawImage(f, new Rect(l, top, f.PixelWidth, f.PixelHeight));
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv); rtb.Freeze();
                frames.Add(rtb); delays.Add(delay <= .01 ? .1 : delay);
                if (disposal == 2)
                {
                    var clear = new DrawingVisual();
                    using (var dc = clear.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                        dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(new Rect(l, top, f.PixelWidth, f.PixelHeight))));
                        dc.DrawImage(rtb, new Rect(0, 0, w, h));
                        dc.Pop();
                    }
                    var c2 = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); c2.Render(clear); c2.Freeze(); canvas = c2;
                }
                else if (disposal != 3) canvas = rtb;
            }
        }

        BitmapSource Framed(BitmapSource img)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen()) { dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, S, S)); DrawFramed(dc, img); }
            var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv); rtb.Freeze();
            return rtb;
        }

        void DrawFramed(DrawingContext dc, BitmapSource img)
        {
            if (img.PixelWidth == S && img.PixelHeight == S && img is RenderTargetBitmap) { dc.DrawImage(img, new Rect(0, 0, S, S)); return; }
            double w = img.PixelWidth, h = img.PixelHeight, s = Math.Max(S / w, S / h), dw = w * s, dh = h * s;
            double px = fx / 100.0, py = fy / 100.0;
            dc.PushTransform(new ScaleTransform(zoom / 100.0, zoom / 100.0, S * px, S * py));
            dc.DrawImage(img, new Rect((S - dw) * px, (S - dh) * py, dw, dh));
            dc.Pop();
        }
    }
}
