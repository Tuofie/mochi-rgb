# Read-only: disassemble the VelocityX methods that call the given native functions (or match a name).
param([string]$Dll, [string]$Calls = 'Nvpower_I2C', [string]$Names = '', [int]$Max = 40)
Add-Type -AssemblyName System.Reflection.Metadata
$fs = [IO.File]::OpenRead($Dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
$md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
$MT = [System.Reflection.Metadata.Ecma335.MetadataTokens]

$one = @{}; $two = @{}
foreach ($f in [System.Reflection.Emit.OpCodes].GetFields()) {
    $op = $f.GetValue($null); $v = [int]$op.Value -band 0xFFFF
    if ($op.Size -eq 1) { $one[[int]($v -band 0xFF)] = $op } else { $two[[int]($v -band 0xFF)] = $op }
}

function Name-Of([int]$tok) {
    $h = $MT::EntityHandle($tok)
    switch ($h.Kind) {
        'MethodDefinition' { $m = $md.GetMethodDefinition([System.Reflection.Metadata.MethodDefinitionHandle]$h)
            $t = $md.GetTypeDefinition($m.GetDeclaringType()); return $md.GetString($t.Name) + "::" + $md.GetString($m.Name) }
        'MemberReference' { $m = $md.GetMemberReference([System.Reflection.Metadata.MemberReferenceHandle]$h)
            $p = ""; if ($m.Parent.Kind -eq 'TypeReference') { $p = $md.GetString($md.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$m.Parent).Name) }
            elseif ($m.Parent.Kind -eq 'TypeDefinition') { $p = $md.GetString($md.GetTypeDefinition([System.Reflection.Metadata.TypeDefinitionHandle]$m.Parent).Name) }
            return "$p::" + $md.GetString($m.Name) }
        'FieldDefinition' { return "field " + $md.GetString($md.GetFieldDefinition([System.Reflection.Metadata.FieldDefinitionHandle]$h).Name) }
        'TypeDefinition' { return "type " + $md.GetString($md.GetTypeDefinition([System.Reflection.Metadata.TypeDefinitionHandle]$h).Name) }
        'TypeReference' { return "type " + $md.GetString($md.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$h).Name) }
        'MethodSpecification' { $s = $md.GetMethodSpecification([System.Reflection.Metadata.MethodSpecificationHandle]$h); return Name-Of $MT::GetToken([System.Reflection.Metadata.EntityHandle]$s.Method) }
        default { return "$($h.Kind)" }
    }
}

function Disasm($il) {
    $out = New-Object System.Collections.Generic.List[string]; $i = 0
    while ($i -lt $il.Length) {
        $b = $il[$i]; $i++
        if ($b -eq 0xFE) { $op = $two[[int]$il[$i]]; $i++ } else { $op = $one[[int]$b] }
        if (-not $op) { $out.Add("?? $b"); continue }
        $arg = ""
        switch ($op.OperandType.ToString()) {
            'InlineNone' {}
            'ShortInlineI' { $arg = [sbyte]$il[$i]; $i += 1 }
            'ShortInlineVar' { $arg = $il[$i]; $i += 1 }
            'ShortInlineBrTarget' { $arg = [sbyte]$il[$i]; $i += 1 }
            'InlineVar' { $arg = [BitConverter]::ToUInt16($il, $i); $i += 2 }
            'InlineI' { $arg = [BitConverter]::ToInt32($il, $i); $arg = "$arg (0x{0:X})" -f $arg; $i += 4 }
            'InlineBrTarget' { $arg = [BitConverter]::ToInt32($il, $i); $i += 4 }
            'InlineI8' { $arg = [BitConverter]::ToInt64($il, $i); $i += 8 }
            'ShortInlineR' { $arg = [BitConverter]::ToSingle($il, $i); $i += 4 }
            'InlineR' { $arg = [BitConverter]::ToDouble($il, $i); $i += 8 }
            'InlineString' { $tok = [BitConverter]::ToInt32($il, $i); $i += 4
                $arg = '"' + $md.GetUserString([System.Reflection.Metadata.UserStringHandle]$MT::Handle($tok)) + '"' }
            'InlineSwitch' { $n = [BitConverter]::ToInt32($il, $i); $i += 4 + 4 * $n; $arg = "($n cases)" }
            default { $tok = [BitConverter]::ToInt32($il, $i); $i += 4; $arg = Name-Of $tok }
        }
        $out.Add("  $($op.Name) $arg")
    }
    return $out
}

$shown = 0
foreach ($th in $md.TypeDefinitions) {
    $t = $md.GetTypeDefinition($th); $tn = $md.GetString($t.Name)
    foreach ($mh in $t.GetMethods()) {
        $m = $md.GetMethodDefinition($mh); $mn = $md.GetString($m.Name)
        if ($m.RelativeVirtualAddress -eq 0) { continue }
        $body = [System.Reflection.Metadata.PEReaderExtensions]::GetMethodBody($pe, $m.RelativeVirtualAddress)
        $il = $body.GetILBytes()
        $lines = Disasm $il
        $hit = ($Names -and "$tn::$mn" -match $Names) -or ($Calls -and ($lines | Where-Object { $_ -match "call.* .*($Calls)" }))
        if ($hit -and $shown -lt $Max) {
            $shown++
            "===== $tn::$mn"
            $lines
        }
    }
}

