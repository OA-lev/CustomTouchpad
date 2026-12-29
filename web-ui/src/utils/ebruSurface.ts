// Yalnızca sol ray (nav-rail) için tek seferlik, düşük opaklıklı mineral pigment yıkaması (%0 boşta CPU/GPU).
export function paintRailEbru(canvas: HTMLCanvasElement, theme: "dark" | "light"): void {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(48, Math.round(rect.width));
  const h = Math.max(320, Math.round(rect.height));
  const dpr = Math.min(window.devicePixelRatio || 1, 2);

  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);

  const ctx = canvas.getContext("2d");
  if (!ctx) return;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const isLight = theme === "light";

  // Üst uçta hafif Lahor Çividi + Firuze Oksit yayılımı
  const topGrad = ctx.createRadialGradient(w * 0.28, h * 0.06, 4, w * 0.42, h * 0.14, h * 0.34);
  topGrad.addColorStop(0, isLight ? "rgba(38, 92, 130, 0.14)" : "rgba(84, 155, 184, 0.22)");
  topGrad.addColorStop(0.55, isLight ? "rgba(40, 142, 158, 0.06)" : "rgba(40, 142, 158, 0.09)");
  topGrad.addColorStop(1, "rgba(0, 0, 0, 0)");
  ctx.fillStyle = topGrad;
  ctx.fillRect(0, 0, w, h * 0.5);

  // Alt uçta çok yumuşak Zırnık Safranı + Firuze akışı
  const botGrad = ctx.createRadialGradient(w * 0.72, h * 0.94, 4, w * 0.45, h * 0.86, h * 0.36);
  botGrad.addColorStop(0, isLight ? "rgba(173, 107, 14, 0.11)" : "rgba(217, 145, 30, 0.15)");
  botGrad.addColorStop(0.5, isLight ? "rgba(22, 95, 110, 0.05)" : "rgba(22, 95, 110, 0.10)");
  botGrad.addColorStop(1, "rgba(0, 0, 0, 0)");
  ctx.fillStyle = botGrad;
  ctx.fillRect(0, h * 0.5, w, h * 0.5);
}

