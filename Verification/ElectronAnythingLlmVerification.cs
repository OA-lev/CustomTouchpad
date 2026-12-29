using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CustomTouchpad.Electron;

// Real Electron acceptance, write/click phase (user approval 27 Oct 2026: "test everything, setup is unimportant, don't delete").
// Production-service acceptance. Own AnythingLLM instance, throwaway --user-data-dir (kept afterwards), random loopback CDP port. Never touches the user's
// instance or data, never clicks external links. Test-only JS (button injection, read-backs) runs through Runtime.evaluate.
internal static class ElectronAnythingLlmVerification
{
    private static readonly StringBuilder Log = new();
    private static readonly List<object> Checks = new();
    private static readonly List<object> ServiceRuns = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static int _failed;

    private static void Note(string text) { string line = $"[{DateTime.Now:HH:mm:ss.fff}] {text}"; Console.WriteLine(line); Log.AppendLine(line); }
    private static void Check(string name, bool ok, string detail)
    {
        Checks.Add(new { name, ok, detail });
        if (!ok) _failed++;
        Note((ok ? "GEÇTİ  " : "KALDI  ") + name + " — " + detail);
    }

    public static async Task<int> RunAsync(string outDir)
    {
        Log.Clear(); Checks.Clear(); ServiceRuns.Clear(); _failed = 0;
        Console.OutputEncoding = Encoding.UTF8;
        outDir = Path.GetFullPath(outDir); Directory.CreateDirectory(outDir);
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AnythingLLM", "AnythingLLM.exe");
        var userPids = Process.GetProcessesByName("AnythingLLM").Select(p => p.Id).ToHashSet();
        int uiaCalls = 0;
        await using var service = new WindowsMacroService(Path.Combine(outDir, "isolated.windows.json"),
            () => { Interlocked.Increment(ref uiaCalls); throw new InvalidOperationException("AnythingLLM must never fall back to UIA."); }, () => true);
        var launchedAt = DateTime.UtcNow;
        BrowserSession? browser = null; BoundPage? page = null;
        ProcessIdentity? identity = null;
        try
        {
            browser = await service.LaunchElectronAsync(exe, Path.Combine(outDir, "profiller"), retainTemporaryProfile: true,
                environment: new Dictionary<string, string> { ["DISABLE_TELEMETRY"] = "true" });
            identity = browser.Identity.Process;
            Note("Üretim servisiyle başlatıldı: PID " + identity.ProcessId + "; geçici profil (silinmeyecek): " + browser.OwnedProfile);
            Check("yeni süreç ve ayrı profil", !userPids.Contains(identity.ProcessId) && browser.RetainTemporaryProfile
                && browser.OwnedProfile != null && Directory.Exists(browser.OwnedProfile), browser.OwnedProfile ?? "");
            page = await BindMainAsync(service, browser);
            Check("ana pencereye üretim servisiyle bağlanıldı", true, page.Page.Url);

            // Onboarding: semantic buttons, hash route changes keep the binding.
            // Each screen has its own "Continue": wait for the route to change before the next click.
            await InvokeAsync(page, E("button", "Başla"));
            Check("rota: model seçimi", await WaitEvalAsync(browser, page, "location.hash.endsWith('/llm-preference')", 10000), "");
            // A click before the recommendation has loaded is accepted (Dispatched) but ignored by the app: wait for readiness.
            await FindAsync(page, E("button", "Farklı bir model seçin"), label: "model önerisi hazır");
            await InvokeAsync(page, E("button", "Continue"));            // recommended model; its download fails without the engine (app-side)
            Check("rota: veri işleme", await WaitEvalAsync(browser, page, "location.hash.endsWith('/data-handling')", 10000), "");
            await InvokeAsync(page, E("button", "Continue"));
            Check("rota: anket", await WaitEvalAsync(browser, page, "location.hash.endsWith('/survey')", 10000), "");

            // Survey: text, Turkish, append/clear, radios rendered through labels. Never submitted.
            var email = await FindAsync(page, e => e.Selector.Css == "input[name=\"email\"]", label: "e-posta");
            var comment = await FindAsync(page, e => e.Selector.Css == "textarea[name=\"comment\"]", label: "yorum");
            var write = await page.RunAsync(new[] {
                new MacroStep(StepKind.SetText, email.Selector, "deneme@ornek.invalid"),
                new MacroStep(StepKind.AppendText, email.Selector, ".x"),
                new MacroStep(StepKind.WaitForText, email.Selector, "ornek.invalid.x"),
                new MacroStep(StepKind.ClearText, email.Selector),
                new MacroStep(StepKind.SetText, comment.Selector, "Türkçe: ğüşıöç İĞÜŞÖÇ"),
                new MacroStep(StepKind.AppendText, comment.Selector, " — ek ✓") });
            Check("anket alanlarına yazma/ekleme/temizleme", write.Status == RunStatus.Verified, $"{write.Status}: {write.Message}");
            Check("yazılanlar DOM'da", await EvalAsync(browser, page, "document.querySelector('input[name=email]').value + '|' + document.querySelector('textarea[name=comment]').value") == "|Türkçe: ğüşıöç İĞÜŞÖÇ — ek ✓", "e-posta boş, yorum Türkçe+emoji");
            var personal = await FindAsync(page, e => e.Selector.Role == "radio" && e.Selector.Name == "Kişisel kullanım için");
            var business = await FindAsync(page, e => e.Selector.Role == "radio" && e.Selector.Name == "İş için");
            Check("gizli radio etiketiyle görünür listelenir", personal.Visible && personal.Width > 0, $"{personal.Width}x{personal.Height}");
            var radios = await page.RunAsync(new[] {
                new MacroStep(StepKind.SelectItem, personal.Selector), new MacroStep(StepKind.SelectItem, personal.Selector),
                new MacroStep(StepKind.ToggleOn, business.Selector) });
            Check("radio seçimi (tekrar gönderilmez)", radios.Status == RunStatus.Verified && radios.Steps[0].Sent && !radios.Steps[1].Sent, radios.Message);
            Check("radio durumu DOM'da", await EvalAsync(browser, page, "[...document.querySelectorAll('input[name=use_case]')].map(e=>e.checked).join()") == "true,false,false", "İş için seçili");
            var off = await page.RunAsync(new[] { new MacroStep(StepKind.ToggleOff, business.Selector) });
            Check("radio kapatma Unsupported", off.Status == RunStatus.Unsupported, off.Message);
            var hit = await page.InspectPointAsync((int)(personal.X + 20), (int)(personal.Y + personal.Height / 2));
            Check("etiket noktası radio'ya çözülür", hit.Selector.Role == "radio" && hit.Selector.Name == "Kişisel kullanım için", hit.Selector.Css);
            await InvokeAsync(page, E("button", "Anketi Atla"));
            Check("rota: ana ekran", await WaitEvalAsync(browser, page, "!location.hash.includes('onboarding')", 10000), "");

            // Home: popup dismissal, prompt text reaches React state (message is sent and shown).
            var dismiss = await FindAsync(page, E("button", "Dismiss for now"));
            var gone = await page.RunAsync(new[] { new MacroStep(StepKind.InvokeElement, dismiss.Selector), new MacroStep(StepKind.WaitForElementGone, dismiss.Selector) });
            Check("tanıtım penceresi kapatılır", gone.Steps.Count == 2 && gone.Steps[1].Status == RunStatus.Verified, gone.Message);
            var prompt = await FindAsync(page, e => e.Selector.Css == "#primary-prompt-input");
            var send = await FindAsync(page, E("button", "Çalışma alanına prompt mesajı gönderin"));
            var typed = await page.RunAsync(new[] { new MacroStep(StepKind.SetText, prompt.Selector, "Motor kabul testi: ğüşıöç"), new MacroStep(StepKind.InvokeElement, send.Selector) });
            Check("istem yazılıp gönderildi", typed.Steps.Count == 2 && typed.Steps[0].Status == RunStatus.Verified, typed.Message);
            bool shown = await WaitEvalAsync(browser, page, "document.body.innerText.includes('Motor kabul testi: ğüşıöç') && location.hash.includes('/workspace/')", 10000);
            Check("React değeri aldı: mesaj sohbette, rota değişti, bağlantı sürüyor", shown && (await page.InspectAsync()).Elements.Count > 0, await EvalAsync(browser, page, "location.hash"));

            // Native JS dialogs: Electron shows a native box; CDP reports and answers it.
            await EvalAsync(browser, page, "(() => { const b=document.createElement('button'); b.id='motor-confirm'; b.textContent='Motor onay'; b.style='position:fixed;top:300px;left:300px;z-index:99999'; b.onclick=()=>{ b.dataset.r = confirm('Motor silsin mi?') ? 'evet' : 'hayır'; }; document.body.append(b); return 'ok'; })()");
            var confirmButton = await FindAsync(page, e => e.Selector.Css == "#motor-confirm");
            var sw = Stopwatch.StartNew();
            var click = await page.RunAsync(new[] { new MacroStep(StepKind.InvokeElement, confirmButton.Selector) });
            Check("confirm açan tıklama bekletmeden Dispatched", click.Status == RunStatus.Dispatched && click.Steps[0].Message.Contains("confirm") && sw.ElapsedMilliseconds < 2500, $"{sw.ElapsedMilliseconds} ms: {click.Steps[0].Message}");
            string refused = ""; sw.Restart();
            try { await page.InspectAsync(); } catch (MotorException ex) { refused = ex.Message; }
            Check("diyalog açıkken inceleme hemen ve açık mesajla reddedilir", refused.Contains("diyaloğu açık") && sw.ElapsedMilliseconds < 1000, $"{sw.ElapsedMilliseconds} ms: {refused}");
            var wrong = await page.RunAsync(new[] { new MacroStep(StepKind.DismissDialog, null, "Kaydedilsin", 1000) });
            Check("yanlış diyalog metni yanıtlanmaz", wrong.Status == RunStatus.Failed && !wrong.Steps[0].Sent, wrong.Message);
            var dismissDialog = await page.RunAsync(new[] { new MacroStep(StepKind.DismissDialog, null, "Motor silsin", 3000) });
            Check("diyalog iptal edildi", dismissDialog.Status == RunStatus.Verified && await EvalAsync(browser, page, "document.getElementById('motor-confirm').dataset.r") == "hayır", dismissDialog.Message);
            var accept = await page.RunAsync(new[] { new MacroStep(StepKind.InvokeElement, confirmButton.Selector), new MacroStep(StepKind.AcceptDialog, null, "Motor silsin", 3000) });
            Check("diyalog onaylandı", accept.Steps.Count == 2 && accept.Steps[1].Status == RunStatus.Verified && await EvalAsync(browser, page, "document.getElementById('motor-confirm').dataset.r") == "evet", accept.Message);

            // Settings: unlabeled selects (positional, flagged ambiguous), idempotent selection.
            await EvalAsync(browser, page, "(() => { location.hash = '#/settings/interface'; return 'ok'; })()");
            var unlabeled = await FindAsync(page, e => e.Selector.Role == "combobox" && e.Selector.Name == "", 15000, "etiketsiz select");
            Check("etiketsiz select seçenek metniyle adlanmaz, konumsal ve belirsiz işaretli", unlabeled.Ambiguous && unlabeled.Selector.Css.Contains("nth-of-type"), unlabeled.Selector.Css);
            var theme = await FindAsync(page, e => e.Selector.Role == "option" && e.Selector.Name == "Light", 5000, "Light seçeneği");
            var themeRun = await page.RunAsync(new[] { new MacroStep(StepKind.SelectItem, theme.Selector), new MacroStep(StepKind.SelectItem, theme.Selector) });
            string applied = await EvalAsync(browser, page, "document.documentElement.getAttribute('data-theme')");
            Check("select ile tema değişti, tekrar gönderilmedi", themeRun.Status == RunStatus.Verified && themeRun.Steps[0].Sent && !themeRun.Steps[1].Sent && applied == "light", $"data-theme={applied}; {themeRun.Message}");

            // Role-less clickable divs and an sr-only checkbox switch (agent skills).
            await EvalAsync(browser, page, "(() => { location.hash = '#/settings/agents'; return 'ok'; })()");
            var charts = await FindAsync(page, e => e.Selector.Role == "clickable" && e.Selector.Name == "Generate charts");
            await page.RunAsync(new[] { new MacroStep(StepKind.InvokeElement, charts.Selector) });
            var toggle = await FindAsync(page, e => e.Selector.Role == "checkbox");
            var on = await page.RunAsync(new[] { new MacroStep(StepKind.ToggleOn, toggle.Selector), new MacroStep(StepKind.ToggleOn, toggle.Selector) });
            string row = await EvalAsync(browser, page, "[...document.querySelectorAll('div')].find(d=>getComputedStyle(d).cursor==='pointer' && d.innerText.startsWith('Generate charts')).innerText.replace(/\\n/g,' ')");
            Check("rolsüz tıklanabilir + gizli anahtar React durumunu değiştirir", on.Status == RunStatus.Verified && !on.Steps[1].Sent && row.EndsWith("On"), row);
            var stillNamed = await FindAsync(page, e => e.Selector.Role == "clickable" && e.Selector.Name == "Generate charts", 3000);
            Check("durum metni değişince ad sabit kalır", stillNamed.Selector.Css == charts.Selector.Css, stillNamed.Selector.Css);
            await page.RunAsync(new[] { new MacroStep(StepKind.ToggleOff, toggle.Selector) });

            // Full reload is a new document: refused until explicitly rebound.
            await EvalAsync(browser, page, "(() => { setTimeout(() => location.reload(), 50); return 'ok'; })()");
            await Task.Delay(2500);
            string reloadError = "";
            try { await page.InspectAsync(); } catch (MotorException ex) { reloadError = ex.Message; }
            Check("yeniden yükleme sessizce kabul edilmez", reloadError.Contains("yeniden açıkça bağlayın"), reloadError);
            await page.DisposeAsync(); page = await BindMainAsync(service, browser);
            Check("açık yeniden bağlama çalışır", (await FindAsync(page, e => e.Visible, 15000)).Visible, page.Page.Url);

            // Second window (OS-control overlay): read-only.
            var overlayTarget = (await browser.ListPagesAsync()).FirstOrDefault(p => p.Url.Contains("#os-control"));
            if (overlayTarget.TargetId != null)
            {
                await using var overlay = await BindAsync(service, browser, overlayTarget.TargetId);
                var items = (await overlay.InspectAsync()).Elements;
                Check("ikinci pencere ayrı bağlanır ve okunur", items.Count > 0, $"{items.Count} öğe");
            }
        }
        catch (Exception ex) { Check("beklenmeyen hata", false, ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            if (page != null) await page.DisposeAsync();
            // The production session owns exactly this launch and closes it once via Browser.close. No kill or reconnect.
            await service.CleanupElectronAsync();
            if (identity != null)
            {
                bool exited;
                try { using var app = Process.GetProcessById(identity.ProcessId); exited = app.HasExited || app.StartTime.ToUniversalTime().Ticks != identity.StartTimeUtcTicks; }
                catch (ArgumentException) { exited = true; }
                var leftovers = new List<int>();
                foreach (var process in Process.GetProcesses())
                {
                    using (process) try {
                        if (!userPids.Contains(process.Id) && process.StartTime.ToUniversalTime() >= launchedAt.AddSeconds(-1)
                            && (process.MainModule?.FileName ?? "").StartsWith(Path.GetDirectoryName(exe)!, StringComparison.OrdinalIgnoreCase)) leftovers.Add(process.Id);
                    } catch { }
                }
                Check("başlatılan süreçler kapandı", exited && leftovers.Count == 0,
                    $"ana süreç kapandı={exited}; kalan PID={string.Join(",", leftovers)}; öldürme yapılmadı");
                Check("geçici profil saklandı ve veriler bu profilde", browser?.OwnedProfile != null && Directory.Exists(browser.OwnedProfile)
                    && File.Exists(Path.Combine(browser.OwnedProfile, "storage", "anythingllm.db")), browser?.CleanupNotice ?? "");
            }
            Check("makrolar ortak servis koşucusundan geçti; UIA kullanılmadı", ServiceRuns.Count > 0 && uiaCalls == 0,
                $"servis makrosu={ServiceRuns.Count}, UIA={uiaCalls}");
            File.WriteAllText(Path.Combine(outDir, "servis-kosulari.json"), JsonSerializer.Serialize(ServiceRuns, Json));
            File.WriteAllText(Path.Combine(outDir, "oturum.json"), JsonSerializer.Serialize(new {
                identity, endpoint = browser?.Endpoint, profile = browser?.OwnedProfile, originalPids = userPids,
                retained = browser?.RetainTemporaryProfile, cleanup = browser?.CleanupNotice }, Json));
        }
        return Finish(outDir);
    }

    // Test facade: every inspect, point and macro goes through production public service APIs.
    // Its separate CDP session is solely for fixture injection, navigation setup and independent readback.
    private sealed class BoundPage(WindowsMacroService service, BrowserSession browser, AutomationTarget target, string sessionId) : IAsyncDisposable
    {
        public PageIdentity Page => target.Electron!.Page;
        public string SessionId => sessionId;
        private static ElementInfo Map(AutomationElementInfo e) => new(e.Selector.Electron!, e.Ambiguous, e.Enabled, e.Visible, e.X, e.Y, e.Width, e.Height) {
            Actions = e.Actions.Select(k => k.ToString()).ToArray() };
        public async Task<Inspection> InspectAsync() {
            var result = await service.InspectAsync(target); return new(result.Elements.Select(Map).ToArray(), result.Notice);
        }
        public async Task<ElementInfo> InspectPointAsync(int x, int y) {
            var result = await service.InspectPointAsync(target, new System.Drawing.Point(x, y)); return Map(result.PointElement!);
        }
        public async Task<RunResult> RunAsync(IReadOnlyList<MacroStep> steps) {
            AutomationSelector Selector(ElementSelector s) => new(AutomationTechnology.Electron, Electron: s);
            var definition = new AutomationMacroDefinition { Name = "AnythingLLM üretim kabulü", Target = target,
                Steps = steps.Select(s => new AutomationStep(Enum.Parse<WindowsStepKind>(s.Kind.ToString()),
                    s.Element == null ? null : Selector(s.Element), s.Text, s.TimeoutMs) {
                        After = s.After == null ? null : new(Selector(s.After.Element), s.After.Text) }).ToList() };
            // Persist and reload as an actual production macro; the live binding remains explicit in this service.
            service.Save(definition);
            var stored = service.AutomationDefinitions.Single(d => d.Id == definition.Id);
            var result = await service.RunAsync(stored);
            ServiceRuns.Add(new { definition, result });
            return new(Enum.Parse<RunStatus>(result.Status.ToString()), result.Message,
                result.Steps.Select(s => new StepResult(s.Number, Enum.Parse<RunStatus>(s.Status.ToString()), s.Message, s.Sent)).ToArray());
        }
        public async ValueTask DisposeAsync() {
            using var limit = new CancellationTokenSource(1000);
            try { await browser.Cdp.SendAsync("Target.detachFromTarget", new { sessionId }, token: limit.Token); } catch { }
        }
    }
    private static async Task<BoundPage> BindAsync(WindowsMacroService service, BrowserSession browser, string targetId)
    {
        var target = await service.BindElectronPageAsync(browser, targetId);
        var session = await browser.Cdp.SendAsync("Target.attachToTarget", new { targetId, flatten = true });
        return new BoundPage(service, browser, target, session.GetProperty("sessionId").GetString()!);
    }

    private static Func<ElementInfo, bool> E(string role, string name) => e => e.Selector.Role == role && e.Selector.Name == name && e.Visible;

    private static async Task<BoundPage> BindMainAsync(WindowsMacroService service, BrowserSession browser)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var target = (await browser.ListPagesAsync()).FirstOrDefault(p => p.Url.Length > 0 && !p.Url.Contains("#os-control") && !p.Url.StartsWith("devtools:", StringComparison.Ordinal));
            if (target.TargetId != null) return await BindAsync(service, browser, target.TargetId);
            if (DateTime.UtcNow > end) throw new MotorException("Ana pencere bulunamadı.");
            await Task.Delay(300);
        }
    }

    // Polls inspection like a recorder would: the element must appear (visible, enabled) within the limit.
    private static async Task<ElementInfo> FindAsync(BoundPage page, Func<ElementInfo, bool> match, int ms = 15000, string? label = null)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (true)
        {
            try { var found = (await page.InspectAsync()).Elements.FirstOrDefault(e => match(e) && e.Enabled); if (found != null) return found; }
            catch (MotorException) { }
            if (DateTime.UtcNow > end) throw new MotorException("Öğe bulunamadı: " + (label ?? "koşul"));
            await Task.Delay(250);
        }
    }

    private static async Task InvokeAsync(BoundPage page, Func<ElementInfo, bool> match)
    {
        var target = await FindAsync(page, match);
        var r = await page.RunAsync(new[] { new MacroStep(StepKind.InvokeElement, target.Selector) });
        Check($"tıklama \"{target.Selector.Name}\"", r.Status == RunStatus.Dispatched && r.Steps[0].Sent, r.Steps[0].Message);
        await Task.Delay(1200);
    }

    private static async Task<string> EvalAsync(BrowserSession browser, BoundPage page, string expression)
    {
        var r = await browser.Cdp.SendAsync("Runtime.evaluate", new { expression = $"String({expression})", returnByValue = true }, page.SessionId);
        return r.GetProperty("result").TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
    }

    private static async Task<bool> WaitEvalAsync(BrowserSession browser, BoundPage page, string expression, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (await EvalAsync(browser, page, expression) == "true") return true; await Task.Delay(250); }
        return false;
    }

    private static int Finish(string outDir)
    {
        File.WriteAllText(Path.Combine(outDir, "yazma-sonuc.json"), JsonSerializer.Serialize(new { failed = _failed, checks = Checks },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.WriteAllText(Path.Combine(outDir, "yazma-gunluk.txt"), Log.ToString());
        Note(_failed == 0 ? "SONUÇ: tüm kontroller geçti" : $"SONUÇ: {_failed} kontrol kaldı");
        return _failed == 0 ? 0 : 1;
    }
}
