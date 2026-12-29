import type {
  AppBootstrapState,
  NavTabId,
  SettingsPatchPayload
} from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { ChevronRightIcon } from "../../components/Icons";
import { useI18n } from "../../i18n";
import { SettingSwitchRow } from "./SettingSwitchRow";

interface SurfaceAndClickSectionProps {
  state: AppBootstrapState;
  isHybrid: boolean;
  busy: boolean;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
  onNavigateTab: (tab: NavTabId) => void;
}

export function SurfaceAndClickSection({
  state,
  isHybrid,
  busy,
  onPatchSetting,
  onNavigateTab
}: SurfaceAndClickSectionProps) {
  const { t } = useI18n();
  return (
    <section class="surface-panel settings-group" aria-label={t("settings.surface.title")}>
      <div class="settings-group-head">
        <h2 class="section-title">{t("settings.surface.title")}</h2>
      </div>

      <div class="settings-list">
        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.surface.layout")}</span>
              <HelpTip
                title={t("settings.surface.layout")}
                body={t("settings.surface.layoutHelp")}
                align="right"
              />
            </div>
          </div>
          <div class="segment-group" role="group" aria-label={t("settings.surface.layout")}>
            <button
              type="button"
              class="segment-btn"
              aria-pressed={!isHybrid}
              disabled={busy}
              onClick={() => void onPatchSetting({ yuzey_modu: "TamYuzey", yuzey_kurulum_tamam: true })}
            >
              {t("map.surface.full")}
            </button>
            <button
              type="button"
              class="segment-btn"
              aria-pressed={isHybrid}
              disabled={busy}
              onClick={() => void onPatchSetting({ yuzey_modu: "HibritCerceve", yuzey_kurulum_tamam: true })}
            >
              {t("map.surface.hybrid")}
            </button>
          </div>
        </div>

        {isHybrid && (
          <SettingSwitchRow
            label={t("settings.surface.drawTrigger")}
            checked={(state.settings.hibrit_cizim_tetigi ?? "KoseIceCek") !== "Kapali"}
            disabled={busy}
            helpTitle={t("settings.surface.drawTriggerTitle")}
            onText={t("settings.surface.drawTriggerHelp")}
            offText={t("settings.surface.drawTriggerHelp")}
            onToggle={(v) => void onPatchSetting({ hibrit_cizim_tetigi: v ? "KoseIceCek" : "Kapali" })}
          />
        )}

        <div class={isHybrid ? "settings-row-muted" : ""}>
          <SettingSwitchRow
            label={t("settings.surface.tapBlock")}
            badge={isHybrid ? t("settings.surface.managedByHybrid") : undefined}
            checked={state.settings.tik_engelleme}
            disabled={busy || isHybrid}
            helpTitle={t("settings.surface.tapBlock")}
            onText={t("settings.surface.tapBlockOn")}
            offText={t("settings.surface.tapBlockOff")}
            onToggle={(v) => void onPatchSetting({ tik_engelleme: v })}
          />
        </div>

        <div class={isHybrid ? "settings-row-muted" : ""}>
          <SettingSwitchRow
            label={t("settings.surface.physicalClick")}
            badge={isHybrid ? t("settings.surface.managedByHybrid") : undefined}
            checked={state.settings.fiziksel_tik_engelleme ?? state.settings.tik_engelleme}
            disabled={busy || isHybrid}
            helpTitle={t("settings.surface.physicalClick")}
            onText={t("settings.surface.physicalClickOn")}
            offText={t("settings.surface.physicalClickOff")}
            onToggle={(v) => void onPatchSetting({ fiziksel_tik_engelleme: v })}
          />
        </div>

        <div class={isHybrid ? "settings-row-muted" : ""}>
          <SettingSwitchRow
            label={t("settings.surface.cursorFreeze")}
            badge={isHybrid ? t("settings.surface.managedByHybrid") : undefined}
            checked={state.settings.imlec_yakalama}
            disabled={busy || isHybrid}
            helpTitle={t("settings.surface.cursorFreeze")}
            onText={t("settings.surface.cursorFreezeOn")}
            offText={t("settings.surface.cursorFreezeOff")}
            onToggle={(v) => void onPatchSetting({ imlec_yakalama: v })}
          />
        </div>
      </div>

      <div class="settings-route-row">
        <div class="toggle-copy">
          <span class="toggle-label">{t("settings.surface.edgesRoute")}</span>
        </div>
        <button type="button" class="btn btn--compact" onClick={() => onNavigateTab("map")}>
          <span>{t("settings.surface.editOnMap")}</span>
          <ChevronRightIcon />
        </button>
      </div>
    </section>
  );
}
