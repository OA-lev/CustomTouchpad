import { createContext, type ComponentChildren } from "preact";
import { useContext, useMemo } from "preact/hooks";
import type { UiLanguage } from "../bridge/types";
import { en, type I18nKey } from "./en";
import { tr } from "./tr";

export type { I18nKey };

export function normalizeLang(raw?: string | null): UiLanguage {
  const s = (raw ?? "").trim().toLowerCase();
  if (s === "tr" || s.startsWith("tr-")) return "tr";
  return "en";
}

function interpolate(template: string, params?: Record<string, string | number>): string {
  if (!params) return template;
  return template.replace(/\{([a-zA-Z0-9_]+)\}/g, (match, name: string) => {
    const val = params[name];
    return val === undefined || val === null ? match : String(val);
  });
}

export function translate(
  lang: UiLanguage,
  key: I18nKey,
  params?: Record<string, string | number>
): string {
  const fallback = en[key];
  const candidate = lang === "tr" ? tr[key]?.trim() : undefined;
  const template = candidate && candidate.length > 0 ? candidate : fallback;
  return interpolate(template, params);
}

const KNOWN_ERRORS_TR: Array<[string, string]> = [
  ["Could not save setting.", "Ayar kaydedilemedi."],
  ["Could not update setting.", "Ayar güncellenemedi."],
  ["Could not save binding.", "Bağlama kaydedilemedi."],
  ["Could not delete binding.", "Bağlama silinemedi."],
  ["Could not load Touchpad Map.", "Touchpad Haritası yüklenemedi."],
  ["Could not read profile data.", "Profil verisi okunamadı."],
  ["Could not open the classic UI.", "Klasik arayüz açılamadı."],
  ["Could not open the log folder.", "Günlük klasörü açılamadı."],
  ["Could not start picker.", "Seçici başlatılamadı."],
  ["Could not assign slider.", "Sürgü atanamadı."],
  ["Could not capture slider.", "Sürgü yakalanamadı."],
  ["Could not save target.", "Hedef kaydedilemedi."],
  ["Select a valid trigger first.", "Önce geçerli bir tetikleyici seçin."],
  ["Select a macro to bind.", "Bağlamak için bir makro seçin."],
  ["Touch the touchpad once before switching to Command mode.", "Komut moduna geçmeden önce touchpad'e bir kez dokunun."],
  ["Exiting the app is disabled in browser preview.", "Tarayıcı önizlemesinde uygulamadan çıkış devre dışı."],
  ["The classic WinForms window is only available in the desktop WebView2 app.", "Klasik WinForms penceresi yalnızca masaüstü WebView2 uygulamasında kullanılabilir."],
  ["Fix incomplete or unsupported steps. Draft can still be saved.", "Eksik veya desteklenmeyen adımları düzeltin. Taslak yine de kaydedilebilir."]
];

export function translateKnownError(lang: UiLanguage, raw: string | null | undefined): string {
  if (!raw) return "";
  if (lang !== "tr") return raw;
  const trimmed = raw.trim();
  for (const [enMsg, trMsg] of KNOWN_ERRORS_TR) {
    if (trimmed === enMsg) return trMsg;
  }
  return raw;
}

export interface I18nContextValue {
  lang: UiLanguage;
  t: (key: I18nKey, params?: Record<string, string | number>) => string;
  te: (raw: string | null | undefined) => string;
}

const DEFAULT_VALUE: I18nContextValue = {
  lang: "en",
  t: (key, params) => translate("en", key, params),
  te: (raw) => translateKnownError("en", raw)
};

const I18nContext = createContext<I18nContextValue>(DEFAULT_VALUE);

export function I18nProvider({
  lang,
  children
}: {
  lang: UiLanguage;
  children: ComponentChildren;
}) {
  const value = useMemo<I18nContextValue>(
    () => ({
      lang,
      t: (key, params) => translate(lang, key, params),
      te: (raw) => translateKnownError(lang, raw)
    }),
    [lang]
  );
  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nContextValue {
  return useContext(I18nContext);
}
