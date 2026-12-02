"""Validate the NZXT RGB paths using fake HID. These tests never open a real device."""
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import adapters
import effects
import engine
import kraken
import nzxt_fans
import service


class NzxtLightingTests(unittest.TestCase):
    RED = (255, 0, 0)
    BLUE = (0, 0, 255)
    FAN_ACCESSORIES = {0: [0x0B], 1: [0x19], 2: [0x19], 3: [0x14], 4: [0x19], 5: [0x14]}

    def test_hue2_report_table_is_separate_from_kraken_supported_modes(self):
        expected = {
            "Fixed": (0x00, 50, 1, 0),
            "Fading": (0x01, 40, 2, 8), "Spectrum cycle": (0x02, 250, 0, 0),
            "Marquee": (0x03, 50, 1, 0), "Covering marquee": (0x04, 50, 2, 0),
            "Alternating": (0x05, 1000, 2, 0), "Pulse": (0x06, 15, 1, 8),
            "Breathing": (0x07, 20, 1, 8), "Candle": (0x08, 50, 1, 0),
            "Starlight": (0x09, 15, 1, 0), "Rainbow wave": (0x0B, 250, 0, 0),
            "Super rainbow": (0x0C, 250, 0, 0), "Rainbow pulse": (0x0D, 250, 0, 0),
        }
        self.assertEqual(set(adapters.KrakenRingAdapter.natives), set(expected) - {"Fixed"})
        self.assertEqual(set(kraken.HUE2_EFFECTS), set(expected))
        for name, (mode, rate, colors, modifier) in expected.items():
            with self.subTest(effect=name):
                data = kraken.hue2_effect_packet(1, name, (self.RED, self.BLUE))
                self.assertEqual(len(data), 64)
                self.assertEqual((data[4], int.from_bytes(data[5:7], "little"), data[56], data[57]),
                                 (mode, rate, colors, modifier))

    def test_kraken_palette_does_not_send_user_colors(self):
        data = kraken.hue2_effect_packet(1, "Rainbow wave", (self.RED, self.BLUE))
        self.assertEqual(data[:7], bytes.fromhex("2a 04 02 02 0b fa 00"))
        self.assertEqual(data[7:55], bytes(48))
        self.assertEqual(data[55:60], bytes.fromhex("00 00 00 08 03"))

    def test_pulse_and_starlight_use_the_documented_modifier_and_color_count(self):
        pulse = kraken.hue2_effect_packet(0, "Pulse", (self.RED,))
        self.assertEqual(pulse[:10], bytes.fromhex("2a 04 01 01 06 0f 00 00 ff 00"))
        self.assertEqual(pulse[55:60], bytes.fromhex("00 01 08 08 03"))
        stars = kraken.hue2_effect_packet(0, "Starlight", (self.RED, self.BLUE))
        self.assertEqual(stars[55:60], bytes.fromhex("00 01 00 08 03"))

    def test_kraken_frames_reach_the_ring_as_its_steady_chip_colour(self):
        # this cooler ignores per-LED 22 xx frames (seen on the ring 2026-11-30); only 2A 04 chip effects show
        device = kraken.Kraken(SimpleNamespace())
        device._ring_ch, device._ring_leds = 1, 24
        outgoing = []
        device._write = outgoing.append
        device.ring_direct([self.RED] * 12 + [self.BLUE] * 12)
        self.assertEqual(len(outgoing), 1)
        self.assertEqual(outgoing[0][:10], bytes.fromhex("2a 04 02 02 00 32 00 00 80 80"))   # Fixed, GRB of (128, 0, 128)

    def test_fan_direct_channel_write_failure_is_reported(self):
        device = nzxt_fans.FanController(SimpleNamespace())
        device.dev = SimpleNamespace(write=lambda _: False)
        with self.assertRaisesRegex(OSError, "2210"):
            device.channel_direct(3, [self.RED] * 8, 8)

    def test_fan_poll_does_not_wait_for_a_report(self):
        device = nzxt_fans.FanController(SimpleNamespace())
        times = []
        device.dev = SimpleNamespace(read=lambda timeout: (times.append(timeout), b"")[1])
        self.assertEqual(device.status(timeout_ms=2), [])
        self.assertEqual(times, [2])

    def test_failed_initialization_releases_hid_handle(self):
        handle = SimpleNamespace(write=lambda data: data[:2] != b"\x60\x03", close=unittest.mock.Mock())
        device = nzxt_fans.FanController(SimpleNamespace())
        with patch.object(nzxt_fans, "HidDevice", return_value=handle), self.assertRaisesRegex(OSError, "6003"):
            device.open()
        self.assertIsNone(device.dev)
        handle.close.assert_called_once()

    def test_truncated_accessory_report_is_a_transport_error(self):
        device = nzxt_fans.FanController(SimpleNamespace())
        device.dev = SimpleNamespace(write=lambda _: True, read=lambda _: b"\x21\x03")
        with self.assertRaisesRegex(OSError, "Truncated accessory report"):
            device.accessories()

    def test_stale_controller_reopens_and_replays_current_frame(self):
        worker = engine.KrakenWorker()
        worker.fan_accessories = {0: [0x19]}
        worker.fan_frame = {0: [self.BLUE] * 40}
        sends = []
        device = SimpleNamespace(reopened=False, status=lambda **_: [])
        device.reopen = lambda: setattr(device, "reopened", True)
        device.accessories = lambda **_: {0: [0x19]}
        device.close = lambda: None

        def send(ch, colors, count):
            if not device.reopened:
                raise OSError("old handle")
            sends.append((ch, colors, count))
        device.channel_direct = send
        clock = [0]

        def advance(_):
            clock[0] += 1
            worker.stop_flag = clock[0] >= 6
        with (
            patch.object(engine.time, "monotonic", lambda: clock[0]),
            patch.object(engine.time, "sleep", advance),
            patch.object(engine, "_note"),
        ):
            worker._lights(SimpleNamespace(), device)
        self.assertEqual(sends, [(0, [self.BLUE] * 40, 40)])
        self.assertIsNone(worker.fan_delivery[0][2])

    def test_replacement_topology_is_closed_before_replaying_frames(self):
        worker = engine.KrakenWorker()
        worker.fan_accessories = {0: [0x19]}
        controller = SimpleNamespace(reopen=unittest.mock.Mock(), close=unittest.mock.Mock(),
                                     accessories=lambda **_: {0: [0x17]})
        with patch.object(engine, "_note") as note:
            self.assertFalse(worker._reopen_fan_controller(controller))
        controller.reopen.assert_called_once()
        controller.close.assert_called_once()
        self.assertIn("RGB accessories changed", note.call_args.args[0])

    def test_failed_accessory_discovery_keeps_kraken_ready_and_closes_controller(self):
        worker = engine.KrakenWorker()
        cooler = SimpleNamespace(connect=lambda: None, ring_channel=lambda: 0, accessories=lambda: {}, stop_stream=lambda: None,
                                 close=unittest.mock.Mock())
        fan = unittest.mock.Mock()
        fan.open.return_value = fan
        fan.accessories.side_effect = OSError("cannot read accessories")

        def lights(_, _fc):
            self.assertIsNone(_fc)
            worker.stop_flag = True
        with (
            patch.object(kraken.Kraken, "find", return_value=[cooler]),
            patch.object(nzxt_fans.FanController, "find", return_value=[fan]),
            patch.object(worker, "_lights", side_effect=lights),
            patch.object(engine, "_note"),
        ):
            worker.run()
        fan.close.assert_called_once()
        cooler.close.assert_called_once()
        self.assertTrue(worker.ready.is_set())
        self.assertFalse(worker.error)

    def test_fan_software_keeps_stored_native_choices_animated(self):
        worker = SimpleNamespace(fan_accessories={4: [0x19]}, fan_hw={})
        device = adapters.FanLightsAdapter(worker, [4])
        state = {**service.DEFAULTS, "tune": {device.name: {"effect": "native:Rainbow wave"}}}
        frame, animated, native, preview = service.render_device(device, state, {}, 0.5)
        self.assertTrue(animated)
        self.assertFalse(native)
        self.assertIsNone(preview)
        self.assertGreater(len(set(frame[:8])), 1)
        self.assertFalse(worker.fan_hw)

    def test_nzxt_effects_change_at_matching_saved_colors_and_reach_every_fan(self):
        worker = engine.KrakenWorker()
        worker.fan_accessories = self.FAN_ACCESSORIES
        fans = adapters.FanLightsAdapter(worker, list(worker.fan_accessories))
        ring = adapters.KrakenRingAdapter(worker)
        for device in (ring, fans):
            entries = {entry["name"]: entry for entry in effects.device_catalog(device, device.natives)}
            self.assertEqual(entries["Stack"], {"name": "Stack", "id": "Stack", "source": "software"})
            for name in ("Covering marquee", "Alternating", "Tai chi", "Fading", "Loading", "Stack"):
                with self.subTest(device=device.name, effect=name):
                    state = {**service.DEFAULTS, "color": "#4F3569", "color2": "#4F3569",
                             "tune": {device.name: {"effect": entries[name]["id"]}}}
                    if device is ring and name in kraken.HUE2_EFFECTS:
                        # the ring ignores per-LED frames: its own effects always run on its chip
                        self.assertTrue(service.render_device(device, state, {}, 0)[2])
                        continue
                    frames = []
                    for t in (0, .2, .45, .7, 1.1, 1.7, 2.5):
                        frame, animated, native, preview = service.render_device(device, state, {}, t)
                        self.assertTrue(animated)
                        self.assertFalse(native)
                        self.assertIsNone(preview)
                        frames.append(frame)
                    for zone, start, count in device.zones:
                        values = [tuple(frame[start:start + count]) for frame in frames]
                        self.assertGreater(len(set(values)), 1, zone)
                        if name == "Loading":
                            self.assertTrue(all(any(any(rgb) for rgb in value) for value in values), zone)
                    if device is fans:
                        device.frame(frames[0])
                        self.assertEqual(set(worker.fan_frame), {0, 1, 2, 3, 4, 5})

    def test_fan_loading_blackout_and_restore_commit_every_port_including_rear(self):
        worker = engine.KrakenWorker()
        worker.fan_accessories = self.FAN_ACCESSORIES
        fans = adapters.FanLightsAdapter(worker, list(worker.fan_accessories))
        controller = nzxt_fans.FanController(SimpleNamespace())
        writes = []
        controller.dev = SimpleNamespace(write=lambda data: writes.append(data) is None, read=lambda _: b"")
        state = {**service.DEFAULTS, "color": "#4F3569", "color2": "#4F3569", "effect": "Loading"}
        # Two visible animation phases with a master blackout between them.
        phases = iter(((False, .2), (True, .55)))

        def frame(power, t):
            state["power"] = power
            fans.frame(service.render_device(fans, state, {fans.name: (.41, .54)}, t)[0])

        def tick(_):
            phase = next(phases, None)
            if phase is None:
                worker.stop_flag = True
            else:
                frame(*phase)

        frame(True, 0)
        with patch.object(engine.time, "sleep", tick):
            worker._lights(SimpleNamespace(), controller)

        self.assertEqual(len(writes), 3 * 6 * 3)
        for phase in range(3):
            for index, (_, _, led_count) in enumerate(fans.zones):
                output = writes[(phase * 6 + index) * 3:(phase * 6 + index + 1) * 3]
                self.assertEqual([packet[:4] for packet in output],
                                 [bytes((0x22, op, 1 << index, 0)) for op in (0x10, 0x11, 0xA0)])
                self.assertEqual(bool(any(output[0][4:4 + led_count * 3])), phase != 1, index)
                self.assertFalse(any(output[0][4 + led_count * 3:]))
        self.assertNotEqual(writes[0][4:], writes[36][4:])
        self.assertNotEqual(writes[15][4:], writes[51][4:])

    def test_ring_publishes_blackout_and_resume_frames_without_a_stale_write(self):
        worker = engine.KrakenWorker()
        ring = adapters.KrakenRingAdapter(worker)
        writes = []
        cooler = kraken.Kraken(SimpleNamespace())
        cooler._ring_ch, cooler._ring_leds = 0, 24
        cooler._write = writes.append
        state = {**service.DEFAULTS, "tune": {ring.name: {"effect": "native:Pulse"}}}
        ring.frame([self.RED] * 24)  # the previous software look

        def assemble(power, effect):
            state["power"] = power
            state["tune"][ring.name]["effect"] = effect
            return service.render_device(ring, state, {}, .7)

        blackout = [(0, 0, 0)] * 24
        steps = iter((
            lambda: assemble(False, "native:Pulse"),  # deciding the next frame is not a transport publish
            lambda: ring.frame(blackout),
            lambda: assemble(True, "native:Rainbow wave"),
            lambda: setattr(worker, "stop_flag", True),
        ))
        assemble(True, "native:Pulse")
        with patch.object(engine.time, "sleep", lambda _: next(steps)()):
            worker._lights(cooler, None)
        # Pulse on the chip, the blackout as the chip's steady colour in black, then the chip's Rainbow wave
        self.assertEqual([w[:2] for w in writes], [bytes((0x2A, 0x04))] * 3)
        self.assertEqual([w[4] for w in writes], [0x06, 0x00, 0x0B])
        self.assertEqual(writes[1][7:10], bytes(3))

    def test_kraken_streams_dim_firmware_palette_and_unsupported_modes(self):
        worker = engine.KrakenWorker()
        device = adapters.KrakenRingAdapter(worker)
        state = {**service.DEFAULTS, "tune": {device.name: {"effect": "native:Rainbow wave", "brightness": 25}}}
        self.assertTrue(service.render_device(device, state, {}, 0.5)[2])     # the chip's own wave, even dimmed
        for effect in ("native:Tai chi", "native:Loading", "native:Water cooler"):
            with self.subTest(effect=effect):
                state = {**service.DEFAULTS, "tune": {device.name: {"effect": effect, "brightness": 25}}}
                frame, animated, native, preview = service.render_device(device, state, {}, 0.5)
                self.assertTrue(animated)
                self.assertFalse(native)
                self.assertIsNone(preview)
                device.frame(frame)
                self.assertIsNone(worker.ring_output[0])
                self.assertTrue(any(max(rgb) > 0 for rgb in frame))

    def test_one_transport_failure_does_not_mask_other_channels(self):
        worker = engine.KrakenWorker()
        adapters.KrakenRingAdapter(worker).frame([self.RED] * 24)
        worker.fan_frame = {0: [self.RED] * 8, 4: [self.BLUE] * 8}
        camera = SimpleNamespace(ring_direct=lambda _: None)

        def send_fan(ch, colors, count):
            if ch == 0:
                raise OSError("simulated write failure")
        controller = SimpleNamespace(channel_direct=send_fan, status=lambda **_: [])
        with (
            patch.object(engine.time, "sleep", lambda _: setattr(worker, "stop_flag", True)),
            patch.object(engine, "_note"),
        ):
            worker._lights(camera, controller)
        self.assertIsNone(worker.ring_delivery[2])
        self.assertIn("simulated write failure", worker.fan_delivery[0][2])
        self.assertIsNone(worker.fan_delivery[4][2])


if __name__ == "__main__":
    unittest.main()
