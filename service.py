"""Mochi RGB background service.

Runs every device, the effects engine, the Kraken (screen, pump, fans) and the
wallpaper matching, and serves the app window at http://127.0.0.1:47900 (this
PC only). Start it with launcher.pyw; it keeps running when the window closes.
"""
import base64
import ctypes
import json
import os
import re
import socket
import subprocess
import sys
import threading
import time
import traceback
import urllib.parse
import urllib.request
from contextlib import ExitStack, nullcontext
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import adapters  # noqa: E402
import app_diagnostics  # noqa: E402
import device_health  # noqa: E402
import capabilities  # noqa: E402
import effects  # noqa: E402
import engine  # noqa: E402
import fan_sensors  # noqa: E402
import kblayout  # noqa: E402
import hwsettings  # noqa: E402
import lighting_diag  # noqa: E402
import mlog  # noqa: E402
import screen_framing  # noqa: E402
import wallpapers  # noqa: E402

# --port N: a second copy for testing (with --ui-only it touches no device)
PORT = int(sys.argv[sys.argv.index("--port") + 1]) if "--port" in sys.argv else 47900
VERSION = "2.5.5"
# DNS-rebinding guard: a web page can only reach this service under one of these names.
HOSTS = {f"127.0.0.1:{PORT}", f"localhost:{PORT}"}
STOP = threading.Event()         # set while Mochi RGB quits: every device loop finishes its frame and stops
SHUTDOWN_REQUESTED = threading.Event()
# Cooler-screen modes: NZXT CAM's "Display Mode" list for the Kraken Elite (same names, same order, read from
# CAM's own files), with Mochi on top and Mochi RGB's own extras at the end.
#   kind      page (a design in screens/) | mochi (the Mochi app's page with your picture) | web (a web
#             integration saved in CAM) | color | liquid (the cooler's own liquid screen)
#   opts      what a mode starts with; the person's own choices are kept in settings "screen_options"
#   controls  what can be set: show/a/b/c readings, style, bg (picture behind, needs_bg = it must have one), dim,
#             logo, num/txt/logoc colours, h24, items + every (carousel), url (web integration), temps
METRIC_KEYS = ("cpu", "gpu", "liquid", "cpuload", "gpuload", "cpuclock", "gpuclock")
COLOR_KEYS = ("num", "txt", "logoc")
_INFO_STYLES = ["radial", "full", "radial2"]          # CAM: Radial Fill, Full Fill, Radial Gradient
SCREEN_MODES = [
    {"id": "mochi", "name": "Mochi", "kind": "mochi", "opts": {}, "controls": ["bg"], "images_only": True},
    {"id": "media", "name": "Image/GIF", "page": "media.html", "opts": {"temps": "0", "dim": "0"}, "needs_bg": True,
     "controls": ["bg", "temps", "dim"]},
    {"id": "single", "name": "Single Infographic", "page": "single.html", "opts": {"show": "liquid", "style": "radial"},
     "controls": ["show", "style", "logo", "num", "txt", "logoc"], "styles": _INFO_STYLES},
    {"id": "single_gif", "name": "Single Infographic + GIF", "page": "single.html", "needs_bg": True,
     "opts": {"show": "cpu", "style": "radial2"}, "controls": ["show", "style", "bg", "dim", "logo", "num", "txt", "logoc"],
     "styles": _INFO_STYLES},
    {"id": "dual", "name": "Dual Infographic", "page": "duo.html", "opts": {"a": "cpu", "b": "gpu", "style": "rings"},
     "controls": ["a", "b", "logo", "num", "txt", "logoc"]},
    {"id": "dual_gif", "name": "Dual Infographic + GIF", "page": "duo.html", "needs_bg": True,
     "opts": {"a": "cpu", "b": "gpu", "style": "base", "logo": "1"}, "controls": ["a", "b", "bg", "dim", "logo", "num", "txt", "logoc"]},
    {"id": "triple", "name": "Triple Infographic", "page": "triple.html", "opts": {"a": "cpu", "b": "gpu", "c": "liquid", "logo": "1"},
     "controls": ["a", "b", "c", "logo", "num", "txt", "logoc"]},
    {"id": "triple_gif", "name": "Triple Infographic + GIF", "page": "triple.html", "needs_bg": True,
     "opts": {"a": "cpu", "b": "gpu", "c": "liquid", "logo": "1"}, "controls": ["a", "b", "c", "bg", "dim", "logo", "num", "txt", "logoc"]},
    {"id": "clock", "name": "Clockface", "page": "clock.html", "opts": {"h24": "0"}, "controls": ["h24", "bg", "dim"]},
    {"id": "audio", "name": "Audio Visual", "page": "audio.html", "opts": {"style": "ring", "logo": "0"},
     "controls": ["style", "logo", "bg", "dim"], "styles": ["ring", "bars"]},
    {"id": "web", "name": "Web Integration", "kind": "web", "opts": {}, "controls": ["url"]},
    {"id": "carousel", "name": "Carousel", "page": "carousel.html", "opts": {"items": "triple,dual,clock", "every": "10"},
     "controls": ["items", "every"]},
    {"id": "particles", "name": "Particle Density", "page": "particles.html", "opts": {"a": "cpuload", "b": "gpuload"},
     "controls": ["a", "b", "bg", "dim"]},
    {"id": "stats", "name": "System bars", "page": "stats.html", "extra": True, "opts": {}, "controls": ["bg", "dim", "logo"]},
    {"id": "color", "name": "Solid color", "kind": "color", "extra": True, "opts": {}, "controls": []},
    {"id": "liquid_hw", "name": "The cooler's own liquid screen", "kind": "liquid", "extra": True, "opts": {}, "controls": []},
]
MODES = {m["id"]: m for m in SCREEN_MODES}
for _mode in SCREEN_MODES:
    if "bg" in _mode["controls"]:
        _mode["controls"].extend(screen_framing.FRAME)
CAROUSEL_OK = [m["id"] for m in SCREEN_MODES if m.get("page") and m["id"] != "carousel"]
MEDIA_TYPES = {".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".gif": "image/gif",
               ".webp": "image/webp", ".bmp": "image/bmp", ".mp4": "video/mp4", ".webm": "video/webm",
               ".mov": "video/quicktime", ".m4v": "video/mp4"}
DATA = os.path.join(HERE, "data")   # not AppData: app containers redirect AppData writes
SETTINGS = os.path.join(DATA, "settings.json")
MEDIA = os.path.join(DATA, "media")
LOG = os.path.join(DATA, "service.log")
UI = os.path.join(HERE, "ui")

DEFAULTS = {
    "effect": "Static", "color": "#FFB7C5", "color2": "#A7D8F0", "speed": 1.0, "brightness": 100,
    "case_brightness": 50,
    "tune": {},   # per-device overrides: {device name: {"color": "#RRGGBB", "brightness": 5..100}}
    "disabled": [], "match_wallpaper": False,
    "wallpaper_source": "folders",   # "folders" (your own pictures) or "online" (Wallhaven, by color)
    "wallpaper_folders": None,       # None = first start: wallpapers.default_folders()
    "wallpaper_categories": "110",   # Wallhaven: general + anime (Safe for work only, always)
    "kraken_owned": False, "screen_mode": "web",
    "screen_value": f"http://127.0.0.1:{PORT}/screens/duo.html?accent=FFB7C5&accent2=A7D8F0",
    "screen_design": None,           # the design showing (None: a picture, GIF, web page or the cooler's own screen)
    "screen_options": {},            # {design id: {option: value}} what was chosen for each design
    "screen_photo": None,            # your own picture / GIF / video: Next screen comes back to it too
    "screen_temps": True, "screen_brightness": 60, "cooling": "Balanced", "fans": "Balanced",
    "gpu_fans": "Auto",
    "wallpaper_pins": {},   # {"portrait"/"landscape": path} screens whose picture you chose yourself (color matching leaves them alone)
    "power": True,
    "tray": True,                    # the Mochi RGB icon in the notification area
    "sleep_lights_off": True,        # lights go dark while the PC sleeps, and come back on wake
    "display_lights_off": False,     # ...and also while the screens are off
    "lock_lights_off": False,        # ...and also while the PC is locked
    "battery_alerts": True,          # Windows notice when a wireless device runs low
    "phone": False,                  # control from a phone on the home network (phone.py); off until switched on
    "phone_devices": [],             # paired phones (only a hash of each phone's key is kept)
    "setup_done": False,             # the welcome screen (what Mochi RGB found on this PC) was seen
    "hw": {},                        # {device: {setting: value}} device settings chosen here that Mochi puts back
}
# Other lighting apps: running at the same time, they fight Mochi RGB over the same devices.
RIVALS = {"lghub.exe": "Logitech G HUB", "lghub_agent.exe": "Logitech G HUB", "RazerAppEngine.exe": "Razer Synapse",
          "Razer Synapse 3.exe": "Razer Synapse", "Razer Synapse Service.exe": "Razer Synapse",
          "iCUE.exe": "Corsair iCUE", "SteelSeriesGG.exe": "SteelSeries GG", "SteelSeriesGGEZ.exe": "SteelSeries GG",
          "NGENUITY.exe": "HyperX NGENUITY",       # Armoury Crate itself is allowed (ASUS updates); its Aura is not
          "LightingService.exe": "Armoury Crate (Aura)", "NZXT CAM.exe": "NZXT CAM", "VelocityX.exe": "PNY VelocityX",
          "SignalRgb.exe": "SignalRGB", "MSI.CentralServer.exe": "MSI Center", "RGBFusion.exe": "Gigabyte RGB Fusion",
          "GCC.exe": "Gigabyte Control Center", "L-Connect 3.exe": "Lian Li L-Connect", "OpenRGB.exe": "OpenRGB",
          "HWInfoSever.exe": "Stream Dock hardware monitor"}   # freezes the RAM's memory bus
COOLING = {   # pump curve by liquid °C (the cooler forces 100% at 60 °C itself)
    "Quiet": [(20, 40), (35, 60), (40, 80), (45, 100)],
    "Balanced": [(20, 60), (30, 75), (35, 85), (40, 100)],
    "Performance": [(20, 80), (35, 100)],
}
FANS = {
    "Silent": [(20, 20), (35, 25), (40, 40), (45, 70), (50, 100)],
    "Balanced": [(20, 25), (35, 35), (40, 60), (45, 85), (50, 100)],
    "Performance": [(20, 40), (35, 60), (40, 85), (45, 100)],
    "Full speed": [(20, 100), (60, 100)],
}
GPU_FANS = {   # GPU fan % by GPU °C; "Auto" hands the fans back to the NVIDIA driver
    "Auto": None,
    "Quiet": [(40, 30), (60, 38), (70, 55), (78, 80), (85, 100)],
    "Balanced": [(35, 30), (55, 45), (65, 62), (75, 85), (82, 100)],
    "Performance": [(30, 40), (50, 60), (60, 80), (70, 100)],
    "Full speed": [(0, 100)],
}
COOLING_FIELDS = {
    "pump": ("cooling", COOLING),
    "fans": ("fans", FANS),
    "gpu_fans": ("gpu_fans", GPU_FANS),
}
INSIDE_CASE = {"memory", "motherboard", "cooler", "fans", "gpu"}   # use case_brightness
ORDER = ["gpu", "memory", "motherboard", "cooler", "fans", "keyboard", "mouse", "accessory", "microphone", "headset"]


def log(msg):
    mlog.write(msg)


def friendly_error(dev, e):
    """What the window shows when a device can't take its colors right now."""
    text = str(e)
    low = text.lower()
    if "firmware refused" in low or "stopped answering" in low:
        return text
    if any(w in low for w in ("asleep", "switched off", "is off", "no reply", "not reachable")):
        return "Asleep or switched off. Its lights come back when it wakes."
    if any(w in low for w in ("could not open", "not connected", "write failed", "refused", "error 2)")):
        return "Not connected. Mochi RGB reconnects as soon as it's back."
    if "busy" in low:
        return "Busy: another program is using it. Retrying…"
    return text


def hex_rgb(h):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def check_hex(v):
    """'#RRGGBB' in upper case, or ValueError (shown to the user) for anything else."""
    import re
    v = str(v).strip().upper()
    if not v.startswith("#"):
        v = "#" + v
    if not re.fullmatch(r"#[0-9A-F]{6}", v):
        raise ValueError(f"'{v}' isn't a hex color like #FFB7C5")
    return v


class State:
    def __init__(self):
        self.lock = threading.RLock()
        self.kraken_lock = threading.Lock()
        try:
            with open(SETTINGS, encoding="utf-8") as f:
                saved = json.load(f)
            if not isinstance(saved, dict):
                raise ValueError("Settings must contain a JSON object")
            # Settings from before the welcome screen existed: that PC is set up already.
            self.s = {**DEFAULTS, "setup_done": True, **saved}
        except (OSError, ValueError):
            self.s = dict(DEFAULTS)
        self.s.pop("installed_fans", None)
        for key, presets in COOLING_FIELDS.values():
            current = self.s[key]
            if not isinstance(current, str) or current not in presets:
                self.s[key] = DEFAULTS[key]
        self.devices = []          # adapters
        self.errors = {}           # adapter name -> last error
        self.device_health = device_health.Monitor()
        self.kraken = None
        self.gpu_fans = None       # pny_gpu.GpuFans
        self.gpu = {}              # GPU temperature / fan readings for the UI
        self.board_fans = []       # tachometers published by an active Windows sensor provider
        self.radiator_fan_count = fan_sensors.radiator_fan_count(os.path.join(DATA, "cooling-layout.json"))
        self.cpu = None            # CPU package temperature
        self.battery = {}          # device name -> {percent, charging, full, t}
        self.frames = {}           # device name -> last frame, for the live LED preview
        self.approx = {}           # device name -> True while its preview is Mochi's drawing of the chip's own effect
        self.natives = {}          # device name -> its own built-in effects
        self.art = {}              # device name -> original picture spec (vendor_art)
        self.t0 = time.time()
        self.version = 0           # bumps when lighting settings change
        self.lighting_probes = {}
        self.wallpaper = {}
        self.dark = set()          # why the lights are dark right now: "sleep", "display", "lock"
        self.tray_seen = 0         # last time the tray icon asked for the state
        self.threads = []          # device threads (joined when quitting)
        self.scan = None           # last hardware scan (scan.py)

    def save(self):
        """Write settings atomically: a crash or power cut mid-write can never leave a broken file."""
        os.makedirs(DATA, exist_ok=True)
        with self.lock:
            text = json.dumps(self.s, indent=2)
            tmp = SETTINGS + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                f.write(text)
                f.flush()
                os.fsync(f.fileno())
            os.replace(tmp, SETTINGS)


S = State()


# --- lighting engine ------------------------------------------------------------------
def layout():
    """Give each LED a position 0..1 across the whole PC so waves flow device to device."""
    devs = [d for d in S.devices if d.name not in S.s["disabled"]]
    devs.sort(key=lambda d: ORDER.index(d.kind) if d.kind in ORDER else 99)
    total = sum(max(1, min(d.leds, 30)) for d in devs) or 1
    spans, pos = {}, 0
    for d in devs:
        w = max(1, min(d.leds, 30))
        spans[d.name] = (pos / total, (pos + w) / total)
        pos += w
    return spans


_app_cache = {}


def _scheduled_task(*args):
    executable = os.path.join(os.environ["SystemRoot"], "System32", "schtasks.exe")
    return subprocess.run([executable, *args], capture_output=True, text=True, errors="replace",
                          timeout=4, creationflags=0x08000000)


def app_status():
    """Start-with-Windows and other-apps-blocked flags for the Settings page (cached 30 s)."""
    if _app_cache.get("t", 0) > time.time() - 30:
        return _app_cache["v"]
    import setup_startup as su
    try:
        q = _scheduled_task("/Query", "/TN", "MochiRGB", "/FO", "LIST")
        startup = q.returncode == 0 and "Disabled" not in q.stdout
    except (OSError, subprocess.SubprocessError):
        startup = _app_cache.get("v", {}).get("startup", False)
    v = {"startup": startup, "block_vendors": os.path.exists(su.BACKUP), "version": VERSION,
         "data": DATA, "admin": bool(ctypes.windll.shell32.IsUserAnAdmin())}
    _app_cache.update(t=time.time(), v=v)
    return v


def running_exes():
    """Lower-case names of every program running right now (set())."""
    import subprocess
    try:
        out = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True, timeout=15,
                             creationflags=0x08000000).stdout
    except (OSError, subprocess.SubprocessError):
        return set()
    return {line.split('","')[0].strip('"').lower() for line in out.splitlines() if line}


def rival_apps():
    """The other lighting apps running right now (names as people know them), e.g. ["Logitech G HUB"]."""
    running = running_exes()
    return sorted({app for exe, app in RIVALS.items() if exe.lower() in running and app != "OpenRGB"})


# Games whose headset sound can switch by itself while they run (Sound page). exe (lower case) -> name.
GAMES = {"valorant-win64-shipping.exe": "Valorant", "fortniteclient-win64-shipping.exe": "Fortnite",
         "league of legends.exe": "League of Legends", "deadbydaylight-win64-shipping.exe": "Dead by Daylight",
         "cs2.exe": "Counter-Strike 2", "r5apex.exe": "Apex Legends", "overwatch.exe": "Overwatch 2",
         "vrchat.exe": "VRChat"}
