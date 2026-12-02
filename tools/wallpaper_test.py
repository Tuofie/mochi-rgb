"""Check wallpaper matching works, then put the wallpapers back exactly as they were."""
import json
import os
import sys
import time
import urllib.request

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import wallpapers  # noqa: E402

before = wallpapers.current_wallpapers()
with open(os.path.join(HERE, "data", "wallpaper_before_test.json"), "w", encoding="utf-8") as f:
    json.dump(before, f, indent=1)
print("before:", json.dumps(before, indent=1))
print("index:", len(wallpapers.load_index()), "pictures")

req = urllib.request.Request("http://127.0.0.1:47900/api/wallpaper", data=json.dumps({"action": "match"}).encode(),
                             headers={"Content-Type": "application/json", "X-Mochi": "1"}, method="POST")
print("match reply:", urllib.request.urlopen(req, timeout=60).read().decode()[:400])
time.sleep(2)
after = wallpapers.current_wallpapers()
print("after:", json.dumps(after, indent=1))
changed = [m for m in after if after.get(m) != before.get(m)]
print("monitors changed:", len(changed), "of", len(after))

time.sleep(4)
wallpapers.set_wallpapers(before)
time.sleep(1)
print("restored exactly:", wallpapers.current_wallpapers() == before)
