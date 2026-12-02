"""Read-only: try both I2C request versions through PNY's helper and plain NvAPI."""
import ctypes
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import gpu  # noqa: E402

out = [f"admin: {bool(ctypes.windll.shell32.IsUserAnAdmin())}"]
w = ctypes.WinDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
w.Nvpower_Initialize()
b = gpu.NvI2C()
pny_read = w.Nvpower_I2CReadEx_many
pny_read.restype = ctypes.c_int
pny_read.argtypes = [ctypes.c_void_p, ctypes.POINTER(gpu.NV_I2C_INFO_V3), ctypes.POINTER(ctypes.c_uint32)]
for label, fn in (("pny", pny_read), ("nvapi", b._read)):
    for ver in (0x30040, 0x20038):
        for port in (1, 2):
            gpu.PORT = port
            buf = (ctypes.c_uint8 * 7)()
            info = b._info(0x82, buf, 7)
            info.version = ver
            unk = ctypes.c_uint32(0)
            st = fn(b.gpu, ctypes.byref(info), ctypes.byref(unk))
            out.append(f"{label} ver {ver:#x} port {port}: status {st} data {bytes(buf).hex(' ')}")
text = "\n".join(out)
print(text)
with open(os.path.join(HERE, "tools", "gpu_probe3.txt"), "w") as f:
    f.write(text)
