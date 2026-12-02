"""Read-only: PNY helper with (gpu, info*, count) signature."""
import ctypes
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import gpu  # noqa: E402

out = []
w = ctypes.WinDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
w.Nvpower_Initialize()
b = gpu.NvI2C()
pny_read = w.Nvpower_I2CReadEx_many
pny_read.restype = ctypes.c_int
pny_read.argtypes = [ctypes.c_void_p, ctypes.POINTER(gpu.NV_I2C_INFO_V3), ctypes.c_uint32]
for port in (1, 2):
    gpu.PORT = port
    for reg in (0x81, 0x82, 0x83):
        buf = (ctypes.c_uint8 * 7)()
        info = b._info(reg, buf, 7)
        st = pny_read(b.gpu, ctypes.byref(info), 1)
        out.append(f"port {port} reg 0x{reg:02X}: status {st} data {bytes(buf).hex(' ')}")
text = "\n".join(out)
print(text)
