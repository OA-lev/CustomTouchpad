import type {
  HybridFrameLayoutDto,
  MapZoneSelection,
  TriggerRefDto,
  UiLanguage
} from "../../bridge/types";
import { translate } from "../../i18n";

export const LIVE_ZONE_LABELS: Record<string, string> = {
  Merkez: "Mouse · Cursor",
  K1: "Top Left",
  K2: "Top Right",
  K3: "Bottom Left",
  K4: "Bottom Right",
  SolKenar: "Left",
  SagKenar: "Right",
  UstOrta: "Top",
  AltOrta: "Bottom"
};

export const DEFAULT_HYBRID_LAYOUT: HybridFrameLayoutDto = {
  topHeightPct: 18.0,
  leftWidthPct: 14.0,
  rightWidthPct: 14.0,
  k1WidthPct: 22.0,
  k2WidthPct: 22.0,
  k1HeightPct: 28.0,
  k2HeightPct: 28.0,
  leftBottomGapPct: 25.0,
  rightBottomGapPct: 25.0
};

export type ResizeHandleId =
  | "k1-right" | "k1-bottom" | "k1-diag"
  | "k2-left" | "k2-bottom" | "k2-diag"
  | "top-bottom"
  | "left-right" | "left-bottom"
  | "right-left" | "right-bottom";

export function round1(v: number): number {
  return Math.round(v * 10) / 10;
}

export function snapVal(v: number, targets: number[], disable: boolean): number {
  if (disable) return round1(v);
  const rounded = Math.round(v);
  for (const t of targets) {
    if (Math.abs(v - t) <= 1.5) return round1(t);
  }
  return rounded;
}

export function mouseAreaPct(l: HybridFrameLayoutDto): number {
  const k1Area = l.k1WidthPct * l.topHeightPct + l.leftWidthPct * Math.max(0, l.k1HeightPct - l.topHeightPct);
  const k2Area = l.k2WidthPct * l.topHeightPct + l.rightWidthPct * Math.max(0, l.k2HeightPct - l.topHeightPct);
  const topMidW = Math.max(0, 100 - l.k1WidthPct - l.k2WidthPct);
  const topArea = topMidW * l.topHeightPct;
  const leftH = Math.max(0, 100 - l.leftBottomGapPct - l.k1HeightPct);
  const rightH = Math.max(0, 100 - l.rightBottomGapPct - l.k2HeightPct);
  const activeArea = (k1Area + k2Area + topArea + l.leftWidthPct * leftH + l.rightWidthPct * rightH) / 100;
  return Math.max(0, 100 - activeArea);
}

export function clampHybridLayout(raw: HybridFrameLayoutDto): { layout: HybridFrameLayoutDto; hitWall: boolean } {
  let hitWall = false;
  let top = Math.max(7, Math.min(25, raw.topHeightPct));
  let left = Math.max(7, Math.min(22, raw.leftWidthPct));
  let right = Math.max(7, Math.min(22, raw.rightWidthPct));
  if (raw.topHeightPct > 25 || raw.leftWidthPct > 22 || raw.rightWidthPct > 22) hitWall = true;
  if (left + right > 36) {
    hitWall = true;
    const s = 36 / (left + right);
    left = Math.max(7, round1(left * s));
    right = Math.max(7, round1(36 - left));
  }
  let k1w = Math.max(left, Math.min(28, raw.k1WidthPct));
  let k2w = Math.max(right, Math.min(28, raw.k2WidthPct));
  if (k1w + k2w > 64) {
    hitWall = true;
    const s = 64 / (k1w + k2w);
    k1w = Math.max(left, round1(k1w * s));
    k2w = Math.max(right, round1(64 - k1w));
  }
  const gapL = Math.max(0, Math.min(65, raw.leftBottomGapPct));
  const gapR = Math.max(0, Math.min(65, raw.rightBottomGapPct));
  const k1hMax = Math.min(34, Math.max(top, 100 - gapL - 6));
  const k2hMax = Math.min(34, Math.max(top, 100 - gapR - 6));
  const k1h = Math.max(top, Math.min(k1hMax, raw.k1HeightPct));
  const k2h = Math.max(top, Math.min(k2hMax, raw.k2HeightPct));
  const next: HybridFrameLayoutDto = {
    topHeightPct: round1(top),
    leftWidthPct: round1(left),
    rightWidthPct: round1(right),
    k1WidthPct: round1(k1w),
    k2WidthPct: round1(k2w),
    k1HeightPct: round1(k1h),
    k2HeightPct: round1(k2h),
    leftBottomGapPct: round1(gapL),
    rightBottomGapPct: round1(gapR)
  };
  if (mouseAreaPct(next) < 55) hitWall = true;
  return { layout: next, hitWall };
}

export const REGION_META: { region: number }[] = [
  { region: 1 },
  { region: 2 },
  { region: 3 },
  { region: 4 },
  { region: 5 },
  { region: 6 }
];

export function shortBadgeForTrigger(t: TriggerRefDto): string {
  switch (t.kind) {
    case "RegionTap":
      return `${t.count}×`;
    case "RegionHold":
      return "Hold";
    case "RegionFlick": {
      const arrow = t.direction === "Up" ? "↑" : t.direction === "Down" ? "↓" : t.direction === "Left" ? "←" : "→";
      return `${arrow} Flick`;
    }
    default:
      return t.kind;
  }
}

export function edgeModeLabel(mode: string, customCount: number, lang: UiLanguage = "en"): string {
  if (mode === "Volume") return translate(lang, "edgeMode.Volume");
  if (mode === "Brightness") return translate(lang, "edgeMode.Brightness");
  if (mode === "DynamicBar") return translate(lang, "edgeMode.DynamicBar");
  if (mode === "AppAudio") return translate(lang, "edgeMode.AppAudio");
  if (mode === "MicVolume") return translate(lang, "edgeMode.MicVolume");
  if (mode === "AppSlider") return translate(lang, "edgeMode.AppSlider");
  if (mode === "Disabled") return translate(lang, "edgeMode.Disabled");
  if (mode === "CustomMacro") return customCount > 0 ? translate(lang, "edgeMode.CustomMacro") : translate(lang, "edgeMode.Empty");
  return mode || translate(lang, "edgeMode.Volume");
}

export function sameSelection(a: MapZoneSelection | null, b: MapZoneSelection): boolean {
  if (!a || a.kind !== b.kind) return false;
  if (a.kind === "region" && b.kind === "region") return a.region === b.region;
  if (a.kind === "corner" && b.kind === "corner") return a.corner === b.corner;
  if (a.kind === "edge" && b.kind === "edge") return a.edge === b.edge;
  if (a.kind === "edgeRail" && b.kind === "edgeRail") return a.edge === b.edge;
  if (a.kind === "click" && b.kind === "click") return a.button === b.button;
  if (a.kind === "multi" && b.kind === "multi") return a.fingers === b.fingers;
  if (a.kind === "gesture" && b.kind === "gesture") return (a.gestureId ?? "") === (b.gestureId ?? "");
  return true;
}
