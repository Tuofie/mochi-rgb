"""RGB lights on the home network (Wi-Fi): found by asking "who's there?", never changed.

Each kind of light has its own way to be found (every question here only reads):
  Yeelight (strips, bulbs)     its discovery call (UDP 1982), or the Xiaomi "hello" (UDP 54321) plus its
                               LAN-control port 55443 (strips in Xiaomi Home often skip the discovery call)
  ColoLight                    a status question on UDP 8900
  Govee                        its LAN API scan (UDP 4001; needs "LAN Control" on in the Govee app)
  LIFX                         GetService on UDP 56700
  WiZ                          getSystemConfig on UDP 38899
  TP-Link Kasa / Tapo-Kasa     get_sysinfo on UDP 9999 (colour bulbs and strips only)
  Magic Home / Flux LED        its finder call on UDP 48899
  Twinkly                      its discover call on UDP 5555
  WLED, Nanoleaf (Wi-Fi panels), Philips Hue bridge, Elgato
                               Bonjour/mDNS (UDP 5353), the way phones find them
Bluetooth-only lights (like Nanoleaf Essentials over Bluetooth) aren't on the network, so they aren't listed.
Replies come back to the asking socket, so no firewall rule or open port is needed.
"""
import json
import socket
import struct
import threading
import time

WAIT = 2.0


def _local_ip():
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("192.0.2.1", 9))          # picks the network card that reaches the home network; sends nothing
        ip = s.getsockname()[0]
        s.close()
        return ip
    except OSError:
        return None


def _udp(broadcast=False, multicast=False, port=0):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    if port:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        s.bind(("", port))
    if broadcast:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
    if multicast:
        s.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_TTL, 2)
        ip = _local_ip()
        if ip:
            s.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_IF, socket.inet_aton(ip))
    return s


def _broadcast(s, data, port):
    ip = _local_ip()
    for addr in ([ip.rsplit(".", 1)[0] + ".255"] if ip else []) + ["255.255.255.255"]:
        try:
            s.sendto(data, (addr, port))
        except OSError:
            pass


def _collect(sock, handle, wait=WAIT):
    until = time.time() + wait
    while time.time() < until:
        sock.settimeout(max(0.05, until - time.time()))
        try:
            data, (ip, _port) = sock.recvfrom(8192)
        except (socket.timeout, OSError):
            break
        try:
            handle(data, ip)
        except Exception:  # noqa: BLE001 - one odd reply must not stop the search
            pass
    sock.close()


def _light(name, brand, ip, how, rgb=True, model=""):
    return {"name": name, "brand": brand, "model": model, "ip": ip, "how": how, "rgb": rgb}


YEELIGHT_MODELS = {"stripe": "Yeelight Lightstrip", "strip6": "Yeelight Lightstrip", "color": "Yeelight Color Bulb",
                   "colorc": "Yeelight Color Bulb", "bslamp": "Yeelight Bedside Lamp", "ceiling": "Yeelight Ceiling Light",
                   "lamp": "Yeelight Lamp", "mono": "Yeelight Bulb", "ct_bulb": "Yeelight Bulb"}


def yeelight(found):
    s = _udp(multicast=True)
    s.sendto(b'M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1982\r\nMAN: "ssdp:discover"\r\nST: wifi_bulb\r\n\r\n',
             ("239.255.255.250", 1982))

    def handle(data, ip):
        head = dict((k.strip().lower(), v.strip()) for k, _, v in
                    (line.partition(":") for line in data.decode("utf-8", "replace").split("\r\n")[1:]) if v)
        if "yeelight" in head.get("location", ""):
            model = head.get("model", "")
            found[ip] = _light(head.get("name") or YEELIGHT_MODELS.get(model, "Yeelight light"), "Yeelight", ip,
                               "Wi-Fi · Yeelight LAN control", "set_rgb" in head.get("support", ""), model)
    _collect(s, handle)


