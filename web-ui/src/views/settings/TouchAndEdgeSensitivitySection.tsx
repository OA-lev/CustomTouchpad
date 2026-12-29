import { useState } from "preact/hooks";
import type { AppBootstrapState, SettingsPatchPayload } from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { useI18n } from "../../i18n";

interface TouchAndEdgeSensitivitySectionProps {
  state: AppBootstrapState;
  busy: boolean;
  draftGestureWait: number | null;
  setDraftGestureWait: (v: number | null) => void;
  draftTapWait: number | null;
  setDraftTapWait: (v: number | null) => void;
  draftHoldMs: number | null;
  setDraftHoldMs: (v: number | null) => void;
  draftEdgeSens: number | null;
  setDraftEdgeSens: (v: number | null) => void;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
}

export function TouchAndEdgeSensitivitySection({
  state,
  busy,
  draftGestureWait,
  setDraftGestureWait,
  draftTapWait,
  setDraftTapWait,
  draftHoldMs,
  setDraftHoldMs,
  draftEdgeSens,
  setDraftEdgeSens,
  onPatchSetting
}: TouchAndEdgeSensitivitySectionProps) {
  const { t } = useI18n();
  const gestureWait = draftGestureWait ?? state.settings.jest_bekleme_ms ?? 500;
  const [draftStrictness, setDraftStrictness] = useState<number | null>(null);
  const gestureStrictness = draftStrictness ?? state.settings.jest_tanima_sikiligi ?? 80;
  const strictnessLabel =
    gestureStrictness <= 77
      ? t("settings.touch.strict.relaxed")
      : gestureStrictness <= 83
        ? t("settings.touch.strict.balanced")
        : t("settings.touch.strict.strict");
  const tapWait = draftTapWait ?? state.settings.tap_bekleme_ms ?? 500;
  const holdMs = draftHoldMs ?? state.settings.basili_tutma_ms ?? 600;
  const edgeSens = draftEdgeSens ?? state.settings.kenar_surgu_hassasiyet ?? 1.0;
  const padW = state.settings.pad_genislik_mm ?? 115;
  const padH = state.settings.pad_yukseklik_mm ?? 72;

  return (
    <section class="surface-panel settings-group" aria-label={t("settings.touch.title")}>
      <div class="settings-group-head">
        <h2 class="section-title">{t("settings.touch.title")}</h2>
      </div>

      <div class="settings-list">
        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.strokePause")}</span>
              <HelpTip
                title={t("settings.touch.strokePause")}
                body={t("settings.touch.strokePauseHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="settings-volume-control">
            <input
              type="range"
              class="settings-volume-slider"
              min={200}
              max={1500}
              step={50}
              value={gestureWait}
              aria-label={t("settings.touch.strokePause")}
              disabled={busy}
              onInput={(e) => setDraftGestureWait(Number((e.currentTarget as HTMLInputElement).value))}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                setDraftGestureWait(null);
                void onPatchSetting({ jest_bekleme_ms: v });
              }}
            />
            <span class="settings-volume-value num">{gestureWait} ms</span>
          </div>
        </div>

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.strictness")}</span>
              <HelpTip
                title={t("settings.touch.strictness")}
                body={t("settings.touch.strictnessHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="settings-volume-control">
            <input
              type="range"
              class="settings-volume-slider"
              min={75}
              max={90}
              step={1}
              value={gestureStrictness}
              aria-label={t("settings.touch.strictness")}
              disabled={busy}
              onInput={(e) => setDraftStrictness(Number((e.currentTarget as HTMLInputElement).value))}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                setDraftStrictness(null);
                void onPatchSetting({ jest_tanima_sikiligi: v });
              }}
            />
            <span class="settings-volume-value settings-volume-value--wide num" style={{ minWidth: "116px" }}>{gestureStrictness}% · {strictnessLabel}</span>
          </div>
        </div>

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.tapWait")}</span>
              <HelpTip
                title={t("settings.touch.tapWait")}
                body={t("settings.touch.tapWaitHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="settings-volume-control">
            <input
              type="range"
              class="settings-volume-slider"
              min={200}
              max={700}
              step={25}
              value={tapWait}
              aria-label={t("settings.touch.tapWait")}
              disabled={busy}
              onInput={(e) => setDraftTapWait(Number((e.currentTarget as HTMLInputElement).value))}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                setDraftTapWait(null);
                void onPatchSetting({ tap_bekleme_ms: v });
              }}
            />
            <span class="settings-volume-value num">{tapWait} ms</span>
          </div>
        </div>

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.holdMs")}</span>
              <HelpTip
                title={t("settings.touch.holdMs")}
                body={t("settings.touch.holdMsHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="settings-volume-control">
            <input
              type="range"
              class="settings-volume-slider"
              min={250}
              max={1200}
              step={50}
              value={holdMs}
              aria-label={t("settings.touch.holdMs")}
              disabled={busy}
              onInput={(e) => setDraftHoldMs(Number((e.currentTarget as HTMLInputElement).value))}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                setDraftHoldMs(null);
                void onPatchSetting({ basili_tutma_ms: v });
              }}
            />
            <span class="settings-volume-value num">{holdMs} ms</span>
          </div>
        </div>

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.edgeSens")}</span>
              <HelpTip
                title={t("settings.touch.edgeSens")}
                body={t("settings.touch.edgeSensHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="settings-volume-control">
            <input
              type="range"
              class="settings-volume-slider"
              min={0.5}
              max={2.5}
              step={0.1}
              value={edgeSens}
              aria-label={t("settings.touch.edgeSens")}
              disabled={busy}
              onInput={(e) => setDraftEdgeSens(Number((e.currentTarget as HTMLInputElement).value))}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                setDraftEdgeSens(null);
                void onPatchSetting({ kenar_surgu_hassasiyet: v });
              }}
            />
            <span class="settings-volume-value num">{edgeSens.toFixed(1)}×</span>
          </div>
        </div>

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.touch.padSize")}</span>
              <HelpTip
                title={t("settings.touch.padSizeTitle")}
                body={t("settings.touch.padSizeHelp")}
                align="right"
              />
              <span class="settings-row-badge">mm</span>
            </div>
          </div>
          <div class="settings-pad-dims">
            <input
              type="number"
              class="field-control settings-dim-input"
              min={70}
              max={170}
              value={padW}
              aria-label={t("settings.touch.padWidthAria")}
              disabled={busy}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                if (Number.isFinite(v)) void onPatchSetting({ pad_genislik_mm: Math.round(v) });
              }}
            />
            <span class="settings-dim-sep">×</span>
            <input
              type="number"
              class="field-control settings-dim-input"
              min={45}
              max={120}
              value={padH}
              aria-label={t("settings.touch.padHeightAria")}
              disabled={busy}
              onChange={(e) => {
                const v = Number((e.currentTarget as HTMLInputElement).value);
                if (Number.isFinite(v)) void onPatchSetting({ pad_yukseklik_mm: Math.round(v) });
              }}
            />
            <span class="settings-dim-unit">mm</span>
          </div>
        </div>
      </div>
    </section>
  );
}
