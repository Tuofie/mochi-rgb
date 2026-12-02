"""Failure and readback regressions for peripheral providers with fake links."""
from pathlib import Path
import json
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import hwsettings
import service
from unittest.mock import patch


class Mouse(hwsettings.RazerMouse):
    def __init__(self):
        self.a = type("Adapter", (), {"name": "Razer Basilisk V3"})()
        self.m = self.MODELS[self.a.name]
        self.active, self.stages, self.dpi = 1, [[1400, 1400]], [1650, 1700]
        self.reject_dpi = False
        self.writes = 0

    def _stages(self):
        return self.active, self.stages

    def _dpi(self):
        return self.dpi

    def _cmd(self, cls, cmd, size, args=()):
        self.writes += 1
        if (cls, cmd) == (4, 6):
            self.active = args[1]
            self.stages = [[args[i] << 8 | args[i + 1], args[i + 2] << 8 | args[i + 3]]
                           for i in range(4, len(args), 7)]
        elif (cls, cmd) == (4, 5):
            if self.reject_dpi:
                self.reject_dpi = False
                raise OSError("device timed out after writing its stages")
            self.dpi = [args[1] << 8 | args[2], args[3] << 8 | args[4]]
        return bytes(size)


class Link:
    def __init__(self, index):
        self.index, self.up = index, True

    def feature_index(self, page):
        if not self.up:
            raise OSError("receiver disconnected")
        return 1 if page == 1 else self.index

    def request(self, index, fn, params):
        if not self.up:
            raise OSError("receiver disconnected")
        assert index == self.index
        return bytes([index])


class RecoveryTest(unittest.TestCase):
    def test_rejected_dpi_write_restores_stages_and_exact_previous_sensitivity(self):
        mouse = Mouse()
        mouse.reject_dpi = True
        with self.assertRaises(OSError):
            hwsettings.change(mouse, "stages", {"active": 2, "stages": [[800, 800], [2000, 1800]]})
        self.assertEqual(mouse._stages(), (1, [[1400, 1400]]))
        self.assertEqual(mouse._dpi(), [1650, 1700])

    def test_rejects_malformed_controls_before_sending(self):
        mouse = Mouse()
        for sid, value in (("stages", {"stages": [[1400.5, 1400]]}), ("scroll_free", "false")):
            with self.subTest(sid=sid), self.assertRaises(ValueError):
                hwsettings.change(mouse, sid, value)
        self.assertEqual(mouse.writes, 0)

    def test_new_logitech_route_uses_its_own_feature_index(self):
        old, new = Link(5), Link(9)
        provider = hwsettings.Logitech([old, new], "Logitech G715", "keyboard")
        self.assertEqual(provider._req(provider.BRIGHTNESS, 0), bytes([5]))
        old.up = False
        with self.assertRaises(OSError):
            provider._req(provider.BRIGHTNESS, 0)
        self.assertEqual(provider._req(provider.BRIGHTNESS, 0), bytes([9]))

    def test_profiles_validate_before_writing_and_apply_only_explicitly(self):
        mouse = Mouse()
        mouse.describe = lambda: [{"id": "stages", "type": "stages", "confirm": True,
                                  "min": 100, "max": 26000, "step": 50, "max_stages": 5,
                                  "value": mouse._read_dpi()}]
        state = service.State()
        state.s = {**service.DEFAULTS}
        state.devices = [mouse.a]
        state.save = lambda: None
        mst = {"name": mouse.a.name, "profile": "Gaming"}
        with patch.object(service, "S", state), patch.object(service, "hw_provider", return_value=mouse), \
                patch.object(service, "_revert", {}), patch.object(service, "log"):
            with self.assertRaises(ValueError):
                service.route("/api/hw-profile", {**mst, "action": "import",
                              "data": {"version": 1, "device": mst["name"], "values": {"stages": {"stages": [[20, 40]]}}}})
            self.assertEqual(mouse.writes, 0)
            service.route("/api/hw-profile", {**mst, "action": "save", "settings": ["stages"]})
            profile = service.hw_state(mst["name"])["profiles"][0]
            self.assertEqual(profile["data"]["values"], {"stages": {"active": 1, "stages": [[1400, 1400]]}})
            self.assertEqual(mouse.writes, 0)
            res = service.route("/api/hw-profile", {**mst, "action": "apply"})
            self.assertGreater(res["revert_in"], 0)
            self.assertEqual(mouse._dpi(), [1400, 1400])
            service.route("/api/hw-keep", {"name": mst["name"], "undo": True})
            self.assertEqual(mouse._dpi(), [1650, 1700])

    def test_dpi_undo_does_not_write_to_a_replacement_connection(self):
        mouse = Mouse()
        mouse.a.dev = object()
        mouse.describe = lambda: [{"id": "stages", "type": "stages", "confirm": True, "value": mouse._read_dpi()}]
        state = service.State()
        state.devices = [mouse.a]
        with patch.object(service, "S", state), patch.object(service, "hw_provider", return_value=mouse), \
                patch.object(service, "_revert", {}), patch.object(service, "_hw_notice", {}), patch.object(service, "log"):
            service.hw_change(mouse.a.name, "stages", {"active": 1, "stages": [[1800, 1800]]})
            writes = mouse.writes
            mouse.a.dev = object()
            with self.assertRaisesRegex(OSError, "reconnected"):
                service.route("/api/hw-keep", {"name": mouse.a.name, "undo": True})
            self.assertEqual(mouse.writes, writes)
            self.assertIn("reconnected", service.hw_state(mouse.a.name)["notice"])


