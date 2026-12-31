import type { RefObject } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import type { Dispatch, StateUpdater } from "preact/hooks";
import { paintTouchpadEbru } from "../../utils/ebruSurface";
import { useI18n, type I18nKey } from "../../i18n";
import type {
  BindingDto,
  HybridFrameLayoutDto,
  HybridZoneKey,
  HybridZoneMode,
  LiveTouchEvent,
  MapZoneSelection,
  SettingsPatchPayload,
  TouchpadMapSnapshot
} from "../../bridge/types";
import {
  DEFAULT_HYBRID_LAYOUT,
  LIVE_ZONE_LABELS,
  type ResizeHandleId,
  edgeModeLabel,
  sameSelection
} from "./hybridLayoutMath";
import { MultiFingerGestureStrip } from "./MultiFingerGestureStrip";

interface TouchpadHybridOverlaySvgProps {
  snapshot: TouchpadMapSnapshot;
  selection: MapZoneSelection | null;
  activeGuideTarget?: string | null;
  boardRef: RefObject<HTMLDivElement>;
  activeLayout: HybridFrameLayoutDto;
  layoutHistory: HybridFrameLayoutDto[];
  setLayoutHistory: Dispatch<StateUpdater<HybridFrameLayoutDto[]>>;
  dragInfo: { label: string; removeZone?: HybridZoneKey } | null;
  wallNotice: boolean;
  liveTouch: LiveTouchEvent | null;
  hybridZones: Partial<Record<HybridZoneKey, HybridZoneMode>>;
  hybridSleeping: Partial<Record<HybridZoneKey, number>>;
  leftEdgeBindings: BindingDto[];
  rightEdgeBindings: BindingDto[];
  topEdgeBindings: BindingDto[];
  rightEdgeMode: string;
  topEdgeMode: string;
  multi2: BindingDto[];
  multi3: BindingDto[];
  multi4: BindingDto[];
  multiBlockedHint: boolean;
  patchZoneMode: (zoneKey: HybridZoneKey, mode: HybridZoneMode) => void;
  applyLayout: (next: HybridFrameLayoutDto, pushUndo?: boolean) => void;
  startResize: (handle: ResizeHandleId, e: PointerEvent) => void;
  drawerOpen?: boolean;
  onToggleDrawer?: () => void;
  onPatchHybridOption?: (patch: SettingsPatchPayload) => Promise<void>;
  onSelect: (sel: MapZoneSelection | null) => void;
}

