import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable, onBridgeEvent } from "../bridge/client";
import type {
  AppBootstrapState,
  ApplicationIdentityDto,
  CalismaModu,
  ExplainTriggerResult,
  HybridZoneKey,
  HybridZoneMode,
  MapZoneSelection,
  NavTabId,
  PendingQuickBind,
  PickerFinishedEvent,
  SettingsPatchPayload,
  SurfaceMode,
  TouchpadMapSnapshot,
  TriggerRefDto
} from "../bridge/types";
import { BindingInspector, type SaveBindingRequest } from "../components/BindingInspector";
import { RefreshIcon } from "../components/Icons";
import type { GuideMissionId, GuideState } from "../guide/guideStore";
import { useI18n } from "../i18n";
import { TouchpadCanvas } from "../components/TouchpadCanvas";

type ContextFilter = "all" | "global" | "class" | "app";
export type MapSubView = "map" | "classes";

interface TouchpadMapViewProps {
  state?: AppBootstrapState;
  initialSubView?: MapSubView;
  selectionRequest?: { selection: MapZoneSelection; seq: number } | null;
  cancelPickerSignal?: number;
  hasExistingProfile?: boolean;
  showOnboardingGuide?: boolean;
  guideState?: GuideState;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  onStartMission?: (missionId: GuideMissionId) => void;
  onReopenOnboardingGuide?: () => void;
  onDismissOnboardingGuide?: () => void;
  onSetMode?: (mode: CalismaModu) => void;
  onNavigateTab?: (tab: NavTabId) => void;
  onOpenBlueprints?: () => void;
  onOpenSurfaceSetup?: () => void;
  hybridAnnouncementDismissed?: boolean;
  onDismissHybridAnnouncement?: () => void;
  onOpenHybridSetup?: () => void;
  onSetSurfaceMode?: (mode: SurfaceMode) => void;
  onPatchSettings?: (patch: SettingsPatchPayload) => Promise<void>;
  onPickerActiveChange?: (active: boolean) => void;
  onSnapshotChanged?: () => void;
  onStartQuickMacro?: (bind: PendingQuickBind) => void;
}

