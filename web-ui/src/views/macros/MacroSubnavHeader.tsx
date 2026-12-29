import { useI18n } from "../../i18n";
import type { MacroSubView } from "../MacroLibraryAndEditorView";

interface MacroSubnavHeaderProps {
  subView: MacroSubView;
  macroCount: number;
  classCount?: number;
  busy: boolean;
  activeGuideTarget?: string | null;
  onSelectSubView: (next: MacroSubView) => void;
  onNewMacro: () => void;
}

export function MacroSubnavHeader({
  subView,
  macroCount,
  classCount,
  activeGuideTarget = null,
  onSelectSubView
}: MacroSubnavHeaderProps) {
  const { t } = useI18n();
  return (
    <div class="map-subnav macro-primary-subnav">
      <div class="map-primary-tabs" role="tablist" aria-label={t("macro.subnav.aria")}>
        <button
          type="button"
          role="tab"
          aria-selected={subView === "macros"}
          class={`map-primary-tab${activeGuideTarget === "macro.new" && subView !== "macros" ? " guide-pulse" : ""}`}
          data-guide-active={activeGuideTarget === "macro.new" && subView !== "macros" ? "true" : undefined}
          onClick={() => onSelectSubView("macros")}
        >
          <span>{t("macro.subnav.myMacros")}</span>
          <span class="tools-count-badge num">{macroCount}</span>
        </button>

        <button
          type="button"
          role="tab"
          aria-selected={subView === "examples"}
          class="map-primary-tab"
          onClick={() => onSelectSubView("examples")}
        >
          <span>{t("macro.subnav.examples")}</span>
          <span class="tools-count-badge num">6</span>
        </button>

        <button
          type="button"
          role="tab"
          aria-selected={subView === "blueprints"}
          class="map-primary-tab"
          onClick={() => onSelectSubView("blueprints")}
        >
          <span>{t("macro.subnav.readyPacks")}</span>
        </button>

        <button
          type="button"
          role="tab"
          aria-selected={subView === "classes"}
          class="map-primary-tab"
          onClick={() => onSelectSubView("classes")}
        >
          <span>{t("macro.subnav.groups")}</span>
          {typeof classCount === "number" ? (
            <span class="tools-count-badge num">{classCount}</span>
          ) : null}
        </button>
      </div>
    </div>
  );
}
