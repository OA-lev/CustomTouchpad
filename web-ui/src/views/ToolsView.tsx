import { useEffect, useState } from "preact/hooks";
import type { AppBootstrapState, NavTabId, PendingQuickBind, SettingsPatchPayload } from "../bridge/types";
import { ClipboardIcon, CompassIcon, SoundIcon } from "../components/Icons";
import { useI18n } from "../i18n";
import { ClipboardSlotsPanel } from "./tools/ClipboardSlotsPanel";
import { RadialMenuPanel } from "./tools/RadialMenuPanel";
import { SoundboardPanel } from "./tools/SoundboardPanel";

export type ToolsSubTab = "clipboard" | "sound" | "radial";

interface ToolsViewProps {
  state: AppBootstrapState;
  initialSubTab?: ToolsSubTab;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  onPatchSettings: (patch: SettingsPatchPayload) => Promise<void>;
  onSnapshotChanged?: () => void;
  onNavigateTab?: (tab: NavTabId) => void;
  onStartQuickMacro?: (bind: PendingQuickBind) => void;
}

export function ToolsView({
  state,
  initialSubTab = "clipboard",
  activeGuideTarget = null,
  onGuideTargetDone,
  onPatchSettings,
  onSnapshotChanged,
  onNavigateTab,
  onStartQuickMacro
}: ToolsViewProps) {
  const { t } = useI18n();
  const [subTab, setSubTab] = useState<ToolsSubTab>(initialSubTab);

  useEffect(() => {
    setSubTab(initialSubTab);
  }, [initialSubTab]);

  const radialPinnedCount = (state.settings.halka_menu_slotlar ?? []).filter((s) => Boolean(s)).length;

  return (
    <div class="tools-shell">
      <div class="map-subnav tools-subnav">
        <div class="map-primary-tabs" role="tablist" aria-label={t("nav.tools")}>
          <button
            type="button"
            role="tab"
            aria-selected={subTab === "clipboard"}
            class="map-primary-tab"
            onClick={() => setSubTab("clipboard")}
          >
            <ClipboardIcon size={14} />
            <span>{t("tools.clip.tab")}</span>
          </button>

          <button
            type="button"
            role="tab"
            aria-selected={subTab === "sound"}
            class="map-primary-tab"
            onClick={() => setSubTab("sound")}
          >
            <SoundIcon size={14} />
            <span>{t("tools.sound.tab")}</span>
            <span class="tools-count-badge num">{state.counts.sounds}</span>
          </button>

          <button
            type="button"
            role="tab"
            aria-selected={subTab === "radial"}
            class="map-primary-tab"
            onClick={() => setSubTab("radial")}
          >
            <CompassIcon size={14} />
            <span>{t("settings.radial.title")}</span>
            <span class="tools-count-badge num">{radialPinnedCount}/8</span>
          </button>
        </div>
      </div>

      {subTab === "clipboard" ? (
        <ClipboardSlotsPanel
          state={state}
          activeGuideTarget={activeGuideTarget}
          onGuideTargetDone={onGuideTargetDone}
          onPatchSettings={onPatchSettings}
          onSnapshotChanged={onSnapshotChanged}
        />
      ) : subTab === "sound" ? (
        <SoundboardPanel
          state={state}
          onPatchSettings={onPatchSettings}
          onSnapshotChanged={onSnapshotChanged}
          onNavigateTab={onNavigateTab}
        />
      ) : (
        <RadialMenuPanel
          state={state}
          onPatchSettings={onPatchSettings}
          onStartQuickMacro={onStartQuickMacro}
        />
      )}
    </div>
  );
}
