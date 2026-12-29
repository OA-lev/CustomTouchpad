import type { Dispatch, StateUpdater } from "preact/hooks";
import type { MacroDraftDto } from "../../bridge/types";
import { useI18n } from "../../i18n";

interface MacroEditorToolbarAndWarningsProps {
  draft: MacroDraftDto | null;
  setDraft: Dispatch<StateUpdater<MacroDraftDto | null>>;
  busy: boolean;
  settingsOpen: boolean;
  setSettingsOpen: Dispatch<StateUpdater<boolean>>;
  activeSettingsCount: number;
  warningsOpen: boolean;
  setWarningsOpen: Dispatch<StateUpdater<boolean>>;
  confirmLeaveUnsaved: boolean;
  setConfirmLeaveUnsaved: (v: boolean) => void;
  bannerMessage: { kind: "error" | "info" | "success"; text: string } | null;
  onDismissBanner: () => void;
  onRequestBackToLibrary: () => void;
  onLeaveWithoutSaving: () => void;
  onSaveDraft: () => Promise<boolean>;
  onSaveAndLeave: () => Promise<void>;
  onRunDraft: () => void;
  onStartElementPick?: () => void;
  activeGuideTarget?: string | null;
  hasReturnPreviousStep?: boolean;
  onMutateDraft: (payload: Record<string, unknown>) => Promise<MacroDraftDto | null>;
  onJumpToStep: (stepIndex: number) => void;
}

