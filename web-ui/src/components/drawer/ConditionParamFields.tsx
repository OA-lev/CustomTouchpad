import type { Dispatch, StateUpdater } from "preact/hooks";
import type { DraftStepDto, MacroCatalogDto } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { CompactImageTemplatePicker } from "./CompactImageTemplatePicker";
import { VarTextInput } from "./VarTextInput";
import {
  BUILTIN_VALUES,
  NON_NUMERIC_BUILTINS,
  SIMPLE_NUMBER_RE,
  builtinValueLabel,
  orderedChipValues
} from "./drawerHelpers";

interface ConditionParamFieldsProps {
  step: DraftStepDto;
  catalog: MacroCatalogDto | null;
  condKind: string;
  setCondKind: (v: string) => void;
  condValue: string;
  setCondValue: (v: string) => void;
  condArg: string;
  setCondArg: Dispatch<StateUpdater<string>>;
  condIgnoreCase: boolean;
  setCondIgnoreCase: (v: boolean) => void;
  onOpenImageTemplates?: (templateId: string) => void;
  varSources?: Record<string, string>;
}

export function ConditionParamFields({
  step,
  catalog,
  condKind,
  setCondKind,
  condValue,
  setCondValue,
  condArg,
  setCondArg,
  condIgnoreCase,
  setCondIgnoreCase,
  onOpenImageTemplates,
  varSources
}: ConditionParamFieldsProps) {
  const { t, lang } = useI18n();
  const selectedConditionMeta = catalog?.conditionKinds.find((c) => c.kind === condKind);
  const isNumericCond = condKind === "greater" || condKind === "less";
  const nonNumericValueSelected = isNumericCond && NON_NUMERIC_BUILTINS.has(condValue);
  const trimmedArg = condArg.trim();
  const nonNumericArgEntered =
    isNumericCond &&
    trimmedArg.length > 0 &&
    !trimmedArg.includes("{{") &&
    !SIMPLE_NUMBER_RE.test(trimmedArg);
  const argLabel = isNumericCond
    ? t("drw.cond.argNum")
    : condKind === "foregroundApp"
      ? t("drw.cond.argApp")
      : condKind === "fileExists"
        ? t("drw.cond.argPath")
        : t("drw.cond.argText");
  const argPlaceholder = isNumericCond
    ? t("drw.cond.phNum")
    : condKind === "foregroundApp"
      ? t("drw.cond.phApp")
      : condKind === "fileExists"
        ? t("drw.cond.phPath")
        : t("drw.cond.phText");
  const chipValues = orderedChipValues(step.availableValues).filter(
    (v) => !(isNumericCond && NON_NUMERIC_BUILTINS.has(v))
  );

  return (
    <>
      <div class="form-field">
        <label class="form-label" for="drawer-cond-kind">{t("drw.cond.type")}</label>
        <select
          id="drawer-cond-kind"
          class="form-select"
          value={condKind}
          onChange={(e) => {
            const nextKind = (e.target as HTMLSelectElement).value;
            setCondKind(nextKind);
            if ((nextKind === "greater" || nextKind === "less") && NON_NUMERIC_BUILTINS.has(condValue)) {
              const userCandidate = step.availableValues.find((v) => !BUILTIN_VALUES.has(v));
              const fallback =
                userCandidate ??
                (step.availableValues.includes("pil") ? "pil" : step.availableValues.includes("pano") ? "pano" : condValue);
              setCondValue(fallback);
            }
          }}
        >
          {(catalog?.conditionKinds ?? []).map((ck) => (
            <option key={ck.kind} value={ck.kind}>{ck.title}</option>
          ))}
        </select>
      </div>
      {selectedConditionMeta?.usesValue !== false ? (
        <div class="form-field">
          <label class="form-label" for="drawer-cond-val">{t("drw.cond.value")}</label>
          <select
            id="drawer-cond-val"
            class="form-select"
            value={condValue}
            onChange={(e) => setCondValue((e.target as HTMLSelectElement).value)}
          >
            {step.availableValues.map((v) => {
              const blocked = isNumericCond && NON_NUMERIC_BUILTINS.has(v);
              const label = BUILTIN_VALUES.has(v) ? builtinValueLabel(v, lang) : v;
              return (
                <option key={v} value={v} disabled={blocked}>
                  {blocked ? t("drw.cond.notNumber", { val: label }) : label}
                </option>
              );
            })}
          </select>
        </div>
      ) : null}
      {nonNumericValueSelected ? (
        <div class="alert-banner alert-banner--warn" role="alert">
          <span>
            {t("drw.cond.nonNumWarn", { val: BUILTIN_VALUES.has(condValue) ? builtinValueLabel(condValue, lang) : condValue })}
          </span>
        </div>
      ) : null}
      {selectedConditionMeta?.usesArg !== false ? (
        condKind === "imageVisible" ? (
          <div class="form-field">
            <label class="form-label">{t("drw.cond.imageTarget")}</label>
            <CompactImageTemplatePicker
              templateId={condArg}
              onSelectTemplate={setCondArg}
              onOpenImageTemplates={onOpenImageTemplates}
            />
          </div>
        ) : (
          <div class="form-field">
            <label class="form-label" for="drawer-cond-arg">{argLabel}</label>
            <VarTextInput
              id="drawer-cond-arg"
              value={condArg}
              onChange={(next) => setCondArg(next)}
              availableValues={chipValues}
              placeholder={argPlaceholder}
              varSources={varSources}
            />
            {nonNumericArgEntered ? (
              <div class="alert-banner alert-banner--warn" role="alert">
                <span>{t("drw.cond.argNonNumWarn")}</span>
              </div>
            ) : null}
          </div>
        )
      ) : null}
      {(condKind === "contains" || condKind === "equals") ? (
        <label class="drawer-check-row">
          <input
            type="checkbox"
            checked={condIgnoreCase}
            onChange={(e) => setCondIgnoreCase((e.target as HTMLInputElement).checked)}
          />
          <span>{t("drw.cond.ignoreCase")}</span>
        </label>
      ) : null}
    </>
  );
}
