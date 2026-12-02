"""Cooling renders measured readings only, including a connected fan at 0 RPM."""
from pathlib import Path
from types import SimpleNamespace
from unittest import TestCase, main
from unittest.mock import patch
import json
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import fan_sensors


class FanSensorsTest(TestCase):
    def test_empty_and_unusable_wmi_data_do_not_create_cards(self):
        for stdout in (b"not JSON", b"{}", b"[]", b""):
            with self.subTest(stdout=stdout), patch.object(
                fan_sensors.subprocess, "run", return_value=SimpleNamespace(stdout=stdout)
            ):
                self.assertEqual(fan_sensors.board_fans(), [])

    def test_wmi_accepts_zero_and_excludes_invalid_values(self):
        rows = [
            {"id": "/lpc/test/fan/1", "name": "Chassis Fan", "rpm": 640.5, "detail": "LibreHardwareMonitor"},
            {"id": "/lpc/test/fan/2", "name": "CPU Fan", "rpm": 0},
            {"id": "/lpc/test/fan/3", "name": "Invalid Fan", "rpm": -1},
            {"id": "/lpc/test/fan/4", "name": "", "rpm": 900},
        ]
        output = SimpleNamespace(stdout=json.dumps(rows).encode())
        with patch.object(fan_sensors.subprocess, "run", return_value=output):
            self.assertEqual([f["rpm"] for f in fan_sensors.board_fans()], [640, 0])

    def test_cooling_cards_filter_inactive_ports_and_stale_samples(self):
        worker = SimpleNamespace(
            is_alive=lambda: True,
            status={"pump_rpm": 2940, "pump_duty": 99, "fan_rpm": 0, "fan_duty": 0},
            status_at=40, fan_status_at=40,
            fan_status=[
                {"mode": "PWM", "rpm": 0, "duty": 0},
                {"mode": "none", "rpm": 0, "duty": 34},
                {"mode": "DC", "rpm": 670, "duty": 34},
            ],
            fan_accessories={0: [0x1D], 1: [0x17]},
        )
        with patch.object(fan_sensors.time, "monotonic", return_value=50):
            cards = fan_sensors.telemetry(worker, {"fans": [0]}, [])
        self.assertEqual([(f["id"], f["rpm"], f["pct"]) for f in cards], [
            ("kraken:pump", 2940, 99), ("kraken:radiator", 0, 0),
            ("nzxt:1", 0, 0), ("nzxt:3", 670, 34), ("gpu:1", None, 0),
        ])
        with patch.object(fan_sensors.time, "monotonic", return_value=56):
            self.assertEqual(fan_sensors.telemetry(worker, {"error": "No device", "fans": [25]}, []), [])

    def test_confirmed_physical_fans_show_with_shared_signals_and_separate_pump(self):
        readings = [{"id": "kraken:pump", "rpm": 2900}, {"id": "kraken:radiator", "rpm": 940, "pct": 40},
                    *({"id": f"nzxt:{i}", "rpm": 800} for i in range(1, 4)),
                    {"id": "gpu:1", "pct": 30}, {"id": "gpu:2", "pct": 32}]
        rows = fan_sensors.cooling_components(readings, 3, True)
        self.assertEqual(len(rows), 10)
        self.assertEqual(rows[0], readings[0])
        self.assertTrue(all(row["rpm"] == 940 and row["shared"] for row in rows[1:4]))
        self.assertTrue(all(row["rpm"] is None and row["channels"] == [30, 32] for row in rows[-3:]))
        self.assertEqual(fan_sensors.cooling_components(readings, 0, False), readings)


if __name__ == "__main__":
    main()
