"""Software lighting effects, drawn frame by frame and synced across every device.

Each effect is a function (t, x, color, color2, speed) -> (r, g, b) where
  t      seconds since the effect started
  x      position of the LED along the whole PC, 0.0 .. 1.0
  color  main color, color2 second color (r, g, b)
  speed  0.25 (slow) .. 3.0 (fast)
"""
import colorsys
import math
import random

import ghub
import kblayout
import live

PASTELS = [(255, 183, 197), (255, 203, 164), (255, 241, 168), (181, 234, 215),
           (167, 216, 240), (201, 182, 228), (224, 187, 228)]


def _hsv(h, s=1.0, v=1.0):
    r, g, b = colorsys.hsv_to_rgb(h % 1.0, s, v)
    return (r * 255, g * 255, b * 255)


def _mix(a, b, k):
    return tuple(a[i] + (b[i] - a[i]) * k for i in range(3))


def _scale(c, k):
    return tuple(v * k for v in c)


def static(t, x, c, c2, s):
    return c


def breathing(t, x, c, c2, s):
    return _scale(c, 0.5 - 0.5 * math.cos(2 * math.pi * t * s / 4))


def pulse(t, x, c, c2, s):
    p = (t * s / 1.5) % 1
    return _scale(c, max(0.0, 1 - p * 2.5))


def flash(t, x, c, c2, s):
    return c if (t * s * 2) % 1 < 0.15 else (0, 0, 0)


def spectrum(t, x, c, c2, s):
    return _hsv(t * s / 10)


def rainbow_wave(t, x, c, c2, s):
    return _hsv(x - t * s / 6)


def color_wave(t, x, c, c2, s):
    k = 0.5 + 0.5 * math.sin(2 * math.pi * (x * 1.5 - t * s / 3))
    return _mix(c, c2, k)


def gradient(t, x, c, c2, s):
    return _mix(c, c2, x)


def comet(t, x, c, c2, s):
    head = (t * s / 2.5) % 1.2
    d = head - x
    return _scale(c, max(0.0, 1 - d * 6)) if 0 <= d else (0, 0, 0)


def starlight(t, x, c, c2, s):
    seed = int(x * 997) * 7919
    phase = (t * s * 0.6 + (seed % 1000) / 1000) % 1
    tw = max(0.0, math.sin(math.pi * phase)) ** 6
    return _mix((c[0] * .06, c[1] * .06, c[2] * .06), c2 if seed % 3 == 0 else c, tw)


def star_keys(keys, count, elapsed):
    """Rotate a fixed-size set of physical keys without using the global random state."""
    return set(random.Random(int(elapsed * 1.25)).sample(keys, min(len(keys), count)))


def fire(t, x, c, c2, s):
    n = (math.sin(x * 23 + t * s * 7) + math.sin(x * 51 - t * s * 11) + math.sin(t * s * 5 + x * 7)) / 3
    k = 0.55 + 0.45 * n
    return (255 * k, 90 * k * k, 10 * k ** 3)


def candle(t, x, c, c2, s):
    k = 0.7 + 0.3 * math.sin(t * 9 * s + math.sin(t * 23 * s) * 2) * math.sin(t * 3.1 * s)
    return _scale(c, max(0.2, k))


def aurora(t, x, c, c2, s):
    a = 0.5 + 0.5 * math.sin(2 * math.pi * (x * 0.8 + t * s / 12))
    b = 0.5 + 0.5 * math.sin(2 * math.pi * (x * 1.7 - t * s / 9))
    base = _mix((20, 255, 160), (120, 80, 255), a)
    return _scale(base, 0.35 + 0.65 * b)


def ocean(t, x, c, c2, s):
    k = 0.5 + 0.5 * math.sin(2 * math.pi * (x * 2 - t * s / 5))
    return _mix((0, 40, 120), (0, 200, 220), k)


def mochi_pastels(t, x, c, c2, s):
    pos = (t * s / 4 + x * 2) % len(PASTELS)
    i = int(pos)
    return _mix(PASTELS[i], PASTELS[(i + 1) % len(PASTELS)], pos - i)


def police(t, x, c, c2, s):
    side = x < 0.5
    on = int(t * s * 4) % 2 == (0 if side else 1)
    return ((255, 0, 0) if side else (0, 40, 255)) if on else (0, 0, 0)


