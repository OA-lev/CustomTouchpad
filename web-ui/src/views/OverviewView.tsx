import { useEffect, useState } from "preact/hooks";
import { bridgeCall } from "../bridge/client";
import type {
  AppBootstrapState,
  CalismaModu,
  ClipboardListSnapshot,
  GestureItemDto,
  GestureStudioSnapshot,
  MapZoneSelection,
  NavTabId,
  SettingsSnapshot
} from "../bridge/types";
import { GestureSvgPreview } from "../components/GestureSvgPreview";
import { HelpTip } from "../components/HelpTip";
import { GesturesIcon, MacrosIcon, ToolsIcon, TouchpadMapIcon } from "../components/Icons";
import { OnboardingGuideCard } from "../components/OnboardingGuideCard";
import type { GuideMissionId, GuideState } from "../guide/guideStore";
import { useI18n, type I18nKey } from "../i18n";

type QuickToggleKey = "tik_engelleme" | "imlec_yakalama" | "bloke_jestleri" | "oyun_korumasi";

interface QuickToggleSpec {
  key: QuickToggleKey;
  labelKey: I18nKey;
  onKey: I18nKey;
  offKey: I18nKey;
}

const QUICK_TOGGLES: QuickToggleSpec[] = [
  {
    key: "tik_engelleme",
    labelKey: "overview.toggle.tapBlock.label",
    onKey: "overview.toggle.tapBlock.on",
    offKey: "overview.toggle.tapBlock.off"
  },
  {
    key: "imlec_yakalama",
    labelKey: "overview.toggle.cursorFreeze.label",
    onKey: "overview.toggle.cursorFreeze.on",
    offKey: "overview.toggle.cursorFreeze.off"
  },
  {
    key: "bloke_jestleri",
    labelKey: "overview.toggle.overrideGestures.label",
    onKey: "overview.toggle.overrideGestures.on",
    offKey: "overview.toggle.overrideGestures.off"
  },
  {
    key: "oyun_korumasi",
    labelKey: "overview.toggle.gameGuard.label",
    onKey: "overview.toggle.gameGuard.on",
    offKey: "overview.toggle.gameGuard.off"
  }
];

interface OverviewViewProps {
  state: AppBootstrapState;
  busyMode: boolean;
  savingKeys: Partial<Record<QuickToggleKey, boolean>>;
  errorMessage: string | null;
  showOnboardingGuide?: boolean;
  guideState?: GuideState;
  onStartMission?: (missionId: GuideMissionId) => void;
  onReopenOnboardingGuide?: () => void;
  onDismissOnboardingGuide?: () => void;
  onDismissError: () => void;
  onSetMode: (mode: CalismaModu) => void;
  onOpenSurfaceSetup?: () => void;
  onToggleSetting: (key: QuickToggleKey, nextValue: boolean) => void;
  onNavigateTab: (tab: NavTabId) => void;
  onOpenMapSelection?: (selection: MapZoneSelection) => void;
  onOpenBlueprints: () => void;
  onOpenToolsSub: (sub: "clipboard" | "sound") => void;
}

