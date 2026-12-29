import { useEffect, useRef, useState } from "preact/hooks";
import { bridgeCall, onBridgeEvent } from "../../bridge/client";
import type { AppBootstrapState, ClipboardListSnapshot, ClipboardSlotDto, SettingsPatchPayload } from "../../bridge/types";
import { RefreshIcon } from "../../components/Icons";
import { useI18n } from "../../i18n";

interface ClipboardSlotsPanelProps {
  state?: AppBootstrapState;
  activeGuideTarget?: string | null;
  onGuideTargetDone?: (targetId: string, celebrate?: boolean) => void;
  onPatchSettings?: (patch: SettingsPatchPayload) => Promise<void>;
  onSnapshotChanged?: () => void;
}

function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return "0 B";
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function ClipboardSlotsPanel({
  state,
  activeGuideTarget = null,
  onGuideTargetDone,
  onPatchSettings,
  onSnapshotChanged
}: ClipboardSlotsPanelProps) {
  const { t, te } = useI18n();
  const activeGuideTargetRef = useRef<string | null>(activeGuideTarget);
  activeGuideTargetRef.current = activeGuideTarget;
  const onGuideTargetDoneRef = useRef(onGuideTargetDone);
  onGuideTargetDoneRef.current = onGuideTargetDone;
  const [slots, setSlots] = useState<ClipboardSlotDto[]>([]);
  const [selectedSlot, setSelectedSlot] = useState<number>(1);
  const [draftText, setDraftText] = useState<string>("");
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [practiceOpened, setPracticeOpened] = useState(false);
  const [banner, setBanner] = useState<{ kind: "info" | "error" | "success"; text: string } | null>(null);
  const [bannerFading, setBannerFading] = useState(false);

  useEffect(() => {
    setBannerFading(false);
    if (!banner || banner.kind === "error") return;
    const fadeTimer = window.setTimeout(() => setBannerFading(true), 3400);
    const clearTimer = window.setTimeout(() => {
      setBanner(null);
      setBannerFading(false);
    }, 3800);
    return () => {
      window.clearTimeout(fadeTimer);
      window.clearTimeout(clearTimer);
    };
  }, [banner]);

  async function loadClipboard(pickFirstFilled = false) {
    setLoading(true);
    try {
      const res = await bridgeCall<ClipboardListSnapshot>("clipboard.list");
      const list = res.slots ?? [];
      setSlots(list);
      if (pickFirstFilled && list.length > 0) {
        const firstFilled = list.find((s) => s.filled);
        setSelectedSlot(firstFilled ? firstFilled.slot : list[0].slot);
      }
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not load clipboard slots."
      });
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadClipboard(true);
    const unsub = onBridgeEvent("clipboard.practiceCompleted", () => {
      if (activeGuideTargetRef.current === "clipboard.practice") {
        onGuideTargetDoneRef.current?.("clipboard.practice", true);
      }
    });
    return () => unsub();
  }, []);

  async function handleOpenPracticeWindows() {
    try {
      await bridgeCall("clipboard.openPracticeWindows");
      setPracticeOpened(true);
      setBanner({
        kind: "info",
        text: t("tools.clip.practiceOpened")
      });
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not open practice windows."
      });
    }
  }

  const activeSlot = slots.find((s) => s.slot === selectedSlot) ?? slots[0] ?? null;
  const savedText = activeSlot?.fullText ?? activeSlot?.textPreview ?? "";
  const isDirty = Boolean(activeSlot && !activeSlot.imageDataUrl && draftText !== savedText);

  useEffect(() => {
    setDraftText(activeSlot?.fullText ?? activeSlot?.textPreview ?? "");
  }, [activeSlot?.slot, activeSlot?.fullText, activeSlot?.textPreview, activeSlot?.filled]);

  async function handlePasteFromSystem(slot: number) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ ok?: boolean; message: string; slots: ClipboardSlotDto[] }>(
        "clipboard.pasteFromSystem",
        { slot }
      );
      setSlots(res.slots ?? []);
      setBanner({
        kind: res.ok === false ? "error" : "success",
        text: res.message || `Slot ${slot} updated.`
      });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not read system clipboard." });
    } finally {
      setBusy(false);
    }
  }

  async function handleCopyToSystem(slot: number) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ ok?: boolean; message: string; slots: ClipboardSlotDto[] }>(
        "clipboard.copyToSystem",
        { slot }
      );
      setBanner({
        kind: res.ok === false ? "error" : "success",
        text: res.message || `Slot ${slot} copied to clipboard.`
      });
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not copy to system clipboard." });
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveText(slot: number) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ ok?: boolean; message: string; slots: ClipboardSlotDto[] }>(
        "clipboard.setText",
        { slot, text: draftText }
      );
      setSlots(res.slots ?? []);
      setBanner({
        kind: res.ok === false ? "error" : "success",
        text: res.message || `Slot ${slot} saved.`
      });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not save slot." });
    } finally {
      setBusy(false);
    }
  }

  async function handleLoadFromPath(slot: number) {
    setBusy(true);
    setBanner(null);
    try {
      const pick = await bridgeCall<{ cancelled: boolean; path: string }>("dialog.pickPath", { mode: "file" });
      if (pick.cancelled || !pick.path) {
        return;
      }
      const res = await bridgeCall<{ ok?: boolean; message: string; slots: ClipboardSlotDto[] }>(
        "clipboard.setFromPath",
        { slot, path: pick.path }
      );
      setSlots(res.slots ?? []);
      setBanner({
        kind: res.ok === false ? "error" : "success",
        text: res.message || `Slot ${slot} loaded from file.`
      });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not load file." });
    } finally {
      setBusy(false);
    }
  }

  async function handleClearSlot(slot: number) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ message: string; slots: ClipboardSlotDto[] }>("clipboard.clearSlot", { slot });
      setSlots(res.slots ?? []);
      setDraftText("");
      if (res.message) setBanner({ kind: "info", text: res.message });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not clear slot." });
    } finally {
      setBusy(false);
    }
  }

  const slotList: ClipboardSlotDto[] =
    slots.length > 0
      ? slots
      : [1, 2, 3, 4, 5, 6].map((n) => ({
          slot: n,
          filled: false,
          kind: "empty",
          textPreview: "",
          fullText: "",
          imageDataUrl: null,
          bytes: 0
        }));

  return (
    <div class="clip-panel">
      {banner ? (
        <div class={`alert-banner alert-banner--${banner.kind} ${bannerFading ? "is-fading" : ""}`} role="status">
          <span>{te(banner.text)}</span>
          <button type="button" class="btn btn--ghost btn--compact" onClick={() => setBanner(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      <div class="clip-workbench">
        <aside class="surface-panel clip-slot-strip" aria-label={t("tools.clip.slotsAria")}>
          <div class="clip-strip-head">
            <span>{t("tools.clip.slotsHead")}</span>
          </div>

          <div class="clip-strip-list">
            {slotList.map((slot) => {
              const selected = activeSlot?.slot === slot.slot;
              const zoneStatus = slot.zoneStatus ?? "active";
              const isInactive = zoneStatus === "disabled" || zoneStatus === "mouse";
              const statusLabel = zoneStatus === "disabled" ? t("tools.clip.disabled") : zoneStatus === "mouse" ? t("tools.clip.mouseArea") : null;
              return (
                <button
                  key={slot.slot}
                  type="button"
                  class="clip-slot-btn"
                  data-filled={slot.filled ? "true" : "false"}
                  aria-pressed={selected}
                  style={isInactive ? { opacity: 0.6 } : undefined}
                  onClick={() => setSelectedSlot(slot.slot)}
                >
                  <div class="clip-slot-btn-top">
                    <span class="clip-slot-dot" aria-hidden="true" />
                    <strong class="num">{t("tools.clip.slotLabel", { n: slot.slot })}</strong>
                    <span class="clip-slot-size num">
                      {statusLabel ?? (slot.filled ? formatBytes(slot.bytes) : t("tools.clip.empty"))}
                    </span>
                  </div>
                  <div class="clip-slot-btn-sub">
                    {statusLabel
                      ? t("tools.clip.statusOnPad", { status: statusLabel })
                      : slot.filled
                        ? `${slot.kind} · ${slot.textPreview || t("tools.clip.imageFallback")}`
                        : t("tools.clip.empty")}
                  </div>
                </button>
              );
            })}
          </div>
        </aside>

        <section class="surface-panel clip-preview-stage" aria-label={t("tools.clip.editorAria")}>
          {loading && slots.length === 0 ? (
            <div class="macro-lib-empty">{t("common.loading")}</div>
          ) : activeSlot ? (
            <>
              <div class="clip-preview-head">
                <div class="clip-preview-title-group">
                  <h3 class="clip-preview-title num">{t("tools.clip.slotLabel", { n: activeSlot.slot })}</h3>
                  {activeSlot.filled && (
                    <span class="macro-bind-badge">
                      {activeSlot.kind} · {formatBytes(activeSlot.bytes)}
                    </span>
                  )}
                </div>

                <div class="clip-preview-actions">
                  <button
                    type="button"
                    class={`btn btn--compact${activeGuideTarget === "clipboard.practice" && !practiceOpened ? " guide-pulse guide-test-boost" : ""}`}
                    data-guide-active={activeGuideTarget === "clipboard.practice" && !practiceOpened ? "true" : undefined}
                    disabled={busy}
                    onClick={() => void handleOpenPracticeWindows()}
                  >
                    {t("tools.clip.openPractice")}
                  </button>
                  <button
                    type="button"
                    class="btn btn--primary btn--compact"
                    disabled={busy}
                    onClick={() => void handlePasteFromSystem(activeSlot.slot)}
                  >
                    {t("tools.clip.grab")}
                  </button>
                  <button
                    type="button"
                    class="btn btn--compact"
                    disabled={busy}
                    onClick={() => void handleLoadFromPath(activeSlot.slot)}
                  >
                    {t("tools.clip.loadFile")}
                  </button>
                  {activeSlot.filled && (
                    <>
                      <button
                        type="button"
                        class="btn btn--compact"
                        disabled={busy}
                        onClick={() => void handleCopyToSystem(activeSlot.slot)}
                      >
                        {t("tools.clip.copy")}
                      </button>
                      <button
                        type="button"
                        class="btn btn--ghost btn--compact"
                        disabled={busy}
                        onClick={() => void handleClearSlot(activeSlot.slot)}
                      >
                        {t("tools.clip.clear")}
                      </button>
                    </>
                  )}
                  <button
                    type="button"
                    class="btn btn--ghost btn--compact clip-refresh-icon-btn"
                    disabled={busy || loading}
                    onClick={() => void loadClipboard(false)}
                    title={t("map.refresh")}
                    aria-label={t("map.refresh")}
                  >
                    <RefreshIcon size={14} />
                  </button>
                </div>
              </div>

              <div class="clip-preview-body" data-filled={activeSlot.filled ? "true" : "false"}>
                {activeSlot.imageDataUrl ? (
                  <div class="clip-image-wrap">
                    <img
                      class="clip-preview-img"
                      src={activeSlot.imageDataUrl}
                      alt={t("tools.clip.imageAlt", { n: activeSlot.slot })}
                    />
                    <span class="clip-image-hint">
                      {t("tools.clip.imageHint")}
                    </span>
                  </div>
                ) : activeSlot.kind === "file list" || activeSlot.kind === "dosya listesi" ? (
                  <div class="clip-image-wrap">
                    <strong>{t("tools.clip.fileTitle")}</strong>
                    <span class="clip-image-hint">{activeSlot.textPreview || t("tools.clip.fileFallback")}</span>
                    <span class="clip-image-hint">
                      {t("tools.clip.fileHint")}
                    </span>
                  </div>
                ) : (
                  <textarea
                    class="clip-editor-textarea"
                    value={draftText}
                    onInput={(e) => setDraftText((e.target as HTMLTextAreaElement).value)}
                    onKeyDown={(e) => {
                      if (e.ctrlKey && e.key === "Enter" && isDirty && !busy) {
                        e.preventDefault();
                        void handleSaveText(activeSlot.slot);
                      }
                    }}
                    placeholder={t("tools.clip.placeholder")}
                    aria-label={t("tools.clip.contentAria", { n: activeSlot.slot })}
                  />
                )}
              </div>

              {!activeSlot.imageDataUrl && activeSlot.kind !== "file list" && activeSlot.kind !== "dosya listesi" && (
                <div class="clip-editor-foot">
                  <button
                    type="button"
                    class="btn btn--primary btn--compact"
                    disabled={busy || !isDirty}
                    onClick={() => void handleSaveText(activeSlot.slot)}
                  >
                    {t("common.save")}
                  </button>
                </div>
              )}
            </>
          ) : null}
        </section>
      </div>

      {state && onPatchSettings ? (
        <section class="surface-panel" aria-label={t("tools.clip.settingsTitle")} style={{ marginTop: "12px", padding: "14px 16px", display: "flex", flexDirection: "column", gap: "10px" }}>
          <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", flexWrap: "wrap", gap: "8px" }}>
            <h3 class="section-title" style={{ margin: 0 }}>{t("tools.clip.settingsTitle")}</h3>
            <div style={{ display: "flex", gap: "6px" }}>
              <button
                type="button"
                class="btn btn--compact"
                disabled={busy}
                onClick={() => void bridgeCall<{ message?: string }>("clipboard.openHistoryLog").then((r) => setBanner({ kind: "info", text: r?.message || "Opened history folder." })).catch((err) => setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not open history log." }))}
              >
                {t("tools.clip.openHistory")}
              </button>
              <button
                type="button"
                class="btn btn--ghost btn--compact"
                disabled={busy}
                onClick={() => void bridgeCall<{ ok?: boolean; message?: string }>("clipboard.clearHistoryLog").then((r) => setBanner({ kind: r?.ok === false ? "error" : "success", text: r?.message || "History log cleared." })).catch((err) => setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not clear history log." }))}
              >
                {t("tools.clip.clearHistory")}
              </button>
            </div>
          </div>

          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: "10px" }}>
            <label style={{ display: "flex", flexDirection: "column", gap: "4px", fontSize: "12px" }}>
              <span>{t("tools.clip.overlayPos")}</span>
              <select
                value={state.settings.pano_overlay_konum ?? "bottom-right"}
                onChange={(e) => void onPatchSettings({ pano_overlay_konum: (e.target as HTMLSelectElement).value })}
              >
                <option value="bottom-right">{t("tools.clip.pos.bottomRight")}</option>
                <option value="bottom-left">{t("tools.clip.pos.bottomLeft")}</option>
                <option value="top-left">{t("tools.clip.pos.topLeft")}</option>
                <option value="top-right">{t("tools.clip.pos.topRight")}</option>
                <option value="left-strip">{t("tools.clip.pos.leftStrip")}</option>
              </select>
            </label>

            <label style={{ display: "flex", flexDirection: "column", gap: "4px", fontSize: "12px" }}>
              <span>{t("tools.clip.autoClear")}</span>
              <select
                value={state.settings.pano_temizleme_modu ?? "never"}
                onChange={(e) => void onPatchSettings({ pano_temizleme_modu: (e.target as HTMLSelectElement).value })}
              >
                <option value="never">{t("tools.clip.clear.never")}</option>
                <option value="on_mode_close">{t("tools.clip.clear.onClose")}</option>
                <option value="ttl">{t("tools.clip.clear.ttl")}</option>
              </select>
            </label>

            {(state.settings.pano_temizleme_modu ?? "never") === "ttl" ? (
              <label style={{ display: "flex", flexDirection: "column", gap: "4px", fontSize: "12px" }}>
                <span>{t("tools.clip.ttlLabel")}</span>
                <input
                  type="number"
                  min={1}
                  max={1440}
                  value={state.settings.pano_temizleme_dk ?? 30}
                  onChange={(e) => {
                    const v = Number((e.target as HTMLInputElement).value);
                    if (Number.isFinite(v)) void onPatchSettings({ pano_temizleme_dk: Math.max(1, Math.min(1440, Math.round(v))) });
                  }}
                />
              </label>
            ) : null}

            <label style={{ display: "flex", flexDirection: "column", gap: "4px", fontSize: "12px" }}>
              <span>{t("tools.clip.clearAllGesture")}</span>
              <select
                value={state.settings.pano_tumunu_sil_onay ?? "confirm"}
                onChange={(e) => void onPatchSettings({ pano_tumunu_sil_onay: (e.target as HTMLSelectElement).value })}
              >
                <option value="confirm">{t("tools.clip.clearAll.confirm")}</option>
                <option value="direct">{t("tools.clip.clearAll.direct")}</option>
              </select>
            </label>
          </div>

          <div style={{ display: "flex", flexWrap: "wrap", gap: "16px", fontSize: "12.5px", paddingTop: "4px" }}>
            <label style={{ display: "inline-flex", alignItems: "center", gap: "6px", cursor: "pointer" }}>
              <input
                type="checkbox"
                checked={Boolean(state.settings.pano_otomatik_yakala)}
                onChange={(e) => void onPatchSettings({ pano_otomatik_yakala: (e.target as HTMLInputElement).checked })}
              />
              <span>{t("tools.clip.autoCapture")}</span>
            </label>

            <label style={{ display: "inline-flex", alignItems: "center", gap: "6px", cursor: "pointer" }}>
              <input
                type="checkbox"
                checked={Boolean(state.settings.pano_gecmis_log)}
                onChange={(e) => void onPatchSettings({ pano_gecmis_log: (e.target as HTMLInputElement).checked })}
              />
              <span>{t("tools.clip.saveHistoryLog")} (<code>pano-gecmisi.jsonl</code>)</span>
            </label>

            <label style={{ display: "inline-flex", alignItems: "center", gap: "6px", cursor: state.settings.pano_gecmis_log ? "pointer" : "not-allowed", opacity: state.settings.pano_gecmis_log ? 1 : 0.6 }}>
              <input
                type="checkbox"
                disabled={!state.settings.pano_gecmis_log}
                checked={Boolean(state.settings.pano_gecmis_gorsel_kaydet)}
                onChange={(e) => void onPatchSettings({ pano_gecmis_gorsel_kaydet: (e.target as HTMLInputElement).checked })}
              />
              <span>{t("tools.clip.saveImageCopies")}</span>
            </label>
          </div>
        </section>
      ) : null}
    </div>
  );
}
