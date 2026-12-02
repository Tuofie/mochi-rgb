"""Picture position shared by the cooler settings and the local companion renderer."""
import json
from urllib.parse import parse_qs, urlsplit


COMPANION_URL = "http://127.0.0.1:8098/"
FRAME = {"zoom": (100, 300, 100), "frame_x": (0, 100, 50), "frame_y": (0, 100, 50)}


def normalize(key, value):
    low, high, _default = FRAME[key]
    try:
        number = int(value)
    except (TypeError, ValueError, OverflowError):
        raise ValueError("Choose a valid picture framing value") from None
    return str(max(low, min(high, number)))


def companion_script(url):
    """Apply framing to the companion's photo layer while leaving the pet and readings in place."""
    address = urlsplit(url)
    if address[:3] != ("http", "127.0.0.1:8098", "/"):
        return None
    query = parse_qs(address.query)
    if "photo" not in query or not set(FRAME).intersection(query):
        return None
    try:
        zoom, x, y = (int(normalize(key, query.get(key, [default])[0]))
                      for key, (_low, _high, default) in FRAME.items())
    except ValueError:
        return None
    css = f"#photo {{ object-position: {x}% {y}%; transform-origin: {x}% {y}%; transform: scale({zoom / 100}); }}"
    return f"""(() => {{
      if (location.origin !== 'http://127.0.0.1:8098' || location.pathname !== '/') return;
      const install = () => {{
        if (document.getElementById('mochi-rgb-photo-frame')) return;
        const style = document.createElement('style');
        style.id = 'mochi-rgb-photo-frame';
        style.textContent = {json.dumps(css)};
        document.head.append(style);
      }};
      if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', install, {{ once: true }});
      else install();
    }})()"""
