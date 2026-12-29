import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall } from "../bridge/client";
import type { FailureBundleSummaryDto, LogsSnapshotDto, TraceRowDto } from "../bridge/types";
import { CurvedForwardArrowIcon, FilterIcon, FolderIcon } from "../components/Icons";
import { useI18n } from "../i18n";

interface DiagnosticsViewProps {
  onOpenLogsFolder: () => void;
}

const TRACE_CATEGORIES = ["Input", "Trigger", "Resolution", "Editor", "Execution", "Other"];
const DEFAULT_CATS = [true, true, true, true, true, true];

function getLocalDatePrefix(): string {
  const d = new Date();
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, "0");
  const day = String(d.getDate()).padStart(2, "0");
  return `${y}-${m}-${day}`;
}

function parseBundleEpochMs(raw?: string): number | null {
  if (!raw) return null;
  const m = raw.trim().match(/^(\d{4})-(\d{2})-(\d{2})\s+(\d{2}):(\d{2}):(\d{2})/);
  if (!m) return null;
  return new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]), Number(m[4]), Number(m[5]), Number(m[6])).getTime();
}

function parseLogTimeMs(raw?: string): number | null {
  if (!raw) return null;
  const m = raw.trim().match(/(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,3}))?/);
  if (!m) return null;
  const ms = m[4] ? Number(m[4].padEnd(3, "0")) : 0;
  return ((Number(m[1]) * 60 + Number(m[2])) * 60 + Number(m[3])) * 1000 + ms;
}

function buildRowKeys(rows: TraceRowDto[]): string[] {
  const counts = new Map<string, number>();
  return rows.map((row) => {
    const base = `${row.time}|${row.level}|${row.area}|${row.stage}|${row.group}|${row.message}|${row.data}`;
    const n = (counts.get(base) ?? 0) + 1;
    counts.set(base, n);
    return n === 1 ? base : `${base}#${n}`;
  });
}

