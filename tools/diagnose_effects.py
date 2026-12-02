"""Read the local app topology, then exercise all effect routes with simulated transports.

Run: python -B tools/diagnose_effects.py [--output path.json]
Re-run from captured topology: python -B tools/diagnose_effects.py --snapshot path.json
No requests that change the running app or read desktop/audio data are sent.
"""
import argparse
from collections import Counter
from contextlib import ExitStack
from copy import deepcopy
import json
from pathlib import Path
import sys
import threading
from types import SimpleNamespace
from unittest.mock import patch
from urllib.request import urlopen

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import adapters
import effects
import kraken
import service
import zones


FRAMES = (0.0, 0.19, 0.47, 1.12, 2.67, 5.31, 13.73)
BLACK = (0, 0, 0)


def live_snapshot(port):
    def get(path):
        # Paths are fixed, and the running service receives only GET requests.
        with urlopen(f"http://127.0.0.1:{port}{path}", timeout=15) as response:
            return response.read()

    observed = {}

    def probe(path, verify):
        try:
            body = get(path)
            if not verify(body):
                raise ValueError("unexpected response")
            observed[path] = "responded"
            return body
        except Exception as exc:
            observed[path] = type(exc).__name__ + ": " + str(exc)
            return None

    def json_dict(body):
        return isinstance(json.loads(body), dict)

    raw = probe("/api/state", json_dict)
    if not raw:
        raise RuntimeError(observed["/api/state"])
    state = json.loads(raw)
    probe("/api/health", lambda body: json.loads(body).get("ok") is True)
    probe("/api/quick", json_dict)
    frames = json.loads(probe("/api/frames", json_dict) or b"{}")
    probe("/", lambda body: b"Mochi RGB" in body)
    probe("/quick.html", lambda body: b"Mochi" in body)
    probe("/phone.html", lambda body: b"Mochi" in body)
    if state.get("screen", {}).get("live"):
        probe("/api/lcd", lambda body: body.startswith(b"\xff\xd8"))
    keys = ("name", "kind", "leds", "zones", "keys", "natives", "on", "approx", "error")
    devices = []
    for row in state["devices"]:
        entry = {key: row.get(key) for key in keys}
        frame = frames.get(row["name"])
        entry["observed_preview_leds"] = len(frame) if isinstance(frame, list) else None
        devices.append(entry)
    return {"devices": devices, "read_only_endpoints": observed,
            "lcd": {key: state.get("screen", {}).get(key) for key in ("design", "mode", "live")}}


class RecordingTransport:
    def __init__(self):
        self.commands = []

    def record(self, name):
        def record_command(*args):
            self.commands.append((name, args))
            return True
        return record_command

    def write(self, payload):
        self.commands.append(("hid.output", (bytes(payload),)))
        return True

    def close(self):
        pass


