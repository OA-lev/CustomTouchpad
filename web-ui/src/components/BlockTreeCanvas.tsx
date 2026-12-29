import { useEffect, useMemo, useRef } from "preact/hooks";
import type { DraftStepDto, MacroDragItem, MacroDraftDto } from "../bridge/types";
import { paintMacroCanvasAmbient } from "../utils/ebruSurface";
import { useI18n } from "../i18n";
import { BUILTIN_VALUES, splitVarTokens } from "./drawer/drawerHelpers";

function renderInlineVars(text: string) {
  if (!text || !text.includes("{{")) return text;
  const parts = splitVarTokens(text);
  return parts.map((part, idx) =>
    part.kind === "var" ? (
      <span
        key={`iv-${idx}`}
        class={`var-inline-pill ${BUILTIN_VALUES.has(part.value) ? "var-inline-pill--sys" : ""}`}
      >
        {part.value}
      </span>
    ) : (
      part.value
    )
  );
}

interface BlockTreeCanvasProps {
  draft: MacroDraftDto;
  busy: boolean;
  dragItem?: MacroDragItem | null;
  dropIndex?: number | null;
  onSelectStep: (index: number) => void;
  onEditStep: (index: number) => void;
  onMoveStep: (index: number, direction: "up" | "down") => void;
  onRemoveStep: (index: number) => void;
  onStartPick: (mode: "element" | "visual" | "newWindow") => void;
  onApplyStep?: (index: number) => void;
  onTryNextStepMethod?: (index: number) => void;
  onConfirmStepMethod?: (index: number, method: string) => void;
  onPointerDragStartStep?: (index: number, e: PointerEvent) => void;
  onAddVariable?: () => void;
  readOnly?: boolean;
  dimmedStepIndices?: ReadonlySet<number>;
  stepNotes?: Record<number, string>;
}

