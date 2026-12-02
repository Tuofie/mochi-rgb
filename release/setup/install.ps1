param([switch]$ProtectedInstall)

$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$legacyRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Mochi RGB'
$dest = if ($ProtectedInstall) { Join-Path $programFiles 'Mochi RGB' } else { $legacyRoot }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$sid = $identity.User.Value
$system32 = [Environment]::SystemDirectory
$ownerFile = Join-Path $dest 'data\install_owner.txt'
$serviceUrl = 'http://127.0.0.1:47900'
$taskNames = @('MochiRGB', 'MochiRGB Tray')

function Assert-PlainDirectory([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($item -and (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
        throw "Mochi RGB setup requires a regular directory at $Path."
    }
}

function Assert-PlainTree([string]$Path) {
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Mochi RGB setup found a link inside $Path."
        }
        if ($item.PSIsContainer) { Assert-PlainTree $item.FullName }
    }
}

function Test-WebViewRuntime {
    $client = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    foreach ($hive in @("HKLM:\SOFTWARE\WOW6432Node\$client", "HKCU:\Software\$client")) {
        $pv = (Get-ItemProperty -LiteralPath $hive -Name pv -ErrorAction SilentlyContinue).pv
        $runtime = [version]'0.0'
        if ([version]::TryParse($pv, [ref]$runtime) -and $runtime -gt [version]'0.0.0.0') { return $true }
    }
    return $false
}

function Get-MochiListeners {
    return Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object {
        $_.LocalPort -eq 47900 -and $_.LocalAddress -in @('127.0.0.1', '0.0.0.0', '::', '::ffff:127.0.0.1')
    }
}

function Get-MochiHealth {
    try { return Invoke-RestMethod "$serviceUrl/api/health" -TimeoutSec 1 -ErrorAction Stop }
    catch { return $null }
}

function Assert-MochiServiceOwner($listeners, [string[]]$roots, [switch]$AllowOlder) {
    if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1') {
        $pids = ($listeners | Select-Object -ExpandProperty OwningProcess -Unique) -join ', '
        throw "Port 47900 has an ambiguous listener (PID $pids). Close every Mochi RGB copy, restart Windows if needed, then rerun Setup. Setup did not stop these processes."
    }
    $servicePid = [int]$listeners[0].OwningProcess
    $proc = Get-CimInstance Win32_Process -Filter "ProcessId=$servicePid" -OperationTimeoutSec 5 -ErrorAction Stop
    $root = foreach ($path in $roots) {
        if ($proc.ExecutablePath -in @((Join-Path $path 'runtime\python.exe'), (Join-Path $path 'runtime\pythonw.exe'))) {
            $program = [regex]::Escape($proc.ExecutablePath)
            $script = [regex]::Escape((Join-Path $path 'service.py'))
            if ($proc.CommandLine -match ('^\s*"?' + $program + '"?(?:\s+-I)?(?:\s+-B)?\s+"?' + $script + '"?\s*$')) { $path; break }
        }
    }
    if (!$root -and !$ProtectedInstall -and !$proc.ExecutablePath -and !$proc.CommandLine) {
        # The service runs as administrator, which hides its path from this non-elevated installer (the ZIP's
        # Install Mochi RGB.cmd), so take the service's own report of where it runs from. The owner SID is still checked.
        $reported = Get-MochiHealth
        if ($reported.pid -eq $servicePid) { $root = $roots | Where-Object { $_ -eq $reported.root } | Select-Object -First 1 }
        elseif ($AllowOlder -and $reported.ok -and !($reported.PSObject.Properties.Name -contains 'pid')) {
            try { $older = Invoke-RestMethod "$serviceUrl/api/state" -TimeoutSec 5 -ErrorAction Stop } catch { $older = $null }
            if ($older.app.data) { $root = $roots | Where-Object { $_ -eq (Split-Path -Parent $older.app.data) } | Select-Object -First 1 }
        }
    }
    if (!$root -or (Invoke-CimMethod -InputObject $proc -MethodName GetOwnerSid -OperationTimeoutSec 5 -ErrorAction Stop).Sid -ne $sid) {
        throw "PID $servicePid on port 47900 is not a verified instance of this Mochi RGB installation. Close the other copy and rerun Setup."
    }
    $health = Get-MochiHealth
    if (!$health.ok) {
        throw "Mochi RGB (PID $servicePid) did not answer its health check. Quit it from its existing tray icon or restart Windows, then rerun Setup. Setup did not stop it."
    }
    $data = Join-Path $root 'data'
    if ($health.PSObject.Properties.Name -contains 'pid') {
        if ($health.pid -ne $servicePid -or $health.root -ne $root -or $health.data -ne $data) {
            throw "The Mochi RGB health response did not match listener PID $servicePid. Setup did not stop it."
        }
    } elseif ($AllowOlder) {
        try { $state = Invoke-RestMethod "$serviceUrl/api/state" -TimeoutSec 5 -ErrorAction Stop }
        catch { throw "The original Mochi RGB service at PID $servicePid did not confirm its installation. Quit it or restart Windows, then rerun Setup." }
        if ($state.app.data -ne $data) { throw 'The original Mochi RGB service reported a different installation. Setup did not stop it.' }
    } else { throw 'Mochi RGB did not report its new installation identity.' }
    return @{ Pid = $servicePid; Root = $root; Health = $health }
}

