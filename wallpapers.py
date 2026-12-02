"""Color-matched wallpapers for each monitor.

set_folders() - the folders to take pictures from (chosen in the window; Windows' own wallpapers
                to start with).
index()  - measures the main color and orientation of every new picture in those folders (hidden
           Edge does the decoding); kept in data\\wallpapers.json, so each picture is measured once.
pick()   - the best matching picture for a color and an orientation.
apply_for_color() - sets a matching picture on each monitor (portrait/landscape).
"""
import base64
import colorsys
import csv
import ctypes
import http.server
import json
import math
import os
import random
import struct
import threading
import urllib.parse
from ctypes import wintypes

WINDOWS_FOLDER = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Web", "Wallpaper")
FOLDERS = []
INDEX = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data", "wallpapers.json")
BACKUP = os.path.join(os.path.dirname(INDEX), "wallpaper_backup.json")
EXTS = (".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".webp", ".avif")


def default_folders():
    """First start: Windows' own wallpapers (on every PC); people add their own folders in the window."""
    return [WINDOWS_FOLDER] if os.path.isdir(WINDOWS_FOLDER) else []


def set_folders(folders):
    FOLDERS[:] = [os.path.normpath(f) for f in folders if f]


def _inside(path):
    p = os.path.normcase(os.path.normpath(path))
    return any(p.startswith(os.path.normcase(f) + os.sep) for f in FOLDERS)


def usable():
    """Measured pictures that are in the chosen folders."""
    return [e for e in load_index() if not e.get("unreadable") and _inside(e["path"])]


def ensure_backup():
    """Before Mochi RGB changes a wallpaper for the first time: remember the current ones, so
    'Restore my old wallpapers' can always put them back."""
    if os.path.exists(BACKUP):
        return
    try:
        current = current_wallpapers()
        os.makedirs(os.path.dirname(BACKUP), exist_ok=True)
        with open(BACKUP, "w", encoding="utf-8") as f:
            json.dump(current, f, indent=1)
    except OSError:
        pass

ANALYZE_PAGE = """<!doctype html><meta charset=utf-8><body><script>
window.analyze = (url, wantThumb) => new Promise((done) => {
  setTimeout(() => done(null), 7000);     // a huge or half-downloaded picture: skip it, don't stall the job
  const img = new Image();
  img.onload = () => {
    let thumb = null;
    if (wantThumb) {     // the picker's small preview, from the same decode (works for WEBP/AVIF too)
      const port = img.naturalHeight > img.naturalWidth, t = document.createElement('canvas');
      t.width = port ? Math.round(480 * img.naturalWidth / img.naturalHeight) : 360;
      t.height = port ? 480 : Math.round(360 * img.naturalHeight / img.naturalWidth);
      t.getContext('2d').drawImage(img, 0, 0, t.width, t.height);
      thumb = t.toDataURL('image/jpeg', 0.82);
    }
    const w = 64, h = Math.max(1, Math.round(64 * img.naturalHeight / img.naturalWidth));
    const c = document.createElement('canvas'); c.width = w; c.height = h;
    const g = c.getContext('2d'); g.drawImage(img, 0, 0, w, h);
    const d = g.getImageData(0, 0, w, h).data;
    const bins = new Array(24).fill(0).map(() => [0, 0, 0, 0]);
    let ar = 0, ag = 0, ab = 0, n = 0;
    for (let i = 0; i < d.length; i += 4) {
      const r = d[i] / 255, gg = d[i + 1] / 255, b = d[i + 2] / 255;
      ar += r; ag += gg; ab += b; n++;
      const mx = Math.max(r, gg, b), mn = Math.min(r, gg, b), s = mx ? (mx - mn) / mx : 0;
      if (mx < 0.15 || s < 0.2) continue;
      let hue = 0;
      if (mx === mn) hue = 0; else if (mx === r) hue = ((gg - b) / (mx - mn) + 6) % 6;
      else if (mx === gg) hue = (b - r) / (mx - mn) + 2; else hue = (r - gg) / (mx - mn) + 4;
      const k = Math.floor(hue / 6 * 24) % 24, wgt = s * mx;
      bins[k][0] += r * wgt; bins[k][1] += gg * wgt; bins[k][2] += b * wgt; bins[k][3] += wgt;
    }
    let best = 0; for (let k = 1; k < 24; k++) if (bins[k][3] > bins[best][3]) best = k;
    const bw = bins[best][3], colorful = bw / n;
    // Palette: how much of the picture is each colour, in CIELAB (how eyes see colour differences).
    const lin = (c) => c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
    const f = (t) => t > 0.008856 ? Math.cbrt(t) : 7.787 * t + 16 / 116;
    const cells = new Map();
    for (let i = 0; i < d.length; i += 4) {
      const r = lin(d[i] / 255), gg = lin(d[i + 1] / 255), b = lin(d[i + 2] / 255);
      const x = f((r * 0.4124 + gg * 0.3576 + b * 0.1805) / 0.95047), y = f(r * 0.2126 + gg * 0.7152 + b * 0.0722),
            z = f((r * 0.0193 + gg * 0.1192 + b * 0.9505) / 1.08883);
      const L = 116 * y - 16, A = 500 * (x - y), B = 200 * (y - z);
      const key = Math.round(L / 12) + "," + Math.round(A / 14) + "," + Math.round(B / 14);
      const cell = cells.get(key) || [0, 0, 0, 0]; cell[0] += L; cell[1] += A; cell[2] += B; cell[3]++; cells.set(key, cell);
    }
    const pal = [...cells.values()].sort((p, q) => q[3] - p[3]).slice(0, 10)
      .map((c) => ({lab: [c[0] / c[3], c[1] / c[3], c[2] / c[3]].map((v) => Math.round(v * 10) / 10),
                    w: Math.round(c[3] / n * 1000) / 1000}));
    done({w: img.naturalWidth, h: img.naturalHeight, avg: [ar / n, ag / n, ab / n],
          dom: bw ? [bins[best][0] / bw, bins[best][1] / bw, bins[best][2] / bw] : null, colorful, pal, thumb});
  };
  img.onerror = () => done(null);
  img.src = url;
});
</script>"""


def _pictures():
    for root in FOLDERS:
        if not os.path.isdir(root):
            continue
        for folder, _dirs, files in os.walk(root):
            for name in files:
                if name.lower().endswith(EXTS):
                    yield os.path.join(folder, name)


def _needs_measuring(entry, path):
    """New, measured before palettes existed, or unreadable last time but changed since (finished downloading)."""
    if entry is None or "pal" not in entry:
        return True
    if entry.get("unreadable"):
        try:
            return os.path.getmtime(path) != entry.get("mtime")
        except OSError:
            return False
    return False


def unmeasured():
    """How many pictures in the chosen folders aren't measured yet (new since the last index)."""
    old = {e["path"]: e for e in load_index()}
    return sum(1 for p in _pictures() if _needs_measuring(old.get(p), p))


def _csv_orientations():
    found = {}
    for root in FOLDERS:
        for folder, _d, files in os.walk(root):
            for name in files:
                if name.lower() == "sources.csv":
                    try:
                        with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                            for row in csv.DictReader(f):
                                found[row.get("Filename", "")] = row.get("Orientation", "")
                    except (OSError, ValueError):
                        pass
    return found


def _server(todo):
    """A tiny web server on 127.0.0.1 that serves exactly the pictures being measured (and the
    measuring page), so the canvas can read them, from any drive. Nothing else is reachable."""
    class Handler(http.server.BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):  # noqa: N802
            if self.path.startswith("/analyze"):
                body, ctype = ANALYZE_PAGE.encode(), "text/html"
            else:
                m = urllib.parse.urlparse(self.path)
                try:
                    i = int(urllib.parse.parse_qs(m.query).get("i", ["-1"])[0])
                    with open(todo[i], "rb") as f:
                        body = f.read()
                    ctype = "application/octet-stream"
                except (ValueError, IndexError, OSError):
                    self.send_response(404)
                    self.end_headers()
                    return
            self.send_response(200)
            self.send_header("Content-Type", ctype)
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
    return http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)


