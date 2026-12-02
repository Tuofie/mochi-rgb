"""Lighting drivers. Byte layouts follow OpenRGB's open-source controllers.

Every command here is temporary ("no save"): nothing is written to device
memory, so unplugging a device or restarting the PC brings back its own lighting.
"""
import time

from hid_win import HidDevice, enumerate_hid

EFFECTS = ["Static", "Breathing", "Spectrum cycle", "Rainbow wave", "Off"]


def scale(rgb, brightness):
    return tuple(int(c * brightness / 100) for c in rgb)


class AsusAura:
    """ASUS Aura USB motherboard controller (onboard LEDs + RGB/ARGB headers)."""
    VID = 0x0B05
    # The four generations of ASUS's on-board Aura USB controller (same protocol; product ids as
    # listed by OpenRGB's Aura USB mainboard driver). This PC has 0x19AF.
    PIDS = (0x19AF, 0x1AA6, 0x1939, 0x18F3)
    MODES = {"Static": 1, "Breathing": 2, "Spectrum cycle": 4, "Rainbow wave": 5, "Off": 0}

    def __init__(self, info):
        self.info = info
        self.name = "ASUS Aura motherboard"
        self.version = ""
        self.zones = []  # (label, effect_channel, start_led, led_count)

    @classmethod
    def find(cls):
        for pid in cls.PIDS:
            infos = enumerate_hid(cls.VID, pid)
            best = [i for i in infos if i.usage_page == 0xFF72 and i.usage == 0xA1]
            best = best or [i for i in infos if i.out_len == 65 and i.usage_page >= 0xFF00]
            if best:
                return [cls(best[0])]
        return []

    def _ask(self, dev, cmd, reply):
        dev.write(bytes([0xEC, cmd]))
        for _ in range(10):
            r = dev.read(300)
            if len(r) > 1 and r[0] == 0xEC and r[1] == reply:
                return r
        raise OSError(f"no reply to 0x{cmd:02X}")

    def connect(self, dev):
        fw = self._ask(dev, 0x82, 0x02)
        self.version = fw[2:18].split(b"\0")[0].decode("ascii", "replace")
        table = self._ask(dev, 0xB0, 0x30)[4:64]
        argb_headers, total, rgb_headers = table[0x02], table[0x1B], table[0x1D]
        dev.write(bytes([0xEC, 0x52, 0x53, 0x00, 0x01]))  # same init OpenRGB sends
        ar32 = self.version.startswith("AULA3-AR32")
        self.zones, start, channel = [], 0, 0
        if total > 0:
            mb_channel = argb_headers if ar32 else 0
            if not ar32:
                channel += 1
            self.zones.append(("Motherboard", mb_channel, start, total))
            start += total
        for i in range(argb_headers):
            self.zones.append((f"ARGB header {i + 1}", channel, start, 1))
            channel += 1
            start += 1
        return f"firmware {self.version}, {total} board LEDs ({rgb_headers} RGB headers), {argb_headers} ARGB headers"

    def apply(self, effect, rgb, brightness):
        mode = self.MODES[effect]
        color = scale(rgb, brightness)
        with HidDevice(self.info) as dev:
            if not self.zones:
                self.connect(dev)
            for _label, channel, start, count in self.zones:
                dev.write(bytes([0xEC, 0x35, channel, 0x00, 0x00, mode]))
                if mode == 0 or start + count > 16:
                    continue
                mask = ((1 << count) - 1) << start
                buf = bytearray(65)
                buf[0:5] = bytes([0xEC, 0x36, mask >> 8, mask & 0xFF, 0x00])
                for n in range(count):
                    o = 5 + 3 * (start + n)
                    buf[o:o + 3] = bytes(color)
                dev.write(bytes(buf))


