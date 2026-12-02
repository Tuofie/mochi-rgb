# Read-only: copy named files out of VelocityX.dll's WPF resources.
param([string]$Dll, [string]$Out, [string]$Match = 'led_layouts|led_profiles')
$asm = [System.Reflection.Assembly]::LoadFile($Dll)
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($name in $asm.GetManifestResourceNames()) {
    if ($name -notlike '*.g.resources') { continue }
    $r = [System.Resources.ResourceReader]::new($asm.GetManifestResourceStream($name))
    foreach ($e in $r) {
        if ($e.Key -match $Match) {
            $ms = [IO.MemoryStream]::new(); $e.Value.CopyTo($ms)
            $file = Join-Path $Out (($e.Key -replace '[\\/]', '_'))
            [IO.File]::WriteAllBytes($file, $ms.ToArray())
            "$($e.Key) -> $file ($($ms.Length) bytes)"
        }
    }
}
