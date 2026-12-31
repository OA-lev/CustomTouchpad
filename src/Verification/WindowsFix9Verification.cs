using System.Drawing;

namespace CustomTouchpad;

// All discovery, document and action observations are fixtures; no native input or UIA.
internal static class WindowsFix9Verification
{
    private const string Document = "AAAAAAAAAAAAAAAA";
    private static readonly WindowsWindowTarget Recorded = WindowsFixesVerification.Target with { ExecutablePath = @"C:\Apps\Code.exe", Title = "a.txt" };
    private static readonly WindowsElementSelector Web = new("runtime", "field", "Button", "", "field") { Web = true, FrameworkId = "Chrome", WebHost = "https://example.test", WebDocument = Document };
    private static void Check(bool ok, string message) => WindowsFixesVerification.Check(ok, message);
    private sealed class Driver(WindowsWindowTarget actual) : IWindowsDriver, IWindowsWindowDiscovery
    {
        internal int Sends;
        internal bool Live;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
            => WindowsWindowDiscovery.Resolve(recorded, h => h == actual.Handle ? actual : null, (_, _) => new[] { actual }, token, requireSingle);
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, WindowsWindowSelection selection, CancellationToken token, bool requireSingle = false)
        {
            if (selection.Extras.Count > 0)
                return WindowsListedDiscovery.Resolve(recorded, selection, _ => new[] { actual },
                    (w, _) => WindowsFixesVerification.Snapshot(w, w.Title, Document), token);
            return WindowsWindowDiscovery.Resolve(recorded, h => Live && h == recorded.Handle ? recorded with { Title = "renamed" }
                    : h == actual.Handle ? actual : null,
                (_, _) => new[] { actual }, token, requireSingle, WindowsScopeRules.RequiresTitle(recorded, selection));
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            if (step.Element.Web && !WindowsTabContext.Guard(step.Element, Array.Empty<WindowsTabContext.Entry>(), "0/field", Document))
                throw WindowsTabContext.Mismatch(target.Title, Array.Empty<WindowsSelectorPart>());
            Sends++; return new(true, "fixture", true);
        }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        foreach (string kind in new[] { "electron_wrong", "electron_same", "electron_extra", "browser", "tabs", "desktop_wrong", "current", "live", "live_extra" })
            test("fix9_runner_" + kind, () => {
                var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
                plan.Target = kind == "browser" ? Recorded with { ExecutablePath = @"C:\Apps\msedge.exe" } : Recorded;
                bool web = kind is not ("tabs" or "desktop_wrong");
                var selector = web ? Web : plan.Steps[0].Element with { SelectedTabs = kind == "tabs"
                    ? new() { new("", "TabItem", "", "a.txt") } : new() };
                plan.Steps[0] = plan.Steps[0] with { Element = selector };
                if (kind == "current") plan.WindowScope = WindowsWindowScope.CurrentDocument;
                if (kind is "electron_extra" or "live_extra") plan.ExtraWindows.Add(new("b.txt", new(), DateTimeOffset.Now.ToString("O")) { WebDocument = Document });
                var actual = plan.Target with { Handle = kind == "live_extra" ? plan.Target.Handle : 21, Title = kind == "electron_same" ? "a.txt" : kind == "live_extra" ? "c.txt" : "b.txt" };
                var driver = new Driver(actual) { Live = kind == "live" };
                using var service = new WindowsMacroService(Path.Combine(folder, "fix9", kind + ".json"), () => driver, () => true);
                var result = service.RunAsync(plan).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                bool reject = kind is "electron_wrong" or "desktop_wrong";
                Check(driver.Sends == (reject ? 0 : 1), "Wrong send count: " + result.Message);
                Check(reject ? result.IdentityMismatch == IdentityMismatch.WindowMissing && !result.Steps.Any(s => s.Sent)
                    : result.Status == WindowsRunStatus.Verified, "Wrong resolution: " + result.Message);
                if (reject) {
                    var macro = AutomationMapping.FromWindows(plan);
                    var failure = new AutomationRunResult(AutomationStatus.Failed, result.Message, Array.Empty<AutomationStepResult>()) { IdentityMismatch = result.IdentityMismatch };
                    Check(WindowsRescuePolicy.Eligible(macro, failure, new(true, true, false, false, false, false, false)), "Rescue unavailable");
                }
            });
        foreach (string exe in new[] { "msedge.exe", "CHROME.EXE", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "Code.exe" })
            test("fix9_listed_web_" + exe, () => {
                var target = Recorded with { ExecutablePath = @"C:\Apps\" + exe };
                var selection = new WindowsWindowSelection(new[] { Web }, Array.Empty<WindowsExtraWindow>());
                var actual = new WindowsExtraWindow("b.txt", new(), DateTimeOffset.Now.ToString("O")) { WebDocument = Document };
                Check(WindowsListedDiscovery.Matches(target, selection, actual) == (exe != "Code.exe"), "Title policy mismatch");
                Check(!WindowsListedDiscovery.Matches(target, selection, actual with { Title = target.Title, WebDocument = "BBBBBBBBBBBBBBBB" }), "Fingerprint bypassed");
                Check(WindowsListedDiscovery.Matches(target, selection, actual with { Title = target.Title }), "Recorded title rejected");
                Check(WindowsListedDiscovery.Matches(target, selection with { Extras = new[] { actual } }, actual), "Extra title rejected");
            });
        test("fix9_title_mismatch_does_not_trigger_launch", () => {
            try { WindowsWindowDiscovery.Choose(Recorded, new[] { Recorded with { Handle = 21, Title = "b.txt" } }, true, requireTitle: true); }
            catch (WindowsOperationException ex) { Check(!ex.NoWindowCandidates && ex.IdentityMismatch == IdentityMismatch.WindowMissing, "Presence lost"); return; }
            throw new InvalidOperationException("Wrong title accepted");
        });
    }
}
