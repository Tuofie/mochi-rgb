"""Exercise service frames without opening a real device."""
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import service
import adapters
from types import SimpleNamespace


class Device:
    name = "Razer Mouse Bungee V3 Chroma"
    kind = "accessory"
    zones = [("Left side", 0, 4), ("Right side", 4, 4)]
    leds = 8
    fps = 25
    keepalive = 0
    gamma = False
    natives = ("Wave", "Static")

    def __init__(self):
        self.native_calls = []
        self.frames = []

    def native(self, spec):
        self.native_calls.append(spec)

    def frame(self, values):
        self.frames.append(values)


class LightingDispatchTest(unittest.TestCase):
    def setUp(self):
        self.state = service.State()
        self.state.s = {**service.DEFAULTS, "color": "#FF0000", "brightness": 100}
        self.state.save = lambda: None
        self.device = Device()
        self.state.devices = [self.device]
        state = patch.object(service, "S", self.state)
        state.start()
        self.addCleanup(state.stop)

    def test_native_effect_yields_to_a_zone_override(self):
        self.state.s["tune"] = {self.device.name: {
            "effect": "native:Wave",
            "zones": {"Left side": {"off": True}},
        }}
        frame, _, native, approx = service.render_device(self.device, self.state.s, {}, 0)
        self.assertEqual(frame[:4], [(0, 0, 0)] * 4)
        self.assertTrue(any(any(rgb) for rgb in frame[4:]))
        self.assertFalse(native)
        self.assertIsNone(approx)

    def test_single_light_override_does_not_recolor_other_lights(self):
        self.state.s["tune"] = {self.device.name: {
            "effect": "native:Static",
            "groups": [{"leds": [3], "effect": "Static", "color": "#0000FF"}],
        }}
        frame, _, native, _ = service.render_device(self.device, self.state.s, {}, 0)
        self.assertFalse(native)
        self.assertEqual(frame[3], (0, 0, 255))
        self.assertTrue(all(color == (255, 0, 0) for i, color in enumerate(frame) if i != 3))

    def test_native_effect_stays_native_without_overrides(self):
        self.state.s["tune"] = {self.device.name: {"effect": "native:Wave"}}
        _, _, native, approx = service.render_device(self.device, self.state.s, {}, 0)
        self.assertTrue(native)
        self.assertIsNotNone(approx)

    def test_brightness_zero_is_preserved_for_whole_device_and_can_be_cleared(self):
        request = {"name": self.device.name, "effect": "native:Wave", "brightness": 0}
        service.route("/api/device-tune", request)
        self.assertEqual(self.state.s["tune"][self.device.name]["brightness"], 0)
        frame, _, native, _ = service.render_device(self.device, self.state.s, {}, 0)
        self.assertEqual(frame, [(0, 0, 0)] * 8)
        self.assertFalse(native)
        service.route("/api/device-tune", {"name": self.device.name, "brightness": None})
        self.assertTrue(service.render_device(self.device, self.state.s, {}, 0)[2])

    def test_brightness_zero_applies_to_a_zone_and_selected_lights(self):
        service.route("/api/device-tune", {"name": self.device.name, "zone": "Left side", "brightness": 0})
        service.route("/api/device-tune", {"name": self.device.name, "group": {"leds": [6], "brightness": 0}})
        frame, _, _, _ = service.render_device(self.device, self.state.s, {}, 0)
        self.assertEqual(frame, [(0, 0, 0)] * 4 + [(255, 0, 0)] * 2 + [(0, 0, 0), (255, 0, 0)])

    def test_invalid_device_tune_does_not_change_a_saved_look(self):
        saved = {self.device.name: {"color": "#00FF00", "leds": ["#FF0000"]}}
        self.state.s["tune"] = saved
        for change in ({"led": -1, "led_color": "#0000FF"}, {"paint": {"8": "#0000FF"}},
                       {"group": {"leds": [8]}}, {"ungroup": [True]}, {"zone": "Unknown", "off": True},
                       {"speed": 0}, {"speed": float("nan")}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                service.route("/api/device-tune", {"name": self.device.name, **change})
            self.assertEqual(self.state.s["tune"], saved)

    def test_valid_led_paint_can_be_applied_and_cleared(self):
        service.route("/api/device-tune", {"name": self.device.name, "paint": {"7": "#0000FF"}})
        frame, *_ = service.render_device(self.device, self.state.s, {}, 0)
        self.assertEqual(frame, [(255, 0, 0)] * 7 + [(0, 0, 255)])
        service.route("/api/device-tune", {"name": self.device.name, "led": 7, "led_color": None})
        self.assertNotIn(self.device.name, self.state.s["tune"])

    def test_g715_starlight_lights_the_exact_number_of_physical_keys(self):
        keyboard = Device()
        keyboard.name, keyboard.kind, keyboard.leds = "Logitech G715", "keyboard", 4
        keyboard.zones, keyboard.key_ids = [], [1, 2, 3, 160]
        keyboard.natives, keyboard.aliases = ("Starlight",), {"Starlight": "Starlight"}
        self.state.devices = [keyboard]
        service.route("/api/device-tune", {"name": keyboard.name, "effect": "native:Starlight", "stars": 2})
        for moment in (0, 0.5, 1, 2, 3, 4):
            frame, *_ = service.render_device(keyboard, self.state.s, {}, moment)
            self.assertEqual(sum(any(pixel) for pixel in frame), 2)
            self.assertEqual(frame[-1], (0, 0, 0))
        with self.assertRaises(ValueError):
            service.route("/api/device-tune", {"name": keyboard.name, "stars": 4})
        service.route("/api/device-tune", {"name": keyboard.name, "stars": 0})
        self.assertNotIn("stars", self.state.s["tune"][keyboard.name])

    def test_visor_keeps_its_sweep_on_a_two_light_device(self):
        dev = Device()
        dev.leds, dev.zones = 2, [("Left", 0, 1), ("Right", 1, 1)]
        self.state.devices = [dev]
        service.route("/api/device-tune", {"name": dev.name, "effect": "Visor", "speed": 1})
        left, *_ = service.render_device(dev, self.state.s, {}, 0)
        right, *_ = service.render_device(dev, self.state.s, {}, 3 / (2 * service.effects.SPEED_SCALE))
        self.assertEqual(left[0], (255, 0, 0))
        self.assertEqual(right[1], (255, 0, 0))
        self.assertNotEqual(left[0], left[1])
        self.assertEqual(right, left[::-1])
        self.assertEqual(service.effects.for_device("Visor", 1), "Visor")

    def test_selected_led_wave_follows_physical_order(self):
        group = {"leds": [3, 0, 6, 1, 7, 4], "effect": "Color wave", "color": "#FF0000", "color2": "#0000FF"}
        self.state.s["tune"] = {self.device.name: {"groups": [group]}}
        first, *_ = service.render_device(self.device, self.state.s, {}, 0.3)
        group["leds"] = [0, 1, 3, 4, 6, 7]
        reordered, *_ = service.render_device(self.device, self.state.s, {}, 0.3)
        self.assertGreater(len(set(first)), 1)
        self.assertEqual(first, reordered)

    def test_a_ring_effect_replaces_its_legacy_full_ring_override(self):
        worker = service.engine.KrakenWorker()
        ring = adapters.KrakenRingAdapter(worker)
        self.state.devices = [ring]
        self.state.save = lambda: None
        self.state.s["case_brightness"] = 100
        self.state.s["tune"] = {ring.name: {"effect": "native:Covering marquee",
                                           "zones": {"Ring": {"effect": "Marquee", "speed": 0.25}}}}
        service.route("/api/device-tune", {"name": ring.name, "effect": "native:Breathing"})
        _, _, native, _ = service.render_device(ring, self.state.s, {}, 0)
        self.assertTrue(native)
        self.assertEqual(worker.ring_output[0][0], "Breathing")
        self.assertEqual(worker.ring_output[0][2], 0.25)
        service.route("/api/device-tune", {"name": ring.name, "effect": ""})
        frame, _, native, _ = service.render_device(ring, self.state.s, {}, 0)
        self.assertFalse(native)
        ring.frame(frame)
        self.assertIsNone(worker.ring_output[0])

    def test_two_fans_on_same_rgb_channel_keep_individual_overrides(self):
        worker = SimpleNamespace(fan_accessories={0: [0x17, 0x17]}, fan_hw={})
        fans = adapters.FanLightsAdapter(worker, [0])
        a, b = (z[0] for z in fans.zones)
        self.state.s["tune"] = {fans.name: {"effect": "Breathing", "zones": {
            a: {"off": True}, b: {"effect": "Marquee", "color": "#00FF00"},
        }}}
        frame, _, _, _ = service.render_device(fans, self.state.s, {}, 0.3)
        self.assertEqual(frame[:8], [(0, 0, 0)] * 8)
        self.assertTrue(any(any(c) for c in frame[8:16]))
        self.assertFalse(worker.fan_hw)

    def test_identical_fans_on_one_channel_stream_frames(self):
        worker = SimpleNamespace(fan_accessories={0: [0x17, 0x17]}, fan_hw={})
        fans = adapters.FanLightsAdapter(worker, [0])
        self.state.s["tune"] = {fans.name: {"effect": "Breathing"}}
        first, animated, native, preview = service.render_device(fans, self.state.s, {}, 0.4)
        second, *_ = service.render_device(fans, self.state.s, {}, 2.2)
        self.assertTrue(animated)
        self.assertFalse(native)
        self.assertNotEqual(first, second)
        self.assertFalse(worker.fan_hw)
        self.assertIsNone(preview)

    def test_detached_adapter_cannot_overwrite_the_active_preview(self):
        self.state.devices = []
        self.state.frames[self.device.name] = [(0, 0, 255)] * 8
        stop = service.threading.Event()
        with patch.object(service, "STOP", stop), patch.object(stop, "wait", side_effect=lambda _: stop.set()), \
                patch.object(service, "reapply_hw"):
            service.device_loop(self.device)
        self.assertFalse(self.device.frames)
        self.assertEqual(self.state.frames[self.device.name], [(0, 0, 255)] * 8)

    def test_leaving_native_mode_replays_the_current_direct_frame(self):
        worker = service.engine.KrakenWorker()
        ring = adapters.KrakenRingAdapter(worker)
        original = [(10, 20, 30)] * 24
        ring.frame(original)
        fake = SimpleNamespace(direct=[], native=[])
        fake.ring_direct = fake.direct.append
        fake.ring_effect = lambda *args: fake.native.append(args)

        def tick(*_):
            if not fake.native:
                ring.native(("Breathing", (10, 20, 30), (0, 0, 0), 1, 100))
            elif worker.ring_output[0] is not None:
                ring.native(None)
                ring.frame(original)
            else:
                worker.stop_flag = True

        with patch.object(service.engine.time, "sleep", tick):
            worker._lights(fake, None)
        self.assertEqual(fake.direct, [original, original])

    def test_disabling_a_device_replaces_the_old_frame(self):
        self.state.s["disabled"] = [self.device.name]
        self.state.frames[self.device.name] = [(255, 0, 0)] * 8
        stop = service.threading.Event()
        wait = stop.wait

        def stop_after_loop(seconds):
            if seconds < 1:
                stop.set()
            return wait(0)

        with patch.object(service, "STOP", stop), patch.object(stop, "wait", stop_after_loop), \
                patch.object(service, "reapply_hw"):
            service.device_loop(self.device)
        self.assertEqual(self.device.frames, [[(0, 0, 0)] * 8])
        self.assertEqual(self.state.frames[self.device.name], self.device.frames[0])


if __name__ == "__main__":
    unittest.main()
