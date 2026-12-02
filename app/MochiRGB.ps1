# Mochi RGB desktop app: its own window (Microsoft Edge WebView2 engine), own icon and taskbar entry. No browser involved.
# Started by the Mochi RGB shortcut or tray icon. Runs on Windows PowerShell + Microsoft-signed WebView2 files,
# so Smart App Control allows it.
$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Root = Split-Path -Parent $Here
$Url = 'http://127.0.0.1:47900/'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class MochiNative {
  [DllImport("shell32.dll")] public static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
}
'@
try { [void][MochiNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) } catch {}     # sharp on every screen
[void][MochiNative]::SetCurrentProcessExplicitAppUserModelID('Mochi.MochiRGB')       # its own taskbar group

# One window only: if it is already open, bring it forward.
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\MochiRGB.AppWindow', [ref]$created)
if (-not $created) {
    $h = [MochiNative]::FindWindow('WindowsForms10.Window.8.app.0.141b42a_r6_ad1', 'Mochi RGB')
    if ($h -eq [IntPtr]::Zero) { $h = (Get-Process powershell -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -eq 'Mochi RGB' } | Select-Object -First 1).MainWindowHandle }
    if ($h -and $h -ne [IntPtr]::Zero) { if ([MochiNative]::IsIconic($h)) { [void][MochiNative]::ShowWindow($h, 9) }; [void][MochiNative]::SetForegroundWindow($h) }
    return
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Path (Join-Path $Here 'Microsoft.Web.WebView2.Core.dll')
Add-Type -Path (Join-Path $Here 'Microsoft.Web.WebView2.WinForms.dll')
[System.Windows.Forms.Application]::EnableVisualStyles()

$bg = [System.Drawing.Color]::FromArgb(13, 13, 20)
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Mochi RGB'
$form.AutoScaleMode = 'Dpi'
$form.StartPosition = 'CenterScreen'
$form.BackColor = $bg
$area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$form.Size = New-Object System.Drawing.Size ([Math]::Min(1380, $area.Width - 40)), ([Math]::Min(900, $area.Height - 40))
$form.MinimumSize = New-Object System.Drawing.Size 900, 600
$ico = Join-Path (Split-Path $Here) 'assets\mochi.ico'
if (Test-Path $ico) { $form.Icon = New-Object System.Drawing.Icon $ico }
$form.Add_HandleCreated({ $on = 1; try { [void][MochiNative]::DwmSetWindowAttribute($form.Handle, 20, [ref]$on, 4) } catch {} })   # dark title bar

$status = New-Object System.Windows.Forms.Label
$status.Dock = 'Fill'; $status.TextAlign = 'MiddleCenter'; $status.ForeColor = [System.Drawing.Color]::FromArgb(200, 204, 217)
$status.Font = New-Object System.Drawing.Font 'Segoe UI', 12
$status.Text = 'Checking the Mochi RGB background service…'

$web = New-Object Microsoft.Web.WebView2.WinForms.WebView2
$web.Dock = 'Fill'; $web.DefaultBackgroundColor = $bg; $web.Visible = $false
$props = New-Object Microsoft.Web.WebView2.WinForms.CoreWebView2CreationProperties
$props.UserDataFolder = Join-Path $env:LOCALAPPDATA 'MochiRGB\app-window'
$web.CreationProperties = $props
$form.Controls.Add($web); $form.Controls.Add($status)

$web.Add_CoreWebView2InitializationCompleted({
    param($s, $e)
    if (-not $e.IsSuccess) { $status.Text = "Mochi RGB couldn't open its window:`n$($e.InitializationException.Message)"; return }
    $c = $web.CoreWebView2
    $c.Settings.IsStatusBarEnabled = $false
    $c.Settings.AreDevToolsEnabled = $false
    $c.Settings.IsPasswordAutosaveEnabled = $false
    $c.Settings.IsGeneralAutofillEnabled = $false
    # Anything outside Mochi opens in the normal web browser, never inside the app.
    $c.Add_NewWindowRequested({ param($o, $a) $a.Handled = $true; try { Start-Process $a.Uri } catch {} })
    $c.Add_NavigationStarting({ param($o, $a)
        if (-not $a.Uri.StartsWith($Url, [StringComparison]::OrdinalIgnoreCase) -and -not $a.Uri.StartsWith('about:')) { $a.Cancel = $true; try { Start-Process $a.Uri } catch {} } })
    $c.Add_NavigationCompleted({
        param($sender, $e)
        if ($e.IsSuccess) { $web.Visible = $true; $status.Visible = $false }
        else { $status.Text = "Mochi RGB's desktop page did not load ($($e.WebErrorStatus)).`nRun Check Mochi RGB Startup for details." }
    })
    $c.Add_WindowCloseRequested({ $form.Close() })          # "Quit Mochi RGB" in Settings closes the window too
})
$startupTimer = New-Object System.Windows.Forms.Timer
$startupTimer.Interval = 100
$script:startupCheck = $null
$startupTimer.Add_Tick({
    if (!$script:startupCheck.HasExited) { return }
    $startupTimer.Stop()
    try {
        $report = $script:startupOutput.Result | ConvertFrom-Json -ErrorAction Stop
        if ($script:startupCheck.ExitCode -eq 0 -and $report.state -eq 'ready') {
            $status.Text = 'Opening Mochi RGB…'
            $web.Source = [Uri]$Url
        } elseif ($report.message) {
            $status.Text = $report.message
        } else {
            throw 'The startup check did not return a status.'
        }
    } catch {
        $status.Text = "Mochi RGB could not finish its startup check.`nRun Check Mochi RGB Startup for details."
    }
})
$form.Add_Shown({
    try {
        $python = Join-Path $Root 'runtime\python.exe'
        if (!(Test-Path -LiteralPath $python -PathType Leaf)) { $python = (Get-Command python.exe -ErrorAction Stop).Source }
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = $python
        $start.Arguments = '-I -B "' + (Join-Path $Root 'startup.py') + '"'
        $start.WorkingDirectory = $Root
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $script:startupCheck = [Diagnostics.Process]::Start($start)
        $script:startupOutput = $script:startupCheck.StandardOutput.ReadToEndAsync()
        $startupTimer.Start()
    } catch {
        $status.Text = "Mochi RGB could not start its bundled startup checker.`nRun Mochi RGB Setup from this Windows account."
    }
})

try { [System.Windows.Forms.Application]::Run($form) }
finally {
    $startupTimer.Dispose()
    if ($script:startupCheck) { $script:startupCheck.Dispose() }
    $mutex.ReleaseMutex()
}
