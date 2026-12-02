"""Run the startup report against real HTTP fixtures without starting Mochi RGB."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import os
import subprocess
import threading
import unittest


REPORT = Path(__file__).resolve().parents[1] / "release" / "setup" / "Check Mochi RGB Startup.ps1"


@contextmanager
def http_fixture(code, body, headers=None):
    paths = []
    response_headers = {"Content-Type": "application/json", **(headers or {})}

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            paths.append(self.path)
            self.send_response(code)
            for key, value in response_headers.items():
                self.send_header(key, value)
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        try:
            yield server.server_port, paths
        finally:
            server.shutdown()
            worker.join(3)


def run_report(port, prelude=None):
    env = {**os.environ, "HTTP_PROXY": "http://127.0.0.1:2", "HTTPS_PROXY": "http://127.0.0.1:2", "NO_PROXY": ""}
    command = ["-File", str(REPORT), "-Port", str(port)]
    if prelude:
        command = ["-Command", prelude + "\n& '" + str(REPORT).replace("'", "''") + f"' -Port {port}"]
    result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", *command],
                            capture_output=True, text=True, timeout=25, check=True, env=env)
    return result.stdout


class StartupReportTest(unittest.TestCase):
    def test_matching_health_check_uses_ipv4_and_reports_version(self):
        with http_fixture(200, b'{"ok":true,"version":"12.4","devices":2}') as (port, requests):
            output = run_report(port)
        self.assertIn(f"127.0.0.1:{port}/api/health", output)
        self.assertIn("Mochi RGB 12.4 reported healthy (2 devices)", output)
        self.assertEqual(requests, ["/api/health"])
        self.assertIn("TCP listeners", output)
        self.assertIn("Scheduled tasks", output)
        self.assertIn("Installations", output)
        self.assertNotIn("HTTP_PROXY", output)

    def test_foreign_response_body_is_never_repeated(self):
        with http_fixture(200, b'{"ok":true,"secret":"private body"}') as (port, _):
            output = run_report(port)
        self.assertIn("HTTP 200, expected Mochi RGB health data was missing", output)
        self.assertNotIn("private body", output)
        self.assertNotIn("reported healthy", output)

    def test_wrong_http_content_type_matches_launchers_refusal(self):
        with http_fixture(200, b'{"ok":true,"version":"2.4.1","devices":0}', {"Content-Type": "text/plain"}) as (port, _):
            output = run_report(port)
        self.assertIn("HTTP 200, expected Mochi RGB health data was missing", output)

    def test_redirect_is_reported_without_following_it(self):
        with http_fixture(302, b"", {"Location": "/unexpected"}) as (port, requests):
            output = run_report(port)
        self.assertIn("HTTP 302, expected Mochi RGB health data was missing", output)
        self.assertEqual(requests, ["/api/health"])

    def test_shutting_down_service_is_not_labelled_ready(self):
        with http_fixture(200, b'{"ok":true,"version":"2.4.1","devices":3,"pid":812,"stopping":true}') as (port, _):
            output = run_report(port)
        self.assertIn("Mochi RGB 2.4.1 is shutting down (reported PID 812)", output)
        self.assertNotIn("reported healthy", output)

    def test_listener_command_and_task_report_exclude_profile_names_and_extra_arguments(self):
        fixture = r"""
function Get-NetTCPConnection {
    param($State)
    [pscustomobject]@{LocalPort=49221; LocalAddress='::'; OwningProcess=154321}
}
function Get-CimInstance {
    [CmdletBinding()] param($ClassName, $Filter)
    $runtime = "$env:USERPROFILE\Tools\MochiRGB\runtime\pythonw.exe"
    $entry = "$env:USERPROFILE\Tools\MochiRGB\service.py"
    [pscustomobject]@{ExecutablePath=$runtime; CommandLine=('"'+$runtime+'" -I -B "'+$entry+'" --token quiet-secret')}
}
function Get-ScheduledTask {
    [CmdletBinding()] param($TaskPath, $TaskName)
    if ($TaskName -eq 'MochiRGB Tray') {
        Write-Error 'fixture missing' -Category ObjectNotFound
    } else {
        $script = "$env:USERPROFILE\Tools\MochiRGB\app\MochiRGB.ps1"
        $current = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $other = if ($current -eq 'S-1-5-18') { 'S-1-5-19' } else { 'S-1-5-18' }
        [pscustomobject]@{State='Ready'; Principal=@{UserId=$other}; Actions=@(@{Execute='powershell.exe'; Arguments=('-NoProfile -STA -File "'+$script+'" quiet-task-secret')})}
    }
}
function Get-ScheduledTaskInfo {
    [CmdletBinding()] param($TaskPath, $TaskName)
    [pscustomobject]@{LastTaskResult=2147942402; LastRunTime=[datetime]'2026-11-20T10:20:30'}
}
"""
        output = run_report(49221, fixture)
        self.assertIn("[::]:49221 (PID 154321)", output)
        self.assertIn('Mochi command: %USERPROFILE%\\Tools\\MochiRGB\\runtime\\pythonw.exe -I -B', output)
        self.assertIn("MochiRGB: Ready", output)
        self.assertIn("Runs as a different Windows account or service.", output)
        self.assertIn("2147942402 (0x80070002)", output)
        self.assertIn("MochiRGB Tray: not found", output)
        self.assertIn('Action: powershell.exe -NoProfile -STA -File "%USERPROFILE%\\Tools\\MochiRGB', output)
        self.assertNotIn("quiet-secret", output)
        self.assertNotIn("quiet-task-secret", output)
        self.assertNotIn("S-1-5-", output)


if __name__ == "__main__":
    unittest.main()
