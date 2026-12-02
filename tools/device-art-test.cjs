// Run with Node 22+ on Windows: node tools/device-art-test.cjs
// Chromium renders the real Devices page against local fixtures with no hardware service.
const assert = require("node:assert/strict");
const { spawn, spawnSync } = require("node:child_process");
const fs = require("node:fs");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");

const root = path.resolve(__dirname, "..");
const filter = process.argv[2]?.toLowerCase();
const bungee = "Razer Mouse Bungee V3 Chroma";
const basilisk = "Razer Basilisk V3";
const keyboard = "Logitech G715";
const g733 = "Logitech G733";
const arctis = "SteelSeries Arctis 5";
const ring = "NZXT Kraken ring";
const mic = "HyperX QuadCast S";
const arctisVendor = installedArctisArt();
function installedArctisArt() {
  const installed = path.join(process.env.ProgramData || "C:/ProgramData", "SteelSeries/GG/apps/engine/assets/loadoutImages/devices/arctis_5.webp");
  if (!fs.existsSync(installed)) return null;
  // Read current vendor metadata using the same function as the service. This command
  // imports an asset lookup only and never opens a device or starts the service.
  const result = spawnSync("python", ["-B", "-c",
    "import json, types, vendor_art; print(json.dumps(vendor_art.arctis5(types.SimpleNamespace(zones=[('Left earcup', 0, 1), ('Right earcup', 1, 1)]))))"
  ], { cwd: root, encoding: "utf8" });
  assert.equal(result.status, 0, result.stderr || "Could not read installed Arctis artwork metadata");
  const art = JSON.parse(result.stdout);
  return art && { file: art.src, metadata: { ...art, src: "/test-arctis-photo" } };
}
const devices = [
  { name: bungee, kind: "accessory", leds: 8, zones: [["Left side", 0, 4], ["Right side", 4, 4]] },
  { name: basilisk, kind: "mouse", leds: 11, zones: [["Scroll wheel", 0, 1], ["Logo", 1, 1], ["Underglow", 2, 9]] },
  { name: keyboard, kind: "keyboard", leds: 4, zones: [["All", 0, 4]], keys: [0x01, 0x26, 0x68, 160], stars_max: 3,
    app: "Logitech G HUB", device_effects: [{ id: "native:Fixed", name: "Fixed", source: "software", fallback: "Static" },
      { id: "native:Starlight", name: "Starlight", source: "software", fallback: "Starlight" }] },
  { name: g733, kind: "headset", leds: 2, zones: [["Top", 0, 1], ["Bottom", 1, 1]] },
  { name: arctis, kind: "headset", leds: 2, zones: [["Left earcup", 0, 1], ["Right earcup", 1, 1]],
    art: arctisVendor?.metadata },
  { name: ring, kind: "cooler", leds: 24, zones: [["Ring", 0, 24]], app: "NZXT CAM",
    device_effects: [{ id: "native:Rainbow wave", name: "Rainbow wave", source: "controller" }] },
  { name: mic, kind: "microphone", leds: 2, zones: [["Top", 0, 1], ["Bottom", 1, 1]], app: "HyperX NGENUITY",
    device_effects: [{ id: "HyperX NGENUITY: Breathing", name: "Breathing", source: "software" }] },
  { name: "NZXT fans", kind: "fans", leds: 16, zones: [["Ring fan", 0, 8], ["Core fan", 8, 8]] },
].map(device => ({ ...device, on: true, natives: [] }));
const fixture = {
  settings: { effect: "Solid", color: "#FFFFFF", color2: "#FFAA00", speed: 1, brightness: 100,
    case_brightness: 100, screen_brightness: 100, setup_done: true, power: true,
    cooling: "Balanced", fans: "Balanced", gpu_fans: "Auto" },
  devices, photos: true, effects: ["Solid", "Breathing", "Rainbow wave"], two_colors: [], missing: [],
  effect_groups: { Mochi: ["Solid", "Breathing", "Rainbow wave", "Visor"] }, spatial: ["Rainbow wave", "Visor"],
  fallback: { "Rainbow wave": "Spectrum cycle" },
  dark: [], kraken: { owned: true }, cooling: ["Quiet", "Balanced", "Performance"], fans: ["Silent", "Balanced"],
  gpu_fan_presets: ["Auto", "Quiet"], gifs: 0, wallpaper: { current: {} },
  fan_telemetry: [{ id: "pump", name: "Kraken pump", pump: true, rpm: 1790, pct: 65 },
    { id: "board", name: "Board fan sensor", rpm: 0 }, { id: "gpu", name: "GPU fan 1", pct: 45 }],
  temps: { cpu: 49, gpu: 40, liquid: 29.3 },
  app: { version: "fixture", startup: true },
  phone: { enabled: true, port: 47901, addresses: ["127.0.0.1"], code: "",
    code_left: 0, devices: [], networks: [] },
  designs: [["single", "Single Infographic"], ["clock", "Clockface"], ["stats", "System bars"]]
    .map(([id, name]) => ({ id, name, controls: id === "stats" ? ["bg", "zoom", "frame_x", "frame_y"] : [],
      opts: id === "stats" ? { bg: "fixture.png" } : {} })),
  screen: { mode: "web", design: "single", live: false },
};
let frame = {};
const screenEvents = [];
const tuneEvents = [];
const shellEvents = [];
let diagnosticReads = 0, diagnosticOffline = false, diagnosticRefuse = false;
const diagnosticsFixture = {
  status: "warning", checked_at: null, busy: null,
  service: { status: "ok", version: "2.0 fixture", uptime: 380, message: "Service is running." },
  checks: [{ id: "renderer", label: "Lighting renderer", status: "ok", message: "Local check passed" }],
  devices: [
    { name: bungee, status: "ready", message: "Last lighting command accepted", last_success: 1700000000 },
    { name: g733, status: "paused", message: "Headset is asleep" },
    { name: arctis, status: "attention", message: "Timed out", last_error: 1700000010, actions: ["recover"] },
    { name: keyboard, status: "awaiting_transport", message: "Waiting for a receiver connection" },
  ],
  inventory: { scan_at: null, items: [{ name: bungee, status: "working", source: "adapter", note: "Managed by Mochi RGB" },
    { name: "USB Display <fixture>", status: "detected", source: "usb", note: "USB inventory only" }],
    sources: { usb: "ok", windows: "partial", network: "skipped", openrgb: "unavailable" } },
  events: [{ at: 1700000000, message: "Monitoring started", level: "info" }],
  recoveries: [],
};
let phoneRevoked = false;
const testPhoneKey = "fixture-phone-key";
const remoteSnapshot = () => ({ ...fixture.settings, groups: fixture.effect_groups, two_colors: fixture.two_colors,
  devices: fixture.devices, dark: fixture.dark, kraken: fixture.kraken.owned, temps: fixture.temps });
