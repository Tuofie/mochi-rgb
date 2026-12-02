"""One small adapter per device so the effects engine can treat them all alike.

Every adapter has:
  name, kind, leds        what it is and how many LEDs it shows
  fps                     how often it can take a new frame
  frame(colors)           show one frame (list of (r, g, b), one per LED)
  reconnect()             (optional) find the device again after it was unplugged / the PC slept
  close()
  link                    how it reaches the PC, in words for the window (links.py)
"""
import threading
import time

import devices
import effects
import kblayout
import kraken
import links
from hid_win import HidDevice

# Every effect in G HUB's list, for Logitech devices: G HUB's name -> the effect Mochi RGB draws for it
GHUB_EFFECTS = {name: eq for name, (eq, _n) in effects.VENDOR["Logitech G HUB"].items()}
# What G HUB offers zonal headsets / mice (HEADSET_RGB_ZONAL in its effect list) beyond their own chip's effects
GHUB_ZONAL = {n: GHUB_EFFECTS[n] for n in ("Starlight", "Screen sampler", "Audio visualizer")}


class Adapter:
    kind = "light"
    link = ""
    fps = 20
    keepalive = None     # seconds; re-send even if nothing changed
    gamma = True         # False when the device's own chip already applies a color curve
    natives = ()         # the device's own built-in effects (run by its chip)
    _native = None

    def native(self, spec):
        """spec = (effect, color1, color2, speed, brightness) to run a built-in effect, None to stop."""

    def usb_ids(self):
        """(vid, pid) of the USB devices this adapter talks to: the hardware scan matches them up."""
        return {(i.vid, i.pid) for i in self._infos() if i is not None}

    def _infos(self):
        return ()

    def close(self):
        pass


class AuraAdapter(Adapter):
    """ASUS Aura motherboard: direct mode (0x40) on the board LEDs and ARGB headers."""
    fps = 30
    keepalive = 2
    HEADER_LEDS = 60

    def __init__(self, aura):
        self.a = aura
        self.name, self.kind = "ASUS motherboard", "motherboard"
        self.dev = HidDevice(aura.info)
        aura.connect(self.dev)
        self.board = next((z for z in aura.zones if z[0] == "Motherboard"), None)
        self.headers = [z for z in aura.zones if z[0] != "Motherboard"]
        self.board_leds = self.board[3] if self.board else 0
        self.leds = self.board_leds + self.HEADER_LEDS * len(self.headers)
        self.zones = ([("Motherboard", 0, self.board_leds)] if self.board_leds else []) + [
            (f"ARGB header {i + 1}", self.board_leds + i * self.HEADER_LEDS, self.HEADER_LEDS)
            for i in range(len(self.headers))]
        self._direct_mode()

    @property
    def link(self):
        n = len(self.headers)
        return links.usb(self.a.info) + (f" · {n} ARGB header{'s' if n != 1 else ''}" if n else "")

    def _infos(self):
        return (self.a.info,)

    def _write(self, data):
        if not (self.dev.write(data) or self.dev.write(data)):      # one quick retry for a busy bus
            raise OSError("ASUS Aura: write failed (not connected)")

    def _direct_mode(self):
        for _label, channel, _s, _n in self.a.zones:
            self._write(bytes([0xEC, 0x35, channel, 0x00, 0x00, 0xFF]))   # effect: direct

    def reconnect(self):
        import devices as drv
        try:
            self.dev.close()
        except Exception:  # noqa: BLE001
            pass
        found = drv.AsusAura.find()
        if not found:
            raise OSError("ASUS Aura: not connected")
        self.dev = HidDevice(found[0].info)
        self.a.info = found[0].info
        self.a.connect(self.dev)
        self._native = None
        self._direct_mode()

    def _direct(self, channel, colors):
        for start in range(0, len(colors), 20):
            chunk = colors[start:start + 20]
            last = start + 20 >= len(colors)
            buf = bytearray(65)
            buf[0:5] = bytes([0xEC, 0x40, channel | (0x80 if last else 0), start, len(chunk)])
            for i, c in enumerate(chunk):
                buf[5 + 3 * i: 8 + 3 * i] = bytes(c)
            self._write(bytes(buf))

    MODES = {"Static": 1, "Breathing": 2, "Flashing": 3, "Spectrum cycle": 4, "Rainbow": 5,
             "Spectrum breathing": 6, "Chase fade": 7, "Spectrum chase fade": 8, "Chase": 9,
             "Spectrum chase": 10, "Spectrum wave": 11, "Chase rainbow pulse": 12, "Random flicker": 13}
    natives = tuple(MODES)

    def native(self, spec):
        if spec is None:
            if self._native:          # back to direct mode for Mochi's own effects
                self._direct_mode()
                self._native = None
            return
        if spec == self._native:
            return
        fx, c1, _c2, _speed, _b = spec
        mode = self.MODES[fx]
        for _label, channel, start, count in self.a.zones:
            self._write(bytes([0xEC, 0x35, channel, 0x00, 0x00, mode]))
            if start + count <= 16:            # board LEDs take a colour for the colour modes
                mask = ((1 << count) - 1) << start
                buf = bytearray(65)
                buf[0:5] = bytes([0xEC, 0x36, mask >> 8, mask & 0xFF, 0x00])
                for k in range(count):
                    buf[5 + 3 * (start + k): 8 + 3 * (start + k)] = bytes(c1)
                self._write(bytes(buf))
        self._native = spec

    def frame(self, colors):
        if self.board_leds:
            self._direct(0x04, colors[:self.board_leds])
        for i, (_label, _ch, _s, _n) in enumerate(self.headers):
            a = self.board_leds + i * self.HEADER_LEDS
            self._direct(i, colors[a:a + self.HEADER_LEDS])

    def close(self):
        self.dev.close()


