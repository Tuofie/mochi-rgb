# Draws Stream Dock icons in the Mochi style (dark tile, pink-to-blue ring, white label), 144x144.
#   powershell -File tools\make_dock_icons.ps1
Add-Type -AssemblyName System.Drawing
$assets = Join-Path (Split-Path $PSScriptRoot) "assets"

function New-DockIcon($file, $label, [scriptblock]$glyph) {
    $bmp = New-Object Drawing.Bitmap 144, 144
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([Drawing.Color]::FromArgb(25, 20, 39))
    $pink = [Drawing.Color]::FromArgb(255, 92, 190); $blue = [Drawing.Color]::FromArgb(150, 210, 255)
    $corner = New-Object Drawing.Pen $pink, 3
    $g.DrawLines($corner, [Drawing.Point[]]@((New-Object Drawing.Point 6, 26), (New-Object Drawing.Point 6, 6), (New-Object Drawing.Point 26, 6)))
    $g.DrawLines($corner, [Drawing.Point[]]@((New-Object Drawing.Point 118, 137), (New-Object Drawing.Point 137, 137), (New-Object Drawing.Point 137, 118)))
    $small = New-Object Drawing.Font "Consolas", 7.5
    $g.DrawString("MOCHI / CTRL", $small, (New-Object Drawing.SolidBrush $pink), 12, 12)
    $ring = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Point 42, 0), (New-Object Drawing.Point 102, 0), $pink, $blue)
    $g.DrawEllipse((New-Object Drawing.Pen $ring, 5), 44, 34, 56, 56)
    & $glyph $g (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(240, 236, 250))) $ring
    $dash = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(90, 84, 110)), 1
    $dash.DashStyle = 'Dash'; $g.DrawLine($dash, 14, 103, 130, 103)
    $font = New-Object Drawing.Font "Segoe UI", 10.5, ([Drawing.FontStyle]::Bold)
    $fmt = New-Object Drawing.StringFormat; $fmt.Alignment = 'Center'
    $g.DrawString($label, $font, [Drawing.Brushes]::White, (New-Object Drawing.RectangleF 0, 110, 144, 22), $fmt)
    $bmp.Save((Join-Path $assets $file), [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

New-DockIcon "dock_headset.png" "SWITCH HEADSET" {
    param($g, $fill, $ring)
    $pen = New-Object Drawing.Pen $ring, 4
    $g.DrawArc($pen, 58, 46, 28, 28, 180, 180)            # headband
    $g.FillRectangle($fill, 55, 60, 8, 14)                  # ear cups
    $g.FillRectangle($fill, 81, 60, 8, 14)
}
New-DockIcon "dock_mic.png" "MUTE MIC" {
    param($g, $fill, $ring)
    $g.FillEllipse($fill, 65, 45, 14, 10); $g.FillRectangle($fill, 65, 50, 14, 14); $g.FillEllipse($fill, 65, 58, 14, 10)
    $pen = New-Object Drawing.Pen $ring, 3
    $g.DrawArc($pen, 59, 52, 26, 20, 0, 180)              # holder
    $g.DrawLine($pen, 72, 72, 72, 79); $g.DrawLine($pen, 65, 79, 79, 79)
}
