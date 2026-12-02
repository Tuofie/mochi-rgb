"""NZXT Kraken Elite V2 (1E71:3012): status, pump/fan curves and the LCD.

Protocol follows liquidctl's open-source kraken3.py driver. HID commands go
through hid_win; images go over the device's bulk endpoint through Windows'
built-in WinUSB driver (winusb.dll). NZXT CAM must be closed: it keeps the
device to itself while it runs.
"""
import ctypes
import struct
import threading
import time
import winreg
from ctypes import wintypes

import hid_win
from hid_win import GUID, SP_DEVICE_INTERFACE_DATA, HidDevice, enumerate_hid

VID, PID = 0x1E71, 0x3012
LCD_SIZE = 640
LCD_MEMORY_KB = 24320
BULK_EP = 0x02
BULK_MAGIC = bytes([0x12, 0xFA, 0x01, 0xE8, 0xAB, 0xCD, 0xEF, 0x98, 0x76, 0x54, 0x32, 0x10])
PUMP, FAN = [0x01, 0x01, 0x00], [0x02, 0x01, 0x01]

# Balanced curves by liquid temperature (°C -> duty %). The firmware forces the
# pump to 100% at 60 °C on its own regardless of what we send.
PUMP_CURVE = [(20, 50), (30, 60), (35, 70), (40, 85), (45, 100)]
FAN_CURVE = [(20, 25), (30, 35), (35, 50), (40, 70), (45, 90), (50, 100)]

winusb = ctypes.WinDLL("winusb", use_last_error=True)
winusb.WinUsb_Initialize.argtypes = [wintypes.HANDLE, ctypes.POINTER(ctypes.c_void_p)]
winusb.WinUsb_Initialize.restype = wintypes.BOOL
winusb.WinUsb_Free.argtypes = [ctypes.c_void_p]
winusb.WinUsb_SetPipePolicy.argtypes = [ctypes.c_void_p, ctypes.c_ubyte, wintypes.ULONG,
                                        wintypes.ULONG, ctypes.c_void_p]
winusb.WinUsb_SetPipePolicy.restype = wintypes.BOOL
winusb.WinUsb_WritePipe.argtypes = [ctypes.c_void_p, ctypes.c_ubyte, ctypes.c_void_p, wintypes.ULONG,
                                    ctypes.POINTER(wintypes.ULONG), ctypes.c_void_p]
winusb.WinUsb_WritePipe.restype = wintypes.BOOL
winusb.WinUsb_GetOverlappedResult.argtypes = [ctypes.c_void_p, ctypes.c_void_p,
                                              ctypes.POINTER(wintypes.ULONG), wintypes.BOOL]
winusb.WinUsb_GetOverlappedResult.restype = wintypes.BOOL
ERROR_IO_PENDING = 997
CHUNK = 64 * 1024
ole32 = ctypes.WinDLL("ole32")
ole32.CLSIDFromString.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(GUID)]