class RazerAdapter(Adapter):
    """Razer extended matrix: custom frame (0x0F/0x03) then 'custom' effect."""
    fps = 25
    COLS = {"Razer Basilisk V3": 11, "Razer Mouse Bungee V3 Chroma": 8, "Razer Huntsman Mini": 15}
    ROWS = {"Razer Huntsman Mini": 5}

    def __init__(self, razer):
        self.r = razer
        self.name = razer.name
        self.kind = "mouse" if "Basilisk" in razer.name else "keyboard" if "Huntsman" in razer.name else "accessory"
        self.cols, self.rows = self.COLS.get(razer.name, 8), self.ROWS.get(razer.name, 1)
        self.leds = self.cols * self.rows
        if "Basilisk" in razer.name:
            self.zones = [("Scroll wheel", 0, 1), ("Logo", 1, 1), ("Underglow", 2, self.leds - 2)]
        elif self.kind == "keyboard":
            self.zones = [("Keys", 0, self.leds)]
        else:
            half = self.leds // 2
            self.zones = [("Left side", 0, half), ("Right side", half, self.leds - half)]
        self.dev = HidDevice(razer.info)
        self.lock = threading.RLock()        # lights and settings (hwsettings) share one command/answer channel
        self._wake()

    @property
    def link(self):
        return links.usb(self.r.info)

    def _infos(self):
        return (self.r.info,)

    def _wake(self):
        with self.lock:
            self.r._send(self.dev, 0x00, 0x04, 0x02, bytes([0x00, 0x00]))     # normal mode
            self.r._send(self.dev, 0x0F, 0x04, 0x03, bytes([0, 0, 255]))       # full brightness

    def reconnect(self):
        import devices as drv
        with self.lock:
            try:
                self.dev.close()
            except Exception:  # noqa: BLE001
                pass
            again = next((r for r in drv.Razer.find() if r.name == self.name), None)
            if not again:
                raise OSError(f"{self.name}: not connected")
            self.r.info = again.info
            self.dev = HidDevice(again.info)
            self._native = None
            self._wake()

    @property
    def natives(self):
        base = ["Static", "Spectrum", "Wave"]
        return tuple(base[:1] + (["Breathing"] if self.r.breathing else []) + base[1:])

    @property
    def aliases(self):
        variants = {"Starlight": "Starlight"}
        if self.kind == "mouse":
            variants["Reactive"] = "Mouse reactive"
        if not self.r.breathing:
            variants["Breathing"] = "Breathing"
        return variants

    def allows_native(self, effect, brightness, speed):
        return effect not in ("Spectrum", "Wave") or brightness == 100

    def native(self, spec):
        if spec is None:
            self._native = None          # the next frame switches the device back to custom mode
            return
        if spec == self._native:
            return
        fx, (r, g, b), (r2, g2, b2), speed, bright = spec
        sp = max(1, min(255, int(0x28 / max(0.2, speed))))
        args = {
            "Static": (0x09, [0, 0, 0x01, 0, 0, 0x01, r, g, b]),
            "Breathing": (0x0C, [0, 0, 0x02, 0x02, 0, 0x02, r, g, b, r2, g2, b2]),
            "Spectrum": (0x06, [0, 0, 0x03]),
            "Wave": (0x06, [0, 0, 0x04, 0x01, sp]),
        }[fx]
        with self.lock:
            self.r._send(self.dev, 0x0F, 0x04, 0x03, bytes([0, 0, 255]))
            reply = self.r._send(self.dev, 0x0F, 0x02, args[0], bytes(args[1]))
            if isinstance(reply, (bytes, bytearray)) and len(reply) > 8 and reply[7:9] == b"\x0f\x02" and reply[1] in (3, 4, 5):
                raise OSError(f"{self.name}: firmware refused {fx} (status {reply[1]:#04x})")
        self._native = spec

    def frame(self, colors):
        n = self.cols
        with self.lock:
            for row in range(self.rows):          # one custom-frame report per matrix row
                data = bytes([0, 0, row, 0, n - 1]) + b"".join(bytes(c) for c in colors[row * n:(row + 1) * n])
                self.r._send(self.dev, 0x0F, 0x03, n * 3 + 5, data)
            self.r._send(self.dev, 0x0F, 0x02, 0x0C, bytes([0, 0, 0x08]))

    def close(self):
        self.dev.close()