def index(progress=None):
    """Measure every new picture in the chosen folders (ones already measured are skipped)."""
    import screen
    old = {e["path"]: e for e in load_index()}
    pics = list(_pictures())
    todo = [p for p in pics if _needs_measuring(old.get(p), p)]
    if todo:
        srv = _server(todo)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        base = f"http://127.0.0.1:{srv.server_address[1]}"
        # its own hidden browser (port and profile), never the cooler screen's
        new_renderer = lambda: screen.WebRenderer(base + "/analyze", size=320, port=9334,  # noqa: E731
                                                  profile="wallpaper-index")
        r = new_renderer()
        orient = _csv_orientations()
        os.makedirs(THUMBS, exist_ok=True)
        try:
            for i, p in enumerate(todo):
                url = f"{base}/img?i={i}"
                th = thumb_path(p)
                want = not os.path.exists(th)
                try:
                    res = r.ws.call("Runtime.evaluate", expression=f"analyze({json.dumps(url)}, {json.dumps(want)})",
                                    awaitPromise=True, returnByValue=True)
                    v = res.get("result", {}).get("value")
                except OSError:              # the browser stopped answering: start a fresh one, skip this picture
                    r.close()
                    r = new_renderer()
                    v = None
                if not v:                    # unreadable (or still downloading): not retried until the file changes
                    try:
                        old[p] = {"path": p, "orientation": "unreadable", "unreadable": True, "pal": None,
                                  "mtime": os.path.getmtime(p)}
                    except OSError:
                        pass
                if v and v.get("thumb"):
                    try:
                        with open(th, "wb") as f:
                            f.write(base64.b64decode(v["thumb"].split(",", 1)[1]))
                    except (OSError, ValueError):
                        pass
                if v:
                    o = orient.get(os.path.basename(p)) or ("portrait" if v["h"] > v["w"] else "landscape")
                    old[p] = {"path": p, "w": v["w"], "h": v["h"], "orientation": o,
                              "avg": v["avg"], "dom": v["dom"], "colorful": v["colorful"], "pal": v.get("pal")}
                if progress and i % 20 == 0:
                    progress(i + 1, len(todo))
                if i % 100 == 0:
                    _save(list(old.values()))
        finally:
            r.close()
            srv.shutdown()
    entries = [e for e in old.values() if os.path.exists(e["path"])]
    _save(entries)
    return entries


