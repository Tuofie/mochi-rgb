// Mochi RGB phone app. Talks to Mochi RGB on your PC over your home network, with this phone's key.
const $ = (q) => document.querySelector(q);
const COLORS = ["#FFB7C5", "#FFCBA4", "#FFF1A8", "#B5EAD7", "#A7D8F0", "#C9B6E4", "#E0BBE4",
                "#FF4D6D", "#FF9F1C", "#2EC4B6", "#3A86FF", "#8338EC", "#FFFFFF", "#00F5D4"];
const FAVORITES = ["Static", "Breathing", "Spectrum cycle", "Rainbow wave", "Color wave", "Aurora",
                   "Mochi pastels", "Candle", "Starlight"];
const HEX_RE = /^#?[0-9a-fA-F]{6}$/;
const KEY = "mochi.phone.key";
let q = null, s = {}, state = null, t0 = performance.now(), editing = 0, built = false;
let refreshing = false, controlRevision = 0, powerWanted = null, powerError = "";
let selectedDevice = "", deviceDraft = {}, deviceBusy = false, deviceList = "", deviceEffects = "";
let screenBusy = false, screenList = "", checkingHealth = false;
const DEVICE_FIELDS = { effect: "deviceEffect", color: "deviceColor", color2: "deviceColor2", brightness: "deviceBrightness",
                        speed: "deviceSpeed", stars: "deviceStars" };

const esc = (v) => String(v).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const shortName = (fx) => (fx.includes(": ") ? fx.slice(fx.indexOf(": ") + 2) : fx);
const eqOf = (fx) => ((q && q.vendor_eq) || {})[fx] || fx;
function key() { try { return localStorage.getItem(KEY); } catch (e) { return null; } }
function setKey(v) { try { v ? localStorage.setItem(KEY, v) : localStorage.removeItem(KEY); } catch (e) { /* private mode */ } }

async function call(path, body) {
  const token = key();
  const abort = new AbortController(), timer = setTimeout(() => abort.abort(), 8000);
  try {
    const r = await fetch(path, { method: body === undefined ? "GET" : "POST", cache: "no-store", signal: abort.signal,
      headers: { "Content-Type": "application/json", Authorization: "Bearer " + (token || "") },
      body: body === undefined ? undefined : JSON.stringify(body) });
    if (token !== key()) throw new Error("unpaired");
    if (r.status === 401) { unpair(); throw new Error("unpaired"); }
    const j = await r.json();
    if (!r.ok) throw new Error(j.error || r.statusText);
    return j;
  } catch (e) {
    if (e.name === "AbortError") throw new Error("Your PC did not confirm the request in time.");
    throw e;
  } finally { clearTimeout(timer); }
}

const lightingWrites = makeControlQueue((change) => call("/api/lighting", change), () => {
  if (!lightingWrites.busy) { editing = 0; refresh(); }
}, 60);

// ---------- pairing ----------
function unpair() {
  lightingWrites.reset();
  editing = 0;
  controlRevision++;
  powerWanted = null; powerError = ""; deviceBusy = false; screenBusy = false;
  selectedDevice = ""; deviceDraft = {}; deviceList = ""; deviceEffects = ""; screenList = "";
  built = false;
  q = null;
  setKey(null);
  showPair();
}
function showPair() {
  $("#mainView").hidden = true; $("#pairView").hidden = false;
  const ua = navigator.userAgent;
  if (!$("#pname").value) $("#pname").value = /iPhone/.test(ua) ? "iPhone" : /iPad/.test(ua) ? "iPad" : /Android/.test(ua) ? "Android phone" : "Phone";
}
$("#pairBtn").onclick = async () => {
  const code = $("#code").value.replace(/\D/g, "");
  if (code.length !== 6) { $("#pairErr").textContent = "The code has 6 digits."; return; }
  $("#pairBtn").disabled = true; $("#pairErr").textContent = "";
  try {
    const r = await fetch("/pair", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ code, name: $("#pname").value }) });
    const j = await r.json().catch(() => ({}));
    if (!r.ok || !j.key) throw new Error(j.error || "That didn't work.");
    setKey(j.key);
    $("#code").value = "";
    start();
  } catch (e) {
    $("#pairErr").textContent = e.message;
  } finally { $("#pairBtn").disabled = false; }
};
$("#code").addEventListener("input", (e) => { e.target.value = e.target.value.replace(/\D/g, "").slice(0, 6); });