GAME_DEFAULTS = {"valorant-win64-shipping.exe": "footsteps"}
GAME_OVERLAY = {}        # {output id: preset} while a game with a preset runs; never saved over your own settings


def game_sound_rules():
    with S.lock:
        rules = S.s.get("game_sound")
    return {**GAME_DEFAULTS, **rules} if isinstance(rules, dict) else dict(GAME_DEFAULTS)


def write_voices(voices):
    """Your saved sound/voice settings, with a running game's headset preset on top."""
    import voice
    merged = dict(voices)
    for dev_id, style in GAME_OVERLAY.items():
        merged[dev_id] = {**voice.clean(voices.get(dev_id), "output"), "style": style}
    voice.write(merged)


LATEST = "https://api.github.com/repos/Tuofie/mochi-rgb/releases/latest"
DOWNLOAD = "https://github.com/Tuofie/mochi-rgb/releases/latest"
UPDATE = {}     # {"version": "2.6.0", "url": DOWNLOAD} once a newer version is out


def newer(tag, current=None):
    """'v2.6.0' -> '2.6.0' when it's a newer version than this one, else None."""
    try:
        v = tuple(int(x) for x in str(tag).lstrip("vV").split("."))
        return ".".join(map(str, v)) if v > tuple(int(x) for x in (current or VERSION).split(".")) else None
    except ValueError:
        return None


def update_loop():
    """Every 6 h: is there a newer Mochi RGB? Only reads a version number; nothing is downloaded."""
    while True:
        try:
            req = urllib.request.Request(LATEST, headers={"Accept": "application/vnd.github+json", "User-Agent": "MochiRGB"})
            with urllib.request.urlopen(req, timeout=15) as r:
                v = newer(json.loads(r.read(1 << 20)).get("tag_name"))
            UPDATE.clear()
            if v:
                UPDATE.update(version=v, url=DOWNLOAD)
                log(f"update available: {v}")
        except Exception:  # noqa: BLE001 - offline or no release yet: just try again later
            pass
        if STOP.wait(6 * 3600):
            return


def game_sound_loop():
    """Every 5 s: a game with a headset preset is running -> that preset on the default headset; closed -> back."""
    import audio
    import voice
    active = None
    while not STOP.wait(5):
        try:
            rules = {exe: p for exe, p in game_sound_rules().items() if p in voice.HEAR and p != "flat"}
            running = running_exes() if rules and voice.installed() else set()
            game = next((exe for exe in rules if exe in running), None)
            want = None
            if game:
                out = next((d["id"] for d in audio.devices() if d["kind"] == "output" and d["default"]), None)
                want = (game, out, rules[game]) if out else None
            if want == active:
                continue
            GAME_OVERLAY.clear()
            if want:
                GAME_OVERLAY[want[1]] = want[2]
            with S.lock:
                voices = dict(S.s.get("voice") or {})
            write_voices(voices)
            log(f"game sound: {GAMES.get(want[0], want[0])} -> {voice.HEAR[want[2]][0]}" if want
                else "game sound: game closed, your own headset sound is back")
            active = want
        except Exception as e:  # noqa: BLE001 - try again in 5 s
            log(f"game sound: {type(e).__name__}: {e}")


def look(s, *layers, inside=False):
    """Effect settings for one zone: the first layer that sets a value wins, then the main look."""
    def get(k):
        for layer in layers:
            value = layer.get(k)
            if value or (k == "brightness" and value == 0):
                return value
        return None
    fx = get("effect")
    fx = fx if effects.valid(fx or "") else s["effect"]
    brightness = get("brightness")
    if brightness is None:
        brightness = s["case_brightness"] if inside else s["brightness"]
    return {
        "effect": effects.resolve(fx),       # brand effects draw as their closest Mochi effect
        "c1": hex_rgb(get("color") or s["color"]),
        "c2": hex_rgb(get("color2") or s["color2"]),
        "speed": float(get("speed") or s["speed"]),
        "bright": int(brightness),
    }


def native_eq(dev_name, name):
    """The Mochi effect that draws a device's own built-in effect (for the window's preview of it)."""
    for vname, (eq, nats) in effects.VENDOR.get(effects.brand_app(dev_name) or "", {}).items():
        if name == vname or name in nats:
            return eq
    return name if name in effects.EFFECTS else "Static"


LOOK_FIELDS = ("effect", "color", "color2", "brightness", "speed", "off", "stars")


def keyboard_star_keys(dev):
    if dev is None or dev.name != "Logitech G715":
        return ()
    return tuple(i for i, key in enumerate(getattr(dev, "key_ids", ())) if kblayout.logitech_usage(key) in kblayout.POS)


def keyboard_star_limit(dev):
    return len(keyboard_star_keys(dev))


def single_zone(dev):
    zones = device_zones(dev)
    if len(zones) == 1 and tuple(zones[0][1:]) == (0, dev.leds):
        return zones[0][0]
    return None


def device_zones(dev):
    return (getattr(dev, "zones", None) or [("All", 0, dev.leds)]) if dev else ()


def tune_number(key, value):
    if value is None or value == "":
        return None
    try:
        number = float(value)
    except (TypeError, ValueError, OverflowError):
        number = float("nan")
    low, high = (0.1, 5) if key == "speed" else (0, 100)
    if isinstance(value, bool) or not low <= number <= high:
        raise ValueError(f"{key.capitalize()} must be between {low} and {high}")
    return number if key == "speed" else int(number)


def led_index(dev, value):
    if isinstance(value, str) and value.isdecimal():
        value = int(value)
    if not dev or type(value) is not int or not 0 <= value < dev.leds:
        raise ValueError("Select an LED on this device")
    return value


def clean_tune(values):
    return {key: value for key, value in values.items() if value or (key == "brightness" and value == 0)}


def unified_tune(dev, tune):
    """A zone that covers the whole device shares its controls, including settings from older builds."""
    zones = tune.get("zones") or {}
    zone = single_zone(dev)
    if zone not in zones:
        return tune
    result = {**tune, **{key: value for key, value in zones[zone].items() if key in LOOK_FIELDS}}
    remaining = {name: values for name, values in zones.items() if name != zone}
    if remaining:
        result["zones"] = remaining
    else:
        result.pop("zones", None)
    return result


def nzxt_secondary(effect, primary, secondary):
    """Keep two-color NZXT patterns visible when both theme colors are the same."""
    if primary != secondary or effect not in ("Fading", "Covering marquee", "Alternating", "Tai chi"):
        return secondary
    peak = max(primary)
    if not peak:
        return secondary
    gain = 0.3 if peak >= 180 else min(255 / peak, 1.7 + 16 / peak)
    return tuple(round(value * gain) for value in primary)


def render_device(dev, s, spans, t):
    """One frame for a device, zone by zone. Returns (frame, animated, native, preview): preview is None when
    the frame is exactly what the lights show, else Mochi's drawing of what the device's own chip is running
    (same colours and speed; the chip's own timing can't be read, so the window marks it approximate)."""
    import kraken as _k
    tune = unified_tune(dev, s["tune"].get(dev.name, {}))
    ztunes = tune.get("zones") or {}
    leds = tune.get("leds") or []
    n = max(1, dev.leds)
    zones = getattr(dev, "zones", None) or [("All", 0, n)]
    a, b = spans.get(dev.name, (0, 1))
    gam = getattr(dev, "gamma", True)
    inside = dev.kind in INSIDE_CASE
    nzxt_fans = isinstance(dev, adapters.FanLightsAdapter)
    nzxt_lighting = nzxt_fans or isinstance(dev, adapters.KrakenRingAdapter)
    allows_native = getattr(dev, "allows_native", None)
    frame = [(0, 0, 0)] * n
    hw, animated, chip = {}, False, {}     # chip: lights a controller animates itself -> Mochi's drawing of it
    ident = IDENTIFY.get(dev.name)
    if ident and time.monotonic() < ident[1]:  # "Identify": only that zone flashes white, then everything goes back
        zone = next((z for z in zones if z[0] == ident[0]), None)
        if zone and int(time.monotonic() * 3) % 2 == 0:
            frame = [(255, 255, 255) if zone[1] <= i < zone[1] + zone[2] else (0, 0, 0) for i in range(n)]
        if hasattr(dev, "native"):
            dev.native(None)
        if hasattr(dev, "hardware_zones"):
            dev.hardware_zones({})
        return frame, True, False, None
    if not s.get("power", True) or dev.name in s.get("disabled", ()) or tune.get("off") or S.dark:
        if hasattr(dev, "native"):
            dev.native(None)
        if hasattr(dev, "hardware_zones"):
            dev.hardware_zones({})
        return frame, False, False, None
    # A device's own built-in effect ("native:<name>"): handed to its chip once, no frames.
    dfx = tune.get("effect") or ""
    # A brand effect ('Razer Synapse: Wave'), chosen for this device or as the main look: on that
    # brand's devices the real effect runs; everywhere else its closest Mochi effect is drawn.
    vfx = dfx if dfx in effects.VENDOR_EFFECTS else (s["effect"] if not dfx and s["effect"] in effects.VENDOR_EFFECTS else "")
    if vfx:
        _eq, app, nats = effects.VENDOR_EFFECTS[vfx]
        if effects.brand_app(dev.name) == app:
            own = list(getattr(dev, "natives", ()) or ())
            hit = next((n for n in nats if n in own), None)
            if hit:
                dfx = "native:" + hit
    alias = getattr(dev, "aliases", {}).get(dfx[7:]) if dfx.startswith("native:") else None
    if alias:     # this device's app draws that effect in software: Mochi draws the same
        tune = {**tune, "effect": alias}
        dfx = ""
    groups = [g for g in (tune.get("groups") or []) if g.get("leds")]
    if dfx.startswith("native:") and dfx[7:] in getattr(dev, "natives", ()):
        eq = native_eq(dev.name, dfx[7:])
        L = look(s, tune, inside=inside)
        # A whole-device hardware effect cannot honor individual zone or LED overrides.
        if ztunes or any(leds) or groups or not L["bright"] or (
            allows_native is not None and not allows_native(dfx[7:], L["bright"], L["speed"])
        ):
            tune = {**tune, "effect": eq}
        else:
            c1 = effects.render("Static", 0, 0, L["c1"], L["c1"], 1, L["bright"], gam)
            c2 = effects.render("Static", 0, 0, L["c2"], L["c2"], 1, L["bright"], gam)
            dev.native((dfx[7:], c1, c2, round(L["speed"], 2), L["bright"]))
            key_xy = getattr(dev, "key_xy", None)
            preview = [effects.render(eq, t, key_xy[i][0] if key_xy else i / max(1, n - 1), L["c1"], L["c2"],
                                      L["speed"], L["bright"], gam) for i in range(n)]
            return [c1] * n, False, True, preview
    if hasattr(dev, "native"):
        dev.native(None)                       # back to Mochi's own effects
    grouped = {i for g in groups for i in g["leds"]}
    key_xy, key_ids = getattr(dev, "key_xy", None), getattr(dev, "key_ids", None)
    for zname, zs, zc in zones:
        zt = ztunes.get(zname, {})
        if zt.get("off"):
            continue
        L = look(s, zt, tune, inside=inside)
        # an effect that moves across lights becomes its closest match on a device with few lights
        fx = effects.for_device(L["effect"], zc if zt.get("effect") else n)
        secondary = nzxt_secondary(fx, L["c1"], L["c2"]) if nzxt_lighting else L["c2"]
        # A port reserves 40 slots. Play its chosen pattern over the accessory's
        # real LEDs so empty slots cannot delay or hide the rear fan.
        per_accessory = nzxt_fans and fx in effects.SPATIAL and (tune.get("effect") or fx == "Loading")
        stars = tune.get("stars") if fx == "Starlight" else None
        star_keys = keyboard_star_keys(dev) if type(stars) is int and stars > 0 else ()
        star_set = effects.star_keys(star_keys, stars, t * L["speed"]) if star_keys else None
        zone_leds = leds[zs:zs + zc]
        in_group = any(zs <= i < zs + zc for i in grouped)
        # The Kraken ring can run the confirmed native effects on its own.
        if (hasattr(dev, "hardware_zones") and fx in _k.HUE2_EFFECTS and L["bright"]
                and (allows_native is None or allows_native(fx, L["bright"], L["speed"]))
                and not any(zone_leds) and not in_group):
            cols = tuple(effects.render("Static", 0, 0, c, c, 1, L["bright"], gam)
                         for c in _k.hue2_palette(fx, L["c1"], L["c2"]))
            hw[zname] = (fx, cols, round(L["speed"], 2))
            chip[zname] = {i: effects.render(fx, t, (i - zs) / max(1, zc - 1), L["c1"], L["c2"], L["speed"], L["bright"], gam)
                           for i in range(zs, min(n, zs + zc))}
        animated = animated or fx in effects.ANIMATED
        for i in range(zs, min(n, zs + zc)):
            if star_set is not None and i not in star_set:
                continue
            # keyboards: where the key really is on the board (waves go left to right, not in key-id order)
            pos, row = (key_xy[i] if key_xy else (i / max(1, n - 1), 0.5))
            if per_accessory:
                x = (i - zs) / zc
            elif zt.get("effect"):               # the zone's own effect runs along the zone
                x = pos if key_xy else (i - zs) / max(1, zc - 1)
            elif tune.get("effect"):             # the device's own effect runs along the device
                x = pos
            else:                                # the main effect flows across the whole PC
                x = a + (b - a) * pos
            own = leds[i] if i < len(leds) else None
            frame[i] = effects.render(fx, t, x, hex_rgb(own) if own else L["c1"], secondary,
                                      L["speed"], L["bright"], gam, key=key_ids[i] if key_ids else None, y=row)
    # Groups: any set of LEDs / keys picked in the window, with their own effect and colors.
    for g in groups:
        idx = [i for i in g["leds"] if 0 <= i < n]
        if not idx:
            continue
        if g.get("off"):
            for i in idx:
                frame[i] = (0, 0, 0)
            continue
        L = look(s, g, tune, inside=inside)
        gfx = effects.for_device(L["effect"], len(idx))
        secondary = nzxt_secondary(gfx, L["c1"], L["c2"]) if nzxt_lighting else L["c2"]
        animated = animated or gfx in effects.ANIMATED
        positions = [key_xy[i] if key_xy else (i, 0.5) for i in idx]
        left, right = min(x for x, _ in positions), max(x for x, _ in positions)
        for i, (x, y) in zip(idx, positions):
            frame[i] = effects.render(gfx, t, (x - left) / max(1e-6, right - left), L["c1"], secondary,
                                      L["speed"], L["bright"], gam, key=key_ids[i] if key_ids else None,
                                      y=y)
    native_zones = dev.hardware_zones(hw) if hasattr(dev, "hardware_zones") else ()
    preview = None
    if native_zones:
        preview = list(frame)
        for zone in native_zones:
            for index, color in chip[zone].items():
                preview[index] = color
    return frame, animated, False, preview


def _diagnostic_lighting_transport(dev, replay=False):
    if isinstance(dev, adapters.KrakenRingAdapter):
        return [dev.w.ring_replay_delivery if replay else dev.w.ring_delivery]
    if isinstance(dev, adapters.FanLightsAdapter):
        source = dev.w.fan_replay_delivery if replay else dev.w.fan_delivery
        return [source.get(ch) for ch in dev.channels]
    return None


def _diagnostic_replay_dispatched(dev, observed):
    if isinstance(dev, adapters.KrakenRingAdapter):
        dev.w.ring_replay += 1
        observed.retry.token = dev.w.ring_replay
    elif isinstance(dev, adapters.FanLightsAdapter):
        dev.w.fan_replay += 1
        observed.retry.token = dev.w.fan_replay
    else:
        S.device_health.finish(observed, None)
        return
    observed.retry.state = "awaiting_transport"
    observed.retry.deadline = time.monotonic() + 5


def diagnostic_device_rows():
    with S.lock:
        rows = []
        for dev in S.devices:
            observed = S.device_health.observation(dev)
            transport = _diagnostic_lighting_transport(dev)
            error = S.errors.get(dev.name)
            stopped = False
            if transport is not None:
                S.device_health.follow_transport(observed, _diagnostic_lighting_transport(dev, replay=True))
                if dev.w.ready.is_set() and not dev.w.is_alive():
                    error = error or dev.w.error or "The NZXT lighting worker stopped."
                    stopped = True
            probe = S.lighting_probes.get(dev.name)
            paused = bool(S.dark or probe and time.monotonic() < probe.ends)
            row = S.device_health.row(dev, error, paused, transport)
            if stopped:
                row["actions"] = []
            rows.append(row)
        return rows, list(S.device_health.history)


