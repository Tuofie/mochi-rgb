# Builds the shareable native Mochi RGB: MochiRGB.exe, "Mochi RGB Setup.exe" (standalone, app embedded) and a ZIP,
# with nothing from this PC (no settings, logs, paired phones, product photos or vendor DLLs).
#   .\build_release.ps1                 ->  ..\..\MochiRGB-Release-Native\
#   .\build_release.ps1 -Out D:\x       somewhere else
# Files are picked from an allow-list (same idea as tools\build_release.py): anything new stays out until added here.
#   .\build_release.ps1 -Only Shell     a trial package with only some src\ parts (while others are mid-port)
param([string]$Out, [string[]]$Only)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = Split-Path -Parent $here
if (!$Out) { $Out = Join-Path (Split-Path -Parent $root) 'MochiRGB-Release-Native' }
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$version = [regex]::Match((Get-Content -Raw (Join-Path $here 'src\Program.cs')), 'Version = "([^"]+)"').Groups[1].Value
if ($version -notmatch '^\d+(\.\d+)+$') { throw 'No version found in src\Program.cs' }

if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
$app = Join-Path $Out 'Mochi RGB'
$work = Join-Path $Out 'build'
New-Item -ItemType Directory -Force $app, $work | Out-Null

# 1. The program (everything in src\), built aside; only allow-listed files reach the release folder.
if ($Only) { & (Join-Path $here 'build.ps1') -Out (Join-Path $work 'MochiRGB.exe') -Only $Only }
else { & (Join-Path $here 'build.ps1') -Out (Join-Path $work 'MochiRGB.exe') }
function Copy-Listed([string]$From, [string]$To, [string[]]$Names) {
    foreach ($n in $Names) {
        $src = Join-Path $From $n
        if (!(Test-Path -LiteralPath $src -PathType Leaf)) { throw "Missing $src" }
        $dst = Join-Path $To $n
        New-Item -ItemType Directory -Force (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath $src -Destination $dst
    }
}
Copy-Listed $work $app @('MochiRGB.exe')
Copy-Listed (Join-Path $here 'lib') $app @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll')
Copy-Listed (Join-Path $here 'lib\native') $app @('WebView2Loader.dll')
Copy-Listed (Join-Path $root 'assets') $app @('mochi.ico')
Copy-Listed $root $app (@('index.html', 'app.js', 'fx.js', 'art.js', 'style.css', 'quick.html', 'quick.js', 'phone.html', 'phone.js',
                          'phone.webmanifest') | ForEach-Object { "ui\$_" })
Copy-Listed $root $app (@('app_180.png', 'app_192.png', 'app_256.png', 'app_512.png', 'mochi.ico', 'q565.js', 'dock_down.png', 'dock_fx.png',
                          'dock_mochi.png', 'dock_off.png', 'dock_on.png', 'dock_screen.png', 'dock_up.png', 'dock_headset.png', 'dock_mic.png',
                          'fonts\Montserrat-Medium.ttf', 'fonts\Montserrat-Bold.ttf', 'fonts\Montserrat-ExtraBold.ttf', 'fonts\OFL.txt') | ForEach-Object { "assets\$_" })
Copy-Listed $root $app (@('IntelMSR.bin', 'SmbusI801.bin', 'PawnIO-Modules-COPYING.txt',     # PawnIO modules (GPL-2.0)
                          'EqualizerAPO-x64-1.4.2.exe', 'EqualizerAPO-NOTICE.txt') | ForEach-Object { "vendor\$_" })   # voice styles (GPL-2.0)
Copy-Item -Recurse (Join-Path $root 'screens') (Join-Path $app 'screens')
Copy-Listed $root $app @('release\README.txt', 'docs\FEATURE-PARITY.md')
Move-Item (Join-Path $app 'release\README.txt') (Join-Path $app 'README.txt'); Remove-Item (Join-Path $app 'release')
Set-Content -LiteralPath (Join-Path $app 'VERSION.txt') -Value $version -NoNewline -Encoding ASCII

# 2. Setup: the same program twice, inside the app (ZIP edition + uninstaller) and standalone with the app embedded.
$meta = Join-Path $work 'Version.cs'
Set-Content $meta -Encoding UTF8 -Value @"
using System.Reflection;
[assembly: AssemblyTitle("Mochi RGB Setup")]
[assembly: AssemblyProduct("Mochi RGB")]
[assembly: AssemblyFileVersion("$version")]
[assembly: AssemblyInformationalVersion("$version")]
"@
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Management.dll',
        'System.Xml.dll', 'System.Xml.Linq.dll', 'Microsoft.CSharp.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll' |
        ForEach-Object { '/r:' + (Join-Path $fw $_) }
$setupSrc = (Join-Path $here 'setup\Setup.cs'), (Join-Path $here 'setup\Shim.cs'), (Join-Path $here 'src\Shell\Startup.cs'), $meta
$common = '/nologo', '/target:winexe', '/platform:x64', '/optimize+', ('/win32icon:' + (Join-Path $root 'assets\mochi.ico')),
          ('/win32manifest:' + (Join-Path $here 'setup\Setup.manifest'))
$inner = Join-Path $app 'setup\Mochi RGB Setup.exe'
New-Item -ItemType Directory -Force (Split-Path -Parent $inner) | Out-Null
& $csc @common "/out:$inner" @refs @setupSrc
if ($LASTEXITCODE -ne 0) { throw "Setup build failed ($LASTEXITCODE)" }

# 3. Nothing personal may be in the package.
foreach ($f in Get-ChildItem -LiteralPath $app -Recurse -Force) {
    $rel = $f.FullName.Substring($app.Length + 1).ToLowerInvariant()
    foreach ($bad in 'data', 'ui\devices', 'assets\thumbs', 'assets\vendor_cache', 'app\vx_res') {
        if ($rel -eq $bad -or $rel.StartsWith("$bad\")) { throw "Personal folder in the package: $rel" }
    }
    if (!$f.PSIsContainer) {
        if ($rel -match '\.log$|settings\.json$|wallpapers\.json$') { throw "Personal file in the package: $rel" }
        if ($f.Name -in 'NVpower_wrapper.dll', 'Nvidia.bin') { throw "PNY's files must not be shipped: $rel" }
    }
}

# 4. The ZIP ("Mochi RGB\..."), then the standalone Setup carrying it.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $Out "MochiRGB-$version.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$setup = Join-Path $Out "MochiRGB-$version-Setup.exe"
& $csc @common "/out:$setup" "/resource:$zip,MochiRGB.Payload.zip" @refs @setupSrc
if ($LASTEXITCODE -ne 0) { throw "Standalone Setup build failed ($LASTEXITCODE)" }
Remove-Item -Recurse -Force $work
$size = (Get-ChildItem -LiteralPath $app -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Built Mochi RGB {0}: {1} ({2:N0} MB), {3}, {4}" -f $version, $app, ($size / 1MB), $zip, $setup)
