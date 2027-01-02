import { useEffect, useRef, useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable, onBridgeEvent } from "./bridge/client";
import type {
  AppBootstrapState,
  CalismaModu,
  MapZoneSelection,
  NavTabId,
  PendingQuickBind,
  SettingsPatchPayload,
  ThemePreference
} from "./bridge/types";
import { AppShell } from "./components/AppShell";
import { CommandPalette, type CommandPaletteTarget } from "./components/CommandPalette";
import { GuideStrip } from "./components/GuideStrip";
import { GuideIntroModal } from "./components/GuideIntroModal";
import { SurfaceOnboarding, buildHybridPatch, type HybridTuneState } from "./components/SurfaceOnboarding";
import { I18nProvider, normalizeLang, translate } from "./i18n";
import {
  advanceMissionStep,
  dismissGuideMission,
  getActiveGuideStep,
  getEffectiveGuideForTab,
  getGuideCompletionMessage,
  loadGuideState,
  loadSeenGuideIntros,
  markGuideIntroSeen,
  resolveGuideIntroKey,
  startGuideMission,
  type GuideIntroKey,
  type GuideMissionId,
  type GuideState
} from "./guide/guideStore";
import { OverviewView } from "./views/OverviewView";
import { TouchpadMapView, type MapSubView } from "./views/TouchpadMapView";
import { GestureStudioView } from "./views/GestureStudioView";
import { MacroLibraryAndEditorView, type MacroSubView } from "./views/MacroLibraryAndEditorView";
import { ImageTemplateLibraryPanel } from "./views/macros/ImageTemplateLibraryPanel";
import { ToolsView, type ToolsSubTab } from "./views/ToolsView";
import { SettingsView } from "./views/SettingsView";
import { DiagnosticsView } from "./views/DiagnosticsView";

const INITIAL_FALLBACK_STATE: AppBootstrapState = {
  mode: "Tani",
  modeLabel: "No commands",
  status: "Loading status...",
  resolvedTheme: "dark",
  deviceMissing: false,
  clickGuardActive: false,
  clickGuardInstalled: false,
  startWithWindows: false,
  settingsPath: "",
  traceFolder: "",
  broadcastStatus: "Off",
  recentEvents: [],
  settings: {
    bloke_jestleri: false,
    imlec_yakalama: true,
    tik_engelleme: true,
    tepsiye_kucult: true,
    tepside_baslat: false,
    baslangic_modu: "Tani",
    son_calisma_modu: null,
    tema: "Koyu",
    dil: "en",
    oyun_korumasi: true,
    pano_onizleme: true,
    pano_overlay_konum: "bottom-right",
    pano_temizleme_modu: "never",
    pano_temizleme_dk: 30,
    pano_tumunu_sil_onay: "confirm",
    pano_otomatik_yakala: false,
    pano_gecmis_log: false,
    pano_gecmis_gorsel_kaydet: false,
    ses_yayin: false,
    ses_yayin_mikrofon: false,
    ses_oyunlarda: false,
    sol_kenar_modu: "Volume",
    alt_kenar_modu: "Brightness",
    yuzey_modu: "TamYuzey",
    yuzey_kurulum_tamam: true,
    hibrit_duyuru_kapatildi: false,
    hibrit_el: "Sag",
    hibrit_alt_tik: true,
    hibrit_birincil_ses: true,
    hibrit_ikincil_kenar: false,
    hibrit_cizim_tetigi: "KoseIceCek"
  },
  counts: { gestures: 0, macros: 0, bindings: 0, sounds: 0 }
};

