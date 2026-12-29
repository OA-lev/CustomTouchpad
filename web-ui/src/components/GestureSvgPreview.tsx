import { useEffect, useRef, useState } from "preact/hooks";
import type { GesturePointDto } from "../bridge/types";
import { normalizeGestureStrokes, renderCachedSignatureGesture } from "../utils/signatureGestureRenderer";

function drawArrowHead(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  angle: number,
  length: number,
  halfWidth: number,
  fill: string,
  halo: string
) {
  ctx.save();
  ctx.translate(x, y);
  ctx.rotate(angle);
  ctx.beginPath();
  ctx.moveTo(length * 0.55, 0);
  ctx.lineTo(-length * 0.55, -halfWidth);
  ctx.lineTo(-length * 0.25, 0);
  ctx.lineTo(-length * 0.55, halfWidth);
  ctx.closePath();
  ctx.lineWidth = 2.6;
  ctx.lineJoin = "round";
  ctx.strokeStyle = halo;
  ctx.stroke();
  ctx.fillStyle = fill;
  ctx.fill();
  ctx.restore();
}

function paintStrokeGuides(
  ctx: CanvasRenderingContext2D,
  points: GesturePointDto[],
  size: number,
  isLight: boolean
) {
  const strokes = normalizeGestureStrokes(points, size, "hero");
  if (strokes.length === 0) return;

  // Ana mürekkebi hafifçe bastırıp kılavuz katmanını belirginleştir
  ctx.save();
  ctx.fillStyle = isLight ? "rgba(237, 229, 214, 0.58)" : "rgba(11, 10, 9, 0.56)";
  ctx.fillRect(0, 0, size, size);
  ctx.restore();

  const halo = isLight ? "#EDE5D6" : "#0B0A09";
  const startFill = isLight ? "#15803D" : "#34D399";
  const endFill = isLight ? "#B91C1C" : "#F87171";
  const guideLine = isLight ? "rgba(38, 30, 20, 0.58)" : "rgba(240, 234, 222, 0.64)";
  const multi = strokes.length > 1;
  const startTextColor = isLight ? "#FFFFFF" : "#0B0A09";

  for (let si = 0; si < strokes.length; si++) {
    const stroke = strokes[si];
    if (stroke.length === 0) continue;

    if (stroke.length >= 2) {
      // Kesikli yön izi
      ctx.save();
      ctx.strokeStyle = guideLine;
      ctx.lineWidth = 1.8;
      ctx.lineCap = "round";
      ctx.lineJoin = "round";
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      ctx.moveTo(stroke[0].x, stroke[0].y);
      for (let i = 1; i < stroke.length; i++) ctx.lineTo(stroke[i].x, stroke[i].y);
      ctx.stroke();
      ctx.restore();

      // Orta noktada yön oku
      let totalLen = 0;
      for (let i = 1; i < stroke.length; i++) {
        totalLen += Math.hypot(stroke[i].x - stroke[i - 1].x, stroke[i].y - stroke[i - 1].y);
      }
      if (totalLen > 24) {
        const half = totalLen * 0.5;
        let acc = 0;
        for (let i = 1; i < stroke.length; i++) {
          const seg = Math.hypot(stroke[i].x - stroke[i - 1].x, stroke[i].y - stroke[i - 1].y);
          if (acc + seg >= half && seg > 1e-3) {
            const t = (half - acc) / seg;
            const mx = stroke[i - 1].x + (stroke[i].x - stroke[i - 1].x) * t;
            const my = stroke[i - 1].y + (stroke[i].y - stroke[i - 1].y) * t;
            const ma = Math.atan2(stroke[i].y - stroke[i - 1].y, stroke[i].x - stroke[i - 1].x);
            drawArrowHead(ctx, mx, my, ma, 8.5, 4.4, guideLine, halo);
            break;
          }
          acc += seg;
        }
      }

      // Bitiş oku: son segment yönünde gürültüye dayanıklı vektör
      const end = stroke[stroke.length - 1];
      let prevIdx = stroke.length - 2;
      while (prevIdx > 0 && Math.hypot(end.x - stroke[prevIdx].x, end.y - stroke[prevIdx].y) < 8) {
        prevIdx--;
      }
      const prev = stroke[prevIdx];
      const endAngle = Math.atan2(end.y - prev.y, end.x - prev.x);
      drawArrowHead(ctx, end.x, end.y, endAngle, 12.5, 6.2, endFill, halo);
    }

    // Başlangıç noktası: yeşil daire (çok parçalıda parça numarası)
    const start = stroke[0];
    const r = multi ? 8.5 : 6.2;
    ctx.save();
    ctx.beginPath();
    ctx.arc(start.x, start.y, r, 0, Math.PI * 2);
    ctx.lineWidth = 2.6;
    ctx.strokeStyle = halo;
    ctx.stroke();
    ctx.fillStyle = startFill;
    ctx.fill();

    if (multi) {
      ctx.fillStyle = startTextColor;
      ctx.font = "700 10px system-ui, -apple-system, sans-serif";
      ctx.textAlign = "center";
      ctx.textBaseline = "middle";
      ctx.fillText(String(si + 1), start.x, start.y + 0.5);
    } else {
      ctx.beginPath();
      ctx.arc(start.x, start.y, 2.2, 0, Math.PI * 2);
      ctx.fillStyle = startTextColor;
      ctx.fill();
    }
    ctx.restore();
  }

  // Basılı tutulurken tuval alt kenarında sade mini lejand
  ctx.save();
  const pillH = 20;
  const pillW = multi ? 186 : 138;
  const pillX = (size - pillW) * 0.5;
  const pillY = size - pillH - 6;
  ctx.fillStyle = isLight ? "rgba(255, 252, 246, 0.92)" : "rgba(24, 21, 18, 0.9)";
  ctx.strokeStyle = isLight ? "rgba(38, 30, 20, 0.16)" : "rgba(240, 234, 222, 0.16)";
  ctx.lineWidth = 1;
  ctx.beginPath();
  ctx.roundRect(pillX, pillY, pillW, pillH, 999);
  ctx.fill();
  ctx.stroke();

  const cy = pillY + pillH * 0.5;
  let tx = pillX + 12;
  ctx.fillStyle = startFill;
  ctx.beginPath();
  ctx.arc(tx, cy, 3.6, 0, Math.PI * 2);
  ctx.fill();
  tx += 8;
  ctx.fillStyle = isLight ? "#1F1A14" : "#F0EADE";
  ctx.font = "600 10px system-ui, -apple-system, sans-serif";
  ctx.textAlign = "left";
  ctx.textBaseline = "middle";
  ctx.fillText("Start", tx, cy + 0.5);
  tx += 55;

  drawArrowHead(ctx, tx, cy, 0, 7.5, 3.6, endFill, "transparent");
  tx += 8;
  ctx.fillStyle = isLight ? "#1F1A14" : "#F0EADE";
  ctx.fillText(multi ? `End (${strokes.length} strokes)` : "End", tx, cy + 0.5);
  ctx.restore();
}

