"""G715: claim software control (0x8071 fn5), static green, then per-key green (0x8081)."""
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import logitech  # noqa: E402

for d in logitech.find_all():
    if "G715" not in d.name:
        d.d.close()
        continue
    h = d.d
    try:
        r = h.request(8, 0x5, bytes([0x01, 0x03, 0x06]))
        print("sw control:", r[:6].hex(" "))
    except OSError as e:
        print("sw control:", e)
    try:
        d.apply("Static", (0, 255, 0), 100)
        print("static green sent")
    except OSError as e:
        print("static:", e)
    time.sleep(0.5)
    try:
        for start in range(0, 256, 64):
            ranges = b""
            for s in range(start, min(start + 64, 256), 22):
                ranges += bytes([s, min(s + 21, 255), 0, 255, 0])
            for i in range(0, len(ranges), 15):
                h.request(9, 0x5, ranges[i:i + 15])
        h.request(9, 0x7, bytes(16))
        print("per-key green sent")
    except OSError as e:
        print("per-key:", e)
    h.close()