def _winusb_path():
    """Device path of the Kraken's WinUSB interface (MI_00)."""
    base = rf"SYSTEM\CurrentControlSet\Enum\USB\VID_{VID:04X}&PID_{PID:04X}&MI_00"
    guids = []
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, base) as k:
        for i in range(winreg.QueryInfoKey(k)[0]):
            inst = winreg.EnumKey(k, i)
            try:
                with winreg.OpenKey(k, inst + r"\Device Parameters") as p:
                    for name in ("DeviceInterfaceGUIDs", "DeviceInterfaceGUID"):
                        try:
                            v, _ = winreg.QueryValueEx(p, name)
                            guids += v if isinstance(v, list) else [v]
                        except OSError:
                            pass
            except OSError:
                pass
    sa = hid_win.setupapi
    for g in guids:
        guid = GUID()
        ole32.CLSIDFromString(g, ctypes.byref(guid))
        devs = sa.SetupDiGetClassDevsW(ctypes.byref(guid), None, None,
                                       hid_win.DIGCF_PRESENT | hid_win.DIGCF_DEVICEINTERFACE)
        try:
            data = SP_DEVICE_INTERFACE_DATA()
            data.cbSize = ctypes.sizeof(data)
            i = 0
            while sa.SetupDiEnumDeviceInterfaces(devs, None, ctypes.byref(guid), i, ctypes.byref(data)):
                i += 1
                need = wintypes.DWORD()
                sa.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(data), None, 0, ctypes.byref(need), None)
                buf = ctypes.create_string_buffer(need.value)
                ctypes.c_uint32.from_buffer(buf).value = 8
                if sa.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(data), buf, need, None, None):
                    path = ctypes.wstring_at(ctypes.addressof(buf) + 4)
                    if f"vid_{VID:04x}&pid_{PID:04x}" in path.lower():
                        return path
        finally:
            sa.SetupDiDestroyDeviceInfoList(devs)
    raise OSError("Kraken WinUSB interface not found")


class Bulk:
    def __init__(self):
        path = _winusb_path()
        self.file = hid_win._open(path, hid_win.GENERIC_READ | hid_win.GENERIC_WRITE,
                                  hid_win.FILE_FLAG_OVERLAPPED)
        if not self.file:
            raise OSError(f"Kraken screen is busy (error {ctypes.get_last_error()}); is NZXT CAM still running?")
        self.usb = ctypes.c_void_p()
        if not winusb.WinUsb_Initialize(self.file, ctypes.byref(self.usb)):
            hid_win.kernel32.CloseHandle(self.file)
            raise OSError(f"WinUSB init failed (error {ctypes.get_last_error()})")
        timeout = wintypes.ULONG(5000)
        winusb.WinUsb_SetPipePolicy(self.usb, BULK_EP, 0x03, 4, ctypes.byref(timeout))  # PIPE_TRANSFER_TIMEOUT

    def write(self, data):
        buf = ctypes.create_string_buffer(bytes(data), len(data))
        done = wintypes.ULONG()
        if not winusb.WinUsb_WritePipe(self.usb, BULK_EP, buf, len(data), ctypes.byref(done), None):
            raise OSError(f"bulk write failed (error {ctypes.get_last_error()})")
        return done.value

    def write_async(self, data):
        """Queue data as many 64 KB transfers at once (no gaps between them); finish with wait()."""
        self.pending = []
        data = bytes(data)
        for off in range(0, len(data), CHUNK):
            part = data[off:off + CHUNK]
            buf = ctypes.create_string_buffer(part, len(part))
            ov = hid_win.OVERLAPPED()
            ov.hEvent = hid_win.kernel32.CreateEventW(None, True, False, None)
            ok = winusb.WinUsb_WritePipe(self.usb, BULK_EP, buf, len(part), None, ctypes.byref(ov))
            if not ok and ctypes.get_last_error() != ERROR_IO_PENDING:
                err = ctypes.get_last_error()
                self.wait()
                raise OSError(f"bulk write failed (error {err})")
            self.pending.append((buf, ov))

    def wait(self):
        failed = False
        for buf, ov in getattr(self, "pending", []):
            done = wintypes.ULONG()
            if not winusb.WinUsb_GetOverlappedResult(self.usb, ctypes.byref(ov), ctypes.byref(done), True):
                failed = True
            hid_win.kernel32.CloseHandle(ov.hEvent)
        self.pending = []
        if failed:
            raise OSError("bulk write failed")

    def close(self):
        try:
            self.wait()
        except OSError:
            pass
        winusb.WinUsb_Free(self.usb)
        hid_win.kernel32.CloseHandle(self.file)