// ---------- controls ----------
function send(change, now) {
  Object.assign(s, change); editing = Date.now(); sync();
  lightingWrites.update(change, now);
}
function options(groups) {
  return Object.entries(groups).map(([g, names]) =>
    `<optgroup label="${esc(g)}">${names.map((n) => `<option value="${esc(n)}">${esc(shortName(n))}</option>`).join("")}</optgroup>`).join("");
}
function feedback(id, message, failed = false) {
  const item = $("#" + id);
  item.textContent = message;
  item.toggleAttribute("data-error", failed);
}
function currentDevice() { return q?.devices.find((d) => d.name === selectedDevice); }

function syncDevice() {
  $("#deviceCard").hidden = !q.devices.length;
  const names = q.devices.map((d) => d.name), key = JSON.stringify(names);
  if (key !== deviceList) {
    deviceList = key;
    $("#devicePick").innerHTML = names.map((name) => `<option value="${esc(name)}">${esc(name)}</option>`).join("");
  }
  if (!names.includes(selectedDevice)) {
    selectedDevice = names[0] || "";
    deviceDraft = {};
    feedback("deviceFeedback", "");
  }
  const d = currentDevice();
  if (!d) return;
  $("#devicePick").value = d.name;
  $("#devicePick").disabled = deviceBusy;
  $("#devicePower").textContent = d.on ? "Turn off" : "Turn on";
  $("#devicePower").setAttribute("aria-label", `${d.on ? "Turn off" : "Turn on"} ${d.name}`);
  $("#devicePower").disabled = deviceBusy;
  $("#deviceStatus").textContent = d.error ? "Needs attention" : d.on ? "On" : "Off";
  $("#deviceDetail").hidden = !d.detailed;
  const draftEffect = "effect" in deviceDraft ? deviceDraft.effect : d.tune.effect;
  const effectKey = draftEffect?.startsWith("native:") ? draftEffect : "";
  if (effectKey !== deviceEffects || !$("#deviceEffect").options.length) {
    deviceEffects = effectKey;
    $("#deviceEffect").innerHTML = '<option value="">Use PC effect</option>'
      + (effectKey ? `<option value="${esc(effectKey)}">${esc(effectKey.slice(7))} · Device effect</option>` : "")
      + options(q.groups);
  }
  const shown = { ...s, ...d.look, ...deviceDraft, effect: draftEffect || q.effect, stars: deviceDraft.stars ?? d.look.stars ?? 0 };
  $("#deviceStars").max = d.stars_max || 1;
  $("#deviceStarsRow").hidden = !d.stars_max || eqOf(shown.effect) !== "Starlight";
  $("#deviceBrightnessOut").textContent = `${shown.brightness}%`;
  $("#deviceSpeedOut").textContent = `${(+shown.speed).toFixed(2)}×`;
  $("#deviceStarsOut").textContent = shown.stars || "Auto";
  for (const [field, id] of Object.entries(DEVICE_FIELDS)) {
    const el = $("#" + id);
    el.disabled = deviceBusy;
    if (el === document.activeElement && field !== "effect") continue;
    el.value = field === "effect" ? draftEffect || "" : field.startsWith("color") ? shown[field].toLowerCase() : shown[field];
  }
  const changed = Object.keys(deviceDraft).length;
  $("#deviceApply").disabled = deviceBusy || !changed;
  $("#deviceReset").disabled = deviceBusy || !changed && !Object.keys(d.tune).length;
}

