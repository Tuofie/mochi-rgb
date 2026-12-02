"""Hardware inventory and lighting control status for devices Windows reports.

Mochi RGB reads USB HID descriptors with zero access, Windows component inventory, the local
OpenRGB SDK, and optionally light discovery replies on the local network. It sends no lighting
commands. Each row includes its source, confidence, how it reaches the PC, and a status:

  working      a matching lighting adapter is attached in Mochi RGB
  supported    a known direct model or a provider's LED inventory, without an attached adapter
  detected     inventory only, with no confirmed lighting provider

This is what lets Mochi RGB tell people on other PCs which of their devices it can light up.
"""
import json
import struct
import subprocess

import links
from hid_win import enumerate_hid

# Brands that make RGB gear, by USB vendor id.
BRANDS = {
    0x046D: "Logitech", 0x1532: "Razer", 0x1B1C: "Corsair", 0x1038: "SteelSeries", 0x0951: "HyperX",
    0x03F0: "HP", 0x0B05: "ASUS", 0x1E71: "NZXT", 0x1462: "MSI", 0x048D: "Gigabyte (ITE)",
    0x1044: "Gigabyte", 0x2516: "Cooler Master", 0x264A: "Thermaltake", 0x3842: "EVGA", 0x0CF2: "Lian Li",
    0x1E7D: "Roccat", 0x258A: "Glorious", 0x31E3: "Wooting", 0x04D9: "Ducky", 0x0FD9: "Elgato",
    0x3434: "Keychron", 0x2433: "Asetek", 0x1A2C: "Redragon", 0x320F: "Glorious", 0x0738: "Mad Catz",
    0x1EA7: "Sharkoon", 0x2EA8: "Lian Li", 0x3633: "Endgame Gear",
}

# Models Mochi RGB drives: (vendor id, product id) -> (model, the name it has in the Devices list).
# None: a shared receiver whose connected peripheral needs identification by an attached adapter.
SUPPORTED = {
    (0x0B05, 0x19AF): ("ASUS Aura motherboard lighting", "ASUS motherboard"),
    (0x1532, 0x0099): ("Razer Basilisk V3", "Razer Basilisk V3"),
    (0x1532, 0x0F1D): ("Razer Mouse Bungee V3 Chroma", "Razer Mouse Bungee V3 Chroma"),
    (0x1532, 0x0257): ("Razer Huntsman Mini", "Razer Huntsman Mini"),
    (0x16D5, 0x2A08): ("Nollie8 (fan lights)", "Nollie8"), (0x16D5, 0x1F01): ("Nollie8 (fan lights)", "Nollie8"),
    (0x16D2, 0x1F01): ("Nollie8 (fan lights)", "Nollie8"), (0x16D5, 0x2C08): ("Prism 8 (fan lights)", "Prism 8"),
    (0x3A59, 0x92A8): ("Nollie8 Plus (fan lights)", "Nollie8 Plus"),
    (0x1038, 0x12AA): ("SteelSeries Arctis 5", "SteelSeries Arctis 5"),
    (0x1038, 0x1250): ("SteelSeries Arctis 5", "SteelSeries Arctis 5"),
    (0x046D, 0x0AB5): ("Logitech G733 headset", "Logitech G733"),
    (0x046D, 0xC547): ("Logitech LIGHTSPEED receiver", None),
    (0x046D, 0xC347): ("Logitech G715 keyboard", "Logitech G715"),
    (0x1E71, 0x3012): ("NZXT Kraken Elite (screen, pump, ring)", "NZXT Kraken ring"),
    (0x1E71, 0x2011): ("NZXT RGB & Fan Controller", "NZXT fans & strips"),
}
for _pid, (_model, _ch) in {0x0C0B: ("Corsair Lighting Node Pro", 2), 0x0C1A: ("Corsair Lighting Node Core", 1),
                            0x0C10: ("Corsair Commander Pro", 2), 0x1D00: ("Corsair Obsidian 1000D", 2)}.items():
    SUPPORTED[(0x1B1C, _pid)] = (f"{_model} (fan lights)", _model)      # Corsair fan / strip hubs