def _yeelight_props(ip):
    """Ask a light on the Yeelight LAN-control port for its state (read-only). None if it isn't one."""
    try:
        with socket.create_connection((ip, 55443), timeout=1.0) as c:
            c.sendall(b'{"id":1,"method":"get_prop","params":["power","rgb","color_mode","name"]}\r\n')
            buf, until = b"", time.time() + 1.5
            while time.time() < until:
                c.settimeout(max(0.05, until - time.time()))
                chunk = c.recv(2048)
                if not chunk:
                    break
                buf += chunk
                for line in buf.split(b"\r\n"):
                    try:
                        msg = json.loads(line)
                    except ValueError:
                        continue
                    if msg.get("id") == 1 and isinstance(msg.get("result"), list):
                        return msg["result"]
    except OSError:
        pass
    return None


def xiaomi(found):
    """Xiaomi-protocol devices answer a 'hello' with their id (no key needed). The ones with the Yeelight
    LAN-control port open are Yeelight lights; other Xiaomi devices (vacuums, purifiers) are left out."""
    s = _udp(broadcast=True)
    _broadcast(s, bytes.fromhex("21310020") + b"\xff" * 28, 54321)
    ips = []
    _collect(s, lambda data, ip: ips.append(ip) if len(data) == 32 and data[:2] == b"\x21\x31" else None)
    for ip in dict.fromkeys(ips):
        if ip in found:
            continue
        props = _yeelight_props(ip)
        if props is not None:
            rgb = len(props) > 1 and props[1] not in ("", None)
            name = props[3] if len(props) > 3 and props[3] else "Yeelight light"
            found[ip] = _light(name, "Yeelight", ip, "Wi-Fi · Yeelight LAN control", rgb)


def cololight(found):
    payload = bytes(16) + b"\x01" + bytes(9) + bytes([3, 2, 1, 1])          # "what's your state?"
    s = _udp(broadcast=True)
    _broadcast(s, b"SZ00" + bytes(5) + bytes([len(payload)]) + payload, 8900)

    def handle(data, ip):
        if len(data) >= 42 and data[:4] == b"SZ00" and data[36] == 0x83:
            found[ip] = _light("ColoLight", "ColoLight", ip, "Wi-Fi · ColoLight local control")
    _collect(s, handle)


def govee(found):
    try:
        s = _udp(multicast=True, port=4002)       # Govee always answers on port 4002
    except OSError:
        return                                   # another Govee app on this PC owns the port
    s.sendto(json.dumps({"msg": {"cmd": "scan", "data": {"account_topic": "reserve"}}}).encode(),
             ("239.255.255.250", 4001))

    def handle(data, ip):
        d = json.loads(data).get("msg", {}).get("data", {})
        if d.get("sku"):
            found[d.get("ip") or ip] = _light(f"Govee {d['sku']}", "Govee", d.get("ip") or ip,
                                              "Wi-Fi · Govee LAN API", model=d["sku"])
    _collect(s, handle)


def lifx(found):
    # GetService (message 2), tagged, to everyone; StateService (3) answers.
    msg = struct.pack("<HHI", 36, 0x3400, 0x4D4F4348) + bytes(14) + bytes([0, 1]) + bytes(8) + struct.pack("<HH", 2, 0)
    s = _udp(broadcast=True)
    _broadcast(s, msg, 56700)

    def handle(data, ip):
        if len(data) >= 36 and struct.unpack_from("<H", data, 32)[0] == 3:
            found[ip] = _light("LIFX light", "LIFX", ip, "Wi-Fi · LIFX LAN protocol")
    _collect(s, handle)


def wiz(found):
    s = _udp(broadcast=True)
    _broadcast(s, b'{"method":"getSystemConfig","params":{}}', 38899)

    def handle(data, ip):
        r = json.loads(data).get("result") or {}
        module = r.get("moduleName", "")
        if module:
            found[ip] = _light("WiZ light", "WiZ", ip, "Wi-Fi · WiZ local control", "RGB" in module.upper(), module)
    _collect(s, handle)


def _kasa(data, decrypt=False):
    key, out = 171, bytearray()
    for b in data:
        if decrypt:
            out.append(key ^ b)
            key = b
        else:
            key ^= b
            out.append(key)
    return bytes(out)