class StuckRamTests(unittest.TestCase):
    """12:13 on 30 Nov: the RAM lighting chips hung and Mochi kept writing to them all afternoon."""

    def adapter(self, answers):
        import adapters
        import ram

        class Bus:
            def __init__(self):
                self.reads = self.writes = 0

            def read_byte_data(self, addr, reg):
                self.reads += 1
                if not answers:
                    raise OSError("SMBus transfer failed")
                return 0x1B if reg == 0x43 else 0x03

            def close(self):
                pass

        class Stick:
            leds, addr = 10, 0x1B

            def __init__(self, bus):
                self.bus = bus

            def set_colors(self, colors):
                self.bus.writes += 1
                raise OSError("SMBus transfer to 0x1B reg 0x31 failed")

        bus = Bus()
        dev = adapters.RamAdapter([Stick(bus)], bus)
        dev.reopen = lambda: None
        self.assertTrue(callable(ram.is_corsair))
        return adapters, dev, bus

    def test_silent_chips_are_left_alone_with_a_shutdown_hint(self):
        adapters, dev, bus = self.adapter(answers=False)
        with patch("time.sleep"):
            for _ in range(3):
                with self.assertRaises(OSError):
                    dev.frame([(255, 0, 0)] * 10)
        self.assertTrue(dev.stuck)
        writes = bus.writes
        with self.assertRaisesRegex(OSError, "Shut the PC down fully"):
            dev.frame([(255, 0, 0)] * 10)
        self.assertEqual(bus.writes, writes, "no more writes once the chips stopped answering")
        self.assertEqual(service.friendly_error(dev, OSError(adapters.RAM_STUCK)), adapters.RAM_STUCK)

    def test_a_busy_bus_that_still_answers_keeps_retrying(self):
        _adapters, dev, _bus = self.adapter(answers=True)
        with patch("time.sleep"):
            for _ in range(4):
                with self.assertRaisesRegex(OSError, "busy"):
                    dev.frame([(255, 0, 0)] * 10)
        self.assertFalse(getattr(dev, "stuck", False))


