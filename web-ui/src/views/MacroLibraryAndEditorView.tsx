import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable, onBridgeEvent } from "../bridge/client";
import type {
  ApplicationIdentityDto,
  BlockSpecDto,
  ContextKind,
  DraftStepDto,
  MacroCatalogDto,
  MacroDraftDto,
  MacroListSnapshot,
  MacroSummaryDto,
  NavTabId,
  PendingQuickBind,
  PickerFinishedEvent,
  TouchpadMapSnapshot
} from "../bridge/types";
import { BlockPalette } from "../components/BlockPalette";
import { BlockParamDrawer } from "../components/BlockParamDrawer";
import { BlockTreeCanvas } from "../components/BlockTreeCanvas";
import { useI18n } from "../i18n";
import { BlueprintsView } from "./BlueprintsView";
import { ExampleMacrosView } from "./examples/ExampleMacrosView";
import { MacroGroupsPanel } from "./macros/MacroGroupsPanel";
import { MacroEditorToolbarAndWarnings } from "./macros/MacroEditorToolbarAndWarnings";
import { MacroLibraryListPanel } from "./macros/MacroLibraryListPanel";
import { MacroScopeAndLaunchPanel } from "./macros/MacroScopeAndLaunchPanel";
import { MacroSubnavHeader } from "./macros/MacroSubnavHeader";
import { useMacroCanvasDrag } from "./macros/useMacroCanvasDrag";

export type MacroSubView = "macros" | "examples" | "blueprints" | "classes";

interface MacroLibraryAndEditorViewProps {
  initialEditorMode?: boolean;
  initialSubView?: MacroSubView;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  cancelPickerSignal?: number;
  openMacroRequest?: { id: string; seq: number } | null;
  quickMacroRequest?: { seq: number; bind: PendingQuickBind } | null;
  onClearQuickMacro?: () => void;
  onPickerActiveChange?: (active: boolean) => void;
  onDirtyChange?: (dirty: boolean) => void;
  onNavigateTab: (tab: NavTabId) => void;
  onOpenScreenTargets?: (templateId: string | null) => void;
  onSnapshotChanged?: () => void;
}

