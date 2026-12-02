"""Live inputs for effects that answer the PC (as G HUB's and Synapse's do): which keys are being pressed, the
screen's colours, and the sound playing. Each one only runs while an effect is using it, and stops by itself a few
seconds after the last use. Nothing is recorded or sent anywhere: only the newest reading is kept in memory.
"""
import ctypes
import math
import threading
import time
from ctypes import wintypes

import kblayout


class _Feed:
    def __init__(self, step, interval, start=None, stop=None):
        self.step, self.interval, self.on_start, self.on_stop = step, interval, start, stop
        self.used, self.thread, self.lock = 0.0, None, threading.Lock()

    def touch(self):
        self.used = time.monotonic()
        if self.thread is None or not self.thread.is_alive():
            with self.lock:
                if self.thread is None or not self.thread.is_alive():
                    self.thread = threading.Thread(target=self._run, daemon=True)
                    self.thread.start()

    def _run(self):
        if self.on_start:
            self.on_start()
        try:
            while time.monotonic() - self.used < 5:
                try:
                    self.step()
                except Exception:  # noqa: BLE001 - one bad reading must not stop the feed
                    pass
                time.sleep(self.interval)
        finally:
            if self.on_stop:
                self.on_stop()


# --- keys being pressed (Echo Press) --------------------------------------------------------------
user32 = ctypes.WinDLL("user32")
user32.GetAsyncKeyState.restype = ctypes.c_short
_last_down = {}                # HID usage -> last moment it was held down
_any_down = [-1e9]


def _keys_step():
    now = time.monotonic()
    for vk, usage in kblayout.VK_TO_USAGE.items():
        if user32.GetAsyncKeyState(vk) & 0x8000:
            _last_down[usage] = now
            _any_down[0] = now


KEYS = _Feed(_keys_step, 1 / 60)


def key_age(usage=None):
    """Seconds since this key (None: any key) was last held down."""
    KEYS.touch()
    last = _any_down[0] if usage is None else _last_down.get(usage, -1e9)
    return time.monotonic() - last


_mouse_last = 0.0


def _mouse_step():
    global _mouse_last
    if any(user32.GetAsyncKeyState(button) & 0x8000 for button in (1, 2, 4, 5, 6)):
        _mouse_last = time.monotonic()


MOUSE = _Feed(_mouse_step, 1 / 60)


def mouse_age():
    MOUSE.touch()
    return time.monotonic() - _mouse_last


# --- the screen's colours (Screen Sampler) --------------------------------------------------------
gdi32 = ctypes.WinDLL("gdi32")
for _f, _res, _args in (
        (user32.GetDC, wintypes.HDC, [wintypes.HWND]), (user32.ReleaseDC, ctypes.c_int, [wintypes.HWND, wintypes.HDC]),
        (gdi32.CreateCompatibleDC, wintypes.HDC, [wintypes.HDC]), (gdi32.DeleteDC, wintypes.BOOL, [wintypes.HDC]),
        (gdi32.CreateCompatibleBitmap, wintypes.HBITMAP, [wintypes.HDC, ctypes.c_int, ctypes.c_int]),
        (gdi32.SelectObject, wintypes.HGDIOBJ, [wintypes.HDC, wintypes.HGDIOBJ]),
        (gdi32.DeleteObject, wintypes.BOOL, [wintypes.HGDIOBJ]),
        (gdi32.SetStretchBltMode, ctypes.c_int, [wintypes.HDC, ctypes.c_int]),
        (gdi32.StretchBlt, wintypes.BOOL, [wintypes.HDC] + [ctypes.c_int] * 4 + [wintypes.HDC] + [ctypes.c_int] * 4 + [wintypes.DWORD]),
        (gdi32.GetDIBits, ctypes.c_int, [wintypes.HDC, wintypes.HBITMAP, wintypes.UINT, wintypes.UINT, ctypes.c_void_p,
                                         ctypes.c_void_p, wintypes.UINT])):
    _f.restype, _f.argtypes = _res, _args

W, H = 32, 9
_screen = [None]               # rows (top first) of (r, g, b)


class _BMI(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", wintypes.LONG), ("biHeight", wintypes.LONG),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", wintypes.LONG), ("biYPelsPerMeter", wintypes.LONG),
                ("biClrUsed", wintypes.DWORD), ("biClrImportant", wintypes.DWORD), ("colors", wintypes.DWORD * 3)]


