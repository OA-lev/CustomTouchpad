# CustomTouchpad Backend & Blok Referans Haritası — `BLOCK-MAP.md` (V1.0: 2026-12-29)

> **AI Agent Kullanım Notu:** Bu dosya CustomTouchpad V1.0 dağıtım paketi (`docs/BLOCK-MAP.md`) içinde yer alır. Geçerli makro JSON'ları üretmek için bu dosyayı doğrudan bir yapay zekâ ajanına verebilirsiniz.
>
> **Kapsam Notu:** Gerçek .NET 8 / C# backend kaynak kodlarından (`Automation/Core/*`, `Automation/Blocks/*`, `Automation/WindowsMacro/*`, `Automation/WindowsUia/*`, `Automation/Vision/*`, `Providers/*`, `Input/*`, `Overlay/*`, `ProfileAndDiagnostics/*`, `UiBridge/*`) çıkarılmış güncel teknik referanstır. **Faz A + Faz B + Faz C + Paket 1–2 + Halka Menü + Slider Motoru + Çoklu Pano Medya + Macro Groups + `builtin-clipboard-mode` (`Clipboard Mode`) + `TriggerKind.EdgeHold` / `EdgeTap (1..3×)` + Hibrit ince dış kaydırma şeritleri ayrımı + ivmeli Dinamik Çubuk `MediaSeek` (`1× → 2× → 4× → 6×`)** değişikliklerini kapsar. *(Backend komut ID'leri ve JSON `choice` değerleri geriye dönük uyumluluk için aynen korunmuştur.)*

---

## 1. Backend Mimarisi ve Yürütme Modeli

### 1.1. Çekirdek Veri Modeli ve JSON Şeması

Makro depolama iki ana yerel mağazadan yürür; `UnmappedMemberHandling = Disallow` aktiftir (bilinmeyen alanlar reddedilir). Maksimum 200 makro/dosya, 2 MB dosya boyutu, **1–64 adım/makro**.

| Alan / Sınıf | Tip & Kısıt | Not |
|---|---|---|
| `AutomationTechnology` | `"Windows"` \| `"Electron"` \| `"System"` | `System` ve `Electron` deposunda enum'lar **metin** (`AutomationMacroStore`, `Version: 2`); `Windows` deposunda (`WindowsMacroStore`, `Version: 5`) enum'lar **tamsayı** serileştirilir (MCP/UI katmanı metin kabul edip çevirmelidir). |
| `AutomationTarget` | `{ Technology, Windows?, Electron? }` | `System`: `Windows=null, Electron=null`. `Windows`: `WindowsWindowTarget` zorunlu (`Handle!=0`, `ProcessId>0`, `ProcessStartTicks>0`, tam `ExecutablePath`, `ClassName`, `Title`, ops. `Aumid`, ops. `HostedContent`). `Electron`: canlı `BindingId` gerekir, diskten otomatik yeniden bağlanmaz. |
| `AutomationMacroDefinition` | `Id` (1–80), `Name` (1–120), `ExecutionPolicy`, `BringToFrontBeforeRun`, `WindowScope`, `ExtraWindows` (≤16), `SuppressWindowRescue`, `LaunchIfNotRunning`, `LaunchArguments`, `LaunchTimeoutMs` (vars. 15000), `Target`, `Steps` (1–64) | `IsReady`: en az 1 adım, tüm adımlar `StepReady`, `MacroFlow.Error(Steps) == null`. |
| `ExecutionPolicy` | `ForegroundForbidden` \| `ForegroundAllowedExplicitly` | `System` makrolarında **daima** `ForegroundForbidden` ve `BringToFrontBeforeRun=false`. `Windows` makrosunda `FocusWindow`, `FocusElement`, `SendShortcut`, `TypeText`, `ReplaceSelection`, `ReadSelection`, `PointClick`, `PointDrag`, `ContextMenu` adımlarından herhangi biri veya `BringToFrontBeforeRun=true` varsa **`ForegroundAllowedExplicitly` zorunludur**. |
| `AutomationStep` | `Kind` (`WindowsStepKind`), `Element` (`AutomationSelector?`), `Text` (string), `TimeoutMs` (vars. 3000, temel doğrulama 100–30000), `Output?`, `Repeat` (0/1 veya >1), `Skip`, `Palette`, `Visual?`, `NewWindow?`, `WindowBinding?`, `WindowSection`, `Method`, `InvokeMethodHint`, `Repeatable`, `RepeatabilityAsked`, `Calibration`, `AvailableActions`, `SupportReason` | `System` makrolarında `Element=null`, `After=null`, `Text` ≤ 65536 karakter. `Windows` makrolarında `Element` zorunlu (yüzey adımları hariç `Element.Windows != null`), `Text` ≤ 16384 karakter, toplam metin ≤ 100000 karakter. |
| `SystemCommandCall` (`step.Text`) | `{"id":"...","args":{...}}` | `id`: `^[a-zA-Z0-9._-]+$` (1–128 krk). **En çok 16 parametre.** **Tüm `args` değerleri JSON string olmalıdır** (sayılar `"5"`, `"5000"`; boolean yok). Değer sınırı: yerel komutlarda (`MacroLocalCommands`) 100000 krk, dış sağlayıcılarda (`Media`, `BlueprintMedia`, `Os`, `Office`, `Clipboard`, `Sound`, `Image`, `ContextAction`) 1024 krk. |
| `AutomationStatus` | `Verified`, `Dispatched`, `Uncertain`, `Failed`, `Cancelled`, `Busy`, `Unsupported`, `Stopped` | `Verified` = geri okundu/doğrulandı; `Dispatched` = gönderildi, geri okuma yok (koşu devam eder); `Uncertain` = gönderildi/belirsiz (normalde koşu durur, **istisna: `window.close`**); `Stopped` = bilerek durdurma (`flow.stop`, `ask.*` iptal, `TimeLimitBegin` süresi doldu); `Cancelled` = kullanıcı iptali/komut modu kapandı. |

**`WindowsStepKind` Tam Enum Listesi (36 değer):**
`AppendText`, `WaitForText`, `InvokeElement`, `Unsupported`, `SetText`, `SelectItem`, `ToggleOn`, `ToggleOff`, `Expand`, `Collapse`, `SetRangeValue`, `WaitForElement`, `WaitForElementGone`, `FocusWindow`, `Delay`, `ScrollIntoView`, `ClearText`, `AcceptDialog` *(Electron)*, `DismissDialog` *(Electron)*, `SystemCommand`, `WaitForNewWindow`, `FocusElement`, `IfBegin`, `Else`, `EndIf`, `SendShortcut`, `TypeText`, `ReadSelection`, `PointClick`, `PointDrag`, `ContextMenu`, `LoopBegin`, `LoopEnd`, `TimeLimitBegin`, `TimeLimitEnd`, `ReplaceSelection`.

> **Kritik Format Ayrımı:**
> - `SystemCommand` → `step.Text = {"id":"...","args":{"k":"STRING"}}` (tüm değerler string!).
> - `MacroCondition` (`IfBegin`) → gerçek JSON tipleri: `ignoreCase` **bool** (`true`/`false`). `flow.while` ise bir `SystemCommand` olduğundan tüm parametreleri düz JSON string'dir (`conditionKind`, `value`, `arg`, `maxRounds`; `ignoreCase` sabit `true`).
> - `MacroLoopSpec` (`LoopBegin`) → `count` **integer** (`{"kind":"repeat","count":3}`).
> - `MacroTimeLimitSpec` (`TimeLimitBegin`) → `seconds` **integer** (`{"seconds":30}`).

### 1.2. Yürütme Yaşam Döngüsü ve Sıralama (`AutomationMacroRunner`)

