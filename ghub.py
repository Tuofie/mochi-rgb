"""Logitech G HUB's own lighting animations (Verticool, Red White and Blue, Contrastic, Ocean Wave, Lightning),
read from G HUB's install on this PC and played key by key, the way G HUB plays them.

Nothing of G HUB's is copied into Mochi RGB: on a PC without G HUB these five simply aren't offered.
"""
import json
import os
import random
import threading
import math
from bisect import bisect_right
from functools import cache

import kblayout

DIR = os.path.join(os.environ.get("ProgramW6432") or os.environ.get("ProgramFiles") or r"C:\Program Files",
                   "LGHUB", "data", "lighting", "effects")
_LEGACY_FILES = {"Verticool": "verticool.json", "Red white and blue": "redwhiteblue.json", "Contrastic": "contrastic.json",
                 "Ocean wave": "oceanwave.json", "Lightning": "lightning.json"}
# shortcut: G HUB doesn't document the unit of a keyframe's "length"; 1/30 s gives its tempos (a Lightning
# flash lasts 3 units = 0.1 s). If an animation plays visibly faster or slower than in G HUB, retune this.
TICK = 1 / 30
COSMETIC = ("PERKEY_COSMETIC", "PERKEY_COSMETIC_2", "PERKEY_COSMETIC_3", "PERKEY_COSMETIC_4")


@cache
def prefabs(device_type):
    """Read which definitions the installed G HUB build assigns to this device class."""
    try:
        with open(os.path.join(os.path.dirname(DIR), "effect_prefabs.json"), encoding="utf-8") as f:
            rows = json.load(f)["list"]
        return tuple(row for row in rows if isinstance(row, dict) and device_type in (row.get("deviceSupport") or ()))
    except (OSError, KeyError, TypeError, ValueError):
        return ()


@cache
def available_files():
    records = prefabs("KEYBOARD_RGB_PER_KEY")
    known_case = {name.casefold(): name for name in _LEGACY_FILES}
    candidates = dict(_LEGACY_FILES) if not records else {}
    for row in records:
        name, file = row.get("name"), row.get("infoPath")
        if row.get("type") == "KEYFRAME" and isinstance(name, str) and isinstance(file, str):
            candidates[known_case.get(name.casefold(), name)] = file
    approved = {}
    for name, file in candidates.items():
        if any(c in file for c in "/\\:") or not file.lower().endswith(".json"):
            continue
        try:
            _cache[name] = Animation(os.path.join(DIR, file))
        except (OSError, IndexError, KeyError, TypeError, ValueError, ZeroDivisionError):
            continue
        approved[name] = file
    return approved


def available():
    return list(available_files())


class Animation:
    def __init__(self, path):
        with open(path, encoding="utf-8") as f:
            info = json.load(f)["keyframeInfo"]
        speed = (info.get("speed") or 100) / 100
        if speed <= 0:
            raise ValueError("Invalid animation speed")
        self.frames = []          # [(seconds, colors, interpolation)]
        for k in sorted(info["keyframeMap"], key=int):
            frame, colors = info["keyframeMap"][k], {}
            for slot, v in frame["lightingSlots"]["infoMap"].items():
                for code, c in v.get("perKeyMap", {}).get("colorCodeMap", {}).items():
                    h = c.get("hex", "#000000").lstrip("#")
                    colors[(slot, int(code))] = (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))
            self.frames.append((max(1, frame.get("length") or 1) * TICK / speed, colors, frame.get("curveType")))
        n, direction = len(self.frames), info.get("direction", "CYCLE")
        if not n:
            raise ValueError("Animation contains no keyframes")
        if direction == "BOUNCE":
            self.order = list(range(n)) + list(range(n - 2, 0, -1))
        elif direction == "RANDOM" and n > 1:   # repeatable order, never immediately repeat a keyframe
            rng, self.order = random.Random(7), [0]
            while len(self.order) < 240:
                nxt = rng.randrange(n)
                if nxt != self.order[-1]:
                    self.order.append(nxt)
        else:
            self.order = list(range(n))
        self.ends, total = [], 0.0
        for i in self.order:
            total += self.frames[i][0]
            self.ends.append(total)
        self.total = total
        # Lights that aren't Logitech keys (other devices): the keyboard key nearest to their place
        self.keys = [(kblayout.POS[c], ("PERKEY_KEYBOARD", c)) for (s, c) in self.frames[0][1]
                     if s == "PERKEY_KEYBOARD" and c in kblayout.POS]
        w = max((p[0] for p, _ in self.keys), default=1) or 1
        h = max((p[1] for p, _ in self.keys), default=1) or 1
        self.keys = [((p[0] / w, p[1] / h), key) for p, key in self.keys]
        self._near = {}

    def nearest(self, x, y):
        if not self.keys:
            return None
        cell = (round(x, 2), round(y, 1))
        if cell not in self._near:
            self._near[cell] = min(self.keys, key=lambda pk: (pk[0][0] - x) ** 2 + ((pk[0][1] - y) * 0.4) ** 2)[1]
        return self._near[cell]

    def colour(self, t, key, x, y):
        """The colour of one light at time t, interpolated with the installed keyframe's curve."""
        tt = t % self.total
        i = bisect_right(self.ends, tt)
        i = min(i, len(self.order) - 1)
        start = self.ends[i] - self.frames[self.order[i]][0]
        k = (tt - start) / self.frames[self.order[i]][0]
        _, a, curve = self.frames[self.order[i]]
        b = self.frames[self.order[(i + 1) % len(self.order)]][1]
        if curve == "NONE":
            k = 0.0
        elif curve == "INCIRC":
            k = 1 - math.sqrt(max(0, 1 - k * k))
        elif curve == "OUTINBACK":
            # Standard back easing. G HUB doesn't publish its exact curve coefficients.
            c = 1.70158
            k = ((2 * k - 1) ** 2 * ((c + 1) * (2 * k - 1) + c) + 1) / 2 if k < .5 else (
                1 + (2 * k - 1) ** 2 * ((c + 1) * (2 * k - 1) - c)) / 2
        slot = slot_key(key, a) if key is not None else None
        if slot is None:
            slot = self.nearest(x, y)
        ca, cb = a.get(slot, (0, 0, 0)), b.get(slot, a.get(slot, (0, 0, 0)))
        return tuple(ca[j] + (cb[j] - ca[j]) * k for j in range(3))


def slot_key(kid, colors):
    """A Logitech per-key light id -> its (slot, code) in G HUB's animation data, or None."""
    u = kblayout.logitech_usage(kid)
    if u is not None:
        return ("PERKEY_KEYBOARD", u)
    for slot in COSMETIC:                     # edge / underglow lights keep their ids in G HUB too
        if (slot, kid) in colors:
            return (slot, kid)
    return None


_cache, _lock = {}, threading.Lock()


def animation(name):
    with _lock:
        available_files()
        return _cache[name]


if __name__ == "__main__":       # self-check against the G HUB install on this PC
    import time
    for name in available():
        t0 = time.perf_counter()
        a = animation(name)
        c = [a.colour(s / 10, 0x04, 0.1, 0.5) for s in range(50)]
        print(f"{name:20s} {len(a.frames):3d} keyframes, {a.total:5.2f} s loop, loaded in {(time.perf_counter() - t0) * 1000:.0f} ms,"
              f" key A over 5 s: {len(set(c))} colours, a non-Logitech light: {a.colour(1.0, None, 0.5, 0.5)}")
        assert all(0 <= v <= 255 for col in c for v in col)