export function BlockTreeCanvas({
  draft,
  busy,
  dragItem = null,
  dropIndex = null,
  onSelectStep,
  onEditStep,
  onMoveStep,
  onRemoveStep,
  onStartPick,
  onApplyStep,
  onTryNextStepMethod,
  onConfirmStepMethod,
  onPointerDragStartStep,
  onAddVariable,
  readOnly = false,
  dimmedStepIndices,
  stepNotes
}: BlockTreeCanvasProps) {
  const { t } = useI18n();
  const riverRef = useRef<HTMLCanvasElement | null>(null);
  const flowSignature = useMemo(() => {
    const stepSummary = draft.steps
      .map((s) => `${s.kind}:${s.depth}:${s.accentHex ?? ""}`)
      .join("|");
    return `${draft.id ?? ""}:${draft.name ?? ""}:${draft.steps.length}:${stepSummary}`;
  }, [draft.id, draft.name, draft.steps]);

  useEffect(() => {
    const canvas = riverRef.current;
    if (!canvas) return;
    const draw = () => {
      const theme = document.documentElement.dataset.theme === "light" ? "light" : "dark";
      paintMacroCanvasAmbient(canvas, theme, flowSignature);
    };
    draw();
    const ro = new ResizeObserver(draw);
    ro.observe(canvas);
    const mo = new MutationObserver(draw);
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    return () => {
      ro.disconnect();
      mo.disconnect();
    };
  }, [flowSignature]);

  if (draft.steps.length === 0) {
    const emptyActive = dragItem !== null && dropIndex !== null;
    return (
      <section
        class={emptyActive ? "macro-canvas surface-panel macro-canvas-empty macro-canvas-drop-active" : "macro-canvas surface-panel macro-canvas-empty"}
        aria-label={t("blk.tree.aria")}
      >
        <div class="macro-empty-box">
          <h3 class="macro-empty-title">{emptyActive ? t("blk.tree.dropHere") : t("blk.tree.emptyTitle")}</h3>
          <p class="macro-empty-desc">
            {t("blk.tree.emptyDescLead")}<strong>Ctrl + click</strong>{t("blk.tree.emptyDescTail")}
          </p>
          <div class="macro-empty-actions">
            <button
              type="button"
              class="btn btn--primary"
              disabled={busy}
              onClick={() => onStartPick("element")}
            >
              {t("blk.tree.pickElement")}
            </button>
            <button
              type="button"
              class="btn"
              disabled={busy}
              onClick={() => onStartPick("visual")}
            >
              {t("blk.tree.pickPoint")}
            </button>
          </div>
        </div>
      </section>
    );
  }

  function showParamBadge(step: DraftStepDto): boolean {
    if (!step.hasParameters) return false;
    return Boolean(step.parameterText && step.parameterText !== "enter value");
  }

  return (
    <section
      class="macro-canvas surface-panel ebru-river-host"
      aria-label={t("blk.tree.aria")}
    >
      <canvas ref={riverRef} class="ebru-river-canvas" aria-hidden="true" />
      <div class="macro-vars-bar" aria-label={t("blk.tree.varsAria")}>
        <span class="macro-vars-label">{t("blk.tree.varsLabel")}</span>
        <div class="macro-vars-list">
          {(draft.definedVariables && draft.definedVariables.length > 0) ? (
            draft.definedVariables.map((v) => (
              <span key={v} class="macro-var-pill">{v}</span>
            ))
          ) : (
            <span class="macro-vars-empty">{t("blk.tree.noVars")}</span>
          )}
        </div>
        {(!readOnly && onAddVariable) ? (
          <button
            type="button"
            class="btn btn--secondary macro-var-add-btn"
            disabled={busy}
            onClick={onAddVariable}
          >
            {t("blk.tree.addVar")}
          </button>
        ) : null}
      </div>
      {draft.flowError ? (
        <div class="macro-flow-error" role="alert">
          {t("blk.tree.flowWarning", { msg: draft.flowError })}
        </div>
      ) : null}

      <div class="macro-step-list" role="listbox" aria-label={t("blk.tree.listAria")}>
        {draft.steps.map((step) => {
          const isSelected = draft.selectedIndex === step.index;
          const canDrag = !busy && !readOnly && step.canDelete;
          const isDimmed = Boolean(dimmedStepIndices?.has(step.index));
          const isDragging = dragItem?.kind === "step" && dragItem.index === step.index;
          const dropBefore = dropIndex === step.index;
          const dropAfter = dropIndex === draft.steps.length && step.index === draft.steps.length - 1;
          const rowClasses = [
            "macro-step-row",
            isSelected ? "macro-step-selected" : "",
            isDimmed ? "macro-step-dimmed" : "",
            step.skip ? "macro-step-skipped" : "",
            step.isMarker ? "macro-step-marker" : "",
            !step.ready ? "macro-step-incomplete" : "",
            isDragging ? "macro-step-dragging" : "",
            dropBefore ? "macro-drop-before" : "",
            dropAfter ? "macro-drop-after" : ""
          ]
            .filter(Boolean)
            .join(" ");

          return (
            <div
              key={`${step.index}-${step.kind}`}
              data-step-index={step.index}
              class={rowClasses}
              role="option"
              aria-selected={isSelected}
              tabIndex={0}
              style={{ "--step-depth": String(step.depth), "--step-accent": step.accentHex }}
              onClick={() => onSelectStep(step.index)}
              onDblClick={() => onEditStep(step.index)}
              onPointerDown={(e) => {
                if (!canDrag || e.button !== 0) return;
                const targetEl = e.target as HTMLElement | null;
                if (targetEl?.closest("button, input, select, a")) return;
                onPointerDragStartStep?.(step.index, e);
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter") {
                  e.preventDefault();
                  onEditStep(step.index);
                }
              }}
            >
              {step.depth > 0 ? (
                <div class="macro-step-rails" aria-hidden="true">
                  {Array.from({ length: step.depth }).map((_, railIdx) => (
                    <span key={railIdx} class="macro-step-rail" style={{ left: `${16 + railIdx * 20}px` }} />
                  ))}
                </div>
              ) : null}

              <span class={!readOnly && step.canDelete ? "macro-step-grip" : "macro-step-grip macro-step-grip-empty"} aria-hidden="true">
                {!readOnly && step.canDelete ? "⋮⋮" : ""}
              </span>
              <span class="macro-step-num">{step.index + 1}</span>
              <span class="macro-step-icon" aria-hidden="true">{step.icon}</span>

              <div class="macro-step-main">
                <div class="macro-step-head">
                  <span class="macro-step-title">{renderInlineVars(step.title)}</span>
                  {showParamBadge(step) ? <span class="macro-step-param">{renderInlineVars(step.parameterText)}</span> : null}
                  {step.output ? <span class="macro-step-output">→ {step.output}</span> : null}
                  {step.repeat > 1 ? <span class="macro-step-badge">{step.repeat}×</span> : null}
                  {step.skip ? <span class="macro-step-badge macro-step-badge-muted">{t("blk.tree.skipped")}</span> : null}
                  {step.calibration === "Confirmed" && step.method && step.method !== "Auto" ? (
                    <span class="macro-step-badge macro-step-badge-ok" title={t("blk.tree.pinnedTitle")}>
                      ✓ {step.methodLabel}
                    </span>
                  ) : null}
                  {!step.ready ? <span class="macro-step-badge macro-step-badge-warn">{t("blk.tree.incomplete")}</span> : null}
                  {(() => {
                    const stepWarnings = (draft.warnings ?? []).filter((w) => w.stepIndex === step.index);
                    if (stepWarnings.length === 0) return null;
                    const hasWarn = stepWarnings.some((w) => w.severity === "warn");
                    return (
                      <span
                        class={`block-step-warn-badge ${hasWarn ? "block-step-warn-badge--warn" : "block-step-warn-badge--info"}`}
                        title={stepWarnings.map((w) => w.message).join("\n")}
                      >
                        {hasWarn ? "⚠" : "ℹ"}
                        {stepWarnings.length > 1 ? ` ${stepWarnings.length}` : ""}
                      </span>
                    );
                  })()}
                </div>
                {isSelected && stepNotes?.[step.index] ? (
                  <div class="ex-step-note">{stepNotes[step.index]}</div>
                ) : null}
                {!readOnly && !step.ready && step.supportReason ? (
                  <div class="macro-step-reason">{step.supportReason}</div>
                ) : null}
                {!readOnly && step.trial ? (
                  <div
                    class={`macro-step-trial-bar ${step.trial.ok ? "is-ok" : "is-warn"}`}
                    onClick={(e) => e.stopPropagation()}
                  >
                    <span class="macro-step-trial-msg">
                      {step.trial.message}
                      {step.trial.candidateCount > 1
                        ? ` (${step.trial.triedCount}/${step.trial.candidateCount})`
                        : ""}
                    </span>
                    <div class="macro-step-trial-actions">
                      {step.trial.canConfirm && onConfirmStepMethod ? (
                        <button
                          type="button"
                          class="macro-step-trial-btn macro-step-trial-confirm"
                          disabled={busy}
                          onClick={() => onConfirmStepMethod(step.index, step.trial!.usedMethod)}
                        >
                          {t("blk.tree.workedPin")}
                        </button>
                      ) : null}
                      {step.trial.canTryNext && onTryNextStepMethod ? (
                        <button
                          type="button"
                          class="macro-step-trial-btn"
                          disabled={busy || Boolean(step.isApplying)}
                          onClick={() => onTryNextStepMethod(step.index)}
                        >
                          {t("blk.tree.tryNext")}
                        </button>
                      ) : null}
                    </div>
                  </div>
                ) : null}
              </div>

              <div class="macro-step-actions" onClick={(e) => e.stopPropagation()}>
                {readOnly ? (
                  (!step.isMarker || step.groupRole === "begin") ? (
                    <button
                      type="button"
                      class="macro-act-btn macro-act-readonly-btn"
                      title={t("blk.tree.inspectTitle")}
                      aria-label={t("blk.tree.inspectAria", { num: step.index + 1 })}
                      onClick={() => onEditStep(step.index)}
                    >
                      {t("blk.tree.inspectBtn")}
                    </button>
                  ) : null
                ) : (
                  <>
                    {step.canApply && onApplyStep ? (
                      <button
                        type="button"
                        class="macro-act-btn macro-act-icon"
                        title={t("blk.tree.runStepTitle")}
                        aria-label={t("blk.tree.runStepAria", { num: step.index + 1 })}
                        disabled={busy || Boolean(step.isApplying)}
                        onClick={() => onApplyStep(step.index)}
                      >
                        {step.isApplying ? "…" : "▶"}
                      </button>
                    ) : null}
                    {!step.isMarker || step.groupRole === "begin" ? (
                      <button
                        type="button"
                        class="macro-act-btn macro-act-icon"
                        title={t("blk.tree.editStepTitle")}
                        aria-label={t("blk.tree.editStepAria", { num: step.index + 1 })}
                        disabled={busy}
                        onClick={() => onEditStep(step.index)}
                      >
                        ✎
                      </button>
                    ) : null}
                    <button
                      type="button"
                      class="macro-act-btn macro-act-icon"
                      title={t("blk.tree.moveUpTitle")}
                      aria-label={t("blk.tree.moveUpAria", { num: step.index + 1 })}
                      disabled={busy || step.index === 0}
                      onClick={() => onMoveStep(step.index, "up")}
                    >
                      ↑
                    </button>
                    <button
                      type="button"
                      class="macro-act-btn macro-act-icon"
                      title={t("blk.tree.moveDownTitle")}
                      aria-label={t("blk.tree.moveDownAria", { num: step.index + 1 })}
                      disabled={busy || step.index >= draft.steps.length - 1}
                      onClick={() => onMoveStep(step.index, "down")}
                    >
                      ↓
                    </button>
                    <button
                      type="button"
                      class="macro-act-btn macro-act-icon macro-act-danger"
                      title={t("blk.tree.deleteStepTitle")}
                      aria-label={t("blk.tree.deleteStepAria", { num: step.index + 1 })}
                      disabled={busy || !step.canDelete}
                      onClick={() => onRemoveStep(step.index)}
                    >
                      ×
                    </button>
                  </>
                )}
              </div>
            </div>
          );
        })}
      </div>

      {!readOnly ? (
        <div class="macro-canvas-add-strip">
          <button
            type="button"
            class="macro-canvas-add-btn"
            disabled={busy}
            onClick={() => onStartPick("element")}
          >
            {t("blk.tree.addStep")}
          </button>
        </div>
      ) : null}
    </section>
  );
}