def queue_diagnostic_recovery(name):
    if not isinstance(name, str):
        raise ValueError("Choose a device to retry.")
    with S.lock:
        dev = next((item for item in S.devices if item.name == name), None)
        if dev is None:
            raise ValueError("That device is no longer available.")
        if (isinstance(dev, (adapters.KrakenRingAdapter, adapters.FanLightsAdapter))
                and dev.w.ready.is_set() and not dev.w.is_alive()):
            raise ValueError("The cooler connection is unavailable. Mochi will retry it automatically.")
        return S.device_health.request(dev)


def device_loop(dev):
    """Drives one device until Mochi RGB quits. If the device stops answering (unplugged, asleep,
    PC woke from sleep), it keeps retrying with a growing pause and reconnects it on its own."""
    last_sent, last_time, last_version = None, 0, -1
    fails, next_fix = 0, 0.0
    last_probe = None
    queued_transport = isinstance(dev, (adapters.KrakenRingAdapter, adapters.FanLightsAdapter))
    threading.Thread(target=reapply_hw, args=(dev,), daemon=True).start()
    while not STOP.is_set():
        probe = None
        retry = None
        retried_handle = False
        try:
            with S.lock:
                if dev not in S.devices:
                    return
                s = dict(S.s)
                spans = layout()
                version = S.version
                candidate = S.lighting_probes.get(dev.name)
                if candidate and time.monotonic() < candidate.ends and not S.dark:
                    probe = candidate
                observed = S.device_health.observation(dev)
                if queued_transport and observed.retry and observed.retry.state == "awaiting_transport":
                    S.device_health.follow_transport(observed, _diagnostic_lighting_transport(dev, replay=True))
                if observed.retry and observed.retry.state == "queued" and not S.dark and probe is None:
                    retry = observed.retry
                    retry.state = "retrying"
                    affected = bool(S.errors.get(dev.name))
            if retry:
                fix = getattr(dev, "reconnect", None)
                if affected and fix:
                    retried_handle = True
                    fix()
                if hasattr(dev, "native"):
                    dev.native(None)
            probe_changed = probe is not last_probe
            if probe_changed:
                if hasattr(dev, "native"):
                    dev.native(None)
                last_probe = probe
            if probe:
                s = probe.settings(s, dev.name)
            on = dev.name not in s["disabled"]
            elapsed = time.monotonic() - probe.started if probe else time.time() - S.t0
            prior_native = getattr(dev, "_native", None), getattr(dev, "sent_at", None)
            frame, animated, native, preview = render_device(dev, s, spans, elapsed)
            if native:                          # the device's own chip runs the effect
                with S.lock:
                    if dev not in S.devices:
                        return
                    S.frames[dev.name] = preview
                    S.approx[dev.name] = True
                    if not queued_transport and (retry or prior_native != (
                        getattr(dev, "_native", None), getattr(dev, "sent_at", None)
                    )):
                        observed.success()
                    if retry:
                        _diagnostic_replay_dispatched(dev, observed)
                    if probe:
                        probe.record(preview, not probe.samples, "device effect")
                        record_probe_transport(dev, probe)
                last_sent, last_version = None, version
                if fails or retry:
                    fails = 0
                    S.errors.pop(dev.name, None)
                STOP.wait(0.1)
                continue
            due_keepalive = dev.keepalive and time.time() - last_time > dev.keepalive
            send = bool(animated or frame != last_sent or due_keepalive or version != last_version or fails or probe_changed or retry)
            if send:
                dev.frame(frame)
                last_sent, last_time, last_version = frame, time.time(), version
                if fails:
                    log(f"{dev.name}: back")
                    if fails >= 3 and hidpp_of(dev):     # switched on / woke up, not a one-frame hiccup
                        threading.Thread(target=announce_battery, args=(dev,), daemon=True).start()
                    if fails >= 3:                       # it may have forgotten settings chosen in Mochi RGB
                        threading.Thread(target=reapply_hw, args=(dev,), daemon=True).start()
                fails = 0
                S.errors.pop(dev.name, None)
            with S.lock:
                if dev not in S.devices:
                    return
                S.frames[dev.name] = preview or frame
                S.approx[dev.name] = preview is not None
                if send and not queued_transport:
                    observed.success()
                if retry:
                    _diagnostic_replay_dispatched(dev, observed)
                if probe:
                    probe.record(preview or frame, send, "mixed device effect" if preview else "streamed frames")
                    record_probe_transport(dev, probe)
            STOP.wait(1 / dev.fps if animated else 0.05 if on else 0.25)
        except Exception as e:  # noqa: BLE001
            fails += 1
            with S.lock:
                if dev not in S.devices:
                    return
                observed = S.device_health.observation(dev)
                observed.failure()
                S.errors[dev.name] = friendly_error(dev, e)
                if retry:
                    S.device_health.finish(observed, S.errors[dev.name])
                if probe:
                    probe.error = S.errors[dev.name]
            if fails == 1:
                log(f"{dev.name}: {type(e).__name__}: {e}")
            fix = getattr(dev, "reconnect", None)
            if (fix and not retried_handle and fails >= 3 and time.time() >= next_fix
                    and not STOP.is_set() and not S.dark and probe is None):
                try:
                    fix()                         # the next frame that lands logs "back"
                except Exception as e2:  # noqa: BLE001 - still gone: try again a little later
                    S.errors[dev.name] = friendly_error(dev, e2)
                next_fix = time.time() + min(60, 5 * fails)
            STOP.wait(min(5.0, 0.5 * fails))


def start_device(dev):
    t = threading.Thread(target=device_loop, args=(dev,), daemon=True, name=f"device {dev.name}")
    if dev.kind == "memory" and not S.s.get("ram_seen"):
        S.s["ram_seen"] = True               # so Diagnostics can say so if the sticks later stop answering
        S.save()
    with S.lock:
        S.devices.append(dev)
        S.threads = [thread for thread in S.threads if thread.is_alive()] + [t]
        t.start()

    def read_natives():                  # e.g. Logitech: asks the device for its effect list
        import vendor_art
        S.art[dev.name] = vendor_art.art_for(dev)     # original picture from its installed app
        for _ in range(6):
            try:
                found = list(getattr(dev, "natives", ()) or ())
            except Exception:  # noqa: BLE001
                found = []
            if found or not hasattr(dev, "native"):
                S.natives[dev.name] = found
                return
            time.sleep(20)               # asleep / off: ask again later
        S.natives[dev.name] = []
    threading.Thread(target=read_natives, daemon=True).start()


def record_probe_transport(dev, probe):
    if isinstance(dev, adapters.KrakenRingAdapter):
        writes = {"ring": dev.w.ring_delivery}
    elif isinstance(dev, adapters.FanLightsAdapter):
        writes = {f"RGB channel {ch + 1}": row for ch, row in dev.w.fan_delivery.items()}
    else:
        return
    for channel, row in writes.items():
        if row is not None:
            mode, when, error = row
            if probe.started <= when < probe.ends:
                probe.transport[channel] = {"mode": mode, "error": error}


def start_lighting_probe(body):
    if not isinstance(body, dict):
        raise ValueError("A lighting diagnostics request must be an object")
    with S.lock:
        now = time.monotonic()
        if body.get("clear") is True:
            for probe in S.lighting_probes.values():
                probe.ends = now
            return {"ok": True}
        selected, seconds, brightness = body.get("effects"), body.get("seconds", 3), body.get("brightness", 35)
        if not isinstance(selected, dict) or not 1 <= len(selected) <= len(S.devices):
            raise ValueError("Choose one or more connected devices for the test")
        if type(seconds) not in (int, float) or not 1.5 <= seconds <= 15:
            raise ValueError("A lighting diagnosis can run for 1.5 to 15 seconds at a time")
        if type(brightness) is not int or not 1 <= brightness <= 100:
            raise ValueError("Diagnostic brightness must be a whole number from 1 to 100")
        if S.dark:
            raise OSError("The PC has turned its lights off for the current Windows session state")
        devices = {d.name: d for d in S.devices}
        for name, effect in selected.items():
            dev = devices.get(name)
            if dev is None or not isinstance(effect, str):
                raise ValueError(f"Unknown device or effect: {name}")
            supported = effects.valid(effect) or (effect.startswith("native:") and (
                effect[7:] in dev.natives or effect[7:] in getattr(dev, "aliases", {})))
            if not supported:
                raise ValueError(f"{name} does not advertise {effect}")
        run = time.monotonic_ns()
        for name, effect in selected.items():
            S.lighting_probes[name] = lighting_diag.Probe(run, effect, now, now + seconds, brightness)
        return {"run": run, "seconds": seconds}


def lighting_probe_status():
    with S.lock:
        for dev in S.devices:
            probe = S.lighting_probes.get(dev.name)
            if probe:
                record_probe_transport(dev, probe)
        return {name: p.summary() for name, p in S.lighting_probes.items()}


# --- Kraken / NZXT ------------------------------------------------------------------------
def _drop_kraken_devices(worker):
    with S.lock:
        removed = [d for d in S.devices if getattr(d, "w", None) is worker]
        S.devices = [d for d in S.devices if d not in removed]
        for d in removed:
            for states in (S.frames, S.errors, S.approx, S.natives, S.art, S.device_health.records):
                states.pop(d.name, None)


def _kraken_needs_recovery():
    worker = S.kraken
    return (S.s.get("kraken_owned") and not S.dark and not STOP.is_set()
            and not SHUTDOWN_REQUESTED.is_set() and (worker is None or not worker.is_alive()))


def take_kraken(*, automatic=False):
    with S.kraken_lock:
        if automatic and (not _kraken_needs_recovery() or "NZXT CAM" in rival_apps()):
            return False
        if S.kraken and S.kraken.is_alive():
            if S.kraken.stop_flag:
                raise OSError("The Kraken is still releasing. Try again when it finishes.")
            return
        if not automatic:
            engine.close_cam()
        if S.kraken:
            _drop_kraken_devices(S.kraken)
        w = engine.KrakenWorker()
        w.fan_curve = FANS[S.s["fans"]]
        w.start()
        S.kraken = w
        if not w.ready.wait(15) or not w.is_alive() or w.error:
            w.stop_flag = True
            raise OSError(w.error or "The Kraken did not start. Check its USB connection.")
        # The Kraken's own fan header follows the same curve as the case fans.
        w.send("curves", COOLING[S.s["cooling"]], FANS[S.s["fans"]])
        apply_screen()
        w.send("brightness", S.s["screen_brightness"])
        start_device(adapters.KrakenRingAdapter(w))
        if w.fan_channels:
            start_device(adapters.FanLightsAdapter(w, w.fan_channels))
        if not automatic:
            S.s["kraken_owned"] = True
            S.save()
        return True


def release_kraken(wait=False):
    with S.kraken_lock:
        worker = S.kraken
        if worker:
            worker.stop_flag = True
            _drop_kraken_devices(worker)
            worker.join(timeout=None if wait else 10)
            if worker.is_alive() and not STOP.is_set():
                raise OSError("The Kraken is still releasing. Wait a moment, then try again.")
            S.kraken = None
        S.s["kraken_owned"] = False
        S.save()
    # NZXT CAM is NOT opened here: every time it runs it switches its own "start with Windows"
    # back on. Open it yourself if you ever want it.


def apply_screen():
    if not S.kraken:
        return
    mode, value = S.s["screen_mode"], S.s["screen_value"]
    if mode == "custom":
        kind = "video" if value.lower().endswith((".mp4", ".webm", ".mov", ".m4v")) else "image"
        if value.lower().endswith(".gif") and not S.s["screen_temps"] and engine.gif_size(value) == (640, 640):
            S.kraken.send("screen", "gif", value)
        else:
            S.kraken.send("screen", "web", engine.overlay_url(value, kind, S.s["screen_temps"]))
    elif mode == "color":
        S.kraken.send("screen", "color", hex_rgb(S.s["color"]))
    else:
        S.kraken.send("screen", mode, value)


# --- HTTP API -------------------------------------------------------------------------------
_slow = {}


_refreshing = set()


def cached(key, ttl, fn):
    """Things that are slow to read (task list, scheduled tasks, files on disk) but rarely change: re-read at most
    every `ttl` s. Once a value exists, it's re-read in the background, so the window never waits for it."""
    hit = _slow.get(key)
    if hit and time.time() - hit[0] < ttl:
        return hit[1]

    def load():
        try:
            value = fn()
        except Exception:  # noqa: BLE001 - keep showing the last good value
            value = hit[1] if hit else None
        _slow[key] = (time.time(), value)
        _refreshing.discard(key)
        return value
    if hit is None:
        return load()
    if key not in _refreshing:
        _refreshing.add(key)
        threading.Thread(target=load, daemon=True).start()
    return hit[1]


def online_genre():
    import online
    g = S.s.get("wallpaper_categories", "All")
    return online.LEGACY.get(g, g if g in online.GENRES else "All")


def _genre_names():
    import online
    return list(online.GENRES)


GENRE_NAMES = _genre_names()


def wallpaper_count():
    try:
        stamp = (os.path.getmtime(wallpapers.INDEX), tuple(wallpapers.FOLDERS))
    except OSError:
        return 0
    hit = _slow.get("wall_count")
    if hit and hit[0] == stamp:
        return hit[1]
    n = len(wallpapers.usable())
    _slow["wall_count"] = (stamp, n)
    return n


WALL_JOB = {"running": False, "done": 0, "total": 0}


def index_wallpapers():
    """Measure the new pictures in the chosen folders (in the background; progress for the window)."""
    if WALL_JOB["running"]:
        return
    WALL_JOB.update(running=True, done=0, total=0)

    def progress(done, total):
        WALL_JOB.update(done=done, total=total)
    try:
        wallpapers.index(progress)
        wallpapers.make_thumbs()
    except Exception as e:  # noqa: BLE001
        log(f"wallpaper index: {e}")
    finally:
        WALL_JOB["running"] = False
        _slow.pop("wall_count", None)


def wallpaper_watch_loop():
    """Every 10 min: pictures added to the wallpaper folders since (downloads, new collections) get measured,
    so colour matching can choose them."""
    while not STOP.wait(600):
        try:
            if not WALL_JOB["running"] and wallpapers.unmeasured():
                index_wallpapers()
        except Exception as e:  # noqa: BLE001 - a folder on an unplugged drive: try again later
            log(f"wallpaper watch: {e}")


def pick_folder():
    """Windows' folder picker (it opens on this PC's screen); the chosen folder, or None."""
    import subprocess
    ps = ("[Console]::OutputEncoding = [Text.Encoding]::UTF8; Add-Type -AssemblyName System.Windows.Forms;"
          "$o = New-Object System.Windows.Forms.Form -Property @{TopMost = $true; ShowInTaskbar = $false; Opacity = 0};"
          "$o.Show(); $d = New-Object System.Windows.Forms.FolderBrowserDialog;"
          "$d.Description = 'Choose a folder with wallpapers for Mochi RGB'; $d.ShowNewFolderButton = $false;"
          "if ($d.ShowDialog($o) -eq 'OK') { [Console]::Out.Write($d.SelectedPath) }; $o.Close()")
    r = subprocess.run(["powershell", "-NoProfile", "-STA", "-Command", ps], capture_output=True,
                       encoding="utf-8", errors="replace", creationflags=0x08000000, timeout=900)
    path = (r.stdout or "").strip()
    return path if path and os.path.isdir(path) else None


def wall_source():
    """How a wallpaper is found for (color, screen shape): your folders, or Wallhaven online."""
    if S.s.get("wallpaper_source") == "online":
        import online
        cats = S.s.get("wallpaper_categories", "110")
        return lambda c, o: online.pick(c, o, cats)
    return None


PC_MOCHI = screen_framing.COMPANION_URL


def pc_mochi():
    """Is the Mochi companion app's cooler page (port 8098) running on this PC? (checked once a minute)"""
    def check():
        import urllib.request
        try:
            urllib.request.urlopen(PC_MOCHI, timeout=0.5).close()
            return True
        except OSError:
            return False
    return bool(cached("pcmochi", 60, check))


def media_ok(name, images_only=False):
    """A picture / GIF / video saved in Mochi RGB's media folder (only those can go behind a design)."""
    ext = os.path.splitext(name or "")[1].lower()
    return bool(name) and name == os.path.basename(name) and ext in MEDIA_TYPES \
        and not (images_only and MEDIA_TYPES[ext].startswith("video")) and os.path.isfile(os.path.join(MEDIA, name))


def media_url(name, absolute=False):
    return (f"http://127.0.0.1:{PORT}" if absolute else "") + "/media/" + urllib.parse.quote(name)


def media_list():
    """The pictures saved in Mochi RGB, newest first (for the picture picker under the designs)."""
    try:
        names = [n for n in os.listdir(MEDIA) if media_ok(n)]
    except OSError:
        return []
    names.sort(key=lambda n: os.path.getmtime(os.path.join(MEDIA, n)), reverse=True)
    return [{"name": n, "url": media_url(n), "video": MEDIA_TYPES[os.path.splitext(n)[1].lower()].startswith("video")}
            for n in names[:80]]


def web_integrations():
    """Web integrations saved in NZXT CAM: [(title, url)]."""
    return cached("web_screens", 30, engine.cam_web_screens) or []


