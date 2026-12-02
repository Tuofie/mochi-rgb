"""The service log (data/service.log), shared by every part of Mochi RGB.

It never grows past MAX_BYTES: the older half moves to service.log.1 (one old copy is kept),
so the log can run for months without filling the disk.
"""
import os
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
PATH = os.path.join(HERE, "data", "service.log")
MAX_BYTES = 1_000_000
_lock = threading.Lock()


def write(msg):
    line = time.strftime("%Y-%m-%d %H:%M:%S ") + str(msg).rstrip() + "\n"
    with _lock:
        try:
            os.makedirs(os.path.dirname(PATH), exist_ok=True)
            try:
                if os.path.getsize(PATH) > MAX_BYTES:
                    os.replace(PATH, PATH + ".1")
            except OSError:
                pass
            with open(PATH, "a", encoding="utf-8") as f:
                f.write(line)
        except OSError:
            pass   # a log that can't be written must never stop the lights