class QuadCastAdapter(Adapter):
    fps = 20
    keepalive = 1.0

    def __init__(self, q):
        self.q, self.name, self.kind, self.leds = q, "HyperX QuadCast S", "microphone", 2
        self.zones = [("Top", 0, 1), ("Bottom", 1, 1)]

    @property
    def link(self):
        return links.usb(self.q.info)

    def _infos(self):
        return (self.q.info,)

    def frame(self, colors):
        self.q.frame(colors[0], colors[1] if len(colors) > 1 else colors[0])

    def reconnect(self):
        import devices as drv
        self.q.close()
        found = drv.QuadCast.find()
        if not found:
            raise OSError("HyperX QuadCast S: not connected")
        self.q.info = found[0].info

    def close(self):
        self.q.close()


RAM_STUCK = "RAM lights stopped answering. Shut the PC down fully (not Restart) to recover them."


class RamAdapter(Adapter):
    """All RAM sticks together: they share one SMBus, so one thread drives them."""
    fps = 15
    gamma = False        # Corsair's RAM chip curves colors itself (iCUE sends plain colors)

    def __init__(self, sticks, bus):
        self.sticks, self.bus = sticks, bus
        self.name, self.kind = f"Corsair RAM ({len(sticks)} sticks)", "memory"
        self.leds = sum(s.leds for s in sticks)
        self.zones, start = [], 0
        for i, s in enumerate(sticks):
            self.zones.append((f"Stick {i + 1}", start, s.leds))
            start += s.leds
        self.link = "Inside the PC · memory bus (SMBus) · sticks at " + ", ".join(f"0x{s.addr:02X}" for s in sticks)

    def frame(self, colors):
        """Other programs (ASUS / monitoring services) also use this SMBus, so a write can collide.
        Each stick gets a few quick retries; one stuck stick doesn't stop the other; and after a run
        of failures the bus connection is reopened."""
        import time as _t
        import ram as ram_mod
        if getattr(self, "stuck", False):        # don't keep hammering a chip that stopped answering
            raise OSError(RAM_STUCK)
        i, failed, last = 0, 0, None
        for s in self.sticks:
            part = colors[i:i + s.leds]
            i += s.leds
            for attempt in range(4):
                try:
                    s.set_colors(part)
                    break
                except OSError as e:
                    last = e
                    _t.sleep(0.004 * (attempt + 1))
            else:
                failed += 1
        if failed == 0:
            self.bad = 0
            return
        self.bad = getattr(self, "bad", 0) + 1
        if failed == len(self.sticks) and self.bad >= 3 and not any(ram_mod.is_corsair(self.bus, s.addr) for s in self.sticks):
            self.stuck = True                    # busy would still answer reads; silence means the chips hung
            raise OSError(RAM_STUCK)
        if self.bad >= 5:
            self.bad = 0
            self.reopen()
        if failed == len(self.sticks):
            raise OSError(f"RAM lights busy (another program is using the memory bus): {last}")

    def reopen(self):
        import smbus
        try:
            self.bus.close()
        except Exception:  # noqa: BLE001
            pass
        self.bus = smbus.SMBus()
        for s in self.sticks:
            s.bus = self.bus

    def close(self):
        self.bus.close()


