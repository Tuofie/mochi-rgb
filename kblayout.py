"""Where each key sits on a keyboard, and how Windows / Logitech / G HUB number the keys.

Keys are named by their HID usage (the standard USB keyboard code: A = 0x04, Esc = 0x29 ...).
POS gives each key's centre on a standard full-size board, in key widths (x) and rows (y).
"""
# (row y, [(HID usage or None for a gap, width in keys), ...]) on a standard ANSI full-size board
_ROWS = [
    (0.0, [(0x29, 1), (None, 1), (0x3A, 1), (0x3B, 1), (0x3C, 1), (0x3D, 1), (None, .5), (0x3E, 1), (0x3F, 1),
           (0x40, 1), (0x41, 1), (None, .5), (0x42, 1), (0x43, 1), (0x44, 1), (0x45, 1), (None, .25), (0x46, 1),
           (0x47, 1), (0x48, 1)]),
    (1.25, [(0x35, 1), (0x1E, 1), (0x1F, 1), (0x20, 1), (0x21, 1), (0x22, 1), (0x23, 1), (0x24, 1), (0x25, 1),
            (0x26, 1), (0x27, 1), (0x2D, 1), (0x2E, 1), (0x2A, 2), (None, .25), (0x49, 1), (0x4A, 1), (0x4B, 1),
            (None, .25), (0x53, 1), (0x54, 1), (0x55, 1), (0x56, 1)]),
    (2.25, [(0x2B, 1.5), (0x14, 1), (0x1A, 1), (0x08, 1), (0x15, 1), (0x17, 1), (0x1C, 1), (0x18, 1), (0x0C, 1),
            (0x12, 1), (0x13, 1), (0x2F, 1), (0x30, 1), (0x31, 1.5), (None, .25), (0x4C, 1), (0x4D, 1), (0x4E, 1),
            (None, .25), (0x5F, 1), (0x60, 1), (0x61, 1), (0x57, 1)]),
    (3.25, [(0x39, 1.75), (0x04, 1), (0x16, 1), (0x07, 1), (0x09, 1), (0x0A, 1), (0x0B, 1), (0x0D, 1), (0x0E, 1),
            (0x0F, 1), (0x33, 1), (0x34, 1), (0x28, 2.25), (None, 3.5), (0x5C, 1), (0x5D, 1), (0x5E, 1)]),
    (4.25, [(0xE1, 2.25), (0x1D, 1), (0x1B, 1), (0x06, 1), (0x19, 1), (0x05, 1), (0x11, 1), (0x10, 1), (0x36, 1),
            (0x37, 1), (0x38, 1), (0xE5, 2.75), (None, 1.25), (0x52, 1), (None, 1.25), (0x59, 1), (0x5A, 1),
            (0x5B, 1), (0x58, 1)]),
    (5.25, [(0xE0, 1.25), (0xE3, 1.25), (0xE2, 1.25), (0x2C, 6.25), (0xE6, 1.25), (0xE7, 1.25), (0x65, 1.25),
            (0xE4, 1.25), (None, .25), (0x50, 1), (0x51, 1), (0x4F, 1), (None, .25), (0x62, 2), (0x63, 1)]),
]
POS = {}
for _y, _keys in _ROWS:
    _x = 0.0
    for _usage, _w in _keys:
        if _usage is not None:
            POS[_usage] = (_x + _w / 2, _y)
        _x += _w
POS[0x64] = (1.75, 4.25)      # ISO: the extra key left of Z
POS[0x32] = (13.25, 3.25)     # ISO: the # key beside Enter


def logitech_usage(kid):
    """A Logitech per-key light id -> HID usage, or None for lights that aren't keys (logo, edges, media).
    Logitech numbers keys 3 below their HID usage (A = 0x01 is HID 0x04, Esc = 0x26 is HID 0x29): the G715
    answers to 0x00..0x4F and 0x61..0x6F, and 0x50..0x60 (HID 0x53..0x63) is exactly the number pad it lacks."""
    if 0x01 <= kid <= 0x62:
        return kid + 3
    if 0x68 <= kid <= 0x6F:            # Logitech numbers the eight modifier keys 0x68..0x6F (HID 0xE0..0xE7)
        return kid + 0x78
    return None


