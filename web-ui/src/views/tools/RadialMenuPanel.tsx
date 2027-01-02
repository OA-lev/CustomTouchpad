import { useEffect, useMemo, useState } from "preact/hooks";
import { bridgeCall, isWebViewBridgeAvailable } from "../../bridge/client";
import type {
  AppBootstrapState,
  MacroGroupDto,
  PendingQuickBind,
  ProfileMacroDto,
  RadialTriggerOption,
  SettingsPatchPayload,
  TouchpadMapSnapshot
} from "../../bridge/types";
import { GroupedMacroSelect } from "../../components/GroupedMacroSelect";
import { translate, useI18n } from "../../i18n";

interface RadialMenuPanelProps {
  state: AppBootstrapState;
  onPatchSettings: (patch: SettingsPatchPayload) => Promise<void>;
  onStartQuickMacro?: (bind: PendingQuickBind) => void;
}

const STANDALONE_KEYS: Record<string, string> = {
  Backquote: "Oem3",
  CapsLock: "CapsLock",
  Insert: "Insert",
  ArrowUp: "Up",
  ArrowDown: "Down",
  ArrowLeft: "Left",
  ArrowRight: "Right",
  NumpadAdd: "NumPadAdd",
  NumpadSubtract: "NumPadSub",
  NumpadMultiply: "NumPadMul",
  NumpadDivide: "NumPadDiv",
  NumpadDecimal: "NumPadDec"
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

const CX = 210;
const CY = 210;
const R_OUT = 186;
const R_IN = 66;
const R_RIM = 183;
const R_LABEL = 128;
const R_HUB = 58;
const WEDGE_GAP_DEG = 1.4;

function polar(cx: number, cy: number, r: number, deg: number): [number, number] {
  const rad = (deg * Math.PI) / 180;
  return [cx + r * Math.cos(rad), cy + r * Math.sin(rad)];
}

function wedgePath(cx: number, cy: number, rIn: number, rOut: number, startDeg: number, endDeg: number): string {
  const [x1, y1] = polar(cx, cy, rOut, startDeg);
  const [x2, y2] = polar(cx, cy, rOut, endDeg);
  const [x3, y3] = polar(cx, cy, rIn, endDeg);
  const [x4, y4] = polar(cx, cy, rIn, startDeg);
  return [
    `M ${x1.toFixed(2)} ${y1.toFixed(2)}`,
    `A ${rOut} ${rOut} 0 0 1 ${x2.toFixed(2)} ${y2.toFixed(2)}`,
    `L ${x3.toFixed(2)} ${y3.toFixed(2)}`,
    `A ${rIn} ${rIn} 0 0 0 ${x4.toFixed(2)} ${y4.toFixed(2)}`,
    "Z"
  ].join(" ");
}

function arcPath(cx: number, cy: number, r: number, startDeg: number, endDeg: number): string {
  const [x1, y1] = polar(cx, cy, r, startDeg);
  const [x2, y2] = polar(cx, cy, r, endDeg);
  return `M ${x1.toFixed(2)} ${y1.toFixed(2)} A ${r} ${r} 0 0 1 ${x2.toFixed(2)} ${y2.toFixed(2)}`;
}

function shortMacroLabel(text: string, maxLen = 13): string {
  const trimmed = text.trim();
  if (trimmed.length <= maxLen) return trimmed;
  return `${trimmed.slice(0, maxLen - 1).trimEnd()}…`;
}

function mapKeyboardEventToCanonical(
  e: KeyboardEvent,
  lang: "en" | "tr"
): { ok: true; canonical: string } | { ok: false; error: string } {
  const code = e.code || "";
  let keyCanonical: string | null = null;
  let standaloneAllowed = false;

  if (/^Key([A-Z])$/.test(code)) {
    keyCanonical = code.slice(3);
    standaloneAllowed = false;
  } else if (/^Digit([0-9])$/.test(code)) {
    keyCanonical = code.slice(5);
    standaloneAllowed = false;
  } else if (/^Numpad([0-9])$/.test(code)) {
    keyCanonical = `NumPad${code.slice(6)}`;
    standaloneAllowed = true;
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

export function RadialMenuPanel({ state, onPatchSettings, onStartQuickMacro }: RadialMenuPanelProps) {
  const { lang, t, te } = useI18n();
  const radialTrigger: RadialTriggerOption = state.settings.halka_menu_tetik ?? "Kapali";

  const radialSlots: (string | null)[] = Array.from({ length: 8 }, (_, i) =>
    state.settings.halka_menu_slotlar?.[i] ?? null
  );
  const pinnedCount = radialSlots.filter((s) => Boolean(s)).length;
  const hasPinned = pinnedCount > 0;
  const macroOpts = state.radialMacroOptions ?? [];

  const [mapSnapshot, setMapSnapshot] = useState<TouchpadMapSnapshot | null>(null);

  useEffect(() => {
    let active = true;
    void bridgeCall<TouchpadMapSnapshot>("map.getSnapshot")
      .then((snap) => {
        if (active) setMapSnapshot(snap);
      })
      .catch(() => {});
    return () => {
      active = false;
    };
  }, [macroOpts.length]);

  const macroById = useMemo(() => {
    const map = new Map<string, string>();
    for (const m of macroOpts) map.set(m.id, m.name);
    for (const m of mapSnapshot?.macros ?? []) {
      const key = m.storeId || m.id;
      if (!map.has(key)) map.set(key, m.name);
    }
    return map;
  }, [macroOpts, mapSnapshot]);

  const allowedStoreIds = useMemo(
    () => new Set(macroOpts.map((m) => m.id)),
    [macroOpts]
  );

  const groupedMacros: ProfileMacroDto[] = useMemo(() => {
    if (mapSnapshot?.macros?.length) {
      return mapSnapshot.macros
        .filter((m) => m.available && !m.legacy && (allowedStoreIds.size === 0 || (m.storeId && allowedStoreIds.has(m.storeId))))
        .map((m) => ({
          ...m,
          id: m.storeId || m.id
        }));
    }
    return macroOpts.map((m) => ({
      id: m.id,
      storeId: m.id,
      name: m.name,
      kind: "System",
      kindLabel: "",
      available: true,
      legacy: false
    }));
  }, [mapSnapshot, macroOpts, allowedStoreIds]);

  const macroGroups: MacroGroupDto[] = mapSnapshot?.macroGroups ?? [];

  const [selection, setSelection] = useState<"center" | number>(() =>
    radialTrigger === "Kapali" ? "center" : 0
  );
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ kind: "info" | "error"; text: string } | null>(null);
  const [triggerDraft, setTriggerDraft] = useState<string | null>(null);
  const [recordingKey, setRecordingKey] = useState(false);
  const [recordError, setRecordError] = useState<string | null>(null);

  const effectiveInput = triggerDraft ?? (radialTrigger === "Kapali" ? "" : radialTrigger);

  const shortTriggerLabels: Record<string, string> = {
    Kapali: t("common.off"),
    XButton2: t("settings.radial.short.x2"),
    XButton1: t("settings.radial.short.x1"),
    "Alt+Oem3": "Alt + `",
    Oem3: t("settings.radial.short.oem3"),
    CapsLock: "CapsLock"
  };

  const activeTriggerLabel = shortTriggerLabels[radialTrigger] ?? radialTrigger;

  useEffect(() => {
    if (selection !== "center") {
      setRecordingKey(false);
      setRecordError(null);
    }
  }, [selection]);

  async function patchSetting(patch: SettingsPatchPayload) {
    setBusy(true);
    setBanner(null);
    try {
      await onPatchSettings(patch);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not update setting."
      });
    } finally {
      setBusy(false);
    }
  }

  useEffect(() => {
    if (!recordingKey) return;

    const commitCaptured = (canonical: string) => {
      setRecordError(null);
      setRecordingKey(false);
      setTriggerDraft(canonical);
      void patchSetting({ halka_menu_tetik: canonical });
    };

    const onKeyDown = (e: KeyboardEvent) => {
      e.preventDefault();
      e.stopPropagation();

      if (e.key === "Escape" && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey) {
        setRecordingKey(false);
        setRecordError(null);
        return;
      }

      if (IGNORED_MODIFIER_KEYS.has(e.key)) return;

      const parsed = mapKeyboardEventToCanonical(e, lang);
      if (!parsed.ok) {
        setRecordError(parsed.error);
        return;
      }

      commitCaptured(parsed.canonical);
    };

    const onMouseCapture = (e: MouseEvent) => {
      if (e.button === 3 || e.button === 4) {
        e.preventDefault();
        e.stopPropagation();
        if (e.type === "mousedown") {
          commitCaptured(e.button === 3 ? "XButton1" : "XButton2");
        }
      }
    };

    window.addEventListener("keydown", onKeyDown, { capture: true });
    window.addEventListener("mousedown", onMouseCapture, { capture: true });
    window.addEventListener("mouseup", onMouseCapture, { capture: true });
    window.addEventListener("auxclick", onMouseCapture, { capture: true });
    return () => {
      window.removeEventListener("keydown", onKeyDown, { capture: true });
      window.removeEventListener("mousedown", onMouseCapture, { capture: true });
      window.removeEventListener("mouseup", onMouseCapture, { capture: true });
      window.removeEventListener("auxclick", onMouseCapture, { capture: true });
    };
  }, [recordingKey, lang]);

  function handleSlotAssign(slotIdx: number, macroId: string | null) {
    const next = [...radialSlots];
    next[slotIdx] = macroId;
    void patchSetting({ halka_menu_slotlar: next });
  }

  function handleApplyDraft() {
    const raw = effectiveInput.trim();
    if (!raw) {
      setBanner({ kind: "error", text: t("settings.radial.invalidShortcut") });
      return;
    }
    setRecordError(null);
    setRecordingKey(false);
    setTriggerDraft(null);
    void patchSetting({ halka_menu_tetik: raw });
  }

  const selectedSlotIdx = typeof selection === "number" ? selection : null;
  const selectedSlotValue = selectedSlotIdx !== null ? radialSlots[selectedSlotIdx] : null;
  const selectedDirLabel =
    selectedSlotIdx !== null ? t(`settings.radial.dir.${selectedSlotIdx}` as Parameters<typeof t>[0]) : "";
  const hintPre = t("settings.radial.customHintPre");

  return (
    <div class="radial-studio-panel">
      <div class="tools-header radial-toolbar">
        <p class="panel-subtitle radial-toolbar-copy">{t("tools.radial.subtitle")}</p>
        <div class="settings-btn-group">
          {hasPinned && (
            <button
              type="button"
              class="btn btn--ghost btn--compact"
              disabled={busy}
              onClick={() => void patchSetting({ halka_menu_slotlar: null })}
            >
              {t("settings.radial.reset")}
            </button>
          )}
          <button
            type="button"
            class="btn btn--primary btn--compact"
            disabled={busy}
            onClick={() => {
              if (!isWebViewBridgeAvailable()) {
                setBanner({ kind: "info", text: t("settings.radial.previewDesktopOnly") });
                return;
              }
              void bridgeCall("settings.previewRadialMenu");
            }}
          >
            {t("settings.radial.preview")}
          </button>
        </div>
      </div>

      {banner ? (
        <div class={`alert-banner alert-banner--${banner.kind}`} role="status">
          <span>{te(banner.text)}</span>
          <button type="button" class="btn btn--ghost" onClick={() => setBanner(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      <div class="radial-studio-grid">
        <section class="surface-panel radial-stage-panel" aria-label={t("settings.radial.compassTitle")}>
          <svg
            viewBox="0 0 420 420"
            class={`radial-compass-svg${radialTrigger === "Kapali" ? " is-off" : ""}`}
            role="group"
            aria-label={t("settings.radial.compassTitle")}
          >
            <circle cx={CX} cy={CY} r={R_OUT + 9} class="radial-outer-bezel" />
            <circle cx={CX} cy={CY} r={R_OUT + 3} class="radial-outer-hairline" />

            {[0, 1, 2, 3, 4, 5, 6, 7].map((idx) => {
              const midDeg = -90 + idx * 45;
              const startDeg = midDeg - 22.5 + WEDGE_GAP_DEG / 2;
              const endDeg = midDeg + 22.5 - WEDGE_GAP_DEG / 2;
              const slotId = radialSlots[idx];
              const isPinned = Boolean(slotId);
              const isSelected = selection === idx;
              const dirLabel = t(`settings.radial.dir.${idx}` as Parameters<typeof t>[0]);
              const macroName = slotId ? macroById.get(slotId) ?? slotId : "";
              const [lx, ly] = polar(CX, CY, R_LABEL, midDeg);

              return (
                <g
                  key={idx}
                  role="button"
                  tabIndex={0}
                  aria-pressed={isSelected}
                  aria-label={t("settings.radial.dirAria", { dir: dirLabel })}
                  class={[
                    "radial-wedge",
                    isPinned ? "is-pinned" : "is-auto",
                    isSelected ? "is-selected" : ""
                  ]
                    .filter(Boolean)
                    .join(" ")}
                  onClick={() => setSelection(idx)}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" || e.key === " ") {
                      e.preventDefault();
                      setSelection(idx);
                    } else if (e.key === "ArrowRight") {
                      e.preventDefault();
                      setSelection((idx + 1) % 8);
                    } else if (e.key === "ArrowLeft") {
                      e.preventDefault();
                      setSelection((idx + 7) % 8);
                    }
                  }}
                >
                  <path
                    d={wedgePath(CX, CY, R_IN, R_OUT, startDeg, endDeg)}
                    class="radial-wedge-body"
                  />
                  {(isPinned || isSelected) && (
                    <path
                      d={arcPath(CX, CY, R_RIM, startDeg + 1.5, endDeg - 1.5)}
                      class="radial-wedge-arc"
                    />
                  )}
                  {macroName ? (
                    <text x={lx} y={ly + 4} class="radial-wedge-macro" text-anchor="middle">
                      {shortMacroLabel(macroName, 14)}
                    </text>
                  ) : null}
                </g>
              );
            })}

            <g
              role="button"
              tabIndex={0}
              aria-pressed={selection === "center"}
              aria-label={t("tools.radial.centerAria", { trigger: activeTriggerLabel })}
              class={[
                "radial-center-hub",
                selection === "center" ? "is-selected" : "",
                radialTrigger === "Kapali" ? "is-off" : ""
              ]
                .filter(Boolean)
                .join(" ")}
              onClick={() => setSelection("center")}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") {
                  e.preventDefault();
                  setSelection("center");
                }
              }}
            >
              <circle cx={CX} cy={CY} r={R_HUB + 4} class="radial-hub-halo" />
              <circle cx={CX} cy={CY} r={R_HUB} class="radial-hub-seal" />
              <circle cx={CX} cy={CY} r={R_HUB - 5} class="radial-hub-rim" />
              <text x={CX} y={CY + 5} class="radial-hub-trigger" text-anchor="middle">
                {shortMacroLabel(activeTriggerLabel, 11)}
              </text>
            </g>
          </svg>
        </section>

        <aside class="surface-panel radial-inspector-panel">
          {selection === "center" ? (
            <div class="radial-inspector-body">
              <div class="radial-inspector-head">
                <h3 class="section-title">{t("settings.radial.triggerKey")}</h3>
                {radialTrigger !== "Kapali" && (
                  <button
                    type="button"
                    class="btn btn--ghost btn--compact"
                    disabled={busy}
                    onClick={() => {
                      setRecordError(null);
                      setRecordingKey(false);
                      setTriggerDraft(null);
                      void patchSetting({ halka_menu_tetik: "Kapali" });
                    }}
                  >
                    {t("tools.radial.turnOff")}
                  </button>
                )}
              </div>
              <p class="radial-inspector-desc">{t("settings.radial.triggerHelp")}</p>

              <div class="radial-custom-row">
                <div class="radial-custom-controls">
                  <input
                    type="text"
                    class="field-control radial-custom-input"
                    aria-label={t("settings.radial.customAria")}
                    placeholder={t("settings.radial.customPlaceholder")}
                    value={effectiveInput}
                    disabled={busy}
                    onInput={(e) => setTriggerDraft((e.currentTarget as HTMLInputElement).value)}
                    onKeyDown={(e) => {
                      if (e.key === "Enter" && !recordingKey) {
                        handleApplyDraft();
                      }
                    }}
                  />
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
                  <button
                    type="button"
                    class="btn btn--primary btn--compact"
                    disabled={busy}
                    onClick={handleApplyDraft}
                  >
                    {t("inspector.apply")}
                  </button>
                </div>
                {recordError && (
                  <p class="radial-custom-error" role="alert">
                    {recordError}
                  </p>
                )}
                <p class="radial-custom-hint">
                  {hintPre ? `${hintPre} ` : ""}
                  <strong>{t("settings.radial.recordKey")}</strong>{" "}
                  {t("settings.radial.customHintPost")}
                </p>
              </div>
            </div>
          ) : (
            <div class="radial-inspector-body">
              <div class="radial-inspector-head">
                <h3 class="section-title">{selectedDirLabel}</h3>
                <div class="settings-btn-group">
                  {selectedSlotIdx !== null && selectedSlotValue !== null && (
                    <button
                      type="button"
                      class="btn btn--ghost btn--compact"
                      disabled={busy}
                      onClick={() => handleSlotAssign(selectedSlotIdx, null)}
                    >
                      {t("tools.radial.clearSlot")}
                    </button>
                  )}
                  <button
                    type="button"
                    class="btn btn--ghost btn--compact"
                    onClick={() => setSelection("center")}
                  >
                    {t("tools.radial.editTrigger")}
                  </button>
                </div>
              </div>

              <GroupedMacroSelect
                inline
                macros={groupedMacros}
                groups={macroGroups}
                value={selectedSlotValue ?? ""}
                onChange={(storeId) => {
                  if (selectedSlotIdx !== null) handleSlotAssign(selectedSlotIdx, storeId);
                }}
                onQuickMacro={
                  onStartQuickMacro && selectedSlotIdx !== null
                    ? () =>
                        onStartQuickMacro({
                          radialSlot: selectedSlotIdx,
                          triggerLabel: `${t("settings.radial.title")} · ${selectedDirLabel}`
                        })
                    : undefined
                }
              />
            </div>
          )}
        </aside>
      </div>
    </div>
  );
}