class G715Adapter(Adapter):
    fps = 30         # a frame takes ~100 ms over wireless; keep the pause after it short (~7-8 fps)
    keepalive = 10   # resend (and re-claim) even when nothing changed: the keyboard may have slept

    LOOK_EVERY = 30   # seconds: check for a newly plugged-in cable (or a receiver after unplugging)

    def __init__(self, kb):
        import threading
        self.k, self.name, self.kind, self.leds = kb, kb.name, "keyboard", len(kb.keys)
        self.key_ids = list(kb.keys)                              # light i is key key_ids[i]
        self.key_xy = kblayout.key_positions(self.key_ids)        # and sits here on the board (0..1, 0..1)
        self.links = [kb]          # cable and/or receiver: colors go over every working route
        # Looking for a newly plugged-in cable (or the receiver after unplugging) asks several
        # devices and can take ~20 s: it runs in its own thread so effects never freeze.
        threading.Thread(target=self._look_loop, daemon=True).start()

    @property
    def link(self):
        return " + ".join(dict.fromkeys(links.usb(kb.d.info) for kb in self.links))    # receiver and/or cable

    def _infos(self):
        return tuple(kb.d.info for kb in self.links)

    def _key(self, kb):
        return (kb.d.info.path, kb.d.index)

    def _light(self):
        """The keyboard's own effect list (Logitech RGB Effects feature), read once."""
        if getattr(self, "_effects", None) is None:
            import logitech
            try:
                self._effects = logitech.LogitechLight(self.k.d, self.k.rgb_idx, 0x1, "Logitech G715").load()
            except OSError:
                return None
        return self._effects

    # G HUB's effects for this keyboard (its whole list). G HUB draws them in software and streams them per
    # key, so Mochi does the same (the keyboard's own onboard effects don't show while it's in host mode).
    aliases = GHUB_EFFECTS
    natives = tuple(aliases)

    def _look_loop(self):
        while True:
            time.sleep(self.LOOK_EVERY)
            try:
                import logitech
                new = logitech.keyboard_links({self._key(k) for k in self.links}, self.k.keys, self.k.d.identity)
                if new:
                    self.links = self.links + new
                    import engine
                    engine._note("G715: now using " + ", ".join(k.d.label for k in self.links))
            except Exception:  # noqa: BLE001 - looking is best effort
                pass

    def reconnect(self):
        """Find the keyboard again from scratch. One that was asleep or half-awake when Mochi started keeps failing
        on its old connection (HID++ error 0x02) until it's looked up again; Retry and auto-recovery both land here."""
        import logitech
        mine = self.k.d.identity
        fresh = [kb for kb in logitech.find_all(keyboards_only=True) if mine is None or kb.d.identity == mine]
        if not fresh:
            raise OSError("Logitech G715: not reachable yet (asleep or switched off)")
        keys = list(fresh[0].keys)
        if keys != self.key_ids:              # set up half-asleep, its key list may have been wrong: use the real one
            self.key_ids, self.leds, self.key_xy = keys, len(keys), kblayout.key_positions(keys)
        for kb in fresh:
            kb.keys = list(keys)
        old, self.k, self.links = self.links, fresh[0], fresh
        for kb in old:
            kb.close()

    def frame(self, colors):
        t0 = time.time()
        ok, last = 0, None
        for kb in list(self.links):
            try:
                kb.frame(colors)
                ok += 1
            except OSError as e:      # unplugged / asleep: drop that route, look again later
                last = e
                if kb is not self.k:
                    self.links = [k for k in self.links if k is not kb]
                    kb.close()
        self.times = getattr(self, "times", []) + [time.time() - t0]
        if len(self.times) >= 3000:          # a health line roughly every 10 minutes of animation
            import engine
            engine._note(f"G715: {len(self.times)} frames, avg {sum(self.times) / len(self.times) * 1000:.0f} ms, "
                         f"max {max(self.times) * 1000:.0f} ms over {len(self.links)} route(s)")
            self.times = []
        if not ok:
            raise last or OSError("keyboard not reachable")

    def close(self):
        for kb in self.links:
            kb.close()


