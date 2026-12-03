// The Mochi RGB window (app\MochiRGB.ps1): its own window, icon and taskbar entry, showing the local UI with the
// Microsoft Edge WebView2 engine (Microsoft.Web.WebView2.*.dll + WebView2Loader.dll next to MochiRGB.exe). One
// window only: opening it again brings it forward. Closing it leaves Mochi RGB running (tray); "Quit Mochi RGB" in
// Settings quits the app and closes the window. Links outside Mochi open in the normal web browser.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Mochi
{
    public class MainWindow : Form
    {
        [DllImport("shell32.dll")] static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

        static MainWindow current;
        public static readonly Color Background = Color.FromArgb(13, 13, 20);
        readonly Label status;
        readonly WebView2 web;

        public static string Url { get { return "http://localhost:" + App.Port + "/"; } }

        /// <summary>Process-wide, before any window exists: sharp on every screen, and its own taskbar group.</summary>
        public static void Prepare()
        {
            try { SetProcessDpiAwarenessContext((IntPtr)(-4)); } catch (Exception) { }
            try { SetCurrentProcessExplicitAppUserModelID("Mochi.MochiRGB"); } catch (Exception) { }
        }

        public static Icon AppIcon()
        {
            foreach (var p in new[] { Path.Combine(App.Here, "assets", "mochi.ico"), Path.Combine(App.Here, "mochi.ico") })
                if (File.Exists(p)) try { return new Icon(p); } catch (Exception) { }
            return null;
        }

        /// <summary>Open the window, or bring the open one forward (from any thread).</summary>
        public static void Open()
        {
            App.OnUi(() =>
            {
                if (current == null || current.IsDisposed) { current = new MainWindow(); current.Show(); }
                if (current.WindowState == FormWindowState.Minimized) current.WindowState = FormWindowState.Normal;
                current.Activate();
                SetForegroundWindow(current.Handle);
            });
        }

        public static void CloseAll() { if (current != null && !current.IsDisposed) current.Dispose(); }

        /// <summary>The page belongs to this Mochi (anything else opens in the web browser).</summary>
        public static bool Inside(string uri)
        {
            return uri.StartsWith(Url, StringComparison.OrdinalIgnoreCase) || uri.StartsWith("http://127.0.0.1:" + App.Port + "/", StringComparison.OrdinalIgnoreCase)
                   || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase);
        }

        public static void Browse(string uri)
        {
            // Only web addresses go to the browser: never a file, program or other protocol a page might ask for.
            if (uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch (Exception) { }
        }

        public static WebView2 NewWebView(string profile, Color bg)
        {
            return new WebView2
            {
                Dock = DockStyle.Fill, DefaultBackgroundColor = bg,
                CreationProperties = new CoreWebView2CreationProperties
                {
                    UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MochiRGB", profile),
                },
            };
        }

        MainWindow()
        {
            Text = "Mochi RGB";
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Background;
            var area = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(1380, area.Width - 40), Math.Min(900, area.Height - 40));
            MinimumSize = new Size(900, 600);
            Icon = AppIcon() ?? Icon;
            status = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(200, 204, 217),
                Font = new Font("Segoe UI", 12), Text = "Opening Mochi RGB…",
            };
            web = NewWebView("app-window", Background);
            web.Visible = false;
            Controls.Add(web);
            Controls.Add(status);
            web.CoreWebView2InitializationCompleted += Ready;
            Shown += (s, e) =>
            {
                try { web.Source = new Uri(Url); }
                catch (Exception x) { status.Text = "Mochi RGB couldn't open its window:\n" + x.Message; }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch (Exception) { }      // dark title bar
            // Windows 11: the title bar and border in the app's own colour, solid (no see-through backdrop).
            int bgr = Background.R | Background.G << 8 | Background.B << 16, none = 1;
            try { DwmSetWindowAttribute(Handle, 35, ref bgr, 4); DwmSetWindowAttribute(Handle, 34, ref bgr, 4); DwmSetWindowAttribute(Handle, 38, ref none, 4); }
            catch (Exception) { }
        }

        void Ready(object sender, CoreWebView2InitializationCompletedEventArgs e)
        {
            if (!e.IsSuccess)
            {
                status.Text = "Mochi RGB couldn't open its window:\n" + (e.InitializationException != null ? e.InitializationException.Message : "")
                              + "\nMicrosoft Edge WebView2 Runtime is required.";
                return;
            }
            var c = web.CoreWebView2;
            c.Settings.IsStatusBarEnabled = false;
            c.Settings.AreDevToolsEnabled = false;
            c.Settings.IsPasswordAutosaveEnabled = false;
            c.Settings.IsGeneralAutofillEnabled = false;
            // Anything outside Mochi opens in the normal web browser, never inside the app.
            c.NewWindowRequested += (o, a) => { a.Handled = true; Browse(a.Uri); };
            c.NavigationStarting += (o, a) => { if (!Inside(a.Uri)) { a.Cancel = true; Browse(a.Uri); } };
            c.NavigationCompleted += (o, a) =>
            {
                if (a.IsSuccess) { web.Visible = true; status.Visible = false; }
                else status.Text = "Mochi RGB's desktop page did not load (" + a.WebErrorStatus + ").\nRun Check Mochi RGB Startup for details.";
            };
            c.WindowCloseRequested += (o, a) => Close();          // "Quit Mochi RGB" in Settings closes the window too
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && web != null) web.Dispose();
            base.Dispose(disposing);
        }

        [SelfTest]
        public static void WindowChecks()
        {
            Check.That(Inside(Url + "index.html") && Inside("http://127.0.0.1:" + App.Port + "/x") && !Inside("https://wallhaven.cc/")
                       && !Inside("http://localhost:" + (App.Port + 1) + "/"), "Window: only this Mochi's pages open inside the window");
        }
    }
}
