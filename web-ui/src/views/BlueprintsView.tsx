import { useEffect, useMemo, useState } from "preact/hooks";
import { bridgeCall } from "../bridge/client";
import { useI18n, type I18nKey } from "../i18n";
import type {
  BlueprintInstallResultDto,
  BlueprintItemDto,
  BlueprintPackInstallResultDto,
  BlueprintSnapshotDto,
  BlueprintTestResultDto,
  BlueprintTriggerDto,
  NavTabId
} from "../bridge/types";

interface BlueprintsViewProps {
  onNavigateTab: (tab: NavTabId) => void;
  onSnapshotChanged?: () => void;
}

interface TriggerChoice {
  key: string;
  labelKey: I18nKey;
  payload: Record<string, unknown>;
}

const PACK_COPY_KEYS: Record<string, { titleKey: I18nKey; summaryKey: I18nKey }> = {
  "pack.background_music": {
    titleKey: "bp.pack.music.title",
    summaryKey: "bp.pack.music.summary"
  },
  "pack.meeting_comms": {
    titleKey: "bp.pack.meeting.title",
    summaryKey: "bp.pack.meeting.summary"
  },
  "pack.windows_gems": {
    titleKey: "bp.pack.windows.title",
    summaryKey: "bp.pack.windows.summary"
  }
};

const QUICK_TRIGGER_CHOICES: TriggerChoice[] = [
  { key: "CornerTap:4", labelKey: "bp.trigger.cornerTap4", payload: { kind: "CornerTap", region: 4, count: 0 } },
  { key: "CornerTap:3", labelKey: "bp.trigger.cornerTap3", payload: { kind: "CornerTap", region: 3, count: 0 } },
  { key: "CornerTap:2", labelKey: "bp.trigger.cornerTap2", payload: { kind: "CornerTap", region: 2, count: 0 } },
  { key: "CornerTap:1", labelKey: "bp.trigger.cornerTap1", payload: { kind: "CornerTap", region: 1, count: 0 } },
  { key: "MultiSwipe:3:Right", labelKey: "bp.trigger.multiSwipe3Right", payload: { kind: "MultiSwipe", fingers: 3, direction: "Right" } },
  { key: "MultiSwipe:3:Left", labelKey: "bp.trigger.multiSwipe3Left", payload: { kind: "MultiSwipe", fingers: 3, direction: "Left" } },
  { key: "MultiSwipe:4:Right", labelKey: "bp.trigger.multiSwipe4Right", payload: { kind: "MultiSwipe", fingers: 4, direction: "Right" } },
  { key: "MultiSwipe:4:Left", labelKey: "bp.trigger.multiSwipe4Left", payload: { kind: "MultiSwipe", fingers: 4, direction: "Left" } },
  { key: "MultiSwipe:4:Down", labelKey: "bp.trigger.multiSwipe4Down", payload: { kind: "MultiSwipe", fingers: 4, direction: "Down" } },
  { key: "MultiTap:3:1", labelKey: "bp.trigger.multiTap3", payload: { kind: "MultiTap", fingers: 3, count: 1 } },
  { key: "MultiTap:4:1", labelKey: "bp.trigger.multiTap4", payload: { kind: "MultiTap", fingers: 4, count: 1 } },
  { key: "RegionTap:1:2", labelKey: "bp.trigger.regionTap1x2", payload: { kind: "RegionTap", region: 1, count: 2 } },
  { key: "RegionTap:2:1", labelKey: "bp.trigger.regionTap2x1", payload: { kind: "RegionTap", region: 2, count: 1 } },
  { key: "RegionTap:3:1", labelKey: "bp.trigger.regionTap3x1", payload: { kind: "RegionTap", region: 3, count: 1 } },
  { key: "RegionHold:6", labelKey: "bp.trigger.regionHold6", payload: { kind: "RegionHold", region: 6, count: 0 } },
  { key: "RegionHold:4", labelKey: "bp.trigger.regionHold4", payload: { kind: "RegionHold", region: 4, count: 0 } }
];

