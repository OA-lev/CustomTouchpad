import { bridgeCall } from "../../bridge/client";
import type {
  ApplicationIdentityDto,
  ContextKind,
  MacroCatalogDto,
  MacroDraftDto,
  NavTabId
} from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { useI18n } from "../../i18n";

interface MacroScopeAndLaunchPanelProps {
  draft: MacroDraftDto;
  catalog: MacroCatalogDto;
  busy: boolean;
  launchArgsInput: string;
  setLaunchArgsInput: (v: string) => void;
  launchTimeoutInput: number;
  setLaunchTimeoutInput: (v: number) => void;
  appScopePicking: boolean;
  setAppScopePicking: (v: boolean) => void;
  scopeKindDraft: ContextKind;
  setScopeKindDraft: (v: ContextKind) => void;
  scopeAppDraft: ApplicationIdentityDto | null;
  scopeClassDraft: string;
  setScopeClassDraft: (v: string) => void;
  onMutateDraft: (payload: Record<string, unknown>) => Promise<MacroDraftDto | null>;
  onError: (text: string) => void;
  onNavigateTab: (tab: NavTabId) => void;
}

export function MacroScopeAndLaunchPanel({
  draft,
  catalog,
  busy,
  launchArgsInput,
  setLaunchArgsInput,
  launchTimeoutInput,
  setLaunchTimeoutInput,
  appScopePicking,
  setAppScopePicking,
  scopeKindDraft,
  setScopeKindDraft,
  scopeAppDraft,
  scopeClassDraft,
  setScopeClassDraft,
  onMutateDraft,
  onError,
  onNavigateTab
}: MacroScopeAndLaunchPanelProps) {
  const { t, te } = useI18n();
  return (
    <section class="surface-panel macro-settings-panel" aria-label={t("macro.scope.settingsAria")}>
      <div class="macro-settings-grid">
        {catalog.questions.slice(0, 4).map((q) => {
          const isOn = Boolean(draft.settings[q.index]);
          return (
            <div key={q.index} class="macro-setting-row">
              <label class="macro-setting-check">
                <input
                  type="checkbox"
                  checked={isOn}
                  disabled={busy}
                  onChange={() =>
                    void onMutateDraft({
                      op: "setSetting",
                      index: q.index,
                      yes: !isOn,
                      launchArguments: launchArgsInput,
                      launchTimeoutMs: launchTimeoutInput
                    })
                  }
                />
                <span>{q.shortTitle}</span>
              </label>
              <HelpTip
                title={q.title}
                onText={q.yes}
                offText={q.no}
                onLabel={t("macro.scope.yes")}
                offLabel={t("macro.scope.no")}
                align={q.index % 2 === 1 ? "right" : "left"}
              />
            </div>
          );
        })}
      </div>

      {draft.launchIfNotRunning ? (
        <div class="macro-launch-row">
          <label class="macro-launch-field">
            <span>{t("macro.scope.launchArgs")}</span>
            <input
              type="text"
              class="form-input"
              placeholder={t("macro.scope.launchArgsPlaceholder")}
              value={launchArgsInput}
              onInput={(e) => setLaunchArgsInput((e.target as HTMLInputElement).value)}
            />
          </label>
          <label class="macro-launch-field macro-launch-num">
            <span>{t("macro.scope.timeoutMs")}</span>
            <input
              type="number"
              min={1000}
              max={60000}
              class="form-input"
              value={launchTimeoutInput}
              onInput={(e) => setLaunchTimeoutInput(Number((e.target as HTMLInputElement).value))}
            />
          </label>
          <button
            type="button"
            class="btn"
            disabled={busy}
            onClick={() =>
              void onMutateDraft({
                op: "setSetting",
                index: 2,
                yes: true,
                launchArguments: launchArgsInput,
                launchTimeoutMs: launchTimeoutInput
              })
            }
          >
            {t("macro.scope.apply")}
          </button>
        </div>
      ) : null}

      <div class="macro-settings-scope">
        <div class="tp-inline-label">
          <span class="field-label">{t("macro.scope.runCondition")}</span>
          <HelpTip
            title={t("macro.scope.runCondition")}
            body={t("macro.scope.runConditionBody")}
            align="left"
          />
        </div>
        <div class="macro-settings-scope-row">
          <select
            class="field-control"
            value={scopeKindDraft}
            disabled={busy}
            onChange={(e) => {
              const nextKind = (e.target as HTMLSelectElement).value as ContextKind;
              setScopeKindDraft(nextKind);
              if (nextKind === "Global") {
                void onMutateDraft({ op: "setScope", kind: "Global", application: null, classId: "" });
              } else if (nextKind === "ForegroundApplicationClass") {
                const cid = scopeClassDraft || draft.classes?.[0]?.id || "";
                setScopeClassDraft(cid);
                if (cid) {
                  void onMutateDraft({ op: "setScope", kind: nextKind, application: null, classId: cid });
                }
              } else if (nextKind === "ForegroundApplication" && scopeAppDraft) {
                void onMutateDraft({ op: "setScope", kind: nextKind, application: scopeAppDraft, classId: "" });
              }
            }}
          >
            <option value="Global">{t("macro.scope.global")}</option>
            <option value="ForegroundApplication">{t("macro.scope.app")}</option>
            <option value="ForegroundApplicationClass">{t("macro.scope.group")}</option>
          </select>

          {scopeKindDraft === "ForegroundApplication" && (
            <div class="tp-app-picker-box macro-scope-picker">
              <div class="tp-app-value" title={scopeAppDraft?.value || ""}>
                {scopeAppDraft ? scopeAppDraft.value : t("macro.scope.noAppSelected")}
              </div>
              {appScopePicking ? (
                <button
                  type="button"
                  class="btn btn--compact"
                  onClick={() => {
                    setAppScopePicking(false);
                    void bridgeCall("picker.cancel");
                  }}
                >
                  {t("macro.scope.cancelPick")}
                </button>
              ) : (
                <button
                  type="button"
                  class="btn btn--compact"
                  onClick={() => {
                    setAppScopePicking(true);
                    void bridgeCall("picker.start", { purpose: "macroScope" }).catch((err: unknown) => {
                      setAppScopePicking(false);
                      onError(err instanceof Error ? te(err.message) : t("macro.scope.errStartPicker"));
                    });
                  }}
                >
                  {t("macro.scope.pickApp")}
                </button>
              )}
            </div>
          )}

          {scopeKindDraft === "ForegroundApplicationClass" && (
            <select
              class="field-control"
              value={scopeClassDraft}
              disabled={busy || !draft.classes?.length}
              onChange={(e) => {
                const cid = (e.target as HTMLSelectElement).value;
                setScopeClassDraft(cid);
                void onMutateDraft({ op: "setScope", kind: "ForegroundApplicationClass", application: null, classId: cid });
              }}
            >
              {(draft.classes ?? []).map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </select>
          )}
        </div>
      </div>

      <div class="macro-settings-actions">
        {draft.target && !draft.pickerActive ? (
          <button
            type="button"
            class="btn"
            disabled={busy}
            onClick={() => void onMutateDraft({ op: "startElementPick", mode: "rebind" })}
          >
            {t("macro.scope.changeTarget")}
          </button>
        ) : null}
        <button
          type="button"
          class="btn"
          onClick={() => onNavigateTab("map")}
        >
          {t("macro.scope.bindOnMap", { count: draft.bindingCount })}
        </button>
      </div>
    </section>
  );
}
