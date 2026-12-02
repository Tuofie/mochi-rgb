"""Supervised test: G715 + G733 static green (not saved to the devices)."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import logitech  # noqa: E402

for d in logitech.find_all():
    try:
        d.apply("Static", (0, 255, 0), 100)
        print(d.name, "green sent")
    except OSError as e:
        print(d.name, "ERROR", e)
    finally:
        d.d.close()