function Stop-MochiService([string[]]$Roots, [switch]$AllowOlder) {
    $listeners = @(Get-MochiListeners)
    if (!$listeners.Count) { return }
    $owner = Assert-MochiServiceOwner $listeners $Roots -AllowOlder:$AllowOlder
    $latest = @(Get-MochiListeners)
    if (!$latest.Count) { return }
    if ($latest.Count -ne 1 -or $latest[0].LocalAddress -ne '127.0.0.1' -or $latest[0].OwningProcess -ne $owner.Pid) {
        throw 'The listener changed during setup. Close the other Mochi RGB copies and rerun Setup.'
    }
    if (!$owner.Health.stopping) {
        Invoke-RestMethod -Method Post "$serviceUrl/api/quit" -Headers @{ 'X-Mochi' = '1' } `
            -ContentType 'application/json' -Body '{}' -TimeoutSec 5 -ErrorAction Stop | Out-Null
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $listeners = @(Get-MochiListeners)
        if (!$listeners.Count -and !(Get-Process -Id $owner.Pid -ErrorAction SilentlyContinue)) { return }
        if ($listeners.Count -gt 1 -or ($listeners.Count -eq 1 -and $listeners[0].OwningProcess -ne $owner.Pid)) {
            throw 'A different listener appeared during shutdown. Close it and rerun Setup.'
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Mochi RGB (PID $($owner.Pid)) did not exit after the shutdown request. Restart Windows, then rerun Setup."
}

function Get-SetupTasks {
    return Get-ScheduledTask -ErrorAction Stop | Where-Object { $_.TaskPath -eq '\' -and $_.TaskName -in $taskNames }
}

function Check-SetupTasks([string]$SourcePython, [string[]]$Migration) {
    $publishedTray = @()
    if ($ProtectedInstall) { $publishedTray = @('--allow-published-tray') }
    $output = & $SourcePython -I -B (Join-Path $src 'setup_startup.py') --check-install $dest --expected-sid $sid @Migration @publishedTray
    if ($LASTEXITCODE -ne 0) {
        $reason = $output | ForEach-Object { "$_".Trim() } |
            Where-Object { $_ -match '^(Another installation owns|Cannot migrate|The (MochiRGB|scheduled) task|Startup task)' -and $_.Length -lt 260 } |
            Select-Object -First 1
        if (!$reason) { $reason = 'Setup could not verify the Mochi RGB startup tasks.' }
        throw "$reason`nOpen Startup report in this installer and share the report."
    }
    return $output
}

