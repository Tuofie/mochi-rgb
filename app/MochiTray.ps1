# Mochi RGB tray icon: lives in the notification area next to the clock.
#   Click        the quick panel (colors, effects, brightness, power)
#   Right-click  the full menu (effects, colors, brightness, cooler screen, settings, quit)
#   Double-click the Mochi RGB window
# The icon's ring shows your current color (grey while the lights are off). It also tells the
# service when Windows sleeps / wakes, the screens turn off / on, or the PC locks, so the lights can
# go dark with the PC. Runs with normal rights through its own sign-in task ("MochiRGB Tray").
$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Url = 'http://127.0.0.1:47900'

Add-Type -AssemblyName System.Windows.Forms, System.Drawing

# One icon only.
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\MochiRGB.Tray', [ref]$created)
if (-not $created) { return }

Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

public static class MochiTrayNative {
  [DllImport("shell32.dll")] public static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
  [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
  [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
  public static void Round(IntPtr h) {           // Windows 11 rounded corners + dark frame
    int v = 2; try { DwmSetWindowAttribute(h, 33, ref v, 4); } catch { }
    int d = 1; try { DwmSetWindowAttribute(h, 20, ref d, 4); } catch { }
  }
  public static int SmallIcon() {
    try { return GetSystemMetricsForDpi(49, GetDpiForSystem()); } catch { return 16; }   // SM_CXSMICON
  }
}

// Dark menu, in Mochi RGB's colours.
public class MochiMenuColors : ProfessionalColorTable {
  static Color bg = Color.FromArgb(22, 23, 32), hover = Color.FromArgb(58, 42, 60), line = Color.FromArgb(52, 54, 68);
  public override Color ToolStripDropDownBackground { get { return bg; } }
  public override Color ImageMarginGradientBegin { get { return bg; } }
  public override Color ImageMarginGradientMiddle { get { return bg; } }
  public override Color ImageMarginGradientEnd { get { return bg; } }
  public override Color MenuBorder { get { return line; } }
  public override Color MenuItemBorder { get { return hover; } }
  public override Color MenuItemSelected { get { return hover; } }
  public override Color MenuItemSelectedGradientBegin { get { return hover; } }
  public override Color MenuItemSelectedGradientEnd { get { return hover; } }
  public override Color MenuItemPressedGradientBegin { get { return hover; } }
  public override Color MenuItemPressedGradientEnd { get { return hover; } }
  public override Color SeparatorDark { get { return line; } }
  public override Color SeparatorLight { get { return line; } }
  public override Color CheckBackground { get { return Color.Transparent; } }
  public override Color CheckSelectedBackground { get { return Color.Transparent; } }
  public override Color CheckPressedBackground { get { return Color.Transparent; } }
}

public class MochiMenuRenderer : ToolStripProfessionalRenderer {
  public MochiMenuRenderer() : base(new MochiMenuColors()) { RoundedEdges = false; }
  protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
    e.TextColor = e.Item.Enabled ? Color.FromArgb(234, 236, 244) : Color.FromArgb(118, 122, 140);
    base.OnRenderItemText(e);
  }
  protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) {
    e.ArrowColor = Color.FromArgb(190, 194, 210);
    base.OnRenderArrow(e);
  }
  protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) {
    Graphics g = e.Graphics; RectangleF r = e.ImageRectangle;
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using (Pen p = new Pen(Color.FromArgb(255, 183, 197), Math.Max(1.6f, r.Width / 8f))) {
      p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
      g.DrawLines(p, new PointF[] {
        new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.54f),
        new PointF(r.Left + r.Width * 0.43f, r.Top + r.Height * 0.74f),
        new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f) });
    }
  }
}