async function writeDevice(path, changes) {
  const d = currentDevice();
  if (!d || deviceBusy) return;
  const token = key();
  deviceBusy = true; controlRevision++;
  feedback("deviceFeedback", "Applying…");
  syncDevice();
  try {
    const next = await call(path, { name: d.name, ...changes });
    if (path === "/api/device-tune") deviceDraft = {};
    q.devices = next.devices;
    feedback("deviceFeedback", "Saved");
  } catch (e) {
    if (e.message !== "unpaired") feedback("deviceFeedback", e.message, true);
  } finally {
    if (token === key() && q) {
      deviceBusy = false; controlRevision++;
      sync();
    }
  }
}

async function setPower() {
  if (!q || powerWanted !== null) return;
  const token = key();
  powerWanted = !q.power; powerError = ""; controlRevision++;
  sync();
  try {
    const next = await call("/api/action", { do: powerWanted ? "on" : "off" });
    q.power = next.power; q.dark = next.dark;
  } catch (e) {
    if (e.message !== "unpaired") powerError = e.message;
  } finally {
    if (token === key() && q) {
      powerWanted = null; controlRevision++;
      sync(); refresh();
    }
  }
}

function syncScreen() {
  $("#screenCard").hidden = !q.kraken;
  if (!q.kraken) return;
  const presets = q.designs || [], list = JSON.stringify(presets);
  if (list !== screenList) {
    screenList = list;
    $("#screenPick").innerHTML = '<option value="" disabled>Select a preset</option>'
      + presets.map((screen) => `<option value="${esc(screen.id)}">${esc(screen.name)}</option>`).join("");
  }
  const design = q.screen?.design;
  $("#screenPick").value = presets.some((p) => p.id === design) ? design : "";
  for (const id of ["screenPick", "nextScreen", "prevScreen"]) $("#" + id).disabled = screenBusy;
}

async function writeScreen(path, body) {
  if (!q?.kraken || screenBusy) return;
  const token = key();
  screenBusy = true; controlRevision++;
  feedback("screenFeedback", "Switching…");
  syncScreen();
  try {
    const next = await call(path, body);
    q.screen = next.screen;
    feedback("screenFeedback", "");
  } catch (e) {
    if (e.message !== "unpaired") feedback("screenFeedback", e.message, true);
  } finally {
    if (token === key() && q) {
      screenBusy = false; controlRevision++;
      syncScreen();
    }
  }
}

const HEALTH = { ok: "OK", ready: "Ready", warning: "Needs attention", attention: "Needs attention", error: "Needs attention",
                 idle: "Waiting for delivery", pending: "Checking", paused: "Paused", unavailable: "Unavailable",
                 queued: "Retry queued", retrying: "Retrying", awaiting_transport: "Waiting for delivery" };
async function refreshHealth() {
  if (!key() || !$("#pcStatus").open || checkingHealth) return;
  checkingHealth = true;
  try {
    const info = await call("/api/status");
    $("#healthSummary").textContent = HEALTH[info.status] || "";
    $("#healthChecked").textContent = info.checked_at
      ? `Last check ${new Date(info.checked_at * 1000).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" })}`
      : "Waiting for the PC's first check.";
    const rows = (items, key) => items.map((item) => `<li><span>${esc(item[key])}</span><span>${esc(HEALTH[item.status] || "Unknown")}</span></li>`).join("");
    $("#healthChecks").innerHTML = rows(info.checks, "label");
    $("#healthDevices").innerHTML = rows(info.devices, "name");
  } catch (e) {
    if (e.message !== "unpaired") $("#healthChecked").textContent = "Can't get the PC status right now.";
  } finally { checkingHealth = false; }
}

