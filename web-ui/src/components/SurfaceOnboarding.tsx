import { useEffect, useRef, useState } from "preact/hooks";
import type { RefObject } from "preact";
import { bridgeCall, isWebViewBridgeAvailable } from "../bridge/client";
import type {
  HybridDrawTrigger,
  HybridHandedness,
  LiveTouchEvent,
  SettingsPatchPayload,
  SurfaceMode,
  ThemePreference,
  UiLanguage
} from "../bridge/types";

export interface HybridTuneState {
  handedness: HybridHandedness;
  bottomPhysicalClick: boolean;
  primaryRailVolume: boolean;
  secondaryRailOptIn: boolean;
  drawTrigger: HybridDrawTrigger;
}

interface SurfaceOnboardingProps {
  mode: "choose" | "hybrid-tune";
  initialTune: HybridTuneState;
  isExistingUser?: boolean;
  externalMouseDetected?: boolean;
  lang?: UiLanguage;
  onSetLanguage?: (lang: UiLanguage) => void;
  theme?: ThemePreference;
  resolvedTheme?: "dark" | "light";
  onSetTheme?: (tema: ThemePreference) => void;
  onCompleteFullSurface: () => Promise<void>;
  onCompleteHybrid: (tune: HybridTuneState) => Promise<void>;
  onSkip: () => Promise<void>;
  onCancel?: () => void;
}

function useLiveFingerDot(
  dotRef: RefObject<SVGGElement>,
  viewW: number,
  viewH: number,
  onZone?: (zone: string, active: boolean) => void
) {
  const onZoneRef = useRef(onZone);
  onZoneRef.current = onZone;

  useEffect(() => {
    let rafId = 0;
    let latest: LiveTouchEvent | null = null;
    let lastZone = "";
    let lastActive = false;

    const handler = (ev: Event) => {
      const detail = (ev as CustomEvent<LiveTouchEvent>).detail;
      if (!detail) return;
      latest = detail;
      if (!rafId) {
        rafId = window.requestAnimationFrame(() => {
          rafId = 0;
          const el = dotRef.current;
          if (!el || !latest) return;
          const x = (Math.max(0, Math.min(1, latest.nx)) * viewW).toFixed(1);
          const y = (Math.max(0, Math.min(1, latest.ny)) * viewH).toFixed(1);
          el.style.transform = `translate3d(${x}px, ${y}px, 0)`;
          el.style.opacity = latest.active ? "1" : "0";
          if (onZoneRef.current && (latest.zone !== lastZone || latest.active !== lastActive)) {
            lastZone = latest.zone;
            lastActive = latest.active;
            onZoneRef.current(latest.zone, latest.active);
          }
        });
      }
    };

    window.addEventListener("ptp:live-touch", handler);
    return () => {
      window.removeEventListener("ptp:live-touch", handler);
      if (rafId) window.cancelAnimationFrame(rafId);
    };
  }, [dotRef, viewW, viewH]);
}

function FullSurfaceSchematic({ dotRef }: { dotRef: RefObject<SVGGElement> }) {
  return (
    <svg class="ob-schematic-svg" viewBox="0 0 320 200" aria-hidden="true">
      <rect class="ob-pad-border ob-draw-line" x="6" y="6" width="308" height="188" rx="8" />
      {/* 3x2 grid */}
      <line class="ob-grid-line ob-draw-line" x1="108" y1="6" x2="108" y2="194" />
      <line class="ob-grid-line ob-draw-line" x1="212" y1="6" x2="212" y2="194" />
      <line class="ob-grid-line ob-draw-line" x1="6" y1="100" x2="314" y2="100" />
      {/* Subtle region numbers */}
      <text class="ob-cell-label" x="20" y="26">1</text>
      <text class="ob-cell-label" x="122" y="26">2</text>
      <text class="ob-cell-label" x="226" y="26">3</text>
      <text class="ob-cell-label" x="20" y="120">4</text>
      <text class="ob-cell-label" x="122" y="120">5</text>
      <text class="ob-cell-label" x="226" y="120">6</text>
      {/* Hover choreography: soft region pulse + gesture stroke */}
      <rect class="cell-hit" x="110" y="8" width="100" height="90" rx="4" />
      <path
        class="gesture-stroke"
        d="M 105 142 C 122 86, 152 62, 168 118 C 180 156, 206 122, 224 72"
      />
      {/* Live finger indicator (passive HID telemetry) */}
      <g ref={dotRef} class="live-finger live-finger--accent">
        <circle r="11" class="live-finger-halo" />
        <circle r="4.5" class="live-finger-core" />
      </g>
    </svg>
  );
}