// The tray picture: Mochi inside a ring in your colour (grey when the lights are off).
public static class MochiIcon {
  [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
  static IntPtr last = IntPtr.Zero;

  static Color Visible(Color c) {       // very dark colours would vanish on the taskbar: same hue, brighter
    int m = Math.Max(c.R, Math.Max(c.G, c.B));
    if (m == 0) return Color.FromArgb(150, 154, 168);
    if (m >= 200) return c;
    double k = 200.0 / m;
    return Color.FromArgb(Math.Min(255, (int)(c.R * k)), Math.Min(255, (int)(c.G * k)), Math.Min(255, (int)(c.B * k)));
  }

  public static Bitmap Draw(Color ring, bool on, int size) {
    Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
    using (Graphics g = Graphics.FromImage(bmp)) {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.PixelOffsetMode = PixelOffsetMode.HighQuality;
      g.Clear(Color.Transparent);
      float s = size, pw = Math.Max(1.5f, s * 0.1f), inset = pw / 2f + s * 0.015f;
      Color rc = on ? Visible(ring) : Color.FromArgb(128, 132, 146);
      using (Pen p = new Pen(rc, pw)) g.DrawEllipse(p, inset, inset, s - 2 * inset, s - 2 * inset);
      float l = s * 0.23f, r = s * 0.77f, top = s * 0.29f, bot = s * 0.73f, mid = s * 0.5f;
      using (GraphicsPath path = new GraphicsPath()) {
        path.AddBezier(l, bot - s * 0.05f, l, top + s * 0.03f, s * 0.34f, top, mid, top);
        path.AddBezier(mid, top, s * 0.66f, top, r, top + s * 0.03f, r, bot - s * 0.05f);
        path.AddBezier(r, bot - s * 0.05f, r, bot + s * 0.01f, s * 0.64f, bot, mid, bot);
        path.AddBezier(mid, bot, s * 0.36f, bot, l, bot + s * 0.01f, l, bot - s * 0.05f);
        path.CloseFigure();
        Color body = on ? Color.FromArgb(255, 240, 245) : Color.FromArgb(196, 199, 210);
        using (SolidBrush b = new SolidBrush(body)) g.FillPath(b, path);
      }
      if (size >= 18) {
        float ew = Math.Max(1.6f, s * 0.07f), eh = Math.Max(2f, s * 0.09f), ey = s * 0.50f;
        using (SolidBrush eye = new SolidBrush(Color.FromArgb(58, 34, 48))) {
          g.FillEllipse(eye, s * 0.39f - ew / 2, ey - eh / 2, ew, eh);
          g.FillEllipse(eye, s * 0.61f - ew / 2, ey - eh / 2, ew, eh);
        }
        if (on && size >= 24) {
          using (SolidBrush cheek = new SolidBrush(Color.FromArgb(150, 255, 143, 168))) {
            g.FillEllipse(cheek, s * 0.29f, s * 0.57f, s * 0.08f, s * 0.045f);
            g.FillEllipse(cheek, s * 0.63f, s * 0.57f, s * 0.08f, s * 0.045f);
          }
        }
      }
    }
    return bmp;
  }

  public static void Apply(MochiTrayIcon ni, Color ring, bool on, int size) {
    using (Bitmap bmp = Draw(ring, on, size)) {
      IntPtr h = bmp.GetHicon();
      ni.SetIcon(h);
      if (last != IntPtr.Zero) DestroyIcon(last);
      last = h;
    }
  }

  public static Bitmap Swatch(Color c, int size) {       // a colour dot for the menu
    Bitmap bmp = new Bitmap(size, size);
    using (Graphics g = Graphics.FromImage(bmp)) {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.Clear(Color.Transparent);
      using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 1, 1, size - 3, size - 3);
      using (Pen p = new Pen(Color.FromArgb(90, 255, 255, 255), 1f)) g.DrawEllipse(p, 1, 1, size - 3, size - 3);
    }
    return bmp;
  }
}

