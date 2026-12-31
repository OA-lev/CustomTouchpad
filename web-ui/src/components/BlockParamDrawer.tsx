import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import type {
  DraftStepDto,
  MacroCatalogDto,
  MacroDraftDto
} from "../bridge/types";
import { useI18n } from "../i18n";
import { ConditionParamFields } from "./drawer/ConditionParamFields";
import { SINGLE_LINE_BUILTINS, TEXT_STEP_KINDS, actionKindLabel } from "./drawer/drawerHelpers";
import { LoopAndTimeLimitFields } from "./drawer/LoopAndTimeLimitFields";
import { StepTargetAndExecutionFields } from "./drawer/StepTargetAndExecutionFields";
import { SystemCommandParamFields } from "./drawer/SystemCommandParamFields";

interface BlockParamDrawerProps {
  step: DraftStepDto | null;
  draft: MacroDraftDto | null;
  catalog: MacroCatalogDto | null;
  saving: boolean;
  errorMessage: string | null;
  onClose: () => void;
  onSave: (payload: Record<string, unknown>) => Promise<void>;
  onStartVisualPick: (stepIndex: number) => void;
  onLocateStep: (stepIndex: number) => void;
  onInsertTypeTextAfter?: (stepIndex: number) => void;
  onResetStepMethod?: (stepIndex: number) => void;
  onOpenImageTemplates?: (templateId: string) => void;
  readOnly?: boolean;
}

