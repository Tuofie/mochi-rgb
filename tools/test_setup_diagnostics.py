"""Compile Setup with a read-only fixture payload and check the installer diagnostics."""
from pathlib import Path
import os
import subprocess
import tempfile
import unittest
import zipfile


SETUP = Path(__file__).resolve().parents[1] / "release" / "setup"
COMPILER = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
FIXTURE = r"""
using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal static class DiagnosticFixture
{
    private static object Call(string method, params object[] values)
    {
        return typeof(Setup).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, values);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "failure")
        {
            string legacy = "C:\\Program Files\\Mochi RGB\\setup\\install.ps1 : Startup task conflict.\n"
                + "Another installation owns the scheduled task MochiRGB Tray\n"
                + "Another installation owns the scheduled task MochiRGB Tray\n"
                + "At C:\\private\\install.ps1:195 char:9\n+ throw Error\n"
                + "CategoryInfo: hidden\nFullyQualifiedErrorId: hidden";
            string expected = "The MochiRGB Tray task points to another Windows account.";
            string notice = "MOCHI_SETUP_ERROR " + Convert.ToBase64String(Encoding.UTF8.GetBytes(expected));
            Console.WriteLine(Call("InstallFailure", "Private output\n" + notice, legacy));
            Console.WriteLine(Call("InstallFailure", "", legacy));
            return 0;
        }
        if (args[0] == "report")
        {
            Console.WriteLine(Call("ReadDiagnostics"));
            return 0;
        }
        if (args[0] == "choice")
        {
            if (!Environment.UserInteractive)
                return 77;
            using (var timer = new Timer { Interval = 25 })
            {
                timer.Tick += (sender, e) =>
                {
                    var window = Application.OpenForms.Cast<Form>().FirstOrDefault();
                    if (window == null)
                        return;
                    window.Opacity = 0;
                    var buttons = window.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>();
                    Console.WriteLine(String.Join(", ", buttons.Select(button => button.Text)));
                    window.DialogResult = DialogResult.Cancel;
                    window.Close();
                };
                timer.Start();
                Call("ShowChoices", "Mochi RGB fixture", "Setup is waiting for a choice.", "Install");
            }
            return 0;
        }
        if (args[0] == "diagnose")
        {
            if (!Environment.UserInteractive)
                return 77;
            using (var timer = new Timer { Interval = 25 })
            {
                timer.Tick += (sender, e) =>
                {
                    var window = Application.OpenForms.Cast<Form>().FirstOrDefault();
                    if (window == null)
                        return;
                    if (window.Opacity != 0)
                        window.Opacity = 0;
                    var box = window.Controls.OfType<TextBox>().Single();
                    if (box.Text.StartsWith("Reading the local service", StringComparison.Ordinal))
                        return;
                    var copy = window.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                        .Single(button => button.Text == "Copy report");
                    Console.WriteLine(window.Text);
                    Console.WriteLine(box.ReadOnly && copy.Enabled ? "Copyable read-only report" : "Report unavailable");
                    window.DialogResult = DialogResult.Cancel;
                    window.Close();
                };
                timer.Start();
                return (int)Call("Main", new object[] { new[] { "--diagnose" } });
            }
        }
        return 2;
    }
}
"""


@unittest.skipUnless(COMPILER.is_file(), "Windows .NET Framework C# compiler unavailable")
class SetupDiagnosticsTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory(prefix="mochi-setup-diagnostics-test-")
        cls.addClassCleanup(folder.cleanup)
        root = Path(folder.name)
        cls.fixture = root / "fixture.exe"
        source = root / "fixture.cs"
        source.write_text(FIXTURE, encoding="utf-8")
        payload = root / "payload.zip"
        report = "Check Mochi RGB Startup.ps1"
        with zipfile.ZipFile(payload, "w") as archive:
            archive.write(SETUP / report, f"Mochi RGB/setup/{report}")
        result = subprocess.run(
            [str(COMPILER), "/nologo", "/target:exe", "/platform:x64", "/main:DiagnosticFixture",
             f"/out:{cls.fixture}", f"/resource:{payload},MochiRGB.Payload.zip",
             "/reference:System.IO.Compression.dll", "/reference:System.IO.Compression.FileSystem.dll",
             "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
             str(SETUP / "Setup.cs"), str(source)],
            capture_output=True, text=True, timeout=30,
        )
        if result.returncode:
            raise RuntimeError(result.stdout + result.stderr)

    def run_fixture(self, command):
        result = subprocess.run([str(self.fixture), command], capture_output=True, text=True, timeout=35,
                                creationflags=subprocess.CREATE_NO_WINDOW, cwd=self.fixture.parent)
        if result.returncode == 77:
            self.skipTest("Windows forms are unavailable without an interactive desktop")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result.stdout

    def test_error_keeps_the_task_name_and_hides_stack_and_private_output(self):
        text = self.run_fixture("failure")
        self.assertIn("The MochiRGB Tray task points to another Windows account.", text)
        self.assertIn("Startup task conflict.", text)
        self.assertEqual(text.count("Another installation owns the scheduled task MochiRGB Tray"), 1)
        self.assertNotIn("private", text.lower())
        self.assertNotIn("CategoryInfo", text)
        self.assertNotIn("FullyQualifiedErrorId", text)

    def test_embedded_report_opens_without_extracting_or_starting_setup(self):
        before = set(self.fixture.parent.iterdir())
        text = self.run_fixture("report")
        self.assertIn("Mochi RGB startup report", text)
        self.assertIn("Scheduled tasks", text)
        self.assertIn("Installations", text)
        self.assertEqual(set(self.fixture.parent.iterdir()), before)

    def test_welcome_exposes_startup_report_before_install(self):
        text = self.run_fixture("choice")
        self.assertIn("Close, Startup report, Install", text)

    def test_diagnose_command_displays_copyable_report(self):
        text = self.run_fixture("diagnose")
        self.assertIn("Mochi RGB startup report", text)
        self.assertIn("Copyable read-only report", text)


if __name__ == "__main__":
    unittest.main()
