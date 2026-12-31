export interface RawPoint {
  x: number;
  y: number;
  id: number;
}

export type ThemeMode = "dark" | "light";
export type RenderLOD = "hero" | "badge";

interface SamplePoint {
  x: number;
  y: number;
  tx: number;
  ty: number;
  s: number;
  curv: number;
  cusp: boolean;
}

interface Palette {
  bleed: string;
  inkStart: [number, number, number];
  inkMid: [number, number, number];
  inkEnd: [number, number, number];
  veinA: [number, number, number];
  veinB: [number, number, number];
  poolColor: string;
  sealColor: string;
  sealHalo: string;
}

const PALETTES: Record<ThemeMode, Palette> = {
  dark: {
    bleed: "rgba(212, 163, 94, 0.13)",
    inkStart: [242, 236, 225],
    inkMid: [220, 210, 192],
    inkEnd: [168, 155, 134],
    veinA: [212, 163, 94],
    veinB: [143, 106, 52],
    poolColor: "rgba(255, 249, 238, 0.22)",
    sealColor: "#D4A35E",
    sealHalo: "#0B0A09"
  },
  light: {
    bleed: "rgba(122, 104, 82, 0.16)",
    inkStart: [23, 20, 17],
    inkMid: [36, 31, 26],
    inkEnd: [78, 69, 59],
    veinA: [27, 90, 110],
    veinB: [154, 92, 8],
    poolColor: "rgba(12, 10, 8, 0.30)",
    sealColor: "#9A5C08",
    sealHalo: "#EDE5D6"
  }
};

const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, v));
const lerp = (a: number, b: number, t: number) => a + (b - a) * t;
const dist = (ax: number, ay: number, bx: number, by: number) => Math.hypot(bx - ax, by - ay);

function hash2D(ix: number, iy: number): number {
  let n = (ix * 374761393 + iy * 668265263) ^ 0x5bf03635;
  n = Math.imul(n ^ (n >>> 13), 1274126177);
  return ((n ^ (n >>> 16)) >>> 0) / 4294967295;
}

function valueNoise2D(x: number, y: number): number {
  const ix = Math.floor(x);
  const iy = Math.floor(y);
  const fx = x - ix;
  const fy = y - iy;
  const ux = fx * fx * (3 - 2 * fx);
  const uy = fy * fy * (3 - 2 * fy);
  const a = hash2D(ix, iy);
  const b = hash2D(ix + 1, iy);
  const c = hash2D(ix, iy + 1);
  const d = hash2D(ix + 1, iy + 1);
  return lerp(lerp(a, b, ux), lerp(c, d, ux), uy);
}

function fbm2D(x: number, y: number, octaves = 3): number {
  let sum = 0;
  let amp = 0.5;
  let freq = 1;
  for (let i = 0; i < octaves; i++) {
    sum += amp * valueNoise2D(x * freq, y * freq);
    freq *= 2.03;
    amp *= 0.5;
  }
  return sum;
}

export function normalizeGestureStrokes(
  raw: RawPoint[],
  size: number,
  lod: RenderLOD = "hero"
): Array<Array<{ x: number; y: number }>> {
  return normalizeStrokes(raw, size, lod === "badge" ? 0.14 : 0.16);
}

function normalizeStrokes(
  raw: RawPoint[],
  size: number,
  paddingRatio: number
): Array<Array<{ x: number; y: number }>> {
  const byId = new Map<number, Array<{ x: number; y: number }>>();
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;

  for (const p of raw) {
    if (!byId.has(p.id)) byId.set(p.id, []);
    byId.get(p.id)!.push({ x: p.x, y: p.y });
    if (p.x < minX) minX = p.x;
    if (p.y < minY) minY = p.y;
    if (p.x > maxX) maxX = p.x;
    if (p.y > maxY) maxY = p.y;
  }

  if (!Number.isFinite(minX)) return [];

  const w = Math.max(maxX - minX, 1e-4);
  const h = Math.max(maxY - minY, 1e-4);
  const pad = size * paddingRatio;
  const scale = (size - pad * 2) / Math.max(w, h);
  const ox = (size - w * scale) * 0.5 - minX * scale;
  const oy = (size - h * scale) * 0.5 - minY * scale;

  return Array.from(byId.values()).map((pts) =>
    pts.map((p) => ({ x: p.x * scale + ox, y: p.y * scale + oy }))
  );
}

