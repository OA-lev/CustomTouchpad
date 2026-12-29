using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace CustomTouchpad;

// All window inventories, restoration and launches are fakes. File tests use only their own fixture directory.
internal static class WindowsFix4Verification
{
    private static readonly WindowsWindowTarget App = WindowsFixesVerification.Target with {
        ClassName = "ApplicationFrameWindow", Aumid = "fixture_pkg!App",
        HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 31, 32, 33, @"C:\Apps\Calculator.exe") };
    private static readonly WindowsWindowTarget Detached = App with { HostedContent = null };
    private sealed class Launcher : IProcessLauncher {
        internal int Starts; internal Action? Started;
        public long ForegroundWindow => 99;
        public int Start(ProcessStartInfo start) { Starts++; Started?.Invoke(); return 123; }
    }
    private sealed class Native : IWindowsRunNative {
        internal bool Minimized = true; internal int Restores, Minimizes;
        public IntPtr Foreground => (IntPtr)99;
        public bool Valid(WindowsWindowTarget target) => WindowsPackageIdentity.FrameSession(App, target);
        public bool Iconic(IntPtr window) => Minimized;
        public bool Related(IntPtr target, IntPtr foreground) => target == foreground;
        public void RestoreBehind(IntPtr window) { Restores++; Minimized = false; }
        public void Minimize(IntPtr window) { Minimizes++; Minimized = true; }
        public bool ReturnFocus(IntPtr window, Func<bool> mayContinue) => false;
    }
    private static void Check(bool ok, string message) => WindowsFixesVerification.Check(ok, message);
    private static InvalidDataException Refused(Action action) {
        try { action(); } catch (InvalidDataException ex) { return ex; }
        throw new InvalidOperationException("Expected isolation refusal");
    }
    private static WindowsLaunchSession Session() => new(new() {
        Target = AutomationMapping.Target(App), LaunchIfNotRunning = true, LaunchTimeoutMs = 2000 }, () => true);
    private static WindowsWindowSelection Selection() => new(Array.Empty<WindowsElementSelector>(),
        new[] { new WindowsExtraWindow(App.Title, new(), DateTimeOffset.Now.ToString("O")) });
    private static IReadOnlyList<WindowsWindowTarget> Inventory(WindowsWindowTarget target, bool visible)
        => WindowsWindowDiscovery.Inventory(App.Rediscovery, new[] { (IntPtr)target.Handle }, _ => visible,
            _ => target.ClassName, _ => (uint)target.ProcessId, _ => target, h => visible ? h : IntPtr.Zero, default);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        foreach (bool visible in new[] { false, true }) test("fix4_detached_frame_inventory_visible_" + visible, () => {
            var observed = Inventory(Detached, visible);
            Check(observed.Count == 1 && observed[0].HostedContent == null
                && WindowsPackageIdentity.Present(App, observed), "Detached frame lost from package inventory");
        });
        test("fix4_classic_hidden_inventory_unchanged", () => {
            var t = WindowsFixesVerification.Target;
            var observed = WindowsWindowDiscovery.Inventory(t.Rediscovery, new[] { (IntPtr)t.Handle },
                _ => false, _ => throw new InvalidOperationException("Unneeded hidden classic read"),
                _ => (uint)t.ProcessId, _ => t, h => h, default);
            Check(observed.Count == 0, "Classic hidden behavior changed");
        });
        test("fix4_inventory_unknown_class_never_absent", () => {
            try { WindowsWindowDiscovery.Inventory(App.Rediscovery, new[] { (IntPtr)App.Handle },
                _ => false, _ => "", _ => (uint)App.ProcessId, _ => Detached, h => h, default); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Unreadable class became absence");
        });
        test("fix4_inventory_unknown_process_never_absent", () => {
            try { WindowsWindowDiscovery.Inventory(App.Rediscovery, new[] { (IntPtr)App.Handle },
                _ => true, _ => App.ClassName, _ => 0, _ => Detached, h => h, default); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Unreadable PID became absence");
        });
        foreach (bool listed in new[] { false, true }) test("fix4_minimized_detached_frame_run_no_launch_listed_" + listed, () => {
            var native = new Native(); var state = new WindowsRunWindowState(true, native, false);
            var launcher = new Launcher(); int sends = 0;
            IReadOnlyList<WindowsWindowTarget> Observe(CancellationToken _) => Inventory(native.Minimized ? Detached : App, true);
            WindowsWindowTarget Prepare(WindowsWindowTarget frame, CancellationToken t) =>
                WindowsPackageIdentity.PrepareFrame(App, frame,
                    (w, ct) => state.EnsureRestored(AutomationMapping.Target(w), ct), () => native.Minimized ? Detached : App, t);
            try {
                WindowsWindowTarget Discover(CancellationToken t, bool strict) => listed
                    ? WindowsListedDiscovery.Resolve(App, Selection(), Observe,
                        (w, _) => WindowsFixesVerification.Snapshot(w, w.Title), t, Prepare)
                    : WindowsWindowDiscovery.Resolve(App, _ => Prepare(native.Minimized ? Detached : App, t),
                        (_, ct) => Observe(ct), t, strict);
                var found = Session().Resolve(App, Discover, launcher, default, Observe);
                Check(found == App && !native.Minimized, "Existing package frame not restored/bound");
                sends++; // Fake action only after successful discovery.
            }
            finally { state.Dispose(); }
            Check(launcher.Starts == 0 && sends == 1 && native.Restores == 1 && native.Minimizes == 1 && native.Minimized,
                "Duplicate launched or minimized state not returned");
        });
        test("fix4_hidden_detached_listed_presence_vetoes_launch", () => {
            var launcher = new Launcher(); int reads = 0, sends = 0;
            try {
                Session().Resolve(App, (t, _) => WindowsListedDiscovery.Resolve(App, Selection(),
                    _ => Inventory(Detached, false), (w, _) => { reads++; return WindowsFixesVerification.Snapshot(w, w.Title); }, t),
                    launcher, default, _ => Inventory(Detached, false));
                sends++;
            }
            catch (WindowsOperationException ex) { Check(!ex.NoWindowCandidates, "Present hidden package marked absent"); }
            Check(launcher.Starts == 0 && sends == 0 && reads == 0, "Hidden metadata frame launched or sent");
        });
        test("fix4_unknown_aumid_listed_zero_reads_launch_sends", () => {
            var launcher = new Launcher(); int reads = 0, sends = 0; bool refused = false;
            try {
                Session().Resolve(App, (t, _) => WindowsListedDiscovery.Resolve(App, Selection(),
                    _ => new[] { Detached with { Aumid = null } },
                    (w, _) => { reads++; return WindowsFixesVerification.Snapshot(w, w.Title); }, t), launcher, default);
                sends++;
            }
            catch (WindowsObservationUnknownException ex) { refused = ex.Message.Contains("AUMID"); }
            Check(refused && launcher.Starts == 0 && sends == 0 && reads == 0, "Unknown inventory permitted work");
        });
        test("fix4_no_package_window_launch_exactly_once", () => {
            var windows = new List<WindowsWindowTarget>(); var launcher = new Launcher { Started = () => windows.Add(App) };
            var found = Session().Resolve(App, (t, strict) => WindowsWindowDiscovery.Resolve(App,
                h => windows.SingleOrDefault(w => h == w.Handle), (_, _) => windows.ToArray(), t, strict),
                launcher, default, _ => windows.ToArray());
            Check(found == App && launcher.Starts == 1, "Absent package launch count wrong");
        });
        test("fix4_launch_guard_catches_false_absence_with_preexisting_frame", () => {
            var launcher = new Launcher(); int sends = 0; bool refused = false;
            try {
                Session().Resolve(App, (_, _) => throw new WindowsOperationException("fixture false absence") { NoWindowCandidates = true },
                    launcher, default, _ => new[] { Detached });
                sends++;
            }
            catch (WindowsOperationException ex) { refused = ex.Message.Contains("zaten açık"); }
            Check(refused && launcher.Starts == 0 && sends == 0, "Preexisting package relaunched");
        });
        test("fix4_launch_guard_unknown_inventory_zero_start_send", () => {
            var launcher = new Launcher(); int sends = 0; bool refused = false;
            try {
                Session().Resolve(App, (_, _) => throw new WindowsOperationException("fixture absence") { NoWindowCandidates = true },
                    launcher, default, _ => throw new WindowsObservationUnknownException("fixture unknown inventory"));
                sends++;
            }
            catch (WindowsObservationUnknownException) { refused = true; }
            Check(refused && launcher.Starts == 0 && sends == 0, "Unknown guard inventory launched or sent");
        });
        test("fix4_launch_guard_rechecks_race_before_start", () => {
            var launcher = new Launcher(); int inventories = 0; bool refused = false;
            try {
                Session().Resolve(App, (_, _) => throw new WindowsOperationException("fixture absence") { NoWindowCandidates = true },
                    launcher, default, _ => ++inventories == 1 ? Array.Empty<WindowsWindowTarget>() : new[] { Detached });
            }
            catch (WindowsOperationException ex) { refused = ex.Message.Contains("zaten açık"); }
            Check(refused && launcher.Starts == 0 && inventories == 2, "Window appearing before start ignored");
        });
        test("fix4_same_aumid_other_class_is_still_present", () => {
            var core = Detached with { Handle = 77, ClassName = "Windows.UI.Core.CoreWindow" };
            try { WindowsWindowDiscovery.Resolve(App, _ => null, (_, _) => Inventory(core, true), default); }
            catch (WindowsOperationException ex) { Check(!ex.NoWindowCandidates, "Same package other root ignored"); return; }
            throw new InvalidOperationException("Unrecorded root bound");
        });
        test("fix4_prepare_wrong_package_does_not_restore_or_capture", () => {
            var wrong = Detached with { Aumid = "other_pkg!App" };
            var found = WindowsPackageIdentity.PrepareFrame(App, wrong, (_, _) => throw new InvalidOperationException("Wrong app restored"),
                () => throw new InvalidOperationException("Wrong app recaptured"), default);
            Check(found == wrong, "Wrong app changed");
        });
        test("fix4_prepare_frame_identity_change_refused", () => {
            try { WindowsPackageIdentity.PrepareFrame(App, Detached, (_, _) => { },
                () => App with { ProcessStartTicks = App.ProcessStartTicks + 1 }, default); }
            catch (WindowsObservationUnknownException) { return; }
            throw new InvalidOperationException("Reused frame accepted after restore");
        });
        test("fix4_prepare_cancellation_before_restore", () => {
            using var stop = new CancellationTokenSource(); stop.Cancel();
            try { WindowsPackageIdentity.PrepareFrame(App, Detached, (_, _) => throw new InvalidOperationException("Cancelled restore"),
                () => App, stop.Token); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("Cancelled preparation continued");
        });
        test("fix4_prepare_delayed_reattached_corewindow_runtime_binding", () => {
            int captures = 0, restores = 0;
            var reattached = App with { HostedContent = App.HostedContent! with { Handle = 71, ProcessId = 72, ProcessStartTicks = 73 } };
            var binding = WindowsPackageIdentity.PrepareFrame(App, Detached, (_, _) => restores++,
                () => ++captures < 3 ? Detached : reattached, default);
            var found = WindowsWindowDiscovery.Resolve(binding, _ => reattached, (_, _) => new[] { reattached }, default);
            Check(found == reattached && restores == 1 && captures == 3 && App.HostedContent!.Handle == 31,
                "Delayed content not rebound locally or original record changed");
        });
        test("fix4_prepare_reattached_wrong_content_recipe_refused", () => {
            foreach (var wrong in new[] {
                App with { HostedContent = App.HostedContent! with { ExecutablePath = @"C:\Other\Wrong.exe" } },
                App with { HostedContent = App.HostedContent! with { RootClassName = "OtherRoot" } } }) {
                bool refused = false;
                try { WindowsPackageIdentity.PrepareFrame(App, Detached, (_, _) => { }, () => wrong, default); }
                catch (WindowsObservationUnknownException) { refused = true; }
                Check(refused, "Wrong content recipe accepted during reattachment");
            }
        });
        test("fix4_isolation_link_count_two_rejected", () => {
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => new(2, FileAttributes.Normal)));
            Check(error.Message.Contains("fixture.json") && error.Message.Contains("sabit bağlantı") && error.Message.Contains("2"), "Missing hardlink evidence");
        });
        test("fix4_isolation_one_sharing_violation_retried", () => {
            int reads = 0, delays = 0;
            TestHookProtocol.CheckFileIsolation("fixture.json", _ => ++reads == 1 ? throw new TestHookProtocol.IsolationReadException("CreateFileW", 32) : new(1, FileAttributes.Normal),
                ms => { Check(ms == 50, "Retry interval changed"); delays++; });
            Check(reads == 2 && delays == 1, "Transient sharing violation not recovered");
        });
        test("fix4_isolation_persistent_sharing_error_code", () => {
            int reads = 0, delays = 0;
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.lock", _ => {
                reads++; throw new TestHookProtocol.IsolationReadException("CreateFileW", 32); }, _ => delays++));
            Check(reads == 4 && delays == 3 && error.Message.Contains("32") && error.Message.Contains("fixture.lock")
                && error.Message.Contains("CreateFileW") && !error.Message.Contains("sabit bağlantı"), "Permanent sharing failure misreported");
        });
        test("fix4_isolation_information_failure_reports_operation_and_code", () => {
            int delays = 0;
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.bak",
                _ => throw new TestHookProtocol.IsolationReadException("GetFileInformationByHandle", 87), _ => delays++));
            Check(delays == 0 && error.Message.Contains("87") && error.Message.Contains("fixture.bak")
                && error.Message.Contains("GetFileInformationByHandle") && !error.Message.Contains("sabit bağlantı"), "Metadata failure misreported");
        });
        test("fix4_isolation_access_denied_not_retried", () => {
            int reads = 0;
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => {
                reads++; throw new TestHookProtocol.IsolationReadException("CreateFileW", 5); }));
            Check(reads == 1 && error.Message.Contains("5") && !error.Message.Contains("sabit bağlantı"), "Access denied hidden/retried");
        });
        test("fix4_isolation_reparse_point_rejected", () => {
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => new(1, FileAttributes.ReparsePoint)));
            Check(error.Message.Contains("yönlendirme"), "Reparse accepted");
        });
        test("fix4_isolation_zero_links_not_called_hardlink", () => {
            var error = Refused(() => TestHookProtocol.CheckFileIsolation("fixture.json", _ => new(0, FileAttributes.Normal)));
            Check(!error.Message.Contains("sabit bağlantı") && error.Message.Contains("(0)"), "Unknown link count accepted/misreported");
        });
        test("fix4_isolation_native_exclusive_lock_metadata_read", () => {
            string path = Path.Combine(folder, "fix4-isolation-lock", "ayarlar.json.profile.json.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var owner = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            bool oldReadBlocked = false;
            try { using var oldHandle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { oldReadBlocked = true; }
            Check(oldReadBlocked, "Old read-access path did not reproduce ERROR_SHARING_VIOLATION");
            var info = TestHookProtocol.ReadIsolationInformation(path);
            Check(info.Links == 1, "Exclusive lock metadata not read");
            Check(TestHookProtocol.IsolatedPath(Path.Combine(Path.GetDirectoryName(path)!, "ayarlar.json")).Length > 0, "Own lock isolation failed");
        });
        test("fix4_isolation_native_locked_hardlink_rejected", () => {
            string directory = Path.Combine(folder, "fix4-isolation-hardlink"); Directory.CreateDirectory(directory);
            string source = Path.Combine(folder, Path.GetFileName(directory) + "-external-source"), settings = Path.Combine(directory, "ayarlar.json");
            File.WriteAllText(source, "{}");
            Check(CreateHardLink(settings + ".lock", source, IntPtr.Zero), "Hardlink fixture failed: " + Marshal.GetLastWin32Error());
            using var owner = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var error = Refused(() => TestHookProtocol.IsolatedPath(settings));
            Check(error.Message.Contains("sabit bağlantı") && error.Message.Contains("2"), "Locked hardlink safety lost");
        });
        test("fix4_isolation_revalidates_family_after_startup", () => {
            string directory = Path.Combine(folder, "fix4-isolation-recheck"); Directory.CreateDirectory(directory);
            string source = Path.Combine(folder, Path.GetFileName(directory) + "-external-source"), settings = Path.Combine(directory, "ayarlar.json");
            TestHookProtocol.IsolatedPath(settings);
            File.WriteAllText(source, "{}");
            Check(CreateHardLink(settings + ".bak", source, IntPtr.Zero), "Hardlink fixture failed: " + Marshal.GetLastWin32Error());
            Refused(() => TestHookProtocol.IsolatedPath(settings));
        });
    }
}