export function DiagnosticsView({ onOpenLogsFolder }: DiagnosticsViewProps) {
  const { t, te } = useI18n();
  const [traceCats, setTraceCats] = useState<boolean[]>(DEFAULT_CATS);
  const [warningsOnly, setWarningsOnly] = useState(false);
  const [traceQuery, setTraceQuery] = useState("");
  const [tracePaused, setTracePaused] = useState(false);
  const [filterOpen, setFilterOpen] = useState(false);
  const [logs, setLogs] = useState<LogsSnapshotDto | null>(null);
  const [expandedRowKey, setExpandedRowKey] = useState<string | null>(null);
  const [errorBanner, setErrorBanner] = useState<string | null>(null);
  const filterAnchorRef = useRef<HTMLDivElement | null>(null);

  const activeFilterCount = useMemo(() => {
    const uncheckedCats = traceCats.filter((v) => !v).length;
    return uncheckedCats + (warningsOnly ? 1 : 0);
  }, [traceCats, warningsOnly]);

  const hasCustomFilters = activeFilterCount > 0;

  async function loadLogs(cats = traceCats, warn = warningsOnly, q = traceQuery) {
    try {
      const res = await bridgeCall<LogsSnapshotDto>("logs.snapshot", {
        categories: cats,
        warningsOnly: warn,
        query: q,
        limit: 250
      });
      setLogs(res);
      setErrorBanner(null);
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : "Could not read log stream.");
    }
  }

  useEffect(() => {
    void loadLogs(traceCats, warningsOnly, traceQuery);
    if (tracePaused) return;
    const timer = window.setInterval(() => {
      void loadLogs(traceCats, warningsOnly, traceQuery);
    }, 1500);
    return () => window.clearInterval(timer);
  }, [tracePaused, traceCats, warningsOnly, traceQuery]);

  useEffect(() => {
    if (!filterOpen) return;
    const onMouseDown = (ev: MouseEvent) => {
      const target = ev.target as Node | null;
      if (filterAnchorRef.current && target && !filterAnchorRef.current.contains(target)) {
        setFilterOpen(false);
      }
    };
    const onKeyDown = (ev: KeyboardEvent) => {
      if (ev.key === "Escape") {
        setFilterOpen(false);
      }
    };
    document.addEventListener("mousedown", onMouseDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("mousedown", onMouseDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [filterOpen]);

  async function handleClearLogs() {
    try {
      await bridgeCall("logs.clearView");
      setExpandedRowKey(null);
      await loadLogs(traceCats, warningsOnly, traceQuery);
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : "Could not clear log view.");
    }
  }

  function handleResetFilters() {
    setWarningsOnly(false);
    setTraceCats(DEFAULT_CATS);
  }

  const rowKeys = useMemo(() => buildRowKeys(logs?.rows ?? []), [logs?.rows]);

  const { todayBundles, olderBundles } = useMemo(() => {
    const all = logs?.failureBundles ?? [];
    const q = traceQuery.trim().toLowerCase();
    const filtered = q
      ? all.filter((b) =>
          [b.macroName, b.macroId, b.primaryHint, b.message]
            .filter(Boolean)
            .some((field) => field.toLowerCase().includes(q))
        )
      : all;
    const todayPrefix = getLocalDatePrefix();
    const today: FailureBundleSummaryDto[] = [];
    const older: FailureBundleSummaryDto[] = [];
    for (const b of filtered) {
      if ((b.capturedLocal || "").startsWith(todayPrefix)) {
        today.push(b);
      } else {
        older.push(b);
      }
    }
    return { todayBundles: today, olderBundles: older };
  }, [logs?.failureBundles, traceQuery]);

  function renderBundleList(list: FailureBundleSummaryDto[], keyPrefix: string) {
    const out: preact.JSX.Element[] = [];
    let prevMs: number | null = null;
    let prevDate = "";
    for (const b of list) {
      const curDate = (b.capturedLocal || "").slice(0, 10);
      const curMs = parseBundleEpochMs(b.capturedLocal);
      const needSep =
        prevMs !== null &&
        (curDate !== prevDate || (curMs !== null && Math.abs(prevMs - curMs) > 5 * 60 * 1000));
      if (needSep) {
        out.push(
          <div key={`${keyPrefix}-sep-${b.folderName}`} class="diag-time-sep" role="separator">
            <span>{(b.capturedLocal || "").slice(0, 16)}</span>
          </div>
        );
      }
      out.push(renderFailureBundleRow(b));
      prevMs = curMs;
      prevDate = curDate;
    }
    return out;
  }

  function renderFailureBundleRow(b: FailureBundleSummaryDto) {
    return (
      <div
        key={`bundle-${b.folderName}`}
        class="diag-line diag-line--bundle"
        data-level="error"
        data-expandable="false"
      >
        <div class="diag-bundle-layout">
          <div class="diag-bundle-body">
            <div class="diag-bundle-head">
              <span class="diag-time num">{b.capturedLocal}</span>
              <span class="logs-lvl logs-lvl--error">ERROR</span>
              <strong class="diag-bundle-name">{b.macroName || b.macroId}</strong>
              {b.hasScreenshot ? <span class="diag-file-pill">PNG</span> : null}
              {b.hasUiaSummary ? <span class="diag-file-pill">UIA</span> : null}
            </div>
            <div class="diag-bundle-hint">{b.primaryHint || b.message}</div>
          </div>
          <button
            type="button"
            class="diag-redirect-btn"
            onClick={() => void bridgeCall("logs.openFailureBundle", { folderName: b.folderName })}
          >
            <span>{t("diag.openFolder")}</span>
            <CurvedForwardArrowIcon size={14} />
          </button>
        </div>
      </div>
    );
  }

  const hasRows = Boolean(logs && logs.rows.length > 0);
  const hasBundles = todayBundles.length > 0 || olderBundles.length > 0;
  const showFooter = Boolean(
    logs?.currentFile || tracePaused || (logs && logs.writeFailures > 0)
  );

  return (
    <section class="surface-panel diag-console" aria-label={t("diag.aria")}>
      {/* Tek Satır Filtre & Eylem Çubuğu */}
      <div class="diag-toolbar">
        <div class="diag-toolbar-left">
          <div class="diag-filter-anchor" ref={filterAnchorRef}>
            <button
              type="button"
              class={hasCustomFilters || filterOpen ? "btn btn--compact diag-filter-trigger is-active" : "btn btn--compact diag-filter-trigger"}
              aria-haspopup="true"
              aria-expanded={filterOpen}
              onClick={() => setFilterOpen((open) => !open)}
            >
              <FilterIcon size={14} />
              <span>{t("diag.filter")}</span>
              {hasCustomFilters ? (
                <span class="diag-filter-badge num">{activeFilterCount}</span>
              ) : null}
            </button>

            {filterOpen ? (
              <div class="diag-filter-popover" role="dialog" aria-label={t("diag.filtersAria")}>
                <label class="diag-filter-check">
                  <input
                    type="checkbox"
                    checked={warningsOnly}
                    onChange={(e) => setWarningsOnly((e.target as HTMLInputElement).checked)}
                  />
                  <span>{t("diag.warningsOnly")}</span>
                </label>

                <div class="diag-filter-divider" />

                <div class="diag-filter-list" role="group" aria-label={t("diag.categoriesAria")}>
                  {TRACE_CATEGORIES.map((label, idx) => (
                    <label key={label} class="diag-filter-check">
                      <input
                        type="checkbox"
                        checked={traceCats[idx]}
                        onChange={() =>
                          setTraceCats((prev) => prev.map((v, i) => (i === idx ? !v : v)))
                        }
                      />
                      <span>{t(`diag.cat.${idx}` as Parameters<typeof t>[0])}</span>
                    </label>
                  ))}
                </div>

                {hasCustomFilters ? (
                  <>
                    <div class="diag-filter-divider" />
                    <button
                      type="button"
                      class="btn btn--ghost btn--compact diag-filter-reset"
                      onClick={handleResetFilters}
                    >
                      {t("diag.resetFilters")}
                    </button>
                  </>
                ) : null}
              </div>
            ) : null}
          </div>

          <input
            type="search"
            class="form-input diag-search"
            placeholder={t("diag.searchPlaceholder")}
            value={traceQuery}
            onInput={(e) => setTraceQuery((e.target as HTMLInputElement).value)}
            aria-label={t("diag.searchAria")}
          />
        </div>

        <div class="diag-controls">
          <button
            type="button"
            class={tracePaused ? "btn btn--warn btn--compact" : "btn btn--compact"}
            onClick={() => setTracePaused((p) => !p)}
          >
            {tracePaused ? t("diag.resume") : t("diag.pause")}
          </button>

          <button type="button" class="btn btn--compact" onClick={() => void handleClearLogs()}>
            {t("diag.clearView")}
          </button>

          <button type="button" class="btn btn--compact" onClick={onOpenLogsFolder}>
            <FolderIcon size={13} />
            <span>{t("diag.openFolder")}</span>
          </button>
        </div>
      </div>

      {errorBanner ? (
        <div class="alert-banner alert-banner--error" role="alert">
          <span>{te(errorBanner)}</span>
          <button type="button" class="btn btn--ghost" onClick={() => setErrorBanner(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      {/* Renkli seviye şeritli canlı günlük akışı */}
      <div class="diag-stream" role="log" aria-live="polite">
        {!hasRows && !hasBundles ? (
          <div class="diag-empty">
            {t("diag.empty")}
          </div>
        ) : (
          <>
            {renderBundleList(todayBundles, "today")}

            {todayBundles.length > 0 && hasRows ? (
              <div class="diag-time-sep" role="separator">
                <span>{t("diag.liveStream")}</span>
              </div>
            ) : null}

            {logs?.rows.map((row, idx) => {
              const rowKey = rowKeys[idx];
              const isOpen = expandedRowKey === rowKey;
              const levelLower = (row.level || "info").toLowerCase();
              const isError = levelLower === "error";
              const hasData = Boolean(row.data && row.data.trim().length > 0);
              const prevRow = idx > 0 ? logs.rows[idx - 1] : null;
              const curTimeMs = parseLogTimeMs(row.time);
              const prevTimeMs = prevRow ? parseLogTimeMs(prevRow.time) : null;
              const groupChanged = Boolean(prevRow && (prevRow.group || "") !== (row.group || ""));
              const timeGap =
                curTimeMs !== null && prevTimeMs !== null && Math.abs(prevTimeMs - curTimeMs) > 2000;
              const hasGap = idx > 0 && (groupChanged || timeGap);
              const lineClass = `${isError ? "diag-line diag-line--error" : "diag-line"}${hasGap ? " diag-line--gap" : ""}`;
              return (
                <div
                  key={rowKey}
                  class={lineClass}
                  data-level={levelLower}
                  data-expandable={hasData ? "true" : "false"}
                  onClick={() => {
                    if (hasData) setExpandedRowKey(isOpen ? null : rowKey);
                  }}
                >
                  {isError ? (
                    <div class="diag-bundle-layout">
                      <div class="diag-bundle-body">
                        <div class="diag-bundle-head">
                          <span class="diag-time num">{row.time}</span>
                          <span class="logs-lvl logs-lvl--error">ERROR</span>
                          <span class="diag-stage">
                            {row.area}
                            {row.stage ? ` · ${row.stage}` : ""}
                          </span>
                          {row.group ? <span class="diag-group">{row.group}</span> : null}
                        </div>
                        <div class="diag-bundle-hint">{row.message}</div>
                      </div>
                      <button
                        type="button"
                        class="diag-redirect-btn"
                        onClick={(ev) => {
                          ev.stopPropagation();
                          onOpenLogsFolder();
                        }}
                      >
                        <span>Open folder</span>
                        <CurvedForwardArrowIcon size={14} />
                      </button>
                    </div>
                  ) : (
                    <div class="diag-line-main">
                      <span class="diag-time num">{row.time}</span>
                      <span class={`logs-lvl logs-lvl--${levelLower}`}>
                        {levelLower === "warn" ? "WARN" : "INFO"}
                      </span>
                      <span class="diag-stage">
                        {row.area}
                        {row.stage ? ` · ${row.stage}` : ""}
                      </span>
                      <span class="diag-msg">{row.message}</span>
                      {row.group ? <span class="diag-group">{row.group}</span> : null}
                    </div>
                  )}

                  {isOpen && hasData ? <pre class="diag-json">{row.data}</pre> : null}
                </div>
              );
            })}

            {olderBundles.length > 0 && (todayBundles.length > 0 || hasRows) ? (
              <div class="diag-time-sep" role="separator">
                <span>{t("diag.earlier")}</span>
              </div>
            ) : null}
            {renderBundleList(olderBundles, "older")}
          </>
        )}
      </div>

      {showFooter ? (
        <div class="diag-footer">
          <span class="diag-footer-path" title={logs?.currentFile || undefined}>
            {logs?.currentFile || ""}
          </span>
          <div class="diag-footer-badges">
            {tracePaused ? <span class="diag-paused-pill">{t("diag.pausedPill")}</span> : null}
            {logs && logs.writeFailures > 0 ? (
              <span class="macro-step-badge macro-step-badge-warn">
                {t("diag.writeErrors", { count: logs.writeFailures })}
              </span>
            ) : null}
          </div>
        </div>
      ) : null}
    </section>
  );
}
