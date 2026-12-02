param([ValidateRange(1, 65535)][int]$Port = 47900)

# Read-only startup report for Windows PowerShell 5.1 and later.
$ErrorActionPreference = 'Stop'
$healthUri = "http://127.0.0.1:$Port/api/health"
$installRoots = @{}
$versionPattern = '^\d{1,4}(?:\.\d{1,4}){1,3}(?:[-+][a-zA-Z0-9.-]{1,24})?$'
$accountSid = [Security.Principal.WindowsIdentity]::GetCurrent().User

function Format-Shareable([string]$Value) {
    $line = ($Value -replace '[\x00-\x1f\x7f]', ' ').Trim()
    if ($env:USERPROFILE) {
        $profile = [regex]::Escape($env:USERPROFILE.TrimEnd('\'))
        $line = $line -replace ($profile + '(?=[\\/]|$|")'), '%USERPROFILE%'
    }
    $line = $line -replace '(?i)[A-Z]:[\\/]Users[\\/][^\\/"\r\n]+(?=[\\/])', '<Windows user profile>'
    if ($line.Length -gt 500) { return $line.Substring(0, 500) + '...' }
    return $line
}

function Add-InstallRoot([string]$Path, [string]$Source) {
    if ($Path -match '^[A-Z]:[\\/]') {
        $item = $Path.TrimEnd('\', '/')
        if (!$installRoots.ContainsKey($item)) { $installRoots[$item] = $Source }
    }
}

function Format-MochiArguments([string]$Value, [string]$Source) {
    $scriptName = '(?:service\.py|launcher\.pyw|MochiRGB\.ps1|MochiTray\.ps1|Open Mochi RGB\.vbs|Mochi Tray\.vbs)'
    $entry = [regex]::Match($Value, '(?i)(?:"(?<path>[A-Z]:[\\/][^"]+[\\/]' + $scriptName +
        ')"|(?<path>[A-Z]:[\\/][^\s"]+[\\/]' + $scriptName + '))(?=\s|$)')
    if (!$entry.Success) { return '' }
    $file = $entry.Groups['path'].Value
    $root = Split-Path -Parent $file
    if ((Split-Path -Leaf $root) -ieq 'app') { $root = Split-Path -Parent $root }
    # Other applications may also have a script called service.py.
    if ($file -match 'service\.py$' -and (Split-Path -Leaf $root) -notmatch '^Mochi\s?RGB$' -and
        !(Test-Path -LiteralPath (Join-Path $root 'app\MochiRGB.ps1') -PathType Leaf -ErrorAction SilentlyContinue)) {
        return ''
    }
    Add-InstallRoot $root $Source
    $switches = [regex]::Matches($Value.Substring(0, $entry.Index),
        '(?i)(?:^|\s)(?:-I|-B|-NoProfile|-STA|-WindowStyle\s+Hidden|-File|-ExecutionPolicy\s+(?:RemoteSigned|Bypass|Restricted|AllSigned|Unrestricted))(?=\s|$)')
    $shown = @($switches | ForEach-Object { $_.Value.Trim() }) + ('"' + (Format-Shareable $file) + '"')
    return ($shown -join ' ')
}

function Get-MochiHealth {
    $handler = $null
    $client = $null
    $response = $null
    try {
        Add-Type -AssemblyName System.Net.Http
        $handler = New-Object System.Net.Http.HttpClientHandler
        $handler.UseProxy = $false
        $handler.AllowAutoRedirect = $false
        $client = New-Object System.Net.Http.HttpClient($handler)
        $client.Timeout = [TimeSpan]::FromSeconds(3)
        $client.MaxResponseContentBufferSize = 4096
        $response = $client.GetAsync($healthUri).GetAwaiter().GetResult()
        $status = [int]$response.StatusCode
        if ($status -eq 200 -and $response.Content.Headers.ContentType.MediaType -eq 'application/json') {
            try {
                $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json -ErrorAction Stop
                if ($body.ok -is [bool] -and $body.ok -and [string]$body.version -match $versionPattern -and
                    ($body.devices -is [int] -or $body.devices -is [long]) -and $body.devices -ge 0) {
                    $stopping = $body.stopping -is [bool] -and $body.stopping
                    $message = if ($stopping) { "HTTP 200, Mochi RGB $($body.version) is shutting down" }
                        else { "HTTP 200, Mochi RGB $($body.version) reported healthy ($($body.devices) devices)" }
                    if ($body.pid -is [int] -and $body.pid -gt 0) { $message += " (reported PID $($body.pid))" }
                    if ($body.root -is [string] -and $body.root -match '^[A-Z]:[\\/]') {
                        Add-InstallRoot $body.root 'health response'
                        $message += " at $(Format-Shareable $body.root)"
                    }
                    return @{ Healthy = !$stopping; Message = $message }
                }
            } catch {}
        }
        return @{ Healthy = $false; Message = "HTTP $status, expected Mochi RGB health data was missing" }
    } catch {
        $errorType = $_.Exception.GetBaseException().GetType().Name
        return @{ Healthy = $false; Message = "No HTTP health response ($errorType)" }
    } finally {
        if ($response) { $response.Dispose() }
        if ($client) { $client.Dispose() } elseif ($handler) { $handler.Dispose() }
    }
}

function Get-TcpListeners {
    try {
        return @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq $Port |
            ForEach-Object { [pscustomobject]@{ Address = $_.LocalAddress; Owner = [int]$_.OwningProcess } })
    } catch {
        foreach ($line in (& netstat.exe -ano -p tcp)) {
            if ($line -match "^\s*TCP\s+(?<endpoint>\S+):$Port\s+\S+:0\s+\S+\s+(?<owner>\d+)\s*$") {
                [pscustomobject]@{ Address = $Matches.endpoint.Trim('[', ']'); Owner = [int]$Matches.owner }
            }
        }
        if ($LASTEXITCODE -ne 0) { throw 'TCP listener query failed.' }
    }
}

"Mochi RGB startup report"
"HTTP health $healthUri (direct IPv4, no proxy)"
$health = Get-MochiHealth
"  $($health.Message)"

""
"TCP listeners on port $Port"
$listenerQuerySucceeded = $false
$listeners = @()
try {
    $listeners = @(Get-TcpListeners | Sort-Object Address, Owner -Unique)
    $listenerQuerySucceeded = $true
    if (!$listeners) { '  None found.' }
} catch { '  Listener list unavailable.' }
foreach ($listener in $listeners) {
    $ownerId = $listener.Owner
    $address = if ($listener.Address.Contains(':')) { "[$($listener.Address)]" } else { $listener.Address }
    "  ${address}:$Port (PID $ownerId)"
    try {
        $process = Get-CimInstance Win32_Process -Filter "ProcessId = $ownerId" -ErrorAction Stop
        $exe = if ($process.ExecutablePath) { $process.ExecutablePath } else { $process.Name }
        $arguments = Format-MochiArguments $process.CommandLine 'TCP listener'
    } catch {
        $exe = (Get-Process -Id $ownerId -ErrorAction SilentlyContinue).ProcessName
        $arguments = ''
    }
    if ($exe) { "    Executable: $(Format-Shareable $exe)" }
    else { '    Executable details unavailable.' }
    if ($arguments) { "    Mochi command: $(Format-Shareable $exe) $arguments" }
}
if (!$health.Healthy -and $listeners) { '  A listener is present, but Mochi RGB did not confirm a ready service.' }
elseif (!$health.Healthy -and $listenerQuerySucceeded) { '  Mochi RGB is not listening on this port.' }

""
'Scheduled tasks'
foreach ($name in @('MochiRGB', 'MochiRGB Tray')) {
    try {
        $task = Get-ScheduledTask -TaskPath '\' -TaskName $name -ErrorAction Stop
    } catch {
        $state = if ($_.CategoryInfo.Category -eq 'ObjectNotFound') { 'not found' } else { 'not readable' }
        "  ${name}: $state."
        continue
    }
    "  ${name}: $($task.State)"
    if ($task.Principal.UserId) {
        try {
            $principal = $task.Principal.UserId
            $taskSid = if ($principal -match '^S-\d-') { [Security.Principal.SecurityIdentifier]$principal }
                else { (New-Object Security.Principal.NTAccount($principal)).Translate([Security.Principal.SecurityIdentifier]) }
            if ($taskSid.Equals($accountSid)) { '    Runs as this Windows account.' }
            else { '    Runs as a different Windows account or service.' }
        } catch { '    Task account could not be resolved.' }
    } elseif ($task.Principal.GroupId) { '    Runs under a Windows group.' }
    try {
        $info = Get-ScheduledTaskInfo -TaskPath '\' -TaskName $name -ErrorAction Stop
        $result = '{0} (0x{1:X8})' -f $info.LastTaskResult, ([long]$info.LastTaskResult -band 4294967295L)
        $date = if ($info.LastRunTime -and $info.LastRunTime.Year -ge 2000) { $info.LastRunTime.ToString('yyyy-MM-dd HH:mm:ss') } else { 'not recorded' }
        "    Last result: $result. Last run: $date."
    } catch { '    Last result unavailable.' }
    foreach ($action in $task.Actions) {
        if (!$action.Execute) { '    Non-executable task action.'; continue }
        $arguments = Format-MochiArguments $action.Arguments "scheduled task $name"
        $suffix = if ($arguments) { " $arguments" } elseif ($action.Arguments) { ' (arguments omitted)' } else { '' }
        "    Action: $(Format-Shareable $action.Execute)$suffix"
    }
}

""
'Installations'
foreach ($hive in @('HKCU:', 'HKLM:', 'HKLM:\SOFTWARE\WOW6432Node')) {
    $key = if ($hive -like '*WOW6432Node') { "$hive\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB" }
        else { "$hive\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB" }
    $record = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if ($record.InstallLocation) {
        $version = if ([string]$record.DisplayVersion -match $versionPattern) { " $($record.DisplayVersion)" } else { '' }
        "  Registered$version at $(Format-Shareable $record.InstallLocation)"
        Add-InstallRoot $record.InstallLocation 'uninstall registration'
    }
}
if ($PSScriptRoot) { Add-InstallRoot (Split-Path -Parent $PSScriptRoot) 'report folder' }
if ($env:LOCALAPPDATA) { Add-InstallRoot (Join-Path $env:LOCALAPPDATA 'Programs\Mochi RGB') 'per-user installation' }
if ($env:ProgramFiles) { Add-InstallRoot (Join-Path $env:ProgramFiles 'Mochi RGB') 'Program Files installation' }
$foundInstall = $false
foreach ($root in ($installRoots.Keys | Sort-Object)) {
    $versionPath = Join-Path $root 'VERSION.txt'
    $servicePath = Join-Path $root 'service.py'
    if (!(Test-Path -LiteralPath $servicePath -PathType Leaf -ErrorAction SilentlyContinue) -and
        !(Test-Path -LiteralPath $versionPath -PathType Leaf -ErrorAction SilentlyContinue)) { continue }
    $foundInstall = $true
    $version = Get-Content -LiteralPath $versionPath -TotalCount 1 -ErrorAction SilentlyContinue
    if (!$version) {
        $assignment = Select-String -LiteralPath $servicePath -Pattern '^VERSION\s*=\s*"([^"]+)"' -List -ErrorAction SilentlyContinue
        if ($assignment) { $version = $assignment.Matches[0].Groups[1].Value }
    }
    if ([string]$version -notmatch $versionPattern) { $version = 'unknown' }
    "  Version $version at $(Format-Shareable $root) ($($installRoots[$root]))"
    if (Test-Path -LiteralPath $versionPath -PathType Leaf) {
        $missing = @('service.py', 'runtime\pythonw.exe', 'app\MochiRGB.ps1', 'app\WebView2Loader.dll') |
            Where-Object { !(Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf -ErrorAction SilentlyContinue) }
        if ($missing) { "    Missing: $($missing -join ', ')" }
    }
}
if (!$foundInstall) { '  No app files found in the known installation locations.' }
$webViewClient = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
$webViewVersions = @("HKLM:\SOFTWARE\WOW6432Node\$webViewClient", "HKLM:\SOFTWARE\$webViewClient",
    "HKCU:\SOFTWARE\$webViewClient" | ForEach-Object { (Get-ItemProperty -LiteralPath $_ -Name pv -ErrorAction SilentlyContinue).pv } |
    Where-Object { [string]$_ -match $versionPattern -and $_ -ne '0.0.0.0' } | Sort-Object -Unique)
if ($webViewVersions) { "  WebView2 runtime: $($webViewVersions -join ', ')" }
else { '  WebView2 runtime registration was not found.' }