_PALETTE_INTERVALS = (350, 300, 250, 150, 80)
_PULSE_INTERVALS = (25, 20, 15, 7, 4)
_FIXED_INTERVAL = (50,) * 5
# 1E71:3012 uses the 64-byte Hue 2 2023 protocol, not the 512-byte 2024 Plus protocol.
# Use OpenRGB's SendEffect2023 encodings and liquidctl's color counts for 2023 modes.
# Values: mode, five timer intervals, modifier, palette size.
HUE2_EFFECTS = {
    "Fixed": (0x00, _FIXED_INTERVAL, 0x00, 1),          # one steady colour: how Mochi's own looks reach the ring
    "Fading": (0x01, (80, 60, 40, 20, 10), 0x08, 2),
    "Spectrum cycle": (0x02, _PALETTE_INTERVALS, 0x00, 0),
    "Marquee": (0x03, _FIXED_INTERVAL, 0x00, 1),
    "Covering marquee": (0x04, _FIXED_INTERVAL, 0x00, 2),
    "Alternating": (0x05, (1600, 1300, 1000, 800, 600), 0x00, 2),
    "Pulse": (0x06, _PULSE_INTERVALS, 0x08, 1),
    "Breathing": (0x07, (40, 30, 20, 10, 4), 0x08, 1),
    "Candle": (0x08, _FIXED_INTERVAL, 0x00, 1),
    "Starlight": (0x09, _PULSE_INTERVALS, 0x00, 1),
    "Rainbow wave": (0x0B, _PALETTE_INTERVALS, 0x00, 0),
    "Super rainbow": (0x0C, _PALETTE_INTERVALS, 0x00, 0),
    "Rainbow pulse": (0x0D, _PALETTE_INTERVALS, 0x00, 0),
}


RING_STEADY = "Fixed"      # the chip effect that shows one steady colour on the ring


def hue2_palette(effect, c1, c2):
    return (c1, c2)[:HUE2_EFFECTS[effect][3]]


def hue2_effect_packet(ch, effect, colors, speed=1.0):
    """Build one Hue 2 2023 native effect report for the Kraken ring."""
    mode, intervals, modifier, color_count = HUE2_EFFECTS[effect]
    tempo = max(.25, min(3, float(speed)))
    tempos = (.25, .5, 1, 2, 3)
    for low, high, slow, fast in zip(tempos, tempos[1:], intervals, intervals[1:]):
        if tempo <= high:
            hw_speed = round(slow + (fast - slow) * ((tempo - low) / (high - low)))
            break
    colors = list(colors)[:color_count]
    if len(colors) != color_count:
        raise ValueError(f"{effect} needs {color_count} colors")
    buf = bytearray(64)
    buf[0:7] = bytes([0x2A, 0x04, 1 << ch, 1 << ch, mode, hw_speed & 0xFF, hw_speed >> 8])
    for i, (r, g, b) in enumerate(colors):
        buf[7 + 3 * i: 10 + 3 * i] = bytes((g, r, b))
    buf[0x37], buf[0x38], buf[0x39], buf[0x3A], buf[0x3B] = 0x00, len(colors), modifier, 0x08, 0x03
    return bytes(buf)


def _curve(points, lo, hi):
    """40 duty values, one per °C from 20 to 59, linearly interpolated."""
    out = []
    for t in range(20, 60):
        if t <= points[0][0]:
            d = points[0][1]
        elif t >= points[-1][0]:
            d = points[-1][1]
        else:
            for (t0, d0), (t1, d1) in zip(points, points[1:]):
                if t0 <= t <= t1:
                    d = d0 + (d1 - d0) * (t - t0) / (t1 - t0)
                    break
        out.append(max(lo, min(hi, round(d))))
    return out