function Copy-LegacyData([string]$Legacy, [string]$SourcePython) {
    $from = Join-Path $Legacy 'data'
    $to = Join-Path $dest 'data'
    if (!(Test-Path -LiteralPath $from)) { return }
    Assert-PlainDirectory $from
    foreach ($name in @('settings.json', 'cooling-layout.json', 'startup_backup.json', 'wallpaper_backup.json')) {
        $file = Get-Item -LiteralPath (Join-Path $from $name) -Force -ErrorAction SilentlyContinue
        if (!$file) { continue }
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Settings file $name could not be safely migrated." }
        $target = Join-Path $to $name
        if (Test-Path -LiteralPath $target) { continue }
        if ($name -eq 'startup_backup.json') {
            $pending = Join-Path $to ('startup_backup.' + [guid]::NewGuid().ToString('N') + '.import')
            try {
                Copy-Item -LiteralPath $file.FullName -Destination $pending
                & $SourcePython -I -B (Join-Path $src 'setup_startup.py') --validate-startup-backup $pending --expected-sid $sid
                if ($LASTEXITCODE -ne 0) { throw 'The previous vendor startup backup could not be verified. The original remains available in the legacy folder.' }
                Move-Item -LiteralPath $pending -Destination $target
            } finally {
                if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Force }
            }
        } else {
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    $media = Join-Path $from 'media'
    if (!(Test-Path -LiteralPath $media)) { return }
    Assert-PlainDirectory $media
    $targetMedia = Join-Path $to 'media'
    New-Item -ItemType Directory -Path $targetMedia -Force | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $media -File -Force) {
        if ($file.Extension -notin @('.png', '.jpg', '.jpeg', '.gif', '.webp', '.mp4', '.webm')) { continue }
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "The media file $($file.Name) is a link. The original was kept." }
        $target = Join-Path $targetMedia $file.Name
        if (!(Test-Path -LiteralPath $target)) { Copy-Item -LiteralPath $file.FullName -Destination $target }
    }
}

function Assert-InstallSource {
    if ($ProtectedInstall) {
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'Launch the Mochi RGB Setup application to approve installation.'
        }
        $stage = Split-Path -Parent $src
        $stageName = Split-Path -Leaf $stage
        $id = [guid]::Empty
        $prefix = 'Mochi RGB Setup '
        if ((Split-Path -Parent $stage) -ne $programFiles -or (Split-Path -Leaf $src) -ne 'Mochi RGB' -or
            !$stageName.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            ![guid]::TryParse($stageName.Substring($prefix.Length), [ref]$id)) {
            throw 'The installer payload was not extracted to its protected staging directory.'
        }
        Assert-PlainDirectory $programFiles
        Assert-PlainDirectory $stage
        Assert-PlainDirectory $src
        Assert-PlainTree $src
        Assert-PlainDirectory $dest
        if (Test-Path -LiteralPath $dest) {
            Assert-PlainTree $dest
            if (!(Test-Path -LiteralPath $ownerFile -PathType Leaf) -or (Get-Content -LiteralPath $ownerFile -Raw).Trim() -ne $sid) {
                throw 'Another installation owns the Program Files Mochi RGB folder.'
            }
        }
    } else { Assert-PlainDirectory $dest }
    foreach ($name in @('VERSION.txt', 'runtime\python.exe', 'runtime\pythonw.exe', 'setup_startup.py',
                         'service.py', 'app\MochiRGB.ps1', 'app\MochiTray.ps1', 'app\WebView2Loader.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $src $name) -PathType Leaf)) { throw "Installer payload is incomplete. Missing $name." }
    }
}

