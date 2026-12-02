"""Device settings beyond lighting: mouse sensitivity (DPI) stages, polling / report rate, the scroll wheel,
keyboard brightness, headset sidetone and equalizer.

Each setting is read from the device itself and every change is read back, so the window shows what the device
reports, not what a slider says. A change's answer records how far it got:
  sent -> acknowledged (the device answered OK) -> reported (the value it reports now) -> ok (it matches the request)

Only commands checked against a published source AND read back from a real device are used:
  Razer     Razer's HID protocol as documented by the OpenRazer project (a GET is its SET | 0x80, same layout)
  Logitech  HID++ 2.0 features as Solaar uses them; a device gets a setting only if its own feature list has it
Devices not listed here get no commands at all.
"""
import time


class Unsupported(OSError):
    """The device doesn't have this setting."""


def _signed(b):
    return b - 256 if b > 127 else b


def _int(v, lo, hi, what):
    if isinstance(v, bool) or isinstance(v, float) and not v.is_integer():
        raise ValueError(f"{what} must be a whole number")
    try:
        v = int(v)
    except (TypeError, ValueError):
        raise ValueError(f"{what} must be a whole number") from None
    if not lo <= v <= hi:
        raise ValueError(f"{what} must be between {lo} and {hi}")
    return v


def _dpi_stages(value, lo, hi, step, maximum):
    stages = value.get("stages") if isinstance(value, dict) else None
    if not isinstance(stages, list) or not 1 <= len(stages) <= maximum:
        raise ValueError(f"Between 1 and {maximum} DPI stages are required")
    clean = []
    for stage in stages:
        x, y = stage if isinstance(stage, list) and len(stage) == 2 else [stage, stage]
        x, y = _int(x, lo, hi, "DPI"), _int(y, lo, hi, "DPI")
        if (x - lo) % step or (y - lo) % step:
            raise ValueError(f"DPI goes in steps of {step}")
        clean.append([x, y])
    return {"active": _int(value.get("active", 1), 1, len(clean), "The active stage"), "stages": clean}


def profile_values(settings, values):
    """Validate imported or saved values against the current device's advertised controls before writing."""
    if not isinstance(values, dict) or not values:
        raise ValueError("Choose at least one setting")
    clean = {}
    for sid, value in values.items():
        x = settings.get(sid, {})
        kind = x.get("type")
        if kind == "stages":
            value = _dpi_stages(value, x["min"], x["max"], x["step"], x["max_stages"])
        elif kind == "bands" and isinstance(value, list) and len(value) == len(x["freqs"]):
            value = [_int(gain, x["min"], x["max"], x["label"]) for gain in value]
        elif kind == "range":
            value = _int(value, x["min"], x["max"], x["label"])
            if (value - x["min"]) % x.get("step", 1):
                raise ValueError(f"{x['label']} has an unsupported increment")
        elif kind == "choice" and type(value) is int and any(value == choice[0] for choice in x["choices"]):
            pass
        elif kind != "toggle" or type(value) is not bool:
            raise ValueError(f"Unsupported setting or value: {x.get('label', sid)}")
        clean[sid] = value
    return clean