class ZoneAdapter(Adapter):
    """Devices with fixed effects only (Logitech G733, SteelSeries Arctis 5):
    shown in the average color of their part of the frame."""
    fps = 2

    keepalive = 15       # resend every 15 s: a headset switched on later picks the colors up

    @property
    def natives(self):
        """The headset's own chip effects, plus the rest of G HUB's list for it (drawn by Mochi RGB)."""
        own = tuple(getattr(self.d, "natives", ()) or ()) if self.wireless else ()
        return own + tuple(n for n in self.aliases if n not in own) if own else ()

    @property
    def aliases(self):
        return GHUB_ZONAL if self.wireless else {}

    def allows_native(self, effect, brightness, speed):
        return not self.wireless or effect not in ("Color cycle", "Color wave") or brightness == 100

    def native(self, spec):
        if spec is None:
            if self._native:
                self._native, self.last, self.sent_at = None, [None] * len(self.zone_ids), 0
            return
        if spec == self._native and time.time() - self.sent_at < self.keepalive:
            return
        fx, c1, _c2, speed, _b = spec
        self.d.apply_native(fx, c1, speed)
        self._native, self.sent_at = spec, time.time()

    def __init__(self, dev, name, kind):
        self.d, self.name, self.kind = dev, name, kind
        self.wireless = hasattr(dev, "load")          # Logitech headset: may be off at start
        ids = sorted(dev.zones) if getattr(dev, "zones", None) else ([0, 1] if self.wireless else [None])
        labels = dev.zones if isinstance(getattr(dev, "zones", None), dict) and \
            all(isinstance(v, str) for v in dev.zones.values()) else {}
        self.zone_ids = ids
        self.leds = len(ids)
        if self.wireless:
            self.fps = 12        # one small write per zone: animations can run smoothly
        elif "Arctis" in name:
            # The direct-color report keeps the headset's 50/200/200 ms timing bytes.
            # Let the transaction settle, with a cadence that still samples the default color transitions.
            self.fps = 1 / 0.55
        self.zones = [(labels.get(z) or (f"Light zone {i + 1}" if z is not None else "Lights"), i, 1)
                      for i, z in enumerate(ids)]
        self.last = [None] * len(ids)
        self.sent_at = 0
        self.tried_load = 0

    @property
    def link(self):
        info = self._infos()[0]
        return links.usb(info) if info else ""

    def _infos(self):
        return (getattr(getattr(self.d, "d", None), "info", None) or getattr(self.d, "info", None),)   # Logitech / Arctis

    def frame(self, colors):
        if self.wireless and not self.d.zones:
            # The headset was off/asleep when Mochi RGB started: ask it for its zones again
            # (at most every 15 s), and keep reporting it as asleep until it answers.
            if time.time() - self.tried_load < 15:
                raise OSError("headset is off or asleep")
            self.tried_load = time.time()
            self.d.load()
            if not self.d.zones:
                raise OSError("headset is off or asleep")
            self.last = [None] * len(self.zone_ids)
        resend = time.time() - self.sent_at > self.keepalive
        for i, z in enumerate(self.zone_ids):
            c = tuple(colors[min(i, len(colors) - 1)])
            if c != self.last[i] or resend:
                if z is None or not hasattr(self.d, "apply_zone"):
                    self.d.apply("Static", c, 100)
                else:
                    self.d.apply_zone(z, "Static", c, 100)
                self.last[i] = c
        if resend:
            self.sent_at = time.time()

    def reconnect(self):
        """Arctis: find its USB interface again. Logitech: a fresh link; its zones are asked again."""
        if hasattr(self.d, "d"):                 # Logitech (HID++ link)
            self.d.d.close()
            self.d.d.open()
            if self.wireless and not self.d.zones:
                self.d.load()
                if not self.d.zones:
                    raise OSError("headset is off or asleep")
            self.last = [None] * len(self.zone_ids)
            return
        if hasattr(self.d, "reopen"):
            self.d.reopen()
            self.last = [None] * len(self.zone_ids)
            return
        raise OSError(f"{self.name}: not connected")

    def close(self):
        if hasattr(self.d, "d"):
            self.d.d.close()
        elif hasattr(self.d, "close"):
            self.d.close()


