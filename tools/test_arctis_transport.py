"""Offline SteelSeries Arctis 5 HID transaction and reconnect regressions."""
from pathlib import Path
from types import SimpleNamespace
from unittest import TestCase, main
from unittest.mock import patch
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import devices
import adapters
import service


def endpoint(path, pid=0x12AA, interface=5, usage_page=0x0C, usage=1, out_len=39):
    return SimpleNamespace(path=path, pid=pid, interface=interface, usage_page=usage_page,
                           usage=usage, out_len=out_len)


class FakeHid:
    def __init__(self, fail_at=None):
        self.packets = []
        self.fail_at = fail_at
        self.closed = False

    def write(self, report):
        self.packets.append(report)
        return len(self.packets) != self.fail_at

    def close(self):
        self.closed = True


class ArctisTransportTest(TestCase):
    def test_animated_looks_leave_time_for_reports_to_settle(self):
        for animation in ("ColorShift", "Breathe"):
            with self.subTest(animation=animation):
                handle = FakeHid()
                headset = devices.Arctis5(endpoint("headset"))
                headset.dev = handle
                adapter = adapters.ZoneAdapter(headset, headset.name, "headset")
                settings = {**service.DEFAULTS, "color": "#F00000", "color2": "#0000F0",
                            "brightness": 100, "speed": 1, "tune": {
                                headset.name: {"effect": f"SteelSeries GG: {animation}"},
                            }}
                last_change = {}
                seen = {0: set(), 1: set()}
                for sample in range(16):
                    elapsed = sample / adapter.fps
                    start = len(handle.packets)
                    frame, animated, native, _ = service.render_device(adapter, settings, {}, elapsed)
                    self.assertTrue(animated)
                    self.assertFalse(native)
                    adapter.frame(frame)
                    packets = handle.packets[start:]
                    for offset in range(0, len(packets), 6):
                        color = packets[offset + 2]
                        zone = packets[offset + 3][7]
                        settle_time = sum(color[11:14]) / 1000
                        if zone in last_change:
                            self.assertGreaterEqual(elapsed - last_change[zone] + 1e-9, settle_time)
                        last_change[zone] = elapsed
                        seen[zone].add(tuple(color[7:10]))
                for colors in seen.values():
                    self.assertGreaterEqual(len(colors), 3)
                    self.assertTrue(any(color[0] >= 180 for color in colors))
                    if animation == "ColorShift":
                        self.assertTrue(any(color[2] >= 180 for color in colors))
                    else:
                        self.assertTrue(any(color[0] <= 12 for color in colors))

    def test_healthy_endpoint_reuses_its_handle_without_delays(self):
        info, handle = endpoint("headset"), FakeHid()
        headset = devices.Arctis5(info)
        with patch.object(devices, "enumerate_hid") as scan, \
                patch.object(devices, "HidDevice", return_value=handle) as open_hid, \
                patch.object(devices.time, "sleep") as sleep:
            headset.apply_zone(0, "Static", (1, 2, 3), 100)
            headset.apply_zone(1, "Static", (4, 5, 6), 100)
        scan.assert_not_called()
        sleep.assert_not_called()
        open_hid.assert_called_once_with(info)
        self.assertEqual(len(handle.packets), 12)

    def test_transient_write_failure_replays_complete_zone_on_fresh_handle(self):
        first_path, new_path = endpoint("old"), endpoint("moved")
        headset = devices.Arctis5(first_path)
        for index in range(1, 7):
            with self.subTest(failed_report=index):
                first, recovered = FakeHid(index), FakeHid()
                headset.dev = first
                with patch.object(devices, "enumerate_hid", return_value=[new_path]), \
                        patch.object(devices, "HidDevice", return_value=recovered) as open_hid, \
                        patch.object(devices.time, "sleep"):
                    headset.apply_zone(1, "Static", (1, 2, 3), 100)
                self.assertEqual(len(first.packets), index)
                self.assertTrue(first.closed)
                open_hid.assert_called_once_with(new_path)
                self.assertEqual(len(recovered.packets), 6)
                self.assertEqual(recovered.packets[:index], first.packets)
                self.assertEqual(recovered.packets[2][7:10], bytes([1, 2, 3]))
                self.assertEqual(recovered.packets[3][7], 1)
                self.assertTrue(all(len(packet) == 39 and packet[0] == 0x06 for packet in recovered.packets))

    def test_failed_retries_report_packet_and_close_every_handle(self):
        info = endpoint("headset")
        headset = devices.Arctis5(info)
        handles = [FakeHid(4) for _ in range(3)]
        with patch.object(devices, "enumerate_hid", return_value=[info]), \
                patch.object(devices, "HidDevice", side_effect=handles) as open_hid, \
                patch.object(devices.time, "sleep"):
            with self.assertRaisesRegex(OSError, "write failed at report 4/6"):
                headset.apply_zone(0, "Static", (0, 0, 0), 100)
        self.assertEqual(open_hid.call_count, 3)
        self.assertTrue(all(handle.closed for handle in handles))
        self.assertIsNone(headset.dev)

    def test_reopen_never_switches_revision_or_guesses_between_matching_headsets(self):
        info = endpoint("headset")
        headset = devices.Arctis5(info)
        with patch.object(devices, "enumerate_hid", return_value=[endpoint("a"), endpoint("b")]):
            with self.assertRaisesRegex(OSError, "not connected"):
                headset.reopen()
        with patch.object(devices, "enumerate_hid", return_value=[endpoint("other", 0x1250)]):
            with self.assertRaisesRegex(OSError, "not connected"):
                headset.reopen()
        with patch.object(devices, "enumerate_hid", return_value=[endpoint("other"), info]):
            headset.reopen()
        self.assertIs(headset.info, info)

    def test_discovery_prefers_captured_collection_and_requires_valid_report_size(self):
        info = endpoint("headset")
        candidates = [endpoint("bad-length", out_len=17), endpoint("other", usage_page=0x01), info]
        with patch.object(devices, "enumerate_hid", return_value=candidates):
            self.assertIs(devices.Arctis5.find()[0].info, info)


if __name__ == "__main__":
    main()