def your_picture():
    """Your own picture in Mochi RGB's pictures (the last one you showed), for the '+ GIF' modes to start with."""
    p = S.s.get("screen_photo") or (S.s.get("screen_value") if S.s.get("screen_mode") == "custom" else None)
    name = os.path.basename(p or "")
    if media_ok(name):
        return name
    pics = media_list()
    return pics[0]["name"] if pics else None


def design_options(did):
    m = MODES.get(did, MODES["mochi"])
    o = {**m["opts"], **(S.s.get("screen_options") or {}).get(did, {})}
    if m.get("needs_bg") and not media_ok(o.get("bg"), m.get("images_only", False)):
        o["bg"] = your_picture() or ""
    if did == "web" and not o.get("url"):
        o["url"] = next((u for _t, u in web_integrations()), "")
    return o


def clean_options(did, raw):
    """Only known settings with sensible values reach a mode's address."""
    m = MODES.get(did)
    if not m:
        raise ValueError(f"There's no screen mode '{did}'")
    out = {}
    for k, v in raw.items():
        v = "" if v is None else str(v)
        if k not in m["controls"]:
            raise ValueError(f"'{m['name']}' has no setting '{k}'")
        if k in ("a", "b", "c", "show") and v not in METRIC_KEYS:
            raise ValueError(f"'{v}' isn't a reading Mochi RGB can show")
        if k == "style" and v not in m.get("styles", []):
            raise ValueError(f"'{m['name']}' has no style '{v}'")
        if k in ("logo", "h24", "temps"):
            v = "1" if v.lower() in ("1", "true") else "0"
        if k in COLOR_KEYS and v:
            v = check_hex(v)[1:]
        if k == "bg" and v and not media_ok(v, m.get("images_only", False)):
            raise ValueError("Pick a picture from Mochi RGB's pictures" + (" (pictures and GIFs only here)" if m.get("images_only") else ""))
        if k == "bg" and not v and m.get("needs_bg"):
            raise ValueError(f"'{m['name']}' needs a picture behind it")
        if k == "dim":
            v = str(round(max(0.0, min(0.85, float(v))), 2))
        if k in screen_framing.FRAME:
            v = screen_framing.normalize(k, v)
        if k == "every":
            v = str(max(3, min(600, int(float(v)))))
        if k == "items":
            ids = [i for i in v.split(",") if i in CAROUSEL_OK]
            if not ids:
                raise ValueError("Pick at least one screen for the carousel")
            v = ",".join(dict.fromkeys(ids))
        if k == "url" and v not in [u for _t, u in web_integrations()]:
            raise ValueError("Pick one of the web integrations saved in NZXT CAM")
        out[k] = v
    return out


def design_url(did):
    """The address the cooler shows for a page or Mochi mode, with its settings and the Lighting colours."""
    o = design_options(did)
    if did == "mochi":
        bg = o.get("bg")
        if not media_ok(bg, True):
            return PC_MOCHI
        framing = {key: o[key] for key in screen_framing.FRAME if key in o}
        return PC_MOCHI + "?" + urllib.parse.urlencode({"photo": media_url(bg, True), **framing})
    m = MODES[did]
    params = dict(o)
    if media_ok(params.get("bg")):
        params["bg"] = media_url(params["bg"])
    else:
        params.pop("bg", None)
        params.pop("dim", None)
        for key in screen_framing.FRAME:
            params.pop(key, None)
    if did == "carousel":
        params["items"] = "|".join(design_url(i).split(f"127.0.0.1:{PORT}", 1)[1]
                                   for i in params["items"].split(",") if i in CAROUSEL_OK)
    params = {k: v for k, v in params.items() if v != ""}
    params.update(accent=S.s["color"][1:], accent2=S.s["color2"][1:])
    return f"http://127.0.0.1:{PORT}/screens/{m['page']}?" + urllib.parse.urlencode(params)


def mode_target(did):
    """(screen_mode, screen_value) that puts a mode on the cooler."""
    kind = MODES[did].get("kind", "page")
    if kind == "color":
        return "color", None
    if kind == "liquid":
        return "liquid", None
    if kind == "web":
        url = design_options("web").get("url")
        if not url:
            raise ValueError("There are no web integrations saved in NZXT CAM yet")
        return "web", url
    if MODES[did].get("needs_bg") and not media_ok(design_options(did).get("bg")):
        raise ValueError(f"'{MODES[did]['name']}' needs a picture: add one with + Add")
    return "web", design_url(did)


def design_of(url):
    """Which mode an address shows (settings saved before modes had ids), or None."""
    url = url or ""
    if url.startswith(PC_MOCHI):
        return "mochi"
    if f":{PORT}/screens/" not in url:
        return "web" if url in [u for _t, u in web_integrations()] else None
    page = url.split("/screens/", 1)[1].split("?")[0]
    gif = "bg=" in url
    pages = {"single.html": "single_gif" if gif else "single", "duo.html": "dual_gif" if gif else "dual",
             "triple.html": "triple_gif" if gif else "triple", "media.html": "media", "clock.html": "clock",
             "audio.html": "audio", "carousel.html": "carousel", "particles.html": "particles", "stats.html": "stats"}
    return pages.get(page)


def current_design():
    mode = S.s.get("screen_mode")
    if mode in ("color", "liquid"):
        return {"color": "color", "liquid": "liquid_hw"}[mode]
    if mode == "custom":
        return "media"
    if mode != "web":
        return None
    d = S.s.get("screen_design")
    return d if d in MODES else design_of(S.s.get("screen_value"))


def designs_json(with_mochi):
    out = []
    for m in SCREEN_MODES:
        if m["id"] == "mochi" and not with_mochi:
            continue
        o = design_options(m["id"])
        out.append({"id": m["id"], "name": m["name"], "kind": m.get("kind", "page"), "opts": o, "controls": m["controls"],
                    "styles": m.get("styles", []), "extra": bool(m.get("extra")), "needs_bg": bool(m.get("needs_bg")),
                    "images_only": bool(m.get("images_only")),
                    "url": design_url(m["id"]) if m.get("page") or m["id"] == "mochi" else (o.get("url") or "")})
    return out


def ui_build():
    """Changes whenever the window's files change: an open window reloads itself to pick the update up."""
    try:
        return str(int(max(os.path.getmtime(os.path.join(UI, n)) for n in os.listdir(UI))))
    except (OSError, ValueError):
        return VERSION


def quick_json():
    """The small state the tray icon and its quick panel need (polled every couple of seconds)."""
    s, k = S.s, S.kraken
    return {
        "power": s.get("power", True), "dark": sorted(S.dark),
        "effect": s["effect"], "color": s["color"], "color2": s["color2"], "speed": s["speed"],
        "brightness": s["brightness"], "case_brightness": s["case_brightness"],
        "groups": effects.GROUPS, "two_colors": sorted(effects.USES_TWO_COLORS),
        "vendor_eq": {n: v[0] for n, v in effects.VENDOR_EFFECTS.items()},
        "temps": {"cpu": S.cpu, "gpu": S.gpu.get("temp"), "liquid": (k.status.get("liquid") if k else None)},
        "devices": [{"name": d.name, "kind": d.kind, "on": d.name not in s["disabled"],
                     "error": S.errors.get(d.name, "")} for d in list(S.devices)],
        "kraken": bool(k and k.is_alive()),
        "screen": {"mode": s["screen_mode"], "value": s["screen_value"], "design": current_design()},
        "designs": [{"id": d["id"], "name": d["name"]} for d in designs_json(pc_mochi())], "pc_mochi": pc_mochi(),
        "settings": {key: s.get(key) for key in ("tray", "sleep_lights_off", "display_lights_off",
                                                 "lock_lights_off", "battery_alerts")},
        "version": VERSION,
    }


def state_json():
    # Slow reads first (task scheduler, network, files on disk): never while holding the lock the
    # device loops need every frame, or animations would stutter.
    devs = list(S.devices)
    slow = {"app": cached("app_status", 25, app_status), "phone": phone_status(), "pc_mochi": pc_mochi(),
            "web_screens": web_integrations(), "build": cached("ui_build", 3, ui_build),
            "gifs": len(cached("gifs", 30, engine.cam_gifs) or []), "indexed": wallpaper_count(),
            "links": cached("links:" + "|".join(d.name for d in devs), 30, lambda: {d.name: d.link for d in devs}) or {},
            "rivals": cached("rivals", 20, rival_apps) or []}
    slow["designs"] = designs_json(slow["pc_mochi"])
    with S.lock:
        k = S.kraken
        tones = dict(S.s["tune"])
        cooling = fan_sensors.telemetry(k, S.gpu, S.board_fans)
        for dev in devs:
            if dev.name in tones:
                tones[dev.name] = unified_tune(dev, tones[dev.name])
        return {
            "settings": {**S.s, "tune": tones},
            "effects": list(effects.EFFECTS), "effect_groups": effects.GROUPS,
            "spatial": sorted(effects.SPATIAL), "fallback": effects.FALLBACK, "min_spatial": effects.MIN_SPATIAL_LEDS,
            "two_colors": sorted(effects.USES_TWO_COLORS),
            "vendor_eq": {k: v[0] for k, v in effects.VENDOR_EFFECTS.items()},
            "devices": [{"name": d.name, "kind": d.kind, "leds": d.leds,
                         "zones": [list(z) for z in device_zones(d)],
                         "keys": list(getattr(getattr(d, "k", None), "keys", []) or []),
                         "stars_max": keyboard_star_limit(d),
                         "natives": S.natives.get(d.name, []), "app": effects.brand_app(d.name),
                         "device_effects": effects.device_catalog(d, S.natives.get(d.name, [])),
                         "art": ({k: v for k, v in S.art[d.name].items() if k != "src"}
                                 | {"src": "/api/devart?name=" + urllib.parse.quote(d.name)}) if S.art.get(d.name) else None,
                         "on": d.name not in S.s["disabled"] and not tones.get(d.name, {}).get("off"),
                         "error": S.errors.get(d.name, ""),
                         "link": slow["links"].get(d.name, ""), "approx": S.approx.get(d.name, False),
                         "hw": hw_provider(d) is not None}
                        for d in S.devices],
            "rivals": slow["rivals"], "cam_installed": os.path.exists(engine.CAM_EXE), "update": UPDATE,
            "dark": sorted(S.dark), "tray": time.time() - S.tray_seen < 15,
            "phone": slow["phone"],
            "screen_fps": getattr(k, "fps", None) if k else None,
            "scan": S.scan,
            "photos": os.path.isdir(os.path.join(UI, "devices")),
            "photo_board": any(i["kind"] in ("usb", "motherboard") and "Z790-PLUS" in i["name"].upper()
                               for i in (S.scan or {}).get("items", [])),
            # a PNY card the scan found, whose lights didn't answer (only PNY GPUs have a driver here)
            "missing": [] if any(d.kind == "gpu" for d in S.devices) else
                       [{"name": i["name"], "why": "GPU lights didn't answer"} for i in (S.scan or {}).get("items", [])
                        if i["kind"] == "gpu" and i["status"] == "supported" and i["brand"] == "PNY"],
            "kraken": {"owned": bool(k and k.is_alive()), "status": k.status if k else {},
                       "error": k.error if k else "", "fans": k.fan_status if k else [],
                       "screen": list(k.screen) if k else None},
            "cooling": list(COOLING), "fans": list(FANS), "gpu_fan_presets": list(GPU_FANS), "gpu": S.gpu,
            "fan_telemetry": cooling,
            "cooling_components": fan_sensors.cooling_components(cooling, S.radiator_fan_count,
                                                                 any(d.name == "PNY RTX 4070 Ti" for d in S.devices)),
            "temps": {"cpu": S.cpu, "gpu": S.gpu.get("temp"),
                      "liquid": (k.status.get("liquid") if k else None)},
            "app": slow["app"],
            "designs": slow["designs"], "pc_mochi": slow["pc_mochi"], "build": slow["build"],
            "battery": S.battery,
            "screen": {"mode": S.s["screen_mode"], "value": S.s["screen_value"], "design": current_design(),
                       "live": bool(k and getattr(k, "capturer", None) and k.capturer.preview)},
            "web_screens": slow["web_screens"],
            "gifs": slow["gifs"],
            "wallpaper": {"indexed": slow["indexed"], "current": S.wallpaper, "pins": S.s.get("wallpaper_pins", {}),
                          "source": S.s.get("wallpaper_source", "folders"), "folders": list(wallpapers.FOLDERS),
                          "categories": online_genre(), "genres": GENRE_NAMES, "job": dict(WALL_JOB)},
            "admin": bool(ctypes.windll.shell32.IsUserAnAdmin()),
        }


class MochiHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = False
    allow_reuse_port = False

    def server_bind(self):
        if sys.platform == "win32":
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def health_json():
    return {"ok": True, "version": VERSION, "devices": len(S.devices), "pid": os.getpid(),
            "root": os.path.normcase(os.path.abspath(HERE)),
            "data": os.path.normcase(os.path.abspath(DATA)),
            "stopping": SHUTDOWN_REQUESTED.is_set()}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, body, ctype="application/json", cache=False):
        if isinstance(body, (dict, list)):
            body = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "max-age=86400" if cache else "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        try:
            self.wfile.write(body)
        except OSError:
            pass   # the window closed mid-answer

    def _host_ok(self):
        """Only this PC's own pages (and Mochi's own tools) may talk to the service: a web page that
        points its own domain at 127.0.0.1 (DNS rebinding) arrives with a foreign Host and is refused."""
        if self.headers.get("Host", "") in HOSTS:
            return True
        self._send(403, {"error": "forbidden"})
        return False

    def do_GET(self):  # noqa: N802
        if not self._host_ok():
            return
        url = urllib.parse.urlparse(self.path)
        q = urllib.parse.parse_qs(url.query)
        if url.path == "/api/state":
            return self._send(200, state_json())
        if url.path == "/api/quick":        # the tray icon and its quick panel
            if self.headers.get("X-Mochi-Client") == "tray":
                S.tray_seen = time.time()
            return self._send(200, quick_json())
        if url.path == "/api/health":
            return self._send(200, health_json())
        if url.path == "/api/audio":              # every headset, speaker and mic Windows has right now
            import audio
            import voice
            try:
                found = audio.devices()
            except OSError as e:
                return self._send(503, {"error": str(e)})
            with S.lock:
                voices = dict(S.s.get("voice") or {})
            try:
                voice.ensure_managed(voices)
            except OSError as e:
                log(f"voice: couldn't take over the Equalizer APO config: {e}")
            for d in found:                   # mics get voice styles, headsets/speakers get sound presets
                d["voice"] = voice.clean(voices.get(d["id"]), d["kind"])
                d["voice_ready"] = voice.attached(d["id"])
            return self._send(200, {"devices": found, "voice_installed": voice.installed(),
                                    "styles": [{"id": k, "label": v[0]} for k, v in voice.STYLES.items()],
                                    "hear_styles": [{"id": k, "label": v[0]} for k, v in voice.HEAR.items()],
                                    "games": [{"exe": exe, "name": name, "preset": game_sound_rules().get(exe, "")}
                                              for exe, name in GAMES.items()],
                                    "game_active": dict(GAME_OVERLAY)})
        if url.path == "/api/diagnostics":
            return self._send(200, diagnostics_snapshot())
        if url.path == "/api/diagnostics/effects":
            return self._send(200, lighting_probe_status())
        if url.path == "/api/devart":       # a device's original picture (read from its installed app)
            art = S.art.get(q.get("name", [""])[0])
            if art and os.path.exists(art["src"]):
                ctype = "image/webp" if art["src"].lower().endswith(".webp") else "image/png"
                with open(art["src"], "rb") as f:
                    return self._send(200, f.read(), ctype)
            return self._send(404, {"error": "no picture"})
        if url.path == "/api/lcd":          # what the cooler screen shows right now (live preview)
            cap = getattr(S.kraken, "capturer", None) if S.kraken else None
            if cap is not None and cap.preview:
                return self._send(200, base64.b64decode(cap.preview), "image/jpeg")
            return self._send(404, {"error": "no live screen"})
        if url.path == "/api/frames":       # live LED colors as the screen should show them, polled fast by the window
            gam = {d.name: getattr(d, "gamma", True) for d in list(S.devices)}
            return self._send(200, {n: [shown_hex(c, gam.get(n, True)) for c in f] for n, f in list(S.frames.items())})
        if url.path == "/api/fxstrips":     # effects the window can't draw itself: drawn by the code the lights use
            return self._send(200, fx_strips(q.get("names", [""])[0], q.get("n", ["24"])[0]))
        if url.path == "/api/hw":           # a device's settings beyond lighting, read from the device right now
            return self._send(200, hw_state(q.get("name", [""])[0]))
        if url.path.startswith("/media/"):     # a picture saved in Mochi RGB (behind a design on the cooler)
            name = urllib.parse.unquote(url.path[len("/media/"):])
            if media_ok(name):
                with open(os.path.join(MEDIA, name), "rb") as f:
                    return self._send(200, f.read(), MEDIA_TYPES[os.path.splitext(name)[1].lower()])
            return self._send(404, {"error": "no such picture"})
        if url.path == "/api/media":
            return self._send(200, media_list())
        if url.path == "/api/gif":
            gifs = engine.cam_gifs()
            i = int(q.get("i", ["0"])[0])
            if 0 <= i < len(gifs):
                with open(gifs[i], "rb") as f:
                    return self._send(200, f.read(), "image/gif")
            return self._send(404, {"error": "no such gif"})
        if url.path == "/api/wallpaper-image":
            p = S.wallpaper.get(q.get("m", [""])[0])
            if p and os.path.exists(p):
                th = wallpapers.thumb_path(p)
                with open(th if q.get("small") and os.path.exists(th) else p, "rb") as f:
                    return self._send(200, f.read(), image_type(p))
            return self._send(404, {"error": "none"})
        if url.path == "/api/wallpapers":      # the picker: every picture for one screen shape, best match first
            o = q.get("o", ["landscape"])[0]
            off, lim = int(q.get("offset", ["0"])[0]), min(120, int(q.get("limit", ["48"])[0]))
            if S.s.get("wallpaper_source") == "online":
                import online
                try:
                    found = online.search(hex_rgb(S.s["color"]), o, S.s.get("wallpaper_categories", "110"))
                except OSError as e:
                    return self._send(502, {"error": f"Couldn't reach wallhaven.cc: {e}"})
                return self._send(200, {"total": len(found), "online": True, "items": [
                    {"online": i["full"], "thumb": i["thumb"], "name": f"{i['id']} · {i['size']}"} for i in found[off:off + lim]]})
            entries = wallpapers.usable()
            wallpapers.make_thumbs(entries)
            pool = wallpapers.ranked(hex_rgb(S.s["color"]), o, entries)
            return self._send(200, {"total": len(pool), "items": [
                {"path": e["path"], "name": os.path.splitext(os.path.basename(e["path"]))[0]} for e in pool[off:off + lim]]})
        if url.path == "/api/wallpaper-thumb":
            p = q.get("p", [""])[0]
            if p and any(e["path"] == p for e in wallpapers.usable()) and os.path.exists(p):
                th = wallpapers.thumb_path(p)
                with open(th if os.path.exists(th) else p, "rb") as f:
                    return self._send(200, f.read(), "image/jpeg" if os.path.exists(th) else image_type(p), cache=True)
            return self._send(404, {"error": "none"})
        name = "index.html" if url.path in ("/", "") else url.path.lstrip("/")
        root = UI
        if name.startswith("assets/"):          # icons for the window
            root, name = os.path.join(HERE, "assets"), name[len("assets/"):]
        elif name.startswith("screens/"):       # cooler screen designs
            root, name = os.path.join(HERE, "screens"), name[len("screens/"):]
        path = os.path.normpath(os.path.join(root, name))
        if path.startswith(root + os.sep) and os.path.isfile(path):
            ctype = {".html": "text/html", ".js": "text/javascript", ".css": "text/css",
                     ".svg": "image/svg+xml", ".png": "image/png", ".ico": "image/x-icon",
                     ".json": "application/json", ".webmanifest": "application/manifest+json"}.get(
                os.path.splitext(path)[1], "application/octet-stream")
            with open(path, "rb") as f:
                return self._send(200, f.read(), ctype + ("; charset=utf-8" if ctype.startswith("text") else ""))
        self._send(404, {"error": "not found"})

    def do_POST(self):  # noqa: N802
        # Only our own window may change things: browsers can't add this header
        # to cross-site requests without a CORS preflight, which we never allow.
        if not self._host_ok():
            return
        if self.headers.get("X-Mochi") != "1":
            return self._send(403, {"error": "forbidden"})
        url = urllib.parse.urlparse(self.path)
        n = int(self.headers.get("Content-Length", 0))
        if url.path in ("/api/hw-profile", "/api/diagnostics", "/api/diagnostics/effects") and not 0 <= n <= 16384:
            return self._send(413, {"error": "The request is too large"})
        raw = self.rfile.read(n) if n else b""
        if SHUTDOWN_REQUESTED.is_set() and url.path != "/api/quit":
            return self._send(503, {"error": "Mochi RGB is stopping"})
        if url.path == "/api/quit":     # who asked: the window and tray send different User-Agents than Setup
            log(f"quit requested by {self.headers.get('User-Agent') or 'an unnamed program'}")
        try:
            if url.path == "/api/upload":
                name = os.path.basename(urllib.parse.unquote(self.headers.get("X-Filename", "upload.bin")))
                os.makedirs(MEDIA, exist_ok=True)
                dest = os.path.join(MEDIA, name)
                background = self.headers.get("X-Purpose") == "background"     # only saved, to go behind a design
                if background and os.path.splitext(name)[1].lower() not in MEDIA_TYPES:
                    raise ValueError("Pictures, GIFs and videos only (PNG, JPG, GIF, WEBP, MP4, WEBM)")
                with open(dest, "wb") as f:
                    f.write(raw)
                if background:
                    return self._send(200, {"ok": True, "name": name, "url": media_url(name)})
                if media_ok(name):           # shown as Image/GIF (the picture as it is)
                    chosen = dict(S.s.get("screen_options") or {})
                    chosen["media"] = {**chosen.get("media", {}), "bg": name}
                    S.s["screen_options"] = chosen          # first: the address below is built from it
                    S.s.update(screen_mode="web", screen_value=design_url("media"), screen_design="media", screen_photo=dest)
                else:
                    S.s.update(screen_mode="custom", screen_value=dest, screen_design=None, screen_photo=dest)
                S.save()
                apply_screen()
                return self._send(200, {"ok": True, "path": dest})
            try:
                body = json.loads(raw or b"{}")
                result = route(url.path, body)
            except ValueError as e:
                if url.path not in ("/api/device-tune", "/api/cooling", "/api/diagnostics", "/api/screen"):
                    raise
                return self._send(400, {"error": str(e)})
            self._send(200, result or {"ok": True})
        except Exception as e:  # noqa: BLE001
            log(traceback.format_exc())
            self._send(500, {"error": str(e)})


IDENTIFY = {}       # device -> (zone, until): that zone flashes so you can see which strip it is


COLOUR_KEYS = ("color", "color2", "leds")


def linked_colours(tunes):
    """Per-device looks without their own colours (device, zones, light groups and painted LEDs), so a new main
    colour reaches every light. Effects, speed and brightness chosen per device stay."""
    def strip(t):
        t = {k: v for k, v in t.items() if k not in COLOUR_KEYS}
        if t.get("zones"):
            t["zones"] = {z: strip(v) for z, v in t["zones"].items()}
        if t.get("groups"):
            t["groups"] = [strip(g) | {"leds": g["leds"]} for g in t["groups"]]
        return t
    return {name: strip(t) for name, t in tunes.items()}