function paintSignatureCanvas(
  canvas: HTMLCanvasElement,
  points: GesturePointDto[],
  ghostPoints: GesturePointDto[] | undefined,
  size: number,
  isLarge: boolean,
  showStrokeGuides: boolean
) {
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  const pxSize = Math.max(24, Math.round(size * dpr));
  canvas.width = pxSize;
  canvas.height = pxSize;
  const ctx = canvas.getContext("2d");
  if (!ctx) return;

  const isLight = document.documentElement.dataset.theme === "light";
  const theme = isLight ? "light" : "dark";
  const s = size / 100;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, size, size);

  if (isLarge) {
    // Mat Sıcak İs / Aharlı Kâğıt zemini
    ctx.fillStyle = isLight ? "#ede5d6" : "#0b0a09";
    ctx.fillRect(0, 0, size, size);

    // 4 köşede mikro Murakkaa pirinç köşe çentiği
    ctx.save();
    ctx.strokeStyle = isLight ? "rgba(154, 92, 8, 0.36)" : "rgba(212, 163, 94, 0.38)";
    ctx.lineWidth = 1;
    const inset = 5 * s;
    const arm = 7 * s;
    ctx.beginPath();
    ctx.moveTo(inset, inset + arm);
    ctx.lineTo(inset, inset);
    ctx.lineTo(inset + arm, inset);
    ctx.moveTo(size - inset - arm, inset);
    ctx.lineTo(size - inset, inset);
    ctx.lineTo(size - inset, inset + arm);
    ctx.moveTo(inset, size - inset - arm);
    ctx.lineTo(inset, size - inset);
    ctx.lineTo(inset + arm, size - inset);
    ctx.moveTo(size - inset - arm, size - inset);
    ctx.lineTo(size - inset, size - inset);
    ctx.lineTo(size - inset, size - inset - arm);
    ctx.stroke();
    ctx.restore();

    // Çok ince merkez koordinat eksenleri
    ctx.save();
    ctx.strokeStyle = isLight ? "rgba(38, 30, 20, 0.08)" : "rgba(240, 234, 222, 0.055)";
    ctx.lineWidth = 1;
    ctx.setLineDash([3, 4]);
    ctx.beginPath();
    ctx.moveTo(size * 0.5, size * 0.1);
    ctx.lineTo(size * 0.5, size * 0.9);
    ctx.moveTo(size * 0.1, size * 0.5);
    ctx.lineTo(size * 0.9, size * 0.5);
    ctx.stroke();
    ctx.restore();

    // Hayalet referans çizgisi (varsa)
    if (ghostPoints && ghostPoints.length > 0) {
      const ghostStrokes = normalizeGestureStrokes(
        ghostPoints.filter((p) => Number.isFinite(p.x) && Number.isFinite(p.y)),
        size,
        "hero"
      );
      for (const gs of ghostStrokes) {
        if (gs.length < 2) continue;
        ctx.save();
        ctx.strokeStyle = isLight ? "rgba(38, 30, 20, 0.18)" : "rgba(240, 234, 222, 0.14)";
        ctx.lineWidth = 2.2 * s;
        ctx.lineCap = "round";
        ctx.lineJoin = "round";
        ctx.beginPath();
        ctx.moveTo(gs[0].x, gs[0].y);
        for (let i = 1; i < gs.length; i++) ctx.lineTo(gs[i].x, gs[i].y);
        ctx.stroke();
        ctx.restore();
      }
    }
  }

  if (points && points.length > 0) {
    const rendered = renderCachedSignatureGesture(points, {
      size: pxSize,
      theme,
      lod: isLarge ? "hero" : "badge"
    });
    ctx.drawImage(rendered, 0, 0, size, size);
  }

  if (isLarge && showStrokeGuides && points && points.length > 0) {
    paintStrokeGuides(ctx, points, size, isLight);
  }
}

