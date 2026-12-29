import { useEffect, useRef } from "preact/hooks";
import type { BindingDto, MapZoneSelection, TouchpadMapSnapshot } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { paintTouchpadEbru } from "../../utils/ebruSurface";
import {
  REGION_META,
  edgeModeLabel,
  sameSelection,
  shortBadgeForTrigger
} from "./hybridLayoutMath";
import { MultiFingerGestureStrip } from "./MultiFingerGestureStrip";

interface TouchpadZoneGridAndRailsProps {
  snapshot: TouchpadMapSnapshot;
  filteredBindings: BindingDto[];
  selection: MapZoneSelection | null;
  activeGuideTarget?: string | null;
  disabledRegions: number[];
  leftEdgeBindings: BindingDto[];
  rightEdgeBindings: BindingDto[];
  bottomEdgeBindings: BindingDto[];
  topEdgeBindings: BindingDto[];
  rightEdgeMode: string;
  topEdgeMode: string;
  leftClickBindings: BindingDto[];
  rightClickBindings: BindingDto[];
  multi2: BindingDto[];
  multi3: BindingDto[];
  multi4: BindingDto[];
  multiBlockedHint: boolean;
  onSelect: (sel: MapZoneSelection | null) => void;
}

export function TouchpadZoneGridAndRails({
  snapshot,
  filteredBindings,
  selection,
  activeGuideTarget = null,
  disabledRegions,
  leftEdgeBindings,
  rightEdgeBindings,
  bottomEdgeBindings,
  topEdgeBindings,
  rightEdgeMode,
  topEdgeMode,
  leftClickBindings,
  rightClickBindings,
  multi2,
  multi3,
  multi4,
  multiBlockedHint,
  onSelect
}: TouchpadZoneGridAndRailsProps) {
  const { lang, t } = useI18n();
  const shellRef = useRef<HTMLDivElement | null>(null);
  const ebruCanvasRef = useRef<HTMLCanvasElement | null>(null);
  const ebruSeedRef = useRef<number>(Math.floor(Math.random() * 1_000_000_000));

  useEffect(() => {
    const shell = shellRef.current;
    const canvas = ebruCanvasRef.current;
    if (!shell || !canvas) return;
    let rafId: number | null = null;
    const draw = () => {
      rafId = null;
      const theme = document.documentElement.dataset.theme === "light" ? "light" : "dark";
      paintTouchpadEbru(canvas, shell, theme, ebruSeedRef.current);
    };
    const scheduleDraw = () => {
      if (rafId !== null) window.cancelAnimationFrame(rafId);
      rafId = window.requestAnimationFrame(draw);
    };
    scheduleDraw();
    const ro = new ResizeObserver(scheduleDraw);
    ro.observe(shell);
    const mo = new MutationObserver(scheduleDraw);
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    return () => {
      if (rafId !== null) window.cancelAnimationFrame(rafId);
      ro.disconnect();
      mo.disconnect();
    };
  }, []);

  return (
    <div
      ref={shellRef}
      class="surface-panel tp-shell tp-shell--ebru"
      aria-label={t("map.surfaceCanvasAria")}
      onClick={(e) => {
        if (e.target === e.currentTarget) onSelect(null);
      }}
    >
      <canvas ref={ebruCanvasRef} class="tp-ebru-canvas" aria-hidden="true" />
      {/* Üst Kenar Rayı */}
      <button
        type="button"
        class="tp-edge-top"
        aria-pressed={sameSelection(selection, { kind: "edge", edge: "Top" })}
        onClick={() => onSelect({ kind: "edge", edge: "Top" })}
        title={t("map.edgeTitle.top")}
      >
        <span>{t("map.edge.top")} · {edgeModeLabel(topEdgeMode, topEdgeBindings.length, lang)}</span>
        {(topEdgeMode === "CustomMacro" || topEdgeMode === "DynamicBar") && topEdgeBindings.length > 0 && (
          <span class="tp-count-badge num">{topEdgeBindings.length}</span>
        )}
      </button>

      <div class="tp-body-row">
        {/* Sol Kenar Rayı */}
        <button
          type="button"
          class="tp-edge-left"
          aria-pressed={sameSelection(selection, { kind: "edge", edge: "Left" })}
          onClick={() => onSelect({ kind: "edge", edge: "Left" })}
          title={t("map.edgeTitle.left")}
        >
          <span class="tp-edge-label">{t("map.edge.left")}</span>
          <span class="tp-edge-mode">{edgeModeLabel(snapshot.edgeModes.left, leftEdgeBindings.length, lang)}</span>
          {snapshot.edgeModes.left === "CustomMacro" && leftEdgeBindings.length > 0 && (
            <span class="tp-count-badge num">{leftEdgeBindings.length}</span>
          )}
        </button>

        {/* Ana Yüzey (3×2 Bölge Izgarası) */}
        <div class="tp-pad-surface">
          <div class="tp-region-grid">
            {REGION_META.map((cell) => {
              const items = filteredBindings.filter(
                (b) =>
                  (b.trigger.kind === "RegionTap" ||
                    b.trigger.kind === "RegionHold" ||
                    b.trigger.kind === "RegionFlick") &&
                  b.trigger.region === cell.region
              );
              const badges: { id: string; text: string; enabled: boolean; conflict: boolean }[] = [];
              const seenLabels = new Set<string>();
              for (const b of items) {
                const lbl = shortBadgeForTrigger(b.trigger);
                if (!seenLabels.has(lbl)) {
                  seenLabels.add(lbl);
                  badges.push({ id: b.id, text: lbl, enabled: b.enabled, conflict: b.conflict });
                }
              }
              const visibleBadges = badges.slice(0, 4);
              const overflowCount = badges.length - visibleBadges.length;
              const selected = sameSelection(selection, { kind: "region", region: cell.region });
              const hasConflict = items.some((b) => b.conflict);
              const isRegionDisabled = disabledRegions.includes(cell.region);
              const isGuideTopLeft = activeGuideTarget === "map.top-left" && cell.region === 1;

              return (
                <button
                  key={cell.region}
                  type="button"
                  class={`tp-region-cell${isGuideTopLeft ? " guide-pulse" : ""}`}
                  data-guide-active={isGuideTopLeft ? "true" : undefined}
                  data-region-disabled={isRegionDisabled ? "true" : "false"}
                  aria-pressed={selected}
                  onClick={() => onSelect({ kind: "region", region: cell.region })}
                >
                  <div class="tp-region-head">
                    <span class="tp-region-num num">{cell.region}</span>
                    {isRegionDisabled && <span class="tp-region-off-pill">{t("common.off")}</span>}
                    {hasConflict && <span class="tp-conflict-dot" title={t("map.conflictInZone")} />}
                  </div>
                  <div class="tp-region-badges">
                    {visibleBadges.length === 0 ? (
                      <span class="tp-region-empty">{t("map.empty")}</span>
                    ) : (
                      <>
                        {visibleBadges.map((b) => (
                          <span
                            key={b.id}
                            class="tp-trig-chip"
                            data-conflict={b.conflict ? "true" : "false"}
                            data-disabled={!b.enabled ? "true" : "false"}
                          >
                            {b.text}
                          </span>
                        ))}
                        {overflowCount > 0 && <span class="tp-trig-chip num">+{overflowCount}</span>}
                      </>
                    )}
                  </div>
                </button>
              );
            })}
          </div>
        </div>

        {/* Sağ Kenar Rayı */}
        <button
          type="button"
          class="tp-edge-right"
          aria-pressed={sameSelection(selection, { kind: "edge", edge: "Right" })}
          onClick={() => onSelect({ kind: "edge", edge: "Right" })}
          title={t("map.edgeTitle.right")}
        >
          <span class="tp-edge-label">{t("map.edge.right")}</span>
          <span class="tp-edge-mode">{edgeModeLabel(rightEdgeMode, rightEdgeBindings.length, lang)}</span>
          {rightEdgeMode === "CustomMacro" && rightEdgeBindings.length > 0 && (
            <span class="tp-count-badge num">{rightEdgeBindings.length}</span>
          )}
        </button>
      </div>

      {/* Alt Kenar Rayı */}
      <button
        type="button"
        class="tp-edge-bottom"
        aria-pressed={sameSelection(selection, { kind: "edge", edge: "Bottom" })}
        onClick={() => onSelect({ kind: "edge", edge: "Bottom" })}
        title={t("map.edgeTitle.bottom")}
      >
        <span>{t("map.edge.bottom")} · {edgeModeLabel(snapshot.edgeModes.bottom, bottomEdgeBindings.length, lang)}</span>
        {(snapshot.edgeModes.bottom === "CustomMacro" || snapshot.edgeModes.bottom === "DynamicBar") && bottomEdgeBindings.length > 0 && (
          <span class="tp-count-badge num">{bottomEdgeBindings.length}</span>
        )}
      </button>

      {/* Fiziksel Sol / Sağ Tık Düğmeleri (Alt ClickPad Alanı) */}
      <div class="tp-clickpad-wrap">
        <div class="tp-clickpad-row" role="group" aria-label={t("map.physicalButtonsAria")}>
          {([
            { button: "Left" as const, label: t("map.clickLeft"), items: leftClickBindings },
            { button: "Right" as const, label: t("map.clickRight"), items: rightClickBindings }
          ]).map((padBtn) => {
            const physicalClickEnabled = snapshot.flags.fiziksel_tik_engelleme ?? snapshot.flags.tik_engelleme;
            const active = physicalClickEnabled && sameSelection(selection, { kind: "click", button: padBtn.button });
            const firstMacro = padBtn.items[0]?.macroName;
            return (
              <button
                key={padBtn.button}
                type="button"
                disabled={!physicalClickEnabled}
                class={physicalClickEnabled ? "tp-clickpad-btn" : "tp-clickpad-btn is-disabled"}
                title={!physicalClickEnabled ? t("map.clickDisabledTitle") : undefined}
                aria-pressed={active}
                onClick={() => {
                  if (physicalClickEnabled) onSelect({ kind: "click", button: padBtn.button });
                }}
              >
                <span class="tp-clickpad-btn-main">
                  <span>{padBtn.label}</span>
                  {physicalClickEnabled && padBtn.items.length > 0 && (
                    <span class="tp-count-badge num">{padBtn.items.length}</span>
                  )}
                </span>
                <span class="tp-clickpad-btn-sub">
                  {!physicalClickEnabled ? t("map.normalMouseClick") : firstMacro ? firstMacro : t("map.empty")}
                </span>
              </button>
            );
          })}
        </div>
      </div>

      {/* 2 Parmak (Büz/Aç) / 3 Parmak / 4 Parmak Şeridi */}
      <MultiFingerGestureStrip
        snapshot={snapshot}
        selection={selection}
        multi2={multi2}
        multi3={multi3}
        multi4={multi4}
        multiBlockedHint={multiBlockedHint}
        onSelect={onSelect}
      />
    </div>
  );
}
