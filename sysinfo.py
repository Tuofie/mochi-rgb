"""CPU load and clock speed for the cooler screens, from Windows' own performance counters
(no administrator, no driver): the same numbers Task Manager shows.

cpu() -> (load %, clock MHz); either is None when Windows can't say.
"""
import ctypes
import threading
import time
from ctypes import wintypes

pdh = ctypes.WinDLL("pdh")
PDH_FMT_DOUBLE, PDH_FMT_NOCAP100 = 0x00000200, 0x00008000


class _Value(ctypes.Structure):       # PDH_FMT_COUNTERVALUE (the union's double is 8-byte aligned)
    _fields_ = [("CStatus", wintypes.DWORD), ("doubleValue", ctypes.c_double)]


pdh.PdhOpenQueryW.argtypes = [wintypes.LPCWSTR, ctypes.c_size_t, ctypes.POINTER(wintypes.HANDLE)]
pdh.PdhAddEnglishCounterW.argtypes = [wintypes.HANDLE, wintypes.LPCWSTR, ctypes.c_size_t, ctypes.POINTER(wintypes.HANDLE)]
pdh.PdhCollectQueryData.argtypes = [wintypes.HANDLE]
pdh.PdhGetFormattedCounterValue.argtypes = [wintypes.HANDLE, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                                            ctypes.POINTER(_Value)]
for _f in (pdh.PdhOpenQueryW, pdh.PdhAddEnglishCounterW, pdh.PdhCollectQueryData, pdh.PdhGetFormattedCounterValue):
    _f.restype = wintypes.LONG

COUNTERS = [("load", r"\Processor Information(_Total)\% Processor Utility"),      # Task Manager's CPU %
            ("load", r"\Processor Information(_Total)\% Processor Time"),         # older Windows
            ("perf", r"\Processor Information(_Total)\% Processor Performance"),  # speed vs. base, turbo included
            ("base", r"\Processor Information(_Total)\Processor Frequency")]      # base speed, MHz


class _Cpu:
    def __init__(self):
        self.lock = threading.Lock()
        self.q = wintypes.HANDLE()
        if pdh.PdhOpenQueryW(None, 0, ctypes.byref(self.q)):
            raise OSError("Windows performance counters aren't available")
        self.c = {}
        for key, path in COUNTERS:
            h = wintypes.HANDLE()
            if key not in self.c and pdh.PdhAddEnglishCounterW(self.q, path, 0, ctypes.byref(h)) == 0:
                self.c[key] = h
        pdh.PdhCollectQueryData(self.q)
        self.t = time.monotonic()

    def _get(self, key):
        v = _Value()
        h = self.c.get(key)
        if h is None or pdh.PdhGetFormattedCounterValue(h, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, None, ctypes.byref(v)) \
                or v.CStatus not in (0, 1):
            return None
        return v.doubleValue

    def read(self):
        with self.lock:
            wait = 0.5 - (time.monotonic() - self.t)      # rates need a moment between two samples
            if wait > 0:
                time.sleep(wait)
            pdh.PdhCollectQueryData(self.q)
            self.t = time.monotonic()
            load, perf, base = self._get("load"), self._get("perf"), self._get("base")
        return (None if load is None else round(max(0.0, min(100.0, load)), 1),
                None if perf is None or not base else round(base * perf / 100))


_cpu, _failed = None, False


def cpu():
    global _cpu, _failed
    if _failed:
        return None, None
    try:
        if _cpu is None:
            _cpu = _Cpu()
        return _cpu.read()
    except OSError:
        _failed = True
        return None, None


if __name__ == "__main__":
    for _ in range(3):
        print(cpu())
        time.sleep(1)