export function BlockParamDrawer({
  step,
  draft,
  catalog,
  saving,
  errorMessage,
  onClose,
  onSave,
  onStartVisualPick,
  onLocateStep,
  onInsertTypeTextAfter,
  onResetStepMethod,
  onOpenImageTemplates,
  readOnly = false
}: BlockParamDrawerProps) {
  const { lang, t } = useI18n();
  const [kind, setKind] = useState("");
  const [output, setOutput] = useState("");
  const [repeat, setRepeat] = useState(1);
  const [skip, setSkip] = useState(false);
  const [textValue, setTextValue] = useState("");
  const [delayExpr, setDelayExpr] = useState("1");
  const [timeLimitSeconds, setTimeLimitSeconds] = useState(30);
  const [relaxedVisual, setRelaxedVisual] = useState(false);

  const [condKind, setCondKind] = useState("empty");
  const [condValue, setCondValue] = useState("");
  const [condArg, setCondArg] = useState("");
  const [condIgnoreCase, setCondIgnoreCase] = useState(true);

  const [loopKind, setLoopKind] = useState<"repeat" | "forEach">("repeat");
  const [loopCount, setLoopCount] = useState(3);
  const [loopSource, setLoopSource] = useState<"lines" | "files">("files");
  const [loopValue, setLoopValue] = useState("");
  const [loopFolder, setLoopFolder] = useState("");
  const [loopPattern, setLoopPattern] = useState("*.pdf");

  const [commandArgs, setCommandArgs] = useState<Record<string, string>>({});
  const [pos, setPos] = useState<{ x: number; y: number } | null>(null);
  const windowRef = useRef<HTMLElement | null>(null);
  const wasOpenRef = useRef(false);
  const dragRef = useRef<{ startX: number; startY: number; origX: number; origY: number } | null>(null);

  useEffect(() => {
    if (!step) return;
    setKind(step.kind);
    setOutput(step.output || "");
    setRepeat(Math.max(1, step.repeat || 1));
    setSkip(step.skip);
    setTextValue(step.text || "");
    setDelayExpr(step.delayExpr ?? (step.delaySeconds != null ? String(step.delaySeconds) : "1"));
    setTimeLimitSeconds(step.timeLimitSeconds ?? 30);
    setRelaxedVisual(step.relaxedVisual);

    if (step.condition) {
      setCondKind(step.condition.kind || "empty");
      setCondValue(step.condition.value || step.availableValues[0] || "pano");
      setCondArg(step.condition.arg || "");
      setCondIgnoreCase(step.condition.ignoreCase !== false);
    }

    if (step.loop) {
      setLoopKind(step.loop.kind === "forEach" ? "forEach" : "repeat");
      setLoopCount(Math.max(1, Math.min(100, step.loop.count || 3)));
      setLoopSource(step.loop.source === "lines" ? "lines" : "files");
      const validLineFallback =
        step.availableValues.find((v) => v !== "sıra" && v !== "öğe" && !SINGLE_LINE_BUILTINS.has(v)) ?? "pano";
      const initialLoopVal =
        step.loop.value && !SINGLE_LINE_BUILTINS.has(step.loop.value)
          ? step.loop.value
          : validLineFallback;
      setLoopValue(initialLoopVal);
      setLoopFolder(step.loop.folder || "");
      setLoopPattern(step.loop.pattern || "*");
    }

    const nextArgs: Record<string, string> = {};
    if (step.commandArgs) {
      for (const [k, v] of Object.entries(step.commandArgs)) nextArgs[k] = v;
    }
    setCommandArgs(nextArgs);
  }, [step]);

  useEffect(() => {
    if (!step) {
      wasOpenRef.current = false;
      setPos(null);
      return;
    }
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const cardW = Math.min(410, Math.max(280, vw - 32));
    const clamp = (x: number, y: number) => ({
      x: Math.max(16, Math.min(Math.max(16, vw - cardW - 16), Math.round(x))),
      y: Math.max(16, Math.min(Math.max(16, vh - 260), Math.round(y)))
    });

    if (!wasOpenRef.current) {
      wasOpenRef.current = true;
      const stepEl = document.querySelector(`[data-step-index="${step.index}"]`) as HTMLElement | null;
      if (stepEl) {
        const rect = stepEl.getBoundingClientRect();
        const fitsRight = rect.right + 14 + cardW <= vw - 16;
        const preferredX = fitsRight ? rect.right + 14 : rect.left - cardW - 14;
        const fallbackX = preferredX < 16 ? (vw - cardW) / 2 : preferredX;
        setPos(clamp(fallbackX, rect.top - 12));
      } else {
        setPos(clamp(vw - cardW - 28, 72));
      }
    } else {
      setPos((prev) => (prev ? clamp(prev.x, prev.y) : clamp(vw - cardW - 28, 72)));
    }
  }, [step]);

  useEffect(() => {
    if (!step) return;
    const onResize = () => {
      const vw = window.innerWidth;
      const vh = window.innerHeight;
      const cardW = windowRef.current?.offsetWidth ?? Math.min(410, vw - 32);
      setPos((prev) =>
        prev
          ? {
              x: Math.max(16, Math.min(Math.max(16, vw - cardW - 16), prev.x)),
              y: Math.max(16, Math.min(Math.max(16, vh - 200), prev.y))
            }
          : prev
      );
    };
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, [step]);

  useEffect(() => {
    if (!step) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !e.defaultPrevented) onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [step, onClose]);

  function handleHeadPointerDown(e: PointerEvent) {
    if (e.button !== 0) return;
    const target = e.target as HTMLElement | null;
    if (target?.closest("button, input, select, textarea, a")) return;
    const el = windowRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    dragRef.current = {
      startX: e.clientX,
      startY: e.clientY,
      origX: rect.left,
      origY: rect.top
    };
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
  }

  function handleHeadPointerMove(e: PointerEvent) {
    const drag = dragRef.current;
    if (!drag) return;
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const cardW = windowRef.current?.offsetWidth ?? Math.min(410, vw - 32);
    const cardH = Math.min(windowRef.current?.offsetHeight ?? 360, vh - 32);
    const nextX = Math.max(12, Math.min(Math.max(12, vw - cardW - 12), drag.origX + (e.clientX - drag.startX)));
    const nextY = Math.max(12, Math.min(Math.max(12, vh - cardH - 12), drag.origY + (e.clientY - drag.startY)));
    setPos({ x: Math.round(nextX), y: Math.round(nextY) });
  }

  function handleHeadPointerUp(e: PointerEvent) {
    if (!dragRef.current) return;
    dragRef.current = null;
    try {
      (e.currentTarget as HTMLElement).releasePointerCapture(e.pointerId);
    } catch {
      // Pointer capture may already be released.
    }
  }

  const varSourceMap = useMemo(() => {
    const map: Record<string, string> = {};
    for (const s of draft?.steps ?? []) {
      const label = t("blk.drawer.stepSource", { num: s.index + 1, title: s.title });
      if (s.output) map[s.output] = label;
      if (s.extraOutputs) {
        for (const ex of s.extraOutputs) {
          if (ex && !map[ex]) map[ex] = label;
        }
      }
      if ((s.commandId === "var.set" || s.commandId === "var.add") && s.commandArgs?.["name"]) {
        map[s.commandArgs["name"]] = label;
      }
    }
    return map;
  }, [draft?.steps, t]);

  if (!step || !draft) return null;

  const activeKind = kind || step.kind;
  const displayTitle = step.kind === "LoopBegin"
    ? loopKind === "repeat"
      ? t("blk.drawer.loopRepeatTitle")
      : loopSource === "lines"
        ? t("blk.drawer.loopLinesTitle")
        : t("blk.drawer.loopFilesTitle")
    : step.title;
  const displayDescription = step.kind === "LoopBegin"
    ? loopKind === "repeat"
      ? t("blk.drawer.loopRepeatDesc")
      : loopSource === "lines"
        ? t("blk.drawer.loopLinesDesc")
        : t("blk.drawer.loopFilesDesc")
    : (step.description ?? "");
  const stopwatchAction = step.commandId === "stopwatch" ? (commandArgs["action"] || "başlat") : undefined;

  function handleSubmit(e: Event) {
    e.preventDefault();
    if (!step || readOnly) return;
    const payload: Record<string, unknown> = {
      op: "updateStep",
      index: step.index,
      skip
    };

    if (step.output && output.trim() !== step.output) {
      payload.output = output.trim();
    }

    if (step.availableKinds.length > 1 && kind && kind !== step.kind) {
      payload.kind = kind;
    }
    if (step.canRepeat) {
      payload.repeat = repeat;
    }

    if (activeKind === "IfBegin") {
      payload.condition = {
        kind: condKind,
        value: condValue,
        arg: condArg,
        ignoreCase: condIgnoreCase
      };
    } else if (activeKind === "LoopBegin") {
      payload.loop = {
        kind: loopKind,
        count: loopCount,
        source: loopSource,
        value: loopValue,
        folder: loopFolder,
        pattern: loopPattern
      };
    } else if (activeKind === "TimeLimitBegin") {
      payload.timeLimitSeconds = timeLimitSeconds;
    } else if (activeKind === "Delay") {
      payload.delayExpr = delayExpr.trim();
    } else if (activeKind === "SystemCommand" && step.commandParams.length > 0) {
      payload.commandArgs = commandArgs;
    } else if (step.isVisual) {
      payload.relaxedVisual = relaxedVisual;
    } else if (TEXT_STEP_KINDS.has(activeKind)) {
      payload.text = textValue;
    }

    void onSave(payload);
  }

  return (
    <aside
      ref={windowRef}
      class="param-floating-window"
      role="dialog"
      aria-modal="false"
      aria-label={t("blk.drawer.aria", { num: step.index + 1 })}
      style={pos ? { left: `${pos.x}px`, top: `${pos.y}px` } : { right: "24px", top: "72px" }}
      onClick={(e) => e.stopPropagation()}
    >
      <div
        class="param-drawer-head param-floating-head"
        onPointerDown={handleHeadPointerDown}
        onPointerMove={handleHeadPointerMove}
        onPointerUp={handleHeadPointerUp}
        onPointerCancel={handleHeadPointerUp}
      >
        <div class="param-floating-title-row">
          <span class="param-drag-grip" aria-hidden="true" title={t("blk.drawer.dragTitle")}>⋮⋮</span>
          <div>
            <div class="param-drawer-sub">
              {readOnly
                ? t("blk.drawer.subReadOnly", { num: step.index + 1, kind: step.kindLabel })
                : t("blk.drawer.subEdit", { num: step.index + 1, kind: step.kindLabel })}
            </div>
            <h3 class="param-drawer-title">{displayTitle}</h3>
          </div>
        </div>
        <button type="button" class="btn btn--ghost" onClick={onClose} aria-label={t("blk.drawer.closeAria")}>
          {t("common.close")}
        </button>
      </div>

      <form class="param-drawer-body" onSubmit={handleSubmit}>
          {errorMessage ? (
            <div class="alert-banner alert-banner--error" role="alert">
              <span>{errorMessage}</span>
            </div>
          ) : null}

          {displayDescription ? (
            <p class="param-drawer-desc">{displayDescription}</p>
          ) : null}

          <fieldset class={readOnly ? "param-readonly-fieldset" : "param-edit-fieldset"} disabled={readOnly}>
            {step.availableKinds.length > 1 ? (
              <div class="form-field">
                <label class="form-label" for="drawer-step-kind">{t("blk.drawer.actionType")}</label>
                <select
                  id="drawer-step-kind"
                  class="form-select"
                  value={kind}
                  onChange={(e) => setKind((e.target as HTMLSelectElement).value)}
                >
                  {step.availableKinds.map((k) => (
                    <option key={k} value={k}>{actionKindLabel(k, lang)}</option>
                  ))}
                </select>
              </div>
            ) : null}

            {step.kind === "IfBegin" ? (
              <ConditionParamFields
                step={step}
                catalog={catalog}
                condKind={condKind}
                setCondKind={setCondKind}
                condValue={condValue}
                setCondValue={setCondValue}
                condArg={condArg}
                setCondArg={setCondArg}
                condIgnoreCase={condIgnoreCase}
                setCondIgnoreCase={setCondIgnoreCase}
                onOpenImageTemplates={onOpenImageTemplates}
                varSources={varSourceMap}
              />
            ) : null}

            <LoopAndTimeLimitFields
              step={step}
              loopKind={loopKind}
              setLoopKind={setLoopKind}
              loopCount={loopCount}
              setLoopCount={setLoopCount}
              loopSource={loopSource}
              setLoopSource={setLoopSource}
              loopValue={loopValue}
              setLoopValue={setLoopValue}
              loopFolder={loopFolder}
              setLoopFolder={setLoopFolder}
              loopPattern={loopPattern}
              setLoopPattern={setLoopPattern}
              timeLimitSeconds={timeLimitSeconds}
              setTimeLimitSeconds={setTimeLimitSeconds}
              delayExpr={delayExpr}
              setDelayExpr={setDelayExpr}
              varSources={varSourceMap}
            />

            {step.kind === "SystemCommand" && step.commandParams.length > 0 ? (
              <SystemCommandParamFields
                step={step}
                draft={draft}
                catalog={catalog}
                commandArgs={commandArgs}
                setCommandArgs={setCommandArgs}
                onOpenImageTemplates={onOpenImageTemplates}
                varSources={varSourceMap}
              />
            ) : null}

            <StepTargetAndExecutionFields
              step={step}
              activeKind={activeKind}
              saving={saving}
              textValue={textValue}
              setTextValue={setTextValue}
              relaxedVisual={relaxedVisual}
              setRelaxedVisual={setRelaxedVisual}
              output={output}
              setOutput={setOutput}
              repeat={repeat}
              setRepeat={setRepeat}
              skip={skip}
              setSkip={setSkip}
              onStartVisualPick={onStartVisualPick}
              onLocateStep={onLocateStep}
              onInsertTypeTextAfter={onInsertTypeTextAfter}
              onResetStepMethod={onResetStepMethod}
              loopKind={loopKind}
              stopwatchAction={stopwatchAction}
              varSources={varSourceMap}
            />
          </fieldset>

          <div class="param-drawer-foot">
            {readOnly ? (
              <>
                <span class="param-readonly-hint">{t("blk.drawer.readOnlyHint")}</span>
                <button type="button" class="btn btn--primary" onClick={onClose}>
                  {t("common.close")}
                </button>
              </>
            ) : (
              <>
                <button type="button" class="btn" onClick={onClose}>
                  {t("common.cancel")}
                </button>
                <button type="submit" class="btn btn--primary" disabled={saving}>
                  {saving ? t("blk.drawer.applying") : t("blk.drawer.applyChanges")}
                </button>
              </>
            )}
          </div>
      </form>
    </aside>
  );
}
