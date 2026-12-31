using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
namespace CustomTouchpad;

// All windows, observations, deadlines and launch calls are injected. No desktop or real profile.
internal static class WindowsFix3Verification
{
    private static readonly WindowsWindowTarget App = WindowsFixesVerification.Target with {
        ClassName = "ApplicationFrameWindow", Aumid = null,
        HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calc\Calculator.exe") };
    private static readonly WindowsWindowTarget Next = App with { Handle = 21, ProcessId = 22, ProcessStartTicks = 23,
        Aumid = "fixture_pkg!App", HostedContent = App.HostedContent! with { Handle = 41, ProcessId = 42, ProcessStartTicks = 43 } };
    private sealed class Launcher : IProcessLauncher {
        public int Starts; public long ForegroundWindow => 0;
        public int Start(ProcessStartInfo start) { Starts++; throw new InvalidOperationException("Unexpected process launch"); }
    }
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery {
        internal readonly List<WindowsWindowTarget> Windows = new();
        internal bool Timeout, Absent, Uncertain, Cancel;
        internal int Sends, Executions;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
            => WindowsWindowDiscovery.Resolve(recorded, h => Windows.SingleOrDefault(w => w.Handle == h), (_, _) => Windows.ToArray(), token, requireSingle);
        public WindowsInspection ReadWindowContext(IntPtr window, WindowsWindowTarget expected, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var w = Windows.Single(w => w.Handle == window.ToInt64()); return WindowsFixesVerification.Snapshot(w, w.Title);
        }
        public WindowsWindowTarget ReadLegacyPackageTarget(WindowsWindowTarget recorded, CancellationToken token) {
            token.ThrowIfCancellationRequested(); return WindowsPackageIdentity.MigrationTarget(recorded, Windows);
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => ReadWindowContext((IntPtr)target.Handle, target, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            Executions++;
            if (Timeout) {
                token.WaitHandle.WaitOne(1500);
                if (!token.IsCancellationRequested) throw new InvalidOperationException("Fixture deadline did not expire");
                throw new WindowsOperationException("fixture deadline", false, new OperationCanceledException(token));
            }
            if (Absent) throw new WindowsOperationException("fixture absent", false, Cancel ? new OperationCanceledException() : null) { ElementAbsent = true };
            if (Uncertain) throw new WindowsOperationException("fixture sent", true, new OperationCanceledException());
            if (Cancel) throw new WindowsOperationException("fixture cancelled", false, new OperationCanceledException());
            Sends++; return new(true, "fixture", true);
        }
        public void Dispose() { }
    }
    private static void Check(bool ok, string reason) => WindowsFixesVerification.Check(ok, reason);
    private static WindowsMacroDefinition Plan(WindowsWindowTarget target) {
        var p = WindowsVerification.Plan(WindowsStepKind.Expand); p.Target = target; return p;
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string FilePath() => Path.Combine(folder, "fix3", Guid.NewGuid().ToString("N"), "windows.json");
        WindowsRunResult Run(Driver d, WindowsMacroDefinition p, Launcher? launcher = null) {
            using var service = new WindowsMacroService(FilePath(), () => d, () => true);
            if (launcher != null) service.ProcessLauncher = launcher;
            return service.RunAsync(p).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        foreach (bool readable in new[] { true, false }) test("fix3_legacy_live_identity_" + readable, () => {
            var live = App with { Aumid = readable ? "fixture_pkg!App" : null,
                HostedContent = App.HostedContent! with { ApplicationIdentity = readable ? "fixture_pkg!App" : "" } };
            var d = new Driver(); d.Windows.Add(live); var p = Plan(App); string before = JsonSerializer.Serialize(p);
            var result = Run(d, p);
            Check(result.Status == WindowsRunStatus.Verified && d.Sends == 1 && JsonSerializer.Serialize(p) == before, "Legacy live binding rejected or mutated");
        });
        test("fix3_capture_promotes_content_identity_and_rejects_conflict", () => {
            Check(WindowsPackageIdentity.Captured(App).Aumid == "fixture_pkg!App", "Captured hosted identity not promoted to target");
            var noIdentity = App with { HostedContent = App.HostedContent! with { ApplicationIdentity = "" } };
            Check(WindowsPackageIdentity.Captured(noIdentity).Aumid == null, "Unknown AUMID fabricated");
            try { WindowsPackageIdentity.Captured(App with { Aumid = "other_pkg!App" }); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Conflicting identity accepted");
        });
        test("fix3_legacy_changed_session_rescue_zero_send", () => {
            var d = new Driver(); d.Windows.Add(Next); var p = Plan(App); var result = Run(d, p);
            var common = AutomationMapping.FromWindows(p);
            var failed = new AutomationRunResult(AutomationStatus.Failed, result.Message, Array.Empty<AutomationStepResult>()) { IdentityMismatch = result.IdentityMismatch };
            Check(result.IdentityMismatch == IdentityMismatch.WindowMissing && d.Sends == 0
                && WindowsRescuePolicy.Eligible(common, failed, new(true,true,false,false,false,false,false)), "Session silently rebound or not rescuable");
        });
        test("fix3_legacy_closed_message_zero_launch", () => {
            var p = Plan(App); p.LaunchIfNotRunning = true; var launcher = new Launcher(); var result = Run(new Driver(), p, launcher);
            Check(result.Status == WindowsRunStatus.Failed && result.Message.Contains(WindowsPackageIdentity.LegacyMessage)
                && launcher.Starts == 0 && result.Steps.All(s => !s.Sent), "Legacy launched or explanation missing");
            try { WindowsLaunchOptions.StartInfo(App, ""); } catch (WindowsOperationException ex) {
                Check(ex.Message == WindowsPackageIdentity.LegacyMessage, "Launch explanation missing"); return;
            }
            throw new InvalidOperationException("Legacy StartInfo accepted");
        });
        test("fix3_legacy_content_recipe_and_wrong_package_refused", () => {
            Check(WindowsScopeRules.SameApplication(App, Next with { Aumid = null, HostedContent = Next.HostedContent! with { ApplicationIdentity = "" } }), "AUMID required for legacy recipe");
            foreach (var wrong in new[] {
                Next with { ExecutablePath = @"C:\Other\Example.exe" },
                Next with { HostedContent = Next.HostedContent! with { ExecutablePath = @"C:\Other\Calculator.exe" } },
                Next with { HostedContent = Next.HostedContent! with { ApplicationIdentity = "other_pkg!App" } },
                Next with { HostedContent = null },
                Next with { HostedContent = Next.HostedContent! with { RootClassName = "OtherRoot" } } })
                Check(!WindowsScopeRules.SameApplication(App, wrong), "Wrong app accepted by shared host");
        });
        test("fix3_legacy_listed_extras_cannot_hide_session_change", () => {
            try { WindowsListedDiscovery.Resolve(App, new(Array.Empty<WindowsElementSelector>(), new[] { new WindowsExtraWindow(App.Title, new(), DateTimeOffset.Now.ToString("O")) }),
                _ => new[] { Next }, (w, _) => WindowsFixesVerification.Snapshot(w, w.Title), default); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.WindowMissing, "No rescue classification"); return; }
            throw new InvalidOperationException("Legacy session rebound through extras");
        });
        test("fix3_rescue_add_migrates_aumid_roundtrip_and_next_run", () => {
            var path = FilePath(); var store = new WindowsMacroStore(path); var p = Plan(App); store.Save(p);
            var extra = WindowsScopeRules.Capture(App, WindowsFixesVerification.Snapshot(Next, Next.Title));
            store.UpdateRescue(p, extra, selected: Next);
            var saved = new WindowsMacroStore(path).Definitions.Single();
            Check(saved.Target.Aumid == Next.Aumid && saved.ExtraWindows.Count == 1, "Rescue migration not persisted");
            var found = WindowsListedDiscovery.Resolve(saved.Target, new(saved.Steps.Select(s => s.Element).ToArray(), saved.ExtraWindows),
                _ => new[] { Next }, (w, _) => WindowsFixesVerification.Snapshot(w, w.Title), default);
            Check(found.Handle == Next.Handle && p.Target.Aumid == null, "Migrated extra not reusable or original changed");
        });
        test("fix3_editor_save_migrates_live_aumid_without_send", () => {
            var path = FilePath(); var d = new Driver(); d.Windows.Add(App with { Aumid = "fixture_pkg!App" });
            using var service = new WindowsMacroService(path, () => d, () => true); var p = Plan(App); service.Save(p);
            var saved = service.SaveEditedAsync(p, p, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(saved.Target.Aumid == "fixture_pkg!App" && new WindowsMacroStore(path).Definitions.Single().Target.Aumid == "fixture_pkg!App"
                && d.Sends == 0 && p.Target.Aumid == null, "Editor migration failed or sent/mutated");
        });
        test("fix3_editor_save_reopened_app_only_migrates_identity", () => {
            var path = FilePath(); var d = new Driver(); d.Windows.Add(Next);
            using var service = new WindowsMacroService(path, () => d, () => true); var p = Plan(App); service.Save(p);
            var saved = service.SaveEditedAsync(p, p, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(saved.Target.Aumid == Next.Aumid && saved.Target.Handle == App.Handle && d.Sends == 0, "Editor silently rebound or failed identity migration");
        });
        test("fix3_editor_migration_ambiguous_keeps_legacy", () => {
            var path = FilePath(); var d = new Driver(); d.Windows.Add(Next); d.Windows.Add(Next with { Handle = 99 });
            using var service = new WindowsMacroService(path, () => d, () => true); var p = Plan(App); service.Save(p);
            var saved = service.SaveEditedAsync(p, p, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(saved.Target.Aumid == null && d.Sends == 0, "Ambiguous migration selected a window");
        });
        test("fix3_editor_save_missing_live_keeps_legacy_record", () => {
            var path = FilePath(); using var service = new WindowsMacroService(path, () => new Driver(), () => true); var p = Plan(App); service.Save(p);
            var saved = service.SaveEditedAsync(p, p, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(saved.Target.Aumid == null, "Missing observation fabricated identity");
        });
        test("fix3_editor_merge_keeps_rescue_aumid", () => {
            var p = Plan(App); var current = WindowsMacroStore.Clone(p); current.Target = current.Target with { Aumid = "fixture_pkg!App" };
            var draft = WindowsMacroStore.Clone(p); draft.Name = "edited";
            var merged = WindowsMacroMerge.Merge(p, current, draft);
            Check(merged.Target.Aumid == "fixture_pkg!App" && merged.Name == "edited", "Stale editor lost rescue migration");
        });
        foreach (string scope in new[] { "popup", "item", "scope-menu", "ancestor-menu", "ancestor-popup", "plain" })
        foreach (bool trial in new[] { false, true }) test("fix3_timeout_menu_hint_" + scope + "_trial_" + trial, () => {
            var p = Plan(WindowsFixesVerification.Target); var step = p.Steps[0];
            var selector = step.Element with { ControlType = scope == "item" ? "MenuItem" : "Button", ScopeIsMain = scope != "popup",
                ScopeClassName = scope == "popup" ? "PopupHost" : scope == "scope-menu" ? "Menu" : "",
                Ancestors = scope.StartsWith("ancestor") ? new() { new("", scope == "ancestor-menu" ? "Menu" : "Pane", scope == "ancestor-popup" ? "PopupHost" : "", "") } : new() };
            step = step with { Element = selector, TimeoutMs = 100, Calibration = WindowsCalibrationState.Confirmed };
            p.Steps[0] = step;
            var model = new WindowsCalibration(step);
            if (trial) { var attempt = model.BeginAttempt(false, Array.Empty<WindowsActionMethod>()); p = WindowsCalibration.Single(p, 0, attempt); }
            var d = new Driver { Timeout = true }; d.Windows.Add(p.Target); var result = Run(d, p);
            bool hint = scope != "plain";
            Check(result.Status == WindowsRunStatus.Failed && !result.Steps.Single().Sent && d.Sends == 0 && d.Executions == 1
                && result.Message.Contains(WindowsLocate.MenuHint) == hint && result.Message.Contains("Increase timeout") == !hint, "Deadline path lost hint or changed send semantics");
            if (trial) { model.Observe(result.Steps.Single()); Check(model.Step.Calibration == WindowsCalibrationState.Confirmed, "Timeout erased calibration"); }
        });
        foreach (string failure in new[] { "absent", "uncertain", "cancel", "cancel-absent" }) test("fix3_hint_failure_semantics_" + failure, () => {
            var p = Plan(WindowsFixesVerification.Target); var d = new Driver { Absent = failure is "absent" or "cancel-absent", Uncertain = failure == "uncertain", Cancel = failure.StartsWith("cancel") };
            if (failure != "absent") p.Steps[0] = p.Steps[0] with { Element = p.Steps[0].Element with { ScopeIsMain = false } };
            d.Windows.Add(p.Target); var result = Run(d, p);
            Check(result.Message.Contains(WindowsLocate.MenuHint) == (failure == "absent"), "Menu hint hid uncertainty/user cancellation or absence lost");
        });
        foreach (bool guiOwner in new[] { false, true }) test("fix3_menu_selection_main_target_no_section_gui_" + guiOwner, () => {
            IntPtr main = (IntPtr)11, popup = (IntPtr)55;
            IntPtr Owner(IntPtr h) => h == popup ? WindowsWindowResolver.MenuOwner(h, "#32768", _ => guiOwner ? IntPtr.Zero : main, _ => main) : IntPtr.Zero;
            var resolved = WindowsWindowResolver.ResolveOwned(popup, 12, h => h == popup ? "#32768" : "Frame", Owner, _ => 12);
            Check(resolved == main, "Menu not normalized to main owner");
            var draft = new WindowsDraft(); var p = Plan(WindowsFixesVerification.Target);
            WindowsElementInfo Info(WindowsElementSelector s) => new("fixture", null, 1, s.Name, s.ControlType, s, Rectangle.Empty, true, false, "") { Actions = new() { WindowsStepKind.Expand } };
            WindowsContinuityVerification.RecordFixture(draft, p.Target, Info(p.Steps[0].Element));
            var menu = p.Steps[0].Element with { ScopeIsMain = false, ScopeClassName = "#32768", ControlType = "MenuItem" };
            WindowsContinuityVerification.RecordFixture(draft, p.Target with { Handle = resolved.ToInt64() }, Info(menu));
            Check(draft.Target!.Handle == main.ToInt64() && draft.Steps.Count == 2 && draft.Steps.All(s => !s.WindowSection)
                && !draft.Steps[1].Element.ScopeIsMain && draft.Steps[1].Element.ScopeClassName == "#32768", "Popup inserted application section or lost scope");
        });
        test("fix3_popup_owner_chain_top_and_cross_process_refusal", () => {
            IntPtr main = (IntPtr)11, intermediate = (IntPtr)44, popup = (IntPtr)55;
            IntPtr Owner(IntPtr h) => h == popup ? intermediate : h == intermediate ? main : IntPtr.Zero;
            Check(WindowsWindowResolver.ResolveOwned(popup, 12, _ => "PopupHost", Owner, _ => 12) == main, "Not highest owner");
            Check(WindowsWindowResolver.ResolveOwned(popup, 12, _ => "#32768", Owner, h => h == main ? 99u : 12u) == IntPtr.Zero, "Cross-process owner accepted");
            Check(WindowsWindowResolver.ResolveOwned(popup, 12, _ => "#32768", _ => IntPtr.Zero, _ => 12) == IntPtr.Zero, "Ownerless menu saved as application");
        });
        test("fix3_real_other_application_still_inserts_section", () => {
            var draft = new WindowsDraft(); var p = Plan(WindowsFixesVerification.Target);
            var element = new WindowsElementInfo("fixture", null, 1, "go", "Button", p.Steps[0].Element, Rectangle.Empty, true, false, "") { Actions = new() { WindowsStepKind.Expand } };
            WindowsContinuityVerification.RecordFixture(draft, p.Target, element);
            WindowsContinuityVerification.RecordFixture(draft, p.Target with { Handle = 77, ProcessId = 88, ExecutablePath = @"C:\Other\Other.exe" }, element);
            Check(draft.Steps.Count == 3 && draft.Steps[1].WindowSection && draft.Steps[1].NewWindow!.ProcessId == 88, "Real application switch lost");
        });
    }
}