export function TouchpadMapView({
  state,
  initialSubView = "map",
  selectionRequest = null,
  cancelPickerSignal = 0,
  hasExistingProfile = false,
  showOnboardingGuide = false,
  guideState,
  activeGuideTarget = null,
  onGuideTargetDone,
  onStartMission,
  onReopenOnboardingGuide,
  onDismissOnboardingGuide,
  onSetMode,
  onNavigateTab,
  onOpenBlueprints,
  onOpenSurfaceSetup,
  hybridAnnouncementDismissed = false,
  onDismissHybridAnnouncement,
  onOpenHybridSetup,
  onSetSurfaceMode,
  onPatchSettings,
  onPickerActiveChange,
  onSnapshotChanged,
  onStartQuickMacro
}: TouchpadMapViewProps) {
  const { t, te } = useI18n();
  const [snapshot, setSnapshot] = useState<TouchpadMapSnapshot | null>(null);
  const [loading, setLoading] = useState(true);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [contextFilter, setContextFilter] = useState<ContextFilter>("all");
  const [selection, setSelection] = useState<MapZoneSelection | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);

  // AltGr application picker state
  const [pickingPurpose, setPickingPurpose] = useState<"bindingCondition" | null>(null);
  const [pickedBindingApp, setPickedBindingApp] = useState<ApplicationIdentityDto | null>(null);
  const guideTestBaselineRef = useRef<string | null>(null);

  const isTopLeftSelection = (sel: MapZoneSelection | null) =>
    Boolean(
      sel &&
        ((sel.kind === "region" && sel.region === 1) ||
          (sel.kind === "corner" && sel.corner === 1))
    );

  // Onboarding step 0: auto-advance if Top-Left is already selected
  useEffect(() => {
    if (activeGuideTarget === "map.top-left" && isTopLeftSelection(selection)) {
      onGuideTargetDone?.("map.top-left");
    }
    if (activeGuideTarget === "clipboard.bind" && !selection) {
      const isHybrid = state?.settings.yuzey_modu === "HibritCerceve";
      setSelection(isHybrid ? { kind: "corner", corner: 2 } : { kind: "region", region: 5 });
    }
  }, [activeGuideTarget, selection, state?.settings.yuzey_modu]);

  // Onboarding step 2: detect live Command Mode event
  useEffect(() => {
    if (activeGuideTarget !== "map.test-run" || state?.mode !== "Etkin") {
      guideTestBaselineRef.current = null;
      return;
    }
    const topEvent = state.recentEvents?.[0];
    const sig = topEvent ? `${topEvent.time}|${topEvent.text}` : "";
    if (guideTestBaselineRef.current === null) {
      guideTestBaselineRef.current = sig;
      return;
    }
    if (sig && sig !== guideTestBaselineRef.current) {
      guideTestBaselineRef.current = sig;
      const isHybrid = state.settings.yuzey_modu === "HibritCerceve";
      const lower = (topEvent?.text ?? "").toLowerCase();
      if (isHybrid || lower.includes("touchpad test") || lower.includes("touchpad testi")) {
        guideTestBaselineRef.current = null;
        onGuideTargetDone?.("map.test-run");
      }
    }
  }, [activeGuideTarget, state?.mode, state?.recentEvents, state?.settings.yuzey_modu]);

  useEffect(() => {
    if (!selectionRequest) return;
    setSelection(selectionRequest.selection);
  }, [selectionRequest?.seq]);

  useEffect(() => {
    onPickerActiveChange?.(pickingPurpose !== null);
  }, [pickingPurpose, onPickerActiveChange]);

  useEffect(() => {
    return () => onPickerActiveChange?.(false);
  }, [onPickerActiveChange]);

  useEffect(() => {
    if (cancelPickerSignal > 0 && pickingPurpose !== null) {
      void handleCancelPicker();
    }
  }, [cancelPickerSignal]);

  async function loadSnapshot(reload = false) {
    setLoading(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<TouchpadMapSnapshot>("map.getSnapshot", { reload });
      setSnapshot(next);
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? err.message : "Could not load Touchpad Map.");
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadSnapshot(false);
    const unsub = onBridgeEvent<PickerFinishedEvent>("picker.finished", (ev) => {
      setPickingPurpose(null);
      if (ev.error) {
        setErrorMessage(ev.error);
        return;
      }
      if (ev.cancelled) return;
      if (ev.purpose === "bindingCondition" && ev.identity) {
        setPickedBindingApp(ev.identity);
      }
    });
    return () => unsub();
  }, []);

  const filteredBindings = useMemo(() => {
    if (!snapshot) return [];
    if (contextFilter === "global") return snapshot.bindings.filter((b) => b.condition.kind === "Global");
    if (contextFilter === "class")
      return snapshot.bindings.filter((b) => b.condition.kind === "ForegroundApplicationClass");
    if (contextFilter === "app")
      return snapshot.bindings.filter((b) => b.condition.kind === "ForegroundApplication");
    return snapshot.bindings;
  }, [snapshot, contextFilter]);

  const filterCounts = useMemo(() => {
    const all = snapshot?.bindings ?? [];
    return {
      all: all.length,
      global: all.filter((b) => b.condition.kind === "Global").length,
      class: all.filter((b) => b.condition.kind === "ForegroundApplicationClass").length,
      app: all.filter((b) => b.condition.kind === "ForegroundApplication").length
    };
  }, [snapshot]);

  async function handleUpdateEdgeMode(edge: "Left" | "Bottom" | "Right" | "Top", mode: string) {
    const patch =
      edge === "Left"
        ? { sol_kenar_modu: mode }
        : edge === "Right"
          ? { sag_kenar_modu: mode }
          : edge === "Top"
            ? { ust_kenar_modu: mode }
            : { alt_kenar_modu: mode };
    await bridgeCall("settings.patch", patch);
    await loadSnapshot(false);
    onSnapshotChanged?.();
  }

  async function handleToggleRegionDisabled(region: number, disabled: boolean) {
    const current = snapshot?.disabledRegions ?? [];
    const nextSet = new Set(current);
    if (disabled) nextSet.add(region);
    else nextSet.delete(region);
    const next = Array.from(nextSet).sort((a, b) => a - b);
    await bridgeCall("settings.patch", { kapali_bolgeler: next });
    await loadSnapshot(false);
    onSnapshotChanged?.();
    if (activeGuideTarget === "map.disable-btn") {
      onGuideTargetDone?.("map.disable-btn");
    }
  }

  async function handleUpdateThreeFingerMode(mode: string) {
    await bridgeCall("settings.patch", { uc_parmak_modu: mode });
    await loadSnapshot(false);
    onSnapshotChanged?.();
  }

  async function handleSwitchSurface(mode: SurfaceMode) {
    if (onSetSurfaceMode) onSetSurfaceMode(mode);
    else await bridgeCall("settings.patch", { yuzey_modu: mode, yuzey_kurulum_tamam: true });
    setSelection(null);
    await loadSnapshot(false);
    onSnapshotChanged?.();
  }

  async function handleUpdateHybridZoneMode(zoneKey: HybridZoneKey, mode: HybridZoneMode) {
    const patch: SettingsPatchPayload = { hibrit_bolge_modlari: { [zoneKey]: mode } };
    if (onPatchSettings) await onPatchSettings(patch);
    else await bridgeCall("settings.patch", patch);
    await loadSnapshot(false);
    onSnapshotChanged?.();
    if (activeGuideTarget === "map.disable-btn") {
      onGuideTargetDone?.("map.disable-btn");
    }
  }

  async function handlePatchHybridOption(patch: SettingsPatchPayload) {
    if (onPatchSettings) await onPatchSettings(patch);
    else await bridgeCall("settings.patch", patch);
    await loadSnapshot(false);
    onSnapshotChanged?.();
    if (activeGuideTarget === "map.disable-btn") {
      onGuideTargetDone?.("map.disable-btn");
    }
  }

  async function handleStartPicker(purpose: "bindingCondition") {
    if (!isWebViewBridgeAvailable()) {
      setErrorMessage("AltGr app picking only works in the desktop WebView2 app.");
      return;
    }
    setErrorMessage(null);
    setPickingPurpose(purpose);
    try {
      await bridgeCall("picker.start", { purpose });
    } catch (err: unknown) {
      setPickingPurpose(null);
      setErrorMessage(err instanceof Error ? err.message : "Could not start picker.");
    }
  }

  async function handleCancelPicker() {
    setPickingPurpose(null);
    try {
      await bridgeCall("picker.cancel");
    } catch {
      // Ignore cancellation errors if picker is already closed.
    }
  }

  async function handleSaveBinding(req: SaveBindingRequest) {
    const res = await bridgeCall<{ savedId: string; snapshot: TouchpadMapSnapshot }>("map.saveBinding", req);
    setSnapshot(res.snapshot);
    onSnapshotChanged?.();
    if (activeGuideTarget === "clipboard.bind") {
      const savedMacro = (res.snapshot?.macros ?? snapshot?.macros ?? []).find((m) => m.id === req.macroId);
      const lowerName = (savedMacro?.name ?? "").toLowerCase();
      const isClipboard =
        req.macroId === "builtin-clipboard-mode" ||
        lowerName.includes("clipboard") ||
        lowerName.includes("pano");
      if (isClipboard) {
        setErrorMessage(null);
        onGuideTargetDone?.("clipboard.bind");
      } else {
        setErrorMessage("Select 'Clipboard Mode' as the macro to complete this step.");
      }
    }
  }

  async function handleDeleteBinding(id: string) {
    const res = await bridgeCall<{ snapshot: TouchpadMapSnapshot }>("map.deleteBinding", { id });
    setSnapshot(res.snapshot);
    onSnapshotChanged?.();
  }

  async function handleExplainTrigger(trigger: TriggerRefDto): Promise<ExplainTriggerResult> {
    return await bridgeCall<ExplainTriggerResult>("map.explainTrigger", { trigger });
  }

  if (loading && !snapshot) {
    return (
      <section class="surface-panel pending-slice-card">
        <p class="pending-slice-desc">{t("map.loading")}</p>
      </section>
    );
  }

  if (!snapshot) {
    return (
      <section class="surface-panel pending-slice-card">
        <h2 class="pending-slice-title">{t("map.errorTitle")}</h2>
        <p class="pending-slice-desc">{te(errorMessage) || te("Could not read profile data.")}</p>
        <button type="button" class="btn" onClick={() => void loadSnapshot(true)}>
          {t("map.retry")}
        </button>
      </section>
    );
  }

  return (
    <div class="map-view-shell">
      {errorMessage && (
        <div class="error-inline-banner" role="alert">
          <span>{te(errorMessage)}</span>
          <button type="button" class="btn btn--compact" onClick={() => setErrorMessage(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      )}

      {hasExistingProfile &&
        !hybridAnnouncementDismissed &&
        (snapshot.surfaceMode ?? "TamYuzey") !== "HibritCerceve" && (
          <div class="tp-discovery-banner" role="status">
            <span>
              <strong>{t("map.discovery.title")}</strong>{t("map.discovery.body")}
            </span>
            <div class="tp-discovery-actions">
              <button
                type="button"
                class="btn btn--primary btn--compact"
                onClick={() => onOpenHybridSetup?.()}
              >
                {t("map.discovery.explore")}
              </button>
              <button
                type="button"
                class="btn btn--ghost btn--compact"
                aria-label={t("map.discovery.dismissAria")}
                onClick={() => onDismissHybridAnnouncement?.()}
              >
                ×
              </button>
            </div>
          </div>
        )}

      <div
        class="tp-map-layout"
        onClick={(e) => {
          if (e.target === e.currentTarget) setSelection(null);
        }}
      >
        <TouchpadCanvas
          snapshot={snapshot}
          filteredBindings={filteredBindings}
          selection={selection}
          activeGuideTarget={activeGuideTarget}
          drawerOpen={drawerOpen}
          onToggleDrawer={() => setDrawerOpen((v) => !v)}
          onSwitchSurfaceMode={(m) => void handleSwitchSurface(m)}
          onPatchHybridOption={handlePatchHybridOption}
          onSelect={(sel) => {
            setSelection(sel);
            if (activeGuideTarget === "map.top-left" && isTopLeftSelection(sel)) {
              onGuideTargetDone?.("map.top-left");
            }
          }}
        />
        <div style={{ display: "flex", flexDirection: "column", gap: "10px", minWidth: 0 }}>
          <div class="tp-toolbar-right" style={{ justifyContent: "space-between" }}>
            <label class="tp-filter-bar">
              <span class="tp-filter-label">{t("map.filterLabel")}</span>
              <select
                class="field-control tp-filter-select num"
                aria-label={t("map.filterAria")}
                value={contextFilter}
                onChange={(e) => setContextFilter((e.target as HTMLSelectElement).value as ContextFilter)}
              >
                <option value="all">{t("map.filter.all", { count: filterCounts.all })}</option>
                <option value="global">{t("map.filter.global", { count: filterCounts.global })}</option>
                <option value="class">{t("map.filter.class", { count: filterCounts.class })}</option>
                <option value="app">{t("map.filter.app", { count: filterCounts.app })}</option>
              </select>
            </label>

            <div style={{ display: "flex", alignItems: "center", gap: "6px" }}>
              <button type="button" class="btn" disabled={loading} onClick={() => void loadSnapshot(true)}>
                <RefreshIcon />
                <span>{t("map.refresh")}</span>
              </button>
            </div>
          </div>
          {selection ? (
            <BindingInspector
              snapshot={snapshot}
              filteredBindings={filteredBindings}
              selection={selection}
              pickedIdentity={pickedBindingApp}
              pickingActive={pickingPurpose === "bindingCondition"}
              activeGuideTarget={activeGuideTarget}
              onStartPickApp={() => void handleStartPicker("bindingCondition")}
              onCancelPickApp={() => void handleCancelPicker()}
              onSaveBinding={handleSaveBinding}
              onDeleteBinding={handleDeleteBinding}
              onExplainTrigger={handleExplainTrigger}
              onUpdateEdgeMode={handleUpdateEdgeMode}
              onToggleRegionDisabled={handleToggleRegionDisabled}
              onUpdateThreeFingerMode={handleUpdateThreeFingerMode}
              onUpdateHybridZoneMode={handleUpdateHybridZoneMode}
              onStartQuickMacro={onStartQuickMacro}
            />
          ) : (
            <aside class="surface-panel tp-inspector tp-inspector--empty" aria-label={t("map.inspectorAria")}>
              {t("map.emptyInspector")}
            </aside>
          )}
        </div>
      </div>
    </div>
  );
}
