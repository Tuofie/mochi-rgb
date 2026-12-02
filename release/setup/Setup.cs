using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Setup
{
    private const string Product = "Mochi RGB";
    private const string Caption = Product + " Setup";
    private const string Payload = "MochiRGB.Payload.zip";
    private const string ReportScript = "Mochi RGB/setup/Check Mochi RGB Startup.ps1";
    private const string SetupError = "MOCHI_SETUP_ERROR ";
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    [STAThread]
    private static int Main(string[] args)
    {
        bool extractOnly = args.Length == 2 && args[0] == "--extract-to";
        bool diagnoseOnly = args.Length == 1 && args[0] == "--diagnose";
        Application.EnableVisualStyles();
        try
        {
            if (extractOnly)
            {
                ExtractInto(CreateDirectory(args[1]));
                return 0;
            }
            if (diagnoseOnly)
            {
                ShowDiagnostics();
                return 0;
            }

            using (WindowsIdentity account = WindowsIdentity.GetCurrent())
            {
                bool elevated = new WindowsPrincipal(account).IsInRole(WindowsBuiltInRole.Administrator);
                if (args.Length == 2 && args[0] == "--install-for")
                {
                    if (!elevated || !account.User.Equals(new SecurityIdentifier(args[1])))
                        throw new InvalidOperationException("Run setup from the Windows administrator account that will use Mochi RGB.");
                    ShowProgress();
                    return 0;
                }
                if (args.Length != 0)
                    return 1;

                string version = FileVersionInfo.GetVersionInfo(Application.ExecutablePath).ProductVersion;
                string prompt = "Install " + Product + " " + version + " for this Windows account?\n\n"
                    + "Setup includes the app and its Python runtime. Windows asks for permission to install it and set up startup shortcuts.";
                while (true)
                {
                    DialogResult choice = ShowChoices(Caption, prompt, "Install");
                    if (choice == DialogResult.Retry)
                        ShowDiagnostics();
                    else if (choice == DialogResult.OK)
                        break;
                    else
                        return 2;
                }

                if (elevated)
                    ShowProgress();
                else
                {
                    var request = new ProcessStartInfo(Application.ExecutablePath, "--install-for " + account.User.Value);
                    request.UseShellExecute = true;
                    request.Verb = "runas";
                    using (Process setup = Process.Start(request))
                    {
                        setup.WaitForExit();
                        if (setup.ExitCode != 0)
                            return setup.ExitCode;
                    }
                }

                string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product + ".lnk");
                if (!elevated && TryOpen(shortcut))
                    return 0;
                MessageBox.Show(Product + " is installed. Open it from the Start menu.", Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
        }
        catch (Exception error)
        {
            var windowsError = error as Win32Exception;
            if (windowsError != null && windowsError.NativeErrorCode == 1223)
                return 2;
            if (!extractOnly && !diagnoseOnly)
            {
                while (ShowChoices("Mochi RGB setup stopped", error.Message, null) == DialogResult.Retry)
                    ShowDiagnostics();
            }
            return 1;
        }
    }

    private static DialogResult ShowChoices(string title, string message, string primary)
    {
        using (var window = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(510, 236),
        })
        using (var text = new TextBox
        {
            Text = message.Replace("\r\n", "\n").Replace("\n", "\r\n"), Location = new Point(20, 20), Size = new Size(470, 151),
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
            ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 10.0f), TabStop = false,
        })
        {
            var commands = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, Height = 53, FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(14, 8, 14, 8), WrapContents = false,
            };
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
                window.Shown += (sender, args) => accept.Select();
            }
            else
            {
                window.AcceptButton = close;
                window.Shown += (sender, args) => close.Select();
            }
            window.Controls.Add(text);
            window.Controls.Add(commands);
            return window.ShowDialog();
        }
    }

    private static void ShowDiagnostics()
    {
        using (var window = new Form
        {
            Text = "Mochi RGB startup report", StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(730, 470), MinimizeBox = false,
            MinimumSize = new Size(500, 300),
        })
        {
            var report = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Text = "Reading the local service, startup tasks, and install locations...",
                Font = new Font("Consolas", 10.0f), AccessibleName = "Startup report",
            };
            var commands = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8), WrapContents = false,
            };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
            var copy = new Button { Text = "Copy report", Enabled = false, AutoSize = true };
            commands.Controls.Add(close);
            commands.Controls.Add(copy);
            window.Controls.Add(report);
            window.Controls.Add(commands);
            window.CancelButton = close;
            copy.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(report.Text);
                    copy.Text = "Copied";
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    report.Focus();
                    report.SelectAll();
                }
            };
            window.Shown += async (sender, args) =>
            {
                try
                {
                    string description = await Task.Run((Func<string>)ReadDiagnostics);
                    if (window.IsDisposed)
                        return;
                    report.Text = description;
                    copy.Enabled = true;
                }
                catch (Exception error)
                {
                    if (!window.IsDisposed)
                        report.Text = "The startup report could not finish.\r\n\r\n" + error.Message;
                }
            };
            window.ShowDialog();
        }
    }

    private static string ReadDiagnostics()
    {
        string report;
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(Payload))
        {
            if (resource == null)
                throw new InvalidDataException("The setup package is missing its app files. Download it again.");
            using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
            {
                ZipArchiveEntry entry = archive.GetEntry(ReportScript);
                if (entry == null || entry.Length > 65536)
                    throw new InvalidDataException("The startup report is missing from this setup package.");
                using (var source = new StreamReader(entry.Open()))
                    report = source.ReadToEnd();
            }
        }
        // The command reads only the bundled report script. It never extracts or starts Setup.
        var command = new ProcessStartInfo(PowerShell, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned"
            + " -Command \"& ([scriptblock]::Create([Console]::In.ReadToEnd()))\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using (Process reader = Process.Start(command))
        {
            var output = reader.StandardOutput.ReadToEndAsync();
            var errors = reader.StandardError.ReadToEndAsync();
            using (var input = reader.StandardInput)
                input.Write(report);
            if (!reader.WaitForExit(30000) || !Task.WaitAll(new Task[] { output, errors }, 1000))
                throw new InvalidOperationException("Windows did not finish reading the startup information.");
            if (reader.ExitCode != 0 || String.IsNullOrWhiteSpace(output.Result))
                throw new InvalidOperationException("Windows could not run the bundled startup report.");
            return output.Result.Trim();
        }
    }

    private static bool TryOpen(string shortcut)
    {
        try
        {
            if (!File.Exists(shortcut))
                return false;
            Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static void ShowProgress()
    {
        Exception failure = null;
        bool finished = false;
        using (var window = new Form())
        {
            window.Text = Caption;
            window.StartPosition = FormStartPosition.CenterScreen;
            window.FormBorderStyle = FormBorderStyle.FixedDialog;
            window.ControlBox = false;
            window.ClientSize = new Size(405, 91);
            window.Controls.Add(new Label { Text = "Installing Mochi RGB…", Left = 20, Top = 16, AutoSize = true });
            window.Controls.Add(new ProgressBar { Left = 20, Top = 43, Width = 365, Height = 20, Style = ProgressBarStyle.Marquee });
            window.FormClosing += (sender, args) => { if (!finished) args.Cancel = true; };
            window.Shown += async (sender, args) =>
            {
                try { await Task.Run((Action)Install); }
                catch (Exception error) { failure = error; }
                finally { finished = true; window.Close(); }
            };
            Application.Run(window);
        }
        if (!finished)
            throw new InvalidOperationException("Setup did not report completion.");
        if (failure != null)
            throw new InvalidOperationException(failure.Message, failure);
    }

    private static void Install()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string stage = CreateDirectory(Path.Combine(programFiles, "Mochi RGB Setup " + Guid.NewGuid().ToString("N")));
        try
        {
            ExtractInto(stage);
            string payload = Path.Combine(stage, Product);
            string script = Path.Combine(payload, "setup", "install.ps1");
            var command = new ProcessStartInfo(PowerShell, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File \""
                + script + "\" -ProtectedInstall");
            command.WorkingDirectory = payload;
            command.UseShellExecute = false;
            command.CreateNoWindow = true;
            command.RedirectStandardOutput = true;
            command.RedirectStandardError = true;
            using (Process setup = Process.Start(command))
            {
                var output = setup.StandardOutput.ReadToEndAsync();
                var errors = setup.StandardError.ReadToEndAsync();
                setup.WaitForExit();
                Task.WaitAll(output, errors);
                if (setup.ExitCode != 0)
                    throw new InvalidOperationException(InstallFailure(output.Result, errors.Result));
            }
        }
        finally
        {
            // The generated stage is the only tree this process owns and may remove.
            if (String.Equals(Path.GetDirectoryName(Path.GetFullPath(stage)), Path.GetFullPath(programFiles), StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(stage) && (File.GetAttributes(stage) & FileAttributes.ReparsePoint) == 0)
            {
                try { Directory.Delete(stage, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string InstallFailure(string output, string errors)
    {
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith(SetupError, StringComparison.Ordinal))
                continue;
            try
            {
                string message = Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(SetupError.Length)));
                if (!String.IsNullOrWhiteSpace(message))
                    return FailureSummary(message);
            }
            catch (FormatException) { }
        }
        return FailureSummary(String.IsNullOrWhiteSpace(errors) ? output : errors);
    }

    private static string FailureSummary(string detail)
    {
        var useful = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in detail.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("At ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("+")
                || line.StartsWith("CategoryInfo", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("FullyQualifiedErrorId", StringComparison.OrdinalIgnoreCase))
                break;
            line = Regex.Replace(line, @"^(?:[A-Z]:[\\/].*|[\w.-]+)\.ps1\s*:\s*", "", RegexOptions.IgnoreCase);
            if (line.Length != 0 && seen.Add(line))
                useful.Add(line);
            if (useful.Count == 5)
                break;
        }
        string message = String.Join(Environment.NewLine, useful);
        if (message.Length > 700)
            message = message.Substring(0, 697) + "...";
        return message.Length == 0 ? "Setup stopped before it could finish. Open Startup report for details." : message;
    }

    private static string CreateDirectory(string destination)
    {
        string root = Path.GetFullPath(destination);
        if (Directory.Exists(root) || File.Exists(root))
            throw new IOException("Choose a destination that does not already exist.");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void ExtractInto(string root)
    {
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(Payload))
        {
            if (resource == null)
                throw new InvalidDataException("The setup package is missing its app files. Download it again.");
            using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
                archive.ExtractToDirectory(root);
        }
    }
}