for _pid in (0x1AA6, 0x1939, 0x18F3):     # other generations of the ASUS on-board Aura controller
    SUPPORTED[(0x0B05, _pid)] = ("ASUS Aura motherboard lighting", "ASUS motherboard")
QUADCAST_IDS = {(0x03F0, pid) for pid in (0x028C, 0x0294, 0x0F8B, 0x068C, 0x048C, 0x0D8B)} | {(0x0951, 0x171F)}
SUPPORTED.update({key: ("HyperX QuadCast S", "HyperX QuadCast S") for key in QUADCAST_IDS})

# Receivers, hubs and dongles that have no lights of their own.
QUIET = {(0x046D, 0xC52B), (0x046D, 0xC539), (0x046D, 0xC53A), (0x046D, 0xC548), (0x1532, 0x0094)}
WORKER_DEVICES = {(0x1E71, 0x3012): "cooler", (0x1E71, 0x2011): "fans"}  # worker owns the HID handle

GPU_VENDORS = {"196E": "PNY", "1043": "ASUS", "1462": "MSI", "1458": "Gigabyte", "3842": "EVGA",
               "19DA": "Zotac", "1569": "Palit", "10B0": "Gainward", "1B4C": "Galax / KFA2", "1682": "XFX",
               "1DA2": "Sapphire", "148C": "PowerColor", "1849": "ASRock", "10DE": "NVIDIA", "1002": "AMD"}


def _windows_parts():
    """Graphics cards, memory sticks and the motherboard, as Windows reports them (no admin)."""
    ps = ("[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);$o=@{};"
          "try {$o.gpu=@(Get-CimInstance Win32_VideoController -ErrorAction Stop | Select-Object Name,PNPDeviceID)} catch {};"
          "try {$o.ram=@(Get-CimInstance Win32_PhysicalMemory -ErrorAction Stop | Select-Object Manufacturer,PartNumber,Capacity,DeviceLocator)} catch {};"
          "try {$o.board=@(Get-CimInstance Win32_BaseBoard -ErrorAction Stop | Select-Object Manufacturer,Product)} catch {};"
          "$o | ConvertTo-Json -Depth 3 -Compress")
    try:
        r = subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", ps], capture_output=True,
                           encoding="utf-8-sig",
                           creationflags=0x08000000, timeout=40)
        parts = json.loads(r.stdout or "{}") if not r.returncode else {}
        return parts if isinstance(parts, dict) else {}
    except (OSError, ValueError, subprocess.SubprocessError):
        return {}


def _text(value):
    return value.strip() if isinstance(value, str) else ""


