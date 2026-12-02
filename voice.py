"""Voice styles for any mic: Deep, Smooth, Harsh, Radio... plus bass / mid / treble / loudness.

Windows only lets an audio filter change what apps (Discord, games, calls) hear, so the sound itself goes through
Equalizer APO (open source, installed with Mochi RGB). Mochi writes its config file: one section per mic, keyed by
the mic's Windows id, so a style only ever touches the mic it was chosen for. Boosts are balanced with a matching
pre-cut, so a voice never clips."""
import hashlib
import os
import subprocess
import winreg

HERE = os.path.dirname(os.path.abspath(__file__))
BUNDLED = os.path.join(HERE, "vendor", "EqualizerAPO-x64-1.4.2.exe")
BUNDLED_MD5 = "410aab9749ae4673b950bc29a4eb226f"          # as published by SourceForge for 1.4.2
INSTALL_DIR = r"C:\Program Files\EqualizerAPO"
CONFIG_DIR = r"C:\Program Files\EqualizerAPO\config"
CONFIG = os.path.join(CONFIG_DIR, "config.txt")
CHILD_APOS = r"SOFTWARE\EqualizerAPO\Child APOs"
TONE = {"bass": (150, "LSC", 0.71), "mid": (1000, "PK", 0.8), "treble": (6000, "HSC", 0.71)}
LIMIT = 12                      # dB, for every slider

# name -> (label, filter lines). Every filter is "Filter: ON <type> Fc <hz> Hz [Gain <db> dB] [Q <q>]".
STYLES = {
    "natural": ("Natural", []),
    "deep": ("Deep", [("LSC", 140, 6, 0.71), ("PK", 320, 2, 1.0), ("HSC", 4500, -4, 0.71)]),
    "smooth": ("Smooth / Warm", [("LSC", 200, 3, 0.71), ("PK", 3200, -3, 1.2), ("HSC", 8000, -5, 0.71)]),
    "bright": ("Bright / Crisp", [("HP", 90), ("PK", 3500, 4, 0.8), ("HSC", 8000, 4, 0.71)]),
    "harsh": ("Harsh / Aggressive", [("HP", 220), ("PK", 2500, 8, 1.2), ("HSC", 6000, 5, 0.71), ("LSC", 200, -4, 0.71)]),
    "broadcast": ("Broadcast", [("HP", 80), ("LSC", 120, 3, 0.71), ("PK", 400, -2, 1.0), ("PK", 3000, 3, 0.9),
                                ("HSC", 10000, 2, 0.71)]),
    "radio": ("Radio", [("HP", 300), ("LP", 3400), ("PK", 1500, 6, 1.0)]),
    "telephone": ("Telephone", [("HP", 500), ("LP", 2800), ("PK", 1200, 4, 1.2)]),
}


# What you hear on a headset or speakers (same filter, on the output instead of the mic).
HEAR = {
    "flat": ("Flat", []),
    "bass": ("Bass boost", [("LSC", 105, 7, 0.71), ("PK", 50, 2, 1.0)]),
    # Valorant / shooters: less boom from explosions and music, more of the 2-5 kHz band where footsteps,
    # reloads and abilities sit, so close enemies stand out.
    "footsteps": ("Footsteps / FPS", [("LSC", 180, -6, 0.71), ("PK", 2200, 4, 1.0), ("PK", 4200, 5, 1.2),
                                      ("HSC", 9000, 2, 0.71)]),
    "music": ("Music", [("LSC", 90, 5, 0.71), ("PK", 2800, -1.5, 1.0), ("HSC", 10000, 3, 0.71)]),
    "movie": ("Movie", [("LSC", 70, 5, 0.71), ("PK", 2500, 2.5, 1.0), ("HSC", 12000, 2, 0.71)]),
    "chat": ("Voice chat", [("HP", 90), ("PK", 300, -2, 1.0), ("PK", 2600, 4, 1.0)]),
    "warm": ("Warm / Deep", [("LSC", 140, 6, 0.71), ("HSC", 5000, -3, 0.71)]),
    "crisp": ("Bright / Crisp", [("PK", 3500, 3, 0.8), ("HSC", 7000, 5, 0.71)]),
}


