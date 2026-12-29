import { useI18n } from "../../i18n";
import type { ExampleMacroSpec, MiniTraceKind } from "./exampleTypes";

interface ExampleGalleryCardProps {
  spec: ExampleMacroSpec;
  onSelect: (id: string) => void;
}

function MiniTraceSvg({ kind }: { kind: MiniTraceKind }) {
  switch (kind) {
    case "loop-ocr":
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <path class="ex-trace-line" d="M24 38 H188 M188 38 V58 H58 V38" />
          <rect class="ex-trace-box" x="18" y="26" width="32" height="24" rx="3" />
          <rect class="ex-trace-box ex-trace-box--accent" x="74" y="22" width="44" height="32" rx="3" />
          <path class="ex-trace-accent" d="M90 38 H102 M96 32 V44" />
          <polygon class="ex-trace-box" points="150,24 168,38 150,52 132,38" />
          <circle class="ex-trace-node" cx="192" cy="38" r="5" />
          <path class="ex-trace-flow" d="M50 38 H74 M118 38 H132 M168 38 H187" />
        </svg>
      );
    case "clean-pipe":
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <path class="ex-trace-line" d="M56 38 H164" />
          <rect class="ex-trace-box" x="18" y="24" width="38" height="28" rx="3" />
          <line class="ex-trace-detail" x1="25" y1="33" x2="49" y2="33" />
          <line class="ex-trace-detail" x1="25" y1="40" x2="43" y2="40" />
          <rect class="ex-trace-box ex-trace-box--accent" x="90" y="20" width="40" height="36" rx="18" />
          <path class="ex-trace-accent" d="M102 38 H118 M112 32 L118 38 L112 44" />
          <rect class="ex-trace-box" x="164" y="24" width="38" height="28" rx="3" />
          <line class="ex-trace-detail" x1="171" y1="38" x2="195" y2="38" />
          <path class="ex-trace-flow" d="M56 38 H90 M130 38 H164" />
        </svg>
      );
    case "calc-pipe":
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <path class="ex-trace-line" d="M54 38 H166" />
          <rect class="ex-trace-box" x="18" y="24" width="36" height="28" rx="3" />
          <rect class="ex-trace-box ex-trace-box--accent" x="76" y="22" width="28" height="32" rx="3" />
          <path class="ex-trace-accent" d="M84 38 H96 M90 32 V44" />
          <rect class="ex-trace-box" x="118" y="22" width="28" height="32" rx="3" />
          <path class="ex-trace-detail" d="M126 35 H138 M126 41 H138" />
          <rect class="ex-trace-box" x="166" y="24" width="36" height="28" rx="3" />
          <path class="ex-trace-flow" d="M54 38 H76 M104 38 H118 M146 38 H166" />
        </svg>
      );
    case "watch-bar":
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <rect class="ex-trace-box" x="20" y="28" width="124" height="20" rx="3" />
          <rect class="ex-trace-fill" x="24" y="32" width="76" height="12" rx="2" />
          <path class="ex-trace-line" d="M144 38 H172 M172 38 V20 H196 M172 38 V56 H196" />
          <circle class="ex-trace-node" cx="198" cy="20" r="4" />
          <circle class="ex-trace-node ex-trace-node--accent" cx="198" cy="56" r="4" />
        </svg>
      );
    case "tab-loop":
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <rect class="ex-trace-box" x="18" y="20" width="96" height="38" rx="3" />
          <line class="ex-trace-detail" x1="18" y1="31" x2="114" y2="31" />
          <rect class="ex-trace-fill" x="22" y="23" width="24" height="6" rx="1" />
          <path class="ex-trace-line" d="M114 38 H144" />
          <path class="ex-trace-flow" d="M114 38 H144" />
          <rect class="ex-trace-box ex-trace-box--accent" x="144" y="20" width="58" height="38" rx="3" />
          <line class="ex-trace-detail" x1="154" y1="31" x2="192" y2="31" />
          <line class="ex-trace-detail" x1="154" y1="40" x2="188" y2="40" />
          <line class="ex-trace-detail" x1="154" y1="49" x2="180" y2="49" />
        </svg>
      );
    case "gate-table":
    default:
      return (
        <svg class="ex-mini-svg" viewBox="0 0 220 76" aria-hidden="true">
          <rect class="ex-trace-box" x="18" y="22" width="54" height="32" rx="3" />
          <line class="ex-trace-detail" x1="25" y1="33" x2="64" y2="33" />
          <line class="ex-trace-detail" x1="25" y1="43" x2="54" y2="43" />
          <polygon class="ex-trace-box ex-trace-box--accent" points="112,20 132,38 112,56 92,38" />
          <path class="ex-trace-line" d="M72 38 H92 M132 38 H164 M148 38 V22 H194 M148 38 V54 H194" />
          <path class="ex-trace-flow" d="M72 38 H92 M132 38 H148" />
          <circle class="ex-trace-node ex-trace-node--accent" cx="196" cy="22" r="4" />
          <circle class="ex-trace-node" cx="196" cy="54" r="4" />
        </svg>
      );
  }
}

export function ExampleGalleryCard({ spec, onSelect }: ExampleGalleryCardProps) {
  const { t } = useI18n();
  return (
    <button
      type="button"
      class="ex-card"
      onClick={() => onSelect(spec.id)}
    >
      <div class="ex-card-canvas">
        <MiniTraceSvg kind={spec.traceKind} />
      </div>
      <div class="ex-card-body">
        <div class="ex-card-title">{spec.title}</div>
        <div class="ex-card-goal">{spec.goal}</div>
        <div class="ex-card-tags">
          <span class="ex-tag">{spec.tags[0]}</span>
          <span class="ex-tag">{spec.tags[1]}</span>
          {spec.directRun ? <span class="ex-tag ex-tag--ready">{t("ex.readyToRun")}</span> : null}
        </div>
      </div>
    </button>
  );
}
