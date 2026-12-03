# Builds native\bin\MochiRGB.exe with the C# compiler that ships inside Windows (.NET Framework 4.8):
# nothing to download, and the program runs on any Windows 10/11 PC as it is.
#   .\build.ps1                  everything in src\ (and copies ui\, assets\ next to the program)
#   .\build.ps1 -Out X.exe       somewhere else (parallel work: build without touching bin\MochiRGB.exe)
#   .\build.ps1 -Only Lighting   only src\*.cs plus these src\ subfolders (while other parts are mid-port)
param([string]$Out, [string[]]$Only)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = Split-Path -Parent $here
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$bin = Join-Path $here 'bin'
if (!$Out) { $Out = Join-Path $bin 'MochiRGB.exe' }
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
$icon = Join-Path $root 'assets\mochi.ico'
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Web.dll',
        'System.Management.dll', 'System.Net.Http.dll', 'System.Xml.dll', 'System.Xml.Linq.dll', 'Microsoft.CSharp.dll',
        'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll' | ForEach-Object { '/r:' + (Join-Path $fw $_) }
$extra = Get-ChildItem (Join-Path $here 'lib') -Filter *.dll -ErrorAction SilentlyContinue | ForEach-Object { '/r:' + $_.FullName }
$src = Join-Path $here 'src'
$sources = foreach ($file in Get-ChildItem $src -Recurse -Filter *.cs) {
    $keep = !$Only -or $file.DirectoryName -eq $src
    foreach ($folder in $Only) { if ($file.DirectoryName.StartsWith((Join-Path $src $folder), 'OrdinalIgnoreCase')) { $keep = $true } }
    if ($keep) { $file.FullName }
}
& $csc /nologo /target:winexe /platform:x64 /optimize+ /nowarn:1591 "/win32icon:$icon" "/out:$Out" @refs @extra @sources
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
$dir = Split-Path -Parent $Out
Copy-Item $icon (Join-Path $dir 'mochi.ico') -Force
foreach ($folder in 'ui', 'assets', 'screens') {
    $from = Join-Path $root $folder
    if (Test-Path $from) { robocopy $from (Join-Path $dir $folder) /MIR /NFL /NDL /NJH /NJS /NP | Out-Null }
}
Get-ChildItem (Join-Path $here 'lib') -Filter *.dll -ErrorAction SilentlyContinue | Copy-Item -Destination $dir -Force
Get-ChildItem (Join-Path $here 'lib\native') -Filter *.dll -ErrorAction SilentlyContinue | Copy-Item -Destination $dir -Force   # WebView2Loader (not .NET)
$vendor = Join-Path $root 'vendor'
if (Test-Path $vendor) { robocopy $vendor (Join-Path $dir 'vendor') /E /NFL /NDL /NJH /NJS /NP | Out-Null }
$global:LASTEXITCODE = 0          # robocopy's "files copied" codes aren't failures
Write-Host "Built $Out"
