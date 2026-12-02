"""Read-only check of the GPU lighting chip (needs admin). Writes results to gpu_probe.txt."""
import ctypes
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import gpu  # noqa: E402

out = []
try:
    b = gpu.NvI2C()
    out.append(f"admin: {bool(ctypes.windll.shell32.IsUserAnAdmin())}")
    for port in (1, 2, 0, 3):
        gpu.PORT = port
        for reg in (0x81, 0x82, 0x83):
            try:
                out.append(f"port {port} reg 0x{reg:02X}: {b.read(reg, 7).hex(' ')}")
            except OSError as e:
                out.append(f"port {port} reg 0x{reg:02X}: {e}")
except Exception as e:  # noqa: BLE001
    out.append(f"ERROR {e!r}")
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "gpu_probe.txt"), "w") as f:
    f.write("\n".join(out))
