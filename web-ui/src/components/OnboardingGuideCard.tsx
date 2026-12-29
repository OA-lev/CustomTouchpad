import { useEffect, useState } from "preact/hooks";
import { onBridgeEvent } from "../bridge/client";
import type { AppBootstrapState, CalismaModu, LiveTouchEvent, NavTabId } from "../bridge/types";
import type { GuideMissionId, GuideState } from "../guide/guideStore";
import { useI18n } from "../i18n";

interface OnboardingGuideCardProps {
  state: AppBootstrapState;
  compact?: boolean;
  guideState?: GuideState;
  onSetMode: (mode: CalismaModu) => void;
  onOpenSurfaceSetup?: () => void;
  onNavigateMap?: () => void;
  onNavigateTab?: (tab: NavTabId) => void;
  onOpenBlueprints?: () => void;
  onStartMission?: (missionId: GuideMissionId) => void;
  onDismiss: () => void;
}

export function OnboardingGuideCard({
  state,
  compact = false,
  guideState,
  onSetMode,
  onOpenSurfaceSetup,
  onNavigateMap,
  onNavigateTab,
  onOpenBlueprints,
  onStartMission,
  onDismiss
}: OnboardingGuideCardProps) {
  const { t } = useI18n();
  const [sawLiveTouch, setSawLiveTouch] = useState(false);

  useEffect(() => {
    const unsub = onBridgeEvent<LiveTouchEvent>("touch.live", (ev) => {
      if (ev && ev.active) setSawLiveTouch(true);
    });
    return () => unsub();
  }, []);

  const isCommandMode = state.mode === "Etkin";
  const touchDetected = sawLiveTouch || !state.deviceMissing;
  const trialDetected =
    sawLiveTouch ||
    (state.status || "").includes("Diagnostic:") ||
    (state.status || "").includes("Tanı:") ||
    (state.recentEvents ?? []).some((e) => (e.text || "").includes("Diagnostic:") || (e.text || "").includes("Tanı:"));
  const isHybrid = state.settings.yuzey_modu === "HibritCerceve";

  const steps = [
    {
      id: "touch",
      num: "1",
      title: t("guideCard.step1.title"),
      desc: touchDetected
        ? t("guideCard.step1.done")
        : t("guideCard.step1.todo"),
      done: touchDetected
    },
    {
      id: "preview",
      num: "2",
      title: t("guideCard.step2.title"),
      desc: isCommandMode
        ? t("guideCard.step2.cmd")
        : trialDetected
          ? t("guideCard.step2.signal")
          : isHybrid
            ? t("guideCard.step2.hybrid")
            : t("guideCard.step2.full"),
      done: trialDetected || isCommandMode
    },
    {
      id: "command",
      num: "3",
      title: t("guideCard.step3.title"),
      desc: "",
      done: isCommandMode,
      isCommandStep: true
    }
  ];

  const handleOpenMap = () => {
    if (onStartMission) onStartMission("map");
    else if (onNavigateTab) onNavigateTab("map");
    else onNavigateMap?.();
  };

  const handleOpenMacros = () => {
    if (onStartMission) onStartMission("macro");
    else if (onOpenBlueprints) onOpenBlueprints();
    else onNavigateTab?.("macros");
  };

  const handleOpenGestures = () => {
    if (onStartMission) onStartMission("gesture");
    else onNavigateTab?.("gestures");
  };

  const handleOpenClipboard = () => {
    if (onStartMission) onStartMission("clipboard");
    else onNavigateTab?.("tools");
  };

  const missionDone = (id: GuideMissionId) => Boolean(guideState?.completed.includes(id));
  const missionActive = (id: GuideMissionId) => guideState?.activeMission === id && !missionDone(id);
  const missionMarker = (id: GuideMissionId) => (missionDone(id) ? "✓" : missionActive(id) ? "●" : "○");

  if (compact) {
    const doneCount = steps.filter((s) => s.done).length;
    return (
      <section class="surface-panel onboarding-guide onboarding-guide--compact" aria-label={t("guideCard.title")}>
        <div class="onboarding-guide-head">
          <div class="onboarding-guide-titles">
            <strong>{t("guideCard.title")}</strong>
            <span class="onboarding-guide-progress num">{t("guideCard.stepsProgress", { done: doneCount })}</span>
          </div>
          <div class="onboarding-guide-actions">
            {!isCommandMode ? (
              <button
                type="button"
                class="btn btn--primary btn--compact"
                onClick={() => onSetMode("Etkin")}
              >
                {t("guideCard.enableCommand")}
              </button>
            ) : null}
            {onNavigateMap || onNavigateTab ? (
              <button type="button" class="btn btn--compact" onClick={handleOpenMap}>
                {t("guide.mission.map")}
              </button>
            ) : null}
            <button
              type="button"
              class="btn btn--ghost btn--compact"
              onClick={onDismiss}
              aria-label={t("guideCard.dismissAria")}
            >
              {t("common.dismiss")}
            </button>
          </div>
        </div>
      </section>
    );
  }

  return (
    <section class="surface-panel onboarding-guide" aria-label={t("guideCard.title")}>
      <div class="onboarding-guide-head">
        <div class="onboarding-guide-titles">
          <h2 class="onboarding-guide-title">{t("guideCard.title")}</h2>
        </div>
        <div class="onboarding-guide-actions">
          {onOpenSurfaceSetup ? (
            <button type="button" class="btn btn--compact" onClick={onOpenSurfaceSetup}>
              {t("guideCard.layoutBtn", { layout: isHybrid ? t("map.surface.hybrid") : t("map.surface.full") })}
            </button>
          ) : null}
          <button
            type="button"
            class="btn btn--ghost btn--compact"
            onClick={onDismiss}
            aria-label={t("guideCard.dismissAria")}
          >
            {t("common.dismiss")}
          </button>
        </div>
      </div>

      <ol class="onboarding-guide-steps">
        {steps.map((step) => (
          <li
            key={step.id}
            class={`onboarding-step${step.done ? " is-done" : ""}${step.isCommandStep ? " onboarding-step--action" : ""}`}
          >
            <div class="onboarding-step-head">
              <span class="onboarding-step-badge num">{step.done ? "✓" : step.num}</span>
              <strong class="onboarding-step-title">{step.title}</strong>
            </div>
            {step.isCommandStep ? (
              <div class="onboarding-step-cta">
                {!isCommandMode ? (
                  <button
                    type="button"
                    class="btn btn--primary btn--compact"
                    onClick={() => onSetMode("Etkin")}
                  >
                    {t("guideCard.enableCommand")}
                  </button>
                ) : (
                  <button
                    type="button"
                    class="btn btn--compact"
                    onClick={() => onSetMode("Tani")}
                  >
                    {t("guideCard.switchDiagnostic")}
                  </button>
                )}
              </div>
            ) : (
              <p class="onboarding-step-desc">{step.desc}</p>
            )}
          </li>
        ))}
      </ol>

      {onStartMission || onNavigateTab || onNavigateMap || onOpenBlueprints ? (
        <div class="onboarding-next-block" aria-label={t("guideCard.nextTitle")}>
          <span class="onboarding-next-caption">{t("guideCard.nextTitle")}</span>
          <div class="onboarding-next-actions">
            {onStartMission || onNavigateTab || onNavigateMap ? (
              <button
                type="button"
                class={`onboarding-next-item${missionDone("map") ? " is-done" : missionActive("map") ? " is-active" : ""}`}
                onClick={handleOpenMap}
              >
                <span class="onboarding-next-item-left">
                  <span class="onboarding-mission-check" aria-hidden="true">{missionMarker("map")}</span>
                  <strong>{t("guide.mission.map")}</strong>
                </span>
                <span class="onboarding-mission-arrow" aria-hidden="true">›</span>
              </button>
            ) : null}
            {onStartMission || onNavigateTab ? (
              <button
                type="button"
                class={`onboarding-next-item${missionDone("gesture") ? " is-done" : missionActive("gesture") ? " is-active" : ""}`}
                onClick={handleOpenGestures}
              >
                <span class="onboarding-next-item-left">
                  <span class="onboarding-mission-check" aria-hidden="true">{missionMarker("gesture")}</span>
                  <strong>{t("guide.mission.gesture")}</strong>
                </span>
                <span class="onboarding-mission-arrow" aria-hidden="true">›</span>
              </button>
            ) : null}
            {onStartMission || onOpenBlueprints || onNavigateTab ? (
              <button
                type="button"
                class={`onboarding-next-item${missionDone("macro") ? " is-done" : missionActive("macro") ? " is-active" : ""}`}
                onClick={handleOpenMacros}
              >
                <span class="onboarding-next-item-left">
                  <span class="onboarding-mission-check" aria-hidden="true">{missionMarker("macro")}</span>
                  <strong>{t("guide.mission.macro")}</strong>
                </span>
                <span class="onboarding-mission-arrow" aria-hidden="true">›</span>
              </button>
            ) : null}
            {onStartMission || onNavigateTab ? (
              <button
                type="button"
                class={`onboarding-next-item${missionDone("clipboard") ? " is-done" : missionActive("clipboard") ? " is-active" : ""}`}
                onClick={handleOpenClipboard}
              >
                <span class="onboarding-next-item-left">
                  <span class="onboarding-mission-check" aria-hidden="true">{missionMarker("clipboard")}</span>
                  <strong>{t("guide.mission.clipboard")}</strong>
                </span>
                <span class="onboarding-mission-arrow" aria-hidden="true">›</span>
              </button>
            ) : null}
          </div>
        </div>
      ) : null}
    </section>
  );
}
