namespace CustomTouchpad;

internal static class WindowsWindowFlowVerification
{
    private static readonly WindowsWindowTarget Root = new(101, 1001, 1234, Path.Combine(Environment.SystemDirectory, "flow-fixture.exe"), "FlowWindow", "İlk pencere");
    private static readonly WindowsWindowTarget Recorded = Root with { Handle = 202, Title = "Yeni pencere" };
    private static WindowsElementInfo Button() => new("button", null, 1, "Devam", "Button", new("recorded-runtime", "continue", "Button", "BUTTON", "Devam"),
        new System.Drawing.Rectangle(0, 0, 60, 30), false, false, "Düğme") { Actions = new() { WindowsStepKind.InvokeElement } };
    private static WindowsDraft Draft()
    {
        var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, Root, Button()); WindowsContinuityVerification.NewWindowFixture(draft, Recorded, Button()); return draft;
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class Driver : IWindowsDriver, IWindowsWindowTransitions
    {
        public List<WindowsWindowTarget> Candidates = new() { Recorded with { Handle = 303, ProcessStartTicks = 9999 } };
        public List<(long Window, string Runtime)> Calls = new();
        public bool Complete = true;
        public Action? AfterFirst;
        public IReadOnlySet<long> CaptureWindows(CancellationToken token) => new HashSet<long> { Root.Handle };
        public WindowsWindowTarget WaitForNewWindow(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token)
        {
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "transition left MTA worker");
            var found = WindowsWindowFlow.Choose(expected, title, excluded, Candidates, Complete);
            if (found != null) return found;
            token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); throw new InvalidOperationException();
        }
        public WindowsInspection Inspect(IntPtr handle, CancellationToken token) => new(Root, Array.Empty<WindowsElementInfo>(), "fake");
        public WindowsInspection InspectPoint(IntPtr handle, System.Drawing.Point point, CancellationToken token) => Inspect(handle, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => new(target, Array.Empty<WindowsElementInfo>(), "fake");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "action left MTA worker");
            Calls.Add((target.Handle, step.Element.RuntimeId)); if (Calls.Count == 1) AfterFirst?.Invoke(); return new(true, "ok", true);
        }
        public void Dispose() { }
    }
    public static void RunCases(Action<string, Action> test, string folder)
    {
        string Profile() => Path.Combine(folder, "window-flow", Guid.NewGuid().ToString("N"), "macros.json");
        WindowsRunResult Run(Driver driver, WindowsMacroDefinition definition, CancellationToken token = default) {
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            return service.RunAsync(definition, token).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        test("window_flow_preserves_root_and_persists_explicit_transition_v5", () => {
            var draft = Draft();
            Check(draft.Target == Root && draft.RecordingTarget == Recorded && draft.Steps.Count == 3 && draft.Ready, "transition replaced original target or lost steps");
            Check(draft.Steps[0].WindowBinding == null && draft.Steps[1].WindowBinding == draft.Steps[2].WindowBinding, "window segments lost");
            string path = Profile(); new WindowsMacroStore(path).Save(draft.Definition());
            var loaded = new WindowsMacroStore(path);
            Check(loaded.Error == null && loaded.Definitions.Single().Steps[1].NewWindow == Recorded && File.ReadAllText(path).Contains("\"Version\": 5"), "window schema roundtrip failed");
            var mapped = AutomationMapping.ToWindows(AutomationMapping.FromWindows(loaded.Definitions.Single()));
            Check(mapped.Steps[2].WindowBinding == draft.Steps[2].WindowBinding && mapped.Target == Root, "common mapping lost transition");
        });
        test("window_flow_routes_new_live_handle_and_never_repeats_first_action", () => {
            var driver = new Driver(); var result = Run(driver, Draft().Definition());
            Check(result.Status == WindowsRunStatus.Verified && result.Steps.Count == 3, "transition failed");
            Check(driver.Calls.Select(c => c.Window).SequenceEqual(new long[] { 101, 303 }), "recorded handle used, root overwritten or action repeated");
            Check(driver.Calls[1].Runtime.Length == 0 && !result.Steps[1].Sent, "old runtime identity leaked to new window or wait sent mutation");
        });
        test("window_flow_ambiguous_or_incomplete_observation_sends_no_next_action", () => {
            foreach (bool incomplete in new[] { false, true }) {
                var driver = new Driver { Complete = !incomplete };
                if (!incomplete) driver.Candidates.Add(Recorded with { Handle = 404 });
                var result = Run(driver, Draft().Definition());
                Check(result.Status == WindowsRunStatus.Failed && driver.Calls.Count == 1 && result.Steps.Count == 2, "ambiguous/unknown window received action");
                Check(result.Message.Contains(incomplete ? "tamamlanamadı" : "birden fazla"), "failure reason lost");
            }
        });
        test("window_flow_timeout_and_cancel_stop_without_retry", () => {
            var driver = new Driver { Candidates = new() }; var definition = Draft().Definition();
            definition.Steps[1] = definition.Steps[1] with { TimeoutMs = 100 };
            var result = Run(driver, definition);
            Check(result.Status == WindowsRunStatus.Failed && driver.Calls.Count == 1, "timeout replayed previous action");
            using var cancel = new CancellationTokenSource();
            var cancelled = new Driver { AfterFirst = () => cancel.Cancel() };
            result = Run(cancelled, Draft().Definition(), cancel.Token);
            Check(result.Status == WindowsRunStatus.Cancelled && cancelled.Calls.Count == 1, "cancellation continued workflow");
        });
        test("window_flow_excludes_existing_wrong_app_and_wrong_title", () => {
            var excluded = new HashSet<long> { 303 };
            var candidates = new[] { Recorded with { Handle = 303 }, Recorded with { Handle = 404, ExecutablePath = Path.Combine(Environment.SystemDirectory, "other.exe") }, Recorded with { Handle = 505, Title = "Başka belge" } };
            Check(WindowsWindowFlow.Choose(Recorded, Recorded.Title, excluded, candidates, true) == null, "unrelated or existing window chosen");
        });
        test("window_flow_removed_or_reordered_marker_cannot_execute", () => {
            var draft = Draft(); draft.Select(1); draft.RemoveSelected();
            Check(!draft.Ready && draft.StateText.Contains("geçiş sırası"), "deleted marker allowed implicit target change");
            var driver = new Driver(); var result = Run(driver, draft.Definition());
            Check(result.Status == WindowsRunStatus.Failed && driver.Calls.Count == 0, "invalid workflow had side effects");
            draft = Draft(); draft.Select(2); draft.MoveSelected(-1);
            Check(!draft.Ready, "step moved across transition remained executable");
            bool rejected = false;
            try { new WindowsMacroStore(Profile()).Save(draft.Definition()); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "bad sequence persisted");
        });
        test("window_flow_other_application_rejected_without_changing_draft", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, Root, Button()); bool rejected = false;
            try { WindowsContinuityVerification.NewWindowFixture(draft, Recorded with { ExecutablePath = Path.Combine(Environment.SystemDirectory, "other.exe") }, Button()); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && draft.Target == Root && draft.Steps.Count == 1, "cross-app pick modified draft");
        });
    }
}
