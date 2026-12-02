// Mochi RGB effect previews: the same math as effects.py, drawn in the window and the quick panel.
// Expects the page to define `s` (the lighting settings) and `state` (for the temperature effects).
const hex = (h) => [1, 3, 5].map((i) => parseInt(h.slice(i, i + 2), 16));
const hsv = (h, sat = 1, v = 1) => { h = ((h % 1) + 1) % 1; const i = Math.floor(h * 6), f = h * 6 - i,
  p = v * (1 - sat), q = v * (1 - f * sat), t = v * (1 - (1 - f) * sat);
  return [[v, t, p], [q, v, p], [p, v, t], [p, q, v], [t, p, v], [v, p, q]][i % 6].map((x) => x * 255); };
const mix = (a, b, k) => a.map((v, i) => v + (b[i] - v) * k);
const sc = (c, k) => c.map((v) => v * k);
const PAST = ["#FFB7C5", "#FFCBA4", "#FFF1A8", "#B5EAD7", "#A7D8F0", "#C9B6E4", "#E0BBE4"].map(hex);
const FX = {
  "Static": (t, x, c) => c,
  "Breathing": (t, x, c, c2, sp) => sc(c, 0.5 - 0.5 * Math.cos(2 * Math.PI * t * sp / 4)),
  "Pulse": (t, x, c, c2, sp) => sc(c, Math.max(0, 1 - ((t * sp / 1.5) % 1) * 2.5)),
  "Heartbeat": (t, x, c, c2, sp) => { const p = (t * sp) % 1.2; return sc(c, 0.08 + 0.92 * Math.max(Math.exp(-((p - .1) ** 2) / .002), .7 * Math.exp(-((p - .35) ** 2) / .003))); },
  "Flash": (t, x, c, c2, sp) => ((t * sp * 2) % 1 < 0.15 ? c : [0, 0, 0]),
  "Spectrum cycle": (t, x, c, c2, sp) => hsv(t * sp / 10),
  "Rainbow wave": (t, x, c, c2, sp) => hsv(x - t * sp / 6),
  "Color wave": (t, x, c, c2, sp) => mix(c, c2, 0.5 + 0.5 * Math.sin(2 * Math.PI * (x * 1.5 - t * sp / 3))),
  "Gradient": (t, x, c, c2) => mix(c, c2, x),
  "Comet": (t, x, c, c2, sp) => { const d = ((t * sp / 2.5) % 1.2) - x; return d >= 0 ? sc(c, Math.max(0, 1 - d * 6)) : [0, 0, 0]; },
  "Starlight": (t, x, c, c2, sp) => { const seed = Math.floor(x * 997) * 7919, ph = (t * sp * .6 + (seed % 1000) / 1000) % 1;
    return mix(sc(c, .06), seed % 3 === 0 ? c2 : c, Math.max(0, Math.sin(Math.PI * ph)) ** 6); },
  "Fire": (t, x, c, c2, sp) => { const n = (Math.sin(x * 23 + t * sp * 7) + Math.sin(x * 51 - t * sp * 11) + Math.sin(t * sp * 5 + x * 7)) / 3, k = .55 + .45 * n; return [255 * k, 90 * k * k, 10 * k ** 3]; },
  "Candle": (t, x, c, c2, sp) => sc(c, Math.max(.2, .7 + .3 * Math.sin(t * 9 * sp + Math.sin(t * 23 * sp) * 2) * Math.sin(t * 3.1 * sp))),
  "Aurora": (t, x, c, c2, sp) => { const a = .5 + .5 * Math.sin(2 * Math.PI * (x * .8 + t * sp / 12)), b = .5 + .5 * Math.sin(2 * Math.PI * (x * 1.7 - t * sp / 9)); return sc(mix([20, 255, 160], [120, 80, 255], a), .35 + .65 * b); },
  "Ocean": (t, x, c, c2, sp) => mix([0, 40, 120], [0, 200, 220], .5 + .5 * Math.sin(2 * Math.PI * (x * 2 - t * sp / 5))),
  "Mochi pastels": (t, x, c, c2, sp) => { const p = (t * sp / 4 + x * 2) % 7, i = Math.floor(p); return mix(PAST[i], PAST[(i + 1) % 7], p - i); },
  "Police": (t, x, c, c2, sp) => { const side = x < .5, on = Math.floor(t * sp * 4) % 2 === (side ? 0 : 1); return on ? (side ? [255, 0, 0] : [0, 40, 255]) : [0, 0, 0]; },
  "Off": () => [0, 0, 0],
  // NZXT CAM style
  "Fading": (t, x, c, c2, sp) => mix(c, c2, .5 - .5 * Math.cos(2 * Math.PI * t * sp / 6)),
  "Marquee": (t, x, c, c2, sp) => (mod(Math.floor(x * 16 - t * sp * 2), 3) === 0 ? c : [0, 0, 0]),
  "Covering marquee": (t, x, c, c2, sp) => { const p = (t * sp / 3) % 2, [a, b] = p < 1 ? [c, c2] : [c2, c]; return x < p % 1 ? a : b; },
  "Alternating": (t, x, c, c2, sp) => ((Math.floor(x * 8) + Math.floor(t * sp * 1.5)) % 2 === 0 ? c : c2),
  "Super rainbow": (t, x, c, c2, sp) => hsv(x * 3 - t * sp / 2),
  "Rainbow pulse": (t, x, c, c2, sp) => { const p = t * sp / 1.5; return sc(hsv(Math.floor(p) * .17), Math.max(0, 1 - (p % 1) * 2.5)); },
  "Tai chi": (t, x, c, c2, sp) => mix(c2, c, clamp(Math.sin(2 * Math.PI * (x - t * sp / 4)) * 3 + .5)),
  "Water cooler": (t, x, c, c2, sp) => mix([0, 90, 255], [220, 240, 255], Math.max(0, Math.sin(2 * Math.PI * (x * 3 - t * sp / 2))) ** 8),
  "Loading": (t, x, c, c2, sp) => (x <= (t * sp / 3) % 1.15 ? c : sc(c, .05)),
  "Wings": (t, x, c, c2, sp) => { const e = (t * sp / 2) % 1.3 - Math.abs(x - .5) * 2; return e >= 0 ? sc(c, Math.max(0, 1 - e * 4)) : [0, 0, 0]; },
  "Liquid temperature": (t) => heat((state && state.kraken && state.kraken.status.liquid) ?? 25 + 15 * (.5 + .5 * Math.sin(t / 2)), 25, 40),
  // iCUE style
  "Color shift": (t, x, c, c2, sp) => { const p = (t * sp / 4) % 1; return p < .4 ? c : p < .5 ? mix(c, c2, (p - .4) * 10) : p < .9 ? c2 : mix(c2, c, (p - .9) * 10); },
  "Color pulse": (t, x, c, c2, sp) => { const p = (t * sp / 1.5) % 2; return sc(p < 1 ? c : c2, Math.sin(Math.PI * (p % 1))); },
  "Visor": (t, x, c, c2, sp) => { const pos = .5 - .5 * Math.cos(2 * Math.PI * t * sp / 3); return mix(sc(c2, .15), c, Math.max(0, 1 - Math.abs(x - pos) * 5) ** 1.5); },
  "Rain": (t, x, c, c2, sp) => { const l = Math.floor(x * 40), p = (t * sp * (.6 + .5 * hash(l)) + hash(l + 99)) % 1; return mix(sc(c2, .1), c, Math.max(0, 1 - p * 4)); },
  "Spiral rainbow": (t, x, c, c2, sp) => hsv((x * 5) % 1 + t * sp / 4),
  "Sequential": (t, x, c, c2, sp) => { const p = (t * sp / 3) % 2, fill = Math.floor((p % 1) * 12) / 12, pos = p < 1 ? x : 1 - x;
    return pos < fill ? (p < 1 ? c : c2) : (p < 1 ? c2 : c); },
  "Stack": (t, x, c, c2, sp) => { const n = 10, p = ((t * sp / 6) % 1) * n, room = 1 - Math.floor(p) / n;
    return x >= room ? c : Math.abs(x - (p % 1) * room) < .5 / n ? c : sc(c2, .08); },
  "Strobing": (t, x, c, c2, sp) => { const q = Math.floor(t * sp * 8); return q % 2 === 0 ? (Math.floor(q / 2) % 2 === 0 ? c : c2) : [0, 0, 0]; },
  "Temperature": (t) => heat((state && state.gpu && state.gpu.temp) ?? 35 + 45 * (.5 + .5 * Math.sin(t / 2)), 35, 80),
};
function mod(a, n) { return ((a % n) + n) % n; }
function clamp(v) { return Math.max(0, Math.min(1, v)); }
function hash(n) { const v = Math.sin(n * 12.9898) * 43758.5453; return v - Math.floor(v); }
function heat(v, cold, hot) { const k = clamp((v - cold) / (hot - cold));
  return k < .5 ? mix([0, 120, 255], [0, 255, 80], k * 2) : mix([0, 255, 80], [255, 20, 0], k * 2 - 1); }
