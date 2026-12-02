"""What the PC is playing, for the cooler screen's sound visualizer.

Windows' audio loopback (WASAPI) hands over a copy of the sound going to the speakers / headset.
Nothing is recorded or sent anywhere: the newest few milliseconds are kept in memory, and only while
a screen that uses them is showing.

    shared().acquire() / .release()   start / stop listening (counted, so screens can share it)
    shared().samples()                the newest 256 samples (mono), [] while silent, None if it can't listen
"""
import array
import collections
import ctypes
import threading
import time
import uuid
from ctypes import POINTER, byref, c_void_p, wintypes

ole32 = ctypes.OleDLL("ole32")


class GUID(ctypes.Structure):
    _fields_ = [("Data1", ctypes.c_uint32), ("Data2", ctypes.c_uint16), ("Data3", ctypes.c_uint16),
                ("Data4", ctypes.c_ubyte * 8)]


def _guid(text):
    u = uuid.UUID(text)
    return GUID(u.time_low, u.time_mid, u.time_hi_version, (ctypes.c_ubyte * 8)(*u.bytes[8:]))


class WAVEFORMATEX(ctypes.Structure):
    _pack_ = 1
    _fields_ = [("wFormatTag", wintypes.WORD), ("nChannels", wintypes.WORD), ("nSamplesPerSec", wintypes.DWORD),
                ("nAvgBytesPerSec", wintypes.DWORD), ("nBlockAlign", wintypes.WORD),
                ("wBitsPerSample", wintypes.WORD), ("cbSize", wintypes.WORD)]


CLSID_MMDeviceEnumerator = _guid("BCDE0395-E52F-467C-8E3D-C4579291692E")
IID_IMMDeviceEnumerator = _guid("A95664D2-9614-4F35-A746-DE8DB63617E6")
IID_IAudioClient = _guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")
IID_IAudioCaptureClient = _guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")
CLSCTX_ALL, LOOPBACK, SILENT = 23, 0x00020000, 0x2


def _method(obj, index, *argtypes):
    """COM method number `index` of obj (a failing HRESULT raises OSError)."""
    vtbl = ctypes.cast(obj, POINTER(POINTER(c_void_p))).contents
    fn = ctypes.WINFUNCTYPE(ctypes.HRESULT, c_void_p, *argtypes)(vtbl[index])
    return lambda *args: fn(obj, *args)


def _release(obj):
    if obj and obj.value:
        vtbl = ctypes.cast(obj, POINTER(POINTER(c_void_p))).contents
        ctypes.WINFUNCTYPE(wintypes.ULONG, c_void_p)(vtbl[2])(obj)