class Kraken:
    name = "NZXT Kraken Elite V2"

    def __init__(self, info):
        self.info = info
        self.dev = None
        self.brightness, self.orientation = 100, 0

    @classmethod
    def find(cls):
        infos = [i for i in enumerate_hid(VID, PID) if i.usage_page == 0xFF00 and i.out_len >= 64]
        return [cls(infos[0])] if infos else []

    # -- HID plumbing -------------------------------------------------------
    def open(self):
        if not self.dev:
            self.dev = HidDevice(self.info)
            if not self.dev.write(b"\x10\x01"):
                self.dev.close()
                self.dev = None
                raise OSError("Kraken is busy; NZXT CAM is probably still running")
            self._drain()
        return self

    def close(self):
        if self.dev:
            self.dev.close()
            self.dev = None

    _hid_lock = threading.RLock()   # the ring thread and the screen share the Kraken's HID link

    def _drain(self):
        with self._hid_lock:
            for _ in range(256):   # replies to light updates pile up unread; bounded in case of a flood
                if not self.dev.read(5):
                    break

    def _write(self, data):
        with self._hid_lock:
            if not self.dev.write(bytes(data)):
                raise OSError(f"Kraken write failed for {bytes(data[:2]).hex()}")

    def _ask(self, data):
        with self._hid_lock:
            return self._ask_locked(data)

    def _ask_locked(self, data):
        self._drain()
        self._write(data)
        want = bytes([data[0] + 1, data[1]])
        deadline = time.time() + 2.0
        while time.time() < deadline:
            r = self.dev.read(250)
            if r[:2] == want:
                return r
        raise OSError(f"Kraken: no reply to {bytes(data[:2]).hex()}")

    # -- info ---------------------------------------------------------------
    def connect(self, _dev=None):
        self.open()
        self._write([0x70, 0x02, 0x01, 0xB8, 0x01])
        self._write([0x70, 0x01])
        fw = self._ask([0x10, 0x01])
        self._lcd_info()
        s = self.status()
        return (f"firmware {fw[0x11]}.{fw[0x12]}.{fw[0x13]}, liquid {s['liquid']:.1f} °C, "
                f"pump {s['pump_rpm']} rpm ({s['pump_duty']}%), fan {s['fan_rpm']} rpm ({s['fan_duty']}%)")

    def _lcd_info(self):
        r = self._ask([0x30, 0x01])
        self.brightness, self.orientation = r[0x18], r[0x1A]
        return r

    def status(self):
        self._drain()
        r = self._ask([0x74, 0x01])
        return {"liquid": r[15] + r[16] / 10, "pump_rpm": r[18] << 8 | r[17], "pump_duty": r[19],
                "fan_rpm": r[24] << 8 | r[23], "fan_duty": r[25]}

    # -- cooling ------------------------------------------------------------
    def set_curves(self, pump=PUMP_CURVE, fan=FAN_CURVE):
        self._write([0x72] + PUMP + _curve(pump, 20, 100))
        time.sleep(0.2)
        self._write([0x72] + FAN + _curve(fan, 0, 100))

    # -- screen -------------------------------------------------------------
    def set_brightness(self, value):
        self._lcd_info()
        self._write([0x30, 0x02, 0x01, max(0, min(100, int(value))), 0, 0, 1, self.orientation])

    def show_liquid_temp(self):
        self._ask([0x38, 0x01, 0x02, 0x00])

    def _upload(self, kind, payload):
        size_kb = -(-(20 + len(payload)) // 1024)
        if size_kb > LCD_MEMORY_KB:
            raise OSError("file is too big for the Kraken screen (24 MB max)")
        self._ask([0x36, 0x03])
        # Simplest safe layout: clear every bucket, then use bucket 0 at offset 0.
        self._ask([0x38, 0x01, 0x02, 0x00])
        for i in range(16):
            self._ask([0x32, 0x02, i])
        r = self._ask([0x32, 0x01, 0x00, 0x01, 0x00, 0x00, size_kb & 0xFF, size_kb >> 8, 0x01])
        if r[14] != 0x01:
            raise OSError("Kraken refused the screen memory setup")
        self._ask([0x36, 0x01, 0x00])
        bulk = Bulk()
        try:
            bulk.write(BULK_MAGIC + bytes([kind, 0, 0, 0]) + struct.pack("<I", len(payload)))
            bulk.write(payload)
        finally:
            bulk.close()
        self._write([0x36, 0x02])
        self._ask([0x38, 0x01, 0x04, 0x00])

    def start_stream(self):
        """Prepare two image slots so live frames can swap without flicker."""
        self._ask([0x36, 0x03])
        self._ask([0x38, 0x01, 0x02, 0x00])
        for i in range(16):
            self._ask([0x32, 0x02, i])
        self._frame_kb = -(-(20 + LCD_SIZE * LCD_SIZE * 4) // 1024)
        self._slot = 0
        self._bulk = Bulk()
        self._fast = True          # buckets made once and refilled; falls back if the cooler objects
        self._async = True         # frame sent as queued 64 KB pieces
        self._made = set()
        self.frame_ms = []         # recent frame times, for the log

    def _make_slot(self, slot):
        start = slot * self._frame_kb
        self._ask([0x32, 0x02, slot])
        r = self._ask([0x32, 0x01, slot, slot + 1, start & 0xFF, start >> 8,
                       self._frame_kb & 0xFF, self._frame_kb >> 8, 0x01])
        if r[14] != 0x01:
            raise OSError("Kraken refused the frame slot")

    # -- Q565 live streaming (how NZXT CAM does web screens on the 2024 Elite) ---------------
    # Per frame: 36 01 00 01 08 -> wait for 37 01 (never send the bulk without this answer:
    # streaming unacknowledged can drop the cooler into its bootloader), then the 20-byte header
    # with format 08 and the payload length, then the Q565 payload, then 36 02.
    def start_q565(self):
        self._bulk = Bulk()
        self.frame_ms = []
        self.steps = []

    def q565_begin(self, payload):
        if len(payload) > 1_200_000:
            raise OSError("Q565 frame too big")
        self._t_begin = time.time()
        self._ask([0x36, 0x01, 0x00, 0x01, 0x08])
        self._t_ack = time.time()
        self._bulk.write(BULK_MAGIC + bytes([0x08, 0, 0, 0]) + struct.pack("<I", len(payload)))
        self._bulk.write_async(payload)
        self._size = len(payload)

    def q565_finish(self):
        t3 = time.time()
        self._bulk.wait()
        t4 = time.time()
        self._write([0x36, 0x02])
        t5 = time.time()
        self.frame_ms.append(int((t5 - self._t_begin) * 1000))
        # (ack wait, payload transfer, finish, KB)
        self.steps.append((int((self._t_ack - self._t_begin) * 1000), int((t4 - self._t_ack) * 1000),
                           int((t5 - t4) * 1000), self._size // 1024))

    def stream_frame(self, rgbx):
        self.stream_begin(rgbx)
        self.stream_finish()

    def stream_begin(self, rgbx):
        """Start sending a frame; the PC can draw the next one until stream_finish()."""
        t0 = time.time()
        slot = self._slot
        if not self._fast or slot not in self._made:
            self._make_slot(slot)
            self._made.add(slot)
        try:
            self._ask([0x36, 0x01, slot])
        except OSError:
            if not self._fast:
                raise
            self._fast = False
            self._make_slot(slot)
            self._ask([0x36, 0x01, slot])
        self._bulk.write(BULK_MAGIC + bytes([0x02, 0, 0, 0]) + struct.pack("<I", len(rgbx)))
        if self._async:
            try:
                self._bulk.write_async(rgbx)
            except OSError:
                self._async = False      # driver didn't like queued pieces; one big write instead
                self._bulk.write(rgbx)
        else:
            self._bulk.write(rgbx)
        self._t_begin = t0

    def stream_finish(self):
        t3 = time.time()
        self._bulk.wait()
        t4 = time.time()
        self._write([0x36, 0x02])
        self._ask([0x38, 0x01, 0x04, self._slot])
        self._slot = 1 - self._slot
        t5 = time.time()
        self.frame_ms.append(int((t5 - self._t_begin) * 1000))
        self.steps = getattr(self, "steps", [])
        self.steps.append((0, 0, int((t4 - t3) * 1000), int((t5 - t4) * 1000)))

    def _stream_frame_old(self, rgbx):
        t0 = time.time()
        slot = self._slot
        if not self._fast or slot not in self._made:
            self._make_slot(slot)
            self._made.add(slot)
        t1 = time.time()
        try:
            self._ask([0x36, 0x01, slot])
        except OSError:
            if not self._fast:
                raise
            self._fast = False      # this firmware wants a fresh bucket every frame
            self._make_slot(slot)
            self._ask([0x36, 0x01, slot])
        t2 = time.time()
        self._bulk.write(BULK_MAGIC + bytes([0x02, 0, 0, 0]) + struct.pack("<I", len(rgbx)))
        self._bulk.write(rgbx)
        t3 = time.time()
        self._write([0x36, 0x02])
        self._ask([0x38, 0x01, 0x04, slot])
        t4 = time.time()
        self._slot = 1 - slot
        self.frame_ms.append(int((t4 - t0) * 1000))
        ms = lambda a, b: int((b - a) * 1000)  # noqa: E731
        self.steps = getattr(self, "steps", [])
        self.steps.append((ms(t0, t1), ms(t1, t2), ms(t2, t3), ms(t3, t4)))

    def stop_stream(self):
        if getattr(self, "_bulk", None):
            self._bulk.close()
            self._bulk = None

    # -- light ring (NZXT Hue 2, 2023 protocol; from OpenRGB) ---------------
    def accessories(self):
        """{channel: [accessory ids]} from the device list reply."""
        r = self._ask([0x20, 0x03])
        out = {}
        for ch in range(2):
            ids = [r[0x0F + 6 * ch + i] for i in range(6)]
            out[ch] = [i for i in ids if i]
        return out

    def ring_channel(self):
        if getattr(self, "_ring_ch", None) is None:
            acc = self.accessories()
            self._ring_ch = next((ch for ch, ids in acc.items() if 0x1E in ids), 0)
            self._ring_leds = 24
        return self._ring_ch

    def ring_direct(self, colors):
        """The ring in the colour of Mochi's frame. This cooler ignores per-LED frames (22 10 / 22 11 / 22 A0):
        seen on the ring 2026-11-30, solid red, green and a rainbow sent that way never showed, while its own
        effects (2A 04) did. So the frame goes to the chip as one steady colour, the average."""
        n = max(1, len(colors))
        avg = tuple(round(sum(c[k] for c in colors) / n) for k in range(3))
        self._write(hue2_effect_packet(self.ring_channel(), RING_STEADY, [avg] * HUE2_EFFECTS[RING_STEADY][3]))

    def ring_effect(self, effect, colors, speed=1.0):
        """Hand an effect to the ring's own chip: perfectly smooth, like NZXT CAM."""
        self._write(hue2_effect_packet(self.ring_channel(), effect, colors, speed))

    def show_gif(self, path):
        with open(path, "rb") as f:
            data = f.read()
        if data[:3] != b"GIF":
            raise OSError("not a GIF file")
        w, h = struct.unpack("<HH", data[6:10])
        if (w, h) != (LCD_SIZE, LCD_SIZE):
            raise OSError(f"GIF is {w}x{h}; the Kraken screen needs {LCD_SIZE}x{LCD_SIZE}")
        self._upload(0x01, data)

    def show_color(self, rgb):
        """Fill the screen with one solid color (RGBA, 4 bytes per pixel)."""
        self._upload(0x02, bytes([rgb[0], rgb[1], rgb[2], 0]) * (LCD_SIZE * LCD_SIZE))