def route(path, b):
    if path == "/api/identify":             # flash one zone for 4 s (which ARGB header is the GPU mount?)
        dev = next((d for d in S.devices if d.name == b.get("name")), None)
        if dev is None or not any(z[0] == b.get("zone") for z in (getattr(dev, "zones", None) or ())):
            raise ValueError("Choose a zone of a connected device")
        IDENTIFY[dev.name] = (b["zone"], time.monotonic() + 4)
        return {"ok": True, "seconds": 4}
    if path == "/api/audio":                 # body: id + any of volume (0-100), mute, balance (-100..100), default, listen
        import audio
        dev_id = b.get("id")
        if not isinstance(dev_id, str) or not dev_id:
            raise ValueError("Choose a sound device")
        if "volume" in b:
            audio.set_volume(dev_id, b["volume"])
        if "mute" in b:
            audio.set_mute(dev_id, bool(b["mute"]))
        if "balance" in b:
            audio.set_balance(dev_id, b["balance"])
        if b.get("default"):
            audio.set_default(dev_id)
        if "listen" in b:
            audio.set_listen(dev_id, bool(b["listen"]))
        if "voice" in b:                      # {style, bass, mid, treble, gain} for this mic
            import voice
            with S.lock:
                voices = dict(S.s.get("voice") or {})
                # Windows ids: {0.0.0.*} plays sound (headsets, speakers), {0.0.1.*} records it (mics)
                voices[dev_id] = voice.clean(b["voice"], "input" if dev_id.startswith("{0.0.1.") else "output")
                S.s["voice"] = voices
            S.save()
            write_voices(voices)
        return {"ok": True}
    if path == "/api/game-sound":             # {game exe: headset preset, or "" to leave the sound alone}
        import voice
        if not isinstance(b, dict) or any(exe not in GAMES or (p and p not in voice.HEAR) for exe, p in b.items()):
            raise ValueError("Choose a game and one of the headset sound presets")
        with S.lock:
            S.s["game_sound"] = {**game_sound_rules(), **b}
        S.save()
        return {"ok": True}
    if path == "/api/voice-setup":            # run the bundled voice-styles installer, or its mic picker
        import voice
        return {"ok": True, "opened": voice.setup()}
    if path == "/api/zone-label":           # your own name for a zone ("Vertical GPU mount"); the zone keeps its id
        name, zone, label = str(b.get("name", "")), str(b.get("zone", "")), str(b.get("label", "")).strip()[:40]
        with S.lock:
            labels = S.s.setdefault("zone_labels", {}).setdefault(name, {})
            if label:
                labels[zone] = label
            else:
                labels.pop(zone, None)
        S.save()
        return {"ok": True}
    if path == "/api/hw" and b.get("forget"):      # stop putting a setting back (the device keeps whatever it has)
        with _hw_lock, S.lock:
            gone = (S.s.get("hw") or {}).get(str(b.get("name", "")), {}).pop(str(b.get("id", "")), None)
            if gone is not None:
                S.save()
        return {"ok": True, "forgot": gone is not None}
    if path == "/api/hw":
        return hw_change(str(b.get("name", "")), str(b.get("id", "")), b.get("value"))
    if path == "/api/hw-profile":
        return hw_profile(b)
    if path == "/api/diagnostics":
        if not isinstance(b, dict):
            raise ValueError("Choose a diagnostics action")
        action = b.get("action")
        if action == "repair":
            result = repair_everything()
            return {**diagnostics_snapshot(), "accepted": True, **result}
        if action == "recover":
            accepted = queue_diagnostic_recovery(b.get("device"))
        else:
            accepted = DIAGNOSTICS.run(action, background=True)
        return {**diagnostics_snapshot(), "accepted": accepted}
    if path == "/api/diagnostics/effects":
        return start_lighting_probe(b)
    if path == "/api/hw-keep":              # keep a new mouse sensitivity (otherwise it's put back after 15 s)
        undo = bool(b.get("undo"))
        finished = _finish_hw_preview(str(b.get("name", "")), undo)
        return {"ok": True, "kept": finished and not undo, "restored": finished and undo}
    if path == "/api/lighting":
        keys = ("effect", "color", "color2", "speed", "brightness", "case_brightness", "match_wallpaper")
        for key in ("color", "color2"):
            if key in b:
                b[key] = check_hex(b[key])
        if "effect" in b and not effects.valid(b["effect"] or ""):
            raise ValueError(f"'{b['effect']}' isn't one of Mochi RGB's effects")
        for key, lo, hi in (("speed", 0.1, 5), ("brightness", 0, 100), ("case_brightness", 0, 100)):
            if key in b:
                b[key] = max(lo, min(hi, float(b[key]) if key == "speed" else int(b[key])))
        with S.lock:
            S.s.update({k: b[k] for k in keys if k in b})
            if "color" in b or "color2" in b:       # the main colour is the colour of everything: drop per-device colours
                S.s["tune"] = linked_colours(S.s["tune"])
            S.version += 1
            S.t0 = time.time() if "effect" in b else S.t0
        S.save()
        if b.get("apply_wallpaper") and S.s["match_wallpaper"]:
            threading.Thread(target=match_wallpaper, daemon=True).start()
        if S.s["screen_mode"] == "color":
            apply_screen()
        return None
    if path == "/api/device":
        with S.lock:
            dis = set(S.s["disabled"])
            (dis.discard if b.get("on") else dis.add)(b["name"])
            S.s["disabled"] = sorted(dis)
            if b.get("on"):
                dev = next((d for d in S.devices if d.name == b["name"]), None)
                current = unified_tune(dev, S.s["tune"].get(b["name"], {}))
                if current.get("off"):
                    cleaned = {k: v for k, v in current.items() if k != "off"}
                    tunes = {k: v for k, v in S.s["tune"].items() if k != b["name"]}
                    if cleaned:
                        tunes[b["name"]] = cleaned
                    S.s["tune"] = tunes
            S.version += 1
        S.save()
        return None
    if path == "/api/device-tune":
        # body: name, optional zone; any of effect/color/color2/speed/brightness/off;
        #       led + led_color (one LED) or paint {index: hex|null} (many LEDs); reset.
        if not isinstance(b, dict) or not isinstance(b.get("name"), str) or not b["name"]:
            raise ValueError("Select a device")
        with S.lock:
            tune = dict(S.s["tune"])
            dev = next((d for d in S.devices if d.name == b["name"]), None)
            t = dict(unified_tune(dev, tune.get(b["name"], {})))
            zone = b.get("zone")
            if zone is not None and zone not in [z[0] for z in device_zones(dev)]:
                raise ValueError("Select a zone on this device")
            whole_zone = zone is not None and single_zone(dev) == zone
            if whole_zone:
                zone = None
            if b.get("reset"):
                if zone:
                    zs = dict(t.get("zones") or {})
                    zs.pop(zone, None)
                    t["zones"] = zs or None
                elif whole_zone:
                    t = {key: value for key, value in t.items() if key not in LOOK_FIELDS}
                else:
                    t = {}
            target = dict((t.get("zones") or {}).get(zone, {})) if zone else t
            fx = b.get("effect")
            if fx:
                native_name = fx.removeprefix("native:") if isinstance(fx, str) and fx.startswith("native:") else ""
                supported = native_name and not zone and dev and (
                    native_name in dev.natives or native_name in getattr(dev, "aliases", {}))
                if not isinstance(fx, str) or not (effects.valid(fx) or supported):
                    raise ValueError(f"'{fx}' isn't an effect supported for this selection")
            for key in ("color", "color2", "effect"):
                if key in b:
                    target[key] = (check_hex(b[key]) if key != "effect" else b[key]) if b[key] else None
            for key in ("speed", "brightness"):
                if key in b:
                    target[key] = tune_number(key, b[key])
            if "stars" in b:
                stars, limit = b["stars"], keyboard_star_limit(dev)
                if zone or not limit or type(stars) is not int or not 0 <= stars <= limit:
                    raise ValueError("Choose a valid Starlight count for the whole G715 keyboard")
                target["stars"] = stars or None
            if "off" in b:
                target["off"] = bool(b["off"]) or None
            if zone:
                target = clean_tune(target)
                zs = dict(t.get("zones") or {})
                if target:
                    zs[zone] = target
                else:
                    zs.pop(zone, None)
                t["zones"] = zs or None
            # group: {"leds": [...], effect/color/color2/brightness/speed/off} -> those LEDs get
            # their own look (newest wins; an LED belongs to one group). ungroup: [leds] -> back.
            if "group" in b or "ungroup" in b:
                g = b.get("group", {})
                ungroup = b.get("ungroup", [])
                if not isinstance(g, dict) or not isinstance(g.get("leds", []), list) or not isinstance(ungroup, list):
                    raise ValueError("Provide a list of selected LEDs")
                remove = {led_index(dev, i) for i in ungroup}
                selected = {led_index(dev, i) for i in g.get("leds", [])} - remove
                take = selected | remove
                keep = []
                for old in t.get("groups") or []:
                    rest = [i for i in old.get("leds", []) if i not in take]
                    if rest:
                        keep.append({**old, "leds": rest})
                if selected:
                    clean = {"leds": sorted(selected)}
                    for key in ("color", "color2"):
                        if g.get(key):
                            clean[key] = check_hex(g[key])
                    fx = g.get("effect")
                    if fx:
                        if not isinstance(fx, str) or not effects.valid(fx):
                            raise ValueError("Choose an effect for the selected LEDs")
                        clean["effect"] = fx
                    for key in ("speed", "brightness"):
                        value = tune_number(key, g.get(key))
                        if value is not None:
                            clean[key] = value
                    if g.get("off"):
                        clean["off"] = True
                    keep.append(clean)
                t["groups"] = keep or None
            paint = b.get("paint", {})
            if not isinstance(paint, dict):
                raise ValueError("Provide colors for the selected LEDs")
            paint = {led_index(dev, idx): hx for idx, hx in paint.items()}
            if "led" in b:
                paint[led_index(dev, b["led"])] = b.get("led_color")
            if paint:
                leds = list(t.get("leds") or [])
                for i, hx in paint.items():
                    leds += [None] * (i + 1 - len(leds))
                    leds[i] = check_hex(hx) if hx else None
                t["leds"] = leds if any(leds) else None
            t = clean_tune(t)
            if t:
                tune[b["name"]] = t
            else:
                tune.pop(b["name"], None)
            S.s["tune"] = tune
            S.version += 1
        S.save()
        return None
    if path == "/api/kraken":
        (take_kraken if b.get("action") == "take" else release_kraken)()
        return None
    if path == "/api/screen":
        if b.get("design"):
            # A Display Mode, optionally with new settings ({"design": "triple_gif", "options": {"bg": "photo.jpg"}})
            did = b["design"]
            if did not in MODES or (did == "mochi" and not pc_mochi()):
                raise ValueError(f"There's no screen mode '{did}'" if did not in MODES
                                 else "Mochi's screen needs the Mochi app running on this PC")
            if isinstance(b.get("options"), dict):
                opts = clean_options(did, b["options"])
                with S.lock:
                    chosen = dict(S.s.get("screen_options") or {})
                    chosen[did] = {**chosen.get(did, {}), **opts}
                    S.s["screen_options"] = chosen
            mode, value = mode_target(did)
            S.s.update(screen_mode=mode, screen_value=value, screen_design=did)
            if did in ("media", "single_gif", "dual_gif", "triple_gif", "mochi") and design_options(did).get("bg"):
                S.s["screen_photo"] = os.path.join(MEDIA, design_options(did)["bg"])
        else:
            for k in ("screen_mode", "screen_value", "screen_temps"):
                if k in b:
                    S.s[k] = b[k]
            if b.get("gif") is not None:
                S.s.update(screen_mode="gif", screen_value=engine.cam_gifs()[int(b["gif"])])
            if "screen_mode" in b or "screen_value" in b or b.get("gif") is not None:
                S.s["screen_design"] = design_of(S.s["screen_value"]) if S.s["screen_mode"] == "web" else None
                if S.s["screen_mode"] == "custom":
                    S.s["screen_photo"] = S.s["screen_value"]
        S.save()
        apply_screen()
        return {"design": current_design(), "url": S.s["screen_value"]}
    if path == "/api/screen-brightness":
        S.s["screen_brightness"] = int(b["value"])
        S.save()
        if S.kraken:
            S.kraken.send("brightness", S.s["screen_brightness"])
        return None
    if path == "/api/cooling":
        if not isinstance(b, dict):
            raise ValueError("Choose a cooling preset")
        change = {}
        for field, (key, presets) in COOLING_FIELDS.items():
            if field in b:
                value = b[field]
                if not isinstance(value, str) or value not in presets:
                    raise ValueError(f"Choose a supported {field.replace('_', ' ')} preset")
                change[key] = value
        if not change:
            return None
        with S.lock:
            previous = {key: S.s[key] for key in change}
            S.s.update(change)
            try:
                S.save()
            except OSError:
                S.s.update(previous)
                raise
            if S.kraken:
                pump, fans = COOLING[S.s["cooling"]], FANS[S.s["fans"]]
                S.kraken.fan_curve = fans
                S.kraken.send("curves", pump, fans)
        return None
    if path == "/api/wallpaper":
        act, o = b.get("action"), b.get("orientation")
        pins = S.s.setdefault("wallpaper_pins", {})
        if act == "restore":
            if not os.path.exists(wallpapers.BACKUP):
                raise ValueError("Mochi RGB hasn't changed your wallpapers, so there's nothing to restore")
            with open(wallpapers.BACKUP, encoding="utf-8") as f:
                wallpapers.set_wallpapers(json.load(f))
            pins.clear()
        elif act == "set":                 # you picked this picture for that screen: keep it until you say otherwise
            if o not in ("portrait", "landscape"):
                raise ValueError("Unknown screen")
            if b.get("online"):            # a Wallhaven picture from the picker: download it first
                import online
                p = online.download(b["online"])
            else:
                p = b.get("path", "")
                if not any(e["path"] == p for e in wallpapers.usable()):
                    raise ValueError("That picture isn't in your wallpaper folders")
            wallpapers.set_orientation(o, p)
            pins[o] = p
        elif act == "auto":                # back to matching that screen to the color
            pins.pop(o, None)
            match_wallpaper(only=o)
        elif act == "shuffle":             # another good match for that screen
            pins.pop(o, None)
            src = wall_source()
            p = src(hex_rgb(S.s["color"]), o) if src else \
                wallpapers.pick(hex_rgb(S.s["color"]), o, wallpapers.usable(), top=12)
            if p:
                wallpapers.set_orientation(o, p)
        else:                              # "Match both screens to my color": your own picks are let go too
            pins.clear()
            match_wallpaper()
        S.save()
        refresh_wallpaper_state()
        return {"current": S.wallpaper, "pins": pins}
    if path == "/api/wallpaper-source":
        # Where pictures come from: your folders (add / remove) or Wallhaven online (and which kinds).
        if b.get("source") in ("folders", "online"):
            S.s["wallpaper_source"] = b["source"]
        import online
        if b.get("categories") in online.GENRES:          # the genre of online wallpapers
            S.s["wallpaper_categories"] = b["categories"]
        folders = list(S.s.get("wallpaper_folders") or [])
        if b.get("add"):
            chosen = pick_folder()
            if chosen and os.path.normcase(chosen) not in {os.path.normcase(f) for f in folders}:
                folders.append(chosen)
        if b.get("remove"):
            folders = [f for f in folders if os.path.normcase(f) != os.path.normcase(str(b["remove"]))]
        if folders != list(S.s.get("wallpaper_folders") or []):
            S.s["wallpaper_folders"] = folders
            wallpapers.set_folders(folders)
            threading.Thread(target=index_wallpapers, daemon=True).start()
        S.save()
        _slow.pop("wall_count", None)
        return {"source": S.s["wallpaper_source"], "folders": list(wallpapers.FOLDERS),
                "categories": online_genre(), "genres": GENRE_NAMES, "job": dict(WALL_JOB), "indexed": wallpaper_count()}
    if path == "/api/action":
        # Quick actions (Stream Dock buttons, sidebar): on, off, toggle, case-up/down, desk-up/down,
        # next-effect, next-screen.
        a = b.get("do", "")
        if a in ("next-headset", "mic-mute"):
            return sound_action(a)
        with S.lock:
            s = S.s
            if a in ("on", "off", "toggle"):
                s["power"] = (not s.get("power", True)) if a == "toggle" else a == "on"
            elif a in ("case-up", "case-down"):
                s["case_brightness"] = max(5, min(100, int(s.get("case_brightness", 50)) + (15 if a == "case-up" else -15)))
            elif a in ("desk-up", "desk-down"):
                s["brightness"] = max(5, min(100, int(s.get("brightness", 100)) + (15 if a == "desk-up" else -15)))
            elif a == "next-effect":
                names = [n for n in effects.EFFECTS if n != "Off"]
                s["effect"] = names[(names.index(s["effect"]) + 1) % len(names)] if s["effect"] in names else names[0]
                S.t0 = time.time()
            elif a == "test-notify":
                threading.Thread(target=notify, args=("Mochi RGB", "Battery alerts are on: you'll get a notice like "
                                 "this when a Logitech device runs low."), daemon=True).start()
            elif a == "system":
                # Sent by the tray icon when Windows sleeps / wakes, the screens turn off / on, or the
                # PC locks / unlocks. Lights go dark for the reasons switched on in Settings.
                ev = b.get("event", "")
                why = {"suspend": "sleep", "display-off": "display", "lock": "lock"}.get(ev)
                back = {"resume": "sleep", "display-on": "display", "unlock": "lock"}.get(ev)
                want = {"sleep": "sleep_lights_off", "display": "display_lights_off", "lock": "lock_lights_off"}
                if why and s.get(want[why]):
                    S.dark.add(why)
                elif back:
                    S.dark.discard(back)
                    if back == "sleep":            # after sleep USB devices may have been reset
                        S.dark.discard("display")
                log(f"system: {ev} -> lights {'dark (' + ', '.join(sorted(S.dark)) + ')' if S.dark else 'on'}")
            elif a not in ("next-screen", "prev-screen"):
                raise ValueError(f"unknown action {a}")
            S.version += 1
        if a in ("next-screen", "prev-screen"):
            # CAM's Display Modes in CAM's order (Mochi first), each with the settings chosen for it; modes that
            # can't show anything yet (no picture, no web integration, no Mochi app) are skipped.
            def ready(did):
                if did == "mochi":
                    return pc_mochi()
                try:
                    mode_target(did)
                    return True
                except ValueError:
                    return False
            ids = [m["id"] for m in SCREEN_MODES if not m.get("extra") and ready(m["id"])]
            cur, step = current_design(), 1 if a == "next-screen" else -1
            i = ids.index(cur) if cur in ids else (-1 if step > 0 else 0)
            did = ids[(i + step) % len(ids)]
            mode, value = mode_target(did)
            S.s.update(screen_mode=mode, screen_value=value, screen_design=did)
            apply_screen()
        if a != "system":
            S.save()
        return {"power": S.s.get("power", True), "effect": S.s["effect"], "dark": sorted(S.dark),
                "case_brightness": S.s["case_brightness"], "brightness": S.s["brightness"]}
    if path == "/api/settings":
        # Simple on/off preferences from the Settings page, the tray menu and the welcome screen.
        allowed = ("tray", "sleep_lights_off", "display_lights_off", "lock_lights_off", "battery_alerts", "setup_done")
        with S.lock:
            for key in allowed:
                if key in b:
                    S.s[key] = bool(b[key])
            if not S.s.get("display_lights_off"):
                S.dark.discard("display")
            if not S.s.get("lock_lights_off"):
                S.dark.discard("lock")
            S.version += 1
        S.save()
        if "tray" in b:
            threading.Thread(target=ensure_tray, args=(True,), daemon=True).start()
        return {k: S.s.get(k) for k in allowed}
    if path == "/api/scan":
        return inventory_scan(network=True)
    if path == "/api/phone":
        # Only from this PC's own window (the main server listens on 127.0.0.1 only).
        if "enable" in b:
            if b["enable"]:
                phone_firewall(True)
                PHONE.start()
                PHONE.new_code()
            else:
                PHONE.stop()
                phone_firewall(False)
            S.s["phone"] = bool(b["enable"])
            S.save()
        if b.get("new_code") and PHONE.server:
            PHONE.new_code()
        if b.get("remove"):
            PHONE.remove(str(b["remove"]))
        _slow.pop("netcat", None)
        return phone_status()
    if path == "/api/app":
        import setup_startup as su
        if "startup" in b:
            su.run("schtasks", "/Change", "/TN", "MochiRGB", "/ENABLE" if b["startup"] else "/DISABLE")
        if "block_vendors" in b:
            su.block_vendors() if b["block_vendors"] else su.restore_vendors()
        if b.get("razer_wizard_off"):
            done = su.remove_razer_wizard()
            for line in done:
                log(f"razer wizard: {line}")
            _app_cache.clear()
            return {**app_status(), "done": done}
        _app_cache.clear()
        return app_status()
    if path == "/api/quit":
        SHUTDOWN_REQUESTED.set()
        STOP.set()
        return None
    raise ValueError(f"unknown endpoint {path}")


def match_wallpaper(only=None):
    """Matches the screens to the color, except screens whose picture you chose yourself."""
    try:
        keep = set(S.s.get("wallpaper_pins", {}))
        if only:
            keep |= {"portrait", "landscape"} - {only}
        wallpapers.apply_for_color(hex_rgb(S.s["color"]), keep=keep, source=wall_source())
        refresh_wallpaper_state()
    except Exception as e:  # noqa: BLE001
        log(f"wallpaper: {e}")


def refresh_wallpaper_state():
    try:
        S.wallpaper = {o: p for o, p in wallpapers.current_by_orientation().items() if p}
    except Exception as e:  # noqa: BLE001
        log(f"wallpaper state: {e}")


def image_type(p):
    return {".png": "image/png", ".webp": "image/webp", ".bmp": "image/bmp"}.get(os.path.splitext(p)[1].lower(), "image/jpeg")


def board_fan_loop():
    while not STOP.is_set():
        S.board_fans = fan_sensors.board_fans()
        STOP.wait(5 if S.board_fans else 45)


def gpu_fan_loop():
    """Every 2 s: read the GPU, and drive its fans from the chosen curve (or leave them on auto)."""
    import pny_gpu
    try:
        S.gpu_fans = pny_gpu.GpuFans()
    except OSError as e:
        log(f"GPU fans: {e}")
        return
    log(f"GPU fans: {S.gpu_fans.count} found")
    while True:
        f = S.gpu_fans
        try:
            temp = f.temperature()
            effects.SENSORS["gpu"] = temp            # for the Temperature effects
            try:
                S.cpu = engine.cpu_temp()
            except Exception:  # noqa: BLE001
                S.cpu = None
            if S.kraken:
                effects.SENSORS["liquid"] = S.kraken.status.get("liquid")
            curve = GPU_FANS.get(S.s["gpu_fans"])
            if curve is None:
                if f.manual:
                    f.auto()
            elif temp is not None:
                f.set_speed(engine._interp(curve, temp))
            S.gpu = {"temp": temp, "fans": f.status(), "mode": S.s["gpu_fans"], "error": ""}
        except OSError as e:
            S.gpu = {**S.gpu, "error": str(e)}
        time.sleep(2)


AUMID = "MochiRGB.App"


def register_notifier():
    """Register 'Mochi RGB' as a notification sender (name + icon), so its alerts show as
    Mochi RGB everywhere notifications are shown (Action Center, NotchPixel, ...)."""
    import winreg
    key = rf"Software\Classes\AppUserModelId\{AUMID}"
    with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, key, 0, winreg.KEY_SET_VALUE) as k:
        winreg.SetValueEx(k, "DisplayName", 0, winreg.REG_SZ, "Mochi RGB")
        winreg.SetValueEx(k, "IconUri", 0, winreg.REG_SZ, os.path.join(HERE, "assets", "app_256.png"))
        winreg.SetValueEx(k, "IconBackgroundColor", 0, winreg.REG_SZ, "FF0B0D14")
        winreg.SetValueEx(k, "ShowInSettings", 0, winreg.REG_DWORD, 1)


def sound_action(a):
    """Stream Dock: 'next-headset' makes the next connected headset the default; 'mic-mute' mutes/unmutes the
    default mic. A Windows notice says what happened (the dock button itself can't show it)."""
    import audio
    devs = audio.devices()
    if a == "next-headset":
        # Headsets only: not speakers, monitors, or a headset's separate "Chat" channel.
        heads = [d for d in devs if d["kind"] == "output" and re.search(r"headset|headphones", d["name"], re.I)
                 and "chat" not in d["name"].lower()]
        if len(heads) < 2:
            raise ValueError("Only one headset is connected")
        cur = next((i for i, d in enumerate(heads) if d["default"]), -1)
        nxt = heads[(cur + 1) % len(heads)]
        audio.set_default(nxt["id"])
        result = {"default": nxt["name"]}
        text = f"Sound now plays on {nxt['name']}"
    else:
        mic = next((d for d in devs if d["kind"] == "input" and d["default"]), None)
        if not mic:
            raise ValueError("No microphone is connected")
        audio.set_mute(mic["id"], not mic["muted"])
        result = {"muted": not mic["muted"]}
        text = f"{mic['name']} is {'muted' if result['muted'] else 'on'}"
    threading.Thread(target=notify, args=("Mochi RGB", text), daemon=True).start()
    return result


def notify(title, text):
    """A normal Windows notification from 'Mochi RGB'."""
    import subprocess
    try:
        register_notifier()
    except OSError:
        pass
    t, m = title.replace("'", "''"), text.replace("'", "''")
    ps = ("[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null;"
          "$x = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02);"
          f"$n = $x.GetElementsByTagName('text'); $n.Item(0).AppendChild($x.CreateTextNode('{t}')) > $null;"
          f"$n.Item(1).AppendChild($x.CreateTextNode('{m}')) > $null;"
          "$toast = [Windows.UI.Notifications.ToastNotification]::new($x);"
          f"[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{AUMID}').Show($toast)")
    subprocess.run(["powershell", "-NoProfile", "-Command", ps], creationflags=0x08000000, timeout=20)


def hidpp_of(dev):
    """The Logitech HID++ link behind an adapter, if it has one."""
    for holder in (getattr(dev, "k", None), getattr(dev, "d", None)):
        link = getattr(holder, "d", None)
        if link is not None and hasattr(link, "battery"):
            return link
    return None


_TO_SCREEN = [round(255 * (i / 255) ** (1 / effects.GAMMA)) for i in range(256)]


def shown_hex(c, gam=True):
    """An LED's colour as the screen should show it. Frames are LED power (PWM-driven lights get the 2.2 curve),
    so they go back through the screen's curve; then the push away from white that LEDs need is undone. A light
    at low power shows as the dim light it is: nothing is brightened or made to glow."""
    c = [_TO_SCREEN[max(0, min(255, int(v)))] for v in c] if gam else [max(0, min(255, int(v))) for v in c]
    m = max(c)
    if m:
        c = [round(m - (m - v) / effects.LED_SATURATION) for v in c]
    return "%02X%02X%02X" % tuple(c)


def fx_strips(names, cells=24):
    """'Name|Name' -> {name: [hex, ...]}: a row of `cells` lights of each effect right now, in the current colours and
    speed, drawn by the same code the devices get (for previews of effects the window has no drawing of)."""
    names = [n for n in str(names).split("|") if n and effects.valid(n)][:80]
    try:
        cells = max(2, min(96, int(cells)))
    except ValueError:
        cells = 24
    with S.lock:
        s = dict(S.s)
    t, c1, c2, sp = time.time() - S.t0, hex_rgb(s["color"]), hex_rgb(s["color2"]), float(s["speed"])
    return {name: [shown_hex(effects.render(effects.resolve(name), t, i / (cells - 1), c1, c2, sp, 100, False), False)
                   for i in range(cells)] for name in names}