1. **Ön kontroller:** `MacroBlock4.LoopBudgetError` + (derinlik 0'da) `MacroBlock5.CallGraphError` çalışır. `MacroValues` oluşturulur; `callContext` varsa çağıranın kullanıcı değişkenlerinin **kopyası** içeri aktarılır. `using var stash = values.Stash` → saklanan pano koşu ömrünü aşamaz.
2. **Hedef & Bölüm Bağlamı (`ana` vs `WindowSection`):**
   - `System` makrosunda pencere çözümü yapılmaz. `SystemAutomationDriver` yalnız `SystemCommand`, `Delay` ve akış işaretçilerini yürütür; `MacroLocalCommands` ve tüm kayıtlı `ISystemCommandProvider` komutları (`office.*`, `media.*`, `audio.*`, `os`, `clipboard.*`, `sound.*`, `image.*`, `screen.*`, `file.*`, `folder.*`, `web.*`) `System` makrosunda doğrudan çalışır.
   - `Windows` makrosunda kök pencere (`mainTarget`, referans adı `"ana"`) `ResolveWindowAsync` ile çözülür; `LaunchIfNotRunning=true` ise uygulama yoksa başlatılır.
   - `WaitForNewWindow` iki biçimde çalışır:
     - `WindowSection=false`: aynı uygulamanın yeni açılan penceresini (`Title` tam eşleşme) bekler ve `currentTarget`/`currentBinding`'i ona geçirir.
     - `WindowSection=true`: farklı bir uygulamanın açık penceresine bölüm açar (`ResolveWindowAsync`); sonraki adımların `WindowBinding` değeri o bölümle eşleşmelidir.
   - `MacroBlock4B.NeedsWindow(id) == true` komutları (`window.arrange`, `window.state`, `window.close`, `layout.save`, `layout.apply`, `web.pageInfo`, `screenshot.save`) pencere bağlamı ister (`Windows` hedefi gerekir).
3. **Öne Getirme (`BringToFrontBeforeRun`):** `true` ise ilk adımdan önce `ResolveRoot` + `BringToFrontAsync` çalışır. `ForegroundForbidden` ve `!BringToFrontBeforeRun` ise `WindowsRunWindowState` simge durumundan geri yüklemeyi izler.
4. **Adım Döngüsü:** `at = 0..Steps.Count-1`. `Skip=true` ise adım atlanır (grup işaretçisi `Skip=true` ise tüm grup devre dışı bırakılır). `StepRepetition` uygunsa `Repeat` kez (vars. 1) döner.
5. **Değişken Çözümleme Anı:** `IfBegin` (ve `flow.while`) dışındaki tüm adımlar çalışmadan hemen önce `values.Render(original)` ile çözümlenir. `script.powershell`'in `script` argümanı Render edilmez (bkz. §2.3).
6. **Zaman Aşımı (Faz A Son Hali):**
   - `Delay`: tüm makrolarda (`System` ve `Windows`) doğrudan asenkron **250 ms** kesilebilir dilimlerle (`MacroDelay.WaitAsync`) çalışır; 120 sn UIA işçi sınırı **yoktur** (`0..86400 sn`).
   - Uzun komutların dış `step.TimeoutMs` sınırı kendi gerçek iç sürelerine göre genişletilir (10 sn duvarı **yoktur**):
     - `script.powershell` → `timeoutSec * 1000 + 5000` (1–600 sn + 5 sn)
     - `wait.fileUpdated` → `seconds * 1000 + 5000` (1–120 sn + 5 sn)
     - `image.wait`, `macro.run` → `int.MaxValue` (kendi iç süre sınırı geçerli)
     - `image.click`, `mouse.hover` → kendi `timeoutMs` değeri + tampon (200–30000 ms)
     - `speech.say` → sınırsız / iptal belirteci bağlı (metin okunana kadar bekler)
     - `layout.apply` → `LaunchWait` (eksik pencere başına 15 sn) dahil genişletilmiş dış sınır
   - `elementVisible` / `elementEnabled` koşul gözlemi 750 ms bütçelidir.
   - `ask.text` / `ask.choice` kullanıcı yanıtı beklenirken adım zaman aşımı askıya alınır (`suspend()`/`restart()`).
7. **Sayfa Hazırlık Beklemesi:** Chromium/web hedeflerinde `Enter`/`Return`, `InvokeElement`, `SelectItem`, `PointClick` sonrasında bir sonraki `TypeText`/`SendShortcut`/`PointClick`/`PointDrag` öncesi en çok 10.5 sn adaptif sayfa yükleme beklemesi yapılır.
8. **Yumuşak Belirsizlik:** `window.close` sonucu `Uncertain` (`Sent=true`, örn. kaydetme sorusu açık) ise makro durmaz, sonraki adıma geçer.
9. **Tekrar İzinleri (`StepRepetition`):** `Repeat > 1` yalnızca şunlarda geçerlidir: `Delay`, `Repeatable=Yes` olan `InvokeElement`/`AppendText`, `var.set`, `var.add`, `math.eval`, `text.*`, `audio.setSystemVolume`, `audio.setAppVolume`, `display.externalBrightness`, `media.next`, `media.previous`, `notify.show`, `audio.setOutputDevice`, `file.appendText`, `clipboard.setText`, `window.state`, `audio.micMute` (`state != "değiştir"`). Aç-kapa (`Toggle*`, `audio.toggle*`, `media.playPause`, `media.stop`), `PointClick`/`PointDrag` ve `ContextMenu` için `Repeat > 1` yasaktır.

### 1.3. Teknoloji Bazlı Destek Özeti

- **`System` (tercih edilen hafif hedef):** `SystemCommand` (pencere bağlamı gerektirmeyen tüm komutlar), `Delay`, akış blokları. `elementVisible`/`elementEnabled` koşulları ve `WaitForNewWindow` **yasak**.
- **`Windows`:** Tüm UIA adımları, klavye adımları (`SendShortcut`, `TypeText`, `ReadSelection`, `ReplaceSelection`), görsel çapa adımları (`PointClick`, `PointDrag`), `WaitForNewWindow`/`WindowSection`, `MacroBlock4B.NeedsWindow` komutları **ve** tüm `SystemCommand` / `Delay` / akış blokları.
- **`Electron`:** Yalnız CDP sayfa adımları (`AcceptDialog`, `DismissDialog` dahil).

---

## 2. Değişkenler, İfadeler, Kapsam (Scope) ve Tip Kuralları

### 2.1. `{{değişken}}` Söz Dizimi ve İsim Kuralları

- Referans deseni: `\{\{\{\{|\{\{([^{}]+)\}\}` (`{{{{` kaçışı çıktıya tek `{{` üretir).
- Değişken adı doğrulaması (`MacroValues.ValidName`): `^[\p{L}_][\p{L}\p{Nd}_]{0,63}$` (Türkçe harf serbest), 8 hazır sistem değeriyle çakışamaz. `var.set`/`var.add` için ayrıca `"öğe"` ve `"sıra"` adları yasaktır (`MacroBlock5.NameOk`).
- **8 Hazır Sistem Değeri (`MacroValues.Builtins`):**

| Ad | Format / Dönen Değer | Kritik Not |
|---|---|---|
| `tarih` | `dd.MM.yyyy` (örn. `21.12.2026`) | Invariant |
| `saat` | `HH:mm` (örn. `19:45`) | Invariant |
| `gün` | Türkçe gün adı (`Pazartesi`…) | `tr-TR` |
| `pano` | Windows pano düz metni | **Faz A:** `Eğer [pano] boşsa` pano boşken çökmez, `true` döner; `doluysa` → `false`. Doğrudan `{{pano}}` ile metin bekleyen adımlarda metin yoksa hata verir. |
| `pil` | `"0"`..`"100"` veya `"yok"` | Masaüstü/pilsiz cihazda `"yok"` döner. |
| `şarjda` | `"evet"` \| `"hayır"` | `ACLine == 1` |
| `ağ` | `"bağlı"` \| `"bağlı değil"` | En az bir Up arayüz (Loopback/Tunnel hariç); internet erişimi garantisi değildir. |
| `öndeki` | Öndeki sürecin adı | **Faz A:** `{{öndeki}}` ve `foregroundApp` `.exe` uzantısına **duyarsız** tutarlı eşleşir (`chrome` == `chrome.exe`). UWP `ApplicationFrameWindow` içinde gerçek `CoreWindow` PID'i çözülür. |

- **Döngü İçi Geçici Değerler:** `LoopBegin` her turda `sıra` (`"1"`, `"2"`...) ve öğe değerini (`step.Output`, boşsa varsayılan `"öğe"`) bağlar. Döngü bitince önceki değerleri geri yükler veya siler.

### 2.2. `var.set` / `var.add` ile `step.Output` Farkı ve Yan Çıktılar

| Özellik | `step.Output` | `var.set` / `var.add` |
|---|---|---|
| Nerede tanımlanır? | `AutomationStep.Output` alanı | `args.name` içinde |
| Yeniden atama | **Hayır** — makro genelinde tüm `step.Output` adları **benzersiz** olmalıdır (`all.Add`). | **Evet** — aynı `name` defalarca güncellenebilir (sayaç, bayrak, döngü/dal taşıma). |
| İsim rezervasyonu | `MacroFlow.NextOutput` benzersiz ad üretir. | `öğe`, `sıra` ve 8 hazır ad yasak. |

**Otomatik Yan Çıktılar (isim çakışma kontrolüne dahildir!):**
- `web.pageInfo` (`Output: X`): `X` → sekme başlığı (tarayıcı soneki kırpılmış); `X` `"başlık..."` ile başlıyorsa `"adres..."`, değilse `"X_adres"` → tam URL (`http/https`).
- `stopwatch` (`action: "oku" | "durdur"`, `Output: X`): `X` → `"MM:SS"`, **`X_sn`** → toplam tam saniye stringi (örn. `"125"`).
- `image.click` *(Faz C)* (`Output: X`, opsiyonel): `"evet"` \| `"hayır"` (görsel bulunup tıklandı mı?).
- `media.nowPlaying` *(mevcut kod notu)*: parça bilgisini `AutomationActionResult.Message` içinde döner (`step.Output` alanına yazmaz).

### 2.3. Sayı, Süre ve İfade Değerlendirme Kuralları (Faz A Tekilleştirilmiş Motor)

- **Tekilleştirilmiş Türkçe Sayı Motoru (Faz A):** `TryNumber`, `math.eval`, `var.add`, `IfBegin` (`greater`/`less`), `text.parse (Sayı)`, `MacroDelay`, `image.wait` tutarlı ayrıştırır:
  - `"1.250"` → `1250` (binlik ayırıcı; tek nokta + tam 3 basamak ve `0.` ile başlamıyorsa binlik)
  - `"12,345"` → `12.345` (virgül ondalık) *(tekil kural: hem nokta hem virgül varsa en sondaki ondalıktır; örn. `"1.234,56"` → `1234.56`)*
  - `"12.5"` → `12.5` (ondalık)
- **`math.eval`:** Kendi güvenli ayrıştırıcısı (`eval`/Roslyn yok); en çok 256 krk, 50 iç içe derinlik. Destek: `+`, `-`, `*`, `/`, `%`, tekli `-`, `( )`, nokta/virgül ondalık. Sıfıra bölme hata verir. Çıktı en çok 10 ondalık basamak (`tr-TR` formatı).
- **`Delay` (`step.Text`):**
  - Düz tamsayı: **milisaniye** (`"0"`..`"86400000"`). Örn. `"4000"` = 4 sn.
  - `"s:<ifade>"`: **saniye ifadesi** (`0..86400 sn`). Örn. `"s:5"`, `"s:{{kalan_sn}}"`, `"s:{{kalan_sn}} + 5"`.
- **`image.wait` (`args.timeoutMs`):** Tutarlı saniye/ms çözümlemesi, sonuç `[200 ms .. 3.600.000 ms]` aralığına kırpılır:
  - Düz tamsayı (`"5000"`) veya `"ms"` sonekli (`"5000ms"`) → **milisaniye**.
  - `"sn"` / `"s"` sonekli (`"30sn"`, `"30s"`, `"{{kalan_sn}}sn"`), `"s:"` önekli (`"s:{{kalan_sn}} + 20"`) veya aritmetik/ondalık içeren (`"{{kalan_sn}} + 20"`, `"12.5"`, `"12,5"`) → **saniye**.
  - **TUZAK:** Çıplak `"{{kalan_sn}}"` değeri `"45"` olarak çözümlenirse **45 ms** sanılıp 200 ms'ye kırpılır! Değişkenle **daima** `"s:{{kalan_sn}}"` veya `"{{kalan_sn}}sn"` yaz.
- **`text.parse`:** `Süre → kalan saniye` metindeki ilk ve son süre farkını (`max(0, son - ilk)`) saniye tamsayısı olarak verir (tek süre varsa o süreyi döner). `hh:mm:ss`, `mm:ss` ve `"2 dk 15 sn"`/`"1 saat 3 dk"` biçimlerini tanır. `Sayı` ilk sayıyı çıkarır (10 ondalık, `InvariantCulture`). `Regex` grup 1 varsa onu, yoksa tam eşleşmeyi döner. `İki metin arası` başlangıçtan bitişe (bitiş boşsa sona kadar) kırpar.
- **`script.powershell`:** `script` argümanında `{{ad}}` **YASAKTIR** (derleme/doğrulama hatası verir). Tüm erişilebilir değerler ortama `N_<ad>` olarak verilir ve otomatik **`$ad`** ile **`$N['ad']`** olarak sunulur (`N`, `env`, `PID`, `HOME`, `true`, `false`, `null`, `ErrorActionPreference`, `ProgressPreference` adları yalnız `$N['ad']` ile okunur). Çalışma ortamı: `powershell.exe -NoLogo -NoProfile -NonInteractive -EncodedCommand`, UTF-8 çıktı, `$ErrorActionPreference = 'Stop'`, kill-on-close Win32 Job Object (`MacroProcessJob`), stdout/stderr 64 KB limit.

### 2.4. Kapsam (Scope) ve İç İçe Derinlik Kuralları

- **Maksimum iç içe derinlik:** **3 düzey** (`IfBegin`, `LoopBegin`, `flow.while`, `TimeLimitBegin` toplam yığını).
- **Kapsam oluşturanlar:** `IfBegin`/`Else`/`EndIf`, `LoopBegin`/`LoopEnd`, `flow.while`/`flow.endWhile`. Bunların **içinde** oluşturulan `step.Output` veya yeni `var.set` adları grup kapandığında **kapsam dışına çıkar** (dışarıda `{{ad}}` kullanılırsa `MacroFlow.Error` reddeder). `Else` dalı, `IfBegin` öncesi ebeveyn kapsamıyla sıfırdan başlar (`Then` dalının değişkenlerini göremez).
- **Kapsam oluşturmayan:** `TimeLimitBegin`/`TimeLimitEnd` — içinde üretilen değişkenler sonrasında da erişilebilir.
- **Dışarı değer taşıma paterni:** Değişkeni bloktan **önce** `var.set` ile başlangıç değeriyle tanımla (ör. `sonuc = ""`), içeride `var.set` / `var.add` ile güncelle, blok sonrasında `{{sonuc}}` olarak oku. (`step.Output` dışarı taşınamaz.)

---

## 3. Yapısal Akış ve Koşul Sözleşmesi

### 3.1. Yapısal Blokların Kesin JSON / Adım Kuralları

| Blok | `Kind` / `id` | `step.Text` Kesin Şeması | Eşleşme & Limit |
|---|---|---|---|
| Eğer | `IfBegin` | `{"kind":"...","value":"ad","arg":"...","ignoreCase":true}` | `Else` (en fazla 1 adet) ve `EndIf` zorunlu. `Skip=true` ise tüm dal atlanır. |
| Değilse / Eğer bitti | `Else` / `EndIf` | `""` | Açık `IfBegin` ile LIFO çaprazlama olmadan kapanır. |
| Tekrar döngüsü | `LoopBegin` | `{"kind":"repeat","count":3}` (`count`: int **1–100**) | `LoopEnd` zorunlu. `Output` boşsa `"öğe"` (tur no). `MaxRounds=500`, `turBaşıAdım × tur ≤ 5000`. |
| Satır döngüsü | `LoopBegin` | `{"kind":"forEach","source":"lines","value":"metin_adi"}` | `value`: `{{}}` içermeyen **değişken adı** (boş satırlar atlanır). `LoopEnd` zorunlu. |
| Dosya döngüsü | `LoopBegin` | `{"kind":"forEach","source":"files","folder":"C:\\...","pattern":"*.pdf"}` | `pattern` yol ayırıcı (`\`, `/`, `:`) içeremez (boşsa `*`). 0 bayt ve `.crdownload`/`.part`/`.tmp` dosyalarını **otomatik atlar**. Ada göre sıralar. |
| Döngü sonu | `LoopEnd` | `""` | `LoopBegin` ile kapanır. |
| Koşul döngüsü *(Faz C)* | `SystemCommand`: `flow.while` | `{"id":"flow.while","args":{"conditionKind":"equals","value":"devam","arg":"evet","maxRounds":"50"}}` | `flow.endWhile` ile kapanır; `conditionKind` 9 tür alır (`equals\|contains\|empty\|notEmpty\|greater\|less\|fileExists\|foregroundApp\|imageVisible`), `ignoreCase` sabit `true`'dur. Her tur başında yeniden değerlendirilir ve `sıra` bağlanır; kapsam oluşturur. `maxRounds` `1..500` (vars. `"50"`). |
| Koşul döngüsü sonu *(Faz C)* | `SystemCommand`: `flow.endWhile` | `{"id":"flow.endWhile","args":{}}` | En yakın açık `flow.while` ile kapanır. |
| Döngüden çık *(Faz C)* | `SystemCommand`: `flow.break` | `{"id":"flow.break","args":{}}` | Yalnız `LoopBegin` veya `flow.while` içinde geçerli; en yakın döngüyü sonlandırır. |
| Sonraki tura geç *(Faz C)* | `SystemCommand`: `flow.continue` | `{"id":"flow.continue","args":{}}` | Yalnız `LoopBegin` veya `flow.while` içinde geçerli; mevcut turun kalan adımlarını atlayıp koşula/sonraki tura geçer. |
| Süre sınırı | `TimeLimitBegin` / `TimeLimitEnd` | `{"seconds":30}` (`seconds`: int **1–3600**) | Bağlı `CancellationTokenSource` oluşturur; süre dolunca makro `Stopped` (bilerek durma) döner. Kapsam değildir. |
| Makroyu durdur | `SystemCommand`: `flow.stop` | `{"id":"flow.stop","args":{"mesaj":"..."}}` | `Stopped` döner. `macro.run` içinden çağrılırsa çağıranı durdurmaz (`"durdu"` çıktısı verir). |
| Alt makro çağır | `SystemCommand`: `macro.run` | `{"id":"macro.run","args":{"macroId":"<id>"}}` | `macroId` içinde `{{}}` yasak. Döngü (`A→B→A`) yasak, maks derinlik **3**. Aynı teknoloji + `IsReady=true` gerekir. Çıktı: `"tamam"` \| `"durdu"` \| `"başarısız"`. |

### 3.2. Tüm `MacroCondition` Türleri (11 Tür — `IfBegin` ve `flow.while`)

`MacroCondition` kaydı: `{"kind":"...", "value":"değişken_adı", "arg":"karşılaştırma_veya_yol", "ignoreCase":true}`.
**Not:** `value` alanı `{{ad}}` değil **çıplak değişken adıdır** (`"pano"`, `"pil"`, `"kalan_sn"`). `arg` alanı `Render` edilir (`{{...}}` kullanılabilir).

| `kind` | Kullanılan Alanlar | Kesin Davranış & Faz A Garantisi |
|---|---|---|
| `empty` | `value` | `string.IsNullOrEmpty(val)`. **Faz A:** `value="pano"` iken panoda metin yoksa çökmez, **`true`** döner. |
| `notEmpty` | `value` | `!string.IsNullOrEmpty(val)`. **Faz A:** `value="pano"` boşken **`false`** döner. |
| `contains` | `value`, `arg`, `ignoreCase` | `tr-TR` kültürüyle alt metin arar (`IndexOf >= 0`). |
| `equals` | `value`, `arg`, `ignoreCase` | `tr-TR` kültürüyle tam eşitlik (`Compare == 0`). |
| `greater` | `value`, `arg` | Türkçe sayı motoruyla `a > b`. **3-durumlu güvenlik kuralı (`MacroBlock5Verification.cs:128`):** sayısal olmayan değerde (ör. `"yok"`) `false` döndürmez; yanlış dal seçmemek için **`"Koşul okunamadı"`** hatasıyla makroyu güvenli durdurur. |
| `less` | `value`, `arg` | Türkçe sayı motoruyla `a < b`. **3-durumlu güvenlik kuralı (`MacroBlock5Verification.cs:128`):** sayısal olmayan değerde `false` döndürmez; **`"Koşul okunamadı"`** hatasıyla makroyu güvenli durdurur. |
| `elementVisible` | *(step.Element)* | `Windows` hedefi gerekir (750 ms UIA gözlemi). `System` makrosunda yasak. |
| `elementEnabled` | *(step.Element)* | `Windows` hedefi gerekir (750 ms UIA gözlemi). `System` makrosunda yasak. |
| `foregroundApp` | `arg` | Öndeki sürecin adını `arg` ile karşılaştırır. **Faz A:** `.exe` uzantısına ve büyük/küçük harfe **duyarsız** (`"chrome"` == `"chrome.exe"`). |
| `fileExists` | `arg` | `File.Exists(arg) \|\| Directory.Exists(arg)`. |
| `imageVisible` | `arg` (`templateId`) | Kayıtlı ekran hedefi/şablonu mevcut hedef pencere (veya masaüstü) üzerinde tek karede görünür mü? |

---

## 4. Tam Blok Sözlüğü (14 Dengeli Kategori — Faz D Hariç)

> Sütun anahtarı: **Z?** = Zorunlu parametre (`*`). **Pencere?** = `Evet` ise `Windows` hedefi (veya bölüm) zorunlu; `Hayır` ise `System` ve `Windows` makrolarının ikisinde de çalışır. Tüm `SystemCommand` arg değerleri JSON string'dir.

### 4.1. `Akış`

| Kimlik (`Kind` / `id`) | Türkçe Başlık | Parametreler (ad: tür, değerler, Z?) | Çıktı (`Output`) | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `IfBegin` / `Else` / `EndIf` | Eğer / Değilse / Eğer bitti | `step.Text`: `MacroCondition` JSON (`Else`/`EndIf`: boş) | — | Yalnız `elementVisible/Enabled` için Evet | Kapsam oluşturur; maks 3 düzey. Bkz. §3.2. |
| `LoopBegin` / `LoopEnd` | Tekrarla / Her satır veya dosya için | `step.Text`: `MacroLoopSpec` JSON (`LoopEnd`: boş) | ops. `öğe` (vars.) + `sıra` | Hayır | `repeat` (1–100), `forEach:lines`, `forEach:files`. `MaxRounds=500`, `MaxSteps=5000`. |
| `flow.while` / `flow.endWhile` *(Faz C)* | Koşul sürdükçe tekrarla | `conditionKind`: choice (`equals\|contains\|empty\|notEmpty\|greater\|less\|fileExists\|foregroundApp\|imageVisible`, Z), `value`: text (çıplak değişken adı), `arg`: text, `maxRounds`: int string (`1–500`, vars. `"50"`) | `sıra` (geçici tur no) | Hayır | Koşul doğru kaldıkça tekrarlar (`ignoreCase` sabit `true`); güvenlik tavanı `maxRounds`; kapsam oluşturur. |
| `flow.break` *(Faz C)* | Döngüden çık | — | — | Hayır | Yalnız `LoopBegin` veya `flow.while` içinde geçerli; döngüyü erken bitirir. |
| `flow.continue` *(Faz C)* | Sonraki tura geç | — | — | Hayır | Yalnız `LoopBegin` veya `flow.while` içinde geçerli; kalan tur adımlarını atlar. |
| `TimeLimitBegin` / `TimeLimitEnd` | Bu gruba süre ver | `step.Text`: `{"seconds": 1–3600}` | — | Hayır | Süre dolunca `Stopped`. Kapsam **değildir**. |
| `flow.stop` | Makroyu durdur | `mesaj`: text | — | Hayır | `Stopped` üretir; alt makroda çağıranı durdurmaz. |
| `macro.run` | Başka makroyu çalıştır | `macroId`: macro (Z, `{{}}` yasak) | ops. `sonuç` (`tamam`\|`durdu`\|`başarısız`) | Callee'ye göre | Aynı teknoloji + hazır makro; döngü yok, derinlik ≤ 3. Değişkenler kopyalanır, geri dönmez. |
| `WaitForNewWindow` | Yeni pencereyi bekle / geç (veya Uygulama Bölümü) | `step.Text`: tam başlık (Z), `NewWindow` (Z), `WindowBinding` (Z, ≤80), `WindowSection`: bool | — | Evet (`Windows`) | `WindowSection=true` farklı uygulama bölümü açar; `false` aynı uygulamanın yeni penceresini bekler. UWP gömülü geçiş desteklenmez. |

### 4.2. `Zamanlama`

| Kimlik (`Kind` / `id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `Delay` | Süre bekle | `step.Text`: düz tamsayı ms (`0..86400000`) veya `"s:<ifade>"` (`0..86400 sn`) | — | Hayır | Faz A: tüm makrolarda 250 ms kesilebilir async dilimler; 120 sn sınırı yok. |
| `wait.fileUpdated` | Dosya kaydedilene kadar bekle | `path`: file (Z), `seconds`: int (1–120, vars. 10) | — | Hayır | 50 ms aralıkla `LastWriteTimeUtc`/`Length` değişimi veya yeni dosya oluşumunu izler. Dış timeout genişletilmiştir. |
| `time.format` | Tarih / saat biçimlendir | `format`: text (Z, ≤64, .NET tarih formatı), `addDays`: int (−365..365, vars. 0) | `tarih` (Z) | Hayır | `tr-TR` kültürüyle biçimlendirir (ör. `yyyy-MM-dd_HHmm`). |
| `timer.start` | Zamanlayıcı başlat | `name`: text (Z), `minutes`: int (1–1440, Z), `message`: text, `sound`: choice (`evet`\|`hayır`) | — | Hayır | Uygulama açıkken yaşar (maks 32). Aynı ad öncekini değiştirir. Süre bitince toast + isteğe bağlı ses. |
| `timer.cancel` | Zamanlayıcıyı iptal et | `name`: text (Z) | — | Hayır | Çalışan zamanlayıcıyı iptal eder; yoksa hata vermez. |
| `timer.remaining` | Zamanlayıcı kalan süresini oku | `name`: text (Z) | `kalan` (Z) | Hayır | Yukarı yuvarlanmış dakika stringi veya `"yok"`. |
| `stopwatch` | Kronometre yönet | `name`: text (Z), `action`: choice (`başlat`\|`durdur`\|`sıfırla`\|`oku`, Z) | `oku`/`durdur`: `süre` (Z) + yan **`<ad>_sn`** | Hayır | `süre`=`"MM:SS"`, `<ad>_sn`=tam saniye. Maks 32 kronometre (makrolar arası ortak). |
| `WaitForElement` | Öğe görünene kadar bekle | `Element` (Z), `TimeoutMs` | — | Evet (UIA) | UIA öğesi görünene kadar bekler. *(Görsel için `Ekran ve Görüntü` → `image.wait`)* |
| `WaitForElementGone` | Öğe kaybolana kadar bekle | `Element` (Z), `TimeoutMs` | — | Evet (UIA) | UIA öğesi kaybolana kadar bekler. |
| `WaitForText` | Yazı görünene kadar bekle | `Element` (Z), `step.Text` (Z), `TimeoutMs` | — | Evet (UIA) | Seçili UIA öğesinde hedef metin çıkana kadar bekler. |

### 4.3. `Ekran ve Görüntü`

| Kimlik (`Kind` / `id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `image.wait` | Görsel görünene kadar bekle | `templateId`: text (Z), `mode`: choice (`Görünene kadar`\|`Kaybolana kadar`, Z), `timeoutMs`: text (ms veya `30sn`/`s:{{var}}`), `recovery` *(Paket 1)*: choice (`Kapalı` [vars.]\|`Sadece pencereyi büyüt`\|`Otomatik (büyüt + kaydır)`) | — | Hayır | 2 kararlı kare. Aralık `[200 ms .. 3.600.000 ms]`. Değişken için `s:{{var}}` yaz. Dış timeout sınırsız (`int.MaxValue`). `recovery` yalnız `Görünene kadar` modunda çalışır: `WindowGeometryInspector` (DWM tabanlı güvenli geri yükleme/büyütme, asla kör F11 yok, D3D oyun korumalı) ve `ScrollMotionAnalyzer` (8×8 L1 + 1D dikey korelasyon, maks 12 kaydırma adımı, sayfa sonu durgunluk tespiti, örtülü pencere korumalı) kullanır. |
| `image.click` | Görseli bul ve tıkla | `templateId`: text (Z), `button`: choice (`Sol`\|`Sağ`\|`Çift`, Z), `timeoutMs`: int (200–30000, vars. 5000), `ifNotFound` *(Faz C)*: choice (`hata ver`\|`atla`, vars. `hata ver`), `recovery` *(Paket 1)*: choice (`Otomatik (büyüt + kaydır)`\|`Sadece pencereyi büyüt` [vars.]\|`Kapalı`) | ops. `bulundu` *(Faz C)*: `"evet"`\|`"hayır"` | Hayır | 2 ardışık kararlı karede bulur ve tıklar. `ifNotFound="atla"` iken bulunamaması makroyu durdurmaz (`bulundu="hayır"`). `recovery` ile `WindowGeometryInspector` / `ScrollMotionAnalyzer` kurtarması uygulanır. |
| `slider.set` *(Yeni)* | Kayıtlı uygulama çubuğunu ayarla | `sliderId`: text (Z), `mode`: choice (`Yüzdeye getir`\|`Artır / azalt`, Z), `value`: text (Z, `%`, ör. `50` veya `+10`/`-10`), `restoreCursor`: choice (`Evet`\|`Hayır`), `allowBlindFallback`: choice (`Hayır`\|`Evet`) | — | Hayır | `SliderMacroProvider` (`Automation/Blocks/SliderMacroProvider.cs`). 4 kademeli slider locator (UIA `RangeValue` → UIA komşu çapa → NCC görsel çapa → kenar-hizalı DIP yedek) ile çalışır. |
| `input.scroll` *(Paket 1)* | Sayfayı kaydır | `direction`: choice (`Aşağı`\|`Yukarı`\|`Sola`\|`Sağa`, Z), `amount`: int (`1–50`, Z, vars. `"5"`), `delayMs`: int (`0–1000`, vars. `"80"`) | — | Hayır | Hedef pencere örtülü değilken ve tam ekran D3D oyun aktif değilken 3'erli paketler (`±360` tekerlek deltası) hâlinde kaydırır. |
| `menu.show` *(Paket 2)* | Özel sağ tık menüsünü aç | `filter`: choice (`Otomatik (aktif uygulama + genel)`\|`Sadece bu uygulama`\|`Tüm makrolar`, Z) | — | Hayır | Odak çalmadan imleç etrafında 8'li pusula Halka Menüyü (`RadialMenuController.ShowToggleAtCursor`) açar; yalnız `menu.show` içeren makrolar öz-dışlama kuralıyla listeden gizlenir. |
| `mouse.hover` | Fareyi üzerine götür | `templateId`: text (Z), `mode`: choice (`Hedef konumu (bölge merkezi)`\|`Görseli bul ve üzerine gel`, Z), `restoreCursor`: choice (`Hayır`\|`Evet`), `timeoutMs`: int (200–30000) | — | Hayır | Tıklamadan 5 px mikro hareketle araç çubuklarını/hover öğelerini uyandırır. |
| `screen.readText` | Ekrandaki yazıyı oku | `templateId`: text (Z), `anchorMode`: choice (`Doğrudan hedef bölgesi`\|`Görsel çapa + ofset`, Z), `profile`: choice (`Saat / Süre`\|`Genel`\|`Sayı`\|`Yüzde`, Z), `offsetX`/`offsetY`/`boxWidth`/`boxHeight`: text (px int), `fallback`: text | `metin` (Z) | Hayır | Windows.Media.Ocr (koyu tema ters çevirme, %2–98 kontrast). `Genel` 1 kare, diğer profiller 3 kare uzlaşma. |
| `screen.pickRegionOcr` *(Faz C)* | Anlık kutudan yazı oku | `profile`: choice (`Saat / Süre`\|`Genel`\|`Sayı`\|`Yüzde`, Z), `fallback`: text | `metin` (Z) | Hayır | Önceden Ekran Hedefi kaydetmeden çalışma anında kullanıcıya kutu çizdirip OCR okur. |
| `screenshot.save` | Ekran görüntüsü al | `target`: choice (`pencere`\|`tüm ekran`, vars. `pencere`), `folder`: folder (Z), `name`: text (vars. `{{tarih}}_{{saat}}`) | `görüntü` (Z, `.png` tam yolu) | `pencere` için Evet | Korunan klasörlere yazmaz. Çakışmada `(2).png` ekler. Simge durumundaki pencereden alamaz. |
| `PointClick` | Noktaya tıkla | `Visual` (Z, tek nokta `[0..1]`, `Button`: `Left`\|`Right`) | — | Evet (`Windows`) | Göreli UIA çapa + görüntü yama doğrulamasıyla tıklar; ön plan izni gerekir. |
| `PointDrag` | Fareyle sürükle / çiz | `Visual` (Z, 2–256 nokta) | — | Evet (`Windows`) | Çapa içinde göreli çok noktalı sürükleme; ön plan izni gerekir. |

### 4.4. `Pencereler`

| Kimlik (`Kind` / `id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `FocusWindow` | Pencereyi öne getir | `Element` (Window) | — | Evet (`Windows`) | Ön plan izni gerekir (`ForegroundAllowedExplicitly`). |
| `window.arrange` | Pencereleri yerleştir | `mode`: choice (`iki pencere`\|`sol yarı`\|`sağ yarı`\|`tam ekran`\|`ortada %70`), `window1`: window (`ana`\|binding), `window2`: window (`iki pencere` için Z, `window1 != window2`), `ratio`: int (30–70, vars. 50) | — | Evet | Monitör çalışma alanına 8 px toleransla yerleştirir; geri okuyarak doğrular. |
| `window.state` | Pencere durumunu değiştir | `window`: window (Z, `ana`\|binding), `state`: choice (`küçült`\|`büyüt`\|`normal`\|`üstte tut`\|`üstte tutmayı bırak`, Z) | — | Evet | N'nin kendi penceresine dokunmaz; ~1 sn geri okuma yapar. |
| `window.returnPrevious` *(Yeni)* | Önceki pencereye dön | — | — | Hayır | Makro başlamadan önce odakta olan pencereye geri döner (yalnız makro çalıştırıcısı içinde desteklenir). |
| `window.close` | Pencereyi kapat | `window`: window (Z, `ana`\|binding) | — | Evet | Zorla öldürmez (UIA Close / `WM_CLOSE`). 3 sn bekler; kaydetme sorusu yüzünden kapanmazsa yumuşak `Uncertain` ile makro devam eder. |
| `layout.save` | Pencere düzenini kaydet | `name`: text (Z, 1–64), `entries`: layout JSON (Z, 1–16 pencere) | — | Evet | Oransal pencere geometrilerini adımın kendi JSON'unda saklar (harici dosya yok). Simge durumu/N penceresi hariç. |
| `layout.apply` | Pencere düzenini uygula | `name`: layoutName (Z, 1–64), `launchMissing`: choice (`hayır`\|`evet`) | — | Evet | Aynı makrodaki `layout.save` kaydını uygular; eksikse `launchMissing="evet"` ile açıp 15 sn bekler. |
| `desktop.switch` *(15 kayıp)* | Sanal masaüstüne geç | `index`: choice (`"1"`..`"9"`, Z) | — | Hayır | `VirtualDesktops` kayıt defterinden delta hesaplayıp `Ctrl+Win+Left/Right` gönderir. |
| `InvokeElement` | Öğeye tıkla / çalıştır | `Element` (Z) | — | Evet (UIA/CDP) | Düğme/bağlantı tetikler (`Method` ayarına uyar). |
| `ContextMenu` | Öğeye sağ tıkla | `Element` (Z) | — | Evet (`Windows`) | Ön plan izni gerekir. |
| `context.action` *(Paket 2)* | Sağ tık eylemi çalıştır | `menuPath`: text (ör. `7-Zip > Buraya ayıkla`), `acceleratorKey`: text (ör. `Ctrl+C`), `shellVerb`: text (ör. `open`, `properties`), `strategy`: choice (`Otomatik`\|`Menüden tıkla`\|`Doğrudan kısayol`\|`Explorer komutu`, Z) | — | Hayır | En az bir hedef alanı zorunlu. 3 kademeli yürütme: (1a) `acceleratorKey` ile menüsüz doğrudan kısayol, (1b) Explorer'da seçili öğeye `Shell.Application` + `ProcessStartInfo.Verb` (panoyu kirletmez), (2) sağ tık menüsünü UIA3 ile açıp `>` ayraçlı alt menü yolunu tetikler ve hatada temiz `Esc` ile kapatır. Tam ekran D3D oyun korumalı. |
| `SelectItem` | Öğeyi seç | `Element` (Z) | — | Evet (UIA/CDP) | Liste/sekme öğesi seçimi. |
| `ToggleOn` / `ToggleOff` | İşaretle / aç · kaldır / kapat | `Element` (Z) | — | Evet (UIA/CDP) | CheckBox/Switch durumunu ayarlar. |
| `Expand` / `Collapse` | Menüyü / dalı aç · kapat | `Element` (Z) | — | Evet (UIA/CDP) | Açılır menü/ağaç düğümü kontrolü. |
| `SetRangeValue` | Sayısal değeri ayarla | `Element` (Z), `step.Text` (Z, Invariant double) | — | Evet (UIA/CDP) | Slider/Spinner değeri. |
| `ScrollIntoView` | Öğeyi görünür alana kaydır | `Element` (Z) | — | Evet (UIA/CDP) | Öğeyi kaydırarak görünür yapar. |
| `FocusElement` | Klavye odağını öğeye taşı | `Element` (Z) | — | Evet (UIA/CDP) | Ön plan izni gerekir. |
| `AcceptDialog` / `DismissDialog` | Diyaloğu onayla / iptal et | — | — | Evet *(yalnız Electron)* | `Windows` makrosunda geçersizdir. |

### 4.5. `Klavye`

| Kimlik (`Kind` / `id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `SendShortcut` | Kısayol gönder | `step.Text` (Z, ör. `Ctrl+S`, `Ctrl+Shift+Delete`, 1–4 parça) | — | Evet (`Windows`/CDP) | Ön plan izni gerekir. `Alt+F4`, `Alt+Tab`, `Alt+Esc`, `Ctrl+Alt+Delete` engellidir; Win tuşu desteklenmez (bunun için `shell.shortcut`). |
| `TypeText` | Metin yaz | `step.Text` (Unicode, `\n` → Enter) | — | Evet (`Windows`/CDP) | Ön plan izni gerekir; parola alanına göndermez. |
| `ReadSelection` | Seçili metni oku | `Element` (Z) | `metin` (Z) | Evet (`Windows`) | Ön plan izni gerekir; `Output` boşsa taslak hazır sayılmaz. |
| `ReplaceSelection` | Seçili metni değiştir | `step.Text` (Z, boş olamaz) | — | Evet (`Windows`) | Seçim okunamazsa gönderim yapmaz; ön plan izni gerekir. |
| `SetText` | Alan metnini değiştir | `Element` (Z), `step.Text` (Z) | — | Evet (UIA/CDP) | Arka plan UIA `ValuePattern` desteklerse odak çalmadan yazar. |
| `AppendText` | Sonuna metin ekle | `Element` (Z), `step.Text` (Z) | — | Evet (UIA/CDP) | Alanın sonuna ekler. |
| `ClearText` | Metin alanını temizle | `Element` (Z) | — | Evet (UIA/CDP) | Metin alanını boşaltır. |
| `shell.shortcut` | Windows kabuk kısayolu gönder | `key`: choice (`hizliayarlar`, `bildirimler`, `pano`, `masaustu`, `gorevgorunumu`, `sonrakimasaustu`, `oncekimasaustu`, `yenimasaustu`, `masaustunukapat`, `ekranalintisi`, `dosyagezgini`, `dikte`, `emoji`, `calistir`, `ayarlar`, `arama`, `kucult`, `sescikisi`, `yayinla`, `monitoreatsol`, `monitoreatsag`, `yaslasol`, `yaslasag`, Z) | — | Hayır | `Win+*` sistem kısayollarını tetikler (`SendShortcut`'ın Win kısıtını aşmak için). |

### 4.6. `Değişkenler`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `var.set` | Değişken oluştur / değiştir | `name`: text (Z, `NameOk`), `value`: text | *(değişken `name`)* | Hayır | Yeniden atanabilir; dal/döngü dışına değer taşımak için önce burada başlat. |
| `var.add` | Sayacı artır | `name`: text (Z, `NameOk`), `amount`: text (vars. `"1"`, negatif olabilir) | *(değişken `name`)* | Hayır | Değişken yoksa 0 sayar; Türkçe sayı motoru kullanır (`tr-TR` formatında yazar). |
| `math.eval` | Matematik ifadesi hesapla | `expression`: text (Z, ≤256 krk) | `sonuç` (Z) | Hayır | `+ - * / % ( )`; sıfıra bölme hatadır. Bkz. §2.3. |

### 4.7. `Metin`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `text.template` | Metin şablonu oluştur | `template`: text | `metin` (Z) | Hayır | `{{...}}` yer tutucularını birleştirip çıktı üretir. |
| `text.clean` | Metni temizle | `value`: text, `mode`: choice (`satırları birleştir`\|`fazla boşluk`\|`satır sonu tireyi birleştir`\|`hepsi`, Z) | `metin` (Z) | Hayır | Paragraf boş satırlarını koruyarak satır sonlarını/boşlukları/tireleri temizler. |
| `text.replace` | Metinde bul ve değiştir | `value`: text, `find`: text (Z), `replace`: text, `ignoreCase`: choice (`evet`\|`hayır`), `all`: choice (`evet`\|`hayır`) | `metin` (Z) | Hayır | `tr-TR` kültür kurallarıyla bul/değiştir. |
| `text.parse` | Metinden veri çıkar | `input`: text (Z), `mode`: choice (`Süre → kalan saniye`\|`Süre → saniye (ilk)`\|`Süre → saniye (son)`\|`Sayı`\|`Regex`\|`İki metin arası`, Z), `pattern`: text, `endPattern`: text, `fallback`: text | `değer` (Z) | Hayır | Bulunamazsa `fallback` boş değilse onu döner, yoksa hata. `Regex` grup 1'i öncelikler. |
| `text.toTable` | Metni tabloya dönüştür | `value`: text, `delimiter`: choice (`otomatik`\|`;`\|`,`\|`sekme`\|`boşluk`), `header`: choice (`evet`\|`hayır`) | `tablo` (Z) | Hayır | Tırnaklı alanları çözer; çıktı satır sonu `\n`, sütun ayracı `\t`. |

### 4.8. `Soru ve Bildirim`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `ask.text` | Kullanıcıdan metin sor | `soru`: text, `varsayılan`: text | `yanıt` (Z) | Hayır | Beklerken step timeout askıya alınır; Vazgeç → `Stopped`. |
| `ask.choice` | Kullanıcıya seçenek sor | `soru`: text, `seçenekler`: text (satır başına bir, en az 1) | `seçim` (Z) | Hayır | ComboBox penceresi; Vazgeç → `Stopped`. |
| `notify.show` | Bildirim kartı göster | `başlık`: text, `metin`: text | — | Hayır | Odak çalmayan 4 sn'lik toast (`WS_EX_NOACTIVATE`). |
| `overlay.show` | Ekranda büyük uyarı göster | `text`: text (Z, ≤200), `seconds`: int (1–30, vars. 3), `size`: choice (`küçük`\|`büyük`\|`çok büyük`), `position`: choice (`orta`\|`üst`\|`alt`\|`sağ alt`) | — | Hayır | Tıklama geçiren (`WS_EX_TRANSPARENT`), odak çalmayan, aynı anda tek pencere (`sağ alt` seçilirse `ShowCornerPill` kullanır). |
| `speech.say` | Metni sesli oku | `text`: text (Z, ≤5000), `voice`: text (boşsa Türkçe `41F`), `rate`: int (−5..5, vars. 0) | — | Hayır | SAPI.SpVoice; bitene kadar bekler, iptalde susturur. Dış timeout genişletilmiştir. |

### 4.9. `Windows Clipboard` & `Multi-Clipboard (1–6)`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `clipboard.read` | Pano metnini oku | — | `pano` (Z) | Hayır | Düz metin yoksa hata verir; öncesinde `IfBegin [pano] boşsa` kullan. |
| `clipboard.setText` | Windows panosuna metin veya dosya koy | `mode`: choice (`Metin / Değişken`\|`Dosya (Ctrl+V ile yapıştır)`), `text`: text | — | Hayır | Boş string panoyu temizler. Dosya modunda `SetFileDropList` ile `Ctrl+V` yapıştırılabilir dosya koyar. `Stash` izlemesiyle uyumlu. |
| `clipboard.save` | Panoyu geçici sakla | — | — | Hayır | Tüm pano biçimlerini (≤32 MB) yalnız bu koşunun belleğine saklar. |
| `clipboard.restore` | Saklanan panoyu geri yükle | — | — | Hayır | Koşu dışında pano değişmediyse geri yazar; değiştiyse dokunmadan `Verified` döner. |
| `clipboard.clear` | Panoyu temizle | — | — | Hayır | 3 denemeyle panoyu boşaltır ve format sayısının 0 olduğunu doğrular. |
| `clipboard.slotSetText` *(Yeni / Genişletildi)* | Yuvaya metin, görsel veya dosya kaydet | `slot`: int (`1..6`, Z), `contentKind`: choice (`Metin / Değişken`\|`Görsel dosyası (PNG/JPG)`\|`Dosya / Klasör`), `text`: text (Z) | — | Hayır | Metin/`{{değişken}}`, görsel dosyası veya dosya/klasör yolunu kalıcı 1–6 yuvasına kaydeder. |
| `clipboard.slotCopy` | Seçili içeriği yuvaya kopyala | `slot`: int (`1..6`, Z) | — | Hayır | Seçili metin/görseli panoya ve yuvaya kopyalar. |
| `clipboard.slotCaptureCurrent` | Panodakini yuvaya al | `slot`: int (`1..6`, Z) | — | Hayır | Mevcut Windows panosu içeriğini belirtilen yuvaya aktarır. |
| `clipboard.slotPaste` | Yuvadaki içeriği yapıştır | `slot`: int (`1..6`, Z) | — | Hayır | Yuvadaki içeriği mevcut öndeki pencereye yapıştırır. |
| `clipboard.slotLoad` | Yuvayı panoya yükle | `slot`: int (`1..6`, Z) | — | Hayır | Yuvadaki içeriği Windows panosuna yükler (yapıştırmaz). |
| `clipboard.slotClear` | Pano yuvasını temizle | `slot`: int (`1..6`, Z) | — | Hayır | Tek yuvayı siler. |
| `clipboard.clearAll` | Tüm pano yuvalarını temizle | — | — | Hayır | 6 yuvanın tamamını temizler. |
| `clipboard.openLayer` | Pano modunu aç | `mode`: choice (`copy`\|`paste`\|`delete`, Z) | — | Hayır | Çoklu Pano (1–6) seçici arayüzünü belirtilen modda açar. |

### 4.10. `Dosyalar`

> **Güvenlik Kuralı:** `file.recycle`, `file.move` (kaynak), `file.rename` (kaynak), `file.copy`/`move` (`ifExists="üzerine yaz"`) ve `screenshot.save` korunan yollara dokunamaz: sürücü kökü, `Windows`, `ProgramFiles`, `ProgramFilesX86`, `UserProfile` kökü, `AppContext.BaseDirectory`, `%LOCALAPPDATA%\CustomTouchpad` ve hedefi korunan/çözülemeyen symlink/junction (hedefi null olan OneDrive yer tutucuları serbesttir). Tüm yollar **tam ve jokersiz** (`*`, `?`, `\0` ve ADS `:` yok) olmalıdır.

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `file.readText` *(Faz C)* | Dosyadan metin oku | `path`: path (Z), `fallback`: text | `metin` (Z) | Hayır | UTF-8 metin dosyasını okur; yoksa/okunamazsa `fallback` doluysa onu döner, yoksa hata. |
| `file.appendText` | Dosyaya metin ekle | `path`: file (Z, `.txt`/`.md`/`.csv`), `text`: text | — | Hayır | **Faz C:** `.txt`, `.md` ve `.csv` destekler; eksik **üst klasörü otomatik oluşturur**. UTF-8 (BOM'suz) + satır sonu ekler. |
| `folder.create` *(Faz C)* | Klasör oluştur | `path`: folder (Z) | `klasor` (Z, tam yol) | Hayır | İç içe eksik klasörleri oluşturur (`idempotent`; varsa hata vermez). |
| `file.info` *(Faz C)* | Dosya / yol bilgisi oku | `path`: path (Z), `field`: choice (`var_mi`\|`boyut_mb`\|`dosya_adi`\|`uzanti`\|`klasor`, Z) | `bilgi` (Z) | Hayır | `var_mi`: `"evet"`/`"hayır"`; `boyut_mb`: ondalık MB string; `dosya_adi`: ad+uzantı; `uzanti`: `.pdf` vb.; `klasor`: üst klasör yolu. |
| `file.copy` | Dosya veya klasör kopyala | `source`: path (Z), `targetFolder`: folder (Z), `newName`: text, `ifExists`: choice (`yeni ad ver`\|`üzerine yaz`\|`dur`) | `dosya` (Z, hedef yol) | Hayır | Bağlantı klasörünü kopyalamaz. `yeni ad ver` → `(2)` ekler. |
| `file.move` | Dosya veya klasör taşı | `source`: path (Z), `targetFolder`: folder (Z), `newName`: text, `ifExists`: choice (`yeni ad ver`\|`üzerine yaz`\|`dur`) | `dosya` (Z, hedef yol) | Hayır | Kendi içine taşınamaz; korunan kaynaktan taşımaz. |
| `file.rename` | Dosya veya klasörü yeniden adlandır | `path`: path (Z), `newName`: text (Z, yol ayırıcı yasak) | `dosya` (Z, yeni yol) | Hayır | Hedefte aynı ad varsa hata verir. |
| `file.recycle` | Geri Dönüşüm Kutusu'na gönder | `path`: path (Z) | — | Hayır | Kalıcı silmez (`SHFileOperation` + `FOF_ALLOWUNDO`); korunan yollara izin vermez. |
| `file.newest` *(Genişletildi)* | Dosya bul (filtreli) | `folder`: folder (Z), `pattern`: text (ör. `*.pdf;*.md`), `nameContains`: text (ops.), `sortBy`: choice (`En yeni`\|`En eski`\|`En büyük`\|`En küçük`), `maxAge`: text (ör. `30m`, `2h`, `5d`), `includeSubfolders`: choice (`hayır`\|`evet`) | `dosya` (Z, tam yol) | Hayır | 0 bayt ve `.crdownload`/`.part`/`.tmp` dosyalarını eler. `pattern` yol ayırıcı içeremez; sonuç değişken olarak `file.open`/`clipboard.setText`/`clipboard.slotSetText` ile bağlanabilir. |
| `file.open` | Dosyayı aç | `path`: path (Z), `with`: exe (ops., tam `.exe` yolu) | — | Hayır | Varsayılan uygulama veya belirtilen `.exe` ile açar. |
| `open.folder` | Windows özel klasörü aç | `folder`: choice (`indirilenler`\|`belgeler`\|`resimler`\|`masaustu`\|`geridonusum`\|`baslangic`\|`ekrangoruntuleri`, Z) | — | Hayır | `shell:*` klasörlerini Gezgin'de açar. |

### 4.11. `Web`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `web.openUrl` *(Faz C)* | Web adresi aç | `url`: text (Z, `http://` veya `https://`), `browser`: text (ops., boşsa varsayılan) | — | Hayır | **`{q}` zorunluluğu yoktur**; doğrudan verilen URL'yi açar. |
| `web.search` | Web'de arama yap | `text`: text (≤1500), `site`: choice (`Google`\|`Google Akademik`\|`Vikipedi (tr)`\|`TDK Sözlük`\|`özel adres`), `customUrl`: text (`özel adres` için **`{q}` zorunlu**, `http/https`) | — | Hayır | Aranacak metni `Uri.EscapeDataString` ile `{q}` içine koyar. |
| `web.pageInfo` | Tarayıcı başlık ve adresini oku | — | `başlık` (Z) + yan **`adres`** (`başlık2` → `adres2`; özel ad `x` → `x_adres`) | Evet (Edge/Chrome/Firefox) | UIA `Document` ValuePattern'inden (8 sn) gerçek URL okur; tahmin etmez. |

### 4.12. `Office` *(8 kayıtlı komut — COM Otomasyon)*

> **Ortak Kritik Not:** Tüm `office.*` komutları yalnızca **açık ve yönetici olmayan** (aynı bütünlük düzeyindeki) Office örneğine `GetActiveObject` ile bağlanır; yeni uygulama açmaz. STA iş parçacığında 15 sn timeout ile çalışır. Düzenleme modundaysa (ör. Excel hücresi aktif yazılıyor) `Failed` döner.

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `office.ppt.start` | PowerPoint sunusunu başlat | — | — | Hayır | Açık sunuda `SlideShowSettings.Run()`; pencere açıldıysa `Verified`. |
| `office.ppt.next` | Sonraki slayta geç | — | — | Hayır | Çalışan slayt gösterisinde `Next()`; pozisyon değiştiyse `Verified`, animasyonsa `Dispatched`. |
| `office.ppt.previous` | Önceki slayta geç | — | — | Hayır | Çalışan slayt gösterisinde `Previous()`. |
| `office.ppt.end` | PowerPoint sunusunu bitir | — | — | Hayır | `SlideShowWindows[1].View.Exit()`. |
| `office.excel.writeCell` | Excel etkin hücreye yaz | `text`: text (Z) | — | Hayır | Formül enjeksiyon koruması: `=` ile başlıyorsa başına `'` ekler. Geri okur (`Verified`). |
| `office.excel.runMacro` | Excel makrosu çalıştır | `name`: text (Z, `^[A-Za-z0-9_.!]{1,128}$`) | — | Hayır | `app.Run(name)` çağırır (`Dispatched`). |
| `office.word.insertText` | Word belgesine metin ekle | `text`: text (Z) | — | Hayır | `app.Selection.TypeText(text)` (`Dispatched`). |
| `office.save` | Etkin Office belgesini kaydet | `app`: choice (`word`\|`excel`\|`powerpoint`, Z) | — | Hayır | Hiç kaydedilmemiş (yolu boş) belgede hata verir; `Saved=true` doğrular. |

### 4.13. `Ses ve Medya`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `audio.setSystemVolume` | Sistem ses düzeyini ayarla | `level`: int (`0–100`, Z) | — | Hayır | Varsayılan çıkış sesini ayarlar. |
| `audio.toggleSystemMute` | Sistem sesini kapat / aç | — | — | Hayır | Varsayılan çıkışı sessize alır/açar (toggle). |
| `audio.setAppVolume` | Uygulama ses düzeyini ayarla | `app`: text (Z, ör. `spotify`, `discord`; `.exe` kırpılır), `level`: int (`0–100`, Z) | — | Hayır | Etkin ses oturumu gerektirir. |
| `audio.toggleAppMute` *(15 kayıp)* | Uygulama sesini kapat / aç | `app`: text (Z, süreç adı) | — | Hayır | Belirtilen uygulamanın Core Audio oturumunu sessize alır/açar. |
| `audio.adjustAppVolume` | Uygulama sesini göreli değiştir | `app`: text (ops., `auto_active`, `spotify`, `browser`…), `delta`: int (`-50..50`, Z) | — | Hayır | Mevcut düzeye göre `+/-` değiştirir. |
| `audio.duckApp` | Uygulama sesini anlık kıs / geri al | `app`: text (ops.), `level`: int (`0–50`, vars. 15) | — | Hayır | İlk çağrıda kaydedip kısar; ikinci çağrıda (elle değişmediyse) eski sese döndürür. |
| `audio.micMute` | Mikrofonu kapat / aç | `state`: choice (`sessiz`\|`açık`\|`değiştir`, vars. `sessiz`) | — | Hayır | Console + Communications mikrofonlarını ayarlar; geri okur (tutmazsa `Uncertain`). |
| `audio.adjustMicVolume` *(Yeni)* | Mikrofon sesini göreli değiştir | `delta`: int (`-50..50`, Z, ör. `5` veya `-5`) | — | Hayır | Varsayılan mikrofon giriş düzeyini yüzde olarak artırır/azaltır (odak çalmaz). |
| `audio.setOutputDevice` | Varsayılan ses çıkışını seç | `deviceName`: device (Z, tam ad eşleşmesi) | — | Hayır | Tekil eşleşme gerekir; 3 rolü de ayarlar ve geri okur. |
| `state.save` | Ses ve parlaklık durumunu kaydet | `name`: text (≤64, vars. `önceki`) | — | Hayır | Sistem sesi, sessiz, mikrofon ve parlaklığı bellekte saklar (maks 32, uygulama ömrünce). |
| `state.restore` | Ses ve parlaklık durumunu geri yükle | `name`: text (≤64, vars. `önceki`) | — | Hayır | Kayıtlı alanları geri yükler; en az 1 alan başarısızsa uyarır. |
| `media.playPause` | Medyayı oynat / duraklat | `app`: text (ops., boşsa aktif oturum) | — | Hayır | GSMTC oturumu; otomatik modda oturum yoksa medya tuşu gönderir. |
| `media.next` / `media.previous` / `media.stop` | Sonraki / Önceki parça / Durdur | `app`: text (ops.) | — | Hayır | Toplantı makrolarında toggle yerine `media.stop` tercih edilir. |
| `media.seek` | Medyayı ileri / geri sar | `seconds`: int (`-300..300`, Z), `app`: text (ops.) | — | Hayır | Yalnız `IsPlaybackPositionEnabled` oturumlarda çalışır. |
| `media.nowPlaying` | Çalan medya bilgisini oku | `app`: text (ops.) | *(yalnız `Message`)* | Hayır | `"Sanatçı — Başlık"` metnini adım mesajında döner (`step.Output` yazmaz). |
| `media.likeSpotify` | Spotify şarkıyı beğen | — | — | Hayır | Kısa süreli Spotify odağı + `Alt+Shift+B` + odak iadesi. Tam ekran oyunda çalışmaz. |
| `sound.play` / `sound.stop` | Ses efekti çal / durdur | `sound`: choice (kütüphane ses adları, Z) | — | Hayır | Yayın açıksa VB-Cable'a da gider. |
| `sound.stopAll` | Tüm ses efektlerini durdur | — | — | Hayır | Çalan tüm ses tahtası örneklerini durdurur. |

### 4.14. `Sistem ve Güç`

| Kimlik (`id`) | Türkçe Başlık | Parametreler | Çıktı | Hedef Pencere? | Kısa Mantık & Kritik Not |
|---|---|---|---|---|---|
| `open.app` | Uygulama başlat | `path`: file (Z, tam `.exe` yolu), `args`: text | — | Hayır | `.exe` dışını reddeder. |
| `open.settings` | Windows ayar sayfasını aç | `page`: choice (`ana`, `ekran`, `gecemodu`, `ses`, `bluetooth`, `wifi`, `pil`, `guc`, `bildirimler`, `odak`, `kisisellestirme`, `uygulamalar`, `guncelleme`, `depolama`, Z) | — | Hayır | `ms-settings:*` açar. |
| `script.powershell` | PowerShell betiği çalıştır | `script`: script (Z, **`{{}}` yasak**), `timeoutSec`: int (1–600, vars. 30), `window`: choice (`gizli`\|`görünür`) | `çıktı` (Z, stdout ≤64 KB) | Hayır | Değişkenler `$ad` / `$N['ad']` ile okunur; bkz. §2.3. |
| `display.externalBrightness` | Ekran parlaklığını ayarla | `level`: int (`0–100`, Z) | — | Hayır | DDC/CI destekleyen harici monitörlerde çalışır. |
| `display.project` | Ekran yansıtma düzenini değiştir | `mode`: choice (`dahili`\|`kopya`\|`genislet`\|`harici`, Z) | — | Hayır | `SetDisplayConfig` (`Win+P`). Harici ekran yoksa hata döner. |
| `theme.setMode` | Açık / koyu tema değiştir | `mode`: choice (`koyu`\|`acik`\|`degistir`, Z), `scope`: choice (`ikisi`\|`uygulamalar`\|`sistem`) | — | Hayır | Kayıt defteri `Personalize` anahtarını günceller. |
| `radio.set` | Wi-Fi / Bluetooth aç veya kapat | `kind`: choice (`wifi`\|`bluetooth`, Z), `state`: choice (`ac`\|`kapat`\|`degistir`, Z) | — | Hayır | WinRT `Windows.Devices.Radios`. |
| `power.keepAwake` | Bilgisayarı uyanık tut | `mode`: choice (`ac`\|`kapat`\|`degistir`, Z) | — | Hayır | `SetThreadExecutionState` (sistem + ekran). |
| `power.setScheme` | Güç planını değiştir | `plan`: choice (`dengeli`\|`yuksek`\|`tasarruf`, Z) | — | Hayır | Etkin Windows güç planını değiştirir. |
| `power.shutdown` | Bilgisayarı kapat / yeniden başlat | `action`: choice (`kapat`\|`yeniden başlat`\|`oturumu kapat`, Z), `delayMin`: int (`0–1440`) | — | Hayır | **`oturumu kapat` ile `delayMin > 0` yasaktır.** |
| `power.cancelShutdown` | Zamanlanmış kapatmayı iptal et | — | — | Hayır | `shutdown.exe /a`; bekleyen kapatma yoksa (`1116`) yine `Verified` döner. |
| `system.monitorOff` | Ekranı kapat | — | — | Hayır | `SC_MONITORPOWER=2`. |
| `system.lock` | Bilgisayarı kilitle | — | — | Hayır | `LockWorkStation()`. |
| `app.pauseMode` *(Yeni)* | CustomTouchpad duraklat / uyandır | `action`: choice (`değiştir`\|`duraklat`\|`uyandır`) | — | Hayır | Uygulamanın `CalismaModu` durumunu değiştirir ve mod rozetini gösterir. Yerleşik makro: `builtin-app-toggle-pause`. |
| `app.gestureMode` *(Yeni)* | Jest çizim modunu aç (Hibrit) | — | — | Hayır | Hibrit Çerçeve modunda tek seferlik şekil çizimini (`HybridEngine.ArmOneShotDraw`) silahlandırır. Yerleşik makro: `builtin-hybrid-gesture-mode`. |
| `system.sleep` | Bilgisayarı uyut | — | — | Hayır | `SetSuspendState(false, false, false)`. |

### 4.15. Halka Menü (Radial Menu) Bağlam & Yapılandırma Özeti

`menu.show` komutu ve isteğe bağlı donanım/klavye tetikleyicileri üzerinden açılan 8'li sabit pusula menüsü (`RadialMenuEngine.cs` / `RadialMenuController.cs`) aşağıdaki yerleşim ve `ayarlar.json` alanlarıyla yapılandırılır:

| Konu / Alan | Tip / Değerler | Varsayılan | Açıklama & Kısıt |
|---|---|---|---|
| `CompassSlot` ana yönler (`0, 2, 4, 6`) | K (`North`), D (`East`), G (`South`), B (`West`) | — | Sabit küresel/sistem makroları için kas hafızası çapaları (sabitlenen slotlar önce yerleşir). |
| `CompassSlot` ara yönler (`1, 3, 5, 7`) | KD (`NorthEast`), GD (`SouthEast`), GB (`SouthWest`), KB (`NorthWest`) | — | Aktif uygulama bağlam makroları (`ForegroundApplication` / sınıf eşleşmesi). Öz-dışlama: yalnız `menu.show` içeren makrolar listelenmez. |
| `halka_menu_tetik` | `null`/`"Kapali"` \| `"XButton1"` \| `"XButton2"` \| `"Oem3"` \| `"Alt+Oem3"` \| `"CapsLock"` | `null` (`"Kapali"`) | JSON'da `WhenWritingDefault`. Klavye kancası (`WH_KEYBOARD_LL`) yalnız klavye tetikleyicisi seçilince başlatılır. |
| `halka_menu_geri_ileri_koru` | `bool` | `false` | `XButton1`/`XButton2` kısa dokunuşta geri/ileri işlevini enjeksiyon (`CTPD`) ile korur. |
| `halka_menu_slotlar` | `string?[8]` | `null` | Sabitlenmiş makro kimlikleri dizisi (boş/geçersiz ise `null` olarak normalize edilir). |

---

## 5. AI Makro Üretici Anayasası (Anti-Hallucination Kontrol Listesi)

Rastgele bir AI makro JSON'u üretirken **her maddeden** geçmelidir:

1. **Doğru hedefi seç (`System` vs `Windows`):** Makroda UIA öğesi, klavye (`SendShortcut`/`TypeText`/`ReadSelection`/`ReplaceSelection`), görsel çapa (`PointClick`/`PointDrag`), `WaitForNewWindow`, `window.*`, `layout.*`, `web.pageInfo`, `screenshot.save` (`pencere`), veya `elementVisible`/`elementEnabled` **yoksa daima `System` hedefi** (`ExecutionPolicy: "ForegroundForbidden"`, `Element: null`) kullan. Bu adımlardan biri bile varsa `Windows` hedefi gerekir; odak/klavye/fare varsa `ExecutionPolicy: "ForegroundAllowedExplicitly"` zorunludur.
2. **Tüm `SystemCommandCall.args` değerleri STRING olmalıdır:** `{"level":"50"}`, `{"slot":"1"}`, `{"seconds":"10"}`, `{"maxRounds":"20"}`. JSON sayısı (`50`) veya boolean (`true`) yazarsan `SystemCommandCall.TryParse` reddeder. Buna karşılık `MacroLoopSpec.count` (`3`), `MacroTimeLimitSpec.seconds` (`30`) ve `MacroCondition.ignoreCase` (`true`) kendi gerçek JSON tipindedir.
3. **`screen.readText` vs `screen.pickRegionOcr`:** Önceden kaydedilmiş kalıcı bir `templateId` varsa ve makro gözetimsiz/tekrarlı çalışacaksa `screen.readText` kullan. Kullanıcıdan tek seferlik/geçici bir ekran kutusunu çalışma anında okutacaksan (veya henüz Ekran Hedefi yoksa) `screen.pickRegionOcr` kullan.
4. **Süre ve `timeoutMs` birimlerini karıştırma:** `Delay`'de düz tamsayı = **ms** (`"4000"`), değişken/ifade = **`"s:<ifade>"`** (`"s:{{kalan_sn}} + 2"`). `image.wait`'te çıplak değişken `"{{kalan_sn}}"` **45 ms** sanılıp 200 ms'ye kırpılır — **daima `"s:{{kalan_sn}}"` veya `"{{kalan_sn}}sn"`** yaz.
5. **Değişken kapsamı ve dışarı taşıma:** `IfBegin`, `LoopBegin` ve `flow.while` kapsam oluşturur. İçerde oluşturulan `step.Output` dışarıda **okunamaz**. Bir değeri dışarı taşımak için önce `var.set` ile başlangıç değeri tanımla, içerde `var.set` / `var.add` ile güncelle. `step.Output` adları makro genelinde **benzersiz** olmalıdır; `TimeLimitBegin` kapsam değildir. Maks derinlik **3**'tür.
6. **`IfBegin` ve `flow.while` içinde `value` çıplak addır:** `IfBegin` `MacroCondition` JSON (`{"kind":"greater","value":"boyut","arg":"0.5","ignoreCase":true}`), `flow.while` düz `args` (`{"conditionKind":"equals","value":"devam","arg":"evet","maxRounds":"50"}`) kullanır — her ikisinde de `"value":"{{boyut}}"` **YASAK** (`arg` alanında `{{...}}` kullanılabilir). `empty`/`notEmpty` için `pano` güvenlidir.
7. **PowerShell'de `{{}}` YASAK:** `script.powershell` `args.script` içinde değişkenleri her zaman `$ad` veya `$N['ad']` olarak kullan. Ayrılmış PS adlarında (`N`, `env`, `PID`, `HOME`, `true`, `false`, `null`) yalnız `$N['ad']` kullan.
8. **Panoyu kirletiyorsan koru:** Makro panoya `clipboard.setText` veya `clipboard.slotLoad` ile yazıyorsa başına `clipboard.save`, sonuna `clipboard.restore` ekle. Pano okunmadan önce `IfBegin [pano] boşsa` kontrolü koy.
9. **`Delay` vs `image.wait` vs `flow.while`:** Sabit/hesaplanan bekleme için `Delay`; bir UI/görsel durumun gelmesini/gitmesini beklemek için `image.wait` (veya `WaitForElement`/`WaitForText`); her turda okuma + karar + tıklama/yenileme gerekiyorsa `flow.while` (+ `maxRounds` güvenlik tavanı ve gerekirse dışta `TimeLimitBegin`) kullan. Koşulsuz `flow.while` yazma.
10. **URL açma vs arama:** Bilinen bir adresi açmak için `web.openUrl` kullan (`{q}` gerekmez). Arama motoru sorgusu için `web.search` kullan (`site="özel adres"` ise `customUrl` içinde **`{q}` zorunludur**).
11. **Dosya güvenliği ve tekrar kontrolü:** Dosya yazarken `file.appendText` yalnız `.txt`/`.md`/`.csv` kabul eder. `file.recycle`/`file.move`/`file.rename` için tam ve jokersiz yol üret; sistem klasörlerine ve `UserProfile` köküne yönelme. `Repeat > 1` özelliğini toggle (`media.playPause`, `audio.toggle*`), `PointClick` veya `ContextMenu` üzerinde kullanma; tekrar için `LoopBegin` veya `flow.while` kullan.
12. **Olmayan komut/parametre uydurma:** `office.*` komutlarında `open.app` yerine açık Office oturumu gerekir (Excel/Word/PPT açık ve yönetici olmayan). `power.shutdown` ile `action="oturumu kapat"` iken `delayMin` `"0"` olmalıdır. `media.playPause` yerine toplantı/susturma makrolarında deterministik `media.stop` ve `audio.micMute("sessiz")` tercih et. **Faz D bloklarını kullanma.**
13. **Kaydırma, kurtarma ve sağ tık seçimi:** Görsel hedef pencere daraldığı veya aşağıda kaldığı için görünmüyorsa `image.click`/`image.wait`'te `recovery` kullan (`Sadece pencereyi büyüt` veya `Otomatik (büyüt + kaydır)`). Genel sayfa kaydırması için `input.scroll` (UIA öğesi yerine pencere içi tekerlek kaydırması), uygulama sağ tık öğeleri için 3 kademeli `context.action` (mümkünse `acceleratorKey` veya `shellVerb` doldur, yedek olarak `menuPath` ver), kullanıcıya imleç yanında hızlı bağlamsal makro seçtirmek için `menu.show` kullan.

---

## 6. Kanonik Referans Makrolar (Geçerli `System` JSON Şablonları)

### (a) Kısa Günlük Makro (Pano + Metin + Word/Dosya)

```json
{
  "Id": "ref-daily-clip-note",
  "Name": "Panoyu temizle, Word'e ve günlük dosyasına ekle",
  "ExecutionPolicy": "ForegroundForbidden",
  "BringToFrontBeforeRun": false,
  "Target": { "Technology": "System" },
  "Steps": [
    { "Kind": "SystemCommand", "Text": "{\"id\":\"clipboard.save\",\"args\":{}}" },
    { "Kind": "IfBegin", "Text": "{\"kind\":\"empty\",\"value\":\"pano\",\"arg\":\"\",\"ignoreCase\":true}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"notify.show\",\"args\":{\"başlık\":\"Pano boş\",\"metin\":\"Eklenecek metin bulunamadı.\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"flow.stop\",\"args\":{\"mesaj\":\"Pano boş\"}}" },
    { "Kind": "EndIf", "Text": "" },
    { "Kind": "SystemCommand", "Output": "ham", "Text": "{\"id\":\"clipboard.read\",\"args\":{}}" },
    { "Kind": "SystemCommand", "Output": "temiz", "Text": "{\"id\":\"text.clean\",\"args\":{\"value\":\"{{ham}}\",\"mode\":\"hepsi\"}}" },
    { "Kind": "SystemCommand", "Output": "satir", "Text": "{\"id\":\"text.template\",\"args\":{\"template\":\"{{tarih}} {{saat}} — {{temiz}}\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"office.word.insertText\",\"args\":{\"text\":\"{{satir}}\\n\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"file.appendText\",\"args\":{\"path\":\"C:\\\\Users\\\\User\\\\Documents\\\\Gunluk\\\\notlar.md\",\"text\":\"- {{satir}}\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"clipboard.restore\",\"args\":{}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"notify.show\",\"args\":{\"başlık\":\"Kaydedildi\",\"metin\":\"Metin Word'e ve notlar.md dosyasına eklendi.\"}}" }
  ]
}
```
*Doğrulama notu:* Tüm `Output` adları (`ham`, `temiz`, `satir`) üst kapsamda ve benzersiz; `IfBegin` boş pano güvenliğini kullanır (`flow.stop` sonrası `ham` güvenle okunur); `file.appendText` eksik `Gunluk` klasörünü otomatik oluşturur; `office.word.insertText` açık Word gerektirir.

### (b) Uzun Algısal Makro (Hover + OCR + `text.parse` + `flow.while` + Opsiyonel `image.click` + `image.wait`)

*Derinlik:* `TimeLimitBegin` (1) → `flow.while` (2) → `IfBegin` (3) — **maksimum 3 düzey sınırında geçerli**.

```json
{
  "Id": "ref-perceptual-loop",
  "Name": "Süre okuyup bekleyen ve düğmeye tıklayan döngü",
  "ExecutionPolicy": "ForegroundForbidden",
  "BringToFrontBeforeRun": false,
  "Target": { "Technology": "System" },
  "Steps": [
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.set\",\"args\":{\"name\":\"devam\",\"value\":\"evet\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.set\",\"args\":{\"name\":\"tur\",\"value\":\"0\"}}" },
    { "Kind": "TimeLimitBegin", "Text": "{\"seconds\":1800}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"flow.while\",\"args\":{\"conditionKind\":\"equals\",\"value\":\"devam\",\"arg\":\"evet\",\"maxRounds\":\"20\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"mouse.hover\",\"args\":{\"templateId\":\"oynatici-cubuk\",\"mode\":\"Hedef konumu (bölge merkezi)\",\"restoreCursor\":\"Evet\",\"timeoutMs\":\"5000\"}}" },
    { "Kind": "SystemCommand", "Output": "ocr_metin", "Text": "{\"id\":\"screen.readText\",\"args\":{\"templateId\":\"sure-alani\",\"anchorMode\":\"Doğrudan hedef bölgesi\",\"profile\":\"Saat / Süre\",\"fallback\":\"00:00\"}}" },
    { "Kind": "SystemCommand", "Output": "kalan_sn", "Text": "{\"id\":\"text.parse\",\"args\":{\"input\":\"{{ocr_metin}}\",\"mode\":\"Süre → kalan saniye\",\"fallback\":\"0\"}}" },
    { "Kind": "IfBegin", "Text": "{\"kind\":\"greater\",\"value\":\"kalan_sn\",\"arg\":\"0\",\"ignoreCase\":true}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"image.wait\",\"args\":{\"templateId\":\"bitis-rozeti\",\"mode\":\"Görünene kadar\",\"timeoutMs\":\"s:{{kalan_sn}} + 20\"}}" },
    { "Kind": "Else", "Text": "" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.set\",\"args\":{\"name\":\"devam\",\"value\":\"hayır\"}}" },
    { "Kind": "EndIf", "Text": "" },
    { "Kind": "SystemCommand", "Output": "tiklandi", "Text": "{\"id\":\"image.click\",\"args\":{\"templateId\":\"sonraki-dugme\",\"button\":\"Sol\",\"timeoutMs\":\"5000\",\"ifNotFound\":\"atla\"}}" },
    { "Kind": "IfBegin", "Text": "{\"kind\":\"equals\",\"value\":\"tiklandi\",\"arg\":\"hayır\",\"ignoreCase\":true}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"flow.break\",\"args\":{}}" },
    { "Kind": "EndIf", "Text": "" },
    { "Kind": "Delay", "Text": "s:2" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.add\",\"args\":{\"name\":\"tur\",\"amount\":\"1\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"flow.endWhile\",\"args\":{}}" },
    { "Kind": "TimeLimitEnd", "Text": "" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"notify.show\",\"args\":{\"başlık\":\"Tamamlandı\",\"metin\":\"Toplam {{tur}} tur çalıştı.\"}}" }
  ]
}
```
*Doğrulama notu:* `devam` ve `tur` döngüden önce `var.set` ile başlatıldı; `ocr_metin`, `kalan_sn`, `tiklandi` yalnızca döngü içinde kullanılır; `image.wait` değişkeni `s:{{kalan_sn}} + 20` formatında saniye olarak verir. Kayıtlı hedef yoksa `screen.readText` yerine `screen.pickRegionOcr` kullanılabilir.

### (c) Dosya Döngülü Makro (`folder.create` + `LoopBegin(files)` + `file.info` + `IfBegin` + `file.move`)

```json
{
  "Id": "ref-pdf-archive-loop",
  "Name": "Büyük PDF dosyalarını tarihli arşive taşı",
  "ExecutionPolicy": "ForegroundForbidden",
  "BringToFrontBeforeRun": false,
  "Target": { "Technology": "System" },
  "Steps": [
    { "Kind": "SystemCommand", "Output": "arsiv", "Text": "{\"id\":\"folder.create\",\"args\":{\"path\":\"C:\\\\Users\\\\User\\\\Documents\\\\Arsiv\\\\{{tarih}}\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.set\",\"args\":{\"name\":\"tasinan\",\"value\":\"0\"}}" },
    { "Kind": "LoopBegin", "Output": "dosya", "Text": "{\"kind\":\"forEach\",\"source\":\"files\",\"folder\":\"C:\\\\Users\\\\User\\\\Downloads\",\"pattern\":\"*.pdf\"}" },
    { "Kind": "SystemCommand", "Output": "boyut", "Text": "{\"id\":\"file.info\",\"args\":{\"path\":\"{{dosya}}\",\"field\":\"boyut_mb\"}}" },
    { "Kind": "IfBegin", "Text": "{\"kind\":\"greater\",\"value\":\"boyut\",\"arg\":\"0.5\",\"ignoreCase\":true}" },
    { "Kind": "SystemCommand", "Output": "yeni_yol", "Text": "{\"id\":\"file.move\",\"args\":{\"source\":\"{{dosya}}\",\"targetFolder\":\"{{arsiv}}\",\"ifExists\":\"yeni ad ver\"}}" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"var.add\",\"args\":{\"name\":\"tasinan\",\"amount\":\"1\"}}" },
    { "Kind": "EndIf", "Text": "" },
    { "Kind": "LoopEnd", "Text": "" },
    { "Kind": "SystemCommand", "Text": "{\"id\":\"notify.show\",\"args\":{\"başlık\":\"Arşivleme bitti\",\"metin\":\"{{tasinan}} PDF taşındı → {{arsiv}}\"}}" }
  ]
}
```
*Doğrulama notu:* `LoopBegin(files)` 0 bayt ve yarım indirmeleri (`.crdownload`/`.part`/`.tmp`) zaten atlar; `boyut` (`"0.5"` gibi ondalık) Faz A sayı motoruyla güvenle karşılaştırılır; `tasinan` döngü dışında okunabildiği için `var.set` ile önceden açılmıştır.

---

## 7. MCP Sunucusu İçin Çekirdek Araç Tasarımı (6 Araç)

| Araç | Girdi Sözleşmesi | Çıktı Sözleşmesi | Backend Eşlemesi & Güvenlik |
|---|---|---|---|
| `catalog.list` | `{ category?: string, query?: string, technology?: "System"\|"Windows", includeFlowKinds?: bool }` | `{ categories: string[14], blocks: [{ id, kind, category, title, description, params: [{ name, kind, required, choices?, min?, max? }], outputPrefix?, extraOutputs?, requiresWindow, repeatable }] }` | `MacroBlockCatalog` + `SystemCommandRegistry` (+ Faz C metadata). |
| `macro.validate` | `{ definition: AutomationMacroDefinition }` | `{ valid: bool, isReady: bool, errors: [{ stepIndex?, code, message }], warnings: [{ stepIndex?, message }], inferredTechnology, inferredExecutionPolicy, variablesByStep: string[][] }` | `AutomationMacroStore.Validate` / `WindowsMacroStore.Validate` + `MacroFlow.Error` + `LoopBudgetError` + `CallGraphError` + `SystemCommandRegistry.Validate`. Diskte hiçbir şey değiştirmez. |
| `macro.createDraft` | `{ name: string, technology?: "System"\|"Windows", targetId?: string, steps: StepInput[], dryRunValidate?: true }` | `{ macroId, savedPath, status: "ready"\|"draft", validation: ValidateResult }` | Doğrulama geçerse `AutomationMacroStore.Save` / `WindowsMacroStore.Save` ile kaydeder (mevcut atomik `.lock` + hash kontrolünü kullanır; `BringToFront`/`ForegroundAllowedExplicitly` otomatik çıkarsanır ama açıkça raporlanır). |
| `template.list` | `{ group?: "examples"\|"blueprints"\|"all" }` | `{ templates: [{ id, title, category, technology, requiredTarget?, stepsPreview, parameters? }] }` | `MacroBlockExamples.All` + `BlueprintCatalog` (örnek makroları şablon olarak sunar). |
| `macro.list` | `{ technology?: "System"\|"Windows"\|"all", readyOnly?: bool }` | `{ macros: [{ id, name, technology, isReady, stepCount, executionPolicy, targetSummary?, lastModified? }] }` | Kayıtlı depoların (`Definitions`) salt-okunur özeti. |
| `macro.run` | `{ macroId: string, confirmRisky?: bool, timeoutSec?: number }` | `{ runId, status: AutomationStatus, message, steps: [{ number, status, message, sent, alreadySatisfied }], durationMs }` | `WindowsMacroService` / `AutomationMacroRunner.ExecuteAsync` çağırır (tek kabul kapısı & iptal belirteci). **Güvenlik:** `power.shutdown`, `file.recycle`, `script.powershell` içeren makrolarda `confirmRisky=true` yoksa çalıştırmadan onay ister; `CancellationToken` ile iptal edilebilir; `System` ve `Windows` dışında çalışmaz. |

---

## Doğrulanmış Mevcut Kod Gözlemleri (V1.0 Güncellemesi — 2026-12-29)
- Mevcut `AppRuntime.cs` içinde kayıtlı **9** `ISystemCommandProvider`: `MediaSystemProvider` (9), `BlueprintMediaProvider` (5), `OsSystemProvider` (13), `OfficeComProvider` (8), `ClipboardCommandProvider` (8: `clipboard.slotSetText` dahil), `SoundCommandProvider` (3), `ImageMacroProvider` (4: `input.scroll` dahil), `SliderMacroProvider` (1: `slider.set`) ve `ContextActionProvider` (2: `menu.show`, `context.action`) — toplam **53** dış komut + `MacroLocalCommands` altındaki **62** yerel komut (`app.pauseMode`, `app.gestureMode`, `audio.adjustMicVolume`, `window.returnPrevious`, `stopwatch` dahil) = toplam **115 `SystemCommand` kimliği** + **34 yürütülebilir `WindowsStepKind`** (ek olarak `SystemCommand` ve `Unsupported`) eksiksiz haritalanmıştır.
- **Korumalı yerleşik makrolar (`WindowsMacroService`):** `builtin-touchpad-test` (**Touchpad Test**), `builtin-app-toggle-pause` (**Pause / Resume CustomTouchpad**), `builtin-hybrid-gesture-mode` (**Enter Gesture Mode**) ve `builtin-clipboard-mode` (**Clipboard Mode**) — silinemezler, `MacroGroups` içinde kilitli **`Built-in Controls`** (`builtin-controls`) grubunda yer alırlar.
- **Macro Groups (yeni profil alanı):** `ProfileDocument.MacroGroups` ve `MacroGroupAssignments` ile varsayılan 4 grup (`builtin-controls` kilitli, `sound-clips`, `window-app-macros`, `system-script-macros`) yönetilir. Eski `ApplicationClass` / `MacroTemplate` (**App Groups**) arayüzde devre dışı bırakılmış (`DEPRECATED / DEACTIVATED`) ve yalnız eski profiller ile testlerin geriye dönük uyumluluğu için arka planda tutulmaktadır.
- **Hibrit Çerçeve V1.0 varsayılan ölçüleri ve ince şerit ayrımı (`HybridFrameEngine`):** `TopHeightPct = 18.0`, `LeftWidthPct = 14.0`, `RightWidthPct = 14.0`, `K1/K2 = 22% × 28%`, `BottomGapPct = 25.0`. Kenar kaydırma (`Volume` / `Brightness` / `AppAudio` / `DynamicBar`) kalın bloklardan işlevsel olarak ayrılmıştır ve yalnız ince dış şeritlerde tetiklenir (`ThinRailSidePct = 4.5`, `ThinRailTopPct = 5.5`, `ThinRailMaxYPct = 92.0`). `TriggerKind.EdgeHold` ve `EdgeTap (1..3×)` desteklenir.
- **Dinamik Çubuk V1.0 ivmeli `MediaSeek`:** Sekme / gezinme eşiği `98 / 190 ms`; medya sarma eşiği `45 / 75 ms`. `800 ms` yeniden kavrama penceresinde aynı yönde tekrar kaydırma çarpanı artırır (`1× → 2× → 4× → 6×`), yön değişiminde veya süre aşımında anında `1×`'e döner.
- **WebView2 Köprü Manifesti:** `UiBridge/BridgeCommandManifest.cs` toplam **84** komutu tek kaynak olarak tanımlar; `web-ui/src/bridge/manifest.generated.ts` otomatik üretilir (`map.saveMacroGroup`, `map.deleteMacroGroup`, `map.assignMacroGroup` dahil).
- `RealSystemInfo.Foreground()` ve `DesktopMacroLocalHost.ForegroundApp()` `.exe` uzantısına duyarsız tekilleştirilmiştir.
- `image.click` `ifNotFound` (`"hata ver"` \| `"atla"`) parametresi ve `AutomationMacroRunner`'ın `SystemCommand` `outcome.Value` → `values.Set(step.Output, outcome.Value)` bağlaması aktiftir.
- `WindowRecoveryAndScroll.cs` (`WindowGeometryInspector.TryRecoverWindow` ve `ScrollMotionAnalyzer`) `ImageMacroRuntime.FindWithRecoveryAsync` üzerinden `image.click` ve `image.wait` kurtarmasına bağlanmıştır; tam ekran D3D oyun ve örtülü pencere koruması aktiftir.
- `CustomContextMenuOverlay.ShowAtCursor` doğrudan `Program.RadialMenu.ShowToggleAtCursor(filterMode)` yolunu çağırır; Halka Menü `TouchpadClickGuard` üzerinden imleç kilidi ve `CTPD` enjeksiyon filtresiyle çalışır.