"""Exercise the desktop startup check without launching any installed task."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import socket
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch
from urllib.error import URLError

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import startup


@contextmanager
def fixture(payload, status=200):
    paths = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            paths.append(self.path)
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            if status == 302:
                self.send_header("Location", "/api/state")
            self.end_headers()
            self.wfile.write(json.dumps(payload).encode())

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield server.server_port, paths
        finally:
            server.shutdown()
            thread.join(2)


class StartupHealthTest(unittest.TestCase):
    def test_health_uses_direct_lightweight_route_and_owned_response(self):
        payload = {"ok": True, "version": "2.4.1", "devices": 0, "pid": 41,
                   "root": startup.ROOT, "stopping": False}
        with patch.dict("os.environ", {"HTTP_PROXY": "http://127.0.0.1:1", "NO_PROXY": ""}):
            with fixture(payload) as (port, paths):
                self.assertEqual(startup.health(port=port).state, "ready")
                self.assertEqual(paths, ["/api/health"])
        payload["stopping"] = True
        with fixture(payload) as (port, _):
            self.assertEqual(startup.health(port=port).state, "stopping")

    def test_wrong_root_legacy_and_redirect_are_not_ready(self):
        payload = {"ok": True, "version": "2.4", "devices": 0}
        with fixture(payload) as (port, _):
            self.assertEqual(startup.health(port=port).state, "other")
        payload.update(root=r"C:\Different Mochi RGB", pid=3, stopping=False)
        with fixture(payload) as (port, _):
            self.assertEqual(startup.health(port=port).state, "other")
        with fixture(payload, status=302) as (port, paths):
            self.assertEqual(startup.health(port=port).state, "invalid")
            self.assertEqual(paths, ["/api/health"])

    def test_timeout_and_refusal_are_distinct(self):
        with patch.object(startup, "build_opener") as opener:
            opener.return_value.open.side_effect = URLError(TimeoutError())
            self.assertEqual(startup.health().state, "timeout")
            opener.return_value.open.side_effect = URLError(ConnectionRefusedError())
            self.assertEqual(startup.health().state, "refused")

    def test_closed_loopback_port_is_recognized_as_refused(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as unopened:
            unopened.bind(("127.0.0.1", 0))
            self.assertEqual(startup.health(port=unopened.getsockname()[1]).state, "refused")

    def test_scheduler_is_called_once_after_refusal_and_not_on_timeout(self):
        with (patch.object(startup, "health", side_effect=map(startup.Status, ("refused", "refused", "ready"))),
              patch.object(startup, "start_task", return_value=startup.Status("starting")) as start,
              patch.object(startup.time, "sleep")):
            self.assertEqual(startup.ensure_running().state, "ready")
            self.assertEqual(start.call_count, 1)
        with (patch.object(startup, "health", return_value=startup.Status("timeout")),
              patch.object(startup, "start_task") as start):
            self.assertEqual(startup.ensure_running(wait=0).state, "timeout")
            start.assert_not_called()

    def test_task_must_match_the_installed_runtime_and_script(self):
        template = ('<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">'
                    '<Actions><Exec><Command>{command}</Command><Arguments>{args}</Arguments>'
                    '</Exec></Actions></Task>')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            runtime = root / "runtime"
            runtime.mkdir()
            python = runtime / "pythonw.exe"
            python.touch()
            script = f'-I -B "{root / "service.py"}"'
            match = template.format(command=python, args=script).encode("utf-16")
            self.assertTrue(startup._own_task(match, str(root)))
            schtasks_xml = '<?xml version="1.0" encoding="UTF-16"?>' + template.format(command=python, args=script)
            self.assertTrue(startup._own_task(schtasks_xml.encode("mbcs"), str(root)))
            unknown = template.format(command=root / "elsewhere" / "pythonw.exe", args=script).encode()
            self.assertFalse(startup._own_task(unknown, str(root)))
            other = template.format(command=python, args=r'-I -B "C:\Other\service.py"').encode()
            self.assertFalse(startup._own_task(other, str(root)))


if __name__ == "__main__":
    unittest.main()
