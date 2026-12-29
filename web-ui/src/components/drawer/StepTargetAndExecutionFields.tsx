import type { Dispatch, StateUpdater } from "preact/hooks";
import type { DraftStepDto } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { HelpTip } from "../HelpTip";
import { TEXT_STEP_KINDS } from "./drawerHelpers";
import { VarTextInput } from "./VarTextInput";

interface StepTargetAndExecutionFieldsProps {
  step: DraftStepDto;
  activeKind: string;
  saving: boolean;
  textValue: string;
  setTextValue: Dispatch<StateUpdater<string>>;
  relaxedVisual: boolean;
  setRelaxedVisual: (v: boolean) => void;
  output: string;
  setOutput: (v: string) => void;
  repeat: number;
  setRepeat: (v: number) => void;
  skip: boolean;
  setSkip: (v: boolean) => void;
  onStartVisualPick: (stepIndex: number) => void;
  onLocateStep: (stepIndex: number) => void;
  onInsertTypeTextAfter?: (stepIndex: number) => void;
  onResetStepMethod?: (stepIndex: number) => void;
  loopKind?: "repeat" | "forEach";
  stopwatchAction?: string;
  varSources?: Record<string, string>;
}

export function StepTargetAndExecutionFields({
  step,
  activeKind,
  saving,
  textValue,
  setTextValue,
  relaxedVisual,
  setRelaxedVisual,
  output,
  setOutput,
  repeat,
  setRepeat,
  skip,
  setSkip,
  onStartVisualPick,
  onLocateStep,
  onInsertTypeTextAfter,
  onResetStepMethod,
  loopKind,
  stopwatchAction,
  varSources
}: StepTargetAndExecutionFieldsProps) {
  const { t } = useI18n();
  const hideOutputForRepeatLoop = step.kind === "LoopBegin" && loopKind === "repeat";
  const isSilentStopwatchAction =
    step.commandId === "stopwatch" && (stopwatchAction === "başlat" || stopwatchAction === "sıfırla");
  const effectiveOutputName = (output || step.output || "").trim();

  return (
    <>
      {TEXT_STEP_KINDS.has(activeKind) ? (
        <div class="form-field">
          <label class="form-label" for="drawer-step-text">
            {activeKind === "SendShortcut" ? t("drw.step.labelShortcut") : activeKind === "SetRangeValue" ? t("drw.step.labelRange") : t("drw.step.labelText")}
          </label>
          <VarTextInput
            id="drawer-step-text"
            value={textValue}
            onChange={(next) => setTextValue(next)}
            availableValues={activeKind !== "SendShortcut" ? step.availableValues : []}
            autoFocus
            placeholder={activeKind === "SendShortcut" ? t("drw.step.phShortcut") : t("drw.step.phText")}
            varSources={varSources}
          />
        </div>
      ) : null}

      {step.elementControlType === "Edit" && activeKind === "FocusElement" && onInsertTypeTextAfter ? (
        <div class="drawer-locate-box">
          <div class="drawer-locate-meta">
            {t("drw.step.focusNoteLead")}<strong>{t("drw.step.focusNoteStrong")}</strong>{t("drw.step.focusNoteTail")}
          </div>
          <button
            type="button"
            class="btn btn--primary"
            disabled={saving}
            onClick={() => onInsertTypeTextAfter(step.index)}
          >
            {t("drw.step.addTypeTextAfter")}
          </button>
        </div>
      ) : null}

      {step.isVisual ? (
        <div class="drawer-visual-box">
          <div class="drawer-row-with-help">
            <label class="drawer-check-row">
              <input
                type="checkbox"
                checked={relaxedVisual}
                onChange={(e) => setRelaxedVisual((e.target as HTMLInputElement).checked)}
              />
              <span>{t("drw.step.relaxedVisual")}</span>
            </label>
            <HelpTip
              title={t("drw.step.relaxedVisual")}
              onText={t("drw.step.relaxedOn")}
              offText={t("drw.step.relaxedOff")}
            />
          </div>
          <button
            type="button"
            class="btn"
            onClick={() => onStartVisualPick(step.index)}
          >
            {t("drw.step.recaptureAltGr")}
          </button>
        </div>
      ) : null}

      <hr class="drawer-divider" />

      {step.output && !hideOutputForRepeatLoop ? (
        isSilentStopwatchAction ? (
          <div class="param-field-hint">
            {t("drw.step.stopwatchSilent")}
          </div>
        ) : (
          <div class="form-field">
            <label class="form-label" for="drawer-output-name">{t("drw.step.outputVar")}</label>
            <input
              id="drawer-output-name"
              type="text"
              class="form-input"
              placeholder={t("drw.step.outputPh")}
              value={output}
              onInput={(e) => setOutput((e.target as HTMLInputElement).value)}
            />
            <div class="param-field-hint">
              {step.outputHint ? `${step.outputHint} ` : ""}
              {effectiveOutputName ? (
                <>{t("drw.step.useInLaterLead")}<code>{`{{${effectiveOutputName}}}`}</code>.</>
              ) : null}
              {step.extraOutputs && step.extraOutputs.length > 0 ? (
                <>{t("drw.step.extraVar")}{step.extraOutputs.map((ex) => <code key={ex}>{`{{${ex}}}`}</code>)}.</>
              ) : null}
            </div>
          </div>
        )
      ) : null}

      <details class="drawer-advanced-details" open={repeat > 1 || skip}>
        <summary class="drawer-advanced-summary">{t("drw.step.advanced")}</summary>
        <div class="drawer-advanced-body">
          {step.canRepeat ? (
            <div class="form-field">
              <label class="form-label" for="drawer-repeat">{t("drw.step.repeatCount")}</label>
              <input
                id="drawer-repeat"
                type="number"
                min={1}
                max={50}
                class="form-input"
                value={repeat}
                onInput={(e) => setRepeat(Math.max(1, Number((e.target as HTMLInputElement).value)))}
              />
            </div>
          ) : null}

          <label class="drawer-check-row">
            <input
              type="checkbox"
              checked={skip}
              onChange={(e) => setSkip((e.target as HTMLInputElement).checked)}
            />
            <span>{t("drw.step.skipStep")}</span>
          </label>
        </div>
      </details>

      {step.canCycleMethod ? (
        <div class="drawer-locate-box">
          <div class="drawer-locate-meta">
            {t("drw.step.execMethod")}
            {step.calibration === "Confirmed" && step.method && step.method !== "Auto" ? (
              <>
                <strong>{step.methodLabel}</strong>{t("drw.step.execPinned")}
              </>
            ) : (
              <span>{t("drw.step.execAuto")}</span>
            )}
          </div>
          {step.method && step.method !== "Auto" && onResetStepMethod ? (
            <button
              type="button"
              class="btn"
              disabled={saving}
              onClick={() => onResetStepMethod(step.index)}
            >
              {t("drw.step.resetAuto")}
            </button>
          ) : null}
        </div>
      ) : null}

      {step.canLocate ? (
        <div class="drawer-locate-box">
          <div class="drawer-locate-meta">
            {t("drw.step.targetElement")}<strong>{step.elementName}</strong> ({step.elementControlType})
          </div>
          <button
            type="button"
            class="btn"
            disabled={saving}
            onClick={() => onLocateStep(step.index)}
          >
            {t("drw.step.highlight")}
          </button>
        </div>
      ) : null}

      {step.supportReason ? (
        <p class="drawer-support-note">{step.supportReason}</p>
      ) : null}
    </>
  );
}