function evalCentripetalCR(
  p0: { x: number; y: number },
  p1: { x: number; y: number },
  p2: { x: number; y: number },
  p3: { x: number; y: number },
  steps: number
): Array<{ x: number; y: number }> {
  const dt = (a: { x: number; y: number }, b: { x: number; y: number }) =>
    Math.pow(Math.max(dist(a.x, a.y, b.x, b.y), 1e-4), 0.5);

  const t0 = 0;
  const t1 = t0 + dt(p0, p1);
  const t2 = t1 + dt(p1, p2);
  const t3 = t2 + dt(p2, p3);
  const out: Array<{ x: number; y: number }> = [];

  for (let i = 0; i < steps; i++) {
    const t = lerp(t1, t2, i / steps);
    const mixPt = (a: { x: number; y: number }, b: { x: number; y: number }, ta: number, tb: number) => {
      const k = (t - ta) / Math.max(tb - ta, 1e-6);
      return { x: lerp(a.x, b.x, k), y: lerp(a.y, b.y, k) };
    };
    const A1 = mixPt(p0, p1, t0, t1);
    const A2 = mixPt(p1, p2, t1, t2);
    const A3 = mixPt(p2, p3, t2, t3);
    const B1 = mixPt(A1, A2, t0, t2);
    const B2 = mixPt(A2, A3, t1, t3);
    out.push(mixPt(B1, B2, t1, t2));
  }
  return out;
}

