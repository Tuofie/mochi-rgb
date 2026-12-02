# Read-only look inside VelocityX.dll's metadata: native imports and lighting-related methods.
param([string]$Dll, [string]$Pattern = 'I2C|Led|LED|Rgb|RGB|Light|Argb|ARGB|Nvpower|Color')
Add-Type -AssemblyName System.Reflection.Metadata
$fs = [IO.File]::OpenRead($Dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
$md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
"== P/Invoke imports"
foreach ($h in $md.MethodDefinitions) {
    $m = $md.GetMethodDefinition($h)
    $imp = $m.GetImport()
    if (-not $imp.Module.IsNil) {
        $t = $md.GetTypeDefinition($m.GetDeclaringType())
        $mod = $md.GetString($md.GetModuleReference($imp.Module).Name)
        "{0}.{1} -> {2}!{3}" -f $md.GetString($t.Name), $md.GetString($m.Name), $mod, $md.GetString($imp.Name)
    }
}
"== Types/methods matching $Pattern"
foreach ($th in $md.TypeDefinitions) {
    $t = $md.GetTypeDefinition($th)
    $tn = $md.GetString($t.Namespace) + "." + $md.GetString($t.Name)
    foreach ($mh in $t.GetMethods()) {
        $mn = $md.GetString($md.GetMethodDefinition($mh).Name)
        if ("$tn.$mn" -match $Pattern) { "$tn :: $mn  [0x{0:X8}]" -f [System.Reflection.Metadata.Ecma335.MetadataTokens]::GetToken([System.Reflection.Metadata.EntityHandle]$mh) }
    }
}