const server = http.createServer((req, res) => {
  const name = new URL(req.url, "http://localhost").pathname;
  const reply = (code, payload) => {
    res.writeHead(code, { "Content-Type": "application/json" }).end(JSON.stringify(payload));
  };
  if (name === "/api/quick" && req.method === "GET") {
    if (filter === "phone" && (phoneRevoked || req.headers.authorization !== "Bearer " + testPhoneKey)) {
      reply(401, { error: "Pair this phone" });
    } else reply(200, remoteSnapshot());
    return;
  }
  if (name === "/api/diagnostics" && req.method === "GET") {
    diagnosticReads++;
    return diagnosticOffline ? reply(503, {}) : reply(200, diagnosticsFixture);
  }
  if (name === "/api/test-diagnostic-reads") return reply(200, diagnosticReads);
  const commands = new Set(["/test-state", "/pair", "/api/lighting", "/api/action", "/api/cooling",
    "/api/settings", "/api/app", "/api/phone", "/api/scan", "/api/diagnostics"]);
  if (req.method === "POST" && commands.has(name)) {
    let data = "";
    req.on("data", chunk => { data += chunk; });
    req.on("end", () => {
      const body = JSON.parse(data || "{}");
      if (name === "/test-state") {
        Object.assign(fixture.settings, body.settings || {});
        if (body.revoke) phoneRevoked = true;
        if ("diagnosticOffline" in body) diagnosticOffline = body.diagnosticOffline;
        if ("diagnosticRefuse" in body) diagnosticRefuse = body.diagnosticRefuse;
        return reply(200, {});
      }
      if (name === "/pair") {
        return body.code === "123456" ? reply(200, { key: testPhoneKey }) : reply(403, { error: "Invalid fixture code" });
      }
      if (filter === "phone" && (phoneRevoked || req.headers.authorization !== "Bearer " + testPhoneKey)) {
        return reply(401, { error: "Pair this phone" });
      }
      shellEvents.push({ request: name, body });
      if (name === "/api/diagnostics") {
        if (diagnosticRefuse) return reply(400, { error: "Diagnostics action was refused by the fixture" });
        if (diagnosticsFixture.busy) return reply(200, { ...diagnosticsFixture, accepted: false });
        const { action, device } = body;
        const row = diagnosticsFixture.devices.find((item) => item.name === device);
        diagnosticsFixture.busy = action;
        if (row) row.status = "retrying";
        setTimeout(() => {
          const at = Date.now() / 1000;
          if (action === "check") diagnosticsFixture.checked_at = at;
          if (action === "discover") diagnosticsFixture.inventory.scan_at = at;
          if (action === "recover") {
            Object.assign(row, { status: "ready", last_success: at, actions: [], message: "Retry command submitted" });
            diagnosticsFixture.recoveries.unshift({ device, at, status: "sent", message: "Saved lighting state sent" });
          }
          diagnosticsFixture.busy = null;
        }, 700);
        return reply(200, { ...diagnosticsFixture, accepted: true });
      }
      if (name === "/api/lighting") {
        return setTimeout(() => {
          Object.assign(fixture.settings, body);
          reply(200, remoteSnapshot());
        }, body.brightness === 42 ? 220 : 5);
      }
      if (name === "/api/action") {
        if (body.do === "toggle") fixture.settings.power = !fixture.settings.power;
        return reply(200, remoteSnapshot());
      }
      if (name === "/api/cooling") {
        if (body.fans === "Silent") return reply(500, { error: "Fixture refused fan curve" });
        if (body.pump) fixture.settings.cooling = body.pump;
        if (body.fans) fixture.settings.fans = body.fans;
        if (body.gpu_fans) fixture.settings.gpu_fans = body.gpu_fans;
        return reply(200, {});
      }
      if (name === "/api/app") return reply(200, Object.assign(fixture.app, body));
      if (name === "/api/settings") return reply(200, Object.assign(fixture.settings, body));
      if (name === "/api/phone") {
        Object.assign(fixture.phone, { code: "123456", code_left: 600 });
        return reply(200, fixture.phone);
      }
      return reply(200, { items: [] });
    });
    return;
  }
  if (req.method === "POST" && name === "/test-frame") {
    let data = "";
    req.on("data", chunk => { data += chunk; });
    req.on("end", () => { frame = JSON.parse(data); res.end(); });
    return;
  }
  if (req.method === "POST" && name === "/api/screen") {
    let data = "";
    req.on("data", chunk => { data += chunk; });
    req.on("end", () => {
      const { design, options } = JSON.parse(data);
      screenEvents.push("start:" + design);
      setTimeout(() => {
        fixture.screen.design = design;
        if (options) Object.assign(fixture.designs.find((mode) => mode.id === design).opts, options);
        screenEvents.push("end:" + design);
        res.setHeader("Content-Type", "application/json");
        res.end(JSON.stringify({ design }));
      }, design === "clock" ? 250 : 15);
    });
    return;
  }
  if (req.method === "POST" && name === "/api/device-tune") {
    let data = "";
    req.on("data", chunk => { data += chunk; });
    req.on("end", () => {
      const change = JSON.parse(data);
      tuneEvents.push(change);
      const tune = ((fixture.settings.tune ||= {})[change.name] ||= {});
      for (const key of ["effect", "stars"]) if (key in change) tune[key] = change[key];
      res.setHeader("Content-Type", "application/json");
      res.end("{}");
    });
    return;
  }
  if (req.method !== "GET") { res.writeHead(405).end(); return; }
  if (name === "/test-arctis-photo" && arctisVendor) {
    res.setHeader("Content-Type", "image/webp");
    fs.createReadStream(arctisVendor.file).pipe(res);
    return;
  }
  const api = { "/api/state": fixture, "/api/frames": frame, "/api/hw": { settings: [], caps: [] },
    "/api/media": [{ name: "fixture.png", url: "/assets/app_180.png", video: false }],
    "/api/test-screen-events": screenEvents, "/api/test-tune-events": tuneEvents,
    "/api/test-shell-events": shellEvents };
  if (name.startsWith("/api/")) {
    res.setHeader("Content-Type", "application/json");
    res.end(JSON.stringify(api[name] || {}));
    return;
  }
  const dir = path.join(root, name.startsWith("/assets/") ? "" : "ui");
  const file = path.resolve(dir, "." + (name === "/" ? "/index.html" : name));
  if (!file.startsWith(dir + path.sep) || !fs.existsSync(file)) { res.writeHead(404).end(); return; }
  const types = { ".html": "text/html", ".css": "text/css", ".js": "text/javascript", ".png": "image/png" };
  res.setHeader("Content-Type", types[path.extname(file)] || "application/octet-stream");
  fs.createReadStream(file).pipe(res);
});

