"""Supervised NZXT test (CAM must be closed): read channels, ring green, fan-controller lights green."""
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import kraken  # noqa: E402
import nzxt_fans  # noqa: E402

GREEN = [(0, 255, 0)]
k = kraken.Kraken.find()[0]
try:
    k.open()
    print("kraken accessories:", {ch: [hex(a) for a in ids] for ch, ids in k.accessories().items()})
    print("ring channel:", k.ring_channel())
    k.ring_direct(GREEN)
    print("ring green sent (direct)")
except OSError as e:
    print("kraken ERROR", e)
finally:
    k.close()

for fc in nzxt_fans.FanController.find():
    try:
        fc.open()
        time.sleep(0.5)
        print("fans:", fc.status())
        acc = fc.accessories()
        print("fan controller accessories:", {ch: [hex(a) for a in ids] for ch, ids in acc.items()})
        for ch, ids in acc.items():
            if ids:
                fc.channel_direct(ch, GREEN, 40)
                print(f"channel {ch} green sent")
    except OSError as e:
        print("fan controller ERROR", e)
    finally:
        fc.close()
