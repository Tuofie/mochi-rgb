"""Packet layouts for the Nollie8 and the Razer Huntsman Mini (no hardware needed)."""
import os
import sys
import unittest
from types import SimpleNamespace
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import adapters  # noqa: E402
import devices  # noqa: E402


class Recorder:
    def __init__(self):
        self.sent = []

    def write(self, data):
        self.sent.append(bytes(data))
        return True


class NollieTests(unittest.TestCase):
    def test_frame_packets(self):
        n, dev = devices.Nollie8(None, "Nollie8"), Recorder()
        n.set_channel(dev, 2, [(10, 20, 30)] * 22)
        n.commit(dev)
        first, second, latch = dev.sent
        self.assertEqual(len(first), 65)
        self.assertEqual(first[1], 0 + 2 * 6)                  # part 0 of channel 2
        self.assertEqual(first[2:5], bytes((20, 10, 30)))      # green, red, blue
        self.assertEqual(first[62:65], bytes((20, 10, 30)))    # 21st light ends the packet
        self.assertEqual(second[1], 1 + 2 * 6)
        self.assertEqual(second[2:5], bytes((20, 10, 30)))
        self.assertEqual(second[5:8], b"\0\0\0")
        self.assertEqual(latch[:2], b"\x00\xff")

    def test_adapter_uses_nollie_rate_and_reconnects_as_nollie(self):
        info = SimpleNamespace(path="x")
        with mock.patch.object(adapters, "HidDevice"):
            a = adapters.CorsairNodeAdapter(devices.Nollie8(info, "Nollie8"))
            self.assertEqual((a.fps, a.leds, len(a.zones)), (15, 63 * 8, 8))
            with mock.patch.object(devices.Nollie8, "find", return_value=[devices.Nollie8(info, "Nollie8")]) as f:
                a.reconnect()
                f.assert_called_once()


class HuntsmanMiniTests(unittest.TestCase):
    def test_one_report_per_row(self):
        razer = SimpleNamespace(name="Razer Huntsman Mini", info=None, breathing=True, sent=[])
        razer._send = lambda dev, c, cmd, size, args=b"": razer.sent.append((c, cmd, size, bytes(args)))
        with mock.patch.object(adapters, "HidDevice"):
            a = adapters.RazerAdapter(razer)
        razer.sent.clear()
        self.assertEqual((a.kind, a.leds), ("keyboard", 75))
        a.frame([(1, 2, 3)] * 75)
        rows = [s for s in razer.sent if s[:2] == (0x0F, 0x03)]
        self.assertEqual([r[3][2] for r in rows], [0, 1, 2, 3, 4])
        self.assertTrue(all(r[2] == 15 * 3 + 5 and r[3][4] == 14 for r in rows))
        self.assertEqual(razer.sent[-1][:2], (0x0F, 0x02))


if __name__ == "__main__":
    unittest.main()