async function verify({ bungee, keyboard, g733, arctis, devices }) {
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const check = (value, error) => { if (!value) throw new Error(error); };
  for (let i = 0; i < 100 && !document.querySelector(".dev[data-dev]"); i++) await wait(40);
  document.querySelector('nav [data-page="devices"]').click();
  const detail = document.querySelector("#devDetail");
  const result = {};

  async function select(name, photos = true, vendor) {
    const button = document.querySelector(`.dev[data-dev="${CSS.escape(name)}"]`);
    check(button, `Missing fixture device ${name}`);
    window.mochiPhotos = photos;
    if (vendor !== undefined) state.devices.find(device => device.name === name).art = vendor;
    if (sel === name) renderDetail();
    else button.click();
    const art = detail.querySelector("svg.art");
    for (let i = 0; (art?.dataset.pic || art?.querySelector("[data-pic]")) && !art.classList.contains("ready") && i < 100; i++) {
      await wait(30);
    }
    return art;
  }

  async function setFrame(name, values) {
    await fetch("/test-frame", { method: "POST", body: JSON.stringify({ [name]: values }) });
    for (let attempt = 0; attempt < 50; attempt++) {
      await pollFrames();
      const lights = [...detail.querySelectorAll("[data-i], [data-vled]")];
      if (lights.length && lights.every(el => el.dataset.c === values[+(el.dataset.i ?? el.dataset.vled)])) return;
      await wait(25);
    }
    throw new Error(`The preview never displayed the fixture frame for ${name}`);
  }

  const css = [...document.styleSheets].flatMap(sheet => [...sheet.cssRules])
    .filter(rule => rule.selectorText?.includes(".art")).map(rule => rule.cssText).join("\n");
  const images = new Map();
  async function render(art, width) {
    const { width: originalWidth, height: originalHeight } = art.viewBox.baseVal;
    const height = Math.round(width * originalHeight / originalWidth);
    const clone = art.cloneNode(true);
    clone.setAttribute("width", width);
    clone.setAttribute("height", height);
    clone.querySelectorAll(".hit, .dot, text, .lcdimg").forEach(el => el.remove());
    const style = document.createElementNS("http://www.w3.org/2000/svg", "style");
    style.textContent = css + "\n.art .blades { animation: none; }";
    clone.prepend(style);
    for (const element of clone.querySelectorAll("image[href]")) {
      const url = element.getAttribute("href");
      if (!url || url.startsWith("data:")) continue;
      if (!images.has(url)) {
        const response = await fetch(url);
        check(response.ok, `Missing artwork ${url}`);
        const blob = await response.blob();
        images.set(url, await new Promise(resolve => {
          const reader = new FileReader();
          reader.onload = () => resolve(reader.result);
          reader.readAsDataURL(blob);
        }));
      }
      element.setAttribute("href", images.get(url));
    }
    const image = new Image();
    image.src = "data:image/svg+xml," + encodeURIComponent(new XMLSerializer().serializeToString(clone));
    await image.decode();
    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext("2d", { willReadFrequently: true });
    ctx.drawImage(image, 0, 0);
    return { pixels: ctx.getImageData(0, 0, width, height).data, width, height };
  }

  function diff(before, after, region) {
    const { width, height, pixels } = after;
    let changed = 0, outside = 0, energy = 0;
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const p = (y * width + x) * 4;
        const old = before.pixels;
        const change = Math.max(Math.abs(pixels[p] - old[p]), Math.abs(pixels[p + 1] - old[p + 1]),
          Math.abs(pixels[p + 2] - old[p + 2]));
        if (change <= 5) continue;
        changed++;
        energy += change;
        if (region && !region((x + .5) / width, (y + .5) / height)) outside++;
      }
    }
    return { changed, outside, energy };
  }

  function noGlow(art, name) {
    const elements = art.querySelectorAll(".lit, .unlit, .L, .key, .key b, .led, .shot");
    check([...elements].every(el => !/blur\(|drop-shadow\(/.test(getComputedStyle(el).filter)),
      `${name} has a blur or glow filter on its lighting`);
    check(!art.querySelector("feGaussianBlur, feDropShadow"), `${name} has an SVG glow filter`);
  }

  function bakedLightPixels({ pixels }, hue) {
    let total = 0;
    for (let p = 0; p < pixels.length; p += 4) {
      if (pixels[p + 3] < 160) continue;
      const r = pixels[p], g = pixels[p + 1], b = pixels[p + 2];
      // The red microphone mute switch is distinct from the orange ring.
      if (hue === "orange" ? r >= 105 && g >= 65 && r - g >= 15 && g - b >= 18
        : b >= 100 && b - r >= 30 && b - g >= 22) total++;
    }
    return total;
  }

  // Independently sampled landmarks along the light pipe in both source photographs.
  const ggRim = [[308, 317], [288, 359], [260, 395], [215, 417], [164, 406], [130, 366], [126, 317],
    [145, 276], [171, 241], [215, 217], [268, 225], [304, 265]];
  const sideRim = [[208, 381], [194, 426], [162, 463], [115, 478], [66, 467], [29, 430], [23, 381],
    [36, 336], [67, 298], [115, 282], [166, 294], [202, 330]];
  const rightRim = [[562, 435], [560, 463], [550, 489], [531, 510], [506, 521], [481, 530], [456, 534],
    [430, 532], [405, 523], [384, 507], [367, 486], [355, 462], [351, 435], [355, 408], [367, 384],
    [387, 366], [410, 355], [432, 347], [456, 342], [481, 343], [504, 352], [525, 366], [543, 384], [557, 408]];
  function nearRim(points, x, y) {
    return points.some(([ax, ay], i) => {
      const [bx, by] = points[(i + 1) % points.length];
      const dx = bx - ax, dy = by - ay;
      const t = Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)));
      return (x - ax - t * dx) ** 2 + (y - ay - t * dy) ** 2 <= 7 ** 2;
    });
  }

  function arctisRegion(art, vendor, photo, zone) {
    const { width, height } = art.viewBox.baseVal;
    if (photo && zone === 0) {
      return (x, y) => vendor ? nearRim(ggRim, x * width + 74, y * height + 161)
        : nearRim(sideRim, x * width - 27, y * height + 226);
    }
    if (photo) return (x, y) => {
      const dx = x * width - 437, dy = y * height - 155;
      const cos = Math.cos(65 * Math.PI / 180), sin = Math.sin(65 * Math.PI / 180);
      return nearRim(rightRim, 456 + (cos * dx + sin * dy) / .94, 435 + (-sin * dx + cos * dy) / .94);
    };
    return (x, y) => Math.abs(Math.hypot((x * width - (zone === 0 ? 108 : 372)) / 72, (y * height - 285) / 94) - 1) < .10;
  }

  function trimSteps(frame, art) {
    const { width, height } = art.viewBox.baseVal;
    const luminance = (x, y) => {
      const p = 4 * (Math.round((y - 161) * frame.height / height) * frame.width + Math.round((x - 74) * frame.width / width));
      return .2126 * frame.pixels[p] + .7152 * frame.pixels[p + 1] + .0722 * frame.pixels[p + 2];
    };
    let steps = 0;
    // Sample the unlit plastic 3 source pixels outside the upper rim, away from
    // the real outer chassis edge. Count abrupt changes along the trim, not RGB spill.
    for (let i = 6; i <= 10; i++) {
      const [x, y] = ggRim[i];
      const [nextX, nextY] = ggRim[i + 1];
      const length = Math.hypot(nextX - x, nextY - y);
      const dx = (nextX - x) / length, dy = (nextY - y) / length;
      const at = j => luminance(x + dx * j + dy * 3, y + dy * j - dx * 3);
      for (let j = 4; j < length - 2; j++) {
        if (Math.abs(at(j) - 2 * at(j - 1) + at(j - 2)) > 9) steps++;
      }
    }
    return steps;
  }

  function checkArctisSwatches(device, colors) {
    for (const [label, channel] of device.zones) {
      const button = detail.querySelector(`[data-pick-zone="${label}"]`);
      const swatch = button.querySelector(`[data-cup-swatch="${channel}"]`);
      const expected = colors[channel];
      check(swatch?.dataset.color === expected && button.title.endsWith(expected === "000000" ? "off" : "#" + expected),
        `The ${label} swatch did not show its independent preview color ${expected}`);
    }
  }

  async function verifyArctis(device) {
    const sources = [{ label: "two SteelSeries product photos", hues: ["blue"], width: 580, photo: true, vendor: null },
      { label: "bundled drawing", width: 480, photo: false, vendor: null }];
    if (device.art) {
      sources.unshift(...[580, 354].map(width => ({ label: `SteelSeries GG left and official right at ${width}px`, hues: ["orange", "blue"],
        width, photo: true, vendor: device.art })));
    }
    for (const { label, hues = [], width, photo, vendor } of sources) {
      const art = await select(device.name, photo, vendor);
      noGlow(art, label);
      if (photo) {
        const shots = [...art.querySelectorAll("image.shot")];
        check(shots.length === 2 && shots.every(shot => shot.getAttribute("href")?.startsWith("data:image/"))
          && shots[0].getAttribute("href") !== shots[1].getAttribute("href"),
          `${label} must use independently loaded photos of both cups`);
      }
      await setFrame(device.name, ["000000", "000000"]);
      checkArctisSwatches(device, ["000000", "000000"]);
      const off = await render(art, width);
      for (const hue of hues) {
        const bakedOff = bakedLightPixels(off, hue);
        check(bakedOff <= 5, `${label} retains ${bakedOff} baked-in ${hue} lighting pixels while off`);
      }
      if (vendor && width === 580) {
        const steps = trimSteps(off, art);
        check(steps <= 22, `${label} leaves ${steps} harsh pixel steps in the unlit trim beside the diffuser`);
      }
      for (const i of [0, 1]) {
        const zone = device.zones[i][0];
        const colors = i === 0 ? ["00FF00", "000000"] : ["000000", "00FF00"];
        await setFrame(device.name, colors);
        checkArctisSwatches(device, colors);
        const lit = await render(art, width);
        for (const hue of hues) {
          const baked = bakedLightPixels(lit, hue);
          check(baked <= 5, `${label} retains ${baked} baked-in ${hue} lighting pixels with ${zone} selected`);
        }
        const changed = diff(off, lit, arctisRegion(art, vendor, photo, i));
        check(changed.changed > 30 && changed.outside <= 4,
          `${label} should illuminate only ${zone}, got ${JSON.stringify(changed)}`);
        const dimColors = i === 0 ? ["005A00", "000000"] : ["000000", "005A00"];
        await setFrame(device.name, dimColors);
        const dim = diff(off, await render(art, width), arctisRegion(art, vendor, photo, i));
        check(dim.changed > 20 && dim.outside <= 4 && dim.energy < changed.energy * .85,
          `${label} should dim only ${zone}, got ${JSON.stringify(dim)}`);
        if (photo) {
          const hit = art.querySelector(`[data-i="${i}"] .hit`);
          check(hit && getComputedStyle(hit).pointerEvents === "stroke", `${label} has no clickable diffuser for ${zone}`);
          hit.dispatchEvent(new PointerEvent("pointerdown", { bubbles: true }));
          check(pick.mode === "leds" && pick.leds.length === 1 && pick.leds[0] === i,
            `${label} selected the wrong LED when clicking ${zone}`);
          dispatchEvent(new PointerEvent("pointerup"));
        }
      }
      await setFrame(device.name, ["8056AA", "44CE9F"]);
      checkArctisSwatches(device, ["8056AA", "44CE9F"]);
      await setFrame(device.name, ["000000", "000000"]);
      check(diff(off, await render(art, width)).changed === 0, `${label} did not return to its off state`);
    }
    return sources.map(source => source.label).join(", ");
  }

  // Photo landmarks on the curved chassis seam. The floor reflection starts below it
  // and the plastic above it is unlit. Eight source pixels allow for tracing and raster AA.
  const seam = [[106, 712], [111, 723], [125, 742], [155, 762], [185, 776], [230, 790], [295, 800],
    [365, 805], [440, 801], [495, 792], [535, 782], [575, 766], [605, 748], [625, 727], [632, 711]];
  function inDiffuser(x, y) {
    x *= 747; y *= 923;
    if (x < 101 || x > 635) return false;
    const index = seam.findIndex(([sx]) => sx >= x);
    const end = index === -1 ? seam.length - 1 : Math.max(1, index);
    const [left, right] = [seam[end - 1], seam[end]];
    const expectedY = left[1] + (right[1] - left[1]) * (x - left[0]) / (right[0] - left[0]);
    return Math.abs(y - expectedY) <= 8;
  }
  function inDrawingDiffuser(x, y) {
    x *= 460; y *= 400;
    if (x < 83 || x > 377) return false;
    const expectedY = 312 + 34 * Math.sqrt(Math.max(0, 1 - ((x - 230) / 146) ** 2));
    return Math.abs(y - expectedY) <= 7;
  }

  function checkBungeeControls(art) {
    for (let i = 0; i < 8; i++) {
      const control = art.querySelector(`[data-i="${i}"] .hit, [data-i="${i}"] .dot`);
      check(control, `Bungee LED ${i} has no control`);
      control.scrollIntoView({ block: "center", inline: "center" });
      const { left, right, top, bottom } = control.getBoundingClientRect();
      let target;
      for (let y = top + .5; y < bottom && !target; y += 1) {
        for (let x = left + .5; x < right && !target; x += 1) {
          const candidate = document.elementFromPoint(x, y);
          if (candidate?.closest("[data-i]") === control.parentElement) target = candidate;
        }
      }
      check(target, `Bungee LED ${i} cannot be selected at its on-screen position`);
      target.dispatchEvent(new PointerEvent("pointerdown", { bubbles: true }));
      window.dispatchEvent(new PointerEvent("pointerup"));
      const selected = [...art.querySelectorAll("[data-i].sel")].map(el => +el.dataset.i);
      check(selected.length === 1 && selected[0] === i, `Bungee LED ${i} selected ${selected}`);
    }
    for (const [label, first] of [["Left side", 0], ["Right side", 4]]) {
      detail.querySelector(`[data-pick-zone="${label}"]`).click();
      const selected = [...art.querySelectorAll("[data-i].sel")].map(el => +el.dataset.i);
      check(selected.length === 4 && selected.every((id, i) => id === first + i), `${label} selected ${selected}`);
    }
  }

  const colors = ["FF0000", "00FF00", "0000FF", "FFFFFF", "9C72CF"];
  for (const device of devices) {
    const { name, leds } = device;
    if (name === arctis) {
      result[name] = await verifyArctis(device);
      continue;
    }
    let art = await select(name);
    noGlow(art || detail, name);
    if (name === keyboard) {
      await setFrame(name, ["FF0000", "000000", "000000", "000000"]);
      const first = detail.querySelector('.key[data-i="0"]');
      check(first?.textContent === "A" && first.style.getPropertyValue("--leg") === "rgb(255,0,0)",
        "The first LED did not illuminate its assigned physical A key");
      const escape = detail.querySelector('.key[data-i="1"]');
      check(escape?.textContent === "Esc" && escape.style.getPropertyValue("--leg") === "rgb(168,165,180)",
        "Lighting A also changed Esc or Esc has an incorrect mapping");
      check(detail.querySelector('.key[data-i="2"]')?.textContent === "Ctrl", "Left Ctrl maps to the wrong LED");
      result[name] = "key mapping and independent frame colors";
      continue;
    }
    check(art, `No art for ${name}`);
    const indices = Array.from(art.querySelectorAll("[data-i], [data-vled]"), el => +(el.dataset.i ?? el.dataset.vled));
    check(new Set(indices).size === leds, `${name} does not map all ${leds} LEDs`);
    const values = (color, include = () => true) => Array.from({ length: leds }, (_, i) => include(i) ? color : "000000");
    const widths = name === bungee ? [373, 747] : [400];
    const sizes = widths.map(width => ({ width, photos: true }));
    if (name === bungee) sizes.push({ width: 460, photos: false });
    for (const { width, photos } of sizes) {
      if (!photos) art = await select(name, false);
      await setFrame(name, values("000000"));
      const off = await render(art, width);
      const region = name === bungee ? (photos ? inDiffuser : inDrawingDiffuser) : null;
      for (const color of colors) {
        await setFrame(name, values(color));
        const full = diff(off, await render(art, width), region);
        check(full.changed > 10, `${name} failed to render ${color}`);
        check(full.outside === 0, `${name} spilled ${color} onto ${full.outside} pixels outside the diffuser at width ${width}`);
      }
      if (name === bungee && photos) {
        for (let y = Math.ceil(off.height * 815 / 923); y < off.height - 25; y++) {
          for (let x = Math.floor(width * 103 / 747); x <= Math.ceil(width * 636 / 747); x++) {
            const p = (y * width + x) * 4;
            const [r, g, b] = off.pixels.subarray(p, p + 3);
            check(Math.max(r, g, b) - Math.min(r, g, b) <= 14, `Bungee off frame retains colored desk spill at ${x}, ${y}`);
          }
        }
      }
      await setFrame(name, values("FF0000"));
      const fullRed = diff(off, await render(art, width), region);
      await setFrame(name, values("260000"));
      const dimRed = diff(off, await render(art, width), region);
      check(dimRed.energy > 0 && dimRed.energy < fullRed.energy * .5 && dimRed.outside === 0,
        `${name} did not reduce low-brightness red or it spilled`);
      await setFrame(name, values("00FF00", i => name === bungee ? i === 0 : i < leds / 2));
      const partial = diff(off, await render(art, width), region);
      check(partial.changed > 0 && partial.changed < fullRed.changed * .8 && partial.outside === 0,
        `${name} did not isolate the selected LED or zone`);
      if (name === g733) {
        const greenTop = await render(art, width);
        await setFrame(name, values("00FF00", i => i === 1));
        const greenBottom = await render(art, width);
        const keep = (isTop, left) => (x, y) => (x < 0.4) === left
          && (y * 819 < (left ? 541 : 610)) === isTop;
        for (const [isTop, frame] of [[true, greenTop], [false, greenBottom]]) {
          for (const left of [true, false]) {
            const otherPixels = diff(off, frame, keep(isTop, left));
            check(otherPixels.changed - otherPixels.outside > 15,
              `G733 ${isTop ? "top" : "bottom"} zone did not illuminate the ${left ? "left" : "right"} cup`);
          }
          const opposite = diff(off, frame, (x, y) => keep(isTop, x < .4)(x, y));
          check(opposite.outside <= 4, "G733 upper and lower zones are not independent");
        }
      }
      if (name === bungee) {
        await setFrame(name, values("FF0000", i => i >= 2 && i <= 5));
        check(diff(off, await render(art, width), null).changed === 0, "Bungee rear lights bleed through the base");
        checkBungeeControls(art);
      }
      await setFrame(name, values("000000"));
      check(diff(off, await render(art, width), null).changed === 0, `${name} did not return to its original off frame`);
    }
    result[name] = `${leds} mapped LEDs, full/dim/off frames, per-LED or zone isolation, widths ${sizes.map(s => s.width).join(", ")}`;
  }
  return result;
}