def heartbeat(t, x, c, c2, s):
    p = (t * s) % 1.2
    k = max(math.exp(-((p - 0.1) ** 2) / 0.002), 0.7 * math.exp(-((p - 0.35) ** 2) / 0.003))
    return _scale(c, 0.08 + 0.92 * k)


def off(t, x, c, c2, s):
    return (0, 0, 0)


# --- NZXT CAM style ------------------------------------------------------------------------
BLACK = (0, 0, 0)
SENSORS = {"gpu": None, "liquid": None}   # filled in by the service every couple of seconds


def _hash(n):
    v = math.sin(n * 12.9898) * 43758.5453
    return v - math.floor(v)


def _clamp(v, lo=0.0, hi=1.0):
    return max(lo, min(hi, v))


def fading(t, x, c, c2, s):
    return _mix(c, c2, 0.5 - 0.5 * math.cos(2 * math.pi * t * s / 6))


def marquee(t, x, c, c2, s):
    return c if math.floor(x * 16 - t * s * 2) % 3 == 0 else BLACK


def covering_marquee(t, x, c, c2, s):
    p = (t * s / 3) % 2
    a, b = (c, c2) if p < 1 else (c2, c)
    return a if x < p % 1 else b


def alternating(t, x, c, c2, s):
    return c if (int(x * 8) + int(t * s * 1.5)) % 2 == 0 else c2


def super_rainbow(t, x, c, c2, s):
    return _hsv(x * 3 - t * s / 2)


def rainbow_pulse(t, x, c, c2, s):
    p = t * s / 1.5
    return _scale(_hsv(int(p) * 0.17), max(0.0, 1 - (p % 1) * 2.5))


def tai_chi(t, x, c, c2, s):
    k = _clamp((math.sin(2 * math.pi * (x - t * s / 4))) * 3 + 0.5)
    return _mix(c2, c, k)


def water_cooler(t, x, c, c2, s):
    k = max(0.0, math.sin(2 * math.pi * (x * 3 - t * s / 2))) ** 8
    return _mix((0, 90, 255), (220, 240, 255), k)


def loading(t, x, c, c2, s):
    p = (t * s / 3) % 1.15
    return c if x <= p else _scale(c, 0.05)


def wings(t, x, c, c2, s):
    e = (t * s / 2) % 1.3 - abs(x - 0.5) * 2
    return _scale(c, max(0.0, 1 - e * 4)) if e >= 0 else BLACK


def _heat(v, cold, hot):
    """Blue when cold, green in the middle, red when hot."""
    if v is None:
        return (120, 120, 120)
    k = _clamp((v - cold) / (hot - cold))
    return _mix((0, 120, 255), (0, 255, 80), k * 2) if k < 0.5 else _mix((0, 255, 80), (255, 20, 0), k * 2 - 1)


def liquid_temperature(t, x, c, c2, s):
    return _heat(SENSORS["liquid"], 25, 40)


# --- iCUE style ----------------------------------------------------------------------------
def color_shift(t, x, c, c2, s):
    p = (t * s / 4) % 1
    if p < 0.4:
        return c
    if p < 0.5:
        return _mix(c, c2, (p - 0.4) * 10)
    if p < 0.9:
        return c2
    return _mix(c2, c, (p - 0.9) * 10)


def color_pulse(t, x, c, c2, s):
    p = (t * s / 1.5) % 2
    return _scale(c if p < 1 else c2, math.sin(math.pi * (p % 1)))


def visor(t, x, c, c2, s):
    pos = 0.5 - 0.5 * math.cos(2 * math.pi * t * s / 3)
    k = max(0.0, 1 - abs(x - pos) * 5)
    return _mix(_scale(c2, 0.15), c, k ** 1.5)


def rain(t, x, c, c2, s):
    lane = int(x * 40)
    p = (t * s * (0.6 + 0.5 * _hash(lane)) + _hash(lane + 99)) % 1
    return _mix(_scale(c2, 0.1), c, max(0.0, 1 - p * 4))


def spiral_rainbow(t, x, c, c2, s):
    return _hsv((x * 5) % 1 + t * s / 4)


def sequential(t, x, c, c2, s):
    p = (t * s / 3) % 2
    fill = math.floor((p % 1) * 12) / 12
    pos = x if p < 1 else 1 - x
    return (c if p < 1 else c2) if pos < fill else (c2 if p < 1 else c)