def key_positions(ids, usage_of=logitech_usage):
    """Each light's place on the board, (x, y) both 0..1, in the order of `ids`. Lights that aren't keys
    (edge strips, logo, media keys) go along the top edge, spread evenly, so effects still flow over them."""
    known = [POS[u] for u in (usage_of(k) for k in ids) if u in POS]
    if not known:
        return [(i / max(1, len(ids) - 1), 0.5) for i in range(len(ids))]
    x0, x1 = min(p[0] for p in known), max(p[0] for p in known)
    y1 = max(p[1] for p in known)
    others = [k for k in ids if usage_of(k) not in POS]
    out = []
    for k in ids:
        u = usage_of(k)
        if u in POS:
            x, y = POS[u]
            out.append(((x - x0) / max(1e-6, x1 - x0), y / max(1e-6, y1)))
        else:
            out.append((others.index(k) / max(1, len(others) - 1), 0.0))
    return out


# Windows virtual-key code -> HID usage (which key was pressed, for effects that answer key presses)
VK_TO_USAGE = {**{0x41 + i: 0x04 + i for i in range(26)},                  # A..Z
               **{0x31 + i: 0x1E + i for i in range(9)}, 0x30: 0x27,         # 1..9, 0
               **{0x70 + i: 0x3A + i for i in range(12)},                    # F1..F12
               **{0x61 + i: 0x59 + i for i in range(9)}, 0x60: 0x62,         # numpad 1..9, 0
               0x0D: 0x28, 0x1B: 0x29, 0x08: 0x2A, 0x09: 0x2B, 0x20: 0x2C, 0xBD: 0x2D, 0xBB: 0x2E, 0xDB: 0x2F,
               0xDD: 0x30, 0xDC: 0x31, 0xBA: 0x33, 0xDE: 0x34, 0xC0: 0x35, 0xBC: 0x36, 0xBE: 0x37, 0xBF: 0x38,
               0x14: 0x39, 0x2C: 0x46, 0x91: 0x47, 0x13: 0x48, 0x2D: 0x49, 0x24: 0x4A, 0x21: 0x4B, 0x2E: 0x4C,
               0x23: 0x4D, 0x22: 0x4E, 0x27: 0x4F, 0x25: 0x50, 0x28: 0x51, 0x26: 0x52, 0x90: 0x53, 0x6F: 0x54,
               0x6A: 0x55, 0x6D: 0x56, 0x6B: 0x57, 0x6E: 0x63, 0xE2: 0x64, 0x5D: 0x65,
               0xA2: 0xE0, 0xA0: 0xE1, 0xA4: 0xE2, 0x5B: 0xE3, 0xA3: 0xE4, 0xA1: 0xE5, 0xA5: 0xE6, 0x5C: 0xE7}

if __name__ == "__main__":       # self-check: every key has a place, rows line up, no two keys overlap
    assert len(POS) == len(set(POS.values())), "two keys share a place"
    assert POS[0x29] == (0.5, 0.0) and POS[0x2C] == (3.75 + 6.25 / 2, 5.25)
    assert all(u in POS for u in VK_TO_USAGE.values()), [hex(u) for u in VK_TO_USAGE.values() if u not in POS]
    assert logitech_usage(0x68) == 0xE0 and logitech_usage(160) is None and logitech_usage(0x00) is None
    assert logitech_usage(0x01) == 0x04 and logitech_usage(0x26) == 0x29 and logitech_usage(0x4F) == 0x52   # A, Esc, Up
    g715 = [*range(0x00, 0x50), *range(0x61, 0x70)]                 # the ids a G715 answers to
    assert all(POS.get(logitech_usage(k)) for k in g715 if k not in (0x00, 0x2F, 0x61) and not 0x63 <= k <= 0x67)
    xy = dict(zip(g715, key_positions(g715)))
    assert xy[0x26][0] < xy[0x37][0] < xy[0x42][0] and xy[0x26][1] == 0     # Esc, F1, F12 left to right on the top row
    print("kblayout ok:", len(POS), "keys")
