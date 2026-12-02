"""Draw web pages (like your Mochi screen) on the Kraken LCD.

Microsoft Edge (already installed and signed) renders the page invisibly at
640x640. We grab frames over Edge's local DevTools connection, decode them with
Tk's built-in PNG support, and send them to the Kraken as images.
"""
import base64
import json
import os
import shutil
import socket
import struct
import subprocess
import tempfile
import time
import urllib.request
import uuid

import screen_framing

EDGE_PATHS = [r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
              r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
              r"C:\Program Files\Google\Chrome\Application\chrome.exe",
              os.path.expandvars(r"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe")]
PORT = 9333


class WebSocket:
    """Just enough of a WebSocket client to talk to Edge on this PC."""

    def __init__(self, url):
        host_port, path = url[len("ws://"):].split("/", 1)
        host, port = host_port.split(":")
        self.sock = socket.create_connection((host, int(port)), timeout=10)
        key = base64.b64encode(os.urandom(16)).decode()
        self.sock.sendall((f"GET /{path} HTTP/1.1\r\nHost: {host_port}\r\nUpgrade: websocket\r\n"
                           f"Connection: Upgrade\r\nSec-WebSocket-Key: {key}\r\n"
                           "Sec-WebSocket-Version: 13\r\n\r\n").encode())
        head = b""
        while b"\r\n\r\n" not in head:
            head += self.sock.recv(1)
        if b" 101 " not in head.split(b"\r\n")[0]:
            raise OSError("Edge refused the DevTools connection")
        self.next_id = 0

    def _recv_exact(self, n):
        buf = bytearray()
        while len(buf) < n:
            chunk = self.sock.recv(min(1 << 20, n - len(buf)))
            if not chunk:
                raise OSError("Edge closed the connection")
            buf += chunk
        return bytes(buf)

    def send(self, text):
        data = text.encode()
        mask = os.urandom(4)
        n = len(data)
        header = bytes([0x81]) + (bytes([0x80 | n]) if n < 126 else
                                  bytes([0x80 | 126]) + struct.pack(">H", n) if n < 65536 else
                                  bytes([0x80 | 127]) + struct.pack(">Q", n))
        # Mask the payload in one big-integer XOR (a per-byte Python loop took ~40 ms per frame).
        key = (mask * (n // 4 + 1))[:n]
        masked = (int.from_bytes(data, "big") ^ int.from_bytes(key, "big")).to_bytes(n, "big") if n else b""
        self.sock.sendall(header + mask + masked)

    def recv(self):
        message = b""
        while True:
            b0, b1 = self._recv_exact(2)
            n = b1 & 0x7F
            if n == 126:
                n = struct.unpack(">H", self._recv_exact(2))[0]
            elif n == 127:
                n = struct.unpack(">Q", self._recv_exact(8))[0]
            message += self._recv_exact(n)
            if b0 & 0x80:
                return message.decode()

    def call(self, method, **params):
        self.next_id += 1
        self.send(json.dumps({"id": self.next_id, "method": method, "params": params}))
        while True:
            msg = json.loads(self.recv())
            if msg.get("id") == self.next_id:
                if "error" in msg:
                    raise OSError(msg["error"])
                return msg.get("result", {})

    def close(self):
        self.sock.close()


def _user_locale():
    """Windows' regional format as Edge writes it ('en_AE'), or None."""
    import ctypes
    buf = ctypes.create_unicode_buffer(85)
    try:
        if ctypes.windll.kernel32.GetUserDefaultLocaleName(buf, 85):
            return buf.value.replace("-", "_") if buf.value.replace("-", "").isalnum() else None
    except OSError:
        pass
    return None


class WebRenderer:
    def __init__(self, url, size=640, port=PORT, profile="renderer"):
        """Use port=0 and profile=None for a fresh instance independent of previous LCD pages."""
        edge = next(p for p in EDGE_PATHS if os.path.exists(p))
        self.port = port
        # Not tempfile.mkdtemp: on Python 3.13+ that folder is locked to its (admin) creator,
        # and Chrome, running with normal rights, then can't open its own profile.
        self._temporary_profile = profile is None
        self._profile_dir = os.path.join(os.environ.get("LOCALAPPDATA", tempfile.gettempdir()), "MochiRGB")
        self.profile = os.path.join(self._profile_dir, profile or f"lcd-{uuid.uuid4().hex}")
        os.makedirs(self.profile, exist_ok=True)
        # --max-old-space-size: the page makes ~1 MB of short-lived data per frame and a hidden browser
        # rarely tidies up on its own (it reached 900 MB); a ceiling makes it clean up as it goes.
        # Edge passes the Windows regional format the same way (--ms-user-locale); one --js-flags
        # replaces the other, so it is kept here (dates and times on the screen stay in your format).
        flags = "--max-old-space-size=192"
        loc = _user_locale()
        if loc:
            flags += f" --ms-user-locale={loc}"
        cmd = [edge, "--headless=new", f"--remote-debugging-port={port}",
               f"--user-data-dir={self.profile}", f"--window-size={size},{size}",
               "--hide-scrollbars", "--mute-audio", "--no-first-run", "--disable-extensions",
               f"--js-flags={flags}", url]
        import ctypes
        self.direct = not ctypes.windll.shell32.IsUserAnAdmin()
        if self.direct:
            self.proc = subprocess.Popen(cmd, creationflags=0x08000000)  # CREATE_NO_WINDOW
        else:
            # Chrome won't start from an elevated process, so launch it with normal user rights.
            self.proc = subprocess.Popen(["runas", "/trustlevel:0x20000", subprocess.list2cmdline(cmd)],
                                         creationflags=0x08000000)
        self.ws = None
        for _ in range(50):
            try:
                if not self.port:
                    with open(os.path.join(self.profile, "DevToolsActivePort"), encoding="ascii") as active:
                        self.port = int(active.readline())
                with urllib.request.urlopen(f"http://127.0.0.1:{self.port}/json", timeout=1) as response:
                    pages = json.load(response)
                page = next(p for p in pages if p.get("type") == "page")
                self.ws = WebSocket(page["webSocketDebuggerUrl"])
                break
            except (OSError, StopIteration, ValueError):
                time.sleep(0.2)
        if not self.ws:
            self.close()
            raise OSError("Edge didn't start")
        self.ws.call("Emulation.setDeviceMetricsOverride", width=size, height=size,
                     deviceScaleFactor=1, mobile=False)
        script = screen_framing.companion_script(url)
        if script:
            self.ws.call("Page.addScriptToEvaluateOnNewDocument", source=script)
            self.ws.call("Runtime.evaluate", expression=script)
        self.size = size
        self.tk = None

    def frame_rgbx(self):
        """One 640x640 frame as R,G,B,0 bytes (the Kraken's image format). Only the old image-slot
        mode uses this; Tk (for its PNG decoder) is started the first time it's needed."""
        import tkinter as tk
        if self.tk is None:
            self.tk = tk.Tk()
            self.tk.withdraw()
        png = self.ws.call("Page.captureScreenshot", format="png")["data"]
        img = tk.PhotoImage(master=self.tk, data=png, format="png")
        ppm = img.data(format="ppm")
        img = None
        if isinstance(ppm, str):
            ppm = ppm.encode("latin-1")
        # PPM header: P6\n<w> <h>\n255\n
        parts = ppm.split(b"\n", 3)
        rgb = parts[3]
        n = self.size * self.size
        out = bytearray(n * 4)
        out[0::4], out[1::4], out[2::4] = rgb[0::3], rgb[1::3], rgb[2::3]
        return bytes(out)

    def _prepare_q565(self):
        js_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "assets", "q565.js")
        with open(js_path, encoding="utf-8") as f:
            self.ws.call("Runtime.evaluate", expression=f.read())
        # A handle to the page's global object: each frame is then handed to the encoder as an
        # argument. Pasting the ~300 KB picture into the code of every call made the page compile
        # (and keep) a new script per frame.
        self._global = self.ws.call("Runtime.evaluate", expression="globalThis")["result"]["objectId"]
        self._q565_ready = True

    def frame_q565(self, turns=0, with_preview=False):
        """One 640x640 frame already compressed as Q565 (the format NZXT CAM streams),
        encoded inside Chrome by assets/q565.js: about 170-240 KB instead of 1.6 MB."""
        if not getattr(self, "_q565_ready", False):
            self._prepare_q565()
        # JPEG at high quality: much faster to capture than PNG, and the difference disappears
        # once the frame is reduced to the screen's 16-bit colour.
        png = self.ws.call("Page.captureScreenshot", format="jpeg", quality=93, optimizeForSpeed=True)["data"]
        for attempt in (0, 1):
            try:
                r = self.ws.call("Runtime.callFunctionOn", objectId=self._global,
                                 functionDeclaration="function (b, t) { return Q565.frame(b, 'image/jpeg', t); }",
                                 arguments=[{"value": png}, {"value": int(turns) & 3}],
                                 awaitPromise=True, returnByValue=True)
                break
            except OSError:
                if attempt:
                    raise
                self._prepare_q565()     # the page reloaded (its old global object is gone)
        if "exceptionDetails" in r:
            self._q565_ready = False     # e.g. the page navigated: load the encoder again next frame
            raise OSError("Q565 encoding failed in the renderer")
        q = base64.b64decode(r["result"]["value"])
        return (q, png) if with_preview else q

    def alive(self):
        # Launched through runas we hold no handle to Chrome; a dead browser shows up as a failed frame.
        return self.proc.poll() is None if self.direct else True

    def close(self):
        try:
            if self.ws:
                try:
                    self.ws.call("Browser.close")
                except OSError:
                    pass
                self.ws.close()
        finally:
            if self.direct:
                try:
                    self.proc.terminate()
                    self.proc.wait(timeout=2)
                except (OSError, subprocess.TimeoutExpired):
                    pass
            if self._temporary_profile and os.path.dirname(os.path.realpath(self.profile)) == os.path.realpath(self._profile_dir):
                for _ in range(3):   # On Windows the browser can briefly retain its profile files while exiting.
                    try:
                        shutil.rmtree(self.profile)
                        break
                    except FileNotFoundError:
                        break
                    except OSError:
                        time.sleep(0.1)
