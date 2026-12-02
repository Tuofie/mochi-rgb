"""Read-only: GPU handle from PNY's Nvpower_GetPhysicalGPUs, then I2C reads with several argument forms."""
import ctypes
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import gpu  # noqa: E402

out = []
w = ctypes.WinDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
out.append(f"init {w.Nvpower_Initialize()}")
handles = (ctypes.c_void_p * 64)()
count = ctypes.c_uint32(0)
st = w.Nvpower_GetPhysicalGPUs(ctypes.byref(count), ctypes.byref(handles))
out.append(f"GetPhysicalGPUs status {st} count {count.value} first {handles[0]}")
nv = gpu.NvI2C()
out.append(f"nvapi handle {nv.gpu}")
h = 0  # PNY's helper may address GPUs by number
fn = w.Nvpower_I2CReadEx_many
fn.restype = ctypes.c_int
for port in (1, 2):
    gpu.PORT = port
    for form in ("ptr-u32", "count-1"):
        buf = (ctypes.c_uint8 * 7)()
        info = nv._info(0x82, buf, 7)
        if form == "ptr-u32":
            third = ctypes.byref(ctypes.c_uint32(0))
        else:
            third = ctypes.c_uint32(1)
        st = fn(ctypes.c_void_p(h), ctypes.byref(info), third)
        out.append(f"port {port} {form}: status {st} data {bytes(buf).hex(' ')}")
print("\n".join(out))