class FixEverythingReportTests(unittest.TestCase):
    """Fix everything reports only what changed, and what's still left for the user to do."""

    def test_report_splits_fixed_from_needs_you(self):
        rows = iter([
            [{"name": "Logitech G733", "status": "attention", "actions": ["recover"]}],
            [{"name": "Logitech G733", "status": "attention", "actions": ["recover"]}],
            [{"name": "Logitech G733", "status": "attention", "message": "Asleep or switched off."},
             {"name": "Corsair RAM (2 sticks)", "status": "ready"}],
        ])
        last = []

        def device_rows():
            nonlocal last
            last = next(rows, last)
            return last, []

        ram = {"id": "memory", "label": "RAM lights", "status": "warning", "message": "Shut down fully."}
        rivals = {"id": "lighting-apps", "label": "Other RGB apps", "status": "warning", "message": "Running: Razer Synapse."}
        ok = {"id": "phone", "label": "Phone control", "status": "ok", "message": ""}
        with patch.object(service, "diagnostic_device_rows", side_effect=device_rows), \
                patch.object(service, "queue_diagnostic_recovery", return_value=True), \
                patch.object(service, "keep_rivals_off", return_value=[]), \
                patch.object(service, "_kraken_needs_recovery", return_value=False), \
                patch.object(service, "rescan"), \
                patch.object(service, "app_health_checks", return_value=[ram, rivals, ok]), \
                patch.object(service.STOP, "wait"), \
                patch("setup_startup.tasks_ok", return_value=True):
            out = service.repair_everything()
        self.assertEqual(out["fixed"], ["Found Corsair RAM (2 sticks) again"])
        self.assertIn("Logitech G733: Asleep or switched off.", out["needs_you"])
        self.assertIn("RAM lights: Shut down fully.", out["needs_you"])
        self.assertTrue(any("Keep other RGB apps from starting" in n for n in out["needs_you"]))
        self.assertFalse(any("Phone control" in n for n in out["needs_you"]))

    def test_corsair_rgb_ram_is_recognised_from_the_windows_scan(self):
        report = {"items": [{"kind": "memory", "brand": "Corsair", "id": "CMH32GX5M2B6400C36"}]}
        self.assertTrue(service.corsair_rgb_ram(report))
        self.assertFalse(service.corsair_rgb_ram({"items": [{"kind": "memory", "brand": "Corsair", "id": "CMK32GX5M2B5600C36"}]}))
        self.assertFalse(service.corsair_rgb_ram(None))


class KrakenBootloaderTests(unittest.TestCase):
    """1 Dec: the Kraken fell into its bootloader (1E71:3011 'BOOTarea'); Mochi must say so, read-only."""

    def test_bootarea_is_recognised(self):
        import hid_win
        boot = type("Info", (), {"product": "BOOTarea"})()
        with patch.object(hid_win, "enumerate_hid", return_value=[boot]) as found:
            self.assertTrue(service.kraken_in_bootloader())
            found.assert_called_with(0x1E71, 0x3011)
        with patch.object(hid_win, "enumerate_hid", return_value=[]):
            self.assertFalse(service.kraken_in_bootloader())


class SharedBusLockTests(unittest.TestCase):
    """Mochi must take turns on the memory bus with hardware monitors (the RAM went red when it didn't)."""

    def test_transfers_wait_for_a_monitor_holding_the_bus(self):
        import smbus
        import threading
        import uuid
        name = "Local\\mochi-test-" + uuid.uuid4().hex
        monitor, mochi = smbus.BusLock(name), smbus.BusLock(name)
        holding, release = threading.Event(), threading.Event()

        def hold():
            with monitor:
                holding.set()
                release.wait(5)

        t = threading.Thread(target=hold)
        t.start()
        holding.wait(5)
        with self.assertRaisesRegex(OSError, "another program is using the memory bus"):
            with mochi:
                pass
        release.set()
        t.join(5)
        with mochi:                       # free again: Mochi gets its turn
            pass
        monitor.close(), mochi.close()


class SoundRouteTests(unittest.TestCase):
    """The Sound page's requests reach Windows audio, and nothing else is touched."""

    def test_audio_route_applies_only_what_was_asked(self):
        import audio
        calls = []
        with patch.object(audio, "set_volume", lambda i, v: calls.append(("volume", i, v))), \
                patch.object(audio, "set_mute", lambda i, v: calls.append(("mute", i, v))), \
                patch.object(audio, "set_balance", lambda i, v: calls.append(("balance", i, v))), \
                patch.object(audio, "set_default", lambda i: calls.append(("default", i))), \
                patch.object(audio, "set_listen", lambda i, v: calls.append(("listen", i, v))):
            self.assertEqual(service.route("/api/audio", {"id": "mic", "volume": 70, "listen": 1}), {"ok": True})
            service.route("/api/audio", {"id": "out", "default": True, "mute": 0})
            with self.assertRaisesRegex(ValueError, "Choose a sound device"):
                service.route("/api/audio", {"volume": 5})
        self.assertEqual(calls, [("volume", "mic", 70), ("listen", "mic", True), ("mute", "out", False), ("default", "out")])