class KrakenRingAdapter(Adapter):
    """Frames go to the Kraken worker thread (it owns the device)."""
    fps = 5                          # Mochi's own looks reach this ring as one steady colour (kraken.ring_direct)
    keepalive = 2
    # The ring ignores per-LED frames (checked on the cooler), so every effect its chip has runs on the chip
    natives = tuple(n for n in kraken.HUE2_EFFECTS if n != "Fixed")
    aliases = {name: name for name in ("Tai chi", "Water cooler", "Loading")}

    def __init__(self, worker):
        self.w, self.name, self.kind, self.leds = worker, "NZXT Kraken ring", "cooler", 24
        self._ring_hw = None
        self.zones = [("Ring", 0, 24)]
        self.link = "Inside the PC · internal USB header · the cooler's pump head"

    def frame(self, colors):
        self.w.ring_output = (self._ring_hw, list(colors))

    def allows_native(self, effect, brightness, speed):
        # always on the chip: drawn by Mochi the effect could only be one colour (a rainbow can't be dimmed there)
        return effect in self.natives

    def hardware_zones(self, hw):
        """{zone: (effect, colors, speed)} zones that run one of NZXT's built-in effects."""
        if not self._native:
            self._ring_hw = hw.get("Ring")
        return hw.keys() if self._ring_hw else ()

    def native(self, spec):
        self._native = spec
        if spec is None:
            self._ring_hw = None
            return
        fx, c1, c2, speed, _b = spec
        self._ring_hw = (fx, kraken.hue2_palette(fx, c1, c2), speed)
        self.w.ring_output = (self._ring_hw, None)


class FanLightsAdapter(Adapter):
    fps = 15
    keepalive = 2
    PER_CHANNEL = 40

    def __init__(self, worker, channels):
        import zones as zmod
        self.w, self.channels = worker, channels
        self.name, self.kind = "NZXT fans & strips", "fans"
        self.leds = self.PER_CHANNEL * len(channels)
        # One zone per fan / strip, from what the controller reports on each channel.
        self.zones, self.zone_channel, n = [], {}, 0
        self.fan_models = []
        acc = getattr(worker, "fan_accessories", {}) or {}
        for i, ch in enumerate(channels):
            offset = i * self.PER_CHANNEL
            for aid in acc.get(ch, []) or [0]:
                n += 1
                model, count = zmod.NZXT_ACCESSORIES.get(aid, ("RGB device", 8))
                count = min(count, self.PER_CHANNEL - (offset - i * self.PER_CHANNEL))
                fan = any(k in model for k in ("F120", "F140", "F360", "Aer"))
                if fan:
                    self.fan_models.extend((model, ch + 1) for _ in range(3 if aid == 0x1D else 1))
                self.zones.append((f"Fan {n} · {model}" if fan else f"{model} ({n})", offset, count))
                self.zone_channel[self.zones[-1][0]] = ch
                offset += count
        self.link = (f"Inside the PC · internal USB header · {len(self.zones)} fans / strips on "
                     f"{len(channels)} channel{'s' if len(channels) != 1 else ''} of the NZXT controller")

    def frame(self, colors):
        self.w.fan_frame = {ch: colors[i * self.PER_CHANNEL:(i + 1) * self.PER_CHANNEL]
                            for i, ch in enumerate(self.channels)}

    # The six-port 1E71:2011's native preset transport is not established.
    # Keep saved preset choices usable through the same direct RGB path as manual colors.
    aliases = {name: name for name in (*KrakenRingAdapter.natives, *KrakenRingAdapter.aliases)}


