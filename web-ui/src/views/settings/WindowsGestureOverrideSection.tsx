import type { AppBootstrapState, SettingsPatchPayload } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { SettingSwitchRow } from "./SettingSwitchRow";

interface WindowsGestureOverrideSectionProps {
  state: AppBootstrapState;
  gameGuardOn: boolean;
  busy: boolean;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
}

export function WindowsGestureOverrideSection({
  state,
  gameGuardOn,
  busy,
  onPatchSetting
}: WindowsGestureOverrideSectionProps) {
  const { t } = useI18n();
  return (
    <>
      {/* 2. Windows Jest Devralma */}
      <section class="surface-panel settings-group" aria-label={t("settings.win.title")}>
        <div class="settings-group-head">
          <h2 class="section-title">{t("settings.win.title")}</h2>
        </div>

        <div class="settings-list">
          <SettingSwitchRow
            label={t("settings.win.threeFour")}
            checked={state.settings.bloke_jestleri}
            disabled={busy}
            helpTitle={t("settings.win.threeFour")}
            onText={t("settings.win.threeFourOn")}
            offText={t("settings.win.threeFourOff")}
            onToggle={(v) => void onPatchSetting({ bloke_jestleri: v })}
          />

          <SettingSwitchRow
            label={t("settings.win.pinchZoom")}
            checked={Boolean(state.settings.iki_parmak_yakinlastirma_engelle)}
            disabled={busy}
            helpTitle={t("settings.win.pinchZoom")}
            onText={t("settings.win.pinchZoomOn")}
            offText={t("settings.win.pinchZoomOff")}
            onToggle={(v) => void onPatchSetting({ iki_parmak_yakinlastirma_engelle: v })}
          />

          <SettingSwitchRow
            label={t("settings.win.twoScroll")}
            checked={Boolean(state.settings.iki_parmak_kaydirma_engelle)}
            disabled={busy}
            helpTitle={t("settings.win.twoScroll")}
            onText={t("settings.win.twoScrollOn")}
            offText={t("settings.win.twoScrollOff")}
            onToggle={(v) => void onPatchSetting({ iki_parmak_kaydirma_engelle: v })}
          />

          <SettingSwitchRow
            label={t("settings.win.twoRight")}
            checked={Boolean(state.settings.iki_parmak_tik_engelle)}
            disabled={busy}
            helpTitle={t("settings.win.twoRight")}
            onText={t("settings.win.twoRightOn")}
            offText={t("settings.win.twoRightOff")}
            onToggle={(v) => void onPatchSetting({ iki_parmak_tik_engelle: v })}
          />
        </div>
      </section>

      {/* 3. Oyun Koruması */}
      <section class="surface-panel settings-group" aria-label={t("settings.game.title")}>
        <div class="settings-group-head">
          <h2 class="section-title">{t("settings.game.title")}</h2>
        </div>

        <div class="settings-list">
          <SettingSwitchRow
            label={t("settings.game.pause")}
            checked={gameGuardOn}
            disabled={busy}
            helpTitle={t("settings.game.pause")}
            onText={t("settings.game.pauseOn")}
            offText={t("settings.game.pauseOff")}
            onToggle={(v) => void onPatchSetting({ oyun_korumasi: v })}
          />

          <div class={!gameGuardOn ? "settings-row-muted" : ""}>
            <SettingSwitchRow
              label={t("settings.game.allowSound")}
              badge={!gameGuardOn ? t("settings.game.guardOff") : undefined}
              checked={state.settings.ses_oyunlarda}
              disabled={busy || !gameGuardOn}
              helpTitle={t("settings.game.allowSoundTitle")}
              onText={t("settings.game.allowSoundOn")}
              offText={t("settings.game.allowSoundOff")}
              onToggle={(v) => void onPatchSetting({ ses_oyunlarda: v })}
            />
          </div>
        </div>
      </section>
    </>
  );
}
