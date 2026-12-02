"""Mochi RGB on your phone (Android and iPhone): a small web app served to your home network.

Off until you switch it on in Settings. Then:
  * a second web server listens on port 47901 of this PC (the main one stays on 127.0.0.1 only),
  * a phone pairs once with the 6-digit code shown in Settings and gets its own long random key,
  * every request after that must carry the key; phones can be removed in Settings at any time.

A paired phone can change whole-PC and per-device lighting, select an existing cooler screen,
and read temperatures and a compact diagnostics summary. The companion only exposes the
routes and fields listed here.

Codes: single use, expire after 10 minutes, and 5 wrong tries throw the code away (a new one is made
in Settings), so a code can't be guessed. Keys are stored only as a SHA-256 hash.
"""
import hashlib
import hmac
import json
import math
import os
import re
import secrets
import socket
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = 47901
CODE_LIFE = 600
MAX_TRIES = 5
HERE = os.path.dirname(os.path.abspath(__file__))
UI = os.path.join(HERE, "ui")
ASSETS = os.path.join(HERE, "assets")
STATIC = {   # the only files a phone can load
    "/": (UI, "phone.html", "text/html; charset=utf-8"),
    "/phone.html": (UI, "phone.html", "text/html; charset=utf-8"),
    "/phone.js": (UI, "phone.js", "text/javascript; charset=utf-8"),
    "/fx.js": (UI, "fx.js", "text/javascript; charset=utf-8"),
    "/manifest.webmanifest": (UI, "phone.webmanifest", "application/manifest+json"),
    "/icon-180.png": (ASSETS, "app_180.png", "image/png"),
    "/icon-192.png": (ASSETS, "app_192.png", "image/png"),
    "/icon-512.png": (ASSETS, "app_512.png", "image/png"),
}
LIGHTING_KEYS = ("effect", "color", "color2", "speed", "brightness", "case_brightness")
DEVICE_LOOK_KEYS = ("effect", "color", "color2", "speed", "brightness", "stars")
QUICK_KEYS = (*LIGHTING_KEYS, "power", "dark", "groups", "two_colors", "vendor_eq", "temps", "kraken", "version")
HEX = re.compile(r"#?[0-9a-fA-F]{6}\Z")
ACTIONS = {"on", "off", "toggle", "case-up", "case-down", "desk-up", "desk-down", "next-effect",
           "next-screen", "prev-screen"}


def _hash(key):
    return hashlib.sha256(key.encode()).hexdigest()


def _only(data, keys):
    return {key: data[key] for key in keys if key in data}


def _look(body, keys, *, inherit=False):
    changes = _only(body, keys)
    for key, value in changes.items():
        if value is None and inherit:
            continue
        if key in ("color", "color2"):
            valid = isinstance(value, str) and HEX.fullmatch(value)
        elif key == "effect":
            valid = isinstance(value, str) and 0 < len(value) <= 128
        elif key == "stars":
            valid = type(value) is int
        else:
            valid = type(value) in (float, int) and -10000 <= value <= 10000 and math.isfinite(value)
        if not valid:
            raise ValueError(f"Choose a valid {key.replace('_', ' ')}.")
    return changes


def _quick(data):
    result = _only(data, QUICK_KEYS)
    result["screen"] = _only(data.get("screen", {}), ("mode", "design"))
    result["designs"] = [_only(row, ("id", "name")) for row in data.get("designs", []) if row.get("id") != "web"]
    result["devices"] = [
        {**_only(row, ("name", "kind", "on", "stars_max", "detailed")), "error": bool(row.get("error")),
         "tune": _only(row.get("tune", {}), DEVICE_LOOK_KEYS), "look": _only(row.get("look", {}), DEVICE_LOOK_KEYS)}
        for row in data.get("devices", [])
    ]
    return result


def _status(data):
    return {**_only(data, ("status", "checked_at")),
            "checks": [_only(item, ("label", "status")) for item in data.get("checks", [])],
            "devices": [_only(item, ("name", "status")) for item in data.get("devices", [])]}