def _screen_step():
    sw, sh = user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
    src = user32.GetDC(None)
    mem = gdi32.CreateCompatibleDC(src)
    bmp = gdi32.CreateCompatibleBitmap(src, W, H)
    old = gdi32.SelectObject(mem, bmp)
    try:
        gdi32.SetStretchBltMode(mem, 4)                                  # HALFTONE: averages, no flicker
        gdi32.StretchBlt(mem, 0, 0, W, H, src, 0, 0, sw, sh, 0x00CC0020)  # SRCCOPY
        bmi = _BMI(ctypes.sizeof(_BMI) - 12, W, -H, 1, 32, 0)            # top-down, 32-bit BGRA
        buf = (ctypes.c_ubyte * (W * H * 4))()
        if gdi32.GetDIBits(mem, bmp, 0, H, buf, ctypes.byref(bmi), 0):
            _screen[0] = [[(buf[(r * W + c) * 4 + 2], buf[(r * W + c) * 4 + 1], buf[(r * W + c) * 4])
                           for c in range(W)] for r in range(H)]
    finally:
        gdi32.SelectObject(mem, old)
        gdi32.DeleteObject(bmp)
        gdi32.DeleteDC(mem)
        user32.ReleaseDC(None, src)


SCREEN = _Feed(_screen_step, 1 / 8)


def screen_colour(x, y=0.5):
    SCREEN.touch()
    rows = _screen[0]
    if not rows:
        return (0, 0, 0)
    return rows[min(H - 1, max(0, round(y * (H - 1))))][min(W - 1, max(0, round(x * (W - 1))))]


# --- the sound playing (Audio Visualizer) ---------------------------------------------------------
N, BANDS = 256, 16
_bands = [0.0] * BANDS
_HANN = [0.5 - 0.5 * math.cos(2 * math.pi * i / (N - 1)) for i in range(N)]
_EDGES = [max(1, round((N // 2 - 1) ** (i / BANDS))) for i in range(BANDS + 1)]


def _spectrum(s):
    re, im = [s[i] * _HANN[i] for i in range(N)], [0.0] * N
    j = 0
    for i in range(1, N):
        bit = N >> 1
        while j & bit:
            j ^= bit
            bit >>= 1
        j |= bit
        if i < j:
            re[i], re[j] = re[j], re[i]
    size = 2
    while size <= N:
        half, ang = size // 2, -2 * math.pi / size
        for start in range(0, N, size):
            for k in range(half):
                wr, wi = math.cos(ang * k), math.sin(ang * k)
                a, b = start + k, start + k + half
                tr, ti = re[b] * wr - im[b] * wi, re[b] * wi + im[b] * wr
                re[b], im[b] = re[a] - tr, im[a] - ti
                re[a], im[a] = re[a] + tr, im[a] + ti
        size *= 2
    return [math.hypot(re[i], im[i]) for i in range(N // 2)]


def _audio_step():
    import audio_loop
    s = audio_loop.shared().samples(N)
    mags = _spectrum(s) if s else None
    for b in range(BANDS):
        m = max(mags[_EDGES[b]:max(_EDGES[b] + 1, _EDGES[b + 1])]) if mags else 0.0
        target = max(0.0, min(1.0, (20 * math.log10(m) + 18) / 42)) if m > 0 else 0.0
        _bands[b] = _bands[b] + (target - _bands[b]) * 0.6 if target > _bands[b] else _bands[b] * 0.85


def _audio_start():
    import audio_loop
    audio_loop.shared().acquire()


def _audio_stop():
    import audio_loop
    audio_loop.shared().release()
    _bands[:] = [0.0] * BANDS


AUDIO = _Feed(_audio_step, 1 / 20, _audio_start, _audio_stop)


def audio_level(x):
    """How loud the sound is at this place (bass on the left, treble on the right), 0..1."""
    AUDIO.touch()
    return _bands[min(BANDS - 1, max(0, int(x * BANDS)))]


if __name__ == "__main__":       # self-check: the FFT finds a pure tone in the right band, the screen reads
    tone = [math.sin(2 * math.pi * 20 * i / N) for i in range(N)]
    mags = _spectrum(tone)
    assert max(range(len(mags)), key=mags.__getitem__) == 20, "FFT peak in the wrong bin"
    _screen_step()
    assert _screen[0] and len(_screen[0]) == H and len(_screen[0][0]) == W
    print("live ok: FFT peak at bin 20; screen sample", _screen[0][H // 2][W // 2], "at the centre")
