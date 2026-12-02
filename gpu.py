"""PNY GeForce RTX 4070 Ti (XLR8 Verto Epic-X, subsystem 196E:13D4) lights.

Talks to the card's lighting chip over the GPU's own I2C bus through NVIDIA's
driver (nvapi64.dll, signed by NVIDIA). Layout comes from PNY VelocityX's model
for this card family ("4090" layout: one front zone, register 0x02) and from
OpenRGB's PNY Epic-X driver (address 0x60 on port 1, 7-byte mode block).
"""
import ctypes

ADDR = 0x60
PORT = 1
REG_MODE_WRITE = 0x02
REG_MODE_READ = 0x82
REG_STATIC_READ = 0x83
MODES = {"Off": 0x00, "Breathing": 0x02, "Spectrum cycle": 0x03, "Rainbow wave": 0x04, "Flash": 0x05, "Static": 0x06}


class NV_I2C_INFO_V3(ctypes.Structure):
    _fields_ = [("version", ctypes.c_uint32), ("displayMask", ctypes.c_uint32),
                ("bIsDDCPort", ctypes.c_uint8), ("i2cDevAddress", ctypes.c_uint8),
                ("pbI2cRegAddress", ctypes.POINTER(ctypes.c_uint8)), ("regAddrSize", ctypes.c_uint32),
                ("pbData", ctypes.POINTER(ctypes.c_uint8)), ("cbSize", ctypes.c_uint32),
                ("i2cSpeed", ctypes.c_uint32), ("i2cSpeedKhz", ctypes.c_int32),
                ("portId", ctypes.c_uint8), ("bIsPortIdSet", ctypes.c_uint32)]


class NvI2C:
    def __init__(self):
        dll = ctypes.WinDLL("nvapi64")
        qi = dll.nvapi_QueryInterface
        qi.restype = ctypes.c_void_p
        qi.argtypes = [ctypes.c_uint32]

        def fn(fid, *args):
            p = qi(fid)
            if not p:
                raise OSError(f"NvAPI function 0x{fid:08X} not available")
            return ctypes.CFUNCTYPE(ctypes.c_int, *args)(p)

        self._init = fn(0x0150E828)
        self._enum = fn(0xE5AC921F, ctypes.POINTER(ctypes.c_void_p * 64), ctypes.POINTER(ctypes.c_uint32))
        self._write = fn(0x283AC65A, ctypes.c_void_p, ctypes.POINTER(NV_I2C_INFO_V3), ctypes.POINTER(ctypes.c_uint32))
        self._read = fn(0x4D7B0709, ctypes.c_void_p, ctypes.POINTER(NV_I2C_INFO_V3), ctypes.POINTER(ctypes.c_uint32))
        if self._init() != 0:
            raise OSError("NvAPI_Initialize failed")
        gpus, n = (ctypes.c_void_p * 64)(), ctypes.c_uint32()
        if self._enum(ctypes.byref(gpus), ctypes.byref(n)) != 0 or n.value == 0:
            raise OSError("no NVIDIA GPU found")
        self.gpu = gpus[0]

    def _info(self, reg, buf, size):
        info = NV_I2C_INFO_V3()
        info.version = ctypes.sizeof(NV_I2C_INFO_V3) | (3 << 16)
        info.i2cDevAddress = ADDR << 1
        self._reg = (ctypes.c_uint8 * 1)(reg)
        info.pbI2cRegAddress = ctypes.cast(self._reg, ctypes.POINTER(ctypes.c_uint8))
        info.regAddrSize = 1
        info.pbData = ctypes.cast(buf, ctypes.POINTER(ctypes.c_uint8))
        info.cbSize = size
        info.i2cSpeed = 0xFFFF
        info.i2cSpeedKhz = 0
        info.portId = PORT
        info.bIsPortIdSet = 1
        return info

    def read(self, reg, size):
        buf = (ctypes.c_uint8 * size)()
        info = self._info(reg, buf, size)
        unk = ctypes.c_uint32(0)
        status = self._read(self.gpu, ctypes.byref(info), ctypes.byref(unk))
        if status != 0:
            raise OSError(f"I2C read of 0x{reg:02X} failed (NvAPI status {status})")
        return bytes(buf)

    def write(self, reg, data):
        buf = (ctypes.c_uint8 * len(data))(*data)
        info = self._info(reg, buf, len(data))
        unk = ctypes.c_uint32(0)
        status = self._write(self.gpu, ctypes.byref(info), ctypes.byref(unk))
        if status != 0:
            raise OSError(f"I2C write of 0x{reg:02X} failed (NvAPI status {status})")


class PnyGpu:
    name = "PNY RTX 4070 Ti"

    def __init__(self):
        self.bus = NvI2C()

    @classmethod
    def find(cls):
        try:
            g = cls()
            g.bus.read(REG_MODE_READ, 7)   # confirms the lighting chip answers
            return [g]
        except OSError:
            return []

    def connect(self, _dev=None):
        mode = self.bus.read(REG_MODE_READ, 7)
        static = self.bus.read(REG_STATIC_READ, 7)
        return f"mode block {mode.hex(' ')}, static block {static.hex(' ')}"