class GpuAdapter(Adapter):
    """PNY GPU front lights: its 3 LEDs, each set on its own (VelocityX firmware-lighting)."""
    fps = 10
    keepalive = 3

    def __init__(self, gpu):
        self.g, self.name, self.kind, self.leds = gpu, gpu.name, "gpu", 3
        self.zones = [("LED 1", 0, 1), ("LED 2", 1, 1), ("LED 3", 2, 1)]
        self.sent = [None] * 3
        self.last = 0
        self.link = "Inside the PC · the graphics card's own I²C bus, through the NVIDIA driver"

    # VelocityX's effects. Its firmware modes don't show on this board, so (like VelocityX's own
    # software effects) Mochi draws them on the three LEDs.
    aliases = {"Static": "Static", "Breath": "Breathing", "Cycle": "Spectrum cycle", "Flash": "Flash"}
    natives = tuple(aliases)

    def frame(self, colors):
        refresh = time.time() - self.last > self.keepalive
        for i, c in enumerate(colors[:3]):
            c = tuple(c)
            if refresh or c != self.sent[i]:
                self.g.set_led(i, c)
                self.sent[i] = c
        self.last = time.time()

    def reconnect(self):
        """A driver update or GPU reset leaves NVIDIA's old handles dead: reload them, like a fresh start."""
        import pny_gpu
        try:
            self.g.w.Nvpower_Unload()
        except Exception:  # noqa: BLE001 - already gone
            pass
        again = pny_gpu.PnyGpu.find()
        if not again:
            raise OSError(f"{self.name}: not reachable yet (graphics driver still restarting)")
        self.g, self.sent = again[0], [None] * 3


class CorsairNodeAdapter(Adapter):
    """A fan / strip hub (devices.CorsairLightingNode or devices.Nollie8): one zone per channel."""
    fps = 20
    keepalive = 2        # the hub goes back to its own rainbow when it hears nothing for a while

    def __init__(self, node):
        self.n, self.name, self.kind = node, node.name, "fans"
        self.fps = getattr(node, "fps", self.fps)
        per = node.PER_CHANNEL
        self.leds = per * node.channels
        self.zones = [(f"Channel {i + 1}", i * per, per) for i in range(node.channels)]
        self.dev = HidDevice(node.info)
        self.link = (f"Inside the PC · internal USB header · {node.channels} fan / strip "
                     f"channel{'s' if node.channels != 1 else ''}")

    def _infos(self):
        return (self.n.info,)

    def frame(self, colors):
        per = self.n.PER_CHANNEL
        for ch in range(self.n.channels):
            self.n.set_channel(self.dev, ch, colors[ch * per:(ch + 1) * per])
        self.n.commit(self.dev)

    def reconnect(self):
        try:
            self.dev.close()
        except Exception:  # noqa: BLE001
            pass
        again = next((n for n in type(self.n).find() if n.name == self.name), None)
        if not again:
            raise OSError(f"{self.name}: not connected")
        self.n.info = again.info
        self.dev = HidDevice(again.info)

    def close(self):
        self.dev.close()


