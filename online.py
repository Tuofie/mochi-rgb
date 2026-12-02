"""Wallpapers from the internet that match your color, from Wallhaven (https://wallhaven.cc).

Wallhaven is a large free wallpaper library whose search can filter by color and screen shape, and
it needs no account. Only Safe-for-work pictures are asked for. The only thing sent is the search:
one of Wallhaven's 29 search colors (the one closest to your Lighting color) and the screen shape.
Downloaded pictures are kept in data\\wallpapers\\online (the 40 newest; older ones are removed).
"""
import json
import os
import random
import re
import threading
import time
import urllib.parse
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
CACHE = os.path.join(HERE, "data", "wallpapers", "online")
API = "https://wallhaven.cc/api/v1/search"
AGENT = "MochiRGB/2.0 (wallpaper matching)"
KEEP = 40
MAX_BYTES = 60 * 1024 * 1024        # 4K PNGs can be large
# Wallhaven's search colors (its API only accepts these)
PALETTE = ["660000", "990000", "cc0000", "cc3333", "ea4c88", "993399", "663399", "333399", "0066cc",
           "0099cc", "66cccc", "77cc33", "669900", "336600", "666600", "999900", "cccc33", "ffff00",
           "ffcc33", "ff9900", "ff6600", "cc6633", "996633", "663300", "000000", "999999", "cccccc",
           "ffffff", "424153"]
RATIOS = {"landscape": "16x9,16x10,21x9", "portrait": "9x16,10x16,9x18"}
# Quality first: Wallhaven's most-liked pictures at 4K; only if a colour + genre has none, its favourites at 1440p.
QUALITY = [({"sorting": "toplist", "topRange": "1y"}, {"landscape": "3840x2160", "portrait": "2160x3840"}),
           ({"sorting": "favorites"}, {"landscape": "3840x2160", "portrait": "2160x3840"}),
           ({"sorting": "favorites"}, {"landscape": "2560x1440", "portrait": "1440x2560"})]
# Genre -> (Wallhaven categories general/anime/people, tag search). Safe-for-work only, always.
GENRES = {"All": ("110", ""), "General": ("100", ""), "Anime": ("010", ""), "Nature": ("100", "nature"),
          "Landscapes": ("100", "landscape"), "Mountains": ("100", "mountains"), "Forest": ("100", "forest"),
          "Ocean": ("100", "sea"), "Sunset": ("100", "sunset"), "Night": ("100", "night"), "Space": ("110", "space"),
          "Abstract": ("110", "abstract"), "Minimalist": ("110", "minimalism"), "Cities": ("100", "cityscape"),
          "Architecture": ("100", "architecture"), "Cars": ("100", "car"), "Motorcycles": ("100", "motorcycle"),
          "Games": ("110", "video games"), "Fantasy": ("110", "fantasy art"), "Sci-fi": ("110", "science fiction"),
          "Cyberpunk": ("110", "cyberpunk"), "Digital art": ("110", "digital art"), "Pixel art": ("110", "pixel art"),
          "Animals": ("100", "animals"), "Flowers": ("100", "flowers"), "Movies & TV": ("110", "movies"),
          "Technology": ("100", "technology"), "Japan": ("110", "Japan"), "Rain": ("110", "rain"), "Snow": ("100", "snow")}
LEGACY = {"110": "All", "100": "General", "010": "Anime"}      # what the setting held before genres
FULL_URL = re.compile(r"^https://w\.wallhaven\.cc/full/[0-9a-z]{2}/wallhaven-[0-9a-z]+\.(jpg|jpeg|png)$")
_cache, _lock, _recent = {}, threading.Lock(), {}


def _hsv(hx):
    import colorsys
    return colorsys.rgb_to_hsv(int(hx[0:2], 16) / 255, int(hx[2:4], 16) / 255, int(hx[4:6], 16) / 255)


