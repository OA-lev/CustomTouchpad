import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall, onBridgeEvent } from "../bridge/client";
import type {
  AppBootstrapState,
  GestureItemDto,
  GestureStudioSnapshot,
  PendingQuickBind,
  TouchpadMapSnapshot,
  TrainingStateDto
} from "../bridge/types";
import { GestureSvgPreview } from "../components/GestureSvgPreview";
import { localizeMacroGroupName } from "../components/GroupedMacroSelect";
import { HelpTip } from "../components/HelpTip";
import { useI18n } from "../i18n";

// Starts closed on launch; preserves the last selected gesture across tab switches.
let rememberedGestureName: string | null = null;

interface GestureStudioViewProps {
  state?: AppBootstrapState;
  surfaceMode?: string;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  onTrainingActiveChange?: (active: boolean) => void;
  onSnapshotChanged?: () => void;
  onAddBindingForGesture?: (gestureName: string) => void;
  onStartQuickMacro?: (bind: PendingQuickBind) => void;
}

export function GestureStudioView({
  state,
  surfaceMode,
  activeGuideTarget = null,
  onGuideTargetDone,
  onTrainingActiveChange,
  onSnapshotChanged,
  onStartQuickMacro
}: GestureStudioViewProps) {
  const { t, te } = useI18n();
  const [snapshot, setSnapshot] = useState<GestureStudioSnapshot | null>(null);
  const [loading, setLoading] = useState(true);
  const [selectedName, setSelectedName] = useState<string>(() => rememberedGestureName ?? "");
  const [workspaceMode, setWorkspaceMode] = useState<"inspect" | "train">("inspect");
  const [isRetrain, setIsRetrain] = useState(false);

  // Training form
  const [draftName, setDraftName] = useState("");
  const [orientationSensitive, setOrientationSensitive] = useState(true);

  // Rename / delete confirmation
  const [renaming, setRenaming] = useState(false);
  const [renameInput, setRenameInput] = useState("");
  const [confirmDeleteName, setConfirmDeleteName] = useState<string | null>(null);
  const [showStrokeGuides, setShowStrokeGuides] = useState(false);
  const [busy, setBusy] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  // Inline bind-macro modal
  const [bindModalOpen, setBindModalOpen] = useState(false);
  const [bindSnapshot, setBindSnapshot] = useState<TouchpadMapSnapshot | null>(null);
  const activeGuideTargetRef = useRef<string | null>(activeGuideTarget);
  activeGuideTargetRef.current = activeGuideTarget;
  const onGuideTargetDoneRef = useRef(onGuideTargetDone);
  onGuideTargetDoneRef.current = onGuideTargetDone;
  const guideTestBaselineRef = useRef<string | null>(null);
  const guideTestBaselineTickRef = useRef<number | null>(null);
  const [bindLoading, setBindLoading] = useState(false);
  const [bindBusyMacroId, setBindBusyMacroId] = useState<string | null>(null);
  const [bindSearchOpen, setBindSearchOpen] = useState(false);
  const [bindSearchQuery, setBindSearchQuery] = useState("");
  const [bindError, setBindError] = useState<string | null>(null);
  const bindSearchRef = useRef<HTMLInputElement | null>(null);

  function selectGesture(name: string) {
    rememberedGestureName = name || null;
    setSelectedName(name);
  }

  useEffect(() => {
    setShowStrokeGuides(false);
  }, [selectedName, workspaceMode]);

  useEffect(() => {
    if (bindSearchOpen) {
      window.setTimeout(() => bindSearchRef.current?.focus(), 30);
    }
  }, [bindSearchOpen]);

  useEffect(() => {
    if (!bindModalOpen) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        if (bindSearchOpen) {
          setBindSearchOpen(false);
          setBindSearchQuery("");
        } else {
          setBindModalOpen(false);
        }
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [bindModalOpen, bindSearchOpen]);

  async function loadList() {
    setLoading(true);
    try {
      const next = await bridgeCall<GestureStudioSnapshot>("gesture.list");
      setSnapshot(next);
      if (next.training.active) {
        setWorkspaceMode("train");
      } else if (selectedName && !next.gestures.some((g) => g.name === selectedName)) {
        selectGesture("");
      }
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? te(err.message) : t("gs.errLoadGestures"));
    } finally {
      setLoading(false);
    }
  }

  async function openBindModal() {
    if (!selectedGesture) return;
    setBindModalOpen(true);
    setBindSearchOpen(false);
    setBindSearchQuery("");
    setBindError(null);
    setBindLoading(true);
    try {
      const map = await bridgeCall<TouchpadMapSnapshot>("map.getSnapshot", { reload: false });
      setBindSnapshot(map);
    } catch (err: unknown) {
      setBindError(err instanceof Error ? te(err.message) : t("gs.errLoadMacros"));
    } finally {
      setBindLoading(false);
    }
  }

  async function toggleMacroBinding(macroId: string) {
    if (!selectedGesture || !bindSnapshot) return;
    setBindBusyMacroId(macroId);
    setBindError(null);
    try {
      const targetGestureId = selectedGestureId ?? selectedGesture.name;
      const existing = bindSnapshot.bindings.find(
        (b) =>
          b.trigger.kind === "Gesture" &&
          (b.trigger.gestureId === targetGestureId || b.trigger.gestureId === selectedGesture.name) &&
          b.macroId === macroId
      );
      if (existing) {
        const res = await bridgeCall<{ snapshot: TouchpadMapSnapshot }>("map.deleteBinding", {
          id: existing.id
        });
        setBindSnapshot(res.snapshot);
      } else {
        const res = await bridgeCall<{ snapshot: TouchpadMapSnapshot }>("map.saveBinding", {
          trigger: { kind: "Gesture", gestureId: targetGestureId },
          macroId,
          condition: { kind: "Global", application: null, classId: "" },
          priority: 0,
          enabled: true
        });
        setBindSnapshot(res.snapshot);
        if (activeGuideTargetRef.current === "gesture.bind") {
          setBindModalOpen(false);
          onGuideTargetDoneRef.current?.("gesture.bind");
        }
      }
      void loadList();
      onSnapshotChanged?.();
    } catch (err: unknown) {
      setBindError(err instanceof Error ? te(err.message) : t("gs.errUpdateBinding"));
    } finally {
      setBindBusyMacroId(null);
    }
  }

  useEffect(() => {
    void loadList();
    const unsub = onBridgeEvent<TrainingStateDto>("training.updated", (t) => {
      if (!t) return;
      setSnapshot((prev) => (prev ? { ...prev, training: t } : prev));
      if (t.active) {
        setWorkspaceMode("train");
      }
      if (t.finished) {
        void loadList();
        onSnapshotChanged?.();
        if (t.gestureName) selectGesture(t.gestureName);
        if (activeGuideTargetRef.current === "gesture.save") {
          onGuideTargetDoneRef.current?.("gesture.save");
        }
      }
    });
    return () => unsub();
  }, []);

  const gestures = snapshot?.gestures ?? [];
  const training = snapshot?.training;
  const activeTraining = Boolean(training?.active);

  useEffect(() => {
    if (activeGuideTarget === "gesture.new" && activeTraining) {
      onGuideTargetDone?.("gesture.new");
    }
  }, [activeGuideTarget, activeTraining]);

  // Onboarding step 3: detect live Command Mode gesture event
  useEffect(() => {
    if (activeGuideTarget !== "gesture.test" || state?.mode !== "Etkin") {
      guideTestBaselineRef.current = null;
      guideTestBaselineTickRef.current = null;
      return;
    }
    const lastEv = state.lastTriggeredEvent;
    if (guideTestBaselineTickRef.current === null) {
      guideTestBaselineTickRef.current = lastEv?.tickMs ?? 0;
    } else if (
      lastEv &&
      lastEv.tickMs > guideTestBaselineTickRef.current &&
      lastEv.trigger.startsWith("gesture:")
    ) {
      guideTestBaselineRef.current = null;
      guideTestBaselineTickRef.current = null;
      onGuideTargetDone?.("gesture.test");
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
      const lower = (topEvent?.text ?? "").toLowerCase();
      const selectedLower = (selectedName ?? "").toLowerCase();
      const matchedGesture =
        lower.includes("gesture") ||
        lower.includes("jest") ||
        (selectedLower.length > 0 && lower.includes(selectedLower));
      if (matchedGesture) {
        guideTestBaselineRef.current = null;
        guideTestBaselineTickRef.current = null;
        onGuideTargetDone?.("gesture.test");
      }
    }
  }, [activeGuideTarget, state?.mode, state?.lastTriggeredEvent, state?.recentEvents, selectedName]);

  useEffect(() => {
    onTrainingActiveChange?.(activeTraining);
  }, [activeTraining, onTrainingActiveChange]);

  useEffect(() => {
    if (!activeTraining) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        void runTrainingAction("gesture.cancelTraining");
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [activeTraining]);

  useEffect(() => {
    return () => onTrainingActiveChange?.(false);
  }, [onTrainingActiveChange]);
  const selectedGesture: GestureItemDto | null =
    selectedName ? gestures.find((g) => g.name === selectedName) ?? null : null;

  const selectedGestureId = useMemo(() => {
    if (!selectedGesture) return null;
    if (!bindSnapshot) return selectedGesture.name;
    const match =
      bindSnapshot.gestures.find((g) => g.name === selectedGesture.name) ??
      bindSnapshot.gestures.find((g) => g.name.toLowerCase() === selectedGesture.name.toLowerCase());
    return match?.id ?? selectedGesture.name;
  }, [selectedGesture, bindSnapshot]);

  const gestureBindings = useMemo(() => {
    if (!selectedGesture || !bindSnapshot) return [];
    return bindSnapshot.bindings.filter(
      (b) =>
        b.trigger.kind === "Gesture" &&
        (b.trigger.gestureId === selectedGestureId || b.trigger.gestureId === selectedGesture.name)
    );
  }, [selectedGesture, selectedGestureId, bindSnapshot]);

  const filteredModalMacros = useMemo(() => {
    if (!bindSnapshot) return [];
    const q = bindSearchQuery.trim().toLowerCase();
    const boundIds = new Set(gestureBindings.map((b) => b.macroId));
    return bindSnapshot.macros
      .filter((m) => m.available)
      .filter((m) => !q || m.name.toLowerCase().includes(q))
      .sort((a, b) => {
        const ab = boundIds.has(a.id) ? 0 : 1;
        const bb = boundIds.has(b.id) ? 0 : 1;
        if (ab !== bb) return ab - bb;
        return a.name.localeCompare(b.name);
      });
  }, [bindSnapshot, bindSearchQuery, gestureBindings]);

  const modalMacroSections = useMemo(() => {
    const groups = bindSnapshot?.macroGroups ?? [];
    const knownIds = new Set(groups.map((g) => g.id));
    const sortedGroups = [...groups].sort((a, b) => Number(b.locked) - Number(a.locked));
    const sections: Array<{ id: string; name: string; locked: boolean; items: typeof filteredModalMacros }> = [];
    for (const g of sortedGroups) {
      const items = filteredModalMacros.filter((m) => (m.groupId ?? "") === g.id);
      if (items.length > 0) sections.push({ id: g.id, name: localizeMacroGroupName(g, t), locked: g.locked, items });
    }
    const ungrouped = filteredModalMacros.filter((m) => !m.groupId || !knownIds.has(m.groupId));
    if (ungrouped.length > 0) sections.push({ id: "__ungrouped__", name: t("gs.ungrouped"), locked: false, items: ungrouped });
    return sections;
  }, [bindSnapshot?.macroGroups, filteredModalMacros, t]);

  function nextDefaultGestureName(): string {
    const taken = new Set(gestures.map((g) => g.name.toUpperCase()));
    for (let i = 1; i <= 999; i++) {
      const candidate = `gesture${i}`;
      if (!taken.has(candidate.toUpperCase())) return candidate;
    }
    return `gesture${Date.now() % 10000}`;
  }

  function openNewTraining() {
    setWorkspaceMode("train");
    setIsRetrain(false);
    setDraftName(nextDefaultGestureName());
    setOrientationSensitive(true);
    setRenaming(false);
    setConfirmDeleteName(null);
    setErrorMessage(null);
  }

  function openRetrain(g: GestureItemDto) {
    setWorkspaceMode("train");
    setIsRetrain(true);
    setDraftName(g.name);
    setOrientationSensitive(g.orientationSensitive);
    setRenaming(false);
    setConfirmDeleteName(null);
    setErrorMessage(null);
  }

  async function handleStartTraining() {
    const raw = draftName.trim() || nextDefaultGestureName();
    if (!draftName.trim()) {
      setDraftName(raw);
    }
    const clean = raw.toUpperCase();
    setBusy(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<GestureStudioSnapshot>("gesture.startTraining", {
        name: clean,
        orientationSensitive,
        retrain: isRetrain
      });
      setSnapshot(next);
      setWorkspaceMode("train");
      if (activeGuideTargetRef.current === "gesture.new") {
        onGuideTargetDoneRef.current?.("gesture.new");
      }
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? te(err.message) : t("gs.errStartTraining"));
    } finally {
      setBusy(false);
    }
  }

  async function runTrainingAction(method: string) {
    setBusy(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<GestureStudioSnapshot>(method);
      setSnapshot(next);
      if (!next.training.active) {
        onSnapshotChanged?.();
        if (method === "gesture.cancelTraining" || method === "gesture.discardConflict") {
          setWorkspaceMode("inspect");
        } else if (method === "gesture.confirmConflict" && activeGuideTargetRef.current === "gesture.save") {
          onGuideTargetDoneRef.current?.("gesture.save");
        }
      }
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? te(err.message) : t("gs.errActionFailed"));
    } finally {
      setBusy(false);
    }
  }

  async function handleRenameSubmit() {
    if (!selectedGesture) return;
    const clean = renameInput.trim().toUpperCase();
    if (!clean) {
      setErrorMessage(t("gs.errInvalidName"));
      return;
    }
    setBusy(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<GestureStudioSnapshot>("gesture.rename", {
        oldName: selectedGesture.name,
        newName: clean
      });
      setSnapshot(next);
      selectGesture(clean);
      setRenaming(false);
      onSnapshotChanged?.();
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? te(err.message) : t("gs.errRename"));
    } finally {
      setBusy(false);
    }
  }

  async function handleDeleteConfirmed(name: string) {
    setBusy(true);
    setErrorMessage(null);
    try {
      const next = await bridgeCall<GestureStudioSnapshot>("gesture.delete", { name });
      setSnapshot(next);
      setConfirmDeleteName(null);
      selectGesture("");
      onSnapshotChanged?.();
    } catch (err: unknown) {
      setErrorMessage(err instanceof Error ? te(err.message) : t("gs.errDelete"));
    } finally {
      setBusy(false);
    }
  }

  const conflictGesture =
    training?.awaitingConflictConfirm && training.conflictGestureName
      ? gestures.find((g) => g.name === training.conflictGestureName) ?? null
      : null;

  const currentStepIndex = !activeTraining
    ? 0
    : training?.awaitingConflictConfirm
      ? 3
      : Math.min(3, (training?.acceptedCount ?? 0) + 1);

  if (loading && !snapshot) {
    return (
      <section class="surface-panel pending-slice-card">
        <p class="pending-slice-desc">{t("gs.loading")}</p>
      </section>
    );
  }

  return (
    <>
      {errorMessage && (
        <div class="error-inline-banner" role="alert">
          <span>{errorMessage}</span>
          <button type="button" class="btn btn--compact" onClick={() => setErrorMessage(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      )}

      <div class="gs-layout">
        {/* Gesture list */}
        <aside class="surface-panel gs-list-panel" aria-label={t("gs.savedGestures")}>
          <div class="gs-list-head">
            <div class="gs-list-title-wrap">
              <h2 class="section-title">{t("gs.savedGestures")}</h2>
            </div>
            <button
              type="button"
              class={`btn btn--primary btn--compact${activeGuideTarget === "gesture.new" && workspaceMode !== "train" && !activeTraining ? " guide-pulse" : ""}`}
              data-guide-active={activeGuideTarget === "gesture.new" && workspaceMode !== "train" && !activeTraining ? "true" : undefined}
              disabled={activeTraining}
              onClick={openNewTraining}
            >
              {t("gs.newBtn")}
            </button>
          </div>

          <div class="gs-list-scroll">
            {gestures.length === 0 ? (
              <div class="gs-empty-list">{t("gs.emptyList")}</div>
            ) : (
              gestures.map((g, gIdx) => {
                const isSelected = workspaceMode === "inspect" && selectedGesture?.name === g.name;
                const shouldPulseGestureRow =
                  activeGuideTarget === "gesture.bind" &&
                  !bindModalOpen &&
                  (workspaceMode !== "inspect" || !selectedGesture) &&
                  gIdx === 0;
                return (
                  <button
                    key={g.name}
                    type="button"
                    class={`gs-item${shouldPulseGestureRow ? " guide-pulse" : ""}`}
                    data-selected={isSelected ? "true" : "false"}
                    data-guide-active={shouldPulseGestureRow ? "true" : undefined}
                    disabled={activeTraining}
                    onClick={() => {
                      selectGesture(g.name);
                      setWorkspaceMode("inspect");
                      setRenaming(false);
                      setConfirmDeleteName(null);
                      setErrorMessage(null);
                    }}
                  >
                    <div class="gs-thumb-box">
                      <GestureSvgPreview points={g.points} size={42} showDirectionArrow={g.orientationSensitive} />
                    </div>
                    <div class="gs-item-copy">
                      <span class="gs-item-name">{g.name}</span>
                    </div>
                  </button>
                );
              })
            )}
          </div>
        </aside>

        {/* Studio workspace */}
        <section class="surface-panel gs-studio-panel" aria-label={t("gs.studioAria")}>
          {workspaceMode === "train" || activeTraining ? (
            <div class="gs-train-wrap">
              <div class="gs-studio-top">
                <div class="gs-train-inputs">
                  <input
                    type="text"
                    class="field-control gs-name-input"
                    placeholder={t("gs.namePlaceholder", { name: nextDefaultGestureName() })}
                    value={activeTraining ? training?.gestureName : draftName}
                    disabled={activeTraining}
                    onInput={(e) => setDraftName((e.target as HTMLInputElement).value)}
                  />
                  <div class="gs-orient-row">
                    <label class="gs-orient-toggle">
                      <input
                        type="checkbox"
                        checked={activeTraining ? training?.orientationSensitive : orientationSensitive}
                        disabled={activeTraining}
                        onChange={(e) => setOrientationSensitive((e.target as HTMLInputElement).checked)}
                      />
                      <span>{t("gs.dirSensitive")}</span>
                    </label>
                    <HelpTip
                      title={t("gs.dirHelpTitle")}
                      onText={t("gs.dirHelpOn")}
                      offText={t("gs.dirHelpOff")}
                    />
                  </div>
                </div>

                <div class="gs-top-actions">
                  {activeTraining ? (
                    <>
                      {surfaceMode === "HibritCerceve" && (
                        <span class="gs-esc-hint">{t("gesture.train.escHint")}</span>
                      )}
                      <button
                        type="button"
                        class="btn btn--danger"
                        disabled={busy}
                        onClick={() => void runTrainingAction("gesture.cancelTraining")}
                      >
                        {t("common.cancel")}
                      </button>
                    </>
                  ) : (
                    <>
                      <button
                        type="button"
                        class={`btn btn--primary${activeGuideTarget === "gesture.new" && workspaceMode === "train" && !activeTraining ? " guide-pulse" : ""}`}
                        data-guide-active={activeGuideTarget === "gesture.new" && workspaceMode === "train" && !activeTraining ? "true" : undefined}
                        disabled={busy}
                        onClick={() => void handleStartTraining()}
                      >
                        {t("gs.trainBtn")}
                      </button>
                      {gestures.length > 0 && (
                        <button type="button" class="btn" onClick={() => setWorkspaceMode("inspect")}>
                          {t("common.cancel")}
                        </button>
                      )}
                    </>
                  )}
                </div>
              </div>

              {/* 3-step progress indicator */}
              <div class="gs-stepper" aria-label={t("gs.trainingStepsAria")}>
                {[1, 2, 3].map((step) => {
                  const done = activeTraining && (training?.acceptedCount ?? 0) >= step;
                  const current = activeTraining && currentStepIndex === step;
                  return (
                    <div
                      key={step}
                      class="gs-step-pill"
                      data-done={done ? "true" : "false"}
                      data-current={current ? "true" : "false"}
                    >
                      <span class="gs-step-dot" aria-hidden="true" />
                      <span class="num">{t("gs.drawingStep", { step })}</span>
                    </div>
                  );
                })}
              </div>

              {/* Preview canvas or conflict comparison */}
              {training?.awaitingConflictConfirm ? (
                <div class="gs-conflict-stage">
                  <div class="gs-compare-pair">
                    <div class="gs-compare-box">
                      <GestureSvgPreview
                        points={training.firstDrawingPoints}
                        size={168}
                        showDirectionArrow={training.orientationSensitive}
                      />
                      <span class="gs-compare-label">{t("gs.newDrawing")}</span>
                    </div>
                    <div class="gs-compare-box">
                      <GestureSvgPreview
                        points={conflictGesture?.points ?? []}
                        size={168}
                        showDirectionArrow={conflictGesture?.orientationSensitive}
                        emptyLabel={t("gs.noPreview")}
                      />
                      <span class="gs-compare-label">
                        {training.conflictGestureName} · <span class="num">{training.conflictScore.toFixed(2)}</span>
                      </span>
                    </div>
                  </div>
                </div>
              ) : (
                <div class="gs-canvas-stage">
                  <div class="gs-canvas-frame">
                    <GestureSvgPreview
                      points={training?.awaitingFirstConfirm ? training.firstDrawingPoints : []}
                      ghostPoints={!training?.awaitingFirstConfirm ? training?.firstDrawingPoints : undefined}
                      size={220}
                      showDirectionArrow={activeTraining ? training?.orientationSensitive : orientationSensitive}
                      emptyLabel={
                        activeTraining
                          ? t("gs.drawSamplePrompt", { step: Math.min(3, (training?.acceptedCount ?? 0) + 1) })
                          : t("gs.clickTrainPrompt")
                      }
                    />
                  </div>
                </div>
              )}

              {/* Status message */}
              <p class="gs-status-line">
                {training?.message || t("gs.defaultStatus")}
              </p>

              {/* Required confirmation checkpoints */}
              {training?.awaitingFirstConfirm && (
                <div class="gs-decision-bar">
                  <button
                    type="button"
                    class={`btn btn--primary${activeGuideTarget === "gesture.save" && training?.awaitingFirstConfirm ? " guide-pulse" : ""}`}
                    data-guide-active={activeGuideTarget === "gesture.save" && training?.awaitingFirstConfirm ? "true" : undefined}
                    disabled={busy}
                    onClick={() => void runTrainingAction("gesture.confirmFirst")}
                  >
                    {t("gs.confirmFirstYes")}
                  </button>
                  <button
                    type="button"
                    class="btn"
                    disabled={busy}
                    onClick={() => void runTrainingAction("gesture.retryFirst")}
                  >
                    {t("gs.confirmFirstNo")}
                  </button>
                </div>
              )}

              {training?.awaitingConflictConfirm && (
                <div class="gs-decision-bar">
                  <button
                    type="button"
                    class={`btn btn--warn${activeGuideTarget === "gesture.save" && training?.awaitingConflictConfirm ? " guide-pulse" : ""}`}
                    data-guide-active={activeGuideTarget === "gesture.save" && training?.awaitingConflictConfirm ? "true" : undefined}
                    disabled={busy}
                    onClick={() => void runTrainingAction("gesture.confirmConflict")}
                  >
                    {t("gs.saveAnyway")}
                  </button>
                  <button
                    type="button"
                    class="btn"
                    disabled={busy}
                    onClick={() => void runTrainingAction("gesture.discardConflict")}
                  >
                    {t("gs.discard")}
                  </button>
                </div>
              )}
            </div>
          ) : selectedGesture ? (
            <div class="gs-inspect-wrap">
              <div class="gs-studio-top">
                {renaming ? (
                  <div class="gs-rename-row">
                    <input
                      type="text"
                      class="field-control gs-name-input"
                      value={renameInput}
                      onInput={(e) => setRenameInput((e.target as HTMLInputElement).value)}
                    />
                    <button type="button" class="btn btn--primary" disabled={busy} onClick={() => void handleRenameSubmit()}>
                      {t("common.save")}
                    </button>
                    <button type="button" class="btn" onClick={() => setRenaming(false)}>
                      {t("common.cancel")}
                    </button>
                  </div>
                ) : (
                  <div class="gs-inspect-title-row">
                    <div class="gs-inspect-title-left">
                      <h2 class="gs-inspect-title">{selectedGesture.name}</h2>
                      <button
                        type="button"
                        class="btn gs-rename-mini-btn"
                        disabled={busy || renaming}
                        onClick={() => {
                          setRenaming(true);
                          setRenameInput(selectedGesture.name);
                          setConfirmDeleteName(null);
                        }}
                      >
                        {t("gs.renameBtn")}
                      </button>
                    </div>
                    <div class="gs-inspect-title-right">
                      {selectedGesture.orientationSensitive && (
                        <span class="gs-orient-tag">{t("gs.dirSensitive")}</span>
                      )}
                    </div>
                  </div>
                )}
              </div>

              <div class="gs-canvas-stage">
                <div class="gs-canvas-frame">
                  <GestureSvgPreview
                    points={selectedGesture.points}
                    size={220}
                    showDirectionArrow={selectedGesture.orientationSensitive}
                    showStrokeGuides={showStrokeGuides}
                  />
                  <button
                    type="button"
                    class={`gs-guide-icon-btn ${showStrokeGuides ? "is-active" : ""}`}
                    title={t("gs.strokeGuideTitle")}
                    aria-label={t("gs.strokeGuideAria")}
                    aria-pressed={showStrokeGuides}
                    onPointerDown={(e) => {
                      e.currentTarget.setPointerCapture?.(e.pointerId);
                      setShowStrokeGuides(true);
                    }}
                    onPointerUp={() => setShowStrokeGuides(false)}
                    onPointerCancel={() => setShowStrokeGuides(false)}
                    onLostPointerCapture={() => setShowStrokeGuides(false)}
                    onPointerLeave={() => setShowStrokeGuides(false)}
                    onBlur={() => setShowStrokeGuides(false)}
                    onKeyDown={(e) => {
                      if ((e.key === " " || e.key === "Enter") && !e.repeat) {
                        e.preventDefault();
                        setShowStrokeGuides(true);
                      }
                    }}
                    onKeyUp={(e) => {
                      if (e.key === " " || e.key === "Enter") {
                        e.preventDefault();
                        setShowStrokeGuides(false);
                      }
                    }}
                  >
                    <svg width="16" height="16" viewBox="0 0 20 20" fill="none" aria-hidden="true">
                      <path
                        d="M4 13.5C6.2 7.5 10 14.5 13.2 8.2C14.1 6.5 15 6.2 15.8 6.8"
                        stroke="currentColor"
                        stroke-width="1.65"
                        stroke-linecap="round"
                      />
                      <circle cx="4" cy="13.5" r="2.2" fill="var(--gs-guide-start, #34d399)" />
                      <path
                        d="M13.2 5.4L16.8 6.2L15.1 9.5"
                        stroke="var(--gs-guide-end, #f87171)"
                        stroke-width="1.7"
                        stroke-linecap="round"
                        stroke-linejoin="round"
                      />
                    </svg>
                  </button>
                </div>
              </div>

              <div class="gs-action-bar">
                <button
                  type="button"
                  class={`btn btn--primary${activeGuideTarget === "gesture.bind" && !bindModalOpen ? " guide-pulse" : ""}`}
                  data-guide-active={activeGuideTarget === "gesture.bind" && !bindModalOpen ? "true" : undefined}
                  disabled={busy}
                  onClick={() => void openBindModal()}
                >
                  {t("gs.bindMacroBtn")}
                </button>
                <button
                  type="button"
                  class="btn"
                  disabled={busy}
                  onClick={() => openRetrain(selectedGesture)}
                >
                  {t("gs.retrainBtn")}
                </button>
                {confirmDeleteName === selectedGesture.name ? (
                  <button
                    type="button"
                    class="btn btn--danger"
                    disabled={busy}
                    onClick={() => void handleDeleteConfirmed(selectedGesture.name)}
                  >
                    {t("gs.confirmDeleteBtn")}
                  </button>
                ) : (
                  <button
                    type="button"
                    class="btn btn--danger"
                    disabled={busy}
                    onClick={() => setConfirmDeleteName(selectedGesture.name)}
                  >
                    {t("gs.deleteBtn")}
                  </button>
                )}
              </div>
            </div>
          ) : (
            <div class="gs-inspect-empty">
              <p class="gs-status-line">
                {gestures.length === 0
                  ? t("gs.emptyInspectFirst")
                  : t("gs.emptyInspectSelect")}
              </p>
            </div>
          )}
        </section>
      </div>

      {bindModalOpen && selectedGesture && (
        <div
          class="gs-bind-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label={t("gs.bindModalAria", { name: selectedGesture.name })}
          onClick={(e) => {
            if (e.target === e.currentTarget) setBindModalOpen(false);
          }}
        >
          <div class="gs-bind-modal">
            <div class="gs-bind-head">
              <div class="gs-bind-title-wrap">
                <h3 class="gs-bind-title">{t("gs.bindModalTitle", { name: selectedGesture.name })}</h3>
                <span class="gs-bind-meta num">
                  {gestureBindings.length === 0
                    ? t("gs.bindMetaEmpty")
                    : t("gs.bindMetaCount", { count: gestureBindings.length })}
                </span>
              </div>
              <button
                type="button"
                class="gs-bind-close"
                aria-label={t("common.close")}
                onClick={() => setBindModalOpen(false)}
              >
                ×
              </button>
            </div>

            <div class="gs-bind-search-row">
              <button
                type="button"
                class={`gs-bind-search-btn ${bindSearchOpen ? "is-open" : ""}`}
                aria-label={t("gs.searchMacrosAria")}
                aria-expanded={bindSearchOpen}
                onClick={() => {
                  if (bindSearchOpen) {
                    setBindSearchOpen(false);
                    setBindSearchQuery("");
                  } else {
                    setBindSearchOpen(true);
                  }
                }}
              >
                <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <circle cx="11" cy="11" r="7" />
                  <path d="M20 20l-3.5-3.5" />
                </svg>
              </button>
              <div class={`gs-bind-search-expand ${bindSearchOpen ? "is-open" : ""}`}>
                <input
                  ref={bindSearchRef}
                  type="text"
                  class="field-control gs-bind-search-input"
                  placeholder={t("gs.searchMacrosPlaceholder")}
                  value={bindSearchQuery}
                  onInput={(e) => setBindSearchQuery((e.target as HTMLInputElement).value)}
                />
              </div>
            </div>

            {bindError && (
              <div class="error-inline-banner" role="alert">
                <span>{bindError}</span>
              </div>
            )}

            <div class="gs-bind-list">
              {onStartQuickMacro && selectedName && (!bindSearchQuery.trim() || "quick macro hızlı makro".includes(bindSearchQuery.trim().toLowerCase())) ? (
                <button
                  type="button"
                  class="grouped-select-quick-macro"
                  onClick={() => {
                    setBindModalOpen(false);
                    onStartQuickMacro({
                      trigger: { kind: "Gesture", gestureId: selectedName },
                      triggerLabel: selectedName,
                      condition: { kind: "Global", application: null, classId: "" }
                    });
                  }}
                >
                  <span class="grouped-select-quick-title">+ {t("gms.quickMacro")}</span>
                  <span class="grouped-select-quick-hint">{t("gms.quickMacroHint")}</span>
                </button>
              ) : null}
              {bindLoading ? (
                <p class="gs-bind-empty">{t("gs.loadingMacros")}</p>
              ) : filteredModalMacros.length === 0 ? (
                <p class="gs-bind-empty">
                  {bindSearchQuery.trim()
                    ? t("gs.noMacrosMatch")
                    : t("gs.noMacrosAvailable")}
                </p>
              ) : (
                modalMacroSections.map((sec) => (
                  <div key={sec.id} class="gs-bind-section">
                    <div class={`gs-bind-group-head${sec.locked ? " is-builtin" : ""}`}>
                      <span>{sec.name}</span>
                    </div>
                    {sec.items.map((m) => {
                      const isBound = gestureBindings.some((b) => b.macroId === m.id);
                      const rowBusy = bindBusyMacroId === m.id;
                      const isBuiltIn = Boolean(m.isBuiltIn);
                      const isTouchpadTest =
                        m.id === "builtin-touchpad-test" || m.name.toLowerCase() === "touchpad test";
                      const pulseTouchpadTest =
                        activeGuideTarget === "gesture.bind" && isTouchpadTest && !isBound;
                      return (
                        <div
                          key={m.id}
                          class={`gs-bind-row ${isBound ? "is-bound" : ""} ${isBuiltIn ? "is-builtin" : ""}${pulseTouchpadTest ? " guide-pulse" : ""}`}
                        >
                          <div class="gs-bind-row-copy">
                            <span
                              class="gs-bind-row-name"
                              style={isBuiltIn ? { color: "var(--success)", fontWeight: 600 } : undefined}
                            >
                              {m.name}
                              {isBuiltIn ? <span class="macro-builtin-badge" style={{ marginLeft: "6px" }}>{t("gs.builtIn")}</span> : null}
                            </span>
                            <span class="gs-bind-row-kind">{m.kindLabel}</span>
                          </div>
                          <button
                            type="button"
                            class={`btn btn--compact ${isBound ? "" : "btn--primary"}${pulseTouchpadTest ? " guide-pulse" : ""}`}
                            data-guide-active={pulseTouchpadTest ? "true" : undefined}
                            disabled={rowBusy}
                            onClick={() => void toggleMacroBinding(m.id)}
                          >
                            {isBound ? t("gs.boundUnbind") : t("gs.bindBtn")}
                          </button>
                        </div>
                      );
                    })}
                  </div>
                ))
              )}
            </div>
          </div>
        </div>
      )}
    </>
  );
}