class OpenRGBAdapter(Adapter):
    """A device driven through OpenRGB's SDK server (openrgb.py): every zone and LED it reports."""
    fps = 30
    keepalive = 5

    def __init__(self, client, c):
        self.cl, self.c = client, c
        self.name, self.kind = c["name"], c["kind"]
        self.leds = max(1, c["leds"])
        self.zones = [z for z in c["zones"] if z[2] > 0] or [("All", 0, self.leds)]
        self.link = "Through OpenRGB (its SDK server on this PC)"
        client.custom_mode(c["index"])          # OpenRGB's "Direct"/custom mode: Mochi sends every frame

    def frame(self, colors):
        self.cl.set_leds(self.c["index"], [tuple(c) for c in colors[:self.c["leds"]]])

    def reconnect(self):
        """OpenRGB was restarted: connect again and find this device by its name."""
        import openrgb
        self.cl.close()
        self.cl = openrgb.Client()
        again = next((c for c in self.cl.controllers() if c["name"] == self.name), None)
        if not again:
            raise OSError(f"{self.name}: not in OpenRGB any more")
        self.c = again
        self.cl.custom_mode(again["index"])

    def close(self):
        self.cl.close()


def openrgb_devices(present, log=print):
    """Adapters for the OpenRGB devices Mochi RGB doesn't already drive itself ([] if OpenRGB isn't running)."""
    import openrgb
    if not openrgb.available():
        return []
    cl = openrgb.Client()
    have = {d.name for d in present}
    out = [OpenRGBAdapter(cl, c) for c in cl.controllers()
           if c["leds"] and c["name"] not in have and not openrgb.same_device(c, present)]
    if not out:
        cl.close()
    return out


def discover(log=print):
    """Lighting adapters for everything reachable right now (not NZXT; that comes
    from the Kraken worker once NZXT CAM is closed)."""
    found = []

    def attempt(label, fn):
        try:
            got = fn()
            found.extend(got)
            log(f"{label}: {len(got)} found")
        except Exception as e:  # noqa: BLE001 - one bad device must not stop the rest
            log(f"{label}: {e}")

    attempt("ASUS", lambda: [AuraAdapter(a) for a in devices.AsusAura.find()])
    attempt("Razer", lambda: [RazerAdapter(r) for r in devices.Razer.find()])
    attempt("HyperX", lambda: [QuadCastAdapter(q) for q in devices.QuadCast.find()])
    attempt("SteelSeries", lambda: [ZoneAdapter(a, "SteelSeries Arctis 5", "headset") for a in devices.Arctis5.find()])
    attempt("Corsair fans", lambda: [CorsairNodeAdapter(n) for n in devices.CorsairLightingNode.find()])
    attempt("Nollie", lambda: [CorsairNodeAdapter(n) for n in devices.Nollie8.find()])

    def logi():
        import logitech
        out, kb = [], None
        for d in logitech.find_all():
            if isinstance(d, logitech.LogitechKeyboard):
                if kb is None:            # one keyboard entry; extra routes (cable + receiver) join it
                    kb = G715Adapter(d)
                    out.append(kb)
                else:
                    kb.links.append(d)
            else:
                out.append(ZoneAdapter(d, d.name, getattr(d, "kind", "headset")))
        return out
    attempt("Logitech", logi)

    def ram():
        import ctypes
        if not ctypes.windll.shell32.IsUserAnAdmin():
            raise OSError("needs administrator (start Mochi RGB with its startup task)")
        import ram as ram_mod
        import smbus
        bus = smbus.SMBus()
        sticks = ram_mod.find(bus)
        if not sticks:
            bus.close()
            return []
        return [RamAdapter(sticks, bus)]
    attempt("Corsair RAM", ram)

    def gpu():
        import pny_gpu
        return [GpuAdapter(g) for g in pny_gpu.PnyGpu.find()]
    attempt("PNY GPU", gpu)
    # Everything else, if OpenRGB is running with its SDK server on (devices above are left to Mochi).
    import openrgb
    if openrgb.available():
        attempt("OpenRGB", lambda: openrgb_devices(list(found), log))
    return found
