import { useEffect, useRef } from "preact/hooks";
import type { CalismaModu, NavTabId } from "../bridge/types";
import { getGuideMissionTitle, resolveGuideStepPrompt, type GuideMissionDef, type GuideStepDef } from "../guide/guideStore";
import { useI18n } from "../i18n";

interface GuideStripProps {
  mission: GuideMissionDef;
  step: GuideStepDef;
  index: number;
  total: number;
  activeTab: NavTabId;
  surfaceMode?: string;
  currentMode?: CalismaModu;
  onEnableCommandMode?: () => void;
  onReturnToStep: () => void;
  onSkip: () => void;
  onExit: () => void;
}

export function GuideStrip({
  mission,
  step,
  index,
  total,
  activeTab,
  surfaceMode,
  currentMode,
  onEnableCommandMode,
  onReturnToStep,
  onSkip,
  onExit
}: GuideStripProps) {
  const { lang, t } = useI18n();
  const missionTitle = getGuideMissionTitle(mission.id, lang);
  const offTab = activeTab !== step.tab;
  const activeRowRef = useRef<HTMLLIElement | null>(null);

  useEffect(() => {
    activeRowRef.current?.scrollIntoView({ block: "nearest" });
  }, [mission.id, index]);

  return (
    <section class="guide-list-panel" role="region" aria-label={t("guide.stepsAria", { title: missionTitle })}>
      <div class="guide-list-head">
        <div class="guide-list-title-wrap">
          <strong class="guide-list-title">{missionTitle}</strong>
          <span class="guide-list-progress num">
            {index}/{total}
          </span>
        </div>
        <div class="guide-list-actions">
          {step.boostTest && currentMode && currentMode !== "Etkin" && onEnableCommandMode ? (
            <button
              type="button"
              class="btn btn--primary btn--compact guide-pulse"
              onClick={onEnableCommandMode}
            >
              {t("guideCard.enableCommand")}
            </button>
          ) : null}
          {offTab ? (
            <button
              type="button"
              class="btn btn--primary btn--compact guide-pulse"
              onClick={onReturnToStep}
            >
              {t("guide.go")}
            </button>
          ) : null}
          <button type="button" class="btn btn--compact" onClick={onSkip}>
            {t("guide.skip")}
          </button>
          <button
            type="button"
            class="btn btn--ghost btn--compact"
            aria-label={t("guide.hideAria")}
            onClick={onExit}
          >
            ×
          </button>
        </div>
      </div>

      <ol class="guide-list-rows">
        {mission.steps.map((s, i) => {
          const isDone = i < index;
          const isActive = i === index;
          return (
            <li
              key={s.target}
              ref={isActive ? activeRowRef : undefined}
              class={`guide-list-row${isDone ? " is-done" : ""}${isActive ? " is-active" : " is-upcoming"}`}
              aria-current={isActive ? "step" : undefined}
            >
              <span class="guide-list-marker" aria-hidden="true">
                {isDone ? "✓" : isActive ? "▸" : "○"}
              </span>
              <span class="guide-list-text">{resolveGuideStepPrompt(s, surfaceMode, lang)}</span>
            </li>
          );
        })}
      </ol>
    </section>
  );
}
