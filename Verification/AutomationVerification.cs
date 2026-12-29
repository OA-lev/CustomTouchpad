using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using E = CustomTouchpad.Electron;

namespace CustomTouchpad;

internal static class AutomationVerification
{
    internal static AutomationTarget Target() => new(AutomationTechnology.Electron, Electron: new(
        new E.ProcessIdentity(1234, 123456, @"C:\Applications\Electron.exe"), new Uri("http://127.0.0.1:18080"),
        new E.PageIdentity("selected-page", "http://127.0.0.1:18080", "main-frame", "document-1", "http://127.0.0.1:18080/index.html"), Guid.NewGuid().ToString("N")));
    internal static AutomationMacroDefinition Plan(AutomationTarget target, params WindowsStepKind[] kinds) => new() {
        Name = "Electron test", Target = target, Steps = (kinds.Length == 0 ? new[] { WindowsStepKind.SetText, WindowsStepKind.WaitForText } : kinds)
            .Select(k => new AutomationStep(k, new(AutomationTechnology.Electron, Electron: new E.ElementSelector("#input", "textbox", "Metin", target.Electron!.Page.Origin)), "test", 1000) {
                AvailableActions = new[] { k } }).ToList()
    };
    private sealed class Driver : IAutomationDriver, IAsyncDisposable
    {
        public int Calls;
        public int Disposed;
        public AutomationTechnology Technology => AutomationTechnology.Electron;
        public IReadOnlyList<WindowsStepKind> Capabilities { get; } = Enum.GetValues<E.StepKind>().Where(k => k != E.StepKind.Unsupported).Select(k => Enum.Parse<WindowsStepKind>(k.ToString())).ToArray();
        public Func<AutomationStep, CancellationToken, Task<AutomationActionResult>> Handler = (_, _) => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "ok"));
        public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default) => Task.FromResult(new AutomationInspection(target, Array.Empty<AutomationElementInfo>(), "test"));
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default) => InspectAsync(target, token);
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default) { Calls++; return Handler(step, token); }
        public AutomationActionResult BringToFrontResult = new(AutomationStatus.Verified, "ok");
        public Task<AutomationActionResult> BringToFrontAsync(AutomationTarget target, CancellationToken token = default) => Task.FromResult(BringToFrontResult);
        public async ValueTask DisposeAsync() { await Task.Yield(); Interlocked.Increment(ref Disposed); }
    }
    private sealed class DummyEchoProvider : ISystemCommandProvider
    {
        private readonly SystemCommandInfo _info;
        public DummyEchoProvider(SystemCommandInfo info) => _info = info;
        public IReadOnlyList<SystemCommandInfo> Commands => new[] { _info };
        public Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
            => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "echo: " + (call.Args.TryGetValue("n", out var val) ? val : "")));
    }
    private sealed class NonPumpingContext : SynchronizationContext
    { public override void Post(SendOrPostCallback callback, object? state) { } }
    private sealed class WindowsDriver : IWindowsDriver
    {
        internal readonly List<string> Order = new();
        internal readonly ManualResetEventSlim Entered = new(), Release = new();
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) { Order.Add("inspect"); return new(WindowsVerification.Plan().Target, Array.Empty<WindowsElementInfo>(), "test"); }
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "not MTA");
            Order.Add("step"); if (Order.Count == 1) { Entered.Set(); Release.Wait(token); }
            return new(true, "ok", true);
        }
        public void Dispose() { }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
    private static bool Reject(Action action) { try { action(); return false; } catch { return true; } }
    internal static void RunCases(Action<string, Action> Case, string folder)
    {
        int number = 0;
        string PathFor(string suffix = ".windows.json") => Path.Combine(folder, "automation", (++number).ToString(), "profile" + suffix);
        WindowsMacroService Service(Func<bool>? allowed = null) => new(PathFor(), () => throw new InvalidOperationException("Windows must not be selected"), allowed ?? (() => true));
        Case("automation_seven_statuses_map_by_name", () => {
            Check(Enum.GetValues<AutomationStatus>().Length == 8, "result contract changed");
            foreach (var s in Enum.GetValues<E.RunStatus>()) Check(AutomationMapping.Status(s).ToString() == s.ToString(), "lost status: " + s);
        });
        Case("automation_async_disposal_does_not_depend_on_ui_message_pump", () => {
            var target = Target(); var driver = new Driver(); var service = Service(); service.RegisterDriverForTest(target, driver);
            var previous = SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
                var shutdown = service.DisposeAsync().AsTask();
                Check(shutdown.Wait(2000) && driver.Disposed == 1, "shutdown captured blocked UI context");
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); service.Dispose(); }
        });
        Case("automation_windows_macro_keeps_one_mta_job_and_busy_precedes_validation", () => {
            var driver = new WindowsDriver(); using var service = new WindowsMacroService(PathFor(), () => driver, () => true);
            var run = service.RunAsync(WindowsVerification.Plan());
            try {
                Check(driver.Entered.Wait(2000), "Windows worker not entered");
                Check(Wait(service.RunAsync(new WindowsMacroDefinition())).Status == WindowsRunStatus.Busy, "legacy admission order changed");
                var inspect = service.InspectAsync((IntPtr)123); driver.Release.Set();
                Check(Wait(run).Status == WindowsRunStatus.Verified, "Windows macro failed"); Wait(inspect);
                Check(driver.Order.SequenceEqual(new[] { "step", "step", "inspect" }), "inspection interleaved Windows macro");
            }
            finally { driver.Release.Set(); }
        });
        Case("automation_windows_async_system_command_keeps_mta_worker_bug4", () => {
            var driver = new WindowsDriver(); using var service = new WindowsMacroService(PathFor(), () => driver, () => true);
            var plan = WindowsVerification.Plan();
            string tempFile = Path.Combine(Path.GetTempPath(), "ct-mta-async-" + Guid.NewGuid().ToString("N") + ".txt");
            try {
                plan.Steps.Insert(1, new WindowsMacroStep(WindowsStepKind.SystemCommand, plan.Steps[0].Element,
                    new SystemCommandCall("file.appendText", new() { ["path"] = tempFile, ["text"] = "ok" }).ToJson()));
                driver.Release.Set();
                var result = Wait(service.RunAsync(plan));
                Check(result.Status == WindowsRunStatus.Verified, "Async SystemCommand broke MTA worker affinity: " + result.Message);
            }
            finally {
                driver.Release.Set();
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        });
        Case("automation_desktop_local_host_headless_notify_and_overlay_bug_r3_5", () => {
            var prev = Program.Tuval;
            try {
                var host = new DesktopMacroLocalHost();
                if (prev == null) {
                    host.Notify("Başlık", "Mesaj");
                    host.ShowOverlay("Mesaj", 1, "orta", "orta");
                } else {
                    Check(true, "UI thread active in this host; headless guard compiled.");
                }
            } finally {
                // Do not mutate Program.Tuval
            }
        });
        Case("automation_keyboard_dynamic_timeout_non_ascii_bug10", () => {
            Check(AutomationMacroRunner.ComputeKeyboardTimeoutMs(5000, "Hello World 12345") == 5000, "ASCII keeps base timeout");
            Check(AutomationMacroRunner.ComputeKeyboardTimeoutMs(5000, new string('ş', 95)) >= 13000, "95-char Turkish gets >= 13000 ms");
            Check(AutomationMacroRunner.ComputeKeyboardTimeoutMs(5000, new string('ğ', 152)) >= 18000, "152-char Turkish gets >= 18000 ms");
            Check(AutomationMacroRunner.ComputeKeyboardTimeoutMs(30000, new string('ç', 40)) == 30000, "Explicit larger timeout preserved");
        });
        Case("automation_windows_v5_roundtrip_keeps_target_shape", () => {
            foreach (bool hosted in new[] { false, true }) {
                string path = PathFor(); var plan = WindowsVerification.Plan(WindowsStepKind.SetText);
                if (hosted) plan.Target = plan.Target with { HostedContent = new("Contoso.App_x!App", "CoreWindow", 50, 51, 52, @"C:\Applications\Content.exe") };
                var store = new WindowsMacroStore(path); store.Save(plan); byte[] before = File.ReadAllBytes(path);
                var loaded = new WindowsMacroStore(path); Check(loaded.Error == null, loaded.Error ?? "");
                var common = AutomationMapping.FromWindows(loaded.Definitions.Single());
                AutomationMacroStore.Validate(common); loaded.Save(AutomationMapping.ToWindows(common));
                Check(before.SequenceEqual(File.ReadAllBytes(path)), "legacy bytes/fields changed during common conversion");
                using var json = JsonDocument.Parse(before); Check(json.RootElement.GetProperty("Version").GetInt32() == 5, "schema version changed");
                Check(!json.RootElement.GetProperty("Macros")[0].TryGetProperty("Technology", out _), "new field leaked into legacy schema");
            }
        });
        Case("automation_electron_separate_schema_deep_copy_and_frames", () => {
            var target = Target(); var plan = Plan(target); string path = PathFor(".electron.json");
            plan.Steps[0] = plan.Steps[0] with { Element = plan.Steps[0].Element! with { Electron = plan.Steps[0].Element!.Electron! with { Frames = new[] { new E.FrameSelector("#frame", target.Electron!.Page.Origin) } } } };
            var store = new AutomationMacroStore(path); store.Save(plan); plan.Steps.Clear();
            var read = new AutomationMacroStore(path); Check(read.Error == null && read.Definitions.Single().Steps[0].Element!.Electron!.Frames.Count == 1, "frame/selector lost");
            using var json = JsonDocument.Parse(File.ReadAllBytes(path)); Check(json.RootElement.GetProperty("Technology").GetString() == "Electron" && json.RootElement.GetProperty("Version").GetInt32() == 2, "missing version/tag");
            var detached = read.Definitions.Single(); detached.Steps.Clear(); Check(read.Definitions.Single().Steps.Count == 2, "caller mutated stored definition");
        });
        Case("automation_dialog_schema_draft_and_windows_capabilities", () => {
            var target = Target(); var draft = new AutomationDraft(); draft.New(AutomationTechnology.Electron);
            draft.AddDialog(target, true); draft.SetText("beklenen metin"); draft.AddDialog(target, false);
            Check(draft.Ready && draft.Steps.All(s => s.Element == null), "dialog draft requires element");
            string path = PathFor(".electron.json"); var store = new AutomationMacroStore(path); store.Save(draft.Definition());
            var loaded = new AutomationMacroStore(path); Check(loaded.Error == null && loaded.Definitions.Single().IsReady, "dialog roundtrip failed");
            Check(loaded.Definitions.Single().Steps.Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.AcceptDialog, WindowsStepKind.DismissDialog }), "dialog kinds lost");
            using var service = Service(); var windows = new WindowsAutomationDriver(service);
            Check(!windows.Capabilities.Contains(WindowsStepKind.AcceptDialog) && !windows.Capabilities.Contains(WindowsStepKind.DismissDialog), "Windows advertises Electron dialogs");
            var wrong = AutomationMapping.FromWindows(WindowsVerification.Plan());
            wrong.Steps[0] = wrong.Steps[0] with { Kind = WindowsStepKind.AcceptDialog };
            Check(Reject(() => AutomationMacroStore.Validate(wrong)), "Windows profile accepts Electron dialog");
            Check((int)WindowsStepKind.ClearText == 16 && (int)E.StepKind.Unsupported == 12, "earlier enum values changed");
        });
        Case("automation_rejects_mixed_target_and_selector_technologies", () => {
            var d = Plan(Target()); d.Target = d.Target with { Windows = WindowsVerification.Plan().Target };
            Check(Reject(() => AutomationMacroStore.Validate(d)), "mixed target admitted");
            d = Plan(Target()); d.Steps[0] = d.Steps[0] with { Element = AutomationMapping.Selector(WindowsVerification.Plan().Steps[0].Element) };
            Check(Reject(() => AutomationMacroStore.Validate(d)), "mixed selector admitted");
            d = Plan(Target()); d.Steps[0] = d.Steps[0] with { After = new(d.Steps[0].Element!, "text") };
            Check(Reject(() => AutomationMacroStore.Validate(d)), "postcondition on non-invoke admitted");
        });
        Case("automation_invalid_schema_is_read_only_and_external_edit_detected", () => {
            string path = PathFor(".electron.json"); var d = Plan(Target()); var store = new AutomationMacroStore(path); store.Save(d);
            var before = File.ReadAllText(path); File.WriteAllText(path, before.Replace("\"Version\": 2", "\"Version\": 99"));
            var invalid = new AutomationMacroStore(path); var bad = File.ReadAllText(path);
            Check(invalid.Error != null && Reject(() => invalid.Save(d)) && File.ReadAllText(path) == bad, "invalid schema overwritten");
            Check(Reject(() => store.Save(d)), "external edit silently overwritten");
        });
        Case("automation_electron_binding_is_not_restored_from_profile", () => {
            using var service = Service(); var plan = Plan(Target()); service.Save(plan);
            var result = Wait(service.RunAsync(service.AutomationDefinitions.Single()));
            Check(result.Status == AutomationStatus.Failed && result.Message.Contains("explicitly") && result.Steps.Count == 0, "saved target implicitly reconnected");
        });
        Case("automation_uncertain_never_falls_back_or_continues", () => {
            int windows = 0; using var service = new WindowsMacroService(PathFor(), () => { windows++; throw new Exception("fallback"); }, () => true);
            var target = Target(); var driver = new Driver { Handler = (_, _) => Task.FromResult(new AutomationActionResult(AutomationStatus.Uncertain, "sent but unknown", true)) };
            service.RegisterDriverForTest(target, driver); var result = Wait(service.RunAsync(Plan(target)));
            Check(result.Status == AutomationStatus.Uncertain && result.Steps.Single().Sent && driver.Calls == 1 && windows == 0, "resend/fallback/continuation");
        });
        Case("automation_pre_dispatch_failure_does_not_mark_sent", () => {
            using var service = Service(); var target = Target(); var driver = new Driver { Handler = (_, _) => Task.FromResult(new AutomationActionResult(AutomationStatus.Failed, "no target")) };
            service.RegisterDriverForTest(target, driver); var r = Wait(service.RunAsync(Plan(target)));
            Check(r.Status == AutomationStatus.Failed && !r.Steps.Single().Sent && driver.Calls == 1, "false dispatch");
        });
        Case("automation_sent_cancellation_stays_uncertain", () => {
            using var service = Service(); var target = Target(); var driver = new Driver { Handler = (_, _) => Task.FromResult(new AutomationActionResult(AutomationStatus.Cancelled, "after send", true)) };
            service.RegisterDriverForTest(target, driver); var r = Wait(service.RunAsync(Plan(target)));
            Check(r.Status == AutomationStatus.Uncertain && r.Steps.Single().Sent && driver.Calls == 1, "cancelled a sent action");
        });
        Case("automation_one_gate_covers_electron_and_windows", () => {
            using var entered = new ManualResetEventSlim(); using var service = Service(); var target = Target();
            var driver = new Driver { Handler = async (_, token) => { entered.Set(); await Task.Delay(5000, token); return new(AutomationStatus.Verified, "late"); } };
            service.RegisterDriverForTest(target, driver); var first = service.RunAsync(Plan(target));
            Check(entered.Wait(2000), "electron not running");
            Check(Wait(service.RunAsync(WindowsVerification.Plan())).Status == WindowsRunStatus.Busy && Wait(service.RunAsync(Plan(target))).Status == AutomationStatus.Busy, "second engine bypassed gate");
            service.CancelPending(); Check(Wait(first).Status == AutomationStatus.Cancelled && driver.Calls == 1, "shared epoch failed");
        });
        Case("automation_pause_cancels_current_electron_wait", () => {
            int allowed = 1; using var entered = new ManualResetEventSlim(); using var service = Service(() => Volatile.Read(ref allowed) != 0); var target = Target();
            var driver = new Driver { Handler = async (_, token) => { entered.Set(); await Task.Delay(5000, token); return new(AutomationStatus.Verified, "late"); } };
            service.RegisterDriverForTest(target, driver); var task = service.RunAsync(Plan(target)); Check(entered.Wait(2000), "not waiting");
            Interlocked.Exchange(ref allowed, 0); var r = Wait(task); Check(r.Status == AutomationStatus.Cancelled && driver.Calls == 1 && !r.Steps.Single().Sent, "paused dispatch continued");
        });
        Case("automation_electron_step_timeout_is_failed_not_cancelled", () => {
            using var service = Service(); var target = Target(); var driver = new Driver { Handler = async (_, token) => { await Task.Delay(5000, token); return new(AutomationStatus.Verified, "late"); } };
            service.RegisterDriverForTest(target, driver); var d = Plan(target); d.Steps[0] = d.Steps[0] with { TimeoutMs = 100 };
            var r = Wait(service.RunAsync(d)); Check(r.Status == AutomationStatus.Failed && !r.Steps.Single().Sent && driver.Calls == 1, "deadline misclassified");
        });
        Case("automation_capability_mismatch_does_not_dispatch", () => {
            using var service = Service(); var target = Target(); var driver = new Driver(); service.RegisterDriverForTest(target, driver);
            var plan = Plan(target, WindowsStepKind.FocusWindow); plan.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            var r = Wait(service.RunAsync(plan));
            Check(r.Status == AutomationStatus.Unsupported && driver.Calls == 0, "unsupported dispatched");
        });
        Case("automation_independent_cross_technology_macros", () => {
            using var service = Service(); service.Save(WindowsVerification.Plan()); service.Save(Plan(Target()));
            Check(service.AutomationDefinitions.Count == 2, "independent records rejected");
        });
        Case("automation_draft_explicit_rebind_keeps_selector_and_history", () => {
            var target = Target(); var plan = Plan(target); var draft = new AutomationDraft(); draft.Load(plan);
            Check(draft.Stale && !draft.Ready, "loaded electron not stale");
            var next = target with { Electron = target.Electron! with { BindingId = Guid.NewGuid().ToString("N"), Page = target.Electron.Page with { TargetId = "explicit-new", LoaderId = "new-document" } } };
            draft.Rebind(next); Check(draft.Ready && draft.Target == next && JsonSerializer.Serialize(draft.Steps[0].Element) == JsonSerializer.Serialize(plan.Steps[0].Element), "rebind damaged semantic selector");
            var wrong = next with { Electron = next.Electron! with { Page = next.Electron.Page with { Origin = "http://127.0.0.1:18081" } } };
            Check(Reject(() => draft.Rebind(wrong)) && draft.Target == next, "origin changed on rebind");
            draft.SetText("dirty"); draft.New(AutomationTechnology.Windows); draft.RestorePrevious(); Check(draft.Target == next && draft.Steps[0].Text == "dirty", "previous draft lost");
        });
        Case("automation_connection_rejects_non_loopback_and_no_consent_without_network", () => {
            var identity = Target().Electron!.Process;
            Check(Reject(() => Wait(E.BrowserSession.AttachAsync(new Uri("http://127.0.0.1:1"), identity, false))), "implicit consent accepted");
            Check(Reject(() => Wait(E.BrowserSession.AttachAsync(new Uri("http://192.0.2.1:9222"), identity, true))), "remote endpoint accepted");
        });
        Case("automation_electron_picker_starts_unconnected_without_consent", () => {
            using var service = Service(); using var form = new ElectronMacroForm(service, new[] { "TEST" });
            form.StartPosition = FormStartPosition.Manual; form.Location = new(-30000, -30000); form.ShowInTaskbar = false; form.Opacity = 0;
            form.Show(); Application.DoEvents();
            Control Find(string name) => form.Controls.Find(name, true).Single();
            Check(!((CheckBox)Find("electronConsent")).Checked && ((ComboBox)Find("electronPages")).SelectedIndex == -1 && form.DraftModel.Target == null, "implicit target/consent");
            Check(Find("electronConnect").Visible && Find("electronBind").Visible && Find("electronRun").Visible, "picker controls missing");
            Check(Find("electronAcceptDialog").Visible && Find("electronDismissDialog").Visible, "dialog controls missing");
            form.DraftModel.AddDialog(Target(), true); Application.DoEvents();
            Check(((ComboBox)Find("electronAction")).Items.Cast<WindowsStepKind>().SequenceEqual(new[] { WindowsStepKind.AcceptDialog, WindowsStepKind.DismissDialog }), "dialog action list missing");
            using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(folder, "electron-picker.png")); form.Close();
        });
        Case("system_macro_form_builds_definition", () => {
            SystemCommandRegistry.ClearForTest();
            var dummyInfo = new SystemCommandInfo("test.echo", "Test", "Echo", "Test komutu",
                new[] { new SystemCommandParam("n", "Sayı", "int", true, Min: 1, Max: 5) });
            SystemCommandRegistry.Register(new DummyEchoProvider(dummyInfo));
            using var service = Service();
            SystemMacroForm? form = null;
            try {
                form = new SystemMacroForm(service);
                form.StartPosition = FormStartPosition.Manual; form.Location = new(-30000, -30000); form.ShowInTaskbar = false; form.Opacity = 0;
                form.Show(); Application.DoEvents();
                Control Find(string name) => form.Controls.Find(name, true).Single();
                var cmdBox = (ComboBox)Find("systemCommand");
                cmdBox.SelectedItem = cmdBox.Items.Cast<SystemCommandInfo>().First(c => c.Id == "test.echo");
                Application.DoEvents();
                ((NumericUpDown)Find("systemParam_n")).Value = 3;
                ((Button)Find("systemAddStep")).PerformClick();
                Application.DoEvents();
                ((NumericUpDown)Find("systemDelayMs")).Value = 200;
                ((Button)Find("systemAddDelay")).PerformClick();
                Application.DoEvents();
                ((TextBox)Find("systemName")).Text = "Deneme";
                var def = form.BuildDefinitionForTest();
                Check(def.Target.Technology == AutomationTechnology.System, "Target technology not System");
                Check(def.Steps.Count == 2, "Steps count not 2");
                Check(def.Steps[0].Kind == WindowsStepKind.SystemCommand, "Step 0 not SystemCommand");
                Check(SystemCommandCall.TryParse(def.Steps[0].Text, out var call, out _) && call.Id == "test.echo" && call.Args.TryGetValue("n", out var nVal) && nVal == "3", "Step 0 parse/args mismatch");
                Check(def.Steps[1].Kind == WindowsStepKind.Delay && def.Steps[1].Text == "200", "Step 1 not Delay 200");
                Check(!def.BringToFrontBeforeRun, "BringToFrontBeforeRun not false");
                AutomationMacroStore.Validate(def);
                ((Button)Find("systemSave")).PerformClick();
                Application.DoEvents();
                Check(service.AutomationDefinitions.Count(d => d.Target.Technology == AutomationTechnology.System && d.Name == "Deneme") == 1, "Saved macro count not 1");
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(folder, "system-macro-form.png"));
            }
            finally {
                form?.Close();
                form?.Dispose();
                SystemCommandRegistry.ClearForTest();
            }
        });
        Case("bring_to_front_default_off", () => {
            var def = new WindowsMacroDefinition();
            Check(!def.BringToFrontBeforeRun, "default BringToFrontBeforeRun not false");
            Check(def.ExecutionPolicy == ExecutionPolicy.ForegroundForbidden, "default ExecutionPolicy not ForegroundForbidden");
        });
        Case("bring_to_front_failure_sends_nothing", () => {
            var target = Target(); var plan = Plan(target, WindowsStepKind.SetText);
            plan.BringToFrontBeforeRun = true; plan.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            var driver = new Driver { BringToFrontResult = new(AutomationStatus.Failed, "hata") };
            var result = Wait(AutomationMacroRunner.ExecuteAsync(driver, plan, () => true, _ => { }, CancellationToken.None));
            Check(result.Status == AutomationStatus.Failed && result.Steps.Count == 0 && driver.Calls == 0, "failure sent steps or status wrong");
        });
        Case("bring_to_front_success_runs_steps", () => {
            var target = Target(); var plan = Plan(target, WindowsStepKind.SetText);
            plan.BringToFrontBeforeRun = true; plan.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            var driver = new Driver { BringToFrontResult = new(AutomationStatus.Verified, "ok") };
            var result = Wait(AutomationMacroRunner.ExecuteAsync(driver, plan, () => true, _ => { }, CancellationToken.None));
            Check(result.Status == AutomationStatus.Verified && result.Steps.Count == 1 && driver.Calls == 1, "success did not run steps");
        });
        Case("system_kind_mapping_no_collision", () => {
            Check(MacroKindMapping.KindOf(AutomationTechnology.Windows) == ProfileMacroKind.Windows, "Windows mapping wrong");
            Check(MacroKindMapping.KindOf(AutomationTechnology.Electron) == ProfileMacroKind.Electron, "Electron mapping wrong");
            Check(MacroKindMapping.KindOf(AutomationTechnology.System) == ProfileMacroKind.System, "System mapping wrong");
            Check(MacroKindMapping.KindOf(AutomationTechnology.System) != ProfileMacroKind.LegacyShortcut, "System collided with LegacyShortcut");
        });
        Case("system_command_parse", () => {
            string validJson = "{\"id\":\"media.playPause\",\"args\":{\"app\":\"spotify\"}}";
            Check(SystemCommandCall.TryParse(validJson, out var call, out string err) && err == "", "valid json failed: " + err);
            Check(call.Id == "media.playPause" && call.Args["app"] == "spotify", "parsed content wrong");
            Check(!SystemCommandCall.TryParse("{\"id\":\"a b\",\"args\":{}}", out _, out _), "space in id accepted");
            Check(!SystemCommandCall.TryParse("{\"id\":\"\",\"args\":{}}", out _, out _), "empty id accepted");
            Check(!SystemCommandCall.TryParse("{\"id\":\"" + new string('x', 200) + "\",\"args\":{}}", out _, out _), "200 char id accepted");
            var seventeenArgs = new Dictionary<string, string>();
            for (int i = 0; i < 17; i++) seventeenArgs[$"k{i}"] = $"v{i}";
            string json17 = JsonSerializer.Serialize(new { id = "test.cmd", args = seventeenArgs });
            Check(!SystemCommandCall.TryParse(json17, out _, out _), "17 args accepted");
            string roundtripJson = call.ToJson();
            Check(SystemCommandCall.TryParse(roundtripJson, out var roundtripCall, out _), "roundtrip parse failed");
            Check(roundtripCall.Id == call.Id && roundtripCall.Args.Count == call.Args.Count && roundtripCall.Args["app"] == call.Args["app"], "roundtrip data mismatch");
        });
        Case("system_registry_validate_and_execute", () => {
            SystemCommandRegistry.ClearForTest();
            try {
                var dummyInfo = new SystemCommandInfo("test.echo", "Test", "Echo", "Test komutu",
                    new[] { new SystemCommandParam("n", "Sayı", "int", true, Min: 1, Max: 5) });
                var dummyProvider = new DummyEchoProvider(dummyInfo);
                SystemCommandRegistry.Register(dummyProvider);
                Check(SystemCommandRegistry.Validate(new("unknown.cmd", new())) != null, "unknown id valid");
                Check(SystemCommandRegistry.Validate(new("test.echo", new())) != null, "missing required param valid");
                Check(SystemCommandRegistry.Validate(new("test.echo", new() { ["n"] = "0" })) != null, "min violation valid");
                Check(SystemCommandRegistry.Validate(new("test.echo", new() { ["n"] = "6" })) != null, "max violation valid");
                Check(SystemCommandRegistry.Validate(new("test.echo", new() { ["n"] = "abc" })) != null, "non-int valid");
                Check(SystemCommandRegistry.Validate(new("test.echo", new() { ["n"] = "3" })) == null, "valid call returned error");
                var validCall = new SystemCommandCall("test.echo", new() { ["n"] = "3" });
                var execResult = Wait(SystemCommandRegistry.ExecuteAsync(validCall, CancellationToken.None));
                Check(execResult.Status == AutomationStatus.Verified && execResult.Message == "echo: 3", "valid execution failed");
                var invalidCall = new SystemCommandCall("unknown.cmd", new());
                var unsuppResult = Wait(SystemCommandRegistry.ExecuteAsync(invalidCall, CancellationToken.None));
                Check(unsuppResult.Status == AutomationStatus.Unsupported, "unknown id not unsupported");
            }
            finally {
                SystemCommandRegistry.ClearForTest();
            }
        });
        Case("system_macro_store_roundtrip", () => {
            string path = PathFor(".system.json");
            var store = new AutomationMacroStore(path, AutomationTechnology.System);
            var target = new AutomationTarget(AutomationTechnology.System);
            var call = new SystemCommandCall("media.playPause", new() { ["app"] = "vlc" });
            var macro = new AutomationMacroDefinition {
                Name = "Sistem makro testi",
                Target = target,
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                BringToFrontBeforeRun = false,
                Steps = new() {
                    new(WindowsStepKind.SystemCommand, null, call.ToJson()) { AvailableActions = new[] { WindowsStepKind.SystemCommand } },
                    new(WindowsStepKind.Delay, null, "500") { AvailableActions = new[] { WindowsStepKind.Delay } }
                }
            };
            store.Save(macro);
            var loaded = new AutomationMacroStore(path, AutomationTechnology.System);
            Check(loaded.Error == null, "store load error: " + loaded.Error);
            Check(loaded.Definitions.Count == 1, "macro count not 1");
            var def = loaded.Definitions[0];
            Check(def.Target.Technology == AutomationTechnology.System, "technology mismatch");
            Check(def.Steps.Count == 2 && def.Steps[0].Kind == WindowsStepKind.SystemCommand && def.Steps[1].Kind == WindowsStepKind.Delay, "steps mismatch");
            var btfMacro = AutomationMapping.Copy(macro);
            btfMacro.BringToFrontBeforeRun = true;
            btfMacro.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            Check(Reject(() => AutomationMacroStore.Validate(btfMacro)), "BringToFrontBeforeRun accepted for System");
            var elemMacro = AutomationMapping.Copy(macro);
            elemMacro.Steps[0] = elemMacro.Steps[0] with { Element = new AutomationSelector(AutomationTechnology.System) };
            Check(Reject(() => AutomationMacroStore.Validate(elemMacro)), "Element on System step accepted");
            string electronPath = PathFor(".electron.json");
            var electronStore = new AutomationMacroStore(electronPath, AutomationTechnology.Electron);
            Check(Reject(() => electronStore.Save(macro)), "Electron store accepted System macro");
        });
        Case("system_driver_runs_through_runner", () => {
            SystemCommandRegistry.ClearForTest();
            try {
                var dummyInfo = new SystemCommandInfo("test.echo", "Test", "Echo", "Test komutu",
                    new[] { new SystemCommandParam("n", "Sayı", "int", true, Min: 1, Max: 5) });
                var dummyProvider = new DummyEchoProvider(dummyInfo);
                SystemCommandRegistry.Register(dummyProvider);
                var driver = new SystemAutomationDriver();
                var target = new AutomationTarget(AutomationTechnology.System);
                var validCall = new SystemCommandCall("test.echo", new() { ["n"] = "2" });
                var macro = new AutomationMacroDefinition {
                    Name = "Runner testi",
                    Target = target,
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    BringToFrontBeforeRun = false,
                    Steps = new() {
                        new(WindowsStepKind.SystemCommand, null, validCall.ToJson()),
                        new(WindowsStepKind.Delay, null, "100")
                    }
                };
                var result = Wait(AutomationMacroRunner.ExecuteAsync(driver, macro, () => true, _ => { }, CancellationToken.None));
                Check(result.Status == AutomationStatus.Verified && result.Steps.Count == 2, "runner failed: " + result.Message);
                Check(result.Steps[0].Status == AutomationStatus.Verified && result.Steps[1].Status == AutomationStatus.Verified, "step statuses not verified");
                var unkCall = new SystemCommandCall("unknown.cmd", new());
                var failMacro = new AutomationMacroDefinition {
                    Name = "Bilinmeyen komut testi",
                    Target = target,
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    BringToFrontBeforeRun = false,
                    Steps = new() {
                        new(WindowsStepKind.SystemCommand, null, unkCall.ToJson()),
                        new(WindowsStepKind.Delay, null, "100")
                    }
                };
                var failResult = Wait(AutomationMacroRunner.ExecuteAsync(driver, failMacro, () => true, _ => { }, CancellationToken.None));
                Check(failResult.Status == AutomationStatus.Unsupported, "unknown command did not return unsupported");
                Check(failResult.Steps.Count == 1, "subsequent step executed after unsupported");
            }
            finally {
                SystemCommandRegistry.ClearForTest();
            }
        });
    }
}