function build() {
  $("#dots").innerHTML = COLORS.map((c) => `<button class="dot" style="--c:${c}" data-c="${c}" aria-label="${c}"></button>`).join("");
  $("#fx").innerHTML = FAVORITES.map((n) => `<button class="chip" data-fx="${esc(n)}"><canvas data-fx="${esc(n)}" height="10"></canvas>${esc(n)}</button>`).join("");
  $("#allfx").innerHTML = options(q.groups);
  $("#power").onclick = setPower;
  $("#dots").onclick = (e) => { const c = e.target.dataset.c; if (c) send({ color: c }, true); };
  $("#c1").oninput = (e) => send({ color: e.target.value.toUpperCase() });
  $("#c2").oninput = (e) => send({ color2: e.target.value.toUpperCase() });
  $("#hex1").onchange = (e) => {
    const v = e.target.value.trim();
    if (!HEX_RE.test(v)) { e.target.value = s.color; return; }
    send({ color: "#" + v.replace("#", "").toUpperCase() }, true);
  };
  $("#fx").onclick = (e) => { const b = e.target.closest(".chip"); if (b) { t0 = performance.now(); send({ effect: b.dataset.fx }, true); } };
  $("#allfx").onchange = (e) => { t0 = performance.now(); send({ effect: e.target.value }, true); };
  for (const id of ["brightness", "case_brightness", "speed"]) $("#" + id).oninput = (e) => send({ [id]: +e.target.value });
  $("#devicePick").onchange = (e) => {
    selectedDevice = e.target.value; deviceDraft = {};
    feedback("deviceFeedback", ""); syncDevice();
  };
  for (const [field, id] of Object.entries(DEVICE_FIELDS)) $("#" + id).oninput = (e) => {
    const value = e.target.value;
    deviceDraft[field] = field === "effect" ? value || null : field.startsWith("color") ? value.toUpperCase() : +value;
    feedback("deviceFeedback", ""); syncDevice();
  };
  $("#deviceForm").onsubmit = (e) => { e.preventDefault(); writeDevice("/api/device-tune", deviceDraft); };
  $("#devicePower").onclick = () => { const d = currentDevice(); if (d) writeDevice("/api/device", { on: !d.on }); };
  $("#deviceReset").onclick = () => {
    const d = currentDevice();
    const clear = { effect: null, color: null, color2: null, brightness: null, speed: null };
    if (d?.stars_max) clear.stars = 0;
    writeDevice("/api/device-tune", clear);
  };
  $("#nextScreen").onclick = () => writeScreen("/api/action", { do: "next-screen" });
  $("#prevScreen").onclick = () => writeScreen("/api/action", { do: "prev-screen" });
  $("#screenPick").onchange = (e) => writeScreen("/api/screen", { design: e.target.value });
  $("#pcStatus").ontoggle = () => { if ($("#pcStatus").open) refreshHealth(); };
  $("#unpair").onclick = (e) => { e.preventDefault(); unpair(); };
  const standalone = window.navigator.standalone || matchMedia("(display-mode: standalone)").matches;
  $("#installTip").textContent = standalone ? "" : /iPhone|iPad/.test(navigator.userAgent)
    ? "Tip: tap Share, then Add to Home Screen, to keep Mochi RGB on your home screen like an app."
    : "Tip: open the browser menu, then Add to Home screen, to keep Mochi RGB on your home screen like an app.";
  built = true;
}
function sync() {
  const dark = q.dark && q.dark.length, bad = q.devices.filter((d) => d.error);
  $("#power").classList.toggle("on", !!q.power); $("#power").setAttribute("aria-checked", String(!!q.power));
  $("#power").disabled = powerWanted !== null;
  $("#power").setAttribute("aria-busy", String(powerWanted !== null));
  const active = q.devices.filter((d) => d.on && !d.error).length;
  $("#status").textContent = powerWanted !== null ? `Turning lights ${powerWanted ? "on" : "off"}…` : powerError
    || (!q.power ? (bad.length ? `Lighting off · ${bad.length} need attention` : "Lighting off") : dark ? "Dark while the PC rests"
      : bad.length ? `${bad.length} of ${q.devices.length} need attention` : `${active} ${active === 1 ? "device" : "devices"} on`);
  $("#sw1").style.setProperty("--c", s.color); $("#sw2").style.setProperty("--c", s.color2);
  $("#c1").value = s.color.toLowerCase(); $("#c2").value = s.color2.toLowerCase();
  if (document.activeElement !== $("#hex1")) $("#hex1").value = s.color.toUpperCase();
  $("#sw2").classList.toggle("dim", !(q.two_colors || []).includes(eqOf(s.effect)));
  document.querySelectorAll(".dot").forEach((b) => b.classList.toggle("on", b.dataset.c === s.color.toUpperCase()));
  document.querySelectorAll(".chip").forEach((b) => b.classList.toggle("on", b.dataset.fx === s.effect));
  $("#allfx").value = s.effect; $("#fxName").textContent = shortName(s.effect);
  for (const [id, out, fmt] of [["brightness", "oB", (v) => v + "%"], ["case_brightness", "oC", (v) => v + "%"],
                                ["speed", "oS", (v) => (+v).toFixed(2) + "×"]]) {
    if (document.activeElement !== $("#" + id)) $("#" + id).value = s[id];
    $("#" + out).textContent = fmt(s[id]);
  }
  const T = q.temps || {}, f = (v) => (v == null ? "—" : Math.round(v) + "°");
  $("#tc").textContent = f(T.cpu); $("#tg").textContent = f(T.gpu); $("#tl").textContent = T.liquid == null ? "—" : T.liquid.toFixed(1) + "°";
  syncDevice();
  syncScreen();
  document.documentElement.style.setProperty("--glow", liftCss(s.color));
}
async function refresh() {
  if (!key()) return showPair();
  if (refreshing || powerWanted !== null || deviceBusy || screenBusy) return;
  refreshing = true;
  const revision = lightingWrites.busy ? null : lightingWrites.revision;
  const control = controlRevision;
  let fresh;
  try {
    fresh = await call("/api/quick");
  } catch (e) {
    if (e.message !== "unpaired" && control === controlRevision) $("#status").textContent = "Can't reach your PC. Is it on, on this network?";
    return;
  } finally { refreshing = false; }
  if (control !== controlRevision) return;
  const first = !q;
  q = fresh;
  state = { kraken: { status: { liquid: q.temps.liquid } }, gpu: { temp: q.temps.gpu } };
  if (first || (revision === lightingWrites.revision && Date.now() - editing > 1500)) {
    if (s.effect !== q.effect) t0 = performance.now();
    s = { effect: q.effect, color: q.color, color2: q.color2, speed: q.speed, brightness: q.brightness, case_brightness: q.case_brightness };
  }
  if (!built) build();
  $("#pairView").hidden = true; $("#mainView").hidden = false;
  sync();
  powerError = "";
}
function animate() {
  requestAnimationFrame(animate);
  if (!q || document.hidden || $("#mainView").hidden) return;
  const t = (performance.now() - t0) / 1000;
  paint($("#strip"), eqOf(s.effect), t, 60);
  document.querySelectorAll(".chip canvas").forEach((cv) => paint(cv, cv.dataset.fx, t, 14));
}
function start() { refresh(); }
document.addEventListener("visibilitychange", () => { if (!document.hidden) { refresh(); refreshHealth(); } });
setInterval(() => { if (!document.hidden && key()) refresh(); }, 2000);
setInterval(() => { if (!document.hidden) refreshHealth(); }, 12000);
setInterval(() => {      // effects fx.js has no drawing of: drawn on the PC, with the code the lights use
  if (!q || document.hidden || $("#mainView").hidden || !key()) return;
  const names = new Set([eqOf(s.effect)]);
  document.querySelectorAll(".chip canvas").forEach((cv) => names.add(cv.dataset.fx));
  const missing = [...names].filter((n) => !FX[n]);
  if (missing.length) fetchFxStrips(missing, 32, { Authorization: "Bearer " + key() });
}, 250);
start();
requestAnimationFrame(animate);
