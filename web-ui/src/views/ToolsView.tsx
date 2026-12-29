import { useEffect, useState } from "preact/hooks";
import type { AppBootstrapState, NavTabId, SettingsPatchPayload } from "../bridge/types";
import { ClipboardIcon, SoundIcon } from "../components/Icons";
import { useI18n } from "../i18n";
import { ClipboardSlotsPanel } from "./tools/ClipboardSlotsPanel";
import { SoundboardPanel } from "./tools/SoundboardPanel";

export type ToolsSubTab = "clipboard" | "sound";

interface ToolsViewProps {
  state: AppBootstrapState;
  initialSubTab?: ToolsSubTab;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  onPatchSettings: (patch: SettingsPatchPayload) => Promise<void>;
  onSnapshotChanged?: () => void;
  onNavigateTab?: (tab: NavTabId) => void;
}

export function ToolsView({
  state,
  initialSubTab = "clipboard",
  activeGuideTarget = null,
  onGuideTargetDone,
  onPatchSettings,
  onSnapshotChanged,
  onNavigateTab
}: ToolsViewProps) {
  const { t } = useI18n();
  const [subTab, setSubTab] = useState<ToolsSubTab>(initialSubTab);

  useEffect(() => {
    setSubTab(initialSubTab);
  }, [initialSubTab]);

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
      ) : (
        <SoundboardPanel
          state={state}
          onPatchSettings={onPatchSettings}
          onSnapshotChanged={onSnapshotChanged}
          onNavigateTab={onNavigateTab}
        />
      )}
    </div>
  );
}
