# Prepares the device product photos for the Devices page: removes a plain background, crops to the product, resizes.
# Usage: prep_photos.ps1 <source folder> <output folder>
param([string]$Src, [string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Prep {
  static int[] Read(Bitmap b) { var d = b.LockBits(new Rectangle(0,0,b.Width,b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var px = new int[b.Width*b.Height]; Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d); return px; }
  static Bitmap Write(int[] px, int w, int h) { var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    var d = b.LockBits(new Rectangle(0,0,w,h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb); Marshal.Copy(px, 0, d.Scan0, px.Length); b.UnlockBits(d); return b; }
  static int Dist(int a, int c) { int dr=((a>>16)&255)-((c>>16)&255), dg=((a>>8)&255)-((c>>8)&255), db=(a&255)-(c&255); return Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))); }
  // Flood fill from the edges: pixels close to the background color become transparent, with a soft edge.
  public static Bitmap RemoveBg(Bitmap src, int tol, int soft) {
    int w = src.Width, h = src.Height; var px = Read(src); int bg = px[0];
    var seen = new bool[w*h]; var q = new Queue<int>();
    for (int x = 0; x < w; x++) { q.Enqueue(x); q.Enqueue((h-1)*w+x); }
    for (int y = 0; y < h; y++) { q.Enqueue(y*w); q.Enqueue(y*w+w-1); }
    while (q.Count > 0) { int i = q.Dequeue(); if (i < 0 || i >= px.Length || seen[i]) continue;
      int dd = Dist(px[i], bg); if (dd > tol + soft) continue; seen[i] = true;
      int a = dd <= tol ? 0 : (int)(255.0 * (dd - tol) / soft);
      int oa = (px[i] >> 24) & 255; px[i] = (Math.Min(a, oa) << 24) | (px[i] & 0xFFFFFF);
      if (dd > tol) continue;
      int x = i % w; if (x > 0) q.Enqueue(i-1); if (x < w-1) q.Enqueue(i+1); q.Enqueue(i-w); q.Enqueue(i+w); }
    return Write(px, w, h);
  }
  public static Rectangle Content(Bitmap b, int minAlpha) { var px = Read(b); int w=b.Width,h=b.Height,x0=w,y0=h,x1=0,y1=0;
    for (int y=0;y<h;y++) for (int x=0;x<w;x++) if (((px[y*w+x]>>24)&255) > minAlpha) { if(x<x0)x0=x; if(x>x1)x1=x; if(y<y0)y0=y; if(y>y1)y1=y; }
    return x1 < x0 ? new Rectangle(0,0,w,h) : Rectangle.FromLTRB(x0,y0,x1+1,y1+1); }
}
'@
New-Item -ItemType Directory -Force $Out | Out-Null
function Save-Photo($name, $outName, [int]$maxSide, [int]$tol = -1, [int]$soft = 24, $crop = $null) {
    $img = [System.Drawing.Bitmap]::FromFile((Join-Path $Src $name))
    $b = New-Object System.Drawing.Bitmap $img.Width, $img.Height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b); $g.DrawImage($img, 0, 0, $img.Width, $img.Height); $g.Dispose(); $img.Dispose()
    if ($crop) { $c = $b.Clone((New-Object System.Drawing.Rectangle $crop[0], $crop[1], $crop[2], $crop[3]), $b.PixelFormat); $b.Dispose(); $b = $c }
    if ($tol -ge 0) { $n = [Prep]::RemoveBg($b, $tol, $soft); $b.Dispose(); $b = $n }
    $r = [Prep]::Content($b, 12); $pad = 8
    $r = [System.Drawing.Rectangle]::FromLTRB([Math]::Max(0, $r.Left - $pad), [Math]::Max(0, $r.Top - $pad), [Math]::Min($b.Width, $r.Right + $pad), [Math]::Min($b.Height, $r.Bottom + $pad))
    $c = $b.Clone($r, $b.PixelFormat); $b.Dispose()
    $s = [Math]::Min(1.0, $maxSide / [Math]::Max($c.Width, $c.Height))
    $w = [int]($c.Width * $s); $h = [int]($c.Height * $s)
    $o = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($o); $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'HighQuality'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($c, 0, 0, $w, $h); $g.Dispose(); $c.Dispose()
    $o.Save((Join-Path $Out $outName), [System.Drawing.Imaging.ImageFormat]::Png); $o.Dispose()
    "$outName ${w}x${h}"
}
Save-Photo 'mouse.png'      'basilisk-v3.png'     900
Save-Photo 'bungee.jpg'     'bungee-v3.png'       1100 10 18
Save-Photo 'mic.jpg'        'quadcast-s.png'      1000 8 30
Save-Photo 'arctis.png'     'arctis-5.png'        1000
Save-Photo 'g733-white.png' 'g733.png'            1000
Save-Photo 'gpu-ra.png'     'rtx-4070-ti.png'     1400 -1 24 @(0, 0, 4000, 3420)
Save-Photo 'ram1.png'       'vengeance-ddr5.png'  1200
Save-Photo 'board.jpg'      'tuf-z790-plus.png'   900 6 18
Save-Photo 'arctis-side.png'  'arctis-5-side.png' 900
Save-Photo 'g733-white-2.png' 'g733-side.png'     900
