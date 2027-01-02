import type { UiLanguage } from "../../bridge/types";

export const ACTION_KIND_LABELS: Record<string, string> = {
  InvokeElement: "Click / invoke button",
  AppendText: "Append text",
  SetText: "Replace text",
  ClearText: "Clear field",
  FocusElement: "Focus element",
  Expand: "Expand menu / item",
  Collapse: "Collapse menu / item",
  ToggleOn: "Turn switch on",
  ToggleOff: "Turn switch off",
  SelectItem: "Select item",
  ScrollIntoView: "Scroll into view",
  SetRangeValue: "Set numeric value",
  WaitForText: "Wait for text",
  WaitForElement: "Wait for element to appear",
  WaitForElementGone: "Wait for element to disappear",
  SendShortcut: "Send shortcut key",
  TypeText: "Type text",
  ReadSelection: "Read selected text",
  ReplaceSelection: "Replace selected text",
  Delay: "Wait",
  FocusWindow: "Bring window to front",
  ContextMenu: "Right-click (context menu)"
};

export const ACTION_KIND_LABELS_TR: Record<string, string> = {
  InvokeElement: "Düğmeye tıkla / çalıştır",
  AppendText: "Metin ekle",
  SetText: "Metni değiştir",
  ClearText: "Alanı temizle",
  FocusElement: "Öğeye odaklan",
  Expand: "Menüyü / öğeyi aç",
  Collapse: "Menüyü / öğeyi daralt",
  ToggleOn: "Anahtarı aç",
  ToggleOff: "Anahtarı kapat",
  SelectItem: "Öğeyi seç",
  ScrollIntoView: "Görünüme kaydır",
  SetRangeValue: "Sayısal değer ata",
  WaitForText: "Metin bekle",
  WaitForElement: "Öğe görünene kadar bekle",
  WaitForElementGone: "Öğe kaybolana kadar bekle",
  SendShortcut: "Kısayol tuşu gönder",
  TypeText: "Metin yaz",
  ReadSelection: "Seçili metni oku",
  ReplaceSelection: "Seçili metni değiştir",
  Delay: "Bekle",
  FocusWindow: "Pencereyi öne getir",
  ContextMenu: "Sağ tıkla (bağlam menüsü)"
};

export function actionKindLabel(kind: string, lang: UiLanguage = "en"): string {
  if (lang === "tr") {
    const tr = ACTION_KIND_LABELS_TR[kind];
    if (tr) return tr;
  }
  return ACTION_KIND_LABELS[kind] ?? kind;
}

export const TEXT_STEP_KINDS = new Set([
  "SendShortcut",
  "TypeText",
  "AppendText",
  "SetText",
  "ReplaceSelection",
  "WaitForText",
  "SetRangeValue"
]);

export const BUILTIN_VALUES = new Set(["tarih", "saat", "pano", "gün", "pil", "şarjda", "ağ", "öndeki"]);

export const BUILTIN_VALUE_LABELS: Record<string, string> = {
  tarih: "Date",
  saat: "Time",
  pano: "Clipboard",
  gün: "Day",
  pil: "Battery (%)",
  şarjda: "Charging",
  ağ: "Network",
  öndeki: "Active app"
};

export const BUILTIN_VALUE_LABELS_TR: Record<string, string> = {
  tarih: "Tarih",
  saat: "Saat",
  pano: "Pano",
  gün: "Gün",
  pil: "Pil (%)",
  şarjda: "Şarjda",
  ağ: "Ağ",
  öndeki: "Aktif uygulama"
};

export function builtinValueLabel(key: string, lang: UiLanguage = "en"): string {
  if (lang === "tr") {
    const tr = BUILTIN_VALUE_LABELS_TR[key];
    if (tr) return tr;
  }
  return BUILTIN_VALUE_LABELS[key] ?? (lang === "tr" ? "Sistem" : "System");
}

export interface VarTokenPart {
  kind: "text" | "var";
  value: string;
}

const VAR_TOKEN_RE = /\{\{([^{}\s]+)\}\}/g;