def _save(entries):
    os.makedirs(os.path.dirname(INDEX), exist_ok=True)
    with open(INDEX, "w", encoding="utf-8") as f:
        json.dump(entries, f)


_loaded = {"mtime": None, "entries": []}


def load_index():
    """The measured pictures; read from disk only when the file changed (it's ~7 MB at 10,000 pictures).
    Callers must not change the entries in place."""
    try:
        mtime = os.path.getmtime(INDEX)
        if mtime != _loaded["mtime"]:
            with open(INDEX, encoding="utf-8") as f:
                _loaded.update(entries=json.load(f), mtime=mtime)
        return _loaded["entries"]
    except (OSError, ValueError):
        return []


def _lab(rgb01):
    """sRGB (0-1) -> CIELAB, the same formula the measuring page uses."""
    r, g, b = ((c / 12.92) if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb01)
    f = lambda t: t ** (1 / 3) if t > 0.008856 else 7.787 * t + 16 / 116  # noqa: E731
    x, y, z = f((r * 0.4124 + g * 0.3576 + b * 0.1805) / 0.95047), f(r * 0.2126 + g * 0.7152 + b * 0.0722), \
        f((r * 0.0193 + g * 0.1192 + b * 0.9505) / 1.08883)
    return 116 * y - 16, 500 * (x - y), 200 * (y - z)


def _palette_distance(pal, rgb):
    """0 = the picture's colourful part is all your colour, 1+ = nothing like it. Hue counts most (it's what
    people call 'the colour'), then lightness (neon vs dark), and a picture needs enough of the colour to count."""
    L, a, b = _lab([c / 255 for c in rgb])
    hue = math.atan2(b, a)
    colourful = match = 0.0
    for p in pal:
        L2, a2, b2 = p["lab"]
        c2 = math.hypot(a2, b2)
        if c2 < 10:                      # greys, black, white: background, not colour
            continue
        colourful += p["w"]
        dh = abs(math.atan2(b2, a2) - hue)
        dh = min(dh, 2 * math.pi - dh) * 180 / math.pi
        match += p["w"] * min(1, c2 / 30) * math.exp(-(dh / 22) ** 2 - 0.5 * ((L - L2) / 55) ** 2)
    if colourful < 0.02:
        return 1.2
    purity = match / colourful           # how much of the colourful part is your colour
    amount = min(1, match / 0.2)         # 20% of the picture in your colour is plenty
    return 1 - (0.55 * purity + 0.45 * amount)


