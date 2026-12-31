import { useEffect, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { SliderSummaryDto } from "../../bridge/types";
import { useI18n } from "../../i18n";

export function CompactSliderPicker({
  sliderId,
  onSelectSlider
}: {
  sliderId: string;
  onSelectSlider: (id: string) => void;
}) {
  const { t, te } = useI18n();
  const [items, setItems] = useState<SliderSummaryDto[]>([]);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState<string | null>(null);
  const [isError, setIsError] = useState(false);

  useEffect(() => {
    let alive = true;
    bridgeCall<{ sliders: SliderSummaryDto[] }>("slider.list")
      .then((res) => {
        if (alive && Array.isArray(res.sliders)) setItems(res.sliders);
      })
      .catch(() => {
        // Keep list empty if the bridge does not respond.
      });
    return () => {
      alive = false;
    };
  }, []);

  const selected = items.find((i) => i.id === sliderId) ?? null;

  async function handleCapture() {
    setBusy(true);
    setStatus(null);
    setIsError(false);
    try {
      const res = await bridgeCall<{
        cancelled?: boolean;
        slider?: SliderSummaryDto | null;
        sliders?: SliderSummaryDto[];
      }>("slider.capture", { name: "" });
      if (Array.isArray(res.sliders)) setItems(res.sliders);
      if (!res.cancelled && res.slider?.id) {
        onSelectSlider(res.slider.id);
        setStatus(t("drw.slider.saved", { name: res.slider.name }));
      }
    } catch (e) {
      setIsError(true);
      setStatus(e instanceof Error ? te(e.message) : t("drw.slider.errCapture"));
    } finally {
      setBusy(false);
    }
  }

  async function handleTest() {
    if (!selected) return;
    setBusy(true);
    setStatus(null);
    setIsError(false);
    try {
      const res = await bridgeCall<{ ok: boolean; message: string }>("slider.test", {
        id: selected.id,
        percent: 50
      });
      setIsError(!res.ok);
      setStatus(res.message ? te(res.message) : (res.ok ? t("drw.slider.testOk") : t("drw.slider.testFail")));
    } catch (e) {
      setIsError(true);
      setStatus(e instanceof Error ? te(e.message) : t("drw.slider.errTest"));
    } finally {
      setBusy(false);
    }
  }

  async function handleDelete() {
    if (!selected) return;
    setBusy(true);
    setStatus(null);
    setIsError(false);
    try {
      const res = await bridgeCall<{ sliders?: SliderSummaryDto[] }>("slider.delete", {
        id: selected.id
      });
      if (Array.isArray(res.sliders)) setItems(res.sliders);
      onSelectSlider("");
      setStatus(t("drw.slider.deleted"));
    } catch (e) {
      setIsError(true);
      setStatus(e instanceof Error ? te(e.message) : t("drw.slider.errDelete"));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div class="tpl-compact-box">
      <div class="tpl-select-row">
        <select
          id="drawer-slider-select"
          class="form-select"
          value={sliderId}
          disabled={busy}
          onChange={(e) => onSelectSlider((e.target as HTMLSelectElement).value)}
        >
          <option value="">{t("drw.slider.selectPlaceholder")}</option>
          {items.map((s) => (
            <option key={s.id} value={s.id}>
              {s.name} ({s.orientation === "Vertical" ? t("drw.slider.vertical") : t("drw.slider.horizontal")}{s.processName ? ` · ${s.processName}` : ""})
            </option>
          ))}
        </select>
      </div>

      {selected ? (
        <div class="tpl-preview-meta">
          <span class="tpl-preview-sub">
            {selected.orientation === "Vertical" ? t("drw.slider.vertical") : t("drw.slider.horizontal")}
            {selected.processName ? ` · ${selected.processName}` : ""}
            {selected.hasUia && !selected.uiaWriteBroken ? " · UIA" : ""}
            {selected.hasVisualAnchor ? t("drw.slider.autoAnchor") : ""}
            {selected.hasWakeHint ? t("drw.slider.wakeClick") : ""}
          </span>
        </div>
      ) : null}

      <div class="tpl-compact-actions">
        <button
          type="button"
          class="btn btn--primary"
          disabled={busy}
          onClick={() => void handleCapture()}
        >
          {t("drw.slider.capture")}
        </button>

        {selected ? (
          <>
            <button
              type="button"
              class="btn"
              disabled={busy}
              onClick={() => void handleTest()}
            >
              {t("drw.slider.test50")}
            </button>
            <button
              type="button"
              class="btn"
              disabled={busy}
              onClick={() => void handleDelete()}
            >
              {t("macro.list.delete")}
            </button>
          </>
        ) : null}
      </div>

      {status ? (
        <div class={isError ? "form-hint text-danger" : "form-hint"}>{status}</div>
      ) : null}
    </div>
  );
}
