"""Exercise diagnostic retry state with fake lighting transports."""

from pathlib import Path
from types import SimpleNamespace
from unittest import TestCase, main
from unittest.mock import Mock, patch
import sys
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import adapters
import engine
import service


class Fixture:
    name, kind, leds, fps, keepalive = "Fixture", "accessory", 1, 20, None
    zones = [("Light", 0, 1)]
    natives = ()

    def __init__(self):
        self.frame = Mock()
        self.reconnect = Mock()


class DeviceHealthTests(TestCase):
    def setUp(self):
        self.state = service.State()
        self.state.s = {**service.DEFAULTS, "effect": "Static", "color": "#FF0000", "brightness": 100}
        self.state.save = Mock()
        self.dev = Fixture()
        self.state.devices = [self.dev]
        for target, attr, value in ((service, "S", self.state), (service, "reapply_hw", Mock()),
                                    (service, "log", Mock())):
            self.enterContext(patch.object(target, attr, value))

    def lighting_tick(self, dev=None):
        stop = threading.Event()
        with patch.object(service, "STOP", stop), patch.object(stop, "wait", side_effect=lambda _: stop.set()):
            service.device_loop(dev or self.dev)

    def test_faulty_device_queues_once_and_reapplies_saved_look(self):
        self.state.errors[self.dev.name] = "Previous adapter error"
        self.assertTrue(service.queue_diagnostic_recovery(self.dev.name))
        self.assertFalse(service.queue_diagnostic_recovery(self.dev.name))
        self.dev.reconnect.assert_not_called()
        self.dev.frame.assert_not_called()
        row = service.diagnostic_device_rows()[0][0]
        self.assertEqual(row["status"], "queued")
        self.assertIsNone(row["last_success"])
        self.lighting_tick()
        self.dev.reconnect.assert_called_once()
        self.dev.frame.assert_called_once_with([(255, 0, 0)])
        rows, events = service.diagnostic_device_rows()
        self.assertEqual(rows[0]["status"], "ready")
        self.assertIsNotNone(rows[0]["last_success"])
        self.assertEqual([e["status"] for e in events], ["sent", "queued"])
        self.state.save.assert_not_called()

    def test_failed_retry_keeps_transport_error_and_history(self):
        self.assertTrue(service.queue_diagnostic_recovery(self.dev.name))
        self.dev.frame.side_effect = OSError("fixture not connected")
        self.lighting_tick()
        rows, events = service.diagnostic_device_rows()
        self.assertEqual(rows[0]["status"], "attention")
        self.assertIsNotNone(rows[0]["last_error"])
        self.assertEqual(events[0]["status"], "failed")
        self.assertIsNone(rows[0]["last_success"])

    def test_sleep_leaves_manual_retry_queued(self):
        self.state.dark.add("sleep")
        self.state.errors[self.dev.name] = "Previous adapter error"
        self.assertTrue(service.queue_diagnostic_recovery(self.dev.name))
        self.lighting_tick()
        self.dev.reconnect.assert_not_called()
        self.dev.frame.assert_called_once_with([(0, 0, 0)])
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "queued")
        self.state.dark.clear()
        self.state.errors[self.dev.name] = "Previous adapter error"
        self.lighting_tick()
        self.dev.reconnect.assert_called_once()

    def test_retry_does_not_move_to_a_replacement_adapter(self):
        self.assertTrue(service.queue_diagnostic_recovery(self.dev.name))
        replacement = Fixture()
        self.state.devices = [replacement]
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "idle")
        with self.assertRaises(ValueError):
            service.queue_diagnostic_recovery("No such device")

    def test_active_probe_keeps_recovery_queued(self):
        now = time.monotonic()
        self.state.lighting_probes[self.dev.name] = service.lighting_diag.Probe(
            1, "Static", now, now + 5, 25
        )
        self.state.errors[self.dev.name] = "Previous adapter error"
        self.assertTrue(service.queue_diagnostic_recovery(self.dev.name))
        self.lighting_tick()
        self.dev.reconnect.assert_not_called()
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "queued")

    def test_idle_uses_last_delivery_without_treating_age_as_a_fault(self):
        self.state.device_health.observation(self.dev).last_success = time.time() - 3600
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "ready")

    def test_ring_waits_for_its_new_native_send_and_ignores_old_delivery(self):
        worker = engine.KrakenWorker()
        ring = adapters.KrakenRingAdapter(worker)
        self.state.devices = [ring]
        self.state.s["tune"] = {ring.name: {"effect": "native:Pulse"}}
        worker.ring_delivery = ("Pulse", time.monotonic(), None)
        worker.ring_replay_delivery = (0, worker.ring_delivery)
        self.assertTrue(service.queue_diagnostic_recovery(ring.name))
        self.lighting_tick(ring)
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "awaiting_transport")
        mock = SimpleNamespace(ring_effect=Mock())
        with patch.object(engine.time, "sleep", lambda _: setattr(worker, "stop_flag", True)):
            worker._lights(mock, None)
        mock.ring_effect.assert_called_once()
        rows, events = service.diagnostic_device_rows()
        self.assertEqual(rows[0]["status"], "ready")
        self.assertEqual(events[0]["status"], "sent")

    def test_fan_requires_fresh_delivery_on_every_channel(self):
        worker = engine.KrakenWorker()
        worker.fan_accessories = {0: [0x19], 1: [0x19]}
        fan = adapters.FanLightsAdapter(worker, [0, 1])
        self.state.devices = [fan]
        self.assertTrue(service.queue_diagnostic_recovery(fan.name))
        self.lighting_tick(fan)
        now = time.monotonic()
        worker.fan_replay_delivery = {0: (1, ("Direct frame", now, None)), 1: (0, ("Direct frame", now, None))}
        self.assertEqual(service.diagnostic_device_rows()[0][0]["status"], "awaiting_transport")
        worker.fan_replay_delivery[1] = (1, ("Direct frame", now, "OSError: fixture disconnect"))
        self.assertEqual(service.diagnostic_device_rows()[1][0]["status"], "failed")

    def test_stopped_nzxt_worker_is_attention_even_after_success(self):
        worker = engine.KrakenWorker()
        ring = adapters.KrakenRingAdapter(worker)
        self.state.devices = [ring]
        worker.ring_delivery = ("Direct frame", time.monotonic(), None)
        worker.ready.set()
        rows, _ = service.diagnostic_device_rows()
        self.assertEqual(rows[0]["status"], "attention")
        self.assertIsNotNone(rows[0]["last_success"])


if __name__ == "__main__":
    main()
