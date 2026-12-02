"""Logitech HID++ 2.0 lighting (G715 keyboard via LIGHTSPEED receiver, G733 headset).

Long reports (ID 0x11, 20 bytes): [0x11, device index, feature index, fn<<4 | sw id, 16 bytes].
Feature indexes come from IRoot.getFeature (feature index 0, function 0).
"""
import threading
import time

from hid_win import HidDevice, enumerate_hid

VID = 0x046D
SW_ID = 0x0D
FEATURES = {"name": 0x0005, "color_led": 0x8070, "rgb_effects": 0x8071, "perkey": 0x8081}


_CURVE = [(4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40),
          (3751, 30), (3717, 20), (3675, 10), (3606, 5), (3300, 0)]


def _volts_to_percent(mv):
    """Battery percent from millivolts (single-cell Li-ion curve, as used for G533/G733)."""
    if mv >= _CURVE[0][0]:
        return 100
    for (v1, p1), (v0, p0) in zip(_CURVE, _CURVE[1:]):
        if v0 <= mv <= v1:
            return round(p0 + (p1 - p0) * (mv - v0) / (v1 - v0))
    return 0


class HidppDevice:
    def __init__(self, info, index, label):
        self.info, self.index, self.label = info, index, label
        self.dev = None
        self.features = {}
        self.identity = None
        self.lock = threading.RLock()

    def open(self):
        with self.lock:
            if not self.dev:
                try:
                    self.dev = HidDevice(self.info)
                except OSError:
                    if self.identity is None or not self._find_verified_path():
                        raise
                    return self
                if self.identity is not None and self.device_identity() != self.identity:
                    self.close()
                    raise OSError(f"{self.label}: device identity changed or could not be checked")
        return self

    def _find_verified_path(self):
        """Windows can renumber a moved device's path; its PID alone cannot identify the unit."""
        for info in enumerate_hid(VID, self.info.pid):
            if info.path == self.info.path or info.out_len != 20:
                continue
            probe = HidppDevice(info, self.index, self.label)
            try:
                probe.open()
                if probe.device_identity() == self.identity:
                    self.info, self.dev = info, probe.dev
                    probe.dev = None
                    return True
            except OSError:
                continue
            finally:
                probe.close()
        return False

    def close(self):
        with self.lock:
            if self.dev:
                self.dev.close()
                self.dev = None

    def request(self, feat_idx, fn, params=b"", timeout=0.6):
        with self.lock:      # light frames and battery checks share the link: one question at a time
            return self._request(feat_idx, fn, params, timeout)

    def battery(self):
        """{'percent': 0-100, 'charging': bool} or None. Tries Unified Battery (0x1004), then
        Battery Status (0x1000), then Battery Voltage (0x1001)."""
        for page in (0x1004, 0x1000, 0x1001, 0x1F20):
            key = f"bat_{page:04x}"
            if key not in self.features:
                try:
                    self.features[key] = self.feature_index(page)
                except OSError:
                    self.features[key] = None
            idx = self.features[key]
            if not idx:
                continue
            if page == 0x1004:
                r = self.request(idx, 0x1)
                return {"percent": r[0], "charging": r[2] in (1, 2, 3), "full": r[2] == 3}
            if page == 0x1000:
                r = self.request(idx, 0x0)
                return {"percent": r[0], "charging": r[2] in (1, 2, 3), "full": r[2] == 3}
            r = self.request(idx, 0x0)
            mv = r[0] << 8 | r[1]
            if page == 0x1F20:    # headsets (G733): voltage only, Li-ion discharge curve
                return {"percent": _volts_to_percent(mv), "charging": r[2] in (3, 7), "full": False, "mv": mv}
            pct = max(0, min(100, round((mv - 3500) / (4150 - 3500) * 100)))
            return {"percent": pct, "charging": bool(r[2] & 0x80), "full": False}
        return None

    def _request(self, feat_idx, fn, params=b"", timeout=0.6):
        msg = bytes([0x11, self.index, feat_idx, (fn << 4) | SW_ID]) + bytes(params).ljust(16, b"\0")[:16]
        if not self.dev:
            self.open()
        if not self.dev.write(msg):
            # The handle is gone (receiver unplugged / PC woke from sleep): drop it, so the next
            # request opens a fresh one.
            self.close()
            raise OSError(f"{self.label}: write failed")
        end = time.time() + timeout
        while time.time() < end:
            r = self.dev.read(150)
            if len(r) < 4 or r[1] != self.index:
                continue
            if r[2] == 0xFF and r[3] == feat_idx and (r[4] & 0x0F) == SW_ID:
                raise OSError(f"{self.label}: HID++ error 0x{r[5]:02X}")
            if r[2] == feat_idx and r[3] == ((fn << 4) | SW_ID):
                return r[4:]
        raise OSError(f"{self.label}: no reply")

    def feature_index(self, page):
        r = self.request(0x00, 0x0, bytes([page >> 8, page & 0xFF]))
        return r[0] or None

    def discover(self):
        for key, page in FEATURES.items():
            try:
                self.features[key] = self.feature_index(page)
            except OSError:
                self.features[key] = None
        return self.features

    def device_name(self):
        idx = self.features.get("name")
        if not idx:
            return ""
        n = self.request(idx, 0x0)[0]
        name = b""
        while len(name) < n:
            name += self.request(idx, 0x1, bytes([len(name)]))[: n - len(name)]
        return name.decode(errors="replace").strip("\0 ")

    def device_identity(self):
        """Read HID++ Device Information's per-unit ID and model ID without changing settings."""
        # https://openlogi.org/hidpp/features/x0003-device-information
        try:
            index = self.feature_index(0x0003)
            reply = self.request(index, 0x0) if index else b""
        except OSError:
            return None
        if len(reply) < 13:
            return None
        unit, model = bytes(reply[1:5]), bytes(reply[7:13])
        if unit in (bytes(4), b"\xFF" * 4) or model in (bytes(6), b"\xFF" * 6):
            return None
        return unit, model

    # HID++ device types (feature 0x0005, getDeviceType) -> Mochi RGB device kinds
    TYPES = {0: "keyboard", 2: "keyboard", 3: "mouse", 4: "mouse", 5: "mouse", 8: "headset", 14: "accessory",
             15: "microphone", 16: "accessory"}

    def device_kind(self, fallback):
        idx = self.features.get("name")
        try:
            return self.TYPES.get(self.request(idx, 0x2)[0], fallback) if idx else fallback
        except OSError:
            return fallback