class Loopback:
    def __init__(self):
        self.buf = collections.deque(maxlen=4096)      # mono samples, newest last
        self.lock = threading.Lock()
        self.users, self.thread, self.stop = 0, None, False
        self.ok, self.heard, self.error = False, 0.0, ""

    def acquire(self):
        with self.lock:
            self.users += 1
            self.stop = False
            if not (self.thread and self.thread.is_alive()):
                self.thread = threading.Thread(target=self._run, name="sound visualizer", daemon=True)
                self.thread.start()

    def release(self):
        with self.lock:
            self.users = max(0, self.users - 1)
            self.stop = self.users == 0

    def samples(self, n=256, step=4):
        """Newest n samples, each the average of `step` (about 12 kHz from a 48 kHz output)."""
        if not self.ok:
            return None
        if time.monotonic() - self.heard > 0.3:     # Windows sends nothing while nothing plays
            return []
        data = list(self.buf)[-n * step:]
        if len(data) < n * step:
            data = [0.0] * (n * step - len(data)) + data
        return [round(sum(data[i:i + step]) / step, 3) for i in range(0, n * step, step)]

    def _run(self):
        while not self.stop:
            try:
                self._capture()
            except OSError as e:
                self.error = str(e)
            self.ok = False
            if not self.stop:
                time.sleep(3)               # output device changed or busy: listen again shortly

    def _capture(self):
        ole32.CoInitializeEx(None, 0)
        enum, dev, client, cap, fmt = c_void_p(), c_void_p(), c_void_p(), c_void_p(), c_void_p()
        started = None
        try:
            ole32.CoCreateInstance(byref(CLSID_MMDeviceEnumerator), None, 1, byref(IID_IMMDeviceEnumerator), byref(enum))
            _method(enum, 4, ctypes.c_int, ctypes.c_int, POINTER(c_void_p))(0, 0, byref(dev))   # speakers, console role
            _method(dev, 3, POINTER(GUID), wintypes.DWORD, c_void_p, POINTER(c_void_p))(
                byref(IID_IAudioClient), CLSCTX_ALL, None, byref(client))
            _method(client, 8, POINTER(c_void_p))(byref(fmt))                                     # GetMixFormat
            wf = ctypes.cast(fmt, POINTER(WAVEFORMATEX)).contents
            ch, bits, tag = wf.nChannels, wf.wBitsPerSample, wf.wFormatTag
            sub = ctypes.c_uint32.from_address(fmt.value + 24).value if tag == 0xFFFE else tag   # extensible
            if bits == 32 and sub == 3:
                code, scale = "f", 1.0
            elif bits == 16 and sub == 1:
                code, scale = "h", 1 / 32768
            else:
                raise OSError(f"sound format {tag}/{sub}, {bits} bits isn't supported")
            _method(client, 3, ctypes.c_int, wintypes.DWORD, ctypes.c_longlong, ctypes.c_longlong, c_void_p, c_void_p)(
                0, LOOPBACK, 2_000_000, 0, fmt, None)                                             # shared, 200 ms
            _method(client, 14, POINTER(GUID), POINTER(c_void_p))(byref(IID_IAudioCaptureClient), byref(cap))
            next_size = _method(cap, 5, POINTER(wintypes.UINT))
            get_buf = _method(cap, 3, POINTER(c_void_p), POINTER(wintypes.UINT), POINTER(wintypes.DWORD), c_void_p, c_void_p)
            rel_buf = _method(cap, 4, wintypes.UINT)
            _method(client, 10)()                                                                  # Start
            started = _method(client, 11)                                                          # Stop, for later
            self.ok, self.error = True, ""
            n, data, frames, flags = wintypes.UINT(), c_void_p(), wintypes.UINT(), wintypes.DWORD()
            block = ch * bits // 8
            while not self.stop:
                next_size(byref(n))
                while n.value:
                    get_buf(byref(data), byref(frames), byref(flags), None, None)
                    count = frames.value
                    if flags.value & SILENT or not data.value:
                        self.buf.extend([0.0] * count)
                    else:
                        a = array.array(code, ctypes.string_at(data.value, count * block))
                        if ch == 1:
                            self.buf.extend(x * scale for x in a)
                        else:
                            k = scale / 2
                            self.buf.extend((x + y) * k for x, y in zip(a[0::ch], a[1::ch]))
                    rel_buf(count)
                    self.heard = time.monotonic()
                    next_size(byref(n))
                time.sleep(0.01)
        finally:
            if started:
                try:
                    started()
                except OSError:
                    pass
            for obj in (cap, client, dev, enum):
                _release(obj)
            if fmt.value:
                ctypes.windll.ole32.CoTaskMemFree(fmt)
            ctypes.windll.ole32.CoUninitialize()


_shared = Loopback()


def shared():
    return _shared


if __name__ == "__main__":
    lb = shared()
    lb.acquire()
    for _ in range(8):
        time.sleep(0.5)
        s = lb.samples()
        print("listening" if lb.ok else f"not listening ({lb.error})",
              "| samples:", None if s is None else len(s), "| loudest:", max((abs(x) for x in s), default=0) if s else 0)
    lb.release()