class VoiceStyleTests(unittest.TestCase):
    """Voice styles only touch the chosen mic, stay within safe limits and never clip."""

    def test_sections_are_per_mic_clamped_and_pre_cut(self):
        import voice
        mic = "{0.0.1.00000000}.{31F36265-A895-44FC-A145-8AE88AC43801}"
        lines = voice.section(mic, {"style": "harsh", "bass": 50, "gain": "x"})
        self.assertEqual(lines[0], "Device: {31f36265-a895-44fc-a145-8ae88ac43801}")
        self.assertEqual(lines[1], "Preamp: -12 dB")                       # bass clamped to +12, cut to match
        self.assertIn("Filter: ON LSC Fc 150 Hz Gain 12 dB Q 0.71", lines)
        self.assertEqual(voice.section(mic, {"style": "natural"}), [])
        self.assertEqual(voice.clean({"style": "<script>"})["style"], "natural")
        text = voice.render({mic: {"style": "deep"}, "{0.0.1.00000000}.{other}": {"style": "natural"}})
        self.assertEqual(text.count("Device:"), 1)
        self.assertNotIn("{other}", text)


class G715ReconnectTests(unittest.TestCase):
    """1 Dec: the G715 was half-asleep when Mochi started and stayed stuck (HID++ error 0x02) until a service restart."""

    def kb(self, identity, keys, label):
        from types import SimpleNamespace
        closed = []
        d = SimpleNamespace(identity=identity, label=label, info=SimpleNamespace(path=label, pid=0xC547))
        return SimpleNamespace(name="Logitech G715", keys=list(keys), d=d, close=lambda: closed.append(label), closed=closed)

    def test_reconnect_finds_the_keyboard_again_and_drops_the_stale_route(self):
        import adapters
        import logitech
        keys = [4, 5, 6, 7]
        stale = self.kb(b"G715-A", keys, "receiver slot 1 (stale)")
        with patch.object(adapters.threading.Thread, "start", lambda self: None):
            dev = adapters.G715Adapter(stale)
        wire, radio, other = self.kb(b"G715-A", keys, "cable"), self.kb(b"G715-A", [], "receiver"), self.kb(b"G715-B", keys, "x")
        with patch.object(logitech, "find_all", return_value=[wire, radio, other]) as found:
            dev.reconnect()
            found.assert_called_with(keyboards_only=True)
        self.assertEqual([k.d.label for k in dev.links], ["cable", "receiver"])     # another G715 is left alone
        self.assertIs(dev.k, wire)
        self.assertEqual(stale.closed, ["receiver slot 1 (stale)"])
        self.assertEqual(radio.keys, keys)
        with patch.object(logitech, "find_all", return_value=[]):
            with self.assertRaisesRegex(OSError, "asleep or switched off"):
                dev.reconnect()


class GpuReconnectTests(unittest.TestCase):
    """2 Dec: after the NVIDIA driver update the GPU lights stayed 'Not connected' until Mochi restarted."""

    def test_reconnect_reloads_the_nvidia_handles_and_resends_every_led(self):
        import adapters
        import pny_gpu
        from types import SimpleNamespace
        unloaded = []
        old = SimpleNamespace(name="PNY RTX 4070 Ti", w=SimpleNamespace(Nvpower_Unload=lambda: unloaded.append(1)))
        dev = adapters.GpuAdapter(old)
        dev.sent = [(0, 255, 0)] * 3
        fresh = SimpleNamespace(name="PNY RTX 4070 Ti")
        with patch.object(pny_gpu.PnyGpu, "find", return_value=[fresh]):
            dev.reconnect()
        self.assertEqual(unloaded, [1])
        self.assertIs(dev.g, fresh)
        self.assertEqual(dev.sent, [None] * 3)          # next frame rewrites all three LEDs
        with patch.object(pny_gpu.PnyGpu, "find", return_value=[]):
            with self.assertRaisesRegex(OSError, "not reachable yet"):
                dev.reconnect()


class HeadsetSoundPresetTests(unittest.TestCase):
    """Headsets get listening presets (Bass boost, Footsteps / FPS...) through the same per-device filter."""

    def test_headset_presets_are_per_device_and_safe(self):
        import voice
        g733 = "{0.0.0.00000000}.{24B9D3EF-6FE9-4F79-9FE9-88837E3E08CF}"
        lines = voice.section(g733, {"style": "footsteps"})
        self.assertEqual(lines[0], "Device: {24b9d3ef-6fe9-4f79-9fe9-88837e3e08cf}")
        self.assertEqual(lines[1], "Preamp: -5 dB")                      # +5 dB footsteps band, pre-cut to match
        self.assertIn("Filter: ON LSC Fc 180 Hz Gain -6 dB Q 0.71", lines)   # explosions/rumble down
        self.assertEqual(voice.clean({}, "output")["style"], "flat")
        self.assertEqual(voice.clean({"style": "radio"}, "output")["style"], "flat")     # mic styles stay on mics
        self.assertEqual(voice.clean({"style": "bass"}, "input")["style"], "natural")
        self.assertEqual(voice.section(g733, {"style": "flat"}), [])
        self.assertEqual(voice.section(g733, {"style": "bass", "bass": 99})[1], "Preamp: -12 dB")

    def test_route_stores_headset_presets_as_headset_settings(self):
        import voice
        written = []
        with patch.object(voice, "write", written.append), patch.object(service.S, "save"):
            service.route("/api/audio", {"id": "{0.0.0.00000000}.{g733}", "voice": {"style": "footsteps"}})
            service.route("/api/audio", {"id": "{0.0.1.00000000}.{mic}", "voice": {"style": "footsteps"}})
        stored = written[-1]
        self.assertEqual(stored["{0.0.0.00000000}.{g733}"]["style"], "footsteps")
        self.assertEqual(stored["{0.0.1.00000000}.{mic}"]["style"], "natural")


