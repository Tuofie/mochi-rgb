# Draws the animated Stream Dock keys (assets\dock_*.gif, 144x144, 30 frames at 50 ms, looping) in the Mochi
# style of make_dock_icons.ps1: dark tile, pink corners, pink-to-blue ring, white label.
#   powershell -File tools\make_dock_gifs.ps1
# Built with Windows' own GIF encoder (WPF): nothing to install.
Add-Type -AssemblyName System.Drawing, PresentationCore, WindowsBase
$assets = Join-Path (Split-Path $PSScriptRoot) "assets"
$Frames = 30
$pink = [Drawing.Color]::FromArgb(255, 92, 190); $blue = [Drawing.Color]::FromArgb(150, 210, 255)
$white = [Drawing.Color]::FromArgb(240, 236, 250)

function Get-Hue([double]$h) {      # 0..1 -> bright colour, for the effects key
    $c = [Drawing.Color]::White; $i = [math]::Floor($h * 6) % 6; $f = $h * 6 - [math]::Floor($h * 6)
    $q = [int](255 * (1 - $f)); $u = [int](255 * $f)
    switch ($i) { 0 { $c = [Drawing.Color]::FromArgb(255, $u, 90) } 1 { $c = [Drawing.Color]::FromArgb($q, 255, 90) } 2 { $c = [Drawing.Color]::FromArgb(90, 255, $u) }
                  3 { $c = [Drawing.Color]::FromArgb(90, $q, 255) } 4 { $c = [Drawing.Color]::FromArgb($u, 90, 255) } 5 { $c = [Drawing.Color]::FromArgb(255, 90, $q) } }
    $c
}

function Draw-Tile($g, [double]$t, $tag, $label, $ringA, $ringB) {
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([Drawing.Color]::FromArgb(25, 20, 39))
    # soft breathing glow behind the ring
    $path = New-Object Drawing.Drawing2D.GraphicsPath; $path.AddEllipse(20, 10, 104, 104)
    $glow = New-Object Drawing.Drawing2D.PathGradientBrush $path
    $glow.CenterColor = [Drawing.Color]::FromArgb([int](50 + 35 * [math]::Sin($t * 2 * [math]::PI)), $ringA)
    $glow.SurroundColors = [Drawing.Color[]]@([Drawing.Color]::FromArgb(0, $ringA)); $g.FillEllipse($glow, 20, 10, 104, 104)
    $corner = New-Object Drawing.Pen $pink, 3
    $g.DrawLines($corner, [Drawing.Point[]]@((New-Object Drawing.Point 6, 26), (New-Object Drawing.Point 6, 6), (New-Object Drawing.Point 26, 6)))
    $g.DrawLines($corner, [Drawing.Point[]]@((New-Object Drawing.Point 118, 137), (New-Object Drawing.Point 137, 137), (New-Object Drawing.Point 137, 118)))
    $g.DrawString($tag, (New-Object Drawing.Font "Consolas", 7.5), (New-Object Drawing.SolidBrush $pink), 12, 12)
    # the ring's colours sweep round once per loop
    $ring = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Rectangle 42, 32, 60, 60), $ringA, $ringB, [single]($t * 360))
    $g.DrawEllipse((New-Object Drawing.Pen $ring, 5), 44, 34, 56, 56)
    $dash = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(90, 84, 110)), 1
    $dash.DashStyle = 'Dash'; $g.DrawLine($dash, 14, 103, 130, 103)
    $fmt = New-Object Drawing.StringFormat; $fmt.Alignment = 'Center'
    $g.DrawString($label, (New-Object Drawing.Font "Segoe UI", 10.5, ([Drawing.FontStyle]::Bold)), [Drawing.Brushes]::White, (New-Object Drawing.RectangleF 0, 110, 144, 22), $fmt)
    $ring
}

function Draw-Sun($g, [double]$cx, [double]$cy, [double]$r, [double]$ray, [double]$turn, $color) {
    $pen = New-Object Drawing.Pen $color, 3; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    for ($i = 0; $i -lt 8; $i++) {
        $a = $turn + $i * [math]::PI / 4
        $g.DrawLine($pen, [single]($cx + [math]::Cos($a) * ($r + 4)), [single]($cy + [math]::Sin($a) * ($r + 4)),
                          [single]($cx + [math]::Cos($a) * ($r + 4 + $ray)), [single]($cy + [math]::Sin($a) * ($r + 4 + $ray)))
    }
    $g.FillEllipse((New-Object Drawing.SolidBrush $color), [single]($cx - $r), [single]($cy - $r), [single]($r * 2), [single]($r * 2))
}

function Draw-Bulb($g, $fill, $outline) {
    $g.FillEllipse($fill, 61, 45, 22, 22); $g.FillRectangle($fill, 66, 63, 12, 8)
    if ($outline) { $g.DrawEllipse($outline, 61, 45, 22, 22) }
    $base = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(160, 156, 180))
    $g.FillRectangle($base, 66, 72, 12, 3); $g.FillRectangle($base, 67, 76, 10, 3)
}