def simulated_adapter(row):
    """Call real adapter code, using inert objects instead of any device handles."""
    name = row["name"]
    transport = RecordingTransport()
    worker = None
    with patch.object(adapters, "HidDevice", return_value=transport):
        if name == "ASUS motherboard":
            spec = [("Motherboard" if label == "Motherboard" else label,
                     4 if label == "Motherboard" else index - 1, 0, count)
                    for index, (label, _, count) in enumerate(row["zones"])]
            device = adapters.AuraAdapter(SimpleNamespace(info=None, zones=spec, connect=lambda _: None))
        elif name.startswith("Razer "):
            device = adapters.RazerAdapter(SimpleNamespace(name=name, info=None, breathing="Breathing" in row["natives"],
                                                          _send=transport.record("razer.report")))
        elif name == "HyperX QuadCast S":
            device = adapters.QuadCastAdapter(SimpleNamespace(info=None, frame=transport.record("quadcast.frame")))
        elif name == "SteelSeries Arctis 5" or name == "Logitech G733":
            unit = SimpleNamespace(zones={i: zone[0] for i, zone in enumerate(row["zones"])},
                                   apply_zone=transport.record("headset.zone"), apply_native=transport.record("headset.native"),
                                   natives=row["natives"])
            if name == "Logitech G733":
                unit.load = lambda: unit
            device = adapters.ZoneAdapter(unit, name, row["kind"])
        elif name == "Logitech G715":
            unit = SimpleNamespace(name=name, keys=row["keys"], frame=transport.record("hidpp.per_key"))
            with patch.object(threading.Thread, "start"):
                device = adapters.G715Adapter(unit)
            device.zones = [tuple(zone) for zone in row["zones"]]
        elif row["kind"] == "memory" and name.startswith("Corsair RAM"):
            sticks = [SimpleNamespace(addr=0x58 + i, leds=count, set_colors=transport.record(f"smbus.stick_{i + 1}"))
                      for i, (_, _, count) in enumerate(row["zones"])]
            device = adapters.RamAdapter(sticks, transport)
        elif name.startswith("PNY ") and row["kind"] == "gpu":
            device = adapters.GpuAdapter(SimpleNamespace(name=name, set_led=transport.record("gpu.led")))
        elif name == "NZXT Kraken ring":
            worker = service.engine.KrakenWorker()
            device = adapters.KrakenRingAdapter(worker)
        elif name == "NZXT fans & strips":
            worker = service.engine.KrakenWorker()
            width = adapters.FanLightsAdapter.PER_CHANNEL
            tags = {spec: identifier for identifier, spec in zones.NZXT_ACCESSORIES.items()}
            worker.fan_accessories = {}
            for label, offset, count in row["zones"]:
                # The presentation names and counts identify the accessory fixture. The
                # installed fan population and exact controller port are still unverified.
                model = label.split(" · ", 1)[-1].split(" (", 1)[0]
                worker.fan_accessories.setdefault(offset // width, []).append(tags[(model, count)])
            device = adapters.FanLightsAdapter(worker, list(worker.fan_accessories))
        else:
            raise ValueError("no simulated transport for this model")
    assert device.leds == row["leds"], f"adapter LED count {device.leds} differs from snapshot"
    assert [list(zone) for zone in device.zones] == row["zones"], "adapter zones differ from snapshot"
    transport.commands.clear()
    return device, transport, worker


def settings_for(scope, device, effect, brightness=72):
    settings = {**service.DEFAULTS, "effect": "Static", "color": "#C24583", "color2": "#2EC6E3",
                "brightness": brightness, "case_brightness": brightness, "tune": {}}
    if scope == "global":
        settings["effect"] = effect
    else:
        settings["tune"] = {device.name: {"effect": effect}}
    return settings


def check_frame(frame, count):
    assert len(frame) == count, f"rendered {len(frame)} values for {count} LEDs"
    assert all(len(rgb) == 3 and all(type(c) is int and 0 <= c <= 255 for c in rgb) for rgb in frame), "invalid RGB frame"


def dispatch(device, worker, frame, native):
    if not native:
        device.frame(frame)
    if worker is None:
        return
    ring_hw, ring_frame = worker.ring_output
    if ring_hw:
        packet = kraken.hue2_effect_packet(0, *ring_hw)
        assert packet, "no packet generated for native ring effect"
    elif device.kind == "cooler":
        assert ring_frame == frame
    if worker.fan_hw:
        for channel, spec in worker.fan_hw.items():
            packet = kraken.hue2_effect_packet(channel, *spec)
            assert packet, "no packet generated for native fan effect"
    if device.kind == "fans" and not native:
        flat = [rgb for channel in device.channels for rgb in worker.fan_frame[channel]]
        assert flat == frame, "fan controller frame lost or misplaced an LED"


def exercise(scope, row, effect, mock_input):
    device, transport, worker = simulated_adapter(row)
    settings = settings_for(scope, device, effect)
    spans = {device.name: (0.13, 0.87)}
    output = []
    for t in FRAMES:
        mock_input.t = t
        effects.SENSORS.update(gpu=40 + int(t * 4), liquid=29 + int(t * 2))
        frame, _animated, native, preview = service.render_device(device, settings, spans, t)
        check_frame(frame, device.leds)
        if preview is not None:
            check_frame(preview, device.leds)
        assert not native or preview is not None, "native effect has no preview"
        dispatch(device, worker, frame, native)
        output.append(tuple(preview if preview is not None else frame))
    visible = any(rgb != BLACK for frame in output for rgb in frame)
    if effects.resolve(effect) == "Off":
        assert not visible, "off effect left a lit pixel"
    assert transport.commands or worker is not None, "adapter issued no simulated command"
    dispatch_mode = "native-device" if native else "native-zone" if preview is not None else "software"
    effective = (getattr(device, "aliases", {}).get(effect[7:]) or service.native_eq(device.name, effect[7:])
                 if effect.startswith("native:") else effects.resolve(effect))
    effective = effects.for_device(effective, device.leds) if dispatch_mode == "software" else effective
    return {"dispatch": dispatch_mode, "visible_sample": visible, "distinct_frames": len(set(output)),
            "simulated_commands": len(transport.commands) or None, "preview_effect": effective}


def native_razer_brightness(row, effect):
    command_sets, previews = [], []
    for brightness in (25, 100):
        device, transport, _ = simulated_adapter(row)
        settings = settings_for("device-native", device, effect, brightness)
        _, _, native, preview = service.render_device(device, settings, {}, 1.12)
        if not native:
            return None
        command_sets.append([arguments[1:] for name, arguments in transport.commands if name == "razer.report"])
        previews.append(preview)
    if previews[0] != previews[1] and command_sets[0] == command_sets[1]:
        return "25% and 100% request produce identical simulated Razer commands despite a dimmer on-screen preview"
    return None


def verify_workflows(fixture, catalog):
    tests = {}

    def check(name, fn):
        try:
            fn()
            tests[name] = "pass"
        except Exception as exc:
            tests[name] = f"fail: {type(exc).__name__}: {exc}"

    def strips():
        for at in range(0, len(catalog), 40):
            group = catalog[at:at + 40]
            result = service.fx_strips("|".join(group), 24)
            assert list(result) == group
            assert all(len(row) == 24 and all(len(rgb) == 6 and int(rgb, 16) >= 0 for rgb in row) for row in result.values())

    def tuning():
        row = next(row for row in fixture if row["name"] == "SteelSeries Arctis 5")
        device, _, _ = simulated_adapter(row)
        service.S.devices = [device]
        service.S.s = settings_for("global", device, "Static", brightness=100)
        service.route("/api/device-tune", {"name": device.name, "zone": row["zones"][0][0], "off": True})
        service.route("/api/device-tune", {"name": device.name, "group": {"leds": [1], "effect": "Static", "color": "#00FF00"}})
        frame, *_ = service.render_device(device, service.S.s, {}, 0)
        assert frame == [BLACK, (0, 255, 0)], frame
        service.route("/api/device-tune", {"name": device.name, "reset": True})
        assert device.name not in service.S.s["tune"]

    def screen():
        worker = service.engine.KrakenWorker()
        service.S.kraken = worker
        try:
            with (
                patch.object(service, "pc_mochi", return_value=True),
                patch.object(service, "media_ok", lambda name, *_: name == "fixture.png"),
                patch.object(service, "media_list", return_value=[{"name": "fixture.png"}]),
                patch.object(service, "web_integrations", return_value=[("Fixture", "http://fixture.invalid/screen")]),
            ):
                for name, mode in service.MODES.items():
                    result = service.route("/api/screen", {"design": name})
                    assert result["design"] == name, result
                    command, args = worker.q.get_nowait()
                    assert command == "screen"
                    if mode.get("kind") == "color":
                        assert args == ("color", service.hex_rgb(service.S.s["color"]))
                    elif mode.get("kind") == "liquid":
                        assert args == ("liquid", None)
                    else:
                        assert args == ("web", result["url"])
                        if mode.get("page"):
                            assert f"/screens/{mode['page']}" in args[1], args
        finally:
            service.S.kraken = None

    def selection():
        service.S.devices = []
        service.S.s = deepcopy(service.DEFAULTS)
        for effect in catalog:
            service.route("/api/lighting", {"effect": effect})
            assert service.S.s["effect"] == effect

    def model_catalogs():
        catalogs = {}
        service.S.devices = []
        service.S.s = deepcopy(service.DEFAULTS)
        for row in fixture:
            device, _, _ = simulated_adapter(row)
            service.S.devices.append(device)
            choices = effects.device_catalog(device, row["natives"])
            catalogs[device.name] = choices
            assert len(choices) == len({choice["id"] for choice in choices}), "Duplicate effect ID"
            for choice in choices:
                service.route("/api/device-tune", {"name": device.name, "effect": choice["id"]})
                assert service.S.s["tune"][device.name]["effect"] == choice["id"]
        for name in ("Logitech G715", "PNY RTX 4070 Ti", "HyperX QuadCast S", "SteelSeries Arctis 5"):
            if name in catalogs:
                assert catalogs[name] and all(entry["source"] != "controller" for entry in catalogs[name]), name
        ring = catalogs.get("NZXT Kraken ring", [])
        if ring:
            by_id = {entry["id"]: entry for entry in ring}
            assert {row["name"] for row in ring if row["source"] == "controller"} == {"Pulse", "Breathing"}
            for key in ("native:Rainbow wave", "Wings", "Stack"):
                assert by_id[key]["source"] == "software", key
        fans = catalogs.get("NZXT fans & strips", [])
        if fans:
            assert all(row["source"] == "software" for row in fans)
            assert any(row["id"] == "Stack" for row in fans)

    def transient_probe():
        row = next(row for row in fixture if row["name"] == "SteelSeries Arctis 5")
        device, transport, _ = simulated_adapter(row)
        service.S.devices = [device]
        service.S.s = settings_for("global", device, "Off")
        original = deepcopy(service.S.s)
        api = "/api/diagnostics/effects"
        for bad in ({"effects": {device.name: "native:Unsupported"}}, {"effects": {device.name: "Static"}, "seconds": 0}):
            try:
                service.route(api, bad)
            except ValueError:
                pass
            else:
                raise AssertionError("Invalid probe request accepted")
        assert not service.S.lighting_probes
        accepted = service.route(api, {"effects": {device.name: "Static"}, "seconds": 3})
        stop = threading.Event()
        ticks = []

        def wait(_delay):
            ticks.append(True)
            if len(ticks) == 1:
                service.route(api, {"clear": True})
            else:
                stop.set()

        with (
            patch.object(service, "STOP", stop),
            patch.object(stop, "wait", side_effect=wait),
            patch.object(service, "reapply_hw"),
            patch.object(service.S, "save", side_effect=AssertionError("Temporary probe tried to save settings")) as save,
        ):
            service.device_loop(device)
            save.assert_not_called()
        status = service.lighting_probe_status()[device.name]
        assert status["run"] == accepted["run"] and status["samples"] == status["submissions"] == 1, status
        assert not status["active"] and status["preview_lit"] and not status["driver_error"], status
        assert len(transport.commands) == 4, "Expect two lit zone commands followed by the two restored off commands"
        assert service.S.frames[device.name] == [BLACK, BLACK] and service.S.s == original

    def g_tide():
        row = next(row for row in fixture if row["name"] == "SteelSeries Arctis 5")
        device, _, _ = simulated_adapter(row)
        settings = settings_for("device", device, "G tide")
        frames = [tuple(service.render_device(device, settings, {}, t)[0]) for t in FRAMES]
        assert len(set(frames)) > 1, "G tide is frozen on the two-LED Arctis 5"
        assert effects.for_device("G tide", effects.MIN_SPATIAL_LEDS) == "G tide"

    check("render preview strips for each catalog entry", strips)
    if any(row["name"] == "SteelSeries Arctis 5" for row in fixture):
        check("one-zone off, right LED override, and reset", tuning)
        check("G tide moves on two LEDs and keeps its own animation on larger devices", g_tide)
        if hasattr(service, "start_lighting_probe"):
            check("temporary diagnostic records output, restores the look, and never saves", transient_probe)
    check("all LCD modes dispatch through the cooler queue", screen)
    check("all catalog entries accepted by the global lighting API", selection)
    if hasattr(effects, "device_catalog"):
        check("all model menus accepted by the per-device selection API with accurate sources", model_catalogs)
    return tests


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=47900)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--snapshot", type=Path, help="reuse a previous report's topology without contacting a running app")
    args = parser.parse_args()
    snapshot = (json.loads(args.snapshot.read_text(encoding="utf-8"))["live_snapshot"] if args.snapshot
                else live_snapshot(args.port))
    mock = SimpleNamespace(t=0.0)
    state = service.State()
    state.s = deepcopy(service.DEFAULTS)
    state.save = lambda: None
    catalog = list(dict.fromkeys([*effects.EFFECTS, *effects.VENDOR_EFFECTS]))
    failures, warnings, coverage, matrix, device_catalogs = [], [], Counter(), {}, {}
    if not snapshot["devices"]:
        failures.append({"test": "topology", "failure": "No devices were available to exercise"})
    with ExitStack() as stack:
        stack.enter_context(patch.object(service, "S", state))
        stack.enter_context(patch.object(effects, "SENSORS", dict(effects.SENSORS)))
        stack.enter_context(patch.object(effects.live, "key_age", lambda *_: min(4, mock.t % 1.4)))
        stack.enter_context(patch.object(effects.live, "mouse_age", lambda: min(4, mock.t % 1.4)))
        stack.enter_context(patch.object(effects.live, "screen_colour", lambda x, y: (int(255 * x), int(255 * y), int(255 * (mock.t % 1)))))
        stack.enter_context(patch.object(effects.live, "audio_level", lambda x: min(1, .2 + (x + mock.t) % .81)))
        for row in snapshot["devices"]:
            name = row["name"]
            try:
                simulated, _, _ = simulated_adapter(row)
            except Exception as exc:
                failures.append({"device": name, "test": "topology", "failure": str(exc)})
                continue
            cases = [(scope, fx) for scope in ("global", "device") for fx in catalog]
            model_entries = effects.device_catalog(simulated, row["natives"]) if hasattr(effects, "device_catalog") else []
            device_catalogs[name] = model_entries
            native_ids = dict.fromkeys([*("native:" + fx for fx in row["natives"]),
                                        *(entry["id"] for entry in model_entries if entry["id"].startswith("native:"))])
            cases += [("device-native", fx) for fx in native_ids]
            matrix[name] = []
            for scope, effect in cases:
                test = {"device": name, "scope": scope, "effect": effect}
                try:
                    result = exercise(scope, row, effect, mock)
                    matrix[name].append({**test, **result})
                    coverage[result["dispatch"]] += 1
                    if not result["visible_sample"] and effects.resolve(effect) != "Off":
                        warnings.append({**test, "finding": "all seven sampled frames were black"})
                    elif result["distinct_frames"] == 1 and result["preview_effect"] in effects.ANIMATED:
                        warnings.append({**test, "finding": "animation made no visible change in the seven sampled frames"})
                    if scope == "device-native" and name.startswith("Razer "):
                        finding = native_razer_brightness(row, effect)
                        if finding:
                            warnings.append({**test, "finding": finding})
                except Exception as exc:
                    failures.append({**test, "failure": f"{type(exc).__name__}: {exc}"})
        workflows = verify_workflows(snapshot["devices"], catalog)
    summary = {"devices_read": len(snapshot["devices"]), "catalog_entries": len(catalog),
               "primary_device_menu_entries": sum(map(len, device_catalogs.values())),
               "simulated_effect_cases_passed": sum(coverage.values()), "dispatch": dict(coverage),
               "failures": len(failures), "sampled_warnings": len(warnings),
               "workflows": workflows, "running_service_reads": None if args.snapshot else snapshot["read_only_endpoints"],
               "physical_write_tests": 0, "effects_verified_on_hardware": 0}
    print(json.dumps(summary, indent=2))
    for problem in failures[:15] + warnings[:15]:
        print(json.dumps(problem))
    if args.output:
        args.output.write_text(json.dumps({"summary": summary, "live_snapshot": snapshot, "failures": failures,
                                          "warnings": warnings, "device_catalogs": device_catalogs, "cases": matrix},
                                         indent=2), encoding="utf-8")
    if failures or any(result != "pass" for result in workflows.values()):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
