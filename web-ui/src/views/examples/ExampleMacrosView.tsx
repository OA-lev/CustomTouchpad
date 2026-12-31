import { useEffect, useMemo, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { MacroCatalogDto, MacroDraftDto } from "../../bridge/types";
import { BlockParamDrawer } from "../../components/BlockParamDrawer";
import { BlockTreeCanvas } from "../../components/BlockTreeCanvas";
import { useI18n } from "../../i18n";
import { getExampleMacros } from "./exampleCatalog";
import { ExampleGalleryCard } from "./ExampleGalleryCard";
import { ExampleStages } from "./ExampleStages";

interface ExampleMacrosViewProps {
  busy: boolean;
  catalog: MacroCatalogDto | null;
  onCopyExample: (id: string) => void;
}

const noop = () => {};
const noopAsync = async () => {};

export function ExampleMacrosView({ busy, catalog, onCopyExample }: ExampleMacrosViewProps) {
  const { lang, t, te } = useI18n();
  const exampleMacros = useMemo(() => getExampleMacros(lang), [lang]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [previewDraft, setPreviewDraft] = useState<MacroDraftDto | null>(null);
  const [loadingDraft, setLoadingDraft] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [activeRealIndex, setActiveRealIndex] = useState(0);
  const [inspectingStepIndex, setInspectingStepIndex] = useState<number | null>(null);
  const [playing, setPlaying] = useState(true);
  const [variant, setVariant] = useState<"A" | "B">("A");

  const activeSpec = selectedId ? exampleMacros.find((item) => item.id === selectedId) ?? null : null;

  useEffect(() => {
    if (!activeSpec) {
      setPreviewDraft(null);
      setInspectingStepIndex(null);
      setLoadError(null);
      return;
    }

    let cancelled = false;
    setLoadingDraft(true);
    setLoadError(null);
    setInspectingStepIndex(null);
    setVariant("A");
    setPlaying(true);
    setActiveRealIndex(activeSpec.steps[0]?.stepIndices[0] ?? 0);

    void bridgeCall<MacroDraftDto>("macro.previewShowcase", { id: activeSpec.id })
      .then((dto) => {
        if (!cancelled) {
          setPreviewDraft(dto);
          setActiveRealIndex(activeSpec.steps[0]?.stepIndices[0] ?? 0);
        }
      })
      .catch((err) => {
        if (!cancelled) {
          setLoadError(err instanceof Error ? te(err.message) : t("ex.errLoadBlocks"));
        }
      })
      .finally(() => {
        if (!cancelled) setLoadingDraft(false);
      });

    return () => {
      cancelled = true;
    };
  }, [activeSpec?.id]);

  const dimmedSet = useMemo(() => {
    if (!activeSpec) return undefined;
    const list = variant === "A" ? activeSpec.dimmedIndicesA : activeSpec.dimmedIndicesB;
    return list && list.length > 0 ? new Set(list) : undefined;
  }, [activeSpec, variant]);

  const activeStages = useMemo(() => {
    if (!activeSpec) return [];
    if (!dimmedSet) return activeSpec.steps;
    const filtered = activeSpec.steps.filter((s) => s.stepIndices.some((idx) => !dimmedSet.has(idx)));
    return filtered.length > 0 ? filtered : activeSpec.steps;
  }, [activeSpec, dimmedSet]);

  const firstActiveIndex = (stage: (typeof activeStages)[number]) =>
    stage.stepIndices.find((idx) => !dimmedSet?.has(idx)) ?? stage.stepIndices[0] ?? 0;

  // If the active step falls in a dimmed branch after switching variants, jump to the first active step.
  useEffect(() => {
    if (!activeSpec || !dimmedSet || activeStages.length === 0) return;
    if (dimmedSet.has(activeRealIndex)) {
      setActiveRealIndex(firstActiveIndex(activeStages[0]));
    }
  }, [variant, activeSpec, dimmedSet, activeStages]);

  // Resolve stage frame from the active real block index.
  const activeStageIndex = useMemo(() => {
    if (!activeSpec) return 0;
    const found = activeSpec.steps.findIndex((s) => s.stepIndices.includes(activeRealIndex));
    return found >= 0 ? found : 0;
  }, [activeSpec, activeRealIndex]);

  // Autoplay cycles only through active (non-dimmed) steps of the selected variant.
  useEffect(() => {
    if (!activeSpec || !playing || inspectingStepIndex !== null || activeStages.length === 0) return;
    const timer = window.setInterval(() => {
      setActiveRealIndex((prev) => {
        const curPos = activeStages.findIndex((s) => s.stepIndices.includes(prev));
        const nextStage = activeStages[(curPos + 1) % activeStages.length];
        return firstActiveIndex(nextStage);
      });
    }, 1800);
    return () => window.clearInterval(timer);
  }, [activeSpec, playing, inspectingStepIndex, activeStages, dimmedSet]);

  // Keyboard shortcuts
  useEffect(() => {
    if (!activeSpec) return;
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      if (target && (target.tagName === "INPUT" || target.tagName === "TEXTAREA" || target.tagName === "SELECT")) {
        return;
      }
      if (e.key === "Escape") {
        if (inspectingStepIndex !== null) {
          setInspectingStepIndex(null);
        } else {
          setSelectedId(null);
        }
      } else if (e.key === "ArrowDown" && inspectingStepIndex === null) {
        e.preventDefault();
        setPlaying(false);
        const maxIdx = previewDraft ? previewDraft.steps.length - 1 : 0;
        setActiveRealIndex((prev) => Math.min(maxIdx, prev + 1));
      } else if (e.key === "ArrowUp" && inspectingStepIndex === null) {
        e.preventDefault();
        setPlaying(false);
        setActiveRealIndex((prev) => Math.max(0, prev - 1));
      } else if (e.key === " " && inspectingStepIndex === null) {
        e.preventDefault();
        setPlaying((prev) => !prev);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [activeSpec, inspectingStepIndex, previewDraft]);

  const draftWithSelection = useMemo(() => {
    if (!previewDraft) return null;
    return { ...previewDraft, selectedIndex: activeRealIndex };
  }, [previewDraft, activeRealIndex]);

  const inspectingStep =
    draftWithSelection && inspectingStepIndex !== null
      ? draftWithSelection.steps[inspectingStepIndex] ?? null
      : null;

  if (!activeSpec) {
    return (
      <div class="ex-gallery-wrap">
        <div class="ex-gallery-head">
          <h2>{t("ex.title")}</h2>
          <span class="ex-gallery-sub">{t("ex.subtitle")}</span>
        </div>
        <div class="ex-gallery-grid">
          {exampleMacros.map((spec) => (
            <ExampleGalleryCard key={spec.id} spec={spec} onSelect={(id) => setSelectedId(id)} />
          ))}
        </div>
      </div>
    );
  }

  const activeStage = activeSpec.steps[activeStageIndex] ?? activeSpec.steps[0];
  const snapshot = variant === "A" ? activeStage.stateA : activeStage.stateB;
  const totalSteps = previewDraft?.steps.length ?? activeSpec.steps.length;

  return (
    <div class="ex-inspector">
      <div class="ex-inspector-bar">
        <div class="ex-inspector-left">
          <button
            type="button"
            class="btn btn--ghost ex-back-btn"
            onClick={() => setSelectedId(null)}
          >
            {t("ex.backAll")}
          </button>
          <span class="ex-inspector-title">{activeSpec.title}</span>
          <span class="ex-tag">{t("ex.readOnly")}</span>
          {activeSpec.directRun ? <span class="ex-tag ex-tag--ready">{t("ex.readyToRun")}</span> : null}
        </div>

        <div class="ex-inspector-actions">
          <div class="ex-step-controls" role="group" aria-label={t("ex.playbackAria")}>
            <button
              type="button"
              class="btn btn--ghost btn--sm"
              onClick={() => {
                setPlaying(false);
                setActiveRealIndex((prev) => Math.max(0, prev - 1));
              }}
              disabled={activeRealIndex <= 0}
              title={t("ex.prevStepTitle")}
            >
              ↑
            </button>
            <button
              type="button"
              class="btn btn--ghost btn--sm ex-play-btn"
              onClick={() => setPlaying((prev) => !prev)}
              title={t("ex.playPauseTitle")}
            >
              {playing ? t("ex.pause") : t("ex.play")}
            </button>
            <button
              type="button"
              class="btn btn--ghost btn--sm"
              onClick={() => {
                setPlaying(false);
                setActiveRealIndex((prev) => Math.min(totalSteps - 1, prev + 1));
              }}
              disabled={activeRealIndex >= totalSteps - 1}
              title={t("ex.nextStepTitle")}
            >
              ↓
            </button>
          </div>

          <button
            type="button"
            class="btn btn--primary"
            disabled={busy}
            onClick={() => onCopyExample(activeSpec.id)}
          >
            {t("ex.copyToMine")}
          </button>
        </div>
      </div>

      <div class="ex-inspector-grid ex-inspector-grid--real">
        <div class="ex-readonly-canvas-host">
          {loadError ? (
            <div class="alert-banner alert-banner--error" role="alert">
              <span>{loadError}</span>
            </div>
          ) : loadingDraft || !draftWithSelection ? (
            <div class="ex-loading-box">{t("ex.loadingBlocks")}</div>
          ) : (
            <BlockTreeCanvas
              draft={draftWithSelection}
              busy={false}
              readOnly
              dimmedStepIndices={dimmedSet}
              stepNotes={activeSpec.stepNotes}
              onSelectStep={(idx) => {
                setPlaying(false);
                setActiveRealIndex(idx);
              }}
              onEditStep={(idx) => {
                setPlaying(false);
                setActiveRealIndex(idx);
                setInspectingStepIndex(idx);
              }}
              onMoveStep={noop}
              onRemoveStep={noop}
              onStartPick={noop}
            />
          )}
        </div>

        <div class="ex-stage-panel">
          <div class="ex-stage-top">
            <span class="ex-stage-caption">
              {t("ex.stepCounter", { current: activeRealIndex + 1, total: totalSteps })}
            </span>
            <div class="ex-whatif" role="group" aria-label={t("ex.scenarioAria")}>
              <span class="ex-whatif-label">{t("ex.scenarioLabel")}</span>
              <button
                type="button"
                class={`ex-whatif-btn ${variant === "A" ? "is-active" : ""}`}
                onClick={() => setVariant("A")}
              >
                {activeSpec.whatIf.labelA}
              </button>
              <button
                type="button"
                class={`ex-whatif-btn ${variant === "B" ? "is-active" : ""}`}
                onClick={() => setVariant("B")}
              >
                {activeSpec.whatIf.labelB}
              </button>
            </div>
          </div>

          <ExampleStages template={activeSpec.template} snapshot={snapshot} />
        </div>
      </div>

      {draftWithSelection && inspectingStep ? (
        <BlockParamDrawer
          step={inspectingStep}
          draft={draftWithSelection}
          catalog={catalog}
          saving={false}
          errorMessage={null}
          readOnly
          onClose={() => setInspectingStepIndex(null)}
          onSave={noopAsync}
          onStartVisualPick={noop}
          onLocateStep={noop}
        />
      ) : null}
    </div>
  );
}