$keys = [ordered]@{
    "dock_mochi" = @("MOCHI / LINK", "MOCHI RGB", $pink, $blue, {
        param($g, $t, $s)
        $sq = 0.08 * [math]::Sin($t * 4 * [math]::PI)               # two bounces per loop
        $w = 40 * (1 + $sq); $h = 32 * (1 - $sq); $top = 78 - $h - 4 * [math]::Max(0, [math]::Sin($t * 4 * [math]::PI))
        $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 238, 243))), [single](72 - $w / 2), [single]$top, [single]$w, [single]$h)
        $eyeY = $top + $h * 0.42; $blink = ($t -gt 0.80 -and $t -lt 0.86)
        $ink = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(60, 40, 60))
        foreach ($ex in 64, 80) { if ($blink) { $g.FillRectangle($ink, [single]($ex - 3), [single]$eyeY, 6, 1.5) } else { $g.FillEllipse($ink, [single]($ex - 2.5), [single]($eyeY - 3), 5, 6) } }
        $blush = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(150, 255, 140, 170))
        $g.FillEllipse($blush, 57, [single]($eyeY + 3), 7, 4); $g.FillEllipse($blush, 80, [single]($eyeY + 3), 7, 4)
        $g.DrawArc((New-Object Drawing.Pen ([Drawing.Color]::FromArgb(60, 40, 60)), 1.5), 69, [single]($eyeY + 2), 6, 4, 0, 180)
    })
    "dock_on" = @("MOCHI / CTRL", "LIGHTS ON", [Drawing.Color]::FromArgb(255, 200, 120), $pink, {
        param($g, $t, $s)
        $p = 0.5 + 0.5 * [math]::Sin($t * 2 * [math]::PI)
        $halo = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb([int](40 + 70 * $p), 255, 214, 150)); $g.FillEllipse($halo, 54, 38, 36, 36)
        Draw-Bulb $g (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 226, 170))) $null
        $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb([int](90 + 165 * $p), 255, 226, 170)), 2.5; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
        foreach ($a in -150, -120, -90, -60, -30) { $r = [math]::PI * $a / 180; $g.DrawLine($pen, [single](72 + [math]::Cos($r) * 16), [single](56 + [math]::Sin($r) * 16), [single](72 + [math]::Cos($r) * (20 + 3 * $p)), [single](56 + [math]::Sin($r) * (20 + 3 * $p))) }
    })
    "dock_off" = @("MOCHI / CTRL", "LIGHTS OFF", [Drawing.Color]::FromArgb(120, 110, 150), $pink, {
        param($g, $t, $s)
        $lit = ($t -lt 0.12) -or ($t -gt 0.18 -and $t -lt 0.22)      # a last flicker, then dark
        $fill = if ($lit) { [Drawing.Color]::FromArgb(255, 226, 170) } else { [Drawing.Color]::FromArgb(70, 66, 90) }
        Draw-Bulb $g (New-Object Drawing.SolidBrush $fill) (New-Object Drawing.Pen ([Drawing.Color]::FromArgb(120, 116, 140)), 1.5)
        $slash = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(200, 196, 214)), 3; $slash.StartCap = 'Round'; $slash.EndCap = 'Round'
        $g.DrawLine($slash, 58, 44, 87, 80)
    })
    "dock_up" = @("MOCHI / CTRL", "CASE BRIGHT", [Drawing.Color]::FromArgb(255, 170, 200), $blue, {
        param($g, $t, $s)
        Draw-Sun $g 72 62 9 (5 + 3 * [math]::Sin($t * 2 * [math]::PI)) ($t * [math]::PI / 2) ([Drawing.Color]::FromArgb(255, 190, 215))
    })
    "dock_down" = @("MOCHI / CTRL", "CASE DIM", $blue, [Drawing.Color]::FromArgb(90, 110, 170), {
        param($g, $t, $s)
        $p = 0.5 + 0.5 * [math]::Cos($t * 2 * [math]::PI)
        Draw-Sun $g 72 62 7 (2 + 3 * $p) (-$t * [math]::PI / 4) ([Drawing.Color]::FromArgb([int](110 + 120 * $p), 190, 225, 255))
    })
    "dock_fx" = @("MOCHI / CTRL", "NEXT EFFECT", $pink, $blue, {
        param($g, $t, $s)
        $c = Get-Hue $t
        $g.DrawEllipse((New-Object Drawing.Pen $c, 5), 44, 34, 56, 56)       # rainbow ring over the usual one
        $k = 1 + 0.08 * [math]::Sin($t * 4 * [math]::PI)
        $pts = [Drawing.PointF[]]@((New-Object Drawing.PointF ([single](66 - 2 * $k)), ([single](62 - 12 * $k))), (New-Object Drawing.PointF ([single](66 - 2 * $k)), ([single](62 + 12 * $k))), (New-Object Drawing.PointF ([single](66 + 16 * $k)), 62))
        $g.FillPolygon((New-Object Drawing.SolidBrush $white), $pts)
    })
    "dock_screen" = @("MOCHI / CTRL", "NEXT SCREEN", $blue, $pink, {
        param($g, $t, $s)
        $pen = New-Object Drawing.Pen $blue, 2.5; $pen.DashStyle = 'Dash'
        $st = $g.Save(); $g.TranslateTransform(72, 62); $g.RotateTransform([single]($t * 90)); $g.DrawEllipse($pen, -17, -17, 34, 34); $g.Restore($st)
        $g.FillPolygon((New-Object Drawing.SolidBrush $white), [Drawing.PointF[]]@((New-Object Drawing.PointF 67, 54), (New-Object Drawing.PointF 67, 70), (New-Object Drawing.PointF 80, 62)))
    })
    "dock_headset" = @("MOCHI / CTRL", "SWITCH HEADSET", $pink, $blue, {
        param($g, $t, $s)
        $st = $g.Save(); $g.TranslateTransform(72, 66); $g.RotateTransform([single](8 * [math]::Sin($t * 2 * [math]::PI)))
        $g.DrawArc((New-Object Drawing.Pen $s, 4), -14, -20, 28, 28, 180, 180)
        $fill = New-Object Drawing.SolidBrush $white; $g.FillRectangle($fill, -17, -6, 8, 14); $g.FillRectangle($fill, 9, -6, 8, 14)
        $g.Restore($st)
    })
    "dock_mic" = @("MOCHI / CTRL", "MUTE MIC", $pink, $blue, {
        param($g, $t, $s)
        foreach ($k in 0, 0.5) {          # two ripples, half a loop apart
            $p = ($t + $k) % 1; $r = 12 + 14 * $p
            $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb([int](220 * (1 - $p)), $blue)), 2
            $g.DrawArc($pen, [single](72 - $r), [single](59 - $r), [single]($r * 2), [single]($r * 2), -40, 80)
            $g.DrawArc($pen, [single](72 - $r), [single](59 - $r), [single]($r * 2), [single]($r * 2), 140, 80)
        }
        $fill = New-Object Drawing.SolidBrush $white
        $g.FillEllipse($fill, 65, 45, 14, 10); $g.FillRectangle($fill, 65, 50, 14, 14); $g.FillEllipse($fill, 65, 58, 14, 10)
        $pen = New-Object Drawing.Pen $s, 3
        $g.DrawArc($pen, 59, 52, 26, 20, 0, 180); $g.DrawLine($pen, 72, 72, 72, 79); $g.DrawLine($pen, 65, 79, 79, 79)
    })
}