function applyDocumentTheme(state: AppBootstrapState): void {
  const pref = state.settings.tema;
  let resolved: "dark" | "light";
  if (pref === "Acik") {
    resolved = "light";
  } else if (pref === "Koyu") {
    resolved = "dark";
  } else if (state.resolvedTheme === "light" || state.resolvedTheme === "dark") {
    resolved = state.resolvedTheme;
  } else {
    resolved = window.matchMedia?.("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }
  document.documentElement.dataset.theme = resolved;
  try {
    localStorage.setItem("ct-theme", resolved);
  } catch {
    // Ignore unavailable localStorage.
  }
}

function initialPreviewTab(): NavTabId {
  if (isWebViewBridgeAvailable()) return "overview";
  try {
    const params = new URLSearchParams(window.location.search);
    const t = params.get("tab");
    const sub = params.get("sub");
    if (t === "blueprints") return "macros";
    if (t === "targets" || (t === "macros" && sub === "templates")) return "targets";
    if (
      t === "overview" ||
      t === "map" ||
      t === "gestures" ||
      t === "macros" ||
      t === "tools" ||
      t === "settings" ||
      t === "diagnostics"
    ) {
      return t;
    }
  } catch {
    // Ignore unavailable localStorage.
  }
  return "overview";
}

function initialMacroEditorMode(): boolean {
  if (isWebViewBridgeAvailable()) return false;
  try {
    return new URLSearchParams(window.location.search).get("editor") === "1";
  } catch {
    return false;
  }
}

function initialToolsSubTab(): ToolsSubTab {
  if (isWebViewBridgeAvailable()) return "clipboard";
  try {
    const sub = new URLSearchParams(window.location.search).get("sub");
    if (sub === "sound" || sub === "clipboard") {
      return sub;
    }
  } catch {
    return "clipboard";
  }
  return "clipboard";
}

function initialMapSubView(): MapSubView {
  if (isWebViewBridgeAvailable()) return "map";
  try {
    const sub = new URLSearchParams(window.location.search).get("sub");
    return sub === "classes" ? "classes" : "map";
  } catch {
    return "map";
  }
}

function initialMacroSubView(): MacroSubView {
  if (isWebViewBridgeAvailable()) return "macros";
  try {
    const params = new URLSearchParams(window.location.search);
    const tab = params.get("tab");
    const sub = params.get("sub");
    if (tab === "blueprints" || sub === "blueprints") return "blueprints";
    if (sub === "examples") return "examples";
    if (sub === "classes") return "classes";
    return "macros";
  } catch {
    return "macros";
  }
}

function initialPreviewThemeOverride(): "dark" | "light" | null {
  if (isWebViewBridgeAvailable()) return null;
  try {
    const th = new URLSearchParams(window.location.search).get("theme");
    if (th === "dark" || th === "light") return th;
  } catch {
    // Ignore unavailable localStorage.
  }
  return null;
}

export function App() {
  const [state, setState] = useState<AppBootstrapState>(INITIAL_FALLBACK_STATE);
  const [activeTab, setActiveTab] = useState<NavTabId>(initialPreviewTab);
  const [mapSubView, setMapSubView] = useState<MapSubView>(initialMapSubView);
  const [mapSelectionRequest, setMapSelectionRequest] = useState<{ selection: MapZoneSelection; seq: number } | null>(
    null
  );
  const mapSelectionSeqRef = useRef(0);
  const [macroSubView, setMacroSubView] = useState<MacroSubView>(initialMacroSubView);
  const [toolsSubTab, setToolsSubTab] = useState<ToolsSubTab>(initialToolsSubTab);
  const [openMacroRequest, setOpenMacroRequest] = useState<{ id: string; seq: number } | null>(null);
  const openMacroSeqRef = useRef(0);
  const [quickMacroRequest, setQuickMacroRequest] = useState<{ seq: number; bind: PendingQuickBind } | null>(null);
  const quickMacroSeqRef = useRef(0);
  const [focusedTargetId, setFocusedTargetId] = useState<string | null>(null);
  const [returnToMacroEditorFromTargets, setReturnToMacroEditorFromTargets] = useState(false);

  const [busyMode, setBusyMode] = useState(false);
  const [reloading, setReloading] = useState(false);
  const [savingKeys, setSavingKeys] = useState<Partial<Record<keyof SettingsPatchPayload, boolean>>>({});
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const [paletteOpen, setPaletteOpen] = useState(false);
  const [pickerActive, setPickerActive] = useState(false);
  const [cancelPickerSignal, setCancelPickerSignal] = useState(0);
  const [trainingActive, setTrainingActive] = useState(false);
  const [macroDirty, setMacroDirty] = useState(false);
  const [pendingNav, setPendingNav] = useState<{
    reason: "training" | "macroDirty";
    target: CommandPaletteTarget;
  } | null>(null);
  const [guardBusy, setGuardBusy] = useState(false);
  const [onboardingOverlay, setOnboardingOverlay] = useState<"choose" | "hybrid-tune" | null>(null);
  const [guideReopened, setGuideReopened] = useState(false);
  const [bootstrapLoaded, setBootstrapLoaded] = useState(false);
  const [guideState, setGuideState] = useState<GuideState>(loadGuideState);
  const [completedBanner, setCompletedBanner] = useState<GuideMissionId | null>(null);
  const [seenIntros, setSeenIntros] = useState<GuideIntroKey[]>(loadSeenGuideIntros);

  const activeGuide = getEffectiveGuideForTab(guideState, activeTab);
  const activeGuideTarget = activeGuide?.step.target ?? null;
  const activeIntroKey = activeGuide
    ? resolveGuideIntroKey(activeGuide.mission.id, state.settings.yuzey_modu)
    : null;

  function handleStartGuideMission(missionId: GuideMissionId) {
    setCompletedBanner(null);
    const next = startGuideMission(guideState, missionId);
    const targetTab = getActiveGuideStep(next)?.step.tab ?? null;
    setGuideState(next);
    if (targetTab) {
      requestNavigation({ tab: targetTab, ...(targetTab === "tools" ? { toolsSub: "clipboard" as ToolsSubTab } : {}) });
    }
  }

  function handleSkipGuideStep() {
    if (!activeGuide) return;
    const { next, completedMission } = advanceMissionStep(guideState, activeGuide.mission.id);
    setGuideState(next);
    if (completedMission) {
      setCompletedBanner(completedMission);
    } else {
      const nextStep = getActiveGuideStep(next)?.step;
      if (nextStep && nextStep.tab !== activeTab) {
        requestNavigation({ tab: nextStep.tab, ...(nextStep.tab === "tools" ? { toolsSub: "clipboard" as ToolsSubTab } : {}) });
      }
    }
  }

  function handleGuideTargetDone(targetId: string, _celebrate?: boolean) {
    if (!activeGuide || activeGuide.step.target !== targetId) return;
    const { next, completedMission } = advanceMissionStep(guideState, activeGuide.mission.id);
    setGuideState(next);
    if (completedMission) {
      setCompletedBanner(completedMission);
    } else {
      const nextStep = getActiveGuideStep(next)?.step;
      if (nextStep && nextStep.tab !== activeTab) {
        requestNavigation({ tab: nextStep.tab, ...(nextStep.tab === "tools" ? { toolsSub: "clipboard" as ToolsSubTab } : {}) });
      }
    }
  }

  function handleExitGuide() {
    if (!activeGuide) return;
    setGuideState(dismissGuideMission(guideState, activeGuide.mission.id));
  }

  useEffect(() => {
    let alive = true;
    const unsub = onBridgeEvent<AppBootstrapState>("app.stateChanged", (next) => {
      if (!alive || !next) return;
      setState(next);
      applyDocumentTheme(next);
    });

    bridgeCall<AppBootstrapState>("app.bootstrap")
      .then((initial) => {
        if (!alive || !initial) return;
        const themeOverride = initialPreviewThemeOverride();
        const normalized = themeOverride
          ? {
              ...initial,
              resolvedTheme: themeOverride,
              settings: { ...initial.settings, tema: themeOverride === "light" ? "Acik" : "Koyu" }
            }
          : initial;
        setState(normalized);
        applyDocumentTheme(normalized);
        setBootstrapLoaded(true);
        let hasPreviewTab = false;
        try {
          hasPreviewTab = new URLSearchParams(window.location.search).has("tab");
        } catch {
          hasPreviewTab = false;
        }
        if (
          normalized.settings.yuzey_kurulum_tamam === false &&
          !normalized.hasExistingProfile &&
          !hasPreviewTab
        ) {
          setOnboardingOverlay("choose");
        }
      })
      .catch((err: unknown) => {
        if (!alive) return;
        setErrorMessage(err instanceof Error ? err.message : "Could not load initial status.");
      });

    const media = window.matchMedia?.("(prefers-color-scheme: light)");
    const onSystemThemeChange = () => {
      setState((current) => {
        if (current.settings.tema === "Sistem") {
          const nextResolved: "dark" | "light" = media?.matches ? "light" : "dark";
          const updated = { ...current, resolvedTheme: nextResolved };
          applyDocumentTheme(updated);
          return updated;
        }
        return current;
      });
    };
    media?.addEventListener?.("change", onSystemThemeChange);

    return () => {
      alive = false;
      unsub();
      media?.removeEventListener?.("change", onSystemThemeChange);
    };
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        if (!pickerActive) {
          setPaletteOpen((prev) => !prev);
        }
        return;
      }
      if (e.key === "Escape" && pickerActive) {
        setCancelPickerSignal((n) => n + 1);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [pickerActive]);

  function refreshBootstrap() {
    void bridgeCall<AppBootstrapState>("app.bootstrap").then((next) => {
      if (next) {
        setState(next);
        applyDocumentTheme(next);
      }
    });
  }

  function commitNavigation(target: CommandPaletteTarget) {
    if (target.mapSub) setMapSubView(target.mapSub);
    if (target.mapSelection) {
      mapSelectionSeqRef.current += 1;
      setMapSelectionRequest({ selection: target.mapSelection, seq: mapSelectionSeqRef.current });
    } else if (target.tab === "map") {
      setMapSelectionRequest(null);
    }
    if (target.macroSub) setMacroSubView(target.macroSub);
    if (target.toolsSub) setToolsSubTab(target.toolsSub);
    if (target.openMacroId) {
      openMacroSeqRef.current += 1;
      setOpenMacroRequest({ id: target.openMacroId, seq: openMacroSeqRef.current });
    }
    setPendingNav(null);
    setActiveTab(target.tab);
  }

  function requestNavigation(target: CommandPaletteTarget) {
    if (pickerActive) return;
    if (target.tab !== activeTab) {
      if (trainingActive) {
        setPendingNav({ reason: "training", target });
        return;
      }
      if (macroDirty) {
        setPendingNav({ reason: "macroDirty", target });
        return;
      }
    }
    commitNavigation(target);
  }

  async function handleConfirmCancelTrainingAndLeave() {
    if (!pendingNav) return;
    setGuardBusy(true);
    try {
      await bridgeCall("gesture.cancelTraining");
      setTrainingActive(false);
      commitNavigation(pendingNav.target);
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? err.message : "Could not cancel gesture training.");
    } finally {
      setGuardBusy(false);
    }
  }

  async function handleConfirmSaveMacroAndLeave() {
    if (!pendingNav) return;
    setGuardBusy(true);
    try {
      await bridgeCall("macro.saveDraft");
      setMacroDirty(false);
      refreshBootstrap();
      commitNavigation(pendingNav.target);
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? err.message : "Could not save macro.");
    } finally {
      setGuardBusy(false);
    }
  }

  function handleDiscardMacroAndLeave() {
    if (!pendingNav) return;
    setMacroDirty(false);
    commitNavigation(pendingNav.target);
  }

  async function handleSetMode(mode: CalismaModu) {
    if (busyMode) return;
    setBusyMode(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<AppBootstrapState>("app.setMode", { mode });
      if (next) {
        setState(next);
        applyDocumentTheme(next);
      }
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? err.message : "Could not change working mode.");
    } finally {
      setBusyMode(false);
    }
  }

  async function handleReloadSettings() {
    if (reloading) return;
    setReloading(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<AppBootstrapState>("app.reloadSettings");
      if (next) {
        setState(next);
        applyDocumentTheme(next);
      }
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? err.message : "Could not reload settings.");
    } finally {
      setReloading(false);
    }
  }

  async function handlePatchSetting(patch: SettingsPatchPayload, trackedKey?: keyof SettingsPatchPayload) {
    const previous = state;
    const optimistic: AppBootstrapState = {
      ...state,
      ...(patch.startWithWindows !== undefined ? { startWithWindows: patch.startWithWindows } : {}),
      settings: {
        ...state.settings,
        ...(patch.bloke_jestleri !== undefined ? { bloke_jestleri: patch.bloke_jestleri } : {}),
        ...(patch.imlec_yakalama !== undefined ? { imlec_yakalama: patch.imlec_yakalama } : {}),
        ...(patch.tik_engelleme !== undefined ? { tik_engelleme: patch.tik_engelleme } : {}),
        ...(patch.oyun_korumasi !== undefined ? { oyun_korumasi: patch.oyun_korumasi } : {}),
        ...(patch.tepsiye_kucult !== undefined ? { tepsiye_kucult: patch.tepsiye_kucult } : {}),
        ...(patch.tepside_baslat !== undefined ? { tepside_baslat: patch.tepside_baslat } : {}),
        ...(patch.baslangic_modu !== undefined ? { baslangic_modu: patch.baslangic_modu } : {}),
        ...(patch.pano_onizleme !== undefined ? { pano_onizleme: patch.pano_onizleme } : {}),
        ...(patch.pano_overlay_konum !== undefined ? { pano_overlay_konum: patch.pano_overlay_konum } : {}),
        ...(patch.pano_temizleme_modu !== undefined ? { pano_temizleme_modu: patch.pano_temizleme_modu } : {}),
        ...(patch.pano_temizleme_dk !== undefined ? { pano_temizleme_dk: patch.pano_temizleme_dk } : {}),
        ...(patch.pano_tumunu_sil_onay !== undefined ? { pano_tumunu_sil_onay: patch.pano_tumunu_sil_onay } : {}),
        ...(patch.pano_otomatik_yakala !== undefined ? { pano_otomatik_yakala: patch.pano_otomatik_yakala } : {}),
        ...(patch.pano_gecmis_log !== undefined ? { pano_gecmis_log: patch.pano_gecmis_log } : {}),
        ...(patch.pano_gecmis_gorsel_kaydet !== undefined ? { pano_gecmis_gorsel_kaydet: patch.pano_gecmis_gorsel_kaydet } : {}),
        ...(patch.ses_yayin !== undefined ? { ses_yayin: patch.ses_yayin } : {}),
        ...(patch.ses_yayin_mikrofon !== undefined ? { ses_yayin_mikrofon: patch.ses_yayin_mikrofon } : {}),
        ...(patch.ses_oyunlarda !== undefined ? { ses_oyunlarda: patch.ses_oyunlarda } : {}),
        ...(patch.ebru_ses_duzeyi !== undefined ? { ebru_ses_duzeyi: patch.ebru_ses_duzeyi } : {}),
        ...(patch.tema !== undefined ? { tema: patch.tema } : {}),
        ...(patch.dil !== undefined ? { dil: patch.dil } : {})
      }
    };
    setState(optimistic);
    if (patch.tema !== undefined) {
      applyDocumentTheme({ ...optimistic, resolvedTheme: undefined });
    }
    if (trackedKey) {
      setSavingKeys((prev) => ({ ...prev, [trackedKey]: true }));
    }
    setErrorMessage(null);

    try {
      const next = await bridgeCall<AppBootstrapState>("settings.patch", patch);
      if (next) {
        setState(next);
        applyDocumentTheme(next);
      }
    } catch (err: unknown) {
      setState(previous);
      applyDocumentTheme(previous);
      setErrorMessage(err instanceof Error ? err.message : "Could not save setting.");
    } finally {
      if (trackedKey) {
        setSavingKeys((prev) => ({ ...prev, [trackedKey]: false }));
      }
    }
  }

  function handleSetTheme(tema: ThemePreference) {
    void handlePatchSetting({ tema });
  }

  function handleSetSurfaceMode(yuzey_modu: "TamYuzey" | "HibritCerceve") {
    if (yuzey_modu === "HibritCerceve" && !state.settings.hibrit_bolge_modlari) {
      void handlePatchSetting({
        yuzey_modu,
        yuzey_kurulum_tamam: true,
        hibrit_bolge_modlari: {
          K1: "Aktif",
          K2: "Aktif",
          UstOrta: "Aktif",
          SolKenar: "Aktif",
          SagKenar: "Aktif",
          K3: "FareAlani",
          K4: "FareAlani",
          AltOrta: "FareAlani"
        }
      });
      return;
    }
    void handlePatchSetting({ yuzey_modu, yuzey_kurulum_tamam: true });
  }

  const currentHybridTune: HybridTuneState = {
    handedness: state.settings.hibrit_el === "Sol" ? "Sol" : "Sag",
    bottomPhysicalClick: state.settings.hibrit_alt_tik ?? true,
    primaryRailVolume: state.settings.hibrit_birincil_ses ?? true,
    secondaryRailOptIn: state.settings.hibrit_ikincil_kenar ?? false,
    drawTrigger:
      state.settings.hibrit_cizim_tetigi === "Kapali"
        ? "Kapali"
        : state.settings.hibrit_cizim_tetigi === "KenardanDogrudan"
          ? "KenardanDogrudan"
          : "KoseIceCek"
  };

  async function handleCompleteFullSurface() {
    await handlePatchSetting({
      yuzey_modu: "TamYuzey",
      yuzey_kurulum_tamam: true,
      hibrit_duyuru_kapatildi: true
    });
    setOnboardingOverlay(null);
  }

  async function handleCompleteHybrid(tune: HybridTuneState) {
    await handlePatchSetting(buildHybridPatch(tune, "HibritCerceve"));
    setOnboardingOverlay(null);
  }

  async function handleSkipOnboarding() {
    await handlePatchSetting({ yuzey_kurulum_tamam: true, hibrit_duyuru_kapatildi: true });
    setOnboardingOverlay(null);
  }

  function handleOpenLogsFolder() {
    if (!isWebViewBridgeAvailable()) {
      setErrorMessage(`Log folder: ${state.traceFolder || "%LOCALAPPDATA%\\CustomTouchpad\\gunluk"}`);
      return;
    }
    void bridgeCall("logs.openFolder").catch((err: unknown) => {
      setErrorMessage(err instanceof Error ? err.message : "Could not open the log folder.");
    });
  }

  function handleStartQuickMacro(bind: PendingQuickBind) {
    quickMacroSeqRef.current += 1;
    setQuickMacroRequest({ seq: quickMacroSeqRef.current, bind });
    setMacroSubView("macros");
    requestNavigation({ tab: "macros", macroSub: "macros" });
  }

  const activeLang = normalizeLang(state.settings.dil);

  useEffect(() => {
    document.documentElement.lang = activeLang;
  }, [activeLang]);

  const guardBanner = pendingNav ? (
    <div class="runtime-guard-bar" role="alert">
      <span>
        {pendingNav.reason === "training"
          ? translate(activeLang, "guard.trainingMessage")
          : translate(activeLang, "guard.unsavedMessage")}
      </span>
      <div class="runtime-guard-actions">
        {pendingNav.reason === "training" ? (
          <button
            type="button"
            class="btn btn--warn btn--compact"
            disabled={guardBusy}
            onClick={() => void handleConfirmCancelTrainingAndLeave()}
          >
            {translate(activeLang, "guard.cancelTrainingAndLeave")}
          </button>
        ) : (
          <>
            <button
              type="button"
              class="btn btn--primary btn--compact"
              disabled={guardBusy}
              onClick={() => void handleConfirmSaveMacroAndLeave()}
            >
              {translate(activeLang, "guard.saveAndLeave")}
            </button>
            <button
              type="button"
              class="btn btn--compact"
              disabled={guardBusy}
              onClick={handleDiscardMacroAndLeave}
            >
              {translate(activeLang, "guard.discardAndLeave")}
            </button>
          </>
        )}
        <button
          type="button"
          class="btn btn--ghost btn--compact"
          disabled={guardBusy}
          onClick={() => setPendingNav(null)}
        >
          {translate(activeLang, "guard.stayHere")}
        </button>
      </div>
    </div>
  ) : null;

  return (
    <I18nProvider lang={activeLang}>
      <AppShell
        state={state}
        activeTab={activeTab}
        busyMode={busyMode}
        navLocked={pickerActive}
        activeGuideTab={
          activeGuide?.step.target === "clipboard.bind" ? null : (activeGuide?.step.tab ?? null)
        }
        guideCommandBoost={
          (activeGuideTarget === "map.test-run" ||
            activeGuideTarget === "gesture.test" ||
            activeGuideTarget === "clipboard.practice") &&
          state.mode !== "Etkin"
        }
        guideBanner={
          activeGuide ? (
            <GuideStrip
              mission={activeGuide.mission}
              step={activeGuide.step}
              index={activeGuide.index}
              total={activeGuide.total}
              activeTab={activeTab}
              surfaceMode={state.settings.yuzey_modu}
              currentMode={state.mode}
              onEnableCommandMode={() => void handleSetMode("Etkin")}
              onReturnToStep={() => {
                const activated = startGuideMission(guideState, activeGuide.mission.id);
                setGuideState(activated);
                requestNavigation({
                  tab: activeGuide.step.tab,
                  ...(activeGuide.step.tab === "tools" ? { toolsSub: "clipboard" as ToolsSubTab } : {})
                });
              }}
              onSkip={handleSkipGuideStep}
              onExit={handleExitGuide}
            />
          ) : completedBanner ? (
            <section class="guide-list-panel" role="status">
              <div class="guide-list-head" style={{ borderBottom: "none", padding: "8px 10px" }}>
                <div class="guide-list-title-wrap">
                  <span aria-hidden="true">✓</span>
                  <span class="guide-list-text">{getGuideCompletionMessage(completedBanner, activeLang)}</span>
                </div>
                <button
                  type="button"
                  class="btn btn--ghost btn--compact"
                  aria-label={translate(activeLang, "common.dismiss")}
                  onClick={() => setCompletedBanner(null)}
                >
                  ×
                </button>
              </div>
            </section>
          ) : null
        }
        guardBanner={guardBanner}
        onSelectTab={(tab) => requestNavigation({ tab })}
        onSetMode={handleSetMode}
        onSetTheme={handleSetTheme}
        onOpenMap={() => requestNavigation({ tab: "map", mapSub: "map" })}
        onOpenCommandPalette={() => {
          if (!pickerActive) setPaletteOpen(true);
        }}
        onCancelPicker={() => setCancelPickerSignal((n) => n + 1)}
      >
        {activeTab === "overview" ? (
          <OverviewView
            state={state}
            busyMode={busyMode}
            savingKeys={savingKeys}
            errorMessage={errorMessage}
            showOnboardingGuide={!state.settings.giris_rehberi_kapatildi}
            onReopenOnboardingGuide={() => void handlePatchSetting({ giris_rehberi_kapatildi: false })}
            onDismissOnboardingGuide={() => {
              setGuideReopened(false);
              void handlePatchSetting({ giris_rehberi_kapatildi: true });
            }}
            onDismissError={() => setErrorMessage(null)}
            onSetMode={handleSetMode}
            onOpenSurfaceSetup={() => setOnboardingOverlay("choose")}
            onToggleSetting={(key, nextValue) => handlePatchSetting({ [key]: nextValue }, key)}
            onNavigateTab={(tab) => requestNavigation({ tab })}
            guideState={guideState}
            onStartMission={handleStartGuideMission}
            onOpenMapSelection={(sel) =>
              requestNavigation({ tab: "map", mapSub: "map", mapSelection: sel })
            }
            onOpenBlueprints={() => requestNavigation({ tab: "macros", macroSub: "blueprints" })}
            onOpenToolsSub={(sub) => requestNavigation({ tab: "tools", toolsSub: sub })}
          />
        ) : activeTab === "map" ? (
          <TouchpadMapView
            state={state}
            initialSubView={mapSubView}
            selectionRequest={mapSelectionRequest}
            cancelPickerSignal={cancelPickerSignal}
            hasExistingProfile={Boolean(state.hasExistingProfile)}
            showOnboardingGuide={guideReopened || !state.settings.giris_rehberi_kapatildi}
            onReopenOnboardingGuide={() => setGuideReopened(true)}
            onDismissOnboardingGuide={() => {
              setGuideReopened(false);
              void handlePatchSetting({ giris_rehberi_kapatildi: true });
            }}
            onSetMode={handleSetMode}
            onNavigateTab={(tab) => requestNavigation({ tab })}
            onOpenBlueprints={() => requestNavigation({ tab: "macros", macroSub: "blueprints" })}
            guideState={guideState}
            activeGuideTarget={activeGuideTarget}
            onGuideTargetDone={handleGuideTargetDone}
            onStartMission={handleStartGuideMission}
            onOpenSurfaceSetup={() => setOnboardingOverlay("choose")}
            hybridAnnouncementDismissed={Boolean(state.settings.hibrit_duyuru_kapatildi)}
            onDismissHybridAnnouncement={() => void handlePatchSetting({ hibrit_duyuru_kapatildi: true })}
            onOpenHybridSetup={() => setOnboardingOverlay("hybrid-tune")}
            onSetSurfaceMode={handleSetSurfaceMode}
            onPatchSettings={(patch) => handlePatchSetting(patch)}
            onPickerActiveChange={setPickerActive}
            onSnapshotChanged={refreshBootstrap}
            onStartQuickMacro={handleStartQuickMacro}
          />
        ) : activeTab === "gestures" ? (
          <GestureStudioView
            state={state}
            surfaceMode={state.settings.yuzey_modu}
            activeGuideTarget={activeGuideTarget}
            onGuideTargetDone={handleGuideTargetDone}
            onTrainingActiveChange={setTrainingActive}
            onSnapshotChanged={refreshBootstrap}
            onAddBindingForGesture={(name) =>
              requestNavigation({ tab: "map", mapSub: "map", mapSelection: { kind: "gesture", gestureId: name } })
            }
            onStartQuickMacro={handleStartQuickMacro}
          />
        ) : activeTab === "macros" ? (
          <MacroLibraryAndEditorView
            initialEditorMode={initialMacroEditorMode()}
            initialSubView={macroSubView}
            activeGuideTarget={activeGuideTarget}
            onGuideTargetDone={handleGuideTargetDone}
            cancelPickerSignal={cancelPickerSignal}
            openMacroRequest={openMacroRequest}
            quickMacroRequest={quickMacroRequest}
            onClearQuickMacro={() => setQuickMacroRequest(null)}
            onPickerActiveChange={setPickerActive}
            onDirtyChange={setMacroDirty}
            onNavigateTab={(tab) => requestNavigation({ tab })}
            onOpenScreenTargets={(tplId) => {
              setFocusedTargetId(tplId || null);
              setReturnToMacroEditorFromTargets(true);
              setActiveTab("targets");
            }}
            onSnapshotChanged={refreshBootstrap}
          />
        ) : activeTab === "targets" ? (
          <ImageTemplateLibraryPanel
            focusedTemplateId={focusedTargetId}
            canReturnToEditor={returnToMacroEditorFromTargets}
            onReturnToEditor={() => {
              setReturnToMacroEditorFromTargets(false);
              setActiveTab("macros");
            }}
          />
        ) : activeTab === "tools" ? (
          <ToolsView
            state={state}
            initialSubTab={toolsSubTab}
            activeGuideTarget={activeGuideTarget}
            onGuideTargetDone={handleGuideTargetDone}
            onPatchSettings={(patch) => handlePatchSetting(patch)}
            onNavigateTab={(tab) => requestNavigation({ tab })}
            onSnapshotChanged={refreshBootstrap}
            onStartQuickMacro={handleStartQuickMacro}
          />
        ) : activeTab === "diagnostics" ? (
          <DiagnosticsView onOpenLogsFolder={handleOpenLogsFolder} />
        ) : (
          <SettingsView
            state={state}
            reloading={reloading}
            onPatchSettings={(patch) => handlePatchSetting(patch)}
            onSetTheme={handleSetTheme}
            onReloadSettings={() => void handleReloadSettings()}
            onOpenOnboarding={() => setOnboardingOverlay("choose")}
            onNavigateTab={(tab) => requestNavigation({ tab })}
          />
        )}
      </AppShell>

      <CommandPalette
        open={paletteOpen}
        currentMode={state.mode}
        currentSurfaceMode={state.settings.yuzey_modu ?? "TamYuzey"}
        onClose={() => setPaletteOpen(false)}
        onNavigate={requestNavigation}
        onSetMode={handleSetMode}
        onSetSurfaceMode={handleSetSurfaceMode}
        onSetTheme={handleSetTheme}
        onReloadSettings={() => void handleReloadSettings()}
        onOpenLogsFolder={handleOpenLogsFolder}
      />

      {bootstrapLoaded && onboardingOverlay ? (
        <SurfaceOnboarding
          mode={onboardingOverlay}
          initialTune={currentHybridTune}
          isExistingUser={Boolean(state.hasExistingProfile)}
          externalMouseDetected={state.externalMouseDetected}
          lang={activeLang}
          onSetLanguage={(dil) => void handlePatchSetting({ dil })}
          theme={(state.settings.tema || "Koyu") as ThemePreference}
          resolvedTheme={state.resolvedTheme}
          onSetTheme={(tema) => void handlePatchSetting({ tema })}
          onCompleteFullSurface={handleCompleteFullSurface}
          onCompleteHybrid={handleCompleteHybrid}
          onSkip={handleSkipOnboarding}
          onCancel={
            state.settings.yuzey_kurulum_tamam || state.hasExistingProfile
              ? () => setOnboardingOverlay(null)
              : undefined
          }
        />
      ) : null}

      {bootstrapLoaded && !onboardingOverlay && activeIntroKey && !seenIntros.includes(activeIntroKey) ? (
        <GuideIntroModal
          introKey={activeIntroKey}
          onConfirm={() => setSeenIntros(markGuideIntroSeen(activeIntroKey))}
        />
      ) : null}
    </I18nProvider>
  );
}
