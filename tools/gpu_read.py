"""Read the GPU light state exactly like VelocityX does when its lighting page opens.

Nvpower_I2CWriteEx_many(gpu_index, speed_khz, address, register, data, length)
Nvpower_I2CReadEx_many (gpu_index, speed_khz, address, register, buffer, length)
VelocityX writes 7 zero bytes to register 0x82 and then reads 7 bytes back from it.
"""
import ctypes
import os

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
w = ctypes.CDLL(os.path.join(HERE, "vendor", "NVpower_wrapper.dll"))
print("Initialize", w.Nvpower_Initialize())
n = ctypes.c_int()
print("GetPhysicalGPUs", w.Nvpower_GetPhysicalGPUs(ctypes.byref(n)), "count", n.value)
for reg in (0x82, 0x83):
    z = (ctypes.c_ubyte * 7)()
    rw = w.Nvpower_I2CWriteEx_many(0, 100, 0x60, reg, z, 7)
    buf = (ctypes.c_ubyte * 7)()
    rr = w.Nvpower_I2CReadEx_many(0, 100, 0x60, reg, buf, 7)
    print(f"reg 0x{reg:02X}: write rc {rw}, read rc {rr}, data {bytes(buf).hex(' ')}")