# WPF's encoder writes the frames but drops their timing: add a loop-forever block after the header and a
# 50 ms delay before every frame. Walks the GIF block by block (GIF89a spec).
function Add-GifTiming([byte[]]$b, [int]$delay) {
    $out = New-Object Collections.Generic.List[byte]
    $i = 13; if ($b[10] -band 0x80) { $i += 3 * [int][math]::Pow(2, ($b[10] -band 7) + 1) }
    $out.AddRange([byte[]]$b[0..($i - 1)])
    $out.AddRange([byte[]](@(0x21, 0xFF, 0x0B) + [Text.Encoding]::ASCII.GetBytes("NETSCAPE2.0") + @(3, 1, 0, 0, 0)))
    while ($i -lt $b.Length) {
        $start = $i; $t = $b[$i]
        if ($t -eq 0x3B) { $out.Add(0x3B); break }
        if ($t -eq 0x21) { $i += 2 }
        elseif ($t -eq 0x2C) {
            $out.AddRange([byte[]](0x21, 0xF9, 4, 4, ($delay -band 255), ($delay -shr 8), 0, 0))   # disposal 1: keep, no transparency
            $fl = $b[$i + 9]; $i += 10; if ($fl -band 0x80) { $i += 3 * [int][math]::Pow(2, ($fl -band 7) + 1) }; $i++
        }
        else { throw "unexpected GIF block 0x{0:X2} at {1}" -f $t, $i }
        while ($b[$i] -ne 0) { $i += $b[$i] + 1 }
        $i++
        $out.AddRange([byte[]]$b[$start..($i - 1)])
    }
    $out.ToArray()
}

foreach ($name in $keys.Keys) {
    $tag, $label, $a, $b, $glyph = $keys[$name]
    $enc = New-Object System.Windows.Media.Imaging.GifBitmapEncoder
    for ($f = 0; $f -lt $Frames; $f++) {
        $t = $f / $Frames
        $bmp = New-Object Drawing.Bitmap 144, 144
        $g = [Drawing.Graphics]::FromImage($bmp)
        $ring = Draw-Tile $g $t $tag $label $a $b
        & $glyph $g $t $ring
        $g.Dispose()
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose(); $ms.Position = 0
        $src = [System.Windows.Media.Imaging.BitmapFrame]::Create($ms, 'None', 'OnLoad')
        $pal = New-Object System.Windows.Media.Imaging.BitmapPalette($src, 256)
        $idx = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap($src, [System.Windows.Media.PixelFormats]::Indexed8, $pal, 0)
        $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($idx))
    }
    $ms = New-Object IO.MemoryStream; $enc.Save($ms)
    [IO.File]::WriteAllBytes((Join-Path $assets "$name.gif"), (Add-GifTiming $ms.ToArray() 5))
    "$name.gif"
}
