"""Exercise HTTP startup and shutdown using only a scratch directory and a test port."""
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import ThreadingHTTPServer
from types import SimpleNamespace
from unittest.mock import Mock, patch
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import service


class LocalServiceTest(unittest.TestCase):
    def test_startup_status_preserves_a_cached_answer_if_task_scheduler_times_out(self):
        with (
            patch.object(service, "_app_cache", {"t": 0, "v": {"startup": True}}),
            patch.object(service.subprocess, "run", side_effect=subprocess.TimeoutExpired("schtasks", 4)) as command,
        ):
            self.assertTrue(service.app_status()["startup"])
            self.assertEqual(command.call_args.kwargs["timeout"], 4)
            self.assertTrue(command.call_args.args[0][0].lower().endswith("system32\\schtasks.exe"))

    def test_tray_counts_only_accepted_launches_and_dedupes_scheduler_errors(self):
        accepted = SimpleNamespace(returncode=0, stdout="", stderr="")
        refused = SimpleNamespace(returncode=5, stdout="", stderr="The network address is invalid.\r\n")
        timeout = subprocess.TimeoutExpired("schtasks", 4)
        outcomes = iter((refused, refused, timeout, timeout, accepted))

        def task(action, *_args):
            result = accepted if action == "/Query" else next(outcomes)
            if isinstance(result, Exception):
                raise result
            return result

        with (
            patch.object(service, "S", SimpleNamespace(s={"tray": True}, tray_seen=0)),
            patch.object(service, "_tray", {"tries": 0, "tasks_ok": True}) as tray,
            patch.object(service, "_scheduled_task", side_effect=task),
            patch.object(service, "log") as log,
        ):
            for _ in range(4):
                service.ensure_tray()
                self.assertEqual(tray["tries"], 0)
            self.assertEqual(log.call_count, 2)
            self.assertIn("exit 5", log.call_args_list[0].args[0])
            self.assertIn("network address is invalid", log.call_args_list[0].args[0])
            self.assertIn("timed out", log.call_args_list[1].args[0])
            service.ensure_tray()
            self.assertEqual(tray["tries"], 1)
            self.assertNotIn("run_error", tray)

    @unittest.skipUnless(sys.platform == "win32", "Windows exclusive socket semantics")
    def test_existing_mochi_listener_cannot_be_reused_by_old_release(self):
        with service.MochiHTTPServer(("127.0.0.1", 0), service.Handler) as server:
            with self.assertRaises(OSError):
                ThreadingHTTPServer(server.server_address, service.Handler)
        with ThreadingHTTPServer(("127.0.0.1", 0), service.Handler) as old_server:
            with self.assertRaises(OSError):
                service.MochiHTTPServer(old_server.server_address, service.Handler)

    def test_bind_failure_does_not_initialize_or_create_data_for_an_inactive_copy(self):
        with (
            tempfile.TemporaryDirectory() as scratch,
            patch.object(service, "DATA", str(Path(scratch) / "absent")),
            patch.object(service, "MochiHTTPServer", side_effect=OSError("test address busy")),
            patch.object(service, "run_service") as run,
            patch.object(service, "log") as log,
            patch.object(sys, "stderr", io.StringIO()) as err,
        ):
            self.assertEqual(service.main(), 1)
            self.assertIn("127.0.0.1", err.getvalue())
            self.assertIn("test address busy", err.getvalue())
            self.assertFalse(Path(service.DATA).exists())
            log.assert_not_called()
            run.assert_not_called()

    def test_bind_failure_is_reported_in_an_existing_installation_log(self):
        with (
            tempfile.TemporaryDirectory() as scratch,
            patch.object(service, "DATA", scratch),
            patch.object(service, "MochiHTTPServer", side_effect=OSError("another listener")),
            patch.object(service, "log") as log,
            patch.object(sys, "stderr", None),
        ):
            self.assertEqual(service.main(), 1)
            log.assert_called_once()
            self.assertIn("another listener", log.call_args.args[0])

    def test_http_health_and_quit_drains_hardware_before_releasing_port(self):
        real_server = service.MochiHTTPServer
        server_ready, cleanup_started, release_device = (threading.Event() for _ in range(3))
        stop, requested = threading.Event(), threading.Event()
        hosts = set()
        port = []
        result = []
        device = Mock()
        state = SimpleNamespace(lock=threading.RLock(), devices=[device], gpu_fans=None, kraken=None)

        def finish_frame():
            cleanup_started.set()
            release_device.wait(4)

        state.threads = [Mock(**{"join.side_effect": finish_frame})]

        def create_server(address, handler):
            server = real_server(address, handler)
            port.append(server.server_address[1])
            hosts.add(f"127.0.0.1:{port[0]}")
            server_ready.set()
            return server

        with (
            tempfile.TemporaryDirectory() as scratch,
            patch.object(service, "DATA", scratch),
            patch.object(service, "PORT", 0),
            patch.object(service, "HOSTS", hosts),
            patch.object(service, "STOP", stop),
            patch.object(service, "SHUTDOWN_REQUESTED", requested),
            patch.object(service, "S", state),
            patch.object(service, "PHONE"),
            patch.object(service, "log"),
            patch.object(service, "MochiHTTPServer", side_effect=create_server),
            patch.object(service, "run_service", side_effect=lambda: stop.wait(8)),
        ):
            worker = threading.Thread(target=lambda: result.append(service.main()), daemon=True)
            worker.start()
            try:
                self.assertTrue(server_ready.wait(4))
                url = f"http://127.0.0.1:{port[0]}"
                opener = build_opener(ProxyHandler({}))
                with opener.open(url + "/", timeout=4) as response:
                    self.assertEqual(response.status, 200)
                    self.assertIn(b"Mochi RGB", response.read())
                with opener.open(url + "/api/health", timeout=4) as response:
                    health = json.load(response)
                self.assertEqual(health, {"ok": True, "version": service.VERSION, "devices": 1,
                                          "pid": os.getpid(), "root": os.path.normcase(service.HERE),
                                          "data": os.path.normcase(scratch), "stopping": False})
                quit_request = Request(url + "/api/quit", b"{}", {"X-Mochi": "1", "Content-Type": "application/json"})
                with opener.open(quit_request, timeout=4) as response:
                    self.assertEqual(response.status, 200)
                self.assertTrue(cleanup_started.wait(4))
                device.close.assert_not_called()
                with opener.open(url + "/api/health", timeout=4) as response:
                    self.assertIs(json.load(response)["stopping"], True)
                update = Request(url + "/api/settings", b"{}", {"X-Mochi": "1"})
                with self.assertRaises(HTTPError) as unavailable:
                    opener.open(update, timeout=4)
                self.assertEqual(unavailable.exception.code, 503)
                unavailable.exception.close()
            finally:
                release_device.set()
                stop.set()
                worker.join(4)

        device.close.assert_called_once()
        self.assertFalse(worker.is_alive())
        self.assertEqual(result, [0])
        with real_server(("127.0.0.1", port[0]), service.Handler):
            pass


if __name__ == "__main__":
    unittest.main()