def nice_name(d, fallback):
    """The device's own name (as G HUB shows it), keeping the names Mochi RGB has always used for
    the G715 and G733 (saved settings are kept under those names)."""
    try:
        n = d.device_name()
    except OSError:
        n = ""
    if not n:
        return fallback
    for model in ("G715", "G733"):
        if model in n.upper():
            return "Logitech " + model
    return n if n.lower().startswith("logitech") else "Logitech " + n


class LogitechLight:
    """One Logitech device: G733 (0x8070, 2 zones) or G715 (0x8071, 2 clusters).
    Effects use the device's own effect list; nothing is saved (persist = 0)."""
    EFFECT_IDS = {"Static": 0x0001, "Breathing": 0x000A, "Spectrum cycle": 0x0003,
                  "Rainbow wave": 0x0015, "Off": 0x0000}

    def __init__(self, hidpp, feature, fn_set, name):
        self.d, self.feature, self.fn_set, self.name = hidpp, feature, fn_set, name
        self.zones = {}   # zone -> {effect id: effect index}

    def load(self):
        self.d.open()
        if self.d.identity is None:
            self.d.identity = self.d.device_identity()
        z = 0
        while z < 8:
            try:
                effects = {}
                for e in range(12):
                    try:
                        r = self.d.request(self.feature, 0x0 if self.fn_set == 0x1 else 0x2, bytes([z, e, 0]))
                    except OSError:
                        break
                    effects[r[2] << 8 | r[3]] = e
                if not effects:
                    break
                self.zones[z] = effects
            except OSError:
                break
            z += 1
        return self

    def apply(self, effect, rgb, brightness):
        for zone in list(self.zones):
            self.apply_zone(zone, effect, rgb, brightness)

    def apply_zone(self, zone, effect, rgb, brightness):
        effects = self.zones.get(zone)
        if not effects:
            return
        r, g, b = (int(c * brightness / 100) for c in rgb)
        want = self.EFFECT_IDS.get(effect, 0x0001)
        if True:
            eid = want if want in effects else (0x0001 if effect != "Off" else 0x0000)
            if eid not in effects:
                return
            self.d.request(self.feature, self.fn_set, bytes([zone, effects[eid]]) + self._params(eid, (r, g, b)) + b"\x00")

    # Logitech effect ids -> the names G HUB uses
    NAMES = {0x0001: "Static", 0x000A: "Breathing", 0x0003: "Color cycle", 0x0015: "Color wave",
             0x0004: "Color wave", 0x000B: "Ripple", 0x0002: "Pulse", 0x0008: "Starlight"}

    @property
    def natives(self):
        modes = [{self.NAMES[eid] for eid in zone if eid in self.NAMES} for zone in self.zones.values()]
        supported = set.intersection(*modes) if modes else set()
        return tuple(name for name in dict.fromkeys(self.NAMES.values()) if name in supported)

    def apply_native(self, name, rgb, speed=1.0):
        """Run one of the device's own effects (by its G HUB name) on every zone that has it."""
        if name not in self.natives:
            raise OSError(f"{self.name}: {name} is not available on every lighting zone")
        ids = [eid for eid, n in self.NAMES.items() if n == name]
        for zone, effects in self.zones.items():
            eid = next((i for i in ids if i in effects), None)
            if eid is not None:
                self.d.request(self.feature, self.fn_set,
                               bytes([zone, effects[eid]]) + self._params(eid, rgb, speed) + b"\x00")

    @staticmethod
    def _params(eid, rgb, speed=1.0):
        r, g, b = rgb
        def ms(base):
            v = max(500, min(60000, int(base / max(0.2, speed))))
            return bytes((v >> 8, v & 0xFF))
        p = bytearray(10)
        if eid == 0x0001:
            p[0:4] = bytes((r, g, b, 0x02))
        elif eid == 0x000A:
            p[0:3], p[3:5], p[6] = bytes((r, g, b)), ms(4000), 100      # period, full intensity
        elif eid == 0x0003:
            p[5:7], p[7] = ms(10000), 100                               # one full colour cycle
        elif eid in (0x0015, 0x0004):
            p[5:7], p[7] = ms(5000), 100
        else:
            p[0:3] = bytes((r, g, b))
            p[5:7], p[7] = ms(3000), 100
        return bytes(p)


