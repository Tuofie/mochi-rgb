"""Devices Mochi RGB has no driver for, through OpenRGB (https://openrgb.org).

OpenRGB is a free, open-source app that drives hundreds of RGB devices from almost every brand. When
it runs with its SDK server switched on (OpenRGB > SDK Server > Start Server, port 6742), Mochi RGB
connects to it on this PC and lists every device it controls in the Devices page, with zones and
per-LED control and all of Mochi's effects. Devices Mochi RGB already drives itself are left out, so
nothing is controlled twice. Mochi RGB talks to OpenRGB over its documented network protocol
(version 3); none of OpenRGB's code is included.
"""
import socket
import struct
import threading

PORT = 6742
PROTOCOL = 3
# OpenRGB device types -> Mochi RGB device kinds
KINDS = {0: "motherboard", 1: "memory", 2: "gpu", 3: "cooler", 4: "fans", 5: "keyboard", 6: "mouse",
         7: "accessory", 8: "headset", 9: "accessory", 10: "accessory", 11: "accessory", 12: "accessory",
         14: "accessory", 15: "fans", 16: "microphone", 17: "accessory", 18: "keyboard"}
(REQUEST_CONTROLLER_COUNT, REQUEST_CONTROLLER_DATA, REQUEST_PROTOCOL_VERSION, SET_CLIENT_NAME,
 UPDATELEDS, SETCUSTOMMODE) = 0, 1, 40, 50, 1050, 1100


class Reader:
    def __init__(self, data):
        self.d, self.i = data, 0

    def take(self, fmt):
        v = struct.unpack_from("<" + fmt, self.d, self.i)
        self.i += struct.calcsize("<" + fmt)
        return v[0] if len(v) == 1 else v

    def skip(self, n):
        # Not "self.i += self.take(...)": that reads i before take() moves it, losing the count's bytes.
        self.i += n

    def string(self):
        n = self.take("H")
        s = self.d[self.i:self.i + n].split(b"\0", 1)[0].decode("utf-8", "replace")
        self.i += n
        return s


def parse_controller(data, proto=PROTOCOL):
    """OpenRGB's controller description -> {name, vendor, type, zones: [(name, start, count)], leds}."""
    r = Reader(data)
    r.take("I")                                    # data size
    dtype = r.take("i")
    name = r.string()
    vendor = r.string() if proto >= 1 else ""
    for _ in range(4):                             # description, version, serial, location
        r.string()
    modes = r.take("H")
    r.take("i")                                    # active mode
    for _ in range(modes):
        r.string()
        r.take("iIII")                             # value, flags, speed min / max
        if proto >= 3:
            r.take("II")                           # brightness min / max
        r.take("III")                              # colors min / max, speed
        if proto >= 3:
            r.take("I")                            # brightness
        r.take("II")                               # direction, color mode
        r.skip(4 * r.take("H"))                    # the mode's colors
    zones, start = [], 0
    for _ in range(r.take("H")):
        zname = r.string()
        r.take("iII")                              # type, leds min / max
        count = r.take("I")
        r.skip(r.take("H"))                        # matrix map (size in bytes)
        if proto >= 4:
            for _ in range(r.take("H")):           # segments
                r.string()
                r.take("iII")
        zones.append((zname or f"Zone {len(zones) + 1}", start, count))
        start += count
    leds = r.take("H")
    return {"name": name, "vendor": vendor, "type": dtype, "kind": KINDS.get(dtype, "accessory"),
            "zones": zones, "leds": leds}


class Client:
    """One connection to the OpenRGB SDK server, shared by all its devices (one request at a time)."""

    def __init__(self, host="127.0.0.1", port=PORT, timeout=1.0):
        self.lock = threading.Lock()
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.settimeout(3)
        self._send(0, SET_CLIENT_NAME, b"Mochi RGB\0")
        self._send(0, REQUEST_PROTOCOL_VERSION, struct.pack("<I", PROTOCOL))
        try:
            server = struct.unpack("<I", self._recv(REQUEST_PROTOCOL_VERSION))[0]
        except (OSError, struct.error):
            server = 0                             # very old servers don't answer this
        self.proto = min(PROTOCOL, server)

    def _send(self, dev, pkt, data=b""):
        self.sock.sendall(b"ORGB" + struct.pack("<III", dev, pkt, len(data)) + data)

    def _exact(self, n):
        buf = b""
        while len(buf) < n:
            part = self.sock.recv(n - len(buf))
            if not part:
                raise OSError("OpenRGB closed the connection")
            buf += part
        return buf

    def _recv(self, want):
        while True:                                # skip notices such as "device list updated"
            head = self._exact(16)
            if head[:4] != b"ORGB":
                raise OSError("OpenRGB sent something unexpected")
            _dev, pkt, size = struct.unpack("<III", head[4:])
            data = self._exact(size)
            if pkt == want:
                return data

    def controllers(self):
        with self.lock:
            self._send(0, REQUEST_CONTROLLER_COUNT)
            count = struct.unpack("<I", self._recv(REQUEST_CONTROLLER_COUNT))[0]
            out = []
            for i in range(count):
                self._send(i, REQUEST_CONTROLLER_DATA, struct.pack("<I", self.proto))
                c = parse_controller(self._recv(REQUEST_CONTROLLER_DATA), self.proto)
                c["index"] = i
                out.append(c)
            return out

    def custom_mode(self, index):
        with self.lock:
            self._send(index, SETCUSTOMMODE)

    def set_leds(self, index, colors):
        body = struct.pack("<H", len(colors)) + b"".join(struct.pack("<BBBB", int(r), int(g), int(b), 0)
                                                        for r, g, b in colors)
        with self.lock:
            self._send(index, UPDATELEDS, struct.pack("<I", len(body) + 4) + body)

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass


def available(host="127.0.0.1"):
    try:
        socket.create_connection((host, PORT), timeout=0.3).close()
        return True
    except OSError:
        return False


def same_device(c, mochi_devices):
    """True when Mochi RGB already drives this device itself (same kind, same brand)."""
    vendor = (c["vendor"] or c["name"].split(" ")[0]).lower()
    for d in mochi_devices:
        if d.kind == c["kind"] and d.name.lower().split(" ")[0] in (vendor, c["name"].lower().split(" ")[0]):
            return True
    return False
