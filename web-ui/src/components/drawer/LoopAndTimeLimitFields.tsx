import type { Dispatch, StateUpdater } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { DraftStepDto } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { BUILTIN_VALUES, SINGLE_LINE_BUILTINS } from "./drawerHelpers";
import { VarTextInput } from "./VarTextInput";

interface LoopAndTimeLimitFieldsProps {
  step: DraftStepDto;
  loopKind: "repeat" | "forEach";
  setLoopKind: (v: "repeat" | "forEach") => void;
  loopCount: number;
  setLoopCount: (v: number) => void;
  loopSource: "lines" | "files";
  setLoopSource: (v: "lines" | "files") => void;
  loopValue: string;
  setLoopValue: (v: string) => void;
  loopFolder: string;
  setLoopFolder: Dispatch<StateUpdater<string>>;
  loopPattern: string;
  setLoopPattern: (v: string) => void;
  timeLimitSeconds: number;
  setTimeLimitSeconds: (v: number) => void;
  delayExpr: string;
  setDelayExpr: Dispatch<StateUpdater<string>>;
  varSources?: Record<string, string>;
}

export function LoopAndTimeLimitFields({
  step,
  loopKind,
  setLoopKind,
  loopCount,
  setLoopCount,
  loopSource,
  setLoopSource,
  loopValue,
  setLoopValue,
  loopFolder,
  setLoopFolder,
  loopPattern,
  setLoopPattern,
  timeLimitSeconds,
  setTimeLimitSeconds,
  delayExpr,
  setDelayExpr,
  varSources
}: LoopAndTimeLimitFieldsProps) {
  const { t } = useI18n();
  const lineSourceCandidates = step.kind === "LoopBegin"
    ? (() => {
        const user: string[] = [];
        const fallback: string[] = [];
        for (const v of step.availableValues) {
          if (v === "sıra" || v === "öğe" || SINGLE_LINE_BUILTINS.has(v)) continue;
          if (BUILTIN_VALUES.has(v)) fallback.push(v);
          else user.push(v);
        }
        return [...user, ...fallback];
      })()
    : [];
  const hasUserLineSource = lineSourceCandidates.some((v) => !BUILTIN_VALUES.has(v));

  return (
    <>
      {step.kind === "LoopBegin" ? (
        <>
          <div class="form-field">
            <label class="form-label" for="drawer-loop-mode">{t("drw.loop.type")}</label>
            <select
              id="drawer-loop-mode"
              class="form-select"
              value={loopKind === "repeat" ? "repeat" : loopSource}
              onChange={(e) => {
                const v = (e.target as HTMLSelectElement).value;
                if (v === "repeat") setLoopKind("repeat");
                else {
                  setLoopKind("forEach");
                  setLoopSource(v === "lines" ? "lines" : "files");
                }
              }}
            >
              <option value="repeat">{t("drw.loop.optRepeat")}</option>
              <option value="lines">{t("drw.loop.optLines")}</option>
              <option value="files">{t("drw.loop.optFiles")}</option>
            </select>
          </div>

          {loopKind === "repeat" ? (
            <div class="form-field">
              <label class="form-label" for="drawer-loop-count">{t("drw.loop.countLabel")}</label>
              <input
                id="drawer-loop-count"
                type="number"
                min={1}
                max={100}
                class="form-input"
                value={loopCount}
                onInput={(e) => setLoopCount(Number((e.target as HTMLInputElement).value))}
              />
            </div>
          ) : loopSource === "lines" ? (
            <div class="form-field">
              <label class="form-label" for="drawer-loop-val">{t("drw.loop.textSource")}</label>
              <select
                id="drawer-loop-val"
                class="form-select"
                value={lineSourceCandidates.includes(loopValue) ? loopValue : (lineSourceCandidates[0] ?? "")}
                onChange={(e) => setLoopValue((e.target as HTMLSelectElement).value)}
              >
                {lineSourceCandidates.length === 0 ? (
                  <option value="">{t("drw.loop.noMultiLine")}</option>
                ) : (
                  lineSourceCandidates.map((v) => (
                    <option key={v} value={v}>
                      {varSources?.[v] ? `${v} (${varSources[v]})` : v === "pano" ? t("drw.loop.panoHint") : v}
                    </option>
                  ))
                )}
              </select>
              {!hasUserLineSource ? (
                <div class="param-field-hint">
                  {t("drw.loop.needSourceHint")}
                </div>
              ) : null}
            </div>
          ) : (
            <>
              <div class="form-field">
                <label class="form-label" for="drawer-loop-folder">{t("drw.loop.folder")}</label>
                <div class="param-path-row">
                  <VarTextInput
                    id="drawer-loop-folder"
                    value={loopFolder}
                    onChange={(next) => setLoopFolder(next)}
                    availableValues={step.availableValues}
                    placeholder={t("drw.loop.folderPh")}
                    varSources={varSources}
                  />
                  <button
                    type="button"
                    class="btn btn--compact param-browse-btn"
                    onClick={() => {
                      void bridgeCall<{ cancelled: boolean; path: string }>("dialog.pickPath", {
                        mode: "folder",
                        initialPath: loopFolder
                      })
                        .then((res) => {
                          if (!res.cancelled && res.path) setLoopFolder(res.path);
                        })
                        .catch(() => {});
                    }}
                  >
                    {t("drw.loop.browse")}
                  </button>
                </div>
              </div>
              <div class="form-field">
                <label class="form-label" for="drawer-loop-pattern">{t("drw.loop.pattern")}</label>
                <input
                  id="drawer-loop-pattern"
                  type="text"
                  class="form-input"
                  value={loopPattern}
                  onInput={(e) => setLoopPattern((e.target as HTMLInputElement).value)}
                />
              </div>
            </>
          )}
          <div class="param-field-hint">
            {loopKind === "repeat"
              ? t("drw.loop.hintRepeat")
              : t("drw.loop.hintForEach")}
          </div>
        </>
      ) : null}

      {step.kind === "TimeLimitBegin" ? (
        <div class="form-field">
          <label class="form-label" for="drawer-tl-sec">{t("drw.loop.timeLimit")}</label>
          <input
            id="drawer-tl-sec"
            type="number"
            min={1}
            max={3600}
            class="form-input"
            value={timeLimitSeconds}
            onInput={(e) => setTimeLimitSeconds(Number((e.target as HTMLInputElement).value))}
          />
        </div>
      ) : null}

      {step.kind === "Delay" ? (
        <div class="form-field">
          <label class="form-label" for="drawer-delay-sec">{t("drw.loop.delayLabel")}</label>
          <VarTextInput
            id="drawer-delay-sec"
            value={delayExpr}
            onChange={(next) => setDelayExpr(next)}
            availableValues={step.availableValues}
            placeholder={t("drw.loop.delayPh")}
            varSources={varSources}
          />
          <div class="param-quick-chips" role="group" aria-label={t("drw.loop.quickWaitsAria")}>
            {["0.4", "1", "2", "5", "10"].map((sec) => (
              <button
                key={sec}
                type="button"
                class={`param-quick-chip ${delayExpr.trim() === sec ? "param-quick-chip--active" : ""}`}
                onClick={() => setDelayExpr(sec)}
              >
                {sec} s
              </button>
            ))}
          </div>
        </div>
      ) : null}
    </>
  );
}
