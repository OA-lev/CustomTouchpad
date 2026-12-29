import { bridgeCall } from "../../bridge/client";
import type { AppBootstrapState, SettingsPatchPayload } from "../../bridge/types";
import { HelpTip } from "../../components/HelpTip";
import { useI18n } from "../../i18n";
import { SettingSwitchRow, parseSoundPercent } from "./SettingSwitchRow";

interface AudioAndLayersSectionProps {
  state: AppBootstrapState;
  busy: boolean;
  draftVolume: number | null;
  setDraftVolume: (v: number | null) => void;
  lastVolume: number;
  setLastVolume: (v: number) => void;
  onPatchSetting: (patch: SettingsPatchPayload) => Promise<void>;
}

export function AudioAndLayersSection({
  state,
  busy,
  draftVolume,
  setDraftVolume,
  lastVolume,
  setLastVolume,
  onPatchSetting
}: AudioAndLayersSectionProps) {
  const { t } = useI18n();
  return (
    <section class="surface-panel settings-group" aria-label={t("settings.audio.title")}>
      <div class="settings-group-head">
        <h2 class="section-title">{t("settings.audio.title")}</h2>
      </div>

      <div class="settings-list">
        {(() => {
          const parsedLevel = parseSoundPercent(state.settings.ebru_ses_duzeyi);
          const isMuted = state.settings.ebru_ses_duzeyi === "Kapali" || parsedLevel === 0;
          const soundCharacter = state.settings.ebru_ses_karakteri ?? "Ebru";
          const activeCharMode = isMuted ? "Kapali" : soundCharacter;
          const shownVolume = draftVolume ?? (parsedLevel > 0 ? parsedLevel : lastVolume);
          return (
            <>
              <div class="settings-row-control">
                <div class="toggle-copy">
                  <div class="toggle-label-row">
                    <span class="toggle-label">{t("settings.audio.soundLabel")}</span>
                    <HelpTip
                      title={t("settings.audio.soundLabel")}
                      body={t("settings.audio.soundHelp")}
                      align="right"
                    />
                  </div>
                </div>
                <div class="segment-group" role="group" aria-label={t("settings.audio.styleAria")}>
                  {([
                    { id: "Kapali", label: t("common.off") },
                    { id: "Basit", label: t("settings.audio.simple") },
                    { id: "Ebru", label: t("settings.audio.ebru") }
                  ] as const).map((opt) => (
                    <button
                      key={opt.id}
                      type="button"
                      class="segment-btn"
                      aria-pressed={activeCharMode === opt.id}
                      disabled={busy}
                      onClick={() => {
                        if (opt.id === "Kapali") {
                          if (parsedLevel > 0) setLastVolume(parsedLevel);
                          setDraftVolume(null);
                          void onPatchSetting({ ebru_ses_duzeyi: "Kapali" });
                        } else {
                          void onPatchSetting({
                            ebru_ses_karakteri: opt.id,
                            ...(isMuted ? { ebru_ses_duzeyi: String(lastVolume > 0 ? lastVolume : 35) } : {})
                          });
                        }
                      }}
                    >
                      {opt.label}
                    </button>
                  ))}
                </div>
              </div>

              {!isMuted && (
                <div class="settings-row-control">
                  <div class="toggle-copy">
                    <div class="toggle-label-row">
                      <span class="toggle-label">{t("settings.audio.volume")}</span>
                      <HelpTip
                        title={t("settings.audio.volume")}
                        body={t("settings.audio.volumeHelp")}
                        align="right"
                      />
                    </div>
                  </div>
                  <div class="settings-volume-control">
                    <input
                      type="range"
                      class="settings-volume-slider"
                      min={5}
                      max={100}
                      step={1}
                      value={shownVolume}
                      aria-label={t("settings.audio.volume")}
                      disabled={busy}
                      onInput={(e) => {
                        const v = Number((e.currentTarget as HTMLInputElement).value);
                        setDraftVolume(v);
                        setLastVolume(v);
                      }}
                      onChange={(e) => {
                        const v = Number((e.currentTarget as HTMLInputElement).value);
                        setDraftVolume(null);
                        setLastVolume(v);
                        void onPatchSetting({ ebru_ses_duzeyi: String(v) });
                      }}
                    />
                    <span class="settings-volume-value num">{shownVolume}%</span>
                    <button
                      type="button"
                      class="btn btn--compact"
                      disabled={busy}
                      onClick={() =>
                        void bridgeCall("settings.previewEbruSound", {
                          character: soundCharacter,
                          level: String(shownVolume)
                        })
                      }
                    >
                      {t("settings.audio.preview")}
                    </button>
                  </div>
                </div>
              )}
            </>
          );
        })()}

        <SettingSwitchRow
          label={t("settings.audio.clipOverlay")}
          checked={state.settings.pano_onizleme}
          disabled={busy}
          helpTitle={t("settings.audio.clipOverlay")}
          onText={t("settings.audio.clipOverlayOn")}
          offText={t("settings.audio.clipOverlayOff")}
          onToggle={(v) => void onPatchSetting({ pano_onizleme: v })}
        />
      </div>
    </section>
  );
}
