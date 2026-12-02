// Shared by every Mochi screen design:
//   live readings, through the same hook NZXT CAM uses (window.nzxt.v1.onMonitoringDataUpdate)
//   your Lighting colours (?accent=&accent2=, then kept in step with Mochi RGB while showing)
//   a picture, GIF or video behind the design (?bg=  ?dim=0..0.85)
//   the NZXT logo on top (?logo=1)
//   believable numbers for the previews in the app (?demo=1)
(function () {
  const q = new URLSearchParams(location.search);
  const css = document.documentElement.style;
  const hex = (v, d) => "#" + String(v || d).replace("#", "");
  // Dark Lighting colours are brightened (as the app's previews do), so rings and gauges stay visible on the cooler.
  const lift = (h) => {
    const n = parseInt(String(h).replace("#", "").slice(0, 6), 16);
    if (isNaN(n)) return h;
    let c = [(n >> 16) & 255, (n >> 8) & 255, n & 255];
    const m = Math.max(...c);
    if (m && m < 205) c = c.map((v) => Math.min(255, Math.round(v * 205 / m)));
    return "#" + c.map((v) => v.toString(16).padStart(2, "0")).join("");
  };
  const setColors = (a, b) => { css.setProperty("--a", lift(a)); css.setProperty("--b", lift(b)); };
  setColors(hex(q.get("accent"), "FFB7C5"), hex(q.get("accent2"), "A7D8F0"));
  // NZXT CAM's Number / Text / Logo colours (?num=&txt=&logoc= as RRGGBB); white when not set
  for (const [key, prop] of [["num", "--num"], ["txt", "--txt"], ["logoc", "--logo"]]) {
    const c = q.get(key);
    if (c && /^[0-9a-f]{6}$/i.test(c)) css.setProperty(prop, "#" + c);
  }

  // Every reading NZXT CAM's screens offer: label, unit, decimals and the span a gauge covers.
  const METRICS = {
    cpu: { label: "CPU", unit: "°", digits: 0, lo: 25, hi: 100 },
    gpu: { label: "GPU", unit: "°", digits: 0, lo: 25, hi: 90 },
    liquid: { label: "Liquid", unit: "°", digits: 1, lo: 20, hi: 45 },
    cpuload: { label: "CPU load", unit: "%", digits: 0, lo: 0, hi: 100 },
    gpuload: { label: "GPU load", unit: "%", digits: 0, lo: 0, hi: 100 },
    cpuclock: { label: "CPU clock", unit: "GHz", digits: 2, lo: 0.8, hi: 6 },
    gpuclock: { label: "GPU clock", unit: "GHz", digits: 2, lo: 0.2, hi: 3.2 },
  };
  const data = {};
  Object.keys(METRICS).forEach((k) => (data[k] = null));
  const listeners = [], soundListeners = [];
  const num = (v) => (typeof v === "number" && isFinite(v) ? v : null);
  const clamp = (v) => Math.max(0, Math.min(1, v));
  const cs = getComputedStyle(document.documentElement);

  const M = (window.Mochi = {
    data, METRICS, demo: q.get("demo") === "1",
    param: (k, d) => q.get(k) || d,
    metric: (k) => METRICS[k] || METRICS.cpu,
    on: (fn) => { listeners.push(fn); fn(data); },
    onSound: (fn) => soundListeners.push(fn),
    text: (k) => (data[k] == null ? "--" : data[k].toFixed(M.metric(k).digits)),
    frac: (k) => { const m = M.metric(k), v = data[k]; return v == null ? 0 : clamp((v - m.lo) / (m.hi - m.lo)); },
    colors: () => [cs.getPropertyValue("--a").trim() || "#FFB7C5", cs.getPropertyValue("--b").trim() || "#A7D8F0"],
    // used by the older designs
    gauge: (el, v, lo, hi) => { if (el) el.style.setProperty("--p", ((v == null ? 0 : clamp((v - lo) / (hi - lo))) * 100).toFixed(1) + "%"); },
    fmt: (v, digits = 0) => (v == null ? "--" : Number(v).toFixed(digits)),
  });
  // The number with its unit, as markup: 54<span class="u deg">°</span>
  M.html = (k) => { const m = M.metric(k);
    return `${M.text(k)}<span class="u${m.unit === "°" ? " deg" : ""}">${m.unit}</span>`; };

  window.nzxt = { v1: { onMonitoringDataUpdate(d) {
    try {
      if (d.audio) { soundListeners.forEach((fn) => fn(d.audio)); if (!d.cpus && !d.gpus && !d.kraken) return; }
      const load = (v) => (num(v) == null ? null : v <= 1 ? v * 100 : v);      // CAM sends load as 0..1
      const ghz = (v) => (num(v) == null ? null : v / 1000);                    // and clocks in MHz
      const c = (d.cpus || [])[0], g = (d.gpus || [])[0];
      if (c) { data.cpu = num(c.temperature) ?? data.cpu; data.cpuload = load(c.load) ?? data.cpuload;
               data.cpuclock = ghz(c.frequency) ?? data.cpuclock; }
      if (g) { data.gpu = num(g.temperature) ?? data.gpu; data.gpuload = load(g.load) ?? data.gpuload;
               data.gpuclock = ghz(g.frequency) ?? data.gpuclock; }
      if (d.kraken) data.liquid = num(d.kraken.liquidTemperature) ?? data.liquid;
      listeners.forEach((fn) => fn(data));
    } catch (e) { /* keep drawing */ }
  } } };

  // Picture / GIF / video behind the design, and the NZXT logo.
  const stage = document.querySelector(".stage") || document.body;
  const bg = q.get("bg");
  if (bg) {
    const video = /\.(mp4|webm|mov|m4v)([?#]|$)/i.test(bg);
    const el = document.createElement(video ? "video" : "img");
    el.className = "media"; el.src = bg; el.alt = "";
    const frameValue = (key, fallback, low, high) => {
      const value = Number(q.get(key) ?? fallback);
      return Number.isFinite(value) ? Math.max(low, Math.min(high, value)) : fallback;
    };
    const position = `${frameValue("frame_x", 50, 0, 100)}% ${frameValue("frame_y", 50, 0, 100)}%`;
    el.style.objectPosition = el.style.transformOrigin = position;
    el.style.transform = `scale(${frameValue("zoom", 100, 100, 300) / 100})`;
    if (video) { el.autoplay = true; el.loop = true; el.muted = true; el.playsInline = true; }
    const dim = document.createElement("div");
    dim.className = "dim";
    dim.style.opacity = String(Math.max(0, Math.min(0.85, parseFloat(q.get("dim") || "0.35"))));
    stage.prepend(el, dim);
    document.documentElement.classList.add("has-media");
  }
  if (q.get("logo") === "1") {
    const logo = document.createElement("div");
    logo.className = "nzxtlogo"; logo.textContent = "NZXT";
    stage.append(logo);
    document.documentElement.classList.add("has-logo");
  }

  if (M.demo) {
    setTimeout(() => window.nzxt.v1.onMonitoringDataUpdate({ cpus: [{ temperature: 54, load: 0.37, frequency: 5300 }],
      gpus: [{ temperature: 46, load: 0.62, frequency: 2610 }], kraken: { liquidTemperature: 32.4 } }), 50);
  } else if (location.port && q.get("live") !== "0") {
    // On the cooler: follow Mochi RGB's Lighting colours as they change, without restarting the screen.
    setInterval(() => fetch("/api/quick", { cache: "no-store" }).then((r) => r.json())
      .then((s) => { if (s && s.color) setColors(s.color, s.color2 || s.color); }).catch(() => {}), 4000);
  }
})();