export function splitVarTokens(text: string): VarTokenPart[] {
  if (!text || !text.includes("{{")) {
    return text ? [{ kind: "text", value: text }] : [];
  }
  const parts: VarTokenPart[] = [];
  let lastIndex = 0;
  VAR_TOKEN_RE.lastIndex = 0;
  let match: RegExpExecArray | null;
  while ((match = VAR_TOKEN_RE.exec(text)) !== null) {
    if (match.index > lastIndex) {
      parts.push({ kind: "text", value: text.slice(lastIndex, match.index) });
    }
    parts.push({ kind: "var", value: match[1] });
    lastIndex = match.index + match[0].length;
  }
  if (lastIndex < text.length) {
    parts.push({ kind: "text", value: text.slice(lastIndex) });
  }
  return parts;
}

// Keys MUST match persisted backend wire values; values are user-facing English labels.
export const CHOICE_LABELS: Record<string, string> = {
  ac: "On",
  kapat: "Off / Shut down",
  degistir: "Toggle",
  acik: "Light",
  koyu: "Dark",
  dengeli: "Balanced",
  yuksek: "High performance",
  tasarruf: "Power saver",
  dahili: "PC screen only",
  kopya: "Duplicate",
  genislet: "Extend",
  harici: "Second screen only",
  word: "Word",
  excel: "Excel",
  powerpoint: "PowerPoint",
  copy: "Copy",
  paste: "Paste",
  delete: "Delete",
  indirilenler: "Downloads",
  belgeler: "Documents",
  resimler: "Pictures",
  masaustu: "Desktop",
  geridonusum: "Recycle Bin",
  baslangic: "Startup",
  ekrangoruntuleri: "Screenshots",
  gecemodu: "Night Light",
  guc: "Power",
  kisisellestirme: "Personalization",
  guncelleme: "Windows Update",
  hizliayarlar: "Quick Settings (Win+A)",
  bildirimler: "Notifications",
  gorevgorunumu: "Task View (Win+Tab)",
  sonrakimasaustu: "Next Desktop",
  oncekimasaustu: "Previous Desktop",
  yenimasaustu: "New Desktop",
  masaustunukapat: "Close Desktop",
  ekranalintisi: "Snipping Tool",
  dosyagezgini: "File Explorer",
  calistir: "Run (Win+R)",
  monitoreatsol: "Move to Left Monitor",
  monitoreatsag: "Move to Right Monitor",
  yaslasol: "Snap Left",
  yaslasag: "Snap Right",
  wifi: "Wi-Fi",
  bluetooth: "Bluetooth",
  ikisi: "System and apps",
  uygulamalar: "Apps only",
  sistem: "System only",
  evet: "Yes",
  hayır: "No",
  Evet: "Yes",
  Hayır: "No",
  var_mi: "Exists? (yes / no)",
  boyut_mb: "Size (MB)",
  dosya_adi: "File name",
  uzanti: "Extension",
  klasor: "Parent folder",
  equals: "Equals",
  contains: "Contains",
  empty: "Is empty",
  notEmpty: "Is not empty",
  greater: "Greater than",
  less: "Less than",
  fileExists: "File / folder exists",
  foregroundApp: "App is in front",
  imageVisible: "Image is visible",
  elementVisible: "Element is visible",
  elementEnabled: "Element is enabled",
  "hata ver": "Fail and stop",
  atla: "Skip silently",
  kucult: "Minimize All Windows (Win+M)",
  sescikisi: "Sound Output Switcher (Win+Ctrl+V)",
  yayinla: "Cast Screen (Win+K)",
  pano: "Clipboard History (Win+V)",
  dikte: "Voice Typing (Win+H)",
  emoji: "Emoji Panel (Win+.)",
  ayarlar: "Windows Settings (Win+I)",
  arama: "Windows Search (Win+S)",
  ana: "Settings · Home",
  ekran: "Settings · Display",
  ses: "Settings · Sound",
  pil: "Settings · Power & Battery",
  odak: "Settings · Focus",
  depolama: "Settings · Storage",
  sessiz: "Mute",
  açık: "Unmute",
  değiştir: "Toggle",
  küçült: "Minimize",
  büyüt: "Maximize",
  normal: "Normal size",
  "üstte tut": "Keep on top",
  "üstte tutmayı bırak": "Stop keeping on top",
  başlat: "Start",
  durdur: "Stop",
  oku: "Read elapsed time",
  sıfırla: "Reset",
  // Power / Window / Layout / Search
  kilit: "Lock PC",
  uyku: "Sleep",
  "yeniden başlat": "Restart",
  "oturumu kapat": "Sign out",
  "hazırda beklet": "Hibernate",
  "iki pencere": "Side-by-side (2 windows)",
  "sol yarı": "Left half",
  "sağ yarı": "Right half",
  "tam ekran": "Full screen",
  "ortada %70": "Centered (70%)",
  "Google Akademik": "Google Scholar",
  "Vikipedi (tr)": "Wikipedia (TR)",
  "TDK Sözlük": "TDK Dictionary",
  "özel adres": "Custom URL",
  // Overlay size & position
  küçük: "Small",
  büyük: "Large",
  "çok büyük": "Extra large",
  orta: "Center",
  üst: "Top",
  alt: "Bottom",
  "sağ alt": "Bottom right",
  // Screen, Image & Slider
  Sol: "Left click",
  Sağ: "Right click",
  Çift: "Double click",
  Aşağı: "Down",
  Yukarı: "Up",
  Sola: "Left",
  Sağa: "Right",
  "Otomatik (büyüt + kaydır)": "Auto (maximize + scroll)",
  "Sadece pencereyi büyüt": "Maximize window only",
  Kapalı: "Off",
  "Hedef konumu (bölge merkezi)": "Target center position",
  "Görseli bul ve üzerine gel": "Find image and hover",
  "Görünene kadar": "Until visible",
  "Kaybolana kadar": "Until gone",
  "Yüzdeye getir": "Set percentage",
  "Artır / azalt": "Increase / decrease",
  // Text cleanup & parsing (MacroBlock6A)
  "Süre → kalan saniye": "Duration → remaining seconds",
  "Süre → saniye (ilk)": "Duration → seconds (first)",
  "Süre → saniye (son)": "Duration → seconds (last)",
  Sayı: "Number",
  Regex: "Regex",
  "İki metin arası": "Between two texts",
  boşluk: "Trim spaces",
  "fazla boşluk": "Collapse extra spaces",
  "satırları birleştir": "Join lines",
  "satır sonu tireyi birleştir": "Join hyphenated line breaks",
  // OCR & Region Capture (MacroBlock6B / ScreenOcrReader)
  "Doğrudan hedef bölgesi": "Direct target region",
  "Görsel çapa + ofset": "Image anchor + offset",
  "Saat / Süre": "Clock / Duration",
  Genel: "General",
  Yüzde: "Percentage",
  // Clipboard filters & file actions
  hepsi: "All",
  "tüm ekran": "Full screen",
  "yeni ad ver": "Rename",
  "üzerine yaz": "Overwrite",
  dur: "Stop",
  "Metin / Değişken": "Text / Variable",
  "Dosya (Ctrl+V ile yapıştır)": "File (paste via Ctrl+V)",
  "Görsel dosyası (PNG/JPG)": "Image file (PNG/JPG)",
  "Tüm makrolar": "All macros",
  "Doğrudan kısayol": "Direct shortcut",
  "Menüden tıkla": "Click context menu item",
  "Otomatik (aktif uygulama + genel)": "Automatic (active app + global)",
  "Sadece bu uygulama": "Active app only",
  Otomatik: "Automatic",
  "Explorer komutu": "Explorer command",
  "En büyük": "Largest",
  "En küçük": "Smallest",
  yakınlaş: "Zoom in",
  uyandır: "Wake",
  görünür: "Visible",
  otomatik: "Auto",
  sekme: "Tab",
  pencere: "Target window",
  gizli: "Hidden",
  "En yeni": "Newest",
  "En eski": "Oldest",
  duraklat: "Pause"
};