function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a |= 0;
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// Süreklilik taşıyan, düşük kontrastlı ve yumuşak geçişli mineral ebru nehri (%0 boşta CPU/GPU).
export function paintEbruRiver(canvas: HTMLCanvasElement, theme: "dark" | "light", seed: number): void {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(80, Math.round(rect.width));
  const h = Math.max(120, Math.round(rect.height));
  const dpr = Math.min(window.devicePixelRatio || 1, 2);

  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);

  const ctx = canvas.getContext("2d");
  if (!ctx) return;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const rng = mulberry32(seed);
  const isLight = theme === "light";

  const palette = isLight
    ? [
        [38, 92, 130],  // Lahor Çividi
        [40, 142, 158], // Firuze Oksit
        [173, 107, 14], // Zırnık Safranı
        [162, 96, 72]   // Yumuşak Aşı/Toprak
      ]
    : [
        [84, 155, 184], // Lahor Çividi
        [48, 150, 166], // Firuze Oksit
        [217, 145, 30], // Zırnık Safranı
        [184, 114, 86]  // Yumuşak Aşı/Toprak
      ];

  const streamCount = 3;
  ctx.save();
  // Hafif kenar yumuşatması: blokların arasındaki boşluklarda ebru kıvrımının şekli ve akışı net seçilir.
  ctx.filter = "blur(1.6px)";
  ctx.lineCap = "round";
  ctx.lineJoin = "round";

  for (let i = 0; i < streamCount; i++) {
    const baseRgb = palette[Math.floor(rng() * palette.length)];
    const veinRgb = palette[(Math.floor(rng() * palette.length) + i + 1) % palette.length];
    const alpha = isLight ? 0.13 + rng() * 0.07 : 0.16 + rng() * 0.08;
    const veinAlpha = isLight ? 0.18 + rng() * 0.08 : 0.22 + rng() * 0.08;
    const mainWidth = Math.max(18, w * (0.14 + rng() * 0.10));
    const veinWidth = Math.max(5, w * (0.025 + rng() * 0.03));

    const startX = w * (0.12 + rng() * 0.76);
    const cp1X = w * (0.04 + rng() * 0.92);
    const cp2X = w * (0.04 + rng() * 0.92);
    const endX = w * (0.12 + rng() * 0.76);

    const cp1Y = h * (0.20 + rng() * 0.22);
    const cp2Y = h * (0.56 + rng() * 0.24);

    // Ana kıvrımlı akış şeridi (uçlarda hafif sönümlü)
    const grad = ctx.createLinearGradient(0, 0, 0, h);
    grad.addColorStop(0, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${(alpha * 0.55).toFixed(3)})`);
    grad.addColorStop(0.5, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${alpha.toFixed(3)})`);
    grad.addColorStop(1, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${(alpha * 0.65).toFixed(3)})`);

    ctx.strokeStyle = grad;
    ctx.lineWidth = mainWidth;
    ctx.beginPath();
    ctx.moveTo(startX, -24);
    ctx.bezierCurveTo(cp1X, cp1Y, cp2X, cp2Y, endX, h + 24);
    ctx.stroke();

    // Kenarından/içinden süzülen ince damar şeridi
    const offset = (rng() > 0.5 ? 1 : -1) * (mainWidth * (0.28 + rng() * 0.22));
    const veinGrad = ctx.createLinearGradient(0, 0, 0, h);
    veinGrad.addColorStop(0, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, ${(veinAlpha * 0.55).toFixed(3)})`);
    veinGrad.addColorStop(0.5, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, ${veinAlpha.toFixed(3)})`);
    veinGrad.addColorStop(1, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, ${(veinAlpha * 0.65).toFixed(3)})`);

    ctx.strokeStyle = veinGrad;
    ctx.lineWidth = veinWidth;
    ctx.beginPath();
    ctx.moveTo(startX + offset, -24);
    ctx.bezierCurveTo(cp1X - offset * 0.6, cp1Y, cp2X + offset * 0.85, cp2Y, endX - offset * 0.4, h + 24);
    ctx.stroke();

    // İnce ikincil paralel tarak/dalga çizgisi (ebru damarı hissi)
    const combOffset = -offset * 0.55;
    ctx.strokeStyle = `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${(veinAlpha * 0.5).toFixed(3)})`;
    ctx.lineWidth = Math.max(2, veinWidth * 0.36);
    ctx.beginPath();
    ctx.moveTo(startX + combOffset, -24);
    ctx.bezierCurveTo(cp1X + combOffset * 0.45, cp1Y + 8, cp2X - combOffset * 0.7, cp2Y - 8, endX + combOffset * 0.5, h + 24);
    ctx.stroke();
  }

  ctx.restore();
}

function hashFlowSignature(sig: string): number {
  let h = 2166136261 >>> 0;
  for (let i = 0; i < sig.length; i++) {
    h ^= sig.charCodeAt(i);
    h = Math.imul(h, 16777619) >>> 0;
  }
  return h || 1;
}

// Makro editörü tuvali için akış imzasına duyarlı, çok yumuşak ve düşük kontrastlı ortam dokusu (%0 boşta CPU/GPU).
export function paintMacroCanvasAmbient(
  canvas: HTMLCanvasElement,
  theme: "dark" | "light",
  flowSignature: string
): void {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(80, Math.round(rect.width));
  const h = Math.max(120, Math.round(rect.height));
  const dpr = Math.min(window.devicePixelRatio || 1, 2);

  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);

  const ctx = canvas.getContext("2d");
  if (!ctx) return;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const rng = mulberry32(hashFlowSignature(flowSignature));
  const isLight = theme === "light";

  const palette = isLight
    ? [
        [38, 92, 130],
        [40, 142, 158],
        [152, 108, 60],
        [92, 110, 142]
      ]
    : [
        [84, 155, 184],
        [48, 150, 166],
        [192, 138, 68],
        [124, 146, 178]
      ];

  ctx.save();
  ctx.filter = "blur(22px)";

  for (let i = 0; i < 3; i++) {
    const rgb = palette[Math.floor(rng() * palette.length)];
    const alpha = isLight ? 0.024 + rng() * 0.018 : 0.032 + rng() * 0.020;
    const cx = w * (0.14 + rng() * 0.72);
    const cy = h * ((i + 0.5) / 3 + (rng() - 0.5) * 0.16);
    const radius = Math.max(160, Math.min(w, h) * (0.48 + rng() * 0.28));

    const grad = ctx.createRadialGradient(cx, cy, 8, cx, cy, radius);
    grad.addColorStop(0, `rgba(${rgb[0]}, ${rgb[1]}, ${rgb[2]}, ${alpha.toFixed(3)})`);
    grad.addColorStop(0.55, `rgba(${rgb[0]}, ${rgb[1]}, ${rgb[2]}, ${(alpha * 0.4).toFixed(3)})`);
    grad.addColorStop(1, "rgba(0, 0, 0, 0)");

    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, w, h);
  }

  ctx.restore();
}