# --- device settings beyond lighting (hwsettings.py) ---------------------------------------
REVERT_AFTER = 15     # seconds: a new mouse sensitivity is put back unless "Keep" is pressed (it may be unusable)
_hw_lock = threading.Lock()
_providers, _revert, _hw_notice = {}, {}, {}


def hw_provider(dev):
    if dev is None:
        return None
    cached = _providers.get(dev.name)
    if cached and cached[0] is dev:
        return cached[1]
    p = hwsettings.provider(dev, hidpp_of(dev))
    _providers[dev.name] = (dev, p)
    return p


def hw_state(name):
    dev = next((d for d in list(S.devices) if d.name == name), None)
    with S.lock:
        profiles = dict((S.s.get("hw_profiles") or {}).get(name, {}))
    out = {"settings": [], "caps": capabilities.for_device(name), "pending": False,
           "profiles": [{"name": k, "data": v} for k, v in sorted(profiles.items(), key=lambda item: item[0].casefold())]}
    p = hw_provider(dev)
    if dev is None or p is None:
        return out | ({"error": "Not connected"} if dev is None else {})
    with _hw_lock, (getattr(dev, "lock", None) or nullcontext()):
        try:
            out["settings"] = p.describe()
        except OSError as e:
            out["error"] = S.errors.get(dev.name) or friendly_error(dev, e)
        pend = _revert.get(name)
        if pend:
            out.update(pending=True, revert_in=max(0, pend[4] - time.monotonic()))
        if name in _hw_notice:
            out["notice"] = _hw_notice[name]
    return out


def hw_change(name, sid, value):
    dev = next((d for d in list(S.devices) if d.name == name), None)
    p = hw_provider(dev)
    if p is None:
        raise ValueError(f"Mochi RGB has no settings for {name or 'this device'}")
    with _hw_lock, (getattr(dev, "lock", None) or nullcontext()):
        if STOP.is_set():
            raise OSError("Mochi RGB is shutting down")
        now = {x["id"]: x for x in p.describe()}
        if sid not in now or now[sid]["type"] == "info":
            raise ValueError("That setting isn't on this device")
        before = now[sid]["value"]
        pend = _revert.get(name)
        if pend and pend[5] is not getattr(dev, "dev", None):
            raise OSError("The device reconnected. Clear the earlier DPI preview before changing settings.")
        res = hwsettings.change(p, sid, value)
        if res["ok"] and now[sid].get("confirm"):
            _hw_notice.pop(name, None)
        if res["ok"] and now[sid].get("confirm") and before != res["reported"]:
            _schedule_hw_preview(dev, sid, before)
            res["revert_in"] = REVERT_AFTER
        if res["ok"] and now[sid].get("saved") == "mochi" and before != res["requested"]:
            with S.lock:
                S.s.setdefault("hw", {}).setdefault(name, {})[sid] = res["requested"]
                S.save()
    log(f"{name}: {sid} -> {res['requested']} ({'confirmed' if res['ok'] else 'device reports ' + str(res['reported'])})")
    return res


def _schedule_hw_preview(dev, sid, before):
    # The caller holds _hw_lock: a newer preview replaces the timer but keeps the original setting.
    name = dev.name
    previous = _revert.get(name)
    if previous:
        previous[0].cancel()
    original = previous[1] if previous else before
    timer = threading.Timer(REVERT_AFTER, lambda: _finish_hw_preview(name, True, timer))
    timer.daemon = True
    _revert[name] = (timer, original, sid, dev, time.monotonic() + REVERT_AFTER, getattr(dev, "dev", None))
    timer.start()


def hw_profile(body):
    name, label, action = body.get("name"), body.get("profile"), body.get("action")
    if not isinstance(name, str) or not isinstance(label, str) or not 1 <= len(label.strip()) <= 48:
        raise ValueError("Enter a profile name of 1 to 48 characters")
    label = label.strip()
    with _hw_lock, ExitStack() as transaction:
        if STOP.is_set():
            raise OSError("Mochi RGB is shutting down")
        with S.lock:
            profiles = dict((S.s.get("hw_profiles") or {}).get(name, {}))
        if action == "delete":
            if label not in profiles:
                raise ValueError("That profile does not exist")
            del profiles[label]
        else:
            dev = next((d for d in list(S.devices) if d.name == name), None)
            provider = hw_provider(dev)
            if provider is None:
                raise OSError("Connect the matching peripheral to use this profile")
            if name in _revert:
                raise ValueError("Keep or undo the current DPI preview first")
            transaction.enter_context(getattr(dev, "lock", None) or nullcontext())
            settings = {x["id"]: x for x in provider.describe()}
            if action == "apply":
                if label not in profiles:
                    raise ValueError("That profile does not exist")
                values = hwsettings.profile_values(settings, profiles[label]["values"])
                return _apply_hw_profile(dev, provider, settings, values)
            if action == "save":
                wanted = body.get("settings")
                if not isinstance(wanted, list) or not wanted or any(not isinstance(k, str) or k not in settings for k in wanted):
                    raise ValueError("Choose settings supported by the connected device")
                values = {k: settings[k]["value"] for k in wanted}
            elif action == "import":
                data = body.get("data")
                if not isinstance(data, dict) or type(data.get("version")) is not int or data["version"] != 1 or data.get("device") != name:
                    raise ValueError("This file is for a different device or profile version")
                values = data.get("values")
            else:
                raise ValueError("Unknown peripheral profile action")
            if label in profiles and body.get("replace") is not True:
                raise ValueError("That profile name already exists")
            if label not in profiles and len(profiles) >= 32:
                raise ValueError("This device already has 32 profiles")
            profiles[label] = {"version": 1, "device": name, "values": hwsettings.profile_values(settings, values)}
        with S.lock:
            S.s.setdefault("hw_profiles", {})[name] = profiles
            S.save()
        return {"ok": True}


def _apply_hw_profile(dev, provider, settings, values):
    attempted, remembered, checked = [], {}, []
    dpi_preview = None
    try:
        for sid, value in values.items():
            setting = settings[sid]
            before = setting["value"]
            if value == before:
                continue
            attempted.append((sid, before))
            result = hwsettings.change(provider, sid, value)
            if not result["ok"]:
                raise OSError(f"The device reported a different value for {setting['label']}")
            if result["reported"] != before:
                checked.append(sid)
            if setting.get("saved") == "mochi":
                remembered[sid] = result["reported"]
            if setting.get("confirm") and before != result["reported"]:
                dpi_preview = (sid, before)
        if remembered:
            with S.lock:
                stored = S.s.setdefault("hw", {})
                previous = dict(stored.get(dev.name, {}))
                stored[dev.name] = {**previous, **remembered}
                try:
                    S.save()
                except OSError:
                    stored[dev.name] = previous
                    raise
    except (OSError, ValueError) as error:
        failed = []
        for sid, original in reversed(attempted):
            try:
                if not hwsettings.change(provider, sid, original, restore=True)["ok"]:
                    failed.append(settings[sid]["label"])
            except (OSError, ValueError):
                failed.append(settings[sid]["label"])
        recovery = f"Could not verify restoration of {', '.join(failed)}." if failed else "Previous settings restored."
        raise OSError(f"{error}. {recovery}") from error
    if dpi_preview:
        _hw_notice.pop(dev.name, None)
        _schedule_hw_preview(dev, *dpi_preview)
    return {"ok": True, "changed": checked, "revert_in": REVERT_AFTER if dpi_preview else 0}


def _finish_hw_preview(name, undo, expected_timer=None):
    with _hw_lock:
        pending = _revert.get(name)
        if not pending or (expected_timer is not None and pending[0] is not expected_timer):
            return False
        timer, value, sid, dev, _, handle = _revert.pop(name)
        timer.cancel()
        with (getattr(dev, "lock", None) or nullcontext()):
            try:
                if handle is not getattr(dev, "dev", None):
                    raise OSError("The device reconnected. The previous sensitivity could not be verified on the original connection.")
                if undo:
                    r = hwsettings.change(hw_provider(dev), sid, value, restore=True)
                    if not r["ok"]:
                        raise OSError(f"The device reports {r['reported']} after restoring {sid}")
                    log(f"{name}: {sid} restored and read back")
                _hw_notice.pop(name, None)
            except OSError as e:
                _hw_notice[name] = str(e)
                log(f"{name}: DPI preview could not finish: {e}")
                if expected_timer is None:
                    raise
        return True


def reapply_hw(dev, delay=4):
    """Settings chosen in Mochi RGB that a device may forget (report rate, sidetone, equalizer): when it joins or
    comes back, put back any it lost. Only settings that differ are written."""
    if not (S.s.get("hw") or {}).get(dev.name) or STOP.wait(delay):
        return
    p = hw_provider(dev)
    if p is None:
        return
    try:
        with _hw_lock, (getattr(dev, "lock", None) or nullcontext()):
            wanted = dict((S.s.get("hw") or {}).get(dev.name) or {})
            if not wanted or STOP.is_set():
                return
            now = {x["id"]: x["value"] for x in p.describe()}
            for sid, v in wanted.items():
                if sid in now and now[sid] != v:
                    r = hwsettings.change(p, sid, v)
                    log(f"{dev.name}: put {sid} back to {v} ({'confirmed' if r['ok'] else 'device reports ' + str(r['reported'])})")
    except Exception as e:  # noqa: BLE001 - asleep: checked again when it comes back
        log(f"{dev.name}: settings not checked ({e})")


_announced = {}


def announce_battery(dev):
    """A wireless Logitech device was switched on (or woke up): show its battery, as G HUB does."""
    if not S.s.get("battery_alerts", True) or time.time() - _announced.get(dev.name, 0) < 300:
        return
    link, b = hidpp_of(dev), None
    for _ in range(3):                       # right after waking, the first battery reading can fail
        try:
            b = link.battery()
        except Exception:  # noqa: BLE001
            b = None
        if b:
            break
        time.sleep(2)
    if not b:
        return
    _announced[dev.name] = time.time()
    S.battery[dev.name] = {**b, "t": time.time()}
    notify(dev.name, f"Battery {b['percent']}%" + (" · charging" if b.get("charging") else ""))
    log(f"battery: {dev.name} on, {b['percent']}%")


def battery_loop():
    """Every minute: battery of the wireless Logitech devices; warn at 20 / 10 / 5 %."""
    warned = {}
    while True:
        for dev in list(S.devices):
            link = hidpp_of(dev)
            if not link:
                continue
            try:
                b = link.battery()
            except Exception:  # noqa: BLE001 - asleep or out of range
                b = None
            if not b:
                old = S.battery.get(dev.name)
                if old and time.time() - old["t"] > 300:     # switched off: don't show an old reading
                    S.battery.pop(dev.name, None)
                continue
            S.battery[dev.name] = {**b, "t": time.time()}
            pct, level = b["percent"], warned.get(dev.name, 101)
            if b["charging"] or pct > 25:
                warned[dev.name] = 101                       # charged again: warn next time too
                continue
            for limit in (5, 10, 20):
                if pct <= limit < level:
                    if S.s.get("battery_alerts", True):
                        notify(f"{dev.name} battery low", f"{pct}% left. Time to charge it.")
                    log(f"battery: {dev.name} at {pct}%")
                    warned[dev.name] = limit
                    break
        STOP.wait(60)


def shutdown():
    """Quit cleanly: every device finishes the frame it is sending (a transfer cut in half can leave
    the RAM's SMBus stuck until a reboot), then the GPU fans go back to auto and all devices close."""
    time.sleep(0.3)
    log(f"service stopping (pid={os.getpid()})")
    for name in list(_revert):
        try:
            _finish_hw_preview(name, True)
        except OSError:
            pass   # the failure was logged; still close the device cleanly
    for t in list(S.threads):
        t.join()
    if S.gpu_fans:
        try:
            S.gpu_fans.auto()   # never leave the GPU fans pinned once Mochi RGB stops
        except OSError:
            pass
    if S.kraken:
        try:
            release_kraken(wait=True)
            S.s["kraken_owned"] = True     # next start takes the cooler back
            S.save()
        except OSError as e:
            log(f"Kraken shutdown: {e}")
    for d in list(S.devices):
        try:
            d.close()
        except Exception:  # noqa: BLE001
            pass
    PHONE.stop()


import phone as phone_mod  # noqa: E402


def phone_quick_json():
    base = quick_json()
    with S.lock:
        settings = S.s
        devices = []
        for dev in S.devices:
            tune = unified_tune(dev, settings["tune"].get(dev.name, {}))
            overrides = {key: tune[key] for key in phone_mod.DEVICE_LOOK_KEYS if key in tune}
            look = {key: settings[key] for key in ("effect", "color", "color2", "speed")}
            look["brightness"] = settings["case_brightness" if dev.kind in INSIDE_CASE else "brightness"]
            look.update(overrides)
            devices.append({"name": dev.name, "kind": dev.kind,
                            "on": dev.name not in settings["disabled"] and not tune.get("off"),
                            "error": bool(S.errors.get(dev.name)), "look": look, "tune": overrides,
                            "detailed": bool(tune.get("zones") or tune.get("groups") or tune.get("leds")),
                            "stars_max": keyboard_star_limit(dev)})
    base["devices"] = devices
    base["designs"] = [preset for preset in base["designs"] if not MODES[preset["id"]].get("needs_bg")
                       or media_ok(design_options(preset["id"]).get("bg"))]
    return base


PHONE = phone_mod.Phone({"quick": phone_quick_json, "route": lambda p, b: route(p, b),
                         "fxstrips": lambda names, n: fx_strips(names, n),
                         "status": lambda: diagnostics_snapshot()}, S.s, S.save, log)
FIREWALL_RULE = "Mochi RGB phone control"


def phone_firewall(on):
    """Windows Firewall: let phones on a private (home) network reach port 47901 of this program.
    Added only when you switch phone control on; removed when you switch it off."""
    import subprocess
    run = lambda *a: subprocess.run(["netsh", "advfirewall", "firewall", *a], capture_output=True, text=True,
                                    creationflags=0x08000000)
    run("delete", "rule", f"name={FIREWALL_RULE}")
    if on:
        exe = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
        r = run("add", "rule", f"name={FIREWALL_RULE}", "dir=in", "action=allow", "protocol=TCP",
                f"localport={phone_mod.PORT}", f"program={exe}", "profile=private,domain", "enable=yes")
        if r.returncode != 0:
            log(f"phone firewall rule: {(r.stdout or r.stderr).strip()}")


def network_kind():
    """'Private' / 'Public' / 'DomainAuthenticated' for the networks this PC is on (phones can only
    connect over Private or domain networks)."""
    def read():
        import subprocess
        out = subprocess.run(["powershell", "-NoProfile", "-Command",
                              "Get-NetConnectionProfile | Select-Object InterfaceAlias,NetworkCategory | ConvertTo-Json -Compress"],
                             capture_output=True, text=True, creationflags=0x08000000, timeout=20).stdout
        items = json.loads(out or "[]")
        items = items if isinstance(items, list) else [items]
        names = {0: "Public", 1: "Private", 2: "DomainAuthenticated"}
        return [{"name": i.get("InterfaceAlias"), "kind": names.get(i.get("NetworkCategory"), str(i.get("NetworkCategory")))}
                for i in items]
    return cached("netcat", 60, read) or []


def phone_status():
    st = PHONE.status()
    st["networks"] = network_kind() if st["enabled"] else []
    return st


TRAY_TASK = "MochiRGB Tray"
_tray = {"tries": 0}


def _tray_problem(key, message):
    if _tray.get(key) != message:
        log(message)
        _tray[key] = message


def ensure_tray(changed=False):
    """Keeps the tray icon running while it's switched on. It runs through its own sign-in task, so it
    starts in your normal (not administrator) session, exactly like an app you open yourself."""
    import setup_startup as su
    try:
        if not S.s.get("tray", True):
            if changed:
                _scheduled_task("/Change", "/TN", TRAY_TASK, "/DISABLE")   # the running icon closes itself
            return
        if changed or _scheduled_task("/Query", "/TN", TRAY_TASK).returncode != 0:
            r = su.install_tray()
            if r.returncode != 0:
                _tray_problem("install_error", f"tray task installation (exit {r.returncode}): {(r.stderr or r.stdout).strip()}")
                return
            _tray.pop("install_error", None)
            _tray["tries"] = 0
            _tray.pop("tasks_ok", None)
        if not _tray.get("tasks_ok"):        # once per run: no 72-hour limit, normal priority, on battery too
            _tray["tasks_ok"] = su.tasks_ok() or su.fix_tasks()
            if not _tray["tasks_ok"]:
                _tray_problem("settings_error", "startup tasks: couldn't update their settings")
            else:
                _tray.pop("settings_error", None)
        if time.time() - S.tray_seen <= 20 and not changed:
            _tray["tries"] = 0
            _tray.pop("heartbeat_error", None)
        elif changed or _tray["tries"] < 5:
            try:
                result = _scheduled_task("/Run", "/TN", TRAY_TASK)
            except (OSError, subprocess.SubprocessError) as error:
                _tray_problem("run_error", f"tray task launch: {error}")
                return
            if result.returncode:
                detail = " ".join((result.stderr or result.stdout).split())
                _tray_problem("run_error", f"tray task launch failed (exit {result.returncode}): {detail}")
                return
            _tray.pop("run_error", None)
            _tray["tries"] += 1
        else:
            _tray_problem("heartbeat_error", "tray: no heartbeat after 5 accepted task launches; open Mochi RGB from Start")
        _tray.pop("check_error", None)
    except Exception as e:  # noqa: BLE001
        _tray_problem("check_error", f"tray: {e}")