function Install-Mochi {
    if (![Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Mochi RGB Setup requires x64 Windows.' }
    Assert-InstallSource
    if (!(Test-WebViewRuntime)) {
        throw 'Microsoft Edge WebView2 Runtime is required. Install it from Microsoft then run Mochi RGB Setup again.'
    }
    $registration = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    $registeredLegacy = $ProtectedInstall -and $registration.InstallLocation -eq $legacyRoot
    if (($registration.OwnerSid -and $registration.OwnerSid -ne $sid) -or
        ($registration.InstallLocation -and $registration.InstallLocation -ne $dest -and !$registeredLegacy)) {
        throw 'A different installation of Mochi RGB is registered. Setup did not modify it.'
    }
    $version = (Get-Content -LiteralPath (Join-Path $src 'VERSION.txt') -Raw).Trim()
    if ($version -notmatch '^\d+(\.\d+)+$') { throw 'The installer payload is missing a valid version.' }
    Write-Host "Installing Mochi RGB $version" -ForegroundColor Magenta

    $sourcePython = Join-Path $src 'runtime\python.exe'
    $migration = @()
    if ($ProtectedInstall) {
        Assert-PlainDirectory (Split-Path -Parent $legacyRoot)
        Assert-PlainDirectory $legacyRoot
        $migration = @('--migrate-from', $legacyRoot)
    }
    $taskOwners = @(Check-SetupTasks $sourcePython $migration)
    $ownedLegacyTask = @($taskOwners | Where-Object { $_ -like 'MIGRATE *' }).Count -gt 0
    $orphanTray = $taskOwners | Where-Object { $_ -like 'ORPHAN_TRAY *' } | Select-Object -First 1
    $orphanTrayRoot = if ($orphanTray) { [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($orphanTray.Substring(12))) }
    $migrating = $migration.Count -gt 0 -and ($registeredLegacy -or $ownedLegacyTask)
    $hasLegacyFiles = $migrating -and (Test-Path -LiteralPath $legacyRoot -PathType Container)
    $replacingOldTasks = $migrating -or [bool]$orphanTrayRoot
    if (!$migrating) { $migration = @() }
    $roots = @($dest)
    if ($hasLegacyFiles) { $roots += $legacyRoot }
    $windowRoots = @($roots)
    if ($orphanTrayRoot) { $windowRoots += $orphanTrayRoot }

    $scripts = foreach ($root in $windowRoots) {
        @('MochiRGB.ps1', 'MochiTray.ps1') | ForEach-Object { [regex]::Escape((Join-Path $root "app\$_")) }
    }
    $appWindows = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -OperationTimeoutSec 5 -ErrorAction Stop |
        Where-Object { $_.CommandLine -match ($scripts -join '|') })
    if ($appWindows.Count) {
        throw 'Close the Mochi RGB window and choose Close this icon or Quit Mochi RGB in its tray menu, then run Setup again. Setup left the app running.'
    }
    Stop-MochiService $roots -AllowOlder
    foreach ($task in @(Get-SetupTasks)) {
        if ($task.State -in @('Running', 'Queued')) { throw "Startup task $($task.TaskName) is still active. Restart Windows or close the existing app, then rerun Setup." }
    }
    $null = Check-SetupTasks $sourcePython $migration

    if (!(Test-Path -LiteralPath $dest)) {
        New-Item -ItemType Directory -Path $dest | Out-Null
        if ($ProtectedInstall) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $ownerFile) | Out-Null
            Set-Content -LiteralPath $ownerFile -Value $sid -Encoding ASCII
        }
    }
    & (Join-Path $system32 'robocopy.exe') $src $dest /E /XJ /XD data /XF 'Install Mochi RGB.cmd' /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying the files failed (robocopy $LASTEXITCODE)." }
    if ($hasLegacyFiles) { Copy-LegacyData $legacyRoot $sourcePython }
    if (!$ProtectedInstall) {
        $data = (Join-Path $dest 'data') + '\'
        Get-ChildItem -LiteralPath $dest -Recurse -File |
            Where-Object { !$_.FullName.StartsWith($data, [StringComparison]::OrdinalIgnoreCase) } |
            Unblock-File -ErrorAction SilentlyContinue
    }

    $py = Join-Path $dest 'runtime\python.exe'
    $setup = Join-Path $dest 'setup_startup.py'
    $backup = @{}
    if ($replacingOldTasks) {
        foreach ($task in @(Get-SetupTasks)) { $backup[$task.TaskName] = Export-ScheduledTask -InputObject $task }
    }
    try {
        if ($ProtectedInstall) {
            & $py -I -B $setup --protected-install --defer-shortcut --expected-sid $sid --allow-published-tray @migration
            $setupExit = $LASTEXITCODE
        } else {
            Write-Host 'Setting up the startup tasks (Windows will ask for permission)...'
            $p = Start-Process -FilePath $py -ArgumentList ('-I -B "' + $setup + '" --expected-sid ' + $sid) `
                -WorkingDirectory $dest -Verb RunAs -WindowStyle Hidden -Wait -PassThru
            $setupExit = $p.ExitCode
        }
        $setupLog = Join-Path $dest 'data\setup.log'
        if ($setupExit -ne 0) { throw "Startup setup did not finish. Check $setupLog and run the installer again." }
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        do {
            $health = Get-MochiHealth
            if ($health.ok -and $health.version -eq $version -and !$health.stopping) { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$health.ok -or $health.version -ne $version -or $health.stopping) {
            throw "Mochi RGB $version did not answer after startup. Check $setupLog."
        }
        $owner = Assert-MochiServiceOwner @(Get-MochiListeners) @($dest)
        if (!$owner -or $owner.Health.version -ne $version -or $owner.Health.stopping) {
            throw 'The new Mochi RGB service did not confirm its version and readiness.'
        }
        if ($ProtectedInstall) {
            & $py -I -B $setup --shortcut-only --expected-sid $sid
            if ($LASTEXITCODE -ne 0) { throw 'The Start menu shortcut could not be created.' }
        }
    } catch {
        if (!$replacingOldTasks) { throw }
        $failure = $_.Exception.Message
        try {
            Stop-MochiService @($dest)
            $null = Check-SetupTasks $sourcePython $migration
            foreach ($task in @(Get-SetupTasks)) {
                if ($task.State -in @('Running', 'Queued')) { throw "Startup task $($task.TaskName) is still active." }
                if (!$backup.ContainsKey($task.TaskName)) { Unregister-ScheduledTask -InputObject $task -Confirm:$false }
            }
            foreach ($name in $backup.Keys) { Register-ScheduledTask -TaskName $name -TaskPath '\' -Xml $backup[$name] -Force | Out-Null }
        } catch {
            throw "$failure`nSetup kept the legacy files and settings. It could not safely restore the prior tasks: $($_.Exception.Message) Close the app or restart Windows, then rerun Setup."
        }
        throw "$failure`nSetup restored the previous startup tasks and kept the legacy files and settings."
    }

    $ps = Join-Path $system32 'WindowsPowerShell\v1.0\powershell.exe'
    $policy = if ($ProtectedInstall) { 'RemoteSigned' } else { 'Bypass' }
    $uninstall = Join-Path $dest 'setup\uninstall.ps1'
    New-Item -Path $key -Force | Out-Null
    $size = [int]((Get-ChildItem -LiteralPath $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
    $values = @{ DisplayName = 'Mochi RGB'; DisplayVersion = $version; Publisher = 'Mochi RGB';
        InstallLocation = $dest; DisplayIcon = (Join-Path $dest 'assets\mochi.ico');
        UninstallString = ('"{0}" -NoProfile -ExecutionPolicy {1} -File "{2}"' -f $ps, $policy, $uninstall);
        OwnerSid = $sid; NoModify = 1; NoRepair = 1; EstimatedSize = $size }
    foreach ($v in $values.GetEnumerator()) {
        $type = if ($v.Value -is [int]) { 'DWord' } else { 'String' }
        New-ItemProperty -LiteralPath $key -Name $v.Key -Value $v.Value -PropertyType $type -Force | Out-Null
    }

    if (!$ProtectedInstall) {
        Start-Process $ps -ArgumentList ('-NoProfile -ExecutionPolicy RemoteSigned -STA -File "' + (Join-Path $dest 'app\MochiRGB.ps1') + '"') -WindowStyle Hidden
    }
    if ($hasLegacyFiles) { Write-Host "Your previous files were kept at $legacyRoot." }
    Write-Host 'Mochi RGB is installed. Open it from the Start menu.' -ForegroundColor Green
}

$mutex = $null
$locked = $false
try {
    $mutex = New-Object System.Threading.Mutex($false, 'Global\MochiRGB.Setup')
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another Mochi RGB setup operation is running.' }
    Install-Mochi
} catch {
    $details = $_.Exception.Message.Trim()
    if ($ProtectedInstall) {
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($details))
        Write-Output ("MOCHI_SETUP_ERROR " + $encoded)
    } else {
        Write-Host $details -ForegroundColor Red
    }
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
}