import { translate } from "../i18n";

function formatLiveZoneLabel(zone: string, lang: UiLanguage = "en"): string {
  switch (zone) {
    case "Merkez":
      return translate(lang, "ob.zone.mouse");
    case "K1":
      return translate(lang, "ob.zone.k1");
    case "K2":
      return translate(lang, "ob.zone.k2");
    case "K3":
      return translate(lang, "ob.zone.k3");
    case "K4":
      return translate(lang, "ob.zone.k4");
    case "SolKenar":
      return translate(lang, "ob.zone.leftEdge");
    case "SagKenar":
      return translate(lang, "ob.zone.rightEdge");
    case "UstOrta":
      return translate(lang, "ob.zone.topEdge");
    case "AltOrta":
      return translate(lang, "ob.zone.bottomEdge");
    default:
      return zone || translate(lang, "ob.zone.mouse");
  }
}

export function HybridPreviewSvg({
  tune,
  dotRef,
  interactive = false,
  liveZone = "",
  liveActive = false,
  lang = "en"
}: {
  tune: HybridTuneState;
  dotRef: RefObject<SVGGElement>;
  interactive?: boolean;
  liveZone?: string;
  liveActive?: boolean;
  lang?: UiLanguage;
}) {
  const isLeft = tune.handedness === "Sol";
  const primaryActive = tune.primaryRailVolume;
  const secondaryActive = tune.secondaryRailOptIn;
  const bottomCornersActive = !tune.bottomPhysicalClick;

  const leftRailActive = true;
  const rightRailActive = true;
  const mouseAreaLabel = lang === "tr" ? "Fare alanı" : "Mouse area";
  const volLabel = lang === "tr" ? "Ses" : "Vol";
  const brightLabel = lang === "tr" ? "Işık" : "Bright";
  const leftRailLabel = isLeft ? volLabel : brightLabel;
  const rightRailLabel = isLeft ? brightLabel : volLabel;

  const k1Hot = liveActive && liveZone === "K1";
  const k2Hot = liveActive && liveZone === "K2";
  const k3Hot = liveActive && liveZone === "K3";
  const k4Hot = liveActive && liveZone === "K4";
  const lHot = liveActive && liveZone === "SolKenar";
  const rHot = liveActive && liveZone === "SagKenar";
  const topHot = liveActive && liveZone === "UstOrta";
  const bottomHot = liveActive && liveZone === "AltOrta";

  return (
    <svg class="ob-schematic-svg" viewBox="0 0 320 200" aria-hidden="true">
      <rect class="ob-pad-border ob-draw-line" x="6" y="6" width="308" height="188" rx="8" />

      {/* Center mouse area label */}
      <text class="ob-center-label" x="160" y="112" text-anchor="middle">
        {mouseAreaLabel}
      </text>

      {/* K1 Top-Left L */}
      <path
        class={`ob-zone-shape ob-zone-active ${k1Hot ? "is-hot" : ""}`}
        d="M8 14 A6 6 0 0 1 14 8 H62 V31 H36 V50 H8 Z"
      />
      {/* Top Edge (UstOrta) */}
      <rect
        class={`ob-zone-shape ob-zone-active ${topHot ? "is-hot" : ""}`}
        x="65"
        y="8"
        width="190"
        height="23"
        rx="4"
      />
      {/* K2 Top-Right L */}
      <path
        class={`ob-zone-shape ob-zone-active ${k2Hot ? "is-hot" : ""}`}
        d="M306 8 A6 6 0 0 1 312 14 V50 H284 V31 H258 V8 Z"
      />
      {/* K3 / K4 Bottom Corners (hidden when reserved for bottom physical click) */}
      {bottomCornersActive && (
        <>
          <path
            class={`ob-zone-shape ob-zone-active ${k3Hot ? "is-hot" : ""}`}
            d="M8 150 H36 V169 H62 V192 H14 A6 6 0 0 1 8 186 Z"
          />
          <path
            class={`ob-zone-shape ob-zone-active ${k4Hot ? "is-hot" : ""}`}
            d="M284 150 H312 V186 A6 6 0 0 1 306 192 H258 V169 H284 Z"
          />
        </>
      )}

      {/* Left Rail */}
      <rect
        class={`ob-zone-shape ${leftRailActive ? "ob-zone-active" : "ob-zone-sleep"} ${lHot ? "is-hot" : ""}`}
        x="8"
        y="53"
        width="28"
        height="94"
        rx="4"
      />
      {/* Right Rail */}
      <rect
        class={`ob-zone-shape ${rightRailActive ? "ob-zone-active" : "ob-zone-sleep"} ${rHot ? "is-hot" : ""}`}
        x="284"
        y="53"
        width="28"
        height="94"
        rx="4"
      />

      {interactive && (
        <>
          <text class="ob-zone-tag" x="22" y="25" text-anchor="middle">K1</text>
          <text class="ob-zone-tag" x="298" y="25" text-anchor="middle">K2</text>
          {bottomCornersActive && (
            <>
              <text class="ob-zone-tag" x="22" y="182" text-anchor="middle">K3</text>
              <text class="ob-zone-tag" x="298" y="182" text-anchor="middle">K4</text>
            </>
          )}
          {leftRailActive && (
            <text class="ob-zone-tag-vert" x="22" y="100" text-anchor="middle" transform="rotate(-90 22 100)">
              {leftRailLabel}
            </text>
          )}
          {rightRailActive && (
            <text class="ob-zone-tag-vert" x="298" y="100" text-anchor="middle" transform="rotate(90 298 100)">
              {rightRailLabel}
            </text>
          )}
        </>
      )}

      {/* Hover choreography for choose card */}
      {!interactive && (
        <>
          <g class="center-cursor">
            <path d="M160 92 L160 112 L166 107 L174 107 Z" />
          </g>
          <circle class="rail-thumb" cx={isLeft ? 298 : 22} cy="100" r="5" />
        </>
      )}

      {/* Live finger dot */}
      <g
        ref={dotRef}
        class={`live-finger ${
          liveZone === "Merkez" || liveZone === "AltOrta" || !liveZone
            ? "live-finger--mouse"
            : "live-finger--accent"
        }`}
      >
        <circle r="11" class="live-finger-halo" />
        <circle r="4.5" class="live-finger-core" />
      </g>
    </svg>
  );
}

