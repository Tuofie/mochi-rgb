"""Cooler-screen drawing in its own process (so it never waits on the lighting threads).

  python screen_proc.py <url>

Starts the hidden browser on <url> and then, as fast as it can:
  capture -> Q565 encode (inside the browser) -> write one frame to stdout:
      b"MQ56" + u32 LE q565 length + u32 LE png length + q565 bytes + png bytes
stdin takes one JSON line at a time with live temperatures for the page
(the NZXT CAM 'onMonitoringDataUpdate' format). The process ends when stdin closes.
"""
import json
import os
import struct
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import screen  # noqa: E402


def main():
    url = sys.argv[1]
    out = sys.stdout.buffer
    r = screen.WebRenderer(url, port=0, profile=None)
    pending = []
    alive = [True]

    def read_stdin():
        for line in sys.stdin:
            line = line.strip()
            if line:
                pending.append(line)
        alive[0] = False

    threading.Thread(target=read_stdin, daemon=True).start()
    time.sleep(1.0)
    try:
        while alive[0]:
            lines = []
            while pending:
                lines.append(pending.pop(0))
            # Sound updates arrive faster than frames: only the newest one is worth drawing.
            newest_sound = max((i for i, ln in enumerate(lines) if ln.startswith('{"audio"')), default=-1)
            for i, data in enumerate(lines):
                if data.startswith('{"audio"') and i != newest_sound:
                    continue
                json.loads(data)   # only well-formed data reaches the page
                r.ws.call("Runtime.evaluate", expression=(
                    "window.nzxt && window.nzxt.v1 && window.nzxt.v1.onMonitoringDataUpdate(" + data + ")"))
            q, png = r.frame_q565(0, with_preview=True)
            png_bytes = png.encode("ascii")
            out.write(b"MQ56" + struct.pack("<II", len(q), len(png_bytes)) + q + png_bytes)
            out.flush()
    except (OSError, ValueError):
        pass
    finally:
        r.close()


if __name__ == "__main__":
    main()