def scan(devs=(), network=True):
    devs = tuple(devs)
    have = {d.name: d for d in devs}
    found, seen, listed = [], set(), set()
    sources = {"usb": "ok", "windows": "ok", "openrgb": "unavailable", "network": "skipped"}

    def add(source, confidence, **item):
        if item.get("device"):
            listed.add(item["device"])
        found.append({"source": source, "confidence": confidence, **item})

    def usb_link(info):
        try:
            return links.usb(info)
        except OSError:
            sources["usb"] = "partial"
            return "USB HID"

    # 1. Windows HID metadata. An attached adapter supplies the paired peripheral identity.
    try:
        hid_items = enumerate_hid()
    except OSError:
        hid_items = ()
        sources["usb"] = "failed"
    usb_ids = {d.name: d.usb_ids() for d in devs}
    # The mic can also advertise an ancillary HID PID with no lighting reports.
    quadcast_lighting = {(i.vid, i.pid) for i in hid_items if (i.vid, i.pid) in QUADCAST_IDS
                         and i.interface == 0 and i.feat_len >= 65}
    for info in hid_items:
        key = (info.vid, info.pid)
        if key in seen or key in QUIET:
            continue
        brand, usb_id = BRANDS.get(info.vid, "USB HID"), f"{info.vid:04X}:{info.pid:04X}"
        if key in SUPPORTED:
            model, shown_as = SUPPORTED[key]
            if key in QUADCAST_IDS:
                brand = "HyperX"
                if key not in quadcast_lighting:
                    if not quadcast_lighting and not any(f["name"] == model for f in found):
                        add("usb", "inventory", name=model, brand=brand, kind="usb", status="detected", id=usb_id,
                            link=usb_link(info), note="Windows did not expose the microphone's lighting interface.")
                    continue
            seen.add(key)
            if shown_as is None:
                users = [d for d in devs if key in usb_ids[d.name]]
                for d in users:
                    if d.name not in listed:
                        add("usb", "adapter", name=d.name, brand=brand, kind="usb", status="working", id=usb_id,
                            device=d.name, link=d.link or usb_link(info))
                if not users:
                    add("usb", "inventory", name=model, brand=brand, kind="usb", status="detected", id=usb_id,
                        link=usb_link(info), note="Switch on the paired peripheral to identify it.")
                continue
            dev = have.get(shown_as)
            worker_match = dev and key in WORKER_DEVICES and dev.kind == WORKER_DEVICES[key] and getattr(dev, "w", None)
            if dev and key not in usb_ids[dev.name] and not worker_match:
                dev = None
            if dev and dev.name in listed:
                continue
            if dev and key in ((0x046D, 0xC347), (0x046D, 0x0AB5)):
                model = dev.name
            add("usb", "adapter" if dev else "exact_model", name=model, brand=brand, kind="usb",
                status="working" if dev else "supported", id=usb_id, device=dev.name if dev else None,
                link=(dev.link if dev else "") or usb_link(info))
        else:
            name = _text(info.product)
            if not name or not info.vid:   # unnamed and virtual HID collections rarely identify a peripheral
                continue
            seen.add(key)
            if info.vid in BRANDS and not name.lower().startswith(brand.split()[0].lower()):
                name = f"{brand} {name}"
            add("usb", "inventory", name=name, brand=brand, kind="usb", status="detected", id=usb_id, link=usb_link(info))

    raw_parts = _windows_parts()
    parts = {}
    for category in ("gpu", "ram", "board"):
        rows = raw_parts.get(category)
        if isinstance(rows, list):
            parts[category] = [row for row in rows if isinstance(row, dict)]
            if len(parts[category]) != len(rows):
                sources["windows"] = "partial"
    if len(parts) < 3:
        sources["windows"] = "partial" if parts else "failed"

    # 2. Graphics card(s)
    pny_name = None
    gpu_dev = next((d for d in devs if d.kind == "gpu" and getattr(d, "g", None)), None)
    for g in parts.get("gpu") or []:
        pnp = _text(g.get("PNPDeviceID")).upper()
        if not pnp.startswith("PCI\\") or "VEN_1414" in pnp:      # skip Microsoft's virtual adapters
            continue
        sub = pnp.split("SUBSYS_")[1][4:8] if "SUBSYS_" in pnp else ""
        maker = GPU_VENDORS.get(sub, "")
        name = _text(g.get("Name")) or "Graphics card"
        if maker == "PNY" and pny_name is None:
            from pny_gpu import pny_card
            try:
                pny_name = pny_card() or ""
            except (OSError, ValueError, AttributeError, TypeError):
                pny_name = ""
                sources["windows"] = "partial"
        eligible = maker == "PNY" and "VEN_10DE" in pnp and name == pny_name
        dev = gpu_dev if eligible else None
        status = "working" if dev else "supported" if eligible else "detected"
        add("windows", "adapter" if dev else "exact_model" if eligible else "inventory",
            name=f"{maker} {name}" if maker and maker not in name else name, brand=maker or "GPU", kind="gpu",
            status=status, id=sub, device=dev.name if dev else None, link=dev.link if dev else "Inside the PC · graphics card slot",
            note="Lighting uses the signed driver from PNY VelocityX." if status == "supported" else "")
        if eligible:
            pny_name = ""  # The direct adapter controls one matching card.

    # 3. Windows DIMM inventory does not identify the matching SMBus lighting controller.
    for m in parts.get("ram") or []:
        part = _text(m.get("PartNumber"))
        try:
            size = int(m.get("Capacity") or 0) // (1 << 30)
        except (TypeError, ValueError):
            size = 0
        brand = _text(m.get("Manufacturer")) or "Memory"
        locator = _text(m.get("DeviceLocator"))
        name = f"{brand} {part}".strip() + (f" · {size} GB" if size > 0 else "") + (f" ({locator})" if locator else "")
        add("windows", "inventory", name=name, brand=brand, kind="memory", status="detected", id=part,
            link="Inside the PC · memory slot", note="Windows reports this slot. Lighting is unverified.")

    # 4. Motherboard
    aura = next((f for f in found if f["source"] == "usb" and f["name"] == "ASUS Aura motherboard lighting"), None)
    boards = parts.get("board", [])
    for bd in boards:
        maker, product = _text(bd.get("Manufacturer")), _text(bd.get("Product"))
        asus = "asus" in maker.lower()
        if aura and asus and product and len(boards) == 1:
            aura["name"] = f"ASUS {product} · Aura lighting"
        else:
            brand = "ASUS" if asus else maker
            add("windows", "inventory", name=f"{brand} {product}".strip() or "Motherboard", brand=brand or "Motherboard",
                kind="motherboard", status="detected", id=product, link="Inside the PC · the motherboard",
                note="Windows reports the board model. Lighting is unverified.")

    # 5. Everything OpenRGB drives, when it runs with its SDK server on
    try:
        import openrgb
        if openrgb.available():
            from adapters import OpenRGBAdapter
            cl = openrgb.Client()
            try:
                ctrls = cl.controllers()
            finally:
                cl.close()
            sources["openrgb"] = "ok"
            for c in ctrls:
                name = c["name"] or "OpenRGB controller"
                leds = c["leds"] > 0
                dev = have.get(name)
                mine = leds and isinstance(dev, OpenRGBAdapter) and dev.c["index"] == c["index"] and dev.kind == c["kind"]
                add("openrgb", "adapter" if mine else "provider" if leds else "inventory", name=name,
                    brand=c["vendor"] or "OpenRGB", kind=c["kind"], status="working" if mine else "supported" if leds else "detected",
                    id="OpenRGB", device=name if mine else None, link="Through OpenRGB (its SDK server on this PC)",
                    note="OpenRGB reported no addressable LEDs for this entry." if not leds else "")
    except (OSError, ValueError, struct.error):
        sources["openrgb"] = "failed"

    # 6. RGB lights on the home network (only asked who they are)
    if network:
        try:
            import netlights
            for n in netlights.discover():
                add("network", "inventory", name=n["name"], brand=n["brand"], kind="network", status="detected",
                    id=n["ip"], link=f"{n['how']} · {n['ip']}")
            sources["network"] = "ok"
        except OSError:
            sources["network"] = "failed"

    # Report actual adapters whose identity cannot be inferred from an inventory row.
    for dev in devs:
        if dev.name not in listed:
            add("adapter", "adapter", name=dev.name, brand="Mochi RGB", kind=dev.kind, status="working",
                device=dev.name, link=dev.link)

    order = {"working": 0, "supported": 1, "detected": 2}
    found.sort(key=lambda f: (order[f["status"]], f["kind"] == "network", f["kind"] != "usb", f["name"]))
    counts = {k: sum(1 for f in found if f["status"] == k) for k in order}
    return {"items": found, "counts": counts, "openrgb": sources["openrgb"] == "ok", "network": network, "sources": sources}


if __name__ == "__main__":
    print(json.dumps(scan(), indent=1))