export const CHOICE_LABELS_TR: Record<string, string> = {
  ac: "Aç",
  kapat: "Kapat",
  degistir: "Değiştir",
  acik: "Açık",
  koyu: "Koyu",
  dengeli: "Dengeli",
  yuksek: "Yüksek performans",
  tasarruf: "Güç tasarrufu",
  dahili: "Yalnızca bilgisayar ekranı",
  kopya: "Yinele",
  genislet: "Uzat",
  harici: "Yalnızca ikinci ekran",
  word: "Word",
  excel: "Excel",
  powerpoint: "PowerPoint",
  copy: "Kopyala",
  paste: "Yapıştır",
  delete: "Sil",
  indirilenler: "İndirilenler",
  belgeler: "Belgeler",
  resimler: "Resimler",
  masaustu: "Masaüstü",
  geridonusum: "Geri Dönüşüm Kutusu",
  baslangic: "Başlangıç",
  ekrangoruntuleri: "Ekran Görüntüleri",
  gecemodu: "Gece Işığı",
  guc: "Güç",
  kisisellestirme: "Kişiselleştirme",
  guncelleme: "Windows Update",
  hizliayarlar: "Hızlı Ayarlar (Win+A)",
  bildirimler: "Bildirimler",
  gorevgorunumu: "Görev Görünümü (Win+Tab)",
  sonrakimasaustu: "Sonraki Masaüstü",
  oncekimasaustu: "Önceki Masaüstü",
  yenimasaustu: "Yeni Masaüstü",
  masaustunukapat: "Masaüstünü Kapat",
  ekranalintisi: "Ekran Alıntısı Aracı",
  dosyagezgini: "Dosya Gezgini",
  calistir: "Çalıştır (Win+R)",
  monitoreatsol: "Sol Monitöre Taşı",
  monitoreatsag: "Sağ Monitöre Taşı",
  yaslasol: "Sola Yasla",
  yaslasag: "Sağa Yasla",
  wifi: "Wi-Fi",
  bluetooth: "Bluetooth",
  ikisi: "Sistem ve uygulamalar",
  uygulamalar: "Yalnızca uygulamalar",
  sistem: "Yalnızca sistem",
  evet: "Evet",
  hayır: "Hayır",
  Evet: "Evet",
  Hayır: "Hayır",
  var_mi: "Var mı? (evet / hayır)",
  boyut_mb: "Boyut (MB)",
  dosya_adi: "Dosya adı",
  uzanti: "Uzantı",
  klasor: "Üst klasör",
  equals: "Eşit",
  contains: "İçerir",
  empty: "Boş",
  notEmpty: "Boş değil",
  greater: "Büyüktür",
  less: "Küçüktür",
  fileExists: "Dosya / klasör var",
  foregroundApp: "Uygulama önde",
  imageVisible: "Görsel görünür",
  elementVisible: "Öğe görünür",
  elementEnabled: "Öğe etkin",
  "hata ver": "Hata ver ve dur",
  atla: "Sessizce atla",
  kucult: "Tüm Pencereleri Küçült (Win+M)",
  sescikisi: "Ses Çıkışı Seçici (Win+Ctrl+V)",
  yayinla: "Ekranı Yayınla (Win+K)",
  pano: "Pano Geçmişi (Win+V)",
  dikte: "Sesle Yazma (Win+H)",
  emoji: "Emoji Paneli (Win+.)",
  ayarlar: "Windows Ayarları (Win+I)",
  arama: "Windows Arama (Win+S)",
  ana: "Ayarlar · Giriş",
  ekran: "Ayarlar · Ekran",
  ses: "Ayarlar · Ses",
  pil: "Ayarlar · Güç ve Pil",
  odak: "Ayarlar · Odak",
  depolama: "Ayarlar · Depolama",
  sessiz: "Sessize al",
  açık: "Sesi aç",
  değiştir: "Değiştir",
  küçült: "Küçült",
  büyüt: "Büyüt",
  normal: "Normal boyut",
  "üstte tut": "Üstte tut",
  "üstte tutmayı bırak": "Üstte tutmayı bırak",
  başlat: "Başlat",
  durdur: "Durdur",
  oku: "Geçen süreyi oku",
  sıfırla: "Sıfırla",
  kilit: "Bilgisayarı kilitle",
  uyku: "Uyku",
  "yeniden başlat": "Yeniden başlat",
  "oturumu kapat": "Oturumu kapat",
  "hazırda beklet": "Hazırda beklet",
  "iki pencere": "Yan yana (2 pencere)",
  "sol yarı": "Sol yarı",
  "sağ yarı": "Sağ yarı",
  "tam ekran": "Tam ekran",
  "ortada %70": "Ortada (%70)",
  "Google Akademik": "Google Akademik",
  "Vikipedi (tr)": "Vikipedi (TR)",
  "TDK Sözlük": "TDK Sözlük",
  "özel adres": "Özel adres",
  küçük: "Küçük",
  büyük: "Büyük",
  "çok büyük": "Çok büyük",
  orta: "Orta",
  üst: "Üst",
  alt: "Alt",
  "sağ alt": "Sağ alt",
  Sol: "Sol tık",
  Sağ: "Sağ tık",
  Çift: "Çift tık",
  Aşağı: "Aşağı",
  Yukarı: "Yukarı",
  Sola: "Sola",
  Sağa: "Sağa",
  "Otomatik (büyüt + kaydır)": "Otomatik (büyüt + kaydır)",
  "Sadece pencereyi büyüt": "Yalnızca pencereyi büyüt",
  Kapalı: "Kapalı",
  "Hedef konumu (bölge merkezi)": "Hedef konumu (bölge merkezi)",
  "Görseli bul ve üzerine gel": "Görseli bul ve üzerine gel",
  "Görünene kadar": "Görünene kadar",
  "Kaybolana kadar": "Kaybolana kadar",
  "Yüzdeye getir": "Yüzdeye getir",
  "Artır / azalt": "Artır / azalt",
  "Süre → kalan saniye": "Süre → kalan saniye",
  "Süre → saniye (ilk)": "Süre → saniye (ilk)",
  "Süre → saniye (son)": "Süre → saniye (son)",
  Sayı: "Sayı",
  Regex: "Regex",
  "İki metin arası": "İki metin arası",
  boşluk: "Kenar boşluklarını kırp",
  "fazla boşluk": "Fazla boşlukları teke indir",
  "satırları birleştir": "Satırları birleştir",
  "satır sonu tireyi birleştir": "Satır sonu tirelerini birleştir",
  "Doğrudan hedef bölgesi": "Doğrudan hedef bölgesi",
  "Görsel çapa + ofset": "Görsel çapa + ofset",
  "Saat / Süre": "Saat / Süre",
  Genel: "Genel",
  Yüzde: "Yüzde",
  hepsi: "Hepsi",
  "tüm ekran": "Tüm ekran",
  "yeni ad ver": "Yeni ad ver",
  "üzerine yaz": "Üzerine yaz",
  dur: "Dur",
  "Metin / Değişken": "Metin / Değişken",
  "Dosya (Ctrl+V ile yapıştır)": "Dosya (Ctrl+V ile yapıştır)",
  "Görsel dosyası (PNG/JPG)": "Görsel dosyası (PNG/JPG)",
  "Tüm makrolar": "Tüm makrolar",
  "Doğrudan kısayol": "Doğrudan kısayol",
  "Menüden tıkla": "Bağlam menüsünden tıkla",
  "Otomatik (aktif uygulama + genel)": "Otomatik (aktif uygulama + genel)",
  "Sadece bu uygulama": "Yalnızca aktif uygulama",
  Otomatik: "Otomatik",
  "Explorer komutu": "Explorer komutu",
  "En büyük": "En büyük",
  "En küçük": "En küçük",
  yakınlaş: "Yakınlaş",
  uyandır: "Uyandır",
  görünür: "Görünür",
  otomatik: "Otomatik",
  sekme: "Sekme",
  pencere: "Hedef pencere",
  gizli: "Gizli",
  "En yeni": "En yeni",
  "En eski": "En eski",
  duraklat: "Duraklat"
};

export function choiceLabel(value: string, lang: UiLanguage = "en"): string {
  if (lang === "tr") {
    const tr = CHOICE_LABELS_TR[value];
    if (tr) return tr;
  }
  return CHOICE_LABELS[value] ?? value;
}

export const SINGLE_LINE_BUILTINS = new Set(["tarih", "saat", "gün", "pil", "şarjda", "ağ", "öndeki"]);
export const NON_NUMERIC_BUILTINS = new Set(["tarih", "saat", "gün", "şarjda", "ağ", "öndeki"]);
export const SIMPLE_NUMBER_RE = /^-?\d+([.,]\d+)?$/;

export function orderedChipValues(values: string[]): string[] {
  const user: string[] = [];
  const builtins: string[] = [];
  for (const v of values) {
    if (BUILTIN_VALUES.has(v)) builtins.push(v);
    else user.push(v);
  }
  return [...user, ...builtins];
}

export function appendToken(setter: (fn: (prev: string) => string) => void, tokenName: string) {
  setter((prev) => `${prev}{{${tokenName}}}`);
}
