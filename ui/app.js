// Mochi RGB window. Talks only to the local service on this PC.
const $ = (s) => document.querySelector(s);
const PASTELS = ["#FFB7C5", "#FFCBA4", "#FFF1A8", "#B5EAD7", "#A7D8F0", "#C9B6E4", "#E0BBE4",
                 "#FF4D6D", "#FF9F1C", "#2EC4B6", "#3A86FF", "#8338EC", "#FFFFFF"];
let state = null, s = {}, t0 = performance.now();

// In the Mochi window (not a browser or the phone): the page is the title bar too.
if (window.chrome && chrome.webview) {
  document.documentElement.classList.add("inapp");
  const bar = $("#winbar");
  bar.addEventListener("mousedown", (e) => { if (e.button === 0 && e.target === bar) chrome.webview.postMessage("drag"); });
  bar.querySelectorAll("button").forEach((b) => { b.onclick = () => chrome.webview.postMessage(b.dataset.win); });
}

async function api(path, body) {
  const r = await fetch(path, { method: body === undefined ? "GET" : "POST",
    headers: { "Content-Type": "application/json", "X-Mochi": "1" },
    body: body === undefined ? undefined : JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) { toast(j.error || "Something went wrong", true); throw new Error(j.error); }
  return j;
}
function toast(msg, bad) {
  const t = $("#toast"); t.textContent = msg; t.className = "show" + (bad ? " bad" : "");
  clearTimeout(t._h); t._h = setTimeout(() => (t.className = ""), 2400);
}

// Effect previews (FX, paint, hex, mix, ...) come from fx.js, shared with the tray's quick panel. Effects fx.js has
// no drawing of (G HUB's signature effects and animations, the live ones) are drawn by the service (pollFxStrips).
function pollFxStrips() {
  if (!state || document.hidden || !$("#lighting").classList.contains("active")) return;
  const names = new Set([eqOf(s.effect)]);
  document.querySelectorAll(".effect canvas").forEach((cv) => names.add(eqOf(cv.dataset.fx)));
  const missing = [...names].filter((n) => !FX[n]);
  if (missing.length) fetchFxStrips(missing, 48);
}
let thumbsAt = 0;
function animate() {
  const t = (performance.now() - t0) / 1000;
  if ($("#lighting").classList.contains("active") && !document.hidden) {
    const fx = eqOf(s.effect);
    paint($("#preview"), fx, t, 80);
    // 92 thumbnails at 60 fps cost 2 CPU cores: only those on screen, 15 times a second
    if (t - thumbsAt >= 1 / 15) {
      thumbsAt = t;
      document.querySelectorAll(".effect canvas").forEach((cv) => {
        const r = cv.getBoundingClientRect();
        if (r.bottom > 0 && r.top < innerHeight) paint(cv, eqOf(cv.dataset.fx), t, 24);
      });
    }
    const row = !FX[fx] && fxServer[fx];
    const mid = FX[fx] ? FX[fx](t, .5, lift(hex(s.color)), lift(hex(s.color2)), +s.speed * 1.6)
      : row ? lift(hex("#" + row[row.length >> 1])) : [255, 183, 197];
    $("#preview").style.setProperty("--glow", `rgb(${mid.map((v) => v | 0)})`);
  }
  requestAnimationFrame(animate);
}

// ---------- live background ----------
const BG = { design: "aurora", visibility: 75 };
try {
  BG.design = localStorage.getItem("mochi.bg") || (localStorage.getItem("mochi.motion") === "0" ? "off" : "aurora");
  const amount = Number(localStorage.getItem("mochi.bgVisibility"));
  if (amount >= 20 && amount <= 100) BG.visibility = amount;
} catch (e) { /* private mode */ }
const BG_DESIGNS = { aurora: "Aurora", stars: "Starfield", waves: "Waves", bubbles: "Mochi bubbles", grid: "Neon grid",
  prism: "Prism", fireflies: "Fireflies", off: "Off" };
function setThemeVisibility() {
  const opacity = BG.design === "off" ? 0.76 : .8 - BG.visibility * .002;   // panels a touch see-through
  document.documentElement.style.setProperty("--theme-panel-opacity", opacity.toFixed(3));
  const slider = $("#bgVisibility");
  if (slider) { slider.value = BG.visibility; slider.disabled = BG.design === "off"; }
  if ($("#bgVisibilityOut")) $("#bgVisibilityOut").textContent = `${BG.visibility}%`;
}
function startBackground() {
  const cv = $("#bg"), g = cv.getContext("2d");
  setThemeVisibility();
  const R = Math.random;
  const blobs = Array.from({ length: 6 }, (_, i) => ({ x: R(), y: R(), r: .35 + R() * .3, vx: (R() - .5) * .00012, vy: (R() - .5) * .00012, k: i }));
  const dots = Array.from({ length: 70 }, () => ({ x: R(), y: R(), p: R() * 6.28, s: .4 + R() * 1.2 }));
  const fly = Array.from({ length: 220 }, () => ({ x: R() * 2 - 1, y: R() * 2 - 1, z: R() }));
  const mochi = Array.from({ length: 16 }, () => ({ x: R(), y: R(), r: 18 + R() * 46, v: .00004 + R() * .00008, p: R() * 6.28, k: (R() * 3) | 0 }));
  const rgba = (c, a) => `rgba(${c[0] | 0},${c[1] | 0},${c[2] | 0},${Math.min(1, a * (.45 + BG.visibility * .017))})`;
  let last = 0, previous = "";
  const draw = {
    aurora(w, h, now, C) {
      g.globalCompositeOperation = "lighter";
      for (const b of blobs) {
        b.x += b.vx * 16; b.y += b.vy * 16;
        if (b.x < -.2 || b.x > 1.2) b.vx *= -1; if (b.y < -.2 || b.y > 1.2) b.vy *= -1;
        const c = C[b.k % 3], rad = b.r * Math.max(w, h);
        const grd = g.createRadialGradient(b.x * w, b.y * h, 0, b.x * w, b.y * h, rad);
        grd.addColorStop(0, rgba(c, .16)); grd.addColorStop(1, "rgba(0,0,0,0)");
        g.fillStyle = grd; g.fillRect(0, 0, w, h);
      }
      for (const st of dots) { g.fillStyle = `rgba(255,255,255,${.25 + .25 * Math.sin(now / 900 + st.p)})`; g.fillRect(st.x * w, st.y * h, st.s, st.s); }
    },
    stars(w, h, now, C) {
      const cx = w / 2, cy = h / 2;
      for (const st of fly) {
        st.z -= .004; if (st.z <= .02) { st.x = R() * 2 - 1; st.y = R() * 2 - 1; st.z = 1; }
        const k = 1 / st.z, x = cx + st.x * cx * k * .6, y = cy + st.y * cy * k * .6;
        if (x < 0 || x > w || y < 0 || y > h) { st.z = 0; continue; }
        const c = C[(st.x * 10 | 0) & 1 ? 0 : 1], sz = Math.min(3.5, (1 - st.z) * 3.5);
        g.fillStyle = rgba(c, Math.min(1, (1 - st.z) * 1.45)); g.beginPath(); g.arc(x, y, sz, 0, 6.29); g.fill();
      }
    },
    waves(w, h, now, C) {
      g.lineWidth = 2.6;
      for (let k = 0; k < 7; k++) {
        const c = C[k % 3]; g.strokeStyle = rgba(c, .28); g.beginPath();
        for (let x = 0; x <= w; x += 12) {
          const y = h * (.35 + k * .06) + Math.sin(x / (180 + k * 30) + now / (1400 + k * 200)) * (40 + k * 8) + Math.sin(x / 90 + now / 900) * 8;
          x ? g.lineTo(x, y) : g.moveTo(x, y);
        }
        g.stroke();
      }
      const grd = g.createLinearGradient(0, 0, 0, h); grd.addColorStop(0, rgba(C[0], .08)); grd.addColorStop(1, rgba(C[1], .05));
      g.fillStyle = grd; g.fillRect(0, 0, w, h);
    },
    bubbles(w, h, now, C) {
      for (const m of mochi) {
        m.y -= m.v * 16; if (m.y < -.15) { m.y = 1.15; m.x = R(); }
        const x = m.x * w + Math.sin(now / 2000 + m.p) * 30, y = m.y * h, c = C[m.k];
        const grd = g.createRadialGradient(x - m.r * .3, y - m.r * .3, m.r * .1, x, y, m.r);
        grd.addColorStop(0, rgba([255, 255, 255], .28)); grd.addColorStop(.6, rgba(c, .2)); grd.addColorStop(1, rgba(c, 0));
        g.fillStyle = grd; g.beginPath(); g.ellipse(x, y, m.r * 1.1, m.r * .85, 0, 0, 6.29); g.fill();
      }
    },
    grid(w, h, now, C) {
      const hy = h * .55, t = (now / 1200) % 1;
      const sky = g.createLinearGradient(0, 0, 0, hy); sky.addColorStop(0, "rgba(0,0,0,0)"); sky.addColorStop(1, rgba(C[0], .18));
      g.fillStyle = sky; g.fillRect(0, 0, w, hy);
      g.strokeStyle = rgba(C[0], .36); g.lineWidth = 1.4;
      for (let k = 0; k < 18; k++) { const p = (k + t) / 18, y = hy + (h - hy) * p * p; g.beginPath(); g.moveTo(0, y); g.lineTo(w, y); g.stroke(); }
      g.strokeStyle = rgba(C[1], .29);
      for (let k = -14; k <= 14; k++) { g.beginPath(); g.moveTo(w / 2 + k * 18, hy); g.lineTo(w / 2 + k * w / 7, h); g.stroke(); }
      const sun = g.createRadialGradient(w / 2, hy, 0, w / 2, hy, h * .3); sun.addColorStop(0, rgba(C[0], .38)); sun.addColorStop(1, "rgba(0,0,0,0)");
      g.fillStyle = sun; g.fillRect(0, 0, w, h);
    },
    prism(w, h, now, C) {
      g.globalCompositeOperation = "lighter";
      for (let i = 0; i < C.length; i++) {
        const sweep = Math.sin(now / (4200 + i * 900) + i * 2) * .23;
        const x = w * (.26 + i * .24 + sweep), y = h * (.35 + i * .15);
        const radius = Math.max(w, h) * .54;
        const light = g.createRadialGradient(x, y, 0, x, y, radius);
        light.addColorStop(0, rgba(C[i], .22));
        light.addColorStop(.38, rgba(C[i], .1));
        light.addColorStop(1, rgba(C[i], 0));
        g.fillStyle = light;
        g.fillRect(0, 0, w, h);
        g.strokeStyle = rgba(C[i], .22);
        g.lineWidth = 2;
        g.beginPath(); g.moveTo(x - w * .27, 0); g.lineTo(x + w * .20, h); g.stroke();
      }
    },
    fireflies(w, h, now, C) {
      for (const [i, st] of dots.entries()) {
        const x = (st.x + .03 * Math.sin(now / 3400 + st.p)) * w;
        const y = (st.y + .04 * Math.sin(now / 4200 + st.p * 2)) * h;
        const rad = st.s * 10 + 4, glow = .16 + .45 * (.5 + .5 * Math.sin(now / 1400 + st.p));
        const light = g.createRadialGradient(x, y, 0, x, y, rad);
        light.addColorStop(0, rgba(C[i % C.length], glow));
        light.addColorStop(1, rgba(C[i % C.length], 0));
        g.fillStyle = light; g.fillRect(x - rad, y - rad, rad * 2, rad * 2);
      }
    },
  };
  function frame(now) {
    requestAnimationFrame(frame);
    if (document.hidden || now - last < 66) return;      // 15 fps is plenty for slow drifting light
    last = now;
    const w = innerWidth, h = innerHeight;
    // drawn at half resolution: soft gradients look the same, at a quarter of the pixels
    const resized = cv.width !== w >> 1 || cv.height !== h >> 1;
    if (resized) { cv.width = w >> 1; cv.height = h >> 1; }
    g.setTransform(.5, 0, 0, .5, 0, 0);
    if (!resized && previous === "off" && BG.design === "off") return;
    previous = BG.design;
    g.fillStyle = "#07080d"; g.fillRect(0, 0, w, h);
    const fn = draw[BG.design]; if (!fn) return;
    const C = [lift(hex(s.color || "#FFB7C5")), lift(hex(s.color2 || "#A7D8F0")), [201, 182, 228]];
    fn(w, h, now, C);
    g.globalCompositeOperation = "source-over";
  }
  requestAnimationFrame(frame);
}

// ---------- helpers ----------
const HEX_RE = /^#?[0-9a-fA-F]{6}$/;
const normHex = (v) => "#" + v.replace("#", "").toUpperCase();
const esc = (v) => String(v).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const INSIDE_CASE = ["memory", "motherboard", "cooler", "fans", "gpu"];
const ki = (p) => `<svg class="ki" viewBox="0 0 24 24" aria-hidden="true">${p}</svg>`;
const ICON = {
  gpu: ki('<rect x="2.5" y="6" width="19" height="11" rx="2"/><circle cx="9" cy="11.5" r="2.6"/><circle cx="16" cy="11.5" r="2.6"/><path d="M5 17v2"/>'),
  memory: ki('<rect x="3" y="7" width="18" height="9" rx="1.5"/><path d="M7 16v2.5M11 16v2.5M15 16v2.5M7 10v3M11 10v3M15 10v3"/>'),
  motherboard: ki('<rect x="3.5" y="3.5" width="17" height="17" rx="2"/><rect x="8" y="8" width="6" height="6" rx="1"/><path d="M17 7v10"/>'),
  cooler: ki('<circle cx="12" cy="12" r="8.5"/><circle cx="12" cy="12" r="4.5"/>'),
  fans: ki('<circle cx="12" cy="12" r="1.8"/><path d="M12 10.2c-.3-3 .4-6.4 3.4-6.6 2.2-.1 3.3 2 2.2 3.9-1 1.6-3.1 2.4-5.6 2.7zM13.8 12c3-.3 6.4.4 6.6 3.4.1 2.2-2 3.3-3.9 2.2-1.6-1-2.4-3.1-2.7-5.6zM12 13.8c.3 3-.4 6.4-3.4 6.6-2.2.1-3.3-2-2.2-3.9 1-1.6 3.1-2.4 5.6-2.7zM10.2 12c-3 .3-6.4-.4-6.6-3.4-.1-2.2 2-3.3 3.9-2.2 1.6 1 2.4 3.1 2.7 5.6z"/>'),
  keyboard: ki('<rect x="2.5" y="6.5" width="19" height="11" rx="2"/><path d="M6 10h.01M9 10h.01M12 10h.01M15 10h.01M18 10h.01M7.5 14h9"/>'),
  mouse: ki('<rect x="7" y="3.5" width="10" height="17" rx="5"/><path d="M12 7v3"/>'),
  accessory: ki('<path d="M5 20h14M8.5 20l2.5-11h2l2.5 11M12 9c0-3 1.8-5 5-5"/>'),
  microphone: ki('<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4M9 21h6"/>'),
  headset: ki('<path d="M4 14v-2a8 8 0 0 1 16 0v2"/><rect x="3" y="13" width="4" height="7" rx="1.5"/><rect x="17" y="13" width="4" height="7" rx="1.5"/>'),
};
// brand effects ("Razer Synapse: Wave") draw as their closest Mochi effect off that brand's devices
const eqOf = (fx) => (state.vendor_eq || {})[fx] || fx;
const short = (fx) => (fx.includes(": ") ? fx.slice(fx.indexOf(": ") + 2) : fx);
const suits = (fx, leds) => !Object.hasOwn(state.fallback || {}, eqOf(fx)) || leds >= (state.min_spatial || 6);
const shownAs = (fx, leds) => { const e = eqOf(fx); return suits(e, leds) ? e : (state.fallback || {})[e] || "Static"; };
function deviceEffectOptions(sameLabel, d, leds, whole, selected) {
  const groups = state.effect_groups || { Effects: state.effects };
  const base = d.device_effects || (d.natives || []).map((name) => ({ id: "native:" + name, name }));
  const own = base.flatMap((entry) => {
    if (whole || !entry.id.startsWith("native:")) return [entry];
    return entry.fallback ? [{ ...entry, id: entry.fallback }] : [];
  });
  const primary = new Map(own.map((entry) => [entry.id, entry]));
  const option = (id, text, attrs = "") => `<option value="${esc(id)}"${attrs}>${esc(text)}</option>`;
  const first = option("", sameLabel) + [...primary].map(([id, entry]) => option(id,
    entry.source === "software" ? `${entry.name} · software` :
    entry.source === "installed animation" ? `${entry.name} · app animation` : entry.name)).join("");
  const seen = new Set(primary.keys());
  const others = Object.entries(groups).map(([name, names]) => {
    const choices = names.filter((id) => !seen.has(id)).map((id) => {
      seen.add(id);
      return option(id, suits(id, leds) ? short(id) : `${short(id)} · as ${shownAs(id, leds)}`);
    });
    return choices.length ? `<optgroup label="${esc(name)}">${choices.join("")}</optgroup>` : "";
  }).join("");
  const otherSelected = !!selected && !primary.has(selected);
  const unresolved = otherSelected && !seen.has(selected) ? option(selected, "Saved effect unavailable", " disabled") : "";
  return `<label class="field"><span>Device effects${d.app ? ` · ${esc(d.app)}` : ""}</span>
      <select data-k="effect" data-fx-menu="device">${first}</select></label>
    <details class="effect-compatibility" ${otherSelected ? "open" : ""}>
      <summary>Other effects</summary><label class="field"><span>Compatibility effects</span>
      <select data-k="effect" data-fx-menu="other">${option("", "Choose another effect", " disabled")}${others}${unresolved}</select></label>
    </details>`;
}
function setSwatch(el, v) { if (el) { el.style.setProperty("--c", v); el.style.setProperty("--cg", liftCss(v)); } }

// ---------- lighting ----------
const lightingFields = ["effect", "color", "color2", "speed", "brightness", "case_brightness", "match_wallpaper"];
const lightingWrites = makeControlQueue((change) => api("/api/lighting", change), () => {
  if (!lightingWrites.busy) refresh().catch(() => {});
}, 30);
function buildLighting() {
  const groups = state.effect_groups || { Effects: state.effects };
  $("#effects").innerHTML = Object.entries(groups).map(([g, names]) => `<h4 class="fxgroup">${esc(g)}</h4>` + names.map((n) =>
    `<button class="effect" data-fx="${esc(n)}"><canvas data-fx="${esc(n)}" height="24"></canvas>${esc(short(n))}</button>`).join("")).join("");
  $("#effects").onclick = (e) => { const b = e.target.closest(".effect"); if (!b) return;
    s.effect = b.dataset.fx; t0 = performance.now(); syncLighting(); lightingWrites.update({ effect: s.effect }); };
  $("#pastels").innerHTML = PASTELS.map((c) => `<button style="background:${c}" data-c="${c}" title="${c}"></button>`).join("");
  $("#pastels").onclick = (e) => { const c = e.target.dataset.c; if (!c) return;
    s.color = c; syncLighting(); lightingWrites.update({ color: c, apply_wallpaper: true }); };
  $("#color").oninput = (e) => { s.color = e.target.value.toUpperCase(); syncLighting(); lightingWrites.update({ color: s.color }); };
  $("#color").onchange = (e) => lightingWrites.update({ color: e.target.value.toUpperCase(), apply_wallpaper: true });
  $("#color2").oninput = (e) => { s.color2 = e.target.value.toUpperCase(); syncLighting(); lightingWrites.update({ color2: s.color2 }); };
  for (const [id, k] of [["#colorHex", "color"], ["#color2Hex", "color2"]]) {
    $(id).onchange = (e) => {
      const v = e.target.value.trim();
      if (!HEX_RE.test(v)) { toast("Use a hex code like #FFB7C5", true); return syncLighting(); }
      s[k] = normHex(v); syncLighting();
      lightingWrites.update(k === "color" ? { color: s.color, apply_wallpaper: true } : { color2: s.color2 });
    };
    $(id).onkeydown = (e) => { if (e.key === "Enter") e.target.blur(); };
  }
  $("#brightness").oninput = (e) => { s.brightness = +e.target.value; syncLighting(); lightingWrites.update({ brightness: s.brightness }); };
  $("#caseBright").oninput = (e) => { s.case_brightness = +e.target.value; syncLighting(); lightingWrites.update({ case_brightness: s.case_brightness }); };
  $("#speed").oninput = (e) => { s.speed = +e.target.value; syncLighting(); lightingWrites.update({ speed: s.speed }); };
  $("#matchWall").onchange = (e) => {
    s.match_wallpaper = e.target.checked;
    lightingWrites.update({ match_wallpaper: s.match_wallpaper, apply_wallpaper: s.match_wallpaper });
  };
}
function syncLighting() {
  $("#color").value = s.color.toLowerCase(); $("#color2").value = s.color2.toLowerCase();
  setSwatch($("#color").parentElement, s.color); setSwatch($("#color2").parentElement, s.color2);
  if (document.activeElement !== $("#colorHex")) $("#colorHex").value = s.color.toUpperCase();
  if (document.activeElement !== $("#color2Hex")) $("#color2Hex").value = s.color2.toUpperCase();
  $("#brightness").value = s.brightness; $("#brightOut").textContent = s.brightness + "%";
  $("#caseBright").value = s.case_brightness ?? 50; $("#caseOut").textContent = (s.case_brightness ?? 50) + "%";
  $("#speed").value = s.speed; $("#speedOut").textContent = (+s.speed).toFixed(2) + "×";
  $("#matchWall").checked = !!s.match_wallpaper;
  $("#color2wrap").style.opacity = state.two_colors.includes(eqOf(s.effect)) ? 1 : .4;
  document.querySelectorAll(".effect").forEach((b) => b.classList.toggle("active", b.dataset.fx === s.effect));
  const custom = state.devices.filter((d) => {
    const t = tuneOf(d.name);
    return t.effect || t.off || Object.values(t.zones || {}).some((z) => z.effect || z.off) ||
      (t.groups || []).some((g) => g.effect || g.off);
  });
  const differ = state.devices.filter((d) => !custom.includes(d) && !suits(s.effect, d.leds));
  const vend = (state.vendor_eq || {})[s.effect] && s.effect.split(": ")[0];
  const notes = [];
  if (vend) notes.push(`Supported ${vend} devices can use their own effect. Other devices use ${eqOf(s.effect)}.`);
  if (differ.length) notes.push(`Devices with too few lights show ${shownAs(s.effect, 1)}: ${differ.map((d) => d.name).join(", ")}.`);
  if (custom.length) notes.push(`Device or zone overrides stay active on ${custom.map((d) => d.name).join(", ")}. Use Devices to change them.`);
  $("#fxNote").textContent = notes.join(" ");
  document.documentElement.style.setProperty("--glow", liftCss(s.color));
}

// ---------- devices ----------
let sel = null, devKey = "", frames = {}, tuneTimer = null, queuedTune = null;
let tuneRequest = Promise.resolve();
let pick = { mode: "device", zone: null, leds: [] };     // what the control panel edits
let dragging = false;
const tuneOf = (name) => (state.settings.tune || {})[name] || {};
function groupFor(t, leds) {
  const key = [...leds].sort((a, b) => a - b).join(",");
  return (t.groups || []).find((g) => [...g.leds].sort((a, b) => a - b).join(",") === key);
}
function buildDevices() {
  const key = state.devices.map((d) => d.name + d.leds + d.zones.length).join("|") + state.missing.length;
  if (key === devKey) return;
  devKey = key;
  $("#devList").innerHTML = state.devices.map((d) => `
    <button class="dev" data-dev="${esc(d.name)}"><div class="top"><span class="dot"></span><b>${ICON[d.kind] || "●"} ${esc(d.name)}</b></div>
      <small></small><div class="strip" data-strip="${esc(d.name)}" data-s="0" data-c="${d.leds}">${"<i></i>".repeat(Math.min(24, Math.max(1, d.leds)))}</div></button>`).join("") +
    state.missing.map((m) => `<div class="dev missing"><div class="top"><span class="dot"></span><b>${esc(m.name)}</b></div><small>${esc(m.why)}</small></div>`).join("");
  $("#devList").onclick = (e) => { const b = e.target.closest(".dev[data-dev]"); if (b && b.dataset.dev !== sel) { sel = b.dataset.dev; pick = { mode: "device", zone: null, leds: [] }; renderDetail(); } };
  if (!sel || !state.devices.some((d) => d.name === sel)) sel = state.devices[0] && state.devices[0].name;
  renderDetail();
}
function renderDetail() {
  const d = state.devices.find((x) => x.name === sel);
  document.querySelectorAll(".dev[data-dev]").forEach((b) => b.classList.toggle("active", b.dataset.dev === sel));
  if (!d) { $("#devDetail").innerHTML = "<p class='note'>No devices yet.</p>"; return; }
  const art = window.vendorArt(d) || window.deviceArt(d);
  $("#devDetail").classList.toggle("wide", !art);     // keyboard: full width on top, its controls in a row underneath
  $("#devDetail").innerHTML = `
    <div class="artcard glass">
      <div class="dhead"><h2>${ICON[d.kind] || "●"} ${esc(d.name)}<small>${d.leds} light${d.leds === 1 ? "" : "s"} · ${d.zones.length} zone${d.zones.length === 1 ? "" : "s"}</small>${d.link ? `<small class="dlink">${esc(d.link)}</small>` : ""}</h2>
        <label class="toggle" title="Lights on / off"><input type="checkbox" data-power><span></span></label></div>
      <div class="artbar"><button class="chip" data-pick="device">Whole device</button>
        ${d.zones.length > 1 ? d.zones.map(([zn, start]) => `<button class="chip" data-pick-zone="${esc(zn)}">${esc(zoneLabel(d, zn).split(" · ")[0])}${
          d.name === "SteelSeries Arctis 5" ? `<span class="cup-swatch" data-cup-swatch="${start}" aria-hidden="true"></span>` : ""}</button>`).join("") : ""}
        <span class="note">Click a lit area for its zone · click lights to pick them (Shift adds, drag to sweep)</span></div>
      <div class="artwrap ${art ? "" : "kbwrap"}">${art || keyboardHTML(d)}</div>
      <small class="note approx" ${d.approx ? "" : "hidden"}>${APPROX}</small>
    </div>
    <div class="ctlcard glass" id="ctlCard"></div>`;
  if (window.fillArtMasks) fillArtMasks($("#devDetail"));
  wireArt(d);
  $("#devDetail [data-power]").checked = d.on;
  renderControls();
}
const APPROX = "The device runs this effect on its own chip. The preview estimates its lighting from the effect settings.";
function wireArt(d) {
  const wrap = $("#devDetail .artwrap"), bar = $("#devDetail .artbar");
  bar.onclick = (e) => {
    const b = e.target.closest("button"); if (!b) return;
    pick = b.dataset.pickZone ? { mode: "zone", zone: b.dataset.pickZone, leds: [] } : { mode: "device", zone: null, leds: [] };
    renderControls();
  };
  const addLed = (el, add) => {
    const i = +el.dataset.i;
    if (pick.mode !== "leds" || !add) pick = { mode: "leds", zone: null, leds: [] };
    if (!pick.leds.includes(i)) pick.leds.push(i);
  };
  wrap.onpointerdown = (e) => {
    const l = e.target.closest("[data-i]");
    if (l) { addLed(l, e.shiftKey || e.ctrlKey); dragging = true; renderControls(); e.preventDefault(); return; }
    const z = e.target.closest("[data-zone]");
    if (z) {
      const whole = d.zones.length === 1 && d.zones[0][1] === 0 && d.zones[0][2] === d.leds;
      pick = whole ? { mode: "device", zone: null, leds: [] } : { mode: "zone", zone: z.dataset.zone, leds: [] };
      renderControls();
    }
  };
  wrap.onpointerover = (e) => { if (!dragging) return; const l = e.target.closest("[data-i]"); if (l) { addLed(l, true); renderControls(); } };
  onpointerup = () => { dragging = false; };
  $("#devDetail [data-power]").onchange = (e) => api("/api/device", { name: d.name, on: e.target.checked });
}
function pickLook(d) {
  const t = tuneOf(d.name), inside = INSIDE_CASE.includes(d.kind);
  const dev = { effect: t.effect || "", color: t.color || s.color, color2: t.color2 || s.color2,
    brightness: t.brightness ?? (inside ? (s.case_brightness ?? 50) : s.brightness), speed: t.speed || s.speed, off: false };
  if (pick.mode === "zone") {
    const z = (t.zones || {})[pick.zone] || {};
    return { effect: z.effect || "", color: z.color || dev.color, color2: z.color2 || dev.color2,
      brightness: z.brightness ?? dev.brightness, speed: z.speed || dev.speed, off: !!z.off, own: Object.keys(z).length > 0 };
  }
  if (pick.mode === "leds") {
    const g = groupFor(t, pick.leds) || {};
    return { effect: g.effect || "", color: g.color || dev.color, color2: g.color2 || dev.color2,
      brightness: g.brightness ?? dev.brightness, speed: g.speed || dev.speed, off: !!g.off, own: !!g.leds };
  }
  return { ...dev, own: Object.keys(t).length > 0 };
}
const zoneLabels = (name) => ((state.settings.zone_labels || {})[name] || {});
window.zoneLabel = (d, zone) => zoneLabels(d.name)[zone] || zone;     // your own name for a zone, if you gave one
function renderControls() {
  const d = state.devices.find((x) => x.name === sel); if (!d) return;
  const L = pickLook(d);
  const title = pick.mode === "zone" ? zoneLabel(d, pick.zone) : pick.mode === "leds" ? `${pick.leds.length} light${pick.leds.length === 1 ? "" : "s"} selected` : "Whole device";
  const same = pick.mode === "device" ? "Same as the main look" : "Same as the whole device";
  const scopeLeds = pick.mode === "zone" ? ((d.zones.find((z) => z[0] === pick.zone) || [0, 0, d.leds])[2])
    : pick.mode === "leds" ? pick.leds.length : d.leds;
  const stars = tuneOf(d.name).stars || 0;
  const starEffect = (effect) => ["Starlight", "native:Starlight"].includes(effect || s.effect)
    || state.vendor_eq?.[effect || s.effect] === "Starlight";
  $("#ctlCard").innerHTML = `
    <div class="ctlhead"><span class="badge">${pick.mode === "zone" ? "Zone" : pick.mode === "leds" ? "Selection" : "Device"}</span><h3>${esc(title)}</h3></div>
    ${deviceEffectOptions(same, d, scopeLeds, pick.mode === "device", L.effect)}
    <div class="field"><span>Color</span><div class="colorline"><label class="swatch mini"><input type="color" data-k="color"></label>
      <input class="hex" data-k="color" data-hex maxlength="7" spellcheck="false"></div></div>
    <div class="field"><span>Second color</span><div class="colorline"><label class="swatch mini"><input type="color" data-k="color2"></label>
      <input class="hex" data-k="color2" data-hex maxlength="7" spellcheck="false"></div></div>
    <div class="pastels mini">${PASTELS.map((c) => `<button style="background:${c}" data-c="${c}" title="${c}"></button>`).join("")}</div>
    <label class="field"><span>Brightness <output data-o="brightness"></output></span><input type="range" min="0" max="100" data-k="brightness"></label>
    <label class="field"><span>Speed <output data-o="speed"></output></span><input type="range" min="0.25" max="3" step="0.05" data-k="speed"></label>
    ${pick.mode === "device" && d.stars_max ? `<label class="field" data-stars ${starEffect(L.effect) ? "" : "hidden"}>
      <span>Starlight keys <output data-o="stars">${stars || "Auto"}</output></span>
      <input type="range" min="0" max="${d.stars_max}" value="${stars}" aria-valuetext="${stars || "Automatic"}" data-k="stars"></label>` : ""}
    ${pick.mode === "device" ? "" : `<label class="toggle"><input type="checkbox" data-k="on"><span></span>Lights on</label>`}
    ${pick.mode === "zone" ? `<div class="field"><span>Name (what's plugged in here)</span><div class="colorline">
      <input class="hex" data-zone-label maxlength="40" placeholder="${esc(pick.zone)}" value="${esc(zoneLabels(d.name)[pick.zone] || "")}" style="flex:1">
      <button class="ghost small" data-identify title="This zone flashes white for 4 seconds, everything else on the device goes dark; then it all comes back">Identify</button></div></div>` : ""}
    <div class="ctlfoot"><button class="ghost small" data-reset>${pick.mode === "device" ? "Match the main look" : pick.mode === "zone" ? "Reset zone" : "Reset these lights"}</button>
      ${pick.mode === "leds" ? `<button class="ghost small" data-clear>Clear selection</button>` : ""}</div>`;
  const card = $("#ctlCard");
  const primaryEffect = card.querySelector('[data-fx-menu="device"]');
  const otherEffect = card.querySelector('[data-fx-menu="other"]');
  if ([...primaryEffect.options].some((option) => option.value === L.effect)) {
    primaryEffect.value = L.effect;
    otherEffect.value = "";
  } else {
    primaryEffect.selectedIndex = -1;
    otherEffect.value = L.effect;
  }
  card.querySelectorAll('[data-k="color"],[data-k="color2"]').forEach((el) => {
    const v = L[el.dataset.k]; el.value = el.type === "color" ? v.toLowerCase() : v.toUpperCase(); if (el.type === "color") setSwatch(el.parentElement, v); });
  card.querySelector('[data-k="brightness"]').value = L.brightness; card.querySelector('[data-o="brightness"]').textContent = L.brightness + "%";
  card.querySelector('[data-k="speed"]').value = L.speed; card.querySelector('[data-o="speed"]').textContent = (+L.speed).toFixed(2) + "×";
  const on = card.querySelector('[data-k="on"]'); if (on) on.checked = !L.off;
  card.oninput = (e) => {
    const el = e.target, k = el.dataset.k;
    if (!k || k === "effect" || k === "on" || el.dataset.hex !== undefined) return;
    const v = el.type === "color" ? el.value.toUpperCase() : +el.value;
    if (el.type === "color") { setSwatch(el.parentElement, v); card.querySelector(`.hex[data-k="${k}"]`).value = v; }
    if (k === "brightness") card.querySelector('[data-o="brightness"]').textContent = v + "%";
    if (k === "speed") card.querySelector('[data-o="speed"]').textContent = (+v).toFixed(2) + "×";
    if (k === "stars") {
      card.querySelector('[data-o="stars"]').textContent = v || "Auto";
      el.setAttribute("aria-valuetext", v ? String(v) : "Automatic");
    }
    apply(d, { [k]: v });
  };
  card.onchange = (e) => {
    const el = e.target, k = el.dataset.k;
    if (k === "effect") {
      if (el === primaryEffect) otherEffect.value = "";
      else primaryEffect.selectedIndex = -1;
      const starControl = card.querySelector("[data-stars]");
      if (starControl) starControl.hidden = !starEffect(el.value);
      return apply(d, { effect: el.value }, true);
    }
    if (k === "on") return apply(d, { off: !el.checked }, true);
    if (el.dataset.zoneLabel !== undefined) {
      const label = el.value.trim();
      ((state.settings.zone_labels ||= {})[d.name] ||= {})[pick.zone] = label;
      return api("/api/zone-label", { name: d.name, zone: pick.zone, label }).then(() => { toast(label ? `Named "${label}"` : "Name removed"); devKey = ""; buildDevices(); });
    }
    if (el.dataset.hex !== undefined) {
      if (!HEX_RE.test(el.value.trim())) { toast("Use a hex code like #FFB7C5", true); return renderControls(); }
      const v = normHex(el.value.trim()); el.value = v; setSwatch(card.querySelector(`input[type=color][data-k="${k}"]`).parentElement, v);
      card.querySelector(`input[type=color][data-k="${k}"]`).value = v.toLowerCase();
      apply(d, { [k]: v }, true);
    }
  };
  card.onclick = (e) => {
    const c = e.target.dataset.c;
    if (c) { apply(d, { color: c }, true); return renderControls(); }
    if (e.target.dataset.clear !== undefined) { pick = { mode: "device", zone: null, leds: [] }; return renderControls(); }
    if (e.target.dataset.identify !== undefined) { api("/api/identify", { name: d.name, zone: pick.zone }).then(() => toast("Watch your PC: that strip flashes white for 4 seconds")); return; }
    if (e.target.dataset.reset !== undefined) {
      const t = tuneOf(d.name);
      if (pick.mode === "device") { delete (state.settings.tune || {})[d.name]; queueTune({ name: d.name, reset: true }, true); }
      else if (pick.mode === "zone") { if (t.zones) delete t.zones[pick.zone]; queueTune({ name: d.name, zone: pick.zone, reset: true }, true); }
      else { t.groups = (t.groups || []).map((g) => ({ ...g, leds: g.leds.filter((i) => !pick.leds.includes(i)) })).filter((g) => g.leds.length);
        queueTune({ name: d.name, ungroup: pick.leds }, true); }
      toast("Back to normal"); renderControls();
    }
  };
  markSelection(d);
}
function apply(d, change, now) {
  const t = ((state.settings.tune ||= {})[d.name] ||= {});
  let body;
  if (pick.mode === "zone") {
    const z = ((t.zones ||= {})[pick.zone] ||= {}); Object.assign(z, change);
    body = { name: d.name, zone: pick.zone, ...change };
  } else if (pick.mode === "leds") {
    if (!pick.leds.length) return;
    const cur = { ...pickLook(d) }; delete cur.own;
    const g = { leds: [...pick.leds], effect: cur.effect, color: cur.color, color2: cur.color2,
      brightness: cur.brightness, speed: cur.speed, off: cur.off, ...change };
    t.groups = (t.groups || []).map((o) => ({ ...o, leds: o.leds.filter((i) => !g.leds.includes(i)) })).filter((o) => o.leds.length);
    t.groups.push(g);
    body = { name: d.name, group: g };
  } else {
    Object.assign(t, change);
    body = { name: d.name, ...change };
  }
  queueTune(body, now);
}
function queueTune(body, immediate) {
  const selection = (change) => (change.group?.leds || []).slice().sort((a, b) => a - b).join(",");
  const flush = () => {
    clearTimeout(tuneTimer);
    if (!queuedTune) return;
    const data = queuedTune;
    queuedTune = null;
    tuneRequest = tuneRequest.then(() => api("/api/device-tune", data)).catch(() => {
      refresh().catch(() => {});
    });
  };
  if (queuedTune && (body.reset || body.ungroup || queuedTune.name !== body.name ||
      queuedTune.zone !== body.zone || selection(queuedTune) !== selection(body))) flush();
  queuedTune = { ...queuedTune, ...body };
  clearTimeout(tuneTimer);
  if (immediate) flush();
  else tuneTimer = setTimeout(flush, 40);
}
function markSelection(d) {
  const zoneSet = pick.mode === "zone" ? d.zones.find((z) => z[0] === pick.zone) : null;
  document.querySelectorAll("#devDetail [data-i]").forEach((el) => {
    const i = +el.dataset.i;
    const on = pick.mode === "leds" ? pick.leds.includes(i) : zoneSet ? i >= zoneSet[1] && i < zoneSet[1] + zoneSet[2] : false;
    el.classList.toggle("sel", on);
  });
  document.querySelectorAll("#devDetail [data-zone]").forEach((el) => el.classList.toggle("zsel", pick.mode === "zone" && el.dataset.zone === pick.zone));
  document.querySelectorAll("#devDetail [data-pick-zone]").forEach((b) => b.classList.toggle("active", pick.mode === "zone" && b.dataset.pickZone === pick.zone));
  const all = document.querySelector('#devDetail [data-pick="device"]'); if (all) all.classList.toggle("active", pick.mode === "device");
}
function syncDetail() {
  const d = state.devices.find((x) => x.name === sel); if (!d) return;
  const power = $("#devDetail [data-power]"); if (power) power.checked = d.on;
  const note = $("#devDetail .approx"); if (note) note.hidden = !d.approx;
}
function syncDeviceList() {
  for (const d of state.devices) {
    const b = document.querySelector(`.dev[data-dev="${CSS.escape(d.name)}"]`); if (!b) continue;
    const t = tuneOf(d.name), own = Object.keys(t).length > 0;
    b.classList.toggle("off", !d.on); b.classList.toggle("err", !!d.error);
    const bat = (state.battery || {})[d.name];
    const batTxt = bat ? ` · 🔋 ${bat.percent}%${bat.charging ? (bat.full ? " full" : " charging") : ""}` : "";
    b.querySelector("small").textContent = d.error || `${d.leds} light${d.leds === 1 ? "" : "s"}${d.zones.length > 1 ? " · " + d.zones.length + " zones" : ""}${batTxt}${own ? " · own look" : ""}`;
    b.classList.toggle("lowbat", !!(bat && bat.percent <= 20 && !bat.charging));
  }
}
// What a light looks like on screen. The service sends each LED as the screen should show it, at its real
// brightness (nothing brightened, nothing blurred). A light is its hue laid over its unlit look by that brightness:
// switched off it looks unlit, at full power it is the pure colour.
const UNLIT = [34, 37, 46], PLATE = [222, 220, 229], LEGEND = [168, 165, 180];
function lightOf(v) {
  const c = [0, 2, 4].map((i) => parseInt(v.slice(i, i + 2), 16)), peak = Math.max(...c), lv = peak / 255;
  const hue = peak ? c.map((x) => Math.round(x * 255 / peak)) : [0, 0, 0];
  return { lv, hue: `rgb(${hue})`, over: (base) => `rgb(${base.map((b, i) => Math.round(b + (hue[i] - b) * lv))})` };
}
let framesBusy = false;
async function pollFrames() {
  if (framesBusy || document.hidden || !$("#devices").classList.contains("active")) return;
  framesBusy = true;
  try { frames = await (await fetch("/api/frames")).json(); } catch (e) { return; } finally { framesBusy = false; }
  document.querySelectorAll("[data-strip]").forEach((st) => {
    const f = frames[st.dataset.strip]; if (!f) return;
    const c = +st.dataset.c, cells = st.children;
    for (let j = 0; j < cells.length; j++) { const v = f[Math.floor(j * c / cells.length)]; if (v) cells[j].style.background = lightOf(v).over(UNLIT); }
  });
  const f = frames[sel]; if (!f) return;
  document.querySelectorAll("#devDetail [data-cup-swatch]").forEach((swatch) => {
    const color = f[+swatch.dataset.cupSwatch];
    if (!color || swatch.dataset.color === color) return;
    swatch.dataset.color = color;
    swatch.style.backgroundColor = "#" + color;
    const button = swatch.closest("button");
    button.title = `${button.dataset.pickZone} · Preview ${color === "000000" ? "off" : "#" + color}`;
  });
  document.querySelectorAll("#devDetail [data-i], #devDetail [data-vled]").forEach((el) => {
    const v = f[+(el.dataset.i ?? el.dataset.vled)]; if (!v || el.dataset.c === v) return;
    el.dataset.c = v;
    const L = lightOf(v);
    if (el.classList.contains("P") || el.dataset.vled !== undefined) {      // a light in a picture: its own lit pixels only
      el.style.setProperty("--lit", L.hue); el.style.setProperty("--lv", L.lv.toFixed(3));
    } else if (el.classList.contains("key")) {                                // a key: its legend and the plate round its foot
      el.style.setProperty("--ring", L.over(PLATE)); el.style.setProperty("--leg", L.over(LEGEND));
    } else if (el instanceof SVGElement) {
      if (el.classList.contains("big")) el.style.stroke = L.over(UNLIT); else el.style.fill = L.over(UNLIT);
    } else el.style.background = L.over(UNLIT);
  });
  const img = document.querySelector("#devDetail .lcdimg");
  if (img && state.screen && state.screen.live && !img.dataset.busy) {
    img.dataset.busy = "1";
    const pre = new Image();
    pre.onload = () => { img.setAttribute("href", pre.src); delete img.dataset.busy; };
    pre.onerror = () => { delete img.dataset.busy; };
    pre.src = "/api/lcd?t=" + Date.now();
  }
}

// ---------- keyboard (Logitech G715, per-key ids) ----------
const L = (ch) => ch.charCodeAt(0) - 64;          // A=1 .. Z=26
// Standard ANSI tenkeyless layout (the G715): every row adds up to 18.25 key widths, so the columns line up.
const KB = [
  [["Esc", 0x26], [, , 1], ["F1", 0x37], ["F2", 0x38], ["F3", 0x39], ["F4", 0x3A], [, , .5], ["F5", 0x3B], ["F6", 0x3C], ["F7", 0x3D], ["F8", 0x3E], [, , .5], ["F9", 0x3F], ["F10", 0x40], ["F11", 0x41], ["F12", 0x42], [, , .25], ["PrtSc", 0x43], ["ScrLk", 0x44], ["Pause", 0x45]],
  [["`", 0x32], ["1", 0x1B], ["2", 0x1C], ["3", 0x1D], ["4", 0x1E], ["5", 0x1F], ["6", 0x20], ["7", 0x21], ["8", 0x22], ["9", 0x23], ["0", 0x24], ["-", 0x2A], ["=", 0x2B], ["Back", 0x27, 2], [, , .25], ["Ins", 0x46], ["Home", 0x47], ["PgUp", 0x48]],
  [["Tab", 0x28, 1.5], ...[..."QWERTYUIOP"].map((c) => [c, L(c)]), ["[", 0x2C], ["]", 0x2D], ["\\", 0x2E, 1.5], [, , .25], ["Del", 0x49], ["End", 0x4A], ["PgDn", 0x4B]],
  [["Caps", 0x36, 1.75], ...[..."ASDFGHJKL"].map((c) => [c, L(c)]), [";", 0x30], ["'", 0x31], ["Enter", 0x25, 2.25]],
  [["Shift", 0x69, 2.25], ...[..."ZXCVBNM"].map((c) => [c, L(c)]), [",", 0x33], [".", 0x34], ["/", 0x35], ["Shift", 0x6D, 2.75], [, , 1.25], ["↑", 0x4F]],
  [["Ctrl", 0x68, 1.25], ["Win", 0x6B, 1.25], ["Alt", 0x6A, 1.25], ["Space", 0x29, 6.25], ["Alt", 0x6E, 1.25], ["Fn", -1, 1.25], ["Menu", 0x62, 1.25], ["Ctrl", 0x6C, 1.25], [, , .25], ["←", 0x4D], ["↓", 0x4E], ["→", 0x4C]],
];
function keyboardHTML(d) {
  const used = new Set();
  // Each row is a 73-column grid (18.25 keys x 4 quarter steps), so the board always fits the panel width.
  const rows = KB.map((row, r) => `<div class="kbrow${r === 0 ? " frow" : ""}">${row.map(([label, id, w = 1]) => {
    const span = `grid-column:span ${Math.round(w * 4)}`;
    if (id === undefined) return `<span class="key gap" style="${span}"></span>`;
    const i = d.keys.indexOf(id); if (id >= 0) used.add(id);
    return `<span class="key ${i < 0 ? "none" : ""}" ${i >= 0 ? `data-i="${i}"` : ""} style="${span}"><b>${esc(label)}</b></span>`;
  }).join("")}</div>`).join("");
  const extra = d.keys.map((id, i) => [id, i]).filter(([id]) => !used.has(id));
  return `<div class="kbbody"><div class="kbtop"><span class="kbbrand">G715</span>
      <span class="kbmedia"><i></i><i></i><i></i><b title="Volume roller"></b></span></div>
    <div class="kb">${rows}</div></div>` + (extra.length ? `<div class="zl note" style="margin-top:12px">Other lights on the keyboard (not keys; Logitech doesn't say exactly where each sits)</div>
    <div class="leds">${extra.map(([id, i]) => `<span class="led" data-i="${i}" title="Light ${id}"></span>`).join("")}</div>` : "");
}

// ---------- screen ----------
function buildScreen() {
  $("#krakenBtn").onclick = async () => {
    const owned = state.kraken.owned;
    toast(owned ? "Handing the Kraken back to NZXT CAM…" : "Closing NZXT CAM and taking over…");
    await api("/api/kraken", { action: owned ? "release" : "take" }); refresh();
  };
  // Display Mode: picking one puts it on the cooler straight away, like NZXT CAM
  $("#modeSelect").onchange = (e) => { if (e.target.value) showMode(e.target.value); };
  $("#modeOpts").onclick = (e) => {
    const framing = e.target.closest("button[data-framing]");
    if (framing) {
      const panel = framing.closest(".frame-editor");
      const m = modeShown(); if (!m) return;
      if (framing.dataset.framing === "center") {
        panel.querySelectorAll("[data-frame]").forEach((input) => { input.value = FRAME_CONTROLS[input.dataset.frame].initial; });
        paintFraming(panel);
      } else {
        showMode(m.id, Object.fromEntries([...panel.querySelectorAll("[data-frame]")].map((input) => [input.dataset.frame, input.value])));
      }
      return;
    }
    const b = e.target.closest("button[data-opt]"), m = modeShown(); if (!b || !m) return;
    let v = b.dataset.v;
    if (b.dataset.opt === "items") {
      const on = new Set((m.opts.items || "").split(",").filter(Boolean));
      if (on.has(v)) on.delete(v); else on.add(v);
      if (!on.size) { toast("The carousel needs at least one screen", true); return; }
      v = [...on].join(",");
    }
    showMode(m.id, { [b.dataset.opt]: v });
  };
  $("#modeOpts").onchange = (e) => {
    const el = e.target, m = modeShown(); if (!m) return;
    if (el.id === "picUpload") { addPicture(el.files[0]); return; }
    if (el.dataset.opt === "dim") { showMode(m.id, { dim: (+el.value / 100).toFixed(2) }); return; }
    if (el.dataset.opt) showMode(m.id, { [el.dataset.opt]: el.type === "checkbox" ? (el.checked ? "1" : "0") : el.value });
  };
  $("#modeOpts").oninput = (e) => {
    if (e.target.dataset.opt === "dim") e.target.previousElementSibling.textContent = e.target.value + "%";
    if (e.target.dataset.frame) paintFraming(e.target.closest(".frame-editor"));
  };
  loadPictures();
  $("#lcd").oninput = (e) => { $("#lcdOut").textContent = e.target.value + "%"; };
  $("#lcd").onchange = (e) => api("/api/screen-brightness", { value: +e.target.value });
}
const FRAME_CONTROLS = {
  zoom: { label: "Zoom", min: 100, max: 300, initial: 100 },
  frame_x: { label: "Horizontal position", min: 0, max: 100, initial: 50 },
  frame_y: { label: "Vertical position", min: 0, max: 100, initial: 50 },
};
function paintFraming(panel) {
  const values = {};
  for (const input of panel.querySelectorAll("[data-frame]")) {
    values[input.dataset.frame] = Number(input.value);
    input.previousElementSibling.textContent = `${input.value}%`;
  }
  const media = panel.querySelector(".frame-preview > *");
  media.style.objectPosition = media.style.transformOrigin = `${values.frame_x}% ${values.frame_y}%`;
  media.style.transform = `scale(${values.zoom / 100})`;
}
function framingEditor(picture, options) {
  const src = esc(picture.url);
  return `<div class="frame-editor"><div class="frame-preview" aria-label="Circular crop preview">
    ${picture.video ? `<video muted loop autoplay playsinline src="${src}"></video>` : `<img src="${src}" alt="Selected photo crop">`}</div>
    <div>${Object.entries(FRAME_CONTROLS).map(([key, control]) => `<label class="slider">${control.label}<output></output>
      <input type="range" min="${control.min}" max="${control.max}" value="${esc(options[key] ?? control.initial)}" data-frame="${key}"></label>`).join("")}
    <div class="frame-buttons"><button class="ghost small" data-framing="center">Reset framing</button>
      <button class="primary small" data-framing="apply">Apply framing</button></div></div></div>`;
}
// The cooler screen, laid out like NZXT CAM's LCD page: one Display Mode dropdown (CAM's modes, with CAM's names
// and in CAM's order, plus Mochi on top), then the settings of the mode showing. Every change goes straight to the cooler.
const READINGS = { cpu: "CPU Temperature", gpu: "GPU Temperature", liquid: "Liquid Temperature", cpuload: "CPU Load",
                   gpuload: "GPU Load", cpuclock: "CPU Clock Speed", gpuclock: "GPU Clock Speed" };
const STYLE_NAMES = { radial: "Radial Fill", full: "Full Fill", radial2: "Radial Gradient", ring: "Circle", bars: "Bars" };
const MODE_LABELS = { mochi: "Mochi · your pet with CPU, GPU and Liquid" };
const MODE_NOTES = {
  mochi: "Mochi, with your CPU, GPU and Liquid readings and the NZXT logo, over the picture you pick below.",
  media: "Your picture, GIF or video on the whole screen.",
  audio: "Moves to whatever your PC plays. Nothing is recorded.",
  carousel: "Shows the screens you pick, one after another.",
  web: "Web integrations you saved in NZXT CAM.",
  color: "Your Lighting color, all over the screen.",
  liquid_hw: "The liquid temperature, drawn by the cooler itself.",
};
let modeKey = "", optKey = "", pictures = [], pendingMode = null;
let screenChanges = Promise.resolve(), latestScreenChange = 0;
const modeShown = () => (state.designs || []).find((m) => m.id === (pendingMode || (state.screen && state.screen.design)));
function showMode(id, options) {
  const m = (state.designs || []).find((x) => x.id === id);
  const change = ++latestScreenChange;
  pendingMode = id; optKey = ""; syncModes();
  // Settings may be edited while switching modes. Send requests in selection order.
  screenChanges = screenChanges.then(async () => {
    try {
      await api("/api/screen", options ? { design: id, options } : { design: id });
      if (change !== latestScreenChange) return;
      pendingMode = null;
      if (!options) toast(`Selected ${m ? m.name : id}`);
      await refresh();
    } catch (e) { /* Keep the mode's options open so a missing picture, for example, can be added. */ }
  });
  return screenChanges;
}
async function loadPictures() {
  try { pictures = await (await fetch("/api/media", { cache: "no-store" })).json(); } catch (e) { pictures = []; }
  optKey = ""; if (state) syncModes();
}
async function addPicture(f) {
  const m = modeShown(); if (!f || !m) return;
  toast("Adding " + f.name + "…");
  const r = await fetch("/api/upload", { method: "POST", body: f,
    headers: { "X-Mochi": "1", "X-Purpose": "background", "X-Filename": encodeURIComponent(f.name) } });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) { toast(j.error || "Couldn't add that picture", true); return; }
  await loadPictures();
  showMode(m.id, { bg: j.name });
}
function syncModes() {
  const list = state.designs || [], sc = state.screen || {}, cur = pendingMode || sc.design || "";
  const key = JSON.stringify([list.map((m) => m.id), cur, sc.mode]);
  const select = $("#modeSelect");
  if (key !== modeKey) {
    modeKey = key;
    const opt = (m) => `<option value="${esc(m.id)}">${esc(MODE_LABELS[m.id] || m.name)}</option>`;
    select.innerHTML = (cur ? "" : `<option value="">${sc.mode === "gif" ? "A saved NZXT screen" : "Pick what the cooler shows…"}</option>`)
      + list.filter((m) => !m.extra).map(opt).join("")
      + `<optgroup label="More from Mochi RGB">${list.filter((m) => m.extra).map(opt).join("")}</optgroup>`;
    select.value = cur;
  } else if (document.activeElement !== select) select.value = cur;
  syncModeOpts();
}
function syncModeOpts() {
  const m = modeShown();
  const key = JSON.stringify([m && m.id, m && m.opts, pictures.map((p) => p.name), (state.web_screens || []).length]);
  if (key === optKey) return;
  optKey = key;
  $("#modeNote").textContent = m ? MODE_NOTES[m.id] || "" : "Pick a Display Mode to show it on your cooler.";
  if (!m) { $("#modeOpts").innerHTML = ""; return; }
  const o = m.opts || {}, has = (c) => m.controls.includes(c), parts = [];
  const section = (title, body) => parts.push(`<div class="optsec"><h4>${title}</h4>${body}</div>`);
  const pick = (k, label) => `<label class="field">${label}<select data-opt="${k}">${Object.entries(READINGS)
    .map(([v, n]) => `<option value="${v}"${o[k] === v ? " selected" : ""}>${n}</option>`).join("")}</select></label>`;
  const toggle = (k, label) => `<label class="toggle"><input type="checkbox" data-opt="${k}"${o[k] === "1" ? " checked" : ""}><span></span>${label}</label>`;
  const color = (k, label) => `<label class="colorpick"><input type="color" data-opt="${k}" value="#${esc(o[k] || "FFFFFF")}">${label}</label>`;
  if (has("show")) section("Reading", pick("show", "Reading"));
  if (has("c")) section("Reading", `<div class="optrow">${pick("a", "Primary Reading")}${pick("b", "Secondary Reading")}${pick("c", "Secondary Reading")}</div>`);
  else if (has("a")) section("Reading", `<div class="optrow">${pick("a", m.id === "particles" ? "Reading 1 · Left Side" : "Reading 1")}${pick("b", m.id === "particles" ? "Reading 2 · Right Side" : "Reading 2")}</div>`);
  if ((m.styles || []).length) section("Visualization", `<div class="seg">${m.styles.map((st) =>
    `<button data-opt="style" data-v="${st}" class="${o.style === st ? "active" : ""}">${STYLE_NAMES[st] || st}</button>`).join("")}</div>`);
  if (has("bg")) {
    const pics = pictures.filter((p) => !(m.images_only && p.video));
    const dim = Math.round((o.dim === undefined || o.dim === "" ? 0.35 : +o.dim) * 100);
    section(m.id === "media" ? "Image/GIF" : "Background", `<div class="pics">
      ${m.needs_bg ? "" : `<button class="pic none${!o.bg ? " active" : ""}" data-opt="bg" data-v="">${m.id === "mochi" ? "Mochi's own" : "Colors"}</button>`}
      ${pics.map((p) => `<button class="pic${o.bg === p.name ? " active" : ""}" data-opt="bg" data-v="${esc(p.name)}" title="${esc(p.name)}">${p.video
        ? "<span>Video</span>" : `<img loading="lazy" src="${esc(p.url)}" alt="">`}</button>`).join("")}
      <label class="pic add" title="Add a picture"><input type="file" id="picUpload" accept="${m.images_only ? "image/*" : "image/*,video/*"}"><span>+ Add</span></label></div>
      <small class="note">${m.images_only ? "Supports GIF, PNG and JPG." : "Supports GIF, PNG and JPG, and MP4 or WEBM videos."}</small>`
      + (has("dim") && o.bg ? `<label class="slider">Darken it <output>${dim}%</output><input type="range" min="0" max="85" value="${dim}" data-opt="dim"></label>` : ""));
    const picture = pics.find((p) => p.name === o.bg);
    if (has("zoom") && picture) section("Picture framing", framingEditor(picture, o));
  }
  if (has("temps")) section("Readings", toggle("temps", "Show CPU · GPU · Liquid on top"));
  if (has("logo")) section("Logo", `<div class="optrow">${toggle("logo", "NZXT logo")}${has("logoc") ? color("logoc", "Logo") : ""}</div>`);
  if (has("num")) section("Colors", `<div class="optrow">${color("num", "Number")}${color("txt", "Text")}</div>`);
  if (has("h24")) section("Format", `<div class="seg">${[["0", "12-Hour Clock"], ["1", "24-Hour Clock"]].map(([v, n]) =>
    `<button data-opt="h24" data-v="${v}" class="${(o.h24 || "0") === v ? "active" : ""}">${n}</button>`).join("")}</div>`);
  if (has("url")) section("Web Integration", (state.web_screens || []).length
    ? `<select data-opt="url">${state.web_screens.map(([t, u]) => `<option value="${esc(u)}"${o.url === u ? " selected" : ""}>${esc(t)}</option>`).join("")}</select>`
    : '<p class="note">No web integrations are saved in NZXT CAM yet.</p>');
  if (has("items")) {
    const on = (o.items || "").split(",");
    section("Faces", `<div class="chips">${(state.designs || []).filter((x) => x.kind === "page" && x.id !== "carousel")
      .map((x) => `<button class="chip${on.includes(x.id) ? " active" : ""}" data-opt="items" data-v="${x.id}">${esc(x.name)}</button>`).join("")}</div>
      <div class="optline"><span>Each one for</span><div class="seg">${[5, 10, 15, 30, 60].map((n) =>
        `<button data-opt="every" data-v="${n}" class="${+o.every === n ? "active" : ""}">${n} s</button>`).join("")}</div></div>`);
  }
  $("#modeOpts").innerHTML = parts.join("") || '<p class="note">Nothing to set up for this one.</p>';
  const framing = $("#modeOpts .frame-editor");
  if (framing) paintFraming(framing);
}
function syncScreen() {
  const k = state.kraken;
  $("#krakenTitle").textContent = k.owned ? "Mochi RGB is running your Kraken" : "NZXT CAM is running your Kraken";
  $("#krakenText").textContent = k.owned ? "Screen, pump, fans and ring are all controlled here." : "Take over to control the screen, pump, fans and ring from here. NZXT CAM will close.";
  $("#krakenBtn").textContent = k.owned ? "Give back to NZXT CAM" : "Take over";
  $("#screenControls").classList.toggle("locked", !k.owned);
  const sc = state.screen || {};
  syncModes();
  $("#lcdInfo").textContent = sc.mode === "web" ? (state.screen_fps ? `Streaming live at ${Math.round(state.screen_fps)} frames per second` : "Streaming live")
    : sc.mode === "gif" ? "Showing a saved NZXT screen" : sc.mode === "liquid" ? "Showing the cooler's own liquid temperature"
    : sc.mode === "custom" ? "Showing your picture" : sc.mode === "color" ? "Showing your Lighting color" : "";
  $("#lcd").value = s.screen_brightness; $("#lcdOut").textContent = s.screen_brightness + "%";
}

// ---------- cooling ----------
const coolingWrites = makeControlQueue(async (change) => {
  await api("/api/cooling", change);
  toast(Object.values(change)[0]);
}, () => { if (!coolingWrites.busy) refresh().catch(() => {}); }, 0);
function buildCooling() {
  const seg = (el, list, key, field) => { el.innerHTML = list.map((n) => `<button data-v="${esc(n)}">${esc(n)}</button>`).join("");
    el.onclick = (e) => { const v = e.target.dataset.v; if (!v) return; s[key] = v; syncCooling(); coolingWrites.update({ [field]: v }, true); }; };
  seg($("#pumpPresets"), state.cooling, "cooling", "pump");
  seg($("#fanPresets"), state.fans, "fans", "fans");
  seg($("#gpuFanPresets"), state.gpu_fan_presets || [], "gpu_fans", "gpu_fans");
}
function gauge(id, v, lo, hi) {
  const el = $(id + " .ring"); if (!el) return;
  el.querySelector("b").textContent = v != null ? Math.round(v) : "—";
  const k = v != null ? Math.max(0, Math.min(1, (v - lo) / (hi - lo))) : 0;
  el.style.setProperty("--p", k * 100 + "%");
  el.style.setProperty("--c", `rgb(${heat(lo + k * (hi - lo), lo, hi).map((x) => x | 0)})`);
}
const FAN_SVG = `<svg viewBox="0 0 100 100" class="fanico" aria-hidden="true"><rect x="4" y="4" width="92" height="92" rx="16" class="fr"/>
  ${[[14, 14], [86, 14], [14, 86], [86, 86]].map(([x, y]) => `<circle cx="${x}" cy="${y}" r="4" class="sc"/>`).join("")}
  <circle cx="50" cy="50" r="40" class="hole"/><g class="rot">${[0, 1, 2, 3, 4, 5, 6].map((k) =>
    `<path d="M50 50 q 12 -22 34 -12 q -10 12 -34 12z" transform="rotate(${k * 51.4} 50 50)"/>`).join("")}</g>
  <circle cx="50" cy="50" r="10" class="hub"/></svg>`;
const PUMP_SVG = `<svg viewBox="0 0 100 100" class="fanico" aria-hidden="true"><circle cx="50" cy="50" r="46" class="fr"/><circle cx="50" cy="50" r="36" class="hole"/>
  <g class="rot">${[0, 1, 2, 3, 4, 5].map((k) => `<path d="M50 50 L50 18 A32 32 0 0 1 76 32 Z" transform="rotate(${k * 60} 50 50)" opacity=".7"/>`).join("")}</g>
  <circle cx="50" cy="50" r="9" class="hub"/></svg>`;
let spinKey = null;
function renderSpinners(list) {
  const key = JSON.stringify(list.map(({ id, name, detail }) => [id, name, detail]));
  if (key !== spinKey) {
    spinKey = key;
    $("#spinners").innerHTML = list.map((f) => `<div class="spinner" data-fan="${esc(f.id)}">${f.pump ? PUMP_SVG : FAN_SVG}
      <b class="rpm"></b><small>${esc(f.name)}${f.detail ? `<br>${esc(f.detail)}` : ""}</small>
      <div class="pbar"><i></i></div></div>`).join("") || "<small class='note'>No fan or pump speed readings are available.</small>";
  }
  for (const f of list) {
    const el = document.querySelector(`.spinner[data-fan="${CSS.escape(f.id)}"]`); if (!el) continue;
    const channelText = (f.channels || []).map((pct) => `${pct}%`).join(" / ");
    const rpm = f.rpm != null ? f.rpm : (f.pct ?? Math.max(0, ...(f.channels || []))) * 30;
    // one turn per (60 / rpm) s would be a blur: scale so speed differences stay visible
    const dur = rpm > 0 ? Math.max(0.12, 900 / rpm) : 0;
    const rot = el.querySelector(".rot");
    rot.style.animationDuration = dur ? dur.toFixed(2) + "s" : "0s";
    rot.style.animationPlayState = dur ? "running" : "paused";
    el.querySelector(".rpm").textContent = f.rpm != null ? `${f.rpm} rpm${f.shared ? " shared" : ""}`
      : f.pct != null ? `${f.pct}%${f.shared ? " shared" : ""}` : channelText || "—";
    const bar = el.querySelector(".pbar");
    bar.hidden = f.pct == null;
    bar.querySelector("i").style.width = (f.pct || 0) + "%";
  }
}
function syncCooling() {
  const T = state.temps || {};
  gauge("#gCpu", T.cpu, 30, 95); gauge("#gGpu", T.gpu, 30, 85); gauge("#gLiq", T.liquid, 25, 45);
  const f1 = (v) => (v != null ? Math.round(v) + "°" : "—");
  $("#tCpu").textContent = f1(T.cpu); $("#tGpu").textContent = f1(T.gpu); $("#tLiq").textContent = T.liquid != null ? T.liquid.toFixed(1) + "°" : "—";
  $("#pumpDuty").textContent = state.kraken.owned ? "" : "Take over the Kraken to see this";
  renderSpinners(state.cooling_components || state.fan_telemetry || []);
  document.querySelectorAll("#pumpPresets button").forEach((b) => b.classList.toggle("active", b.dataset.v === s.cooling));
  document.querySelectorAll("#fanPresets button").forEach((b) => b.classList.toggle("active", b.dataset.v === s.fans));
  document.querySelectorAll("#gpuFanPresets button").forEach((b) => b.classList.toggle("active", b.dataset.v === s.gpu_fans));
  const g = state.gpu || {};
  $("#gpuFans").textContent = g.error || (g.fans ? g.fans.map((p, i) => `Fan ${i + 1} ${p}%`).join(" · ") : "");
}

// ---------- wallpaper ----------
let picker = { o: null, offset: 0, total: 0 };
const ONAME = { portrait: "portrait", landscape: "landscape" };
function buildWallpaper() {
  const wallAct = async (body, msg) => { const r = await api("/api/wallpaper", body);
    state.wallpaper.current = r.current; state.wallpaper.pins = r.pins; syncWallpaper(); toast(msg); };
  $("#wallMatch").onclick = () => wallAct({ action: "match" }, "Both screens matched to your color");
  $("#wallRestore").onclick = () => wallAct({ action: "restore" }, "Old wallpapers restored");
  document.querySelectorAll("#wallpaper .monitor").forEach((card) => {
    const o = card.dataset.o;
    card.querySelector("[data-choose]").onclick = () => openPicker(o);
    card.querySelector("[data-shuffle]").onclick = () => wallAct({ action: "shuffle", orientation: o }, `New match on the ${ONAME[o]} screen`);
    card.querySelector("[data-auto]").onclick = () => wallAct({ action: "auto", orientation: o }, `The ${ONAME[o]} screen follows your color again`);
  });
  const setSource = async (body, msg) => {
    const r = await api("/api/wallpaper-source", body);
    Object.assign(state.wallpaper, r); wallKey = ""; syncWallpaper(); if (msg) toast(msg);
  };
  $("#wallSrc").onclick = (e) => { const v = e.target.dataset.src; if (v) setSource({ source: v },
    v === "online" ? "Pictures now come from wallhaven.cc, matched to your color" : "Pictures now come from your folders"); };
  $("#wallCats").onclick = (e) => { const v = e.target.dataset.cat; if (v) setSource({ categories: v }); };
  $("#wallAddFolder").onclick = async () => {
    $("#wallAddFolder").disabled = true; toast("Choose a folder in the window that opened");
    try { await setSource({ add: true }); } finally { $("#wallAddFolder").disabled = false; }
  };
  $("#wallFolders").onclick = (e) => { const f = e.target.dataset.remove; if (f) setSource({ remove: f }, "Folder removed"); };
  $("#pickClose").onclick = () => { $("#wallPicker").hidden = true; picker.o = null; };
  $("#pickMore").onclick = () => loadPicks();
  $("#pickGrid").onclick = async (e) => {
    const b = e.target.closest("button[data-path],button[data-online]"); if (!b || !picker.o) return;
    document.querySelectorAll("#pickGrid button").forEach((x) => x.classList.toggle("on", x === b));
    if (b.dataset.online) toast("Downloading the picture…");
    await wallAct(b.dataset.online ? { action: "set", orientation: picker.o, online: b.dataset.online }
      : { action: "set", orientation: picker.o, path: b.dataset.path }, `Set on the ${ONAME[picker.o]} screen. It stays until you change it.`);
  };
}
function openPicker(o) {
  picker = { o, offset: 0, total: 0 };
  $("#pickTitle").textContent = `Choose a picture for the ${ONAME[o]} screen`;
  $("#pickNote").textContent = "Best matches for your color come first";
  $("#pickGrid").className = "wallgrid " + o;
  $("#pickGrid").innerHTML = "";
  $("#wallPicker").hidden = false;
  loadPicks().then(() => $("#wallPicker").scrollIntoView({ behavior: "smooth", block: "start" }));
}
async function loadPicks() {
  const o = picker.o; if (!o) return;
  const res = await fetch(`/api/wallpapers?o=${o}&offset=${picker.offset}&limit=48`);
  const r = await res.json().catch(() => ({ items: [], total: 0 }));
  if (picker.o !== o) return;
  if (!res.ok) { $("#pickNote").textContent = r.error || "Couldn't load pictures"; $("#pickMore").hidden = true; return; }
  picker.total = r.total; picker.offset += r.items.length;
  const cur = state.wallpaper.current[o];
  $("#pickGrid").insertAdjacentHTML("beforeend", r.items.map((it) => it.online
    ? `<button data-online="${esc(it.online)}" title="${esc(it.name)}"><img loading="lazy" decoding="async" referrerpolicy="no-referrer" src="${esc(it.thumb)}" alt=""></button>`
    : `<button data-path="${esc(it.path)}" class="${it.path === cur ? "on" : ""}" title="${esc(it.name)}">
       <img loading="lazy" decoding="async" src="/api/wallpaper-thumb?p=${encodeURIComponent(it.path)}" alt=""></button>`).join(""));
  $("#pickMore").hidden = picker.offset >= picker.total;
  $("#pickNote").textContent = r.online ? `From wallhaven.cc, in your color · ${picker.total} pictures`
    : picker.total ? `Best matches for your color come first · ${picker.total} pictures`
    : "No pictures yet: add a folder above, or switch to Online.";
}
let wallKey = "";
function syncWallpaper() {
  const w = state.wallpaper, pins = w.pins || {};
  const online = w.source === "online", job = w.job || {};
  $("#wallInfo").textContent = online ? "" : `${w.indexed} pictures measured`;
  $("#wallJob").textContent = !online && job.running ? (job.total ? `Measuring new pictures: ${job.done} of ${job.total}…` : "Looking for new pictures…") : "";
  const key = JSON.stringify([w.source, w.folders, w.categories]);
  if (key !== wallKey) {
    wallKey = key;
    document.querySelectorAll("#wallSrc button").forEach((b) => b.classList.toggle("active", b.dataset.src === (w.source || "folders")));
    $("#wallCats").innerHTML = (w.genres || ["All"]).map((g) => `<button class="chip ${g === w.categories ? "active" : ""}" data-cat="${esc(g)}">${esc(g)}</button>`).join("");
    $("#wallFoldersBox").hidden = online; $("#wallOnlineBox").hidden = !online;
    $("#wallFolders").innerHTML = (w.folders || []).map((f) => `<div class="folder"><code title="${esc(f)}">${esc(f)}</code>
        <button class="ghost small" data-remove="${esc(f)}">Remove</button></div>`).join("")
      || '<small class="note">No folders yet. Add one, or use Online.</small>';
  }
  for (const [id, m] of [["#wallPortrait", "portrait"], ["#wallLandscape", "landscape"]]) {
    const want = w.current[m] ? `/api/wallpaper-image?m=${m}&small=1&v=${encodeURIComponent(w.current[m])}` : "";
    const img = $(id);
    img.onerror = () => { img.dataset.missing = want ? "1" : ""; };   // the file was moved or deleted since Windows set it
    img.onload = () => { img.dataset.missing = ""; };
    if (img.dataset.src !== want) { img.dataset.src = want; img.dataset.missing = ""; img.src = want; }
    const card = document.querySelector(`#wallpaper .monitor[data-o="${m}"]`);
    if (card) {
      const badge = card.querySelector("[data-badge]");
      badge.textContent = img.dataset.missing ? "Picture moved or deleted. Pick a new one"
        : pins[m] ? "Your pick" : (s.match_wallpaper ? "Matches your color" : "");
      badge.hidden = !badge.textContent;
      card.querySelector("[data-auto]").hidden = !pins[m];
    }
  }
}

// ---------- settings ----------
function buildSettings() {
  // Start with Windows / keep other RGB apps from starting (Settings and the welcome screen)
  const APP_TOAST = { startup: ["Mochi RGB will start with Windows", "Mochi RGB won't start with Windows"],
                      block_vendors: ["Other RGB apps won't start on their own", "The other RGB apps are back"] };
  document.querySelectorAll("[data-app]").forEach((el) => (el.onchange = async () => {
    const k = el.dataset.app;
    if (k === "block_vendors") toast(el.checked ? "Stopping other RGB apps from starting…" : "Putting the other RGB apps back…");
    try { state.app = await api("/api/app", { [k]: el.checked }); } catch (x) { el.checked = !el.checked; return; }
    syncSettings(); toast(APP_TOAST[k][el.checked ? 0 : 1]); }));
  $("#setTray").onchange = async (e) => {
    const r = await api("/api/settings", { tray: e.target.checked }); Object.assign(state.settings, r);
    toast(e.target.checked ? "The Mochi RGB icon is coming back by the clock" : "Icon hidden. Mochi RGB keeps running"); };
  document.querySelectorAll("[data-set]").forEach((el) => (el.onchange = async () => {
    const r = await api("/api/settings", { [el.dataset.set]: el.checked }); Object.assign(state.settings, r); toast("Saved"); }));
  $("#setPhone").onchange = async (e) => {
    if (e.target.checked && !confirm("Turn on phone control?\n\nPhones on your private home network (or Tailscale) will be able to reach Mochi RGB on this PC after pairing with a code. Windows Firewall gets a rule that lets them reach Mochi RGB's port 47901, on private networks only.")) {
      e.target.checked = false; return;
    }
    try { state.phone = await api("/api/phone", { enable: e.target.checked }); } catch (x) { e.target.checked = !e.target.checked; return; }
    phoneKey = ""; syncPhone(); toast(e.target.checked ? "Phone control is on" : "Phone control is off");
  };
  $("#phoneNewCode").onclick = async () => { state.phone = await api("/api/phone", { new_code: true }); phoneKey = ""; syncPhone(); };
  $("#phoneDevices").onclick = async (e) => {
    const id = e.target.dataset.remove; if (!id) return;
    state.phone = await api("/api/phone", { remove: id }); phoneKey = ""; syncPhone(); toast("Phone removed");
  };
  const rescanAll = async () => {
    const buttons = [$("#scanBtn"), $("#setupScanBtn")];
    buttons.forEach((button) => { button.disabled = true; button.textContent = "Scanning…"; });
    try {
      state.scan = await api("/api/scan", {});
    } catch (error) {
      toast(error.message || "The hardware scan did not finish.", true);
    } finally {
      scanKey = setupKey = ""; syncScan(); syncSetup();
      buttons.forEach((button) => { button.disabled = false; button.textContent = "Scan again"; });
    }
  };
  $("#scanBtn").onclick = rescanAll;
  $("#setupScanBtn").onclick = rescanAll;
  $("#setupAgain").onclick = () => { setupOpen = true; setupKey = ""; syncSetup(); };
  $("#setupDone").onclick = async () => {
    const r = await api("/api/settings", { setup_done: true }); Object.assign(state.settings, r);
    setupOpen = false; syncSetup(); toast("All set. Enjoy your lights");
  };
  $("#setupKraken").onclick = async (e) => {
    const b = e.target.closest("#setupTake"); if (!b) return;
    b.disabled = true; b.textContent = "Taking over…";
    try { await api("/api/kraken", { action: "take" }); await refresh(); } finally { b.disabled = false; }
  };
  $("#bgDesigns").innerHTML = Object.entries(BG_DESIGNS).map(([k, n]) => `<button data-bg="${k}">${n}</button>`).join("");
  $("#bgDesigns").onclick = (e) => { const k = e.target.dataset.bg; if (!k) return; BG.design = k;
    try { localStorage.setItem("mochi.bg", k); } catch (x) { /* ok */ } setThemeVisibility(); syncSettings(); };
  $("#bgVisibility").oninput = (e) => {
    BG.visibility = Number(e.target.value); setThemeVisibility();
    try { localStorage.setItem("mochi.bgVisibility", BG.visibility); } catch (x) { /* ok */ }
  };
  $("#quit").onclick = async () => { if (confirm("Quit Mochi RGB? Your lights stay as they are; the Kraken goes back to NZXT CAM until next start.")) { await api("/api/quit", {}); window.close(); } };
}
function syncPower() {
  const on = state.settings.power !== false;
  $("#powerBtn").classList.toggle("off", !on);
  $("#powerBtn").querySelector("b").textContent = on ? "Lights on" : "Lights off";
}
$("#powerBtn").onclick = async () => {
  const r = await api("/api/action", { do: "toggle" });
  state.settings.power = r.power; syncPower(); toast(r.power ? "Lights on" : "All lights off");
};
function syncSettings() {
  const a = state.app || {}, st = state.settings || {};
  document.querySelectorAll("[data-app]").forEach((el) => { if (document.activeElement !== el) el.checked = !!a[el.dataset.app]; });
  $("#setTray").checked = st.tray !== false;
  document.querySelectorAll("[data-set]").forEach((el) => { if (document.activeElement !== el) el.checked = !!st[el.dataset.set]; });
  document.querySelectorAll("#bgDesigns button").forEach((b) => b.classList.toggle("active", b.dataset.bg === BG.design));
  $("#aboutVersion").textContent = a.version ? "v" + a.version : ""; $("#aboutData").textContent = a.data || "";
  const up = state.update || {}, link = $("#aboutUpdate");
  link.hidden = !up.version;
  if (up.version) { link.textContent = `v${up.version} is out — download`; link.href = up.url; }
  if (up.version && !syncSettings.told) { syncSettings.told = true; toast(`Mochi RGB v${up.version} is out — download it in Settings`); }
  syncScan(); syncPhone();
}
// Phone control: the address and code to type on the phone, and the phones paired so far.
let phoneKey = "";
function syncPhone() {
  const p = state.phone; if (!p) return;
  if (document.activeElement !== $("#setPhone")) $("#setPhone").checked = !!p.enabled;
  $("#phoneBody").hidden = !p.enabled;
  if (!p.enabled) return;
  const key = JSON.stringify([p.addresses, p.code, Math.ceil(p.code_left / 60), p.devices, p.networks]);
  if (key === phoneKey) return; phoneKey = key;
  const ip = (p.addresses || [])[0];
  $("#phoneUrl").textContent = ip ? `http://${ip}:${p.port}` : "No network address found";
  $("#phoneCode").textContent = p.code ? p.code.replace(/(\d{3})(\d{3})/, "$1 $2") : "— — —";
  $("#phoneCodeLeft").textContent = p.code ? `Works once, for the next ${Math.ceil(p.code_left / 60)} min` : "Press New code to pair a phone";
  const pub = (p.networks || []).filter((n) => n.kind === "Public");
  $("#phoneNet").innerHTML = pub.length
    ? `<span class="warnline">Windows has ${esc(pub.map((n) => n.name).join(", "))} set to Public, so phones can't connect over it. In Windows Settings > Network &amp; internet, set it to Private.</span>`
    : (p.addresses || []).length > 1 ? `Other addresses for this PC: ${p.addresses.slice(1).map(esc).join(", ")}` : "";
  $("#phoneDevices").innerHTML = (p.devices || []).map((d) => `<div class="phonedev"><b>${esc(d.name)}</b>
      <small>paired ${new Date(d.added * 1000).toLocaleDateString()}</small><button class="ghost small" data-remove="${esc(d.id)}">Remove</button></div>`).join("")
    || '<small class="note">No phones paired yet.</small>';
}
// Hardware scan: inventory and lighting control status for this PC.
const SCAN_ICON = {
  usb: '<svg viewBox="0 0 24 24"><path d="M12 3v13M8.5 6.5 12 3l3.5 3.5M7 11v2.5a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2V11"/><circle cx="12" cy="19" r="2"/></svg>',
  gpu: '<svg viewBox="0 0 24 24"><rect x="2.5" y="6" width="19" height="11" rx="2"/><circle cx="9" cy="11.5" r="2.6"/><circle cx="16" cy="11.5" r="2.6"/><path d="M5 17v2"/></svg>',
  memory: '<svg viewBox="0 0 24 24"><rect x="3" y="7" width="18" height="9" rx="1.5"/><path d="M7 16v2.5M11 16v2.5M15 16v2.5M7 10v3M11 10v3M15 10v3"/></svg>',
  motherboard: '<svg viewBox="0 0 24 24"><rect x="3.5" y="3.5" width="17" height="17" rx="2"/><rect x="8" y="8" width="6" height="6" rx="1"/><path d="M17 7v10"/></svg>',
  network: '<svg viewBox="0 0 24 24"><path d="M2.5 9a14 14 0 0 1 19 0M5.5 12.5a9.5 9.5 0 0 1 13 0M8.5 16a5 5 0 0 1 7 0"/><circle cx="12" cy="19.2" r="1.2"/></svg>',
};
const SCAN_STATE = { working: "Lighting ready", supported: "Control unavailable", detected: "Detected only" };
function liveItems(sc) {
  return sc.items.map((it) => {
    const d = it.device && state.devices.find((x) => x.name === it.device);
    if (d) return { ...it, status: d.error ? "supported" : "working", note: d.error || "" };
    return { ...it, status: it.status === "working" ? "supported" : it.status };
  });
}
function scanItem(it) {
  const net = it.kind === "network";
  return `<div class="scanitem" title="${esc(it.brand + (it.id ? " · " + it.id : ""))}">
      <span class="si">${SCAN_ICON[it.kind] || SCAN_ICON.usb}</span>
      <span class="sn"><b>${esc(it.name)}</b><small>${esc(it.link || it.brand)}</small>
        ${it.note ? `<small><br>${esc(it.note)}</small>` : ""}</span>
      <span class="state ${net ? "network" : it.status}">${net ? "On your Wi-Fi" : SCAN_STATE[it.status] || it.status}</span></div>`;
}
let scanKey = "";
function syncScan() {
  const sc = state.scan; if (!sc) return;
  const items = liveItems(sc);
  const key = JSON.stringify([items, sc.openrgb]); if (key === scanKey) return; scanKey = key;
  const c = { working: 0, supported: 0, detected: 0, network: 0 };
  items.forEach((it) => c[it.kind === "network" ? "network" : it.status]++);
  $("#scanNote").textContent = `${c.working} ready for lighting control` + (c.supported ? ` · ${c.supported} control unavailable` : "")
    + (c.detected ? ` · ${c.detected} detected only` : "")
    + (c.network ? ` · ${c.network} RGB light${c.network === 1 ? "" : "s"} on your Wi-Fi` : "") + "."
    + (sc.openrgb ? " OpenRGB SDK server connected." : items.some((it) => it.kind === "usb" && it.status === "detected")
      ? " OpenRGB can extend lighting control for models it supports." : "");
  $("#scanList").innerHTML = items.map(scanItem).join("");
}
// ---------- welcome screen: shown by itself the first time Mochi RGB runs on a PC ----------
const SETUP_GROUPS = [
  ["working", "Ready for lighting control", "Change their colors and effects in Devices."],
  ["supported", "Lighting control unavailable", "Check the connection and any driver requirements, then scan again."],
  ["detected", "Detected only", "Windows reported these devices. Lighting control is unverified."],
  ["network", "RGB lights on your Wi-Fi", "These entries are available for discovery only."],
];
let setupKey = "", setupOpen = false;
function syncSetup() {
  const show = setupOpen || (state.settings && state.settings.setup_done === false);
  $("#setup").hidden = !show;
  if (!show) return;
  const sc = state.scan, items = sc ? liveItems(sc) : [];
  const key = JSON.stringify([items, sc && sc.openrgb, state.rivals, state.kraken.owned, state.cam_installed]);
  if (key === setupKey) return; setupKey = key;
  $("#setupScan").innerHTML = !sc
    ? `<div class="setupwait"><div class="spinner-dot" aria-hidden="true"></div><b>Looking for your lights…</b>
        <small>USB devices, the parts inside the PC, and your Wi-Fi. This takes a few seconds.</small></div>`
    : (SETUP_GROUPS.map(([k, title, note]) => {
        const list = items.filter((it) => (k === "network" ? it.kind === "network" : it.kind !== "network" && it.status === k));
        return list.length ? `<h4 class="section-t">${title} <span class="badge">${list.length}</span></h4>
          <p class="note">${note}</p><div class="scanlist">${list.map(scanItem).join("")}</div>` : "";
      }).join("") || '<p class="note">The scan found no devices to show. Connect a device and scan again.</p>');
  const r = state.rivals || [];
  $("#setupRivals").innerHTML = r.length ? `<div class="setupwarn"><b>Also running: ${esc(r.join(", "))}</b>
      <small>${r.length === 1 ? "It controls" : "They control"} some of the same lights, so colors can jump between ${r.length === 1 ? "it" : "them"} and Mochi RGB.
      Close ${r.length === 1 ? "it" : "them"}, or switch on “Keep other RGB apps from starting” below.</small></div>` : "";
  const kraken = items.some((it) => it.kind === "usb" && it.id === "1E71:3012");
  $("#setupKraken").innerHTML = kraken && !state.kraken.owned ? `<div class="setupoffer"><div><b>Your NZXT Kraken Elite (2024)</b>
      <small>Mochi RGB can run the cooler's screen, pump, fans and lights${state.cam_installed ? ". NZXT CAM closes while Mochi RGB has them" : ""}.</small></div>
      <button class="primary" id="setupTake">Let Mochi RGB run them</button></div>` : "";
}

// ---------- diagnostics ----------
const diagnosticLabels = {
  ok: "Healthy", warning: "Needs attention", error: "Error", pending: "Waiting", unavailable: "Unavailable",
  ready: "Responding", idle: "Idle", attention: "Needs attention", paused: "Paused", queued: "Queued",
  retrying: "Retrying", awaiting_transport: "Waiting for device", sent: "Command sent", failed: "Failed",
  working: "Managed", supported: "Supported", detected: "Detected", skipped: "Not checked", partial: "Partial",
};
const diagnosticSources = { adapter: "Mochi RGB adapter", usb: "USB", windows: "Windows", openrgb: "OpenRGB", network: "Home network" };
const diagnosticBusyText = {
  check: "Running app checks…", discover: "Checking for devices…", recover: "Requesting a device retry…",
};
let diagnosticSnapshot = null, diagnosticOnline = false, diagnosticReading = false;
let diagnosticSubmitting = null, diagnosticRevision = 0, diagnosticNotice = "", diagnosticError = false;

function diagnosticTime(seconds) {
  if (!Number.isFinite(seconds) || seconds <= 0) return "";
  const date = new Date(seconds * 1000);
  if (Number.isNaN(date.getTime())) return "";
  const text = date.toLocaleDateString(undefined, { month: "short", day: "numeric" }) + " " + date.toLocaleTimeString();
  return `<time datetime="${date.toISOString()}">${esc(text)}</time>`;
}
function diagnosticStatus(status, label = diagnosticLabels[status] || "Unknown") {
  return `<span class="diag-status" data-status="${esc(status || "unknown")}">${esc(label)}</span>`;
}
function diagnosticRow(name, note, aside, times = "") {
  return `<li><div><div class="diag-name">${esc(name)}</div>
    ${note ? `<span class="note">${esc(note)}</span>` : ""}${times}</div>
    <div class="diag-row-actions">${aside}</div></li>`;
}
function diagnosticRows(id, rows, empty) {
  const list = $(id);
  const markup = rows.join("") || `<li class="diag-empty">${esc(empty)}</li>`;
  if (list._rows === markup) return;
  const focused = list.contains(document.activeElement) ? document.activeElement.dataset.recover : null;
  list._rows = markup;
  list.innerHTML = markup;
  if (focused) {
    const button = [...list.querySelectorAll("[data-recover]")].find((node) => node.dataset.recover === focused);
    (button || $("#diagRun")).focus({ preventScroll: true });
  }
}
function syncDiagnosticsControls() {
  const busy = diagnosticSubmitting || diagnosticSnapshot?.busy;
  const blocked = String(!diagnosticOnline || !!busy);
  document.querySelectorAll("#diagFix, #diagRun, #diagDiscover, #diagDevices [data-recover]").forEach((button) => {
    button.setAttribute("aria-disabled", blocked);
  });
  const feedback = $("#diagFeedback");
  const message = busy ? diagnosticBusyText[busy] || "Diagnostics are running…" : diagnosticNotice;
  if (feedback.textContent !== message) feedback.textContent = message;
  feedback.dataset.error = String(!busy && diagnosticError);
}
function renderDiagnostics() {
  const data = diagnosticSnapshot;
  const service = data?.service;
  const serviceStatus = diagnosticOnline ? service?.status || "pending" : "unavailable";
  const indicator = $("#diagServiceStatus");
  indicator.dataset.status = serviceStatus;
  indicator.textContent = serviceStatus === "ok" ? "Running" : diagnosticLabels[serviceStatus] || "Unknown";
  $("#diagServiceMessage").textContent = diagnosticOnline
    ? [service?.message, service?.version ? `Version ${service.version}` : ""].filter(Boolean).join(" · ")
    : data ? "The service could not be reached. The last available results are shown below." : "The service could not be reached.";
  const overall = $("#diagOverall");
  overall.hidden = !diagnosticOnline || !["warning", "error"].includes(data?.status);
  overall.textContent = "Some checks or device connections need attention.";
  if (data) {
    const checked = diagnosticTime(data.checked_at);
    $("#diagChecked").hidden = false;
    $("#diagChecked").innerHTML = checked ? `Last checked ${checked}` : "Checks have not run yet.";
    $("#diagDetails").hidden = false;
    diagnosticRows("#diagChecks", (data.checks || []).map((row) =>
      diagnosticRow(row.label, row.message, diagnosticStatus(row.status))), "No app checks have reported results.");
    diagnosticRows("#diagDevices", (data.devices || []).map((row) => {
      const success = diagnosticTime(row.last_success), error = diagnosticTime(row.last_error);
      const times = `${success ? `<small class="note">Last successful update ${success}</small>` : ""}
        ${error ? `<small class="note">Last error ${error}</small>` : ""}`;
      const recover = row.actions?.includes("recover")
        ? `<button type="button" class="ghost small" aria-label="Recover ${esc(row.name)}" data-recover="${esc(row.name)}">Recover</button>` : "";
      return diagnosticRow(row.name, row.message, diagnosticStatus(row.status) + recover, times);
    }), "No devices are currently managed by Mochi RGB.");

    const inventory = data.inventory || {};
    const scan = diagnosticTime(inventory.scan_at);
    $("#diagScan").innerHTML = scan ? `Last scan ${scan}` : "No scan yet";
    const sources = Object.entries(inventory.sources || data.sources || {})
      .filter(([source]) => Object.hasOwn(diagnosticSources, source));
    $("#diagSources").hidden = !sources.length;
    diagnosticRows("#diagSources", sources.map(([source, status]) =>
      `<li>${diagnosticStatus(status, `${diagnosticSources[source]} · ${status === "ok" ? "Available" : diagnosticLabels[status] || "Unknown"}`)}</li>`), "");
    diagnosticRows("#diagInventory", (inventory.items || []).map((row) =>
      diagnosticRow(row.name, [row.note, row.source !== "adapter" && diagnosticSources[row.source]].filter(Boolean).join(" · "),
        diagnosticStatus(row.status))),
    "No hardware inventory is available.");

    const activity = [...(data.events || []), ...(data.recoveries || [])].sort((a, b) => b.at - a.at).slice(0, 8);
    diagnosticRows("#diagActivity", activity.map((row) => {
      const description = [row.device, row.message].filter(Boolean).join(" · ");
      return diagnosticRow(description, "", row.device && row.status ? diagnosticStatus(row.status) : "",
        `<small class="note">${diagnosticTime(row.at)}</small>`);
    }), "No recent activity.");
  }
  syncDiagnosticsControls();
}
async function pollDiagnostics() {
  if (diagnosticReading || diagnosticSubmitting || document.hidden || !$("#diagnostics").classList.contains("active")) return;
  diagnosticReading = true;
  const revision = diagnosticRevision;
  try {
    const response = await fetch("/api/diagnostics", { cache: "no-store" });
    if (!response.ok) throw new Error("Diagnostics unavailable");
    const fresh = await response.json();
    if (revision === diagnosticRevision) {
      diagnosticSnapshot = fresh;
      diagnosticOnline = true;
      renderDiagnostics();
    }
  } catch (e) {
    if (revision === diagnosticRevision) {
      diagnosticOnline = false;
      renderDiagnostics();
    }
  } finally {
    diagnosticReading = false;
  }
}
async function runDiagnostics(action, device) {
  if (!diagnosticOnline || diagnosticSubmitting || diagnosticSnapshot?.busy) return;
  diagnosticRevision++;
  diagnosticSubmitting = action;
  diagnosticError = false;
  diagnosticNotice = "";
  syncDiagnosticsControls();
  try {
    diagnosticSnapshot = await api("/api/diagnostics", { action, ...(device ? { device } : {}) });
    diagnosticNotice = diagnosticSnapshot.accepted === false ? "Diagnostics are already running."
      : action === "repair" ? repairSummary(diagnosticSnapshot)
      : { check: "App checks requested.", discover: "Device check requested.", recover: `Retry requested for ${device}.` }[action];
  } catch (e) {
    diagnosticError = true;
    diagnosticNotice = e.message || "The diagnostics request failed.";
  } finally {
    diagnosticSubmitting = null;
    renderDiagnostics();
  }
}
// Only what actually changed counts as fixed; what's left says what to do.
function repairSummary(r) {
  const fixed = r.fixed || [], needs = r.needs_you || [];
  const head = fixed.length ? "Fixed: " + fixed.join(" · ") : "Nothing needed repairing that Mochi can fix itself.";
  return needs.length ? head + " — Still needs you: " + needs.join(" · ") : head + " Everything is working.";
}
$("#diagFix").onclick = () => runDiagnostics("repair");
$("#diagRun").onclick = () => runDiagnostics("check");
$("#diagDiscover").onclick = () => runDiagnostics("discover");
$("#diagDevices").onclick = (event) => {
  const button = event.target.closest("[data-recover]");
  if (button) runDiagnostics("recover", button.dataset.recover);
};
document.addEventListener("visibilitychange", pollDiagnostics);

// ---------- shell ----------
let missed = 0, uiBuild = null;
async function refresh(first) {
  const lightingRevision = lightingWrites.busy ? null : lightingWrites.revision;
  const coolingRevision = coolingWrites.busy ? null : coolingWrites.revision;
  try {
    state = await api("/api/state");
  } catch (e) {
    if (++missed >= 2 || first) $("#offline").hidden = false;     // the service isn't answering
    throw e;
  }
  // Mochi RGB was updated while this window was open: load the new version of the window.
  if (first || !uiBuild) uiBuild = state.build;
  else if (state.build && state.build !== uiBuild) { location.reload(); return; }
  missed = 0; $("#offline").hidden = true;
  window.mochiPhotos = !!state.photos;                 // product photos installed (not in the shareable build)
  window.mochiBoard = !!state.photo_board;             // the photographed motherboard is this PC's
  const sticks = (state.scan?.items || []).filter(i => i.kind === "memory" && i.device === "Corsair RAM (2 sticks)");
  window.mochiVengeance = sticks.length === 2 && sticks.every(i => i.brand === "Corsair" && /^CMH\d+GX5M2/i.test(i.id));
  if (first) { s = { ...state.settings }; buildLighting(); buildScreen(); buildCooling(); buildWallpaper(); buildSettings(); }
  else {
    for (const k of ["screen_brightness", "kraken_owned"]) s[k] = state.settings[k];
    if (lightingRevision === lightingWrites.revision) {
      if (s.effect !== state.settings.effect) t0 = performance.now();
      for (const k of lightingFields) s[k] = state.settings[k];
    }
    if (coolingRevision === coolingWrites.revision) {
      for (const k of ["cooling", "fans", "gpu_fans"]) s[k] = state.settings[k];
    }
  }
  syncLighting(); syncScreen(); syncCooling(); syncWallpaper(); syncSettings(); syncPower(); syncSetup();
  buildDevices(); syncDeviceList();
  if ($("#devices").classList.contains("active") && !dragging && !$("#devDetail").contains(document.activeElement)) syncDetail();
}
document.querySelectorAll("nav button").forEach((b) => (b.onclick = () => {
  document.querySelectorAll("nav button, .page").forEach((x) => x.classList.remove("active"));
  b.classList.add("active"); $("#" + b.dataset.page).classList.add("active");
  if (b.dataset.page === "devices") renderDetail();
  if (b.dataset.page === "diagnostics") pollDiagnostics();
  if (b.dataset.page === "sound") pollSound();
  if (b.dataset.page === "mouse" && mouseData) loadMouse();
}));

// Mouse: Hypershift (hold one button, the others switch to a second set of actions). Only shown when the service has
// it (GET /api/hypershift answers): the Python service doesn't.
const HS_BUTTONS = { Left: "Left click", Right: "Right click", Middle: "Wheel click", Back: "Back side button",
                     Forward: "Forward side button", WheelUp: "Wheel up", WheelDown: "Wheel down" };
const HS_KINDS = [["", "Works as usual"], ["none", "Does nothing"], ["keys", "Presses keys"], ["text", "Types text"],
                  ["run", "Opens a program or file"], ["media", "Media key"], ["mochi", "Mochi RGB action"]];
const HS_CHOICES = {
  media: [["playpause", "Play / pause"], ["next", "Next track"], ["previous", "Previous track"], ["volumeup", "Volume up"],
          ["volumedown", "Volume down"], ["mute", "Mute sound"]],
  mochi: [["toggle", "Lights on / off"], ["on", "Lights on"], ["off", "Lights off"], ["desk-up", "Desk lights brighter"],
          ["desk-down", "Desk lights dimmer"], ["case-up", "Case lights brighter"], ["case-down", "Case lights dimmer"],
          ["next-effect", "Next lighting effect"], ["next-screen", "Next cooler screen"], ["prev-screen", "Previous cooler screen"],
          ["next-headset", "Switch to the next headset"], ["mic-mute", "Mute / unmute the mic"]],
};
const HS_HINT = { keys: "e.g. ctrl+c, alt+tab, f5", text: "Text to type", run: "C:\\path\\to\\program.exe" };
let hs = null;
function hsCell(layer, button) {
  const action = (hs[layer] || {})[button] || "", i = action.indexOf(":");
  const kind = i < 0 ? action : action.slice(0, i), arg = i < 0 ? "" : action.slice(i + 1);
  const label = `${HS_BUTTONS[button]}, ${layer === "Normal" ? "normally" : "while holding Hypershift"}`;
  const opts = (list, cur) => list.map(([v, n]) => `<option value="${esc(v)}"${v === cur ? " selected" : ""}>${esc(n)}</option>`).join("");
  const sub = HS_CHOICES[kind]
    ? `<select data-arg aria-label="${esc(label)}: which one">${opts(HS_CHOICES[kind], arg)}</select>`
    : HS_HINT[kind] ? `<input data-arg type="text" spellcheck="false" value="${esc(arg)}" placeholder="${esc(HS_HINT[kind])}" aria-label="${esc(label)}: ${esc(HS_HINT[kind])}">` : "";
  return `<div class="hsact" data-layer="${layer}" data-button="${button}">
    <select data-kind aria-label="${esc(label)}">${opts(HS_KINDS, kind)}</select>${sub}</div>`;
}
function renderHypershift() {
  $("#hsOn").checked = !!hs.Enabled;
  $("#hsShift").innerHTML = hs.shiftButtons.map((b) => `<option value="${b}"${b === hs.ShiftButton ? " selected" : ""}>${esc(HS_BUTTONS[b] || b)}</option>`).join("");
  const rows = hs.buttons.filter((b) => b !== hs.ShiftButton).map((b) => `<div class="hsrow"><b>${esc(HS_BUTTONS[b] || b)}</b>
    ${b === "Left" ? '<div class="hsact"><span class="note">Always works as usual</span></div>' : hsCell("Normal", b)}${hsCell("Shifted", b)}</div>`);
  $("#hsTable").innerHTML = `<div class="hsrow hshead"><span>Button</span><span>Normally</span><span>While holding Hypershift</span></div>` + rows.join("");
}
function hsAction(cell) {
  const kind = cell.querySelector("[data-kind]").value, arg = cell.querySelector("[data-arg]");
  if (!kind || kind === "none") return kind;
  const v = arg ? arg.value.trim() : "";
  return v ? `${kind}:${v}` : "";          // a half-filled action (no keys typed yet) works as usual until it's complete
}
let hsSaving = Promise.resolve();
function saveHypershift(msg) { hsSaving = hsSaving.then(() => postHypershift(msg)); }      // one at a time: answers keep their order
async function postHypershift(msg) {
  const body = { Enabled: hs.Enabled, ShiftButton: hs.ShiftButton, Normal: {}, Shifted: {} };
  for (const layer of ["Normal", "Shifted"]) {
    for (const [b, a] of Object.entries(hs[layer] || {})) {
      const done = a && (a === "none" || /^[a-z]+:./.test(a));
      if (done && b !== body.ShiftButton && !(layer === "Normal" && b === "Left")) body[layer][b] = a;
    }
  }
  try { const r = await api("/api/hypershift", body); hs.buttons = r.buttons; hs.shiftButtons = r.shiftButtons; toast(msg || "Saved"); }
  catch (e) { /* api() showed why */ }
}
function buildHypershift() {
  $("#hsOn").onchange = (e) => { hs.Enabled = e.target.checked; saveHypershift(hs.Enabled ? "Hypershift is on" : "Hypershift is off"); };
  $("#hsShift").onchange = (e) => { hs.ShiftButton = e.target.value; renderHypershift();
    saveHypershift(`Hold ${HS_BUTTONS[hs.ShiftButton].toLowerCase()} for Hypershift`); };
  const changed = (e, rerender) => {
    const cell = e.target.closest(".hsact"); if (!cell || !cell.dataset.layer) return;
    const { layer, button } = cell.dataset;
    if (rerender && e.target.matches("[data-kind]")) {
      const kind = e.target.value;            // a new kind starts with its first choice (media / Mochi) or empty
      hs[layer][button] = HS_CHOICES[kind] ? `${kind}:${HS_CHOICES[kind][0][0]}` : kind;
      cell.outerHTML = hsCell(layer, button);
      const input = $(`.hsact[data-layer="${layer}"][data-button="${button}"] input[data-arg]`);
      if (input) input.focus();
    } else hs[layer][button] = hsAction(cell);
    saveHypershift();
  };
  $("#hsTable").onchange = (e) => changed(e, true);
}
(async () => {
  try {
    const r = await fetch("/api/hypershift");
    if (!r.ok) return;
    const j = await r.json();
    if (!Array.isArray(j.buttons)) return;
    hs = { ...j, Normal: { ...(j.Normal || {}) }, Shifted: { ...(j.Shifted || {}) } };
    buildHypershift(); renderHypershift();
    $("#navMouse").hidden = false;
  } catch (e) { /* no Hypershift in this service */ }
})();

// Mouse settings: the mouse's own (GET /api/mouse .hardware: DPI stages, polling rate, wheel) and Windows' pointer
// (.windows). Each setting arrives as {id, type, label, value, ...} and gets one control.
let mouseData = null, mouseSaving = Promise.resolve();
function mouseSetting(id) { return [...(mouseData.hardware || []), ...mouseData.windows].find((s) => s.id === id); }
function mouseSet(id, value, msg) {
  mouseSaving = mouseSaving.then(async () => {              // one at a time: answers keep their order
    try { await api("/api/mouse", { id, value }); toast(msg || "Saved"); } catch (e) { /* api() showed why */ }
    await loadMouse();
  });
}
function mouseRow(s) {
  const id = esc(s.id), note = s.note ? `<small class="note">${esc(s.note)}</small>` : "";
  if (s.type === "toggle") return `<label class="toggle"><input type="checkbox" data-mid="${id}"${s.value ? " checked" : ""}><span></span><div><b>${esc(s.label)}</b>${note}</div></label>`;
  if (s.type === "range") return `<label class="mrange"><span><b>${esc(s.label)}</b><output>${s.value}</output></span>
    <input type="range" data-mid="${id}" min="${s.min}" max="${s.max}" step="${s.step || 1}" value="${s.value}">${note}</label>`;
  if (s.type === "choice") return `<label class="mchoice"><b>${esc(s.label)}</b><select data-mid="${id}">${s.choices.map(([v, n]) =>
    `<option value="${esc(String(v))}"${v === s.value ? " selected" : ""}>${esc(n)}</option>`).join("")}</select>${note}</label>`;
  if (s.type === "info") return `<div class="minfo"><b>${esc(s.label)}</b><span>${esc(String(s.value))}</span></div>`;
  if (s.type === "stages") return mouseStages(s);
  return "";
}
function mouseStages(s) {
  const v = s.value, split = v.split ?? v.stages.some(([x, y]) => x !== y);
  const num = (k, i, val) => `<input type="number" data-s${k}="${i}" min="${s.min}" max="${s.max}" step="${s.step}" value="${val}" aria-label="Stage ${i + 1} ${k === "x" ? (split ? "sideways " : "") : "up/down "}DPI">`;
  const rows = v.stages.map(([x, y], i) => `<div class="mstage">
      <label class="mpick"><input type="radio" name="dpiActive" value="${i + 1}"${i + 1 === v.active ? " checked" : ""}><span>Stage ${i + 1}</span></label>
      ${num("x", i, x)}${split ? num("y", i, y) : ""}
      ${v.stages.length > 1 ? `<button type="button" class="ghost small" data-sdel="${i}">Remove</button>` : ""}</div>`).join("");
  return `<div class="mstages" data-stages>
    <div class="mhead"><b>${esc(s.label)}</b><span class="note">Right now: ${v.now ? v.now[0] + (v.now[1] !== v.now[0] ? " × " + v.now[1] : "") : "?"} DPI</span></div>
    ${split ? '<div class="mstage mcols"><span></span><small class="note">Sideways</small><small class="note">Up / down</small></div>' : ""}
    ${rows}
    <div class="row tight">
      ${v.stages.length < s.max_stages ? '<button type="button" class="ghost small" data-sadd>Add stage</button>' : ""}
      <label class="toggle"><input type="checkbox" data-ssplit${split ? " checked" : ""}><span></span><div><b>Separate sideways and up/down DPI</b></div></label>
      <button type="button" class="primary small" data-ssave>Save DPI</button></div>
    <small class="note">${esc(s.note || "")} ${s.min}–${s.max} DPI, in steps of ${s.step}.</small></div>`;
}
function readStages(box) {      // what's typed now, so adding / removing a stage keeps unsaved numbers
  const s = mouseSetting("stages"), split = box.querySelector("[data-ssplit]").checked;
  const stages = [...box.querySelectorAll("[data-sx]")].map((x, i) => {
    const y = box.querySelector(`[data-sy="${i}"]`);
    return [Number(x.value), split && y ? Number(y.value) : Number(x.value)];
  });
  const active = Number((box.querySelector('input[name="dpiActive"]:checked') || {}).value || 1);
  return { ...s.value, stages, active: Math.min(active, stages.length), split };
}
function renderMouse() {
  const m = mouseData;
  $("#mouseHwCard").hidden = !m.device;
  if (m.device) {
    $("#mouseHwTitle").textContent = m.device;
    $("#mouseHw").innerHTML = m.hardware ? m.hardware.map(mouseRow).join("")
      : `<p class="note">${esc(m.hardware_error || "The mouse didn't answer.")}</p>`;
  }
  $("#mouseWin").innerHTML = m.windows.map(mouseRow).join("");
}
async function loadMouse() {
  try {
    const r = await fetch("/api/mouse");
    if (!r.ok) return false;
    mouseData = await r.json(); renderMouse(); return true;
  } catch (e) { return false; }
}
for (const box of [$("#mouseHw"), $("#mouseWin")]) {
  box.addEventListener("input", (e) => {
    if (e.target.type === "range") e.target.closest("label").querySelector("output").textContent = e.target.value;
  });
  box.addEventListener("change", (e) => {
    const t = e.target, id = t.dataset.mid;
    if (id) {
      const s = mouseSetting(id), v = t.type === "checkbox" ? t.checked : Number(t.value);
      const shown = t.type === "checkbox" ? (v ? "on" : "off") : t.tagName === "SELECT" ? t.selectedOptions[0].text : v;
      return mouseSet(id, v, `${s.label}: ${shown}`);
    }
    const st = t.closest("[data-stages]"); if (!st) return;
    const d = readStages(st);
    if (t.name === "dpiActive") return mouseSet("stages", { active: d.active, stages: d.stages }, `Stage ${d.active}: ${d.stages[d.active - 1][0]} DPI`);
    if (t.matches("[data-ssplit]")) { const s = mouseSetting("stages"); s.value = d; st.outerHTML = mouseStages(s); }
  });
  box.addEventListener("click", (e) => {
    const st = e.target.closest("[data-stages]"); if (!st || !e.target.closest("button")) return;
    const s = mouseSetting("stages"), d = readStages(st);
    if (e.target.matches("[data-ssave]")) return mouseSet("stages", { active: d.active, stages: d.stages }, "DPI saved to the mouse");
    if (e.target.matches("[data-sadd]")) d.stages.push(d.stages[d.stages.length - 1].map((n) => Math.min(s.max, n * 2)));
    if (e.target.dataset.sdel !== undefined) { d.stages.splice(Number(e.target.dataset.sdel), 1); d.active = Math.min(d.active, d.stages.length); }
    s.value = d; st.outerHTML = mouseStages(s);
  });
}
loadMouse().then((ok) => { if (ok) $("#navMouse").hidden = false; });

// Sound: every Windows output and mic, refreshed while the page is open (new devices appear by themselves).
let soundBusy = false, soundHeld = 0, soundStyles = [], hearStyles = [], voiceInstalled = false;
const SOUND_ICON = {
  output: ki('<path d="M4 14v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="13" width="4" height="7" rx="1.5"/><rect x="17" y="13" width="4" height="7" rx="1.5"/>'),
  input: ki('<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5.5 11a6.5 6.5 0 0 0 13 0M12 17.5V21M8.5 21h7"/>'),
};
// "Speakers (5- Logitech G733 Gaming Headset)" -> ["Logitech G733 Gaming Headset", "Speakers"]
function soundName(name) {
  const m = /^(.*?) \((?:\d+- )?(.*)\)$/.exec(name);
  return m ? [m[2], m[1]] : [name, ""];
}
const pct = (el) => el.style.setProperty("--p", ((el.value - el.min) / (el.max - el.min) * 100) + "%");
const balanceText = (v) => (v === 0 ? "Centre" : (v < 0 ? "L " : "R ") + Math.abs(v));
const dbText = (v) => (v > 0 ? "+" : "") + v + " dB";
function soundCtl(label, attrs, value, text) {
  return `<div class="sctl"><span>${label}</span><input type="range" ${attrs} value="${value}" style="--p:0%"><output>${text}</output></div>`;
}
function soundRow(d) {
  const out = d.kind === "output", [title, sub] = soundName(d.name);
  const toggle = (act, on, label) => `<button class="stoggle" data-act="${act}" aria-pressed="${on}"><i></i>${label}</button>`;
  return `<div class="soundrow${d.default ? " isdefault" : ""}" data-sound="${esc(d.id)}">
    <div class="soundhead"><span class="sico">${SOUND_ICON[d.kind]}</span>
      <div class="stitle"><b title="${esc(d.name)}">${esc(title)}</b><small>${esc(sub)}${d.default ? ' · <em>Default</em>' : ""}</small></div>
      <div class="sacts">${d.default ? "" : `<button class="ghost small" data-act="default">Make default</button>`}
        ${toggle("mute", d.muted, d.muted ? "Muted" : "Mute")}${out ? "" : toggle("listen", !!d.listen, "Hear myself")}</div></div>
    ${soundCtl(out ? "Volume" : "Mic level", 'min="0" max="100" data-act="volume"', d.volume, d.volume + "%")}
    ${out && d.balance !== null ? soundCtl("Balance", 'min="-100" max="100" data-act="balance"', d.balance, balanceText(d.balance)) : ""}
    <div class="meter" aria-label="Live level"><i style="width:${d.peak}%"></i></div>
    ${voiceBlock(d)}</div>`;
}
function voiceBlock(d) {
  const out = d.kind === "output";
  if (!voiceInstalled || !d.voice_ready) {
    return `<div class="voice voiceoff"><span>${out ? "Sound presets: Bass boost, Footsteps / FPS, Music, Movie and more."
                                                    : "Voice styles: Deep, Smooth, Harsh, Radio and more, for any app."}</span>
      <button class="primary small" data-voicesetup>${voiceInstalled ? (out ? "Add this headset" : "Add this mic") : "Set up sound styles"}</button></div>`;
  }
  const v = d.voice, sl = (k, label) => soundCtl(label, `min="-12" max="12" step="1" data-voice="${k}"`, v[k], dbText(v[k]));
  return `<div class="voice"><span class="vlabel">${out ? "Sound" : "Voice style"}</span><div class="voicestyles">${(out ? hearStyles : soundStyles).map((s) =>
      `<button class="vstyle${v.style === s.id ? " active" : ""}" data-style="${s.id}" aria-pressed="${v.style === s.id}">${esc(s.label)}</button>`).join("")}</div>
    <div class="vtone">${sl("bass", "Bass")}${sl("mid", "Mid")}${sl("treble", "Treble")}${sl("gain", "Loudness")}</div></div>`;
}
function voiceOf(row) {
  const v = { style: row.querySelector("[data-style].active")?.dataset.style || row.querySelector("[data-style]")?.dataset.style };
  row.querySelectorAll("[data-voice]").forEach((i) => (v[i.dataset.voice] = Number(i.value)));
  return v;
}
function soundDefaults(devices) {
  for (const [sel, kind] of [["#defOut", "output"], ["#defIn", "input"]]) {
    const el = $(sel), list = devices.filter((d) => d.kind === kind);
    const html = list.map((d) => `<option value="${esc(d.id)}"${d.default ? " selected" : ""}>${esc(soundName(d.name)[0])}</option>`).join("");
    if (el.dataset.html !== html && document.activeElement !== el) { el.innerHTML = html; el.dataset.html = html; }
  }
}
function gameSound(games) {
  const el = $("#gameSound"), opts = [{ id: "", label: "Don't change" }, ...hearStyles.filter((s) => s.id !== "flat")];
  const html = games.map((g) => `<label class="gamerow"><span>${esc(g.name)}</span><select data-game="${esc(g.exe)}" aria-label="${esc(g.name)} headset sound">${
    opts.map((o) => `<option value="${o.id}"${o.id === g.preset ? " selected" : ""}>${esc(o.label)}</option>`).join("")}</select></label>`).join("");
  if (el.dataset.html !== html && !el.contains(document.activeElement)) { el.innerHTML = html; el.dataset.html = html; }
}
async function pollSound() {
  if (soundBusy || !$("#sound").classList.contains("active")) return;
  if (Date.now() - soundHeld < 1500) return setTimeout(pollSound, 300);   // don't redraw under a moving slider
  soundBusy = true;
  try {
    const { devices = [], styles = [], hear_styles = [], voice_installed = false, games = [] } = await api("/api/audio");
    soundStyles = styles; hearStyles = hear_styles; voiceInstalled = voice_installed;
    soundDefaults(devices); gameSound(games);
    for (const [box, kind] of [["#soundOut", "output"], ["#soundIn", "input"]]) {
      const list = devices.filter((d) => d.kind === kind);
      const el = $(box), ids = list.map((d) => d.id).join("|");
      const sig = JSON.stringify([voiceInstalled, list.map((d) => [d.default, d.muted, d.listen, d.voice, d.voice_ready])]);
      if (el.dataset.ids !== ids || el.dataset.sig !== sig) {
        el.innerHTML = list.map(soundRow).join("") || '<p class="note">Nothing connected.</p>';
        el.querySelectorAll('input[type="range"]').forEach(pct);
        el.dataset.ids = ids; el.dataset.sig = sig;
      } else {
        for (const d of list) {             // just the live parts: level meter and volume
          const row = el.querySelector(`[data-sound="${CSS.escape(d.id)}"]`);
          row.querySelector(".meter i").style.width = d.peak + "%";
          const v = row.querySelector('[data-act="volume"]');
          if (document.activeElement !== v) { v.value = d.volume; pct(v); v.nextElementSibling.textContent = d.volume + "%"; }
        }
      }
    }
  } catch (e) { /* api() already showed it */ }
  soundBusy = false;
  setTimeout(pollSound, 600);
}
$("#sound").addEventListener("change", async (e) => {
  if (e.target.matches("[data-game]")) {
    await api("/api/game-sound", { [e.target.dataset.game]: e.target.value }).catch(() => {});
    const name = e.target.closest(".gamerow").firstElementChild.textContent;
    toast(e.target.value ? `${name}: headset switches to ${e.target.selectedOptions[0].textContent} while it runs` : `${name}: sound left alone`);
    return;
  }
  if (!e.target.matches("#defOut, #defIn")) return;
  await api("/api/audio", { id: e.target.value, default: true }).catch(() => {});
  toast(`Default ${e.target.id === "defIn" ? "mic" : "headset"} set for apps, games and calls`);
  $("#soundOut").dataset.sig = $("#soundIn").dataset.sig = "";
});
$("#sound").addEventListener("input", (e) => {
  const t = e.target, row = t.closest("[data-sound]");
  if (!row || t.type !== "range") return;
  soundHeld = Date.now();
  pct(t);
  const v = Number(t.value), out = t.nextElementSibling;
  if (t.dataset.voice) {                    // tone sliders: send the whole voice for this mic
    out.textContent = dbText(v);
    clearTimeout(row._voice);
    row._voice = setTimeout(() => api("/api/audio", { id: row.dataset.sound, voice: voiceOf(row) }).catch(() => {}), 120);
    return;
  }
  const act = t.dataset.act;
  out.textContent = act === "balance" ? balanceText(v) : v + "%";
  clearTimeout(t._send);
  t._send = setTimeout(() => api("/api/audio", { id: row.dataset.sound, [act]: v }).catch(() => {}), 60);
});
$("#sound").addEventListener("click", async (e) => {
  if (e.target.closest("[data-voicesetup]")) {
    const r = await api("/api/voice-setup", {}).catch(() => null);
    if (r) toast(r.opened === "installer" ? "Voice styles setup opened: tick your mics on its Capture devices tab"
                                          : "Tick this mic on the Capture devices tab, then OK");
    return;
  }
  const st = e.target.closest("button[data-style]"), srow = st && st.closest("[data-sound]");
  if (srow) {
    srow.querySelectorAll("[data-style]").forEach((x) => { x.classList.toggle("active", x === st); x.setAttribute("aria-pressed", x === st); });
    await api("/api/audio", { id: srow.dataset.sound, voice: voiceOf(srow) }).catch(() => {});
    toast(`${srow.closest("#soundOut") ? "Sound" : "Voice"}: ${st.textContent}`);
    return;
  }
  const b = e.target.closest("button[data-act]"), row = b && b.closest("[data-sound]");
  if (!row) return;
  const act = b.dataset.act, on = b.getAttribute("aria-pressed") !== "true";
  await api("/api/audio", { id: row.dataset.sound, [act]: act === "default" ? true : on }).catch(() => {});
  if (act === "default") toast("Now the default for apps, games and calls");
  $("#soundOut").dataset.sig = $("#soundIn").dataset.sig = "";     // redraw with the new state
});
// live view of the cooler screen (only while the Cooler screen page is open)
let lcdBusy = false;
function pollLcd() {
  if (lcdBusy || !$("#screen").classList.contains("active")) return;
  if (!(state && state.screen && state.screen.live)) { $("#lcdImg").hidden = true; $("#lcdNote").hidden = false; return; }
  lcdBusy = true;
  const img = new Image();
  img.onload = () => { $("#lcdImg").src = img.src; $("#lcdImg").hidden = false; $("#lcdNote").hidden = true; lcdBusy = false; };
  img.onerror = () => { lcdBusy = false; };
  img.src = "/api/lcd?t=" + Date.now();
}
setInterval(pollLcd, 120);
startBackground();
// Starts once the service answers; until then the "Reconnecting" card shows and it keeps trying.
let started = false;
async function start() {
  try { await refresh(true); } catch (e) { setTimeout(start, 1500); return; }
  if (started) return; started = true;
  animate(); setInterval(() => refresh().catch(() => {}), 2000); setInterval(pollFrames, 80);
  setInterval(pollFxStrips, 120);
  setInterval(pollDiagnostics, 2000);
}
$("#offRetry").onclick = () => (started ? refresh() : start()).catch(() => {});
start();
