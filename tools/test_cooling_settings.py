"""Exercise cooling settings against an inert Kraken transport."""
from io import BytesIO
import json
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, mock_open, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import service


class CoolingSettingsTest(unittest.TestCase):
    def test_rejects_unknown_presets_before_changing_any_state(self):
        for invalid in ({"pump": "Silent"}, {"fans": []}, {"gpu_fans": "Unknown"}):
            with self.subTest(invalid=invalid):
                settings = {**service.DEFAULTS}
                worker = Mock()
                state = SimpleNamespace(s=settings, lock=service.threading.RLock(), save=Mock(), kraken=worker)
                original = settings.copy()
                with patch.object(service, "S", state), self.assertRaises(ValueError):
                    service.route("/api/cooling", {"fans": "Performance", **invalid})
                self.assertEqual(state.s, original)
                state.save.assert_not_called()
                worker.send.assert_not_called()

    def test_malformed_requests_return_http_400_and_empty_changes_are_noops(self):
        worker = Mock()
        state = SimpleNamespace(s={**service.DEFAULTS}, lock=service.threading.RLock(), save=Mock(), kraken=worker)
        requests = ((b'[]', 400), (b'null', 400), (b'"Quiet"', 400), (b'{broken', 400),
                    (b'{"pump":"Unknown"}', 400), (b'{}', 200), (b'{"unrelated":"value"}', 200))
        with patch.object(service, "S", state), patch.object(service, "log") as log:
            for body, status in requests:
                with self.subTest(body=body):
                    handler = object.__new__(service.Handler)
                    handler.path = "/api/cooling"
                    handler.headers = {"Host": next(iter(service.HOSTS)), "X-Mochi": "1", "Content-Length": str(len(body))}
                    handler.rfile = BytesIO(body)
                    handler._send = Mock()
                    handler.do_POST()
                    self.assertEqual(handler._send.call_args.args[0], status)
        log.assert_not_called()
        self.assertEqual(state.s, service.DEFAULTS)
        state.save.assert_not_called()
        worker.send.assert_not_called()

    def test_supported_presets_persist_and_dispatch_the_existing_curves(self):
        worker = Mock()
        state = SimpleNamespace(s={**service.DEFAULTS}, lock=service.threading.RLock(), save=Mock(), kraken=worker)
        with patch.object(service, "S", state):
            service.route("/api/cooling", {"pump": "Quiet", "fans": "Full speed", "gpu_fans": "Performance"})
        self.assertEqual((state.s["cooling"], state.s["fans"], state.s["gpu_fans"]),
                         ("Quiet", "Full speed", "Performance"))
        state.save.assert_called_once()
        self.assertEqual(worker.fan_curve, service.FANS["Full speed"])
        worker.send.assert_called_once_with("curves", service.COOLING["Quiet"], service.FANS["Full speed"])

    def test_startup_preserves_supported_settings_and_recovers_invalid_legacy_values(self):
        saved = {"cooling": "Quiet", "fans": "Removed", "gpu_fans": ["Unavailable"], "brightness": 58}
        with patch("builtins.open", mock_open(read_data=json.dumps(saved))):
            settings = service.State().s
        self.assertEqual((settings["cooling"], settings["fans"], settings["gpu_fans"], settings["brightness"]),
                         ("Quiet", "Balanced", "Auto", 58))

    def test_failed_save_keeps_the_confirmed_presets_and_never_dispatches(self):
        worker = Mock()
        save = Mock(side_effect=OSError("disk unavailable"))
        state = SimpleNamespace(s={**service.DEFAULTS}, lock=service.threading.RLock(), save=save, kraken=worker)
        with patch.object(service, "S", state), self.assertRaises(OSError):
            service.route("/api/cooling", {"pump": "Quiet", "fans": "Silent"})
        self.assertEqual((state.s["cooling"], state.s["fans"]), ("Balanced", "Balanced"))
        worker.send.assert_not_called()


if __name__ == "__main__":
    unittest.main()