function preprocessAndResample(pts: Array<{ x: number; y: number }>, size: number): SamplePoint[] {
  if (pts.length === 0) return [];
  const filtered: Array<{ x: number; y: number }> = [pts[0]];
  const minGap = Math.max(1.5, size * 0.008);
  for (let i = 1; i < pts.length; i++) {
    const prev = filtered[filtered.length - 1];
    if (dist(prev.x, prev.y, pts[i].x, pts[i].y) >= minGap || i === pts.length - 1) {
      filtered.push(pts[i]);
    }
  }
  if (filtered.length < 2) return [];

  // Sharp corner detection (> 30 deg)
  const cuspIdx = new Set<number>([0, filtered.length - 1]);
  const cosThresh = Math.cos((30 * Math.PI) / 180);
  for (let i = 1; i < filtered.length - 1; i++) {
    const a = filtered[i - 1];
    const b = filtered[i];
    const c = filtered[i + 1];
    const v1x = b.x - a.x;
    const v1y = b.y - a.y;
    const v2x = c.x - b.x;
    const v2y = c.y - b.y;
    const l1 = Math.hypot(v1x, v1y) || 1;
    const l2 = Math.hypot(v2x, v2y) || 1;
    const dot = (v1x * v2x + v1y * v2y) / (l1 * l2);
    if (dot < cosThresh) cuspIdx.add(i);
  }

  const splits = Array.from(cuspIdx).sort((a, b) => a - b);
  const dense: Array<{ x: number; y: number; cusp: boolean }> = [];

  for (let seg = 0; seg < splits.length - 1; seg++) {
    const sub = filtered.slice(splits[seg], splits[seg + 1] + 1);
    const smooth = sub.map((p, idx) => {
      if (idx === 0 || idx === sub.length - 1) return p;
      return {
        x: 0.25 * sub[idx - 1].x + 0.5 * p.x + 0.25 * sub[idx + 1].x,
        y: 0.25 * sub[idx - 1].y + 0.5 * p.y + 0.25 * sub[idx + 1].y
      };
    });

    for (let i = 0; i < smooth.length - 1; i++) {
      const p0 = smooth[Math.max(0, i - 1)];
      const p1 = smooth[i];
      const p2 = smooth[i + 1];
      const p3 = smooth[Math.min(smooth.length - 1, i + 2)];
      const steps = Math.max(4, Math.ceil(dist(p1.x, p1.y, p2.x, p2.y) / (size * 0.005)));
      const ptsCR = evalCentripetalCR(p0, p1, p2, p3, steps);
      for (let k = 0; k < ptsCR.length; k++) {
        dense.push({ ...ptsCR[k], cusp: k === 0 && i === 0 && seg > 0 });
      }
    }
  }
  const lastPt = filtered[filtered.length - 1];
  dense.push({ x: lastPt.x, y: lastPt.y, cusp: false });

  const arc: number[] = [0];
  for (let i = 1; i < dense.length; i++) {
    arc.push(arc[i - 1] + dist(dense[i - 1].x, dense[i - 1].y, dense[i].x, dense[i].y));
  }
  const totalLen = arc[arc.length - 1];
  if (totalLen < 1e-3) return [];

  const isClosedLoop = dist(dense[0].x, dense[0].y, lastPt.x, lastPt.y) < size * 0.12 && totalLen > size * 0.4;
  const maxArc = isClosedLoop ? totalLen * 0.945 : totalLen;

  const stepLen = Math.max(1.0, size * 0.0045);
  const count = Math.max(12, Math.floor(maxArc / stepLen));
  const resampled: SamplePoint[] = [];
  let j = 0;

  for (let i = 0; i <= count; i++) {
    const target = (i / count) * maxArc;
    while (j < arc.length - 2 && arc[j + 1] < target) j++;
    const segLen = Math.max(arc[j + 1] - arc[j], 1e-6);
    const t = (target - arc[j]) / segLen;
    resampled.push({
      x: lerp(dense[j].x, dense[j + 1].x, t),
      y: lerp(dense[j].y, dense[j + 1].y, t),
      tx: 1,
      ty: 0,
      s: i / count,
      curv: 0,
      cusp: dense[j].cusp && t < 0.25
    });
  }

  for (let i = 0; i < resampled.length; i++) {
    const a = resampled[Math.max(0, i - 1)];
    const b = resampled[Math.min(resampled.length - 1, i + 1)];
    const dx = b.x - a.x;
    const dy = b.y - a.y;
    const len = Math.hypot(dx, dy) || 1;
    resampled[i].tx = dx / len;
    resampled[i].ty = dy / len;
  }
  for (let i = 1; i < resampled.length - 1; i++) {
    const dtx = resampled[i + 1].tx - resampled[i - 1].tx;
    const dty = resampled[i + 1].ty - resampled[i - 1].ty;
    resampled[i].curv = Math.hypot(dtx, dty) / (2 * stepLen);
  }
  return resampled;
}

function intersectLines(
  p1: [number, number],
  d1: [number, number],
  p2: [number, number],
  d2: [number, number]
): [number, number] | null {
  const denom = d1[0] * d2[1] - d1[1] * d2[0];
  if (Math.abs(denom) < 1e-5) return null;
  const dx = p2[0] - p1[0];
  const dy = p2[1] - p1[1];
  const t = (dx * d2[1] - dy * d2[0]) / denom;
  return [p1[0] + d1[0] * t, p1[1] + d1[1] * t];
}

