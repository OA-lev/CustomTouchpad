namespace CustomTouchpad;
internal static class WindowsRunStateVerification
{
    private sealed class Fake : IWindowsRunNative
    {
        internal IntPtr Current = (IntPtr)99;
        internal HashSet<IntPtr> Minimized = new();
        internal int FocusCalls, Restores, Minimizes;
        public IntPtr Foreground => Current;
        public bool Valid(WindowsWindowTarget target) => true;
        public bool Iconic(IntPtr window) => Minimized.Contains(window);
        public bool Related(IntPtr target, IntPtr window) => target == window || window == (IntPtr)(target.ToInt64() + 1000);
        public void RestoreBehind(IntPtr window) { Restores++; Minimized.Remove(window); }
        public void Minimize(IntPtr window) { Minimizes++; Minimized.Add(window); }
        public bool ReturnFocus(IntPtr window, Func<bool> mayContinue) { if (!mayContinue()) return false; FocusCalls++; Current = window; return true; }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        void Check(bool ok, string reason) => WindowsFixesVerification.Check(ok, reason);
        var target = WindowsFixesVerification.Target; var handle = (IntPtr)target.Handle;
        foreach (bool child in new[] { false, true }) foreach (bool minimized in new[] { false, true }) {
            test("fix4_focus_and_minimized_restore_" + child + "_" + minimized, () => {
                var native = new Fake(); if (minimized) native.Minimized.Add(handle);
                var state = new WindowsRunWindowState(true, native, false); state.Track(target);
                state.EnsureRestored(AutomationMapping.Target(target), default);
                native.Current = child ? (IntPtr)(target.Handle + 1000) : handle; state.Dispose(); state.Dispose();
                Check(native.Current == (IntPtr)99 && native.FocusCalls == 1 && native.Minimizes == (minimized ? 1 : 0), "Focus/minimized not returned");
            });
        }
        test("fix4_user_changed_anytime_no_restoration", () => {
            var n = new Fake(); n.Minimized.Add(handle);
            var state = new WindowsRunWindowState(true, n, false); state.Track(target); state.EnsureRestored(AutomationMapping.Target(target), default);
            n.Current = (IntPtr)777; state.Observe(); n.Current = handle; state.Dispose();
            Check(n.FocusCalls == 0 && n.Minimizes == 0, "User intervention overwritten");
        });
        test("fix4_same_process_unrelated_window_not_restored", () => {
            var n = new Fake(); var state = new WindowsRunWindowState(true, n, false); state.Track(target);
            n.Current = (IntPtr)888; state.Dispose(); Check(n.FocusCalls == 0, "Unrelated foreground overwritten");
        });
        test("fix4_final_expand_keeps_menu_and_minimized_state", () => {
            var n = new Fake(); n.Minimized.Add(handle);
            var state = new WindowsRunWindowState(true, n, false); state.Track(target); state.EnsureRestored(AutomationMapping.Target(target), default);
            n.Current = handle;
            state.Outcome(new(WindowsStepKind.Expand, null), new(AutomationStatus.Verified, "", true) { Method = WindowsActionMethod.Expand });
            state.Outcome(new(WindowsStepKind.Delay, null), new(AutomationStatus.Verified, ""));
            state.Dispose(); Check(n.FocusCalls == 0 && n.Minimizes == 0, "Open menu closed by handback");
        });
        test("fix4_expand_then_invoke_returns_run_start_focus", () => {
            var n = new Fake(); var state = new WindowsRunWindowState(true, n, false); state.Track(target); n.Current = handle;
            state.Outcome(new(WindowsStepKind.Expand, null), new(AutomationStatus.Verified, "", true));
            Check(n.FocusCalls == 0, "Focus returned during menu chain");
            state.Outcome(new(WindowsStepKind.InvokeElement, null), new(AutomationStatus.Dispatched, "", true));
            state.Dispose(); Check(n.Current == (IntPtr)99, "Menu chain lost run-start foreground");
        });
        test("fix4_explicit_foreground_policy_no_restoration", () => {
            var n = new Fake(); var state = new WindowsRunWindowState(false, n, false); state.Track(target); n.Current = handle;
            state.Dispose(); Check(n.FocusCalls == 0 && n.Minimizes == 0, "Explicit focus undone");
        });
        test("fix4_failed_step_still_restores", () => {
            var n = new Fake(); var state = new WindowsRunWindowState(true, n, false); state.Track(target); n.Current = handle;
            state.Outcome(new(WindowsStepKind.InvokeElement, null), new(AutomationStatus.Failed, "")); state.Dispose();
            Check(n.Current == (IntPtr)99, "Failure skipped cleanup");
        });
    }
}
