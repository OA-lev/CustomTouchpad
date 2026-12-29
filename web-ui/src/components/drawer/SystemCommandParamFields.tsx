import type { Dispatch, StateUpdater } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { DraftStepDto, MacroCatalogDto, MacroDraftDto } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { CompactImageTemplatePicker } from "./CompactImageTemplatePicker";
import { CompactSliderPicker } from "./CompactSliderPicker";
import { choiceLabel, orderedChipValues } from "./drawerHelpers";
import { VarTextInput } from "./VarTextInput";

interface SystemCommandParamFieldsProps {
  step: DraftStepDto;
  draft: MacroDraftDto;
  catalog: MacroCatalogDto | null;
  commandArgs: Record<string, string>;
  setCommandArgs: Dispatch<StateUpdater<Record<string, string>>>;
  onOpenImageTemplates?: (templateId: string) => void;
  varSources?: Record<string, string>;
}

function collectDraftArgNames(draft: MacroDraftDto, commandIds: string[], excludeIndex: number): string[] {
  const seen = new Set<string>();
  for (const s of draft.steps) {
    if (s.index === excludeIndex) continue;
    if (!s.commandId || !commandIds.includes(s.commandId)) continue;
    const n = (s.commandArgs?.["name"] ?? "").trim();
    if (n) seen.add(n);
  }
  return Array.from(seen);
}

