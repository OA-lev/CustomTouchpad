using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CustomTouchpad;

// No native application/window/input calls: window inventories and launch are fixtures.
// Native filesystem tests use only this suite's fresh directories.
internal static class WindowsFix7Verification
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
        internal IReadOnlyDictionary<long, WindowsLaunchFrame?> Before = new Dictionary<long, WindowsLaunchFrame?>();
        internal bool Visible = true;
        internal int Sends, Listed; internal WindowsWindowTarget? Bound; internal WindowsMacroStep? Step;
        public IReadOnlyList<WindowsWindowTarget> PackageInventory(WindowsWindowTarget recorded, CancellationToken token) {
            token.ThrowIfCancellationRequested(); return Observe();
        }
        public IReadOnlyDictionary<long, WindowsLaunchFrame?> CapturePackageWindows(CancellationToken token)
            => Before;
        public bool PackageFrameVisible(long handle) => Visible;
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
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        foreach (string kind in new[] { "reused", "new", "missing", "ambiguous", "preexisting", "visible", "hidden", "trace" })
            test("fix7_launch_" + kind, () => {
                string trace = Path.Combine(folder, "fix7-launch-trace");
                if (kind == "trace") MacroTrace.Configure(trace);
                try {
                    var l = new Launcher(); var d = new Driver(l);
                    if (kind != "new") d.Before = new Dictionary<long, WindowsLaunchFrame?> {
                        [Fresh.Handle] = new(kind is "visible" or "hidden" or "preexisting" ? Fresh : Fresh with { HostedContent = null, Aumid = null }, kind == "preexisting") };
                    d.Visible = kind != "hidden";
                    d.Observe = () => l.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : kind == "ambiguous" ? new[] { Fresh, Fresh with { Handle = 900099 } }
                        : new[] { kind == "missing" || kind == "reused" && l.Watch.ElapsedMilliseconds < 100 ? Fresh with { HostedContent = null } : Fresh };
                    using var cancel = new CancellationTokenSource(kind == "hidden" ? 250 : 6000);
                    var r = Run(folder, d, l, Plan(), cancel.Token);
                    bool success = kind is "reused" or "new" or "visible" or "trace";
                    Check(success ? r.Status == WindowsRunStatus.Verified && d.Sends == 1 && l.Starts == 1
                        : d.Sends == 0 && r.Status != WindowsRunStatus.Verified, "Wrong launch outcome: " + kind);
                    if (kind == "missing") Check(r.Message.Contains("hazır olmadı") && l.Watch.ElapsedMilliseconds >= 1900, "Missing timeout message");
                    if (kind == "preexisting") Check(l.Starts == 0, "Live frame launched twice");
                    if (kind == "ambiguous") Check(r.Message.Contains("birden çok"), "Ambiguity not explicit");
                    if (kind == "trace") {
                        MacroTrace.Flush();
                        Check(Directory.GetFiles(trace, "*.jsonl").SelectMany(File.ReadAllLines).Any(line => {
                            using var row = JsonDocument.Parse(line); var root = row.RootElement;
                            return root.GetProperty("stage").GetString() == "launch.wait" && root.GetProperty("data").GetProperty("stage").GetString() == "ready"
                                && root.GetProperty("data").GetProperty("existedBefore").GetBoolean() && root.GetProperty("data").GetProperty("hwnd").GetInt64() == Fresh.Handle;
                        }), "Reused HWND trace missing");
                    }
                } finally { if (kind == "trace") MacroTrace.Shutdown(); }
            });
        test("fix7_unknown_old_and_new_frame_ambiguous", () => {
            var l = new Launcher(); var d = new Driver(l) { Before = new Dictionary<long, WindowsLaunchFrame?> { [Fresh.Handle] = null } };
            d.Observe = () => l.Starts == 0 ? Array.Empty<WindowsWindowTarget>() : new[] { Fresh, Fresh with { Handle = 900099 } };
            Check(Run(folder, d, l, Plan()).Message.Contains("birden çok") && d.Sends == 0, "Unknown old candidate bypassed uniqueness");
        });
        string project = Path.Combine(folder, "fix7-project"), isolated = Path.Combine(project, "profile"), real = Path.Combine(folder, "fix7-real");
        Directory.CreateDirectory(isolated);
        string file = Path.Combine(isolated, "settings.json");
        foreach (var item in new[] {
            ("real", Path.Combine(real, "settings.json"), false),
            ("upload", Path.Combine(project, ".tmp.driveupload", "93412"), true),
            ("download", Path.Combine(project, ".tmp.drivedownload", "93412"), true),
            ("other", Path.Combine(project, "other", "93412"), false),
            ("prefix", Path.Combine(project, ".tmp.driveupload-evil", "93412"), false),
            ("nested", Path.Combine(project, "other", ".tmp.driveupload", "93412"), false),
            ("internal", Path.Combine(isolated, "backup"), true) }) test("fix7_links_" + item.Item1, () => {
                int delays = 0;
                void Validate() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal), _ => delays++,
                    _ => new[] { file, item.Item2 }, isolated, real, project);
                if (item.Item3) { Validate(); Check(delays == 0, "Allowed link retried"); } else Refused(Validate);
            });
        test("fix7_unreadable_links", () => Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal), _ => { },
            _ => throw new IOException("fixture unreadable"), isolated, real, project)));
        test("fix7_real_veto_drive", () => Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(3, FileAttributes.Normal), _ => { },
            _ => new[] { file, Path.Combine(real, "settings.json"), Path.Combine(project, ".tmp.driveupload", "93412") }, isolated, real, project)));
        test("fix7_link_revalidation_error_refused", () => {
            int reads = 0;
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => ++reads % 2 == 1 ? new(2, FileAttributes.Normal)
                : throw new IOException("fixture changed"), _ => { }, _ => new[] { file, Path.Combine(project, ".tmp.driveupload", "93412") }, isolated, real, project));
        });
        test("fix7_drive_different_volume_refused", () => {
            string other = Path.GetPathRoot(file)!.StartsWith("Z:", StringComparison.OrdinalIgnoreCase) ? @"Y:\" : @"Z:\";
            Refused(() => TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal), _ => { },
                _ => new[] { file, Path.Combine(other, ".tmp.driveupload", "93412") }, isolated, real, other));
        });
        test("fix7_drive_trace", () => {
            string trace = Path.Combine(folder, "fix7-drive-trace"); MacroTrace.Configure(trace);
            try {
                TestHookProtocol.CheckFileIsolation(file, _ => new(2, FileAttributes.Normal), _ => throw new Exception("Retried"),
                    _ => new[] { file, Path.Combine(project, ".tmp.driveupload", "93412") }, isolated, real, project); MacroTrace.Flush();
                Check(Directory.GetFiles(trace, "*.jsonl").SelectMany(File.ReadAllLines).Any(line => {
                    using var row = JsonDocument.Parse(line); var r = row.RootElement;
                    return r.GetProperty("stage").GetString() == "isolation.links" && r.GetProperty("data").GetProperty("allowedLinks").GetBoolean()
                        && r.GetProperty("data").GetProperty("driveLinks").GetBoolean() && !r.GetProperty("data").GetProperty("internalLinks").GetBoolean();
                }), "Drive trace missing");
            } finally { MacroTrace.Shutdown(); }
        });
    }
}
