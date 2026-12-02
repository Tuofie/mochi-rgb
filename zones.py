"""Zones: the separately controllable areas of every device.

Each adapter gets a list of zones [(name, first_led, led_count), ...] covering its LEDs.
Settings per device (settings["tune"][device]) may hold:
  effect, color, color2, brightness, speed        the device's own look
  zones: {zone name: {effect, color, color2, brightness, speed, off}}
  leds:  [hex or None per LED]                    single LEDs painted their own color
Anything not set falls back: LED -> zone -> device -> the main Lighting settings.
"""

# NZXT HUE 2 accessory ids -> (name, LEDs). From the HUE 2 accessory list used by CAM.
NZXT_ACCESSORIES = {
    0x01: ("HUE+ LED strip", 10), 0x02: ("Aer RGB 1", 8), 0x04: ("LED strip 300 mm", 10),
    0x05: ("LED strip 250 mm", 8), 0x06: ("LED strip 200 mm", 6), 0x08: ("Cable comb", 14),
    0x09: ("Underglow 300 mm", 15), 0x0A: ("Underglow 200 mm", 10), 0x0B: ("Aer RGB 2 120 mm", 8),
    0x0C: ("Aer RGB 2 140 mm", 8), 0x10: ("Kraken X3 ring", 8), 0x11: ("Kraken X3 logo", 1),
    0x13: ("F120 RGB", 18), 0x14: ("F140 RGB", 18), 0x15: ("F120 RGB Duo", 20),
    0x16: ("F140 RGB Duo", 20), 0x17: ("F120 RGB Core", 8), 0x18: ("F140 RGB Core", 8),
    0x19: ("F120 RGB Core", 8), 0x1A: ("F140 RGB Core", 8), 0x1D: ("F360 RGB Core", 24),
    0x1E: ("Kraken ring", 24),
}


def even(names, total):
    """Split `total` LEDs evenly into the named zones."""
    out, start = [], 0
    for i, name in enumerate(names):
        count = total // len(names) + (1 if i < total % len(names) else 0)
        out.append((name, start, count))
        start += count
    return out


def zone_of(zones, i):
    for name, start, count in zones:
        if start <= i < start + count:
            return name, start, count
    return None, 0, 1
