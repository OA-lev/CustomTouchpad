import { useEffect, useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable } from "../../bridge/client";
import type {
  AppBootstrapState,
  RadialTriggerOption,
  SettingsPatchPayload
} from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { translate, useI18n } from "../../i18n";
import { SettingSwitchRow } from "./SettingSwitchRow";

interface RadialMenuSettingsSectionProps {
  state: AppBootstrapState;
  busy: boolean;
  radialCustomMode: boolean;
  setRadialCustomMode: (v: boolean) => void;
  radialCustomInput: string | null;
  setRadialCustomInput: (v: string | null) => void;
  onSetBanner: (b: { kind: "info" | "error"; text: string } | null) => void;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
}

const RADIAL_PRESETS = ["Kapali", "XButton2", "XButton1", "Alt+Oem3", "Oem3", "CapsLock"] as const;

const TRIGGER_LABELS: Record<string, string> = {
  Kapali: "Off",
  XButton2: "Side Btn 2",
  XButton1: "Side Btn 1",
  "Alt+Oem3": "Alt + \"",
  Oem3: "` / ~ Key",
  CapsLock: "CapsLock"
};

const SLOT_META_BY_IDX: Record<number, { idx: number; label: string; kind: "Sabit" | "Uygulama" }> = {
  0: { idx: 0, label: "North", kind: "Sabit" },
  1: { idx: 1, label: "NE", kind: "Uygulama" },
  2: { idx: 2, label: "East", kind: "Sabit" },
  3: { idx: 3, label: "SE", kind: "Uygulama" },
  4: { idx: 4, label: "South", kind: "Sabit" },
  5: { idx: 5, label: "SW", kind: "Uygulama" },
  6: { idx: 6, label: "West", kind: "Sabit" },
  7: { idx: 7, label: "NW", kind: "Uygulama" }
};

const COMPASS_ORDER: (number | "center")[] = [7, 0, 1, 6, "center", 2, 5, 4, 3];

const STANDALONE_KEYS: Record<string, string> = {
  Backquote: "Oem3",
  CapsLock: "CapsLock",
  Insert: "Insert"
};

const MOD_REQUIRED_KEYS: Record<string, string> = {
  Space: "Space",
  Tab: "Tab",
  Delete: "Delete",
  Home: "Home",
  End: "End",
  PageUp: "PageUp",
  PageDown: "PageDown"
};

const IGNORED_MODIFIER_KEYS = new Set(["Control", "Alt", "Shift", "Meta", "AltGraph"]);

function mapKeyboardEventToCanonical(e: KeyboardEvent, lang: "en" | "tr"): { ok: true; canonical: string } | { ok: false; error: string } {
  const code = e.code || "";
  let keyCanonical: string | null = null;
  let standaloneAllowed = false;

  if (/^Key([A-Z])$/.test(code)) {
    keyCanonical = code.slice(3);
    standaloneAllowed = false;
  } else if (/^Digit([0-9])$/.test(code)) {
    keyCanonical = code.slice(5);
    standaloneAllowed = false;
  } else if (/^F([1-9]|1[0-2])$/.test(code)) {
    keyCanonical = code;
    standaloneAllowed = true;
  } else if (code in STANDALONE_KEYS) {
    keyCanonical = STANDALONE_KEYS[code];
    standaloneAllowed = true;
  } else if (code in MOD_REQUIRED_KEYS) {
    keyCanonical = MOD_REQUIRED_KEYS[code];
    standaloneAllowed = false;
  } else {
    return {
      ok: false,
      error: translate(lang, "settings.radial.unsupportedKey")
    };
  }

  const mods: string[] = [];
  if (e.ctrlKey) mods.push("Ctrl");
  if (e.altKey) mods.push("Alt");
  if (e.shiftKey) mods.push("Shift");

  if (!standaloneAllowed && mods.length === 0) {
    return {
      ok: false,
      error: translate(lang, "settings.radial.needsMod", { key: keyCanonical })
    };
  }

  mods.push(keyCanonical);
  return { ok: true, canonical: mods.join("+") };
}

