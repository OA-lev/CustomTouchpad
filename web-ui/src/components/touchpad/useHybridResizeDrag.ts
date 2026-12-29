import { useEffect, useRef, useState } from "preact/hooks";
import type {
  HybridFrameLayoutDto,
  HybridZoneKey,
  HybridZoneMode,
  SettingsPatchPayload
} from "../../bridge/types";
import {
  DEFAULT_HYBRID_LAYOUT,
  type ResizeHandleId,
  clampHybridLayout,
  snapVal
} from "./hybridLayoutMath";

interface UseHybridResizeDragOptions {
  serverLayout: HybridFrameLayoutDto;
  hybridZones: Partial<Record<HybridZoneKey, HybridZoneMode>>;
  onPatchHybridOption?: (patch: SettingsPatchPayload) => Promise<void>;
}

export function useHybridResizeDrag({
  serverLayout,
  hybridZones,
  onPatchHybridOption
}: UseHybridResizeDragOptions) {
  const boardRef = useRef<HTMLDivElement | null>(null);
  const [draftLayout, setDraftLayout] = useState<HybridFrameLayoutDto | null>(null);
  const [layoutHistory, setLayoutHistory] = useState<HybridFrameLayoutDto[]>([]);
  const [dragInfo, setDragInfo] = useState<{ label: string; removeZone?: HybridZoneKey } | null>(null);
  const [wallNotice, setWallNotice] = useState(false);
  const wallTimerRef = useRef<number | null>(null);

  useEffect(() => {
    return () => {
      if (wallTimerRef.current !== null) {
        window.clearTimeout(wallTimerRef.current);
        wallTimerRef.current = null;
      }
    };
  }, []);

  const activeLayout = draftLayout ?? serverLayout;

  function patchZoneMode(zoneKey: HybridZoneKey, mode: HybridZoneMode) {
    void onPatchHybridOption?.({ hibrit_bolge_modlari: { [zoneKey]: mode } });
  }

  function applyLayout(next: HybridFrameLayoutDto, pushUndo = true) {
    if (pushUndo) {
      setLayoutHistory((h) => [...h.slice(-14), activeLayout]);
    }
    void onPatchHybridOption?.({ hibrit_cerceve_duzeni: next });
  }

  function startResize(handle: ResizeHandleId, e: PointerEvent) {
    e.stopPropagation();
    e.preventDefault();
    const board = boardRef.current;
    if (!board) return;
    const rect = board.getBoundingClientRect();
    const startLayout = { ...activeLayout };
    const startX = e.clientX;
    const startY = e.clientY;
    if (wallTimerRef.current !== null) {
      window.clearTimeout(wallTimerRef.current);
      wallTimerRef.current = null;
    }
    let latest = startLayout;
    let removeZone: HybridZoneKey | undefined;
    let blockedWall = false;
    const isZoneActive = (z: HybridZoneKey) => (hybridZones[z] ?? "FareAlani") === "Aktif";

    const onMove = (ev: PointerEvent) => {
      const dxPct = ((ev.clientX - startX) / Math.max(1, rect.width)) * 100;
      const dyPct = ((ev.clientY - startY) / Math.max(1, rect.height)) * 100;
      const noSnap = ev.altKey;
      const raw: HybridFrameLayoutDto = { ...startLayout };
      removeZone = undefined;

      if (handle === "k1-right" || handle === "k1-diag") {
        const rawW = startLayout.k1WidthPct + dxPct;
        if (rawW < 5 && isZoneActive("K1")) removeZone = "K1";
        raw.k1WidthPct = snapVal(rawW, [startLayout.k2WidthPct, DEFAULT_HYBRID_LAYOUT.k1WidthPct], noSnap);
      }
      if (handle === "k1-bottom" || handle === "k1-diag") {
        const rawH = startLayout.k1HeightPct + dyPct;
        if (rawH < 5 && isZoneActive("K1")) removeZone = "K1";
        raw.k1HeightPct = snapVal(rawH, [startLayout.topHeightPct, startLayout.k2HeightPct, 24], noSnap);
      }
      if (handle === "k2-left" || handle === "k2-diag") {
        const rawW = startLayout.k2WidthPct - dxPct;
        if (rawW < 5 && isZoneActive("K2")) removeZone = "K2";
        raw.k2WidthPct = snapVal(rawW, [startLayout.k1WidthPct, DEFAULT_HYBRID_LAYOUT.k2WidthPct], noSnap);
      }
      if (handle === "k2-bottom" || handle === "k2-diag") {
        const rawH = startLayout.k2HeightPct + dyPct;
        if (rawH < 5 && isZoneActive("K2")) removeZone = "K2";
        raw.k2HeightPct = snapVal(rawH, [startLayout.topHeightPct, startLayout.k1HeightPct, 24], noSnap);
      }
      if (handle === "top-bottom") {
        const rawT = startLayout.topHeightPct + dyPct;
        if (rawT < 5 && isZoneActive("UstOrta")) removeZone = "UstOrta";
        const snapped = snapVal(rawT, [DEFAULT_HYBRID_LAYOUT.topHeightPct], noSnap);
        const clampedTopH = Math.max(7, Math.min(22, snapped));
        raw.topHeightPct = clampedTopH;
        raw.k1HeightPct = Math.max(clampedTopH, startLayout.k1HeightPct);
        raw.k2HeightPct = Math.max(clampedTopH, startLayout.k2HeightPct);
      }
      if (handle === "left-right") {
        const rawW = startLayout.leftWidthPct + dxPct;
        if (rawW < 5 && isZoneActive("SolKenar")) removeZone = "SolKenar";
        raw.leftWidthPct = snapVal(rawW, [startLayout.rightWidthPct, DEFAULT_HYBRID_LAYOUT.leftWidthPct], noSnap);
        if (raw.k1WidthPct < raw.leftWidthPct) raw.k1WidthPct = raw.leftWidthPct;
      }
      if (handle === "left-bottom") {
        const rawGap = startLayout.leftBottomGapPct - dyPct;
        const heightLeft = 100 - rawGap - startLayout.k1HeightPct;
        if (heightLeft < 5 && isZoneActive("SolKenar")) removeZone = "SolKenar";
        raw.leftBottomGapPct = snapVal(rawGap, [40, startLayout.rightBottomGapPct], noSnap);
      }
      if (handle === "right-left") {
        const rawW = startLayout.rightWidthPct - dxPct;
        if (rawW < 5 && isZoneActive("SagKenar")) removeZone = "SagKenar";
        raw.rightWidthPct = snapVal(rawW, [startLayout.leftWidthPct, DEFAULT_HYBRID_LAYOUT.rightWidthPct], noSnap);
        if (raw.k2WidthPct < raw.rightWidthPct) raw.k2WidthPct = raw.rightWidthPct;
      }
      if (handle === "right-bottom") {
        const rawGap = startLayout.rightBottomGapPct - dyPct;
        const heightRight = 100 - rawGap - startLayout.k2HeightPct;
        if (heightRight < 5 && isZoneActive("SagKenar")) removeZone = "SagKenar";
        raw.rightBottomGapPct = snapVal(rawGap, [40, startLayout.leftBottomGapPct], noSnap);
      }

      const { layout: clamped, hitWall } = clampHybridLayout(raw);
      blockedWall = hitWall;
      setWallNotice(hitWall);
      latest = clamped;
      setDraftLayout(clamped);

      // Etiket daima gerçek (kırpılmış) değerden üretilir; sınırda durunca mm artmaya devam etmez.
      let label = "";
      if (handle === "k1-right") {
        label = `Top Left: ${clamped.k1WidthPct}% (${Math.round(clamped.k1WidthPct * 1.2)} mm)`;
      } else if (handle === "k1-bottom") {
        label = `Top Left (height): ${clamped.k1HeightPct}% (${Math.round(clamped.k1HeightPct * 0.75)} mm)`;
      } else if (handle === "k1-diag") {
        label = `Top Left: ${clamped.k1WidthPct}% × %${clamped.k1HeightPct}`;
      } else if (handle === "k2-left") {
        label = `Top Right: ${clamped.k2WidthPct}% (${Math.round(clamped.k2WidthPct * 1.2)} mm)`;
      } else if (handle === "k2-bottom") {
        label = `Top Right (height): ${clamped.k2HeightPct}% (${Math.round(clamped.k2HeightPct * 0.75)} mm)`;
      } else if (handle === "k2-diag") {
        label = `Top Right: ${clamped.k2WidthPct}% × %${clamped.k2HeightPct}`;
      } else if (handle === "top-bottom") {
        label = `Top: ${clamped.topHeightPct}% (${Math.round(clamped.topHeightPct * 0.75)} mm)`;
      } else if (handle === "left-right") {
        label = `Left: ${clamped.leftWidthPct}% (${Math.round(clamped.leftWidthPct * 1.2)} mm)`;
      } else if (handle === "left-bottom") {
        label = `Bottom gap: ${clamped.leftBottomGapPct}%`;
      } else if (handle === "right-left") {
        label = `Right: ${clamped.rightWidthPct}% (${Math.round(clamped.rightWidthPct * 1.2)} mm)`;
      } else if (handle === "right-bottom") {
        label = `Bottom gap: ${clamped.rightBottomGapPct}%`;
      }
      setDragInfo({ label: removeZone ? "Release: return to mouse area" : label, removeZone });
    };

    const onUp = () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onUp);
      setDragInfo(null);
      setDraftLayout(null);
      if (blockedWall) {
        wallTimerRef.current = window.setTimeout(() => {
          setWallNotice(false);
          wallTimerRef.current = null;
        }, 1400);
      } else {
        setWallNotice(false);
      }
      if (removeZone) {
        patchZoneMode(removeZone, "FareAlani");
      } else {
        setLayoutHistory((h) => [...h.slice(-14), startLayout]);
        void onPatchHybridOption?.({ hibrit_cerceve_duzeni: latest });
      }
    };

    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
  }

  return {
    boardRef,
    activeLayout,
    layoutHistory,
    setLayoutHistory,
    dragInfo,
    wallNotice,
    patchZoneMode,
    applyLayout,
    startResize
  };
}