def addresses():
    """This PC's addresses a phone can use: the home network first, then Tailscale (100.x)."""
    found = []
    try:                                  # the address of the network the PC uses (no packet is sent)
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("192.0.2.1", 9))
        found.append(s.getsockname()[0])
        s.close()
    except OSError:
        pass
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ip = info[4][0]
            if ip not in found and not ip.startswith(("127.", "169.254.")):
                found.append(ip)
    except OSError:
        pass
    found.sort(key=lambda ip: (ip.startswith("100."), ip))
    return found


class Phone:
    """Pairing, keys and the network server. `api` is the service's own functions:
    `quick` and `status` get companion data, `route` applies allowlisted writes and `fxstrips`
    renders effect previews. `store` holds the settings dict and `save` writes it."""

    def __init__(self, api, store, save, log):
        self.api, self.store, self.save, self.log = api, store, save, log
        self.lock = threading.Lock()
        self.code, self.code_until, self.tries = None, 0, 0
        self.server = None

    # --- pairing -----------------------------------------------------------------------------
    def new_code(self):
        with self.lock:
            self.code = f"{secrets.randbelow(1_000_000):06d}"
            self.code_until, self.tries = time.time() + CODE_LIFE, 0
            return self.code

    def pair(self, code, name):
        digits = str(code).strip()
        candidate = f"{int(digits):06d}" if len(digits) == 6 and digits.isdecimal() else None
        with self.lock:
            ok = candidate and self.code and time.time() < self.code_until and hmac.compare_digest(candidate, self.code)
            if not ok:
                self.tries += 1
                if self.tries >= MAX_TRIES:
                    self.code = None             # too many guesses: this code is gone
                return None
            self.code = None                     # single use
        key = secrets.token_urlsafe(32)
        entry = {"id": secrets.token_hex(4), "name": (str(name or "Phone").strip() or "Phone")[:40],
                 "hash": _hash(key), "added": int(time.time()), "seen": int(time.time())}
        self.store.setdefault("phone_devices", []).append(entry)
        self.save()
        self.log(f"phone paired: {entry['name']}")
        return key

    def check(self, key):
        if not key:
            return None
        h = _hash(key)
        for d in self.store.get("phone_devices", []):
            if hmac.compare_digest(d["hash"], h):
                if time.time() - d.get("seen", 0) > 60:
                    d["seen"] = int(time.time())
                return d
        return None

    def remove(self, device_id):
        before = self.store.get("phone_devices", [])
        self.store["phone_devices"] = [d for d in before if d["id"] != device_id]
        self.save()

    def status(self):
        with self.lock:
            live = self.code if self.code and time.time() < self.code_until else None
        return {"enabled": bool(self.server), "port": PORT, "addresses": addresses(),
                "code": live, "code_left": max(0, int(self.code_until - time.time())) if live else 0,
                "devices": [{k: d[k] for k in ("id", "name", "added", "seen")} for d in self.store.get("phone_devices", [])]}

    # --- the network server ------------------------------------------------------------------------
    def start(self, host="0.0.0.0"):
        if self.server:
            return
        phone = self

        class Handler(BaseHTTPRequestHandler):
            server_version = "MochiRGB"
            sys_version = ""

            def log_message(self, *a):
                pass

            def _send(self, code, body, ctype="application/json"):
                if isinstance(body, (dict, list)):
                    body = json.dumps(body).encode()
                self.send_response(code)
                self.send_header("Content-Type", ctype)
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Cache-Control", "no-store")
                self.send_header("X-Content-Type-Options", "nosniff")
                self.send_header("Referrer-Policy", "no-referrer")
                self.end_headers()
                try:
                    self.wfile.write(body)
                except OSError:
                    pass

            def _key(self):
                auth = self.headers.get("Authorization", "")
                return auth[7:].strip() if auth.startswith("Bearer ") else None

            def do_GET(self):  # noqa: N802
                path = self.path.split("?", 1)[0]
                if path in STATIC:
                    folder, name, ctype = STATIC[path]
                    try:
                        with open(os.path.join(folder, name), "rb") as f:
                            return self._send(200, f.read(), ctype)
                    except OSError:
                        return self._send(404, {"error": "not found"})
                if path in ("/api/quick", "/api/status"):
                    if not phone.check(self._key()):
                        return self._send(401, {"error": "pair this phone first"})
                    if path == "/api/status":
                        return self._send(200, _status(phone.api["status"]()))
                    return self._send(200, _quick(phone.api["quick"]()))
                if path == "/api/fxstrips":         # previews of effects the page has no drawing of
                    if not phone.check(self._key()):
                        return self._send(401, {"error": "pair this phone first"})
                    from urllib.parse import parse_qs
                    q = parse_qs(self.path.split("?", 1)[1] if "?" in self.path else "")
                    try:
                        return self._send(200, phone.api["fxstrips"](q.get("names", [""])[0], q.get("n", ["14"])[0]))
                    except ValueError:
                        return self._send(400, {"error": "bad request"})
                self._send(404, {"error": "not found"})

            def do_POST(self):  # noqa: N802
                path = self.path.split("?", 1)[0]
                try:
                    n = int(self.headers.get("Content-Length", 0) or 0)
                    if n < 0:
                        raise ValueError
                    if n > 16384:
                        return self._send(413, {"error": "too large"})
                    body = json.loads(self.rfile.read(n) or b"{}")
                    if not isinstance(body, dict):
                        raise ValueError
                except ValueError:
                    return self._send(400, {"error": "bad request"})
                if path == "/pair":
                    key = phone.pair(body.get("code", ""), body.get("name", ""))
                    if not key:
                        return self._send(403, {"error": "That code didn't work. Check Settings on the PC for the current code."})
                    return self._send(200, {"key": key})
                if not phone.check(self._key()):
                    return self._send(401, {"error": "pair this phone first"})
                try:
                    if path == "/api/lighting":
                        clean = _look(body, LIGHTING_KEYS)
                    elif path == "/api/action":
                        if not isinstance(body.get("do"), str) or body["do"] not in ACTIONS:
                            return self._send(400, {"error": "not allowed from a phone"})
                        clean = {"do": body["do"]}
                    elif path in ("/api/device", "/api/device-tune"):
                        name = body.get("name")
                        dev = next((item for item in phone.api["quick"]().get("devices", []) if item["name"] == name), None)
                        if not dev:
                            raise ValueError("Select a connected device.")
                        if path == "/api/device":
                            if type(body.get("on")) is not bool:
                                raise ValueError("Choose on or off.")
                            clean = {"name": name, "on": body["on"]}
                        else:
                            clean = _look(body, DEVICE_LOOK_KEYS, inherit=True)
                            if not clean:
                                raise ValueError("Choose a lighting setting to change.")
                            if "stars" in clean:
                                stars, limit = clean["stars"], dev.get("stars_max", 0)
                                if not limit or stars is None or not 0 <= stars <= limit:
                                    raise ValueError("Choose a star count for this keyboard.")
                            clean["name"] = name
                    elif path == "/api/screen":
                        design = body.get("design")
                        if design == "web" or not any(item["id"] == design for item in phone.api["quick"]().get("designs", [])):
                            raise ValueError("Choose a cooler screen preset.")
                        clean = {"design": design}
                    else:
                        return self._send(404, {"error": "not found"})
                    phone.api["route"](path, clean)
                except ValueError as e:
                    return self._send(400, {"error": str(e)})
                except OSError:
                    return self._send(503, {"error": "Mochi RGB could not complete that request."})
                self._send(200, _quick(phone.api["quick"]()))

        self.server = ThreadingHTTPServer((host, PORT), Handler)
        self.server.daemon_threads = True
        threading.Thread(target=self.server.serve_forever, daemon=True, name="phone server").start()
        self.log(f"phone control on: port {PORT}")

    def stop(self):
        if self.server:
            self.server.shutdown()
            self.server.server_close()
            self.server = None
            self.log("phone control off")