class AsusUpdatesAllowedTests(unittest.TestCase):
    """Armoury Crate stays on for ASUS updates; only its Aura lighting stays blocked."""

    def test_release_restores_only_the_update_parts(self):
        import setup_startup as su
        backup = {"run": [], "tasks": [r"\ASUS\ArmourySocketServer"],
                  "store": [{"key": r"Software\x\B9ECED6F.ArmouryCrate_qmba6cd70vzyy\Task", "state": 2},
                            {"key": r"Software\x\B9ECED6F.AURACreator_qmba6cd70vzyy\Task", "state": 2}],
                  "services": [{"name": "ArmouryCrateService", "start": "auto"},
                               {"name": "LightingService", "start": "auto"}]}
        calls = []
        ok = type("R", (), {"returncode": 0, "stdout": "", "stderr": ""})()
        with patch.object(su, "run", lambda *a: calls.append(a) or ok), \
                patch.object(su, "_write", lambda *a: calls.append(("write",) + a)), \
                patch.object(su, "_save_backup", lambda b: None):
            su._release_asus_updates(backup)
        self.assertIn(("sc", "config", "ArmouryCrateService", "start=", "auto"), calls)
        self.assertIn(("schtasks", "/Change", "/TN", r"\ASUS\ArmourySocketServer", "/ENABLE"), calls)
        self.assertFalse(any("LightingService" in str(c) or "AURACreator" in str(c) for c in calls))
        self.assertEqual([s["name"] for s in backup["services"]], ["LightingService"])     # Aura stays blocked
        self.assertEqual(len(backup["store"]), 1)
        self.assertEqual(backup["tasks"], [])


class StreamDockMonitorTests(unittest.TestCase):
    """The Stream Dock's hardware monitor freezes the RAM's bus: kept fully off, and noticed if it's back."""

    def test_block_disables_it_and_remembers_it_was_automatic(self):
        import setup_startup as su
        calls, saved = [], []
        ok = type("R", (), {"returncode": 0, "stdout": "", "stderr": ""})()
        with patch.object(su.os.path, "exists", return_value=False), patch.object(su.os, "makedirs"), \
                patch.object(su, "BACKUP", "x.json"), patch.object(su, "_read", return_value=None), \
                patch.object(su, "_write"), patch.object(su, "_store_tasks", return_value=[]), \
                patch.object(su, "_save_backup", lambda b: saved.append(json.loads(json.dumps(b)))), \
                patch.object(su, "_service_start_mode",
                             lambda n: "auto" if n == "MiraboxCraftPersistentService" else None), \
                patch.object(su, "run", lambda *a: calls.append(a) or ok):
            su._block_vendors()
        self.assertIn(("sc", "config", "MiraboxCraftPersistentService", "start=", "disabled"), calls)
        self.assertIn(("taskkill", "/F", "/IM", "HWInfoSever.exe"), calls)
        self.assertIn({"name": "MiraboxCraftPersistentService", "start": "auto"}, saved[-1]["services"])

    def test_running_monitor_counts_as_a_rival(self):
        with patch.object(service, "running_exes", return_value={"hwinfosever.exe"}):
            self.assertEqual(service.rival_apps(), ["Stream Dock hardware monitor"])


