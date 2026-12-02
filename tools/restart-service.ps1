# Restarts the Mochi RGB background service the safe way: asks it to quit (so it releases the
# RAM's SMBus, the Kraken and the GPU fans cleanly), waits for it to stop, then starts the task again.
# Never kill the service mid-run: a cut SMBus transfer can leave the RAM lights unreachable until a reboot.
$url = 'http://127.0.0.1:47900'
$name = 'MochiRGB'
$root = Split-Path -Parent $PSScriptRoot
$expected = '"' + (Join-Path $root 'service.py') + '"'

function Get-OwnedMochiTask {
    $task = Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction Stop
    if (@($task.Actions).Count -ne 1 -or
        ([IO.Path]::GetFileName($task.Actions[0].Execute.Trim('"')) -notin @('pythonw.exe', 'python.exe')) -or
        ($task.Actions[0].Arguments.Trim() -notin @($expected, "-I -B $expected"))) {
        throw 'The startup task does not belong to this Mochi RGB folder.'
    }
    return $task
}

function Get-MochiHealth {
    $request = [Net.WebRequest]::Create("$url/api/health")
    $request.Proxy = $null
    $request.Timeout = 1200
    $request.ReadWriteTimeout = 1200
    $request.AllowAutoRedirect = $false
    $response = $request.GetResponse()
    try {
        $reader = [IO.StreamReader]::new($response.GetResponseStream())
        try { return $reader.ReadToEnd() | ConvertFrom-Json -ErrorAction Stop }
        finally { $reader.Dispose() }
    } finally { $response.Dispose() }
}

function Test-MochiPort {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $connecting = $client.ConnectAsync('127.0.0.1', 47900)
        if (!$connecting.Wait(3000)) { throw 'The Mochi RGB loopback connection timed out.' }
        return $true
    } catch {
        $reason = $_.Exception.GetBaseException()
        if ($reason -is [Net.Sockets.SocketException] -and $reason.SocketErrorCode -eq 'ConnectionRefused') { return $false }
        throw
    } finally {
        $client.Dispose()
    }
}

[void](Get-OwnedMochiTask)
if (Test-MochiPort) {
    $health = Get-MochiHealth
    $listeners = @(Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort 47900 -State Listen -ErrorAction Stop)
    if ($listeners.Count -ne 1 -or $health.ok -ne $true -or $health.root -ne $root -or $health.pid -ne $listeners[0].OwningProcess) {
        throw 'The local listener is ambiguous or belongs to another copy. Run Check Mochi RGB Startup for details.'
    }
    if (!$health.stopping) {
        $request = [Net.WebRequest]::Create("$url/api/quit")
        $request.Proxy = $null
        $request.AllowAutoRedirect = $false
        $request.Timeout = 5000
        $request.ReadWriteTimeout = 5000
        $request.Method = 'POST'
        $request.ContentType = 'application/json'
        $request.Headers.Add('X-Mochi', '1')
        $body = [Text.Encoding]::UTF8.GetBytes('{}')
        $request.ContentLength = $body.Length
        $stream = $request.GetRequestStream()
        try { $stream.Write($body, 0, $body.Length) } finally { $stream.Dispose() }
        $request.GetResponse().Close()
    }
}
$deadline = [DateTime]::UtcNow.AddSeconds(45)
do {
    $state = (Get-OwnedMochiTask).State
    if ($state -eq 'Ready' -and -not (Test-MochiPort)) { break }
    if ($state -eq 'Disabled') { throw 'Mochi RGB startup task is disabled.' }
    Start-Sleep -Milliseconds 500
} while ([DateTime]::UtcNow -lt $deadline)
if ($state -ne 'Ready' -or (Test-MochiPort)) {
    throw 'Mochi RGB is still stopping. The service was not started again.'
}
Start-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction Stop
for ($i = 0; $i -lt 60; $i++) {
    try {
        $health = Get-MochiHealth
        if ($health.ok -and $health.root -eq $root -and !$health.stopping) { 'Mochi RGB service is running again.'; return }
    } catch { }
    Start-Sleep -Milliseconds 500
}
throw 'Mochi RGB service did not answer after startup.'
