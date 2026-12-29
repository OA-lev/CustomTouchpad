import { useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable } from "../bridge/client";
import type {
  AppBootstrapState,
  NavTabId,
  SettingsPatchPayload,
  ThemePreference
} from "../bridge/types";
import { AudioAndLayersSection } from "./settings/AudioAndLayersSection";
import { useI18n } from "../i18n";
import { RadialMenuSettingsSection } from "./settings/RadialMenuSettingsSection";
import { parseSoundPercent } from "./settings/SettingSwitchRow";
import { StartupAndMaintenanceSection } from "./settings/StartupAndMaintenanceSection";
import { SurfaceAndClickSection } from "./settings/SurfaceAndClickSection";
import { TouchAndEdgeSensitivitySection } from "./settings/TouchAndEdgeSensitivitySection";
import { WindowsGestureOverrideSection } from "./settings/WindowsGestureOverrideSection";

interface SettingsViewProps {
  state: AppBootstrapState;
  reloading: boolean;
  onPatchSettings: (patch: SettingsPatchPayload) => Promise<void>;
  onSetTheme: (theme: ThemePreference) => void;
  onReloadSettings: () => void;
  onOpenClassicUi: () => void;
  onOpenOnboarding?: () => void;
  onNavigateTab: (tab: NavTabId) => void;
}

export function SettingsView({
  state,
  reloading,
  onPatchSettings,
  onReloadSettings,
  onOpenClassicUi,
  onOpenOnboarding,
  onNavigateTab
}: SettingsViewProps) {
  const { t, te } = useI18n();
  const isHybrid = state.settings.yuzey_modu === "HibritCerceve";
  const gameGuardOn = Boolean(state.settings.oyun_korumasi);
  const [busy, setBusy] = useState(false);
  const [confirmExit, setConfirmExit] = useState(false);
  const [banner, setBanner] = useState<{ kind: "info" | "error"; text: string } | null>(null);
  const [draftVolume, setDraftVolume] = useState<number | null>(null);
  const [draftGestureWait, setDraftGestureWait] = useState<number | null>(null);
  const [draftTapWait, setDraftTapWait] = useState<number | null>(null);
  const [draftHoldMs, setDraftHoldMs] = useState<number | null>(null);
  const [draftEdgeSens, setDraftEdgeSens] = useState<number | null>(null);
  const [radialCustomMode, setRadialCustomMode] = useState(false);
  const [radialCustomInput, setRadialCustomInput] = useState<string | null>(null);
  const [lastVolume, setLastVolume] = useState<number>(() => {
    const p = parseSoundPercent(state.settings.ebru_ses_duzeyi);
    return p > 0 ? p : 35;
  });

  async function patchSetting(patch: SettingsPatchPayload) {
    setBusy(true);
    setBanner(null);
    try {
      await onPatchSettings(patch);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not update setting."
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleExitApp() {
    if (!isWebViewBridgeAvailable()) {
      setConfirmExit(false);
      setBanner({ kind: "info", text: "Exiting the app is disabled in browser preview." });
      return;
    }
    await bridgeCall("app.exit");
  }

  return (
    <div class="settings-column">
      {banner ? (
        <div class={`alert-banner alert-banner--${banner.kind}`} role="status">
          <span>{te(banner.text)}</span>
          <button type="button" class="btn btn--ghost" onClick={() => setBanner(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      <SurfaceAndClickSection
        state={state}
        isHybrid={isHybrid}
        busy={busy}
        onPatchSetting={patchSetting}
        onNavigateTab={onNavigateTab}
      />

      <WindowsGestureOverrideSection
        state={state}
        gameGuardOn={gameGuardOn}
        busy={busy}
        onPatchSetting={patchSetting}
      />

      <TouchAndEdgeSensitivitySection
        state={state}
        busy={busy}
        draftGestureWait={draftGestureWait}
        setDraftGestureWait={setDraftGestureWait}
        draftTapWait={draftTapWait}
        setDraftTapWait={setDraftTapWait}
        draftHoldMs={draftHoldMs}
        setDraftHoldMs={setDraftHoldMs}
        draftEdgeSens={draftEdgeSens}
        setDraftEdgeSens={setDraftEdgeSens}
        onPatchSetting={patchSetting}
      />

      <AudioAndLayersSection
        state={state}
        busy={busy}
        draftVolume={draftVolume}
        setDraftVolume={setDraftVolume}
        lastVolume={lastVolume}
        setLastVolume={setLastVolume}
        onPatchSetting={patchSetting}
      />

      <RadialMenuSettingsSection
        state={state}
        busy={busy}
        radialCustomMode={radialCustomMode}
        setRadialCustomMode={setRadialCustomMode}
        radialCustomInput={radialCustomInput}
        setRadialCustomInput={setRadialCustomInput}
        onSetBanner={setBanner}
        onPatchSetting={patchSetting}
      />

      <StartupAndMaintenanceSection
        state={state}
        reloading={reloading}
        busy={busy}
        confirmExit={confirmExit}
        setConfirmExit={setConfirmExit}
        onPatchSetting={patchSetting}
        onReloadSettings={onReloadSettings}
        onOpenClassicUi={onOpenClassicUi}
        onOpenOnboarding={onOpenOnboarding}
        onExitApp={handleExitApp}
      />
    </div>
  );
}
