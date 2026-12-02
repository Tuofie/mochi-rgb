"""Original device pictures, read from the vendor apps already installed on this PC.

Nothing is copied into Mochi RGB: each picture is read in place (G HUB's downloaded device assets,
SteelSeries GG's device images, PNY VelocityX's lighting page) together with where the lights sit
on it, so the window can glow your live colours over the real device like those apps do.
If an app isn't installed, the device simply uses Mochi's own drawing.

These pictures belong to Logitech, SteelSeries and PNY. They're shown from the user's own installed
copies; a public release of Mochi RGB must not ship them without permission.
"""
import glob
import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
CACHE = os.path.join(HERE, "data", "vendor_cache")      # local only (VelocityX's picture lives in a DLL)


def _png_size(path):
    with open(path, "rb") as f:
        head = f.read(32)
    return struct.unpack(">II", head[16:24])


def _webp_size(path):
    with open(path, "rb") as f:
        d = f.read(40)
    if d[12:16] == b"VP8X":
        return 1 + int.from_bytes(d[24:27], "little"), 1 + int.from_bytes(d[27:30], "little")
    if d[12:16] == b"VP8L":
        b = int.from_bytes(d[21:25], "little")
        return (b & 0x3FFF) + 1, ((b >> 14) & 0x3FFF) + 1
    return struct.unpack("<HH", d[26:30])[0] & 0x3FFF, struct.unpack("<HH", d[28:32])[0] & 0x3FFF


def _size(path):
    return _webp_size(path) if path.lower().endswith(".webp") else _png_size(path)


_pnp_names = None


def _windows_device_named(text):
    """Is a connected device's Windows name containing `text` (e.g. 'G733 K/DA')?"""
    global _pnp_names
    if _pnp_names is None:
        import subprocess
        r = subprocess.run(["powershell", "-NoProfile", "-Command",
                            "(Get-PnpDevice -PresentOnly | Where-Object FriendlyName -like '*G733*').FriendlyName"],
                           capture_output=True, text=True, creationflags=0x08000000, timeout=30)
        _pnp_names = r.stdout
    return text.lower() in _pnp_names.lower()


def g733(dev):
    """G HUB: the headset picture in your edition + the exact outline of each light zone."""
    folders = glob.glob(r"C:\ProgramData\LGHUB\depots\*\g733_0ab5")
    if not folders:
        return None
    folder = folders[0]
    edition = "lol" if _windows_device_named("K/DA") else "black"     # the K/DA (League) edition
    for ed in (edition, "black", "white", "blue", "lilac"):
        img, meta = os.path.join(folder, f"front_{ed}.png"), os.path.join(folder, f"metadata_{ed}.json")
        if os.path.exists(img) and os.path.exists(meta):
            break
    else:
        return None
    w, h = _size(img)
    m = json.load(open(meta, encoding="utf-8"))["images"][0]
    scale = w / m["origin"]["width"]
    overlays = []
    order = {"ZONE_TOP": 0, "ZONE_BOTTOM": 1}
    for z in m.get("zones", []):
        i = order.get(z["id"], len(overlays))
        for comp in z.get("components", []):
            for r in comp.get("renderings", []):
                if r.get("type") == "path" and i < len(dev.zones):
                    o = {"type": "path", "d": r["d"], "scale": scale, "led": dev.zones[i][1], "zone": dev.zones[i][0]}
                    defs = r.get("defs") or {}
                    mask, grad = defs.get("mask", {}).get("circle"), defs.get("gradient")
                    if mask and grad:      # G HUB's radial fade: only the glowing band of the zone shows
                        o["fade"] = {"cx": mask["cx"], "cy": mask["cy"], "r": mask["r"],
                                     "stops": [(s["offset"], s.get("opacity", 1)) for s in grad.get("stopColors", [])]}
                    overlays.append(o)
    # light editions: the colour tints the white plastic; black: the colour glows on it
    blend = "screen" if ed == "black" else "multiply"
    return {"src": img, "w": w, "h": h, "by": "Logitech G HUB", "overlays": overlays, "blend": blend}


def arctis5(dev):
    """The known GG photo, showing the left earcup with the microphone and cable."""
    img = r"C:\ProgramData\SteelSeries\GG\apps\engine\assets\loadoutImages\devices\arctis_5.webp"
    if not os.path.exists(img):
        return None
    w, h = _size(img)
    if (w, h) == (329, 500):
        return {"src": img, "w": w, "h": h, "by": "SteelSeries GG", "overlays": []}
    return None


def pny_gpu(dev):
    """VelocityX's RTX 40 lighting picture + its light-bar mask and LED positions."""
    img = os.path.join(CACHE, "pny_4070ti.png")
    mask = os.path.join(CACHE, "pny_4070ti_mask.svg")
    if not (os.path.exists(img) and os.path.exists(mask)):
        src = os.path.join(HERE, "tools", "vx_res")
        a = os.path.join(src, "styles_projects_led_4070ti-4070tisuper-4080-4080super-4090.png")
        b = os.path.join(src, "styles_projects_led_mask-4070ti-4070tisuper-4080-4080super-4090.svg")
        if not (os.path.exists(a) and os.path.exists(b)):
            return None
        os.makedirs(CACHE, exist_ok=True)
        open(img, "wb").write(open(a, "rb").read())
        open(mask, "wb").write(open(b, "rb").read())
    w, h = _size(img)
    import re
    paths = re.findall(r'd="([^"]+)"', open(mask, encoding="utf-8").read())
    s = w / 898                                    # VelocityX lays its LEDs out on an 898-wide grid
    # Its light mask is drawn 20 grid units above where its SVG file puts it (measured on its picture: shifted up,
    # the "X" sits exactly on the white slats between the fans and the second path on the XLR8 badge).
    x_mask = [{"d": paths[0], "scale": s, "dy": -20 * s}]
    badge = [{"d": paths[1], "scale": s, "dy": -20 * s}] if len(paths) > 1 else []
    # VelocityX's own 14-light preview says which LED lights which part: each arm of the X in thirds, inner to
    # outer = LED 1, 2, 3 (preview centres at x 396 / 377 / 357 on the left arms, 502 / 521 / 541 on the right),
    # and the badge in halves (LED 3 left, LED 2 right). The middle fan (centre 449.7, 228, radius 60) hides the
    # X's middle. Only the white slats take the colour (multiply); the dark shroud between them stays dark.
    rect = lambda x0, x1: [x0 * s, 0, x1 * s, h]                                    # noqa: E731
    hole = [449.7 * s, 228 * s, 60 * s]
    parts = [(0, x_mask, rect(386.5, 511.5), hole), (1, x_mask, rect(367, 386.5), None),
             (1, x_mask, rect(511.5, 531), None), (2, x_mask, rect(0, 367), None), (2, x_mask, rect(531, 898), None)]
    if badge:
        parts += [(2, badge, rect(0, 399), None), (1, badge, rect(399, 898), None)]
    overlays = [{"type": "region", "clip": clip, "rect": r, "hole": hl, "led": led, "zone": dev.zones[led][0]}
                for led, clip, r, hl in parts if led < len(dev.zones)]
    return {"src": img, "w": w, "h": h, "by": "PNY VelocityX", "overlays": overlays}


def art_for(dev):
    try:
        if dev.name.startswith("Logitech G733"):
            return g733(dev)
        if dev.name.startswith("SteelSeries Arctis 5"):
            return arctis5(dev)
        if dev.kind == "gpu":
            return pny_gpu(dev)
    except Exception:  # noqa: BLE001 - no picture is fine: Mochi's drawing is used
        return None
    return None
