import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { ImageTemplateDto, TemplateTestFindResultDto } from "../../bridge/types";
import { RefreshIcon } from "../../components/Icons";
import { HelpTip } from "../../components/HelpTip";
import { useI18n, type I18nKey } from "../../i18n";

interface ImageTemplateLibraryPanelProps {
  focusedTemplateId?: string | null;
  canReturnToEditor?: boolean;
  onReturnToEditor?: () => void;
  onCountChanged?: (count: number) => void;
}

const STAGE_LABEL_KEYS: Record<string, I18nKey> = {
  LastKnown: "macro.img.stage.LastKnown",
  NearestEdgeAnchor: "macro.img.stage.NearestEdgeAnchor",
  WindowRatio: "macro.img.stage.WindowRatio",
  PyramidCoarseToFine: "macro.img.stage.PyramidCoarseToFine",
  MultiScale: "macro.img.stage.MultiScale",
  None: "macro.img.stage.None"
};

interface PolicySwitchRowProps {
  label: string;
  sub: string;
  checked: boolean;
  disabled?: boolean;
  onToggle: (next: boolean) => void;
}

function PolicySwitchRow({ label, sub, checked, disabled, onToggle }: PolicySwitchRowProps) {
  return (
    <div
      role="switch"
      tabIndex={disabled ? -1 : 0}
      aria-checked={checked}
      aria-disabled={disabled}
      class={`rack-row ${disabled ? "is-disabled" : ""}`}
      onClick={() => {
        if (!disabled) onToggle(!checked);
      }}
      onKeyDown={(e) => {
        if (disabled) return;
        if (e.key === " " || e.key === "Enter") {
          e.preventDefault();
          onToggle(!checked);
        }
      }}
    >
      <div class="toggle-copy">
        <span class="toggle-label">{label}</span>
        <span class="toggle-desc">{sub}</span>
      </div>
      <span class="switch-track" aria-hidden="true">
        <span class="switch-thumb" />
      </span>
    </div>
  );
}

function EmptyShowcaseIllustration() {
  return (
    <svg
      class="targets-showcase-svg"
      viewBox="0 0 360 190"
      fill="none"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
    >
      {/* Uygulama penceresi şeması */}
      <rect x="28" y="20" width="248" height="148" rx="10" fill="var(--bg-canvas)" stroke="var(--border-strong)" stroke-width="1.5" />
      <line x1="28" y1="46" x2="276" y2="46" stroke="var(--border-subtle)" stroke-width="1.2" />
      <circle cx="44" cy="33" r="3" fill="var(--border-strong)" />
      <circle cx="56" cy="33" r="3" fill="var(--border-strong)" />
      <circle cx="68" cy="33" r="3" fill="var(--border-strong)" />

      {/* Pencere içi sade şema satırları */}
      <rect x="46" y="64" width="110" height="10" rx="5" fill="var(--bg-hover)" />
      <rect x="46" y="84" width="150" height="8" rx="4" fill="var(--bg-hover)" opacity="0.7" />
      <rect x="46" y="100" width="90" height="8" rx="4" fill="var(--bg-hover)" opacity="0.55" />
      <rect x="46" y="128" width="66" height="22" rx="5" fill="var(--bg-hover)" opacity="0.65" />

      {/* Hedef buton [ + ] */}
      <rect x="172" y="114" width="76" height="32" rx="6" fill="var(--bg-elevated)" stroke="var(--border-strong)" stroke-width="1.2" />
      <path d="M210 124v12M204 130h12" stroke="var(--text-primary)" stroke-width="2" stroke-linecap="round" />

      {/* Safran kesikli kırpma çerçevesi */}
      <rect x="164" y="106" width="92" height="48" rx="8" fill="var(--accent-soft)" stroke="var(--accent-ink)" stroke-width="1.75" stroke-dasharray="5 4" />
      <path d="M164 114v-8h8M248 106h8v8M256 146v8h-8M172 154h-8v-8" stroke="var(--accent-ink)" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" />

      {/* Bağlantı çizgisi */}
      <path d="M254 116 L284 94" stroke="var(--accent-ink)" stroke-width="1.5" stroke-dasharray="3 3" opacity="0.7" />

      {/* 3x Büyüteç merceği */}
      <circle cx="298" cy="76" r="36" fill="var(--bg-surface)" stroke="var(--accent-ink)" stroke-width="2" />
      <circle cx="298" cy="76" r="30" fill="var(--bg-canvas)" stroke="var(--border-subtle)" stroke-width="1" />
      <rect x="278" y="65" width="40" height="22" rx="5" fill="var(--accent-soft)" stroke="var(--accent-ink)" stroke-width="1.2" />
      <path d="M298 70v12M292 76h12" stroke="var(--accent-ink)" stroke-width="2" stroke-linecap="round" />
      <circle cx="298" cy="76" r="14" stroke="var(--accent-ink)" stroke-width="0.9" stroke-dasharray="2 3" opacity="0.65" />
      <line x1="323" y1="103" x2="342" y2="124" stroke="var(--accent-ink)" stroke-width="5" stroke-linecap="round" />
      <text x="298" y="132" text-anchor="middle" fill="var(--text-muted)" font-size="11" font-family="var(--font-mono)" font-weight="600">3×</text>
    </svg>
  );
}

