"""Mochi RGB quick actions, for Stream Dock buttons and shortcuts (no window opens).

  pythonw mochictl.pyw on | off | toggle | case-up | case-down | desk-up | desk-down
                       | next-effect | next-screen | next-headset | mic-mute

If Mochi RGB isn't running yet, it is started first (through its startup task, no prompt).
"""
import json
import subprocess
import sys
import time
import urllib.request

URL = "http://127.0.0.1:47900"


def running():
    """The service's tiny health answer (the full state can take a moment on a busy PC)."""
    try:
        urllib.request.urlopen(URL + "/api/health", timeout=3)
        return True
    except OSError:
        return False


def main():
    action = sys.argv[1] if len(sys.argv) > 1 else "toggle"
    if not running():
        subprocess.run(["schtasks", "/Run", "/TN", "MochiRGB"], capture_output=True, creationflags=0x08000000)
        for _ in range(60):
            if running():
                break
            time.sleep(0.5)
    req = urllib.request.Request(URL + "/api/action", data=json.dumps({"do": action}).encode(),
                                 headers={"Content-Type": "application/json", "X-Mochi": "1"}, method="POST")
    urllib.request.urlopen(req, timeout=15).read()


if __name__ == "__main__":
    main()
