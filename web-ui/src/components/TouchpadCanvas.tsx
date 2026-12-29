import { useEffect, useRef, useState } from "preact/hooks";
import { onBridgeEvent } from "../bridge/client";
import type {
  BindingDto,
  LiveTouchEvent,
  MapZoneSelection,
  SettingsPatchPayload,
  SurfaceMode,
  TouchpadMapSnapshot
} from "../bridge/types";
import { DEFAULT_HYBRID_LAYOUT } from "./touchpad/hybridLayoutMath";
import { SurfaceLayoutBarAndDrawer } from "./touchpad/SurfaceLayoutBarAndDrawer";
import { TouchpadHybridOverlaySvg } from "./touchpad/TouchpadHybridOverlaySvg";
import { TouchpadZoneGridAndRails } from "./touchpad/TouchpadZoneGridAndRails";
import { useHybridResizeDrag } from "./touchpad/useHybridResizeDrag";

interface TouchpadCanvasProps {
  snapshot: TouchpadMapSnapshot;
  filteredBindings: BindingDto[];
  selection: MapZoneSelection | null;
  activeGuideTarget?: string | null;
  drawerOpen?: boolean;
  onToggleDrawer?: () => void;
  onSwitchSurfaceMode?: (mode: SurfaceMode) => void;
  onPatchHybridOption?: (patch: SettingsPatchPayload) => Promise<void>;
  onSelect: (sel: MapZoneSelection | null) => void;
}