// Normal-offset envelope with 42% lower bias and sharp beveled corners
function buildBevelCalligraphyPolygon(
  samples: SamplePoint[],
  size: number,
  lod: RenderLOD,
  nibAngleDeg: number
): Array<[number, number]> {
  const nibRad = (nibAngleDeg * Math.PI) / 180;
  const ux = Math.cos(nibRad);
  const uy = Math.sin(nibRad);

  const baseRadius = lod === "badge" ? size * 0.056 : size * 0.044;
  const endTaperStart = lod === "badge" ? 0.8 : 0.72;

  const left: Array<[number, number]> = [];
  const right: Array<[number, number]> = [];

  const getRadius = (p: SamplePoint) => {
    const endFactor =
      p.s > endTaperStart
        ? Math.max(0.03, 1 - Math.pow((p.s - endTaperStart) / (1 - endTaperStart), 2.1))
        : 1.0;
    const cross = Math.abs(p.tx * uy - p.ty * ux);
    return baseRadius * (0.42 + 0.58 * cross) * endFactor;
  };

  for (let i = 0; i < samples.length; i++) {
    const p = samples[i];
    const r = getRadius(p);

    if (i > 0 && i < samples.length - 1) {
      const prev = samples[i - 1];
      const next = samples[i + 1];
      const d1x = p.x - prev.x;
      const d1y = p.y - prev.y;
      const d2x = next.x - p.x;
      const d2y = next.y - p.y;
      const l1 = Math.hypot(d1x, d1y) || 1;
      const l2 = Math.hypot(d2x, d2y) || 1;
      const t1x = d1x / l1;
      const t1y = d1y / l1;
      const t2x = d2x / l2;
      const t2y = d2y / l2;
      const dot = clamp(t1x * t2x + t1y * t2y, -1, 1);

      if (dot < Math.cos((30 * Math.PI) / 180)) {
        const n1x = -t1y;
        const n1y = t1x;
        const n2x = -t2y;
        const n2y = t2x;
        const crossTurn = t1x * t2y - t1y * t2x;

        const l1Pt: [number, number] = [p.x + n1x * r, p.y + n1y * r];
        const l2Pt: [number, number] = [p.x + n2x * r, p.y + n2y * r];
        const r1Pt: [number, number] = [p.x - n1x * r, p.y - n1y * r];
        const r2Pt: [number, number] = [p.x - n2x * r, p.y - n2y * r];

        if (crossTurn > 0) {
          const inner = intersectLines(l1Pt, [t1x, t1y], l2Pt, [t2x, t2y]);
          left.push(inner ?? l1Pt);
          right.push(r1Pt, r2Pt);
        } else {
          const inner = intersectLines(r1Pt, [t1x, t1y], r2Pt, [t2x, t2y]);
          left.push(l1Pt, l2Pt);
          right.push(inner ?? r1Pt);
        }
        continue;
      }
    }

    const nx = -p.ty;
    const ny = p.tx;
    left.push([p.x + nx * r, p.y + ny * r]);
    right.push([p.x - nx * r, p.y - ny * r]);
  }

  return [...left, ...right.reverse()];
}

function tracePolygon(ctx: CanvasRenderingContext2D, poly: Array<[number, number]>) {
  if (poly.length < 3) return;
  ctx.beginPath();
  ctx.moveTo(poly[0][0], poly[0][1]);
  for (let i = 1; i < poly.length; i++) {
    ctx.lineTo(poly[i][0], poly[i][1]);
  }
  ctx.closePath();
}

