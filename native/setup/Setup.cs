// Mochi RGB Setup (native): installs MochiRGB.exe and its files to Program Files\Mochi RGB, upgrades a Python
// Mochi RGB in place or from the old per-user folder (settings, pictures and the "other RGB apps" backup come
// along), stops the old app cleanly, replaces its startup tasks with the native one, and registers the uninstaller.
// No PowerShell. Built by native\build_release.ps1 (with src\Shell\Startup.cs and Shim.cs).
//
//   Mochi RGB Setup.exe                    ask, then install (Windows asks for permission)
//   Mochi RGB Setup.exe --diagnose         the read-only startup report (copyable)
//   Mochi RGB Setup.exe --extract-to DIR   only unpack the embedded app files
//   Mochi RGB Setup.exe --uninstall        remove Mochi RGB (what Settings > Apps runs)
//   Mochi RGB Setup.exe --selftest         path and validation checks, nothing installed
// The standalone Setup carries the app as an embedded ZIP; the copy inside the ZIP edition (Mochi RGB\setup\)
// installs the folder it sits in. Every copy goes through a protected stage in Program Files first.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Mochi
{
    internal static class Setup
    {
        const string Product = "Mochi RGB";
        const string Caption = Product + " Setup";
        const string Payload = "MochiRGB.Payload.zip";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB";
        const int Port = Startup.DefaultPort;
        static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly string Dest = Path.Combine(ProgramFiles, Product);
        static readonly string Legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Product);
        static readonly string[] Required = { "VERSION.txt", "MochiRGB.exe", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
                                              "WebView2Loader.dll", @"ui\index.html", @"assets\mochi.ico", @"setup\Mochi RGB Setup.exe" };
        static readonly string[] MediaTypes = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".mp4", ".webm" };
        static readonly string[] DataFiles = { "settings.json", "cooling-layout.json", "startup_backup.json", "wallpaper_backup.json" };
        // What a Python Mochi RGB left in the folder that the native app doesn't use (removed once the native one runs).
        static readonly string[] PythonLeftovers = { "runtime", "app", "tools", "__pycache__", "overlay.html", "Install Mochi RGB.cmd",
                                                     @"setup\install.ps1", @"setup\uninstall.ps1", @"setup\Check Mochi RGB Startup.ps1", @"setup\Check Mochi RGB Startup.cmd" };

        static string Sid { get { return Startup.UserSid(); } }

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            bool quiet = args.Length > 0 && (args[0] == "--extract-to" || args[0] == "--diagnose" || args[0] == "--selftest");
            try
            {
                if (args.Length == 1 && args[0] == "--selftest") { AttachConsole(-1); SelfTests(); return Check.Failed == 0 ? 0 : 1; }
                if (args.Length == 2 && args[0] == "--extract-to") { ExtractInto(CreateDirectory(args[1])); return 0; }
                if (args.Length == 1 && args[0] == "--diagnose") { ShowDiagnostics(); return 0; }
                if (args.Length >= 1 && args[0] == "--uninstall") return Uninstall(args);
                bool elevated = Startup.IsAdmin();
                if (args.Length == 2 && args[0] == "--install-for")
                {
                    if (!elevated || Sid != new SecurityIdentifier(args[1]).Value)
                        throw new InvalidOperationException("Run setup from the Windows administrator account that will use Mochi RGB.");
                    Progress("Installing Mochi RGB…", Install);
                    return 0;
                }
                if (args.Length != 0) return 1;

                string version = FileVersionInfo.GetVersionInfo(Application.ExecutablePath).ProductVersion;
                string prompt = "Install " + Product + " " + version + " for this Windows account?\n\n"
                    + "Mochi RGB is one Windows program. Windows asks for permission to install it to Program Files and start it when you sign in. "
                    + "An older Mochi RGB is upgraded: your settings and pictures stay.";
                while (true)
                {
                    var choice = Choices(Caption, prompt, "Install");
                    if (choice == DialogResult.Retry) ShowDiagnostics();
                    else if (choice == DialogResult.OK) break;
                    else return 2;
                }
                if (elevated) Progress("Installing Mochi RGB…", Install);
                else
                {
                    var request = new ProcessStartInfo(Application.ExecutablePath, "--install-for " + Sid) { UseShellExecute = true, Verb = "runas" };
                    using (var setup = Process.Start(request))
                    {
                        setup.WaitForExit();
                        if (setup.ExitCode != 0) return setup.ExitCode;
                    }
                }
                var link = Startup.StartMenuLink();
                if (!elevated && File.Exists(link)) try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); return 0; } catch (Win32Exception) { }
                MessageBox.Show(Product + " is installed. Open it from the Start menu.", Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception error)
            {
                var w = error as Win32Exception;
                if (w != null && w.NativeErrorCode == 1223) return 2;           // the permission prompt was declined
                if (!quiet) while (Choices("Mochi RGB setup stopped", error.Message, null) == DialogResult.Retry) ShowDiagnostics();
                return 1;
            }
        }

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string from, string to, int flags);

        // ------------------------------------------------------------------------------------ dialogs
        static DialogResult Choices(string title, string message, string primary)
        {
            using (var window = new Form { Text = title, StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi,
                                           FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(510, 236) })
            using (var text = new TextBox { Text = message.Replace("\r\n", "\n").Replace("\n", "\r\n"), Location = new Point(20, 20), Size = new Size(470, 151),
                                            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                                            ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 10.0f), TabStop = false })
            {
                var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 53, FlowDirection = FlowDirection.RightToLeft,
                                                     Padding = new Padding(14, 8, 14, 8), WrapContents = false };
                var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
                var report = new Button { Text = "Startup report", DialogResult = DialogResult.Retry, AutoSize = true };
                commands.Controls.Add(close);
                commands.Controls.Add(report);
                window.CancelButton = close;
                if (primary != null)
                {
                    var accept = new Button { Text = primary, DialogResult = DialogResult.OK, AutoSize = true };
                    commands.Controls.Add(accept);
                    window.AcceptButton = accept;
                    window.Shown += (s, a) => accept.Select();
                }
                else { window.AcceptButton = close; window.Shown += (s, a) => close.Select(); }
                window.Controls.Add(text);
                window.Controls.Add(commands);
                return window.ShowDialog();
            }
        }

        static void ShowDiagnostics()
        {
            using (var window = new Form { Text = "Mochi RGB startup report", StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi,
                                           ClientSize = new Size(730, 470), MinimizeBox = false, MinimumSize = new Size(500, 300) })
            {
                var report = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                                           Text = "Reading the local service, startup tasks, and install locations...", Font = new Font("Consolas", 10.0f),
                                           AccessibleName = "Startup report" };
                var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), WrapContents = false };
                var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
                var copy = new Button { Text = "Copy report", Enabled = false, AutoSize = true };
                commands.Controls.Add(close);
                commands.Controls.Add(copy);
                window.Controls.Add(report);
                window.Controls.Add(commands);
                window.CancelButton = close;
                copy.Click += (s, a) =>
                {
                    try { Clipboard.SetText(report.Text); copy.Text = "Copied"; }
                    catch (ExternalException) { report.Focus(); report.SelectAll(); }
                };
                window.Shown += async (s, a) =>
                {
                    try
                    {
                        string text = await Task.Run((Func<string>)Report);
                        if (window.IsDisposed) return;
                        report.Text = text;
                        copy.Enabled = true;
                    }
                    catch (Exception error) { if (!window.IsDisposed) report.Text = "The startup report could not finish.\r\n\r\n" + error.Message; }
                };
                window.ShowDialog();
            }
        }

        static void Progress(string what, Action work)
        {
            Exception failure = null;
            bool finished = false;
            using (var window = new Form { Text = Caption, StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
                                           ControlBox = false, ClientSize = new Size(405, 91) })
            {
                window.Controls.Add(new Label { Text = what, Left = 20, Top = 16, AutoSize = true });
                window.Controls.Add(new ProgressBar { Left = 20, Top = 43, Width = 365, Height = 20, Style = ProgressBarStyle.Marquee });
                window.FormClosing += (s, a) => { if (!finished) a.Cancel = true; };
                window.Shown += async (s, a) =>
                {
                    try { await Task.Run(work); }
                    catch (Exception error) { failure = error; }
                    finally { finished = true; window.Close(); }
                };
                Application.Run(window);
            }
            if (!finished) throw new InvalidOperationException("Setup did not report completion.");
            if (failure != null) throw new InvalidOperationException(failure.Message, failure);
        }

        // ------------------------------------------------------------------------------------ files
        static string CreateDirectory(string destination)
        {
            string root = Path.GetFullPath(destination);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Choose a destination that does not already exist.");
            Directory.CreateDirectory(root);
            return root;
        }

        static Stream PayloadStream() { return Assembly.GetExecutingAssembly().GetManifestResourceStream(Payload); }

        static void ExtractInto(string root)
        {
            using (var resource = PayloadStream())
            {
                if (resource == null) throw new InvalidDataException("The setup package is missing its app files. Download it again.");
                using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
                {
                    foreach (var e in archive.Entries)        // nothing may land outside root
                    {
                        var target = Path.GetFullPath(Path.Combine(root, e.FullName));
                        if (!target.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The setup package is damaged.");
                    }
                    archive.ExtractToDirectory(root);
                }
            }
        }

        /// <summary>The ZIP edition: this Setup sits in "Mochi RGB\setup\" next to the app it installs.</summary>
        static string FolderEdition()
        {
            var setupDir = Path.GetDirectoryName(Application.ExecutablePath);
            var root = Path.GetDirectoryName(setupDir);
            if (root == null || !Path.GetFileName(setupDir).Equals("setup", StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(Path.Combine(root, "MochiRGB.exe")) && File.Exists(Path.Combine(root, "VERSION.txt")) ? root : null;
        }

        static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

        static void AssertPlainDirectory(string path)
        {
            if (File.Exists(path) || Directory.Exists(path) && IsLink(path)) throw new IOException("Mochi RGB setup requires a regular directory at " + path + ".");
        }

        static void AssertPlainTree(string path)
        {
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Mochi RGB setup found a link inside " + path + ".");
                if (item is DirectoryInfo) AssertPlainTree(item.FullName);
            }
        }

        static void CopyTree(string from, string to, Func<string, bool> skip)
        {
            Directory.CreateDirectory(to);
            foreach (var dir in Directory.GetDirectories(from))
                if (!skip(dir) && !IsLink(dir)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)), d => false);
            foreach (var file in Directory.GetFiles(from))
                if (!skip(file) && !IsLink(file)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        }

        static long Size(string dir) { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }

        static bool WebViewRuntime()
        {
            const string client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            foreach (var key in new[] { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\" + client), Registry.LocalMachine.OpenSubKey(@"SOFTWARE\" + client),
                                        Registry.CurrentUser.OpenSubKey(@"Software\" + client) })
                using (key)
                {
                    Version v;
                    if (key != null && Version.TryParse(Convert.ToString(key.GetValue("pv")), out v) && v > new Version(0, 0, 0, 0)) return true;
                }
            return false;
        }

        // ------------------------------------------------------------------------------------ the old app
        static string Text(object v) { return v == null ? null : Convert.ToString(v); }

        static string ProcessPath(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.MainModule.FileName; } catch (Exception) { return null; }
        }

        /// <summary>The program running Mochi from root (Python's bundled runtime or MochiRGB.exe).</summary>
        static bool RunsFrom(string exe, string root)
        {
            if (exe == null) return false;
            var k = Startup.PathKey(exe);
            return new[] { @"runtime\python.exe", @"runtime\pythonw.exe", "MochiRGB.exe" }.Any(n => k == Startup.PathKey(Path.Combine(root, n)));
        }

        static Dictionary<string, object> Get(string path, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + path);
                req.Proxy = null; req.Timeout = timeoutMs; req.UserAgent = "MochiRGB-Setup";
                using (var r = req.GetResponse())
                using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return new JavaScriptSerializer { MaxJsonLength = 64 << 20 }.DeserializeObject(rd.ReadToEnd()) as Dictionary<string, object>;
            }
            catch (Exception) { return null; }
        }

        static void Post(string path, string body)
        {
            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + path);
            req.Method = "POST"; req.Proxy = null; req.Timeout = 5000; req.ContentType = "application/json"; req.UserAgent = "MochiRGB-Setup";
            req.Headers["X-Mochi"] = "1";
            var bytes = Encoding.UTF8.GetBytes(body);
            using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            using (req.GetResponse()) { }
        }

        /// <summary>Which of roots the app answering on port 47900 runs from (checked against the process itself),
        /// or null when nothing is listening. Throws for anything that isn't a verified copy of one of them.</summary>
        static string RunningRoot(string[] roots, out int pid, out bool stopping)
        {
            pid = 0; stopping = false;
            string state;
            var h = Startup.Health(Port, 3000, out state);
            if (h == null && state == "refused") return null;
            if (h == null) throw new IOException("Mochi RGB on port " + Port + " did not answer its health check. Quit it from its tray icon or restart Windows, then rerun Setup. Setup did not stop it.");
            string root = roots.FirstOrDefault(r => Startup.SameRoot(h.ContainsKey("root") ? h["root"] : null, r));
            if (!h.ContainsKey("pid"))         // an older Mochi RGB: it reports its data folder in /api/state
            {
                var st = Get("/api/state", 5000);
                var data = st != null && st.ContainsKey("app") ? Text(((Dictionary<string, object>)st["app"])["data"]) : null;
                root = data == null ? null : roots.FirstOrDefault(r => Startup.PathKey(Path.GetDirectoryName(data)) == Startup.PathKey(r));
                if (root == null) throw new IOException("The original Mochi RGB service did not confirm its installation. Quit it or restart Windows, then rerun Setup.");
                return root;
            }
            pid = Convert.ToInt32(h["pid"]);
            stopping = state == "stopping";
            if (root == null || !RunsFrom(ProcessPath(pid), root))
                throw new IOException("PID " + pid + " on port " + Port + " is not a verified instance of this Mochi RGB installation. Close the other copy and rerun Setup.");
            return root;
        }

        static void StopMochi(string[] roots)
        {
            int pid; bool stopping;
            if (RunningRoot(roots, out pid, out stopping) == null) return;
            if (!stopping) Post("/api/quit", "{}");
            var deadline = DateTime.UtcNow.AddSeconds(45);
            do
            {
                string state;
                Startup.Health(Port, 1000, out state);
                bool gone = pid == 0 || ProcessPath(pid) == null && !ProcessAlive(pid);
                if (state == "refused" && gone) return;
                Thread.Sleep(400);
            } while (DateTime.UtcNow < deadline);
            // Stopped serving but the process lingers: 3.0.0 could take minutes to end after its shutdown had finished
            // (a device call still returning). End it and give Windows up to 5 minutes to finish.
            // (While it ends, its web server can still hold the port and time out, so don't wait for "refused".)
            if (pid > 0)
            {
                try { using (var p = Process.GetProcessById(pid)) p.Kill(); } catch (Exception) { }
                var end = DateTime.UtcNow.AddMinutes(5);
                while (DateTime.UtcNow < end)
                {
                    if (ProcessPath(pid) == null && !ProcessAlive(pid)) return;
                    Thread.Sleep(1000);
                }
            }
            throw new IOException("Mochi RGB" + (pid > 0 ? " (PID " + pid + ")" : "") + " did not exit after the shutdown request. Restart Windows, then rerun Setup.");
        }

        static bool ProcessAlive(int pid) { try { using (var p = Process.GetProcessById(pid)) return !p.HasExited; } catch (Exception) { return false; } }

        /// <summary>The Python app's own window and tray (PowerShell) from one of roots.</summary>
        static int OldWindows(IEnumerable<string> roots)
        {
            var scripts = roots.SelectMany(r => new[] { Path.Combine(r, @"app\MochiRGB.ps1"), Path.Combine(r, @"app\MochiTray.ps1") }).ToList();
            using (var search = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name='powershell.exe'"))
                return search.Get().Cast<ManagementObject>().Count(p =>
                {
                    var cmd = Text(p["CommandLine"]) ?? "";
                    return scripts.Any(s => cmd.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0);
                });
        }

        /// <summary>Task Scheduler's own state: 4 running, 2 queued (language-independent, unlike schtasks' text).</summary>
        static int TaskState(string name)
        {
            try
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                svc.Connect();
                return (int)svc.GetFolder("\\").GetTask(name).State;
            }
            catch (Exception) { return 0; }
        }

        // ------------------------------------------------------------------------------------ install
        /// <summary>What a task found at install time means: "native"/"python"/"tray" of dest or legacy, "orphan", or refusal.</summary>
        public static string Classify(Startup.TaskInfo t, string sid, string dest, string legacy, string publishedTray, out string root)
        {
            root = null;
            var error = "Another installation owns the scheduled task " + t.Name;
            if (t.Sid() != sid) throw new IOException(error + ". It belongs to another Windows account or its account could not be resolved.");
            var kind = Startup.TaskKind(t, dest);
            if (kind != null) { root = dest; return kind; }
            if (legacy != null && (kind = Startup.TaskKind(t, legacy)) != null) root = legacy;
            else if (publishedTray != null && t.Name.Equals(Startup.TrayTask, StringComparison.OrdinalIgnoreCase)
                     && Startup.TaskKind(t, publishedTray) == "tray" && new[] { "limited", "leastprivilege" }.Contains((t.RunLevel ?? "").ToLowerInvariant()))
            { root = publishedTray; kind = "orphan"; }
            else if ((root = Startup.MissingRoot(t)) != null) kind = "orphan";      // its Mochi folder is gone: nothing of it can run
            else throw new IOException(error + ". Its action does not match a verified Mochi RGB installation.");
            if (!t.Interactive) throw new IOException("Cannot migrate noninteractive task " + t.Name);
            return kind == "orphan" ? "orphan" : "legacy";
        }

        static void Install()
        {
            if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess) throw new InvalidOperationException("Mochi RGB Setup requires x64 Windows.");
            using (var mutex = new Mutex(false, @"Global\MochiRGB.Setup"))
            {
                bool locked;
                try { locked = mutex.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new InvalidOperationException("Another Mochi RGB setup operation is running.");
                try { InstallLocked(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static void InstallLocked()
        {
            var sid = Sid;
            var stage = CreateDirectory(Path.Combine(ProgramFiles, "Mochi RGB Setup " + Guid.NewGuid().ToString("N")));
            try
            {
                // 1. The app files, in a folder only administrators can change, checked before anything else happens.
                var src = Path.Combine(stage, Product);
                var folder = PayloadStream() == null ? FolderEdition() : null;
                if (folder != null) { AssertPlainTree(folder); CopyTree(folder, src, p => Path.GetFileName(p).Equals("data", StringComparison.OrdinalIgnoreCase) && Directory.Exists(p)); }
                else ExtractInto(stage);
                AssertPlainDirectory(src);
                AssertPlainTree(src);
                foreach (var name in Required)
                    if (!File.Exists(Path.Combine(src, name))) throw new InvalidDataException("Installer payload is incomplete. Missing " + name + ".");
                var version = File.ReadAllText(Path.Combine(src, "VERSION.txt")).Trim();
                if (!Regex.IsMatch(version, @"^\d+(\.\d+)+$")) throw new InvalidDataException("The installer payload is missing a valid version.");
                if (!WebViewRuntime()) throw new InvalidOperationException("Microsoft Edge WebView2 Runtime is required. Install it from Microsoft then run Mochi RGB Setup again.");

                // 2. Who owns what: the folder, the registration, the startup tasks.
                AssertPlainDirectory(ProgramFiles);
                AssertPlainDirectory(Dest);
                var ownerFile = Path.Combine(Dest, "data", "install_owner.txt");
                if (Directory.Exists(Dest))
                {
                    AssertPlainTree(Dest);
                    if (!File.Exists(ownerFile) || File.ReadAllText(ownerFile).Trim() != sid) throw new IOException("Another installation owns the Program Files Mochi RGB folder.");
                }
                string regLocation, regOwner;
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                {
                    regLocation = k == null ? null : Text(k.GetValue("InstallLocation"));
                    regOwner = k == null ? null : Text(k.GetValue("OwnerSid"));
                }
                bool registeredLegacy = regLocation != null && Startup.PathKey(regLocation) == Startup.PathKey(Legacy);
                if (!string.IsNullOrEmpty(regOwner) && regOwner != sid
                    || !string.IsNullOrEmpty(regLocation) && Startup.PathKey(regLocation) != Startup.PathKey(Dest) && !registeredLegacy)
                    throw new IOException("A different installation of Mochi RGB is registered. Setup did not modify it.");
                AssertPlainDirectory(Path.GetDirectoryName(Legacy));
                AssertPlainDirectory(Legacy);
                var published = Startup.VerifiedPublishedTray();
                var owners = new Dictionary<string, string>();       // task -> "native"/"python"/"tray"/"legacy"/"orphan"
                var orphanRoots = new List<string>();
                foreach (var name in new[] { Startup.Task, Startup.TrayTask })
                {
                    var t = Startup.QueryTask(name);
                    if (t == null) continue;
                    string root;
                    owners[name] = Classify(t, sid, Dest, Legacy, published, out root);
                    if (owners[name] == "orphan") orphanRoots.Add(root);
                }
                bool migrating = registeredLegacy || owners.Values.Contains("legacy");
                bool legacyFiles = migrating && Directory.Exists(Legacy);
                var roots = new List<string> { Dest };
                if (legacyFiles) roots.Add(Legacy);

                // 3. The old app stops cleanly (its own quit, so the GPU fans and the cooler are handed back properly).
                if (OldWindows(roots.Concat(orphanRoots)) > 0)
                    throw new InvalidOperationException("Close the Mochi RGB window and choose Close this icon or Quit Mochi RGB in its tray menu, then run Setup again. Setup left the app running.");
                StopMochi(roots.ToArray());
                foreach (var name in owners.Keys)
                {
                    var s = TaskState(name);
                    for (int wait = 0; (s == 4 || s == 2) && wait < 60; wait++) { Thread.Sleep(1000); s = TaskState(name); }   // the task catches up with its process
                    if (s == 4 || s == 2) throw new InvalidOperationException("Startup task " + name + " is still active. Restart Windows or close the existing app, then rerun Setup.");
                }

                // 4. Files, then the data a per-user (legacy) install had.
                bool fresh = !Directory.Exists(Dest);
                CopyTree(src, Dest, p => Path.GetFileName(p).Equals("data", StringComparison.OrdinalIgnoreCase) && Directory.Exists(p)
                                         && Startup.PathKey(Path.GetDirectoryName(p)) == Startup.PathKey(src));
                if (fresh)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ownerFile));
                    File.WriteAllText(ownerFile, sid, Encoding.ASCII);
                }
                if (legacyFiles) CopyLegacyData(Path.Combine(Legacy, "data"), Path.Combine(Dest, "data"));

                // 5. The startup task: the native one replaces the Python service and tray tasks (put back if anything fails).
                var backup = new Dictionary<string, string>();
                bool wasEnabled = true;
                foreach (var name in owners.Keys)
                {
                    var q = Startup.Run("schtasks", "/Query", "/TN", name, "/XML");
                    if (q.Code == 0) backup[name] = q.Out;
                    if (name == Startup.Task) { var t = Startup.TaskInfo.Parse(q.Out); wasEnabled = t == null || t.Enabled; }
                }
                var exe = Path.Combine(Dest, "MochiRGB.exe");
                try
                {
                    if (owners.ContainsKey(Startup.TrayTask)) Require(Startup.Run("schtasks", "/Delete", "/TN", Startup.TrayTask, "/F"), "Removing the old tray task");
                    Startup.InstallTask(exe, wasEnabled);
                    if (!Startup.TaskOk(Startup.QueryTask(Startup.Task), exe)) throw new IOException("Could not verify Mochi RGB startup task settings");
                    Require(Startup.Run("schtasks", "/Run", "/TN", Startup.Task), "Starting Mochi RGB");
                    var deadline = DateTime.UtcNow.AddSeconds(45);
                    Dictionary<string, object> h = null; string state = null;
                    while (DateTime.UtcNow < deadline)
                    {
                        h = Startup.Health(Port, 1000, out state);
                        if (h != null && state == "ready" && Text(h["version"]) == version) break;
                        Thread.Sleep(300);
                    }
                    if (h == null || state != "ready" || Text(h["version"]) != version) throw new IOException("Mochi RGB " + version + " did not answer after startup.");
                    int pid; bool stopping;
                    if (RunningRoot(new[] { Dest }, out pid, out stopping) == null || stopping) throw new IOException("The new Mochi RGB did not confirm its version and readiness.");
                    Startup.CreateShortcut(Startup.StartMenuLink(), exe, "--action open", Path.Combine(Dest, "assets", "mochi.ico"));
                }
                catch (Exception failure)
                {
                    if (backup.Count == 0) throw;
                    try
                    {
                        try { StopMochi(new[] { Dest }); } catch (IOException) { }
                        Startup.Run("schtasks", "/Delete", "/TN", Startup.Task, "/F");
                        foreach (var b in backup)
                        {
                            var file = Path.Combine(stage, "restore-" + Guid.NewGuid().ToString("N") + ".xml");
                            File.WriteAllText(file, b.Value, Encoding.Unicode);
                            Require(Startup.Run("schtasks", "/Create", "/TN", b.Key, "/XML", file, "/F"), "Restoring " + b.Key);
                        }
                    }
                    catch (Exception e)
                    {
                        throw new IOException(failure.Message + "\nSetup kept the previous files and settings. It could not safely restore the prior tasks: " + e.Message
                                              + " Close the app or restart Windows, then rerun Setup.", failure);
                    }
                    throw new IOException(failure.Message + "\nSetup restored the previous startup tasks and kept the previous files and settings.", failure);
                }

                // 6. Registered under Settings > Apps, and what the Python app left behind goes.
                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", Product);
                    k.SetValue("DisplayVersion", version);
                    k.SetValue("Publisher", Product);
                    k.SetValue("InstallLocation", Dest);
                    k.SetValue("DisplayIcon", Path.Combine(Dest, "assets", "mochi.ico"));
                    k.SetValue("UninstallString", "\"" + Path.Combine(Dest, "setup", "Mochi RGB Setup.exe") + "\" --uninstall");
                    k.SetValue("OwnerSid", sid);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)(Size(Dest) / 1024), RegistryValueKind.DWord);
                }
                RemovePythonLeftovers(Dest);
            }
            finally
            {
                // The generated stage is the only tree this process owns and may remove.
                if (Startup.PathKey(Path.GetDirectoryName(stage)) == Startup.PathKey(ProgramFiles) && Directory.Exists(stage) && !IsLink(stage))
                    try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        static void Require(Startup.Result r, string action)
        {
            if (r.Code != 0) throw new IOException(action + " failed (" + r.Code + ")" + (r.Text.Length > 0 ? ": " + r.Text : ""));
        }

        /// <summary>Settings and pictures from a per-user install: only files the new install doesn't have yet,
        /// and an "other RGB apps" backup only if it restores nothing but Mochi's known targets.</summary>
        public static List<string> CopyLegacyData(string from, string to)
        {
            var copied = new List<string>();
            if (!Directory.Exists(from)) return copied;
            AssertPlainDirectory(from);
            Directory.CreateDirectory(to);
            foreach (var name in DataFiles)
            {
                var file = Path.Combine(from, name);
                if (!File.Exists(file)) { if (Directory.Exists(file)) throw new IOException("Settings file " + name + " could not be safely migrated."); continue; }
                if (IsLink(file)) throw new IOException("Settings file " + name + " could not be safely migrated.");
                var target = Path.Combine(to, name);
                if (File.Exists(target)) continue;
                var text = File.ReadAllText(file);
                if (name == "startup_backup.json") Startup.ValidateBackup(text);
                File.Copy(file, target);
                copied.Add(name);
            }
            var media = Path.Combine(from, "media");
            if (!Directory.Exists(media)) return copied;
            AssertPlainDirectory(media);
            var targetMedia = Path.Combine(to, "media");
            Directory.CreateDirectory(targetMedia);
            foreach (var file in Directory.GetFiles(media))
            {
                if (!MediaTypes.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                if (IsLink(file)) throw new IOException("The media file " + Path.GetFileName(file) + " is a link. The original was kept.");
                var target = Path.Combine(targetMedia, Path.GetFileName(file));
                if (!File.Exists(target)) { File.Copy(file, target); copied.Add(@"media\" + Path.GetFileName(file)); }
            }
            return copied;
        }

        static void RemovePythonLeftovers(string root)
        {
            var targets = PythonLeftovers.Select(p => Path.Combine(root, p))
                .Concat(Directory.GetFiles(root, "*.py")).Concat(Directory.GetFiles(root, "*.pyw"));
            foreach (var p in targets)
            {
                try
                {
                    if (Directory.Exists(p) && !IsLink(p)) Directory.Delete(p, true);
                    else if (File.Exists(p)) File.Delete(p);
                }
                catch (Exception) { }        // a leftover that's in use is harmless; the native app doesn't read it
            }
        }

        // ------------------------------------------------------------------------------------ uninstall
        static int Uninstall(string[] args)
        {
            const string title = "Uninstall Mochi RGB";
            var eqApo = Path.Combine(ProgramFiles, "EqualizerAPO", "Uninstall.exe");
            try
            {
                if (args.Length >= 3 && args[1] == "--for")             // the elevated copy, running from %TEMP%
                {
                    if (!Startup.IsAdmin() || args[2] != Sid) throw new InvalidOperationException("Approve uninstall using the same Windows account that started it.");
                    using (var mutex = new Mutex(false, @"Global\MochiRGB.Setup"))
                    {
                        bool locked;
                        try { locked = mutex.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
                        if (!locked) throw new InvalidOperationException("Another Mochi RGB setup operation is running.");
                        try { RemoveMochi(args.Contains("--remove-eqapo") ? eqApo : null); }
                        finally { mutex.ReleaseMutex(); }
                    }
                    MoveFileEx(Application.ExecutablePath, null, 4);        // MOVEFILE_DELAY_UNTIL_REBOOT: this temp copy goes too
                    return 0;
                }
                AssertOwner();
                if (MessageBox.Show("Remove Mochi RGB from this PC?\n\nThis removes the app, its settings, startup task and Start menu shortcut, turns off its sound and voice styles and Hear myself, and lets your other RGB apps start again as before. Your lights keep their last colors until another app changes them.",
                                    title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 0;
                bool removeEq = File.Exists(eqApo) && MessageBox.Show("Also remove Equalizer APO?\n\nIt's the sound filter Mochi's voice and headset styles use. Keep it only if you use it on its own.",
                                                                       title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                // This program lives in the folder it removes: a copy in %TEMP% does the work, with permission.
                var copy = Path.Combine(Path.GetTempPath(), "MochiRGB-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Application.ExecutablePath, copy);
                var request = new ProcessStartInfo(copy, "--uninstall --for " + Sid + (removeEq ? " --remove-eqapo" : "")) { UseShellExecute = true, Verb = "runas" };
                using (var p = Process.Start(request))
                {
                    p.WaitForExit();
                    if (p.ExitCode != 0) return p.ExitCode;            // the elevated copy already said what went wrong
                }
                MessageBox.Show("Mochi RGB has been removed.", title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception e)
            {
                var w = e as Win32Exception;
                if (w != null && w.NativeErrorCode == 1223) return 2;
                MessageBox.Show("Uninstall did not finish.\n\n" + e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        static void AssertOwner()
        {
            var sid = Sid;
            if (!Directory.Exists(Dest) || IsLink(Dest) || IsLink(ProgramFiles)) throw new IOException("The installed Mochi RGB location is not a regular directory.");
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                var loc = k == null ? null : Text(k.GetValue("InstallLocation"));
                var owner = k == null ? null : Text(k.GetValue("OwnerSid"));
                if (!string.IsNullOrEmpty(loc) && Startup.PathKey(loc) != Startup.PathKey(Dest) || !string.IsNullOrEmpty(owner) && owner != sid)
                    throw new IOException("A different installation owns the Mochi RGB registration.");
            }
            AssertPlainTree(Dest);
            var ownerFile = Path.Combine(Dest, "data", "install_owner.txt");
            if (!File.Exists(ownerFile) || File.ReadAllText(ownerFile).Trim() != sid) throw new IOException("This Windows account does not own the Program Files installation.");
        }

        static void RemoveMochi(string eqApoUninstall)
        {
            AssertOwner();
            var sid = Sid;
            // The startup tasks must be this install's before anything stops (never quit a different installation).
            var tasks = new List<string>();
            foreach (var name in new[] { Startup.Task, Startup.TrayTask })
            {
                var t = Startup.QueryTask(name);
                if (t == null) continue;
                if (t.Sid() != sid || Startup.TaskKind(t, Dest) == null) throw new IOException("Another installation owns the scheduled task " + name + ".");
                tasks.Add(name);
            }
            int pid; bool stopping;
            string running;
            try { running = RunningRoot(new[] { Dest }, out pid, out stopping); }
            catch (IOException) { throw new IOException("Another copy of Mochi RGB is running. Quit it before removing this installation."); }
            if (running != null) ResetSound();
            StopMochi(new[] { Dest });
            foreach (var name in tasks) Require(Startup.Run("schtasks", "/Delete", "/TN", name, "/F"), "Removing the " + name + " startup task");
            var link = Startup.StartMenuLink();
            if (File.Exists(link)) File.Delete(link);
            Startup.RestoreVendors(Path.Combine(Dest, "data"), s => { });
            // An absent firewall rule is expected when phone control was never enabled.
            Startup.Run("netsh", "advfirewall", "firewall", "delete", "rule", "name=Mochi RGB phone control");
            foreach (var p in Process.GetProcessesByName("MochiRGB"))       // stragglers (e.g. a Stream Dock --action) from this folder
                using (p) if (RunsFrom(ProcessPath(p.Id), Dest)) try { p.Kill(); p.WaitForExit(5000); } catch (Exception) { }
            Directory.SetCurrentDirectory(Path.GetTempPath());
            Directory.Delete(Dest, true);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\AppUserModelId\MochiRGB.App", false);
            if (eqApoUninstall != null && File.Exists(eqApoUninstall))
                using (var p = Process.Start(new ProcessStartInfo(eqApoUninstall, "/S") { UseShellExecute = false }))
                {
                    p.WaitForExit();
                    if (p.ExitCode != 0) throw new IOException("Equalizer APO's uninstaller did not finish (exit " + p.ExitCode + ").");
                }
        }

        /// <summary>Sound styles live in Equalizer APO's config and "Hear myself" in Windows, both outside Mochi's folder: put
        /// them back to normal so nothing Mochi set keeps changing anyone's sound. Best effort, never blocks removal.</summary>
        static void ResetSound()
        {
            try
            {
                var audio = Get("/api/audio", 8000);
                foreach (var d in (audio != null && audio.ContainsKey("devices") ? (System.Collections.IEnumerable)audio["devices"] : new object[0]).OfType<Dictionary<string, object>>())
                    if (d.ContainsKey("listen") && d["listen"] is bool && (bool)d["listen"])
                        try { Post("/api/audio", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "id", d["id"] }, { "listen", false } })); } catch (Exception) { }
            }
            catch (Exception) { }
            try
            {
                var config = Path.Combine(ProgramFiles, "EqualizerAPO", "config", "config.txt");
                if (File.Exists(config) && File.ReadLines(config).FirstOrDefault().TrimStart('\ufeff').StartsWith("# Managed by Mochi RGB"))
                    File.WriteAllText(config, "# Managed by Mochi RGB (Sound page). Changes here are replaced when a voice style changes.\n"
                                              + "# Each section only applies to the device whose id it names.\n");
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------------------------ report
        static string Shareable(string value)
        {
            var line = Regex.Replace(value ?? "", @"[\x00-\x1f\x7f]", " ").Trim();
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            if (profile.Length > 0) line = Regex.Replace(line, Regex.Escape(profile) + @"(?=[\\/]|$|"")", "%USERPROFILE%", RegexOptions.IgnoreCase);
            line = Regex.Replace(line, @"(?i)[A-Z]:[\\/]Users[\\/][^\\/""\r\n]+(?=[\\/])", "<Windows user profile>");
            return line.Length > 500 ? line.Substring(0, 500) + "..." : line;
        }

        /// <summary>Check Mochi RGB Startup: the listener, the health answer, the tasks and the installs, nothing private.</summary>
        static string Report()
        {
            var o = new StringBuilder();
            var roots = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> addRoot = (p, why) => { if (p != null && Regex.IsMatch(p, @"^[A-Za-z]:[\\/]")) { var k = p.TrimEnd('\\', '/'); if (!roots.ContainsKey(k)) roots[k] = why; } };
            o.AppendLine("Mochi RGB startup report");
            o.AppendLine("HTTP health http://127.0.0.1:" + Port + "/api/health (direct IPv4, no proxy)");
            string state;
            var h = Startup.Health(Port, 3000, out state);
            bool healthy = h != null && state == "ready";
            if (h != null)
            {
                var msg = "HTTP 200, Mochi RGB " + Text(h["version"]) + (state == "stopping" ? " is shutting down" : " reported healthy (" + Text(h.ContainsKey("devices") ? h["devices"] : 0) + " devices)");
                if (h.ContainsKey("pid")) msg += " (reported PID " + h["pid"] + ")";
                if (h.ContainsKey("root") && h["root"] is string) { addRoot((string)h["root"], "health response"); msg += " at " + Shareable((string)h["root"]); }
                o.AppendLine("  " + msg);
            }
            else o.AppendLine("  No usable health response (" + state + ")");
            o.AppendLine();
            o.AppendLine("TCP listeners on port " + Port);
            var listeners = new List<int>();
            try
            {
                foreach (var line in Startup.Run("netstat", "-ano", "-p", "tcp").Out.Split('\n'))
                {
                    var m = Regex.Match(line, @"^\s*TCP\s+(?<ep>\S+):" + Port + @"\s+\S+:0\s+\S+\s+(?<pid>\d+)\s*$");
                    if (!m.Success) continue;
                    int pid = int.Parse(m.Groups["pid"].Value);
                    listeners.Add(pid);
                    o.AppendLine("  " + m.Groups["ep"].Value + ":" + Port + " (PID " + pid + ")");
                    var exe = ProcessPath(pid);
                    if (exe == null) try { using (var p = Process.GetProcessById(pid)) exe = p.ProcessName; } catch (Exception) { }
                    o.AppendLine(exe != null ? "    Executable: " + Shareable(exe) : "    Executable details unavailable.");
                }
                if (listeners.Count == 0) o.AppendLine("  None found.");
            }
            catch (Exception) { o.AppendLine("  Listener list unavailable."); }
            if (!healthy && listeners.Count > 0) o.AppendLine("  A listener is present, but Mochi RGB did not confirm a ready service.");
            else if (!healthy) o.AppendLine("  Mochi RGB is not listening on this port.");
            o.AppendLine();
            o.AppendLine("Scheduled tasks");
            foreach (var name in new[] { Startup.Task, Startup.TrayTask })
            {
                Startup.TaskInfo t = null;
                try { t = Startup.QueryTask(name); } catch (Exception) { }
                if (t == null) { o.AppendLine("  " + name + ": not found."); continue; }
                var states = new Dictionary<int, string> { { 1, "Disabled" }, { 2, "Queued" }, { 3, "Ready" }, { 4, "Running" } };
                string st; o.AppendLine("  " + name + ": " + (states.TryGetValue(TaskState(name), out st) ? st : (t.Enabled ? "Unknown" : "Disabled")));
                var tsid = t.Sid();
                o.AppendLine(tsid == "" ? "    Task account could not be resolved." : tsid == Sid ? "    Runs as this Windows account." : "    Runs as a different Windows account or service.");
                try
                {
                    dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                    svc.Connect();
                    dynamic task = svc.GetFolder("\\").GetTask(name);
                    int result = task.LastTaskResult; DateTime last = task.LastRunTime;
                    o.AppendLine(string.Format("    Last result: {0} (0x{1:X8}). Last run: {2}.", result, (uint)result, last.Year >= 2000 ? last.ToString("yyyy-MM-dd HH:mm:ss") : "not recorded"));
                }
                catch (Exception) { o.AppendLine("    Last result unavailable."); }
                var dir = Path.GetDirectoryName(t.Command.Trim('"'));
                if (Path.GetFileName(t.Command.Trim('"')).Equals("MochiRGB.exe", StringComparison.OrdinalIgnoreCase)) addRoot(dir, "scheduled task " + name);
                o.AppendLine("    Action: " + Shareable(t.Command) + (t.Arguments.Length > 0 ? " " + Shareable(t.Arguments) : "") + (t.SettingsOk ? "" : "  (Windows' default limits: no longer than 72 h, low priority or not on battery)"));
            }
            o.AppendLine();
            o.AppendLine("Installations");
            foreach (var key in new[] { Registry.CurrentUser.OpenSubKey(UninstallKey), Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB"),
                                        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\MochiRGB") })
                using (key)
                {
                    var loc = key == null ? null : Text(key.GetValue("InstallLocation"));
                    if (loc == null) continue;
                    o.AppendLine("  Registered " + Text(key.GetValue("DisplayVersion")) + " at " + Shareable(loc));
                    addRoot(loc, "uninstall registration");
                }
            addRoot(Legacy, "per-user installation");
            addRoot(Dest, "Program Files installation");
            var own = FolderEdition();
            if (own != null) addRoot(own, "report folder");
            bool found = false;
            foreach (var r in roots)
            {
                var versionFile = Path.Combine(r.Key, "VERSION.txt");
                bool native = File.Exists(Path.Combine(r.Key, "MochiRGB.exe")), python = File.Exists(Path.Combine(r.Key, "service.py"));
                if (!native && !python && !File.Exists(versionFile)) continue;
                found = true;
                var v = File.Exists(versionFile) ? File.ReadLines(versionFile).FirstOrDefault() : null;
                if (v == null || !Regex.IsMatch(v.Trim(), @"^\d{1,4}(?:\.\d{1,4}){1,3}$")) v = "unknown";
                o.AppendLine("  Version " + v.Trim() + " at " + Shareable(r.Key) + " (" + r.Value + (native ? ", native" : ", Python") + ")");
                if (native)
                {
                    var missing = Required.Where(n => !File.Exists(Path.Combine(r.Key, n))).ToList();
                    if (missing.Count > 0) o.AppendLine("    Missing: " + string.Join(", ", missing));
                }
            }
            if (!found) o.AppendLine("  No app files found in the known installation locations.");
            o.AppendLine(WebViewRuntime() ? "  WebView2 runtime: installed" : "  WebView2 runtime registration was not found.");
            return o.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------------------------ checks
        static void SelfTests()
        {
            foreach (var m in typeof(Startup).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.GetCustomAttributes(typeof(SelfTestAttribute), false).Length > 0))
                m.Invoke(null, null);
            var tmp = Path.Combine(Path.GetTempPath(), "mochi-setup-selftest-" + Guid.NewGuid().ToString("N"));
            try
            {
                var from = Path.Combine(tmp, "old"); var to = Path.Combine(tmp, "new");
                Directory.CreateDirectory(Path.Combine(from, "media"));
                Directory.CreateDirectory(to);
                File.WriteAllText(Path.Combine(from, "settings.json"), "{\"color\":\"#FFB7C5\"}");
                File.WriteAllText(Path.Combine(from, "cooling-layout.json"), "{}");
                File.WriteAllText(Path.Combine(to, "cooling-layout.json"), "{\"kept\":true}");
                File.WriteAllText(Path.Combine(from, "media", "cat.gif"), "GIF");
                File.WriteAllText(Path.Combine(from, "media", "run.bat"), "x");
                var copied = CopyLegacyData(from, to);
                Check.That(copied.SequenceEqual(new[] { "settings.json", @"media\cat.gif" }) && File.ReadAllText(Path.Combine(to, "cooling-layout.json")).Contains("kept"),
                           "Setup: legacy settings and pictures come along; nothing is overwritten; only pictures and videos from media");
                File.WriteAllText(Path.Combine(from, "startup_backup.json"), "{\"run\":[],\"store\":[],\"services\":[{\"name\":\"Spooler\",\"start\":\"auto\"}],\"tasks\":[]}");
                bool refused = false;
                try { CopyLegacyData(from, to); } catch (IOException) { refused = true; }
                Check.That(refused && !File.Exists(Path.Combine(to, "startup_backup.json")), "Setup: a startup backup that would touch other services is not migrated");
            }
            finally { Directory.Delete(tmp, true); }
            var sid = "S-1-5-21-9-9-9-1001";
            var t = Startup.TaskInfo.Parse(Startup.TaskXml(Path.Combine(Dest, "MochiRGB.exe"), sid, true));
            t.Name = Startup.Task;
            string root;
            Check.That(Classify(t, sid, Dest, Legacy, null, out root) == "native" && root == Dest, "Setup: this install's own task is kept");
            bool foreign = false;
            try { Classify(t, "S-1-5-21-1-1-1-500", Dest, Legacy, null, out root); } catch (IOException) { foreign = true; }
            Check.That(foreign, "Setup: another account's task is never touched");
            var py = new Startup.TaskInfo { Name = Startup.Task, UserId = sid, LogonType = "InteractiveToken", Actions = 1,
                                            Command = Path.Combine(Legacy, @"runtime\pythonw.exe"), Arguments = "-I -B \"" + Path.Combine(Legacy, "service.py") + "\"" };
            Check.That(Classify(py, sid, Dest, Legacy, null, out root) == "legacy" && root == Legacy,
                       "Setup: the per-user Python install's task is migrated");
            py.LogonType = "Password";
            bool service = false;
            try { Classify(py, sid, Dest, Legacy, null, out root); } catch (IOException) { service = true; }
            Check.That(service, "Setup: a task that doesn't run in your session is not migrated");
            Check.That(Shareable(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads\x") == @"%USERPROFILE%\Downloads\x"
                       && Shareable(@"C:\Users\someone\x") == @"<Windows user profile>\x", "Setup: the report never shows your user name");
            Console.WriteLine(Check.Failed == 0 ? "all checks passed" : Check.Failed + " failed");
        }
    }
}