export function TouchpadHybridOverlaySvg({
  snapshot,
  selection,
  activeGuideTarget = null,
  boardRef,
  activeLayout,
  layoutHistory,
  setLayoutHistory,
  dragInfo,
  wallNotice,
  liveTouch,
  hybridZones,
  hybridSleeping,
  leftEdgeBindings,
  rightEdgeBindings,
  topEdgeBindings,
  rightEdgeMode,
  topEdgeMode,
  multi2,
  multi3,
  multi4,
  multiBlockedHint,
  patchZoneMode,
  applyLayout,
  startResize,
  drawerOpen = false,
  onToggleDrawer,
  onPatchHybridOption,
  onSelect
}: TouchpadHybridOverlaySvgProps) {
  const { lang, t } = useI18n();
  const [hoveredRail, setHoveredRail] = useState<"Left" | "Right" | "Top" | null>(null);
  const liveZoneText = (zone: string) => {
    const key = `tp.hybrid.zone.${zone}` as I18nKey;
    return zone in LIVE_ZONE_LABELS ? t(key) : zone;
  };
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
      aria-label={t("tp.hybrid.surfaceAria")}
      onClick={(e) => {
        if (e.target === e.currentTarget) onSelect(null);
      }}
    >
      <canvas ref={ebruCanvasRef} class="tp-ebru-canvas" aria-hidden="true" />
      <div
        ref={boardRef}
        class="tp-hybrid-board"
        onClick={(e) => {
          if (e.target === e.currentTarget) onSelect(null);
        }}
      >
        <div class="tp-hzone-center-abs" onClick={() => onSelect(null)}>
          <strong>{t("tp.hybrid.mouseArea")}</strong>
          {wallNotice && <span class="tp-hwarn-pill">{t("tp.hybrid.minSafeArea")}</span>}
          {dragInfo && <span class={`tp-hdrag-badge ${dragInfo.removeZone ? "is-remove" : ""}`}>{dragInfo.label}</span>}
        </div>

        {liveTouch && (
          <>
            <span
              class={`tp-live-finger ${liveTouch.zone === "Merkez" ? "is-mouse" : "is-zone"} ${!liveTouch.active ? "is-fading" : ""}`}
              style={{ left: `${liveTouch.nx * 100}%`, top: `${liveTouch.ny * 100}%` }}
              aria-hidden="true"
            />
            <span class={`tp-live-pill ${liveTouch.zone === "Merkez" ? "is-mouse" : "is-zone"} ${!liveTouch.active ? "is-fading" : ""}`}>
              {liveZoneText(liveTouch.zone)}
              {liveTouch.count > 1 ? ` · ${t("tp.hybrid.fingersCount", { count: liveTouch.count })}` : ""}
            </span>
          </>
        )}

        {(() => {
          const l = activeLayout;
          const topMidLeft = l.k1WidthPct;
          const topMidWidth = Math.max(0, 100 - l.k1WidthPct - l.k2WidthPct);
          const leftHeight = Math.max(6, 100 - l.leftBottomGapPct - l.k1HeightPct);
          const rightHeight = Math.max(6, 100 - l.rightBottomGapPct - l.k2HeightPct);

          const k1ArmW = Math.min(100, (l.leftWidthPct / Math.max(1, l.k1WidthPct)) * 100);
          const k1ArmH = Math.min(100, (l.topHeightPct / Math.max(1, l.k1HeightPct)) * 100);
          const k1IsL = l.k1HeightPct > l.topHeightPct + 0.1 && l.k1WidthPct > l.leftWidthPct + 0.1;

          const k2ArmW = Math.min(100, (l.rightWidthPct / Math.max(1, l.k2WidthPct)) * 100);
          const k2ArmH = Math.min(100, (l.topHeightPct / Math.max(1, l.k2HeightPct)) * 100);
          const k2IsL = l.k2HeightPct > l.topHeightPct + 0.1 && l.k2WidthPct > l.rightWidthPct + 0.1;

          const k1Clip = `polygon(0% 0%, 100% 0%, 100% ${k1ArmH}%, ${k1ArmW}% ${k1ArmH}%, ${k1ArmW}% 100%, 0% 100%)`;
          const k1Points = `1,1 99,1 99,${k1ArmH} ${k1ArmW},${k1ArmH} ${k1ArmW},99 1,99`;
          const k2Clip = `polygon(0% 0%, 100% 0%, 100% 100%, ${100 - k2ArmW}% 100%, ${100 - k2ArmW}% ${k2ArmH}%, 0% ${k2ArmH}%)`;
          const k2Points = `1,1 99,1 99,99 ${100 - k2ArmW},99 ${100 - k2ArmW},${k2ArmH} 1,${k2ArmH}`;

          const railMax = 92;
          const leftTopEnd = Math.min(l.k1HeightPct, railMax);
          const rightTopEnd = Math.min(l.k2HeightPct, railMax);

          const blocks: {
            key: HybridZoneKey;
            label: string;
            sel: MapZoneSelection;
            sub?: string;
            hasSlideRail?: boolean;
            lShape?: { clipPath: string; svgPoints: string; armH: number };
            closeLeft?: boolean;
            style: Record<string, string>;
            handles: { id: ResizeHandleId; cls: string; style?: Record<string, string> }[];
          }[] = [
            {
              key: "K1",
              label: t("tp.hybrid.zone.K1"),
              sel: { kind: "corner", corner: 1 },
              lShape: k1IsL ? { clipPath: k1Clip, svgPoints: k1Points, armH: k1ArmH } : undefined,
              style: { left: "0%", top: "0%", width: `${l.k1WidthPct}%`, height: `${l.k1HeightPct}%` },
              handles: [
                { id: "k1-right", cls: "tp-hresize--e", style: { top: "0%", height: `${k1ArmH}%` } },
                { id: "k1-bottom", cls: "tp-hresize--s", style: { left: "0%", width: `${k1ArmW}%` } }
              ]
            },
            {
              key: "UstOrta",
              label: t("tp.hybrid.zone.UstOrta"),
              sel: { kind: "edge", edge: "Top" },
              style: { left: `${topMidLeft}%`, top: "0%", width: `${topMidWidth}%`, height: `${l.topHeightPct}%` },
              handles: [{ id: "top-bottom", cls: "tp-hresize--s" }]
            },
            {
              key: "K2",
              label: t("tp.hybrid.zone.K2"),
              sel: { kind: "corner", corner: 2 },
              lShape: k2IsL ? { clipPath: k2Clip, svgPoints: k2Points, armH: k2ArmH } : undefined,
              closeLeft: true,
              style: { right: "0%", top: "0%", width: `${l.k2WidthPct}%`, height: `${l.k2HeightPct}%` },
              handles: [
                { id: "k2-left", cls: "tp-hresize--w", style: { top: "0%", height: `${k2ArmH}%` } },
                { id: "k2-bottom", cls: "tp-hresize--s", style: { left: `${100 - k2ArmW}%`, width: `${k2ArmW}%` } }
              ]
            },
            {
              key: "SolKenar",
              label: t("tp.hybrid.zone.SolKenar"),
              sel: { kind: "edge", edge: "Left" },
              style: { left: "0%", top: `${l.k1HeightPct}%`, width: `${l.leftWidthPct}%`, height: `${leftHeight}%` },
              handles: [
                { id: "left-right", cls: "tp-hresize--e" },
                { id: "left-bottom", cls: "tp-hresize--s" }
              ]
            },
            {
              key: "SagKenar",
              label: t("tp.hybrid.zone.SagKenar"),
              sel: { kind: "edge", edge: "Right" },
              style: { right: "0%", top: `${l.k2HeightPct}%`, width: `${l.rightWidthPct}%`, height: `${rightHeight}%` },
              handles: [
                { id: "right-left", cls: "tp-hresize--w" },
                { id: "right-bottom", cls: "tp-hresize--s" }
              ]
            }
          ];

          return (
            <>
              {blocks.map((b) => {
                const mode = hybridZones[b.key] ?? "FareAlani";
                const isSelected = sameSelection(selection, b.sel);
                const removing = dragInfo?.removeZone === b.key;
                const sleepCount = hybridSleeping[b.key] ?? 0;
                const tip =
                  mode !== "Aktif"
                    ? t("tp.hybrid.tipInactive", { label: b.label })
                    : sleepCount > 0
                      ? t("tp.hybrid.tipActiveCount", { label: b.label, count: sleepCount })
                      : t("tp.hybrid.tipActiveSub", { label: b.label, sub: b.sub ?? t("tp.hybrid.tap") });
                return (
                  <div
                    key={b.key}
                    class={`tp-hblock ${b.lShape ? "tp-hblock--lshape" : ""} ${removing ? "is-removing" : ""}`}
                    data-mode={mode}
                    data-selected={isSelected ? "true" : "false"}
                    style={b.style}
                  >
                    <div
                      role="button"
                      tabIndex={0}
                      class={`tp-hblock-btn ${b.lShape ? "tp-hblock-btn--lshape" : ""}${activeGuideTarget === "map.top-left" && b.key === "K1" ? " guide-pulse" : ""}`}
                      data-guide-active={activeGuideTarget === "map.top-left" && b.key === "K1" ? "true" : undefined}
                      style={b.lShape ? { clipPath: b.lShape.clipPath } : undefined}
                      aria-pressed={isSelected}
                      title={tip}
                      onClick={() => onSelect(b.sel)}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" || e.key === " ") {
                          e.preventDefault();
                          onSelect(b.sel);
                        }
                      }}
                    >
                      {b.lShape ? (
                        <>
                          <svg class="tp-hl-outline" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
                            <polygon points={b.lShape.svgPoints} vector-effect="non-scaling-stroke" />
                          </svg>
                          <div class="tp-hzone-copy" style={{ height: `${b.lShape.armH}%` }}>
                            <span class="tp-hzone-title">{b.label}</span>
                            {mode !== "Aktif" && (
                              <button
                                type="button"
                                class="tp-hzone-sub tp-hzone-enable"
                                style={{ background: "none", border: "none", padding: 0, cursor: "pointer" }}
                                onClick={(e) => {
                                  e.stopPropagation();
                                  patchZoneMode(b.key, "Aktif");
                                  onSelect(b.sel);
                                }}
                              >
                                {t("tp.hybrid.enable")}
                              </button>
                            )}
                          </div>
                        </>
                      ) : (
                        <>
                          <span class="tp-hzone-title">{b.label}</span>
                          {mode !== "Aktif" && (
                            <button
                              type="button"
                              class="tp-hzone-sub tp-hzone-enable"
                              style={{ background: "none", border: "none", padding: 0, cursor: "pointer" }}
                              onClick={(e) => {
                                e.stopPropagation();
                                patchZoneMode(b.key, "Aktif");
                                onSelect(b.sel);
                              }}
                            >
                              {t("tp.hybrid.enable")}
                            </button>
                          )}
                        </>
                      )}
                    </div>

                    {mode === "Aktif" && (
                      <button
                        type="button"
                        class={`tp-hclose-btn ${b.closeLeft ? "tp-hclose-btn--left" : ""}`}
                        title={t("tp.hybrid.disableTitle")}
                        aria-label={t("tp.hybrid.disableAria", { label: b.label })}
                        onClick={(e) => {
                          e.stopPropagation();
                          patchZoneMode(b.key, "FareAlani");
                          if (isSelected) onSelect(null);
                        }}
                      >
                        ×
                      </button>
                    )}
                    {b.handles.map((h) => (
                      <span
                        key={h.id}
                        class={`tp-hresize ${h.cls}`}
                        style={h.style}
                        onClick={(e) => e.stopPropagation()}
                        onPointerDown={(e) => startResize(h.id, e)}
                      />
                    ))}
                  </div>
                );
              })}

              {/* Thin edge scroll rails (upper 3/5 of left/right edges; lower 2/5 open) */}
              {(
                [
                  {
                    edge: "Left" as const,
                    label: t("tp.hybrid.railLeft", { label: edgeModeLabel(snapshot.edgeModes.left, leftEdgeBindings.length, lang) }),
                    cls: "tp-hrail--left",
                    segments: [
                      { top: "0%", height: `${(leftTopEnd / railMax) * 100}%` },
                      ...(leftTopEnd < railMax
                        ? [{ top: `${(leftTopEnd / railMax) * 100}%`, height: `${((railMax - leftTopEnd) / railMax) * 100}%` }]
                        : [])
                    ]
                  },
                  {
                    edge: "Right" as const,
                    label: t("tp.hybrid.railRight", { label: edgeModeLabel(rightEdgeMode, rightEdgeBindings.length, lang) }),
                    cls: "tp-hrail--right",
                    segments: [
                      { top: "0%", height: `${(rightTopEnd / railMax) * 100}%` },
                      ...(rightTopEnd < railMax
                        ? [{ top: `${(rightTopEnd / railMax) * 100}%`, height: `${((railMax - rightTopEnd) / railMax) * 100}%` }]
                        : [])
                    ]
                  },
                  {
                    edge: "Top" as const,
                    label: t("tp.hybrid.railTop", { label: edgeModeLabel(topEdgeMode, topEdgeBindings.length, lang) }),
                    cls: "tp-hrail--top",
                    segments: [
                      { left: "0%", width: `${l.k1WidthPct}%` },
                      { left: `${topMidLeft}%`, width: `${topMidWidth}%` },
                      { left: `${100 - l.k2WidthPct}%`, width: `${l.k2WidthPct}%` }
                    ]
                  }
                ]
              ).map((rail) => {
                const isSelected = sameSelection(selection, { kind: "edgeRail", edge: rail.edge });
                const isHovered = hoveredRail === rail.edge || isSelected;
                return (
                  <div
                    key={rail.edge}
                    class={`tp-hrail ${rail.cls} ${isHovered ? "is-hovered" : ""} ${isSelected ? "is-selected" : ""}`}
                    title={rail.label}
                    aria-pressed={isSelected}
                    onMouseEnter={() => setHoveredRail(rail.edge)}
                    onMouseLeave={() => setHoveredRail((cur) => (cur === rail.edge ? null : cur))}
                    onClick={(e) => {
                      e.stopPropagation();
                      onSelect({ kind: "edgeRail", edge: rail.edge });
                    }}
                  >
                    {isHovered ? (
                      <span class="tp-hrail-solid" />
                    ) : (
                      rail.segments.map((seg, idx) => (
                        <span key={idx} class="tp-hrail-seg" style={seg} />
                      ))
                    )}
                  </div>
                );
              })}
            </>
          );
        })()}
      </div>

      <div class="tp-hpresets" role="group" aria-label={t("tp.hybrid.presetsAria")}>
        <button
          type="button"
          class="btn btn--compact"
          onClick={() => {
            applyLayout(DEFAULT_HYBRID_LAYOUT);
            void onPatchHybridOption?.({
              hibrit_bolge_modlari: { K1: "Aktif", K2: "Aktif", UstOrta: "Aktif", SolKenar: "Aktif", SagKenar: "Aktif", K3: "FareAlani", K4: "FareAlani", AltOrta: "FareAlani" }
            });
          }}
        >
          {t("tp.hybrid.presetRecommended")}
        </button>
        <button
          type="button"
          class="btn btn--compact"
          onClick={() => {
            void onPatchHybridOption?.({
              hibrit_bolge_modlari: { K1: "FareAlani", K2: "FareAlani", UstOrta: "FareAlani", SolKenar: "Aktif", SagKenar: "Aktif" }
            });
          }}
        >
          {t("tp.hybrid.presetSides")}
        </button>
        <button
          type="button"
          class="btn btn--compact"
          onClick={() => {
            void onPatchHybridOption?.({
              hibrit_bolge_modlari: { K1: "Aktif", K2: "Aktif", UstOrta: "FareAlani", SolKenar: "FareAlani", SagKenar: "FareAlani" }
            });
          }}
        >
          {t("tp.hybrid.presetCorners")}
        </button>
        <button
          type="button"
          class="btn btn--compact"
          disabled={layoutHistory.length === 0}
          onClick={() => {
            const prev = layoutHistory[layoutHistory.length - 1];
            if (!prev) return;
            setLayoutHistory((h) => h.slice(0, -1));
            void onPatchHybridOption?.({ hibrit_cerceve_duzeni: prev });
          }}
        >
          {t("tp.hybrid.undo")}
        </button>
        <button
          type="button"
          class="btn btn--compact"
          onClick={() => applyLayout(DEFAULT_HYBRID_LAYOUT)}
        >
          {t("tp.hybrid.reset")}
        </button>
        {onToggleDrawer && (
          <button
            type="button"
            class="btn btn--compact"
            aria-pressed={drawerOpen}
            onClick={() => onToggleDrawer()}
          >
            {t("map.layoutSettingsBtn")}
          </button>
        )}
      </div>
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