def nearest(rgb):
    """The Wallhaven search color that best matches `rgb`: same hue first, then brightness. (Plain
    color distance sent a dark purple to Wallhaven's grey and gave grey wallpapers.) Greys, black and
    white go to the closest neutral."""
    import colorsys
    h, s, v = colorsys.rgb_to_hsv(*(c / 255 for c in rgb))
    if s < 0.2 or v < 0.12:
        neutrals = [p for p in PALETTE if _hsv(p)[1] < 0.25]
        return min(neutrals, key=lambda p: abs(_hsv(p)[2] - v))

    def score(p):
        h2, s2, v2 = _hsv(p)
        if s2 < 0.25:
            return 9
        dh = min(abs(h - h2), 1 - abs(h - h2))
        return dh * 4 + abs(v - v2) * 0.8 + abs(s - s2) * 0.4
    return min(PALETTE, key=score)


def _get_json(url):
    req = urllib.request.Request(url, headers={"User-Agent": AGENT, "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=15) as r:
        return json.load(r)


def search(rgb, orientation, genre="All"):
    """Matching pictures for one screen shape: [{id, full, thumb, size}], best first (cached for an hour)."""
    color = nearest(rgb)
    genre = LEGACY.get(genre, genre if genre in GENRES else "All")
    cats, tag = GENRES[genre]
    key = (color, orientation, genre)
    with _lock:
        hit = _cache.get(key)
        if hit and time.time() - hit[0] < 3600:
            return hit[1]
    items = []
    for sort, size in QUALITY:
        q = {"colors": color, "categories": cats, "purity": "100", "order": "desc", **sort,
             "ratios": RATIOS.get(orientation, RATIOS["landscape"]), "atleast": size.get(orientation, size["landscape"])}
        if tag:
            q["q"] = tag
        data = _get_json(API + "?" + urllib.parse.urlencode(q)).get("data", [])
        items = [{"id": d["id"], "full": d["path"], "thumb": d.get("thumbs", {}).get("small", ""),
                  "size": d.get("resolution", "")} for d in data if FULL_URL.match(d.get("path", ""))]
        if len(items) >= 6:
            break
    with _lock:
        _cache[key] = (time.time(), items)
    return items


def download(full_url):
    """Saves one Wallhaven picture (only Wallhaven's own picture addresses are accepted)."""
    if not FULL_URL.match(full_url or ""):
        raise ValueError("That isn't a Wallhaven picture")
    os.makedirs(CACHE, exist_ok=True)
    dest = os.path.join(CACHE, os.path.basename(urllib.parse.urlparse(full_url).path))
    if not os.path.exists(dest):
        req = urllib.request.Request(full_url, headers={"User-Agent": AGENT})
        with urllib.request.urlopen(req, timeout=60) as r:
            if not r.headers.get("Content-Type", "").startswith("image/"):
                raise OSError("Wallhaven didn't send a picture")
            data = r.read(MAX_BYTES + 1)
        if len(data) > MAX_BYTES:
            raise OSError("That picture is too large")
        tmp = dest + ".part"
        with open(tmp, "wb") as f:
            f.write(data)
        os.replace(tmp, dest)
        _tidy()
    os.utime(dest)                       # newest first when tidying
    return dest


def _tidy():
    files = sorted((os.path.join(CACHE, n) for n in os.listdir(CACHE) if not n.endswith(".part")),
                   key=os.path.getmtime, reverse=True)
    for old in files[KEEP:]:
        try:
            os.remove(old)
        except OSError:
            pass


def pick(rgb, orientation, genre="All", top=12):
    """One of the best matching pictures for that screen shape, not one shown recently; downloaded and ready."""
    items = search(rgb, orientation, genre)[:top]
    if not items:
        return None
    seen = _recent.setdefault(orientation, [])
    fresh = [i for i in items if i["id"] not in seen] or items
    choice = random.choice(fresh)
    seen.append(choice["id"])
    del seen[:-6]
    return download(choice["full"])
