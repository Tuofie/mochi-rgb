"""Read-only: smaller I2C reads through PNY's helper with the NVIDIA GPU handle."""
import ctypes
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import gpu  # noqa: E402

w = ctypes.WinDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
w.Nvpower_Initialize()
nv = gpu.NvI2C()
fn = w.Nvpower_I2CReadEx_many
fn.restype = ctypes.c_int
fn.argtypes = [ctypes.c_void_p, ctypes.POINTER(gpu.NV_I2C_INFO_V3), ctypes.POINTER(ctypes.c_uint32)]
for port in (1, 2):
    gpu.PORT = port
    for size in (1, 2, 3, 4):
        for reg in (0x81, 0x82, 0x83):
            buf = (ctypes.c_uint8 * 8)()
            info = nv._info(reg, buf, size)
            st = fn(nv.gpu, ctypes.byref(info), ctypes.byref(ctypes.c_uint32(0)))
            print(f"port {port} size {size} reg 0x{reg:02X}: status {st} {bytes(buf)[:size].hex(' ')}")
