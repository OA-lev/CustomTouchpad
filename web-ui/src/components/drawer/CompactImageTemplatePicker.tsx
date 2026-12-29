import { useEffect, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { ImageTemplateDto } from "../../bridge/types";
import { useI18n } from "../../i18n";

export function CompactImageTemplatePicker({
  templateId,
  onSelectTemplate,
  onOpenImageTemplates
}: {
  templateId: string;
  onSelectTemplate: (id: string) => void;
  onOpenImageTemplates?: (templateId: string) => void;
}) {
  const { t, te } = useI18n();
  const [items, setItems] = useState<ImageTemplateDto[]>([]);
  const [busy, setBusy] = useState(false);
  const [capturing, setCapturing] = useState(false);
  const [localError, setLocalError] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    bridgeCall<{ items: ImageTemplateDto[] }>("template.list")
      .then((res) => {
        if (alive && Array.isArray(res.items)) setItems(res.items);
      })
      .catch((err: unknown) => {
        if (alive) setLocalError(err instanceof Error ? te(err.message) : t("drw.img.errLoad"));
      });
    return () => {
      alive = false;
    };
  }, []);

  const selected = items.find((i) => i.id === templateId) ?? null;

  async function handleQuickCaptureFreeze() {
    setBusy(true);
    setCapturing(true);
    setLocalError(null);
    try {
      const res = await bridgeCall<{ cancelled?: boolean; template?: ImageTemplateDto; items?: ImageTemplateDto[] }>(
        "template.captureFreeze",
        { name: "" }
      );
      if (Array.isArray(res.items)) setItems(res.items);
      if (!res.cancelled && res.template?.id) onSelectTemplate(res.template.id);
    } catch (e) {
      setLocalError(e instanceof Error ? te(e.message) : t("drw.img.errCapture"));
    } finally {
      setCapturing(false);
      setBusy(false);
    }
  }

  return (
    <div class="tpl-compact-box">
      <div class="tpl-select-row">
        <select
          id="drawer-tpl-select"
          class="form-select"
          value={templateId}
          disabled={busy}
          onChange={(e) => onSelectTemplate((e.target as HTMLSelectElement).value)}
        >
          <option value="">{t("drw.img.selectPlaceholder")}</option>
          {items.map((tpl) => (
            <option key={tpl.id} value={tpl.id}>
              {tpl.name} ({tpl.width}×{tpl.height})
            </option>
          ))}
        </select>
      </div>

      {selected ? (
        <div class="tpl-compact-preview">
          {selected.previewDataUrl ? (
            <img class="tpl-thumb" src={selected.previewDataUrl} alt={selected.name} />
          ) : (
            <div class="tpl-thumb tpl-thumb--empty num">{selected.width}×{selected.height}</div>
          )}
          <div class="tpl-preview-meta">
            <strong class="tpl-preview-name">{selected.name}</strong>
            <span class="tpl-preview-sub num">
              {selected.width}×{selected.height} px · {selected.censored ? t("drw.img.masked") : t("drw.img.fullWindow")}
            </span>
          </div>
        </div>
      ) : null}

      <div class="tpl-compact-actions">
        <button
          type="button"
          class="btn btn--primary"
          disabled={busy}
          onClick={() => void handleQuickCaptureFreeze()}
        >
          {capturing ? t("drw.img.capturing") : t("drw.img.capture")}
        </button>

        {onOpenImageTemplates ? (
          <button
            type="button"
            class="btn btn--ghost"
            disabled={busy}
            onClick={() => onOpenImageTemplates(templateId)}
          >
            {t("drw.img.openInTargets")}
          </button>
        ) : null}
      </div>

      {capturing ? (
        <p class="drawer-support-note">
          {t("drw.img.captureHint")}
        </p>
      ) : null}

      {localError ? (
        <div class="alert-banner alert-banner--error" role="alert">
          <span>{localError}</span>
        </div>
      ) : null}
    </div>
  );
}