export function TouchpadCanvas({
  snapshot,
  filteredBindings,
  selection,
  activeGuideTarget = null,
  drawerOpen = false,
  onToggleDrawer,
  onSwitchSurfaceMode,
  onPatchHybridOption,
  onSelect
}: TouchpadCanvasProps) {
  const multi2 = filteredBindings.filter(
    (b) =>
      b.trigger.kind === "TipTap" ||
      ((b.trigger.kind === "MultiPinch" || b.trigger.kind === "MultiSpread") && b.trigger.fingers === 2)
  );
  const multi3 = filteredBindings.filter(
    (b) =>
      (b.trigger.kind === "MultiTap" ||
        b.trigger.kind === "MultiSwipe" ||
        b.trigger.kind === "MultiHold" ||
        b.trigger.kind === "MultiPinch" ||
        b.trigger.kind === "MultiSpread") &&
      b.trigger.fingers === 3
  );
  const multi4 = filteredBindings.filter(
    (b) =>
      (b.trigger.kind === "MultiTap" ||
        b.trigger.kind === "MultiSwipe" ||
        b.trigger.kind === "MultiHold" ||
        b.trigger.kind === "MultiPinch" ||
        b.trigger.kind === "MultiSpread") &&
      b.trigger.fingers === 4
  );
  const leftEdgeBindings = filteredBindings.filter(
    (b) => (b.trigger.kind === "EdgeSwipe" || b.trigger.kind === "EdgeTap" || b.trigger.kind === "EdgeHold") && b.trigger.edge === "Left"
  );
  const rightEdgeBindings = filteredBindings.filter(
    (b) => (b.trigger.kind === "EdgeSwipe" || b.trigger.kind === "EdgeTap" || b.trigger.kind === "EdgeHold") && b.trigger.edge === "Right"
  );
  const bottomEdgeBindings = filteredBindings.filter(
    (b) => (b.trigger.kind === "EdgeSwipe" || b.trigger.kind === "EdgeTap" || b.trigger.kind === "EdgeHold") && b.trigger.edge === "Bottom"
  );
  const topEdgeBindings = filteredBindings.filter(
    (b) => (b.trigger.kind === "EdgeSwipe" || b.trigger.kind === "EdgeTap" || b.trigger.kind === "EdgeHold") && b.trigger.edge === "Top"
  );
  const rightEdgeMode = snapshot.edgeModes.right ?? "CustomMacro";
  const topEdgeMode = snapshot.edgeModes.top ?? "CustomMacro";
  const leftClickBindings = filteredBindings.filter(
    (b) => b.trigger.kind === "RegionClick" && b.trigger.button === "Left"
  );
  const rightClickBindings = filteredBindings.filter(
    (b) => b.trigger.kind === "RegionClick" && b.trigger.button === "Right"
  );
  const disabledRegions = snapshot.disabledRegions ?? [];
  const multiBlockedHint = !snapshot.flags.bloke_jestleri;
  const surfaceMode: SurfaceMode = snapshot.surfaceMode ?? "TamYuzey";
  const isHybrid = surfaceMode === "HibritCerceve";
  const hybrid = snapshot.hybrid;
  const hybridZones = hybrid?.zoneModes ?? {};
  const hybridSleeping = hybrid?.sleepingCounts ?? {};
  const serverLayout = hybrid?.layout ?? DEFAULT_HYBRID_LAYOUT;

  const [liveTouch, setLiveTouch] = useState<LiveTouchEvent | null>(null);
  const liveFadeTimerRef = useRef<number | null>(null);

  const {
    boardRef,
    activeLayout,
    layoutHistory,
    setLayoutHistory,
    dragInfo,
    wallNotice,
    patchZoneMode,
    applyLayout,
    startResize
  } = useHybridResizeDrag({
    serverLayout,
    hybridZones,
    onPatchHybridOption
  });

  useEffect(() => {
    if (!isHybrid) {
      setLiveTouch(null);
      return;
    }
    const unsub = onBridgeEvent<LiveTouchEvent>("touch.live", (ev) => {
      if (!ev) return;
      if (liveFadeTimerRef.current !== null) {
        window.clearTimeout(liveFadeTimerRef.current);
        liveFadeTimerRef.current = null;
      }
      setLiveTouch(ev);
      if (!ev.active) {
        liveFadeTimerRef.current = window.setTimeout(() => {
          setLiveTouch(null);
          liveFadeTimerRef.current = null;
        }, 1200);
      }
    });
    return () => {
      unsub();
      if (liveFadeTimerRef.current !== null) {
        window.clearTimeout(liveFadeTimerRef.current);
        liveFadeTimerRef.current = null;
      }
    };
  }, [isHybrid]);

  return (
    <div
      class="tp-canvas-wrap"
      onClick={(e) => {
        if (e.target === e.currentTarget) onSelect(null);
      }}
    >
      <SurfaceLayoutBarAndDrawer
        isHybrid={isHybrid}
        hybrid={hybrid}
        drawerOpen={drawerOpen}
        onToggleDrawer={onToggleDrawer}
        onSwitchSurfaceMode={onSwitchSurfaceMode}
        onPatchHybridOption={onPatchHybridOption}
      />

      {/* Fiziksel Touchpad Çerçevesi — yüzey, kenarlar, ClickPad düğmeleri ve çoklu parmak */}
      {isHybrid ? (
        <TouchpadHybridOverlaySvg
          snapshot={snapshot}
          selection={selection}
          activeGuideTarget={activeGuideTarget}
          boardRef={boardRef}
          activeLayout={activeLayout}
          layoutHistory={layoutHistory}
          setLayoutHistory={setLayoutHistory}
          dragInfo={dragInfo}
          wallNotice={wallNotice}
          liveTouch={liveTouch}
          hybridZones={hybridZones}
          hybridSleeping={hybridSleeping}
          leftEdgeBindings={leftEdgeBindings}
          rightEdgeBindings={rightEdgeBindings}
          topEdgeBindings={topEdgeBindings}
          rightEdgeMode={rightEdgeMode}
          topEdgeMode={topEdgeMode}
          multi2={multi2}
          multi3={multi3}
          multi4={multi4}
          multiBlockedHint={multiBlockedHint}
          patchZoneMode={patchZoneMode}
          applyLayout={applyLayout}
          startResize={startResize}
          drawerOpen={drawerOpen}
          onToggleDrawer={onToggleDrawer}
          onPatchHybridOption={onPatchHybridOption}
          onSelect={onSelect}
        />
      ) : (
        <TouchpadZoneGridAndRails
          snapshot={snapshot}
          filteredBindings={filteredBindings}
          selection={selection}
          activeGuideTarget={activeGuideTarget}
          disabledRegions={disabledRegions}
          leftEdgeBindings={leftEdgeBindings}
          rightEdgeBindings={rightEdgeBindings}
          bottomEdgeBindings={bottomEdgeBindings}
          topEdgeBindings={topEdgeBindings}
          rightEdgeMode={rightEdgeMode}
          topEdgeMode={topEdgeMode}
          leftClickBindings={leftClickBindings}
          rightClickBindings={rightClickBindings}
          multi2={multi2}
          multi3={multi3}
          multi4={multi4}
          multiBlockedHint={multiBlockedHint}
          onSelect={onSelect}
        />
      )}
    </div>
  );
}
