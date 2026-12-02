"""Round-trip test of assets/q565.js on a real Mochi screen frame (no device involved)."""
import json
import os
import sys
import time

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
import screen  # noqa: E402

screen.PORT = 9334   # keep clear of the service's renderer
r = screen.WebRenderer("http://127.0.0.1:8098/")
try:
    time.sleep(2)
    js = open(os.path.join(HERE, "assets", "q565.js"), encoding="utf-8").read()
    r.ws.call("Runtime.evaluate", expression=js)
    for fmt in ("jpeg", "png"):
        t0 = time.time()
        shot = r.ws.call("Page.captureScreenshot", format=fmt, **({"quality": 92} if fmt == "jpeg" else {}))["data"]
        t1 = time.time()
        test = """(async () => {
          const blob = await (await fetch('data:image/%s;base64,%s')).blob();
          const bmp = await createImageBitmap(blob);
          const c = new OffscreenCanvas(640, 640), g = c.getContext('2d'); g.drawImage(bmp, 0, 0, 640, 640);
          const d = g.getImageData(0, 0, 640, 640).data;
          const t0 = performance.now(); const q = Q565.encode(d, 640, 640); const t1 = performance.now();
          const dec = Q565.decode(q);
          let bad = 0;
          for (let i = 0; i < 640 * 640; i++) {
            const p = i * 4, v = ((d[p] & 0xF8) << 8) | ((d[p+1] & 0xFC) << 3) | (d[p+2] >> 3);
            if (dec.px[i] !== v) bad++;
          }
          const t2 = performance.now(); const b64 = await Q565.frame('%s', 'image/%s', 0); const t3 = performance.now();
          return JSON.stringify({bytes: q.length, encode_ms: +(t1 - t0).toFixed(1), decoded: dec.count, mismatches: bad,
                                 full_frame_ms: +(t3 - t2).toFixed(1), b64_len: b64.length});
        })()""" % (fmt, shot, shot, fmt)
        res = r.ws.call("Runtime.evaluate", expression=test, awaitPromise=True, returnByValue=True)
        out = json.loads(res["result"]["value"])
        out["capture_ms"] = int((t1 - t0) * 1000)
        print(fmt, out)
finally:
    r.close()