export function ImageTemplateLibraryPanel({
  focusedTemplateId,
  canReturnToEditor,
  onReturnToEditor,
  onCountChanged
}: ImageTemplateLibraryPanelProps) {
  const { t, te } = useI18n();
  const [items, setItems] = useState<ImageTemplateDto[]>([]);
  const [selectedId, setSelectedId] = useState<string>(focusedTemplateId ?? "");
  const [searchQuery, setSearchQuery] = useState("");
  const [nameInput, setNameInput] = useState("");
  const [minScoreDraft, setMinScoreDraft] = useState<number>(0.86);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [capturing, setCapturing] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [diag, setDiag] = useState<TemplateTestFindResultDto | null>(null);
  const [banner, setBanner] = useState<{ kind: "error" | "info" | "success"; text: string } | null>(null);
  const [bannerFading, setBannerFading] = useState(false);
  const appliedFocusIdRef = useRef<string | null>(null);

  useEffect(() => {
    setBannerFading(false);
    if (!banner || banner.kind === "error") return;
    const fadeTimer = window.setTimeout(() => setBannerFading(true), 3400);
    const clearTimer = window.setTimeout(() => {
      setBanner(null);
      setBannerFading(false);
    }, 3800);
    return () => {
      window.clearTimeout(fadeTimer);
      window.clearTimeout(clearTimer);
    };
  }, [banner]);

  async function loadTemplates(preferId?: string | null) {
    setLoading(true);
    try {
      const res = await bridgeCall<{ items: ImageTemplateDto[] }>("template.list");
      const list = Array.isArray(res.items) ? res.items : [];
      setItems(list);
      onCountChanged?.(list.length);
      const targetId =
        preferId && list.some((i) => i.id === preferId)
          ? preferId
          : selectedId && list.some((i) => i.id === selectedId)
            ? selectedId
            : list[0]?.id ?? "";
      setSelectedId(targetId);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errLoad")
      });
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadTemplates(focusedTemplateId);
  }, []);

  useEffect(() => {
    if (!focusedTemplateId) {
      appliedFocusIdRef.current = null;
      return;
    }
    if (appliedFocusIdRef.current === focusedTemplateId) return;
    if (items.some((i) => i.id === focusedTemplateId)) {
      appliedFocusIdRef.current = focusedTemplateId;
      setSelectedId(focusedTemplateId);
      setDiag(null);
      setConfirmDelete(false);
    }
  }, [focusedTemplateId, items]);

  const filteredItems = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    if (!q) return items;
    return items.filter((i) => `${i.name} ${i.appHint}`.toLowerCase().includes(q));
  }, [items, searchQuery]);

  const selected = useMemo(
    () => items.find((i) => i.id === selectedId) ?? items[0] ?? null,
    [items, selectedId]
  );

  useEffect(() => {
    if (selected) {
      setNameInput(selected.name);
      setMinScoreDraft(typeof selected.minScore === "number" ? selected.minScore : 0.86);
    } else {
      setNameInput("");
    }
    setConfirmDelete(false);
  }, [selected?.id, selected?.name, selected?.minScore]);

  function applyUpdatedItems(list?: ImageTemplateDto[], selectId?: string) {
    if (!Array.isArray(list)) return;
    setItems(list);
    onCountChanged?.(list.length);
    if (selectId && list.some((i) => i.id === selectId)) {
      setSelectedId(selectId);
    } else if (!list.some((i) => i.id === selectedId)) {
      setSelectedId(list[0]?.id ?? "");
    }
  }

  async function handleCaptureFreeze(replaceTarget?: ImageTemplateDto) {
    setBusy(true);
    setCapturing(true);
    setBanner(null);
    setDiag(null);
    try {
      const res = await bridgeCall<{ cancelled?: boolean; template?: ImageTemplateDto; items?: ImageTemplateDto[] }>(
        "template.captureFreeze",
        { name: replaceTarget?.name ?? "", replaceId: replaceTarget?.id ?? "" }
      );
      applyUpdatedItems(res.items, !res.cancelled ? res.template?.id : undefined);
      if (!res.cancelled && res.template) {
        setBanner({
          kind: "success",
          text: t(replaceTarget ? "macro.img.noticeUpdated" : "macro.img.noticeSaved", { name: res.template.name })
        });
      }
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errCapture")
      });
    } finally {
      setCapturing(false);
      setBusy(false);
    }
  }

  async function handleImportPng() {
    setBusy(true);
    setBanner(null);
    setDiag(null);
    try {
      const res = await bridgeCall<{ cancelled?: boolean; template?: ImageTemplateDto; items?: ImageTemplateDto[] }>(
        "template.importPng",
        {}
      );
      applyUpdatedItems(res.items, !res.cancelled ? res.template?.id : undefined);
      if (!res.cancelled && res.template) {
        setBanner({ kind: "success", text: t("macro.img.noticeImported", { name: res.template.name }) });
      }
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errImport")
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleUpdatePolicy(patch: Record<string, unknown>, successText?: string) {
    if (!selected) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ items?: ImageTemplateDto[] }>("template.updatePolicy", {
        id: selected.id,
        ...patch
      });
      applyUpdatedItems(res.items, selected.id);
      if (successText) setBanner({ kind: "success", text: successText });
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errSaveSetting")
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleDelete() {
    if (!selected) return;
    setBusy(true);
    setBanner(null);
    setDiag(null);
    try {
      const deletedName = selected.name;
      const res = await bridgeCall<{ items?: ImageTemplateDto[] }>("template.delete", { id: selected.id });
      setConfirmDelete(false);
      applyUpdatedItems(res.items);
      setBanner({ kind: "info", text: t("macro.img.noticeDeleted", { name: deletedName }) });
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errDelete")
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleTestFind() {
    if (!selected) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<TemplateTestFindResultDto>("template.testFind", { id: selected.id });
      setDiag(res);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? te(err.message) : t("macro.img.errTestFind")
      });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div class="targets-shell">
      {/* Üst Başlık Çubuğu */}
      <header class="targets-header">
        <div class="targets-header-left">
          {canReturnToEditor && onReturnToEditor ? (
            <button type="button" class="btn btn--compact" onClick={onReturnToEditor}>
              {t("macro.img.backToMacro")}
            </button>
          ) : null}
          <div class="targets-header-copy">
            <div style={{ display: "flex", alignItems: "center", gap: "6px" }}>
              <h2 class="targets-title">{t("macro.img.title")}</h2>
              <HelpTip
                title={t("macro.img.helpTitle")}
                body={t("macro.img.helpBody")}
              />
            </div>
            <p class="targets-subtitle">{t("macro.img.subtitle")}</p>
          </div>
        </div>

        <div class="targets-header-actions">
          <button type="button" class="btn btn--ghost" disabled={busy} onClick={() => void handleImportPng()}>
            {t("macro.img.importPng")}
          </button>
          <button
            type="button"
            class="btn btn--ghost clip-refresh-icon-btn"
            aria-label={t("macro.img.refresh")}
            title={t("macro.img.refresh")}
            disabled={busy || loading}
            onClick={() => void loadTemplates(selected?.id)}
          >
            <RefreshIcon size={14} />
          </button>
          <button
            type="button"
            class="btn btn--primary"
            disabled={busy}
            onClick={() => void handleCaptureFreeze()}
          >
            {capturing ? t("macro.img.capturingBtn") : t("macro.img.captureBtn")}
          </button>
        </div>
      </header>

      {capturing ? (
        <div class="alert-banner alert-banner--warn" role="status">
          <span>{t("macro.img.captureBanner")}</span>
        </div>
      ) : null}

      {banner ? (
        <div class={`alert-banner alert-banner--${banner.kind} ${bannerFading ? "is-fading" : ""}`} role="status">
          <span>{banner.text}</span>
          <button type="button" class="btn btn--ghost btn--compact" onClick={() => setBanner(null)}>
            ×
          </button>
        </div>
      ) : null}

      {loading && items.length === 0 ? (
        <div class="surface-panel targets-empty-showcase">
          <p class="targets-showcase-copy">{t("macro.img.loading")}</p>
        </div>
      ) : items.length === 0 ? (
        /* Boş Durum Vitrin Sahnesi */
        <section class="surface-panel targets-empty-showcase" aria-label={t("macro.img.overviewAria")}>
          <EmptyShowcaseIllustration />
          <h3 class="targets-showcase-title">{t("macro.img.emptyTitle")}</h3>
          <p class="targets-showcase-copy">{t("macro.img.emptyCopy")}</p>
          <div class="targets-showcase-actions">
            <button
              type="button"
              class="btn btn--primary"
              disabled={busy}
              onClick={() => void handleCaptureFreeze()}
            >
              {t("macro.img.captureBtn")}
            </button>
            <button
              type="button"
              class="btn"
              disabled={busy}
              onClick={() => void handleImportPng()}
            >
              {t("macro.img.importPng")}
            </button>
          </div>
        </section>
      ) : (
        /* 2 Sütunlu Dolu Çalışma Alanı */
        <div class="targets-workbench">
          {/* Sol Sütun: Arama + 2 Sütunlu Hedef Kart Izgarası */}
          <div class="targets-grid-col">
            <input
              type="search"
              class="form-input targets-search"
              placeholder={t("macro.img.searchPlaceholder")}
              value={searchQuery}
              onInput={(e) => setSearchQuery((e.target as HTMLInputElement).value)}
              aria-label={t("macro.img.searchAria")}
            />

            <div class="targets-grid" role="listbox" aria-label={t("macro.img.savedAria")}>
              {filteredItems.map((tpl) => {
                const isSelected = selected?.id === tpl.id;
                return (
                  <button
                    key={tpl.id}
                    type="button"
                    role="option"
                    aria-selected={isSelected}
                    class={`target-card ${isSelected ? "is-selected" : ""}`}
                    onClick={() => {
                      setSelectedId(tpl.id);
                      setDiag(null);
                    }}
                  >
                    <div class="target-card-thumb-wrap">
                      {tpl.previewDataUrl ? (
                        <img class="target-card-thumb" src={tpl.previewDataUrl} alt={tpl.name} />
                      ) : (
                        <span class="target-card-thumb-empty num">
                          {tpl.width}×{tpl.height}
                        </span>
                      )}
                    </div>
                    <div class="target-card-meta">
                      <strong class="target-card-name">{tpl.name}</strong>
                      <span class="target-card-sub num">
                        {tpl.appHint || t("macro.list.anywhere")} · {tpl.width}×{tpl.height}
                      </span>
                    </div>
                  </button>
                );
              })}

              <button
                type="button"
                class="target-card target-card--add"
                disabled={busy}
                onClick={() => void handleCaptureFreeze()}
              >
                <span class="target-card-add-plus" aria-hidden="true">+</span>
                <span class="target-card-add-label">{t("macro.img.newCapture")}</span>
              </button>
            </div>
          </div>

          {/* Sağ Denetçi: 340px */}
          <aside class="surface-panel targets-inspector" aria-label={t("macro.img.inspectorAria")}>
            {!selected ? (
              <div class="tp-empty-note">{t("macro.img.selectPrompt")}</div>
            ) : (
              <>
                <div class="target-preview-stage">
                  {selected.previewDataUrl ? (
                    <img class="target-preview-img" src={selected.previewDataUrl} alt={selected.name} />
                  ) : (
                    <span class="target-card-thumb-empty num">
                      {selected.width}×{selected.height}
                    </span>
                  )}
                  <span class="target-preview-crosshair" aria-hidden="true" />
                </div>

                <div class="form-field">
                  <label class="form-label" for="target-name-input">{t("macro.img.nameLabel")}</label>
                  <div class="target-name-row">
                    <input
                      id="target-name-input"
                      type="text"
                      class="form-input"
                      value={nameInput}
                      disabled={busy}
                      onInput={(e) => setNameInput((e.target as HTMLInputElement).value)}
                    />
                    <button
                      type="button"
                      class="btn btn--compact"
                      disabled={busy || !nameInput.trim() || nameInput.trim() === selected.name}
                      onClick={() => void handleUpdatePolicy({ name: nameInput.trim() }, t("macro.img.nameUpdated"))}
                    >
                      {t("common.save")}
                    </button>
                  </div>
                </div>

                <div class="form-field">
                  <label class="form-label" for="imgtpl-scope">{t("macro.img.scopeLabel")}</label>
                  <select
                    id="imgtpl-scope"
                    class="form-select"
                    value={selected.searchScopeMode}
                    disabled={busy}
                    onChange={(e) =>
                      void handleUpdatePolicy({ searchScopeMode: (e.target as HTMLSelectElement).value })
                    }
                  >
                    <option value="ActiveWindow">{t("macro.img.scopeActiveWindow")}</option>
                    <option value="VirtualDesktop">{t("macro.img.scopeDesktop")}</option>
                    <option value="Quadrant">{t("macro.img.scopeQuadrant")}</option>
                  </select>
                </div>

                {selected.searchScopeMode === "Quadrant" ? (
                  <div class="form-field">
                    <label class="form-label" for="imgtpl-quadrant">{t("macro.img.quadrantLabel")}</label>
                    <select
                      id="imgtpl-quadrant"
                      class="form-select"
                      value={selected.quadrant || "TopLeft"}
                      disabled={busy}
                      onChange={(e) =>
                        void handleUpdatePolicy({ quadrant: (e.target as HTMLSelectElement).value })
                      }
                    >
                      <option value="TopLeft">{t("macro.img.qTopLeft")}</option>
                      <option value="TopRight">{t("macro.img.qTopRight")}</option>
                      <option value="BottomLeft">{t("macro.img.qBottomLeft")}</option>
                      <option value="BottomRight">{t("macro.img.qBottomRight")}</option>
                      <option value="LeftHalf">{t("macro.img.qLeftHalf")}</option>
                      <option value="RightHalf">{t("macro.img.qRightHalf")}</option>
                      <option value="TopHalf">{t("macro.img.qTopHalf")}</option>
                      <option value="BottomHalf">{t("macro.img.qBottomHalf")}</option>
                    </select>
                  </div>
                ) : null}

                <div class="target-sensitivity">
                  <div class="imgtpl-range-head">
                    <label class="form-label" for="imgtpl-minscore">{t("macro.img.sensitivityLabel")}</label>
                    <span class="target-sensitivity-val num">{Math.round(minScoreDraft * 100)}%</span>
                  </div>
                  <input
                    id="imgtpl-minscore"
                    type="range"
                    min={0.5}
                    max={0.99}
                    step={0.01}
                    value={minScoreDraft}
                    disabled={busy}
                    onInput={(e) => setMinScoreDraft(Number((e.target as HTMLInputElement).value))}
                    onChange={(e) =>
                      void handleUpdatePolicy({ minScore: Number((e.target as HTMLInputElement).value) })
                    }
                  />
                  <div class="target-sensitivity-ends">
                    <span>{t("macro.img.flexible")}</span>
                    <span>{t("macro.img.strict")}</span>
                  </div>
                </div>

                <details class="target-advanced">
                  <summary class="target-advanced-summary">{t("macro.img.advanced")}</summary>
                  <div class="target-advanced-body">
                    <div class="form-field">
                      <label class="form-label" for="imgtpl-disamb">{t("macro.img.disambLabel")}</label>
                      <select
                        id="imgtpl-disamb"
                        class="form-select"
                        value={selected.disambiguationMode}
                        disabled={busy}
                        onChange={(e) =>
                          void handleUpdatePolicy({ disambiguationMode: (e.target as HTMLSelectElement).value })
                        }
                      >
                        <option value="NearestToAnchor">{t("macro.img.disambNearest")}</option>
                        <option value="FailOnAmbiguous">{t("macro.img.disambFail")}</option>
                        <option value="HighestScore">{t("macro.img.disambHighest")}</option>
                        <option value="TopMost">{t("macro.img.disambTop")}</option>
                        <option value="BottomMost">{t("macro.img.disambBottom")}</option>
                        <option value="LeftMost">{t("macro.img.disambLeft")}</option>
                        <option value="RightMost">{t("macro.img.disambRight")}</option>
                      </select>
                    </div>

                    <div class="settings-list">
                      <PolicySwitchRow
                        label={t("macro.img.colorGate")}
                        sub={t("macro.img.colorGateSub")}
                        checked={selected.enableColorGate}
                        disabled={busy}
                        onToggle={(v) => void handleUpdatePolicy({ enableColorGate: v })}
                      />
                      <PolicySwitchRow
                        label={t("macro.img.themeInv")}
                        sub={t("macro.img.themeInvSub")}
                        checked={selected.themeInvariant}
                        disabled={busy}
                        onToggle={(v) => void handleUpdatePolicy({ themeInvariant: v })}
                      />
                      <PolicySwitchRow
                        label={t("macro.img.clearType")}
                        sub={t("macro.img.clearTypeSub")}
                        checked={selected.enableClearTypeFilter}
                        disabled={busy}
                        onToggle={(v) => void handleUpdatePolicy({ enableClearTypeFilter: v })}
                      />
                      <PolicySwitchRow
                        label={t("macro.img.multiScale")}
                        sub={t("macro.img.multiScaleSub")}
                        checked={selected.enableMultiScale}
                        disabled={busy}
                        onToggle={(v) => void handleUpdatePolicy({ enableMultiScale: v })}
                      />
                    </div>
                  </div>
                </details>

                <button
                  type="button"
                  class="btn btn--primary target-find-btn"
                  disabled={busy}
                  onClick={() => void handleTestFind()}
                >
                  {busy ? t("macro.img.searching") : t("macro.img.testFind")}
                </button>

                {diag ? (
                  <div class={`tpl-diag-box ${diag.found ? "tpl-diag-box--ok" : "tpl-diag-box--fail"}`} role="status">
                    <div class="tpl-diag-head">
                      <strong>{diag.found ? t("macro.img.found") : t("macro.img.notVisible")}</strong>
                      <span class="tpl-diag-ms num">{diag.elapsedMs.toFixed(0)} ms</span>
                    </div>
                    {!diag.found && diag.reason ? <div class="tpl-diag-reason">{diag.reason}</div> : null}
                    <details class="target-diag-details">
                      <summary>{t("macro.img.details")}</summary>
                      <div class="tpl-diag-grid num">
                        <span>{t("macro.img.stageLabel", { stage: STAGE_LABEL_KEYS[diag.stage] ? t(STAGE_LABEL_KEYS[diag.stage]) : diag.stage })}</span>
                        <span>{t("macro.img.bestScore", { score: diag.bestScore.toFixed(3) })}</span>
                        <span>{t("macro.img.margin", { second: diag.secondBestScore.toFixed(3), margin: diag.secondBestMargin.toFixed(3) })}</span>
                        <span>{t("macro.img.candidates", { count: diag.candidateCount })}</span>
                        <span>
                          {t("macro.img.point", { point: diag.clickX != null && diag.clickY != null ? `${diag.clickX}, ${diag.clickY}` : "—" })}
                        </span>
                      </div>
                    </details>
                  </div>
                ) : null}

                <div class="target-inspector-foot">
                  <button
                    type="button"
                    class="btn btn--compact"
                    disabled={busy}
                    onClick={() => void handleCaptureFreeze(selected)}
                  >
                    {t("macro.img.recapture")}
                  </button>

                  {confirmDelete ? (
                    <div class="macro-inline-confirm">
                      <span>{t("macro.list.deleteConfirm")}</span>
                      <button
                        type="button"
                        class="btn btn--danger btn--compact"
                        disabled={busy}
                        onClick={() => void handleDelete()}
                      >
                        {t("macro.list.yesDelete")}
                      </button>
                      <button
                        type="button"
                        class="btn btn--compact"
                        disabled={busy}
                        onClick={() => setConfirmDelete(false)}
                      >
                        {t("common.cancel")}
                      </button>
                    </div>
                  ) : (
                    <button
                      type="button"
                      class="btn btn--ghost btn--compact"
                      disabled={busy}
                      onClick={() => setConfirmDelete(true)}
                    >
                      {t("macro.list.delete")}
                    </button>
                  )}
                </div>
              </>
            )}
          </aside>
        </div>
      )}
    </div>
  );
}
