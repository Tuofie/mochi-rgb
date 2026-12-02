"""Intel CPU package temperature, read straight from the processor (no HWiNFO needed).

Uses PawnIO (signed driver, already installed for the RAM) with its signed IntelMSR module:
  MSR 0x1A2 IA32_TEMPERATURE_TARGET  bits 23..16 = TjMax (the CPU's maximum, e.g. 100 °C)
  MSR 0x1B1 IA32_PACKAGE_THERM_STATUS bits 22..16 = how many °C below TjMax the package is
Needs administrator rights.
"""
import ctypes
import os
import threading

HERE = os.path.dirname(os.path.abspath(__file__))
PAWNIO_DLL = r"C:\Program Files\PawnIO\PawnIOLib.dll"


class IntelCpuTemp:
    def __init__(self):
        lib = ctypes.WinDLL(PAWNIO_DLL)
        lib.pawnio_open.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
        lib.pawnio_load.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_size_t]
        lib.pawnio_execute.argtypes = [ctypes.c_void_p, ctypes.c_char_p,
                                       ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
                                       ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
                                       ctypes.POINTER(ctypes.c_size_t)]
        for f in (lib.pawnio_open, lib.pawnio_load, lib.pawnio_execute):
            f.restype = ctypes.c_long
        self.lib, self.h, self.lock = lib, ctypes.c_void_p(), threading.Lock()
        if lib.pawnio_open(ctypes.byref(self.h)) < 0:
            raise OSError("PawnIO open failed; needs administrator")
        with open(os.path.join(HERE, "vendor", "IntelMSR.bin"), "rb") as f:
            blob = f.read()
        if lib.pawnio_load(self.h, blob, len(blob)) < 0:
            raise OSError("PawnIO couldn't load the IntelMSR module")
        self.tjmax = (self.read_msr(0x1A2) >> 16) & 0xFF or 100

    def read_msr(self, msr):
        inp = (ctypes.c_uint64 * 1)(msr)
        out = (ctypes.c_uint64 * 1)()   # the module takes exactly 1 value in and gives 1 out
        n = ctypes.c_size_t()
        with self.lock:
            hr = self.lib.pawnio_execute(self.h, b"ioctl_read_msr", inp, 1, out, 1, ctypes.byref(n))
        if hr < 0:
            raise OSError(f"reading MSR 0x{msr:X} failed (0x{hr & 0xFFFFFFFF:08X})")
        return out[0]

    def package(self):
        s = self.read_msr(0x1B1)
        if not s & (1 << 31):               # reading not valid
            return None
        return self.tjmax - ((s >> 16) & 0x7F)


_reader = None
_failed = False


def read():
    """Package temperature in °C, or None if it can't be read."""
    global _reader, _failed
    if _failed:
        return None
    try:
        if _reader is None:
            _reader = IntelCpuTemp()
        return _reader.package()
    except OSError as e:
        _failed = True
        try:
            import engine
            engine._note(f"CPU temperature: {e}")
        except Exception:  # noqa: BLE001
            pass
        return None
