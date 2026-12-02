// Q565: the compressed 16-bit image format NZXT CAM streams to the Kraken 2024 Elite screen.
// Format (seritools/q565, used by CAM; byte-checked against CAM by the camless project):
//   "q565", width u16 LE, height u16 LE, ops..., 0xFF
//   INDEX        00iiiiii                     colour-array entry i
//   DIFF         01rrggbb                     prev + (dr,dg,db) each -2..1 (+2 bias)
//   LUMA         100ggggg rrrrbbbb            dg -16..15 (+16), dr-dg / db-dg -8..7 (+8)
//   DIFF_INDEXED 101gggrr bbiiiiii            arr[i] + (dg -4..3, dr -2..1, db -2..1)
//   RUN          11nnnnnn                     prev repeated n+1 times (1..62)
//   LITERAL      0xFE lo hi                   RGB565 little-endian
//   END          0xFF
// Colour array: 64 x u16, slot = (lo + hi) & 63. INDEX/DIFF/RUN leave it alone; the rest store.
(function () {
  const sx5 = (v) => { v &= 31; return v >= 16 ? v - 32 : v; };
  const sx6 = (v) => { v &= 63; return v >= 32 ? v - 64 : v; };

  let outBuf = null;           // reused between frames (the result is read before the next frame starts)
  function encode(rgba, W, H) {
    const n = W * H;
    if (!outBuf || outBuf.length < 9 + n * 3) outBuf = new Uint8Array(9 + n * 3);
    const out = outBuf;
    out[0] = 0x71; out[1] = 0x35; out[2] = 0x36; out[3] = 0x35;          // "q565"
    out[4] = W & 255; out[5] = W >> 8; out[6] = H & 255; out[7] = H >> 8;
    let o = 8, prev = 0, run = 0;
    const arr = new Uint16Array(64);
    for (let i = 0; i < n; i++) {
      const p = i << 2;
      const px = ((rgba[p] & 0xF8) << 8) | ((rgba[p + 1] & 0xFC) << 3) | (rgba[p + 2] >> 3);
      if (px === prev) {
        run++;
        if (run === 62) { out[o++] = 0xFD; run = 0; }
        continue;
      }
      if (run) { out[o++] = 0xC0 | (run - 1); run = 0; }
      const pr = prev >> 11, pg = (prev >> 5) & 63, pb = prev & 31;
      prev = px;
      const s = ((px & 255) + (px >> 8)) & 63;
      if (arr[s] === px) { out[o++] = s; continue; }
      const r = px >> 11, g = (px >> 5) & 63, b = px & 31;
      const dr = sx5(r - pr), dg = sx6(g - pg), db = sx5(b - pb);
      if (dr >= -2 && dr <= 1 && dg >= -2 && dg <= 1 && db >= -2 && db <= 1) {
        out[o++] = 0x40 | ((dr + 2) << 4) | ((dg + 2) << 2) | (db + 2);
        continue;
      }
      arr[s] = px;
      const rg = dr - dg, bg = db - dg;
      if (dg >= -16 && dg <= 15 && rg >= -8 && rg <= 7 && bg >= -8 && bg <= 7) {
        out[o++] = 0x80 | (dg + 16);
        out[o++] = ((rg + 8) << 4) | (bg + 8);
        continue;
      }
      let done = false;
      for (let j = 0; j < 64; j++) {
        const e = arr[j];
        if (j === s) continue;   // arr[s] was just overwritten with px itself
        const er = sx5(r - (e >> 11)), eg = sx6(g - ((e >> 5) & 63)), eb = sx5(b - (e & 31));
        if (er >= -2 && er <= 1 && eg >= -4 && eg <= 3 && eb >= -2 && eb <= 1) {
          out[o++] = 0xA0 | ((eg + 4) << 2) | (er + 2);
          out[o++] = ((eb + 2) << 6) | j;
          done = true;
          break;
        }
      }
      if (done) continue;
      out[o++] = 0xFE; out[o++] = px & 255; out[o++] = px >> 8;
    }
    if (run) out[o++] = 0xC0 | (run - 1);
    out[o++] = 0xFF;
    return out.subarray(0, o);
  }

  function decode(buf) {   // used only to prove encode() round-trips
    const W = buf[4] | (buf[5] << 8), H = buf[6] | (buf[7] << 8), n = W * H;
    const px = new Uint16Array(n), arr = new Uint16Array(64);
    let o = 8, i = 0, prev = 0;
    const put = (v, store) => { prev = v; px[i++] = v; if (store) arr[((v & 255) + (v >> 8)) & 63] = v; };
    const mk = (r, g, b) => ((r & 31) << 11) | ((g & 63) << 5) | (b & 31);
    while (o < buf.length) {
      const t = buf[o++];
      if (t === 0xFF) break;
      if (t === 0xFE) { put(buf[o] | (buf[o + 1] << 8), true); o += 2; }
      else if ((t & 0xC0) === 0xC0) { for (let k = (t & 63) + 1; k > 0; k--) px[i++] = prev; }
      else if ((t & 0xC0) === 0x00) { put(arr[t & 63], false); }
      else if ((t & 0xC0) === 0x40) {
        put(mk((prev >> 11) + ((t >> 4) & 3) - 2, ((prev >> 5) & 63) + ((t >> 2) & 3) - 2, (prev & 31) + (t & 3) - 2), false);
      } else if ((t & 0xE0) === 0x80) {
        const t2 = buf[o++], dg = (t & 31) - 16;
        put(mk((prev >> 11) + dg + (t2 >> 4) - 8, ((prev >> 5) & 63) + dg, (prev & 31) + dg + (t2 & 15) - 8), true);
      } else {
        const t2 = buf[o++], e = arr[t2 & 63];
        put(mk((e >> 11) + (t & 3) - 2, ((e >> 5) & 63) + ((t >> 2) & 7) - 4, (e & 31) + (t2 >> 6) - 2), true);
      }
    }
    return { W, H, px, count: i };
  }

  // One canvas for every frame (a new 640x640 canvas per frame was ~1.6 MB of garbage each time).
  let canvas = null, ctx = null;
  async function frame(b64, mime, turns) {
    const blob = await (await fetch(`data:${mime};base64,${b64}`)).blob();
    const bmp = await createImageBitmap(blob);
    const W = 640, H = 640;
    if (!canvas) { canvas = new OffscreenCanvas(W, H); ctx = canvas.getContext("2d", { willReadFrequently: true }); }
    const g = ctx;
    g.setTransform(1, 0, 0, 1, 0, 0);
    if (turns & 3) { g.translate(W / 2, H / 2); g.rotate((turns & 3) * Math.PI / 2); g.translate(-W / 2, -H / 2); }
    g.drawImage(bmp, 0, 0, W, H);
    bmp.close();                 // free the decoded picture now, not at some later clean-up
    const q = encode(g.getImageData(0, 0, W, H).data, W, H);
    let s = "";
    for (let k = 0; k < q.length; k += 0x8000) s += String.fromCharCode.apply(null, q.subarray(k, k + 0x8000));
    return btoa(s);
  }

  self.Q565 = { encode, decode, frame };
})();
