"""Supervised test: set both Corsair sticks to green (temporary direct buffer).
Nothing is saved to the sticks; a restart brings back their usual lighting."""
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
out = []
try:
    import ram
    import smbus
    bus = smbus.SMBus()
    for stick in ram.find(bus):
        try:
            stick.apply("Static", (0, 255, 0), 100)
            out.append(f"{stick.name}: green sent")
        except OSError as e:
            out.append(f"{stick.name}: {e}")
    bus.close()
except Exception as e:  # noqa: BLE001
    out.append(f"ERROR {e!r}")
with open(os.path.join(HERE, "tools", "ram_test.txt"), "w") as f:
    f.write("\n".join(out))
