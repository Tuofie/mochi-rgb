"""Read-only: what NVIDIA's own NVML library reports about the GPU fans."""
import ctypes
import os

nvml = ctypes.WinDLL(os.path.join(os.environ["SystemRoot"], "System32", "nvml.dll"))
print("init", nvml.nvmlInit_v2())
h = ctypes.c_void_p()
print("handle", nvml.nvmlDeviceGetHandleByIndex_v2(0, ctypes.byref(h)))
name = ctypes.create_string_buffer(96)
nvml.nvmlDeviceGetName(h, name, 96)
print("name", name.value.decode())
n = ctypes.c_uint()
print("fan count rc", nvml.nvmlDeviceGetNumFans(h, ctypes.byref(n)), "fans", n.value)
for i in range(n.value):
    sp, tgt, pol = ctypes.c_uint(), ctypes.c_uint(), ctypes.c_uint()
    a = nvml.nvmlDeviceGetFanSpeed_v2(h, i, ctypes.byref(sp))
    b = nvml.nvmlDeviceGetTargetFanSpeed(h, i, ctypes.byref(tgt))
    c = nvml.nvmlDeviceGetFanControlPolicy_v2(h, i, ctypes.byref(pol))
    print(f"fan {i}: speed {sp.value}% (rc {a}) target {tgt.value}% (rc {b}) policy {pol.value} (rc {c})")
lo, hi = ctypes.c_uint(), ctypes.c_uint()
print("min/max rc", nvml.nvmlDeviceGetMinMaxFanSpeed(h, ctypes.byref(lo), ctypes.byref(hi)), lo.value, hi.value)
t = ctypes.c_uint()
nvml.nvmlDeviceGetTemperature(h, 0, ctypes.byref(t))
print("temp", t.value)
nvml.nvmlShutdown()