def kasa(found):
    s = _udp(broadcast=True)
    _broadcast(s, _kasa(b'{"system":{"get_sysinfo":{}}}'), 9999)

    def handle(data, ip):
        info = json.loads(_kasa(data, decrypt=True)).get("system", {}).get("get_sysinfo", {})
        if info.get("is_color"):
            found[ip] = _light(info.get("alias") or "Kasa light", "TP-Link Kasa", ip, "Wi-Fi · Kasa local control",
                               model=info.get("model", ""))
    _collect(s, handle)


def magichome(found):
    s = _udp(broadcast=True)
    _broadcast(s, b"HF-A11ASSISTHREAD", 48899)

    def handle(data, ip):
        parts = data.decode("ascii", "replace").split(",")
        if len(parts) >= 3 and parts[0].count(".") == 3:
            found[parts[0]] = _light("Magic Home light", "Magic Home", parts[0], "Wi-Fi · Magic Home local control",
                                     model=parts[2].strip())
    _collect(s, handle)


def twinkly(found):
    s = _udp(broadcast=True)
    _broadcast(s, b"\x01discover", 5555)

    def handle(data, ip):
        if len(data) > 6 and data[4:6] == b"OK":
            name = data[6:].split(b"\0")[0].decode("utf-8", "replace") or "Twinkly lights"
            found[ip] = _light(name, "Twinkly", ip, "Wi-Fi · Twinkly local control")
    _collect(s, handle)


MDNS = {"_wled._tcp.local": ("WLED", "Wi-Fi · WLED"),
        "_nanoleafapi._tcp.local": ("Nanoleaf", "Wi-Fi · Nanoleaf Open API"),
        "_hue._tcp.local": ("Philips Hue", "Wi-Fi · Hue Bridge (its lights are on Zigbee)"),
        "_elg._tcp.local": ("Elgato", "Wi-Fi · Elgato light")}


def _qname(name):
    return b"".join(bytes([len(p)]) + p.encode() for p in name.split(".")) + b"\x00"


def _read_name(data, i, depth=0):
    labels = []
    while depth < 20:
        n = data[i]
        if n == 0:
            return ".".join(labels), i + 1
        if n & 0xC0 == 0xC0:                       # compressed: the rest of the name is elsewhere
            rest, _ = _read_name(data, ((n & 0x3F) << 8) | data[i + 1], depth + 1)
            return ".".join(labels + ([rest] if rest else [])), i + 2
        labels.append(data[i + 1:i + 1 + n].decode("utf-8", "replace"))
        i += 1 + n
    return ".".join(labels), i


def mdns(found):
    qs = b"".join(_qname(t) + struct.pack(">HH", 12, 0x8001) for t in MDNS)   # PTR, unicast reply wanted
    s = _udp(multicast=True)
    s.sendto(struct.pack(">HHHHHH", 0, 0, len(MDNS), 0, 0, 0) + qs, ("224.0.0.251", 5353))

    def handle(data, ip):
        _id, _fl, qd, an, ns, ar = struct.unpack(">HHHHHH", data[:12])
        i = 12
        for _ in range(qd):
            _n, i = _read_name(data, i)
            i += 4
        for _ in range(an + ns + ar):
            name, i = _read_name(data, i)
            rtype, _cls, _ttl, ln = struct.unpack(">HHIH", data[i:i + 10])
            i += 10
            if rtype == 12 and name.lower() in MDNS:               # PTR: one device of that kind
                inst, _ = _read_name(data, i)
                brand, how = MDNS[name.lower()]
                label = inst.split("._")[0] or brand
                found[ip] = _light(label, brand, ip, how, brand != "Elgato" or "strip" in label.lower())
            i += ln
    _collect(s, handle)


FINDERS = (yeelight, xiaomi, cololight, govee, lifx, wiz, kasa, magichome, twinkly, mdns)


def discover():
    """Every RGB light found on the home network in about 3 seconds: [{name, brand, model, ip, how, rgb}]."""
    found = {}
    jobs = [threading.Thread(target=f, args=(found,), daemon=True) for f in FINDERS]
    for j in jobs:
        j.start()
    for j in jobs:
        j.join(WAIT + 4)
    return sorted((d for d in found.values() if d["rgb"]), key=lambda d: (d["brand"], d["ip"]))


if __name__ == "__main__":
    t = time.time()
    for d in discover():
        print(d)
    print(f"{time.time() - t:.1f} s")
