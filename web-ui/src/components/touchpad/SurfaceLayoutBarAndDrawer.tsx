import { useEffect } from "preact/hooks";
import type {
  SettingsPatchPayload,
  SurfaceMode,
  TouchpadMapSnapshot
} from "../../bridge/types";
import { useI18n } from "../../i18n";

interface SurfaceLayoutBarAndDrawerProps {
  isHybrid: boolean;
  hybrid?: TouchpadMapSnapshot["hybrid"];
  drawerOpen: boolean;
  onToggleDrawer?: () => void;
  onSwitchSurfaceMode?: (mode: SurfaceMode) => void;
  onPatchHybridOption?: (patch: SettingsPatchPayload) => Promise<void>;
}

export function SurfaceLayoutBarAndDrawer({
  isHybrid,
  hybrid,
  drawerOpen,
  onToggleDrawer,
  onSwitchSurfaceMode,
  onPatchHybridOption
}: SurfaceLayoutBarAndDrawerProps) {
  const { t } = useI18n();
  useEffect(() => {
    if (!drawerOpen || !isHybrid) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        onToggleDrawer?.();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [drawerOpen, isHybrid, onToggleDrawer]);

  return (
    <>
      {/* Yüzey Düzeni Seçici Barı — Tam Yüzey / Hibrit Çerçeve ortalanmış */}
      <div class="tp-surface-bar">
        <div class="segment-group tp-surface-segment" role="group" aria-label={t("map.surfaceAria")}>
          <button
            type="button"
            class="segment-btn"
            aria-pressed={!isHybrid}
            onClick={() => onSwitchSurfaceMode?.("TamYuzey")}
          >
            {t("map.surface.full")}
          </button>
          <button
            type="button"
            class="segment-btn"
            aria-pressed={isHybrid}
            onClick={() => onSwitchSurfaceMode?.("HibritCerceve")}
          >
            {t("map.surface.hybrid")}
          </button>
        </div>
      </div>

      {/* Hibrit Hızlı Düzen Ayarları — Yumuşak Açılır Pencere */}
      {isHybrid && drawerOpen && hybrid && (
        <div
          class="tp-hybrid-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label={t("map.layoutSettingsAria")}
          onClick={(e) => {
            if (e.target === e.currentTarget) onToggleDrawer?.();
          }}
        >
          <div class="tp-hybrid-modal">
            <div class="tp-hybrid-modal-head">
              <h3 class="tp-hybrid-modal-title">{t("map.layoutSettingsTitle")}</h3>
              <button
                type="button"
                class="tp-hybrid-modal-close"
                aria-label={t("common.close")}
                onClick={() => onToggleDrawer?.()}
              >
                ×
              </button>
            </div>
            <div class="tp-hybrid-modal-body">
              <label class="ob-q-row">
                <div class="ob-q-copy">
                  <span class="ob-q-title">{t("map.primarySliderLabel", { edge: t("map.edge.leftLower") })}</span>
                  <span class="ob-q-desc">{t("map.primarySliderDesc")}</span>
                </div>
                <input
                  type="checkbox"
                  class="ob-switch-input"
                  checked={hybrid.primaryRailVolume}
                  onChange={(e) =>
                    void onPatchHybridOption?.({ hibrit_birincil_ses: (e.target as HTMLInputElement).checked })
                  }
                />
              </label>

              <label class="ob-q-row">
                <div class="ob-q-copy">
                  <span class="ob-q-title">{t("map.secondaryEdgeLabel", { edge: t("map.edge.rightLower") })}</span>
                  <span class="ob-q-desc">{t("map.secondaryEdgeDesc")}</span>
                </div>
                <input
                  type="checkbox"
                  class="ob-switch-input"
                  checked={hybrid.secondaryRailOptIn}
                  onChange={(e) =>
                    void onPatchHybridOption?.({ hibrit_ikincil_kenar: (e.target as HTMLInputElement).checked })
                  }
                />
              </label>

              <label class="ob-q-row">
                <div class="ob-q-copy">
                  <span class="ob-q-title">{t("map.drawTrigger")}</span>
                  <span class="ob-q-desc">{t("map.drawTriggerDesc")}</span>
                </div>
                <input
                  type="checkbox"
                  class="ob-switch-input"
                  checked={hybrid.drawTrigger !== "Kapali"}
                  onChange={(e) =>
                    void onPatchHybridOption?.({
                      hibrit_cizim_tetigi: (e.target as HTMLInputElement).checked ? "KoseIceCek" : "Kapali"
                    })
                  }
                />
              </label>
            </div>
          </div>
        </div>
      )}
    </>
  );
}
