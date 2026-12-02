"""Read-only check of the GPU lighting chip through PNY's own helper DLL."""
import ctypes
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import gpu  # noqa: E402

out = [f"admin: {bool(ctypes.windll.shell32.IsUserAnAdmin())}"]
try:
    w = ctypes.WinDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
    out.append(f"Nvpower_Initialize -> {w.Nvpower_Initialize()}")
    b = gpu.NvI2C()
    rd = w.Nvpower_I2CReadEx_many
    rd.restype = ctypes.c_int
    rd.argtypes = [ctypes.c_void_p, ctypes.POINTER(gpu.NV_I2C_INFO_V3), ctypes.POINTER(ctypes.c_uint32)]
    for port in (1, 2):
        gpu.PORT = port
        for reg in (0x81, 0x82, 0x83):
            buf = (ctypes.c_uint8 * 7)()
            info = b._info(reg, buf, 7)
            unk = ctypes.c_uint32(0)
            st = rd(b.gpu, ctypes.byref(info), ctypes.byref(unk))
            out.append(f"port {port} reg 0x{reg:02X} status {st}: {bytes(buf).hex(' ')}")
except Exception as e:  # noqa: BLE001
    out.append(f"ERROR {e!r}")
text = "\n".join(out)
print(text)
with open(os.path.join(HERE, "tools", "gpu_probe2.txt"), "w") as f:
    f.write(text)
