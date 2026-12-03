// The Mochi RGB tray icon (app\MochiTray.ps1), now inside MochiRGB.exe itself.
//   Click        the quick panel (ui\quick.html: colors, effects, brightness, power)
//   Right-click  the full menu (effects, colors, brightness, cooler screen, settings, quit)
//   Double-click the Mochi RGB window
// The icon's ring shows your current color (grey while the lights are off). The system watcher tells the lights
// when Windows sleeps / wakes, the screens turn off / on, or the PC locks (POST /api/action {do: "system"}), even
// while the icon is hidden. Everything goes through the local API, so each part's own checks apply.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Mochi
{
    // Dark menu, in Mochi RGB's colours.
    class MochiMenuColors : ProfessionalColorTable
    {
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

    class MochiMenuRenderer : ToolStripProfessionalRenderer
    {
        public MochiMenuRenderer() : base(new MochiMenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(234, 236, 244) : Color.FromArgb(118, 122, 140);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Color.FromArgb(190, 194, 210); base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics; RectangleF r = e.ImageRectangle;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(Color.FromArgb(255, 183, 197), Math.Max(1.6f, r.Width / 8f)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new[] {
                    new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.54f),
                    new PointF(r.Left + r.Width * 0.43f, r.Top + r.Height * 0.74f),
                    new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f) });
            }
        }
    }

    /// <summary>The tray picture: Mochi inside a ring in your colour (grey when the lights are off).</summary>
    public static class MochiIcon
    {
        /// <summary>Very dark colours would vanish on the taskbar: same hue, brighter.</summary>
        public static Color Visible(Color c)
        {
            int m = Math.Max(c.R, Math.Max(c.G, c.B));
            if (m == 0) return Color.FromArgb(150, 154, 168);
            if (m >= 200) return c;
            double k = 200.0 / m;
            return Color.FromArgb(Math.Min(255, (int)(c.R * k)), Math.Min(255, (int)(c.G * k)), Math.Min(255, (int)(c.B * k)));
        }

        public static Bitmap Draw(Color ring, bool on, int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size, pw = Math.Max(1.5f, s * 0.1f), inset = pw / 2f + s * 0.015f;
                Color rc = on ? Visible(ring) : Color.FromArgb(128, 132, 146);
                using (var p = new Pen(rc, pw)) g.DrawEllipse(p, inset, inset, s - 2 * inset, s - 2 * inset);
                float l = s * 0.23f, r = s * 0.77f, top = s * 0.29f, bot = s * 0.73f, mid = s * 0.5f;
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(l, bot - s * 0.05f, l, top + s * 0.03f, s * 0.34f, top, mid, top);
                    path.AddBezier(mid, top, s * 0.66f, top, r, top + s * 0.03f, r, bot - s * 0.05f);
                    path.AddBezier(r, bot - s * 0.05f, r, bot + s * 0.01f, s * 0.64f, bot, mid, bot);
                    path.AddBezier(mid, bot, s * 0.36f, bot, l, bot + s * 0.01f, l, bot - s * 0.05f);
                    path.CloseFigure();
                    using (var b = new SolidBrush(on ? Color.FromArgb(255, 240, 245) : Color.FromArgb(196, 199, 210))) g.FillPath(b, path);
                }
                if (size >= 18)
                {
                    float ew = Math.Max(1.6f, s * 0.07f), eh = Math.Max(2f, s * 0.09f), ey = s * 0.50f;
                    using (var eye = new SolidBrush(Color.FromArgb(58, 34, 48)))
                    {
                        g.FillEllipse(eye, s * 0.39f - ew / 2, ey - eh / 2, ew, eh);
                        g.FillEllipse(eye, s * 0.61f - ew / 2, ey - eh / 2, ew, eh);
                    }
                    if (on && size >= 24)
                        using (var cheek = new SolidBrush(Color.FromArgb(150, 255, 143, 168)))
                        {
                            g.FillEllipse(cheek, s * 0.29f, s * 0.57f, s * 0.08f, s * 0.045f);
                            g.FillEllipse(cheek, s * 0.63f, s * 0.57f, s * 0.08f, s * 0.045f);
                        }
                }
            }
            return bmp;
        }

        public static Bitmap Swatch(Color c, int size)      // a colour dot for the menu
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(c)) g.FillEllipse(b, 1, 1, size - 3, size - 3);
                using (var p = new Pen(Color.FromArgb(90, 255, 255, 255), 1f)) g.DrawEllipse(p, 1, 1, size - 3, size - 3);
            }
            return bmp;
        }
    }

    /// <summary>The notification-area icon itself, with its own fixed identity (a GUID). Windows ties a GUID to the
    /// program's path, so if it's refused (Mochi moved) the icon is added by number instead.</summary>
    class TrayIcon : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NotifyIconData
        {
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
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
        const int NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_GUID = 0x20, NIF_SHOWTIP = 0x80;
        const int WM_TRAY = 0x8000 + 77;
        static readonly int WM_TASKBARCREATED = RegisterWindowMessage("TaskbarCreated");
        readonly Guid id; IntPtr icon = IntPtr.Zero; string tip = "Mochi RGB"; bool useGuid = true;
        public bool Shown;
        public event EventHandler LeftClick, RightClick, DoubleClick;

        public TrayIcon(Guid id)
        {
            this.id = id;
            CreateHandle(new CreateParams { Caption = "MochiRGB.TrayIcon" });   // hidden top-level window: also hears "TaskbarCreated"
        }

        NotifyIconData Data(int flags)
        {
            var d = new NotifyIconData();
            d.cbSize = Marshal.SizeOf(typeof(NotifyIconData));
            d.hWnd = Handle; d.uID = 1; d.uFlags = flags | (useGuid ? NIF_GUID : 0); d.guidItem = useGuid ? id : Guid.Empty;
            d.uCallbackMessage = WM_TRAY; d.hIcon = icon; d.szTip = tip;
            return d;
        }

        public bool Show()
        {
            var gone = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref gone);      // a copy left behind by a crashed run blocks NIM_ADD
            var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
            Shown = Shell_NotifyIcon(NIM_ADD, ref d);
            if (!Shown && useGuid)
            {
                useGuid = false;
                d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
                Shown = Shell_NotifyIcon(NIM_ADD, ref d);
            }
            d.uVersion = 4;                               // NOTIFYICON_VERSION_4: clean click messages
            Shell_NotifyIcon(NIM_SETVERSION, ref d);
            return Shown;
        }

        public void Hide() { var d = Data(0); Shell_NotifyIcon(NIM_DELETE, ref d); Shown = false; }

        public bool ByGuid { get { return useGuid; } }

        public void SetIcon(Bitmap bmp)
        {
            var h = bmp.GetHicon();
            var old = icon;
            icon = h;
            if (Shown) { var d = Data(NIF_ICON); Shell_NotifyIcon(NIM_MODIFY, ref d); }
            if (old != IntPtr.Zero) DestroyIcon(old);
        }

        /// <summary>The icon last shown: Windows notifications ("notify" service) come from it.</summary>
        public static TrayIcon Current;

        /// <summary>A normal Windows notification from Mochi RGB (shown as a toast on Windows 10/11).</summary>
        public void Notify(string title, string text)
        {
            if (!Shown) return;
            var d = Data(0x10);                            // NIF_INFO
            d.szInfoTitle = title.Length > 63 ? title.Substring(0, 63) : title;
            d.szInfo = text.Length > 255 ? text.Substring(0, 255) : text;
            d.dwInfoFlags = 0x20;                          // NIIF_LARGE_ICON: the Mochi icon
            Shell_NotifyIcon(NIM_MODIFY, ref d);
        }

        public void SetTip(string text)
        {
            tip = text.Length > 127 ? text.Substring(0, 127) : text;
            if (Shown) { var d = Data(NIF_TIP | NIF_SHOWTIP); Shell_NotifyIcon(NIM_MODIFY, ref d); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_TRAY)
            {
                int ev = (int)((long)m.LParam & 0xFFFF);
                if (ev == 0x400 || ev == 0x401) { if (LeftClick != null) LeftClick(this, EventArgs.Empty); }      // NIN_SELECT / NIN_KEYSELECT
                else if (ev == 0x7B) { if (RightClick != null) RightClick(this, EventArgs.Empty); }               // WM_CONTEXTMENU
                else if (ev == 0x203) { if (DoubleClick != null) DoubleClick(this, EventArgs.Empty); }            // WM_LBUTTONDBLCLK
            }
            else if (m.Msg == WM_TASKBARCREATED && Shown) Show();                                                 // Explorer restarted
            base.WndProc(ref m);
        }

        public void Destroy() { Hide(); if (icon != IntPtr.Zero) DestroyIcon(icon); icon = IntPtr.Zero; DestroyHandle(); }
    }

    /// <summary>Tells the lights when the PC sleeps / wakes, the screens turn off / on, or the PC locks.</summary>
    class SystemWatcher : NativeWindow
    {
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [StructLayout(LayoutKind.Sequential)] struct PowerSetting { public Guid Id; public int Length; public byte Data; }

        public SystemWatcher()
        {
            CreateHandle(new CreateParams { Caption = "MochiRGB.SystemWatcher" });     // hidden top-level window: power broadcasts
            var display = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");             // GUID_CONSOLE_DISPLAY_STATE
            RegisterPowerSettingNotification(Handle, ref display, 0);
            WTSRegisterSessionNotification(Handle, 0);
        }

        /// <summary>The window message -> the event the lights hear ("suspend", "display-off", "lock"...), or null.</summary>
        public static string Event(int msg, int wparam, int displayState)
        {
            if (msg == 0x218)                                         // WM_POWERBROADCAST
            {
                if (wparam == 4) return "suspend";                    // PBT_APMSUSPEND
                if (wparam == 0x12 || wparam == 7) return "resume";   // PBT_APMRESUMEAUTOMATIC / RESUMESUSPEND
                if (wparam == 0x8013) return displayState == 0 ? "display-off" : displayState == 1 ? "display-on" : null;
            }
            else if (msg == 0x2B1)                                    // WM_WTSSESSION_CHANGE
                return wparam == 7 ? "lock" : wparam == 8 ? "unlock" : null;
            return null;
        }

        protected override void WndProc(ref Message m)
        {
            int state = -1;
            if (m.Msg == 0x218 && m.WParam.ToInt32() == 0x8013 && m.LParam != IntPtr.Zero)
                state = ((PowerSetting)Marshal.PtrToStructure(m.LParam, typeof(PowerSetting))).Data;
            var ev = Event(m.Msg, m.WParam.ToInt32(), state);
            if (ev != null) ThreadPool.QueueUserWorkItem(_ => Tray.Call("/api/action", new Dictionary<string, object> { { "do", "system" }, { "action", "system" }, { "event", ev } }, 1500));
            base.WndProc(ref m);
        }
    }

    public static class Tray
    {
        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

        // Mochi RGB's own (native) icon identity: never change it. (The Python tray's GUID belongs to powershell.exe.)
        static readonly Guid TrayId = new Guid("3b8e5c2a-7f41-4d6e-9a0b-6c2d1e8f4a73");
        static readonly string[][] Colors = {
            new[] { "Mochi pink", "#FFB7C5" }, new[] { "Peach", "#FFCBA4" }, new[] { "Butter", "#FFF1A8" }, new[] { "Mint", "#B5EAD7" },
            new[] { "Sky", "#A7D8F0" }, new[] { "Lilac", "#C9B6E4" }, new[] { "Orchid", "#E0BBE4" }, new[] { "Rose red", "#FF4D6D" },
            new[] { "Orange", "#FF9F1C" }, new[] { "Teal", "#2EC4B6" }, new[] { "Blue", "#3A86FF" }, new[] { "Violet", "#8338EC" },
            new[] { "White", "#FFFFFF" } };

        static TrayIcon icon;
        static SystemWatcher watcher;
        static ContextMenuStrip menu;
        static System.Windows.Forms.Timer timer;
        static int iconSize = 16;
        static Dictionary<string, object> Q;       // last /api/quick
        static string look = "";
        static bool shownOnce, polling;
        static Form panel;
        static Microsoft.Web.WebView2.WinForms.WebView2 panelWeb;
        static DateTime hiddenAt = DateTime.MinValue;

        public static bool Shown { get { return icon != null && icon.Shown; } }

        static void Round(IntPtr h)            // Windows 11 rounded corners + dark frame
        {
            int v = 2; try { DwmSetWindowAttribute(h, 33, ref v, 4); } catch (Exception) { }
            int d = 1; try { DwmSetWindowAttribute(h, 20, ref d, 4); } catch (Exception) { }
        }

        static int SmallIcon() { try { return GetSystemMetricsForDpi(49, GetDpiForSystem()); } catch (Exception) { return 16; } }   // SM_CXSMICON

        // ------------------------------------------------------------------------------ talking to the app
        /// <summary>GET (body null) or POST the local API, like the tray always did; null if it didn't answer.</summary>
        public static Dictionary<string, object> Call(string path, Dictionary<string, object> body, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://localhost:" + App.Port + path);
                req.Method = body == null ? "GET" : "POST"; req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.Proxy = null;
                req.Headers["X-Mochi"] = "1"; req.Headers["X-Mochi-Client"] = "tray"; req.UserAgent = "MochiRGB tray";
                if (body != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(Store.Json.Serialize(body));
                    req.ContentType = "application/json"; req.ContentLength = bytes.Length;
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                using (var r = req.GetResponse())
                using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return Store.Json.DeserializeObject(rd.ReadToEnd()) as Dictionary<string, object> ?? new Dictionary<string, object>();
            }
            catch (Exception) { return null; }
        }

        /// <summary>An action the API's /api/action understands (the UI's {do} and Core's {action} both given).</summary>
        static Dictionary<string, object> Act(string what) { return new Dictionary<string, object> { { "do", what }, { "action", what } }; }

        static void Send(string path, Dictionary<string, object> body)
        {
            ThreadPool.QueueUserWorkItem(_ => { Call(path, body, 2500); look = ""; Refresh(); });
        }

        // ------------------------------------------------------------------------------ life
        public static void Start()
        {
            watcher = new SystemWatcher();
            iconSize = Math.Max(16, SmallIcon());
            menu = new ContextMenuStrip { Renderer = new MochiMenuRenderer(), ShowImageMargin = true, Font = new Font("Segoe UI", 9.5f) };
            menu.Opened += (s, e) => Round(menu.Handle);
            menu.Opening += (s, e) => Build();
            timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += (s, e) => Tick();
            if (ShellModule.Setting("tray")) Show();
        }

        public static void Show()
        {
            if (icon != null && icon.Shown) return;
            if (icon == null)
            {
                icon = new TrayIcon(TrayId);
                TrayIcon.Current = icon;
                icon.RightClick += (s, e) =>
                {
                    HidePanel();
                    // The usual tray-menu rule: the icon's window goes to the front first, so clicking elsewhere closes the menu.
                    MainWindow.SetForegroundWindow(icon.Handle);
                    menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft);
                };
                icon.LeftClick += (s, e) =>
                {
                    if (Q == null) { MainWindow.Open(); return; }       // nothing to show quickly: open the window
                    if (panel != null && panel.Visible) HidePanel(); else ShowPanel();
                };
                icon.DoubleClick += (s, e) => { HidePanel(); MainWindow.Open(); };
            }
            using (var bmp = MochiIcon.Draw(Color.FromArgb(255, 183, 197), false, iconSize)) icon.SetIcon(bmp);
            icon.SetTip("Mochi RGB · starting…");
            look = "";
            if (!icon.Show()) App.Log("tray: Windows didn't accept the icon");
            if (timer != null) timer.Start();
            Refresh();
        }

        /// <summary>Hide the icon (switched off in Settings or "Hide this icon"); Mochi RGB keeps running.</summary>
        public static void Hide()
        {
            if (timer != null) timer.Stop();
            HidePanel();
            if (icon != null) icon.Hide();
            FreePanel();
        }

        public static void Stop()
        {
            if (timer != null) timer.Stop();
            if (icon != null) { icon.Destroy(); icon = null; }
            FreePanel();
            if (watcher != null) { watcher.DestroyHandle(); watcher = null; }
        }

        static void Tick()
        {
            Refresh();
            // The panel is kept for 3 minutes after it closes (opens instantly), then freed (saves ~80 MB).
            if (panel != null && !panel.Visible && (DateTime.Now - hiddenAt).TotalSeconds > 180) FreePanel();
        }

        static void Refresh()
        {
            if (polling) return;
            polling = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> q = null;
                try
                {
                    if (!shownOnce) { try { shownOnce = ShowOnce(); } catch (Exception) { shownOnce = true; } }
                    q = Call("/api/quick", null, 2500);
                }
                finally { polling = false; }
                App.OnUi(() => Apply(q));
            });
        }

        /// <summary>The colour, on/off and effect -> what the icon shows and its tooltip.</summary>
        public static string[] Look(Dictionary<string, object> q)
        {
            if (q == null) return new[] { "down", "Mochi RGB · not responding" };
            bool power = J.Bool(q.ContainsKey("power") ? q["power"] : null, true);
            bool on = power && J.List(q.ContainsKey("dark") ? q["dark"] : null).Count == 0;
            var color = q.ContainsKey("color") ? Convert.ToString(q["color"]) : "#FFB7C5";
            var effect = q.ContainsKey("effect") ? Convert.ToString(q["effect"]) : "";
            var fx = effect.Split(new[] { ": " }, 2, StringSplitOptions.None).Last();
            var text = !power ? "Mochi RGB · lights off" : !on ? "Mochi RGB · dark while the PC rests" : "Mochi RGB · " + fx + " · " + color;
            return new[] { on + "|" + color + "|" + effect, text };
        }

        static void Apply(Dictionary<string, object> q)
        {
            Q = q;
            if (icon == null || !icon.Shown) return;
            var l = Look(q);
            if (l[0] == look) return;
            Color ring = Color.Gray; bool on = false;
            if (q != null)
            {
                on = l[0].StartsWith("True");
                try { ring = ColorTranslator.FromHtml(Convert.ToString(q["color"])); } catch (Exception) { ring = Color.FromArgb(255, 183, 197); }
            }
            using (var bmp = MochiIcon.Draw(ring, on, iconSize)) icon.SetIcon(bmp);
            icon.SetTip(l[1]);
            look = l[0];
        }

        // Windows 11 puts a new app's icon in the hidden "^" overflow. You asked for an icon you can click, so the
        // first time only, Mochi's icon is set to show on the taskbar. After that it's your choice (Settings >
        // Personalization > Taskbar > Other system tray icons), and Mochi never touches it again.
        static bool ShowOnce()
        {
            var marker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MochiRGB", "native-tray-shown-once");
            if (File.Exists(marker)) return true;
            var id = "{" + TrayId + "}";
            var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
            {
                if (root == null) return false;
                foreach (var name in root.GetSubKeyNames())
                    using (var k = root.OpenSubKey(name, true))
                    {
                        if (k == null) continue;
                        var guid = Convert.ToString(k.GetValue("IconGuid"));
                        var path = Convert.ToString(k.GetValue("ExecutablePath"));
                        bool mine = icon != null && icon.ByGuid ? string.Equals(guid, id, StringComparison.OrdinalIgnoreCase)
                                                                : string.Equals(path, exe, StringComparison.OrdinalIgnoreCase);
                        if (!mine) continue;
                        k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                        Directory.CreateDirectory(Path.GetDirectoryName(marker));
                        File.WriteAllText(marker, DateTime.Now.ToString("s"));
                        return true;
                    }
            }
            return false;          // Windows hasn't written it yet: ask again shortly
        }

        // ------------------------------------------------------------------------------ quick panel (click)
        static void NewPanel()
        {
            var bg = Color.FromArgb(17, 18, 26);
            var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, StartPosition = FormStartPosition.Manual,
                               BackColor = bg, Text = "Mochi RGB quick panel" };
            f.HandleCreated += (s, e) => Round(f.Handle);
            var w = MainWindow.NewWebView("tray-panel", bg);
            f.Controls.Add(w);
            w.CoreWebView2InitializationCompleted += (s, e) =>
            {
                if (!e.IsSuccess) return;
                var c = w.CoreWebView2;
                c.Settings.AreDevToolsEnabled = false;
                c.Settings.IsStatusBarEnabled = false;
                c.Settings.AreDefaultContextMenusEnabled = false;
                c.Settings.IsZoomControlEnabled = false;
                c.WebMessageReceived += (o, a) =>
                {
                    var msg = a.TryGetWebMessageAsString();
                    if (msg == "close") HidePanel();
                    else if (msg == "open-app") { HidePanel(); MainWindow.Open(); }
                };
                c.NewWindowRequested += (o, a) => a.Handled = true;
                c.NavigationStarting += (o, a) => { if (!MainWindow.Inside(a.Uri)) a.Cancel = true; };
            };
            f.Deactivate += (s, e) => HidePanel();
            panel = f; panelWeb = w;
            w.Source = new Uri(MainWindow.Url + "quick.html");
        }

        static void ShowPanel()
        {
            if ((DateTime.Now - hiddenAt).TotalMilliseconds < 350) return;     // this click just closed it
            if (panel == null) NewPanel();
            double scale = SmallIcon() / 16.0;
            int wPx = (int)(372 * scale), hPx = (int)(628 * scale), gap = (int)(12 * scale);
            var scr = Screen.FromPoint(Cursor.Position);
            Rectangle wa = scr.WorkingArea, b = scr.Bounds;
            int x = wa.Right - wPx - gap, y = wa.Bottom - hPx - gap;           // taskbar at the bottom (usual)
            if (wa.Top > b.Top) y = wa.Top + gap;                               // taskbar at the top
            if (wa.Left > b.Left) x = wa.Left + gap;                            // taskbar on the left
            panel.Bounds = new Rectangle(x, y, wPx, hPx);
            panel.Show(); panel.Activate();
            MainWindow.SetForegroundWindow(panel.Handle);
            if (panelWeb.CoreWebView2 != null) try { panelWeb.CoreWebView2.PostWebMessageAsString("shown"); } catch (Exception) { }
        }

        static void HidePanel()
        {
            if (panel != null && panel.Visible) { panel.Hide(); hiddenAt = DateTime.Now; }
        }

        static void FreePanel()
        {
            try { if (panel != null) { panelWeb.Dispose(); panel.Dispose(); } } catch (Exception) { }
            panel = null; panelWeb = null;
        }

        // ------------------------------------------------------------------------------ menu (right-click)
        static ToolStripMenuItem Item(ToolStripItemCollection parent, string text, Action click, bool check = false, Image image = null)
        {
            var it = new ToolStripMenuItem(text) { Checked = check, Image = image };
            if (click != null) it.Click += (s, e) => click();
            parent.Add(it);
            return it;
        }

        static ToolStripItemCollection Sub(ToolStripItemCollection parent, string text)
        {
            var it = new ToolStripMenuItem(text);
            it.DropDown.Renderer = menu.Renderer;
            it.DropDownOpened += (s, e) => Round(it.DropDown.Handle);
            parent.Add(it);
            return it.DropDown.Items;
        }

        static void Line(ToolStripItemCollection parent) { parent.Add(new ToolStripSeparator()); }
        static void SetLook(string key, object value) { Send("/api/lighting", new Dictionary<string, object> { { key, value } }); }
        static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }

        static void Build()
        {
            menu.Items.Clear();
            var items = menu.Items;
            var q = Q;
            Item(items, "Open Mochi RGB", MainWindow.Open).Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            Item(items, "Quick panel", ShowPanel);
            Line(items);
            if (q == null)
            {
                Item(items, "Hide this icon", HideAsked);
                Item(items, "Quit Mochi RGB", QuitAsked);
                return;
            }
            bool power = J.Bool(Get(q, "power"), true);
            Item(items, power ? "Lights on" : "Lights off", () => Send("/api/action", Act("toggle")), power);

            // Effects: Mochi's own first, then each brand app's
            var fx = Sub(items, "Effect");
            bool brandLine = false;
            var current = Convert.ToString(Get(q, "effect"));
            foreach (var g in J.Obj(Get(q, "groups")))
            {
                var target = fx;
                if (g.Key != "Mochi")
                {
                    if (!brandLine) { Line(fx); brandLine = true; }
                    target = Sub(fx, g.Key);
                }
                foreach (var n in J.List(g.Value))
                {
                    var name = Convert.ToString(n);
                    Item(target, name.Split(new[] { ": " }, 2, StringSplitOptions.None).Last(), () => SetLook("effect", name), name == current);
                }
            }

            // Colours
            var col = Sub(items, "Color");
            var color = Convert.ToString(Get(q, "color"));
            foreach (var c in Colors)
            {
                var hex = c[1];
                Item(col, c[0] + "   " + hex, () => SetLook("color", hex), string.Equals(hex, color, StringComparison.OrdinalIgnoreCase),
                     MochiIcon.Swatch(ColorTranslator.FromHtml(hex), 16));
            }
            Line(col);
            Item(col, "Any color…", ShowPanel);

            // Brightness
            foreach (var pair in new[] { new[] { "Desk brightness", "brightness" }, new[] { "Case lights", "case_brightness" } })
            {
                var sub = Sub(items, pair[0]);
                var key = pair[1];
                int now = J.Int(Get(q, key));
                foreach (var v in new[] { 100, 75, 50, 25, 10 })
                {
                    int value = v;
                    Item(sub, v + "%", () => SetLook(key, value), Math.Abs(now - v) < 8);
                }
            }

            // Cooler screen
            if (J.Bool(Get(q, "kraken")))
            {
                var scr = Sub(items, "Cooler screen");
                var showing = Convert.ToString(Get(J.Obj(Get(q, "screen")), "design"));
                foreach (var d in J.List(Get(q, "designs")).Select(J.Obj))      // every design, each with the settings chosen for it
                {
                    var did = Convert.ToString(Get(d, "id"));
                    Item(scr, Convert.ToString(Get(d, "name")), () => Send("/api/screen", new Dictionary<string, object> { { "design", did } }), showing == did);
                }
                Line(scr);
                Item(scr, "Next screen", () => Send("/api/action", Act("next-screen")));
            }

            Line(items);
            var rest = Sub(items, "When the PC rests");
            var st = J.Obj(Get(q, "settings"));
            foreach (var row in new[] { new[] { "Lights off while the PC sleeps", "sleep_lights_off" }, new[] { "Lights off while the screens are off", "display_lights_off" },
                                        new[] { "Lights off while the PC is locked", "lock_lights_off" } })
            {
                var key = row[1];
                bool on = J.Bool(Get(st, key));
                Item(rest, row[0], () => Send("/api/settings", new Dictionary<string, object> { { key, !on } }), on);
            }
            bool alerts = J.Bool(Get(st, "battery_alerts"));
            Item(items, "Battery alerts", () => Send("/api/settings", new Dictionary<string, object> { { "battery_alerts", !alerts } }), alerts);
            Line(items);
            Item(items, "Hide this icon", HideAsked);
            Item(items, "Quit Mochi RGB", QuitAsked);
        }

        static void HideAsked()
        {
            if (MessageBox.Show("Hide the Mochi RGB icon? Mochi RGB keeps running. Turn the icon back on in Mochi RGB > Settings.", "Mochi RGB",
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            Send("/api/settings", new Dictionary<string, object> { { "tray", false } });
            Hide();
        }

        static void QuitAsked()
        {
            if (MessageBox.Show("Quit Mochi RGB? Your lights keep their last colors, the GPU fans go back to automatic, and the cooler goes back to NZXT CAM until Mochi RGB starts again.",
                                "Mochi RGB", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                App.Quit("by the tray menu");
        }

        [SelfTest]
        public static void TrayChecks()
        {
            var dark = MochiIcon.Visible(Color.FromArgb(0, 20, 10));
            Check.That(Math.Max(dark.R, Math.Max(dark.G, dark.B)) == 200 && dark.R == 0 && MochiIcon.Visible(Color.Black).R == 150,
                       "Tray: very dark colours are brightened, same hue");
            using (var b = MochiIcon.Draw(Color.Red, true, 32))
                Check.That(b.GetPixel(16, 2).R > 200 && b.GetPixel(16, 2).A > 0 && b.GetPixel(0, 0).A == 0, "Tray: the ring shows the colour");
            var q = new Dictionary<string, object> { { "power", true }, { "dark", new List<object>() }, { "color", "#3A86FF" }, { "effect", "Razer: Spectrum" } };
            Check.That(Look(q)[1] == "Mochi RGB · Spectrum · #3A86FF", "Tray: tooltip names the effect and colour");
            q["dark"] = new List<object> { "lock" };
            Check.That(Look(q)[1] == "Mochi RGB · dark while the PC rests" && Look(null)[0] == "down", "Tray: dark while resting, down when not answering");
            Check.That(SystemWatcher.Event(0x218, 4, -1) == "suspend" && SystemWatcher.Event(0x218, 0x8013, 0) == "display-off"
                       && SystemWatcher.Event(0x2B1, 8, -1) == "unlock" && SystemWatcher.Event(0x218, 0x8013, 2) == null,
                       "Tray: sleep, screen and lock messages become the lights' events");
        }
    }
}