// The notification-area icon itself, with its own fixed identity (a GUID). WinForms' NotifyIcon only
// has a number, and every tray icon hosted by powershell.exe gets number 1, so Windows mixed Mochi's
// icon (and its shown/hidden setting) up with other PowerShell-hosted tray apps.
public class MochiTrayIcon : NativeWindow {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct NotifyIconData {
    public int cbSize; public IntPtr hWnd; public int uID; public int uFlags; public int uCallbackMessage; public IntPtr hIcon;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
    public int dwState; public int dwStateMask;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
    public int uVersion;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
    public int dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
  }
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int msg, ref NotifyIconData d);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
  const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
  const int NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_GUID = 0x20, NIF_SHOWTIP = 0x80;
  const int WM_TRAY = 0x8000 + 77;
  static readonly int WM_TASKBARCREATED = RegisterWindowMessage("TaskbarCreated");
  Guid id; IntPtr icon = IntPtr.Zero; string tip = "Mochi RGB"; bool shown;
  public event EventHandler LeftClick, RightClick, DoubleClick;

  public MochiTrayIcon(Guid id) {
    this.id = id;
    CreateParams cp = new CreateParams();
    cp.Caption = "MochiRGB.TrayIcon";            // hidden top-level window: also hears "TaskbarCreated"
    CreateHandle(cp);
  }

  NotifyIconData Data(int flags) {
    NotifyIconData d = new NotifyIconData();
    d.cbSize = Marshal.SizeOf(typeof(NotifyIconData));
    d.hWnd = Handle; d.uFlags = flags | NIF_GUID; d.guidItem = id;
    d.uCallbackMessage = WM_TRAY; d.hIcon = icon; d.szTip = tip;
    return d;
  }

  public bool Show() {
    NotifyIconData d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
    NotifyIconData gone = Data(0);
    Shell_NotifyIcon(NIM_DELETE, ref gone);      // a copy left behind by a crashed run blocks NIM_ADD
    shown = Shell_NotifyIcon(NIM_ADD, ref d);
    d.uVersion = 4;                               // NOTIFYICON_VERSION_4: clean click messages
    Shell_NotifyIcon(NIM_SETVERSION, ref d);
    return shown;
  }

  public void Hide() {
    NotifyIconData d = Data(0);
    Shell_NotifyIcon(NIM_DELETE, ref d);
    shown = false;
  }

  public void SetIcon(IntPtr h) {
    icon = h;
    if (shown) { NotifyIconData d = Data(NIF_ICON); Shell_NotifyIcon(NIM_MODIFY, ref d); }
  }

  public void SetTip(string text) {
    tip = text.Length > 127 ? text.Substring(0, 127) : text;
    if (shown) { NotifyIconData d = Data(NIF_TIP | NIF_SHOWTIP); Shell_NotifyIcon(NIM_MODIFY, ref d); }
  }

  protected override void WndProc(ref Message m) {
    if (m.Msg == WM_TRAY) {
      int ev = (int)((long)m.LParam & 0xFFFF);
      if (ev == 0x400 || ev == 0x401) { if (LeftClick != null) LeftClick(this, EventArgs.Empty); }      // NIN_SELECT / NIN_KEYSELECT
      else if (ev == 0x7B) { if (RightClick != null) RightClick(this, EventArgs.Empty); }               // WM_CONTEXTMENU
      else if (ev == 0x203) { if (DoubleClick != null) DoubleClick(this, EventArgs.Empty); }            // WM_LBUTTONDBLCLK
    } else if (m.Msg == WM_TASKBARCREATED && shown) {
      Show();                                     // Explorer restarted: put the icon back
    }
    base.WndProc(ref m);
  }
}

