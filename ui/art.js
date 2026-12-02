// Device pictures for the Devices page: vector drawings traced from each product's real shape, every light in place.
// Lights are elements with data-i (LED index); zone areas have data-zone (zone name).
// A light is drawn only where that device really lights up: no glow, blur or halo, nothing coloured outside it.
(function () {
  const E = (v) => String(v).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  const led = (i, x, y, r = 7, cls = "L") => `<circle class="${cls}" data-i="${i}" cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${r}"/>`;
  // a continuous light ring split into its LEDs (one arc each), as the diffuser shows it
  const arcRing = (start, count, cx, cy, R, w, gap = 1.2) => Array.from({ length: count }, (_, k) => {
    const p = (a) => [cx + R * Math.cos(a * Math.PI / 180), cy + R * Math.sin(a * Math.PI / 180)];
    const [x0, y0] = p(-90 + k * 360 / count + gap / 2), [x1, y1] = p(-90 + (k + 1) * 360 / count - gap / 2);
    return `<path class="L big ring" data-i="${start + k}" d="M${x0.toFixed(1)} ${y0.toFixed(1)} A${R} ${R} 0 0 1 ${x1.toFixed(1)} ${y1.toFixed(1)}" fill="none" style="stroke-width:${w}px"/>`;
  }).join("");
  const svg = (w, h, body) => `<svg class="art" viewBox="0 0 ${w} ${h}" xmlns="http://www.w3.org/2000/svg">
    <defs><linearGradient id="metal" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#2a2d3a"/><stop offset="1" stop-color="#14161e"/></linearGradient>
    <linearGradient id="dark" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#1d1f29"/><stop offset="1" stop-color="#0d0e14"/></linearGradient>
    <linearGradient id="shroud" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#262830"/><stop offset=".5" stop-color="#16171d"/><stop offset="1" stop-color="#0e0f13"/></linearGradient>
    <linearGradient id="steel" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#4a4d57"/><stop offset=".5" stop-color="#6b6e78"/><stop offset="1" stop-color="#3a3c44"/></linearGradient>
    <linearGradient id="white" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#f4f3f7"/><stop offset="1" stop-color="#cfcdd8"/></linearGradient>
    <linearGradient id="gold" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#c9a54a"/><stop offset="1" stop-color="#7c6322"/></linearGradient></defs>${body}</svg>`;
  const zoneOf = (d, name) => d.zones.find((z) => z[0] === name);
  const label = (x, y, t, anchor = "middle") => `<text class="lbl" x="${x}" y="${y}" text-anchor="${anchor}">${E(t)}</text>`;
  const sub = (x, y, t, anchor = "middle") => `<text class="sub" x="${x}" y="${y}" text-anchor="${anchor}">${E(t)}</text>`;

  function fanBlades(cx, cy, r) {
    let p = "";
    for (let k = 0; k < 7; k++) {
      p += `<path d="M${cx} ${cy} q ${r * .35} ${-r * .55} ${r * .9} ${-r * .25} q ${-r * .3} ${r * .3} ${-r * .9} ${r * .25}z"
        transform="rotate(${k * 360 / 7} ${cx} ${cy})"/>`;
    }
    return `<g class="blades" style="transform-origin:${cx}px ${cy}px">${p}</g><circle cx="${cx}" cy="${cy}" r="${r * .22}" fill="#0b0c12" stroke="#2e3140"/>`;
  }

  const ART = {
    // NZXT Kraken: the light ring around the screen is one continuous diffuser, lit LED by LED
    kraken(d) {
      const z = d.zones[0];
      return svg(420, 420, `
        <circle cx="210" cy="210" r="196" fill="url(#metal)" stroke="#33374a" stroke-width="2"/>
        <circle class="Z" data-zone="${E(z[0])}" cx="210" cy="210" r="168" fill="none" stroke-width="34"/>
        ${arcRing(z[1], z[2], 210, 210, 168, 16)}
        <clipPath id="lcdclip"><circle cx="210" cy="210" r="138"/></clipPath>
        <circle cx="210" cy="210" r="140" fill="#000"/>
        <image class="lcdimg" href="" x="70" y="70" width="280" height="280" clip-path="url(#lcdclip)" preserveAspectRatio="xMidYMid slice"/>
        ${label(210, 410, "Light ring · " + z[2] + " LEDs")}`);
    },
    // NZXT fans: a clear frame, visible blades and a continuous light ring (one arc per LED).
    // "Core" fans light the hub, the others light the ring around the blades.
    fans(d) {
      const cols = 3, W = 220, H = 250;
      const rows = Math.ceil(d.zones.length / cols);
      const arc = (i, cx, cy, R, a0, a1, w) => {
        const p = (a) => [cx + R * Math.cos(a * Math.PI / 180), cy + R * Math.sin(a * Math.PI / 180)];
        const [x0, y0] = p(a0), [x1, y1] = p(a1);
        return `<path class="L big ring" data-i="${i}" d="M${x0.toFixed(1)} ${y0.toFixed(1)} A${R} ${R} 0 0 1 ${x1.toFixed(1)} ${y1.toFixed(1)}" fill="none" style="stroke-width:${w}px" stroke-linecap="round"/>`;
      };
      return svg(cols * W, rows * H, `<defs><linearGradient id="fanframe" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#3a3f52"/><stop offset=".5" stop-color="#262a38"/><stop offset="1" stop-color="#1b1e29"/></linearGradient>
          <radialGradient id="fanhole"><stop offset=".55" stop-color="#05060a"/><stop offset="1" stop-color="#11131b"/></radialGradient></defs>` +
        d.zones.map(([name, s, c], k) => {
          const x = (k % cols) * W + W / 2, y = Math.floor(k / cols) * H + 108;
          const core = /core/i.test(name), R = core ? 30 : 80, gap = c > 1 ? Math.min(4, 120 / c) : 0;
          let lights = "";
          for (let j = 0; j < c; j++) { const a0 = -90 + j * 360 / c + gap / 2, a1 = -90 + (j + 1) * 360 / c - gap / 2; lights += arc(s + j, x, y, R, a0, a1, core ? 12 : 11); }
          return `<rect x="${x - 98}" y="${y - 98}" width="196" height="196" rx="26" fill="url(#fanframe)" stroke="#50566e" stroke-width="2"/>
            ${[[-76, -76], [76, -76], [-76, 76], [76, 76]].map(([a, b]) => `<circle cx="${x + a}" cy="${y + b}" r="7" fill="#11131a" stroke="#565c74" stroke-width="1.5"/>`).join("")}
            <circle cx="${x}" cy="${y}" r="88" fill="url(#fanhole)" stroke="#454b62" stroke-width="2"/>
            ${core ? "" : lights}
            ${fanBlades(x, y, 70)}
            <circle cx="${x}" cy="${y}" r="${core ? 38 : 17}" fill="#161821" stroke="#4a5068" stroke-width="2"/>
            ${core ? lights : ""}
            <circle class="Z" data-zone="${E(name)}" cx="${x}" cy="${y}" r="92" fill="none" stroke-width="14"/>
            ${label(x, y + 124, name.split(" · ")[0])}<text class="sub" x="${x}" y="${y + 141}" text-anchor="middle">${E(name.split(" · ")[1] || "")}</text>`;
        }).join(""));
    },

    // Corsair Vengeance RGB DDR5 (CMH): angular dark heat spreader, full-length light bar on top.
    memory(d) {
      const H = 200;
      return svg(620, d.zones.length * H + 10, d.zones.map(([name, s, c], k) => {
        const y = 20 + k * H, x0 = 40, x1 = 580, w = x1 - x0;
        let leds = "";
        const seg = w / Math.max(1, c);
        for (let j = 0; j < c; j++) leds += `<rect class="L big2" data-i="${s + j}" x="${(x0 + 6 + j * seg).toFixed(1)}" y="${y + 4}" width="${(seg - 4).toFixed(1)}" height="26" rx="6"/>`;
        return `<rect x="${x0 - 4}" y="${y}" width="${w + 8}" height="34" rx="10" fill="#e9e8ee" opacity=".16"/>
          ${leds}
          <rect class="Z" data-zone="${E(name)}" x="${x0 - 6}" y="${y - 2}" width="${w + 12}" height="38" rx="12" fill="none"/>
          <path d="M${x0} ${y + 34} H${x1} V${y + 118} L${x1 - 22} ${y + 132} H${x0 + 230} L${x0 + 205} ${y + 112} H${x0} Z" fill="url(#shroud)" stroke="#3a3e50" stroke-width="1.5"/>
          <path d="M${x0 + 300} ${y + 34} L${x0 + 360} ${y + 118} H${x1}" fill="none" stroke="#2f3240" stroke-width="2"/>
          <path d="M${x0} ${y + 70} H${x0 + 260} L${x0 + 285} ${y + 92}" fill="none" stroke="#2f3240" stroke-width="2"/>
          <text class="brand" x="${x0 + 22}" y="${y + 60}">VENGEANCE</text>
          <g transform="translate(${x1 - 70} ${y + 64})" fill="#5d6274"><path d="M0 18 C 8 4, 22 -2, 36 0 C 24 4, 14 10, 8 20 Z"/><path d="M6 24 C 16 12, 30 8, 42 10 C 30 14, 20 20, 14 28 Z"/></g>
          <rect x="${x0 + 10}" y="${y + 112}" width="${w - 20}" height="34" fill="#0f5b34"/>
          ${Array.from({ length: 52 }, (_, j) => `<rect x="${x0 + 16 + j * 10}" y="${y + 132}" width="6" height="14" fill="url(#gold)"/>`).join("")}
          <rect x="${x0 + 262}" y="${y + 132}" width="10" height="16" fill="#101219"/>
          ${label(x0, y + 172, name, "start")}${sub(x1, y + 172, "Corsair Vengeance RGB DDR5", "end")}`;
      }).join(""));
    },

    // ASUS TUF GAMING Z790-PLUS WIFI: grey I/O shroud, VRM heatsinks, TUF chipset plate; Aura edge lighting on the right edge.
    motherboard(d) {
      const board = zoneOf(d, "Motherboard"), heads = d.zones.filter((z) => z[0] !== "Motherboard");
      let s = `<rect x="20" y="20" width="440" height="500" rx="10" fill="#16171c" stroke="#2c3040"/>
        <path d="M30 30 h78 v250 l-14 14 h-50 l-14 -14 z" fill="url(#steel)" stroke="#55596b"/>
        <text x="72" y="160" transform="rotate(-90 72 160)" text-anchor="middle" fill="#1b1c22" font-weight="800" font-size="22" font-family="Segoe UI" letter-spacing="2">TUF GAMING</text>
        <path d="M118 30 h190 v52 h-140 v175 h-50 z" fill="#1f2027" stroke="#33374a"/>
        ${Array.from({ length: 8 }, (_, k) => `<line x1="${132 + k * 22}" y1="36" x2="${132 + k * 22}" y2="76" stroke="#2c2e37" stroke-width="6"/>`).join("")}
        ${Array.from({ length: 7 }, (_, k) => `<line x1="124" y1="${96 + k * 22}" x2="162" y2="${96 + k * 22}" stroke="#2c2e37" stroke-width="6"/>`).join("")}
        <rect x="190" y="100" width="110" height="120" rx="6" fill="#2b2d35" stroke="#55596b"/>
        <rect x="205" y="115" width="80" height="90" rx="4" fill="url(#steel)"/><rect x="222" y="132" width="46" height="56" fill="#9aa0ad" opacity=".55"/>
        ${[0, 1, 2, 3].map((k) => `<rect x="${330 + k * 20}" y="40" width="11" height="230" rx="3" fill="${k % 2 ? "#3a3c46" : "#23252d"}" stroke="#44475a"/>`).join("")}
        <rect x="425" y="140" width="22" height="70" rx="3" fill="#23252d" stroke="#44475a"/>
        <text x="345" y="300" fill="#6b6e78" font-weight="800" font-size="20" font-family="Segoe UI" letter-spacing="1">TUF</text>
        <rect x="56" y="318" width="270" height="16" rx="3" fill="url(#steel)"/>
        <text x="190" y="306" text-anchor="middle" fill="#55596b" font-size="10" font-family="Segoe UI" letter-spacing="2">TUF GAMING Z790-PLUS WIFI</text>
        <rect x="56" y="350" width="250" height="28" rx="4" fill="#202128" stroke="#33374a"/>
        <rect x="56" y="452" width="270" height="12" rx="3" fill="#2b2d35"/>
        <rect x="56" y="404" width="250" height="28" rx="4" fill="#202128" stroke="#33374a"/>
        <path d="M335 350 h100 v100 h-100 z" fill="#202128" stroke="#55596b"/>
        <path d="M352 364 h66 v20 h-22 v52 h-22 v-52 h-22 z" fill="none" stroke="#7d8296" stroke-width="3"/>
        <text x="385" y="442" text-anchor="middle" fill="#7d8296" font-size="9" font-weight="700" font-family="Segoe UI" letter-spacing="1">ULTIMATE FORCE</text>`;
      if (board) {
        const spots = [[452, 48, 70], [452, 238, 70], [452, 360, 90]];
        s += `<path class="Z" data-zone="${E(board[0])}" d="M440 30 h18 v480 h-18 z" fill="none" stroke-width="10"/>`;
        for (let j = 0; j < board[2]; j++) {
          const [x, y, h] = spots[j % spots.length];
          s += `<rect class="L big2" data-i="${board[1] + j}" x="${x - 4}" y="${y}" width="9" height="${h}" rx="4"/>`;
        }
        s += label(450, 540, "Aura edge lighting", "end");
      }
      heads.forEach(([name, st, c], k) => {
        const sy = 580 + k * 56;
        s += `<rect class="Z" data-zone="${E(name)}" x="30" y="${sy - 12}" width="440" height="24" rx="12" fill="none"/>`;
        const per = Math.min(c, 60);
        for (let j = 0; j < per; j++) s += led(st + j, 42 + j * (416 / Math.max(1, per - 1)), sy, 3.4);
        s += `<text class="lbl" x="470" y="${sy - 18}" text-anchor="end">${E(window.zoneLabel ? zoneLabel(d, name) : name)}</text>`;
      });
      return svg(480, 560 + heads.length * 56 + 10, s);
    },

    // SteelSeries Arctis 5: steel headband over a ski-goggle band, oval cups with the RGB ring on the outer edge, mic on the left cup.
    arctis(d) {
      const l = d.zones[0], r = d.zones[1] || d.zones[0];
      const cup = (z, x) => `<rect x="${x - 14}" y="128" width="28" height="70" rx="10" fill="#1d1f27" stroke="#33374a"/>
        <ellipse cx="${x}" cy="285" rx="80" ry="102" fill="url(#shroud)" stroke="#3a3e50" stroke-width="2"/>
        <ellipse cx="${x}" cy="285" rx="60" ry="80" fill="#121319" stroke="#2a2d3a"/>
        <ellipse cx="${x}" cy="285" rx="22" ry="22" fill="none" stroke="#3a3e50" stroke-width="2"/>
        <text x="${x}" y="290" text-anchor="middle" fill="#4a4e60" font-size="9" font-weight="700" font-family="Segoe UI">S</text>
        <ellipse class="Z" data-zone="${E(z[0])}" cx="${x}" cy="285" rx="82" ry="104" fill="none"/>
        <g class="P" data-i="${z[1]}">${arctisDiffuser(`M${x - 72} 285 a72 94 0 1 0 144 0 a72 94 0 1 0 -144 0 Z`, 4)}</g>
        ${label(x, 418, z[0])}`;
      return svg(480, 430, `<path d="M96 170 C 96 20, 384 20, 384 170" fill="none" stroke="url(#steel)" stroke-width="10" stroke-linecap="round"/>
        <path d="M110 178 C 120 70, 360 70, 370 178" fill="none" stroke="#24262e" stroke-width="30" stroke-linecap="round"/>
        <path d="M110 178 C 120 70, 360 70, 370 178" fill="none" stroke="#3a3d4a" stroke-width="2" stroke-dasharray="3 6"/>
        <path d="M58 340 C 40 360, 44 392, 70 400" fill="none" stroke="#1d1f27" stroke-width="9" stroke-linecap="round"/>
        ${cup(l, 108)}${cup(r, 372)}
        <text x="240" y="44" text-anchor="middle" class="brand">STEELSERIES · ARCTIS 5</text>`);
    },

    // Logitech G733 (white): suspension strap under the headband, light strip on the front of each cup, detachable mic.
    g733(d) {
      const z = d.zones[0];
      const cup = (x, side) => `<rect x="${x - 12}" y="140" width="24" height="62" rx="9" fill="url(#white)" stroke="#a9a6b6"/>
        <ellipse cx="${x}" cy="285" rx="78" ry="100" fill="url(#white)" stroke="#a9a6b6" stroke-width="2"/>
        <ellipse cx="${x}" cy="285" rx="56" ry="76" fill="#e2e0ea" stroke="#bcb9c8"/>
        <path class="L big" data-i="${z[1]}" d="M${x + side * 66} 228 C ${x + side * 80} 260, ${x + side * 80} 310, ${x + side * 66} 342" fill="none" stroke-width="10" stroke-linecap="round"/>
        <text x="${x}" y="292" text-anchor="middle" fill="#8f8b9e" font-size="22" font-weight="800" font-family="Segoe UI">G</text>`;
      return svg(480, 430, `<path d="M96 180 C 96 22, 384 22, 384 180" fill="none" stroke="url(#white)" stroke-width="16" stroke-linecap="round"/>
        <path d="M100 180 C 96 22, 384 22, 380 180" fill="none" stroke="#a9a6b6" stroke-width="1.5"/>
        <path d="M116 184 C 126 82, 354 82, 364 184" fill="none" stroke="#c9b8f0" stroke-width="26" stroke-linecap="round"/>
        <path d="M116 184 C 126 82, 354 82, 364 184" fill="none" stroke="#9c86d6" stroke-width="2" stroke-dasharray="10 8"/>
        <path d="M44 330 C 26 370, 60 402, 118 404" fill="none" stroke="#d8d6e0" stroke-width="8" stroke-linecap="round"/>
        <circle cx="122" cy="404" r="9" fill="#d8d6e0" stroke="#a9a6b6"/>
        ${cup(104, -1)}${cup(376, 1)}
        <rect class="Z" data-zone="${E(z[0])}" x="20" y="180" width="440" height="215" rx="40" fill="none"/>
        ${label(240, 420, "Front light strips · " + z[0])}`);
    },

    // Razer Basilisk V3: right-handed shape with the thumb rest on the left, lit scroll wheel, snake logo, and the
    // underglow strip running round the base from the front-left, past the back, to the front-right.
    mouse(d) {
      const wheel = zoneOf(d, "Scroll wheel"), logo = zoneOf(d, "Logo"), glow = zoneOf(d, "Underglow");
      const body = "M172 28 C 120 28, 94 62, 88 122 C 84 168, 74 198, 58 228 C 42 262, 46 322, 70 362 C 96 404, 132 424, 174 424 C 220 424, 256 398, 268 350 C 280 300, 276 240, 270 190 C 266 128, 252 28, 172 28 Z";
      let s = `<clipPath id="mbody"><path d="${body}"/></clipPath>`;
      if (glow) s += `<path class="Z" data-zone="${E(glow[0])}" d="M50 250 C 44 330, 90 432, 174 434 C 250 434, 284 340, 280 250" fill="none" stroke-width="24"/>`;
      s += `<path d="${body}" fill="url(#shroud)" stroke="#3a3e50" stroke-width="2"/>
        <path d="M172 28 L172 168" stroke="#08090d" stroke-width="3"/>
        <path d="M90 168 C 130 182, 216 182, 270 168" fill="none" stroke="#08090d" stroke-width="2"/>
        <path d="M62 236 C 54 262, 54 300, 66 330" fill="none" stroke="#2a2d3a" stroke-width="10" stroke-linecap="round"/>
        <rect x="70" y="150" width="14" height="34" rx="6" fill="#1b1d25" stroke="#3a3e50" transform="rotate(14 77 167)"/>
        <rect x="64" y="190" width="14" height="30" rx="6" fill="#1b1d25" stroke="#3a3e50" transform="rotate(18 71 205)"/>
        <rect x="163" y="138" width="18" height="12" rx="4" fill="#1b1d25" stroke="#3a3e50"/>
        <rect x="158" y="68" width="28" height="60" rx="13" fill="#08090d"/>`;
      if (glow) {      // each LED: its stretch of the strip along the body's edge (path length 1000; 200..800 = the base)
        for (let j = 0; j < glow[2]; j++) {
          const a = 200 + 600 * j / glow[2], len = 600 / glow[2] - 4;
          s += `<path class="L big" data-i="${glow[1] + j}" d="${body}" pathLength="1000" fill="none" clip-path="url(#mbody)"
            style="stroke-width:16px" stroke-dasharray="0 ${a.toFixed(1)} ${len.toFixed(1)} 1000"/>`;
        }
      }
      if (wheel) s += `<rect class="L big2" data-i="${wheel[1]}" x="163" y="74" width="18" height="48" rx="9"/>
        <rect class="Z" data-zone="${E(wheel[0])}" x="150" y="60" width="44" height="76" rx="16" fill="none"/>`;
      if (logo) {
        const leaf = (a) => `<path d="M0 0 C 4 -10, 14 -16, 24 -14 C 18 -8, 12 -2, 4 6 Z" transform="rotate(${a})"/>`;
        s += `<g class="L big2" data-i="${logo[1]}" transform="translate(174 300)" style="stroke-width:0">${leaf(0)}${leaf(120)}${leaf(240)}<circle r="5"/></g>
          <circle class="Z" data-zone="${E(logo[0])}" cx="174" cy="300" r="34" fill="none"/>`;
      }
      return svg(340, 470, s + label(150, 92, "Scroll wheel", "end") + label(212, 304, "Logo", "start") + label(174, 462, "Underglow"));
    },

    // Razer Mouse Bungee V3 Chroma: weighted round base with ring underglow, centre post, sprung arm with cable clip.
    bungee(d) {
      const [l, r] = d.zones;
      const rim = Array.from({ length: 41 }, (_, j) => {
        const angle = (40 - j) * Math.PI / 40;
        return [230 + 146 * Math.cos(angle), 312 + 34 * Math.sin(angle)];
      });
      const lights = bungeeLights(d, rim, 4, 230, 365, .63).map((L) => `<g class="P" data-i="${L.i}">${L.dot
        ? photoTarget(L)
        : withClass(L.region[0], "unlit") + withClass(L.region[0], "lit") + photoTarget(L)}</g>`).join("");
      const s = `<path d="M84 298 C 84 270, 376 270, 376 298 V312 A146 34 0 0 1 84 312 Z" fill="url(#shroud)" stroke="#3a3e50" stroke-width="2"/>
        <ellipse cx="230" cy="296" rx="146" ry="34" fill="#1d1f27" stroke="#33374a"/>
        <ellipse cx="230" cy="296" rx="40" ry="10" fill="#101117"/>
        <rect x="214" y="150" width="32" height="148" rx="10" fill="url(#shroud)" stroke="#3a3e50"/>
        <path d="M230 158 C 232 100, 268 60, 330 46" fill="none" stroke="#1d1f27" stroke-width="14" stroke-linecap="round"/>
        <path d="M230 158 C 232 100, 268 60, 330 46" fill="none" stroke="#55596b" stroke-width="14" stroke-dasharray="2 5"/>
        <rect x="322" y="30" width="44" height="28" rx="10" fill="#1d1f27" stroke="#3a3e50"/>
        <path d="M366 44 C 400 44, 420 60, 440 90" fill="none" stroke="#2a2d3a" stroke-width="4"/>
        <g transform="translate(230 230)" fill="#2f3240"><path d="M0 0 C 3 -8, 10 -12, 18 -10 C 13 -6, 9 -2, 3 4 Z"/><path d="M0 0 C 3 -8, 10 -12, 18 -10 C 13 -6, 9 -2, 3 4 Z" transform="rotate(120)"/><path d="M0 0 C 3 -8, 10 -12, 18 -10 C 13 -6, 9 -2, 3 4 Z" transform="rotate(240)"/></g>`;
      return svg(460, 400, s + lights + label(230, 370, "Rear lights") + label(70, 392, l[0], "start") + label(390, 392, (r || l)[0], "end"));
    },

    // HyperX QuadCast S: tall lit capsule in a shock-mount ring on a stand, touch mute on top, gain dial at the bottom.
    mic(d) {
      const top = d.zones[0], bot = d.zones[1] || d.zones[0];
      return svg(320, 560, `<ellipse cx="160" cy="520" rx="112" ry="22" fill="url(#shroud)" stroke="#3a3e50"/>
        <rect x="150" y="410" width="20" height="108" fill="#1d1f27" stroke="#33374a"/>
        <path d="M74 260 C 64 380, 256 380, 246 260" fill="none" stroke="#1d1f27" stroke-width="14" stroke-linecap="round"/>
        <circle cx="74" cy="262" r="12" fill="#2a2d3a" stroke="#44475a"/><circle cx="246" cy="262" r="12" fill="#2a2d3a" stroke="#44475a"/>
        <rect x="104" y="40" width="112" height="330" rx="56" fill="#0b0c12" stroke="#3a3e50" stroke-width="2"/>
        <rect class="L big2" data-i="${top[1]}" x="112" y="48" width="96" height="158" rx="48"/>
        <rect class="L big2" data-i="${bot[1]}" x="112" y="206" width="96" height="120" rx="10"/>
        <rect x="112" y="200" width="96" height="10" fill="#0b0c12" opacity=".5"/>
        ${[...Array(18)].map((_, k) => `<line x1="116" x2="204" y1="${60 + k * 15}" y2="${60 + k * 15}" stroke="#000" stroke-opacity=".32" stroke-width="3"/>`).join("")}
        <rect x="112" y="326" width="96" height="38" rx="12" fill="#1a1b22"/>
        <ellipse cx="160" cy="52" rx="34" ry="6" fill="#000" opacity=".35"/>
        <ellipse cx="160" cy="268" rx="96" ry="18" fill="none" stroke="#3a3d4a" stroke-width="6"/>
        <circle cx="160" cy="372" r="12" fill="#2a2d3a" stroke="#44475a"/>
        <text x="160" y="350" text-anchor="middle" fill="#4a4e60" font-size="10" font-weight="800" font-family="Segoe UI" letter-spacing="2">HyperX</text>
        <rect class="Z" data-zone="${E(top[0])}" x="104" y="40" width="112" height="166" rx="50" fill="none"/>
        <rect class="Z" data-zone="${E(bot[0])}" x="104" y="206" width="112" height="124" rx="12" fill="none"/>
        ${label(232, 130, top[0], "start")}${label(232, 300, bot[0], "start")}`);
    },

    // PNY RTX 4070 Ti XLR8 Gaming VERTO EPIC-X RGB: angular black shroud, three fans with red hubs, lit "X" slashes between them.
    gpu(d) {
      let s = `<path d="M44 52 H656 L684 78 V240 L656 266 H44 L18 240 V78 Z" fill="url(#shroud)" stroke="#3a3e50" stroke-width="2"/>
        <path d="M30 82 L60 60 M670 82 L640 60 M30 236 L60 258 M670 236 L640 258" stroke="#2c2f3d" stroke-width="3"/>
        <rect x="190" y="266" width="260" height="12" fill="url(#gold)"/>
        ${[136, 350, 564].map((x) => `<circle cx="${x}" cy="159" r="92" fill="#0b0c12" stroke="#2c2f3d" stroke-width="3"/>${fanBlades(x, 159, 82)}
          <circle cx="${x}" cy="159" r="19" fill="#b3121f"/><text x="${x}" y="163" text-anchor="middle" fill="#fff" font-size="9" font-weight="800" font-family="Segoe UI">PNY</text>`).join("")}
        <text class="brand" x="660" y="40" text-anchor="end">XLR8 · RTX 4070 Ti</text>`;
      const xs = [243, 457, null];
      d.zones.forEach(([name, st], k) => {
        const x = xs[k];
        if (x) {
          s += `<g class="L big2" data-i="${st}"><path d="M${x - 16} 60 L${x + 4} 60 L${x + 16} 106 L${x - 4} 106 Z"/><path d="M${x - 16} 258 L${x + 4} 258 L${x + 16} 212 L${x - 4} 212 Z"/></g>
            <rect class="Z" data-zone="${E(name)}" x="${x - 24}" y="52" width="48" height="214" fill="none"/>${label(x, 298, name)}`;
        } else {   // third light: the slashes at both ends of the card
          s += `<g class="L big2" data-i="${st}"><path d="M24 92 L40 74 L40 120 L24 136 Z"/><path d="M24 226 L40 244 L40 198 L24 182 Z"/>
            <path d="M676 92 L660 74 L660 120 L676 136 Z"/><path d="M676 226 L660 244 L660 198 L676 182 Z"/></g>
            <rect class="Z" data-zone="${E(name)}" x="14" y="66" width="34" height="186" fill="none"/><rect class="Z" data-zone="${E(name)}" x="652" y="66" width="34" height="186" fill="none"/>
            ${label(350, 318, name + " · both ends")}`;
        }
      });
      return svg(700, 330, s);
    },
    strip(d) {   // anything else: its zones as light strips
      let s = "", y = 30;
      d.zones.forEach(([name, st, c]) => {
        const per = Math.min(c, 60);
        s += `<text class="lbl" x="20" y="${y}">${E(name)}</text><rect class="Z" data-zone="${E(name)}" x="14" y="${y + 8}" width="612" height="28" rx="14" fill="none"/>`;
        for (let j = 0; j < per; j++) s += led(st + j, 30 + j * (580 / Math.max(1, per - 1)), y + 22, per > 30 ? 4 : 8);
        y += 64;
      });
      return svg(640, y, s);
    },
  };

  // ---------- lit-pixel masks, worked out once from each picture itself ----------
  //  emit    the lit diffuser: clearly coloured and not dark, or white-hot. Never the grey highlights on plastic.
  //  bright  only the brightest pixels (light bars whose photo also shows light spilling onto the shroud)
  //  solid   the device without the semi-transparent light spill a maker paints around its product (<= 229 alpha)
  //  rim     a thin band just inside the device's edge (underglow, which a photo from above shows only as spill)
  const MASKS = {};
  function computeMasks(src, rim, cleanup) {
    const key = src + "|" + rim + "|" + (cleanup || "");
    if (!MASKS[key]) MASKS[key] = new Promise((done, fail) => {
      const im = new Image();
      im.onerror = fail;
      im.onload = () => {
        const w = cleanup === "arctis-right" ? 1200 : im.naturalWidth;
        const h = cleanup === "arctis-right" ? 686 : im.naturalHeight;
        const n = w * h, cv = document.createElement("canvas");
        cv.width = w; cv.height = h;
        const g = cv.getContext("2d", { willReadFrequently: true });
        g.drawImage(im, 0, 0, w, h);
        const px = g.getImageData(0, 0, w, h).data;
        const emit = new Uint8ClampedArray(n), bright = new Uint8ClampedArray(n), solid = new Uint8ClampedArray(n);
        const clamp = (v) => Math.max(0, Math.min(1, v));        // each term on its own: two negatives must not make a light
        for (let i = 0, p = 0; i < n; i++, p += 4) {
          const r = px[p], gg = px[p + 1], b = px[p + 2], a = px[p + 3] / 255;
          const mx = Math.max(r, gg, b), mn = Math.min(r, gg, b), avg = (r + gg + b) / 3;
          const e = Math.max(clamp((mx - mn - 40) / 60) * clamp((mx - 60) / 60), clamp((avg - 150) / 60));
          emit[i] = e * clamp((px[p + 3] - 180) / 60) * 255;     // a light is part of the device: never the painted-on glow
          bright[i] = Math.max(0, Math.min(1, (avg - 120) / 50)) * a * 255;
          solid[i] = (px[p + 3] - 232) * 255 / 23;
        }
        let rimMask = null;
        if (rim > 0) {        // erode the solid shape by `rim` pixels (a square, row then column); rim = solid minus that
          const hz = new Uint8Array(n), core = new Uint8Array(n), pre = new Int32Array(Math.max(w, h) + 1);
          for (let y = 0; y < h; y++) {
            for (let x = 0; x < w; x++) pre[x + 1] = pre[x] + (solid[y * w + x] > 127 ? 0 : 1);
            for (let x = 0; x < w; x++) hz[y * w + x] = x - rim >= 0 && x + rim < w && pre[x + rim + 1] === pre[x - rim] ? 1 : 0;
          }
          for (let x = 0; x < w; x++) {
            for (let y = 0; y < h; y++) pre[y + 1] = pre[y] + (hz[y * w + x] ? 0 : 1);
            for (let y = 0; y < h; y++) core[y * w + x] = y - rim >= 0 && y + rim < h && pre[y + rim + 1] === pre[y - rim] ? 1 : 0;
          }
          rimMask = new Uint8ClampedArray(n);
          for (let i = 0; i < n; i++) rimMask[i] = core[i] ? 0 : solid[i];
        }
        const url = (arr) => {
          const o = g.createImageData(w, h);
          for (let i = 0, p = 0; i < n; i++, p += 4) { o.data[p] = o.data[p + 1] = o.data[p + 2] = 255; o.data[p + 3] = arr[i]; }
          g.putImageData(o, 0, 0);
          return cv.toDataURL("image/png");
        };
        const masks = { emit: url(emit), bright: url(bright), solid: url(solid), rim: rimMask ? url(rimMask) : "" };
        if (cleanup) {
          const shot = g.createImageData(w, h);
          shot.data.set(px);
          cleanArctisShot(shot.data, px, w, h, cleanup);
          g.putImageData(shot, 0, 0);
          masks.clean = cv.toDataURL("image/png");
        }
        done(masks);
      };
      im.src = src;
    });
    return MASKS[key];
  }
  // After a picture is on the page: fill in its masks (pictures and lights stay hidden until then, so the painted-on
  // halo never flashes up).
  window.fillArtMasks = function (root) {
    root.querySelectorAll("svg.art[data-pic], svg.art.arctis-pair").forEach((el) => {
      const pictures = el.dataset.pic ? [el] : [...el.querySelectorAll("g[data-pic]")];
      const masks = pictures.map((picture) => computeMasks(picture.dataset.pic, +(picture.dataset.rim || 0), picture.dataset.cleanup)
        .then((match) => picture.querySelectorAll("image[data-mk]").forEach((im) => im.setAttribute("href", match[im.dataset.mk] || ""))));
      Promise.allSettled(masks).then(() => el.classList.add("ready"));
    });
  };

  // ---------- real product photos (official images, ui/devices) ----------
  // Each light is coloured only inside its "region" (traced on the photo), and there only on the photo's lit pixels
  // (mask "emit" / "bright"), on the thin band inside the device's edge ("rim") or the whole region ("solid").
  // look "replace": the photo's baked-in light colour is covered by the unlit look, then the live colour goes on top
  // at the light's real brightness. The halo around the product is cut away (opts.solid / opts.outline).
  const sh = {
    e: (cx, cy, rx, ry) => `<ellipse cx="${cx}" cy="${cy}" rx="${rx}" ry="${ry}"/>`,
    r: (x, y, w, h, rr = 0) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${rr}"/>`,
    p: (pts) => `<polygon points="${pts.map((q) => q.map((v) => (+v).toFixed(1)).join(",")).join(" ")}"/>`,
  };
  const withClass = (s, cls, extra = "") => s.replace(/^<(\w+)/, `<$1 class="${cls}" ${extra}`);
  const wedge = (cx, cy, R, a0, a1) => {   // pie slice, degrees clockwise from +x
    const pts = [[cx, cy]];
    for (let k = 0; k <= 8; k++) { const a = (a0 + (a1 - a0) * k / 8) * Math.PI / 180; pts.push([cx + R * Math.cos(a), cy + R * Math.sin(a)]); }
    return sh.p(pts);
  };
  const ARCTIS_GG_RIM = "M308 317 C305.3 332.7 296 346 288 359 C280 372 272.2 385.3 260 395 "
    + "C247.8 404.7 231 415.2 215 417 C199 418.8 178.2 414.5 164 406 C149.8 397.5 136.3 380.8 130 366 "
    + "C123.7 351.2 123.5 332 126 317 C128.5 302 137.5 288.7 145 276 C152.5 263.3 159.3 250.8 171 241 "
    + "C182.7 231.2 198.8 219.7 215 217 C231.2 214.3 253.2 217 268 225 C282.8 233 297.3 249.7 304 265 "
    + "C310.7 280.3 310.7 301.3 308 317 Z";
  const ARCTIS_SIDE_RIM = "M208 381 C206.7 397 201.7 412.3 194 426 C186.3 439.7 175.2 454.3 162 463 "
    + "C148.8 471.7 131 477.3 115 478 C99 478.7 80.3 475 66 467 C51.7 459 36.2 444.3 29 430 "
    + "C21.8 415.7 21.8 396.7 23 381 C24.2 365.3 28.7 349.8 36 336 C43.3 322.2 53.8 307 67 298 "
    + "C80.2 289 98.5 282.7 115 282 C131.5 281.3 151.5 286 166 294 C180.5 302 195 315.5 202 330 "
    + "C209 344.5 209.3 365 208 381 Z";
  // The exposed right ring in the official Arctis 5 Black gallery's lay-flat image.
  const ARCTIS_RIGHT_RIM = "M562 435 C562.5 444.2 562 454 560 463 C558 472 554.8 481.2 550 489 "
    + "C545.2 496.8 538.3 504.7 531 510 C523.7 515.3 514.3 517.7 506 521 C497.7 524.3 489.3 527.8 481 530 "
    + "C472.7 532.2 464.5 533.7 456 534 C447.5 534.3 438.5 533.8 430 532 C421.5 530.2 412.7 527.2 405 523 "
    + "C397.3 518.8 390.3 513.2 384 507 C377.7 500.8 371.8 493.5 367 486 C362.2 478.5 357.7 470.5 355 462 "
    + "C352.3 453.5 351 444 351 435 C351 426 352.3 416.5 355 408 C357.7 399.5 361.7 391 367 384 "
    + "C372.3 377 379.8 370.8 387 366 C394.2 361.2 402.5 358.2 410 355 C417.5 351.8 424.3 349.2 432 347 "
    + "C439.7 344.8 447.8 342.7 456 342 C464.2 341.3 473 341.3 481 343 C489 344.7 496.7 348.2 504 352 "
    + "C511.3 355.8 518.5 360.7 525 366 C531.5 371.3 537.7 377 543 384 C548.3 391 553.8 399.5 557 408 "
    + "C560.2 416.5 561.5 425.8 562 435 Z";
  function arctisDiffuser(path, width) {
    return `<path class="unlit" d="${path}" style="fill:none;stroke:var(--unlit,#27282c);stroke-width:${width}px"/>
      <path class="lit" d="${path}" style="fill:none;stroke:var(--lit,#000);stroke-width:${width}px"/>
      <path class="lit" d="${path}" style="fill:none;stroke:color-mix(in srgb,var(--lit,#000) 65%,white);stroke-width:${width * .52}px"/>
      <path class="hit" d="${path}" style="fill:none !important;stroke-width:12px;pointer-events:stroke"/>`;
  }
  function arctisRimSamples(path, scale) {
    const coords = path.match(/-?\d+(?:\.\d+)?/g).map(Number);
    const points = [];
    let [x0, y0] = coords;
    for (let i = 2; i < coords.length; i += 6) {
      const [x1, y1, x2, y2, x3, y3] = coords.slice(i, i + 6);
      const count = Math.ceil(Math.hypot(x3 - x0, y3 - y0) * scale * 2);
      for (let k = 0; k < count; k++) {
        const t = k / count, u = 1 - t;
        const x = u ** 3 * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t ** 3 * x3;
        const y = u ** 3 * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t ** 3 * y3;
        const dx = u * u * (x1 - x0) + 2 * u * t * (x2 - x1) + t * t * (x3 - x2);
        const dy = u * u * (y1 - y0) + 2 * u * t * (y2 - y1) + t * t * (y3 - y2);
        const length = Math.hypot(dx, dy);
        points.push([x * scale, y * scale, -dy / length, dx / length]);
      }
      [x0, y0] = [x3, y3];
    }
    return points;
  }
  function cleanArctisShot(out, px, w, h, cleanup) {
    const gg = cleanup === "arctis-gg", right = cleanup === "arctis-right";
    const scale = h / (gg ? 500 : right ? 686 : 497);
    const points = arctisRimSamples(gg ? ARCTIS_GG_RIM : right ? ARCTIS_RIGHT_RIM : ARCTIS_SIDE_RIM, scale);
    const painted = (p) => gg ? px[p] > px[p + 2] + 9 && px[p] > px[p + 1] + 4
      : px[p + 2] > px[p] + 9 && px[p + 2] > px[p + 1] + 4;
    const shadeAt = (x, y, dx, dy) => {
      let shade = 0, count = 0;
      for (let r = 5; r <= 15 && count < 4; r += 1) {
        const xx = Math.round(x + dx * scale * r), yy = Math.round(y + dy * scale * r);
        if (xx < 0 || xx >= w || yy < 0 || yy >= h) break;
        const p = 4 * (yy * w + xx);
        if (px[p + 3] < 238 || painted(p)) continue;
        shade += (px[p] + px[p + 1] + px[p + 2]) / 3;
        count++;
      }
      return count ? shade / count : null;
    };
    // Build a smooth tone profile on each side of the trace so the unlit trim retains its shading.
    const profile = points.map(([x, y, nx, ny]) => [shadeAt(x, y, -nx, -ny), shadeAt(x, y, nx, ny)]);
    const tones = profile.map((_, i) => [0, 1].map(side => {
      let sum = 0, weight = 0;
      for (let j = -12; j <= 12; j++) {
        const tone = profile[(i + j + profile.length) % profile.length][side];
        if (tone === null) continue;
        const w = 13 - Math.abs(j);
        sum += tone * w;
        weight += w;
      }
      return weight ? sum / weight : null;
    }));
    const radius = Math.ceil((right ? 32 : 21) * scale), nearest = new Int32Array(w * h), distance = new Float32Array(w * h);
    distance.fill(Infinity);
    points.forEach(([cx, cy], index) => {
      for (let y = Math.max(0, Math.floor(cy - radius)); y < Math.min(h, cy + radius); y++) {
        for (let x = Math.max(0, Math.floor(cx - radius)); x < Math.min(w, cx + radius); x++) {
          const i = y * w + x, squared = (x + .5 - cx) ** 2 + (y + .5 - cy) ** 2;
          if (squared >= distance[i]) continue;
          distance[i] = squared;
          nearest[i] = index;
        }
      }
    });
    for (let i = 0; i < nearest.length; i++) {
      const p = 4 * i, y = Math.floor(i / w), x = i - y * w;
      if (px[p + 3] === 0 || (gg && x < 119 && y >= 326 && y <= 353)) continue; // red microphone detail
      if (right) {
        // Preserve the photo's smooth plastic texture when removing the blue reflection.
        // Replacing just the blue pixels would produce visible patch edges in the silver rim.
        const gray = px[p] * .2126 + px[p + 1] * .7152 + px[p + 2] * .0722;
        out[p] = out[p + 1] = out[p + 2] = gray;
      }
      if (distance[i] > radius ** 2) continue;
      const k = nearest[i], [cx, cy, nx, ny] = points[k];
      const offset = ((x + .5 - cx) * nx + (y + .5 - cy) * ny) / scale;
      const mix = Math.max(0, Math.min(1, (offset + 4.5) / 9));
      const edge = Math.max(0, 1 - Math.max(0, Math.abs(offset) - 3.8) / 2.2);
      const alpha = right ? Math.max(0, Math.min(1, (12 - Math.abs(offset)) / 8)) : painted(p) ? 1 : edge;
      if (!alpha) continue;
      const [outside, inside] = tones[k], fallback = Math.min(px[p], px[p + 1], px[p + 2]);
      const shade = (outside ?? inside ?? fallback) * (1 - mix) + (inside ?? outside ?? fallback) * mix;
      for (let ch = 0; ch < 3; ch++) out[p + ch] = out[p + ch] * (1 - alpha) + shade * alpha;
    }
  }
  function arctisPhotoPair(d, vendor) {
    const [left, right] = d.zones;
    const w = vendor ? 329 : 331, h = vendor ? 500 : 497;
    const leftSource = vendor ? vendor.src : "devices/arctis-5-side.png";
    const leftTransform = vendor ? "translate(-74 -161)" : "translate(27 -226)";
    return `<svg class="art photo arctis-pair" viewBox="0 0 580 330" xmlns="http://www.w3.org/2000/svg">
      <defs><clipPath id="arctis-left-panel"><rect x="7" y="8" width="270" height="280" rx="12"/></clipPath>
        <clipPath id="arctis-right-cup"><path d="M322 378 C341 343 371 317 409 307 C456 290 514 297 555 326
          C608 365 623 432 595 489 C564 541 499 555 458 552 C404 555 345 528 325 478 C313 445 310 414 322 378 Z"/></clipPath></defs>
      <g class="arctis-cup">
        <g clip-path="url(#arctis-left-panel)">
          <g data-pic="${E(leftSource)}" data-cleanup="${vendor ? "arctis-gg" : "arctis-side"}" transform="${leftTransform}">
            <mask id="arctis-left-solid" maskUnits="userSpaceOnUse" x="0" y="0" width="${w}" height="${h}" style="mask-type:alpha">
              <image data-mk="solid" width="${w}" height="${h}"/></mask>
            <image class="shot" data-mk="clean" width="${w}" height="${h}" mask="url(#arctis-left-solid)"/>
            <g class="P" data-i="${left[1]}">${arctisDiffuser(vendor ? ARCTIS_GG_RIM : ARCTIS_SIDE_RIM, vendor ? 5 : 4)}</g>
          </g>
        </g>
        ${txt(142, 312, left[0], "middle", 19)}
      </g>
      <g class="arctis-cup">
        <g data-pic="devices/arctis-5-right.webp" data-cleanup="arctis-right"
           transform="translate(437 155) rotate(65) scale(.94) translate(-456 -435)">
          <image class="shot" data-mk="clean" width="1200" height="686" clip-path="url(#arctis-right-cup)"/>
          <g class="P" data-i="${right[1]}">${arctisDiffuser(ARCTIS_RIGHT_RIM, 4.2)}</g>
        </g>
        ${txt(437, 312, right[0], "middle", 19)}
      </g>
      </svg><div class="artcredit">${vendor ? "SteelSeries GG and SteelSeries product photography" : "SteelSeries product photography"}</div>`;
  }
  const lerpLine = (poly, x) => {   // y on a polyline at x
    for (let k = 1; k < poly.length; k++) if (x <= poly[k][0] || k === poly.length - 1) {
      const [x0, y0] = poly[k - 1], [x1, y1] = poly[k]; return y0 + (y1 - y0) * Math.max(0, Math.min(1, (x - x0) / ((x1 - x0) || 1))); }
    return poly[0][1];
  };
  const band = (top, bot, n) => {   // a light bar split into n segments along x
    const x0 = top[0][0], x1 = top[top.length - 1][0];
    return Array.from({ length: n }, (_, k) => { const a = x0 + (x1 - x0) * k / n, b = x0 + (x1 - x0) * (k + 1) / n, m = (a + b) / 2;
      return { shape: sh.p([[a, lerpLine(top, a)], [m, lerpLine(top, m)], [b, lerpLine(top, b)], [b, lerpLine(bot, b)], [m, lerpLine(bot, m)], [a, lerpLine(bot, a)]]),
               dot: [m, (lerpLine(top, m) + lerpLine(bot, m)) / 2] }; });
  };
  function photoTarget(L) {
    const hit = L.hit ? withClass(L.hit, "hit") : "";
    if (!L.dot) return hit;
    const [x, y] = L.dot.map((v) => v.toFixed(1));
    const r = L.r || 8;
    const target = L.hitRadius
      ? `<circle cx="${x}" cy="${y}" r="${L.hitRadius}" fill="transparent" pointer-events="all" cursor="pointer"/>` : "";
    return hit + target + `<circle class="dot" cx="${x}" cy="${y}" r="${r}"/>`;
  }
  function photoArt(id, img, W, H, lights, extra = "", fullH = H, opts = {}) {
    const url = "devices/" + img;
    const mk = (kind) => `<mask id="${id}-${kind}" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}" style="mask-type:alpha"><image data-mk="${kind}" width="${W}" height="${H}" preserveAspectRatio="none"/></mask>`;
    const kinds = new Set(lights.filter((L) => L.region).map((L) => L.mask || "emit").filter((k) => k !== "solid"));
    if (opts.solid) kinds.add("solid");
    let defs = [...kinds].map(mk).join("") + (opts.outline ? `<clipPath id="${id}-out"><path d="${opts.outline}"/></clipPath>` : "")
      + `<clipPath id="${id}-vb"><rect x="0" y="0" width="${W}" height="${fullH}"/></clipPath>`;
    if (opts.neutralize) defs += `<clipPath id="${id}-neutral">${opts.neutralize.join("")}</clipPath>`;
    const body = lights.map((L, k) => {
      if (!L.region) return `<g class="P" data-i="${L.i}">${photoTarget(L)}</g>`;
      defs += `<clipPath id="${id}-r${k}">${L.region.join("")}</clipPath>`;
      const m = (L.mask || "emit") === "solid" ? "" : ` mask="url(#${id}-${L.mask || "emit"})"`, cp = ` clip-path="url(#${id}-r${k})"`;
      return `<g class="P" data-i="${L.i}"><rect class="unlit" width="${W}" height="${H}"${cp}${m}/><rect class="lit" width="${W}" height="${H}"${cp}${m}/>
        ${photoTarget(L)}</g>`;
    }).join("");
    const shot = (monochrome) => `<image class="shot${monochrome ? " monochrome" : ""}" href="${url}" width="${W}" height="${H}"${opts.solid ? ` mask="url(#${id}-solid)"` : ""}${opts.outline ? ` clip-path="url(#${id}-out)"` : ""}/>`;
    const neutral = opts.neutralize ? `<g clip-path="url(#${id}-neutral)">${shot(true)}</g>` : "";
    return `<svg class="art photo"${kinds.size ? ` data-pic="${url}" data-rim="${opts.rim || 0}"` : ""} style="--unlit:${opts.unlit || "#202126"}" viewBox="0 0 ${W} ${fullH}" xmlns="http://www.w3.org/2000/svg">
      <defs>${defs}</defs><g clip-path="url(#${id}-vb)"><rect class="backing" x="0" y="0" width="${W}" height="${fullH}"/>${shot(opts.monochrome)}${neutral}${body}${extra}</g></svg>`;
  }
  const at = (d, name, k = 0) => { const z = zoneOf(d, name); return z ? z[1] + k : null; };
  const txt = (x, y, t, a = "middle", size = 22) => `<text class="plbl" x="${x}" y="${y}" text-anchor="${a}" style="font-size:${size}px">${E(t)}</text>`;

  // Top edge of the diffuser traced in the 747×923 source. The broad colour below it is desk reflection.
  const BUNGEE_RIM = [[106, 712], [110, 722], [115, 730], [125, 742], [135, 750], [145, 757], [155, 762],
    [175, 772], [195, 779], [215, 785], [235, 790], [255, 794], [275, 798], [295, 800], [325, 803], [355, 804],
    [395, 804], [425, 802], [455, 799], [475, 796], [495, 792], [515, 787], [535, 782], [555, 775], [575, 766],
    [595, 755], [605, 748], [615, 739], [625, 727], [629, 719], [632, 710]];
  const BUNGEE_OUTLINE = "M103 0H634V550H435 C535 556 632 600 632 644 V710 "
    + BUNGEE_RIM.slice(0, -1).reverse().map(([x, y]) => `L${x} ${y}`).join(" ")
    + " V646 C106 601 207 557 308 550 H103 Z";

  function bungeeLights(d, rim, width, center, rearY, markerScale = 1) {
    const left = rim[0][0], right = rim[rim.length - 1][0];
    const xAt = (a) => left + (right - left) * (1 + Math.cos(a * Math.PI / 180)) / 2;
    return d.zones.flatMap(([, st, c], side) => Array.from({ length: c }, (_, j) => {
      const i = st + j;
      const a = (side === 0 ? 90 : -90) + 180 * j / c, b = a + 180 / c;
      if (b <= 0 || a >= 180) {
        const offset = 58 + 33 * (side === 0 ? c - 1 - j : j);
        return { i, dot: [center + (side === 0 ? -offset : offset) * markerScale, rearY],
          r: 8 * markerScale, hitRadius: 16 * markerScale };
      }
      const lo = xAt(Math.min(b, 180)), hi = xAt(Math.max(a, 0));
      const trace = [[lo, lerpLine(rim, lo)], ...rim.filter(([x]) => x > lo && x < hi), [hi, lerpLine(rim, hi)]];
      const strip = (top, bottom) => sh.p([...trace.map(([x, y]) => [x, y + top]),
        ...trace.slice().reverse().map(([x, y]) => [x, y + bottom])]);
      return { i, region: [strip(0, width)], mask: "solid", hit: strip(-12 * markerScale, width + 12 * markerScale) };
    }));
  }

  const PHOTO = {
    // Razer Basilisk V3, top view (401x673): scroll wheel, snake logo, 9-light underglow round the base. The photo's
    // rainbow halo is light on the desk, not the mouse: it is cut away and the underglow shows as the strip itself.
    mouse(d) {
      const L = [], g = zoneOf(d, "Underglow");
      if (g) {
        const a0 = 250, a1 = -70, n = g[2];
        for (let j = 0; j < n; j++) {
          const s = a0 + (a1 - a0) * j / n, e = a0 + (a1 - a0) * (j + 1) / n, m = ((s + e) / 2) * Math.PI / 180;
          L.push({ i: g[1] + j, region: [wedge(200, 400, 420, s, e)], mask: "rim", dot: [200 + 186 * Math.cos(m), 400 + 262 * Math.sin(m)], r: 7 });
        }
      }
      if (at(d, "Scroll wheel") !== null) L.push({ i: at(d, "Scroll wheel"), region: [sh.r(198, 204, 48, 102, 20)], hit: sh.r(198, 204, 48, 102, 20) });
      if (at(d, "Logo") !== null) L.push({ i: at(d, "Logo"), region: [sh.e(218, 514, 48, 46)], hit: sh.e(218, 514, 48, 46) });
      return photoArt("mouse", "basilisk-v3.png", 401, 673, L, txt(270, 262, "Scroll wheel", "start", 17) + txt(272, 520, "Logo", "start", 17),
        673, { solid: true, rim: 6 });
    },
    // Razer Mouse Bungee V3 Chroma (747x923): ring underglow, 4 lights per side; only the band itself takes colour.
    bungee(d) {
      const lights = bungeeLights(d, BUNGEE_RIM, 4, 369, 855);
      const labels = txt(369, 861, "Rear lights", "middle", 17)
        + txt(40, 905, d.zones[0][0], "start", 20) + txt(707, 905, (d.zones[1] || d.zones[0])[0], "end", 20);
      return photoArt("bungee", "bungee-v3.png", 747, 923, lights, labels, 923,
        { outline: BUNGEE_OUTLINE, unlit: "#26272c", monochrome: true });
    },
    // HyperX QuadCast S (418x1000): the lit mesh, top and bottom halves (only the mesh holes light up).
    mic(d) {
      const top = d.zones[0], bot = d.zones[1] || d.zones[0];
      const L = [{ i: top[1], region: [sh.r(98, 58, 222, 186, 30)], hit: sh.r(104, 62, 210, 180, 30) },
                 { i: bot[1], region: [sh.r(98, 244, 222, 186, 10)], hit: sh.r(104, 246, 210, 176, 10) }];
      return photoArt("mic", "quadcast-s.png", 418, 1000, L, txt(330, 160, top[0], "start", 20) + txt(330, 340, bot[0], "start", 20));
    },
    arctis: (d) => arctisPhotoPair(d),
    // G HUB maps Top and Bottom to the corresponding halves of both G733 cup strips.
    g733(d) {
      const top = `<path d="M58 440 Q61 437 64 440 L66 471 L76 541 H71 L62 488 L59 458 Z
        M433 519 C414 515 402 524 395 542 L375 610 H382 L400 551 C407 533 416 525 431 522 Z"/>`;
      const bottom = `<path d="M71 541 H76 L85 591 L92 631 Q93 641 87 640 L81 616 Z
        M375 610 H382 L358 701 Q356 708 352 706 Q350 704 353 693 Z"/>`;
      const [upper, lower] = d.zones;
      const lights = lower ? [{ i: upper[1], region: [top], hit: top }, { i: lower[1], region: [bottom], hit: bottom }]
        : [{ i: upper[1], region: [top, bottom], hit: `<g>${top}${bottom}</g>` }];
      const spill = `<path d="M38 424 H70 L99 640 Q98 655 75 657 Z
        M442 514 C418 510 398 523 389 545 L344 699 Q345 719 360 717 L371 692 L412 543 Q422 532 442 526 Z"/>`;
      return photoArt("g733", "g733.png", 669, 819, lights, "", 819,
        { solid: true, unlit: "#e8e7ec", neutralize: [spill] });
    },
    // PNY RTX 4070 Ti XLR8 VERTO EPIC-X (1400x1096): the lit "X" bars between the fans (only their bright slats; the
    // photo's blue haze around them is light on the shroud, not a light).
    gpu(d) {
      const z = d.zones.map((q) => q[1]);
      const L = [];
      if (z[0] !== undefined) L.push({ i: z[0], region: [sh.e(405, 372, 150, 80), sh.e(600, 612, 95, 100)], mask: "bright", hit: sh.e(600, 612, 80, 92) });
      if (z[1] !== undefined) L.push({ i: z[1], region: [sh.e(812, 175, 105, 105), sh.e(1062, 392, 150, 66)], mask: "bright", hit: sh.e(1062, 392, 140, 58) });
      let extra = txt(600, 760, (d.zones[0] || [""])[0], "middle", 28) + txt(1150, 470, (d.zones[1] || [""])[0], "middle", 28);
      if (z[2] !== undefined) {
        L.push({ i: z[2], region: [], dot: [1300, 1010], r: 18 });
        extra += txt(1270, 1016, d.zones[2][0] + " (not in this photo)", "end", 24);
      }
      return photoArt("gpu", "rtx-4070-ti.png", 1400, 1096, L, extra, 1096, { unlit: "#d9d6de" });
    },
    // Corsair Vengeance RGB DDR5 (1200x744): front stick = Stick 1, back stick = Stick 2, 10 lights along each top bar.
    memory(d) {
      const bars = [
        { top: [[150, 343], [372, 249], [1020, 106], [1196, 126]], bot: [[150, 398], [372, 318], [1020, 178], [1196, 162]] },
        { top: [[2, 232], [196, 141], [868, 2], [1048, 20]], bot: [[2, 300], [196, 218], [868, 72], [1048, 60]] },
      ];
      const L = [];
      d.zones.forEach(([name, st, c], k) => {
        const b = bars[k % 2];
        band(b.top, b.bot, c).forEach((s, j) => L.push({ i: st + j, region: [s.shape], hit: s.shape }));
      });
      const ex = d.zones.map(([name], k) => k === 0 ? txt(160, 432, name, "start", 26) : txt(10, 312, name, "start", 26)).join("");
      return photoArt("ram", "vengeance-ddr5.png", 1200, 744, L, ex, 744, { unlit: "#c9cad0" });
    },
    // ASUS TUF GAMING Z790-PLUS WIFI (608x736): Aura edge lighting on the right edge; the three ARGB headers as strips underneath.
    motherboard(d) {
      const board = zoneOf(d, "Motherboard"), heads = d.zones.filter((z) => z[0] !== "Motherboard");
      const L = [], spots = [[584, 100, 9, 58], [588, 330, 9, 54], [584, 548, 9, 44]];
      if (board) for (let j = 0; j < board[2]; j++) {
        const [x, y, , ry] = spots[j % 3];
        L.push({ i: board[1] + j, region: [sh.e(x - 6, y, 22, ry + 10)], hit: sh.e(x - 4, y, 18, ry + 6) });
      }
      let ex = board ? txt(600, 20, "Aura edge lighting", "end", 15) : "";
      heads.forEach(([name, st, c], k) => {
        const sy = 790 + k * 62, per = Math.min(c, 60);
        ex += `<text class="plbl" x="10" y="${sy - 16}" style="font-size:16px">${E(window.zoneLabel ? zoneLabel(d, name) : name)}</text>
          <rect class="Z" data-zone="${E(name)}" x="4" y="${sy - 12}" width="600" height="24" rx="12" fill="none"/>`;
        for (let j = 0; j < per; j++) ex += led(st + j, 14 + j * (580 / Math.max(1, per - 1)), sy, 4);
      });
      return photoArt("board", "tuf-z790-plus.png", 608, 736, L, ex, heads.length ? 760 + heads.length * 62 : 736);
    },
  };

  // Original picture from the device's own app (read on this PC), its lights cut to exactly where they are.
  //  G HUB: its own outline of each zone; the white light strips take the colour (multiply), the rest is untouched.
  //  SteelSeries GG: the ring's own lit pixels inside the ring band (its baked-in orange is covered first).
  //  PNY VelocityX: VelocityX's light-bar outline, split into the 3 LEDs the way VelocityX's own preview splits it.
  window.vendorArt = function (d) {
    const a = d.art; if (!a) return null;
    if (d.name === "SteelSeries Arctis 5" && a.by === "SteelSeries GG" && a.w === 329 && a.h === 500) {
      return window.mochiPhotos ? arctisPhotoPair(d, a) : ART.arctis(d);
    }
    const dark = a.blend === "screen";                // G HUB's black edition: the colour is added instead
    let defs = "", lights = "", needsMask = false;
    a.overlays.forEach((o, k) => {
      const zone = `data-zone="${E(o.zone)}" data-vled="${o.led}"`;
      if (o.type === "region") {
        defs += `<clipPath id="vc${k}">${o.clip.map((c) => `<path d="${c.d}" transform="translate(0 ${c.dy || 0}) scale(${c.scale})"/>`).join("")}</clipPath>`;
        const [x0, y0, x1, y1] = o.rect;
        let dd = `M${x0} ${y0}H${x1}V${y1}H${x0}Z`;
        if (o.hole) { const [cx, cy, r] = o.hole; dd += `M${cx - r} ${cy}a${r} ${r} 0 1 0 ${2 * r} 0a${r} ${r} 0 1 0 ${-2 * r} 0Z`; }
        lights += `<g class="V" ${zone}><path class="lit mul" d="${dd}" fill-rule="evenodd" clip-path="url(#vc${k})"/>
          <path class="hit" d="${dd}" fill-rule="evenodd" clip-path="url(#vc${k})"/></g>`;
        return;
      }
      if (o.type === "path" && o.fade) {     // G HUB's own fade splits the strips between its two zones
        const f = o.fade;
        defs += `<radialGradient id="vg${k}" gradientUnits="userSpaceOnUse" cx="${f.cx}" cy="${f.cy}" r="${f.r}">${
          f.stops.map(([off, op]) => `<stop offset="${off}" stop-color="#fff" stop-opacity="${op}"/>`).join("")}</radialGradient>
          <mask id="vm${k}" maskUnits="userSpaceOnUse" x="0" y="0" width="100000" height="100000"><circle cx="${f.cx}" cy="${f.cy}" r="${f.r}" fill="url(#vg${k})"/></mask>`;
        lights += `<g class="V" ${zone}><g transform="scale(${o.scale})"><path class="lit ${dark ? "add" : "mul"}" d="${o.d}" mask="url(#vm${k})"/>
          <path class="hit" d="${o.d}"/></g></g>`;
        return;
      }
      // SteelSeries GG ring (ellipse) or the edge of the far cup (path): a band around it, narrowed to its lit pixels
      needsMask = true;
      const shape = o.type === "ellipse" ? `<ellipse cx="${o.cx}" cy="${o.cy}" rx="${o.rx}" ry="${o.ry}"/>` : `<path d="${o.d}"/>`;
      const w = (o.ring || 8) * 2.6;
      defs += `<mask id="vb${k}" maskUnits="userSpaceOnUse" x="0" y="0" width="${a.w}" height="${a.h}" style="mask-type:alpha">${withClass(shape, "band", `fill="none" stroke="#fff" stroke-width="${w}"`)}</mask>
        <mask id="vr${k}" maskUnits="userSpaceOnUse" x="0" y="0" width="${a.w}" height="${a.h}" style="mask-type:alpha"><g mask="url(#vb${k})"><image data-mk="emit" width="${a.w}" height="${a.h}" preserveAspectRatio="none"/></g></mask>`;
      lights += `<g class="V" ${zone}><rect class="unlit" width="${a.w}" height="${a.h}" mask="url(#vr${k})"/><rect class="lit" width="${a.w}" height="${a.h}" mask="url(#vr${k})"/>
        ${withClass(shape, "hit", `fill="none" stroke-width="${w}"`)}</g>`;
    });
    if (a.halo) defs += `<mask id="vsolid" maskUnits="userSpaceOnUse" x="0" y="0" width="${a.w}" height="${a.h}" style="mask-type:alpha"><image data-mk="solid" width="${a.w}" height="${a.h}" preserveAspectRatio="none"/></mask>`;
    return `<svg class="art vendor" ${needsMask || a.halo ? `data-pic="${a.src}"` : ""} style="--unlit:#2a2b30" viewBox="0 0 ${a.w} ${a.h}" xmlns="http://www.w3.org/2000/svg">
      <defs>${defs}</defs><image class="shot" href="${a.src}" x="0" y="0" width="${a.w}" height="${a.h}"${a.halo ? ` mask="url(#vsolid)"` : ""}/>
      <g class="vlights">${lights}</g></svg><div class="artcredit">Picture from ${E(a.by)} on this PC</div>`;
  };

  window.deviceArt = function (d) {
    if (d.keys && d.keys.length) return null;                      // keyboard: drawn as HTML keys
    if (d.kind === "cooler") return ART.kraken(d);
    if (d.kind === "fans") return ART.fans(d);
    const model = deviceModelArt(d);
    // Product photos are only used for the identified model on a local install.
    if (window.mochiPhotos) {
      try { if (model) return PHOTO[model](d); }
      catch (e) { console.error(e); }
    }
    // Drawings with verified geometry remain available without the product photos.
    if (["mouse", "bungee", "mic", "arctis", "motherboard"].includes(model)) return ART[model](d);
    return ART.strip(d);
  };

  const EXACT_ART = new Map([
    ["mouse:razer basilisk v3", "mouse"],
    ["accessory:razer mouse bungee v3 chroma", "bungee"],
    ["headset:steelseries arctis 5", "arctis"],
    ["headset:logitech g733", "g733"],
    ["microphone:hyperx quadcast s", "mic"],
    ["gpu:pny rtx 4070 ti", "gpu"],
  ]);
  function deviceModelArt(d) {
    const identity = `${d.kind}:${d.name.toLowerCase()}`;
    if (identity === "motherboard:asus motherboard" && window.mochiBoard) return "motherboard";
    if ((identity === "memory:corsair vengeance rgb ddr5" || (identity === "memory:corsair ram (2 sticks)" && window.mochiVengeance))
      && d.zones.length === 2 && d.zones.every(z => z[2] === 10)) return "memory";
    return EXACT_ART.get(identity);
  }
})();