def _guid(device_id):
    """'{0.0.1.00000000}.{31f3...}' -> '{31f3...}' (what Equalizer APO calls the device)."""
    return device_id.rsplit(".", 1)[-1].lower()


def installed():
    return os.path.isdir(CONFIG_DIR)


def attached(device_id):
    """Is the audio filter on this device? (Equalizer APO keeps a record per device it's attached to.)"""
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, CHILD_APOS + "\\" + _guid(device_id)):
            return True
    except OSError:
        return False


def clean(v, kind="input"):
    """A stored sound setting, made safe: a style of that kind (mic voice or headset sound), sliders within +-12 dB."""
    v = v if isinstance(v, dict) else {}
    table = STYLES if kind == "input" else HEAR
    out = {"style": v.get("style") if v.get("style") in table else next(iter(table))}
    for key in ("bass", "mid", "treble", "gain"):
        try:
            out[key] = max(-LIMIT, min(LIMIT, round(float(v.get(key, 0)), 1)))
        except (TypeError, ValueError):
            out[key] = 0
    return out


def _filter(f):
    kind, hz = f[0], f[1]
    if kind in ("HP", "LP"):
        return f"Filter: ON {kind} Fc {hz} Hz"
    return f"Filter: ON {kind} Fc {hz} Hz Gain {f[2]:g} dB Q {f[3]:g}"


def section(device_id, v):
    """Config lines for one mic or headset, or [] when it sounds exactly as it is."""
    kind = "output" if isinstance(v, dict) and v.get("style") in HEAR else "input"
    v = clean(v, kind)
    filters = list((STYLES if kind == "input" else HEAR)[v["style"]][1])
    for key, (hz, kind, q) in TONE.items():
        if v[key]:
            filters.append((kind, hz, v[key], q))
    if not filters and not v["gain"]:
        return []
    boost = max([f[2] for f in filters if len(f) > 2 and f[2] > 0] + [0])
    lines = [f"Device: {_guid(device_id)}", f"Preamp: {v['gain'] - boost:g} dB"]
    return lines + [_filter(f) for f in filters]


def render(voices):
    out = ["# Managed by Mochi RGB (Sound page). Changes here are replaced when a voice style changes.",
           "# Each section only applies to the device whose id it names."]
    for device_id, v in sorted(voices.items()):
        lines = section(device_id, v)
        if lines:
            out += [""] + lines
    return "\n".join(out) + "\n"


def setup():
    """"Set up voice styles": the first time, run the bundled installer (checked against its published fingerprint);
    after that, open its device picker so more mics can be added. -> what was opened."""
    picker = os.path.join(INSTALL_DIR, "DeviceSelector.exe")
    if installed() and os.path.isfile(picker):
        subprocess.Popen([picker], cwd=INSTALL_DIR)
        return "picker"
    if not os.path.isfile(BUNDLED):
        raise OSError("The voice styles installer is missing from this copy of Mochi RGB")
    with open(BUNDLED, "rb") as f:
        if hashlib.md5(f.read()).hexdigest() != BUNDLED_MD5:
            raise OSError("The voice styles installer doesn't match its published fingerprint, so it wasn't run")
    subprocess.Popen([BUNDLED], cwd=os.path.dirname(BUNDLED))
    return "installer"


def ensure_managed(voices):
    """A fresh Equalizer APO install ships a sample config (-6 dB on every device it's on). Replace it with Mochi's
    own the first time Mochi sees it, so installing voice styles never changes anyone's sound by itself."""
    if not installed():
        return
    try:
        with open(CONFIG, encoding="utf-8-sig") as f:
            if f.readline().startswith("# Managed by Mochi RGB"):
                return
    except FileNotFoundError:
        pass
    write(voices)


def write(voices):
    """Equalizer APO watches this file and applies it within a moment: no restart."""
    if not installed():
        raise OSError("Voice styles aren't set up on this PC yet")
    tmp = CONFIG + ".mochi.tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.write(render(voices))
    os.replace(tmp, CONFIG)