export function SystemCommandParamFields({
  step,
  draft,
  catalog,
  commandArgs,
  setCommandArgs,
  onOpenImageTemplates,
  varSources
}: SystemCommandParamFieldsProps) {
  const { lang, t } = useI18n();
  return (
    <div class="drawer-param-stack">
      {step.commandParams.map((p) => {
        if (step.commandId === "text.parse") {
          const parseMode = commandArgs["mode"] ?? "Süre → kalan saniye";
          if (p.name === "pattern" && parseMode !== "Regex" && parseMode !== "İki metin arası") return null;
          if (p.name === "endPattern" && parseMode !== "İki metin arası") return null;
        }
        if (step.commandId === "screen.readText") {
          const anchorMode = commandArgs["anchorMode"] ?? "Doğrudan hedef bölgesi";
          if (anchorMode !== "Görsel çapa + ofset" && (p.name === "offsetX" || p.name === "offsetY" || p.name === "boxWidth" || p.name === "boxHeight")) {
            return null;
          }
        }
        if (step.commandId === "mouse.hover") {
          const hoverMode = commandArgs["mode"] ?? "Hedef konumu (bölge merkezi)";
          if (!hoverMode.includes("Görseli") && p.name === "timeoutMs") {
            return null;
          }
        }
        if (step.commandId === "window.arrange") {
          const m = commandArgs["mode"] ?? "iki pencere";
          if (m !== "" && m !== "iki pencere" && (p.name === "window2" || p.name === "ratio")) {
            return null;
          }
        }
        if (step.commandId === "web.search") {
          const s = commandArgs["site"] ?? "Google";
          if (s !== "özel adres" && p.name === "customUrl") {
            return null;
          }
        }
        if (step.commandId === "power.shutdown") {
          const a = commandArgs["action"] ?? "kapat";
          if (a === "oturumu kapat" && p.name === "delayMin") {
            return null;
          }
        }
        const val = commandArgs[p.name] ?? "";
        const updateArg = (next: string) =>
          setCommandArgs((prev) => ({ ...prev, [p.name]: next }));
        const isScriptParam = p.kind === "script";
        const isImageWaitTimeout = step.commandId === "image.wait" && p.name === "timeoutMs";
        const showVarChips =
          (p.kind === "text" || p.kind === "script" || p.kind === "file" || p.kind === "path" || p.kind === "folder" || p.kind === "exe")
          && p.name !== "templateId"
          && p.name !== "sliderId"
          && !(step.commandId === "var.set" && p.name === "name")
          && !(step.commandId === "var.add" && p.name === "name")
          && step.availableValues.length > 0;
        const labelTitle =
          step.commandId === "slider.set" && p.name === "value"
            ? (commandArgs["mode"] ?? "Yüzdeye getir").startsWith("Artır")
              ? t("drw.sys.sliderDelta")
              : t("drw.sys.sliderPct")
            : step.commandId === "clipboard.setText" && p.name === "text"
              ? (commandArgs["mode"] ?? "").startsWith("Dosya")
                ? t("drw.sys.filePath")
                : t("drw.sys.textOrVar")
              : step.commandId === "clipboard.slotSetText" && p.name === "text"
                ? (commandArgs["contentKind"] ?? "").startsWith("Görsel")
                  ? t("drw.sys.imagePath")
                  : (commandArgs["contentKind"] ?? "").startsWith("Dosya")
                    ? t("drw.sys.fileOrFolderPath")
                    : t("drw.sys.textOrVar")
                : p.title;
        const isSlotPathMode =
          step.commandId === "clipboard.slotSetText" &&
          p.name === "text" &&
          ((commandArgs["contentKind"] ?? "").startsWith("Görsel") ||
            (commandArgs["contentKind"] ?? "").startsWith("Dosya"));

        return (
          <div key={p.name} class="form-field">
            <label class="form-label" for={`drawer-arg-${p.name}`}>
              {labelTitle}{p.required ? " *" : ""}
            </label>
            {p.name === "templateId" ? (
              <CompactImageTemplatePicker
                templateId={val}
                onSelectTemplate={updateArg}
                onOpenImageTemplates={onOpenImageTemplates}
              />
            ) : p.name === "sliderId" ? (
              <CompactSliderPicker
                sliderId={val}
                onSelectSlider={updateArg}
              />
            ) : p.kind === "choice" ? (
              <select
                id={`drawer-arg-${p.name}`}
                class="form-select"
                value={val}
                onChange={(e) => updateArg((e.target as HTMLSelectElement).value)}
              >
                {!p.required ? <option value="">{t("drw.sys.defaultOpt")}</option> : null}
                {p.choices.map((c) => (
                  <option key={c} value={c}>{choiceLabel(c, lang)}</option>
                ))}
              </select>
            ) : p.kind === "window" ? (
              <select
                id={`drawer-arg-${p.name}`}
                class="form-select"
                value={val}
                onChange={(e) => updateArg((e.target as HTMLSelectElement).value)}
              >
                {draft.sections.map((sec) => (
                  <option key={sec.value} value={sec.value}>{sec.label}</option>
                ))}
              </select>
            ) : p.kind === "macro" ? (
              <select
                id={`drawer-arg-${p.name}`}
                class="form-select"
                value={val}
                onChange={(e) => updateArg((e.target as HTMLSelectElement).value)}
              >
                <option value="">{t("drw.sys.selectMacro")}</option>
                {(catalog?.availableMacros ?? [])
                  .filter((m) => m.id !== draft.id)
                  .map((m) => (
                    <option key={m.id} value={m.id}>{m.name}</option>
                  ))}
              </select>
            ) : p.kind === "device" ? (
              <select
                id={`drawer-arg-${p.name}`}
                class="form-select"
                value={val}
                onChange={(e) => updateArg((e.target as HTMLSelectElement).value)}
              >
                <option value="">{t("drw.sys.selectDevice")}</option>
                {(catalog?.audioDevices ?? []).map((dev) => (
                  <option key={dev} value={dev}>{dev}</option>
                ))}
              </select>
            ) : p.kind === "layoutName" ? (
              <select
                id={`drawer-arg-${p.name}`}
                class="form-select"
                value={val}
                onChange={(e) => updateArg((e.target as HTMLSelectElement).value)}
              >
                <option value="">{t("drw.sys.selectLayout")}</option>
                {draft.layoutOptions.map((opt) => (
                  <option key={opt.value} value={opt.value}>{opt.label}</option>
                ))}
              </select>
            ) : p.kind === "int" ? (
              <input
                id={`drawer-arg-${p.name}`}
                type="number"
                min={p.min}
                max={p.max}
                class="form-input"
                value={val}
                onInput={(e) => updateArg((e.target as HTMLInputElement).value)}
              />
            ) : p.kind === "script" ? (
              <VarTextInput
                id={`drawer-arg-${p.name}`}
                multiline
                rows={6}
                className="mono-textarea"
                value={val}
                onChange={updateArg}
                availableValues={showVarChips ? orderedChipValues(step.availableValues) : []}
                insertMode="script"
                varSources={varSources}
              />
            ) : p.kind === "file" || p.kind === "path" || p.kind === "folder" || p.kind === "exe" || isSlotPathMode ? (
              <div class="param-path-row">
                <VarTextInput
                  id={`drawer-arg-${p.name}`}
                  value={val}
                  onChange={updateArg}
                  availableValues={showVarChips ? orderedChipValues(step.availableValues) : []}
                  placeholder={
                    isSlotPathMode
                      ? (commandArgs["contentKind"] ?? "").startsWith("Görsel")
                        ? t("drw.sys.phImage")
                        : t("drw.sys.phDoc")
                      : step.commandId === "wait.fileUpdated"
                      ? t("drw.sys.phWaitFile")
                      : step.commandId === "file.appendText"
                        ? t("drw.sys.phNoteFile")
                        : p.kind === "exe" || step.commandId === "open.app"
                          ? t("drw.sys.phExe")
                          : p.kind === "folder"
                            ? t("drw.sys.phFolder")
                            : t("drw.sys.phGenericPath")
                  }
                  varSources={varSources}
                />
                <button
                  type="button"
                  class="btn btn--compact param-browse-btn"
                  onClick={() => {
                    const mode = isSlotPathMode
                      ? (commandArgs["contentKind"] ?? "").startsWith("Görsel")
                        ? "image"
                        : "file"
                      : step.commandId === "file.appendText"
                        ? "noteFile"
                        : p.kind === "folder"
                          ? "folder"
                          : p.kind === "exe" || step.commandId === "open.app"
                            ? "exe"
                            : "file";
                    void bridgeCall<{ cancelled: boolean; path: string }>("dialog.pickPath", {
                      mode,
                      initialPath: val
                    })
                      .then((res) => {
                        if (!res.cancelled && res.path) updateArg(res.path);
                      })
                      .catch(() => {});
                  }}
                >
                  {t("drw.loop.browse")}
                </button>
              </div>
            ) : (
              <VarTextInput
                id={`drawer-arg-${p.name}`}
                value={val}
                onChange={updateArg}
                availableValues={showVarChips ? orderedChipValues(step.availableValues) : []}
                placeholder={isImageWaitTimeout ? t("drw.sys.phWaitTimeout") : undefined}
                insertMode={isImageWaitTimeout ? "imageWaitTimeout" : "token"}
                varSources={varSources}
              />
            )}
            {p.name === "name" && (() => {
              let suggestions: string[] = [];
              let linkHint = "";
              if (step.commandId === "timer.cancel" || step.commandId === "timer.remaining") {
                suggestions = collectDraftArgNames(draft, ["timer.start"], step.index);
                linkHint = t("drw.sys.hintTimer");
              } else if (step.commandId === "stopwatch") {
                suggestions = collectDraftArgNames(draft, ["stopwatch"], step.index);
                linkHint = t("drw.sys.hintStopwatch");
              } else if (step.commandId === "state.restore") {
                suggestions = collectDraftArgNames(draft, ["state.save"], step.index);
                linkHint = t("drw.sys.hintAudioState");
              } else if (step.commandId === "var.add") {
                suggestions = collectDraftArgNames(draft, ["var.set", "var.add"], step.index);
                linkHint = t("drw.sys.hintVarAdd");
              }
              if (!linkHint) return null;
              return (
                <div class="param-link-block">
                  <div class="param-field-hint">{linkHint}</div>
                  {suggestions.length > 0 ? (
                    <div class="param-quick-chips" role="group" aria-label={t("drw.sys.suggestionsAria")}>
                      {suggestions.map((name) => (
                        <button
                          key={name}
                          type="button"
                          class={`param-quick-chip ${val === name ? "param-quick-chip--active" : ""}`}
                          onClick={() => updateArg(name)}
                        >
                          {name}
                        </button>
                      ))}
                    </div>
                  ) : null}
                </div>
              );
            })()}
          </div>
        );
      })}
    </div>
  );
}
