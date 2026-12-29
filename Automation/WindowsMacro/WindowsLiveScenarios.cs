using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CustomTouchpad;

// Acceptance scenarios on our own WinForms fixture (plan stage 1). Every effect is checked from the
// fixture's own state.json; popup elements are selected by screen point like the AltGr picker does.
internal static class WindowsLiveScenarios
{
    public static int Run(string directory, string? only = null)
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        var results = new List<object>(); int failures = 0;
        // Optional, for repeated diagnosis of one scenario: CUSTOM_TOUCHPAD_SCENARIO=<name prefix>, CUSTOM_TOUCHPAD_SCENARIO_REPEAT=<n>.
        string filter = only ?? Environment.GetEnvironmentVariable("CUSTOM_TOUCHPAD_SCENARIO") ?? "";
        int repeat = int.TryParse(Environment.GetEnvironmentVariable("CUSTOM_TOUCHPAD_SCENARIO_REPEAT"), out int count) ? Math.Clamp(count, 1, 50) : 1;
        for (int round = 0; round < repeat; round++)
        foreach (var (name, scenario) in new (string, Action<Fixture, List<object>>)[] {
            ("1a_two_windows_same_process", TwoWindows), ("1b_modal_dialog", ModalDialog), ("1b_modal_opened_by_app", ModalOpenedByApp), ("1b_menu_popup", MenuPopup), ("1c_late_element", LateElement),
            ("1d_minimized_window", MinimizedWindow), ("1d_hidden_element", HiddenElement), ("1d_occluded_window", OccludedWindow), ("1d_scroll_into_view", ScrollIntoView),
            ("1e_ambiguous_selector", AmbiguousSelector), ("1f_interference", Interference),
            ("1g_cancel_and_pause", CancelAndPause), ("1h_slow_and_hung_window", SlowAndHungWindow), ("1p_performance", Performance),
            ("profile_two_applications_background", ApplicationProfiles), ("new_window_flow", NewWindowFlow) })
        {
            if (!name.StartsWith(filter, StringComparison.Ordinal)) continue;
            string runFolder = Path.Combine(folder, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(runFolder);
            var log = new List<object>();
            var watch = Stopwatch.StartNew();
            try
            {
                using var fixture = Fixture.Start(runFolder);
                scenario(fixture, log);
                results.Add(new { scenario = name, passed = true, runFolder, elapsedMs = watch.ElapsedMilliseconds, log });
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failures++;
                results.Add(new { scenario = name, passed = false, runFolder, elapsedMs = watch.ElapsedMilliseconds, error = ex.Message, detail = ex.ToString(), log });
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }
        File.WriteAllText(Path.Combine(folder, "scenario-results.json"), JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), failures, results,
            scope = "own WinForms fixture child process only; real settings and user applications untouched" }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Windows scenarios: {results.Count - failures}/{results.Count}; {folder}");
        return failures == 0 ? 0 : 1;
    }