export function OverviewView({
  state,
  savingKeys,
  errorMessage,
  showOnboardingGuide = false,
  guideState,
  onStartMission,
  onReopenOnboardingGuide,
  onDismissOnboardingGuide,
  onDismissError,
  onSetMode,
  onOpenSurfaceSetup,
  onToggleSetting,
  onNavigateTab,
  onOpenBlueprints,
  onOpenToolsSub
}: OverviewViewProps) {
  const { t, te } = useI18n();
  const settings: SettingsSnapshot = state.settings;
  const isHybrid = settings.yuzey_modu === "HibritCerceve";
  const recentEvents = state.recentEvents ?? [];

  const [gestureSamples, setGestureSamples] = useState<GestureItemDto[]>([]);
  const [filledSlots, setFilledSlots] = useState<number>(0);

  useEffect(() => {
    let alive = true;
    Promise.all([
      bridgeCall<GestureStudioSnapshot>("gesture.list").catch(() => null),
      bridgeCall<ClipboardListSnapshot>("clipboard.list").catch(() => null)
    ]).then(([gRes, cRes]) => {
      if (!alive) return;
      setGestureSamples((gRes?.gestures ?? []).slice(0, 3));
      const slots = cRes?.slots ?? [];
      setFilledSlots(slots.filter((s) => s.filled).length);
    });
    return () => {
      alive = false;
    };
  }, [state.counts.gestures]);

  return (
    <div class="overview-shell">
      {errorMessage ? (
        <div class="error-inline-banner" role="alert">
          <span>{te(errorMessage)}</span>
          <button type="button" class="btn btn--compact" onClick={onDismissError}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      {state.deviceMissing && !showOnboardingGuide ? (
        <div class="overview-device-bar" role="status">
          <span>
            {t("overview.deviceMissing")}
          </span>
        </div>
      ) : null}

      {showOnboardingGuide && onDismissOnboardingGuide ? (
        <OnboardingGuideCard
          state={state}
          guideState={guideState}
          onStartMission={onStartMission}
          onSetMode={onSetMode}
          onOpenSurfaceSetup={onOpenSurfaceSetup}
          onNavigateTab={onNavigateTab}
          onOpenBlueprints={onOpenBlueprints}
          onDismiss={onDismissOnboardingGuide}
        />
      ) : onReopenOnboardingGuide ? (
        <div class="overview-guide-reopen">
          <button
            type="button"
            class="btn btn--ghost btn--compact"
            onClick={onReopenOnboardingGuide}
          >
            {t("common.guide")}
          </button>
        </div>
      ) : null}

      <div class="overview-hub">
        {/* SOL / ANA ALAN: Üst Ekranların Canlı Dağıtım Özeti */}
        <section class="overview-hub-grid" aria-label={t("overview.quickCardsAria")}>
          {/* 1. Touchpad haritası */}
          <div
            role="button"
            tabIndex={0}
            class="surface-panel hub-card"
            onClick={() => onNavigateTab("map")}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.preventDefault();
                onNavigateTab("map");
              }
            }}
          >
            <div class="hub-card-head">
              <div class="hub-card-title">
                <TouchpadMapIcon />
                <h2>{t("nav.map")}</h2>
              </div>
              <span class="macro-tech-badge">
                {isHybrid ? t("overview.map.hybridBadge") : t("overview.map.fullBadge")}
              </span>
            </div>

            <div class="hub-card-body">
              <p class="hub-card-sub">
                {t("overview.map.subDefault")}
              </p>
            </div>

            <div class="hub-card-foot">
              <span class="hub-card-link">{t("overview.map.openLink")}</span>
            </div>
          </div>

          {/* 2. Makrolar */}
          <div
            role="button"
            tabIndex={0}
            class="surface-panel hub-card"
            onClick={() => onNavigateTab("macros")}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.preventDefault();
                onNavigateTab("macros");
              }
            }}
          >
            <div class="hub-card-head">
              <div class="hub-card-title">
                <MacrosIcon />
                <h2>{t("nav.macros")}</h2>
              </div>
              <span class="macro-tech-badge num">{t("overview.macros.countBadge", { count: state.counts.macros })}</span>
            </div>

            <div class="hub-card-body">
              <p class="hub-card-sub">
                {t("overview.macros.sub")}
              </p>
            </div>

            <div class="hub-card-foot">
              <span class="hub-card-link">{t("overview.macros.myMacros")}</span>
            </div>
          </div>

          {/* 3. Jestler */}
          <div
            role="button"
            tabIndex={0}
            class="surface-panel hub-card"
            onClick={() => onNavigateTab("gestures")}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.preventDefault();
                onNavigateTab("gestures");
              }
            }}
          >
            <div class="hub-card-head">
              <div class="hub-card-title">
                <GesturesIcon />
                <h2>{t("nav.gestures")}</h2>
              </div>
              <span class="macro-tech-badge num">{t("overview.gestures.countBadge", { count: state.counts.gestures })}</span>
            </div>

            <div class="hub-card-body">
              {gestureSamples.length === 0 ? (
                <p class="hub-card-sub">
                  {t("overview.gestures.empty")}
                </p>
              ) : (
                <div class="hub-gesture-strip">
                  {gestureSamples.map((g) => (
                    <div key={g.name} class="hub-gesture-chip">
                      <GestureSvgPreview points={g.points} size={32} />
                      <span class="hub-gesture-name" title={g.name}>{g.name}</span>
                    </div>
                  ))}
                </div>
              )}
            </div>

            <div class="hub-card-foot">
              <span class="hub-card-link">{t("overview.gestures.openLink")}</span>
            </div>
          </div>

          {/* 4. Araçlar */}
          <div
            role="button"
            tabIndex={0}
            class="surface-panel hub-card"
            onClick={() => onOpenToolsSub("clipboard")}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.preventDefault();
                onOpenToolsSub("clipboard");
              }
            }}
          >
            <div class="hub-card-head">
              <div class="hub-card-title">
                <ToolsIcon />
                <h2>{t("nav.tools")}</h2>
              </div>
              <span class="macro-tech-badge num">
                {t("overview.tools.countBadge", { slots: filledSlots, sounds: state.counts.sounds })}
              </span>
            </div>

            <div class="hub-card-body">
              <p class="hub-card-sub">
                {t("overview.tools.sub")}
              </p>
            </div>

            <div class="hub-card-foot">
              <div class="hub-quick-actions">
                <button
                  type="button"
                  class="btn btn--compact"
                  onClick={(e) => {
                    e.stopPropagation();
                    onOpenToolsSub("clipboard");
                  }}
                >
                  {t("overview.tools.clipboardBtn")}
                </button>
                <button
                  type="button"
                  class="btn btn--compact"
                  onClick={(e) => {
                    e.stopPropagation();
                    onOpenToolsSub("sound");
                  }}
                >
                  {t("overview.tools.soundBtn")}
                </button>
              </div>
              <span class="hub-card-link">{t("overview.tools.openLink")}</span>
            </div>
          </div>
        </section>

        {/* SAĞ SÜTUN: Anlık Fizik/Koruma Anahtarları + Son Olaylar */}
        <aside class="overview-aside">
          <section class="surface-panel rack-panel" aria-label={t("overview.rack.aria")}>
            <div class="rack-header">
              <h2 class="section-title">{t("overview.rack.title")}</h2>
            </div>
            <div class="rack-list">
              {QUICK_TOGGLES.map((item) => {
                const label = t(item.labelKey);
                const checked = Boolean(settings[item.key]);
                const autoManaged = isHybrid && (item.key === "tik_engelleme" || item.key === "imlec_yakalama");
                const pending = Boolean(savingKeys[item.key]) || autoManaged;
                return (
                  <div
                    key={item.key}
                    class={`rack-row ${pending ? "is-disabled" : ""}`}
                    title={autoManaged ? t("overview.rack.autoHybridTitle") : undefined}
                  >
                    <div class="toggle-copy">
                      <div class="toggle-label-row">
                        <span class="toggle-label">{label}</span>
                        <HelpTip
                          title={label}
                          onText={t(item.onKey)}
                          offText={t(item.offKey)}
                          align="right"
                        />
                      </div>
                    </div>
                    <button
                      type="button"
                      role="switch"
                      aria-checked={checked}
                      aria-label={label}
                      disabled={pending}
                      class="switch-track switch-track-btn"
                      onClick={() => onToggleSetting(item.key, !checked)}
                    >
                      <span class="switch-thumb" aria-hidden="true" />
                    </button>
                  </div>
                );
              })}
            </div>
          </section>

          <section class="surface-panel ledger-panel" aria-label={t("overview.events.aria")}>
            <div class="rack-header rack-header--split">
              <h2 class="section-title">{t("overview.events.title")}</h2>
              <button
                type="button"
                class="text-action-link"
                onClick={() => onNavigateTab("diagnostics")}
                title={t("overview.events.openLiveLogTitle")}
              >
                <span>{t("overview.events.openLiveLog")}</span>
              </button>
            </div>

            <div class="ledger-scroll">
              {recentEvents.length === 0 ? (
                <div class="empty-state">
                  {t("overview.events.empty")}
                </div>
              ) : (
                <div class="event-list">
                  {recentEvents.slice(0, 8).map((ev, index) => (
                    <div class="event-row" key={`${ev.time}-${index}`}>
                      <span class="event-time num">{ev.time}</span>
                      <span class="event-text">{ev.text}</span>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </section>
        </aside>
      </div>
    </div>
  );
}