async function verifyScreen() {
  document.querySelector('nav [data-page="screen"]').click();
  const select = document.querySelector("#modeSelect");
  select.focus();
  for (const id of ["clock", "stats"]) {
    select.value = id;
    select.dispatchEvent(new Event("change", { bubbles: true }));
    if (select.value !== id) throw new Error(`Focused menu showed "${select.value}" immediately after selecting "${id}"`);
  }
  let events = [];
  for (let attempt = 0; attempt < 40; attempt++) {
    events = await (await fetch("/api/test-screen-events")).json();
    if (events.filter(event => event.startsWith("end:")).length === 2) break;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  const { screen } = await (await fetch("/api/state")).json();
  if (events.join(",") !== "start:clock,end:clock,start:stats,end:stats" || screen.design !== "stats") {
    throw new Error(`Switching modes applied stale state. Events: ${events}. Applied: ${screen.design}`);
  }
  if (select.value !== "stats") throw new Error("Confirmed selection did not stay in the menu");
  const zoom = document.querySelector('[data-frame="zoom"]');
  if (!zoom) throw new Error("Picture framing controls are missing");
  zoom.value = 160;
  zoom.dispatchEvent(new Event("input", { bubbles: true }));
  if (document.querySelector(".frame-preview img").style.transform !== "scale(1.6)") throw new Error("Framing preview did not zoom");
  const confirmed = () => fetch("/api/state").then(r => r.json()).then(s => s.designs.find(x => x.id === "stats").opts);
  if ((await confirmed()).zoom) throw new Error("Dragging the preview restarted the physical display");
  document.querySelector('[data-framing="apply"]').click();
  for (let attempt = 0; attempt < 20 && (await confirmed()).zoom !== "160"; attempt++) await new Promise(r => setTimeout(r, 35));
  if ((await confirmed()).zoom !== "160") throw new Error("Framing did not save");
  return { "Kraken screen": "focused selection, ordered requests, zoom preview and explicit framing apply passed" };
}

async function verifyEffects({ ring, keyboard, mic }) {
  const check = (value, message) => { if (!value) throw new Error(message); };
  const query = selector => document.querySelector(selector);
  const menu = name => query(`#ctlCard select[data-fx-menu="${name}"]`);
  const choose = name => query(`.dev[data-dev="${CSS.escape(name)}"]`).click();
  const option = (which, value) => [...menu(which).options].find(item => item.value === value);
  const detail = () => query("#ctlCard details.effect-compatibility");
  const select = (which, value) => {
    const el = menu(which);
    el.value = value;
    check(el.value === value, `Missing ${which} effect ${value}`);
    el.dispatchEvent(new Event("change", { bubbles: true }));
  };
  async function waitForUpdates(count) {
    let actual;
    for (let i = 0; i < 40; i++) {
      actual = await (await fetch("/api/test-tune-events")).json();
      if (actual.length >= count) return actual;
      await new Promise(resolve => setTimeout(resolve, 25));
    }
    throw new Error(`Expected ${count} application requests, received ${JSON.stringify(actual)}`);
  }

  query('nav [data-page="devices"]').click();
  choose(ring);
  check(menu("device").closest("label").textContent.includes("Device effects · NZXT CAM"), "Missing Kraken device section");
  check(!detail().open && detail().querySelector("summary").textContent === "Other effects", "Other effects should initially collapse");
  check(option("device", "native:Rainbow wave")?.textContent === "Rainbow wave", "Native Kraken mode should be first section");
  check(!option("other", "native:Rainbow wave"), "Native Kraken mode appears in the compatibility section");
  select("device", "native:Rainbow wave");
  await waitForUpdates(1);
  detail().querySelector("summary").click();
  check(detail().open, "Other effects could not be expanded");
  select("other", "Breathing");
  await waitForUpdates(2);
  check(menu("device").selectedIndex === -1, "Choosing compatibility did not clear device selection");

  choose(keyboard);
  check(!detail().open, "Keyboard should not inherit the Kraken's expanded compatibility menu");
  check(option("device", "native:Fixed")?.textContent === "Fixed · software", "Keyboard software alias lost its source label");
  check(!/own chip|runs on the device/i.test(query("#ctlCard").textContent), "Keyboard software alias is advertised as firmware");
  select("device", "native:Fixed");
  await waitForUpdates(3);

  choose(mic);
  check(!detail().open, "Microphone compatibility options should initially collapse");
  check(option("device", "HyperX NGENUITY: Breathing")?.textContent === "Breathing · software",
    "HyperX software effect should appear under device effects");
  check(option("other", "Rainbow wave")?.textContent === "Rainbow wave · as Spectrum cycle",
    "The two-LED microphone should disclose the fallback for a spatial effect");
  check(option("other", "Visor")?.textContent === "Visor", "Visor should keep its sweep on a two-light device");
  select("device", "HyperX NGENUITY: Breathing");
  const requests = await waitForUpdates(4);
  check(JSON.stringify(requests) === JSON.stringify([
    { name: ring, effect: "native:Rainbow wave" }, { name: ring, effect: "Breathing" },
    { name: keyboard, effect: "native:Fixed" }, { name: mic, effect: "HyperX NGENUITY: Breathing" },
  ]), `Unexpected device-specific payloads: ${JSON.stringify(requests)}`);

  choose(ring);
  check(detail().open && menu("other").value === "Breathing",
    "Returning to Kraken did not retain its compatibility selection");
  choose(keyboard);
  check(query("[data-stars]").hidden, "Star count appeared before Starlight was selected");
  select("device", "native:Starlight");
  const stars = query('[data-k="stars"]');
  check(!query("[data-stars]").hidden && stars.max === "3", "Star count does not match the keyboard");
  stars.value = 2;
  stars.dispatchEvent(new Event("input", { bubbles: true }));
  check((await waitForUpdates(6)).at(-1).stars === 2, "Starlight count did not reach the backend");
  return { "Device effects": "effect sections, compatibility, and G715 Starlight count passed" };
}

async function verifyRemote(surface) {
  const $ = selector => document.querySelector(selector);
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const check = (ok, message) => { if (!ok) throw new Error(message); };
  const saved = async () => (await (await fetch("/api/state")).json()).settings;
  const changes = async () => await (await fetch("/api/test-shell-events")).json();
  const move = (id, value) => {
    $(id).value = value;
    $(id).dispatchEvent(new Event("input", { bubbles: true }));
  };
  const waitFor = async (fn, message) => {
    for (let i = 0; i < 60; i++) {
      const value = await fn();
      if (value) return value;
      await wait(25);
    }
    throw new Error(message);
  };

  if (surface === "phone") {
    check(!$("#pairView").hidden && $("#mainView").hidden, "Phone control must require pairing");
    check((await fetch("/api/quick")).status === 401, "Unauthenticated fixture request was accepted");
    $("#code").value = "999999";
    $("#pairBtn").click();
    await waitFor(() => $("#pairErr").textContent.includes("Invalid fixture code"), "Phone failed to show invalid-code reply");
    $("#code").value = "123456";
    $("#pairBtn").click();
    await waitFor(() => !$("#mainView").hidden, "Phone did not show controls after pairing");
    check($("#pairView").hidden && $("#screenCard").hidden === false, "Phone showed incorrect pairing or LCD controls");
  }
  await waitFor(() => $("#fx .chip"), `${surface} controls did not load`);
  $("#power").click();
  await waitFor(async () => !(await saved()).power, "Power toggle did not apply");
  $("#nextScreen").click();
  if (surface === "phone") $("#prevScreen").click();
  await waitFor(async () => (await changes()).some(({ body }) => body.do === "next-screen"), "Next LCD mode was not requested");

  move("#brightness", 37);
  $("#fx [data-fx='Candle']").click();
  await waitFor(async () => (await saved()).effect === "Candle", "Effect selection was not applied");
  await wait(130);
  check((await saved()).brightness === 37, `${surface} discarded a pending 37% brightness edit when an effect was clicked`);

  move("#brightness", 42);
  await waitFor(async () => (await changes()).some(({ body }) => body.brightness === 42), "Slow brightness request did not reach fixture");
  move("#brightness", 58);
  await waitFor(async () => (await changes()).some(({ body }) => body.brightness === 58), "Updated brightness request did not reach fixture");
  await wait(270);
  check((await saved()).brightness === 58, `${surface} let an older slow response overwrite the newest brightness`);

  if (surface === "phone") {
    await fetch("/test-state", { method: "POST", body: JSON.stringify({ revoke: true }) });
    await refresh();
    check(!$("#pairView").hidden && $("#mainView").hidden, "Revoking the phone token did not return to pairing");
  }
  return { [surface]: "power, effects, brightness queueing, and LCD action passed" };
}

async function verifyDesktop(scope) {
  const $ = selector => document.querySelector(selector);
  const check = (ok, message) => { if (!ok) throw new Error(message); };
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const events = async () => await (await fetch("/api/test-shell-events")).json();
  const remoteState = settings => fetch("/test-state", { method: "POST", body: JSON.stringify({ settings }) });
  const page = name => $(`nav [data-page="${name}"]`).click();
  if (scope === "settings") {
    page("settings");
    check($("#aboutVersion").textContent === "vfixture", "Settings version is missing");
    $("[data-bg='prism']").click();
    const theme = $("#bgVisibility"); theme.value = 84;
    theme.dispatchEvent(new Event("input", { bubbles: true }));
    check(localStorage.getItem("mochi.bg") === "prism" && localStorage.getItem("mochi.bgVisibility") === "84",
      "The new live theme or its visibility did not persist");
    $("#setStartup").click();
    $("#setTray").click();
    $("#phoneNewCode").click();
    $("#scanBtn").click();
    await wait(150);
    check($("#scanBtn").disabled === false, "Hardware scan button was left disabled");
    check($("#phoneCode").textContent.trim().replace(/\s/g, "") === "123456", "Pairing code is missing from Settings");
    const seen = await events();
    check(seen.some(({ request, body }) => request === "/api/app" && body.startup === false), "Startup toggle did not submit");
    check(seen.some(({ request, body }) => request === "/api/settings" && body.tray === false), "Tray toggle did not submit");
    check(seen.some(({ request }) => request === "/api/scan"), "Device scan button did not submit");
    return { settings: "startup, tray, pairing code and scan controls passed" };
  }
  if (scope === "cooling") {
    page("cooling");
    check($("#spinners [data-fan='pump'] .rpm").textContent === "1790 rpm", "Pump RPM did not show its reported value");
    check($("#spinners [data-fan='board'] .rpm").textContent === "0 rpm", "Stopped fan did not show 0 RPM");
    check($("#spinners [data-fan='board'] .rot").style.animationPlayState === "paused", "Stopped fan still animates");
    check($("#spinners [data-fan='board'] .pbar").hidden, "UI invented a percent reading for a tachometer-only fan");
    check($("#spinners [data-fan='gpu'] .rpm").textContent === "45%", "GPU fan reports its own units");
    $("#pumpPresets [data-v='Performance']").click();
    await wait(100);
    check((await events()).some(({ body }) => body.pump === "Performance"), "Pump preset did not reach its endpoint");
    $("#fanPresets [data-v='Silent']").click();
    await wait(100);
    check($("#fanPresets button.active")?.dataset.v === "Balanced", "Rejected fan preset remained selected after refresh");
    await remoteState({ cooling: "Quiet" });
    await refresh();
    check($("#pumpPresets button.active")?.dataset.v === "Quiet", "Cooling UI ignored a confirmed external preset change");
    return { cooling: "telemetry units, preset requests, refusal handling and external refresh passed" };
  }
  await remoteState({ effect: "Breathing", color: "#42CFA5", brightness: 54, case_brightness: 23, speed: 1.75 });
  await refresh();
  check($("#colorHex").value === "#42CFA5" && $("#brightness").value === "54"
    && $("#caseBright").value === "23" && $("#speed").value === "1.75"
    && $("#effects .effect.active")?.dataset.fx === "Breathing",
    "Desktop Lighting kept stale settings after another control surface changed them");
  await remoteState({ color: "#ED9A6D", brightness: 26 });
  $("#effects .effect[data-fx='Solid']").click();
  $("#speed").value = "2";
  $("#speed").dispatchEvent(new Event("input", { bubbles: true }));
  await wait(100);
  const sent = (await events()).filter(({ request }) => request === "/api/lighting");
  check(sent.length === 1 && sent[0].body.effect === "Solid" && sent[0].body.speed === 2,
    "Desktop did not retain both the effect and speed edits");
  check(!("color" in sent[0].body) && !("brightness" in sent[0].body),
    "Desktop sent stale values for lighting controls that had not been touched");
  await refresh();
  check($("#colorHex").value === "#ED9A6D" && $("#brightness").value === "26",
    "Desktop edits overwrote unrelated remote settings");
  return { desktop: "external refresh and ordered, field-specific lighting changes passed" };
}

async function verifyDiagnostics(arctis) {
  const $ = selector => document.querySelector(selector);
  const check = (ok, message) => { if (!ok) throw new Error(message); };
  const events = async () => await (await fetch("/api/test-shell-events")).json();
  const reads = async () => await (await fetch("/api/test-diagnostic-reads")).json();
  const flag = data => fetch("/test-state", { method: "POST", body: JSON.stringify(data) });
  const waitFor = async (predicate, message) => {
    for (let step = 0; step < 90; step++) {
      if (predicate()) return;
      await new Promise(resolve => setTimeout(resolve, 40));
    }
    throw new Error(message);
  };
  const available = () => $("#diagRun").getAttribute("aria-disabled") === "false";
  const recover = () => $("#diagDevices [data-recover]");
  const diagnostics = $('nav [data-page="diagnostics"]');
  check(await reads() === 0, "Diagnostics polled before opening the page");
  diagnostics.click();
  await waitFor(available, "Diagnostics did not load when opened");
  check($("#diagServiceStatus").textContent === "Running" && !$("#diagOverall").hidden,
    "Service availability and overall attention must be shown independently");
  check($("#diagChecked").textContent === "Checks have not run yet.", "Diagnostics invented a last-checked time");
  check($("#diagDevices [data-status='paused']").textContent === "Paused", "A sleeping device was shown as failed");
  check($("#diagDevices [data-status='awaiting_transport']")?.textContent === "Waiting for device", "Missing transport was hidden");
  check($("#diagDevices [data-status='ready']").textContent === "Responding", "Command success was presented as optical verification");
  check($("#diagDevices time")?.dateTime === "2023-11-14T22:13:20.000Z", "The displayed last success changed or lost its time");
  check(recover()?.dataset.recover === arctis && $("#diagDevices").querySelectorAll("[data-recover]").length === 1,
    "Recovery appeared for a device without that backend action");
  check($("#diagChecks").textContent.includes("Lighting renderer"), "App checks were not listed");
  check($("#diagInventory").textContent.includes("USB Display <fixture>") && !$("#diagInventory fixture"),
    "An inventory label was lost or treated as DOM markup");
  check($("#diagInventory [data-status='detected']")?.textContent === "Detected", "Detected-only hardware was presented as managed");
  check($("#diagSources").textContent.includes("Windows · Partial") && $("#diagSources").textContent.includes("Home network · Not checked"),
    "Partial and skipped inventory sources were not distinguished");
  check($("#diagActivity").textContent.includes("Monitoring started"), "Recent diagnostic activity is missing");

  $("#diagRun").click();
  $("#diagDiscover").click();
  await waitFor(() => !available() && $("#diagFeedback").textContent.includes("Running app checks"), "Check did not block concurrent actions");
  await waitFor(() => !!$("#diagChecked time") && available(), "Finished checks did not appear through polling");
  $("#diagDiscover").click();
  await waitFor(() => !!$("#diagScan time") && available(), "Discovery did not publish the new scan time");

  await flag({ diagnosticRefuse: true });
  recover().focus();
  recover().click();
  await waitFor(() => $("#diagFeedback").textContent.includes("refused by the fixture") && available(),
    "A rejected recovery did not report the error or allow another request");
  check(document.activeElement === recover() && $("#diagFeedback").dataset.error === "true",
    "Recovery feedback did not preserve keyboard focus or mark the error");
  await flag({ diagnosticRefuse: false });
  recover().click();
  await waitFor(() => !!$("#diagDevices [data-status='retrying']"), "Recovery did not show its in-progress state");
  await waitFor(() => !recover() && available(), "The accepted recovery result did not update the device action");
  check($("#diagActivity [data-status='sent']")?.textContent === "Command sent", "Recovery did not report command delivery");
  check(document.activeElement === $("#diagRun"), "Removing a recovery action stranded the keyboard focus");
  const actions = (await events()).map(({ request, body }) => [request, body]);
  check(JSON.stringify(actions) === JSON.stringify([
    ["/api/diagnostics", { action: "check" }], ["/api/diagnostics", { action: "discover" }],
    ["/api/diagnostics", { action: "recover", device: arctis }],
    ["/api/diagnostics", { action: "recover", device: arctis }],
  ]), "Diagnostics submitted a duplicate action or attempted a separate hardware write");

  await flag({ diagnosticOffline: true });
  await pollDiagnostics();
  check($("#diagServiceStatus").textContent === "Unavailable" && !$("#diagDetails").hidden && !available()
    && $("#diagServiceMessage").textContent.includes("last available"), "An interrupted service did not show its previous results as stale");
  await flag({ diagnosticOffline: false });
  $('nav [data-page="settings"]').click();
  const previousReads = await reads();
  await pollDiagnostics();
  check(await reads() === previousReads, "Diagnostics continued polling while another page was active");
  diagnostics.click();
  await waitFor(available, "Diagnostics did not reconnect on return");
  return { diagnostics: "health, statuses, provenance, action requests, focus, recovery, polling and service loss passed" };
}

const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
async function main() {
  const edge = process.env.MOCHI_TEST_BROWSER || path.join(process.env["ProgramFiles(x86)"], "Microsoft/Edge/Application/msedge.exe");
  assert(fs.existsSync(edge), "Microsoft Edge unavailable. Set MOCHI_TEST_BROWSER to a Chromium executable.");
  const tmp = fs.realpathSync(os.tmpdir());
  const profile = fs.mkdtempSync(path.join(tmp, "mochi-art-test-"));
  server.listen(0, "127.0.0.1");
  await new Promise(resolve => server.once("listening", resolve));
  const pagePath = ["phone", "quick"].includes(filter) ? `/${filter}.html` : "/";
  const url = `http://127.0.0.1:${server.address().port}${pagePath}`;
  const child = spawn(edge, ["--headless", "--disable-background-networking", "--no-first-run",
    "--remote-debugging-port=0", "--user-data-dir=" + profile, url], { windowsHide: true, stdio: "ignore" });
  let ws;
  try {
    let page;
    for (let attempt = 0; attempt < 60 && !page; attempt++) {
      try {
        const port = fs.readFileSync(path.join(profile, "DevToolsActivePort"), "utf8").split("\n")[0].trim();
        const tabs = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
        page = tabs.find(tab => tab.type === "page" && tab.url === url);
      } catch { /* DevTools is still starting. */ }
      if (!page) await wait(100);
    }
    assert(page, "Chromium DevTools did not load the fixture tab");
    ws = new WebSocket(page.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
    let nextId = 0;
    const evaluate = (expression, timeoutMs) => new Promise((resolve, reject) => {
      const id = ++nextId;
      const timer = setTimeout(() => reject(new Error("Visual regression test timed out")), timeoutMs);
      ws.onmessage = event => {
        const msg = JSON.parse(event.data);
        if (msg.id !== id) return;
        clearTimeout(timer);
        resolve(msg);
      };
      ws.send(JSON.stringify({ id, method: "Runtime.evaluate", params: {
        expression, awaitPromise: true, returnByValue: true,
      } }));
    });
    let ready = false;
    for (let attempt = 0; attempt < 40 && !ready; attempt++) {
      const readyQuery = filter === "phone" ? 'typeof key === "function"'
        : filter === "quick" ? '!!document.querySelector("#fx .chip")' : '!!document.querySelector(".dev[data-dev]")';
      const response = await evaluate(readyQuery, 3000);
      ready = response.result?.result?.value === true;
      if (!ready) await wait(150);
    }
    assert(ready, "Mochi RGB did not render the fixture device list");
    const selected = filter ? devices.filter(d => d.name.toLowerCase().includes(filter)) : devices;
    assert(selected.length || ["screen", "effects", "phone", "quick", "settings", "cooling", "desktop-sync", "diagnostics"].includes(filter),
      `No device matches "${filter}"`);
    const args = JSON.stringify({ bungee, keyboard, g733, arctis, devices: selected });
    const expression = filter === "screen" ? `(${verifyScreen})()`
      : filter === "effects" ? `(${verifyEffects})(${JSON.stringify({ ring, keyboard, mic })})`
      : ["phone", "quick"].includes(filter) ? `(${verifyRemote})(${JSON.stringify(filter)})`
      : ["settings", "cooling", "desktop-sync"].includes(filter) ? `(${verifyDesktop})(${JSON.stringify(filter)})`
      : filter === "diagnostics" ? `(${verifyDiagnostics})(${JSON.stringify(arctis)})`
      : `(${verify})(${args})`;
    const result = await evaluate(expression, 90000);
    assert(!result.error, result.error?.message);
    const exception = result.result.exceptionDetails;
    assert(!exception, exception?.exception?.description || exception?.text || result.result.result.description);
    console.log(JSON.stringify(result.result.result.value, null, 2));
  } finally {
    if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify({ id: -1, method: "Browser.close" }));
    ws?.close();
    if (child.exitCode === null) await Promise.race([new Promise(resolve => child.once("exit", resolve)), wait(2000)]);
    if (child.exitCode === null) child.kill();
    server.closeAllConnections();
    server.close();
    if (path.dirname(fs.realpathSync(profile)) === tmp) {
      try { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 3, retryDelay: 150 }); } catch { /* Chromium released later. */ }
    }
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
