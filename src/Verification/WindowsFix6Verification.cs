using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CustomTouchpad;

// No native application/window/input calls: window inventories and launch are fixtures.
// Native filesystem tests use only this suite's fresh directories.
internal static class WindowsFix6Verification
{
    private static readonly WindowsWindowTarget App = WindowsFixesVerification.Target with {
        Handle = 900091, ClassName = "ApplicationFrameWindow", Aumid = "fixture_pkg!App",
        HostedContent = new("fixture_pkg!App", "Windows.UI.Core.CoreWindow", 900092, 32, 33, @"C:\Apps\Calculator.exe") };
    private static readonly WindowsWindowTarget Fresh = App with { Handle = 900093, ProcessId = 42, ProcessStartTicks = 43,
        Title = "new launch title", HostedContent = App.HostedContent! with { Handle = 900094, ProcessId = 45, ProcessStartTicks = 46 } };
    private static void Check(bool ok, string message) => WindowsFixesVerification.Check(ok, message);
    private sealed class Launcher : IProcessLauncher {
        internal int Starts; internal readonly Stopwatch Watch = new();
        public long ForegroundWindow => 0;
        public int Start(ProcessStartInfo start) { Starts++; Watch.Start(); return 123; }
    }
    private sealed class Driver(Launcher launcher) : IWindowsDriver, IWindowsWindowDiscovery, IWindowsPackageDiscovery {
        internal Func<IReadOnlyList<WindowsWindowTarget>> Observe = () => Array.Empty<WindowsWindowTarget>();
        internal IReadOnlySet<long> Before = new HashSet<long>();
        internal int Sends, Listed; internal WindowsWindowTarget? Bound; internal WindowsMacroStep? Step;
        internal IdentityMismatch ActionMismatch;
        public IReadOnlyList<WindowsWindowTarget> PackageInventory(WindowsWindowTarget recorded, CancellationToken token) {
            token.ThrowIfCancellationRequested(); return Observe();
        }
        public IReadOnlyDictionary<long, WindowsLaunchFrame?> CapturePackageWindows(CancellationToken token)
            => Before.ToDictionary(h => h, _ => (WindowsLaunchFrame?)null);
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
            => WindowsWindowDiscovery.Resolve(recorded, _ => null, (_, t) => PackageInventory(recorded, t), token, requireSingle);
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, WindowsWindowSelection selection, CancellationToken token, bool requireSingle = false) {
            Check(launcher.Starts == 0, "Listed title/session matching was used after launch"); Listed++;
            return WindowsListedDiscovery.Resolve(recorded, selection, t => PackageInventory(recorded, t),
                (w, _) => WindowsFixesVerification.Snapshot(w, w.Title), token);
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => WindowsFixesVerification.Snapshot(target, target.Title);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            if (ActionMismatch != IdentityMismatch.None) throw new WindowsOperationException("fixture late mismatch") { IdentityMismatch = ActionMismatch };
            Check(target == Fresh && target.HostedContent?.ApplicationIdentity == App.Aumid, "Wrong/incomplete target dispatched");
            Sends++; Bound = target; Step = step; return new(true, "fixture sent", true);
        }
        public void Dispose() { }
    }
    private static WindowsMacroDefinition Plan(bool listed = true) {
        var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
        plan.Target = App; plan.LaunchIfNotRunning = true; plan.LaunchTimeoutMs = 2000;
        // An original 100 ms step deadline must not truncate the launch's 2 s budget.
        plan.Steps[0] = plan.Steps[0] with { TimeoutMs = 100 };
        if (listed) plan.ExtraWindows.Add(new("old extra title", new(), DateTimeOffset.Now.ToString("O")));
        return plan;
    }
    private static WindowsRunResult Run(string folder, Driver driver, Launcher launcher, WindowsMacroDefinition plan, CancellationToken token = default) {
        using var service = new WindowsMacroService(Path.Combine(folder, Guid.NewGuid() + ".windows.json"), () => driver, () => true) { ProcessLauncher = launcher };
        return service.RunAsync(plan, token).WaitAsync(TimeSpan.FromSeconds(7)).GetAwaiter().GetResult();
    }
    private static InvalidDataException Refused(Action action) {
        try { action(); } catch (InvalidDataException ex) { return ex; }
        throw new InvalidOperationException("Isolation was accepted");
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLink(string link, string existing, IntPtr security);
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        foreach (bool listed in new[] { false, true }) test("fix6_launch_content_after_300ms_runs_listed_" + listed, () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] {
                launcher.Watch.ElapsedMilliseconds < 100 ? Fresh with { HostedContent = null, Aumid = null }
                : launcher.Watch.ElapsedMilliseconds < 300 ? Fresh with { HostedContent = null } : Fresh };
            var p = Plan(listed); var result = Run(folder, d, launcher, p);
            Check(result.Status == WindowsRunStatus.Verified && launcher.Starts == 1 && d.Sends == 1 && d.Bound == Fresh
                && d.Step!.Element.RuntimeId == "" && d.Step.Element.SelectedTabRuntimeIds.Count == 0
                && launcher.Watch.ElapsedMilliseconds >= 300 && p.Target == App && (!listed || d.Listed == 1), "Delayed package not bound exactly once");
        });
        test("fix6_launch_unattached_times_out_zero_sends_no_rescue", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh with { HostedContent = null } };
            var p = Plan(); var r = Run(folder, d, launcher, p);
            Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("Uygulama açıldı ama penceresi 2 sn içinde hazır olmadı")
                && d.Sends == 0 && launcher.Starts == 1 && launcher.Watch.ElapsedMilliseconds >= 1900 && launcher.Watch.ElapsedMilliseconds < 3500
                && r.IdentityMismatch == IdentityMismatch.None && !r.Steps.Any(s => s.Sent), "Unready package timeout not explicit/safe");
            Check(!WindowsRescuePolicy.Eligible(AutomationMapping.FromWindows(p), new AutomationRunResult(AutomationStatus.Failed, r.Message, Array.Empty<AutomationStepResult>()) { IdentityMismatch = r.IdentityMismatch }, new(true,true,false,false,false,false,false)), "Fresh launch asked rescue");
        });
        test("fix6_launch_two_new_frames_even_one_detached_zero_sends", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh, Fresh with { Handle = 900095, HostedContent = null } };
            var r = Run(folder, d, launcher, Plan());
            Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("birden çok yeni pencere") && d.Sends == 0
                && launcher.Starts == 1 && r.IdentityMismatch == IdentityMismatch.None, "Ambiguous launch selected one/rescue");
        });
        test("fix6_launch_preexisting_unknown_hwnd_never_new", () => {
            var launcher = new Launcher(); var d = new Driver(launcher) { Before = new HashSet<long> { Fresh.Handle } };
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh };
            var r = Run(folder, d, launcher, Plan());
            Check(r.Status == WindowsRunStatus.Failed && d.Sends == 0 && r.Message.Contains("hazır olmadı"), "Old shell HWND counted as postlaunch frame");
        });
        test("fix6_launch_recheck_second_frame_zero_sends", () => {
            var launcher = new Launcher(); var d = new Driver(launcher); int postReads = 0;
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : ++postReads == 1 ? new[] { Fresh }
                : new[] { Fresh, Fresh with { Handle = 900095 } };
            Check(Run(folder, d, launcher, Plan()).Message.Contains("birden çok") && d.Sends == 0, "Second inventory not checked");
        });
        test("fix6_launch_wrong_hosted_class_zero_sends", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            // Frame and content disagree: no candidate is ever dispatched.
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] {
                Fresh with { HostedContent = Fresh.HostedContent! with { RootClassName = "WrongContent" } } };
            Check(Run(folder, d, launcher, Plan()).Status == WindowsRunStatus.Failed && d.Sends == 0, "Wrong hosted recipe sent");
        });
        test("fix6_launch_conflicting_content_aumid_zero_sends", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] {
                Fresh with { HostedContent = Fresh.HostedContent! with { ApplicationIdentity = "other_pkg!App" } } };
            using var cancel = new CancellationTokenSource(250);
            Check(Run(folder, d, launcher, Plan(), cancel.Token).Status == WindowsRunStatus.Cancelled && d.Sends == 0, "Conflicting content AUMID sent");
        });
        test("fix6_launch_unknown_inventory_retries_until_identity_ready", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : launcher.Watch.ElapsedMilliseconds < 100
                ? throw new WindowsObservationUnknownException("fixture attaching identity") : new[] { Fresh };
            Check(Run(folder, d, launcher, Plan()).Status == WindowsRunStatus.Verified && d.Sends == 1, "Early unknown stopped launch wait");
        });
        test("fix6_launch_early_native_capture_error_waits_for_ready", () => {
            var launcher = new Launcher(); var d = new Driver(launcher);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : launcher.Watch.ElapsedMilliseconds < 100
                ? throw new WindowsOperationException("fixture process metadata attaching") : new[] { Fresh };
            Check(Run(folder, d, launcher, Plan()).Status == WindowsRunStatus.Verified && d.Sends == 1, "Early frame capture error stopped readiness wait");
        });
        test("fix6_launch_cancel_while_attaching_zero_sends", () => {
            var launcher = new Launcher(); var d = new Driver(launcher); using var cancel = new CancellationTokenSource(250);
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh with { HostedContent = null } };
            Check(Run(folder, d, launcher, Plan(), cancel.Token).Status == WindowsRunStatus.Cancelled && d.Sends == 0 && launcher.Starts == 1, "Cancelled launch dispatched");
        });
        test("fix6_launch_late_action_mismatch_no_rescue", () => {
            var launcher = new Launcher(); var d = new Driver(launcher) { ActionMismatch = IdentityMismatch.WindowMissing };
            d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh };
            var r = Run(folder, d, launcher, Plan());
            Check(r.Status == WindowsRunStatus.Failed && r.IdentityMismatch == IdentityMismatch.None && d.Sends == 0, "Late launch error invited rescue");
        });
        test("fix6_launch_trace_wait_stages_and_elapsed", () => {
            string trace = Path.Combine(folder, "fix6-launch-trace"); MacroTrace.Configure(trace);
            try {
                var launcher = new Launcher(); var d = new Driver(launcher);
                d.Observe = () => launcher.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] {
                    launcher.Watch.ElapsedMilliseconds < 300 ? Fresh with { HostedContent = null } : Fresh };
                Check(Run(folder, d, launcher, Plan()).Status == WindowsRunStatus.Verified, "Trace run failed");
                MacroTrace.Flush();
                var rows = Directory.GetFiles(trace, "*.jsonl").SelectMany(File.ReadAllLines).Select(s => JsonDocument.Parse(s)).ToArray();
                try {
                    var stages = rows.Where(r => r.RootElement.GetProperty("stage").GetString() == "launch.wait").Select(r => r.RootElement.GetProperty("data")).ToArray();
                    Check(stages.Any(s => s.GetProperty("stage").GetString() == "hosted-content")
                        && stages.Any(s => s.GetProperty("stage").GetString() == "ready" && s.GetProperty("elapsedMs").GetInt64() >= 300
                            && s.GetProperty("previousStageMs").GetInt64() >= 300), "Wait stage/time evidence missing");
                } finally { foreach (var row in rows) row.Dispose(); }
            } finally { MacroTrace.Shutdown(); }
        });
        string isolation = Path.Combine(folder, "fix6-isolation"); Directory.CreateDirectory(isolation);
        string file = Path.Combine(isolation, "ayarlar.json"), inside = file + ".bak", outside = Path.Combine(folder, "fix6-outside.json");
        foreach (var item in new[] { ("internal", new[] { file, inside }, true), ("external", new[] { file, outside }, false),
            ("prefix_trick", new[] { file, isolation + "-other\\backup" }, false), ("incomplete", new[] { file }, false),
            ("duplicate", new[] { file, file }, false), ("relative", new[] { file, "backup" }, false) })
            test("fix6_isolation_names_" + item.Item1, () => {
                int delays = 0;
                void Validate() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal),
                    _ => delays++, _ => item.Item2, isolation);
                if (item.Item3) { Validate(); Check(delays == 0, "Internal names retried"); } else Refused(Validate);
            });
        test("fix6_isolation_unreadable_names_rejected", () => {
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal), _ => { },
                _ => throw new TestHookProtocol.IsolationReadException("FindFirstFileNameW", 5), isolation));
        });
        test("fix6_isolation_reparse_rejected_without_name_read", () => {
            int names = 0, delays = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.ReparsePoint), _ => delays++,
                _ => { names++; return new[] { file, inside }; }, isolation));
            Check(names == 0 && delays == 0, "Reparse read/retried");
        });
        test("fix6_isolation_changing_count_never_internal_proof", () => {
            int reads = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(++reads % 2 == 1 ? 2u : 3u, FileAttributes.Normal), _ => { },
                _ => new[] { file, inside }, isolation));
        });
        test("fix6_isolation_replaced_file_id_never_internal_proof", () => {
            int reads = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal, 1, (ulong)++reads), _ => { },
                _ => new[] { file, inside }, isolation));
        });
        test("fix6_isolation_native_internal_links_locked_and_logged", () => {
            File.WriteAllText(file, "{}"); Check(CreateHardLink(inside, file, IntPtr.Zero), "Hardlink fixture failed: " + Marshal.GetLastWin32Error());
            string trace = Path.Combine(folder, "fix6-link-trace"); MacroTrace.Configure(trace);
            try {
                using var owner = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var names = TestHookProtocol.ReadLinkNames(file);
                Check(names.Count == 2 && names.Contains(file, StringComparer.OrdinalIgnoreCase) && names.Contains(inside, StringComparer.OrdinalIgnoreCase), "Native names incomplete");
                TestHookProtocol.IsolatedPath(file); MacroTrace.Flush();
                Check(Directory.GetFiles(trace, "*.jsonl").SelectMany(File.ReadAllLines).Any(line => {
                    using var row = JsonDocument.Parse(line); var root = row.RootElement;
                    return root.GetProperty("stage").GetString() == "isolation.links" && root.GetProperty("data").GetProperty("internalLinks").GetBoolean()
                        && root.GetProperty("data").GetProperty("names").GetArrayLength() == 2;
                }), "Internal-name trace missing");
            } finally { MacroTrace.Shutdown(); }
        });
        test("fix6_isolation_native_external_link_refused", () => {
            Check(CreateHardLink(outside, file, IntPtr.Zero), "External fixture link failed");
            Refused(() => TestHookProtocol.IsolatedPath(file));
        });
        test("fix6_save_diagnosis_real_writer_isolated_only", () => {
            string savedPath = AyarlarYoneticisi.DosyaYolu;
            string path = Path.Combine(folder, "fix6-save-diagnosis", "ayarlar.json");
            var samples = new List<object>();
            try {
                AyarlarYoneticisi.Yapilandir(path); Check(AyarlarYoneticisi.Yukle().Basarili, "Fixture load failed");
                for (int i = 0; i < 12; i++) {
                    Check(AyarlarYoneticisi.Kaydet().Basarili, "Fixture save failed");
                    samples.Add(new { save = i + 1, path, links = TestHookProtocol.ReadIsolationInformation(path).Links, names = TestHookProtocol.ReadLinkNames(path) });
                    TestHookProtocol.IsolatedPath(path);
                }
                File.WriteAllText(Path.Combine(folder, "fix6-save-evidence.json"), JsonSerializer.Serialize(samples, new JsonSerializerOptions { WriteIndented = true }));
            } finally { AyarlarYoneticisi.Yapilandir(savedPath); }
        });
    }
}