interface GestureSvgPreviewProps {
  points: GesturePointDto[];
  ghostPoints?: GesturePointDto[];
  size?: number;
  showDirectionArrow?: boolean;
  showStrokeGuides?: boolean;
  emptyLabel?: string;
}

export function GestureSvgPreview({
  points,
  ghostPoints,
  size = 44,
  showStrokeGuides = false,
  emptyLabel
}: GestureSvgPreviewProps) {
  const isLarge = size >= 120;
  const hasMain = Boolean(points && points.some((p) => Number.isFinite(p.x) && Number.isFinite(p.y)));
  const hasGhost = Boolean(
    ghostPoints && ghostPoints.some((p) => Number.isFinite(p.x) && Number.isFinite(p.y))
  );
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const [themeTick, setThemeTick] = useState(0);

  useEffect(() => {
    const observer = new MutationObserver(() => setThemeTick((t) => t + 1));
    observer.observe(document.documentElement, {
      attributes: true,
      attributeFilter: ["data-theme"]
    });
    return () => observer.disconnect();
  }, []);

  useEffect(() => {
    if ((!hasMain && !hasGhost) || !canvasRef.current) return;
    paintSignatureCanvas(canvasRef.current, points, ghostPoints, size, isLarge, showStrokeGuides);
  }, [hasMain, hasGhost, points, ghostPoints, size, isLarge, showStrokeGuides, themeTick]);

  if (!hasMain && !hasGhost) {
    return (
      <div class="gesture-svg-empty" style={{ width: `${size}px`, height: `${size}px` }}>
        <svg width="28" height="16" viewBox="0 0 28 16" fill="none" aria-hidden="true">
          <path
            d="M3 11.5C7 4.5 11.5 13 15.5 6.5C18.5 1.8 22 9.5 25.5 4.5"
            stroke="var(--accent)"
            stroke-width="1.5"
            stroke-linecap="round"
            opacity="0.55"
          />
          <circle cx="3" cy="11.5" r="1.8" fill="var(--accent)" opacity="0.65" />
        </svg>
        <span>{emptyLabel ?? "Waiting for drawing"}</span>
      </div>
    );
  }

  return (
    <canvas
      ref={canvasRef}
      class={isLarge ? "gesture-svg gesture-svg--basin" : "gesture-svg"}
      style={{ width: `${size}px`, height: `${size}px` }}
      aria-hidden="true"
    />
  );
}
