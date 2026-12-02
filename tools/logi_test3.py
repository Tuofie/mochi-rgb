"""G715 per-key: SetIndividual one key at a time (skip invalid ids), then FrameEnd."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import logitech  # noqa: E402

for d in logitech.find_all():
    if "G715" not in d.name:
        d.d.close()
        continue
    h = d.d
    try:
        h.request(8, 0x5, bytes([0x01, 0x03, 0x06]))
    except OSError as e:
        print("sw control:", e)
    ok = []
    for zone in range(256):
        try:
            h.request(9, 0x1, bytes([zone, 0, 255, 0]), timeout=0.25)
            ok.append(zone)
        except OSError:
            pass
    print(f"{len(ok)} keys accepted:", ok[:10], "...", ok[-5:] if ok else "")
    for fn in (0x7,):
        try:
            print("frame end:", h.request(9, fn, bytes(16))[:4].hex(" "))
        except OSError as e:
            print("frame end:", e)
    try:
        h.request(8, 0x5, bytes([0x01, 0x03, 0x05]))
    except OSError as e:
        print("sw control 2:", e)
    h.close()
