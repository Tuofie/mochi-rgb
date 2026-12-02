"""PNY RTX 40-series GPU: lights (the way PNY VelocityX does it) and fans (NVIDIA NVML).

Lights - PNY's own signed NVpower_wrapper.dll, as called by VelocityX:
    Nvpower_Initialize()
    Nvpower_GetPhysicalGPUs(&count)
    Nvpower_I2CWriteEx_many(gpu_index, speed_khz, address, register, data, length)
    Nvpower_I2CReadEx_many (gpu_index, speed_khz, address, register, data, length)
  The light controller sits at I2C address 0x60 (VelocityX layout "4090", used for the
  4070 Ti / 4080 / 4090 boards):
    register 0x02  write effect  {mode, brightness, speed, direction, R, G, B}
                   write one LED {9, 255, led_id, 0, R, G, B}      (led_id 0..2)
    register 0x82  read effect,  register 0x83  read static color  (write 7 zeros first)
  Modes: Off 0, Breath 2, Cycle 3, Wave 4, Flash 5, Static 6.

Fans - nvml.dll from the NVIDIA driver (signed): speed per fan, and back to automatic.
"""
import ctypes
import os
import threading

HERE = os.path.dirname(os.path.abspath(__file__))
ADDR, REG_EFFECT, REG_READ_MODE, REG_READ_STATIC = 0x60, 0x02, 0x82, 0x83
LEDS = 3
MODES = {"Off": 0, "Breath": 2, "Cycle": 3, "Wave": 4, "Flash": 5, "Static": 6}
# Speed byte ranges VelocityX allows per mode (bigger = faster).
SPEED_RANGE = {"Breath": (230, 255), "Cycle": (77, 255), "Wave": (64, 255), "Flash": (178, 255)}
_lock = threading.Lock()


_cards = None


def cards():
    """[(name, PNP id)] of the graphics cards Windows reports (read once)."""
    global _cards
    if _cards is None:
        import json
        import subprocess
        ps = "Get-CimInstance Win32_VideoController | Select-Object Name,PNPDeviceID | ConvertTo-Json -Compress"
        try:
            out = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True,
                                 creationflags=0x08000000, timeout=30).stdout
            items = json.loads(out or "[]")
            items = items if isinstance(items, list) else [items]
        except (OSError, ValueError, subprocess.SubprocessError):
            items = []
        _cards = [((i.get("Name") or "").strip(), (i.get("PNPDeviceID") or "").upper()) for i in items]
    return _cards


def pny_card():
    """The name of a PNY RTX 4070 Ti / 4080 / 4090 (the boards with this light controller), or None.
    The light chip is reached over the card's I2C bus; on any other card a different chip could sit
    at that address, so nothing is ever sent unless the card's maker (PCI subsystem) is PNY."""
    import re
    for name, pnp in cards():
        sub = pnp.split("SUBSYS_")[1][4:8] if "SUBSYS_" in pnp else ""
        if "VEN_10DE" in pnp and sub == "196E" and re.search(r"RTX 40(70 Ti|80|90)", name, re.I):
            return name
    return None


def _bundled(exe, wanted):
    """One file out of a .NET single-file app (VelocityX.exe), read only, or None."""
    import struct
    import zlib
    # The marker every .NET single-file host carries (dotnet/runtime: bundle_marker_t::signature);
    # the 8 bytes before it hold where the bundle's table of files starts.
    sig = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
    with open(exe, "rb") as f:
        data = f.read()
    at = data.find(sig)
    if at < 8:
        return None
    pos = struct.unpack_from("<q", data, at - 8)[0]
    if pos <= 0:
        return None

    def text(p):
        n, shift = 0, 0
        while True:
            b = data[p]
            p += 1
            n |= (b & 0x7F) << shift
            shift += 7
            if b < 0x80:
                return data[p:p + n].decode("utf-8"), p + n
    major, _minor, count = struct.unpack_from("<IIi", data, pos)
    _bid, p = text(pos + 12)
    if major >= 2:
        p += 8 * 4 + 8                                       # deps.json / runtimeconfig.json spans, flags
    for _ in range(count):
        off, size = struct.unpack_from("<qq", data, p)
        p += 16
        packed = 0
        if major >= 6:
            packed = struct.unpack_from("<q", data, p)[0]
            p += 8
        p += 1                                               # file type
        path, p = text(p)
        if path.replace("\\", "/").split("/")[-1].lower() == wanted.lower():
            raw = data[off:off + (packed or size)]
            return zlib.decompress(raw, -15) if packed else raw
    return None


def dll_path():
    """PNY's own signed NVpower_wrapper.dll: next to Mochi RGB (this PC), or taken once from the PNY
    VelocityX installed on this PC (it lives inside VelocityX.exe). It is never shipped with Mochi RGB."""
    local = os.path.join(HERE, "vendor", "NVpower_wrapper.dll")
    cached = os.path.join(HERE, "data", "vendor_cache", "NVpower_wrapper.dll")
    for p in (local, cached):
        if os.path.exists(p):
            return p
    import glob     # VelocityX unpacks its files here each time it runs
    unpacked = glob.glob(os.path.join(os.environ.get("TEMP", ""), ".net", "VelocityX", "*", "NVpower_wrapper.dll"))
    for root in (os.environ.get("ProgramFiles", r"C:\Program Files"), os.environ.get("ProgramFiles(x86)", "")):
        exe = os.path.join(root, "PNY", "VelocityX", "VelocityX.exe")
        if root and os.path.exists(exe):
            try:
                dll = _bundled(exe, "NVpower_wrapper.dll")
            except (OSError, ValueError, IndexError, MemoryError):
                dll = None
            if not dll and unpacked:
                with open(unpacked[0], "rb") as f:
                    dll = f.read()
            if dll:
                os.makedirs(os.path.dirname(cached), exist_ok=True)
                with open(cached, "wb") as f:
                    f.write(dll)
                return cached
    raise OSError("PNY GPU lights need PNY VelocityX installed (Mochi RGB uses its light driver)")


