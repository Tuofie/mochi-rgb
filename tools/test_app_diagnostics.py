"""Exercise the diagnostics monitor without touching connected hardware."""
from pathlib import Path
import sys
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import app_diagnostics as diag
import service


class DiagnosticsTest(unittest.TestCase):
    def setUp(self):
        self.inventory_reads = 0
        self.logs = []
        self.checks = [diag.check("settings", "Settings", "ok", "Settings file is readable.")]
        self.monitor = diag.Monitor("test", lambda: self.checks, self.inventory, self.logs.append)

    def inventory(self):
        self.inventory_reads += 1
        return {"items": [{"name": "Sample RGB", "status": "detected"}], "sources": {"usb": "ok"}}

    def test_render_catalog_and_report_real_renderer_errors(self):
        self.assertEqual(diag.effect_check()["status"], "ok")
        with patch.object(diag.effects, "render", return_value=(0, -1, 0)):
            check = diag.effect_check()
        self.assertEqual(check["status"], "error")
        self.assertIn("Static", check["message"])

    def test_check_and_inventory_results_are_independent(self):
        self.assertEqual(self.monitor.snapshot([], [])["status"], "pending")
        self.assertTrue(self.monitor.run("check"))
        self.assertEqual(self.inventory_reads, 0)
        self.assertTrue(self.monitor.run("discover"))
        snapshot = self.monitor.snapshot([], [])
        self.assertEqual(snapshot["status"], "ok")
        self.assertEqual(snapshot["inventory"]["items"][0]["status"], "detected")
        self.assertIsNotNone(snapshot["inventory"]["scan_at"])

    def test_incomplete_scan_preserves_last_known_inventory_and_is_reported(self):
        self.monitor.run("discover")
        previous = self.monitor.snapshot([], [])["inventory"]
        self.monitor.discover = lambda: (_ for _ in ()).throw(OSError("inventory offline"))
        self.monitor.run("discover")
        snapshot = self.monitor.snapshot([], [])
        self.assertEqual(snapshot["inventory"], previous)
        self.assertEqual(snapshot["status"], "warning")

    def test_partial_inventory_still_publishes_the_discovered_devices(self):
        self.monitor.discover = lambda: {"items": [{"name": "Sample RGB"}], "sources": {"usb": "partial"}}
        self.monitor.run("discover")
        snapshot = self.monitor.snapshot([], [])
        self.assertEqual(snapshot["status"], "warning")
        self.assertEqual(snapshot["inventory"]["items"], [{"name": "Sample RGB"}])

    def test_status_changes_are_logged_once_and_sleep_does_not_raise_an_alarm(self):
        self.monitor.run("discover")
        self.checks = [diag.check("settings", "Settings", "warning", "Read failed.")]
        self.monitor.run("check")
        self.monitor.run("check")
        self.assertEqual(len(self.logs), 1)
        self.checks = [diag.check("settings", "Settings", "ok", "Settings file is readable.")]
        self.monitor.run("check")
        self.assertEqual(len(self.logs), 2)
        self.assertEqual(self.monitor.snapshot([{"status": "paused"}], [])["status"], "ok")
        self.assertEqual(self.monitor.snapshot([{"status": "attention"}], [])["status"], "warning")

    def test_automatic_worker_and_single_flight(self):
        started, finish, stop = threading.Event(), threading.Event(), threading.Event()

        def discover():
            started.set()
            finish.wait(2)
            return self.inventory()

        self.monitor.discover = discover
        worker = self.monitor.start(stop)
        try:
            self.assertTrue(started.wait(2))
            self.assertEqual(self.monitor.snapshot([], [])["busy"], "discover")
            self.assertFalse(self.monitor.run("check", background=True))
        finally:
            stop.set()
            finish.set()
            worker.join(2)
        self.assertFalse(worker.is_alive())
        self.assertEqual(self.inventory_reads, 1)

    def test_screen_health_requires_a_current_delivery(self):
        selection = ("web", "http://fixture/screen")
        worker = SimpleNamespace(is_alive=lambda: True, stop_flag=False, error="", _screen_request=selection,
                                 screen_delivery=(("web", "http://fixture/old"), time.monotonic()))
        self.assertEqual(service._screen_check(worker, True)["status"], "pending")
        worker.screen_delivery = (selection, time.monotonic() - 30)
        self.assertEqual(service._screen_check(worker, True)["status"], "warning")
        worker.screen_delivery = (selection, time.monotonic())
        self.assertEqual(service._screen_check(worker, True)["status"], "ok")

    def test_automatic_kraken_recovery_respects_existing_ownership(self):
        state = service.State()
        state.s = {**service.DEFAULTS, "kraken_owned": True}
        old = state.kraken = SimpleNamespace(is_alive=lambda: False)
        stale_device = SimpleNamespace(name="NZXT Kraken ring", w=old)
        state.devices = [stale_device]
        ready = threading.Event()
        ready.set()
        commands = []
        worker = SimpleNamespace(is_alive=lambda: True, start=lambda: None, ready=ready, error="",
                                 send=lambda *args: commands.append(args), fan_channels=[])
        with (patch.object(service, "S", state), patch.object(service, "STOP", threading.Event()),
              patch.object(service, "SHUTDOWN_REQUESTED", threading.Event()),
              patch.object(service, "rival_apps", return_value=["NZXT CAM"]) as rivals,
              patch.object(service.engine, "close_cam") as close_cam,
              patch.object(service.engine, "KrakenWorker", return_value=worker),
              patch.object(service.adapters, "KrakenRingAdapter", return_value="replacement"),
              patch.object(service, "start_device", side_effect=lambda dev: state.devices.append(dev)),
              patch.object(service, "apply_screen") as apply_screen, patch.object(state, "save") as save):
            self.assertFalse(service.take_kraken(automatic=True))
            self.assertEqual(state.devices, [stale_device])
            rivals.return_value = []
            state.s["kraken_owned"] = False
            self.assertFalse(service.take_kraken(automatic=True))
            state.s["kraken_owned"] = True
            state.dark.add("sleep")
            self.assertFalse(service.take_kraken(automatic=True))
            state.dark.clear()
            self.assertTrue(service.take_kraken(automatic=True))
        self.assertEqual(state.devices, ["replacement"])
        self.assertIs(state.kraken, worker)
        self.assertEqual(commands, [("curves", service.COOLING[state.s["cooling"]], service.FANS[state.s["fans"]]),
                                    ("brightness", state.s["screen_brightness"])])
        apply_screen.assert_called_once()
        close_cam.assert_not_called()
        save.assert_not_called()


if __name__ == "__main__":
    unittest.main()