    private static void ApplicationProfiles(Fixture a, List<object> log)
    {
        // Two distinct, verified full executable paths are required to represent two applications.
        // The apphost still uses this build's N.dll; no packages, user applications or AppData are involved.
        string executable = Path.ChangeExtension(typeof(WindowsLiveScenarios).Assembly.Location, ".exe");
        string secondExecutable = Path.Combine(Path.GetDirectoryName(executable)!, "N-profile-fixture-B.exe");
        File.Copy(executable, secondExecutable, true);
        string bFolder = Path.Combine(a.Folder, "fixture-B"); Directory.CreateDirectory(bFolder);
        try {
            using var b = Fixture.Start(bFolder, secondExecutable);
            // CenterScreen is a placement request, not an occlusion guarantee (monitor/DPI and
            // startup timing can differ). Establish equal native geometry BEFORE recording bounds.
            // Only this test's two verified fixture windows are involved; the assertion below stays.
            if (!GetWindowRect((IntPtr)a.Target.Handle, out var layout) || layout.Right <= layout.Left || layout.Bottom <= layout.Top
                || !SetWindowPos((IntPtr)b.Target.Handle, IntPtr.Zero, layout.Left, layout.Top, layout.Right - layout.Left, layout.Bottom - layout.Top, 0x0014)) // NOZORDER | NOACTIVATE
                throw new InvalidOperationException("Profil deneyi için ortak pencere geometrisi kurulamadı.");
            bool aligned = false; var layoutClock = Stopwatch.StartNew();
            do {
                Thread.Sleep(60);
                aligned = GetWindowRect((IntPtr)b.Target.Handle, out var other) && other.Left == layout.Left && other.Top == layout.Top
                    && other.Right == layout.Right && other.Bottom == layout.Bottom;
            } while (!aligned && layoutClock.ElapsedMilliseconds < 2000);
            if (!aligned) throw new InvalidOperationException("Profil deneyi pencereleri aynı geometriye yerleşmedi; makro gönderilmedi.");
            log.Add(new { test = "profile explicit shared geometry", layout.Left, layout.Top, layout.Right, layout.Bottom });
            var ai = a.Inspect(); var bi = b.Inspect();
            if (ai.Target.ProcessId == bi.Target.ProcessId || ai.Target.ExecutablePath.Equals(bi.Target.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("İki farklı uygulama kimliği/süreci oluşturulamadı.");
            string path = Path.Combine(a.Folder, "isolated-settings.json");
            var settings = new JsonVeriModeli(); settings.ozel_sablonlar["PROFILE_V"] = Enumerable.Range(0, 64).Select(i => new PointF2D(i, i)).ToList();
            File.WriteAllText(path, JsonSerializer.Serialize(settings, new JsonSerializerOptions { IncludeFields = true }));
            using var service = new WindowsMacroService(path + ".windows.json", () => new WindowsUiaDriver(), () => true);
            var inputA = Find(ai, "Edit", "fixtureInput"); var inputB = Find(bi, "Edit", "fixtureInput");
            // The condition and target deliberately refer to different applications.
            var macroA = new WindowsMacroDefinition { Name = "A öndeyken B'ye yaz", Target = bi.Target, Steps = new() {
                Step(WindowsStepKind.SetText, inputB.Selector, "profile-A-background"), Step(WindowsStepKind.WaitForText, inputB.Selector, "profile-A-background") } };
            var macroB = new WindowsMacroDefinition { Name = "B öndeyken A'ya yaz", Target = ai.Target, Steps = new() {
                Step(WindowsStepKind.SetText, inputA.Selector, "profile-B-background"), Step(WindowsStepKind.WaitForText, inputA.Selector, "profile-B-background") } };
            service.Save(macroA); service.Save(macroB);
            var store = new ProfileStore(path); store.Initialize(settings, service);
            var doc = store.Snapshot(); var trigger = TriggerRef.Gesture(doc.Gestures.Single().Id);
            var conditionA = ForegroundContextReader.Application(ForegroundContextReader.ForWindow((IntPtr)ai.Target.Handle)) ?? throw new InvalidOperationException("A kimliği okunamadı.");
            var conditionB = ForegroundContextReader.Application(ForegroundContextReader.ForWindow((IntPtr)bi.Target.Handle)) ?? throw new InvalidOperationException("B kimliği okunamadı.");
            store.SaveBinding(new() { TriggerRef = trigger, MacroId = doc.Macros.Single(m => m.StoreId == macroA.Id).Id, ContextCondition = new(ContextKind.ForegroundApplication, conditionA) });
            store.SaveBinding(new() { TriggerRef = trigger, MacroId = doc.Macros.Single(m => m.StoreId == macroB.Id).Id, ContextCondition = new(ContextKind.ForegroundApplication, conditionB) });
            // Reload from disk before dispatch: persistence is part of acceptance.
            doc = new ProfileStore(path).Snapshot(); var gestures = store.AvailableGestures(settings);
            foreach (var item in new[] { (Front: ai, Covered: inputB, Macro: macroA, Expected: "profile-A-background", TargetFixture: b),
                                         (Front: bi, Covered: inputA, Macro: macroB, Expected: "profile-B-background", TargetFixture: a) })
            {
                // This explicit FocusWindow is fixture SETUP. The selected macros below are ForegroundForbidden.
                var root = item.Front.Elements.First(e => e.ControlType == "Window" && e.Depth == 0).Selector;
                var setup = new WindowsMacroDefinition { Name = "test kurulumu: ön plan seç", Target = item.Front.Target,
                    ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly, Steps = new() { Step(WindowsStepKind.FocusWindow, root) } };
                Expect(service.RunAsync(setup).GetAwaiter().GetResult(), log, "explicit foreground setup", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
                Thread.Sleep(150);
                // Test setup only: Windows refuses SetForegroundWindow from a background process (foreground lock). A synthetic
                // Alt tap releases the lock for this test harness; the product's ForegroundForbidden macros never do this.
                for (int attempt = 0; attempt < 5 && Win32SharedNative.GetForegroundWindow() != (IntPtr)item.Front.Target.Handle; attempt++)
                {
                    keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);
                    SetForegroundWindow((IntPtr)item.Front.Target.Handle);
                    Thread.Sleep(150);
                }
                var before = ForegroundContextReader.Capture();
                if (before.Window != item.Front.Target.Handle || !before.Readable) throw new InvalidOperationException("Kurulum ön planı doğrulanamadı: " + before);
                var point = new NativePoint { X = item.Covered.Bounds.Left + item.Covered.Bounds.Width / 2, Y = item.Covered.Bounds.Top + item.Covered.Bounds.Height / 2 };
                IntPtr covering = Win32SharedNative.GetAncestor(WindowFromPoint(point), 2);
                GetWindowRect((IntPtr)item.Front.Target.Handle, out var frontRect);
                GetWindowRect((IntPtr)item.Macro.Target.Handle, out var targetRect);
                GetWindowThreadProcessId(covering, out uint coveringProcess);
                log.Add(new { test = "profile occlusion setup", before, capturedBounds = item.Covered.Bounds,
                    point = new { point.X, point.Y }, covering = covering.ToInt64(), coveringProcess,
                    frontRect = new { frontRect.Left, frontRect.Top, frontRect.Right, frontRect.Bottom },
                    targetRect = new { targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom } });
                if (covering.ToInt64() != before.Window) throw new InvalidOperationException("Hedef alanın başka süreçteki ön plan penceresiyle örtüldüğü doğrulanamadı.");
                var result = ProfileDispatcher.DispatchAsync(doc, trigger, before, gestures, service.AutomationDefinitions,
                    macro => service.RunAsync(macro)).GetAwaiter().GetResult();
                var after = ForegroundContextReader.Capture();
                log.Add(new { test = "profile background dispatch", before, after, covering = covering.ToInt64(), result,
                    condition = before.ExecutablePath, target = item.Macro.Target, item.Macro.ExecutionPolicy });
                if (result.Resolution.Kind != BindingResolutionKind.Selected || result.Resolution.Macro?.StoreId != item.Macro.Id
                    || result.Run?.Status != AutomationStatus.Verified || before.Window != after.Window || before.ProcessId != after.ProcessId)
                    throw new InvalidOperationException("Bağ seçimi/arka plan etkisi/odak koruması doğrulanamadı: " + JsonSerializer.Serialize(result));
                if (item.TargetFixture.State().GetProperty("text").GetString() != item.Expected)
                    throw new InvalidOperationException("Sonuç hedef uygulamanın kendi state.json verisinden doğrulanamadı.");
            }
            if (a.State().GetProperty("text").GetString() != "profile-B-background" || b.State().GetProperty("text").GetString() != "profile-A-background")
                throw new InvalidOperationException("İki makro kendi sabit hedefinde kalmadı.");
        }
        finally { if (File.Exists(secondExecutable)) File.Delete(secondExecutable); }
    }

    // 1a: a macro bound to one window never acts on another window of the same process with the same title/class.
    private static void NewWindowFlow(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect(); var open = Find(main, "Button", "fixtureOpenSecond");
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, open.Selector), log, "open second for recording");
        var recorded = fixture.WaitJson<WindowsWindowTarget>("second.json");
        var second = fixture.Service.InspectAsync((IntPtr)recorded.Handle).GetAwaiter().GetResult();
        var input = Find(second, "Edit", "fixtureInput");
        open = fixture.Service.ValidateRecordingAsync(main.Target, open).GetAwaiter().GetResult();
        input = fixture.Service.ValidateRecordingAsync(second.Target, input).GetAwaiter().GetResult();
        var draft = new WindowsDraft(); draft.Record(main.Target, open); draft.RecordNewWindow(second.Target, input);
        draft.SetKind(WindowsStepKind.SetText); draft.SetText("yeni pencerede doğrulandı");
        draft.Record(second.Target, input); draft.SetKind(WindowsStepKind.WaitForText); draft.SetText("yeni pencerede doğrulandı");
        fixture.Service.Save(draft.Definition());
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(d => d.Id == draft.Id);
        for (int attempt = 0; attempt < 2; attempt++) {
            fixture.Signal("close-second.signal"); fixture.WaitState(s => !s.GetProperty("secondOpen").GetBoolean(), "kayıt penceresi kapanmadı");
            var result = fixture.Service.RunAsync(stored).GetAwaiter().GetResult();
            Expect(result, log, "stored new-window replay " + attempt, WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
            fixture.WaitState(s => s.GetProperty("secondText").GetString() == "yeni pencerede doğrulandı", "yeni pencereye yazı ulaşmadı");
            if (fixture.State().GetProperty("text").GetString() != "ilk metin" || result.Steps.Count != 4
                || result.Steps[1].Status != WindowsRunStatus.Verified || result.Steps[1].Sent || !result.Steps[2].Sent)
                throw new InvalidOperationException("Geçiş veya bağımsız geri okuma başarısız; ilk pencere değişmiş olabilir.");
        }
    }

    private static void TwoWindows(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, Find(main, "Button", "fixtureOpenSecond").Selector), log, "open second");
        var secondTarget = fixture.WaitJson<WindowsWindowTarget>("second.json");
        if (secondTarget.Handle == main.Target.Handle || secondTarget.ProcessId != main.Target.ProcessId || secondTarget.Title != main.Target.Title)
            throw new InvalidOperationException("İkinci pencere aynı süreç ve başlıkla ayrı pencere olarak açılmadı.");
        var second = fixture.Service.InspectAsync((IntPtr)secondTarget.Handle).GetAwaiter().GetResult();
        if (second.Target.Handle != secondTarget.Handle) throw new InvalidOperationException("İnceleme ikinci pencere yerine başka pencereye bağlandı.");
        var secondInput = Find(second, "Edit", "fixtureInput");
        var macro = new WindowsMacroDefinition { Name = "ikinci pencere", Target = second.Target, Steps = new() {
            Step(WindowsStepKind.SetText, secondInput.Selector, "yalnız ikinci"),
            Step(WindowsStepKind.WaitForText, secondInput.Selector, "yalnız ikinci") } };
        fixture.Service.Save(macro);
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(item => item.Id == macro.Id);
        Expect(fixture.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "second window macro", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        var state = fixture.State();
        if (state.GetProperty("secondText").GetString() != "yalnız ikinci" || state.GetProperty("text").GetString() != "ilk metin")
            throw new InvalidOperationException("Makro yanlış pencereye yazdı veya ikinci pencereye yazmadı.");

        // The bound window closes while the same process and an identical window remain: no fallback.
        fixture.Signal("close-second.signal");
        fixture.WaitState(s => !s.GetProperty("secondOpen").GetBoolean(), "ikinci pencere kapanmadı");
        Expect(fixture.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "closed bound window", WindowsRunStatus.Failed);
        if (fixture.State().GetProperty("text").GetString() != "ilk metin") throw new InvalidOperationException("Kapanan pencerenin makrosu ilk pencereye kaydı.");

        // A macro bound to the first window with the same selector shape still targets only the first.
        var first = new WindowsMacroDefinition { Name = "ilk pencere", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, Find(main, "Edit", "fixtureInput").Selector, "yalnız ilk") } };
        Expect(fixture.Service.RunAsync(first).GetAwaiter().GetResult(), log, "first window macro", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        if (fixture.State().GetProperty("text").GetString() != "yalnız ilk") throw new InvalidOperationException("İlk pencere makrosu çalışmadı.");
    }

    // 1b: a modal dialog's elements are recorded by point, then a stored macro opens, fills, confirms and verifies it.
    private static void ModalDialog(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var open = Find(main, "Button", "fixtureOpenDialog").Selector;
        var mainInput = Find(main, "Edit", "fixtureInput").Selector;
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, open), log, "open dialog for recording");
        if (!JsonSerializer.Serialize(log[^1], new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Contains("Standart düğme")) throw new InvalidOperationException("Modal açan düğme standart düğme yoluyla gönderilmedi.");
        var points = fixture.WaitJson<JsonElement>("dialog.json");
        // Diagnostic: is the provider blocked only briefly after the modal-opening Invoke, or for the whole modal lifetime?
        WindowsElementSelector? probe = null;
        for (int attempt = 1; attempt <= 4 && probe == null; attempt++)
        {
            var clock = Stopwatch.StartNew();
            try { probe = fixture.PickPoint(main.Target, points.GetProperty("input")); log.Add(new { pickAttempt = attempt, ok = true, ms = clock.ElapsedMilliseconds }); }
            catch (Exception ex) { log.Add(new { pickAttempt = attempt, ok = false, ms = clock.ElapsedMilliseconds, error = ex.Message }); Thread.Sleep(1500); }
        }
        var dialogInput = probe ?? throw new InvalidOperationException("Modal açıkken diyalog öğesi noktadan seçilemedi (UIA zaman aşımı sürdü).");
        var ok = fixture.PickPoint(main.Target, points.GetProperty("ok"));
        var cancel = fixture.PickPoint(main.Target, points.GetProperty("cancel"));
        log.Add(new { recorded = new[] { dialogInput, ok, cancel }.Select(item => new { item.ControlType, item.AutomationId, item.Name, item.ScopeIsMain, item.ScopeName }) });
        if (dialogInput.ScopeIsMain || ok.ScopeIsMain || dialogInput.AutomationId != "dialogInput" || ok.AutomationId != "dialogOk")
            throw new InvalidOperationException("Diyalog öğeleri ana pencere dışındaki sahipli kapsamla kaydedilmedi.");

        // While the modal is open the owner is disabled: an action on the main window must not be sent.
        var blocked = Step(WindowsStepKind.SetText, mainInput, "engellenmiş yazı") with { TimeoutMs = 800 };
        var blockedResult = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "engelli", Target = main.Target, Steps = new() { blocked } }).GetAwaiter().GetResult();
        Expect(blockedResult, log, "action on owner blocked by modal", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        if (fixture.State().GetProperty("text").GetString() != "ilk metin") throw new InvalidOperationException("Modal açıkken ana pencereye yazıldı.");

        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, cancel), log, "cancel recording dialog");
        fixture.WaitState(s => !s.GetProperty("dialogOpen").GetBoolean() && s.GetProperty("status").GetString() == "dialog-cancelled", "kayıt diyaloğu kapanmadı");

        var macro = new WindowsMacroDefinition { Name = "modal diyalog", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, open),
            Step(WindowsStepKind.WaitForElement, dialogInput) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.SetText, dialogInput, "diyalog metni ğüş"),
            Step(WindowsStepKind.InvokeElement, ok),
            Step(WindowsStepKind.WaitForElementGone, dialogInput) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.WaitForText, status, "dialog:diyalog metni ğüş") with { TimeoutMs = 5000 } } };
        fixture.Service.Save(macro);
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(item => item.Id == macro.Id);
        Expect(fixture.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "stored modal macro", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        var state = fixture.State();
        if (state.GetProperty("dialogOpen").GetBoolean() || state.GetProperty("status").GetString() != "dialog:diyalog metni ğüş")
            throw new InvalidOperationException("Diyalog etkisi uygulamanın kendi durumundan doğrulanamadı.");
    }

    // 1b diagnostic: the same modal opened by the application itself (as after a physical click).
    // Recording and acting inside it must work; only the opening step differs from ModalDialog.
    private static void ModalOpenedByApp(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        fixture.Signal("open-dialog.signal");
        var points = fixture.WaitJson<JsonElement>("dialog.json");
        var clock = Stopwatch.StartNew();
        var dialogInput = fixture.PickPoint(main.Target, points.GetProperty("input"));
        var ok = fixture.PickPoint(main.Target, points.GetProperty("ok"));
        log.Add(new { pickedMs = clock.ElapsedMilliseconds, dialogInput.ScopeIsMain, dialogInput.ScopeName });
        if (dialogInput.ScopeIsMain || ok.AutomationId != "dialogOk") throw new InvalidOperationException("Diyalog öğeleri sahipli kapsamla kaydedilmedi.");
        var macro = new WindowsMacroDefinition { Name = "açık diyalog", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, dialogInput, "uygulama açtı"),
            Step(WindowsStepKind.InvokeElement, ok),
            Step(WindowsStepKind.WaitForElementGone, dialogInput) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.WaitForText, status, "dialog:uygulama açtı") with { TimeoutMs = 5000 } } };
        Expect(fixture.Service.RunAsync(macro).GetAwaiter().GetResult(), log, "macro inside app-opened modal", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        if (fixture.State().GetProperty("status").GetString() != "dialog:uygulama açtı") throw new InvalidOperationException("Diyalog etkisi doğrulanamadı.");
    }

    // 1b: a menu dropdown is a separate popup window; its item is recorded by point and invoked from a stored macro.
    private static void MenuPopup(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var root = main.Elements.Single(item => item.Selector.AutomationId == "fixtureMenuRoot" || item.Name == "İşlemler" && item.ControlType == "MenuItem");
        var openKind = root.Actions.Contains(WindowsStepKind.Expand) ? WindowsStepKind.Expand : WindowsStepKind.InvokeElement;
        log.Add(new { menuRootActions = root.Actions.Select(item => item.ToString()) });
        fixture.RunStep(main.Target, Step(openKind, root.Selector), log, "open menu for recording", allowUncertain: true);
        var points = fixture.WaitJson<JsonElement>("menu.json");
        var item = fixture.PickPoint(main.Target, points.GetProperty("item"));
        log.Add(new { recorded = new { item.ControlType, item.AutomationId, item.Name, item.ScopeIsMain, item.ScopeClassName } });
        var closeKind = root.Actions.Contains(WindowsStepKind.Collapse) ? WindowsStepKind.Collapse : WindowsStepKind.InvokeElement;
        fixture.RunStep(main.Target, Step(closeKind, root.Selector), log, "close menu after recording", allowUncertain: true);
        fixture.WaitFile("menu.json", present: false);

        var macro = new WindowsMacroDefinition { Name = "menü", Target = main.Target, Steps = new() {
            Step(openKind, root.Selector),
            Step(WindowsStepKind.WaitForElement, item) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.InvokeElement, item),
            Step(WindowsStepKind.WaitForText, Find(main, "Edit", "fixtureStatus").Selector, "menu-clicked") with { TimeoutMs = 5000 } } };
        fixture.Service.Save(macro);
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(entry => entry.Id == macro.Id);
        var menuRun = fixture.Service.RunAsync(stored).GetAwaiter().GetResult();
        if (menuRun.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched))
            log.Add(new { failureWindows = ProcessWindows(main.Target.ProcessId), menuFileExists = File.Exists(Path.Combine(fixture.Folder, "menu.json")) });
        Expect(menuRun, log, "stored menu macro", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        if (fixture.State().GetProperty("status").GetString() != "menu-clicked") throw new InvalidOperationException("Menü etkisi doğrulanamadı.");
    }

    // 1c: an element that appears 1.5 s after its trigger. Recorded once while present, then the stored
    // macro must wait for it; if it never appears, nothing may be sent and no success reported.
    private static void LateElement(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var create = Find(main, "Button", "fixtureLateCreate").Selector;
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        if (main.Elements.Any(item => item.Selector.AutomationId == "fixtureLateButton")) throw new InvalidOperationException("Geç öğe baştan vardı.");

        // Recording: trigger once, wait for it to exist, pick it from a fresh inspection.
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, create), log, "create late element for recording");
        fixture.WaitState(s => s.GetProperty("lateExists").GetBoolean(), "geç öğe oluşmadı");
        var late = Find(fixture.Inspect(), "Button", "fixtureLateButton").Selector;
        fixture.Signal("reset-late.signal");
        fixture.WaitState(s => !s.GetProperty("lateExists").GetBoolean(), "geç öğe kaldırılmadı");

        // Negative first: the element never appears (no trigger). Waiting and acting must both end without success or dispatch.
        var watch = Stopwatch.StartNew();
        var neverWait = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "hiç gelmeyen bekleme", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult();
        log.Add(new { neverWaitMs = watch.ElapsedMilliseconds });
        Expect(neverWait, log, "wait for element that never appears", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        var neverAct = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "hiç gelmeyen tıklama", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, late) with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult();
        Expect(neverAct, log, "act on element that never appears", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        if (fixture.State().GetProperty("status").GetString() != "ready") throw new InvalidOperationException("Var olmayan öğe için bir şey gönderildi.");

        // Too-short wait: the element appears after 1.5 s but the step allows only 500 ms.
        var shortWait = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "kısa bekleme", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, create),
            Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 500 },
            Step(WindowsStepKind.InvokeElement, late) } }).GetAwaiter().GetResult();
        Expect(shortWait, log, "wait shorter than element delay", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        if (shortWait.Steps.Count != 2) throw new InvalidOperationException("Zaman aşımından sonra sonraki adım çalıştı.");
        fixture.WaitState(s => s.GetProperty("lateExists").GetBoolean(), "kısa bekleme sonrası öğe oluşmadı");
        if (fixture.State().GetProperty("status").GetString() != "ready") throw new InvalidOperationException("Zaman aşımından sonra geç öğeye tıklandı.");
        fixture.Signal("reset-late.signal");
        fixture.WaitState(s => !s.GetProperty("lateExists").GetBoolean(), "geç öğe kaldırılmadı");

        // Stored macro with an explicit wait.
        var macro = new WindowsMacroDefinition { Name = "geç öğe", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, create),
            Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.InvokeElement, late),
            Step(WindowsStepKind.WaitForText, status, "late-clicked") with { TimeoutMs = 5000 } } };
        fixture.Service.Save(macro);
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(item => item.Id == macro.Id);
        Expect(fixture.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "stored macro with wait", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        if (fixture.State().GetProperty("status").GetString() != "late-clicked") throw new InvalidOperationException("Geç öğe etkisi doğrulanamadı.");
        fixture.Signal("reset-late.signal");
        fixture.WaitState(s => !s.GetProperty("lateExists").GetBoolean() && s.GetProperty("status").GetString() == "ready", "geç öğe kaldırılmadı");

        // Without an explicit wait the action step itself waits within its own timeout.
        var direct = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "beklemesiz", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, create),
            Step(WindowsStepKind.InvokeElement, late) with { TimeoutMs = 5000 },
            Step(WindowsStepKind.WaitForText, status, "late-clicked") with { TimeoutMs = 5000 } } }).GetAwaiter().GetResult();
        Expect(direct, log, "action step waits for late element", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        if (fixture.State().GetProperty("status").GetString() != "late-clicked") throw new InvalidOperationException("Beklemesiz geç öğe etkisi doğrulanamadı.");
    }

    private static readonly WindowsRunStatus[] AnyStatus = Enum.GetValues<WindowsRunStatus>();

    // 1d: the engine refuses actions on a minimized window (no dispatch), and an explicit FocusWindow step restores it.
    private static void MinimizedWindow(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var input = Find(main, "Edit", "fixtureInput").Selector;
        var root = main.Elements.First(item => item.ControlType == "Window" && item.Depth == 0).Selector;
        fixture.Signal("minimize.signal");
        fixture.WaitState(s => s.GetProperty("minimized").GetBoolean(), "pencere küçültülmedi");
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "küçükken yaz", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, input, "küçükken") with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult(),
            log, "write while minimized", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        var state = fixture.State();
        if (state.GetProperty("text").GetString() != "ilk metin" || !state.GetProperty("minimized").GetBoolean())
            throw new InvalidOperationException("Küçültülmüş pencereye yazıldı veya pencere sessizce açıldı.");
        // Informative: is a read-only wait possible while minimized?
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "küçükken oku", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.WaitForText, input, "ilk metin") with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult(),
            log, "read while minimized (informative)", AnyStatus);
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "öne getir ve yaz", ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly, Target = main.Target, Steps = new() {
            Step(WindowsStepKind.FocusWindow, root),
            Step(WindowsStepKind.SetText, input, "geri geldi") } }).GetAwaiter().GetResult(),
            log, "focus restores then write", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        state = fixture.State();
        if (state.GetProperty("minimized").GetBoolean() || state.GetProperty("text").GetString() != "geri geldi")
            throw new InvalidOperationException("Öne getirme pencereyi açmadı veya yazı doğrulanamadı.");
    }

    // 1d: an element hidden after recording is never acted on; it is acted on again once visible.
    private static void HiddenElement(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var hideable = Find(main, "Button", "fixtureHideable").Selector;
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        fixture.Signal("hide-button.signal");
        fixture.WaitState(s => !s.GetProperty("hideableVisible").GetBoolean(), "öğe gizlenmedi");
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "gizliye tıkla", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, hideable) with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult(),
            log, "invoke hidden element", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        if (fixture.State().GetProperty("status").GetString() != "ready") throw new InvalidOperationException("Gizli öğeye tıklandı.");
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "gizlendi mi", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.WaitForElementGone, hideable) with { TimeoutMs = 2000 } } }).GetAwaiter().GetResult(),
            log, "wait gone on hidden element", WindowsRunStatus.Verified);
        fixture.Signal("show-button.signal");
        fixture.WaitState(s => s.GetProperty("hideableVisible").GetBoolean(), "öğe geri gelmedi");
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "görünene tıkla", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, hideable),
            Step(WindowsStepKind.WaitForText, status, "hideable-clicked") } }).GetAwaiter().GetResult(),
            log, "invoke after shown again", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
    }

    // 1d: a window fully covered by another top-most window is still automated without the physical cursor.
    private static void OccludedWindow(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        fixture.Signal("overlay.signal");
        fixture.WaitState(s => s.GetProperty("overlay").GetBoolean(), "örtü açılmadı");
        Thread.Sleep(300);
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "örtü altında", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, Find(main, "Edit", "fixtureInput").Selector, "örtü altında"),
            Step(WindowsStepKind.InvokeElement, Find(main, "Button", "fixtureButton").Selector),
            Step(WindowsStepKind.WaitForText, Find(main, "Edit", "fixtureStatus").Selector, "button-clicked") } }).GetAwaiter().GetResult(),
            log, "act under overlay", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        var state = fixture.State();
        if (state.GetProperty("text").GetString() != "örtü altında" || state.GetProperty("status").GetString() != "button-clicked" || !state.GetProperty("overlay").GetBoolean())
            throw new InvalidOperationException("Örtülü pencerede etki doğrulanamadı.");
        fixture.Signal("overlay-off.signal");
    }

    // 1d: a list item scrolled out of view is brought into view with ScrollIntoView, then selected.
    private static void ScrollIntoView(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var item = main.Elements.Single(element => element.ControlType == "ListItem" && element.Name == "öğe 45");
        log.Add(new { offscreenItemActions = item.Actions.Select(action => action.ToString()), item.Method });
        if (!item.Actions.Contains(WindowsStepKind.ScrollIntoView)) throw new InvalidOperationException("Görünmeyen liste öğesi görünüme kaydırma sunmuyor.");
        // Informative: is a direct select on the scrolled-out item refused?
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "kaydırmadan seç", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SelectItem, item.Selector) with { TimeoutMs = 1000 } } }).GetAwaiter().GetResult(),
            log, "select without scrolling (informative)", AnyStatus);
        var before = fixture.State();
        log.Add(new { afterDirectSelect = before.GetProperty("longSelection").ToString(), topIndex = before.GetProperty("longTopIndex").GetInt32() });
        var target = main.Elements.Single(element => element.ControlType == "ListItem" && element.Name == "öğe 52");
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "kaydır ve seç", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.ScrollIntoView, target.Selector),
            Step(WindowsStepKind.SelectItem, target.Selector) } }).GetAwaiter().GetResult(),
            log, "scroll into view then select", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        var state = fixture.State();
        if (state.GetProperty("longSelection").GetString() != "öğe 52" || state.GetProperty("longTopIndex").GetInt32() <= before.GetProperty("longTopIndex").GetInt32() && before.GetProperty("longTopIndex").GetInt32() == 0)
            throw new InvalidOperationException("Liste öğesi görünüme kaydırılıp seçilemedi.");
    }

    // 1e: a selector that matches more than one element is never resolved to the first one.
    private static void AmbiguousSelector(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        object Describe(WindowsElementInfo item) => new { item.Name, item.Selector.AutomationId, item.Selector.ClassName,
            ancestors = item.Selector.Ancestors.Select(part => part.ControlType + ":" + part.Name + ":" + part.AutomationId) };
        string Status() => fixture.State().GetProperty("status").GetString() ?? "";
        void Reset() { fixture.Signal("reset-status.signal"); fixture.WaitState(s => s.GetProperty("status").GetString() == "ready", "durum sıfırlanmadı"); }

        // (a) Two indistinguishable buttons: same text, same parent, no Name/AutomationId.
        var saves = main.Elements.Where(item => item.ControlType == "Button" && item.Name == "Kaydet").ToList();
        log.Add(new { saveCount = saves.Count, saves = saves.Select(Describe) });
        if (saves.Count != 2) throw new InvalidOperationException("İki 'Kaydet' düğmesi incelemede görünmedi.");
        bool identical = WindowsSelectorMatching.Element(saves[0].Selector, saves[1].Selector with { RuntimeId = saves[0].Selector.RuntimeId });
        log.Add(new { savesSelectorIdentical = identical });
        foreach (var save in saves)
        {
            var result = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "belirsiz kaydet", Target = main.Target, Steps = new() {
                Step(WindowsStepKind.InvokeElement, save.Selector) with { TimeoutMs = 1500 } } }).GetAwaiter().GetResult();
            if (identical)
            {
                Expect(result, log, "invoke indistinguishable button", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
                if (Status() != "ready") throw new InvalidOperationException("Belirsiz seçiciyle bir düğmeye tıklandı: " + Status());
            }
            else
            {
                // If the provider does expose a distinguishing id, each selector must hit exactly its own button.
                Expect(result, log, "invoke distinguishable 'Kaydet'", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
                string expected = saves.IndexOf(save) == 0 ? "save-a" : "save-b";
                fixture.WaitState(s => s.GetProperty("status").GetString() is "save-a" or "save-b", "kaydet etkisi yok");
                log.Add(new { clicked = Status(), expectedByOrder = expected });
                Reset();
            }
        }

        // (b) Same text inside differently titled groups: the group anchor makes each selector unique.
        var applies = main.Elements.Where(item => item.ControlType == "Button" && item.Name == "Uygula").ToList();
        log.Add(new { applies = applies.Select(Describe) });
        foreach (var (group, expected) in new[] { ("Sol grup", "apply-left"), ("Sağ grup", "apply-right") })
        {
            var apply = applies.Single(item => item.Selector.Ancestors.Any(part => part.Name == group));
            Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = group, Target = main.Target, Steps = new() {
                Step(WindowsStepKind.InvokeElement, apply.Selector),
                Step(WindowsStepKind.WaitForText, Find(main, "Edit", "fixtureStatus").Selector, expected) } }).GetAwaiter().GetResult(),
                log, "invoke 'Uygula' in " + group, WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
            if (Status() != expected) throw new InvalidOperationException(group + " yerine başka düğmeye tıklandı: " + Status());
            Reset();
        }

        // (c) Unique when recorded, ambiguous later: a twin appears; nothing may be sent until it disappears.
        var send = main.Elements.Single(item => item.ControlType == "Button" && item.Name == "Gönder");
        var macro = new WindowsMacroDefinition { Name = "gönder", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, send.Selector) with { TimeoutMs = 1500 } } };
        fixture.Service.Save(macro);
        var stored = new WindowsMacroStore(fixture.Service.StorePath).Definitions.Single(item => item.Id == macro.Id);
        fixture.Signal("duplicate-send.signal");
        fixture.WaitState(s => s.GetProperty("sendTwin").GetBoolean(), "ikiz düğme oluşmadı");
        var twinRun = fixture.Service.RunAsync(stored).GetAwaiter().GetResult();
        Expect(twinRun, log, "stored macro after twin appeared", WindowsRunStatus.Failed, WindowsRunStatus.Cancelled);
        if (Status() != "ready") throw new InvalidOperationException("İkiz varken bir 'Gönder' düğmesine tıklandı: " + Status());
        if (!twinRun.Message.Contains("birden fazla", StringComparison.OrdinalIgnoreCase))
            log.Add(new { note = "ambiguity reported without explicit 'birden fazla' message", twinRun.Message });
        fixture.Signal("unduplicate-send.signal");
        fixture.WaitState(s => !s.GetProperty("sendTwin").GetBoolean(), "ikiz düğme kaldırılmadı");
        Expect(fixture.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "stored macro after twin removed", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        fixture.WaitState(s => s.GetProperty("status").GetString() == "send-1", "tekil 'Gönder' tıklanmadı");
    }

    // 1f: the application or the user changes the target while the macro acts. A mutation is sent at most once,
    // success is reported only when read back, and an uncertain step stops the macro (later steps never run).
    private static void Interference(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var input = Find(main, "Edit", "fixtureInput").Selector;
        var check = main.Elements.Single(item => item.ControlType == "CheckBox" && item.Selector.AutomationId == "fixtureCheck").Selector;
        var update = Find(main, "Button", "fixtureButton").Selector;
        int Counter(string name) => fixture.State().GetProperty(name).GetInt32();
        string Status() => fixture.State().GetProperty("status").GetString() ?? "";

        // (0) Does the application get a change notification / modified flag when the engine writes?
        var singleInput = Find(main, "Edit", "fixtureSingle").Selector;
        var before0 = fixture.State();
        var notify = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "bildirim", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, input, "bildirim çok satır"), Step(WindowsStepKind.SetText, singleInput, "bildirim tek satır"),
            Step(WindowsStepKind.AppendText, input, " ek") } }).GetAwaiter().GetResult();
        var after0 = fixture.State();
        log.Add(new { notification = new { status = notify.Status.ToString(), steps = notify.Steps.Select(s => s.Status.ToString() + ": " + s.Message),
            multilineChangesBefore = before0.GetProperty("inputChanges").GetInt32(), multilineChangesAfter = after0.GetProperty("inputChanges").GetInt32(),
            singleChangesBefore = before0.GetProperty("singleChanges").GetInt32(), singleChangesAfter = after0.GetProperty("singleChanges").GetInt32(),
            multilineModified = after0.GetProperty("inputModified").GetBoolean(), singleModified = after0.GetProperty("singleModified").GetBoolean(),
            text = after0.GetProperty("text").GetString(), singleText = after0.GetProperty("singleText").GetString() } });
        Expect(notify, log, "writes notify the application", WindowsRunStatus.Verified);
        // At least one notification per write (a replace may notify more than once); both edits marked modified.
        if (after0.GetProperty("inputChanges").GetInt32() - before0.GetProperty("inputChanges").GetInt32() < 2
            || after0.GetProperty("singleChanges").GetInt32() - before0.GetProperty("singleChanges").GetInt32() < 1
            || !after0.GetProperty("inputModified").GetBoolean() || !after0.GetProperty("singleModified").GetBoolean()
            || after0.GetProperty("text").GetString() != "bildirim çok satır ek" || after0.GetProperty("singleText").GetString() != "bildirim tek satır")
            throw new InvalidOperationException("Uygulama yazılan metinden haberdar olmadı (değişti olayı/değiştirildi işareti eksik).");
        var cleared = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "temizle", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.ClearText, singleInput) } }).GetAwaiter().GetResult();
        Expect(cleared, log, "clear notifies the application", WindowsRunStatus.Verified);
        var afterClear = fixture.State();
        if (afterClear.GetProperty("singleText").GetString() != "" || afterClear.GetProperty("singleChanges").GetInt32() <= after0.GetProperty("singleChanges").GetInt32())
            throw new InvalidOperationException("Temizleme uygulamaya bildirilmedi.");
        fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "geri", Target = main.Target, Steps = new() { Step(WindowsStepKind.SetText, input, "ilk metin") } }).GetAwaiter().GetResult();

        // (a) The written text is changed immediately (synchronously) by the application/user.
        fixture.Signal("normalize-on.signal"); Thread.Sleep(300);
        var normalized = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "araya giren yazı", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, input, "makro metni"), Step(WindowsStepKind.InvokeElement, update) } }).GetAwaiter().GetResult();
        Expect(normalized, log, "text changed right after write", WindowsRunStatus.Uncertain);
        var state = fixture.State();
        if (normalized.Steps.Count != 1 || state.GetProperty("macroWrites").GetInt32() != 1 || Status() != "ready"
            || state.GetProperty("text").GetString() != "makro metni (kullanıcı)")
            throw new InvalidOperationException("Değiştirilen yazı tekrar gönderildi, başarı sayıldı veya sonraki adım çalıştı.");
        fixture.Signal("normalize-off.signal");

        // (b) The checkbox is reverted immediately.
        fixture.Signal("lockcheck-on.signal"); Thread.Sleep(300);
        var locked = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "geri alınan işaret", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.ToggleOn, check), Step(WindowsStepKind.InvokeElement, update) } }).GetAwaiter().GetResult();
        Expect(locked, log, "checkbox reverted right after toggle", WindowsRunStatus.Uncertain);
        state = fixture.State();
        if (locked.Steps.Count != 1 || state.GetProperty("checkAttempts").GetInt32() != 1 || state.GetProperty("check").GetBoolean() || Status() != "ready")
            throw new InvalidOperationException("Geri alınan işaret tekrar denendi, başarı sayıldı veya sonraki adım çalıştı.");
        fixture.Signal("lockcheck-off.signal");

        // (c) A user keeps typing every 15 ms. Any outcome is allowed per run, but: at most one write per run,
        // Verified only if the macro text really reached the field, and no later step after a non-success.
        fixture.Signal("typer-on.signal");
        fixture.WaitState(s => s.GetProperty("typing").GetBoolean(), "yazıcı başlamadı");
        var outcomes = new List<object>();
        for (int run = 0; run < 10; run++)
        {
            int writesBefore = Counter("macroWrites");
            var result = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "yazarken yaz", Target = main.Target, Steps = new() {
                Step(WindowsStepKind.SetText, input, "makro metni") with { TimeoutMs = 1500 } } }).GetAwaiter().GetResult();
            int writes = Counter("macroWrites") - writesBefore;
            outcomes.Add(new { run, status = result.Status.ToString(), writes, result.Message });
            if (writes > 1) throw new InvalidOperationException($"Tek koşuda {writes} kez yazıldı (tekrar gönderilmiş).");
            if (result.Status == WindowsRunStatus.Verified && writes != 1) throw new InvalidOperationException("Yazı alana ulaşmadan doğrulandı sayıldı.");
            if (result.Status is WindowsRunStatus.Failed && writes != 0) throw new InvalidOperationException("Gönderilmedi denen yazı alana ulaştı.");
        }
        fixture.Signal("typer-off.signal");
        log.Add(new { typingOutcomes = outcomes });
    }

    // 1g: stopping a running macro. Cancel/stop interrupts the current wait or delay promptly, later steps never run,
    // completed steps are kept, a second macro is refused while one runs, and the service works again afterwards.
    private static void CancelAndPause(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var input = Find(main, "Edit", "fixtureInput").Selector;
        var create = Find(main, "Button", "fixtureLateCreate").Selector;
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, create), log, "create late element for recording");
        fixture.WaitState(s => s.GetProperty("lateExists").GetBoolean(), "geç öğe oluşmadı");
        var late = Find(fixture.Inspect(), "Button", "fixtureLateButton").Selector;
        fixture.Signal("reset-late.signal");
        fixture.WaitState(s => !s.GetProperty("lateExists").GetBoolean(), "geç öğe kaldırılmadı");
        string Text() => fixture.State().GetProperty("text").GetString() ?? "";

        WindowsMacroDefinition Waiting(string name, WindowsMacroStep middle) => new() { Name = name, Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, input, "önce " + name), middle, Step(WindowsStepKind.SetText, input, "sonra " + name) } };

        // Runs the macro, triggers the stop after delayMs, and checks latency, step results and that step 3 never ran.
        void StopDuring(string name, WindowsMacroStep middle, Action<CancellationTokenSource> stop, int delayMs = 1000)
        {
            using var cts = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();
            var running = fixture.Service.RunAsync(Waiting(name, middle), cts.Token);
            Thread.Sleep(delayMs);
            long stopAt = clock.ElapsedMilliseconds; stop(cts);
            var result = running.GetAwaiter().GetResult();
            long latency = clock.ElapsedMilliseconds - stopAt;
            log.Add(new { name, stopLatencyMs = latency, totalMs = clock.ElapsedMilliseconds });
            Expect(result, log, name, WindowsRunStatus.Cancelled);
            if (latency > 1500) throw new InvalidOperationException($"{name}: durdurma {latency} ms sonra etkili oldu.");
            if (result.Steps.Count != 2 || result.Steps[0].Status != WindowsRunStatus.Verified || result.Steps[1].Status != WindowsRunStatus.Cancelled)
                throw new InvalidOperationException(name + ": tamamlanan adım korunmadı veya yanlış adım iptal edildi.");
            if (Text() != "önce " + name) throw new InvalidOperationException(name + ": iptalden sonra sonraki adım çalıştı.");
        }

        // (a) Caller cancellation during a long wait for an element that never appears.
        StopDuring("bekleme iptali", Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 10000 }, cts => cts.Cancel());
        // (b) Service-wide stop (tray / emergency stop path) during the same wait.
        StopDuring("servis durdurma", Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 10000 }, _ => fixture.Service.CancelPending());
        // (c) Cancellation during a deliberate 10 s delay.
        StopDuring("gecikme iptali", Step(WindowsStepKind.Delay, input, "10000"), cts => cts.Cancel());

        // (d) Busy: a second macro while one is running is refused and sends nothing.
        using (var cts = new CancellationTokenSource())
        {
            var first = fixture.Service.RunAsync(Waiting("meşgul", Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 10000 }), cts.Token);
            Thread.Sleep(700);
            var second = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "ikinci", Target = main.Target, Steps = new() {
                Step(WindowsStepKind.SetText, input, "ikinci makro") } }).GetAwaiter().GetResult();
            Expect(second, log, "second macro while busy", WindowsRunStatus.Busy);
            if (Text() == "ikinci makro") throw new InvalidOperationException("Meşgulken ikinci makro yazdı.");
            cts.Cancel(); first.GetAwaiter().GetResult();
        }

        // (e) Pause (command mode off) while a step is waiting. Later steps must never run; measure whether the
        // current wait is interrupted or runs to its own timeout.
        {
            var clock = Stopwatch.StartNew();
            var running = fixture.Service.RunAsync(Waiting("duraklatma", Step(WindowsStepKind.WaitForElement, late) with { TimeoutMs = 6000 }));
            Thread.Sleep(1000); fixture.Allowed = false; long pausedAt = clock.ElapsedMilliseconds;
            var result = running.GetAwaiter().GetResult();
            long latency = clock.ElapsedMilliseconds - pausedAt;
            log.Add(new { name = "duraklatma", pauseLatencyMs = latency, status = result.Status.ToString(), steps = result.Steps.Select(s => s.Status + ": " + s.Message) });
            if (Text() != "önce duraklatma") throw new InvalidOperationException("Duraklatmadan sonra sonraki adım çalıştı.");
            if (latency > 500 || result.Status != WindowsRunStatus.Cancelled || !result.Message.Contains("duraklatıldı"))
                throw new InvalidOperationException($"Duraklatma süren beklemeyi {latency} ms'de kesti veya nedeni bildirilmedi: {result.Message}");
            var refused = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "duraklatılmışken", Target = main.Target, Steps = new() {
                Step(WindowsStepKind.SetText, input, "duraklatılmışken") } }).GetAwaiter().GetResult();
            Expect(refused, log, "start while paused", WindowsRunStatus.Cancelled, WindowsRunStatus.Failed);
            if (Text() == "duraklatılmışken") throw new InvalidOperationException("Duraklatılmışken makro yazdı.");
            fixture.Allowed = true;
        }

        // (e2) Pause while an ACTION step is still waiting for its target: the target appears during the pause.
        {
            fixture.Signal("reset-status.signal");
            var clock = Stopwatch.StartNew();
            var running = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "duraklatmada eylem", Target = main.Target, Steps = new() {
                Step(WindowsStepKind.InvokeElement, create), Step(WindowsStepKind.InvokeElement, late) with { TimeoutMs = 5000 } } });
            Thread.Sleep(400); fixture.Allowed = false; long pausedAt = clock.ElapsedMilliseconds;
            var result = running.GetAwaiter().GetResult();
            Thread.Sleep(400);
            string status = fixture.State().GetProperty("status").GetString() ?? "";
            log.Add(new { name = "duraklatmada bekleyen eylem", pausedAtMs = pausedAt, totalMs = clock.ElapsedMilliseconds, status = result.Status.ToString(),
                steps = result.Steps.Select(s => s.Status + ": " + s.Message), appStatus = status, actionSentWhilePaused = status == "late-clicked" });
            fixture.Allowed = true;
            fixture.Signal("reset-late.signal");
            fixture.WaitState(s => !s.GetProperty("lateExists").GetBoolean(), "geç öğe kaldırılmadı");
            if (status == "late-clicked") throw new InvalidOperationException("Duraklatılmışken bekleyen tıklama gönderildi.");
        }

        // (f) After all stops the service still works.
        Expect(fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "sonra", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.SetText, input, "yeniden çalışıyor") } }).GetAwaiter().GetResult(), log, "service works after stops", WindowsRunStatus.Verified);
        if (Text() != "yeniden çalışıyor") throw new InvalidOperationException("Durdurmalardan sonra servis çalışmadı.");
    }

    // 1h: a window that appears only after 5 s — once while the app stays responsive, once after a 5 s UI hang
    // ("Not responding"). Checks the step deadline, the user-visible notices and the timeout wording.
    private static void SlowAndHungWindow(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        var slow = Find(main, "Button", "fixtureSlowDialog").Selector;
        var hang = Find(main, "Button", "fixtureHangDialog").Selector;
        var notices = new List<string>(); var clock = Stopwatch.StartNew();
        fixture.Service.Notice += message => { lock (notices) notices.Add($"{clock.ElapsedMilliseconds} ms: {message}"); };

        // Record the dialog's elements once (opened by the app itself).
        fixture.Signal("open-dialog.signal");
        var points = fixture.WaitJson<JsonElement>("dialog.json");
        var dialogInput = fixture.PickPoint(main.Target, points.GetProperty("input"));
        var ok = fixture.PickPoint(main.Target, points.GetProperty("ok"));
        var cancel = fixture.PickPoint(main.Target, points.GetProperty("cancel"));
        fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, cancel), log, "close recording dialog");
        fixture.WaitState(s => !s.GetProperty("dialogOpen").GetBoolean(), "kayıt diyaloğu kapanmadı");
        void CloseLateDialog()
        {
            var late = fixture.WaitJson<JsonElement>("dialog.json");
            fixture.RunStep(main.Target, Step(WindowsStepKind.InvokeElement, cancel), log, "close late dialog");
            fixture.WaitState(s => !s.GetProperty("dialogOpen").GetBoolean(), "geç diyalog kapanmadı");
        }

        // (a) Default 3 s wait is shorter than the 5 s window: clear timeout failure, nothing typed.
        var shortRun = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "kısa bekleme", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, slow), Step(WindowsStepKind.WaitForElement, dialogInput), Step(WindowsStepKind.SetText, dialogInput, "yazılmamalı") } }).GetAwaiter().GetResult();
        Expect(shortRun, log, "3 s wait for 5 s window", WindowsRunStatus.Failed);
        if (!shortRun.Message.Contains("sn içinde tamamlanamadı")) throw new InvalidOperationException("Zaman aşımı açıkça bildirilmedi: " + shortRun.Message);
        CloseLateDialog();

        // (b) Responsive app, 8 s wait.
        var slowRun = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "yavaş pencere", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, slow), Step(WindowsStepKind.WaitForElement, dialogInput) with { TimeoutMs = 8000 },
            Step(WindowsStepKind.SetText, dialogInput, "yavaş"), Step(WindowsStepKind.InvokeElement, ok),
            Step(WindowsStepKind.WaitForText, status, "dialog:yavaş") with { TimeoutMs = 5000 } } }).GetAwaiter().GetResult();
        Expect(slowRun, log, "responsive app, window after 5 s", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);

        // (c) App UI thread hangs 5 s, then opens the window; 10 s wait.
        var hangClock = Stopwatch.StartNew();
        var hangRun = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "donan pencere", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, hang), Step(WindowsStepKind.WaitForElement, dialogInput) with { TimeoutMs = 10000 },
            Step(WindowsStepKind.SetText, dialogInput, "donma"), Step(WindowsStepKind.InvokeElement, ok),
            Step(WindowsStepKind.WaitForText, status, "dialog:donma") with { TimeoutMs = 5000 } } }).GetAwaiter().GetResult();
        log.Add(new { hungRunMs = hangClock.ElapsedMilliseconds });
        lock (notices) log.Add(new { notices = notices.ToList() });
        if (fixture.State().GetProperty("dialogOpen").GetBoolean()) CloseLateDialog();
        Expect(hangRun, log, "hung app 5 s, then window", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        lock (notices) if (!notices.Any(item => item.Contains("bekleniyor"))) throw new InvalidOperationException("Bekleme sırasında kullanıcıya bildirim gitmedi.");

        // (d) The app hangs longer than the 2 s wait: a clear timeout, never a raw provider error, nothing typed.
        var tooLong = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "uzun donma", Target = main.Target, Steps = new() {
            Step(WindowsStepKind.InvokeElement, hang), Step(WindowsStepKind.WaitForElement, dialogInput) with { TimeoutMs = 2000 },
            Step(WindowsStepKind.SetText, dialogInput, "yazılmamalı") } }).GetAwaiter().GetResult();
        Expect(tooLong, log, "hang longer than wait", WindowsRunStatus.Failed);
        if (!tooLong.Message.Contains("sn içinde tamamlanamadı")) throw new InvalidOperationException("Donma zaman aşımı anlaşılır bildirilmedi: " + tooLong.Message);
        CloseLateDialog();
    }

    // Decision step 5: measure before optimizing. Wall time of single-step macros through the full service path
    // (queue, validation, full-tree resolve, dispatch, read-back). First run reported separately as "cold".
    private static void Performance(Fixture fixture, List<object> log)
    {
        var main = fixture.Inspect();
        var input = Find(main, "Edit", "fixtureInput").Selector;
        var button = Find(main, "Button", "fixtureButton").Selector;
        var status = Find(main, "Edit", "fixtureStatus").Selector;
        log.Add(new { elementCount = main.Elements.Count });
        log.Add(Measure("inspect", 8, _ => { fixture.Inspect(); }));
        log.Add(Measure("SetText", 25, i => Run(fixture, main.Target, Step(WindowsStepKind.SetText, input, "ölçüm " + i))));
        log.Add(Measure("WaitForText", 25, _ => Run(fixture, main.Target, Step(WindowsStepKind.WaitForText, input, "ölçüm"))));
        log.Add(Measure("InvokeElement(BM_CLICK)", 25, _ => Run(fixture, main.Target, Step(WindowsStepKind.InvokeElement, button))));
        log.Add(Measure("WaitForText(status)", 25, _ => Run(fixture, main.Target, Step(WindowsStepKind.WaitForText, status, "button-clicked"))));
    }

    private static void Run(Fixture fixture, WindowsWindowTarget target, WindowsMacroStep step)
    {
        var result = fixture.Service.RunAsync(new WindowsMacroDefinition { Name = "ölçüm", Target = target, Steps = new() { step } }).GetAwaiter().GetResult();
        if (result.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched)) throw new InvalidOperationException("Ölçüm adımı başarısız: " + result.Message);
    }

    internal static object Measure(string name, int count, Action<int> action)
    {
        var times = new List<double>();
        for (int i = 0; i < count; i++) { var clock = Stopwatch.StartNew(); action(i); times.Add(clock.Elapsed.TotalMilliseconds); }
        var warm = times.Skip(1).OrderBy(value => value).ToList();
        double Percentile(double p) => warm.Count == 0 ? 0 : warm[Math.Min(warm.Count - 1, (int)Math.Ceiling(p * warm.Count) - 1)];
        return new { name, cold = Math.Round(times[0], 1), p50 = Math.Round(Percentile(0.50), 1), p95 = Math.Round(Percentile(0.95), 1), max = Math.Round(warm.DefaultIfEmpty(0).Max(), 1), samples = count };
    }

    private static WindowsMacroStep Step(WindowsStepKind kind, WindowsElementSelector selector, string text = "") => new(kind, selector, text);

    private static WindowsElementInfo Find(WindowsInspection inspection, string type, string automationId)
        => inspection.Elements.Single(item => item.ControlType == type && item.Selector.AutomationId == automationId);

    private static void Expect(WindowsRunResult result, List<object> log, string label, params WindowsRunStatus[] allowed)
    {
        log.Add(new { step = label, status = result.Status.ToString(), result.Message, steps = result.Steps.Select(s => new { s.Number, status = s.Status.ToString(), s.Message }) });
        if (!allowed.Contains(result.Status)) throw new InvalidOperationException($"{label}: beklenen {string.Join("/", allowed)}, gelen {result.Status} — {result.Message}");
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int count);

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    private static List<object> ProcessWindows(int processId)
    {
        var list = new List<object>();
        EnumWindows((window, _) => {
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == processId && IsWindowVisible(window))
            {
                var cls = new System.Text.StringBuilder(256); GetClassName(window, cls, cls.Capacity);
                IntPtr owner = Win32SharedNative.GetWindow(window, 4);
                list.Add(new { window = window.ToInt64(), cls = cls.ToString(), owner = owner.ToInt64(), ownerRoot = owner == IntPtr.Zero ? 0 : Win32SharedNative.GetAncestor(owner, 2).ToInt64() });
            }
            return list.Count < 32;
        }, IntPtr.Zero);
        return list;
    }

    private sealed class Fixture : IDisposable
    {
        public string Folder => _folder;
        private readonly string _folder;
        private Process? _process;
        public WindowsMacroService Service { get; }
        public WindowsWindowTarget Target { get; }

        private Fixture(string folder, Process process, WindowsWindowTarget target)
        {
            _folder = folder; _process = process; Target = target;
            Service = new WindowsMacroService(Path.Combine(folder, "macros.json"), () => new WindowsUiaDriver(), () => Volatile.Read(ref _allowed));
        }
        // Stands in for the app's command mode / pause switch (the service's canRun).
        private bool _allowed = true;
        public bool Allowed { get => Volatile.Read(ref _allowed); set => Volatile.Write(ref _allowed, value); }

        public static Fixture Start(string folder, string? alternateExecutable = null)
        {
            string executable = alternateExecutable ?? Path.ChangeExtension(typeof(WindowsLiveScenarios).Assembly.Location, ".exe");
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--windows-fixture"); start.ArgumentList.Add(folder);
            var process = Process.Start(start) ?? throw new InvalidOperationException("Deneme uygulaması açılamadı.");
            try
            {
                string manifest = Path.Combine(folder, "fixture.json"); var watch = Stopwatch.StartNew();
                while (!File.Exists(manifest) && watch.ElapsedMilliseconds < 12000 && !process.HasExited) Thread.Sleep(60);
                var target = JsonSerializer.Deserialize<WindowsWindowTarget>(File.ReadAllBytes(manifest))!;
                if (target.ProcessId != process.Id || !target.ExecutablePath.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Yalnız bu testin oluşturduğu uygulama doğrulanamadı.");
                return new Fixture(folder, process, target);
            }
            catch { File.WriteAllText(Path.Combine(folder, "close.signal"), "owned fixture startup failed"); process.WaitForExit(4000); process.Dispose(); throw; }
        }

        public WindowsInspection Inspect() => Service.InspectAsync((IntPtr)Target.Handle).GetAwaiter().GetResult();

        public WindowsElementSelector PickPoint(WindowsWindowTarget target, JsonElement point)
        {
            var at = new Point(point.GetProperty("x").GetInt32(), point.GetProperty("y").GetInt32());
            WindowsInspection picked;
            try { picked = Service.InspectPointAsync((IntPtr)target.Handle, at).GetAwaiter().GetResult(); }
            catch (WindowsOperationException ex)
            {
                // Diagnostic for intermittent picker failures: which window really is at the point?
                IntPtr hit = WindowFromPoint(new NativePoint { X = at.X, Y = at.Y });
                IntPtr root = Win32SharedNative.GetAncestor(hit, 2), owner = Win32SharedNative.GetWindow(root, 4);
                GetWindowThreadProcessId(root, out uint pid);
                var cls = new System.Text.StringBuilder(256); GetClassName(root, cls, cls.Capacity);
                var ownerCls = new System.Text.StringBuilder(256); GetClassName(owner, ownerCls, ownerCls.Capacity);
                var ownerText = new System.Text.StringBuilder(256); GetWindowText(owner, ownerText, ownerText.Capacity); GetWindowRect(owner, out var ownerRect);
                throw new InvalidOperationException($"{ex.Message} [nokta {at}; kök {root} sınıf {cls} pid {pid} (hedef pid {target.ProcessId}); sahip {owner} sınıf {ownerCls} başlık '{ownerText}' alan {ownerRect.Left},{ownerRect.Top},{ownerRect.Right},{ownerRect.Bottom} görünür {IsWindowVisible(owner)} sahibin sahibi {Win32SharedNative.GetWindow(owner, 4)} (hedef pencere {target.Handle}); kök görünür {IsWindowVisible(root)}]", ex);
            }
            return (picked.PointElement ?? throw new InvalidOperationException("Noktada öğe seçilemedi.")).Selector;
        }

        public void RunStep(WindowsWindowTarget target, WindowsMacroStep step, List<object> log, string label, bool allowUncertain = false)
        {
            var result = Service.RunAsync(new WindowsMacroDefinition { Name = label, Target = target, Steps = new() { step } }).GetAwaiter().GetResult();
            var allowed = allowUncertain ? new[] { WindowsRunStatus.Verified, WindowsRunStatus.Dispatched, WindowsRunStatus.Uncertain }
                : new[] { WindowsRunStatus.Verified, WindowsRunStatus.Dispatched };
            Expect(result, log, label, allowed);
        }

        public void Signal(string name) => File.WriteAllText(Path.Combine(_folder, name), "scenario");

        public T WaitJson<T>(string name)
        {
            string path = Path.Combine(_folder, name);
            WaitFile(name, present: true);
            for (int attempt = 0; ; attempt++)
            {
                try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))!; }
                catch (Exception) when (attempt < 10) { Thread.Sleep(60); }
            }
        }

        public void WaitFile(string name, bool present)
        {
            string path = Path.Combine(_folder, name); var watch = Stopwatch.StartNew();
            while (File.Exists(path) != present)
            {
                if (watch.ElapsedMilliseconds > 6000 || _process!.HasExited) throw new InvalidOperationException(name + (present ? " oluşmadı." : " kaldırılmadı."));
                Thread.Sleep(60);
            }
        }

        public JsonElement State()
        {
            Thread.Sleep(350); // the fixture publishes every 150 ms
            for (int attempt = 0; ; attempt++)
            {
                try { using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_folder, "state.json"))); return document.RootElement.Clone(); }
                catch (Exception) when (attempt < 10) { Thread.Sleep(60); }
            }
        }

        public void WaitState(Func<JsonElement, bool> condition, string error)
        {
            var watch = Stopwatch.StartNew();
            while (!condition(State())) if (watch.ElapsedMilliseconds > 6000) throw new InvalidOperationException(error);
        }

        public void Dispose()
        {
            Service.Dispose();
            if (_process == null) return;
            Signal("close.signal");
            if (!_process.WaitForExit(4000)) { _process.Dispose(); _process = null; throw new InvalidOperationException("Kendi fixture süreci kapanmadı; öldürülmedi."); }
            _process.Dispose(); _process = null;
        }
    }
}