class RazerMouse:
    """Razer mice. Sensitivity, its stages and the scroll wheel are saved in the mouse (Razer's 'VARSTORE')."""
    # exact model -> what it has (Razer's spec sheet; OpenRazer's per-model table)
    MODELS = {"Razer Basilisk V3": {"dpi": (100, 26000), "rates": (125, 500, 1000), "stages": 5, "scroll": True}}
    RATES = {1000: 0x01, 500: 0x02, 125: 0x08}
    VARSTORE = 0x01
    DPI_STEP = 50
    SCROLL = {"scroll_free": 0x14, "scroll_accel": 0x16, "smart_reel": 0x17}     # SET ids; GET = id | 0x80

    def __init__(self, adapter):
        self.a, self.m = adapter, self.MODELS[adapter.name]

    def _cmd(self, cls_, cmd, size, args=()):
        """One command. The reply must echo it (the lighting thread shares the interface); busy -> ask again."""
        with self.a.lock:
            r, dev = self.a.r, self.a.dev
            for _ in range(6):
                time.sleep(0.002)
                if not dev.set_feature(r._report(cls_, cmd, size, bytes(args))):
                    raise OSError(f"{self.a.name}: not connected")
                time.sleep(0.006)
                rep = dev.get_feature(0)
                if len(rep) >= 9 + size and rep[7] == cls_ and rep[8] == cmd:
                    if rep[1] == 0x02:
                        return bytes(rep[9:9 + size])
                    if rep[1] == 0x05:
                        raise Unsupported(f"{self.a.name} doesn't have this setting")
                    if rep[1] in (0x03, 0x04):
                        raise OSError(f"{self.a.name} refused the change (status {rep[1]:#04x})")
                time.sleep(0.02)
        raise OSError(f"{self.a.name}: no answer")

    def _dpi(self):
        d = self._cmd(0x04, 0x85, 0x07, [self.VARSTORE])
        return [d[1] << 8 | d[2], d[3] << 8 | d[4]]

    def _stages(self):
        d = self._cmd(0x04, 0x86, 0x26, [self.VARSTORE])
        n = min(d[2], self.m["stages"])
        return d[1], [[d[4 + 7 * k] << 8 | d[5 + 7 * k], d[6 + 7 * k] << 8 | d[7 + 7 * k]] for k in range(n)]

    def _read_dpi(self):
        active, stages = self._stages()
        if not 1 <= active <= len(stages):
            raise OSError("The mouse did not report a valid active DPI stage")
        return {"active": active, "stages": stages, "now": self._dpi()}

    def _apply_dpi(self, config):
        stages = config["stages"]
        args = [self.VARSTORE, config["active"], len(stages)]
        for k, (x, y) in enumerate(stages):
            args += [k + 1, x >> 8, x & 0xFF, y >> 8, y & 0xFF, 0, 0]
        self._cmd(0x04, 0x06, 0x26, args)
        x, y = config["now"]
        self._cmd(0x04, 0x05, 0x07, [self.VARSTORE, x >> 8, x & 0xFF, y >> 8, y & 0xFF, 0, 0])
        return self._read_dpi()

    def restore(self, sid, value):
        if sid != "stages":
            return self.write(sid, value)
        # A temporary hardware DPI can differ from the configured active stage.
        return value, self._apply_dpi(value)

    def _rate(self):
        code = self._cmd(0x00, 0x85, 0x01)[0]
        return next((hz for hz, c in self.RATES.items() if c == code), None)

    def _flag(self, sid):
        return bool(self._cmd(0x02, self.SCROLL[sid] | 0x80, 0x02, [self.VARSTORE])[1])

    def describe(self):
        lo, hi = self.m["dpi"]
        out = [{"id": "stages", "type": "stages", "label": "Sensitivity (DPI)", "min": lo, "max": hi,
                "step": self.DPI_STEP, "max_stages": self.m["stages"], "saved": "device", "confirm": True,
                "value": self._read_dpi(),
                "note": "The DPI button behind the wheel steps through these stages."},
               {"id": "rate", "type": "choice", "label": "Polling rate", "value": self._rate(), "saved": "mochi",
                "choices": [[hz, f"{hz} Hz"] for hz in sorted(self.m["rates"])]}]
        if self.m["scroll"]:
            out += [{"id": "scroll_free", "type": "toggle", "label": "Free-spin scroll wheel", "saved": "device",
                     "value": self._flag("scroll_free"), "note": "Off: the wheel clicks as it turns."},
                    {"id": "smart_reel", "type": "toggle", "label": "Smart-reel", "saved": "device",
                     "value": self._flag("smart_reel"), "note": "Switches to free-spin by itself when you flick the wheel."},
                    {"id": "scroll_accel", "type": "toggle", "label": "Scroll acceleration", "saved": "device",
                     "value": self._flag("scroll_accel"), "note": "Fast turns scroll further."}]
        fw = self._cmd(0x00, 0x81, 0x02)
        out.append({"id": "firmware", "type": "info", "label": "Firmware", "value": f"{fw[0]}.{fw[1]}"})
        return out

    def write(self, sid, value):
        if sid == "stages":
            lo, hi = self.m["dpi"]
            want = _dpi_stages(value, lo, hi, self.DPI_STEP, self.m["stages"])
            want["now"] = want["stages"][want["active"] - 1]
            before = self._read_dpi()
            if want == before:
                return want, before
            try:
                after = self._apply_dpi(want)
                if after != want:
                    raise OSError("The mouse reported different DPI settings")
            except OSError as error:
                try:
                    restored = self._apply_dpi(before) == before
                except OSError:
                    restored = False
                result = "Previous DPI restored." if restored else "Could not verify that previous DPI was restored."
                raise OSError(f"{error}. {result}") from error
            return want, after
        if sid == "rate":
            hz = _int(value, 0, 100000, "Polling rate")
            if hz not in self.m["rates"]:
                raise ValueError(f"The {self.a.name} runs at " + ", ".join(f"{r} Hz" for r in self.m["rates"]))
            self._cmd(0x00, 0x05, 0x01, [self.RATES[hz]])
            return hz, self._rate()
        if sid in self.SCROLL and self.m["scroll"]:
            if not isinstance(value, bool):
                raise ValueError("Scroll settings must be on or off")
            on = value
            self._cmd(0x02, self.SCROLL[sid], 0x02, [self.VARSTORE, int(on)])
            return on, self._flag(sid)
        raise Unsupported(f"The {self.a.name} has no '{sid}' setting")