// Per-pixel ImageData FBM with Lu et al. closed-form tine-line marbling advection
function paintAdvectedMineralLayer(
  ctx: CanvasRenderingContext2D,
  size: number,
  allSamples: SamplePoint[][],
  palette: Palette
) {
  const img = ctx.getImageData(0, 0, size, size);
  const data = img.data;

  const tines: Array<{ x: number; y: number; tx: number; ty: number; s: number }> = [];
  for (const stroke of allSamples) {
    for (let i = 0; i < stroke.length; i += 6) {
      const p = stroke[i];
      tines.push({ x: p.x, y: p.y, tx: p.tx, ty: p.ty, s: p.s });
    }
  }

  const alphaPull = size * 0.055;
  const lambda = size * 0.032;
  const invScale = 1 / (size * 0.09);

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const idx = (y * size + x) * 4;
      if (data[idx + 3] === 0) continue;

      let px = x;
      let py = y;
      let nearestDistSq = Infinity;
      let nearestS = 0.5;

      for (let k = tines.length - 1; k >= 0; k--) {
        const t = tines[k];
        const dx = px - t.x;
        const dy = py - t.y;
        const dSq = dx * dx + dy * dy;
        if (dSq < nearestDistSq) {
          nearestDistSq = dSq;
          nearestS = t.s;
        }
        if (dSq > size * size * 0.06) continue;
        const dPerp = Math.abs(dx * -t.ty + dy * t.tx);
        const shift = ((alphaPull * lambda) / (dPerp + lambda)) * Math.exp(-dSq / (size * size * 0.012));
        px -= t.tx * shift;
        py -= t.ty * shift;
      }

      const warp = fbm2D(px * invScale, py * invScale, 3);
      const ridge = Math.abs(Math.sin(px * 0.045 + py * 0.032 + warp * 5.2));
      const veinMask = Math.pow(clamp(1 - ridge, 0, 1), 4.5);
      const secondaryVein = Math.pow(clamp(1 - Math.abs(Math.cos(warp * 7.5)), 0, 1), 6.0);

      const baseR =
        nearestS < 0.5
          ? lerp(palette.inkStart[0], palette.inkMid[0], nearestS * 2)
          : lerp(palette.inkMid[0], palette.inkEnd[0], (nearestS - 0.5) * 2);
      const baseG =
        nearestS < 0.5
          ? lerp(palette.inkStart[1], palette.inkMid[1], nearestS * 2)
          : lerp(palette.inkMid[1], palette.inkEnd[1], (nearestS - 0.5) * 2);
      const baseB =
        nearestS < 0.5
          ? lerp(palette.inkStart[2], palette.inkMid[2], nearestS * 2)
          : lerp(palette.inkMid[2], palette.inkEnd[2], (nearestS - 0.5) * 2);

      let r = lerp(baseR, palette.veinA[0], veinMask * 0.62);
      let g = lerp(baseG, palette.veinA[1], veinMask * 0.62);
      let b = lerp(baseB, palette.veinA[2], veinMask * 0.62);

      r = lerp(r, palette.veinB[0], secondaryVein * 0.35);
      g = lerp(g, palette.veinB[1], secondaryVein * 0.35);
      b = lerp(b, palette.veinB[2], secondaryVein * 0.35);

      const tooth = (hash2D(x, y) - 0.5) * 14;
      data[idx] = clamp(r + tooth, 0, 255);
      data[idx + 1] = clamp(g + tooth, 0, 255);
      data[idx + 2] = clamp(b + tooth, 0, 255);
    }
  }
  ctx.putImageData(img, 0, 0);
}