export function SurfaceOnboarding({
  mode,
  initialTune,
  externalMouseDetected = true,
  lang = "en",
  onSetLanguage,
  theme,
  resolvedTheme,
  onSetTheme,
  onCompleteFullSurface,
  onCompleteHybrid,
  onSkip,
  onCancel
}: SurfaceOnboardingProps) {
  const [step, setStep] = useState<"choose" | "hybrid-tune">(mode);
  const [enteredFromChoose, setEnteredFromChoose] = useState(mode === "choose");
  const [ready, setReady] = useState(false);
  const [saving, setSaving] = useState(false);
  const [tune] = useState<HybridTuneState>(initialTune);
  const [liveZone, setLiveZone] = useState("");
  const [liveActive, setLiveActive] = useState(false);
  const isLight = theme === "Acik" || (theme !== "Koyu" && resolvedTheme === "light");

  const fullDotRef = useRef<SVGGElement>(null);
  const hybridDotRef = useRef<SVGGElement>(null);
  const tuneDotRef = useRef<SVGGElement>(null);

  useLiveFingerDot(fullDotRef, 320, 200);
  useLiveFingerDot(hybridDotRef, 320, 200, (z, a) => {
    setLiveZone(z);
    setLiveActive(a);
  });
  useLiveFingerDot(tuneDotRef, 320, 200, (z, a) => {
    setLiveZone(z);
    setLiveActive(a);
  });

  // 2 rAF + 120ms safety timer so WebView2 paints before entrance transition
  useEffect(() => {
    let raf1 = 0;
    let raf2 = 0;
    const timer = window.setTimeout(() => setReady(true), 120);
    raf1 = window.requestAnimationFrame(() => {
      raf2 = window.requestAnimationFrame(() => setReady(true));
    });
    return () => {
      window.clearTimeout(timer);
      if (raf1) window.cancelAnimationFrame(raf1);
      if (raf2) window.cancelAnimationFrame(raf2);
    };
  }, []);

  // Passive telemetry mode while onboarding is visible so touchpad never locks
  useEffect(() => {
    if (!isWebViewBridgeAvailable()) return;
    void bridgeCall("ui.setPassiveTelemetry", { active: true }).catch(() => {});
    return () => {
      void bridgeCall("ui.setPassiveTelemetry", { active: false }).catch(() => {});
    };
  }, []);

  useEffect(() => {
    setStep(mode);
    setEnteredFromChoose(mode === "choose");
  }, [mode]);

  useEffect(() => {
    if (step !== "choose") return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !saving) {
        e.preventDefault();
        if (onCancel) onCancel();
        else void onSkip();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [step, saving, onCancel, onSkip]);

  async function finishFull() {
    if (saving) return;
    setSaving(true);
    try {
      await onCompleteFullSurface();
    } finally {
      setSaving(false);
    }
  }

  async function finishHybrid() {
    if (saving) return;
    setSaving(true);
    try {
      await onCompleteHybrid(tune);
    } finally {
      setSaving(false);
    }
  }

  return (
    <div class={`ob-root ${ready ? "is-ready" : ""}`} role="dialog" aria-modal="true" aria-label={translate(lang, "ob.dialogAria")}>
      <div class="ob-grain" aria-hidden="true" />
      {(onSetTheme || onSetLanguage) ? (
        <div class="ob-top-controls">
          {onSetTheme ? (
            <div class="segment-group" role="group" aria-label={translate(lang, "theme.dark") + " / " + translate(lang, "theme.light")}>
              <button
                type="button"
                class="segment-btn"
                aria-pressed={!isLight}
                onClick={() => onSetTheme("Koyu")}
              >
                {translate(lang, "theme.dark")}
              </button>
              <button
                type="button"
                class="segment-btn"
                aria-pressed={isLight}
                onClick={() => onSetTheme("Acik")}
              >
                {translate(lang, "theme.light")}
              </button>
            </div>
          ) : null}
          {onSetLanguage ? (
            <div class="segment-group" role="group" aria-label={translate(lang, "settings.language.aria")}>
              {(["en", "tr"] as UiLanguage[]).map((opt) => (
                <button
                  key={opt}
                  type="button"
                  class="segment-btn"
                  aria-pressed={lang === opt}
                  onClick={() => onSetLanguage(opt)}
                >
                  {opt === "en" ? "EN" : "TR"}
                </button>
              ))}
            </div>
          ) : null}
        </div>
      ) : null}
      <div class="ob-stage">
        {step === "choose" ? (
          <>
            <header class="ob-header ob-enter-0">
              <span class="ob-kicker">{translate(lang, "ob.kicker")}</span>
              <h1 class="ob-title">{translate(lang, "ob.chooseTitle")}</h1>
            </header>

            <div class="ob-grid">
              <button
                type="button"
                class="ob-card ob-card--full ob-enter-1"
                disabled={saving}
                onClick={() => void finishFull()}
              >
                <div class="ob-schematic">
                  <FullSurfaceSchematic dotRef={fullDotRef} />
                </div>
                <div class="ob-card-body">
                  <h2 class="ob-card-title">{translate(lang, "ob.full.title")}</h2>
                  <p class="ob-card-lead">
                    {translate(lang, "ob.full.lead")}
                  </p>
                  <ul class="ob-card-list">
                    <li>{translate(lang, "ob.full.b1")}</li>
                    <li>{translate(lang, "ob.full.b2")}</li>
                    <li>{translate(lang, "ob.full.b3")}</li>
                  </ul>
                  <span class="ob-card-cta">{translate(lang, "ob.full.cta")}</span>
                </div>
              </button>

              <button
                type="button"
                class="ob-card ob-card--hybrid ob-enter-2"
                disabled={saving}
                onClick={() => {
                  setEnteredFromChoose(true);
                  setStep("hybrid-tune");
                }}
              >
                <div class="ob-schematic">
                  <HybridPreviewSvg tune={tune} dotRef={hybridDotRef} lang={lang} />
                </div>
                <div class="ob-card-body">
                  <h2 class="ob-card-title">{translate(lang, "ob.hybrid.title")}</h2>
                  {externalMouseDetected === false ? (
                    <div class="ob-rec-banner" role="status">
                      <span class="ob-rec-badge">{translate(lang, "ob.hybrid.recommended")}</span>
                      <span class="ob-rec-text">
                        {translate(lang, "ob.hybrid.recText")}
                      </span>
                    </div>
                  ) : null}
                  <p class="ob-card-lead">
                    {translate(lang, "ob.hybrid.lead")}
                  </p>
                  <ul class="ob-card-list">
                    <li>{translate(lang, "ob.hybrid.b1")}</li>
                    <li>{translate(lang, "ob.hybrid.b2")}</li>
                  </ul>
                  <span class="ob-card-cta">{translate(lang, "ob.hybrid.cta")}</span>
                </div>
              </button>
            </div>

            <footer class="ob-footer ob-enter-3">
              <p class="ob-note">
                {translate(lang, "ob.footerNote")}
              </p>
              <button
                type="button"
                class="ob-skip-btn"
                disabled={saving}
                onClick={() => (onCancel ? onCancel() : void onSkip())}
              >
                {onCancel ? translate(lang, "common.cancel") : translate(lang, "ob.skip")}
              </button>
            </footer>
          </>
        ) : (
          <div class="ob-tune-wrap ob-enter-0">
            <header class="ob-tune-head">
              <span class="ob-kicker">{translate(lang, "ob.kicker")}</span>
              <h1 class="ob-title ob-title--sm">{translate(lang, "ob.previewTitle")}</h1>
              <p class="ob-sub">
                {translate(lang, "ob.previewSub")}
              </p>
            </header>

            <div class="ob-setup-preview ob-setup-preview--solo">
              <div class="ob-schematic ob-schematic--lg">
                <HybridPreviewSvg
                  tune={tune}
                  dotRef={tuneDotRef}
                  interactive
                  liveZone={liveZone}
                  liveActive={liveActive}
                  lang={lang}
                />
              </div>
              {liveActive ? (
                <p class="ob-live-hint">
                  {translate(lang, "ob.liveContact", { zone: formatLiveZoneLabel(liveZone, lang) })}
                </p>
              ) : null}
            </div>

            <footer class="ob-tune-foot">
              <button
                type="button"
                class="ob-skip-btn"
                disabled={saving}
                onClick={() => (enteredFromChoose ? setStep("choose") : onCancel ? onCancel() : setStep("choose"))}
              >
                {!enteredFromChoose && onCancel ? translate(lang, "common.cancel") : translate(lang, "ob.back")}
              </button>
              <button
                type="button"
                class="btn btn--primary"
                disabled={saving}
                onClick={() => void finishHybrid()}
              >
                {translate(lang, "ob.apply")}
              </button>
            </footer>
          </div>
        )}
      </div>
    </div>
  );
}

export function buildHybridPatch(tune: HybridTuneState, surfaceMode: SurfaceMode): SettingsPatchPayload {
  return {
    yuzey_modu: surfaceMode,
    yuzey_kurulum_tamam: true,
    hibrit_duyuru_kapatildi: true,
    hibrit_el: tune.handedness,
    hibrit_alt_tik: tune.bottomPhysicalClick,
    hibrit_birincil_ses: tune.primaryRailVolume,
    hibrit_ikincil_kenar: tune.secondaryRailOptIn,
    hibrit_cizim_tetigi: tune.drawTrigger,
    hibrit_bolge_modlari: {
      K1: "Aktif",
      K2: "Aktif",
      UstOrta: "Aktif",
      SolKenar: "Aktif",
      SagKenar: "Aktif",
      K3: "FareAlani",
      K4: "FareAlani",
      AltOrta: "FareAlani"
    }
  };
}
