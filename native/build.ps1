# Builds native\bin\MochiRGB.exe with the C# compiler that ships inside Windows (.NET Framework 4.8):
# nothing to download, and the program runs on any Windows 10/11 PC as it is.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$bin = Join-Path $here 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$icon = Join-Path (Split-Path -Parent $here) 'assets\mochi.ico'
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll' |
    ForEach-Object { '/r:' + (Join-Path $fw $_) }
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$icon" "/out:$(Join-Path $bin 'MochiRGB.exe')" @refs (Join-Path $here 'src\*.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Copy-Item $icon (Join-Path $bin 'mochi.ico') -Force
Write-Host "Built $(Join-Path $bin 'MochiRGB.exe')"