export function renderSignatureGestureV3(
  rawPoints: RawPoint[],
  options: { size: number; theme: ThemeMode; lod: RenderLOD; nibAngleDeg?: number }
): HTMLCanvasElement {
  const { size, theme, lod, nibAngleDeg = 38 } = options;
  const palette = PALETTES[theme];

  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const ctx = canvas.getContext("2d", { willReadFrequently: true });
  if (!ctx) return canvas;

  const validPoints = rawPoints.filter((p) => Number.isFinite(p.x) && Number.isFinite(p.y));
  if (validPoints.length === 0) return canvas;

  const strokes = normalizeStrokes(validPoints, size, lod === "badge" ? 0.14 : 0.16);
  const allSamples = strokes.map((s) => preprocessAndResample(s, size)).filter((s) => s.length > 0);
  if (allSamples.length === 0) return canvas;

  const polygons = allSamples.map((s) => buildBevelCalligraphyPolygon(s, size, lod, nibAngleDeg));

  const inkCanvas = document.createElement("canvas");
  inkCanvas.width = size;
  inkCanvas.height = size;
  const inkCtx = inkCanvas.getContext("2d", { willReadFrequently: true });
  if (!inkCtx) return canvas;

  polygons.forEach((poly, idx) => {
    inkCtx.save();
    inkCtx.globalAlpha = idx === 0 ? 1.0 : Math.max(0.72, 1.0 - idx * 0.12);
    inkCtx.fillStyle = "#FFFFFF";
    tracePolygon(inkCtx, poly);
    inkCtx.fill("nonzero");
    inkCtx.restore();
  });

  if (lod === "hero") {
    paintAdvectedMineralLayer(inkCtx, size, allSamples, palette);

    // Dry-brush bristle split over the final 25%
    inkCtx.save();
    inkCtx.globalCompositeOperation = "destination-out";
    for (const samples of allSamples) {
      for (const bOff of [-0.55, -0.18, 0.22, 0.58]) {
        inkCtx.beginPath();
        let started = false;
        for (const p of samples) {
          if (p.s < 0.75) continue;
          const dryT = (p.s - 0.75) / 0.25;
          const nx = -p.ty;
          const ny = p.tx;
          const spread = size * 0.02 * bOff * (1 - dryT * 0.65);
          const bx = p.x + nx * spread;
          const by = p.y + ny * spread;
          if (!started) {
            inkCtx.moveTo(bx, by);
            started = true;
          } else {
            inkCtx.lineTo(bx, by);
          }
        }
        inkCtx.strokeStyle = "rgba(0,0,0,0.42)";
        inkCtx.lineWidth = Math.max(0.8, size * 0.003);
        inkCtx.lineCap = "round";
        inkCtx.stroke();
      }
    }
    inkCtx.restore();
  } else {
    inkCtx.save();
    inkCtx.globalCompositeOperation = "source-atop";
    const first = allSamples[0][0];
    const last = allSamples[0][allSamples[0].length - 1];
    const g = inkCtx.createLinearGradient(first.x, first.y, last.x, last.y);
    g.addColorStop(0, `rgb(${palette.inkStart.join(",")})`);
    g.addColorStop(0.75, `rgb(${palette.inkMid.join(",")})`);
    g.addColorStop(1, `rgb(${palette.inkEnd.join(",")})`);
    inkCtx.fillStyle = g;
    inkCtx.fillRect(0, 0, size, size);
    inkCtx.restore();
  }

  if (lod === "hero") {
    ctx.save();
    ctx.filter = `blur(${Math.max(1.2, size * 0.0045)}px)`;
    ctx.fillStyle = palette.bleed;
    for (const poly of polygons) {
      tracePolygon(ctx, poly);
      ctx.fill("nonzero");
    }
    ctx.restore();
  }

  ctx.drawImage(inkCanvas, 0, 0);

  // Starting focal dot
  const origin = allSamples[0][0];
  const sealR = lod === "badge" ? size * 0.036 : size * 0.016;
  ctx.save();
  ctx.beginPath();
  ctx.arc(origin.x, origin.y, sealR * 1.45, 0, Math.PI * 2);
  ctx.fillStyle = palette.sealHalo;
  ctx.fill();

  ctx.beginPath();
  ctx.arc(origin.x, origin.y, sealR, 0, Math.PI * 2);
  ctx.fillStyle = palette.sealColor;
  ctx.fill();
  ctx.restore();

  return canvas;
}

const MAX_CACHE = 48;
const signatureCache = new Map<string, HTMLCanvasElement>();

function hashPoints(points: RawPoint[]): string {
  let h = 2166136261 >>> 0;
  for (let i = 0; i < points.length; i++) {
    const p = points[i];
    if (!Number.isFinite(p.x) || !Number.isFinite(p.y)) continue;
    const xq = Math.round(p.x * 1000);
    const yq = Math.round(p.y * 1000);
    h ^= xq & 0xffff;
    h = Math.imul(h, 16777619) >>> 0;
    h ^= yq & 0xffff;
    h = Math.imul(h, 16777619) >>> 0;
    h ^= (p.id ?? 0) & 0xff;
    h = Math.imul(h, 16777619) >>> 0;
  }
  return `${points.length}:${h.toString(36)}`;
}

export function renderCachedSignatureGesture(
  rawPoints: RawPoint[],
  options: { size: number; theme: ThemeMode; lod: RenderLOD; nibAngleDeg?: number }
): HTMLCanvasElement {
  const { size, theme, lod, nibAngleDeg = 38 } = options;
  const key = `${theme}|${lod}|${size}|${nibAngleDeg}|${hashPoints(rawPoints)}`;
  const cached = signatureCache.get(key);
  if (cached) return cached;

  const rendered = renderSignatureGestureV3(rawPoints, { size, theme, lod, nibAngleDeg });
  if (signatureCache.size >= MAX_CACHE) {
    const oldest = signatureCache.keys().next().value;
    if (oldest !== undefined) signatureCache.delete(oldest);
  }
  signatureCache.set(key, rendered);
  return rendered;
}
