"""NZXT RGB & Fan Controller (1E71:2011): 3 fan ports and RGB channels.

Fans follow liquidctl's SmartDevice2 driver; lights follow OpenRGB's Hue 2
'legacy' direct mode. NZXT CAM must be closed (it holds the device).
"""
import time

from hid_win import HidDevice, enumerate_hid

VID, PID = 0x1E71, 0x2011
FAN_COUNT = 3


class FanController:
    name = "NZXT RGB & Fan Controller"

    def __init__(self, info):
        self.info = info
        self.dev = None

    @classmethod
    def find(cls):
        infos = [i for i in enumerate_hid(VID, PID) if i.out_len >= 64]
        return [cls(info) for info in infos]

    def open(self):
        if not self.dev:
            self.dev = HidDevice(self.info)
            try:
                self._write([0x60, 0x02, 0x01, 0xE8, 0x01, 0x01, 0xE8, 0x01])
                self._write([0x60, 0x03])
            except OSError:
                self.close()
                raise
        return self

    def reopen(self):
        self.close()
        matches = self.find()
        known = next((d for d in matches if d.info.path.casefold() == self.info.path.casefold()), None)
        if known is None and len(matches) == 1:
            known = matches[0]
        if known is None:
            raise OSError("Previously used NZXT fan controller is unavailable")
        self.info = known.info
        return self.open()

    def close(self):
        if self.dev:
            self.dev.close()
            self.dev = None

    def _write(self, data):
        if not self.dev:
            raise OSError("Fan controller is disconnected")
        if not self.dev.write(bytes(data)):
            raise OSError(f"Fan controller write failed for {bytes(data[:2]).hex()}")

    def _ask(self, cmd, reply, timeout_ms=300, attempts=20):
        self._write(cmd)
        for _ in range(attempts):
            r = self.dev.read(timeout_ms)
            if r[:2] == bytes(reply):
                return r
        raise OSError(f"fan controller: no reply to {bytes(cmd[:2]).hex()}")

    def status(self, timeout_ms=300):
        if not self.dev:
            return []
        for _ in range(20):
            r = self.dev.read(timeout_ms)
            if not r and timeout_ms <= 2:
                break                       # worker checks for queued telemetry without pausing RGB
            if len(r) >= 43 and r[:2] == b"\x67\x02":
                return [{"rpm": r[24 + 2 * i] | r[25 + 2 * i] << 8, "duty": r[40 + i],
                         "mode": ("none", "DC", "PWM")[r[16 + i]] if r[16 + i] < 3 else "?"}
                        for i in range(FAN_COUNT)]
        return []

    def set_duty(self, fan, duty):
        """fan 0-2, duty 0-100 %."""
        buf = bytearray(64)
        buf[0], buf[1], buf[2] = 0x62, 0x01, 1 << fan
        buf[3 + fan] = max(0, min(100, int(duty)))
        if self.dev:
            self.dev.write(bytes(buf))

    def accessories(self, timeout_ms=300, attempts=20):
        r = self._ask([0x20, 0x03], [0x21, 0x03], timeout_ms, attempts)
        if len(r) < 51:
            raise OSError("Truncated accessory report from NZXT fan controller")
        return {ch: [a for a in r[0x0F + 6 * ch: 0x0F + 6 * ch + 6] if a] for ch in range(6)}

    def channel_effect(self, ch, effect, colors, speed=1.0):
        """Let the controller run one of NZXT's own effects on a channel (smooth, like CAM)."""
        from kraken import hue2_effect_packet
        self._write(hue2_effect_packet(ch, effect, colors, speed))
        time.sleep(0.01)

    def channel_direct(self, ch, colors, count):
        if not 0 <= ch < 6 or not 1 <= count <= 40 or not colors:
            raise ValueError("Invalid NZXT RGB channel or pixel count")
        grb = b"".join(bytes((g, r, b)) for r, g, b in (colors[i % len(colors)] for i in range(count)))
        for group, chunk in enumerate((grb[:60], grb[60:120])):
            if chunk:
                self._write(bytes([0x22, 0x10 | group, 1 << ch, 0x00]) + chunk)
        self._write(bytes([0x22, 0xA0, 1 << ch, 0x00, 0x01, 0x00, 0x00, 0x28, 0x00, 0x00, 0x80,
                           0x00, 0x32, 0x00, 0x00, 0x01]))