class Razer:
    """Razer Chroma devices with the 'extended matrix' protocol."""
    VID = 0x1532
    # pid: (name, interface, usage page, usage, has breathing)
    MODELS = {
        0x0099: ("Razer Basilisk V3", 3, 0x0C, 0x01, False),
        0x0F1D: ("Razer Mouse Bungee V3 Chroma", 0, 0x01, 0x02, True),
        # shortcut: from OpenRGB's Razer table (5x15 matrix), not yet tried on a real Huntsman Mini.
        0x0257: ("Razer Huntsman Mini", 0, 0x01, 0x06, True),
    }
    TRANSACTION = 0x1F

    def __init__(self, info, pid):
        self.info = info
        self.name, _, _, _, self.breathing = self.MODELS[pid]

    @classmethod
    def find(cls):
        out = []
        for pid, (_n, iface, up, usage, _b) in cls.MODELS.items():
            infos = [i for i in enumerate_hid(cls.VID, pid) if i.feat_len >= 91]
            best = [i for i in infos if i.interface == iface and i.usage_page == up and i.usage == usage]
            best = best or infos
            if best:
                out.append(cls(best[0], pid))
        return out

    def _report(self, cls_, cmd, size, args=b""):
        buf = bytearray(91)
        buf[2], buf[6], buf[7], buf[8] = self.TRANSACTION, size, cls_, cmd
        buf[9:9 + len(args)] = args
        crc = 0
        for b in buf[3:89]:
            crc ^= b
        buf[89] = crc
        return bytes(buf)

    def _send(self, dev, cls_, cmd, size, args=b""):
        time.sleep(0.002)
        if not dev.set_feature(self._report(cls_, cmd, size, args)):
            raise OSError(f"{self.name}: device refused command 0x{cls_:02X}/0x{cmd:02X}")
        time.sleep(0.005)
        return dev.get_feature(0)

    @staticmethod
    def _status(reply):
        # 0x02 = OK, 0x03 = failed, 0x04 = timeout, 0x05 = not supported
        return reply[1] if len(reply) > 1 else None

    def connect(self, dev):
        reply = self._send(dev, 0x00, 0x81, 0x02)  # read firmware version
        status = self._status(reply)
        fw = f"{reply[9]}.{reply[10]}" if status == 0x02 else "?"
        return f"firmware {fw} (status 0x{status or 0:02X})"

    def apply(self, effect, rgb, brightness):
        r, g, b = rgb
        if effect == "Breathing" and not self.breathing:
            effect = "Static"  # the Basilisk V3 has no hardware breathing
        args = {
            "Static": (0x09, bytes([0, 0, 0x01, 0, 0, 0x01, r, g, b])),
            "Breathing": (0x09, bytes([0, 0, 0x02, 0x01, 0, 0x01, r, g, b])),
            "Spectrum cycle": (0x06, bytes([0, 0, 0x03])),
            "Rainbow wave": (0x06, bytes([0, 0, 0x04, 0x01, 0x28])),
            "Off": (0x06, bytes([0, 0, 0x00])),
        }[effect]
        with HidDevice(self.info) as dev:
            # Synapse leaves devices in "driver mode" (and sometimes at brightness 0),
            # where they ignore everything but Synapse. Normal mode lasts until replug.
            self._send(dev, 0x00, 0x04, 0x02, bytes([0x00, 0x00]))
            self._send(dev, 0x0F, 0x04, 0x03, bytes([0, 0, int(brightness * 255 / 100)]))
            status = self._status(self._send(dev, 0x0F, 0x02, *args))
        if status not in (0x02, None):
            raise OSError(f"{self.name}: status 0x{status:02X}")


class QuadCast:
    """HyperX QuadCast S: two zones (top/bottom). It has no built-in effects, so
    every effect is drawn by Mochi RGB and the colors must be re-sent often."""
    PIDS = [(0x03F0, p) for p in (0x028C, 0x0294, 0x0F8B, 0x068C, 0x048C, 0x0D8B)] + [(0x0951, 0x171F)]
    streaming = True

    def __init__(self, info):
        self.info = info
        self.name = "HyperX QuadCast S"
        self.dev = None

    @classmethod
    def find(cls):
        for vid, pid in cls.PIDS:
            infos = [i for i in enumerate_hid(vid, pid) if i.interface == 0 and i.feat_len >= 65]
            if infos:
                return [cls(infos[0])]
        return []

    def connect(self, dev):
        return "ready"

    def frame(self, top, bottom=None):
        bottom = bottom or top
        if not self.dev:
            self.dev = HidDevice(self.info)
        reg = bytearray(65)
        reg[1], reg[2], reg[8], reg[9] = 0x04, 0xF2, 0x00, 0x01  # "apply" register, never 0x53 (save)
        col = bytearray(65)
        col[1], col[2:5], col[5], col[6:9] = 0x81, bytes(top), 0x81, bytes(bottom)
        if not (self.dev.set_feature(reg) and self.dev.set_feature(col)):
            self.close()
            raise OSError("QuadCast refused the colors")

    def close(self):
        if self.dev:
            self.dev.close()
            self.dev = None

    def apply(self, effect, rgb, brightness):
        self.frame(scale(rgb, brightness) if effect != "Off" else (0, 0, 0))