export function MacroLibraryAndEditorView({
  initialEditorMode = false,
  initialSubView = "macros",
  activeGuideTarget = null,
  onGuideTargetDone,
  cancelPickerSignal = 0,
  openMacroRequest = null,
  quickMacroRequest = null,
  onClearQuickMacro,
  onPickerActiveChange,
  onDirtyChange,
  onNavigateTab,
  onOpenScreenTargets,
  onSnapshotChanged
}: MacroLibraryAndEditorViewProps) {
  const { t, te } = useI18n();
  const [subView, setSubView] = useState<MacroSubView>(initialSubView);
  const [mode, setMode] = useState<"library" | "editor">(initialEditorMode ? "editor" : "library");
  const [listSnapshot, setListSnapshot] = useState<MacroListSnapshot | null>(null);
  const [catalog, setCatalog] = useState<MacroCatalogDto | null>(null);
  const [draft, setDraft] = useState<MacroDraftDto | null>(null);

  const [searchQuery, setSearchQuery] = useState("");
  const [appFilter, setAppFilter] = useState<string>("__all__");
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [confirmLeaveUnsaved, setConfirmLeaveUnsaved] = useState(false);

  const [editingStepIndex, setEditingStepIndex] = useState<number | null>(null);
  const [drawerError, setDrawerError] = useState<string | null>(null);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [warningsOpen, setWarningsOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [bannerMessage, setBannerMessage] = useState<{ kind: "error" | "info" | "success"; text: string } | null>(null);
  const [bannerFading, setBannerFading] = useState(false);
  const [launchArgsInput, setLaunchArgsInput] = useState("");
  const [launchTimeoutInput, setLaunchTimeoutInput] = useState(15000);
  const [appScopePicking, setAppScopePicking] = useState(false);
  const [scopeKindDraft, setScopeKindDraft] = useState<ContextKind>("Global");
  const [scopeAppDraft, setScopeAppDraft] = useState<ApplicationIdentityDto | null>(null);
  const [scopeClassDraft, setScopeClassDraft] = useState<string>("");
  const [mapSnapshot, setMapSnapshot] = useState<TouchpadMapSnapshot | null>(null);
  const [classPicking, setClassPicking] = useState(false);
  const [classError, setClassError] = useState<string | null>(null);
  const handledOpenSeqRef = useRef<number | null>(null);
  const pendingQuickBindRef = useRef<PendingQuickBind | null>(null);
  const handledQuickSeqRef = useRef<number | null>(null);

  const { dragState, dropIndex, beginPointerDrag, cleanupDrag } = useMacroCanvasDrag(
    draft?.steps.length ?? 0,
    (item, insertion) => {
      if (item.kind === "palette-block") {
        void mutateDraft({ op: "insertBlock", specIndex: item.specIndex, insertion });
      } else if (item.kind === "palette-example") {
        void mutateDraft({ op: "insertExample", exampleId: item.exampleId, insertion });
      } else if (item.kind === "step") {
        if (insertion !== item.index && insertion !== item.index + 1) {
          void mutateDraft({ op: "moveBlock", index: item.index, toIndex: insertion });
        }
      }
    }
  );

  async function refreshLibrary() {
    const res = await bridgeCall<MacroListSnapshot>("macro.list");
    setListSnapshot(res);
  }

  async function refreshMapSnapshot(reload = false) {
    try {
      const next = await bridgeCall<TouchpadMapSnapshot>("map.getSnapshot", { reload });
      setMapSnapshot(next);
    } catch (err: unknown) {
      setClassError(err instanceof Error ? te(err.message) : t("macro.view.errLoadGroups"));
    }
  }

  useEffect(() => {
    if (mapSnapshot === null) {
      void refreshMapSnapshot(false);
    }
  }, [subView]);

  useEffect(() => {
    setSubView(initialSubView);
  }, [initialSubView]);

  const pickerIsActive = Boolean(draft?.pickerActive);
  const hasPickedUiStep = Boolean(
    draft?.steps.some(
      (s) =>
        s.kind === "ClickElement" ||
        s.kind === "FocusElement" ||
        s.kind === "RightClickElement" ||
        s.kind === "Click" ||
        s.kind === "RightClick" ||
        (Boolean(draft.target) && s.kind !== "Delay" && s.kind !== "SystemCommand")
    )
  );
  const hasWaitStep = Boolean(draft?.steps.some((s) => s.kind === "Delay"));
  const hasReturnPreviousStep = Boolean(
    draft?.steps.some(
      (s) =>
        (s.text || "").includes("window.returnPrevious") ||
        (s.title || "").toLowerCase().includes("previous window")
    )
  );

  useEffect(() => {
    if (activeGuideTarget === "macro.new") {
      if (subView !== "macros") setSubView("macros");
      if (mode === "editor") onGuideTargetDone?.("macro.new");
    } else if (activeGuideTarget === "macro.pick" && hasPickedUiStep && !pickerIsActive) {
      onGuideTargetDone?.("macro.pick");
    } else if (activeGuideTarget === "macro.wait" && hasWaitStep) {
      onGuideTargetDone?.("macro.wait");
    }
  }, [activeGuideTarget, subView, mode, hasPickedUiStep, pickerIsActive, hasWaitStep]);
  const editorIsDirty = mode === "editor" && Boolean(draft?.dirty);

  useEffect(() => {
    onPickerActiveChange?.(pickerIsActive);
  }, [pickerIsActive, onPickerActiveChange]);

  useEffect(() => {
    onDirtyChange?.(editorIsDirty);
  }, [editorIsDirty, onDirtyChange]);

  useEffect(() => {
    return () => {
      cleanupDrag();
      onPickerActiveChange?.(false);
      onDirtyChange?.(false);
    };
  }, [onPickerActiveChange, onDirtyChange]);

  useEffect(() => {
    if (cancelPickerSignal > 0 && pickerIsActive) {
      void mutateDraft({ op: "cancelElementPick" });
    }
  }, [cancelPickerSignal]);

  useEffect(() => {
    setBannerFading(false);
    if (!bannerMessage || bannerMessage.kind === "error") return;
    const fadeTimer = window.setTimeout(() => setBannerFading(true), 3400);
    const clearTimer = window.setTimeout(() => {
      setBannerMessage(null);
      setBannerFading(false);
    }, 3800);
    return () => {
      window.clearTimeout(fadeTimer);
      window.clearTimeout(clearTimer);
    };
  }, [bannerMessage]);

  useEffect(() => {
    if (!openMacroRequest?.id || !listSnapshot) return;
    if (handledOpenSeqRef.current === openMacroRequest.seq) return;
    handledOpenSeqRef.current = openMacroRequest.seq;
    const targetMacro = listSnapshot.macros.find((m) => m.id === openMacroRequest.id);
    if (targetMacro && targetMacro.editableInBlockEditor) {
      setSubView("macros");
      void handleOpenMacro(targetMacro);
    }
  }, [openMacroRequest?.seq, openMacroRequest?.id, listSnapshot]);

  useEffect(() => {
    if (!quickMacroRequest || handledQuickSeqRef.current === quickMacroRequest.seq) return;
    handledQuickSeqRef.current = quickMacroRequest.seq;
    pendingQuickBindRef.current = quickMacroRequest.bind;
    setSubView("macros");
    setMode("editor");
    setConfirmLeaveUnsaved(false);
    setBannerMessage(null);
    void (async () => {
      setBusy(true);
      try {
        const next = await bridgeCall<MacroDraftDto>("macro.newDraft");
        setDraft(next);
        setLaunchArgsInput(next.launchArguments || "");
        setLaunchTimeoutInput(next.launchTimeoutMs || 15000);
        setEditingStepIndex(null);
        await mutateDraft({ op: "startElementPick", mode: "element", insertion: 0 }, true);
      } catch (err) {
        setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errCreateDraft") });
      } finally {
        setBusy(false);
      }
    })();
  }, [quickMacroRequest?.seq]);

  useEffect(() => {
    if (!draft) return;
    setScopeKindDraft(draft.scope?.kind ?? "Global");
    setScopeAppDraft(draft.scope?.application ?? null);
    setScopeClassDraft(draft.scope?.classId || draft.classes?.[0]?.id || "");
  }, [draft?.id, draft?.scope?.kind, draft?.scope?.application?.value, draft?.scope?.classId]);

  async function loadInitial() {
    try {
      const [listRes, catalogRes, draftRes] = await Promise.all([
        bridgeCall<MacroListSnapshot>("macro.list"),
        bridgeCall<MacroCatalogDto>("macro.getCatalog"),
        bridgeCall<MacroDraftDto>("macro.getDraft")
      ]);
      setListSnapshot(listRes);
      setCatalog(catalogRes);
      if (handledQuickSeqRef.current === null) {
        setDraft(draftRes);
        setLaunchArgsInput(draftRes.launchArguments || "");
        setLaunchTimeoutInput(draftRes.launchTimeoutMs || 15000);
      }
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errLoadMacros") });
    }
  }

  useEffect(() => {
    void loadInitial();

    const offChanged = onBridgeEvent<{ draft: MacroDraftDto; notice?: string }>("macro.draftChanged", (ev) => {
      if (ev?.draft) {
        setDraft(ev.draft);
        if (ev.notice) setBannerMessage({ kind: "info", text: ev.notice });
      }
    });
    const offPickerErr = onBridgeEvent<{ error: string }>("macro.pickerError", (ev) => {
      if (ev?.error) setBannerMessage({ kind: "error", text: ev.error });
    });
    const offSaved = onBridgeEvent("macro.saved", () => {
      void refreshLibrary();
      onSnapshotChanged?.();
    });
    const offDeleted = onBridgeEvent("macro.deleted", () => {
      void refreshLibrary();
      onSnapshotChanged?.();
    });
    const offAppPick = onBridgeEvent<PickerFinishedEvent>("picker.finished", (ev) => {
      if (ev?.purpose === "classMember") {
        setClassPicking(false);
        if (ev.error) setClassError(ev.error);
        else if (!ev.cancelled && ev.snapshot) {
          setMapSnapshot(ev.snapshot);
          onSnapshotChanged?.();
        }
        return;
      }
      if (ev?.purpose !== "macroScope") return;
      setAppScopePicking(false);
      if (!ev.cancelled && ev.identity) {
        setScopeKindDraft("ForegroundApplication");
        setScopeAppDraft(ev.identity);
        void mutateDraft({
          op: "setScope",
          kind: "ForegroundApplication",
          application: ev.identity,
          classId: ""
        });
      } else if (ev.error) {
        setBannerMessage({ kind: "error", text: ev.error });
      }
    });

    return () => {
      offChanged();
      offPickerErr();
      offSaved();
      offDeleted();
      offAppPick();
    };
  }, []);

  const appOptions = useMemo(() => {
    const set = new Set<string>();
    for (const m of listSnapshot?.macros ?? []) {
      const label = (m.targetApp || "").trim();
      if (label) set.add(label);
    }
    return Array.from(set).sort((a, b) => a.localeCompare(b));
  }, [listSnapshot]);

  const filteredMacros = useMemo(() => {
    const items = listSnapshot?.macros ?? [];
    const q = searchQuery.trim().toLowerCase();
    return items.filter((m) => {
      if (appFilter !== "__all__" && (m.targetApp || "").trim() !== appFilter) return false;
      if (!q) return true;
      return `${m.name} ${m.targetApp} ${m.targetTitle}`.toLowerCase().includes(q);
    });
  }, [listSnapshot, searchQuery, appFilter]);

  const editingStep: DraftStepDto | null = useMemo(() => {
    if (editingStepIndex === null || !draft) return null;
    return draft.steps[editingStepIndex] ?? null;
  }, [draft, editingStepIndex]);

  async function mutateDraft(payload: Record<string, unknown>, openEditorOnReturn = false) {
    setBusy(true);
    setBannerMessage(null);
    try {
      const res = await bridgeCall<MacroDraftDto & {
        draft?: MacroDraftDto;
        requiresPicker?: boolean;
        locate?: { message: string };
      }>("macro.mutateDraft", payload);
      const nextDraft = res.draft ?? res;
      setDraft(nextDraft);
      setLaunchArgsInput(nextDraft.launchArguments || "");
      setLaunchTimeoutInput(nextDraft.launchTimeoutMs || 15000);
      if (res.locate?.message) {
        setBannerMessage({ kind: "info", text: res.locate.message });
      } else if (nextDraft.notice) {
        setBannerMessage({ kind: "info", text: nextDraft.notice });
      }
      if (payload.op === "insertBlock" && !res.requiresPicker) {
        const addedStep = nextDraft.steps[nextDraft.selectedIndex];
        if (addedStep?.hasParameters) {
          setDrawerError(null);
          setEditingStepIndex(addedStep.index);
        }
      }
      if (openEditorOnReturn) setMode("editor");
      return nextDraft;
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errApplyChange") });
      return null;
    } finally {
      setBusy(false);
    }
  }

  async function handleNewMacro() {
    pendingQuickBindRef.current = null;
    onClearQuickMacro?.();
    setBusy(true);
    setBannerMessage(null);
    setConfirmLeaveUnsaved(false);
    try {
      const next = await bridgeCall<MacroDraftDto>("macro.newDraft");
      setDraft(next);
      setLaunchArgsInput(next.launchArguments || "");
      setLaunchTimeoutInput(next.launchTimeoutMs || 15000);
      setEditingStepIndex(null);
      setMode("editor");
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errCreateDraft") });
    } finally {
      setBusy(false);
    }
  }

  async function handleOpenMacro(macro: MacroSummaryDto) {
    pendingQuickBindRef.current = null;
    onClearQuickMacro?.();
    setBusy(true);
    setBannerMessage(null);
    setConfirmLeaveUnsaved(false);
    try {
      const next = await bridgeCall<MacroDraftDto>("macro.openDraft", { id: macro.id });
      setDraft(next);
      setLaunchArgsInput(next.launchArguments || "");
      setLaunchTimeoutInput(next.launchTimeoutMs || 15000);
      setEditingStepIndex(null);
      setMode("editor");
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errOpenMacro") });
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveDraft(): Promise<boolean> {
    setBusy(true);
    setBannerMessage(null);
    try {
      const res = await bridgeCall<{ saved: boolean; id: string; profileMacroId?: string; draft: MacroDraftDto }>("macro.saveDraft");
      if (res.draft) setDraft(res.draft);
      const pending = pendingQuickBindRef.current;
      const bindMacroId = res.profileMacroId || res.id;
      if (pending && pending.radialSlot !== undefined && res.id) {
        pendingQuickBindRef.current = null;
        onClearQuickMacro?.();
        try {
          const boot = await bridgeCall<{ settings?: { halka_menu_slotlar?: (string | null)[] | null } }>("app.bootstrap");
          const currentSlots = boot.settings?.halka_menu_slotlar ?? [];
          const nextSlots: (string | null)[] = Array.from({ length: 8 }, (_, i) => currentSlots[i] ?? null);
          nextSlots[pending.radialSlot] = res.id;
          await bridgeCall("settings.patch", { halka_menu_slotlar: nextSlots });
          setBannerMessage({
            kind: "success",
            text: t("macro.view.savedAndBound", { trigger: pending.triggerLabel })
          });
        } catch (bindErr) {
          setBannerMessage({
            kind: "error",
            text: t("macro.view.savedBindFailed", {
              trigger: pending.triggerLabel,
              error: bindErr instanceof Error ? te(bindErr.message) : ""
            })
          });
        }
      } else if (pending && pending.trigger && pending.condition && bindMacroId) {
        pendingQuickBindRef.current = null;
        onClearQuickMacro?.();
        try {
          await bridgeCall("map.saveBinding", {
            trigger: pending.trigger,
            macroId: bindMacroId,
            condition: pending.condition,
            priority: 0,
            enabled: true
          });
          setBannerMessage({
            kind: "success",
            text: t("macro.view.savedAndBound", { trigger: pending.triggerLabel })
          });
        } catch (bindErr) {
          setBannerMessage({
            kind: "error",
            text: t("macro.view.savedBindFailed", {
              trigger: pending.triggerLabel,
              error: bindErr instanceof Error ? te(bindErr.message) : ""
            })
          });
        }
      } else {
        setBannerMessage({ kind: "success", text: t("macro.view.saved") });
      }
      setConfirmLeaveUnsaved(false);
      await refreshLibrary();
      onSnapshotChanged?.();
      return true;
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errSaveMacro") });
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function handleRun(id?: string) {
    setBusy(true);
    setBannerMessage(null);
    try {
      const res = await bridgeCall<{ status: string; message: string }>("macro.runDraft", id ? { id } : {});
      const runOk = res.status === "Verified" || res.status === "Dispatched";
      setBannerMessage({
        kind: runOk ? "success" : "info",
        text: res.message ? te(res.message) : t("macro.view.resultFallback", { status: res.status })
      });
      if (runOk) {
        if (activeGuideTarget === "macro.run") {
          onGuideTargetDone?.("macro.run");
        } else if (activeGuideTarget === "macro.return" && hasReturnPreviousStep) {
          onGuideTargetDone?.("macro.return");
        }
      }
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errRunMacro") });
    } finally {
      setBusy(false);
    }
  }

  async function handleDeleteMacro(id: string) {
    setBusy(true);
    setBannerMessage(null);
    try {
      await bridgeCall("macro.delete", { id });
      setConfirmDeleteId(null);
      setBannerMessage({ kind: "info", text: t("macro.view.deleted") });
      await refreshLibrary();
      onSnapshotChanged?.();
    } catch (err) {
      setBannerMessage({ kind: "error", text: err instanceof Error ? te(err.message) : t("macro.view.errDeleteMacro") });
    } finally {
      setBusy(false);
    }
  }

  async function handleDrawerSave(payload: Record<string, unknown>) {
    setBusy(true);
    setDrawerError(null);
    try {
      const res = await bridgeCall<MacroDraftDto & { draft?: MacroDraftDto }>("macro.mutateDraft", payload);
      setDraft(res.draft ?? res);
      setEditingStepIndex(null);
    } catch (err) {
      setDrawerError(err instanceof Error ? te(err.message) : t("macro.view.errSaveStep"));
    } finally {
      setBusy(false);
    }
  }

  function handleRequestBackToLibrary() {
    if (draft?.dirty) {
      setConfirmLeaveUnsaved(true);
      return;
    }
    pendingQuickBindRef.current = null;
    onClearQuickMacro?.();
    setMode("library");
    setBannerMessage(null);
    void refreshLibrary();
  }

  async function handleCopyShowcaseExample(exampleId: string) {
    pendingQuickBindRef.current = null;
    onClearQuickMacro?.();
    setBusy(true);
    setBannerMessage(null);
    try {
      const res = await bridgeCall<{ draft: MacroDraftDto; notice?: string }>("macro.loadShowcase", {
        id: exampleId
      });
      setDraft(res.draft);
      setEditingStepIndex(null);
      setDrawerError(null);
      setSubView("macros");
      setMode("editor");
      setBannerMessage({
        kind: "info",
        text: res.notice ?? t("macro.view.exampleOpened")
      });
    } catch (err) {
      setBannerMessage({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.view.errCopyExample")
      });
    } finally {
      setBusy(false);
    }
  }

  const macroCount = listSnapshot?.macros.length ?? 0;
  const classCount = mapSnapshot?.macroGroups?.length;

  async function handleStartClassMemberPicker(classId: string) {
    if (!isWebViewBridgeAvailable()) {
      setClassError(t("macro.view.altGrDesktopOnly"));
      return;
    }
    setClassError(null);
    setClassPicking(true);
    try {
      await bridgeCall("picker.start", { purpose: "classMember", classId });
    } catch (err: unknown) {
      setClassPicking(false);
      setClassError(err instanceof Error ? te(err.message) : t("macro.view.errStartPicker"));
    }
  }

  async function handleCancelClassMemberPicker() {
    setClassPicking(false);
    try {
      await bridgeCall("picker.cancel");
    } catch {
      // Ignore cancellation errors if picker is already closed.
    }
  }

  if (subView === "examples") {
    return (
      <div class="macro-view">
        <MacroSubnavHeader
          subView={subView}
          macroCount={macroCount}
          classCount={classCount}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          onSelectSubView={setSubView}
          onNewMacro={handleNewMacro}
        />
        <ExampleMacrosView
          busy={busy}
          catalog={catalog}
          onCopyExample={(id) => void handleCopyShowcaseExample(id)}
        />
      </div>
    );
  }

  if (subView === "blueprints") {
    return (
      <div class="macro-view">
        <MacroSubnavHeader
          subView={subView}
          macroCount={macroCount}
          classCount={classCount}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          onSelectSubView={setSubView}
          onNewMacro={handleNewMacro}
        />
        <BlueprintsView
          onNavigateTab={onNavigateTab}
          onSnapshotChanged={() => {
            void refreshLibrary();
            onSnapshotChanged?.();
          }}
        />
      </div>
    );
  }

  if (subView === "classes") {
    return (
      <div class="macro-view">
        <MacroSubnavHeader
          subView={subView}
          macroCount={macroCount}
          classCount={classCount}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          onSelectSubView={setSubView}
          onNewMacro={handleNewMacro}
        />
        {classError ? (
          <div class="banner banner--error" role="alert">
            <span>{classError}</span>
          </div>
        ) : null}
        {mapSnapshot ? (
          <div class="surface-panel" style={{ padding: "16px" }}>
            <MacroGroupsPanel
              snapshot={mapSnapshot}
              onSnapshotUpdated={(next) => {
                setMapSnapshot(next);
                onSnapshotChanged?.();
              }}
              onError={setClassError}
            />
          </div>
        ) : (
          <div class="surface-panel" style={{ padding: "16px" }}>
            {t("macro.view.loadingGroups")}
          </div>
        )}
      </div>
    );
  }

  if (mode === "library") {
    return (
      <div class="macro-view">
        <MacroSubnavHeader
          subView={subView}
          macroCount={macroCount}
          classCount={classCount}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          onSelectSubView={setSubView}
          onNewMacro={handleNewMacro}
        />
        <MacroLibraryListPanel
          listSnapshot={listSnapshot}
          filteredMacros={filteredMacros}
          appOptions={appOptions}
          searchQuery={searchQuery}
          setSearchQuery={setSearchQuery}
          appFilter={appFilter}
          setAppFilter={setAppFilter}
          confirmDeleteId={confirmDeleteId}
          setConfirmDeleteId={setConfirmDeleteId}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          bannerMessage={bannerMessage}
          bannerFading={bannerFading}
          onDismissBanner={() => setBannerMessage(null)}
          onNewMacro={handleNewMacro}
          onSelectSubView={setSubView}
          onOpenMacro={handleOpenMacro}
          onRunMacro={handleRun}
          onDeleteMacro={handleDeleteMacro}
        />
      </div>
    );
  }

  const activeSettingsCount = draft
    ? draft.settings.slice(0, 4).filter(Boolean).length + (scopeKindDraft !== "Global" ? 1 : 0)
    : 0;

  return (
    <div class="macro-view macro-editor-shell">
      <MacroEditorToolbarAndWarnings
        draft={draft}
        setDraft={setDraft}
        busy={busy}
        settingsOpen={settingsOpen}
        setSettingsOpen={setSettingsOpen}
        activeSettingsCount={activeSettingsCount}
        warningsOpen={warningsOpen}
        setWarningsOpen={setWarningsOpen}
        confirmLeaveUnsaved={confirmLeaveUnsaved}
        setConfirmLeaveUnsaved={setConfirmLeaveUnsaved}
        bannerMessage={bannerMessage}
        onDismissBanner={() => setBannerMessage(null)}
        onRequestBackToLibrary={handleRequestBackToLibrary}
        onLeaveWithoutSaving={() => {
          pendingQuickBindRef.current = null;
          onClearQuickMacro?.();
          setConfirmLeaveUnsaved(false);
          setMode("library");
          void refreshLibrary();
        }}
        onSaveDraft={handleSaveDraft}
        onSaveAndLeave={async () => {
          if (await handleSaveDraft()) setMode("library");
        }}
        onRunDraft={() => void handleRun()}
        onStartElementPick={() =>
          void mutateDraft({
            op: "startElementPick",
            mode: "element",
            ...(activeGuideTarget === "macro.pick" ? { launchDemoApp: "calc" } : {})
          })
        }
        activeGuideTarget={activeGuideTarget}
        hasReturnPreviousStep={hasReturnPreviousStep}
        onMutateDraft={mutateDraft}
        onJumpToStep={(stepIndex) => {
          void mutateDraft({ op: "selectStep", index: stepIndex });
          setDrawerError(null);
          setEditingStepIndex(stepIndex);
        }}
      />

      {settingsOpen && draft && catalog ? (
        <MacroScopeAndLaunchPanel
          draft={draft}
          catalog={catalog}
          busy={busy}
          launchArgsInput={launchArgsInput}
          setLaunchArgsInput={setLaunchArgsInput}
          launchTimeoutInput={launchTimeoutInput}
          setLaunchTimeoutInput={setLaunchTimeoutInput}
          appScopePicking={appScopePicking}
          setAppScopePicking={setAppScopePicking}
          scopeKindDraft={scopeKindDraft}
          setScopeKindDraft={setScopeKindDraft}
          scopeAppDraft={scopeAppDraft}
          scopeClassDraft={scopeClassDraft}
          setScopeClassDraft={setScopeClassDraft}
          onMutateDraft={mutateDraft}
          onError={(text) => setBannerMessage({ kind: "error", text })}
          onNavigateTab={onNavigateTab}
        />
      ) : null}

      <div class="macro-editor-workspace">
        <BlockPalette
          catalog={catalog}
          busy={busy}
          activeGuideTarget={activeGuideTarget}
          hasReturnPreviousStep={hasReturnPreviousStep}
          onInsertBlock={(spec: BlockSpecDto) => {
            const isWaitSpec =
              spec.command === "timing.wait" || spec.title.toLowerCase().includes("wait");
            const insertAtEnd = activeGuideTarget === "macro.wait" && isWaitSpec;
            void mutateDraft({
              op: "insertBlock",
              specIndex: spec.index,
              ...(insertAtEnd ? { insertion: draft?.steps.length ?? 0 } : {})
            });
          }}
          onInsertExample={(exampleId: string) => void mutateDraft({ op: "insertExample", exampleId })}
          onPointerDragStart={(item, e) => beginPointerDrag(item, item.kind === "step" ? "" : item.title, e)}
        />
        {draft ? (
          <BlockTreeCanvas
            draft={draft}
            busy={busy}
            dragItem={dragState?.item ?? null}
            dropIndex={dropIndex}
            onSelectStep={(idx) => void mutateDraft({ op: "selectStep", index: idx })}
            onEditStep={(idx) => {
              setDrawerError(null);
              setEditingStepIndex(idx);
            }}
            onMoveStep={(idx, direction) => void mutateDraft({ op: "moveBlock", index: idx, direction })}
            onRemoveStep={(idx) => {
              if (editingStepIndex === idx) setEditingStepIndex(null);
              void mutateDraft({ op: "removeBlock", index: idx });
            }}
            onStartPick={(pickMode) =>
              void mutateDraft({
                op: "startElementPick",
                mode: pickMode,
                ...(activeGuideTarget === "macro.pick" ? { launchDemoApp: "calc" } : {})
              })
            }
            onApplyStep={(idx) => void mutateDraft({ op: "applyStep", index: idx })}
            onTryNextStepMethod={(idx) => void mutateDraft({ op: "tryNextMethod", index: idx })}
            onConfirmStepMethod={(idx, method) => void mutateDraft({ op: "confirmStepMethod", index: idx, method })}
            onPointerDragStartStep={(idx, e) => {
              const title = draft.steps[idx]?.title ?? t("macro.view.stepFallback", { num: idx + 1 });
              beginPointerDrag({ kind: "step", index: idx }, title, e);
            }}
            onAddVariable={
              catalog?.blocks.some((b) => b.command === "var.set")
                ? () => {
                    const spec = catalog?.blocks.find((b) => b.command === "var.set");
                    if (spec) void mutateDraft({ op: "insertBlock", specIndex: spec.index });
                  }
                : undefined
            }
          />
        ) : null}
      </div>

      {dragState ? (
        <div
          class="macro-drag-ghost"
          style={{ left: `${dragState.x + 12}px`, top: `${dragState.y + 12}px` }}
          aria-hidden="true"
        >
          {dragState.title}
        </div>
      ) : null}

      <BlockParamDrawer
        step={editingStep}
        draft={draft}
        catalog={catalog}
        saving={busy}
        errorMessage={drawerError}
        onClose={() => {
          setDrawerError(null);
          setEditingStepIndex(null);
        }}
        onSave={handleDrawerSave}
        onLocateStep={(stepIndex) => void mutateDraft({ op: "locateStep", index: stepIndex })}
        onInsertTypeTextAfter={(stepIndex) => void mutateDraft({ op: "insertBlock", kind: "TypeText", insertion: stepIndex + 1 })}
        onResetStepMethod={(stepIndex) => void mutateDraft({ op: "resetStepMethod", index: stepIndex })}
        onStartVisualPick={(stepIndex) => {
          setEditingStepIndex(null);
          void mutateDraft({ op: "startElementPick", mode: "visual", replaceIndex: stepIndex });
        }}
        onOpenImageTemplates={(templateId) => {
          setDrawerError(null);
          setEditingStepIndex(null);
          onOpenScreenTargets?.(templateId || null);
        }}
      />
    </div>
  );
}