def stack(t, x, c, c2, s):
    n = 10
    p = (t * s / 6) % 1 * n
    stacked = int(p)
    room = 1 - stacked / n
    if x >= room:
        return c
    head = (p % 1) * room
    return c if abs(x - head) < 0.5 / n else _scale(c2, 0.08)


def strobing(t, x, c, c2, s):
    q = int(t * s * 8)
    return (c if (q // 2) % 2 == 0 else c2) if q % 2 == 0 else BLACK


def temperature(t, x, c, c2, s):
    return _heat(SENSORS["gpu"], 35, 80)


# --- Logitech G HUB style --------------------------------------------------------------------------
# G HUB draws these in its own code (they aren't stored as data), so these are Mochi RGB's versions of them.
def smooth_star(t, x, c, c2, s):
    seed = int(x * 991) * 104729
    phase = (t * s * 0.25 + (seed % 997) / 997) % 1
    return _mix(_scale(c2, 0.12), c, math.sin(math.pi * phase) ** 3)


def smooth_wave(t, x, c, c2, s):
    k = 0.5 + 0.5 * math.sin(2 * math.pi * (x - t * s / 8))
    return _mix(c, c2, k * k * (3 - 2 * k))


def pulsar_point(t, x, c, c2, s):
    p = (t * s / 2 - abs(x - 0.5) * 2) % 1
    return _mix(_scale(c2, 0.1), c, max(0.0, 1 - p * 4))


def neon(t, x, c, c2, s):
    hue = (0.92, 0.78, 0.5)[int(x * 6 + t * s / 3) % 3]
    return _scale(_hsv(hue, 0.9, 1), 0.85 + 0.15 * math.sin(t * 37 + x * 50))


def outer_space(t, x, c, c2, s):
    neb = 0.5 + 0.5 * math.sin(2 * math.pi * (x * 0.7 + t * s / 20))
    base = _mix((10, 0, 40), (60, 20, 140), neb)
    star = starlight(t * 0.5, x, (255, 255, 255), (180, 200, 255), s)
    return tuple(max(a, b * 0.6) for a, b in zip(base, star))


def g_tide(t, x, c, c2, s):
    level = 0.5 + 0.45 * math.sin(2 * math.pi * t * s / 6)
    return c if x < level + math.sin(2 * math.pi * (x * 2 - t * s / 3)) * 0.06 else _scale(c2, 0.25)


def g3_series(t, x, c, c2, s):
    bands = (c, c2, _mix(c, c2, 0.5))
    p = (x * 3 - t * s / 2) % 3
    return _mix(bands[int(p)], bands[(int(p) + 1) % 3], p - int(p))


def remind_me_of(t, x, c, c2, s):
    h, sat, v = colorsys.rgb_to_hsv(*(max(0.0, min(1.0, v / 255)) for v in c))
    return _hsv(h + 0.08 * math.sin(2 * math.pi * (t * s / 10 + x)), max(0.4, sat), max(0.5, v))


# Effects that answer the PC. They also get `key` (a Logitech per-key light id, None on other devices) and `y`
# (the light's row on a keyboard, 0 top .. 1 bottom).
def echo_press(t, x, c, c2, s, key=None, y=0.5):
    usage = kblayout.logitech_usage(key) if key is not None else None
    age = live.key_age(usage if usage is not None or key is None else -1)
    return _mix(_scale(c2, 0.12), c, max(0.0, 1 - age * s / 1.6))


def mouse_reactive(t, x, c, c2, s):
    return _scale(c, max(0.0, 1 - live.mouse_age() * s / 1.6))


def screen_sampler(t, x, c, c2, s, key=None, y=0.5):
    return live.screen_colour(x, y if key is not None else 0.5)


def audio_visualizer(t, x, c, c2, s, key=None, y=0.5):
    level = live.audio_level(x)
    if key is None:                       # a light on its own: brighter when that part of the sound is louder
        return _scale(_mix(c2, c, level), 0.08 + 0.92 * level)
    return _mix(c2, c, 1 - y) if 1 - y <= level * 1.15 else (0, 0, 0)   # keyboards: bars rise from the bottom row


def _ghub_animation(name):
    def draw(t, x, c, c2, s, key=None, y=0.5):
        return ghub.animation(name).colour(t * s / SPEED_SCALE, key, x, y)
    return draw


EFFECTS = {
    "Static": static, "Breathing": breathing, "Pulse": pulse, "Heartbeat": heartbeat,
    "Flash": flash, "Spectrum cycle": spectrum, "Rainbow wave": rainbow_wave,
    "Color wave": color_wave, "Gradient": gradient, "Comet": comet, "Starlight": starlight,
    "Fire": fire, "Candle": candle, "Aurora": aurora, "Ocean": ocean,
    "Mochi pastels": mochi_pastels, "Police": police, "Off": off,
    # NZXT CAM style
    "Fading": fading, "Marquee": marquee, "Covering marquee": covering_marquee, "Alternating": alternating,
    "Super rainbow": super_rainbow, "Rainbow pulse": rainbow_pulse, "Tai chi": tai_chi,
    "Water cooler": water_cooler, "Loading": loading, "Wings": wings, "Liquid temperature": liquid_temperature,
    # iCUE style
    "Color shift": color_shift, "Color pulse": color_pulse, "Visor": visor, "Rain": rain,
    "Spiral rainbow": spiral_rainbow, "Sequential": sequential, "Stack": stack, "Strobing": strobing,
    "Temperature": temperature,
    # Logitech G HUB style
    "Smooth star": smooth_star, "Smooth wave": smooth_wave, "Pulsar point": pulsar_point, "Neon": neon,
    "Outer space": outer_space, "G tide": g_tide, "G-3 series": g3_series, "Remind me of": remind_me_of,
    "Echo press": echo_press, "Mouse reactive": mouse_reactive,
    "Screen sampler": screen_sampler, "Audio visualizer": audio_visualizer,
}
KEYED = {"Echo press", "Screen sampler", "Audio visualizer"}    # effects that also take key=, y=
for _name in ghub.available():          # G HUB's own animations, when G HUB is installed on this PC
    EFFECTS[_name] = _ghub_animation(_name)
    KEYED.add(_name)
GROUPS = {
    "Mochi": ["Static", "Breathing", "Pulse", "Heartbeat", "Flash", "Spectrum cycle", "Rainbow wave",
              "Color wave", "Gradient", "Comet", "Starlight", "Fire", "Candle", "Aurora", "Ocean",
              "Mochi pastels", "Police", "Off"],
    "NZXT CAM": ["Fading", "Marquee", "Covering marquee", "Alternating", "Super rainbow", "Rainbow pulse",
                 "Tai chi", "Water cooler", "Loading", "Wings", "Liquid temperature"],
    "iCUE": ["Color shift", "Color pulse", "Visor", "Rain", "Spiral rainbow", "Sequential", "Stack",
             "Strobing", "Temperature"],
}
ANIMATED = {name for name in EFFECTS if name not in ("Static", "Gradient", "Off")}

# Each brand's own app and its effects: name -> (closest Mochi effect for other devices,
# names this effect has on the brand's devices). On that brand's devices the real effect runs.
BRANDS = {   # device-name prefix -> app
    "Logitech": "Logitech G HUB", "Razer": "Razer Synapse", "ASUS": "ASUS Aura", "PNY": "PNY VelocityX",
    "HyperX": "HyperX NGENUITY", "SteelSeries": "SteelSeries GG", "NZXT": "NZXT CAM", "Corsair": "iCUE",
}
VENDOR = {
    # G HUB's whole lighting list (its effect_prefabs.json): presets, animations and signature effects
    "Logitech G HUB": {"Fixed": ("Static", ("Fixed", "Static")), "Breathing": ("Breathing", ("Breathing",)),
                       "Color cycle": ("Spectrum cycle", ("Color cycle",)), "Color wave": ("Rainbow wave", ("Color wave",)),
                       "Starlight": ("Starlight", ()), "Echo press": ("Echo press", ()),
                       "Screen sampler": ("Screen sampler", ()), "Audio visualizer": ("Audio visualizer", ()),
                       **{n: (n, ()) for n in ghub.available()},
                       "Smooth star": ("Smooth star", ()), "Smooth wave": ("Smooth wave", ()),
                       "Pulsar point": ("Pulsar point", ()), "G-3 series": ("G-3 series", ()),
                       "Remind me of": ("Remind me of", ()), "Neon": ("Neon", ()), "Outer space": ("Outer space", ()),
                       "G tide": ("G tide", ())},
    "Razer Synapse": {"Static": ("Static", ("Static",)), "Breathing": ("Breathing", ("Breathing",)),
                      "Spectrum": ("Spectrum cycle", ("Spectrum",)), "Wave": ("Rainbow wave", ("Wave",)),
                      "Reactive": ("Mouse reactive", ("Reactive",)), "Starlight": ("Starlight", ("Starlight",)),
                      "Fire": ("Fire", ()), "Audio meter": ("Audio visualizer", ()),
                      "Ambient awareness": ("Screen sampler", ())},
    "ASUS Aura": {"Static": ("Static", ("Static",)), "Breathing": ("Breathing", ("Breathing",)),
                  "Flashing": ("Flash", ("Flashing",)), "Spectrum cycle": ("Spectrum cycle", ("Spectrum cycle",)),
                  "Rainbow": ("Rainbow wave", ("Rainbow",)), "Spectrum breathing": ("Rainbow pulse", ("Spectrum breathing",)),
                  "Chase fade": ("Comet", ("Chase fade",)), "Spectrum chase fade": ("Super rainbow", ("Spectrum chase fade",)),
                  "Chase": ("Marquee", ("Chase",)), "Spectrum chase": ("Spiral rainbow", ("Spectrum chase",)),
                  "Spectrum wave": ("Rainbow wave", ("Spectrum wave",)),
                  "Chase rainbow pulse": ("Rainbow pulse", ("Chase rainbow pulse",)),
                  "Random flicker": ("Starlight", ("Random flicker",))},
    "PNY VelocityX": {"Static": ("Static", ("Static",)), "Breath": ("Breathing", ("Breath",)),
                      "Cycle": ("Spectrum cycle", ("Cycle",)), "Flash": ("Flash", ("Flash",))},
    "HyperX NGENUITY": {"Solid": ("Static", ()), "Breathing": ("Breathing", ()), "Cycle": ("Spectrum cycle", ()),
                        "Blink": ("Flash", ())},
    "SteelSeries GG": {"Steady": ("Static", ()), "ColorShift": ("Color shift", ()), "Breathe": ("Breathing", ())},
}
VENDOR_EFFECTS = {f"{app}: {name}": (eq, app, nats) for app, fx in VENDOR.items() for name, (eq, nats) in fx.items()}


def brand_app(device_name):
    return next((app for prefix, app in BRANDS.items() if device_name.startswith(prefix)), None)


def resolve(effect):
    """A brand effect ('Razer Synapse: Wave') -> the Mochi effect that draws it elsewhere."""
    return VENDOR_EFFECTS[effect][0] if effect in VENDOR_EFFECTS else effect


def valid(effect):
    return effect in EFFECTS or effect in VENDOR_EFFECTS


_SOFTWARE_MODELS = {
    "HyperX QuadCast S": "HyperX NGENUITY",
    "SteelSeries Arctis 5": "SteelSeries GG",
}
_NZXT_MODELS = {"NZXT Kraken ring", "NZXT fans & strips"}


def device_catalog(dev, advertised):
    """Exact adapter modes first, followed by app-defined effects implemented for its model."""
    aliases = getattr(dev, "aliases", {})
    catalog = []
    for key in dict.fromkeys([*advertised, *aliases]):
        source = "controller"
        if key in aliases:
            source = "installed animation" if aliases[key] in ghub.available() else "software"
        catalog.append({"id": f"native:{key}", "name": key, "source": source, "fallback": aliases.get(key)})
    if dev.name in _SOFTWARE_MODELS:
        app = _SOFTWARE_MODELS[dev.name]
        catalog.extend({"id": f"{app}: {key}", "name": key, "source": "software"}
                       for key in VENDOR[app])
    if dev.name in _NZXT_MODELS:
        existing = {entry["name"] for entry in catalog}
        catalog.extend({"id": key, "name": key, "source": "software"}
                       for key in (*GROUPS["NZXT CAM"], "Stack") if key not in existing)
    if dev.name.startswith("Corsair RAM"):
        catalog.extend({"id": key, "name": key, "source": "software"} for key in ("Static", *GROUPS["iCUE"]))
    if not catalog:
        catalog.append({"id": "Static", "name": "Static", "source": "direct color"})
    return catalog


for _app, _fx in VENDOR.items():      # each brand's app gets its own group of effects
    if _app not in GROUPS:
        GROUPS[_app] = [f"{_app}: {n}" for n in _fx]


# Effects that move ACROSS lights (they need a row of LEDs to mean anything). On devices with only a
# few lights they're shown as their closest time-based match instead.
SPATIAL = {"Rainbow wave", "Color wave", "Gradient", "Comet", "Marquee", "Covering marquee", "Alternating",
           "Super rainbow", "Tai chi", "Water cooler", "Loading", "Wings", "Visor", "Rain", "Spiral rainbow",
           "Sequential", "Stack", "Police", "G tide"}
MIN_SPATIAL_LEDS = 6
FALLBACK = {
    "Rainbow wave": "Spectrum cycle", "Super rainbow": "Spectrum cycle", "Spiral rainbow": "Spectrum cycle",
    "Color wave": "Fading", "Gradient": "Static", "Comet": "Pulse", "Marquee": "Flash",
    "Covering marquee": "Color shift", "Alternating": "Color shift", "Tai chi": "Fading",
    "Water cooler": "Ocean", "Loading": "Pulse", "Wings": "Pulse", "Rain": "Starlight",
    "Sequential": "Color shift", "Stack": "Color shift", "Police": "Strobing", "G tide": "Color shift",
}


def suits(effect, leds):
    """Does this Mochi effect make sense on a device (or zone) with `leds` lights?"""
    return effect not in FALLBACK or leds >= MIN_SPATIAL_LEDS


def for_device(effect, leds):
    """The effect actually shown on a device with `leds` lights."""
    return effect if suits(effect, leds) else FALLBACK[effect]
USES_TWO_COLORS = {"Color wave", "Gradient", "Starlight", "Fading", "Covering marquee", "Alternating",
                   "Tai chi", "Color shift", "Color pulse", "Visor", "Rain", "Sequential", "Stack", "Strobing",
                   "Smooth star", "Smooth wave", "Pulsar point", "G tide", "G-3 series", "Echo press", "Audio visualizer"}


GAMMA = 2.2   # LEDs are linear; without this, pastels look almost white
_LUT = [round(255 * (i / 255) ** GAMMA) for i in range(256)]
SPEED_SCALE = 1.6
LED_SATURATION = 1.3   # tuned by eye on the dev PC: Mochi pink #FFB7C5 reads as pastel pink


def _led_color(c):
    """Push a color a little further from white; LEDs wash pastels out. White stays white."""
    m = max(c)
    return tuple(max(0.0, m - (m - v) * LED_SATURATION) for v in c)


def render(name, t, x, color, color2, speed, brightness, gamma=True, key=None, y=0.5):
    """One LED's color.

    gamma=True  for LEDs driven straight by PWM (motherboard ARGB, NZXT, desk devices): we
                apply the 2.2 curve ourselves, then dim by scaling LED power, which keeps the hue.
    gamma=False for devices whose own chip already applies a curve (PNY GPU, Corsair RAM, as
                their vendor apps send plain colors): send the plain color, dimmed so that after
                their curve the light power matches the gamma=True devices.
    key, y      on keyboards: the key's light id and its row, for effects that work key by key.
    """
    # SPEED_SCALE: "1.00x" plays at the tempo of the original NZXT / iCUE / Razer effects.
    fn = EFFECTS.get(name, static)
    raw = fn(t, x, color, color2, speed * SPEED_SCALE, key, y) if name in KEYED else fn(t, x, color, color2, speed * SPEED_SCALE)
    r, g, b = _led_color(raw)
    k = max(0.0, min(1.0, brightness / 100))
    if gamma:
        # Correct the colour's hue/saturation with the 2.2 curve, but keep how bright the colour is
        # (linearly): a dark green like #064E3B stays a visible deep green instead of going black.
        m = max(r, g, b)
        if m <= 0:
            return (0, 0, 0)
        level = (m / 255) * k
        return tuple(int(round(_LUT[max(0, min(255, int(v / m * 255)))] * level)) for v in (r, g, b))
    kk = k ** (1 / GAMMA)
    return tuple(int(round(max(0, min(255, v)) * kk)) for v in (r, g, b))
