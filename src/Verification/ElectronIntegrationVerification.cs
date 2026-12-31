using System.Diagnostics;
using System.Drawing;
using System.Text.Json;

namespace CustomTouchpad.Electron;

internal static partial class ElectronMotorVerification
{
    private static async Task SharedRunnerSuiteAsync()
    {
        int uiaCalls = 0, allowed = 1;
        using var service = new WindowsMacroService(Path.Combine(Root, "shared", "profile.windows.json"),
            () => { Interlocked.Increment(ref uiaCalls); throw new InvalidOperationException("Electron must never fall back to UIA"); }, () => Volatile.Read(ref allowed) != 0);
        var session = await service.AttachElectronAsync(Browser.Endpoint, Browser.Identity.Process, explicitUserConsent: true);
        var target = await service.BindElectronPageAsync(session, Adapter.Page.TargetId);
        AutomationStep A(WindowsStepKind kind, string css, string text = "", int ms = 3000) => new(kind,
            new(AutomationTechnology.Electron, Electron: S(css)), text, ms);
        AutomationMacroDefinition Macro(params AutomationStep[] steps) => new() { Name = "Üretim ortak koşucu", Target = target, Steps = steps.ToList() };
        void StatusOf(AutomationRunResult r, AutomationStatus expected) => Require(r.Status == expected, $"{r.Status}: {r.Message}");
        try
        {
            await Test("Entegrasyon: servis bağlantı, açık targetId, inceleme ve CSS noktası", async () => {
                // The motor suite above deliberately scrolls the document; point inspection needs a viewport point.
                StatusOf(await service.RunAsync(Macro(A(WindowsStepKind.ScrollIntoView, "#input"))), AutomationStatus.Verified);
                var inspection = await service.InspectAsync(target);
                var bounds = await HarnessAsync(Adapter, "bounds", id: "input");
                var point = await service.InspectPointAsync(target, new Point(N(bounds, "x"), N(bounds, "y")));
                Require(inspection.Elements.Count > 0 && point.PointElement?.Selector.Electron?.Css == "#input", "Ortak inceleme/nokta yanlış.");
                var input = inspection.Elements.Single(e => e.Selector.Electron!.Css == "#input");
                var button = inspection.Elements.Single(e => e.Selector.Electron!.Css == "#invoke");
                Require(input.Actions.Contains(WindowsStepKind.SetText) && !input.Actions.Contains(WindowsStepKind.InvokeElement)
                    && button.Actions.Contains(WindowsStepKind.InvokeElement) && !button.Actions.Contains(WindowsStepKind.SetText), "Öğe yetenekleri yanlış.");
                return new { inspection.Notice, count = inspection.Elements.Count, point.PointElement, target };
            });
            await Test("Entegrasyon: ayrı şema kaydet/yükle, SetText Append Clear ve Sent", async () => {
                var plan = Macro(A(WindowsStepKind.SetText, "#input", "üretim"), A(WindowsStepKind.AppendText, "#input", " + ek"),
                    A(WindowsStepKind.WaitForText, "#input", "üretim + ek"), A(WindowsStepKind.ClearText, "#input"));
                service.Save(plan);
                var stored = new AutomationMacroStore(service.ElectronStorePath); Require(stored.Error == null, stored.Error ?? "");
                var r = await service.RunAsync(stored.Definitions.Single(d => d.Id == plan.Id)); StatusOf(r, AutomationStatus.Verified);
                Require(r.Steps.Count == 4 && r.Steps[0].Sent && r.Steps[1].Sent && !r.Steps[2].Sent && r.Steps[3].Sent && V(await Read(), "input") == "", "Sent veya geri okuma yanlış.");
                return r;
            });
            await Test("Entegrasyon: koşulsuz tıklama Dispatched, sonuç koşulu Verified", async () => {
                var dispatched = await service.RunAsync(Macro(A(WindowsStepKind.InvokeElement, "#invoke"))); StatusOf(dispatched, AutomationStatus.Dispatched);
                var verified = await service.RunAsync(Macro(A(WindowsStepKind.InvokeElement, "#invoke") with {
                    After = new(new(AutomationTechnology.Electron, Electron: S("#status")), "çalıştı") }));
                StatusOf(verified, AutomationStatus.Verified); Require(dispatched.Steps.Single().Sent && verified.Steps.Single().Sent, "Tıklama gönderim bilgisi kayboldu.");
                return new { dispatched, verified };
            });
            await Test("Entegrasyon: bilinçli Delay kendi süresini tamamlar", async () => {
                var watch = Stopwatch.StartNew(); var r = await service.RunAsync(Macro(A(WindowsStepKind.Delay, "#input", "250", 100)));
                StatusOf(r, AutomationStatus.Verified); Require(watch.ElapsedMilliseconds >= 245 && !r.Steps.Single().Sent, "Delay sınırı veya gönderim yanlış."); return new { r, elapsed = watch.ElapsedMilliseconds };
            });
            await Test("Entegrasyon: diyalog adımları seçicisiz şemadan ortak koşucuya, metin koruması ve Sent", async () => {
                var inspection = await service.InspectAsync(target);
                var radio = inspection.Elements.Single(e => e.Selector.Electron!.Css == "#plan-a");
                var clickable = inspection.Elements.Single(e => e.Selector.Electron!.Role == "clickable" && e.Name == "Web arama");
                Require(radio.Actions.Contains(WindowsStepKind.SelectItem) && radio.Actions.Contains(WindowsStepKind.ToggleOn)
                    && !radio.Actions.Contains(WindowsStepKind.ToggleOff) && clickable.Actions.Contains(WindowsStepKind.InvokeElement), "Yeni rol yetenekleri yanlış.");
                var plan = Macro(A(WindowsStepKind.InvokeElement, "#confirm-btn"), new(WindowsStepKind.DismissDialog, null, "Silinsin", 2000),
                    A(WindowsStepKind.WaitForText, "#confirm-out", "hayır"), A(WindowsStepKind.InvokeElement, "#confirm-btn"),
                    new(WindowsStepKind.AcceptDialog, null, "Silinsin", 2000), A(WindowsStepKind.WaitForText, "#confirm-out", "evet"));
                service.Save(plan);
                var stored = new AutomationMacroStore(service.ElectronStorePath).Definitions.Single(d => d.Id == plan.Id);
                Require(stored.IsReady && stored.Steps[1].Element == null && stored.Steps[4].Element == null, "Diyalog şeması seçici istedi.");
                try {
                    var r = await service.RunAsync(stored); StatusOf(r, AutomationStatus.Dispatched);
                    Require(r.Steps.Count == 6 && r.Steps[1].Status == AutomationStatus.Verified && r.Steps[1].Sent
                        && r.Steps[4].Status == AutomationStatus.Verified && r.Steps[4].Sent && r.Steps[5].Status == AutomationStatus.Verified, "Ortak diyalog zinciri tamamlanmadı.");
                    await service.RunAsync(Macro(A(WindowsStepKind.InvokeElement, "#confirm-btn")));
                    var wrong = await service.RunAsync(Macro(new AutomationStep(WindowsStepKind.AcceptDialog, null, "Kaydedilsin", 1000)));
                    StatusOf(wrong, AutomationStatus.Failed); Require(!wrong.Steps.Single().Sent && uiaCalls == 0, "Yanlış diyalog yanıtlandı/fallback.");
                    return new { r, wrong, radio.Actions, clickableActions = clickable.Actions };
                }
                finally { await service.RunAsync(Macro(new AutomationStep(WindowsStepKind.DismissDialog, null, "", 400))); }
            });
            await Test("Entegrasyon: adım zaman aşımı Failed, UIA seçilmez", async () => {
                var r = await service.RunAsync(Macro(A(WindowsStepKind.WaitForElement, "#not-present", ms: 150), A(WindowsStepKind.InvokeElement, "#invoke")));
                StatusOf(r, AutomationStatus.Failed); Require(r.Steps.Count == 1 && !r.Steps[0].Sent && uiaCalls == 0, "Timeout gönderildi/fallback yaptı."); return r;
            });
            await Test("Entegrasyon: duraklatma mevcut Electron beklemesini keser", async () => {
                var run = service.RunAsync(Macro(A(WindowsStepKind.WaitForElement, "#not-present"), A(WindowsStepKind.InvokeElement, "#invoke")));
                await Task.Delay(100); Interlocked.Exchange(ref allowed, 0);
                var r = await run; Interlocked.Exchange(ref allowed, 1); StatusOf(r, AutomationStatus.Cancelled);
                Require(r.Steps.Count == 1 && !r.Steps[0].Sent && uiaCalls == 0, "Pause sonrası gönderim."); return r;
            });
            await Test("Entegrasyon: tek makro kapısı iki motoru kapsar, iptal tamamlanan adımı korur", async () => {
                var run = service.RunAsync(Macro(A(WindowsStepKind.SetText, "#input", "kapı testi"), A(WindowsStepKind.WaitForText, "#input", "gelmeyecek")));
                using var limit = new CancellationTokenSource(4000);
                while (V(await Read(), "input") != "kapı testi") await Task.Delay(20, limit.Token);
                await Task.Delay(80, limit.Token);
                var windows = await service.RunAsync(WindowsVerification.Plan()); var electron = await service.RunAsync(Macro(A(WindowsStepKind.SetText, "#input", "ikinci")));
                Require(windows.Status == WindowsRunStatus.Busy && electron.Status == AutomationStatus.Busy, "Ortak kapı aşıldı.");
                service.CancelPending(); var r = await run; StatusOf(r, AutomationStatus.Cancelled);
                Require(r.Steps.Count == 2 && r.Steps[0].Status == AutomationStatus.Verified && r.Steps[0].Sent && !r.Steps[1].Sent && uiaCalls == 0, "İptal öncesi sonuç kayboldu."); return new { r, windows, electron };
            });
            await Test("Entegrasyon: normalizasyon Uncertain, tekrar ve motor değişimi yok", async () => {
                var before = await Read(); var r = await service.RunAsync(Macro(A(WindowsStepKind.SetText, "#normalize", "entegrasyon değişimi"), A(WindowsStepKind.InvokeElement, "#invoke")));
                StatusOf(r, AutomationStatus.Uncertain); var after = await Read();
                Require(r.Steps.Single().Sent && N(after, "normalizeWrites") == N(before, "normalizeWrites") + 1 && N(after, "clicks") == N(before, "clicks") && uiaCalls == 0, "Yeniden gönderim/sonraki adım/fallback."); return new { r, before, after };
            });
            await Test("Entegrasyon: gönderim sonrası iptal Sent ve Uncertain kalır", async () => {
                using var cancel = new CancellationTokenSource(); session.Cdp.AfterMutationSentForTest = cancel.Cancel;
                try {
                    var before = await Read(); var r = await service.RunAsync(Macro(A(WindowsStepKind.SetText, "#input", "iptal ortak koşucu"), A(WindowsStepKind.InvokeElement, "#invoke")), cancel.Token);
                    StatusOf(r, AutomationStatus.Uncertain); Require(r.Steps.Single().Sent && N(await Read(), "clicks") == N(before, "clicks") && uiaCalls == 0, "Gönderim sonrası yanlış sonuç."); return r;
                }
                finally { session.Cdp.AfterMutationSentForTest = null; }
            });
            await Test("Entegrasyon: yeniden yükleme otomatik bağlanmaz, açık rebind çalışır", async () => {
                await using var page = await NewPage(); var oldTarget = await service.BindElectronPageAsync(session, page.Page.TargetId);
                var plan = Macro(A(WindowsStepKind.SetText, "#input", "yeni belge")); plan.Target = oldTarget;
                await Browser.Cdp.SendAsync("Page.reload", sessionId: page.SessionId);
                using var limit = new CancellationTokenSource(5000);
                while (true) {
                    var tree = await Browser.Cdp.SendAsync("Page.getFrameTree", sessionId: page.SessionId, token: limit.Token);
                    if (tree.GetProperty("frameTree").GetProperty("frame").GetProperty("loaderId").GetString() != oldTarget.Electron!.Page.LoaderId) break;
                    await Task.Delay(30, limit.Token);
                }
                var rejected = await service.RunAsync(plan); StatusOf(rejected, AutomationStatus.Failed);
                Require(rejected.Steps.Single().Sent == false && uiaCalls == 0, "Yeni belgeye otomatik gönderildi.");
                // Wait for the fixture on an explicitly new page binding, then rebind the draft.
                var rebound = await service.BindElectronPageAsync(session, page.Page.TargetId);
                var draft = new AutomationDraft(); draft.Load(plan); draft.Rebind(rebound);
                var accepted = await service.RunAsync(draft.Definition()); StatusOf(accepted, AutomationStatus.Verified);
                await ClosePage(page); return new { rejected, accepted, oldTarget, rebound };
            });
            await Test("Entegrasyon: aynı durumdaki toggle Verified ve Sent=false", async () => {
                var first = await service.RunAsync(Macro(A(WindowsStepKind.ToggleOn, "#check"))); StatusOf(first, AutomationStatus.Verified);
                var again = await service.RunAsync(Macro(A(WindowsStepKind.ToggleOn, "#check"))); StatusOf(again, AutomationStatus.Verified);
                Require(!again.Steps.Single().Sent && uiaCalls == 0, "Gereksiz gönderim veya UIA kullanımı."); return new { first, again };
            });
        }
        finally { Interlocked.Exchange(ref allowed, 1); service.CancelPending(); await service.CleanupElectronAsync(); }
    }
}