class DockSoundButtonTests(unittest.TestCase):
    """Stream Dock: switch headset, mute mic."""
    DEVS = [{"id": "q", "kind": "output", "name": "Speakers (HyperX QuadCast S)", "default": False},
            {"id": "g", "kind": "output", "name": "Speakers (Logitech G733 Gaming Headset)", "default": True},
            {"id": "a", "kind": "output", "name": "Headphones (Arctis 5 Game)", "default": False},
            {"id": "c", "kind": "output", "name": "Headset Earphone (Arctis 5 Chat)", "default": False},
            {"id": "m", "kind": "output", "name": "LG ULTRAGEAR (NVIDIA High Definition Audio)", "default": False},
            {"id": "mic", "kind": "input", "name": "Microphone (HyperX QuadCast S)", "default": True, "muted": False}]

    def run_action(self, a, devs):
        import audio
        calls = []
        with patch.object(audio, "devices", return_value=devs), \
                patch.object(audio, "set_default", lambda i: calls.append(("default", i))), \
                patch.object(audio, "set_mute", lambda i, m: calls.append(("mute", i, m))), \
                patch.object(service, "notify"):
            return service.sound_action(a), calls

    def test_switch_goes_between_headsets_only(self):
        self.assertEqual(self.run_action("next-headset", self.DEVS)[1], [("default", "a")])
        flipped = [dict(d, default=d["id"] == "a") for d in self.DEVS]
        self.assertEqual(self.run_action("next-headset", flipped)[1], [("default", "g")])   # skips Chat, mic, monitor

    def test_mic_mute_toggles_the_default_mic(self):
        result, calls = self.run_action("mic-mute", self.DEVS)
        self.assertEqual((result, calls), ({"muted": True}, [("mute", "mic", True)]))


class GameSoundTests(unittest.TestCase):
    """A running game puts its preset on the default headset; closing it brings your own sound back."""

    def test_game_preset_applies_then_reverts_and_never_overwrites_your_setting(self):
        import audio
        import voice
        g733 = "{0.0.0.00000000}.{g733}"
        written, saved = [], {g733: {"style": "bass"}}
        stop = type("Stop", (), {"n": 0})()
        stop.wait = lambda _s: (setattr(stop, "n", stop.n + 1) or stop.n > 3)       # run three rounds
        running = iter([{"valorant-win64-shipping.exe"}, {"valorant-win64-shipping.exe"}, set()])
        with patch.object(service, "STOP", stop), patch.object(service, "running_exes", lambda: next(running)), \
                patch.object(audio, "devices", return_value=[{"id": g733, "kind": "output", "default": True}]), \
                patch.object(voice, "installed", return_value=True), \
                patch.object(voice, "write", lambda v: written.append({k: dict(x) for k, x in v.items()})), \
                patch.dict(service.S.s, {"voice": saved, "game_sound": {}}):
            service.game_sound_loop()
        self.assertEqual(len(written), 2, "once when Valorant starts, once when it closes (not every 5 s)")
        self.assertEqual(written[0][g733]["style"], "footsteps")                   # Valorant's default
        self.assertEqual(written[1][g733]["style"], "bass")                        # your own sound is back
        self.assertEqual(saved[g733]["style"], "bass")                             # never saved over
        self.assertEqual(service.GAME_OVERLAY, {})

    def test_game_route_validates(self):
        with patch.object(service.S, "save"), patch.dict(service.S.s, {"game_sound": {}}):
            service.route("/api/game-sound", {"cs2.exe": "footsteps", "valorant-win64-shipping.exe": ""})
            self.assertEqual(service.game_sound_rules()["cs2.exe"], "footsteps")
            self.assertEqual(service.game_sound_rules()["valorant-win64-shipping.exe"], "")
            with self.assertRaisesRegex(ValueError, "Choose a game"):
                service.route("/api/game-sound", {"notepad.exe": "bass"})
            with self.assertRaisesRegex(ValueError, "Choose a game"):
                service.route("/api/game-sound", {"cs2.exe": "radio"})                # a mic style isn't a headset preset

class UpdateNoticeTests(unittest.TestCase):
    def test_only_newer_versions_count(self):
        self.assertEqual(service.newer("v2.6.0", "2.5.3"), "2.6.0")
        self.assertEqual(service.newer("2.5.10", "2.5.9"), "2.5.10")      # numeric, not text order
        self.assertIsNone(service.newer("v2.5.3", "2.5.3"))
        self.assertIsNone(service.newer("v2.4.9", "2.5.3"))
        self.assertIsNone(service.newer("nightly", "2.5.3"))
        self.assertIsNone(service.newer(None, "2.5.3"))


if __name__ == "__main__":
    unittest.main()
