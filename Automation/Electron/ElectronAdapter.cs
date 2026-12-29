using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace CustomTouchpad.Electron;

public sealed class ElectronAdapter : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly string DomFunction = LoadScript();
    private readonly BrowserSession _browser;
    private readonly string _sessionId;
    private readonly string _windowObject;
    private readonly int _contextId;
    // One macro for this engine across all page adapters, browser connections and instances.
    private static readonly SemaphoreSlim Serial = new(1, 1);
    private static int _admitted, _macroBusy;
    private int _disposed;
    // Open JavaScript dialog (alert/confirm/prompt/beforeunload) reported by CDP. While it is open the renderer is blocked.
    private readonly DialogWatch _dialog;
    internal sealed class DialogWatch { public volatile string? Type, Message; public string SessionId = ""; public Action<string, string?, JsonElement>? Handler; }
    public const int QueueCapacity = 4;
    public PageIdentity Page { get; }
    public bool IsBusy => Volatile.Read(ref _macroBusy) != 0;

    // Deterministic test seam; it is internal, never part of the public adapter contract.
    internal Func<Task>? BeforeMutationForTest { get; set; }
    internal string SessionId => _sessionId;

    private ElectronAdapter(BrowserSession browser, string sessionId, string windowObject, int contextId, PageIdentity page, DialogWatch dialog)
    { _browser = browser; _sessionId = sessionId; _windowObject = windowObject; _contextId = contextId; Page = page; _dialog = dialog; }

    private static string LoadScript()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CustomTouchpad.Electron.DomRuntime.js")!;
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }

    internal static async Task<ElectronAdapter> CreateAsync(BrowserSession browser, string targetId, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(10_000);
        token = timeout.Token;
        MacroTrace.Info("cdp", "bind.begin", "Sayfa açıkça bağlanıyor.", new { targetId });
        await browser.VerifyIdentityAsync(token);
        var info = await browser.Cdp.SendAsync("Target.getTargetInfo", new { targetId }, token: token);
        if (info.GetProperty("targetInfo").GetProperty("type").GetString() != "page") throw new MotorException("Bir sayfa hedefi açıkça seçilmelidir.");
        string? session = null; DialogWatch? dialog = null;
        try
        {
            var attached = await browser.Cdp.SendAsync("Target.attachToTarget", new { targetId, flatten = true }, token: token);
            session = attached.GetProperty("sessionId").GetString()!;
            // Subscribed before Page.enable, which re-reports a dialog that is already open.
            dialog = new DialogWatch { SessionId = session };
            var watch = dialog;
            watch.Handler = (method, eventSession, parameters) =>
            {
                if (eventSession != watch.SessionId) return;
                if (method == "Page.javascriptDialogOpening")
                { watch.Message = parameters.TryGetProperty("message", out var m) ? m.GetString() ?? "" : ""; watch.Type = parameters.TryGetProperty("type", out var t) ? t.GetString() ?? "" : ""; }
                else if (method == "Page.javascriptDialogClosed") { watch.Type = null; watch.Message = null; }
            };
            browser.Cdp.EventReceived += watch.Handler;
            await browser.Cdp.SendAsync("Page.enable", sessionId: session, token: token);
            await browser.Cdp.SendAsync("DOM.enable", sessionId: session, token: token);
            var tree = await browser.Cdp.SendAsync("Page.getFrameTree", sessionId: session, token: token);
            var frame = tree.GetProperty("frameTree").GetProperty("frame");
            string url = frame.GetProperty("url").GetString()!;
            var page = new PageIdentity(targetId, BrowserSession.OriginOf(url), frame.GetProperty("id").GetString()!,
                frame.GetProperty("loaderId").GetString()!, url);
            var world = await browser.Cdp.SendAsync("Page.createIsolatedWorld", new { frameId = page.FrameId, worldName = "electron-motor-" + Guid.NewGuid().ToString("N") }, session, token);
            int context = world.GetProperty("executionContextId").GetInt32();
            var global = await browser.Cdp.SendAsync("Runtime.evaluate", new { expression = "globalThis", contextId = context, returnByValue = false }, session, token);
            var adapter = new ElectronAdapter(browser, session, global.GetProperty("result").GetProperty("objectId").GetString()!, context, page, dialog);
            await adapter.ValidateTargetAsync(token);
            MacroTrace.Info("cdp", "bind.end", "Sayfa kimliği doğrulandı ve bağlandı.", new { targetId, url = MacroTrace.CleanUrl(page.Url) });
            return adapter;
        }
        catch
        {
            if (dialog?.Handler != null) browser.Cdp.EventReceived -= dialog.Handler;
            if (session != null)
            {
                using var cleanup = new CancellationTokenSource(1000);
                try { await browser.Cdp.SendAsync("Target.detachFromTarget", new { sessionId = session }, token: cleanup.Token); } catch { }
            }
            throw;
        }
    }

    // browserLevelOnly: while a JS dialog is open the renderer does not answer Page.getFrameTree; dialog steps check
    // process identity, target id/type and origin through browser-level commands only.
    private async Task ValidateTargetAsync(CancellationToken token, bool browserLevelOnly = false)
    {
        if (_disposed != 0) throw new MotorException("Adaptör kapatıldı.");
        if (!browserLevelOnly) ThrowIfDialogOpen();   // Page.getFrameTree below would block until the dialog closes
        await _browser.VerifyIdentityAsync(token);
        var info = await _browser.Cdp.SendAsync("Target.getTargetInfo", new { targetId = Page.TargetId }, token: token);
        var target = info.GetProperty("targetInfo");
        if (target.GetProperty("targetId").GetString() != Page.TargetId || target.GetProperty("type").GetString() != "page")
            throw new MotorException("Bağlı sayfa kapandı veya kimliği değişti; başka sekmeye geçilmedi.");
        if (BrowserSession.OriginOf(target.GetProperty("url").GetString()!) != Page.Origin)
            throw new MotorException("Sayfanın origin bilgisi değişti; işlem gönderilmedi.");
        if (browserLevelOnly) return;
        var tree = await _browser.Cdp.SendAsync("Page.getFrameTree", sessionId: _sessionId, token: token);
        var frame = tree.GetProperty("frameTree").GetProperty("frame");
        if (frame.GetProperty("id").GetString() != Page.FrameId || frame.GetProperty("loaderId").GetString() != Page.LoaderId
            || BrowserSession.OriginOf(frame.GetProperty("url").GetString()!) != Page.Origin)
            throw new MotorException("Bağlı sayfanın belgesi veya çerçevesi değişti; yeniden açıkça bağlayın.");
    }

    private async Task<JsonElement> DomAsync(object request, CancellationToken token, Action? beforeSend = null)
    {
        ThrowIfDialogOpen();
        // Only an embedded constant is code; selector, text and expected values are JSON data.
        var send = _browser.Cdp.SendAsync("Runtime.callFunctionOn", new {
            objectId = _windowObject, functionDeclaration = DomFunction,
            arguments = new[] { new { value = request } }, returnByValue = true, awaitPromise = false
        }, _sessionId, token, beforeSend);
        // A click whose handler opens alert/confirm does not return until the dialog is answered: stop waiting as soon as
        // CDP reports the dialog. The abandoned call completes after the dialog closes; its result is not used.
        while (!send.IsCompleted)
        {
            if (_dialog.Type is { } type)
            {
                _ = send.ContinueWith(t => { var error = t.Exception; MacroTrace.Warn("cdp", "abandoned-call.fail", "Diyalog sonrası beklenmeyen CDP çağrısı hata ile tamamlandı.", error: error); }, TaskContinuationOptions.OnlyOnFaulted);
                throw new DialogOpenedException($"İşlem gönderildi ve sayfa yerel bir {type} diyaloğu açtı (\"{Shorten(_dialog.Message, 120)}\"); sonraki adım AcceptDialog veya DismissDialog olmalı.");
            }
            await Task.WhenAny(send, Task.Delay(25, token));
            token.ThrowIfCancellationRequested();
        }
        var response = await send;
        if (response.TryGetProperty("exceptionDetails", out var error)) throw new MotorException("DOM komutu hata verdi: " + error.ToString());
        if (!response.GetProperty("result").TryGetProperty("value", out var value)) throw new MotorException("DOM sonucu okunamadı.");
        return value.Clone();
    }

    private void ThrowIfDialogOpen()
    {
        if (_dialog.Type is { } type)
            throw new MotorException($"Sayfada yerel bir {type} diyaloğu açık (\"{Shorten(_dialog.Message, 120)}\"); sayfa yanıt veremez, işlem gönderilmedi. Diyaloğu kapatın veya makroya AcceptDialog/DismissDialog adımı ekleyin.");
    }
    // A blocked renderer (busy script or a dialog CDP did not report) must not surface as a bare TaskCanceledException.
    private MotorException Unresponsive() => _dialog.Type != null ? new MotorException($"Sayfada yerel bir {_dialog.Type} diyaloğu açık; sayfa yanıt veremez.")
        : new MotorException("Sayfa 10 sn içinde yanıt vermedi (yoğun çalışıyor veya bildirilmeyen bir yerel diyalog açık olabilir).");
    private static string Shorten(string? text, int max) => text == null ? "" : text.Length <= max ? text : text[..max] + "…";

    private static bool Flag(JsonElement result, string name) => result.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static string String(JsonElement result, string name) => result.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static void Check(JsonElement result)
    {
        if (result.TryGetProperty("error", out var error)) throw new MotorException(error.GetString()!, Flag(result, "unsupported"));
    }
    private static object SelectorData(ElementSelector s) => new { css = s.Css, role = s.Role, name = s.Name, origin = s.Origin,
        frames = s.Frames.Select(f => new { css = f.Css, origin = f.Origin }).ToArray() };

    private static void ValidateSelector(ElementSelector? s)
    {
        if (s == null || string.IsNullOrWhiteSpace(s.Css) || s.Css.Length > 1024 || s.Name.Length > 2048 || s.Role.Length > 64
            || s.Origin.Length > 4096 || s.Frames.Count > 8 || s.Frames.Any(f => string.IsNullOrWhiteSpace(f.Css) || f.Css.Length > 1024 || f.Origin.Length > 4096))
            throw new MotorException("Seçici eksik veya seçici sınırları aşıldı.");
    }
    private async Task EnterAsync(CancellationToken token)
    {
        if (Interlocked.Increment(ref _admitted) > QueueCapacity)
        { Interlocked.Decrement(ref _admitted); throw new MotorException("İnceleme kuyruğu dolu; biraz bekleyin."); }
        try { await Serial.WaitAsync(token); }
        catch { Interlocked.Decrement(ref _admitted); throw; }
    }
    private static void Leave() { Serial.Release(); Interlocked.Decrement(ref _admitted); }

    public async Task<Inspection> InspectAsync(CancellationToken token = default)
    {
        MacroTrace.Info("cdp", "inspect.begin", "Bağlı sayfa inceleniyor.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(10_000);
        await EnterAsync(timeout.Token);
        try
        {
            await ValidateTargetAsync(timeout.Token);
            var result = await DomAsync(new { op = "inspect", pageOrigin = Page.Origin }, timeout.Token); Check(result);
            var elements = result.GetProperty("elements").Deserialize<ElementInfo[]>(Json)!;
            MacroTrace.Info("cdp", "inspect.end", "Sayfa seçicileri okundu.", new { count = elements.Length });
            return new(elements, String(result, "notice"));
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested) { MacroTrace.Warn("cdp", "inspect.timeout", "Sayfa incelemesi zaman aşımına uğradı.", error: ex); throw Unresponsive(); }
        finally { Leave(); }
    }

    // Coordinates are CSS viewport coordinates in the bound page, never desktop pixels.
    public async Task<ElementInfo> InspectPointAsync(int x, int y, CancellationToken token = default)
    {
        if (x < 0 || y < 0 || x > 32768 || y > 32768) throw new MotorException("Nokta koordinatı geçersiz.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(10_000);
        await EnterAsync(timeout.Token);
        try
        {
            await ValidateTargetAsync(timeout.Token);
            var coordinates = await DomAsync(new { op = "pointCoordinates", pageOrigin = Page.Origin, x, y }, timeout.Token); Check(coordinates);
            var hit = await _browser.Cdp.SendAsync("DOM.getNodeForLocation", new { x = coordinates.GetProperty("x").GetInt32(), y = coordinates.GetProperty("y").GetInt32(), includeUserAgentShadowDOM = false, ignorePointerEventsNone = false }, _sessionId, timeout.Token);
            var node = await _browser.Cdp.SendAsync("DOM.resolveNode", new { backendNodeId = hit.GetProperty("backendNodeId").GetInt32(), executionContextId = _contextId }, _sessionId, timeout.Token);
            string objectId = node.GetProperty("object").GetProperty("objectId").GetString()!;
            try
            {
                await _browser.Cdp.SendAsync("Runtime.callFunctionOn", new {
                    objectId = _windowObject, functionDeclaration = "function(node) { this.__electronMotorPoint = node; }",
                    arguments = new[] { new { objectId } }
                }, _sessionId, timeout.Token);
                var result = await DomAsync(new { op = "point", pageOrigin = Page.Origin, x, y }, timeout.Token); Check(result);
                return result.GetProperty("element").Deserialize<ElementInfo>(Json)!;
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(500);
                try { await _browser.Cdp.SendAsync("Runtime.releaseObject", new { objectId }, _sessionId, cleanup.Token); } catch { }
            }
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested) { MacroTrace.Warn("cdp", "inspect.timeout", "Sayfa incelemesi zaman aşımına uğradı.", error: ex); throw Unresponsive(); }
        finally { Leave(); }
    }

    public async Task<RunResult> RunAsync(IReadOnlyList<MacroStep> steps, CancellationToken token = default)
    {
        bool ownRun = MacroTrace.CurrentRunId == 0;
        using var scope = MacroTrace.EnsureRun();
        try { foreach (var step in steps) { MacroTrace.ProtectStep(Enum.Parse<WindowsStepKind>(step.Kind.ToString()), step.Text); MacroTrace.Protect(step.After?.Text); } } catch { }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try { MacroTrace.Info(ownRun ? "run" : "cdp", ownRun ? "run.begin" : "cdp.run.begin", "Electron koşusu başladı.",
            new { technology = "Electron", count = steps.Count, target = new { exe = _browser.Identity.Process.ExecutablePath, pid = _browser.Identity.Process.ProcessId, url = MacroTrace.CleanUrl(Page.Url) } }); } catch { }
        var result = await RunCoreAsync(steps, token, ownRun).ConfigureAwait(false);
        MacroTrace.Info(ownRun ? "run" : "cdp", ownRun ? "run.end" : "cdp.run.end", result.Message,
            new { status = result.Status.ToString(), stoppedStep = result.Steps.LastOrDefault()?.Number, elapsedMs = timer.ElapsedMilliseconds });
        return result;
    }
    private async Task<RunResult> RunCoreAsync(IReadOnlyList<MacroStep> steps, CancellationToken token, bool ownRun)
    {
        if (Interlocked.CompareExchange(ref _macroBusy, 1, 0) != 0) return new(RunStatus.Busy, "Başka bir makro çalışıyor.", Array.Empty<StepResult>());
        var results = new List<StepResult>();
        bool entered = false;
        try
        {
            if (steps.Count is < 1 or > 64) throw new MotorException("Makro 1–64 adım içermelidir.");
            // Freeze caller-owned collections before admitting the macro.
            ElementSelector Copy(ElementSelector s) => s with { Frames = s.Frames.ToArray() };
            var copy = steps.Select(s => s with { Element = s.Element == null ? null : Copy(s.Element),
                After = s.After == null ? null : s.After with { Element = Copy(s.After.Element) } }).ToArray();
            await EnterAsync(token); entered = true;
            foreach (var step in copy)
            {
                int number = results.Count + 1; var watch = System.Diagnostics.Stopwatch.StartNew();
                MacroTrace.Info(ownRun ? "step" : "cdp", ownRun ? "step.begin" : "cdp.step.begin", "Electron adımı başladı.",
                    new { number, total = copy.Length, kind = step.Kind.ToString(), step.TimeoutMs, text = new { len = step.Text.Length }, selector = step.Element == null ? null : MacroTrace.Selector(new AutomationSelector(AutomationTechnology.Electron, Electron: step.Element)) });
                var result = await ExecuteStepAsync(step, number, token); results.Add(result);
                MacroTrace.Info(ownRun ? "step" : "cdp", ownRun ? "step.end" : "cdp.step.end", result.Message,
                    new { number, status = result.Status.ToString(), result.Sent, elapsedMs = watch.ElapsedMilliseconds });
                if (result.Status is not (RunStatus.Verified or RunStatus.Dispatched))
                    MacroTrace.Error(ownRun ? "step" : "cdp", ownRun ? "step.fail" : "cdp.step.fail", result.Message, new { number, stage = MacroTrace.CurrentStage, result.Sent });
                if (result.Status is not (RunStatus.Verified or RunStatus.Dispatched)) return new(result.Status, result.Message, results);
            }
            bool verified = results.All(r => r.Status == RunStatus.Verified);
            return new(verified ? RunStatus.Verified : RunStatus.Dispatched,
                verified ? "Makronun bütün adımları geri okunarak doğrulandı." : "Adımlar gönderildi; sonucu okunamayan çağrı için doğrulama koşulu ekleyin.", results);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(RunStatus.Cancelled, "Makro kullanıcı tarafından iptal edildi.", results); }
        catch (Exception ex) { MacroTrace.Error("cdp", "run.fail", "Electron koşusu kesildi.", error: ex); return new(RunStatus.Failed, ex.Message, results); }
        finally { if (entered) Leave(); Volatile.Write(ref _macroBusy, 0); }
    }

    private async Task<StepResult> ExecuteStepAsync(MacroStep step, int number, CancellationToken userToken)
    {
        bool sent = false, hiddenSeen = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(userToken);
        try
        {
            userToken.ThrowIfCancellationRequested();
            if (step.TimeoutMs is < 100 or > 30000 || step.Text.Length > 65536) throw new MotorException("Adım süresi 100–30000 ms, metin en fazla 65536 karakter olmalıdır.");
            if (!Enum.IsDefined(step.Kind) || step.Kind == StepKind.Unsupported) return new(number, RunStatus.Unsupported, "Bu adım türü desteklenmiyor.");
            if (step.Kind != StepKind.Delay) timeout.CancelAfter(step.TimeoutMs);
            var token = timeout.Token;
            await ValidateTargetAsync(token, browserLevelOnly: step.Kind is StepKind.AcceptDialog or StepKind.DismissDialog);
            if (step.Kind == StepKind.Delay)
            {
                if (!int.TryParse(step.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int ms) || ms < 0 || ms > 30000)
                    throw new MotorException("Bekleme süresi 0–30000 ms olmalıdır.");
                await Task.Delay(ms, token); await ValidateTargetAsync(token);
                return new(number, RunStatus.Verified, $"{ms} ms beklendi; hedef kimliği yeniden doğrulandı.");
            }
            if (step.Kind is StepKind.AcceptDialog or StepKind.DismissDialog)
            {
                while (_dialog.Type == null) await Task.Delay(50, token);
                if (step.Text.Length > 0 && !(_dialog.Message ?? "").Contains(step.Text, StringComparison.Ordinal))
                    throw new MotorException($"Açık diyaloğun metni beklenenden farklı (\"{Shorten(_dialog.Message, 120)}\"); yanıt gönderilmedi.");
                bool accept = step.Kind == StepKind.AcceptDialog;
                await _browser.Cdp.SendAsync("Page.handleJavaScriptDialog", new { accept }, _sessionId, token, () => sent = true);
                while (_dialog.Type != null) await Task.Delay(50, token);
                return new(number, RunStatus.Verified, (accept ? "Diyalog onaylandı" : "Diyalog iptal edildi") + "; kapandığı CDP olayıyla doğrulandı.", sent);
            }
            ValidateSelector(step.Element); if (step.After != null) ValidateSelector(step.After.Element);
            if (step.After != null && step.Kind != StepKind.InvokeElement) throw new MotorException("Sonuç koşulu yalnız InvokeElement adımında kullanılabilir.");
            object selector = SelectorData(step.Element!);
            JsonElement snapshot;
            while (true)
            {
                await ValidateTargetAsync(token);
                snapshot = await DomAsync(new { op = "snapshot", pageOrigin = Page.Origin, selector }, token); Check(snapshot);
                bool present = Flag(snapshot, "found") && Flag(snapshot, "visible");
                hiddenSeen = Flag(snapshot, "found") && !present;
                if (step.Kind == StepKind.WaitForElementGone && !present) return new(number, RunStatus.Verified, "Öğenin kaybolduğu geri okunarak doğrulandı.");
                if (present)
                {
                    if (step.Kind == StepKind.WaitForElement) return new(number, RunStatus.Verified, "Öğenin varlığı geri okunarak doğrulandı.");
                    if (step.Kind == StepKind.WaitForText && String(snapshot, "value").Contains(step.Text, StringComparison.Ordinal))
                        return new(number, RunStatus.Verified, "Beklenen metin geri okunarak doğrulandı.");
                    if (step.Kind is not (StepKind.WaitForText or StepKind.WaitForElementGone)) break;
                }
                await Task.Delay(50, token);
            }
            if (BeforeMutationForTest != null) await BeforeMutationForTest();
            await ValidateTargetAsync(token);
            var mutation = await DomAsync(new { op = "mutate", pageOrigin = Page.Origin, selector, token = String(snapshot, "token"),
                expectedValue = String(snapshot, "value"), expectedState = String(snapshot, "state"), kind = step.Kind.ToString(), text = step.Text }, token, () => sent = true);
            if (mutation.TryGetProperty("sent", out var dispatched) && dispatched.ValueKind == JsonValueKind.False && !Flag(mutation, "indeterminate")) sent = false;
            Check(mutation);
            if (step.Kind == StepKind.InvokeElement)
            {
                if (step.After == null) return new(number, RunStatus.Dispatched, "DOM tıklaması gönderildi; uygulama etkisi için doğrulama koşulu tanımlı değil.", sent);
                while (true)
                {
                    await ValidateTargetAsync(token);
                    var after = await DomAsync(new { op = "snapshot", pageOrigin = Page.Origin, selector = SelectorData(step.After.Element) }, token); Check(after);
                    if (Flag(after, "found") && String(after, "value").Contains(step.After.Text, StringComparison.Ordinal))
                        return new(number, RunStatus.Verified, "DOM tıklamasının sonuç koşulu geri okunarak doğrulandı.", sent);
                    await Task.Delay(50, token);
                }
            }
            await ValidateTargetAsync(token);
            var read = await DomAsync(new { op = "read", pageOrigin = Page.Origin, selector, token = String(snapshot, "token") }, token); Check(read);
            bool matches = step.Kind switch {
                StepKind.ToggleOn or StepKind.ToggleOff => String(read, "state") == String(mutation, "wanted"),
                StepKind.SelectItem => String(read, Flag(mutation, "verifyState") ? "state" : "value") == String(mutation, "wanted"),
                StepKind.ScrollIntoView => Flag(read, "inside"),
                _ => String(read, "value") == String(mutation, "wanted")
            };
            if (!matches) throw new MotorException("Gönderimden sonra okunan değer beklenenden farklı; tekrar gönderilmedi.");
            return new(number, RunStatus.Verified, Flag(mutation, "noChange") ? "Öğe zaten istenen durumda; işlem gönderilmedi, durum geri okundu." : "İşlemin sonucu geri okunarak doğrulandı.", sent);
        }
        catch (DialogOpenedException ex) when (sent) { return new(number, RunStatus.Dispatched, ex.Message, true); }
        catch (Exception ex)
        {
            MacroTrace.Error("cdp", MacroTrace.CurrentStage, "Electron adımı kesildi.", new { number, sent }, ex);
            bool deadline = ex is OperationCanceledException && !userToken.IsCancellationRequested;
            var status = sent ? RunStatus.Uncertain : userToken.IsCancellationRequested ? RunStatus.Cancelled
                : ex is MotorException { Unsupported: true } ? RunStatus.Unsupported : RunStatus.Failed;
            string message = deadline ? step.Kind switch {
                StepKind.WaitForElementGone => $"Öğe {step.TimeoutMs} ms içinde kaybolmadı.",
                StepKind.WaitForText => $"Beklenen metin {step.TimeoutMs} ms içinde görünmedi.",
                _ when hiddenSeen => $"Öğe bulundu ama {step.TimeoutMs} ms boyunca görünür olmadı (gizli veya boyutsuz); işlem gönderilmedi.",
                _ => $"Öğe veya işlem sonucu {step.TimeoutMs} ms içinde görünmedi."
            } : status == RunStatus.Cancelled ? "Makro kullanıcı tarafından iptal edildi." : ex.Message;
            if (sent) message = "İşlemin sonucu belirsiz; tekrar gönderilmedi. " + message;
            return new(number, status, message, sent);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_dialog.Handler != null) _browser.Cdp.EventReceived -= _dialog.Handler;
        using var cleanup = new CancellationTokenSource(1000);
        try { await _browser.Cdp.SendAsync("Target.detachFromTarget", new { sessionId = _sessionId }, token: cleanup.Token); } catch { }
    }
}

internal sealed class DialogOpenedException(string message) : MotorException(message);