def _distance(entry, rgb):
    h, s, v = colorsys.rgb_to_hsv(*(c / 255 for c in rgb))
    if s >= 0.15 and entry.get("pal"):
        return _palette_distance(entry["pal"], rgb)
    if s < 0.15:  # white / grey / black chosen: prefer calm, low-color pictures near that brightness
        a = entry["avg"]
        _h2, s2, v2 = colorsys.rgb_to_hsv(*a)
        return s2 * 2 + abs(v2 - v)
    dom = entry.get("dom")
    if not dom:
        return 9
    h2, s2, _v2 = colorsys.rgb_to_hsv(*dom)
    dh = min(abs(h - h2), 1 - abs(h - h2))
    return dh * 6 + (1 - min(1, entry.get("colorful", 0) * 3)) * 0.6 + abs(s - s2) * 0.3


def pick(rgb, orientation, entries=None, top=8):
    entries = entries if entries is not None else usable()
    pool = [e for e in entries if e["orientation"] == orientation]
    if not pool:
        return None
    scored = sorted((_distance(e, rgb), i, e) for i, e in enumerate(pool))
    best = scored[0][0]
    close = [e for d, _i, e in scored[:top] if d <= best + 0.1]   # variety, but only among real matches
    return random.choice(close)["path"]


# --- Windows per-monitor wallpaper (IDesktopWallpaper) ------------------------------
class _GUID(ctypes.Structure):
    _fields_ = [("a", ctypes.c_uint32), ("b", ctypes.c_uint16), ("c", ctypes.c_uint16), ("d", ctypes.c_ubyte * 8)]


def _guid(s):
    g = _GUID()
    ctypes.oledll.ole32.CLSIDFromString(s, ctypes.byref(g))
    return g


class _Wallpaper:
    def __init__(self):
        ctypes.oledll.ole32.CoInitialize(None)
        self.p = ctypes.c_void_p()
        ctypes.oledll.ole32.CoCreateInstance(
            ctypes.byref(_guid("{C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD}")), None, 0x17,
            ctypes.byref(_guid("{B92B56A9-8B55-4E14-9A89-0199BBB6F93B}")), ctypes.byref(self.p))
        self.vt = ctypes.cast(ctypes.cast(self.p, ctypes.POINTER(ctypes.c_void_p))[0],
                              ctypes.POINTER(ctypes.c_void_p))

    def _m(self, idx, *argtypes):
        return ctypes.WINFUNCTYPE(ctypes.HRESULT, ctypes.c_void_p, *argtypes)(self.vt[idx])

    def monitors(self):
        n = wintypes.UINT()
        self._m(6, ctypes.POINTER(wintypes.UINT))(self.p, ctypes.byref(n))
        out = []
        for i in range(n.value):
            mid = wintypes.LPWSTR()
            self._m(5, wintypes.UINT, ctypes.POINTER(wintypes.LPWSTR))(self.p, i, ctypes.byref(mid))
            rect = wintypes.RECT()
            try:
                self._m(7, wintypes.LPCWSTR, ctypes.POINTER(wintypes.RECT))(self.p, mid.value, ctypes.byref(rect))
            except OSError:
                continue  # monitor not attached
            w, h = rect.right - rect.left, rect.bottom - rect.top
            out.append((mid.value, "portrait" if h > w else "landscape"))
        return out

    def set(self, monitor_id, path):
        self._m(3, wintypes.LPCWSTR, wintypes.LPCWSTR)(self.p, monitor_id, os.path.abspath(path))

    def fill(self):
        self._m(10, ctypes.c_int)(self.p, 4)  # DWPOS_FILL

    def current(self, monitor_id):
        out = wintypes.LPWSTR()
        self._m(4, wintypes.LPCWSTR, ctypes.POINTER(wintypes.LPWSTR))(self.p, monitor_id, ctypes.byref(out))
        return out.value