class Arctis5:
    """SteelSeries Arctis 5: left and right earcup."""
    VID = 0x1038
    PIDS = (0x12AA, 0x1250)
    REPORT_SIZE = 37  # logical size of report 0x06, before Windows HID pads to the collection's length
    RETRY_DELAYS = (0, 0.035, 0.10)

    def __init__(self, info):
        self.info = info
        self.name = "SteelSeries Arctis 5"
        self.dev = None

    @classmethod
    def _ports(cls, pid):
        info = [i for i in enumerate_hid(cls.VID, pid)
                if i.pid == pid and i.interface == 5 and i.out_len >= cls.REPORT_SIZE]
        # Prefer the Consumer Control collection seen on the 12AA revision.
        preferred = [i for i in info if (i.usage_page, i.usage) == (0x0C, 1)]
        return preferred or info

    @classmethod
    def find(cls):
        for pid in cls.PIDS:
            infos = cls._ports(pid)
            if infos:
                return [cls(infos[0])]
        return []

    def close(self):
        if self.dev:
            self.dev.close()
            self.dev = None

    def reopen(self):
        """Unplugged and plugged back (maybe into another port): find the headset's interface again."""
        self.close()
        matches = self._ports(self.info.pid)
        same = next((i for i in matches if i.path.casefold() == self.info.path.casefold()), None)
        if same is None and len(matches) == 1:
            same = matches[0]
        if same is None:
            raise OSError("SteelSeries Arctis 5: not connected")
        self.info = same

    def connect(self, dev):
        return "ready"

    def _zone(self, dev, zone, rgb):
        """One earcup's color (zone 0 left, 1 right): the six-packet sequence of OpenRGB's Arctis 5
        driver (SteelSeriesArctis5Controller::SetColor). The headset keeps its old color unless the
        whole sequence arrives: two set-up packets, the color, the zone, zone select, then apply.
        Each packet is padded to the interface's 39-byte output report (Windows rejects shorter ones)."""
        r, g, b = (int(v) for v in rgb)
        reports = (
            (0x06, 0x81, 0x43, 0x01, 0x22),
            (0x06, 0x81, 0x43, 0x01, 0x23),
            (0x06, 0x8A, 0x42, 0x00, 0x20, 0x41, 0x00, r, g, b, 0xFF, 0x32, 0xC8, 0xC8),
            (0x06, 0x8A, 0x42, 0x00, 0x20, 0x41, 0x08, zone, 0x01),
            (0x06, 0x8A, 0x42, 0x00, 0x20, 0x60, zone),
            (0x06, 0x8A, 0x42, 0x00, 0x20, 0x05),
        )
        for i, pkt in enumerate(reports, 1):
            if not dev.write(bytes(pkt).ljust(self.info.out_len, b"\0")):
                raise OSError(f"Arctis 5 write failed at report {i}/{len(reports)} ({self.zones[zone]})")

    zones = {0: "Left earcup", 1: "Right earcup"}

    def apply(self, effect, rgb, brightness):
        for zone in (0, 1):
            self.apply_zone(zone, effect, rgb, brightness)

    def apply_zone(self, zone, effect, rgb, brightness):
        color = scale(rgb, brightness) if effect != "Off" else (0, 0, 0)
        for delay in self.RETRY_DELAYS:
            try:
                if delay:
                    time.sleep(delay)
                    self.reopen()
                if not self.dev:
                    self.dev = HidDevice(self.info)
                self._zone(self.dev, zone, color)
                return
            except OSError as exc:
                # A partial transaction cannot be resumed mid-sequence.
                self.close()
                error = exc
        raise error


