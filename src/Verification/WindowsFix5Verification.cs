using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
namespace CustomTouchpad;

// Window state, identities, restoration and launch are fakes; native files stay under the test directory.
internal static class WindowsFix5Verification
{
    private static readonly WindowsWindowTarget App = WindowsFixesVerification.Target with {
        ClassName = "ApplicationFrameWindow", Aumid = "fixture_pkg!App",
        HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calculator.exe") };
    private static readonly WindowsWindowTarget Detached = App with { HostedContent = null };
    private static readonly WindowsWindowTarget Shell = Detached with { Handle = 81, Aumid = null, Title = "" };
    private static WindowsWindowDiscovery.FrameState State(bool visible, bool iconic = false, uint cloak = 0, int hr = 0)
        => new(visible, iconic, cloak, hr, 82, (uint)App.ProcessId, @"C:\Windows\System32\ApplicationFrameHost.exe", "");
    private static IReadOnlyList<WindowsWindowTarget> Inventory(
        params (WindowsWindowTarget Window, WindowsWindowDiscovery.FrameState State)[] entries)
        => WindowsWindowDiscovery.Inventory(App.Rediscovery, entries.Select(e => (IntPtr)e.Window.Handle),
            h => entries.Single(e => e.Window.Handle == h.ToInt64()).State.Visible,
            h => entries.Single(e => e.Window.Handle == h.ToInt64()).Window.ClassName,
            h => (uint)entries.Single(e => e.Window.Handle == h.ToInt64()).Window.ProcessId,
            h => entries.Single(e => e.Window.Handle == h.ToInt64()).Window,
            h => entries.Single(e => e.Window.Handle == h.ToInt64()).State.Visible ? h : IntPtr.Zero,
            default, h => entries.Single(e => e.Window.Handle == h.ToInt64()).State);
    private sealed class Launcher : IProcessLauncher {
        internal int Starts; internal Action? Started;
        public long ForegroundWindow => 99;
        public int Start(ProcessStartInfo start) { Starts++; Started?.Invoke(); return 123; }
    }
    private static WindowsLaunchSession Session() => new(new() {
        Target = AutomationMapping.Target(App), LaunchIfNotRunning = true, LaunchTimeoutMs = 2000 }, () => true);
    private static WindowsWindowSelection Selection() => new(Array.Empty<WindowsElementSelector>(),
        Array.Empty<WindowsExtraWindow>());
    private static void Check(bool ok, string why) => WindowsFixesVerification.Check(ok, why);
    private static void Unknown(Action action) {
        try { action(); } catch (WindowsObservationUnknownException) { return; }
        throw new InvalidOperationException("Unknown inventory was accepted");
    }
    private static InvalidDataException Refused(Action action) {
        try { action(); } catch (InvalidDataException ex) { return ex; }
        throw new InvalidOperationException("Expected isolation refusal");
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        foreach (bool visible in new[] { false, true }) test("fix5_hidden_shell_plus_iconic_calc_selected_visible_" + visible, () => {
            var launcher = new Launcher(); int restores = 0, sends = 0;
            var observed = Inventory((Shell, State(false)), (Detached, State(visible, true, 2)));
            var found = Session().Resolve(App, (t, _) => WindowsListedDiscovery.Resolve(App, Selection(), _ => observed,
                (w, _) => WindowsFixesVerification.Snapshot(w, w.Title), t,
                (w, ct) => WindowsPackageIdentity.PrepareFrame(App, w, (_, _) => restores++, () => App, ct)),
                launcher, default, _ => observed);
            sends++;
            Check(found == App && launcher.Starts == 0 && restores == 1 && sends == 1
                && observed.Count == 1, "Hidden shell vetoed existing minimized Calculator");
        });
        test("fix5_hidden_shell_without_calc_launches_once", () => {
            bool started = false; var launcher = new Launcher { Started = () => started = true };
            IReadOnlyList<WindowsWindowTarget> Observe(CancellationToken _) => started
                ? Inventory((Shell, State(false)), (App, State(true))) : Inventory((Shell, State(false)));
            var found = Session().Resolve(App, (t, strict) => WindowsWindowDiscovery.Resolve(App,
                h => started && h == App.Handle ? App : null, (_, ct) => Observe(ct), t, strict),
                launcher, default, Observe);
            Check(found == App && launcher.Starts == 1, "Hidden empty shell prevented single absent-app launch");
        });
        foreach (var state in new[] { State(true), State(false, true), State(true, true, 2),
            State(true, false, 0, unchecked((int)0x80004005)) })
            test("fix5_plausible_unknown_zero_launch_send_" + state.Visible + "_" + state.Iconic + "_" + state.Cloak + "_" + state.CloakHresult, () => {
                var observed = Inventory((Shell, state)); var launcher = new Launcher(); int sends = 0;
                Unknown(() => {
                    Session().Resolve(App, (t, _) => WindowsListedDiscovery.Resolve(App, Selection(), _ => observed,
                        (_, _) => throw new InvalidOperationException("Unknown target context read"), t), launcher, default, _ => observed);
                    sends++;
                });
                Check(observed.Count == 1 && launcher.Starts == 0 && sends == 0, "Plausible unknown did not block");
            });
        foreach (var state in new[] { State(false), State(true, false, 1), State(true, false, 2),
            State(true, true, 1), State(true, true, 4), State(true, true, 3) })
            test("fix5_non_candidate_unknown_excluded_" + state.Visible + "_" + state.Iconic + "_" + state.Cloak, () => {
                var observed = Inventory((Shell, state));
                WindowsPackageIdentity.RequireKnownInventory(App, observed);
                Check(observed.Count == 0, "Inactive shell made inventory unknown");
            });
        test("fix5_known_hidden_frame_keeps_duplicate_launch_veto", () => {
            var observed = Inventory((Detached, State(false)));
            Check(observed.Count == 1 && WindowsPackageIdentity.Present(App, observed), "Identified hidden package lost");
        });
        foreach (bool plausible in new[] { false, true }) test("fix5_unreadable_frame_plausible_" + plausible, () => {
            IReadOnlyList<WindowsWindowTarget> Observe() => WindowsWindowDiscovery.Inventory(App.Rediscovery,
                new[] { (IntPtr)Shell.Handle }, _ => plausible, _ => Shell.ClassName, _ => (uint)Shell.ProcessId,
                _ => throw new WindowsObservationUnknownException("fixture unreadable frame"), h => h,
                default, _ => State(plausible));
            if (plausible) Unknown(() => Observe()); else Check(Observe().Count == 0, "Unreadable hidden shell blocked");
        });
        foreach (bool plausible in new[] { false, true }) test("fix5_missing_frame_pid_plausible_" + plausible, () => {
            IReadOnlyList<WindowsWindowTarget> Observe() => WindowsWindowDiscovery.Inventory(App.Rediscovery,
                new[] { (IntPtr)Shell.Handle }, _ => plausible, _ => Shell.ClassName, _ => 0,
                _ => throw new InvalidOperationException("PID-less frame captured"), h => h,
                default, _ => State(plausible) with { ProcessId = 0 });
            if (plausible) Unknown(() => Observe()); else Check(Observe().Count == 0, "Hidden PID-less shell blocked");
        });
        test("fix5_unknown_frame_not_lost_by_owner_resolver", () => {
            var observed = WindowsWindowDiscovery.Inventory(App.Rediscovery, new[] { (IntPtr)Shell.Handle },
                _ => true, _ => Shell.ClassName, _ => (uint)Shell.ProcessId, _ => Shell, _ => IntPtr.Zero,
                default, _ => State(true));
            Unknown(() => WindowsPackageIdentity.RequireKnownInventory(App, observed));
        });
        test("fix5_window_process_identity_fallback_and_agreement", () => {
            string id = App.Aumid!;
            Check(WindowsPackageIdentity.ConsistentAumid(id, null) == id
                && WindowsPackageIdentity.ConsistentAumid(null, id) == id
                && WindowsPackageIdentity.ConsistentAumid(id, id) == id
                && WindowsPackageIdentity.ConsistentAumid("invalid", "invalid") == null, "AUMID fallback failed");
        });
        test("fix5_window_process_identity_conflict_unknown", () => {
            Unknown(() => WindowsPackageIdentity.ConsistentAumid(App.Aumid, "other_pkg!App"));
        });
        test("fix5_unknown_frame_trace_contains_metadata_and_exclusion", () => {
            string trace = Path.Combine(folder, "fix5-frame-trace");
            MacroTrace.Configure(trace);
            try {
                Inventory((Shell, State(false)));
                MacroTrace.Flush();
                var row = Directory.GetFiles(trace, "*.jsonl").SelectMany(File.ReadAllLines)
                    .Select(line => JsonDocument.Parse(line)).Single(d => d.RootElement.GetProperty("stage").GetString() == "package.frame");
                using (row) {
                    var data = row.RootElement.GetProperty("data");
                    Check(data.GetProperty("className").GetString() == Shell.ClassName
                        && !data.GetProperty("visible").GetBoolean() && !data.GetProperty("iconic").GetBoolean()
                        && data.GetProperty("cloak").GetInt32() == 0 && data.GetProperty("owner").GetInt32() == 82
                        && data.GetProperty("processId").GetInt32() == App.ProcessId
                        && data.GetProperty("processPath").GetString()!.EndsWith("ApplicationFrameHost.exe")
                        && !data.GetProperty("candidate").GetBoolean(), "Frame trace evidence incomplete");
                }
            }
            finally { MacroTrace.Shutdown(); }
        });
        test("fix5_isolation_transient_links_recovers_within_budget", () => {
            int reads = 0, delays = 0;
            TestHookProtocol.CheckFileIsolation("fixture.json", _ => new(++reads <= 10 ? 2u : 1u, FileAttributes.Normal),
                ms => { Check(ms == 50, "Retry delay changed"); delays++; });
            Check(reads == 11 && delays == 10, "Transient link did not recover at retry boundary");
        });
        test("fix5_isolation_permanent_links_refused_after_500ms_budget", () => {
            int reads = 0, delayMs = 0;
            var ex = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => { reads++; return new(2, FileAttributes.Archive); },
                ms => delayMs += ms));
            Check(reads == 11 && delayMs == 500 && ex.Message.Contains("fixture.json") && ex.Message.Contains("2"),
                "Permanent links budget or evidence wrong");
        });
        test("fix5_isolation_reparse_with_links_never_retried", () => {
            int reads = 0, delays = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => { reads++; return new(2, FileAttributes.ReparsePoint); }, _ => delays++));
            Check(reads == 1 && delays == 0, "Reparse retried");
        });
        test("fix5_isolation_reparse_appearing_after_retry_refused_immediately", () => {
            int reads = 0, delays = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json",
                _ => new(2, ++reads == 1 ? FileAttributes.Normal : FileAttributes.ReparsePoint), _ => delays++));
            Check(reads == 2 && delays == 1, "Redirected replacement retried");
        });
        test("fix5_isolation_sharing_and_links_share_500ms_budget", () => {
            int reads = 0, delayMs = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => {
                if (++reads <= 3) throw new TestHookProtocol.IsolationReadException("CreateFileW", 32);
                return new(2, FileAttributes.Normal); }, ms => delayMs += ms));
            Check(reads == 11 && delayMs == 500, "Combined retries exceeded budget");
        });
        test("fix5_isolation_native_internal_hardlink_accepted", () => {
            string dir = Path.Combine(folder, "fix5-native-links"); Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "ayarlar.json.profile.json"), link = Path.Combine(dir, "replace-backup");
            File.WriteAllText(file, "{}");
            Check(CreateHardLink(link, file, IntPtr.Zero), "Hardlink fixture failed: " + Marshal.GetLastWin32Error());
            int delays = 0;
            TestHookProtocol.CheckFileIsolation(file, delay: ms => { delays++; File.Delete(link); });
            Check(delays == 0 && TestHookProtocol.ReadIsolationInformation(file).Links == 2
                && TestHookProtocol.IsolatedPath(Path.Combine(dir, "ayarlar.json")).Length > 0, "Internal links were not immediately accepted");
        });
    }
}
