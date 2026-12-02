# Home-screen icons for the phone app: 180 px (iPhone), 192 and 512 px (Android).
# 180 and 192 are scaled down from assets\app_256.png; 512 is drawn sharp from the same artwork
# (assets\icon_app.html) by Edge itself, so it isn't a blurry upscale.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$assets = Join-Path $root 'assets'
$src = [System.Drawing.Image]::FromFile((Join-Path $assets 'app_256.png'))
foreach ($n in 180, 192) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.SmoothingMode = 'HighQuality'
    $g.DrawImage($src, 0, 0, $n, $n); $g.Dispose()
    $bmp.Save((Join-Path $assets "app_$n.png"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
$src.Dispose()
# 512: the same SVG drawn at 512 px
$html = (Get-Content (Join-Path $assets 'icon_app.html') -Raw) -replace '256px', '512px' -replace 'width="256" height="256"', 'width="512" height="512"'
$tmp = Join-Path $env:TEMP 'mochi_icon_512'
New-Item -ItemType Directory -Force $tmp | Out-Null
$page = Join-Path $tmp 'icon512.html'
Set-Content -Path $page -Value $html -Encoding UTF8
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$out = Join-Path $assets 'app_512.png'
& $edge --headless=new --disable-gpu --hide-scrollbars --no-first-run "--user-data-dir=$tmp\profile" --window-size=512,512 "--screenshot=$out" ("file:///" + ($page -replace '\\', '/')) | Out-Null
Start-Sleep 2
if (Test-Path $out) { "icons written: app_180.png, app_192.png, app_512.png ($((Get-Item $out).Length) bytes)" } else { 'app_512.png was not written' }