const TP_EBRU_BLOCK_SELECTOR =
  ".tp-region-cell, .tp-edge-top, .tp-edge-left, .tp-edge-right, .tp-edge-bottom, .tp-clickpad-btn, .tp-inner-chip, .tp-hybrid-board";

// Yalnızca Touchpad Haritası'nın tıklanabilir bloklarının arkasına kırpılmış, seyrek ve dağınık Ebru izleri (%0 boşta CPU/GPU).
export function paintTouchpadEbru(
  canvas: HTMLCanvasElement,
  host: HTMLElement,
  theme: "dark" | "light",
  seed: number
): void {
  const hostRect = host.getBoundingClientRect();
  const w = Math.max(80, Math.round(hostRect.width));
  const h = Math.max(80, Math.round(hostRect.height));
  const dpr = Math.min(window.devicePixelRatio || 1, 2);

  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);

  const ctx = canvas.getContext("2d");
  if (!ctx) return;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const blocks = host.querySelectorAll<HTMLElement>(TP_EBRU_BLOCK_SELECTOR);
  if (blocks.length === 0) return;

  ctx.save();
  ctx.beginPath();
  for (let i = 0; i < blocks.length; i++) {
    const el = blocks[i];
    const r = el.getBoundingClientRect();
    const x = r.left - hostRect.left + 1;
    const y = r.top - hostRect.top + 1;
    const bw = r.width - 2;
    const bh = r.height - 2;
    if (bw <= 2 || bh <= 2) continue;
    const parsedRadius = parseFloat(window.getComputedStyle(el).borderTopLeftRadius) || 0;
    const radius = Math.max(0, Math.min(parsedRadius - 1, bw / 2, bh / 2));
    if (typeof ctx.roundRect === "function") {
      ctx.roundRect(x, y, bw, bh, radius);
    } else {
      ctx.rect(x, y, bw, bh);
    }
  }
  ctx.clip();

  const rng = mulberry32(seed);
  const isLight = theme === "light";

  const palette = isLight
    ? [
        [38, 92, 130],  // Lahor Çividi
        [40, 142, 158], // Firuze Oksit
        [173, 107, 14], // Zırnık Safranı
        [162, 96, 72]   // Yumuşak Aşı/Toprak
      ]
    : [
        [84, 155, 184], // Lahor Çividi
        [48, 150, 166], // Firuze Oksit
        [217, 145, 30], // Zırnık Safranı
        [184, 114, 86]  // Yumuşak Aşı/Toprak
      ];

  // 5 ayrı bölgeye dağıtılmış, birbirine yığılmayan seyrek ve yumuşak mineral ebru izleri
  const zones: [number, number][] = [
    [0.14, 0.22],
    [0.84, 0.18],
    [0.48, 0.44],
    [0.18, 0.80],
    [0.82, 0.78]
  ];

  ctx.lineCap = "round";
  ctx.lineJoin = "round";

  const span = Math.max(w, h);
  for (let i = 0; i < zones.length; i++) {
    const [zx, zy] = zones[i];
    const cx = w * (zx + (rng() - 0.5) * 0.14);
    const cy = h * (zy + (rng() - 0.5) * 0.16);
    const angle = rng() * Math.PI * 2;
    const len = span * (0.20 + rng() * 0.18);
    const dx = Math.cos(angle) * len * 0.5;
    const dy = Math.sin(angle) * len * 0.5;
    const nx = -Math.sin(angle);
    const ny = Math.cos(angle);
    const bend = len * (0.24 + rng() * 0.24) * (rng() > 0.5 ? 1 : -1);

    const x0 = cx - dx;
    const y0 = cy - dy;
    const x1 = cx + dx;
    const y1 = cy + dy;
    const cp1x = cx - dx * 0.35 + nx * bend;
    const cp1y = cy - dy * 0.35 + ny * bend;
    const cp2x = cx + dx * 0.35 - nx * bend * 0.75;
    const cp2y = cy + dy * 0.35 - ny * bend * 0.75;

    const baseIdx = Math.floor(rng() * palette.length);
    const baseRgb = palette[baseIdx];
    const veinRgb = palette[(baseIdx + 1 + Math.floor(rng() * (palette.length - 1))) % palette.length];

    const mainAlpha = isLight ? 0.36 + rng() * 0.16 : 0.42 + rng() * 0.16;
    const veinAlpha = isLight ? 0.38 + rng() * 0.16 : 0.44 + rng() * 0.16;
    const mainWidth = 18 + rng() * 16;
    const veinWidth = 5 + rng() * 5;

    // Ana yumuşak şerit
    ctx.filter = "blur(6px)";
    const mainGrad = ctx.createLinearGradient(x0, y0, x1, y1);
    mainGrad.addColorStop(0, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, 0)`);
    mainGrad.addColorStop(0.3, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${mainAlpha.toFixed(3)})`);
    mainGrad.addColorStop(0.7, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, ${(mainAlpha * 0.9).toFixed(3)})`);
    mainGrad.addColorStop(1, `rgba(${baseRgb[0]}, ${baseRgb[1]}, ${baseRgb[2]}, 0)`);

    ctx.strokeStyle = mainGrad;
    ctx.lineWidth = mainWidth;
    ctx.beginPath();
    ctx.moveTo(x0, y0);
    ctx.bezierCurveTo(cp1x, cp1y, cp2x, cp2y, x1, y1);
    ctx.stroke();

    // İnce karşıt damar şeridi
    const off = (rng() > 0.5 ? 1 : -1) * (mainWidth * (0.28 + rng() * 0.24));
    ctx.filter = "blur(2.5px)";
    const veinGrad = ctx.createLinearGradient(x0, y0, x1, y1);
    veinGrad.addColorStop(0, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, 0)`);
    veinGrad.addColorStop(0.35, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, ${veinAlpha.toFixed(3)})`);
    veinGrad.addColorStop(0.7, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, ${(veinAlpha * 0.85).toFixed(3)})`);
    veinGrad.addColorStop(1, `rgba(${veinRgb[0]}, ${veinRgb[1]}, ${veinRgb[2]}, 0)`);

    ctx.strokeStyle = veinGrad;
    ctx.lineWidth = veinWidth;
    ctx.beginPath();
    ctx.moveTo(x0 + nx * off, y0 + ny * off);
    ctx.bezierCurveTo(
      cp1x - nx * off * 0.55,
      cp1y - ny * off * 0.55,
      cp2x + nx * off * 0.8,
      cp2y + ny * off * 0.8,
      x1 - nx * off * 0.35,
      y1 - ny * off * 0.35
    );
    ctx.stroke();

    // Seyrek radyal pigment dağılımı (bir uçta hafif leke)
    if (rng() > 0.35) {
      const washRgb = rng() > 0.5 ? baseRgb : veinRgb;
      const wx = rng() > 0.5 ? x0 + dx * 0.25 : x1 - dx * 0.25;
      const wy = rng() > 0.5 ? y0 + dy * 0.25 : y1 - dy * 0.25;
      const wr = 26 + rng() * 22;
      const wAlpha = mainAlpha * 0.65;
      ctx.filter = "blur(4px)";
      const rad = ctx.createRadialGradient(wx, wy, 2, wx, wy, wr);
      rad.addColorStop(0, `rgba(${washRgb[0]}, ${washRgb[1]}, ${washRgb[2]}, ${wAlpha.toFixed(3)})`);
      rad.addColorStop(1, `rgba(${washRgb[0]}, ${washRgb[1]}, ${washRgb[2]}, 0)`);
      ctx.fillStyle = rad;
      ctx.beginPath();
      ctx.arc(wx, wy, wr, 0, Math.PI * 2);
      ctx.fill();
    }
  }

  ctx.restore();
}
