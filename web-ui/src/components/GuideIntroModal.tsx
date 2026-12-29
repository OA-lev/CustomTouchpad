import { useEffect } from "preact/hooks";
import type { GuideIntroKey } from "../guide/guideStore";
import { useI18n, type I18nKey } from "../i18n";

interface GuideIntroModalProps {
  introKey: GuideIntroKey;
  onConfirm: () => void;
}

const INTRO_KEYS: Record<GuideIntroKey, { title: I18nKey; bullets: I18nKey[] }> = {
  "map:HibritCerceve": {
    title: "guide.intro.mapHybrid.title",
    bullets: [
      "guide.intro.mapHybrid.b1",
      "guide.intro.mapHybrid.b2",
      "guide.intro.mapHybrid.b3",
      "guide.intro.mapHybrid.b4"
    ]
  },
  "map:TamYuzey": {
    title: "guide.intro.mapFull.title",
    bullets: [
      "guide.intro.mapFull.b1",
      "guide.intro.mapFull.b2",
      "guide.intro.mapFull.b3",
      "guide.intro.mapFull.b4"
    ]
  },
  gesture: {
    title: "guide.intro.gesture.title",
    bullets: [
      "guide.intro.gesture.b1",
      "guide.intro.gesture.b2"
    ]
  },
  macro: {
    title: "guide.intro.macro.title",
    bullets: [
      "guide.intro.macro.b1",
      "guide.intro.macro.b2",
      "guide.intro.macro.b3"
    ]
  },
  clipboard: {
    title: "guide.intro.clipboard.title",
    bullets: [
      "guide.intro.clipboard.b1",
      "guide.intro.clipboard.b2",
      "guide.intro.clipboard.b3"
    ]
  }
};

export function GuideIntroModal({ introKey, onConfirm }: GuideIntroModalProps) {
  const { t } = useI18n();
  const content = INTRO_KEYS[introKey];

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape" || e.key === "Enter") {
        e.preventDefault();
        onConfirm();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [onConfirm]);

  return (
    <div class="guide-intro-backdrop" role="presentation">
      <div
        class="guide-intro-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby="guide-intro-title"
      >
        <h2 id="guide-intro-title" class="guide-intro-title">
          {t(content.title)}
        </h2>
        <ul class="guide-intro-list">
          {content.bullets.map((bKey) => (
            <li key={bKey}>{t(bKey)}</li>
          ))}
        </ul>
        <div class="guide-intro-foot">
          <button
            type="button"
            class="btn btn--primary"
            onClick={onConfirm}
          >
            {t("guide.intro.ok")}
          </button>
        </div>
      </div>
    </div>
  );
}