def monitors():
    return _Wallpaper().monitors()


def current_wallpapers():
    w = _Wallpaper()
    return {mid: w.current(mid) for mid, _o in w.monitors()}


def set_wallpapers(choice):
    """choice: {monitor_id: path}"""
    w = _Wallpaper()
    w.fill()
    for mid, path in choice.items():
        w.set(mid, path)


def apply_for_color(rgb, keep=(), source=None):
    """Sets a matching picture on every monitor whose orientation is not in `keep` (screens you chose
    yourself). `source(rgb, orientation)` gives a picture for a screen shape (default: your folders)."""
    entries = usable()
    source = source or (lambda c, o: pick(c, o, entries) or pick(c, "landscape", entries))
    ensure_backup()
    w = _Wallpaper()
    chosen = {}
    for mid, orientation in w.monitors():
        if orientation in keep:
            continue
        p = source(rgb, orientation)
        if p:
            chosen[mid] = p
    if chosen:
        w.fill()
        for mid, p in chosen.items():
            w.set(mid, p)
    return chosen


def ranked(rgb, orientation, entries=None):
    """Every picture for that screen shape, best match for the color first."""
    entries = entries if entries is not None else usable()
    pool = [e for e in entries if e["orientation"] == orientation]
    pool.sort(key=lambda e: _distance(e, rgb))
    return pool


def set_orientation(orientation, path):
    """Puts one picture on every monitor of that shape (portrait or landscape)."""
    ensure_backup()
    w = _Wallpaper()
    w.fill()
    done = False
    for mid, o in w.monitors():
        if o == orientation:
            w.set(mid, path)
            done = True
    return done


def current_by_orientation():
    w = _Wallpaper()
    return {o: w.current(mid) for mid, o in w.monitors()}


# --- small previews for the picker (made once with Windows' own image code, cached in data\thumbs) ---
THUMBS = os.path.join(os.path.dirname(INDEX), "thumbs")
_THUMB_PS = r"""
Add-Type -AssemblyName System.Drawing
foreach ($line in Get-Content -LiteralPath $args[0] -Encoding UTF8) {
  $src, $dst = $line -split "`t"
  if (-not $src -or (Test-Path -LiteralPath $dst)) { continue }
  try {
    $img = [System.Drawing.Image]::FromFile($src)
    $w = 360; $h = [int]($img.Height * $w / $img.Width)
    if ($img.Height -gt $img.Width) { $h = 480; $w = [int]($img.Width * $h / $img.Height) }
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.DrawImage($img, 0, 0, $w, $h)
    $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
    $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
    $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 82L
    $bmp.Save($dst, $codec, $ep)
    $g.Dispose(); $bmp.Dispose(); $img.Dispose()
  } catch { }
}
"""
_thumb_job = threading.Lock()


def thumb_path(path):
    import hashlib
    return os.path.join(THUMBS, hashlib.sha1(path.encode("utf-8")).hexdigest() + ".jpg")


def make_thumbs(entries=None):
    """Makes the missing previews in the background (one hidden PowerShell run). Safe to call often."""
    if not _thumb_job.acquire(blocking=False):
        return
    def run():
        import subprocess
        import tempfile
        try:
            os.makedirs(THUMBS, exist_ok=True)
            todo = [e["path"] for e in (entries or load_index()) if not os.path.exists(thumb_path(e["path"]))]
            if not todo:
                return
            work = tempfile.mkdtemp(prefix="mochi-thumbs-")
            lst, ps = os.path.join(work, "list.txt"), os.path.join(work, "thumbs.ps1")
            with open(lst, "w", encoding="utf-8") as f:
                f.write("\n".join(f"{p}\t{thumb_path(p)}" for p in todo))
            with open(ps, "w", encoding="utf-8-sig") as f:
                f.write(_THUMB_PS)
            subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ps, lst],
                           creationflags=0x08000000, timeout=3600)
        except Exception:  # noqa: BLE001 - previews are a nicety; the full pictures still work
            pass
        finally:
            _thumb_job.release()
    threading.Thread(target=run, daemon=True).start()
