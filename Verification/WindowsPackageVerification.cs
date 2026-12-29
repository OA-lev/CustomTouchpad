using System.Diagnostics;
namespace CustomTouchpad;
internal static class WindowsPackageVerification
{
    private sealed class Launcher : IProcessLauncher {
        internal readonly List<ProcessStartInfo> Starts = new(); internal Action? Started;
        public long ForegroundWindow => 0;
        public int Start(ProcessStartInfo start) { Starts.Add(start); Started?.Invoke(); return 123; }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        void Check(bool ok, string reason) => WindowsFixesVerification.Check(ok, reason);
        var target = WindowsFixesVerification.Target with { ClassName = "ApplicationFrameWindow",
            Aumid = "fixture_pkg!App", HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calculator.exe") };
        var next = target with { Handle = 21, ProcessId = 22, ProcessStartTicks = 23,
            HostedContent = target.HostedContent! with { Handle = 41, ProcessId = 42, ProcessStartTicks = 43 } };
        test("fix5_same_package_session_change_rescue_not_rebind", () => {
            var rebound = WindowsWindowDiscovery.Resolve(target, h => h == next.Handle ? next : null, (_, _) => new[] { next }, default);
            Check(rebound == next, "Unique verified package session change did not rebind");
            try { WindowsWindowDiscovery.Resolve(target, h => h == next.Handle ? next : null, (_, _) => new[] { next, next with { Handle = 51 } }, default); }
            catch (WindowsOperationException ex) {
                Check(ex.IdentityMismatch == IdentityMismatch.Ambiguous && !ex.NoWindowCandidates, "Ambiguous package windows not refused"); return;
            }
            throw new InvalidOperationException("Ambiguous package windows selected one");
        });

        test("fix5_legacy_nonhosted_exe_record_can_accept_new_aumid_capture", () => {
            var old = WindowsFixesVerification.Target;
            Check(WindowsScopeRules.SameApplication(old, old with { Aumid = "fixture_pkg!App" }), "Older executable recipe rejected");
            Check(!WindowsScopeRules.SameApplication(old, old with { Aumid = "fixture_pkg!App", ExecutablePath = @"C:\\Other\\Example.exe" }), "Different executable accepted");
        });
        test("fix5_scope_same_aumid_only", () => {
            Check(WindowsScopeRules.SameApplication(target, next), "Same package cannot rescue");
            Check(!WindowsScopeRules.SameApplication(target, next with { HostedContent = next.HostedContent! with { ApplicationIdentity = "other_pkg!App" } }), "Different package allowed");
            Check(!WindowsScopeRules.SameApplication(target, next with { HostedContent = null }), "Missing content proof allowed");
        });
        test("fix5_hosted_hidden_identity_and_window_fallback", () => {
            Check(ForegroundContextReader.HostedIdentity(new[] { "fixture_pkg!App" }, false, () => null).State == IdentityReadState.Known, "Process identity lost");
            Check(ForegroundContextReader.HostedIdentity(Array.Empty<string>(), false, () => "fixture_pkg!App").State == IdentityReadState.Known, "Shell fallback ignored");
            Check(ForegroundContextReader.HostedIdentity(new[] { "fixture_pkg!App", "other_pkg!App" }, false, () => "fixture_pkg!App").State == IdentityReadState.Unknown, "Ambiguity hidden by fallback");
            Check(ForegroundContextReader.HostedIdentity(new[] { "fixture_pkg!App" }, true, () => "fixture_pkg!App").State == IdentityReadState.Unknown, "Partial inventory accepted");
        });
        test("fix5_package_start_uses_aumid_without_exe_or_argument_injection", () => {
            var start = WindowsLaunchOptions.StartInfo(target, "--unused");
            Check(Path.GetFileName(start.FileName) == "explorer.exe" && !start.UseShellExecute && start.Arguments == ""
                && start.ArgumentList.Single() == "shell:AppsFolder\\fixture_pkg!App", "Wrong package launch");
        });
        test("fix5_package_missing_aumid_disabled", () => {
            var unknown = target with { HostedContent = null, Aumid = null };
            Check(WindowsLaunchOptions.UnsupportedTarget(unknown), "Unknown package launch enabled");
            try { WindowsLaunchOptions.StartInfo(unknown, ""); } catch (WindowsOperationException) { return; }
            throw new InvalidOperationException("Unknown AUMID launched");
        });
        test("fix5_package_launch_then_unique_verified_binding", () => {
            var windows = new List<WindowsWindowTarget>(); var launcher = new Launcher { Started = () => windows.Add(next) };
            var definition = new AutomationMacroDefinition { Target = AutomationMapping.Target(target), LaunchIfNotRunning = true, LaunchTimeoutMs = 2000 };
            var session = new WindowsLaunchSession(definition, () => true);
            var result = session.Resolve(target, (t, strict) => WindowsWindowDiscovery.Resolve(target,
                h => windows.SingleOrDefault(w => w.Handle == h), (_, _) => windows.ToArray(), t, strict), launcher, default);
            Check(result == next && launcher.Starts.Count == 1, "Package launch not discovered");
        });
        test("fix5_package_launch_ambiguity_never_selects_one", () => {
            var windows = new List<WindowsWindowTarget>(); var launcher = new Launcher { Started = () => windows.AddRange(new[] { next, next with { Handle = 51 } }) };
            var session = new WindowsLaunchSession(new() { Target = AutomationMapping.Target(target), LaunchIfNotRunning = true, LaunchTimeoutMs = 2000 }, () => true);
            try { session.Resolve(target, (t, strict) => WindowsWindowDiscovery.Resolve(target,
                h => windows.SingleOrDefault(w => w.Handle == h), (_, _) => windows.ToArray(), t, strict), launcher, default); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.Ambiguous && launcher.Starts.Count == 1, "Ambiguity restarted or picked"); return; }
            throw new InvalidOperationException("Package twin selected");
        });
        test("fix5_live_package_unknown_identity_prevents_launch", () => {
            try { WindowsWindowDiscovery.Resolve(target, _ => null, (_, _) => new[] { next with { HostedContent = null, Aumid = null } }, default); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Unreadable candidate treated absent");
        });
        test("fix5_aumid_persistence_and_validation", () => {
            var p = WindowsVerification.Plan(); p.Target = p.Target with { Aumid = "fixture_pkg!App" };
            string path = Path.Combine(folder, "fix5", "windows.json"); new WindowsMacroStore(path).Save(p);
            Check(new WindowsMacroStore(path).Definitions.Single().Target.Aumid == p.Target.Aumid && AutomationMapping.Copy(AutomationMapping.FromWindows(p)).Target.Windows!.Aumid == p.Target.Aumid, "AUMID lost");
            Check(!WindowsPackageIdentity.Valid("bad!id\\other") && !WindowsPackageIdentity.Valid("bad id!App"), "Malformed AUMID accepted");
        });
    }
}
