"""How each lighting device reaches the PC, in words for the window ("Wireless · LIGHTSPEED receiver ·
plugged straight into the PC"). Read from Windows' device tree; no device is opened."""
import re

from hid_win import route

LOGI_RECEIVERS = {0xC547: "LIGHTSPEED receiver", 0xC539: "LIGHTSPEED receiver", 0xC53A: "LIGHTSPEED receiver",
                  0xC53F: "LIGHTSPEED receiver", 0xC545: "LIGHTSPEED receiver", 0xC541: "LIGHTSPEED receiver",
                  0xC548: "Bolt receiver", 0xC52B: "Unifying receiver"}
DONGLES = {(0x046D, 0x0AB5)}          # headsets with their own wireless dongle (Logitech G733)


def inside_pc(vid, pid):
    """Controllers that sit inside the case on a motherboard USB header (or on the board itself)."""
    return (vid == 0x0B05 and pid in (0x19AF, 0x1AA6, 0x1939, 0x18F3)) or \
           (vid == 0x1E71 and (0x2000 <= pid <= 0x20FF or 0x3000 <= pid <= 0x30FF)) or \
           (vid == 0x1B1C and pid in (0x0C0B, 0x0C1A, 0x0C10, 0x1D00, 0x0C1C, 0x0C2A, 0x0C3F))   # Corsair fan hubs


def usb(info):
    r = route(info.path)
    if r and r["bus"] == "bluetooth":
        return "Bluetooth"
    if inside_pc(info.vid, info.pid) or (r and r["built_in"]):
        return "Inside the PC · " + ("built into the motherboard" if info.vid == 0x0B05 else "internal USB header")
    where = "" if not r else (" · through a USB hub" if r["hubs"] else " · plugged straight into the PC")
    if info.vid == 0x046D and info.pid in LOGI_RECEIVERS:
        return f"Wireless · {LOGI_RECEIVERS[info.pid]}{where}"
    if (info.vid, info.pid) in DONGLES or re.search(r"receiver|dongle|wireless", info.product or "", re.I):
        return f"Wireless · USB dongle{where}"
    return f"USB cable{where}"
