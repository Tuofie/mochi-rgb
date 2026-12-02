param([switch]$Elevated, [string]$ExpectedSid, [switch]$RemoveEqualizerApo)

$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetFullPath((Split-Path -Parent (Split-Path -Parent $PSCommandPath)))
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$protectedDir = Join-Path $programFiles 'Mochi RGB'
$legacyDir = Join-Path $env:LOCALAPPDATA 'Programs\Mochi RGB'
$protected = $dir -eq $protectedDir
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$sid = $identity.User.Value
$ps = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$eqApoUninstall = Join-Path $programFiles 'EqualizerAPO\Uninstall.exe'

function Reset-Sound([string]$Py) {
    # Sound styles live in Equalizer APO's config and "Hear myself" in Windows, both outside Mochi's folder:
    # put them back to normal so nothing Mochi set keeps changing anyone's sound. Best effort, never blocks removal.
    $code = "import sys; sys.path.insert(0, sys.argv[1]); import audio, voice`n" +
            "[audio.set_listen(d['id'], False) for d in audio.devices() if d.get('listen')]`n" +
            "voice.installed() and voice.write({})"
    try { & $Py -I -B -c $code $dir 2>$null | Out-Null } catch { }
}

function Remove-EqualizerApo {
    if (!(Test-Path -LiteralPath $eqApoUninstall -PathType Leaf)) { return }
    $p = Start-Process -FilePath $eqApoUninstall -ArgumentList '/S' -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Equalizer APO's uninstaller did not finish (exit $($p.ExitCode))." }
}

function Assert-PlainTree([string]$Path) {
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "A link inside $Path prevents safe removal." }
        if ($item.PSIsContainer) { Assert-PlainTree $item.FullName }
    }
}

function Assert-Owner {
    if (!$protected -and $dir -ne $legacyDir) { throw 'Use Uninstall for the installed Mochi RGB app.' }
    if ($ExpectedSid -and $ExpectedSid -ne $sid) { throw 'Approve uninstall using the same Windows account that started it.' }
    $parent = Get-Item -LiteralPath (Split-Path -Parent $dir) -Force
    $root = Get-Item -LiteralPath $dir -Force
    if (!$root.PSIsContainer -or (($root.Attributes -bor $parent.Attributes) -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The installed Mochi RGB location is not a regular directory.'
    }
    $registration = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if (($registration.InstallLocation -and $registration.InstallLocation -ne $dir) -or
        ($registration.OwnerSid -and $registration.OwnerSid -ne $sid)) {
        throw 'A different installation owns the Mochi RGB registration.'
    }
    if ($protected) {
        Assert-PlainTree $dir
        $ownerFile = Join-Path $dir 'data\install_owner.txt'
        if (!(Test-Path -LiteralPath $ownerFile -PathType Leaf) -or (Get-Content -LiteralPath $ownerFile -Raw).Trim() -ne $sid) {
            throw 'This Windows account does not own the Program Files installation.'
        }
    }
}

function Remove-Mochi {
    $py = Join-Path $dir 'runtime\python.exe'
    $setup = Join-Path $dir 'setup_startup.py'
    Reset-Sound $py
    if ($protected) {
        & $py -I -B $setup --remove --expected-sid $sid
        $setupExit = $LASTEXITCODE
    } else {
        $p = Start-Process -FilePath $py -ArgumentList ('-I -B "' + $setup + '" --remove --expected-sid ' + $sid) `
            -WorkingDirectory $dir -Verb RunAs -WindowStyle Hidden -Wait -PassThru
        $setupExit = $p.ExitCode
    }
    if ($setupExit -ne 0) { throw "Startup cleanup failed. Check $(Join-Path $dir 'data\setup.log')." }

    $scripts = @('MochiRGB.ps1', 'MochiTray.ps1') | ForEach-Object { [regex]::Escape((Join-Path $dir "app\$_")) }
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match ($scripts -join '|') } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop }
    Set-Location -LiteralPath ([Environment]::GetFolderPath('LocalApplicationData'))
    Remove-Item -LiteralPath $dir -Recurse -Force
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse }
    Remove-Item -LiteralPath 'HKCU:\Software\Classes\AppUserModelId\MochiRGB.App' -Recurse -ErrorAction SilentlyContinue
    if ($RemoveEqualizerApo) { Remove-EqualizerApo }
}

Add-Type -AssemblyName System.Windows.Forms
try {
    Assert-Owner
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    $admin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($Elevated -and (!$protected -or !$admin -or !$ExpectedSid)) { throw 'Uninstall requires approval from the installation owner.' }
    if (!$Elevated) {
        $ok = [System.Windows.Forms.MessageBox]::Show("Remove Mochi RGB from this PC?`n`nThis removes the app, its settings, startup tasks and Start menu shortcut, turns off its sound and voice styles and Hear myself, and lets your other RGB apps start again as before. Your lights keep their last colors until another app changes them.", 'Uninstall Mochi RGB', 'OKCancel', 'Question')
        if ($ok -ne 'OK') { exit 0 }
        if (Test-Path -LiteralPath $eqApoUninstall -PathType Leaf) {
            $eq = [System.Windows.Forms.MessageBox]::Show("Also remove Equalizer APO?`n`nIt's the sound filter Mochi's voice and headset styles use. Keep it only if you use it on its own.", 'Uninstall Mochi RGB', 'YesNo', 'Question')
            $RemoveEqualizerApo = $eq -eq 'Yes'
        }
        if ($protected -and !$admin) {
            $elevatedArgs = '-NoProfile -ExecutionPolicy RemoteSigned -File "{0}" -Elevated -ExpectedSid {1}' -f $PSCommandPath, $sid
            if ($RemoveEqualizerApo) { $elevatedArgs += ' -RemoveEqualizerApo' }
            $p = Start-Process -FilePath $ps -ArgumentList $elevatedArgs -Verb RunAs -WindowStyle Hidden -Wait -PassThru
            exit $p.ExitCode
        }
    }

    $mutex = New-Object System.Threading.Mutex($false, 'Global\MochiRGB.Setup')
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
        if (!$locked) { throw 'Another Mochi RGB setup operation is running.' }
        Assert-Owner
        Remove-Mochi
    } finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
} catch {
    [System.Windows.Forms.MessageBox]::Show("Uninstall did not finish.`n`n$($_.Exception.Message)", 'Uninstall Mochi RGB', 'OK', 'Warning') | Out-Null
    exit 1
}
[System.Windows.Forms.MessageBox]::Show('Mochi RGB has been removed.', 'Uninstall Mochi RGB', 'OK', 'Information') | Out-Null
