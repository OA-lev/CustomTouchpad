import type { MacroListSnapshot, MacroSummaryDto } from "../../bridge/types";
import { useI18n } from "../../i18n";
import type { MacroSubView } from "../MacroLibraryAndEditorView";

interface MacroLibraryListPanelProps {
  listSnapshot: MacroListSnapshot | null;
  filteredMacros: MacroSummaryDto[];
  appOptions: string[];
  searchQuery: string;
  setSearchQuery: (v: string) => void;
  appFilter: string;
  setAppFilter: (v: string) => void;
  confirmDeleteId: string | null;
  setConfirmDeleteId: (id: string | null) => void;
  busy: boolean;
  activeGuideTarget?: string | null;
  bannerMessage: { kind: "error" | "info" | "success"; text: string } | null;
  bannerFading: boolean;
  onDismissBanner: () => void;
  onNewMacro: () => void;
  onSelectSubView: (next: MacroSubView) => void;
  onOpenMacro: (macro: MacroSummaryDto) => void;
  onRunMacro: (id: string) => void;
  onDeleteMacro: (id: string) => void;
}

export function MacroLibraryListPanel({
  listSnapshot,
  filteredMacros,
  appOptions,
  searchQuery,
  setSearchQuery,
  appFilter,
  setAppFilter,
  confirmDeleteId,
  setConfirmDeleteId,
  busy,
  activeGuideTarget = null,
  bannerMessage,
  bannerFading,
  onDismissBanner,
  onNewMacro,
  onSelectSubView,
  onOpenMacro,
  onRunMacro,
  onDeleteMacro
}: MacroLibraryListPanelProps) {
  const { t } = useI18n();
  const totalCount = listSnapshot?.macros.length ?? 0;

  return (
    <>
      {bannerMessage ? (
        <div class={`alert-banner alert-banner--${bannerMessage.kind} ${bannerFading ? "is-fading" : ""}`} role="status">
          <span>{bannerMessage.text}</span>
          <button type="button" class="btn btn--ghost btn--compact" onClick={onDismissBanner}>×</button>
        </div>
      ) : null}

      {totalCount > 0 ? (
        <div class="macro-lib-toolbar">
          <input
            type="search"
            class="form-input macro-lib-search"
            placeholder={t("macro.list.searchPlaceholder")}
            value={searchQuery}
            onInput={(e) => setSearchQuery((e.target as HTMLInputElement).value)}
            aria-label={t("macro.list.searchAria")}
          />
          {appOptions.length > 0 ? (
            <select
              class="form-select macro-app-filter"
              aria-label={t("macro.list.filterAppAria")}
              value={appFilter}
              onChange={(e) => setAppFilter((e.target as HTMLSelectElement).value)}
            >
              <option value="__all__">{t("macro.list.allApps")}</option>
              {appOptions.map((app) => (
                <option key={app} value={app}>{app}</option>
              ))}
            </select>
          ) : null}
          <button
            type="button"
            class={`btn btn--primary macro-new-btn${activeGuideTarget === "macro.new" ? " guide-pulse" : ""}`}
            data-guide-active={activeGuideTarget === "macro.new" ? "true" : undefined}
            disabled={busy}
            onClick={onNewMacro}
            style={{ marginLeft: "auto" }}
          >
            {t("macro.subnav.newMacro")}
          </button>
        </div>
      ) : null}

      <section class="surface-panel macro-lib-list macro-lib-list--clean" aria-label={t("macro.list.savedAria")}>
        {!listSnapshot ? (
          <div class="macro-lib-empty">{t("macro.list.loading")}</div>
        ) : totalCount === 0 ? (
          <div class="macro-lib-empty-state">
            <h3 class="macro-empty-title">{t("macro.list.emptyTitle")}</h3>
            <p class="macro-empty-copy">{t("macro.list.emptyCopy")}</p>
            <div class="macro-empty-actions">
              <button type="button" class="btn btn--primary" disabled={busy} onClick={onNewMacro}>
                {t("macro.subnav.newMacro")}
              </button>
              <button type="button" class="btn" onClick={() => onSelectSubView("blueprints")}>
                {t("macro.list.browsePacks")}
              </button>
            </div>
          </div>
        ) : filteredMacros.length === 0 ? (
          <div class="macro-lib-empty">{t("macro.list.noMatch")}</div>
        ) : (
          filteredMacros.map((macro) => {
            const isConfirming = confirmDeleteId === macro.id;
            const isBuiltIn = Boolean(macro.isBuiltIn);
            const canOpen = macro.editableInBlockEditor && !isBuiltIn && !isConfirming;
            return (
              <div
                key={macro.id}
                class={`macro-lib-row macro-lib-row--clean ${isBuiltIn ? "macro-lib-row--builtin" : ""} ${canOpen ? "is-clickable" : ""}`}
                onClick={() => {
                  if (canOpen) void onOpenMacro(macro);
                }}
              >
                <div class="macro-lib-info">
                  <div class="macro-lib-title-row">
                    <span
                      class={macro.ready ? "macro-dot macro-dot-ready" : "macro-dot macro-dot-draft"}
                      title={macro.ready ? t("macro.list.ready") : t("macro.list.draft")}
                      aria-label={macro.ready ? t("macro.list.ready") : t("macro.list.draft")}
                    />
                    <strong class="macro-lib-name">{macro.name}</strong>
                    {isBuiltIn && <span class="macro-builtin-badge">{t("macro.list.builtIn")}</span>}
                  </div>
                  <div class="macro-lib-meta">
                    <span>{macro.targetApp || t("macro.list.anywhere")}</span>
                    <span>{t("macro.list.steps", { count: macro.stepCount })}</span>
                  </div>
                </div>

                <div class="macro-lib-actions" onClick={(e) => e.stopPropagation()}>
                  {isConfirming ? (
                    <div class="macro-inline-confirm">
                      <span>{t("macro.list.deleteConfirm")}</span>
                      <button
                        type="button"
                        class="btn btn--danger btn--compact"
                        disabled={busy}
                        onClick={() => onDeleteMacro(macro.id)}
                      >
                        {t("macro.list.yesDelete")}
                      </button>
                      <button
                        type="button"
                        class="btn btn--compact"
                        disabled={busy}
                        onClick={() => setConfirmDeleteId(null)}
                      >
                        {t("common.cancel")}
                      </button>
                    </div>
                  ) : (
                    <>
                      {macro.bindingCount > 0 ? (
                        <span class="macro-bind-badge num">{t("macro.list.boundCount", { count: macro.bindingCount })}</span>
                      ) : (
                        <span class="macro-unbound-label">{t("macro.list.unbound")}</span>
                      )}
                      <button
                        type="button"
                        class="btn btn--compact"
                        disabled={busy}
                        onClick={() => onRunMacro(macro.id)}
                      >
                        {t("macro.list.test")}
                      </button>
                      {macro.editableInBlockEditor ? (
                        <button
                          type="button"
                          class="btn btn--compact"
                          disabled={busy}
                          onClick={() => onOpenMacro(macro)}
                        >
                          {t("macro.list.edit")}
                        </button>
                      ) : null}
                      {!isBuiltIn && (
                        <button
                          type="button"
                          class="btn btn--ghost btn--compact"
                          disabled={busy}
                          onClick={() => setConfirmDeleteId(macro.id)}
                        >
                          {t("macro.list.delete")}
                        </button>
                      )}
                    </>
                  )}
                </div>
              </div>
            );
          })
        )}
      </section>
    </>
  );
}