// Dark colors (deep purple, forest green) glow brightly on real LEDs but look almost black on a
// screen. Previews and the window's accents lift them to a readable brightness, same hue; the
// colors sent to the devices are never changed.
function lift(c, floor = 205) {
  const m = Math.max(c[0], c[1], c[2]);
  if (!m || m >= floor) return c;
  const k = floor / m;
  return c.map((v) => Math.min(255, v * k));
}
const liftCss = (h) => { const [r, g, b] = lift(hex(h)); return `rgb(${r | 0},${g | 0},${b | 0})`; };
// Effects with no drawing here (G HUB's signature effects and animations, the ones that follow keys, screen or
// sound) come from the service, drawn by the same code the lights use: fxServer[name] = a row of colours.
const fxServer = {};
let fxBusy = false;
async function fetchFxStrips(names, cells, headers) {
  if (fxBusy) return;
  fxBusy = true;
  try {
    const r = await fetch(`/api/fxstrips?n=${cells}&names=${encodeURIComponent(names.join("|"))}`, { headers: headers || {} });
    if (r.ok) Object.assign(fxServer, await r.json());
  } catch (e) { /* the service is restarting: try again next time */ } finally { fxBusy = false; }
}
function paint(canvas, name, t, leds = 48) {
  const g = canvas.getContext("2d"), w = canvas.width = canvas.clientWidth * devicePixelRatio, h = canvas.height;
  const c = lift(hex(s.color || "#ffffff")), c2 = lift(hex(s.color2 || "#ffffff")), sp = +s.speed || 1, k = (+s.brightness || 100) / 100;
  const row = !FX[name] && fxServer[name];
  if (row) {
    for (let i = 0; i < leds; i++) {
      const [r, gg, b] = sc(lift(hex("#" + row[Math.min(row.length - 1, Math.floor(i * row.length / leds))])), k);
      g.fillStyle = `rgb(${r | 0},${gg | 0},${b | 0})`;
      g.fillRect(Math.floor(i * w / leds), 0, Math.ceil(w / leds) + 1, h);
    }
    return;
  }
  for (let i = 0; i < leds; i++) {
    const [r, gg, b] = sc((FX[name] || FX.Static)(t, i / (leds - 1), c, c2, sp * 1.6), k);
    g.fillStyle = `rgb(${r | 0},${gg | 0},${b | 0})`;
    g.fillRect(Math.floor(i * w / leds), 0, Math.ceil(w / leds) + 1, h);
  }
}
// Merge slider changes until dispatch and send one request at a time.
function makeControlQueue(write, onError, delay) {
  let draft = null, timer, chain = Promise.resolve(), queued = 0, revision = 0, generation = 0;
  function flush() {
    const body = draft, session = generation;
    draft = null;
    queued++;
    chain = chain.then(async () => {
      try {
        if (session === generation) await write(body);
      } finally {
        queued--;
      }
    }).catch(() => { if (session === generation) onError(); });
  }
  return {
    update(change, now) {
      revision++;
      draft = { ...draft, ...change };
      clearTimeout(timer);
      if (now) flush(); else timer = setTimeout(flush, delay);
    },
    reset() {
      generation++;
      revision++;
      clearTimeout(timer);
      draft = null;
    },
    get busy() { return draft !== null || queued > 0; },
    get revision() { return revision; },
  };
}
