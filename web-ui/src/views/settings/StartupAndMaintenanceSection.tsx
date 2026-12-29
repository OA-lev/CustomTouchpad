import type { AppBootstrapState, SettingsPatchPayload, UiLanguage } from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { ExternalWindowIcon, RefreshIcon } from "../../components/Icons";
import { useI18n } from "../../i18n";
import { SettingSwitchRow } from "./SettingSwitchRow";

interface StartupAndMaintenanceSectionProps {
  state: AppBootstrapState;
  reloading: boolean;
  busy: boolean;
  confirmExit: boolean;
  setConfirmExit: (v: boolean) => void;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
  onReloadSettings: () => void;
  onOpenClassicUi: () => void;
  onOpenOnboarding?: () => void;
  onExitApp: () => Promise<void>;
}

export function StartupAndMaintenanceSection({
  state,
  reloading,
  busy,
  confirmExit,
  setConfirmExit,
  onPatchSetting,
  onReloadSettings,
  onOpenClassicUi,
  onOpenOnboarding,
  onExitApp
}: StartupAndMaintenanceSectionProps) {
  const { lang, t } = useI18n();
  return (
    <section class="surface-panel settings-group" aria-label={t("settings.startup.title")}>
      <div class="settings-group-head">
        <h2 class="section-title">{t("settings.startup.title")}</h2>
      </div>

      <div class="settings-list">
        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.language.label")}</span>
              <HelpTip
                title={t("settings.language.helpTitle")}
                body={t("settings.language.helpBody")}
                align="right"
              />
            </div>
          </div>
          <div class="segment-group" role="group" aria-label={t("settings.language.aria")}>
            {(["en", "tr"] as UiLanguage[]).map((opt) => (
              <button
                key={opt}
                type="button"
                class="segment-btn"
                aria-pressed={lang === opt}
                disabled={busy}
                onClick={() => void onPatchSetting({ dil: opt })}
              >
                {opt === "en" ? t("settings.language.en") : t("settings.language.tr")}
              </button>
            ))}
          </div>
        </div>

        <SettingSwitchRow
          label={t("settings.startup.winLaunch")}
          checked={state.startWithWindows}
          disabled={busy}
          helpTitle={t("settings.startup.winLaunch")}
          onText={t("settings.startup.winLaunchOn")}
          offText={t("settings.startup.winLaunchOff")}
          onToggle={(v) => void onPatchSetting({ startWithWindows: v })}
        />

        <SettingSwitchRow
          label={t("settings.startup.trayClose")}
          checked={state.settings.tepsiye_kucult}
          disabled={busy}
          helpTitle={t("settings.startup.trayClose")}
          onText={t("settings.startup.trayCloseOn")}
          offText={t("settings.startup.trayCloseOff")}
          onToggle={(v) => void onPatchSetting({ tepsiye_kucult: v })}
        />

        <SettingSwitchRow
          label={t("settings.startup.trayStart")}
          checked={state.settings.tepside_baslat}
          disabled={busy}
          helpTitle={t("settings.startup.trayStart")}
          onText={t("settings.startup.trayStartOn")}
          offText={t("settings.startup.trayStartOff")}
          onToggle={(v) => void onPatchSetting({ tepside_baslat: v })}
        />

        <SettingSwitchRow
          label={t("settings.startup.ghost")}
          checked={Boolean(state.settings.gizli_one_getir)}
          disabled={busy}
          helpTitle={t("settings.startup.ghost")}
          onText={t("settings.startup.ghostOn")}
          offText={t("settings.startup.ghostOff")}
          onToggle={(v) => void onPatchSetting({ gizli_one_getir: v })}
        />

        <SettingSwitchRow
          label={t("settings.startup.sendBack")}
          checked={Boolean(state.settings.hata_sonrasi_arkaya_at)}
          disabled={busy}
          helpTitle={t("settings.startup.sendBack")}
          onText={t("settings.startup.sendBackOn")}
          offText={t("settings.startup.sendBackOff")}
          onToggle={(v) => void onPatchSetting({ hata_sonrasi_arkaya_at: v })}
        />

        {Boolean(state.settings.hata_sonrasi_arkaya_at) && (
          <div class="settings-row-control">
            <div class="toggle-copy">
              <div class="toggle-label-row">
                <span class="toggle-label">{t("settings.startup.returnDelay")}</span>
              </div>
            </div>
            <select
              class="field-control settings-select"
              aria-label={t("settings.startup.returnDelay")}
              value={String(state.settings.hata_sonrasi_arkaya_bekle_ms ?? 1000)}
              disabled={busy}
              onChange={(e) =>
                void onPatchSetting({
                  hata_sonrasi_arkaya_bekle_ms: Number((e.currentTarget as HTMLSelectElement).value)
                })
              }
            >
              <option value="500">0.5 s</option>
              <option value="1000">{t("settings.startup.recommended1s")}</option>
              <option value="1500">1.5 s</option>
              <option value="2000">2 s</option>
              <option value="3000">3 s</option>
            </select>
          </div>
        )}

        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.startup.startupMode")}</span>
              <HelpTip
                title={t("settings.startup.startupMode")}
                body={t("settings.startup.startupModeHelp")}
                align="right"
              />
            </div>
          </div>

          <select
            class="field-control settings-select"
            aria-label={t("settings.startup.startupMode")}
            value={state.settings.baslangic_modu}
            disabled={busy}
            onChange={(e) => void onPatchSetting({ baslangic_modu: (e.currentTarget as HTMLSelectElement).value })}
          >
            <option value="Tani">{t("settings.startup.modeDiag")}</option>
            <option value="IlkDokunustaEtkin">{t("settings.startup.modeFirstTouch")}</option>
            <option value="Duraklatildi">{t("settings.startup.modePaused")}</option>
            <option value="SonMod">{t("settings.startup.modeLast")}</option>
          </select>
        </div>
      </div>

      <div class="settings-path-box">
        <span class="settings-path-label">{t("settings.startup.configFile")}</span>
        <code class="settings-path-value" title={state.settingsPath || t("settings.startup.previewConfig")}>
          {state.settingsPath || t("settings.startup.previewConfig")}
        </code>
      </div>

      <div class="settings-maintenance-bar">
        <div class="settings-btn-group">
          <button
            type="button"
            class="btn"
            disabled={reloading || busy}
            onClick={onReloadSettings}
          >
            <RefreshIcon size={14} />
            <span>{t("settings.startup.reload")}</span>
          </button>

          <button type="button" class="btn" onClick={onOpenClassicUi}>
            <ExternalWindowIcon size={14} />
            <span>{t("settings.startup.classicUi")}</span>
          </button>

          {onOpenOnboarding ? (
            <button type="button" class="btn" onClick={onOpenOnboarding}>
              <span>{t("settings.startup.reopenWizard")}</span>
            </button>
          ) : null}
        </div>

        <div class="settings-btn-group">
          {confirmExit ? (
            <div class="macro-inline-confirm">
              <span>{t("settings.startup.exitConfirm")}</span>
              <button type="button" class="btn btn--danger" onClick={() => void onExitApp()}>
                {t("settings.startup.exitYes")}
              </button>
              <button type="button" class="btn" onClick={() => setConfirmExit(false)}>
                {t("common.cancel")}
              </button>
            </div>
          ) : (
            <button type="button" class="btn btn--danger" onClick={() => setConfirmExit(true)}>
              {t("settings.startup.exitApp")}
            </button>
          )}
        </div>
      </div>
    </section>
  );
}