export function MacroEditorToolbarAndWarnings({
  draft,
  setDraft,
  busy,
  settingsOpen,
  setSettingsOpen,
  activeSettingsCount,
  warningsOpen,
  setWarningsOpen,
  confirmLeaveUnsaved,
  setConfirmLeaveUnsaved,
  bannerMessage,
  onDismissBanner,
  onRequestBackToLibrary,
  onLeaveWithoutSaving,
  onSaveDraft,
  onSaveAndLeave,
  onRunDraft,
  onStartElementPick,
  activeGuideTarget = null,
  hasReturnPreviousStep = false,
  onMutateDraft,
  onJumpToStep
}: MacroEditorToolbarAndWarningsProps) {
  const { t } = useI18n();
  const anywhere = t("macro.list.anywhere");
  return (
    <>
      <section class="surface-panel macro-editor-toolbar">
        <div class="macro-toolbar-left">
          <button
            type="button"
            class="btn"
            aria-label={t("macro.toolbar.back")}
            title={t("macro.toolbar.back")}
            disabled={busy}
            onClick={onRequestBackToLibrary}
          >
            ←
          </button>

          <input
            type="text"
            class="form-input macro-name-input"
            aria-label={t("macro.toolbar.nameAria")}
            placeholder={t("macro.toolbar.namePlaceholder")}
            value={draft?.name ?? ""}
            onInput={(e) => {
              const name = (e.target as HTMLInputElement).value;
              setDraft((prev) => (prev ? { ...prev, name, dirty: true } : prev));
            }}
            onBlur={(e) => {
              const name = (e.target as HTMLInputElement).value;
              void onMutateDraft({ op: "setName", name });
            }}
          />

          <span
            class="macro-target-pill"
            title={draft?.target ? `${draft.target.app} · ${draft.target.title}` : anywhere}
          >
            {t("macro.toolbar.target", { target: draft?.target ? draft.target.app : anywhere })}
          </span>
        </div>

        <div class="macro-toolbar-right">
          {draft?.pickerActive ? (
            <button
              type="button"
              class="btn btn--warn"
              onClick={() => void onMutateDraft({ op: "cancelElementPick" })}
            >
              {t("macro.toolbar.stopPicking")}
            </button>
          ) : (() => {
            const glowPick =
              activeGuideTarget === "macro.pick" ||
              ((activeGuideTarget === "macro.run" || activeGuideTarget === "macro.return") && !draft?.ready);
            return (
              <button
                type="button"
                class={`btn${glowPick ? " guide-pulse" : ""}`}
                data-guide-active={glowPick ? "true" : undefined}
                disabled={busy}
                onClick={() => {
                  if (onStartElementPick) onStartElementPick();
                  else void onMutateDraft({ op: "startElementPick", mode: "element" });
                }}
              >
                {t("macro.toolbar.pickElement")}
              </button>
            );
          })()}
          <button
            type="button"
            class={settingsOpen ? "btn btn--active" : "btn"}
            aria-expanded={settingsOpen}
            onClick={() => setSettingsOpen((prev) => !prev)}
          >
            {activeSettingsCount > 0 ? t("macro.toolbar.settingsCount", { count: activeSettingsCount }) : t("macro.toolbar.settings")}
          </button>
          {(() => {
            const glowRun =
              Boolean(draft?.ready) &&
              (activeGuideTarget === "macro.run" ||
                (activeGuideTarget === "macro.return" && hasReturnPreviousStep));
            return (
              <button
                type="button"
                class={`btn${glowRun ? " guide-pulse guide-test-boost" : ""}`}
                data-guide-active={glowRun ? "true" : undefined}
                disabled={busy || !draft?.ready}
                onClick={onRunDraft}
              >
                {t("macro.toolbar.runTest")}
              </button>
            );
          })()}
          <button
            type="button"
            class="btn btn--primary"
            disabled={busy || (draft?.steps.length ?? 0) === 0 || (!draft?.target && !draft?.isSystemOnly)}
            onClick={() => void onSaveDraft()}
          >
            {draft?.dirty ? t("macro.toolbar.saveDirty") : t("common.save")}
          </button>
        </div>
      </section>

      {confirmLeaveUnsaved ? (
        <div class="alert-banner alert-banner--warn" role="alert">
          <span>{t("macro.toolbar.unsavedPrompt")}</span>
          <div class="macro-unsaved-actions">
            <button
              type="button"
              class="btn btn--primary"
              disabled={busy}
              onClick={() => void onSaveAndLeave()}
            >
              {t("macro.toolbar.saveAndReturn")}
            </button>
            <button
              type="button"
              class="btn"
              onClick={onLeaveWithoutSaving}
            >
              {t("macro.toolbar.discardChanges")}
            </button>
            <button type="button" class="btn btn--ghost" onClick={() => setConfirmLeaveUnsaved(false)}>
              {t("common.cancel")}
            </button>
          </div>
        </div>
      ) : null}

      {bannerMessage ? (
        <div class={`alert-banner alert-banner--${bannerMessage.kind}`} role="status">
          <span>{bannerMessage.text}</span>
          <button type="button" class="btn btn--ghost" onClick={onDismissBanner}>{t("common.dismiss")}</button>
        </div>
      ) : null}

      {draft?.warnings && draft.warnings.length > 0 ? (() => {
        const warns = draft.warnings.filter((w) => w.severity === "warn");
        const infos = draft.warnings.filter((w) => w.severity !== "warn");
        if (warns.length === 0) return null;
        const parts: string[] = [];
        if (warns.length > 0) parts.push(t(warns.length === 1 ? "macro.toolbar.warningCount" : "macro.toolbar.warningCountPlural", { count: warns.length }));
        if (infos.length > 0) parts.push(t(infos.length === 1 ? "macro.toolbar.tipCount" : "macro.toolbar.tipCountPlural", { count: infos.length }));
        return (
          <section class="macro-warnings-panel" aria-label={t("macro.toolbar.warningsAria")}>
            <button
              type="button"
              class="macro-warnings-head"
              aria-expanded={warningsOpen}
              onClick={() => setWarningsOpen((v) => !v)}
            >
              <span class="macro-warnings-title">
                <span aria-hidden="true">{warns.length > 0 ? "⚠" : "ℹ"}</span>
                {" "}{t("macro.toolbar.checklist", { summary: parts.join(" · ") })}
              </span>
              <span class="macro-warnings-toggle">{warningsOpen ? t("macro.toolbar.hide") : t("macro.toolbar.show")}</span>
            </button>
            {warningsOpen ? (
              <ul class="macro-warnings-list">
                {draft.warnings.map((w, idx) => (
                  <li
                    key={`${w.id}-${w.stepIndex ?? "g"}-${idx}`}
                    class={`macro-warning-item ${w.severity === "warn" ? "macro-warning-item--warn" : "macro-warning-item--info"}`}
                  >
                    <span class="macro-warning-glyph" aria-hidden="true">
                      {w.severity === "warn" ? "⚠" : "ℹ"}
                    </span>
                    <div class="macro-warning-copy">
                      <div class="macro-warning-msg">{w.message}</div>
                    </div>
                    {typeof w.stepIndex === "number" ? (
                      <div class="macro-warning-actions">
                        {w.id === "missing_delay_between_steps" ? (
                          <button
                            type="button"
                            class="btn btn--compact btn--primary"
                            disabled={busy}
                            onClick={() =>
                              void onMutateDraft({
                                op: "insertBlock",
                                kind: "Delay",
                                insertion: w.stepIndex! + 1,
                                delayMs: 400
                              })
                            }
                          >
                            {t("macro.toolbar.addWait")}
                          </button>
                        ) : null}
                        <button
                          type="button"
                          class="btn btn--compact btn--ghost"
                          onClick={() => onJumpToStep(w.stepIndex!)}
                        >
                          {t("macro.toolbar.goToStep")}
                        </button>
                      </div>
                    ) : null}
                  </li>
                ))}
              </ul>
            ) : null}
          </section>
        );
      })() : null}

      {draft?.pendingAmbiguousPick ? (
        <div class="alert-banner alert-banner--warn" role="alert">
          <span>
            <strong>{t("macro.toolbar.ambigTitle")}</strong>{" "}
            {t("macro.toolbar.ambigBody", { label: draft.pendingAmbiguousPick.label, ordinal: draft.pendingAmbiguousPick.ordinal })}
          </span>
          <div class="alert-banner-actions">
            <button
              type="button"
              class="btn btn--primary btn--compact"
              disabled={busy}
              onClick={() => void onMutateDraft({ op: "confirmAmbiguousPick" })}
            >
              {t("macro.toolbar.ambigConfirm")}
            </button>
            <button
              type="button"
              class="btn btn--compact"
              disabled={busy}
              onClick={() => void onMutateDraft({ op: "discardAmbiguousPick" })}
            >
              {t("common.cancel")}
            </button>
          </div>
        </div>
      ) : null}

      {draft?.pickerActive ? (
        <div class="alert-banner alert-banner--warn" role="status">
          <span>
            <strong>{t("macro.toolbar.pickerActive")}</strong> {draft.notice || t("macro.toolbar.pickerHint")}
          </span>
        </div>
      ) : null}
    </>
  );
}