class LogitechKeyboard:
    """G715: per-key lighting (0x8081) after taking software control (0x8071 fn5).
    Effects are drawn by Mochi RGB frame by frame; nothing is saved to the keyboard."""
    streaming = True

    def __init__(self, hidpp, rgb_idx, perkey_idx, name="Logitech G715"):
        self.d, self.rgb_idx, self.perkey_idx = hidpp, rgb_idx, perkey_idx
        self.name = name
        self.keys = []
        self.claimed = False

    def load(self):
        self.d.open()
        self.claim()
        for zone in range(256):          # which key ids the keyboard accepts
            try:
                self.d.request(self.perkey_idx, 0x1, bytes([zone, 0, 0, 0]), timeout=0.25)
                self.keys.append(zone)
            except OSError:
                pass
        return self

    CLAIM_EVERY = 20     # seconds: take control again regularly (sleep, G HUB, a reset all drop it)
    fast = False         # pipelined frames overrun the wireless receiver (slower, 1 s stalls): keep off

    def claim(self):
        # Onboard Profiles (0x8100): switch from 'onboard' (the keyboard plays its own stored lighting
        # and ignores software) to 'host' mode. G HUB normally does this; without G HUB nobody did.
        if getattr(self, "onboard_idx", None) is None:
            try:
                self.onboard_idx = self.d.feature_index(0x8100) or 0
            except OSError:
                self.onboard_idx = 0
        if self.onboard_idx:
            try:
                if self.d.request(self.onboard_idx, 0x2)[0] != 0x02:
                    self.d.request(self.onboard_idx, 0x1, bytes([0x02]))
            except OSError:
                pass
        self.d.request(self.rgb_idx, 0x5, bytes([0x01, 0x03, 0x06]))
        self.claimed = True
        self.claimed_at = time.time()

    def frame(self, colors):
        """colors: one (r, g, b) for every key, or a single color for all."""
        self.d.open()
        try:
            if not self.claimed or time.time() - getattr(self, "claimed_at", 0) > self.CLAIM_EVERY:
                self.claim()
            cols = colors if len(colors) == len(self.keys) else [colors[0]] * len(self.keys)
            if self.fast:
                # Send every 4-key batch back to back (no waiting for each answer), then the
                # frame-end: about 3x faster, so effects animate smoothly.
                with self.d.lock:
                    for i in range(0, len(self.keys), 4):
                        payload = b"".join(bytes([k]) + bytes(c) for k, c in zip(self.keys[i:i + 4], cols[i:i + 4]))
                        msg = bytes([0x11, self.d.index, self.perkey_idx, (0x1 << 4) | SW_ID]) + payload.ljust(16, b"\0")
                        if not self.d.dev.write(msg):
                            raise OSError("G715: write failed")
                    self.d._request(self.perkey_idx, 0x7, bytes(16), timeout=1.0)
                return
            for i in range(0, len(self.keys), 4):
                payload = b"".join(bytes([k]) + bytes(c) for k, c in zip(self.keys[i:i + 4], cols[i:i + 4]))
                try:
                    self.d.request(self.perkey_idx, 0x1, payload, timeout=0.3)
                except OSError:   # one bad id in a batch: fall back to single keys
                    for k, c in zip(self.keys[i:i + 4], cols[i:i + 4]):
                        self.d.request(self.perkey_idx, 0x1, bytes([k]) + bytes(c), timeout=0.3)
            self.d.request(self.perkey_idx, 0x7, bytes(16))
        except OSError:
            self.claimed = False          # asleep / out of range: claim again next time
            self.fails = getattr(self, "fails", 0) + 1
            if self.fails % 5 == 0:       # still failing: start over with a fresh handle
                self.d.close()
            raise
        self.fails = 0

    def apply(self, effect, rgb, brightness):
        k = 0 if effect == "Off" else brightness / 100
        self.frame([tuple(int(c * k) for c in rgb)])

    def close(self):
        self.d.close()