function triggerKeyOf(t: BlueprintTriggerDto | null | undefined): string {
  if (!t) return "";
  if (t.kind === "CornerTap" || t.kind === "RegionHold") return `${t.kind}:${t.region ?? 0}`;
  if (t.kind === "RegionTap") return `RegionTap:${t.region ?? 0}:${t.count ?? 1}`;
  if (t.kind === "MultiTap") return `MultiTap:${t.fingers ?? 3}:${t.count ?? 1}`;
  if (t.kind === "MultiSwipe") return `MultiSwipe:${t.fingers ?? 3}:${t.direction ?? "Right"}`;
  return `${t.kind}:${t.region ?? 0}:${t.count ?? 0}:${t.fingers ?? 0}:${t.direction ?? ""}`;
}

function triggerToPayload(t: BlueprintTriggerDto): Record<string, unknown> {
  return {
    kind: t.kind,
    gestureId: t.gestureId ?? "",
    region: t.region ?? 0,
    count: t.count ?? 0,
    button: t.button ?? "Left",
    edge: t.edge ?? "Left",
    direction: t.direction ?? "Up",
    fingers: t.fingers ?? 0
  };
}

export function BlueprintsView({ onSnapshotChanged }: BlueprintsViewProps) {
  const { t, te } = useI18n();
  const [snapshot, setSnapshot] = useState<BlueprintSnapshotDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ kind: "ok" | "warn" | "err"; text: string } | null>(null);
  const [noticeFading, setNoticeFading] = useState(false);

  const [selectedPackId, setSelectedPackId] = useState<string>("pack.background_music");
  const [drawerBlueprintId, setDrawerBlueprintId] = useState<string | null>(null);

  const [paramValues, setParamValues] = useState<Record<string, string>>({});
  const [triggerChoiceKey, setTriggerChoiceKey] = useState<string>("__recommended__");
  const [conflictMode, setConflictMode] = useState<"alternative" | "overwrite">("alternative");

  const [testingId, setTestingId] = useState<string | null>(null);
  const [testResult, setTestResult] = useState<BlueprintTestResultDto | null>(null);
  const [busyAction, setBusyAction] = useState(false);

  useEffect(() => {
    setNoticeFading(false);
    if (!notice || notice.kind === "err") return;
    const fadeTimer = window.setTimeout(() => setNoticeFading(true), 3400);
    const clearTimer = window.setTimeout(() => {
      setNotice(null);
      setNoticeFading(false);
    }, 3800);
    return () => {
      window.clearTimeout(fadeTimer);
      window.clearTimeout(clearTimer);
    };
  }, [notice]);

  useEffect(() => {
    if (!drawerBlueprintId) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") setDrawerBlueprintId(null);
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [drawerBlueprintId]);

  async function loadSnapshot(reload = false) {
    setLoading(true);
    setError(null);
    try {
      const data = await bridgeCall<BlueprintSnapshotDto>("blueprint.list", { reload });
      setSnapshot(data);
      if (data.packs.length > 0 && !data.packs.some((p) => p.id === selectedPackId)) {
        setSelectedPackId(data.packs[0].id);
      }
    } catch (err: unknown) {
      setError(err instanceof Error ? te(err.message) : t("bp.errLoad"));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadSnapshot(false);
  }, []);

  const activePack = useMemo(
    () => snapshot?.packs.find((p) => p.id === selectedPackId) ?? snapshot?.packs[0] ?? null,
    [snapshot, selectedPackId]
  );

  const packBlueprints = useMemo(() => {
    if (!snapshot || !activePack) return [];
    const byId = new Map(snapshot.blueprints.map((b) => [b.id, b]));
    return activePack.blueprintIds.map((id) => byId.get(id)).filter((b): b is BlueprintItemDto => Boolean(b));
  }, [snapshot, activePack]);

  const drawerBlueprint = useMemo(
    () => (drawerBlueprintId ? snapshot?.blueprints.find((b) => b.id === drawerBlueprintId) ?? null : null),
    [snapshot, drawerBlueprintId]
  );

  function openDrawerFor(bp: BlueprintItemDto) {
    const defaults: Record<string, string> = {};
    for (const p of bp.parameters) {
      defaults[p.key] = bp.currentParams?.[p.key] ?? p.defaultValue;
    }
    setParamValues(defaults);
    setTestResult(null);
    setConflictMode("alternative");
    if (bp.boundTrigger) {
      const boundKey = triggerKeyOf(bp.boundTrigger);
      const existsInQuick = QUICK_TRIGGER_CHOICES.some((c) => c.key === boundKey);
      setTriggerChoiceKey(existsInQuick ? boundKey : "__bound__");
    } else if (bp.recommendedConflict && bp.alternativeTrigger) {
      setTriggerChoiceKey("__alternative__");
    } else {
      setTriggerChoiceKey("__recommended__");
    }
    setDrawerBlueprintId(bp.id);
  }

  function resolveSelectedTriggerPayload(bp: BlueprintItemDto): Record<string, unknown> {
    if (triggerChoiceKey === "__recommended__") {
      return triggerToPayload(bp.recommendedTrigger);
    }
    if (triggerChoiceKey === "__alternative__" && bp.alternativeTrigger) {
      return triggerToPayload(bp.alternativeTrigger);
    }
    if (triggerChoiceKey === "__bound__" && bp.boundTrigger) {
      return triggerToPayload(bp.boundTrigger);
    }
    const quick = QUICK_TRIGGER_CHOICES.find((c) => c.key === triggerChoiceKey);
    return quick ? quick.payload : triggerToPayload(bp.recommendedTrigger);
  }

  async function handleQuickTestRow(bp: BlueprintItemDto) {
    if (testingId) return;
    setTestingId(bp.id);
    setNotice(null);
    const defaults: Record<string, string> = {};
    for (const p of bp.parameters) {
      defaults[p.key] = bp.currentParams?.[p.key] ?? p.defaultValue;
    }
    try {
      const res = await bridgeCall<BlueprintTestResultDto>("blueprint.test", {
        blueprintId: bp.id,
        params: defaults
      });
      setNotice({
        kind: res.ok ? "ok" : "warn",
        text: res.message ? te(res.message) : (res.ok ? t("bp.noticeTestOk", { title: bp.title }) : t("bp.noticeTestFail", { title: bp.title }))
      });
    } catch (err: unknown) {
      setNotice({ kind: "err", text: err instanceof Error ? te(err.message) : t("bp.errTest") });
    } finally {
      setTestingId(null);
    }
  }

  async function handleTestDrawerBlueprint() {
    if (!drawerBlueprint || testingId) return;
    setTestingId(drawerBlueprint.id);
    setTestResult(null);
    try {
      const res = await bridgeCall<BlueprintTestResultDto>("blueprint.test", {
        blueprintId: drawerBlueprint.id,
        params: paramValues
      });
      setTestResult({ ...res, message: te(res.message) });
    } catch (err: unknown) {
      setTestResult({
        ok: false,
        status: "Failed",
        message: err instanceof Error ? te(err.message) : t("bp.errTest")
      });
    } finally {
      setTestingId(null);
    }
  }

  async function handleInstallBlueprint() {
    if (!drawerBlueprint || busyAction) return;
    setBusyAction(true);
    setNotice(null);
    try {
      const res = await bridgeCall<BlueprintInstallResultDto>("blueprint.install", {
        blueprintId: drawerBlueprint.id,
        params: paramValues,
        trigger: resolveSelectedTriggerPayload(drawerBlueprint),
        conflictMode
      });
      setSnapshot(res.snapshot);
      onSnapshotChanged?.();
      if (res.skipped) {
        setNotice({ kind: "warn", text: res.reason ? te(res.reason) : t("bp.noticeSkipped") });
      } else {
        setNotice({
          kind: "ok",
          text: t("bp.noticeBound", { title: drawerBlueprint.title, trigger: res.triggerLabel ?? t("bp.noticeTriggerAssigned") })
        });
        setDrawerBlueprintId(null);
      }
    } catch (err: unknown) {
      setNotice({ kind: "err", text: err instanceof Error ? te(err.message) : t("bp.errInstall") });
    } finally {
      setBusyAction(false);
    }
  }

  async function handleUninstallBlueprint() {
    if (!drawerBlueprint || busyAction) return;
    setBusyAction(true);
    setNotice(null);
    try {
      const res = await bridgeCall<{ snapshot: BlueprintSnapshotDto }>("blueprint.uninstall", {
        blueprintId: drawerBlueprint.id
      });
      setSnapshot(res.snapshot);
      onSnapshotChanged?.();
      setNotice({ kind: "ok", text: t("bp.noticeRemoved", { title: drawerBlueprint.title }) });
      setDrawerBlueprintId(null);
    } catch (err: unknown) {
      setNotice({ kind: "err", text: err instanceof Error ? te(err.message) : t("bp.errRemove") });
    } finally {
      setBusyAction(false);
    }
  }

  async function handleInstallPack() {
    if (!activePack || busyAction) return;
    setBusyAction(true);
    setNotice(null);
    try {
      const res = await bridgeCall<BlueprintPackInstallResultDto>("blueprint.installPack", {
        packId: activePack.id,
        conflictMode: "alternative"
      });
      setSnapshot(res.snapshot);
      onSnapshotChanged?.();
      const packKeys = PACK_COPY_KEYS[activePack.id];
      const title = packKeys ? t(packKeys.titleKey) : activePack.title;
      setNotice({
        kind: "ok",
        text: res.skippedCount > 0
          ? t("bp.noticePackInstalledWithSkipped", { title, count: res.installedCount, skipped: res.skippedCount })
          : t("bp.noticePackInstalled", { title, count: res.installedCount })
      });
    } catch (err: unknown) {
      setNotice({ kind: "err", text: err instanceof Error ? te(err.message) : t("bp.errInstallPack") });
    } finally {
      setBusyAction(false);
    }
  }

  async function handleUninstallPack() {
    if (!activePack || busyAction) return;
    setBusyAction(true);
    setNotice(null);
    try {
      const res = await bridgeCall<{ removedCount: number; snapshot: BlueprintSnapshotDto }>(
        "blueprint.uninstallPack",
        { packId: activePack.id }
      );
      setSnapshot(res.snapshot);
      onSnapshotChanged?.();
      const packKeys = PACK_COPY_KEYS[activePack.id];
      const title = packKeys ? t(packKeys.titleKey) : activePack.title;
      setNotice({
        kind: "ok",
        text: t("bp.noticePackRemoved", { count: res.removedCount, title })
      });
    } catch (err: unknown) {
      setNotice({ kind: "err", text: err instanceof Error ? te(err.message) : t("bp.errRemovePack") });
    } finally {
      setBusyAction(false);
    }
  }

  if (loading && !snapshot) {
    return (
      <div class="bp-empty">
        <span>{t("bp.loading")}</span>
      </div>
    );
  }

  if (error) {
    return (
      <div class="bp-empty">
        <p class="bp-error-text">{error}</p>
        <button type="button" class="btn" onClick={() => void loadSnapshot(true)}>
          {t("bp.retry")}
        </button>
      </div>
    );
  }

  const activePackCopy = activePack ? PACK_COPY_KEYS[activePack.id] : null;
  const activePackTitle = activePackCopy ? t(activePackCopy.titleKey) : (activePack?.title ?? "");
  const activePackSummary = activePackCopy ? t(activePackCopy.summaryKey) : (activePack?.subtitle ?? "");

  return (
    <div class="bp-shell">
      <div class="bp-split-layout">
        {/* Sol Dikey Paket Rayı */}
        <aside class="bp-pack-rail" aria-label={t("bp.readyPacksAria")}>
          <div class="bp-rail-label">{t("bp.packsHeading")}</div>
          <div class="bp-rail-list" role="tablist" aria-orientation="vertical">
            {snapshot?.packs.map((pack) => {
              const active = pack.id === activePack?.id;
              const pKeys = PACK_COPY_KEYS[pack.id];
              const label = pKeys ? t(pKeys.titleKey) : pack.title;
              return (
                <button
                  key={pack.id}
                  type="button"
                  role="tab"
                  aria-selected={active}
                  class={`bp-rail-item ${active ? "is-active" : ""}`}
                  onClick={() => {
                    setSelectedPackId(pack.id);
                    setNotice(null);
                  }}
                >
                  <span class="bp-rail-title">{label}</span>
                  <span class="bp-rail-count num">
                    {pack.installedCount}/{pack.blueprintIds.length}
                  </span>
                </button>
              );
            })}
          </div>
        </aside>

        {/* Sağ Ana Sütun: Paket Başlığı + Tek Sütun Satır Listesi */}
        <section class="surface-panel bp-main-col" aria-label={activePackTitle}>
          {activePack && (
            <div class="bp-main-head">
              <div class="bp-main-copy">
                <h2 class="bp-main-title">{activePackTitle}</h2>
                <p class="bp-main-summary">{activePackSummary}</p>
              </div>
              <div class="bp-pack-header-actions">
                {activePack.installedCount > 0 && (
                  <button
                    type="button"
                    class="btn"
                    disabled={busyAction}
                    onClick={() => void handleUninstallPack()}
                  >
                    {t("bp.removePack")}
                  </button>
                )}
                <button
                  type="button"
                  class="btn btn--primary"
                  disabled={busyAction}
                  onClick={() => void handleInstallPack()}
                >
                  {t("bp.installPack")}
                </button>
              </div>
            </div>
          )}

          {notice && (
            <div class={`bp-banner bp-banner--${notice.kind} ${noticeFading ? "is-fading" : ""}`} role="status">
              <span>{notice.text}</span>
              <button
                type="button"
                class="bp-banner-close"
                onClick={() => setNotice(null)}
                aria-label={t("bp.dismissNoticeAria")}
              >
                ×
              </button>
            </div>
          )}

          <div class="bp-row-list" role="list">
            {packBlueprints.map((bp) => {
              const isTesting = testingId === bp.id;
              return (
                <div key={bp.id} class={`bp-item-row ${bp.installed ? "is-installed" : ""}`} role="listitem">
                  <div class="bp-item-copy">
                    <div class="bp-item-title-line">
                      <span class="bp-item-title">{bp.title}</span>
                      {bp.installed && bp.boundTriggerLabel ? (
                        <span class="bp-trigger-inline">· {bp.boundTriggerLabel}</span>
                      ) : null}
                    </div>
                    <p class="bp-item-summary">{bp.summary}</p>
                  </div>
                  <div class="bp-item-actions">
                    <button
                      type="button"
                      class="btn btn--compact"
                      disabled={isTesting}
                      onClick={() => void handleQuickTestRow(bp)}
                    >
                      {isTesting ? t("bp.testing") : t("bp.test")}
                    </button>
                    <button
                      type="button"
                      class={bp.installed ? "btn btn--compact" : "btn btn--primary btn--compact"}
                      onClick={() => openDrawerFor(bp)}
                    >
                      {bp.installed ? t("bp.edit") : t("bp.bind")}
                    </button>
                  </div>
                </div>
              );
            })}
          </div>
        </section>
      </div>

      {/* Üzerine Binen Sağ Bağlama Çekmecesi */}
      {drawerBlueprint && (
        <div
          class="bp-drawer-backdrop"
          onClick={(e) => {
            if (e.target === e.currentTarget) setDrawerBlueprintId(null);
          }}
        >
          <aside class="bp-drawer" role="dialog" aria-modal="true" aria-label={drawerBlueprint.title}>
            <div class="bp-drawer-head">
              <div>
                <h3 class="bp-drawer-title">{drawerBlueprint.title}</h3>
                <p class="bp-drawer-sub">{t("bp.drawerSub")}</p>
              </div>
              <button
                type="button"
                class="tp-hybrid-modal-close"
                aria-label={t("bp.closeDrawerAria")}
                onClick={() => setDrawerBlueprintId(null)}
              >
                ×
              </button>
            </div>

            <div class="bp-drawer-body">
              {drawerBlueprint.parameters.length > 0 && (
                <div class="bp-drawer-section">
                  <div class="bp-drawer-section-title">{t("bp.options")}</div>
                  <div class="bp-params">
                    {drawerBlueprint.parameters.map((param) => {
                      const currentVal = paramValues[param.key] ?? param.defaultValue;
                      if (param.type === "Boolean") {
                        const checked = currentVal !== "false";
                        return (
                          <label key={param.key} class="bp-param-toggle">
                            <span>{param.label}</span>
                            <input
                              type="checkbox"
                              checked={checked}
                              onChange={(e) =>
                                setParamValues((prev) => ({
                                  ...prev,
                                  [param.key]: (e.currentTarget as HTMLInputElement).checked ? "true" : "false"
                                }))
                              }
                            />
                          </label>
                        );
                      }
                      if (param.type === "NumberRange") {
                        return (
                          <div key={param.key} class="bp-param-field">
                            <div class="bp-param-label-row">
                              <label htmlFor={`bp-param-${param.key}`}>{param.label}</label>
                              <span class="bp-param-value num">
                                {currentVal}
                                {param.unit ? ` ${param.unit}` : ""}
                              </span>
                            </div>
                            <input
                              id={`bp-param-${param.key}`}
                              type="range"
                              min={param.min ?? 0}
                              max={param.max ?? 100}
                              step={param.step ?? 5}
                              value={currentVal}
                              onInput={(e) =>
                                setParamValues((prev) => ({
                                  ...prev,
                                  [param.key]: (e.currentTarget as HTMLInputElement).value
                                }))
                              }
                            />
                          </div>
                        );
                      }
                      return (
                        <div key={param.key} class="bp-param-field">
                          <label htmlFor={`bp-param-${param.key}`}>{param.label}</label>
                          <select
                            id={`bp-param-${param.key}`}
                            class="bp-select"
                            value={currentVal}
                            onChange={(e) =>
                              setParamValues((prev) => ({
                                ...prev,
                                [param.key]: (e.currentTarget as HTMLSelectElement).value
                              }))
                            }
                          >
                            {(param.options ?? []).map((opt) => (
                              <option key={opt.value} value={opt.value}>
                                {opt.label}
                              </option>
                            ))}
                          </select>
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}

              <div class="bp-drawer-section">
                <div class="bp-drawer-section-title">{t("bp.stepTrigger")}</div>
                <select
                  id="bp-trigger-select"
                  class="bp-select"
                  aria-label={t("bp.triggerGestureAria")}
                  value={triggerChoiceKey}
                  onChange={(e) => setTriggerChoiceKey((e.currentTarget as HTMLSelectElement).value)}
                >
                  {drawerBlueprint.boundTrigger && (
                    <option value="__bound__">
                      {t("bp.triggerCurrent", { label: drawerBlueprint.boundTriggerLabel ?? "" })}
                    </option>
                  )}
                  <option value="__recommended__">
                    {t("bp.triggerRecommended", { label: drawerBlueprint.recommendedTrigger.displayLabel })}
                    {drawerBlueprint.recommendedConflict ? t("bp.triggerBusy") : ""}
                  </option>
                  {drawerBlueprint.recommendedConflict && drawerBlueprint.alternativeTrigger && (
                    <option value="__alternative__">
                      {t("bp.triggerAlternative", { label: drawerBlueprint.alternativeTrigger.displayLabel })}
                    </option>
                  )}
                  <optgroup label={t("bp.otherTriggers")}>
                    {QUICK_TRIGGER_CHOICES.map((choice) => (
                      <option key={choice.key} value={choice.key}>
                        {t(choice.labelKey)}
                      </option>
                    ))}
                  </optgroup>
                </select>

                {drawerBlueprint.recommendedConflict && triggerChoiceKey === "__recommended__" && (
                  <div class="bp-conflict-box">
                    <span>{t("bp.conflictText")}</span>
                    <div class="bp-conflict-modes">
                      <label>
                        <input
                          type="radio"
                          name="bp-conflict"
                          checked={conflictMode === "alternative"}
                          onChange={() => setConflictMode("alternative")}
                        />
                        <span>{t("bp.conflictAlternative")}</span>
                      </label>
                      <label>
                        <input
                          type="radio"
                          name="bp-conflict"
                          checked={conflictMode === "overwrite"}
                          onChange={() => setConflictMode("overwrite")}
                        />
                        <span>{t("bp.conflictOverwrite")}</span>
                      </label>
                    </div>
                  </div>
                )}
              </div>

              <div class="bp-drawer-section">
                <div class="bp-drawer-section-title">{t("bp.stepQuickTest")}</div>
                <button
                  type="button"
                  class="btn"
                  disabled={testingId === drawerBlueprint.id}
                  onClick={() => void handleTestDrawerBlueprint()}
                >
                  {testingId === drawerBlueprint.id ? t("bp.testing") : t("bp.testNow")}
                </button>
                {testResult && (
                  <div class={`bp-test-result ${testResult.ok ? "is-ok" : "is-err"}`}>
                    {testResult.message}
                  </div>
                )}
              </div>
            </div>

            <div class="bp-drawer-foot">
              <div class="bp-drawer-foot-left">
                <button
                  type="button"
                  class="btn btn--ghost"
                  disabled={busyAction}
                  onClick={() => setDrawerBlueprintId(null)}
                >
                  {t("common.cancel")}
                </button>
                {drawerBlueprint.installed && (
                  <button
                    type="button"
                    class="btn btn--danger btn--compact"
                    disabled={busyAction}
                    onClick={() => void handleUninstallBlueprint()}
                  >
                    {t("bp.removePack")}
                  </button>
                )}
              </div>
              <button
                type="button"
                class="btn btn--primary"
                disabled={busyAction}
                onClick={() => void handleInstallBlueprint()}
              >
                {drawerBlueprint.installed ? t("bp.updateBtn") : t("bp.saveAndBindBtn")}
              </button>
            </div>
          </aside>
        </div>
      )}
    </div>
  );
}
