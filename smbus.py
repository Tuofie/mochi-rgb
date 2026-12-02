"""SMBus access through PawnIO (signed driver) and its signed SmbusI801 module.
Needs administrator rights. Used only for the Corsair RAM lighting chips."""
import ctypes
import os

HERE = os.path.dirname(os.path.abspath(__file__))
PAWNIO_DLL = r"C:\Program Files\PawnIO\PawnIOLib.dll"
READ, WRITE = 1, 0
BYTE_DATA, WORD_DATA, BLOCK_DATA = 2, 3, 5
# The memory bus is shared with hardware monitors (CPUID's SDK in the Stream Dock, HWiNFO, AIDA64, OpenRGB...).
# They take turns through this named mutex. Writing while one of them reads garbles the transfer and can hang the
# RAM's lighting chip (red until the next power-up), so every transfer waits for its turn.
BUS_MUTEX = "Global\\Access_SMBUS.HTX"
BUS_WAIT_MS = 250
_k32 = ctypes.WinDLL("kernel32", use_last_error=True)
_k32.CreateMutexW.restype = ctypes.c_void_p
_k32.CreateMutexW.argtypes = [ctypes.c_void_p, ctypes.c_bool, ctypes.c_wchar_p]
_k32.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
_k32.WaitForSingleObject.restype = ctypes.c_uint32
_k32.ReleaseMutex.argtypes = [ctypes.c_void_p]
_k32.CloseHandle.argtypes = [ctypes.c_void_p]


class BusLock:
    """The shared memory-bus mutex, held for one transfer at a time."""

    def __init__(self, name=BUS_MUTEX):
        self.h = _k32.CreateMutexW(None, False, name)
        if not self.h:
            raise OSError(f"Couldn't open the shared memory-bus lock ({ctypes.get_last_error()})")

    def __enter__(self):
        got = _k32.WaitForSingleObject(self.h, BUS_WAIT_MS)
        if got not in (0, 0x80):              # WAIT_OBJECT_0, WAIT_ABANDONED (a monitor quit while holding it)
            raise OSError("SMBus busy: another program is using the memory bus")
        return self

    def __exit__(self, *exc):
        _k32.ReleaseMutex(self.h)

    def close(self):
        if self.h:
            _k32.CloseHandle(self.h)
            self.h = None


class SMBus:
    def __init__(self):
        self.lock = BusLock()
        lib = ctypes.WinDLL(PAWNIO_DLL)
        self.lib = lib
        lib.pawnio_open.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
        lib.pawnio_load.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_size_t]
        lib.pawnio_execute.argtypes = [ctypes.c_void_p, ctypes.c_char_p,
                                       ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
                                       ctypes.POINTER(ctypes.c_uint64), ctypes.c_size_t,
                                       ctypes.POINTER(ctypes.c_size_t)]
        lib.pawnio_close.argtypes = [ctypes.c_void_p]
        for f in (lib.pawnio_open, lib.pawnio_load, lib.pawnio_execute, lib.pawnio_close):
            f.restype = ctypes.c_long
        self.h = ctypes.c_void_p()
        hr = lib.pawnio_open(ctypes.byref(self.h))
        if hr < 0:
            raise OSError(f"PawnIO open failed (0x{hr & 0xFFFFFFFF:08X}); run as administrator")
        with open(os.path.join(HERE, "vendor", "SmbusI801.bin"), "rb") as f:
            blob = f.read()
        hr = lib.pawnio_load(self.h, blob, len(blob))
        if hr < 0:
            self.close()
            raise OSError(f"PawnIO couldn't load the SMBus module (0x{hr & 0xFFFFFFFF:08X})")

    def _xfer(self, addr, rw, command, size, data=b""):
        inp = (ctypes.c_uint64 * 9)()
        inp[0], inp[1], inp[2], inp[3] = addr, rw, command, size
        raw = bytes(data).ljust(40, b"\0")
        for i in range(5):
            inp[4 + i] = int.from_bytes(raw[i * 8:i * 8 + 8], "little")
        out = (ctypes.c_uint64 * 5)()
        n = ctypes.c_size_t()
        with self.lock:
            hr = self.lib.pawnio_execute(self.h, b"ioctl_smbus_xfer", inp, 9, out, 5, ctypes.byref(n))
        if hr < 0:
            raise OSError(f"SMBus transfer to 0x{addr:02X} reg 0x{command:02X} failed")
        return b"".join(int(v).to_bytes(8, "little") for v in out)

    def read_byte_data(self, addr, reg):
        return self._xfer(addr, READ, reg, BYTE_DATA)[0]

    def write_byte_data(self, addr, reg, value):
        self._xfer(addr, WRITE, reg, BYTE_DATA, bytes([value]))

    def write_block_data(self, addr, reg, data):
        data = bytes(data)[:32]
        self._xfer(addr, WRITE, reg, BLOCK_DATA, bytes([len(data)]) + data)

    def identity(self):
        out = (ctypes.c_uint64 * 3)()
        inp = (ctypes.c_uint64 * 1)(0)
        n = ctypes.c_size_t()
        hr = self.lib.pawnio_execute(self.h, b"ioctl_identity", inp, 1, out, 3, ctypes.byref(n))
        return hr, [hex(v) for v in out]

    def close(self):
        if self.h:
            self.lib.pawnio_close(self.h)
            self.h = None
        self.lock.close()