class CorsairLightingNode:
    """Corsair's RGB hubs for its LL / QL / SP RGB fans and LED strips: Lighting Node Pro, Lighting Node Core,
    Commander Pro and the Obsidian 1000D's built-in hub. All speak the same lighting protocol (the one OpenRGB's
    CorsairLightingNodeController and liquidctl use): per channel, the red, green and blue values of up to 50
    LEDs per packet, then 'commit'. Only lighting commands are ever sent: fan speeds are never touched.
    shortcut: written from the protocol, not yet tried on a real hub (none on the build PC)."""
    VID = 0x1B1C
    MODELS = {0x0C0B: ("Corsair Lighting Node Pro", 2), 0x0C1A: ("Corsair Lighting Node Core", 1),
              0x0C10: ("Corsair Commander Pro", 2), 0x1D00: ("Corsair Obsidian 1000D", 2)}
    # The hub can't tell how many fans are plugged in (iCUE asks you): 64 lights covers four LL fans per channel.
    PER_CHANNEL = 64
    SOFTWARE, DIRECT, COMMIT, PORT_STATE = 0x02, 0x32, 0x33, 0x38

    def __init__(self, info):
        self.info = info
        self.name, self.channels = self.MODELS[info.pid]

    @classmethod
    def find(cls):
        out = []
        for pid in cls.MODELS:
            infos = [i for i in enumerate_hid(cls.VID, pid) if i.out_len >= 64]
            if infos:
                out.append(cls(infos[0]))
        return out

    def _send(self, dev, *data):
        if not dev.write(bytes((0x00,) + data)):              # report id 0, then the 64-byte packet
            raise OSError(f"{self.name}: write failed (not connected)")
        dev.read(50)                                           # every packet is answered; stay in step

    def set_channel(self, dev, channel, colors):
        self._send(dev, self.PORT_STATE, channel, self.SOFTWARE)   # this channel's lights follow the PC
        for plane in (0, 1, 2):                                    # red, green, blue
            for start in range(0, len(colors), 50):
                chunk = colors[start:start + 50]
                self._send(dev, self.DIRECT, channel, start, len(chunk), plane, *(int(c[plane]) for c in chunk))

    def commit(self, dev):
        self._send(dev, self.COMMIT, 0xFF)


class Nollie8:
    """Nollie 8-channel ARGB fan / strip controller (OpenRGB's NollieController): per channel, 21 LEDs per
    65-byte packet in green-red-blue order, packet number = part + channel * 6, then 0xFF latches the frame.
    It has no effects or memory of its own in this mode, so nothing is ever saved to the controller.
    shortcut: written from the protocol, not yet tried on a real Nollie8 (none on the build PC)."""
    # (vendor, product): (name, HID interface or None for any)
    MODELS = {(0x16D5, 0x2A08): ("Nollie8", 2), (0x16D5, 0x1F01): ("Nollie8", None),
              (0x16D2, 0x1F01): ("Nollie8", None), (0x16D5, 0x2C08): ("Prism 8", 2),
              (0x3A59, 0x92A8): ("Nollie8 Plus", 2)}
    channels = 8
    # The controller can't tell how many lights are plugged in (up to 126 a channel); 63 covers three
    # typical fans and keeps a frame to 25 small packets.
    PER_CHANNEL = 63
    fps = 15

    def __init__(self, info, name):
        self.info, self.name = info, name

    @classmethod
    def find(cls):
        out = []
        for (vid, pid), (name, iface) in cls.MODELS.items():
            infos = [i for i in enumerate_hid(vid, pid) if i.out_len >= 65 and iface in (None, i.interface)]
            if infos:
                out.append(cls(infos[0], name))
        return out

    def set_channel(self, dev, channel, colors):
        for part in range(0, len(colors), 21):
            buf = bytearray(65)
            buf[1] = part // 21 + channel * 6
            for i, (r, g, b) in enumerate(colors[part:part + 21]):
                buf[2 + 3 * i:5 + 3 * i] = bytes((int(g), int(r), int(b)))
            if not dev.write(bytes(buf)):
                raise OSError(f"{self.name}: write failed (not connected)")

    def commit(self, dev):
        if not dev.write(bytes([0x00, 0xFF])):
            raise OSError(f"{self.name}: write failed (not connected)")


def find_all():
    found = []
    for driver in (AsusAura, Razer, QuadCast, Arctis5, CorsairLightingNode, Nollie8):
        try:
            found.extend(driver.find())
        except OSError:
            pass
    return found