def keyboard_links(known, keys, identity):
    """Find other routes to the same keyboard without scanning or changing their keys."""
    if identity is None:
        return []
    out = []
    used_paths = {p for p, _ in known}          # one route per physical connection
    for info, idx, label in candidates():
        if (info.path, idx) in known or (info.pid != 0xC547 and info.path in used_paths):
            continue
        if info.pid == 0x0AB5:          # the G733 headset is never a keyboard route
            continue
        d = HidppDevice(info, idx, label)
        try:
            d.open()
            f = d.discover()
            if f.get("rgb_effects") and f.get("perkey") and d.device_identity() == identity:
                d.identity = identity
                kb = LogitechKeyboard(d, f["rgb_effects"], f["perkey"])
                kb.keys = list(keys)
                out.append(kb)
                used_paths.add(info.path)
            else:
                d.close()
        except OSError:
            d.close()
    return out


def find_all(skip=None, skip_keyboard=False, keyboards_only=False):
    """Find the G715 (via receiver) and G733 and load their effect lists.

    skip: {(path, index)} links already in use (never asked again: a keyboard key scan would flicker
    its lights). skip_keyboard: the keyboard is already running, so its connections are left alone.
    keyboards_only: just the keyboard's routes (reconnecting it never touches the headset)."""
    out = []
    skip = skip or set()
    skip_paths = {p for p, _ in skip} if skip_keyboard else set()
    kb_paths = set()           # the wired keyboard answers on two indexes: use it once
    known = None
    for info, idx, label in candidates():
        if (info.path, idx) in skip or info.path in skip_paths:
            continue
        if info.pid != 0xC547 and info.path in kb_paths:
            continue
        d = HidppDevice(info, idx, label)
        try:
            d.open()
            f = d.discover()
            name = nice_name(d, "Logitech keyboard") if f.get("rgb_effects") else ""
            if name == "Logitech G715" and f.get("perkey"):
                if skip_keyboard:
                    d.close()
                    continue
                kb_paths.add(info.path)
                identity = d.device_identity()
                d.identity = identity
                if known:
                    # Settings currently identify one G715 by name. Other units stay independent
                    # and are left alone until they can each have their own settings.
                    if identity is None or identity != known.d.identity:
                        d.close()
                        continue
                    kb = LogitechKeyboard(d, f["rgb_effects"], f["perkey"])
                    kb.keys = list(known.keys)
                else:
                    kb = LogitechKeyboard(d, f["rgb_effects"], f["perkey"]).load()
                    known = kb
                out.append(kb)
            elif keyboards_only:
                d.close()
            elif f.get("rgb_effects"):
                light = LogitechLight(d, f["rgb_effects"], 0x1, name).load()
                light.kind = d.device_kind("keyboard")
                out.append(light)
            elif f.get("color_led"):
                g733 = info.pid == 0x0AB5           # the G733's own wireless dongle
                light = LogitechLight(d, f["color_led"], 0x3,
                                      nice_name(d, "Logitech G733" if g733 else "Logitech device")).load()
                light.kind = d.device_kind("headset" if g733 else "accessory")
                out.append(light)
            else:
                d.close()
        except OSError:
            d.close()
    return out


def candidates():
    """(hid info, device index, label) for every long-report HID++ collection."""
    out = []
    for info in enumerate_hid(VID):
        if info.out_len != 20:
            continue
        if info.pid == 0xC547:     # LIGHTSPEED receiver: paired devices use 1..6
            out += [(info, i, f"receiver slot {i}") for i in range(1, 7)]
        else:                      # wired / dongle-integrated devices
            out += [(info, i, f"{info.product or hex(info.pid)} idx {i:#x}") for i in (0xFF, 0x01)]
    return out
