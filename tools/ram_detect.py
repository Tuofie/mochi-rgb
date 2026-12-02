"""READ-ONLY: look for Corsair RAM lighting chips the way OpenRGB does.
Only reads registers 0x43/0x44 at 0x58-0x5F and 0x18-0x1F. Writes nothing."""
import ctypes
import os
import sys
import time

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
out = [f"admin: {bool(ctypes.windll.shell32.IsUserAnAdmin())}"]
try:
    import smbus
    bus = smbus.SMBus()
    out.append(f"identity: {bus.identity()}")
    for addr in list(range(0x58, 0x60)) + list(range(0x18, 0x20)):
        try:
            a = bus.read_byte_data(addr, 0x43)
            b = bus.read_byte_data(addr, 0x44)
            corsair = a in (0x1A, 0x1B, 0x1C) and b in (0x01, 0x03, 0x04)
            out.append(f"0x{addr:02X}: reg43=0x{a:02X} reg44=0x{b:02X} {'<- CORSAIR' if corsair else ''}")
        except OSError:
            out.append(f"0x{addr:02X}: no answer")
        time.sleep(0.01)
    bus.close()
except Exception as e:  # noqa: BLE001
    out.append(f"ERROR {e!r}")
text = "\n".join(out)
with open(os.path.join(HERE, "tools", "ram_detect.txt"), "w") as f:
    f.write(text)