class Logitech:
    """Logitech HID++ 2.0 devices: each setting only when the device's own feature list has its feature."""
    REPORT_RATE, BRIGHTNESS, SIDETONE, EQUALIZER, FIRMWARE = 0x8060, 0x8040, 0x8300, 0x8310, 0x0003

    def __init__(self, links, name, kind):
        self.links = links if callable(links) else lambda: links
        self.name, self.kind = name, kind
        self.d, self.failed, self.idx = None, None, {}

    def _link(self):
        """The first route that answers (a keyboard may be on its cable and on the receiver)."""
        links = [link for link in self.links() if link is not None]
        if self.d is not None and self.d in links:
            return self.d
        last = None
        self.d = None
        self.idx.clear()
        for link in sorted(links, key=lambda link: link is self.failed):
            try:
                link.feature_index(0x0001)
                self.d = link
                self.failed = None
                return link
            except OSError as e:
                last = e
        raise last or OSError(f"{self.name}: not connected")

    def _f(self, page):
        link = self._link()
        if page not in self.idx:
            try:
                self.idx[page] = link.feature_index(page)     # None: the device hasn't got it
            except OSError:
                self.failed, self.d = link, None
                raise
        return self.idx[page]

    def _req(self, page, fn, params=()):
        i = self._f(page)
        if not i:
            raise Unsupported(f"The {self.name} has no such setting")
        try:
            return self.d.request(i, fn, bytes(params))
        except OSError:
            self.failed, self.d = self.d, None
            raise

    def _eq(self):
        info = self._req(self.EQUALIZER, 0)
        count, rng = info[0], info[1]
        lo, hi = _signed(info[3]) or -rng, _signed(info[4]) or rng
        freqs = []
        for g in range((count + 6) // 7):
            r = self._req(self.EQUALIZER, 1, [g * 7])
            freqs += [r[2 * b + 1] << 8 | r[2 * b + 2] for b in range(7) if g * 7 + b < count]
        return count, lo, hi, freqs

    def _gains(self, count):
        return [_signed(v) for v in self._req(self.EQUALIZER, 2, [0x00])[:count]]

    def describe(self):
        out = []
        if self._f(self.REPORT_RATE):
            mask = self._req(self.REPORT_RATE, 0)[0]
            rates = [ms for ms in range(1, 9) if mask >> (ms - 1) & 1]
            out.append({"id": "report_rate", "type": "choice", "label": "Report rate", "saved": "mochi",
                        "value": self._req(self.REPORT_RATE, 1)[0],
                        "choices": [[ms, f"{round(1000 / ms)} Hz"] for ms in sorted(rates, reverse=True)]})
        if self._f(self.BRIGHTNESS):
            info = self._req(self.BRIGHTNESS, 0)
            hi, lo = info[0] << 8 | info[1], info[4] << 8 | info[5]
            r = self._req(self.BRIGHTNESS, 1)
            out.append({"id": "hw_brightness", "type": "range", "label": f"{self.kind.capitalize()}'s own brightness",
                        "min": lo, "max": hi, "step": 1, "unit": "%" if hi == 100 else "", "saved": "device",
                        "value": r[0] << 8 | r[1],
                        "note": "The same setting as its brightness key. Mochi RGB's brightness works on top of it."})
        if self._f(self.SIDETONE):
            out.append({"id": "sidetone", "type": "range", "label": "Sidetone (hear your own voice)", "min": 0,
                        "max": 100, "step": 1, "unit": "%", "saved": "mochi", "value": self._req(self.SIDETONE, 0)[0]})
        if self._f(self.EQUALIZER):
            count, lo, hi, freqs = self._eq()
            out.append({"id": "eq", "type": "bands", "label": "Equalizer", "freqs": freqs, "min": lo, "max": hi,
                        "step": 1, "unit": "dB", "saved": "mochi", "value": self._gains(count)})
        try:
            b = self._link().battery()
        except OSError:
            b = None
        if b:
            out.append({"id": "battery", "type": "info", "label": "Battery",
                        "value": f"{b['percent']}%" + (" · charging" if b.get("charging") else "")})
        if self._f(self.FIRMWARE):
            for e in range(self._req(self.FIRMWARE, 0)[0]):
                r = self._req(self.FIRMWARE, 1, [e])
                if r[0] & 0x0F == 0:                      # the main firmware (not the bootloader / radio)
                    name = bytes(r[1:4]).decode(errors="replace").strip("\0 ")
                    out.append({"id": "firmware", "type": "info", "label": "Firmware",
                                "value": f"{name} {r[4]:02X}.{r[5]:02X} build {r[6] << 8 | r[7]:04X}".strip()})
                    break
        return out

    def write(self, sid, value):
        if sid == "report_rate":
            mask = self._req(self.REPORT_RATE, 0)[0]
            ms = _int(value, 1, 8, "Report rate")
            if not mask >> (ms - 1) & 1:
                raise ValueError(f"The {self.name} can't report every {ms} ms")
            self._req(self.REPORT_RATE, 2, [ms])
            return ms, self._req(self.REPORT_RATE, 1)[0]
        if sid == "hw_brightness":
            info = self._req(self.BRIGHTNESS, 0)
            v = _int(value, info[4] << 8 | info[5], info[0] << 8 | info[1], "Brightness")
            self._req(self.BRIGHTNESS, 2, [v >> 8, v & 0xFF])
            r = self._req(self.BRIGHTNESS, 1)
            return v, r[0] << 8 | r[1]
        if sid == "sidetone":
            v = _int(value, 0, 100, "Sidetone")
            self._req(self.SIDETONE, 1, [v])
            return v, self._req(self.SIDETONE, 0)[0]
        if sid == "eq":
            count, lo, hi, _f = self._eq()
            if not isinstance(value, list) or len(value) != count:
                raise ValueError(f"The equalizer has {count} bands")
            gains = [_int(g, lo, hi, "A band") for g in value]
            self._req(self.EQUALIZER, 3, [0x02] + [g & 0xFF for g in gains])
            return gains, self._gains(count)
        raise Unsupported(f"The {self.name} has no '{sid}' setting")


def provider(dev, hidpp=None):
    """The settings provider for a device adapter, or None when Mochi RGB knows no safe commands for it."""
    if dev.name in RazerMouse.MODELS and hasattr(dev, "r") and hasattr(dev, "lock"):
        return RazerMouse(dev)
    if getattr(dev, "links", ()) or hidpp is not None:
        return Logitech(lambda: [kb.d for kb in getattr(dev, "links", ())] or [hidpp], dev.name, dev.kind)
    return None


def change(p, sid, value, *, restore=False):
    """Write one setting and read it back. -> {requested, reported, sent, acknowledged, ok}"""
    operation = getattr(p, "restore", p.write) if restore else p.write
    want, got = operation(sid, value)
    return {"id": sid, "requested": want, "reported": got, "sent": True, "acknowledged": True, "ok": want == got}
