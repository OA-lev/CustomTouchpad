import { useI18n } from "../../i18n";
import type { StageSnapshot, StageTemplateKind } from "./exampleTypes";

interface ExampleStagesProps {
  template: StageTemplateKind;
  snapshot: StageSnapshot;
}

interface TableRowData {
  label: string;
  detail: string;
  metric: string;
  status: string;
  highlight?: boolean;
}

function TableWindowScene({
  scene,
  crosshairActive,
  cursorClicking
}: {
  scene: Record<string, unknown>;
  crosshairActive?: boolean;
  cursorClicking?: boolean;
}) {
  const { t } = useI18n();
  const headerTitle = String(scene.headerTitle ?? t("ex.defaultTable"));
  const toolbarButton = String(scene.toolbarButton ?? t("ex.defaultRefresh"));
  const toolbarActive = Boolean(scene.toolbarActive);
  const refreshing = Boolean(scene.refreshing);
  const activeRow = typeof scene.activeRow === "number" ? scene.activeRow : -1;
  const rows = Array.isArray(scene.rows) ? (scene.rows as TableRowData[]) : [];
  const handoffCta = typeof scene.handoffCta === "string" ? scene.handoffCta : null;
  const lockTarget = Boolean(toolbarActive && crosshairActive);

  return (
    <div class="ex-wf ex-wf-table">
      <div class="ex-wf-bar">
        <span class="ex-wf-bar-title">{headerTitle}</span>
        <span class={`ex-wf-action ${toolbarActive ? "is-active" : ""}`}>
          {toolbarButton}
          {lockTarget ? (
            <>
              <span class="ex-crosshair ex-action-crosshair" aria-hidden="true">
                <i class="ex-corner ex-corner--tl" />
                <i class="ex-corner ex-corner--tr" />
                <i class="ex-corner ex-corner--bl" />
                <i class="ex-corner ex-corner--br" />
              </span>
              <span class={`ex-cursor ex-action-cursor ${cursorClicking ? "is-clicking" : ""}`} aria-hidden="true">
                <svg width="16" height="16" viewBox="0 0 16 16">
                  <path d="M2 1.5 L2 13 L5.4 9.8 L8.1 14.5 L9.8 13.6 L7.2 9 L12 8.8 Z" />
                </svg>
                {cursorClicking ? <span class="ex-cursor-ring" /> : null}
              </span>
            </>
          ) : null}
        </span>
      </div>
      <div class={`ex-wf-rows ${refreshing ? "is-refreshing" : ""}`}>
        {rows.map((row, idx) => {
          const isRowActive = idx === activeRow || Boolean(row.highlight && activeRow === -1);
          return (
            <div key={row.label} class={`ex-wf-row ${isRowActive ? "is-active" : ""} ${row.highlight ? "is-highlight" : ""}`}>
              <span class="ex-wf-cell-mono">{row.label}</span>
              <span class="ex-wf-cell-main">{row.detail}</span>
              <span class="ex-wf-cell-metric num">{row.metric}</span>
              <span class="ex-wf-cell-status">{handoffCta && idx === activeRow ? handoffCta : row.status}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}

function ClipboardPipeScene({ scene }: { scene: Record<string, unknown> }) {
  const { t } = useI18n();
  const topLabel = String(scene.topLabel ?? t("ex.defaultClipIn"));
  const topText = String(scene.topText ?? "");
  const lensLabel = String(scene.lensLabel ?? t("ex.defaultTransform"));
  const lensActive = Boolean(scene.lensActive);
  const bottomLabel = String(scene.bottomLabel ?? t("ex.defaultClipOut"));
  const bottomText = String(scene.bottomText ?? "");
  const bottomActive = Boolean(scene.bottomActive);

  return (
    <div class="ex-wf ex-wf-pipe">
      <div class="ex-pipe-slot">
        <span class="ex-pipe-label">{topLabel}</span>
        <pre class="ex-pipe-content">{topText || "—"}</pre>
      </div>
      <div class="ex-pipe-connector" aria-hidden="true" />
      <div class={`ex-pipe-lens ${lensActive ? "is-active" : ""}`}>
        <span>{lensLabel}</span>
      </div>
      <div class="ex-pipe-connector" aria-hidden="true" />
      <div class={`ex-pipe-slot ${bottomActive ? "is-active" : ""}`}>
        <span class="ex-pipe-label">{bottomLabel}</span>
        <pre class="ex-pipe-content">{bottomText || "—"}</pre>
      </div>
    </div>
  );
}

function ProcessWindowScene({ scene }: { scene: Record<string, unknown> }) {
  const { t } = useI18n();
  const windowTitle = String(scene.windowTitle ?? t("ex.defaultProcess"));
  const percent = typeof scene.percent === "number" ? scene.percent : 0;
  const statusText = String(scene.statusText ?? "");
  const stalled = Boolean(scene.stalled);
  const scanning = Boolean(scene.scanning);

  return (
    <div class="ex-wf ex-wf-process">
      <div class="ex-wf-bar">
        <span class="ex-wf-bar-title">{windowTitle}</span>
        <span class={`ex-wf-percent num ${scanning ? "is-scanning" : ""} ${stalled ? "is-stalled" : ""}`}>
          {percent}%
        </span>
      </div>
      <div class="ex-process-body">
        <div class="ex-process-track">
          <div
            class={`ex-process-fill ${stalled ? "is-stalled" : ""} ${percent >= 100 ? "is-done" : ""}`}
            style={{ width: `${Math.max(0, Math.min(100, percent))}%` }}
          />
        </div>
        <div class="ex-process-meta">
          <span class={stalled ? "ex-text-warn" : ""}>{statusText}</span>
          <span class="num">{percent}% / 100</span>
        </div>
      </div>
    </div>
  );
}

function BrowserSplitScene({ scene }: { scene: Record<string, unknown> }) {
  const { t } = useI18n();
  const tabs = Array.isArray(scene.tabs) ? (scene.tabs as string[]) : [];
  const activeTab = typeof scene.activeTab === "number" ? scene.activeTab : 0;
  const address = String(scene.address ?? "");
  const saved = Array.isArray(scene.saved) ? (scene.saved as string[]) : [];

  return (
    <div class="ex-wf ex-wf-browser">
      <div class="ex-browser-left">
        <div class="ex-browser-tabs">
          {tabs.map((tab, idx) => (
            <span key={tab} class={`ex-browser-tab ${idx === activeTab ? "is-active" : ""}`}>
              {tab}
            </span>
          ))}
        </div>
        <div class="ex-browser-addr">{address}</div>
        <div class="ex-browser-wire">
          <span class="ex-wire-line ex-wire-line--lg" />
          <span class="ex-wire-line" />
          <span class="ex-wire-line ex-wire-line--sm" />
        </div>
      </div>
      <div class="ex-browser-right">
        <div class="ex-browser-list-head">{t("ex.readingList")}</div>
        {saved.length === 0 ? (
          <div class="ex-browser-empty">{t("ex.empty")}</div>
        ) : (
          <ul class="ex-browser-list">
            {saved.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
        )}
      </div>
    </div>
  );
}

export function ExampleStages({ template, snapshot }: ExampleStagesProps) {
  const { t } = useI18n();
  const loupe = snapshot.loupe;
  const bridge = snapshot.compareBridge;
  const banner = snapshot.banner;
  const cursor = snapshot.cursor;
  const crosshair = snapshot.crosshair;
  const lockedOnTableButton = template === "TableWindow" && Boolean(snapshot.scene.toolbarActive) && Boolean(crosshair);

  return (
    <div class="ex-stage-wrap">
      {snapshot.delayBar ? (
        <div class="ex-delay-strip" aria-label={t("ex.waitDurationAria")}>
          <div class="ex-delay-track">
            <div class="ex-delay-fill" key={`${snapshot.delayBar.fromLabel}-${snapshot.delayBar.toLabel}`} />
          </div>
          <span class="ex-delay-label num">
            {snapshot.delayBar.fromLabel} → {snapshot.delayBar.toLabel}
          </span>
        </div>
      ) : null}

      <div class="ex-stage">
        <div class="ex-stage-grid" aria-hidden="true" />

        {snapshot.roundBadge ? (
          <div class="ex-round-badge num">{snapshot.roundBadge}</div>
        ) : null}

        <div class={`ex-stage-scene ${loupe ? "is-dimmed" : ""}`}>
          {template === "TableWindow" ? (
            <TableWindowScene
              scene={snapshot.scene}
              crosshairActive={Boolean(crosshair)}
              cursorClicking={Boolean(cursor?.clicking)}
            />
          ) : null}
          {template === "ClipboardPipe" ? <ClipboardPipeScene scene={snapshot.scene} /> : null}
          {template === "ProcessWindow" ? <ProcessWindowScene scene={snapshot.scene} /> : null}
          {template === "BrowserSplit" ? <BrowserSplitScene scene={snapshot.scene} /> : null}
        </div>

        {!lockedOnTableButton && crosshair ? (
          <div
            class="ex-crosshair"
            style={{
              left: `${crosshair.x}%`,
              top: `${crosshair.y}%`,
              width: `${crosshair.w}%`,
              height: `${crosshair.h}%`
            }}
            aria-hidden="true"
          >
            <i class="ex-corner ex-corner--tl" />
            <i class="ex-corner ex-corner--tr" />
            <i class="ex-corner ex-corner--bl" />
            <i class="ex-corner ex-corner--br" />
          </div>
        ) : null}

        {!lockedOnTableButton && cursor && !cursor.hidden ? (
          <div
            class={`ex-cursor ${cursor.clicking ? "is-clicking" : ""}`}
            style={{ left: `${cursor.x}%`, top: `${cursor.y}%` }}
            aria-hidden="true"
          >
            <svg width="16" height="16" viewBox="0 0 16 16">
              <path d="M2 1.5 L2 13 L5.4 9.8 L8.1 14.5 L9.8 13.6 L7.2 9 L12 8.8 Z" />
            </svg>
            {cursor.clicking ? <span class="ex-cursor-ring" /> : null}
          </div>
        ) : null}

        {loupe ? (
          <div class="ex-loupe" role="img" aria-label={t("ex.loupeAria", { text: loupe.scannedText, offset: loupe.offsetLabel, anchor: loupe.anchorLabel })}>
            <div class="ex-loupe-head">
              <span>{t("ex.loupeHead")}</span>
              <span class="num">{loupe.offsetLabel}</span>
            </div>
            <div class="ex-loupe-body">
              <div class="ex-loupe-anchor">
                <span class="ex-loupe-cross" aria-hidden="true" />
                <span class="num">{loupe.anchorLabel}</span>
              </div>
              <svg class="ex-loupe-vector" viewBox="0 0 88 24" aria-hidden="true">
                <line x1="2" y1="12" x2="78" y2="12" strokeDasharray="4 3" />
                <path d="M72 7 L80 12 L72 17" />
              </svg>
              <div class={`ex-loupe-target ${loupe.scanning ? "is-scanning" : ""}`}>
                <span class="ex-loupe-value num">{loupe.scannedText}</span>
                {loupe.scanning ? <i class="ex-loupe-sweep" aria-hidden="true" /> : null}
              </div>
            </div>
          </div>
        ) : null}

        {bridge ? (
          <div class={`ex-bridge ${bridge.passed ? "is-pass" : "is-fail"}`}>
            <span class="ex-bridge-val num">{bridge.left}</span>
            <span class="ex-bridge-op">{bridge.op}</span>
            <span class="ex-bridge-val num">{bridge.right}</span>
            <span class="ex-bridge-state">{bridge.passed ? t("ex.true") : t("ex.false")}</span>
          </div>
        ) : null}

        {banner ? (
          <div class={`ex-banner ex-banner--${banner.tone ?? "ink"}`}>
            {banner.sound ? (
              <span class="ex-sound-bars" aria-hidden="true">
                <i />
                <i />
                <i />
              </span>
            ) : null}
            <span class="ex-banner-text">{banner.text}</span>
            {banner.handoff ? <span class="ex-banner-tag">{t("ex.yourTurn")}</span> : null}
          </div>
        ) : null}
      </div>

      <div class="ex-vars-strip" aria-label={t("ex.variablesAria")}>
        <span class="ex-vars-caption">{t("ex.valuesCaption")}</span>
        <div class="ex-vars-list">
          {snapshot.vars.map((v) => (
            <div
              key={`${v.name}-${v.value}`}
              class={`ex-var-chip ${v.changed ? "is-changed" : ""} ${v.linked ? "is-linked" : ""}`}
            >
              <span class="ex-var-name">{v.name}</span>
              <span class="ex-var-eq">=</span>
              <span class="ex-var-val num">{v.value}</span>
              {v.delta ? <span class="ex-var-delta num">{v.delta}</span> : null}
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