class PnyGpu:
    name = "PNY RTX 4070 Ti"

    def __init__(self, index=0, card=None):
        self.w = ctypes.CDLL(dll_path())
        if card:
            self.name = "PNY " + card.replace("NVIDIA ", "").replace("GeForce ", "").strip()
        if self.w.Nvpower_Initialize() != 0:
            raise OSError("PNY GPU library did not start")
        n = ctypes.c_int()
        if self.w.Nvpower_GetPhysicalGPUs(ctypes.byref(n)) != 0 or n.value <= index:
            raise OSError("no NVIDIA GPU found")
        self.index = index
        self.read_effect()   # proves the light controller answers

    @classmethod
    def find(cls):
        card = pny_card()
        if not card:                     # not a PNY RTX 40 board: never touch the card's I2C bus
            return []
        try:
            return [cls(card=card)]
        except OSError:
            return []

    def _write(self, reg, data, speed=100):
        buf = (ctypes.c_ubyte * len(data))(*[max(0, min(255, int(v))) for v in data])
        with _lock:
            rc = self.w.Nvpower_I2CWriteEx_many(self.index, speed, ADDR, reg, buf, len(data))
        if rc != 0:
            raise OSError(f"GPU light write failed ({rc})")

    def _read(self, reg, n=7):
        self._write(reg, [0] * n)
        buf = (ctypes.c_ubyte * n)()
        with _lock:
            rc = self.w.Nvpower_I2CReadEx_many(self.index, 100, ADDR, reg, buf, n)
        if rc != 0:
            raise OSError(f"GPU light read failed ({rc})")
        return bytes(buf)

    def read_effect(self):
        r = self._read(REG_READ_MODE)
        mode = next((k for k, v in MODES.items() if v == r[1]), f"0x{r[1]:02X}")
        return {"mode": mode, "brightness": r[2], "speed": r[3], "direction": r[4]}

    def read_static(self):
        r = self._read(REG_READ_STATIC)
        return (r[2], r[3], r[4])

    def set_effect(self, mode, color=(255, 255, 255), brightness=255, speed=None, direction=0):
        if speed is None:
            lo, hi = SPEED_RANGE.get(mode, (0, 0))
            speed = (lo + hi) // 2
        self._write(REG_EFFECT, [MODES[mode], brightness, speed, direction, *color])

    def set_led(self, led, color, brightness=255, mode="Static"):
        """One LED the way VelocityX's firmware-lighting page does it (400 kHz):
        {mode, brightness, led, 0, R, G, B}. This is what the card actually shows; the
        whole-card command above only changes a stored setting on this board.
        mode: Static, Breath, Cycle, Wave or Flash (VelocityX's own effects)."""
        code = {"Breath": 2, "Cycle": 3, "Wave": 4, "Flash": 5}.get(mode, MODES["Static"])
        self._write(REG_EFFECT, [code, brightness, led, 0, *color], speed=400)

    def set_leds_old(self, colors):
        for i, c in enumerate(colors[:LEDS]):
            self.set_led(i, c)


class GpuFans:
    """NVIDIA NVML fan control. Setting speeds needs administrator rights."""

    def __init__(self, index=0):
        self.n = ctypes.WinDLL(os.path.join(os.environ["SystemRoot"], "System32", "nvml.dll"))
        if self.n.nvmlInit_v2() != 0:
            raise OSError("NVIDIA NVML did not start")
        self.h = ctypes.c_void_p()
        if self.n.nvmlDeviceGetHandleByIndex_v2(index, ctypes.byref(self.h)) != 0:
            raise OSError("no NVIDIA GPU")
        c = ctypes.c_uint()
        self.n.nvmlDeviceGetNumFans(self.h, ctypes.byref(c))
        self.count = c.value
        lo, hi = ctypes.c_uint(), ctypes.c_uint()
        if self.n.nvmlDeviceGetMinMaxFanSpeed(self.h, ctypes.byref(lo), ctypes.byref(hi)) == 0:
            self.min, self.max = lo.value, hi.value
        else:
            self.min, self.max = 30, 100
        self.manual = False

    def temperature(self):
        t = ctypes.c_uint()
        return t.value if self.n.nvmlDeviceGetTemperature(self.h, 0, ctypes.byref(t)) == 0 else None

    def load(self):
        """How busy the GPU is, 0..100 % (NVML utilization: gpu, memory)."""
        u = (ctypes.c_uint * 2)()
        return u[0] if self.n.nvmlDeviceGetUtilizationRates(self.h, u) == 0 else None

    def clock(self):
        """Graphics clock right now, MHz."""
        c = ctypes.c_uint()
        return c.value if self.n.nvmlDeviceGetClockInfo(self.h, 0, ctypes.byref(c)) == 0 else None

    def status(self):
        out = []
        for i in range(self.count):
            s = ctypes.c_uint()
            self.n.nvmlDeviceGetFanSpeed_v2(self.h, i, ctypes.byref(s))
            out.append(s.value)
        return out

    def set_speed(self, pct):
        pct = max(self.min, min(self.max, int(pct)))
        for i in range(self.count):
            rc = self.n.nvmlDeviceSetFanSpeed_v2(self.h, i, pct)
            if rc != 0:
                raise OSError(f"GPU fan speed refused (NVML {rc}; needs administrator)")
        self.manual = True

    def auto(self):
        for i in range(self.count):
            self.n.nvmlDeviceSetDefaultFanSpeed_v2(self.h, i)
        self.manual = False
