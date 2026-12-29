import type { BindingDto, MapZoneSelection, TouchpadMapSnapshot } from "../../bridge/types";
import { useI18n } from "../../i18n";
import { sameSelection } from "./hybridLayoutMath";

interface MultiFingerGestureStripProps {
  snapshot: TouchpadMapSnapshot;
  selection: MapZoneSelection | null;
  multi2: BindingDto[];
  multi3: BindingDto[];
  multi4: BindingDto[];
  multiBlockedHint: boolean;
  onSelect: (sel: MapZoneSelection | null) => void;
}

export function MultiFingerGestureStrip({
  snapshot,
  selection,
  multi2,
  multi3,
  multi4,
  multiBlockedHint,
  onSelect
}: MultiFingerGestureStripProps) {
  const { t } = useI18n();
  return (
    <div class="tp-inner-gestures" role="group" aria-label={t("map.multiAria")}>
      {([
        { fingers: 2 as const, label: t("map.fingers", { count: 2 }), items: multi2 },
        { fingers: 3 as const, label: t("map.fingers", { count: 3 }), items: multi3 },
        { fingers: 4 as const, label: t("map.fingers", { count: 4 }), items: multi4 }
      ]).map((pill) => {
        const active = sameSelection(selection, { kind: "multi", fingers: pill.fingers });
        const hasConflict = pill.items.some((b) => b.conflict);
        const showWindowsHint = pill.fingers >= 3 && multiBlockedHint;
        const is3Drag = pill.fingers === 3 && snapshot.flags.uc_parmak_modu === "ThreeFingerDrag";
        return (
          <button
            key={pill.fingers}
            type="button"
            class="tp-inner-chip"
            aria-pressed={active}
            title={
              pill.fingers === 2
                ? t("map.multi2Title")
                : showWindowsHint
                  ? t("map.multiWarnTitle")
                  : is3Drag
                    ? t("map.multi3DragTitle")
                    : t("map.multiDefaultTitle", { label: pill.label })
            }
            onClick={() => onSelect({ kind: "multi", fingers: pill.fingers })}
          >
            <span>{is3Drag ? t("map.fingers3Drag") : pill.label}</span>
            {showWindowsHint && (
              <span
                class="tp-warn-dot"
                title={t("map.multiWarnDotTitle")}
                aria-label={t("map.multiWarnDotAria")}
              />
            )}
            {hasConflict && <span class="tp-conflict-dot" title={t("map.conflictingBinding")} />}
            <span class="tp-count-badge num">{pill.items.length}</span>
          </button>
        );
      })}
    </div>
  );
}
