using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;

namespace CustomTouchpad;

internal static class WindowsFix8Verification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static T Fails<T>(Func<object?> action) where T : Exception
    {
        try { action(); } catch (T ex) { return ex; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
    private sealed class Launcher : IProcessLauncher
    {
        internal int Starts;
        public long ForegroundWindow => 0;
        public int Start(ProcessStartInfo start) { Starts++; return 99; }
    }
    private sealed class TimeoutDriver : IWindowsDriver
    {
        internal int Sends;
        public WindowsInspection Inspect(IntPtr w, CancellationToken t) => throw new System.NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr w, Point p, CancellationToken t) => throw new System.NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget w, CancellationToken t) => throw new System.NotSupportedException();
        public WindowsLocateResult Locate(WindowsWindowTarget w, WindowsMacroStep s, CancellationToken t)
            => throw new COMException("Operation timed out", unchecked((int)0x80131505));
        public WindowsActionResult Execute(WindowsWindowTarget w, WindowsMacroStep s, CancellationToken t) { Sends++; throw new InvalidOperationException(); }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        var target = WindowsVerification.Plan().Target;
        var field = WindowsVerification.Plan().Steps[0].Element;
        test("Fix8 L1 tabless complete context", () => {
            Check(WindowsTabContext.Matches(field with { SelectedTabs = new(), SelectedTabRuntimeIds = new() }, Array.Empty<WindowsTabContext.Entry>(), "0/2"), "Tabless refused");
            Check(!WindowsTabContext.Matches(field with { SelectedTabs = new() { new("tab", "TabItem", "", "A") } }, Array.Empty<WindowsTabContext.Entry>(), null), "Missing recorded tab relaxed");
        });
        test("Fix8 L1 query keys retain independent tab-container scope", () => {
            var entries = new[] {
                new WindowsTabContext.Entry(new("A", "TabItem", "", "A"), "tab-a", "0/container-a", true),
                new WindowsTabContext.Entry(new("B", "TabItem", "", "B"), "tab-b", "0/container-b", true) };
            var mapped = WindowsTabContext.Remap(entries, new Dictionary<string, string> { ["container-a"] = "0/2", ["container-b"] = "0/5" });
            Check(WindowsTabContext.Relevant(mapped, "0/2/3").Single().RuntimeId == "tab-a", "Unrelated container included");
            Fails<WindowsObservationUnknownException>(() => WindowsTabContext.Remap(entries, new Dictionary<string, string>()));
        });
        test("Fix8 L1 tab-context provider exceptions retain cause", () => {
            var error = new COMException("selection failed", unchecked((int)0x80004005));
            var ex = Fails<WindowsOperationException>(() => WindowsTabContext.Read(new[] { "tab" }, _ => throw error));
            Check(ReferenceEquals(ex.InnerException, error) && ex.Message.Contains("COMException"), "Cause lost");
            Check(WindowsTabContext.Read(Array.Empty<string>(), _ => throw error).Count == 0, "Tabless tree read nodes");
            Fails<OperationCanceledException>(() => WindowsTabContext.Read(new[] { "tab" }, _ => throw new OperationCanceledException()));
        });
        test("Fix8 J1 unsupported property omitted and uniqueness retained", () => {
            var ex = (PropertyNotSupportedException)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyNotSupportedException));
            string type = WindowsUiaProperties.Optional("ControlType/30003", () => throw ex, "");
            var selector = field with { ControlType = type };
            var plan = WindowsVerification.Plan(); plan.Steps[0] = plan.Steps[0] with { Element = selector };
            WindowsMacroStore.Validate(plan);
            Check(WindowsRecording.Match(target, selector, new[] { selector }, true).Unique, "Unique omitted type refused");
            Check(!WindowsRecording.Match(target, selector, new[] { selector, selector with { RuntimeId = "other" } }, true).Unique, "Ambiguous accepted");
        });
        test("Fix8 L1 J1 COM and cancellation are unknown not absent", () => {
            Fails<COMException>(() => WindowsUiaProperties.Optional("ControlType", () => throw new COMException("UIA failed"), ""));
            Fails<OperationCanceledException>(() => WindowsUiaProperties.Optional("ControlType", () => throw new OperationCanceledException(), ""));
        });
        foreach (bool legacy in new[] { false, true }) test("Fix8 L2 document writable pattern " + (legacy ? "Legacy" : "Value"), () => {
            Check(WindowsUiaProperties.TextWritable("Document", false, () => !legacy, () => legacy), "Writable document refused");
            Check(!WindowsUiaProperties.TextWritable("Document", true, () => true, () => true), "Password writable");
            Check(!WindowsUiaProperties.TextWritable("TitleBar", false, () => true, () => true), "Proxy container writable");
        });
        test("Fix8 L2 document focus fallback preserves draft", () => {
            var draft = new WindowsDraft();
            var selector = field with { ControlType = "Document" };
            var info = new WindowsElementInfo("0/1", "0", 1, "", "Document", selector, new Rectangle(1,1,40,40), true, false, "Bu alan metin yazmayı desteklemiyor; odaklama adımı eklendi") {
                Actions = new() { WindowsStepKind.FocusElement, WindowsStepKind.WaitForElement } };
            WindowsContinuityVerification.RecordFixture(draft, target, info);
            Check(draft.Steps.Count == 1 && draft.Steps[0].Kind == WindowsStepKind.FocusElement && draft.Steps[0].SupportReason.Contains("odaklama"), "Focus fallback lost");
        });
        test("Fix8 L2 writable document proposes text", () => {
            var draft = new WindowsDraft(); var selector = field with { ControlType = "Document" };
            var info = new WindowsElementInfo("0/1", "0", 1, "", "Document", selector, new Rectangle(1,1,40,40), true, true, "Value") {
                Actions = new() { WindowsStepKind.SetText, WindowsStepKind.FocusElement } };
            WindowsContinuityVerification.RecordFixture(draft, target, info);
            Check(draft.Steps[0].Kind == WindowsStepKind.SetText, "Text not proposed");
        });
        var second = target with { Handle = target.Handle + 1 };
        WindowsInspection Read(WindowsWindowTarget w, CancellationToken t) => new(w, new[] {
            new WindowsElementInfo("0", null, 0, w.Title, "Window", field with { ControlType = "Window", ScopeIsMain = true, SelectedTabs = new() }, Rectangle.Empty, false, false, "fixture") }, "fixture");
        test("Fix8 J2 current uses foreground among equal titles", () => {
            var choice = WindowsListedDiscovery.Resolve(target, new(new[] { field }, Array.Empty<WindowsExtraWindow>(), WindowsWindowScope.CurrentDocument),
                _ => new[] { target, second }, Read, default, foreground: () => second.Handle);
            Check(choice.Handle == second.Handle, "Foreground ignored");
        });
        test("Fix8 J2 current background uses Z order", () => Check(WindowsListedDiscovery.Current(new[] { second, target }, -1) == second, "Z order ignored"));
        test("Fix8 J2 listed equal titles remains ambiguous", () => {
            var ex = Fails<WindowsOperationException>(() => WindowsListedDiscovery.Resolve(target,
                new(new[] { field with { SelectedTabs = new() } }, Array.Empty<WindowsExtraWindow>()), _ => new[] { target, second }, Read, default));
            Check(ex.IdentityMismatch == IdentityMismatch.Ambiguous, "Listed ambiguity relaxed");
        });
        test("Fix8 J2 extra document permits changed loopback port only when explicitly added", () => {
            string oldUrl = "http://127.0.0.1:62968/", newUrl = "http://127.0.0.1:63500/";
            string fingerprint = WindowsSelectorMatching.WebDocumentFingerprint(newUrl)!;
            var extra = new WindowsExtraWindow("Untitled", new(), DateTimeOffset.Now.ToString("O")) { WebDocument = fingerprint };
            var selector = field with { Web = true, FrameworkId = "Chrome", WebHost = WindowsSelectorMatching.WebOrigin(oldUrl), WebDocument = WindowsSelectorMatching.WebDocumentFingerprint(oldUrl), TabGuard = new(WindowsWindowScope.OnlyListed, new[] { extra }), Ancestors = new() };
            var actual = selector with { RuntimeId = "new", WebHost = WindowsSelectorMatching.WebOrigin(newUrl), WebDocument = fingerprint };
            Check(WindowsSelectorMatching.Element(selector, actual), "Explicit extra origin refused");
            Check(!WindowsSelectorMatching.Element(selector with { TabGuard = new(WindowsWindowScope.OnlyListed, Array.Empty<WindowsExtraWindow>()) }, actual), "Unlisted origin accepted");
            IReadOnlyList<string> Find(string root, WindowsScopedSearch.Query query) => query.ControlType == "Document" ? new[] { "document" } : new[] { "element" };
            Check(WindowsScopedSearch.Find("root", selector, Find, _ => WindowsSelectorMatching.WebOrigin(newUrl), default, _ => fingerprint).Single() == "element", "Search still requires old port");
        });
        test("Fix8 J3 COM timeout produces accessibility message without dispatch", () => {
            var driver = new TimeoutDriver();
            using var service = new WindowsMacroService(Path.Combine(folder, "fix8-locate.json"), () => driver, () => true);
            var result = service.LocateAsync(WindowsVerification.Plan(), 0).GetAwaiter().GetResult();
            Check(result.Message.Contains(WindowsUiaProperties.TimeoutMessage) && result.Status != WindowsLocateStatus.Absent && driver.Sends == 0, "Timeout reported as absent");
        });
        foreach (bool timeout in new[] { false, true }) test("Fix8 J4 desktop waits for first element " + (timeout ? "deadline" : "ready"), () => {
            string exe = Path.Combine(folder, "fix8.exe"); File.WriteAllText(exe, "fixture - never executed");
            var recorded = target with { ExecutablePath = exe };
            var live = recorded with { Handle = recorded.Handle + 100, ProcessId = recorded.ProcessId + 1 };
            var definition = AutomationMapping.FromWindows(WindowsVerification.Plan()); definition.Target = AutomationMapping.Target(recorded);
            definition.LaunchIfNotRunning = true; definition.LaunchTimeoutMs = 2000;
            var launch = new WindowsLaunchSession(definition, () => true); var launcher = new Launcher(); int polls = 0;
            WindowsWindowTarget Discover(CancellationToken t, bool strict) {
                t.ThrowIfCancellationRequested();
                if (launcher.Starts == 0) throw new WindowsOperationException("absent") { NoWindowCandidates = true };
                return live;
            }
            bool Ready(WindowsWindowTarget w, CancellationToken t) { polls++; return !timeout && polls >= 3; }
            var watch = Stopwatch.StartNew();
            if (timeout) {
                var ex = Fails<WindowsOperationException>(() => launch.Resolve(recorded, Discover, launcher, default, desktopReady: Ready));
                Check(ex.Message.Contains("ilk adım") && watch.ElapsedMilliseconds >= 1800, "Launch deadline ignored");
            } else Check(launch.Resolve(recorded, Discover, launcher, default, desktopReady: Ready, desktopVisibility: _ => new Dictionary<long, bool> { [live.Handle] = false }) == live && polls >= 4 && watch.ElapsedMilliseconds >= 180, "Returned before ready");
            Check(launcher.Starts == 1, "Duplicate launch");
        });
    }
}
