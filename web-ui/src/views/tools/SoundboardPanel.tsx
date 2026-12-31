import { useEffect, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import { useI18n } from "../../i18n";
import type {
  AppBootstrapState,
  NavTabId,
  SettingsPatchPayload,
  SoundItemDto,
  SoundListSnapshot
} from "../../bridge/types";

interface SoundboardPanelProps {
  state: AppBootstrapState;
  onPatchSettings: (patch: SettingsPatchPayload) => Promise<void>;
  onSnapshotChanged?: () => void;
  onNavigateTab?: (tab: NavTabId) => void;
}

const MODE_LABELS: Record<string, string> = {
  Restart: "Restart",
  Overlap: "Overlap",
  Toggle: "Play / Stop"
};

export function SoundboardPanel({ state, onPatchSettings, onSnapshotChanged, onNavigateTab }: SoundboardPanelProps) {
  const { t, te } = useI18n();
  const [soundData, setSoundData] = useState<SoundListSnapshot | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmDeleteSoundId, setConfirmDeleteSoundId] = useState<string | null>(null);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [bindMenuId, setBindMenuId] = useState<string | null>(null);
  const [setupGuideOpen, setSetupGuideOpen] = useState(false);
  const [editName, setEditName] = useState("");
  const [editGainPct, setEditGainPct] = useState(100);
  const [editMode, setEditMode] = useState("Restart");
  const [editLoop, setEditLoop] = useState(false);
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

  async function loadSounds() {
    try {
      const res = await bridgeCall<SoundListSnapshot>("sound.list");
      setSoundData(res);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not load sound library."
      });
    }
  }

  useEffect(() => {
    void loadSounds();
  }, []);

  function openEditor(item: SoundItemDto) {
    if (editingId === item.id) {
      setEditingId(null);
      return;
    }
    setEditingId(item.id);
    setEditName(item.name);
    setEditGainPct(Math.round((item.gain ?? 1) * 100));
    setEditMode(item.mode || "Restart");
    setEditLoop(Boolean(item.loop));
  }

  async function handleToggleBroadcast(nextVal: boolean) {
    setBusy(true);
    setBanner(null);
    try {
      await onPatchSettings({ ses_yayin: nextVal });
      window.setTimeout(() => void loadSounds(), 450);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not update broadcast setting."
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleToggleBroadcastMic(nextVal: boolean) {
    setBusy(true);
    setBanner(null);
    try {
      await onPatchSettings({ ses_yayin_mikrofon: nextVal });
      window.setTimeout(() => void loadSounds(), 450);
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not update microphone passthrough setting."
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleToggleGameSounds(nextVal: boolean) {
    setBusy(true);
    setBanner(null);
    try {
      await onPatchSettings({ ses_oyunlarda: nextVal });
    } catch (err) {
      setBanner({
        kind: "error",
        text: err instanceof Error ? err.message : "Could not update Game Guard audio setting."
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleAddSound() {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<{ cancelled: boolean; error?: string | null; list?: SoundListSnapshot }>(
        "sound.addDialog"
      );
      if (res.list) setSoundData(res.list);
      if (res.error) setBanner({ kind: "error", text: res.error });
      else if (!res.cancelled) {
        setBanner({ kind: "success", text: "Audio clip added to library." });
        onSnapshotChanged?.();
      }
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not add audio clip." });
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveProperties(item: SoundItemDto) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<SoundListSnapshot>("sound.update", {
        id: item.id,
        name: editName.trim() || item.name,
        gain: Math.max(0.1, Math.min(2.0, editGainPct / 100)),
        mode: editMode,
        loop: editLoop
      });
      setSoundData(res);
      setBanner({ kind: "success", text: "Clip settings saved." });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not save clip settings." });
    } finally {
      setBusy(false);
    }
  }

  async function handleBindRedirect(item: SoundItemDto, targetTab: "map" | "gestures") {
    setBusy(true);
    setBanner(null);
    try {
      if (!item.hasMacro) {
        const res = await bridgeCall<{ message?: string; list?: SoundListSnapshot }>("sound.bindTrigger", {
          id: item.id,
          macroOnly: true,
          conflictMode: "alternative"
        });
        if (res.list) setSoundData(res.list);
        onSnapshotChanged?.();
      }
      setBindMenuId(null);
      onNavigateTab?.(targetTab);
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not prepare clip macro." });
    } finally {
      setBusy(false);
    }
  }

  async function handleUnbindTrigger(soundId: string, bindingId: string) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<SoundListSnapshot>("sound.unbindTrigger", { id: soundId, bindingId });
      setSoundData(res);
      setBanner({ kind: "info", text: "Trigger binding removed." });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not remove binding." });
    } finally {
      setBusy(false);
    }
  }

  async function handlePlaySound(id: string, monitorOnly = true) {
    try {
      await bridgeCall("sound.play", { id, monitorOnly });
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not play clip." });
    }
  }

  async function handleStopAll() {
    try {
      await bridgeCall("sound.stopAll");
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not stop audio clips." });
    }
  }

  async function handleDeleteSound(id: string) {
    setBusy(true);
    setBanner(null);
    try {
      const res = await bridgeCall<SoundListSnapshot>("sound.delete", { id });
      setSoundData(res);
      setConfirmDeleteSoundId(null);
      if (editingId === id) setEditingId(null);
      if (res.warning) setBanner({ kind: "info", text: res.warning });
      onSnapshotChanged?.();
    } catch (err) {
      setBanner({ kind: "error", text: err instanceof Error ? err.message : "Could not delete clip." });
    } finally {
      setBusy(false);
    }
  }

  const broadcastOn = Boolean(state.settings.ses_yayin);
  const broadcastMicOn = Boolean(state.settings.ses_yayin_mikrofon);
  const gameSoundsOn = Boolean(state.settings.ses_oyunlarda);
  const bState = soundData?.broadcastState;
  const rawBroadcastStatus = bState?.statusText || soundData?.broadcastStatus || state.broadcastStatus || "Broadcast off";
  const broadcastDisconnected = bState ? (!bState.outputReady && rawBroadcastStatus.startsWith("Broadcast stopped:")) : rawBroadcastStatus.startsWith("Broadcast stopped:");
  const broadcastActive = bState ? bState.outputReady : (rawBroadcastStatus.startsWith("Broadcast active") || rawBroadcastStatus.includes("active"));
  const cableMissing = !broadcastDisconnected && rawBroadcastStatus.includes("not found");
  const broadcastWarning = bState?.warning || (broadcastActive && rawBroadcastStatus.includes("•") ? rawBroadcastStatus.split("•").slice(1).join("•").trim() : null);
  const broadcastStatus = broadcastDisconnected
    ? t("tools.sound.status.disconnected")
    : broadcastActive
      ? (bState?.microphoneConnected ? t("tools.sound.status.cableAndMic") : (bState && !bState.microphoneRequested ? t("tools.sound.status.effectsOnly") : (broadcastWarning ? t("tools.sound.status.effectsOnly") : t("tools.sound.status.cableActive"))))
      : cableMissing
        ? t("tools.sound.status.cableMissing")
        : t("common.off");
  const items = soundData?.items ?? [];

  return (
    <div class="sound-panel-wrap">
      {banner ? (
        <div class={`alert-banner alert-banner--${banner.kind} ${bannerFading ? "is-fading" : ""}`} role="status">
          <span>{te(banner.text)}</span>
          <button type="button" class="btn btn--ghost" onClick={() => setBanner(null)}>
            {t("common.dismiss")}
          </button>
        </div>
      ) : null}

      <div class="sound-workbench">
        {/* Left panel: sound library */}
        <section class="surface-panel sound-library-panel" aria-label={t("tools.sound.libTitle")}>
          <div class="sound-section-head">
            <div class="sound-section-title-group">
              <h3 class="section-title">{t("tools.sound.libTitle")}</h3>
            </div>

            <div class="settings-btn-group">
              <button
                type="button"
                class="btn btn--primary"
                disabled={busy}
                onClick={() => void handleAddSound()}
              >
                {t("tools.sound.addClip")}
              </button>
              <button type="button" class="btn btn--terracotta" disabled={busy} onClick={() => void handleStopAll()}>
                {t("tools.sound.stopAll")}
              </button>
            </div>
          </div>

          <div class="sound-list">
            {!soundData ? (
              <div class="macro-lib-empty">{t("tools.sound.loading")}</div>
            ) : items.length === 0 ? (
              <div class="macro-lib-empty">
                {t("tools.sound.empty")}
              </div>
            ) : (
              items.map((item) => {
                const isEditing = editingId === item.id;
                const isBindOpen = bindMenuId === item.id;
                const boundTriggers = item.boundTriggers ?? [];
                return (
                  <div key={item.id} class={`sound-row-card${isEditing ? " is-editing" : ""}`}>
                    <div class="sound-row">
                      <div class="sound-row-info">
                        <strong>{item.name}</strong>
                        {boundTriggers.length > 0 || item.hasMacro ? (
                          <div class="sound-badges">
                            {boundTriggers.length > 0
                              ? boundTriggers.map((b) => (
                                  <span key={b.bindingId} class="sound-badge sound-badge--bound">
                                    {b.label}
                                  </span>
                                ))
                              : item.hasMacro
                                ? <span class="sound-badge">{t("tools.sound.macroReady")}</span>
                                : null}
                          </div>
                        ) : null}
                      </div>
                      <div class="sound-row-actions">
                        <button
                          type="button"
                          class="btn btn--compact"
                          title={broadcastOn && !cableMissing ? t("tools.sound.playLocalAndCable") : t("tools.sound.playLocal")}
                          onClick={() => void handlePlaySound(item.id, !(broadcastOn && !cableMissing))}
                        >
                          {t("tools.sound.play")}
                        </button>
                        <button
                          type="button"
                          class={`btn sound-bind-btn${isBindOpen ? " btn--primary" : ""}`}
                          disabled={busy}
                          onClick={() => setBindMenuId(isBindOpen ? null : item.id)}
                        >
                          {t("tools.sound.bind")}
                        </button>
                        <button
                          type="button"
                          class={`btn sound-settings-icon-btn${isEditing ? " btn--primary" : ""}`}
                          aria-label={isEditing ? t("common.close") : t("nav.settings")}
                          title={isEditing ? t("common.close") : t("nav.settings")}
                          onClick={() => {
                            setConfirmDeleteSoundId(null);
                            openEditor(item);
                          }}
                        >
                          {isEditing ? (
                            <span aria-hidden="true" style={{ fontSize: "16px", lineHeight: 1 }}>×</span>
                          ) : (
                            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                              <circle cx="12" cy="12" r="3" />
                              <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z" />
                            </svg>
                          )}
                        </button>
                      </div>
                    </div>

                    {isBindOpen ? (
                      <div class="sound-bind-popover">
                        <span class="sound-bind-popover-label">{t("tools.sound.bindPrompt")}</span>
                        <div class="sound-bind-popover-actions">
                          <button
                            type="button"
                            class="btn btn--primary btn--compact"
                            disabled={busy}
                            onClick={() => void handleBindRedirect(item, "map")}
                          >
                            {t("nav.map")}
                          </button>
                          <button
                            type="button"
                            class="btn btn--primary btn--compact"
                            disabled={busy}
                            onClick={() => void handleBindRedirect(item, "gestures")}
                          >
                            {t("tools.sound.gesturesBtn")}
                          </button>
                          <button
                            type="button"
                            class="btn btn--ghost btn--compact"
                            onClick={() => setBindMenuId(null)}
                          >
                            {t("common.cancel")}
                          </button>
                        </div>
                      </div>
                    ) : null}

                    {isEditing ? (
                      <div class="sound-inline-editor">
                        <div class="sound-editor-grid">
                          <label class="form-field">
                            <span class="form-label">{t("tools.sound.clipName")}</span>
                            <input
                              type="text"
                              class="form-input"
                              value={editName}
                              maxLength={100}
                              onInput={(e) => setEditName((e.target as HTMLInputElement).value)}
                            />
                          </label>
                          <label class="form-field">
                            <span class="form-label num">{t("tools.sound.volumePct", { pct: editGainPct })}</span>
                            <input
                              type="range"
                              min={10}
                              max={200}
                              step={5}
                              value={editGainPct}
                              onInput={(e) => setEditGainPct(Number((e.target as HTMLInputElement).value))}
                            />
                          </label>
                          <label class="form-field">
                            <span class="form-label">{t("tools.sound.playbackMode")}</span>
                            <select
                              class="form-select"
                              value={editMode}
                              onChange={(e) => setEditMode((e.target as HTMLSelectElement).value)}
                            >
                              <option value="Restart">{t("tools.sound.mode.restart")}</option>
                              <option value="Overlap">{t("tools.sound.mode.overlap")}</option>
                              <option value="Toggle">{t("tools.sound.mode.toggle")}</option>
                            </select>
                          </label>
                          <label class="sound-loop-check">
                            <input
                              type="checkbox"
                              checked={editLoop}
                              onChange={(e) => setEditLoop((e.target as HTMLInputElement).checked)}
                            />
                            <span>{t("tools.sound.loop")}</span>
                          </label>
                        </div>

                        {boundTriggers.length > 0 ? (
                          <div class="sound-bind-section">
                            <div class="sound-bind-title">{t("tools.sound.activeBindings")}</div>
                            <div class="sound-bound-list">
                              {boundTriggers.map((b) => (
                                <span key={b.bindingId} class="sound-bound-pill">
                                  <span>{b.label}</span>
                                  <button
                                    type="button"
                                    class="btn btn--ghost btn--compact"
                                    disabled={busy}
                                    onClick={() => void handleUnbindTrigger(item.id, b.bindingId)}
                                  >
                                    {t("tools.sound.unbind")}
                                  </button>
                                </span>
                              ))}
                            </div>
                          </div>
                        ) : null}

                        <div class="sound-editor-actions" style={{ justifyContent: "space-between", alignItems: "center" }}>
                          {confirmDeleteSoundId === item.id ? (
                            <div class="macro-inline-confirm">
                              <span>{t("tools.sound.deleteConfirm")}</span>
                              <button
                                type="button"
                                class="btn btn--danger btn--compact"
                                disabled={busy}
                                onClick={() => void handleDeleteSound(item.id)}
                              >
                                {t("tools.sound.deleteYes")}
                              </button>
                              <button type="button" class="btn btn--compact" onClick={() => setConfirmDeleteSoundId(null)}>
                                {t("common.cancel")}
                              </button>
                            </div>
                          ) : (
                            <button
                              type="button"
                              class="btn btn--danger btn--compact"
                              disabled={busy}
                              onClick={() => setConfirmDeleteSoundId(item.id)}
                            >
                              {t("inspector.delete")}
                            </button>
                          )}
                          <button
                            type="button"
                            class="btn btn--primary btn--compact"
                            disabled={busy}
                            onClick={() => void handleSaveProperties(item)}
                          >
                            {t("tools.sound.saveSettings")}
                          </button>
                        </div>
                      </div>
                    ) : null}
                  </div>
                );
              })
            )}
          </div>
        </section>

        {/* Right panel: virtual microphone output */}
        <aside class="surface-panel sound-broadcast-console" aria-label={t("tools.sound.virtualMicTitle")}>
          <div class="sound-console-head">
            <h3 class="section-title">{t("tools.sound.virtualMicTitle")}</h3>
            <button
              type="button"
              class="btn btn--ghost btn--compact"
              aria-haspopup="dialog"
              onClick={() => setSetupGuideOpen(true)}
            >
              {t("tools.sound.setupGuide")}
            </button>
          </div>

          <div
            class={`sound-status-pill${broadcastActive ? " is-active" : (cableMissing || broadcastDisconnected) ? " is-missing" : ""}`}
            role="status"
          >
            {broadcastStatus}
          </div>
          {broadcastWarning ? (
            <div class="alert-banner alert-banner--error" role="alert" style={{ marginTop: "8px", padding: "6px 10px", fontSize: "12px" }}>
              <span>{broadcastWarning}</span>
            </div>
          ) : null}

          <div
            role="switch"
            tabIndex={busy ? -1 : 0}
            aria-checked={broadcastOn}
            aria-disabled={busy}
            class={`rack-row sound-console-switch ${busy ? "is-disabled" : ""}`}
            onClick={() => {
              if (!busy) void handleToggleBroadcast(!broadcastOn);
            }}
            onKeyDown={(e) => {
              if (busy) return;
              if (e.key === " " || e.key === "Enter") {
                e.preventDefault();
                void handleToggleBroadcast(!broadcastOn);
              }
            }}
          >
            <div class="toggle-copy">
              <span class="toggle-label">{t("tools.sound.enableBroadcast")}</span>
            </div>
            <span class="switch-track" aria-hidden="true">
              <span class="switch-thumb" />
            </span>
          </div>

          <div
            role="switch"
            tabIndex={busy ? -1 : 0}
            aria-checked={broadcastMicOn}
            aria-disabled={busy}
            class={`rack-row sound-console-switch ${busy ? "is-disabled" : ""}`}
            onClick={() => {
              if (!busy) void handleToggleBroadcastMic(!broadcastMicOn);
            }}
            onKeyDown={(e) => {
              if (busy) return;
              if (e.key === " " || e.key === "Enter") {
                e.preventDefault();
                void handleToggleBroadcastMic(!broadcastMicOn);
              }
            }}
          >
            <div class="toggle-copy">
              <span class="toggle-label">{t("tools.sound.passMic")}</span>
            </div>
            <span class="switch-track" aria-hidden="true">
              <span class="switch-thumb" />
            </span>
          </div>

          <p class="sound-privacy-note" style={{ fontSize: "12px", lineHeight: 1.45, color: "var(--text-muted, var(--ink-muted))", margin: "4px 2px 2px" }}>
            {t("tools.sound.privacyNote")}
          </p>

          <div
            role="switch"
            tabIndex={busy ? -1 : 0}
            aria-checked={gameSoundsOn}
            aria-disabled={busy}
            class={`rack-row sound-console-switch ${busy ? "is-disabled" : ""}`}
            onClick={() => {
              if (!busy) void handleToggleGameSounds(!gameSoundsOn);
            }}
            onKeyDown={(e) => {
              if (busy) return;
              if (e.key === " " || e.key === "Enter") {
                e.preventDefault();
                void handleToggleGameSounds(!gameSoundsOn);
              }
            }}
          >
            <div class="toggle-copy">
              <span class="toggle-label">{t("tools.sound.allowGames")}</span>
            </div>
            <span class="switch-track" aria-hidden="true">
              <span class="switch-thumb" />
            </span>
          </div>

          {soundData?.error ? (
            <div class="alert-banner alert-banner--error" role="alert">
              <span>{soundData.error}</span>
            </div>
          ) : null}
        </aside>
      </div>

      {setupGuideOpen ? (
        <div
          class="tp-hybrid-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label={t("tools.sound.guideModalAria")}
          onClick={(e) => {
            if (e.target === e.currentTarget) setSetupGuideOpen(false);
          }}
        >
          <div class="tp-hybrid-modal">
            <div class="tp-hybrid-modal-head">
              <h3 class="tp-hybrid-modal-title">{t("tools.sound.guideModalTitle")}</h3>
              <button
                type="button"
                class="tp-hybrid-modal-close"
                aria-label={t("common.close")}
                onClick={() => setSetupGuideOpen(false)}
              >
                ×
              </button>
            </div>
            <div class="tp-hybrid-modal-body sound-setup-guide">
              <p>{t("tools.sound.guideIntro")}</p>
              <ol>
                <li>{t("tools.sound.guideStep1")}</li>
                <li>{t("tools.sound.guideStep2")}</li>
                <li>{t("tools.sound.guideStep3")}</li>
              </ol>
              <p>{t("tools.sound.guideTip")}</p>
            </div>
          </div>
        </div>
      ) : null}
    </div>
  );
}
