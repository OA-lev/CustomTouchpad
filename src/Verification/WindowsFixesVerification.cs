using System.Drawing;
namespace CustomTouchpad;
internal static class WindowsFixesVerification
{
    internal static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal static readonly WindowsWindowTarget Target = new(11, 12, 13, @"C:\Apps\Example.exe", "Frame", "original");
    internal static WindowsInspection Snapshot(WindowsWindowTarget target, string title, string? document = null, params WindowsSelectorPart[] tabs)
        => new(target with { Title = title }, new[] {
            new WindowsElementInfo("0", null, 0, title, "Window", new("", "", "Window", target.ClassName, title) { SelectedTabs = tabs.ToList() }, Rectangle.Empty, false, false, ""),
        }.Concat(document == null ? Array.Empty<WindowsElementInfo>() : new[] {
            new WindowsElementInfo("0/1", "0", 1, "", "Document", new("", "", "Document", "", "") { Web = true, WebDocument = document }, Rectangle.Empty, false, false, "")
        }).ToArray(), "");
    private sealed class ScopedDriver : IWindowsDriver, IWindowsWindowDiscovery
    {
        internal bool Scoped; internal WindowsWindowTarget? SentTo; internal WindowsMacroStep? SentStep;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false) => recorded;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, WindowsWindowSelection selection, CancellationToken token, bool requireSingle = false) {
            Scoped = true;
            return WindowsListedDiscovery.Resolve(recorded, selection,
                _ => new[] { recorded with { Title = "wrong" }, recorded with { Handle = 21, Title = "extra" } },
                (w, _) => Snapshot(w, w.Title), token);
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            SentTo = target; SentStep = step; return new(true, "fixture", true);
        }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {


        test("fix6_no_send_answers_keep_prior_calibration", () => {
            foreach (var answer in Enum.GetValues<WindowsTrialAnswer>()) {
                var model = new WindowsCalibration(WindowsVerification.Plan(WindowsStepKind.Expand).Steps[0] with { Calibration = WindowsCalibrationState.Confirmed });
                model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
                model.Observe(new(1, WindowsRunStatus.Verified, "already") { AlreadySatisfied = true, Method = WindowsActionMethod.Expand });
                model.Answer(answer); Check(model.Step.Calibration == WindowsCalibrationState.Confirmed, "No-send answer changed calibration");
            }
        });
        foreach (var state in Enum.GetValues<WindowsCalibrationState>()) {
            var oldState = state;
            test("fix6_no_send_preserves_" + state, () => {
                var step = WindowsVerification.Plan(WindowsStepKind.Expand).Steps[0] with { Calibration = oldState };
                var model = new WindowsCalibration(step); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
                model.Observe(new(1, WindowsRunStatus.Failed, WindowsLocate.MenuHint));
                Check(model.Step.Calibration == oldState && model.Phase == WindowsTrialPhase.Done && model.Message == WindowsLocate.MenuHint, "Prior calibration lost");
                Check(WindowsDraft.StepReady(model.Step) && AutomationDraft.StepReady(AutomationMapping.FromWindows(new WindowsMacroDefinition { Target = Target, Steps = new() { model.Step } }).Steps[0]), "Calibration blocks readiness");
            });
        }
        test("fix6_failed_unconfirmed_store_ready_warning", () => {
            foreach (var state in new[] { WindowsCalibrationState.Failed, WindowsCalibrationState.Unconfirmed }) {
                var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
                plan.Steps[0] = plan.Steps[0] with { Calibration = state };
                string path = Path.Combine(folder, "fix6", state + ".json"); new WindowsMacroStore(path).Save(plan);
                Check(new WindowsMacroStore(path).Definitions.Single().IsReady && WindowsDraft.Label(plan.Steps[0], 0).Contains("warning:"), "Warning/readiness missing");
            }
        });
        test("fix6_single_trial_never_runs_predecessors", () => {
            var plan = WindowsVerification.Plan(WindowsStepKind.Expand, WindowsStepKind.InvokeElement);
            var single = WindowsCalibration.Single(plan, 1, plan.Steps[1]);
            Check(single.Steps.Count == 1 && single.Steps[0].Kind == WindowsStepKind.InvokeElement, "Automatic predecessor added");
        });
        test("fix6_cancel_before_send_preserves_confirmed", () => {
            var model = new WindowsCalibration(WindowsVerification.Plan(WindowsStepKind.Expand).Steps[0] with { Calibration = WindowsCalibrationState.Confirmed });
            model.BeginAttempt(false, Array.Empty<WindowsActionMethod>()); model.Cancel();
            Check(model.Step.Calibration == WindowsCalibrationState.Confirmed, "Cancel erased prior proof");
        });


        test("fix8_only_overlapping_own_windows_minimized_then_restored", () => {
            var calls = new List<string>();
            WindowsLocateWindows.Entry E(Rectangle bounds, bool minimized, string name) => new(bounds, minimized, () => calls.Add("min:" + name), () => calls.Add("restore:" + name));
            var lease = new WindowsLocateWindows(new[] { E(new(0,0,100,100), false, "editor"), E(new(300,300,100,100), false, "other"), E(new(0,0,100,100), true, "already") }, new[] { new Rectangle(10,10,20,20) });
            Check(calls.SequenceEqual(new[] { "min:editor" }), "Wrong window changed");
            lease.Dispose(); lease.Dispose();
            Check(calls.SequenceEqual(new[] { "min:editor", "restore:editor" }), "State not restored exactly once");
        });
        test("fix8_minimize_failure_restores_prior_windows", () => {
            int restores = 0;
            try { _ = new WindowsLocateWindows(new[] {
                new WindowsLocateWindows.Entry(new(0,0,100,100), false, () => { }, () => restores++),
                new WindowsLocateWindows.Entry(new(0,0,100,100), false, () => throw new IOException("fixture"), () => restores++)
            }, new[] { new Rectangle(10,10,20,20) }); } catch (IOException) { }
            Check(restores == 2, "Failure leaked editor state");
        });
        test("fix8_absent_menu_hint", () => Check(WindowsLocate.Result(0, Array.Empty<WindowsLocateItem>()).Message.Contains(WindowsLocate.MenuHint), "Menu hint absent"));
        var extra = new WindowsExtraWindow("extra", new(), "2026-11-21T12:00:00+03:00");

        test("fix2_runner_pins_unique_extra_and_clears_runtime_ids", () => {
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); plan.Target = Target;
            plan.ExtraWindows.Add(extra);
            var driver = new ScopedDriver();
            using var service = new WindowsMacroService(Path.Combine(folder, "fix2", "run.json"), () => driver, () => true);
            var result = service.RunAsync(plan).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(result.Status == WindowsRunStatus.Verified && driver.Scoped && driver.SentTo?.Handle == 21
                && driver.SentStep!.Element.RuntimeId == "" && driver.SentStep.Element.TabGuard?.RunFocusManaged == true, "Runner ignored scoped selection");
            Check(plan.Target.Handle == Target.Handle && plan.Steps[0].Element.RuntimeId != "", "Runtime rebound persisted");
        });
        test("fix2_current_document_keeps_existing_discovery", () => {
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); plan.Target = Target;
            plan.WindowScope = WindowsWindowScope.CurrentDocument; plan.ExtraWindows.Add(extra);
            var driver = new ScopedDriver();
            using var service = new WindowsMacroService(Path.Combine(folder, "fix2", "current.json"), () => driver, () => true);
            var result = service.RunAsync(plan).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(result.Status == WindowsRunStatus.Verified && !driver.Scoped && driver.SentTo == Target, "CurrentDocument behavior changed");
        });
        WindowsWindowSelection Selection(params WindowsExtraWindow[] e) => new(Array.Empty<WindowsElementSelector>(), e);
        WindowsWindowTarget Resolve(WindowsWindowSelection s, params WindowsWindowTarget[] windows)
            => WindowsListedDiscovery.Resolve(Target, s, _ => windows, (w, _) => Snapshot(w, w.Title), default);
        test("fix2_live_original_wrong_extra_unique_selected", () => Check(Resolve(Selection(extra), Target with { Title = "wrong" }, Target with { Handle = 21, Title = "extra" }).Handle == 21, "Extra ignored"));
        test("fix2_original_and_extra_both_match_ambiguous", () => {
            try { Resolve(Selection(extra), Target, Target with { Handle = 21, Title = "extra" }); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.Ambiguous, "Wrong mismatch"); return; }
            throw new InvalidOperationException("Picked one of two matches");
        });
        test("fix2_identical_extras_ambiguous", () => {
            try { Resolve(Selection(extra), Target with { Title = "extra" }, Target with { Handle = 21, Title = "extra" }); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.Ambiguous, "Wrong mismatch"); return; }
            throw new InvalidOperationException("Twin selected");
        });
        test("fix2_no_match_window_missing", () => {
            try { Resolve(Selection(extra), Target with { Title = "wrong" }); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.WindowMissing && !ex.NoWindowCandidates, "Launch/rescue classification"); return; }
            throw new InvalidOperationException("Unlisted selected");
        });
        test("fix2_web_document_over_title", () => {
            var s = new WindowsWindowSelection(new[] { new WindowsElementSelector("", "", "Button", "", "") { Web = true, WebDocument = "AAAAAAAAAAAAAAAA" } },
                new[] { extra with { WebDocument = "BBBBBBBBBBBBBBBB" } });
            Check(WindowsListedDiscovery.Matches(Target with { ExecutablePath = @"C:\Apps\msedge.exe" }, s, extra with { Title = "renamed", WebDocument = "BBBBBBBBBBBBBBBB" }), "Fingerprint ignored");
            Check(!WindowsListedDiscovery.Matches(Target, s, extra with { WebDocument = "CCCCCCCCCCCCCCCC" }), "Title bypassed fingerprint");
        });
        test("fix2_desktop_extra_selected_tabs", () => {
            var tab = new WindowsSelectorPart("", "TabItem", "", "other");
            Check(WindowsListedDiscovery.Matches(Target, Selection(extra with { SelectedTabs = new() { tab } }), extra with { Title = "renamed", SelectedTabs = new() { tab } }), "Tab context ignored");
        });
        test("fix2_incomplete_inventory_context_refused", () => {
            try { WindowsListedDiscovery.Resolve(Target, Selection(extra), _ => new[] { Target }, (w, _) => Snapshot(w, w.Title) with { Complete = false }, default); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Incomplete accepted");
        });
        test("fix2_context_race_refused", () => {
            int reads = 0;
            try { WindowsListedDiscovery.Resolve(Target, Selection(extra), _ => new[] { Target }, (w, _) => Snapshot(w, ++reads == 1 ? w.Title : "changed"), default); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.WindowMissing, "Race mismatch"); return; }
            throw new InvalidOperationException("Changed context selected");
        });
    }
}
