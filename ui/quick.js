// Mochi RGB quick panel (opened from the tray icon). Talks only to the local service.
const $ = (q) => document.querySelector(q);
const COLORS = ["#FFB7C5", "#FFCBA4", "#FFF1A8", "#B5EAD7", "#A7D8F0", "#C9B6E4", "#E0BBE4",
                "#FF4D6D", "#FF9F1C", "#2EC4B6", "#3A86FF", "#8338EC", "#FFFFFF"];
const FAVORITES = ["Static", "Breathing", "Spectrum cycle", "Rainbow wave", "Color wave", "Aurora",
                   "Mochi pastels", "Candle", "Starlight"];
const HEX_RE = /^#?[0-9a-fA-F]{6}$/;
const host = window.chrome && window.chrome.webview;      // present inside the tray's panel
let q = null, s = {}, state = null, t0 = performance.now(), editing = 0;

const esc = (v) => String(v).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const shortName = (fx) => (fx.includes(": ") ? fx.slice(fx.indexOf(": ") + 2) : fx);
const eqOf = (fx) => ((q && q.vendor_eq) || {})[fx] || fx;

async function call(path, body) {
  const r = await fetch(path, { method: body === undefined ? "GET" : "POST", cache: "no-store",
    headers: { "Content-Type": "application/json", "X-Mochi": "1" }, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!r.ok) throw new Error((await r.json().catch(() => ({}))).error || r.statusText);
  return r.json();
}
const lightingWrites = makeControlQueue((change) => call("/api/lighting", change), () => {
  if (!lightingWrites.busy) { editing = 0; refresh(); }
}, 40);
function send(change, now) {
  Object.assign(s, change);
  editing = Date.now();
  sync();
  lightingWrites.update(change, now);
}

function build() {
  $("#dots").innerHTML = COLORS.map((c) => `<button class="dot" style="--c:${c}" data-c="${c}" title="${c}" aria-label="${c}"></button>`).join("");
  $("#fx").innerHTML = FAVORITES.map((n) => `<button class="chip" data-fx="${esc(n)}"><canvas data-fx="${esc(n)}" height="9"></canvas>${esc(n)}</button>`).join("");
  $("#allfx").innerHTML = Object.entries(q.groups).map(([g, names]) =>
    `<optgroup label="${esc(g)}">${names.map((n) => `<option value="${esc(n)}">${esc(shortName(n))}</option>`).join("")}</optgroup>`).join("");
}

function sync() {
  const on = q.power && !(q.dark && q.dark.length);
  $("#power").classList.toggle("on", !!q.power);
  $("#power").setAttribute("aria-checked", String(!!q.power));
  const bad = q.devices.filter((d) => d.error);
  const st = $("#status");
  st.classList.toggle("warn", !!bad.length && q.power);
  st.textContent = !q.power ? "All lights off" : !on ? "Dark while the PC rests"
    : bad.length ? `${bad.length} of ${q.devices.length} devices need attention` : `${q.devices.length} devices lit`;
  st.title = bad.map((d) => `${d.name}: ${d.error}`).join("\n");
  $("#sw1").style.setProperty("--c", s.color); $("#sw2").style.setProperty("--c", s.color2);
  $("#c1").value = s.color.toLowerCase(); $("#c2").value = s.color2.toLowerCase();
  if (document.activeElement !== $("#hex1")) $("#hex1").value = s.color.toUpperCase();
  $("#sw2").classList.toggle("dim", !(q.two_colors || []).includes(eqOf(s.effect)));
  document.querySelectorAll(".dot").forEach((b) => b.classList.toggle("on", b.dataset.c === s.color.toUpperCase()));
  document.querySelectorAll(".chip").forEach((b) => b.classList.toggle("on", b.dataset.fx === s.effect));
  $("#allfx").value = s.effect;
  $("#fxName").textContent = shortName(s.effect);
  for (const [id, out, fmt] of [["brightness", "oB", (v) => v + "%"], ["case_brightness", "oC", (v) => v + "%"],
                                ["speed", "oS", (v) => (+v).toFixed(2) + "×"]]) {
    if (document.activeElement !== $("#" + id)) $("#" + id).value = s[id];
    $("#" + out).textContent = fmt(s[id]);
  }
  const T = q.temps || {}, f = (v) => (v == null ? "—" : Math.round(v) + "°");
  $("#tc").textContent = f(T.cpu); $("#tg").textContent = f(T.gpu); $("#tl").textContent = T.liquid == null ? "—" : T.liquid.toFixed(1) + "°";
  $("#nextScreen").hidden = !q.kraken;
  document.documentElement.style.setProperty("--glow", liftCss(s.color));
}

async function refresh() {
  const revision = lightingWrites.busy ? null : lightingWrites.revision;
  try {
    const fresh = await call("/api/quick");
    const first = !q;
    q = fresh;
    state = { kraken: { status: { liquid: q.temps.liquid } }, gpu: { temp: q.temps.gpu } };
    if (first || (revision === lightingWrites.revision && Date.now() - editing > 1500)) {
      if (s.effect !== q.effect) t0 = performance.now();
      s = { effect: q.effect, color: q.color, color2: q.color2, speed: q.speed, brightness: q.brightness,
            case_brightness: q.case_brightness };
    }
    if (first) { build(); wire(); }
    $("#offline").classList.remove("show");
    sync();
  } catch (e) {
    $("#offline").classList.add("show");
  }
}

function wire() {
  $("#power").onclick = async () => { q.power = !q.power; sync(); await call("/api/action", { do: "toggle" }).catch(() => {}); refresh(); };
  $("#dots").onclick = (e) => { const c = e.target.dataset.c; if (c) send({ color: c, apply_wallpaper: true }, true); };
  $("#c1").oninput = (e) => send({ color: e.target.value.toUpperCase() });
  $("#c1").onchange = (e) => send({ color: e.target.value.toUpperCase(), apply_wallpaper: true }, true);
  $("#c2").oninput = (e) => send({ color2: e.target.value.toUpperCase() });
  $("#hex1").onchange = (e) => {
    const v = e.target.value.trim();
    if (!HEX_RE.test(v)) { e.target.value = s.color; return; }
    send({ color: "#" + v.replace("#", "").toUpperCase(), apply_wallpaper: true }, true);
  };
  $("#hex1").onkeydown = (e) => { if (e.key === "Enter") e.target.blur(); };
  $("#fx").onclick = (e) => { const b = e.target.closest(".chip"); if (b) { t0 = performance.now(); send({ effect: b.dataset.fx }, true); } };
  $("#allfx").onchange = (e) => { t0 = performance.now(); send({ effect: e.target.value }, true); };
  for (const id of ["brightness", "case_brightness", "speed"]) {
    $("#" + id).oninput = (e) => send({ [id]: +e.target.value });
  }
  $("#nextScreen").onclick = () => call("/api/action", { do: "next-screen" }).catch(() => {});
  $("#openApp").onclick = () => { if (host) host.postMessage("open-app"); else location.href = "/"; };
}

function animate() {
  requestAnimationFrame(animate);
  if (!q || document.hidden) return;
  const t = (performance.now() - t0) / 1000;
  paint($("#strip"), eqOf(s.effect), t, 60);
  document.querySelectorAll(".chip canvas").forEach((cv) => paint(cv, cv.dataset.fx, t, 14));
}

document.addEventListener("keydown", (e) => { if (e.key === "Escape" && host) host.postMessage("close"); });
if (host) host.addEventListener("message", (e) => { if (e.data === "shown") refresh(); });
document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
setInterval(() => { if (!document.hidden) refresh(); }, 1500);
setInterval(() => {      // effects fx.js has no drawing of: drawn by the service, with the code the lights use
  if (!q || document.hidden) return;
  const names = new Set([eqOf(s.effect)]);
  document.querySelectorAll(".chip canvas").forEach((cv) => names.add(cv.dataset.fx));
  const missing = [...names].filter((n) => !FX[n]);
  if (missing.length) fetchFxStrips(missing, 48);
}, 150);
refresh();
requestAnimationFrame(animate);