_inventory_lock = threading.Lock()


def inventory_scan(network=False):
    import scan
    with _inventory_lock:
        with S.lock:
            devices = list(S.devices)
        report = scan.scan(devices, network=network)
        # Keep the results of a deliberate network scan on the Settings page.
        if network or not (S.scan or {}).get("network"):
            S.scan = report
        return report


KRAKEN_BOOTLOADER = ("The Kraken is in its firmware loader (USB 1E71:3011 'BOOTarea'), so its screen and ring can't "
                     "respond. The pump keeps running safely. Shut the PC down, switch the power supply off for 15 "
                     "seconds, then start it again. If it still shows this, open NZXT CAM once to restore its firmware.")


def kraken_in_bootloader():
    """Read-only: the Kraken Elite re-enumerates as 1E71:3011 'BOOTarea' when it drops into its bootloader."""
    from hid_win import enumerate_hid
    return any("boot" in (i.product or "").casefold() for i in enumerate_hid(0x1E71, 0x3011))


def corsair_rgb_ram(report):
    """Windows lists Corsair RGB DDR5 sticks (Vengeance RGB CMH / Dominator CMT, CMP) in the hardware scan."""
    return any(i.get("kind") == "memory" and str(i.get("brand", "")).casefold() == "corsair"
               and str(i.get("id", "")).upper().startswith(("CMH", "CMT", "CMP"))
               for i in (report or {}).get("items", []))


def _settings_check():
    check = app_diagnostics.check
    try:
        with open(SETTINGS, encoding="utf-8") as stream:
            settings = json.load(stream)
    except FileNotFoundError:
        return check("settings", "Saved settings", "warning", "The settings file is missing.")
    except (OSError, ValueError):
        return check("settings", "Saved settings", "warning", "Mochi could not read the saved settings file.")
    if not isinstance(settings, dict):
        return check("settings", "Saved settings", "warning", "The settings file does not contain a settings object.")
    return check("settings", "Saved settings", "ok", "The saved settings file is readable.")


def _screen_check(worker, owned):
    check = app_diagnostics.check
    if not owned:
        return check("screen", "Cooler screen", "unavailable", "Mochi is not controlling a cooler display.")
    if worker is None or not worker.is_alive() or worker.stop_flag:
        return check("screen", "Cooler screen", "warning", "The saved cooler display connection is unavailable.")
    if worker.error:
        return check("screen", "Cooler screen", "warning", "The cooler screen reported an error. Mochi will check it again.")
    request, delivery = worker._screen_request, worker.screen_delivery
    if request is None or delivery is None or delivery[0] is not request:
        return check("screen", "Cooler screen", "pending", "Waiting for the cooler to receive the selected display.")
    if request[0] == "web" and time.monotonic() - delivery[1] > 20:
        return check("screen", "Cooler screen", "warning", "The cooler stopped receiving new display frames.")
    return check("screen", "Cooler screen", "ok", "The cooler accepted the selected display.")


def app_health_checks():
    check = app_diagnostics.check
    with S.lock:
        worker, owned = S.kraken, S.s.get("kraken_owned", False)
        phone_enabled = S.s.get("phone", False)
        readings = fan_sensors.telemetry(worker, S.gpu, S.board_fans)
    checks = [_settings_check(), _screen_check(worker, owned)]
    if owned and (not worker or not worker.is_alive() or worker.status_at is None
                  or time.monotonic() - worker.status_at > fan_sensors.FRESH_SECONDS):
        checks.append(check("cooling", "Cooling telemetry", "warning", "The Kraken is not publishing current cooling readings."))
    elif readings:
        checks.append(check("cooling", "Cooling telemetry", "ok", f"{len(readings)} current readings from available sensors."))
    else:
        checks.append(check("cooling", "Cooling telemetry", "unavailable", "This PC has no cooling input Mochi can currently read."))
    if PHONE.server:
        checks.append(check("phone", "Phone control", "ok", "The paired-phone listener is running."))
    elif phone_enabled:
        checks.append(check("phone", "Phone control", "warning", "Phone control is enabled, but its listener did not start."))
    else:
        checks.append(check("phone", "Phone control", "paused", "Phone control is off in Settings."))
    if WALL_JOB["running"]:
        checks.append(check("wallpaper", "Wallpaper library", "pending", "Indexing local wallpapers."))
    else:
        count = wallpaper_count()
        checks.append(check("wallpaper", "Wallpaper library", "ok" if count else "unavailable",
                            f"{count} indexed pictures are available." if count else "No local pictures are indexed."))
    with S.lock:
        ram_dev = next((d for d in S.devices if d.kind == "memory"), None)
        ram_seen = S.s.get("ram_seen") or corsair_rgb_ram(S.scan)
    if cached("kraken_boot", 30, kraken_in_bootloader):
        checks.append(check("kraken-firmware", "Kraken", "warning", KRAKEN_BOOTLOADER))
    if ram_dev is None and ram_seen:
        checks.append(check("memory", "RAM lights", "warning", "Your Corsair RGB RAM is installed, but its lights "
                            "aren't answering. Shut the PC down fully (not Restart), then start it again."))
    elif getattr(ram_dev, "stuck", False):
        checks.append(check("memory", "RAM lights", "warning", adapters.RAM_STUCK))
    competitors = cached("rivals", 20, rival_apps) or []
    checks.append(check("lighting-apps", "Other RGB apps", "warning" if competitors else "ok",
                        f"Running: {', '.join(competitors)}. They may also control lights."
                        if competitors else "No other known RGB control apps are running."))
    return checks


DIAGNOSTICS = app_diagnostics.Monitor(VERSION, app_health_checks, inventory_scan, log)


def diagnostics_snapshot():
    devices, recoveries = diagnostic_device_rows()
    return DIAGNOSTICS.snapshot(devices, recoveries)


def main():
    try:
        srv = MochiHTTPServer(("127.0.0.1", PORT), Handler)
    except OSError as error:
        message = f"service start failed (pid={os.getpid()}, version={VERSION}, root={HERE}): cannot listen on 127.0.0.1:{PORT}: {error}"
        if sys.stderr is not None:
            print(message, file=sys.stderr)
        if os.path.isdir(DATA):
            log(message)
        return 1
    with srv:
        os.makedirs(DATA, exist_ok=True)
        admin = bool(ctypes.windll.shell32.IsUserAnAdmin())
        log(f"service starting (admin={admin}) pid={os.getpid()} version={VERSION} root={HERE} port={srv.server_address[1]}")
        threading.Thread(target=srv.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True).start()
        try:
            run_service()
        except BaseException:       # pythonw has no console: without this a crash looks like a normal quit
            log("service crashed:\n" + traceback.format_exc())
            raise
        finally:
            SHUTDOWN_REQUESTED.set()
            STOP.set()
            try:
                shutdown()
            finally:
                srv.shutdown()
    return 0


def run_service():
    ui_only = "--ui-only" in sys.argv
    if not ui_only and S.s.get("phone"):  # phone control was switched on: keep it on after a restart
        try:
            phone_firewall(True)
            PHONE.start()
        except OSError as e:
            log(f"phone control: {e}")
    folders = S.s.get("wallpaper_folders")
    if folders is None:                  # first start: Windows' own wallpapers
        folders = S.s["wallpaper_folders"] = wallpapers.default_folders()
        S.save()
    wallpapers.set_folders(folders)
    threading.Thread(target=refresh_wallpaper_state, daemon=True).start()   # show the pictures already on the screens
    if not ui_only:
        threading.Thread(target=index_wallpapers, daemon=True).start()      # measure any new pictures (+ previews)
        threading.Thread(target=wallpaper_watch_loop, daemon=True, name="wallpaper watch").start()
    if ui_only:                         # preview the window without touching any device
        DIAGNOSTICS.start(STOP)
        STOP.wait()
        return
    for dev in adapters.discover(log):
        start_device(dev)
    threading.Thread(target=gpu_fan_loop, daemon=True).start()
    threading.Thread(target=board_fan_loop, daemon=True).start()
    threading.Thread(target=battery_loop, daemon=True).start()
    threading.Thread(target=game_sound_loop, daemon=True, name="game sound").start()
    threading.Thread(target=update_loop, daemon=True, name="update check").start()
    if S.s.get("kraken_owned"):
        try:
            take_kraken()
        except Exception as e:  # noqa: BLE001
            log(f"kraken: {e}")
    DIAGNOSTICS.start(STOP)
    ticks = 0
    cooler_retry_at, cooler_retry_delay = 0, 30
    while not STOP.wait(30):
        ticks += 1
        rescan(logitech_too=ticks % 2 == 0)      # wireless Logitech links are asked once a minute
        if _kraken_needs_recovery() and time.monotonic() >= cooler_retry_at:
            try:
                recovered = take_kraken(automatic=True)
            except Exception as e:  # noqa: BLE001 - a failed recovery must not stop other devices
                log(f"Kraken recovery: {e}")
                recovered = False
            if recovered:
                log("diagnostics: recovered the previously selected Kraken connection")
                cooler_retry_at, cooler_retry_delay = 0, 30
            else:
                cooler_retry_at = time.monotonic() + cooler_retry_delay
                cooler_retry_delay = min(cooler_retry_delay * 2, 120)
        if ticks == 1 or ticks % 2 == 0:
            ensure_tray()
            keep_rivals_off()


def keep_rivals_off():
    """You chose to keep other RGB apps from starting (Settings), but their updates switch them back on
    (Armoury Crate's Aura service, NZXT CAM's service): while they run they fight Mochi RGB over the same
    lights and the Kraken. Put that choice back whenever one of them is running again."""
    import setup_startup as su
    if not os.path.exists(su.BACKUP):
        return []
    running = rival_apps()
    if not running:
        return []
    try:
        su.block_vendors()
        _slow.pop("rivals", None)
        log("diagnostics: other RGB apps were running again and were switched off: " + ", ".join(running))
    except Exception as e:  # noqa: BLE001 - try again next minute
        log(f"diagnostics: couldn't switch other RGB apps off: {e}")
        return []
    return running


def repair_everything():
    """Diagnostics' "Fix everything": every repair Mochi RGB knows, safely, in one go.
    -> {"fixed": what actually changed, "needs_you": what's still wrong and what to do about it}."""
    done = []
    before = {row["name"]: row.get("status") for row in diagnostic_device_rows()[0]}
    retried = []
    for row in diagnostic_device_rows()[0]:
        if row.get("status") not in ("ready", "paused") and "recover" in (row.get("actions") or ()):
            try:
                if queue_diagnostic_recovery(row["name"]):
                    retried.append(row["name"])
            except ValueError:
                pass
    stopped = keep_rivals_off()
    if stopped:
        done.append("Switched off other RGB apps fighting over the lights: " + ", ".join(stopped))
    kraken_note = None
    if _kraken_needs_recovery():
        try:
            if take_kraken(automatic=True):
                done.append("Reconnected the Kraken (screen, ring, pump and fans)")
        except Exception as e:  # noqa: BLE001
            kraken_note = f"The Kraken didn't reconnect yet: {e}. Close NZXT CAM if it's open, then press Fix everything again."
    try:
        import setup_startup as su
        if not su.tasks_ok():
            su.fix_tasks()
            done.append("Repaired Mochi RGB's start-with-Windows tasks")
    except Exception:  # noqa: BLE001
        pass
    rescan(logitech_too=True)                   # devices plugged in or switched on since
    with S.lock:
        S.version += 1                          # every device gets its colours again
    deadline = time.monotonic() + 4             # give the retried devices a moment to answer
    while retried and time.monotonic() < deadline and not STOP.is_set():
        if all(r.get("status") in ("ready", "paused") for r in diagnostic_device_rows()[0] if r["name"] in retried):
            break
        STOP.wait(0.25)
    rows = diagnostic_device_rows()[0]
    for row in rows:
        if row["name"] not in before:
            done.append(f"Found {row['name']} again")
        elif before[row["name"]] not in ("ready", "paused") and row.get("status") in ("ready", "paused"):
            done.append(f"Reconnected {row['name']}")
    needs = [f"{row['name']}: {row.get('message') or 'not responding'}" for row in rows
             if row.get("status") not in ("ready", "paused")] + ([kraken_note] if kraken_note else [])
    for item in app_health_checks():
        if item["id"] == "lighting-apps" and item["status"] == "warning":
            needs.append(item["message"] + " Close them, or turn on 'Keep other RGB apps from starting' in Settings.")
        elif item["status"] in ("warning", "error"):
            needs.append(f"{item['label']}: {item['message']}")
    return {"fixed": done, "needs_you": needs}


def _join(make, label):
    """Start every adapter `make()` returns (devices that appeared since Mochi RGB started)."""
    try:
        for dev in make():
            if any(d.name == dev.name for d in S.devices):
                dev.close()
                continue
            start_device(dev)
            log(f"{dev.name} joined")
    except Exception as e:  # noqa: BLE001
        log(f"rescan {label}: {e}")


def rescan(logitech_too=True):
    """Pick up devices that weren't there when Mochi RGB started: plugged in later, switched on later,
    asleep at start (the G715), or whose bus was busy (the RAM, while ASUS services poll the SMBus).
    Only missing kinds are looked for, so a PC where everything is present costs nothing."""
    import devices as drv
    have = {d.name for d in S.devices}
    kinds = {d.kind for d in S.devices}
    if "motherboard" not in kinds:
        _join(lambda: [adapters.AuraAdapter(a) for a in drv.AsusAura.find()], "ASUS")
    if any(name not in have for name, *_ in drv.Razer.MODELS.values()):
        _join(lambda: [adapters.RazerAdapter(r) for r in drv.Razer.find() if r.name not in have], "Razer")
    if "HyperX QuadCast S" not in have:
        _join(lambda: [adapters.QuadCastAdapter(q) for q in drv.QuadCast.find()], "HyperX")
    if "SteelSeries Arctis 5" not in have:
        _join(lambda: [adapters.ZoneAdapter(a, "SteelSeries Arctis 5", "headset") for a in drv.Arctis5.find()],
              "SteelSeries")
    if any(name not in have for name, _ch in drv.CorsairLightingNode.MODELS.values()):
        _join(lambda: [adapters.CorsairNodeAdapter(n) for n in drv.CorsairLightingNode.find() if n.name not in have],
              "Corsair fans")
    if not any(isinstance(getattr(d, "n", None), drv.Nollie8) for d in S.devices):
        _join(lambda: [adapters.CorsairNodeAdapter(n) for n in drv.Nollie8.find() if n.name not in have], "Nollie")
    if "gpu" not in kinds:
        def gpu():
            import pny_gpu
            return [adapters.GpuAdapter(g) for g in pny_gpu.PnyGpu.find()]
        _join(gpu, "PNY GPU")
    if "memory" not in kinds and ctypes.windll.shell32.IsUserAnAdmin():
        def ram():
            import ram as ram_mod
            import smbus
            bus = smbus.SMBus()
            sticks = ram_mod.find(bus)
            if not sticks:
                bus.close()
                return []
            return [adapters.RamAdapter(sticks, bus)]
        _join(ram, "Corsair RAM")
    import openrgb
    if openrgb.available():               # OpenRGB started (or got new devices) since Mochi RGB started
        _join(lambda: adapters.openrgb_devices(list(S.devices), log), "OpenRGB")
    if logitech_too:
        def logi():
            import logitech
            busy = set()          # links already in use: never re-scanned (that would flicker the keys)
            for d in S.devices:
                for link in [getattr(d, "k", None)] + list(getattr(d, "links", []) or []) + [getattr(d, "d", None)]:
                    hid = getattr(link, "d", None)
                    if hid is not None and getattr(hid, "info", None) is not None:
                        busy.add((hid.info.path, getattr(hid, "index", None)))
            have_g715 = any(isinstance(device, adapters.G715Adapter) for device in S.devices)
            out, kb = [], None
            for d in logitech.find_all(skip=busy, skip_keyboard=have_g715):
                if isinstance(d, logitech.LogitechKeyboard):
                    if kb is None:
                        kb = adapters.G715Adapter(d)
                        out.append(kb)
                    else:
                        kb.links.append(d)
                else:
                    out.append(adapters.ZoneAdapter(d, d.name, getattr(d, "kind", "headset")))
            return out
        _join(logi, "Logitech")


if __name__ == "__main__":
    raise SystemExit(main())