export function RadialMenuSettingsSection({
  state,
  busy,
  radialCustomMode,
  setRadialCustomMode,
  radialCustomInput,
  setRadialCustomInput,
  onSetBanner,
  onPatchSetting
}: RadialMenuSettingsSectionProps) {
  const { lang, t } = useI18n();
  const radialTrigger: RadialTriggerOption = state.settings.halka_menu_tetik ?? "Kapali";
  const isCustomSaved = !RADIAL_PRESETS.includes(radialTrigger as typeof RADIAL_PRESETS[number]);
  const showCustomInput = radialCustomMode || isCustomSaved;
  const effectiveCustomInput = radialCustomInput ?? (isCustomSaved ? radialTrigger : "");
  const selectValue = showCustomInput ? "__custom__" : radialTrigger;
  const isXButton = radialTrigger === "XButton1" || radialTrigger === "XButton2";
  const radialSlots: (string | null)[] = Array.from({ length: 8 }, (_, i) =>
    state.settings.halka_menu_slotlar?.[i] ?? null
  );
  const pinnedCount = radialSlots.filter((s) => Boolean(s)).length;
  const hasPinned = pinnedCount > 0;
  const macroOpts = state.radialMacroOptions ?? [];
  const triggerLabels: Record<string, string> = {
    Kapali: t("common.off"),
    XButton2: t("settings.radial.short.x2"),
    XButton1: t("settings.radial.short.x1"),
    "Alt+Oem3": "Alt + \"",
    Oem3: t("settings.radial.short.oem3"),
    CapsLock: "CapsLock"
  };
  const activeTriggerLabel = triggerLabels[radialTrigger] ?? TRIGGER_LABELS[radialTrigger] ?? radialTrigger;
  const [recordingKey, setRecordingKey] = useState(false);
  const [recordError, setRecordError] = useState<string | null>(null);

  useEffect(() => {
    if (!showCustomInput) {
      setRecordingKey(false);
      setRecordError(null);
    }
  }, [showCustomInput]);

  useEffect(() => {
    if (!recordingKey) return;
    const onKeyDown = (e: KeyboardEvent) => {
      e.preventDefault();
      e.stopPropagation();

      if (e.key === "Escape" && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey) {
        setRecordingKey(false);
        setRecordError(null);
        return;
      }

      if (IGNORED_MODIFIER_KEYS.has(e.key)) {
        return;
      }

      const parsed = mapKeyboardEventToCanonical(e, lang);
      if (!parsed.ok) {
        setRecordError(parsed.error);
        return;
      }

      setRecordError(null);
      setRecordingKey(false);
      setRadialCustomInput(parsed.canonical);
      void onPatchSetting({ halka_menu_tetik: parsed.canonical });
    };

    window.addEventListener("keydown", onKeyDown, { capture: true });
    return () => {
      window.removeEventListener("keydown", onKeyDown, { capture: true });
    };
  }, [recordingKey, lang, onPatchSetting, setRadialCustomInput]);

  return (
    <section class="surface-panel settings-group" aria-label={t("settings.radial.title")}>
      <div class="settings-group-head radial-head-row">
        <h2 class="section-title">{t("settings.radial.title")}</h2>
        <div class="settings-btn-group">
          {hasPinned && (
            <button
              type="button"
              class="btn btn--ghost btn--compact"
              disabled={busy}
              onClick={() => void onPatchSetting({ halka_menu_slotlar: null })}
            >
              {t("settings.radial.reset")}
            </button>
          )}
          <button
            type="button"
            class="btn btn--compact"
            disabled={busy}
            onClick={() => {
              if (!isWebViewBridgeAvailable()) {
                onSetBanner({ kind: "info", text: t("settings.radial.previewDesktopOnly") });
                return;
              }
              void bridgeCall("settings.previewRadialMenu");
            }}
          >
            {t("settings.radial.preview")}
          </button>
        </div>
      </div>

      <div class="settings-list">
        <div class="settings-row-control">
          <div class="toggle-copy">
            <div class="toggle-label-row">
              <span class="toggle-label">{t("settings.radial.triggerKey")}</span>
              <HelpTip
                title={t("settings.radial.triggerHelpTitle")}
                body={t("settings.radial.triggerHelp")}
                align="right"
              />
            </div>
          </div>
          <select
            class="field-control settings-select"
            aria-label={t("settings.radial.triggerKey")}
            value={selectValue}
            disabled={busy}
            onChange={(e) => {
              const v = (e.currentTarget as HTMLSelectElement).value;
              if (v === "__custom__") {
                setRadialCustomMode(true);
                setRadialCustomInput(isCustomSaved ? radialTrigger : "");
                return;
              }
              setRadialCustomMode(false);
              setRadialCustomInput(null);
              void onPatchSetting({
                halka_menu_tetik: v as RadialTriggerOption
              });
            }}
          >
            <option value="Kapali">{t("settings.radial.opt.off")}</option>
            <option value="XButton2">{t("settings.radial.opt.x2")}</option>
            <option value="XButton1">{t("settings.radial.opt.x1")}</option>
            <option value="Alt+Oem3">{t("settings.radial.opt.altOem3")}</option>
            <option value="Oem3">{t("settings.radial.opt.oem3")}</option>
            <option value="CapsLock">{t("settings.radial.opt.caps")}</option>
            <option value="__custom__">{t("settings.radial.opt.custom")}</option>
          </select>
        </div>

        {showCustomInput && (
          <div class="radial-custom-row">
            <div class="radial-custom-controls">
              <input
                type="text"
                class="field-control radial-custom-input"
                aria-label={t("settings.radial.customAria")}
                placeholder={t("settings.radial.customPlaceholder")}
                value={effectiveCustomInput}
                disabled={busy}
                onInput={(e) => setRadialCustomInput((e.currentTarget as HTMLInputElement).value)}
                onKeyDown={(e) => {
                  if (e.key === "Enter") {
                    const raw = effectiveCustomInput.trim();
                    if (raw) void onPatchSetting({ halka_menu_tetik: raw });
                  }
                }}
              />
              <button
                type="button"
                class="btn btn--compact"
                disabled={busy}
                onClick={() => {
                  const raw = effectiveCustomInput.trim();
                  if (!raw) {
                    onSetBanner({ kind: "error", text: t("settings.radial.invalidShortcut") });
                    return;
                  }
                  setRecordError(null);
                  void onPatchSetting({ halka_menu_tetik: raw });
                }}
              >
                {t("inspector.apply")}
              </button>
              <button
                type="button"
                class={`btn btn--compact radial-record-btn${recordingKey ? " is-recording" : ""}`}
                aria-pressed={recordingKey}
                disabled={busy}
                onClick={() => {
                  setRecordError(null);
                  setRecordingKey((prev) => !prev);
                }}
              >
                {recordingKey ? t("settings.radial.recordingKey") : t("settings.radial.recordKey")}
              </button>
            </div>
            {recordError && (
              <p class="radial-custom-error" role="alert">
                {recordError}
              </p>
            )}
            <p class="radial-custom-hint">
              {t("settings.radial.customHintPre")}<strong>{t("settings.radial.recordKey")}</strong>{t("settings.radial.customHintPost")}
            </p>
          </div>
        )}

        {isXButton && (
          <SettingSwitchRow
            label={t("settings.radial.preserveClick")}
            checked={Boolean(state.settings.halka_menu_geri_ileri_koru)}
            disabled={busy}
            helpTitle={t("settings.radial.preserveClick")}
            onText={t("settings.radial.preserveClickOn")}
            offText={t("settings.radial.preserveClickOff")}
            onToggle={(v) => void onPatchSetting({ halka_menu_geri_ileri_koru: v })}
          />
        )}

        <div class={`radial-slots-wrap ${radialTrigger === "Kapali" ? "is-calm" : ""}`}>
          <div class="toggle-label-row">
            <span class="toggle-label">{t("settings.radial.compassSlots")}</span>
            <HelpTip
              title={t("settings.radial.compassTitle")}
              body={t("settings.radial.compassHelp")}
              align="right"
            />
            {radialTrigger === "Kapali" && (
              <span class="settings-row-badge settings-row-badge--outline">{t("settings.radial.pickFirst")}</span>
            )}
          </div>
          <div class="radial-compass-grid">
            {COMPASS_ORDER.map((cell) => {
              if (cell === "center") {
                return (
                  <div key="center" class="radial-compass-center" aria-hidden="true">
                    <span class="radial-compass-center-trigger">{activeTriggerLabel}</span>
                    <span class="radial-compass-center-meta num">
                      {t("settings.radial.pinnedCount", { count: pinnedCount })}
                    </span>
                  </div>
                );
              }
              const { idx, kind } = SLOT_META_BY_IDX[cell];
              const dirLabel = t(`settings.radial.dir.${idx}` as Parameters<typeof t>[0]);
              const isPinned = Boolean(radialSlots[idx]);
              const isContext = kind === "Uygulama";
              return (
                <div
                  key={idx}
                  class={`radial-slot-item ${isPinned ? "is-pinned" : "is-auto"} ${isContext ? "is-context" : "is-cardinal"}`}
                >
                  <div class="radial-slot-head">
                    <span class="radial-slot-label">{dirLabel}</span>
                  </div>
                  <select
                    class="field-control radial-slot-select"
                    aria-label={t("settings.radial.dirAria", { dir: dirLabel })}
                    value={radialSlots[idx] ?? ""}
                    disabled={busy}
                    onChange={(e) => {
                      const val = (e.currentTarget as HTMLSelectElement).value || null;
                      const next = [...radialSlots];
                      next[idx] = val;
                      void onPatchSetting({ halka_menu_slotlar: next });
                    }}
                  >
                    <option value="">{t("settings.radial.auto")}</option>
                    {macroOpts.map((m) => (
                      <option key={m.id} value={m.id}>
                        {m.name}
                      </option>
                    ))}
                  </select>
                </div>
              );
            })}
          </div>
        </div>
      </div>
    </section>
  );
}