// Tells the Mochi RGB service when the PC sleeps / wakes, the screens turn off / on, or the PC locks.
public class MochiSystemWatcher : NativeWindow {
  [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
  [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
  [StructLayout(LayoutKind.Sequential)] struct PowerSetting { public Guid Id; public int Length; public byte Data; }
  string url;

  public MochiSystemWatcher(string url) {
    this.url = url;
    CreateParams cp = new CreateParams();
    cp.Caption = "MochiRGB.SystemWatcher";          // hidden top-level window: receives power broadcasts
    CreateHandle(cp);
    Guid display = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");   // GUID_CONSOLE_DISPLAY_STATE
    RegisterPowerSettingNotification(Handle, ref display, 0);
    WTSRegisterSessionNotification(Handle, 0);
  }

  public static string Call(string url, string method, string json, int timeoutMs) {
    try {
      HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
      req.Method = method; req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.Proxy = null;
      req.Headers.Add("X-Mochi", "1");
      req.Headers.Add("X-Mochi-Client", "tray");
      if (method == "POST") {
        byte[] body = Encoding.UTF8.GetBytes(json ?? "{}");
        req.ContentType = "application/json";
        req.ContentLength = body.Length;
        using (System.IO.Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
      }
      using (WebResponse r = req.GetResponse())
      using (System.IO.StreamReader rd = new System.IO.StreamReader(r.GetResponseStream(), Encoding.UTF8))
        return rd.ReadToEnd();
    } catch { return null; }
  }

  void Send(string ev) { Call(url + "/api/action", "POST", "{\"do\":\"system\",\"event\":\"" + ev + "\"}", 1500); }

  protected override void WndProc(ref Message m) {
    if (m.Msg == 0x218) {                                    // WM_POWERBROADCAST
      int w = m.WParam.ToInt32();
      if (w == 4) Send("suspend");                             // PBT_APMSUSPEND
      else if (w == 0x12 || w == 7) Send("resume");            // PBT_APMRESUMEAUTOMATIC / RESUMESUSPEND
      else if (w == 0x8013 && m.LParam != IntPtr.Zero) {       // PBT_POWERSETTINGCHANGE: display state
        PowerSetting ps = (PowerSetting)Marshal.PtrToStructure(m.LParam, typeof(PowerSetting));
        if (ps.Data == 0) Send("display-off"); else if (ps.Data == 1) Send("display-on");
      }
    } else if (m.Msg == 0x2B1) {                             // WM_WTSSESSION_CHANGE
      int w = m.WParam.ToInt32();
      if (w == 7) Send("lock"); else if (w == 8) Send("unlock");
    }
    base.WndProc(ref m);
  }
}
'@

try { [void][MochiTrayNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) } catch {}
[void][MochiTrayNative]::SetCurrentProcessExplicitAppUserModelID('Mochi.MochiRGB')
[System.Windows.Forms.Application]::EnableVisualStyles()

# --- talking to the service ------------------------------------------------------------------
function Invoke-Mochi([string]$Path, $Body = $null) {
    $json = if ($null -ne $Body) { $Body | ConvertTo-Json -Compress -Depth 4 } else { $null }
    $text = [MochiSystemWatcher]::Call($Url + $Path, $(if ($null -ne $Body) { 'POST' } else { 'GET' }), $json, 2500)
    if ($text) { try { return $text | ConvertFrom-Json } catch { return $null } }
    return $null
}
function Open-MochiWindow {
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $window = Join-Path $Here 'MochiRGB.ps1'
    Start-Process -FilePath $powershell -WindowStyle Hidden -ArgumentList (
        '-NoProfile -ExecutionPolicy RemoteSigned -STA -WindowStyle Hidden -File "' + $window + '"')
}

$script:Q = $null           # last state from the service
$script:Look = ''           # what the icon currently shows

# --- the icon ----------------------------------------------------------------------------------
$TrayId = [Guid]'7d3f2a51-9c6e-4b8a-a1f0-5e2c8d4b6a19'     # Mochi RGB's own icon identity: never change it
$tray = New-Object MochiTrayIcon $TrayId
$iconSize = [Math]::Max(16, [MochiTrayNative]::SmallIcon())
[MochiIcon]::Apply($tray, [System.Drawing.Color]::FromArgb(255, 183, 197), $false, $iconSize)
$tray.SetTip('Mochi RGB · starting…')
[void]$tray.Show()

# Windows 11 puts a new app's icon in the hidden "^" overflow. You asked for an icon you can click, so
# the first time only, Mochi's icon is set to show on the taskbar. After that it's your choice
# (Settings > Personalization > Taskbar > Other system tray icons), and Mochi never touches it again.
function Set-TrayVisibleOnce {
    $marker = Join-Path $env:LOCALAPPDATA 'MochiRGB\tray-shown-once'
    if (Test-Path $marker) { return $true }
    $root = 'HKCU:\Control Panel\NotifyIconSettings'
    $id = '{' + $TrayId.ToString() + '}'
    $hit = Get-ChildItem $root -ErrorAction SilentlyContinue | Where-Object {
        $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
        "$($p.IconGuid)" -eq $id } | Select-Object -First 1     # -eq ignores letter case
    if (-not $hit) { return $false }            # Windows hasn't written it yet: ask again shortly
    Set-ItemProperty -Path $hit.PSPath -Name IsPromoted -Value 1 -Type DWord
    New-Item -ItemType Directory -Force (Split-Path $marker) | Out-Null
    Set-Content -Path $marker -Value (Get-Date -Format s)
    return $true
}
$script:ShownOnce = $false

function Update-Tray {
    if (-not $script:ShownOnce) { try { $script:ShownOnce = Set-TrayVisibleOnce } catch { $script:ShownOnce = $true } }
    $q = Invoke-Mochi '/api/quick'
    $script:Q = $q
    if (-not $q) {
        $look = 'down'
        if ($script:Look -ne $look) {
            [MochiIcon]::Apply($tray, [System.Drawing.Color]::Gray, $false, $iconSize)
            $tray.SetTip('Mochi RGB · not running (click to start)')
            $script:Look = $look
        }
        return
    }
    if ($q.settings -and $q.settings.tray -eq $false) { Stop-Tray; return }     # switched off in Settings
    $on = [bool]$q.power -and -not ($q.dark -and $q.dark.Count)
    $look = "$on|$($q.color)|$($q.effect)"
    if ($script:Look -ne $look) {
        [MochiIcon]::Apply($tray, [System.Drawing.ColorTranslator]::FromHtml($q.color), $on, $iconSize)
        $fx = ($q.effect -split ': ', 2)[-1]
        $text = if (-not $q.power) { 'Mochi RGB · lights off' } elseif (-not $on) { 'Mochi RGB · dark while the PC rests' } else { "Mochi RGB · $fx · $($q.color)" }
        $tray.SetTip($text)
        $script:Look = $look
    }
}

# --- the quick panel (click) -------------------------------------------------------------------
$script:Panel = $null
$script:Web = $null
$script:HiddenAt = [DateTime]::MinValue
$script:ShownAt = [DateTime]::MinValue

function New-Panel {
    Add-Type -Path (Join-Path $Here 'Microsoft.Web.WebView2.Core.dll')
    Add-Type -Path (Join-Path $Here 'Microsoft.Web.WebView2.WinForms.dll')
    $bg = [System.Drawing.Color]::FromArgb(17, 18, 26)
    $f = New-Object System.Windows.Forms.Form
    $f.FormBorderStyle = 'None'; $f.ShowInTaskbar = $false; $f.TopMost = $true
    $f.StartPosition = 'Manual'; $f.BackColor = $bg; $f.Text = 'Mochi RGB quick panel'
    $f.Add_HandleCreated({ [MochiTrayNative]::Round($this.Handle) })
    $w = New-Object Microsoft.Web.WebView2.WinForms.WebView2
    $w.Dock = 'Fill'; $w.DefaultBackgroundColor = $bg
    $props = New-Object Microsoft.Web.WebView2.WinForms.CoreWebView2CreationProperties
    $props.UserDataFolder = Join-Path $env:LOCALAPPDATA 'MochiRGB\tray-panel'
    $w.CreationProperties = $props
    $f.Controls.Add($w)
    $w.Add_CoreWebView2InitializationCompleted({
        param($s, $e)
        if (-not $e.IsSuccess) { return }
        $c = $script:Web.CoreWebView2
        $c.Settings.AreDevToolsEnabled = $false
        $c.Settings.IsStatusBarEnabled = $false
        $c.Settings.AreDefaultContextMenusEnabled = $false
        $c.Settings.IsZoomControlEnabled = $false
        $c.Add_WebMessageReceived({
            param($o, $a)
            $msg = $a.TryGetWebMessageAsString()
            if ($msg -eq 'close') { Hide-Panel }
            elseif ($msg -eq 'open-app') { Hide-Panel; Open-MochiWindow }
        })
        $c.Add_NewWindowRequested({ param($o, $a) $a.Handled = $true })
    })
    $f.Add_Deactivate({ Hide-Panel })
    $script:Panel = $f; $script:Web = $w
    $w.Source = [Uri]"$Url/quick.html"
}

function Show-Panel {
    if ((([DateTime]::Now) - $script:HiddenAt).TotalMilliseconds -lt 350) { return }   # this click just closed it
    if (-not $script:Panel) { New-Panel }
    $f = $script:Panel
    $scale = [MochiTrayNative]::SmallIcon() / 16.0
    $wPx = [int](372 * $scale); $hPx = [int](628 * $scale)
    $scr = [System.Windows.Forms.Screen]::FromPoint([System.Windows.Forms.Cursor]::Position)
    $wa = $scr.WorkingArea; $b = $scr.Bounds; $gap = [int](12 * $scale)
    $x = $wa.Right - $wPx - $gap; $y = $wa.Bottom - $hPx - $gap               # taskbar at the bottom (usual)
    if ($wa.Top -gt $b.Top) { $y = $wa.Top + $gap }                            # taskbar at the top
    if ($wa.Left -gt $b.Left) { $x = $wa.Left + $gap }                         # taskbar on the left
    $f.Bounds = New-Object System.Drawing.Rectangle $x, $y, $wPx, $hPx
    $f.Show(); $f.Activate()
    [void][MochiTrayNative]::SetForegroundWindow($f.Handle)
    $script:ShownAt = [DateTime]::Now
    if ($script:Web.CoreWebView2) { try { $script:Web.CoreWebView2.PostWebMessageAsString('shown') } catch {} }
}

function Hide-Panel {
    if ($script:Panel -and $script:Panel.Visible) {
        $script:Panel.Hide()
        $script:HiddenAt = [DateTime]::Now
    }
}

# --- the menu (right-click) ----------------------------------------------------------------------
$menu = New-Object System.Windows.Forms.ContextMenuStrip
$menu.Renderer = New-Object MochiMenuRenderer
$menu.ShowImageMargin = $true
$menu.Font = New-Object System.Drawing.Font('Segoe UI', 9.5)
$menu.Add_Opened({ [MochiTrayNative]::Round($menu.Handle) })

$Colors = [ordered]@{ 'Mochi pink' = '#FFB7C5'; 'Peach' = '#FFCBA4'; 'Butter' = '#FFF1A8'; 'Mint' = '#B5EAD7';
    'Sky' = '#A7D8F0'; 'Lilac' = '#C9B6E4'; 'Orchid' = '#E0BBE4'; 'Rose red' = '#FF4D6D'; 'Orange' = '#FF9F1C';
    'Teal' = '#2EC4B6'; 'Blue' = '#3A86FF'; 'Violet' = '#8338EC'; 'White' = '#FFFFFF' }

function Add-Item($parent, [string]$text, [scriptblock]$onClick, [bool]$checked = $false, $image = $null) {
    $it = New-Object System.Windows.Forms.ToolStripMenuItem $text
    $it.Checked = $checked
    if ($image) { $it.Image = $image }
    if ($onClick) { $it.Add_Click($onClick) }
    [void]$parent.Items.Add($it)
    return $it
}
function Add-Sub($parent, [string]$text) {
    $it = New-Object System.Windows.Forms.ToolStripMenuItem $text
    $it.DropDown.Renderer = $menu.Renderer
    $it.Add_DropDownOpened({ [MochiTrayNative]::Round($this.DropDown.Handle) })
    [void]$parent.Items.Add($it)
    return $it.DropDown
}
function Add-Line($parent) { [void]$parent.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator)) }
function Set-Look($body) { [void](Invoke-Mochi '/api/lighting' $body); $script:Look = ''; Update-Tray }

function Build-Menu {
    $menu.Items.Clear()
    $q = $script:Q
    $open = Add-Item $menu 'Open Mochi RGB' { Open-MochiWindow }
    $open.Font = New-Object System.Drawing.Font('Segoe UI', 9.5, [System.Drawing.FontStyle]::Bold)
    [void](Add-Item $menu 'Quick panel' { Show-Panel })
    Add-Line $menu
    if (-not $q) {
        [void](Add-Item $menu 'Start Mochi RGB' { Open-MochiWindow })
        Add-Line $menu
        [void](Add-Item $menu 'Close this icon' { Stop-Tray })
        return
    }
    [void](Add-Item $menu $(if ($q.power) { 'Lights on' } else { 'Lights off' }) {
        [void](Invoke-Mochi '/api/action' @{ do = 'toggle' }); $script:Look = ''; Update-Tray } ([bool]$q.power))

    # Effects: Mochi's own first, then each brand app's
    $fxMenu = Add-Sub $menu 'Effect'
    foreach ($g in $q.groups.PSObject.Properties) {
        $target = if ($g.Name -eq 'Mochi') { $fxMenu } else { $null }
        if (-not $target) {
            if (-not $script:BrandLine) { Add-Line $fxMenu; $script:BrandLine = $true }
            $target = Add-Sub $fxMenu $g.Name
        }
        foreach ($name in $g.Value) {
            $label = ($name -split ': ', 2)[-1]
            $it = Add-Item $target $label { Set-Look @{ effect = $this.Tag } } ($name -eq $q.effect)
            $it.Tag = $name
        }
    }
    $script:BrandLine = $false

    # Colours
    $colMenu = Add-Sub $menu 'Color'
    foreach ($c in $Colors.GetEnumerator()) {
        $img = [MochiIcon]::Swatch([System.Drawing.ColorTranslator]::FromHtml($c.Value), 16)
        $it = Add-Item $colMenu "$($c.Key)   $($c.Value)" { Set-Look @{ color = $this.Tag } } ($c.Value -eq $q.color) $img
        $it.Tag = $c.Value
    }
    Add-Line $colMenu
    [void](Add-Item $colMenu 'Any color…' { Show-Panel })

    # Brightness
    foreach ($pair in @(@('Desk brightness', 'brightness'), @('Case lights', 'case_brightness'))) {
        $sub = Add-Sub $menu $pair[0]
        $now = [int]$q.($pair[1])
        foreach ($v in 100, 75, 50, 25, 10) {
            $it = Add-Item $sub "$v%" { Set-Look @{ ($this.Tag[0]) = $this.Tag[1] } } ([Math]::Abs($now - $v) -lt 8)
            $it.Tag = @($pair[1], $v)
        }
    }

    # Cooler screen
    if ($q.kraken) {
        $scr = Add-Sub $menu 'Cooler screen'
        foreach ($d in $q.designs) {      # every design, each with the settings chosen for it in the window
            $it = Add-Item $scr $d.name { [void](Invoke-Mochi '/api/screen' @{ design = $this.Tag }) } ($q.screen.design -eq $d.id)
            $it.Tag = $d.id
        }
        Add-Line $scr
        [void](Add-Item $scr 'Next screen' { [void](Invoke-Mochi '/api/action' @{ do = 'next-screen' }) })
    }

    Add-Line $menu
    $set = Add-Sub $menu 'When the PC rests'
    $st = $q.settings
    foreach ($row in @(@('Lights off while the PC sleeps', 'sleep_lights_off'), @('Lights off while the screens are off', 'display_lights_off'),
                       @('Lights off while the PC is locked', 'lock_lights_off'))) {
        $it = Add-Item $set $row[0] { [void](Invoke-Mochi '/api/settings' @{ ($this.Tag) = (-not $this.Checked) }); Update-Tray } ([bool]$st.($row[1]))
        $it.Tag = $row[1]
    }
    $bat = Add-Item $menu 'Battery alerts' { [void](Invoke-Mochi '/api/settings' @{ battery_alerts = -not $this.Checked }) } ([bool]$st.battery_alerts)
    Add-Line $menu
    [void](Add-Item $menu 'Hide this icon' {
        $r = [System.Windows.Forms.MessageBox]::Show('Hide the Mochi RGB icon? Mochi RGB keeps running. Turn the icon back on in Mochi RGB > Settings.', 'Mochi RGB', 'OKCancel', 'Information')
        if ($r -eq 'OK') { [void](Invoke-Mochi '/api/settings' @{ tray = $false }); Stop-Tray } })
    [void](Add-Item $menu 'Quit Mochi RGB' {
        $r = [System.Windows.Forms.MessageBox]::Show("Quit Mochi RGB? Your lights keep their last colors, the GPU fans go back to automatic, and the cooler goes back to NZXT CAM until Mochi RGB starts again.", 'Mochi RGB', 'OKCancel', 'Question')
        if ($r -eq 'OK') { [void](Invoke-Mochi '/api/quit' @{}); Stop-Tray } })
}
$script:BrandLine = $false
$menu.Add_Opening({ Build-Menu })

$tray.Add_RightClick({
    Hide-Panel
    # The usual tray-menu rule: the icon's window goes to the front first, so clicking anywhere
    # else closes the menu.
    [void][MochiTrayNative]::SetForegroundWindow($tray.Handle)
    $menu.Show([System.Windows.Forms.Cursor]::Position, [System.Windows.Forms.ToolStripDropDownDirection]::AboveLeft)
})
$tray.Add_LeftClick({
    if (-not $script:Q) { Open-MochiWindow; return }       # not running: opening the window starts it
    if ($script:Panel -and $script:Panel.Visible) { Hide-Panel } else { Show-Panel }
})
$tray.Add_DoubleClick({ Hide-Panel; Open-MochiWindow })

# --- keep it current ----------------------------------------------------------------------------
$watcher = New-Object MochiSystemWatcher $Url
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({
    Update-Tray
    # The panel is kept for 3 minutes after it closes (opens instantly), then freed (saves ~80 MB).
    if ($script:Panel -and -not $script:Panel.Visible -and (([DateTime]::Now) - $script:HiddenAt).TotalSeconds -gt 180) {
        try { $script:Web.Dispose(); $script:Panel.Dispose() } catch {}
        $script:Panel = $null; $script:Web = $null
    }
})
function Stop-Tray {
    $timer.Stop()
    $tray.Hide()
    $tray.DestroyHandle()
    try { if ($script:Panel) { $script:Web.Dispose(); $script:Panel.Dispose() } } catch {}
    [System.Windows.Forms.Application]::Exit()
}
Update-Tray
$timer.Start()
[System.Windows.Forms.Application]::Run()
$mutex.ReleaseMutex()
