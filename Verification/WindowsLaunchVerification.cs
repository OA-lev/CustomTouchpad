using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomTouchpad;

internal static class WindowsLaunchVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static string Reject(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is WindowsOperationException or InvalidDataException or OperationCanceledException) { return ex.Message; }
        throw new InvalidOperationException("Expected refusal.");
    }
    private sealed class Launcher : IProcessLauncher
    {
        internal readonly List<ProcessStartInfo> Starts = new();
        internal Action? OnStart;
        internal int Thread;
        public long ForegroundWindow => Starts.Count;
        public int Start(ProcessStartInfo info) { Thread = Environment.CurrentManagedThreadId; Starts.Add(info); OnStart?.Invoke(); return 12345; }
    }
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery, IWindowsWindowTransitions
    {
        internal readonly List<WindowsWindowTarget> Windows = new();
        internal readonly List<(WindowsWindowTarget Target, WindowsMacroStep Step)> Calls = new();
        internal bool Complete = true;
        internal Action? BeforeInventory;
        internal Action? AfterAction;
        internal int Thread, Discoveries, NewWindows;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget target, CancellationToken token, bool requireSingle = false)
        {
            Thread = Environment.CurrentManagedThreadId; Discoveries++;
            Check(System.Threading.Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "Discovery left MTA.");
            return WindowsWindowDiscovery.Resolve(target, h => Windows.SingleOrDefault(w => w.Handle == h), (_, _) => {
                BeforeInventory?.Invoke();
                if (!Complete) throw new WindowsOperationException("Pencere araması tamamlanamadı; eksik gözlemle hedef seçilmedi.");
                return Windows.ToArray();
            }, token, requireSingle);
        }
        public IReadOnlySet<long> CaptureWindows(CancellationToken token) => new HashSet<long>();
        public WindowsWindowTarget WaitForNewWindow(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token)
        { NewWindows++; throw new WindowsOperationException("fixture yeni pencere yok"); }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop.");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => new(target, Array.Empty<WindowsElementInfo>(), "fixture");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            Check(Environment.CurrentManagedThreadId == Thread, "Action left discovery worker.");
            if (!Windows.Any(w => WindowsDraft.SameTarget(w, target))) throw new WindowsOperationException("Pinned target lost.");
            token.ThrowIfCancellationRequested(); Calls.Add((target, step)); AfterAction?.Invoke(); return new(true, "fixture");
        }
        public void Dispose() { }
    }

    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string root = Path.Combine(folder, "launch"); Directory.CreateDirectory(root);
        string FileAt(string relative) { string path = Path.GetFullPath(Path.Combine(root, relative)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "not an executable - never started"); return path; }
        string exe = FileAt("A/A.exe"), bExe = FileAt("B/B.exe");
        var a = new WindowsWindowTarget(900001, 700001, 111, exe, "FixtureLaunchA", "A");
        var b = a with { Handle = 900002, ProcessId = 700002, ExecutablePath = bExe, ClassName = "FixtureLaunchB", Title = "B" };
        var liveA = a with { Handle = 900003, ProcessId = 700003, ProcessStartTicks = 222 };
        var liveB = b with { Handle = 900004, ProcessId = 700004, ProcessStartTicks = 333 };
        WindowsMacroDefinition Plan(bool enabled = true) {
            var d = WindowsVerification.Plan(WindowsStepKind.WaitForElement); d.Target = a;
            d.LaunchIfNotRunning = enabled; d.LaunchArguments = "--private secret-launch-7193"; d.LaunchTimeoutMs = 2000; return d;
        }
        WindowsMacroStep Section(WindowsWindowTarget target, string binding) => new(WindowsStepKind.WaitForNewWindow, WindowsVerification.Plan().Steps[0].Element, target.Title) {
            NewWindow = target, WindowSection = true, WindowBinding = binding, AvailableActions = new() { WindowsStepKind.WaitForNewWindow }
        };
        WindowsRunResult Run(Driver driver, Launcher launcher, WindowsMacroDefinition plan, Func<bool>? gate = null, CancellationToken token = default) {
            using var service = new WindowsMacroService(Path.Combine(root, Guid.NewGuid()+".windows.json"), () => driver, gate ?? (() => true)) { ProcessLauncher = launcher };
            return service.RunAsync(plan, token).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        }
        test("launch_disabled_keeps_original_error_zero_starts", () => {
            var l = new Launcher(); var r = Run(new(), l, Plan(false));
            Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("açık değil veya") && l.Starts.Count == 0, "Disabled behavior changed.");
        });
        test("launch_absent_once_then_single_target_and_clean_runtime_ids", () => {
            var d = new Driver(); var l = new Launcher { OnStart = () => d.Windows.Add(liveA) };
            var r = Run(d, l, Plan()); var info = l.Starts.Single();
            Check(r.Status == WindowsRunStatus.Verified && d.Calls.Single().Target == liveA && d.Calls[0].Step.Element.RuntimeId == ""
                && d.Calls[0].Step.Element.SelectedTabRuntimeIds.Count == 0, "No continuation/clean binding.");
            Check(info.FileName == exe && info.Arguments == Plan().LaunchArguments && !info.UseShellExecute && info.WorkingDirectory == Path.GetDirectoryName(exe)
                && info.Verb == "" && info.WindowStyle == ProcessWindowStyle.Normal && l.Thread == d.Thread, "Unsafe process settings or wrong worker.");
        });
        test("launch_existing_target_never_started", () => {
            var d = new Driver(); d.Windows.Add(a); var l = new Launcher();
            Check(Run(d,l,Plan()).Status == WindowsRunStatus.Verified && l.Starts.Count == 0 && d.Calls[0].Step.Element.RuntimeId != "", "Existing binding changed.");
        });
        test("launch_initial_ambiguity_zero_starts", () => {
            var d = new Driver(); d.Windows.Add(liveA); d.Windows.Add(liveA with { Handle = 900005 }); var l = new Launcher();
            Check(Run(d,l,Plan()).Message.Contains("birden çok") && l.Starts.Count == 0 && d.Calls.Count == 0, "Ambiguity launched.");
        });
        test("launch_initial_exact_title_existing_selection_preserved", () => {
            var d = new Driver(); d.Windows.Add(liveA); d.Windows.Add(liveA with { Handle = 900005, Title = "other" }); var l = new Launcher();
            Check(Run(d,l,Plan()).Status == WindowsRunStatus.Verified && l.Starts.Count == 0, "Normal exact-title selection regressed.");
        });
        test("launch_incomplete_observation_zero_starts", () => {
            var d = new Driver { Complete = false }; var l = new Launcher();
            Check(Run(d,l,Plan()).Message.Contains("eksik gözlem") && l.Starts.Count == 0, "Unknown launched.");
            Check(!Reject(() => WindowsWindowDiscovery.Choose(a, Array.Empty<WindowsWindowTarget>(), false)).Contains("açık değil"), "Unknown classified absent.");
        });
        foreach (string hosted in new[] { "content", "class", "host", "core", "winrt" }) test("launch_hosted_blocked_"+hosted, () => {
            var p = Plan(); p.Target = hosted switch {
                "content" => a with { Aumid = "fixture.package!App", HostedContent = new("fixture.package!App", "CoreWindow", 81, 82, 83, bExe) },
                "class" => a with { ClassName = "ApplicationFrameWindow" },
                "core" => a with { ClassName = "Windows.UI.Core.CoreWindow" },
                "winrt" => a with { FrameworkId = "WinRT" },
                _ => a with { ExecutablePath = Path.Combine(root, "ApplicationFrameHost.exe") }
            };
            var l = new Launcher(); Check(Run(new(),l,p).Status == WindowsRunStatus.Failed && l.Starts.Count == (hosted == "content" ? 1 : 0), "Package launch must require a known AUMID.");
        });
        test("launch_poststart_ambiguity_rejected_even_unique_title", () => {
            var d = new Driver(); var l = new Launcher { OnStart = () => { d.Windows.Add(liveA); d.Windows.Add(liveA with { Handle = 900005, Title = "other" }); } };
            Check(Run(d,l,Plan()).Message.Contains("birden çok") && l.Starts.Count == 1 && d.Calls.Count == 0, "Postlaunch ambiguity chose a title.");
        });
        test("launch_poststart_incomplete_stops_without_retry", () => {
            var d = new Driver(); var l = new Launcher { OnStart = () => d.Complete = false };
            Check(Run(d,l,Plan()).Message.Contains("eksik gözlem") && l.Starts.Count == 1 && d.Calls.Count == 0, "Postlaunch unknown retried.");
        });
        test("launch_timeout_one_start_explicit_message", () => {
            var d = new Driver(); var l = new Launcher(); var watch = Stopwatch.StartNew(); var r = Run(d,l,Plan());
            Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("tekil penceresi 2 sn") && r.Message.Contains("ikinci başlatma yapılmadı")
                && l.Starts.Count == 1 && d.Calls.Count == 0 && watch.ElapsedMilliseconds >= 1900, "Timeout missing or retried.");
        });
        test("launch_window_arrives_after_original_step_deadline", () => {
            var d = new Driver(); var watch = new Stopwatch(); var p = Plan(); p.Steps[0] = p.Steps[0] with { TimeoutMs = 100 };
            var l = new Launcher { OnStart = () => watch.Start() };
            d.BeforeInventory = () => { if (watch.ElapsedMilliseconds >= 250 && d.Windows.Count == 0) d.Windows.Add(liveA); };
            Check(Run(d,l,p).Status == WindowsRunStatus.Verified && l.Starts.Count == 1, "Step deadline truncated launch budget.");
        });
        test("launch_cancel_wait_one_start_zero_action", () => {
            using var c = new CancellationTokenSource(); var l = new Launcher { OnStart = () => c.CancelAfter(100) }; var d = new Driver();
            Check(Run(d,l,Plan(),token:c.Token).Status == WindowsRunStatus.Cancelled && l.Starts.Count == 1 && d.Calls.Count == 0, "Cancellation ignored.");
        });
        test("launch_gate_closes_during_wait_zero_action", () => {
            int allowed = 1; var l = new Launcher { OnStart = () => Interlocked.Exchange(ref allowed, 0) }; var d = new Driver();
            Check(Run(d,l,Plan(), () => Volatile.Read(ref allowed) != 0).Status == WindowsRunStatus.Cancelled && d.Calls.Count == 0 && l.Starts.Count == 1, "Command gate ignored.");
        });
        test("launch_gate_closed_initially_zero_start", () => {
            var l = new Launcher(); var r = Run(new(),l,Plan(),() => false);
            Check(r.Status != WindowsRunStatus.Verified && l.Starts.Count == 0, "Closed command gate launched.");
        });
        test("launch_gate_closes_in_inventory_before_start_zero_launch", () => {
            int allowed = 1; var d = new Driver { BeforeInventory = () => allowed = 0 }; var l = new Launcher();
            Check(Run(d,l,Plan(),() => allowed != 0).Status == WindowsRunStatus.Cancelled && l.Starts.Count == 0, "Launch slipped between inventory and command gate timer.");
        });
        test("launch_before_focus_uses_launch_timeout_and_never_focuses_on_failure", () => {
            var p = Plan(); p.BringToFrontBeforeRun = true; p.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly; p.Steps[0] = p.Steps[0] with { TimeoutMs = 100 };
            var d = new Driver(); var l = new Launcher(); var watch = Stopwatch.StartNew(); var r = Run(d,l,p);
            Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("tekil penceresi 2 sn") && watch.ElapsedMilliseconds >= 1900 && l.Starts.Count == 1 && d.Calls.Count == 0, "Focus deadline cut launch wait short.");
        });
        test("launch_section_missing_B_once_A_B_A_routes", () => {
            var p = Plan(); p.Steps.Add(Section(b,"B")); p.Steps.Add(p.Steps[0] with { WindowBinding = "B" }); p.Steps.Add(Section(a,"A")); p.Steps.Add(p.Steps[0] with { WindowBinding = "A" });
            var d = new Driver(); d.Windows.Add(a); var l = new Launcher { OnStart = () => d.Windows.Add(liveB) };
            Check(Run(d,l,p).Status == WindowsRunStatus.Verified && l.Starts.Single().FileName == bExe
                && d.Calls.Select(c => c.Target.Handle).SequenceEqual(new[] { a.Handle, liveB.Handle, a.Handle }), "Section launch routing failed.");
        });
        test("launch_shared_one_attempt_for_entire_macro", () => {
            var p = Plan(); p.Steps.Add(Section(b,"B")); p.Steps.Add(p.Steps[0] with { WindowBinding = "B" });
            var d = new Driver(); var l = new Launcher { OnStart = () => d.Windows.Add(liveA) };
            var r = Run(d,l,p); Check(r.Status == WindowsRunStatus.Failed && r.Message.Contains("B.exe") && l.Starts.Count == 1 && d.Calls.Count == 1, "Each section received another launch attempt.");
        });
        test("launch_normal_new_window_excluded", () => {
            var p = Plan(); p.Steps.Add(Section(a with { Title = "new" },"new") with { WindowSection = false, Text = "new" });
            var d = new Driver(); d.Windows.Add(a); var l = new Launcher();
            Check(Run(d,l,p).Status == WindowsRunStatus.Failed && d.NewWindows == 1 && l.Starts.Count == 0, "New-window wait launched.");
        });
        test("launch_midsection_loss_no_rediscovery_or_restart", () => {
            var p = Plan(); p.Steps.Add(p.Steps[0]); var d = new Driver();
            var l = new Launcher { OnStart = () => d.Windows.Add(liveA) };
            d.AfterAction = () => d.Windows.Clear();
            // Count only resolution: ordinary steps retain their pinned target and never restart discovery.
            Run(d,l,p); Check(l.Starts.Count == 1 && d.Discoveries == 2, "Midsection reselected target.");
        });
        test("launch_squirrel_numeric_highest_and_same_exe", () => {
            string old = Path.Combine(root,"Squirrel/app-1.0.1/client.exe");
            FileAt("Squirrel/app-1.0.9/client.exe"); string latest = FileAt("Squirrel/app-1.0.10/client.exe"); FileAt("Squirrel/app-invalid/other.exe");
            Check(WindowsLaunchOptions.Executable(a with { ExecutablePath = old }) == latest, "Version order/name mismatch.");
            Check(WindowsWindowDiscovery.Matches((a with { ExecutablePath = old }).Rediscovery, a with { ExecutablePath = latest }), "Squirrel recipe changed.");
        });
        test("launch_existing_exe_has_priority_and_plain_path_no_guess", () => {
            string old = FileAt("Existing/app-1.0.1/client.exe"); FileAt("Existing/app-1.0.9/client.exe");
            Check(WindowsLaunchOptions.Executable(a with { ExecutablePath = old }) == old, "Replaced an existing registered exe.");
            string missing = Path.Combine(root,"missing/A.exe");
            Check(Reject(() => WindowsLaunchOptions.Executable(a with { ExecutablePath = missing })).Contains(missing), "Missing path omitted.");
        });
        test("launch_squirrel_highest_folder_missing_exe_no_older_fallback", () => {
            string old = Path.Combine(root,"NoFallback/app-1.0.1/client.exe"); FileAt("NoFallback/app-1.0.9/client.exe"); FileAt("NoFallback/app-1.0.10/other.exe");
            Check(Reject(() => WindowsLaunchOptions.Executable(a with { ExecutablePath = old })).Contains("client.exe bulunamadı"), "Guessed an older version.");
        });
        test("launch_squirrel_missing_exe_clear_error_zero_process", () => {
            var p = Plan(); p.Target = a with { ExecutablePath = Path.Combine(root,"Empty/app-1.0.1/missing.exe") };
            Directory.CreateDirectory(Path.Combine(root,"Empty/app-1.0.9")); var l = new Launcher();
            Check(Run(new(),l,p).Message.Contains("missing.exe bulunamadı:") && l.Starts.Count == 0, "Missing exe started/hidden error.");
        });
        test("launch_uri_and_nonexe_not_started", () => {
            foreach (string path in new[] { "https://example.invalid/", FileAt("plain/script.cmd"), "relative.exe" })
                Reject(() => WindowsLaunchOptions.Executable(a with { ExecutablePath = path }));
        });
        test("launch_trace_arguments_length_only_including_launcher_error", () => {
            string traces = Path.Combine(root,"trace"); MacroTrace.Configure(traces);
            try {
                var d = new Driver(); var l = new Launcher { OnStart = () => d.Windows.Add(liveA) }; Run(d,l,Plan());
                var bad = new Launcher { OnStart = () => throw new IOException(Plan().LaunchArguments) };
                var r = Run(new(),bad,Plan()); Check(!r.Message.Contains(Plan().LaunchArguments), "Launcher error leaked arguments.");
                MacroTrace.Flush(); string raw = string.Join("\n",Directory.GetFiles(traces,"*.jsonl").Select(File.ReadAllText));
                Check(!raw.Contains("secret-launch-7193") && !raw.Contains("--private"), "Arguments leaked into trace.");
                var rows = raw.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToArray();
                Check(rows.Count(n => n["stage"]?.GetValue<string>() == "launch.begin") == 2 && rows.Count(n => n["stage"]?.GetValue<string>() == "launch.end") == 2
                    && raw.Contains("argumentsLength") && raw.Contains("foregroundChanged") && raw.Contains("12345"), "Launch trace fields missing.");
                File.WriteAllText(Path.Combine(folder,"launch-trace.jsonl"),raw);
            } finally { MacroTrace.Shutdown(); }
        });
        test("launch_schema_v1_through_v5_default_off_no_rewrite", () => {
            for (int version = 1; version <= 5; version++) {
                var obj = JsonSerializer.SerializeToNode(Plan(false))!.AsObject();
                foreach (string key in new[] { "LaunchIfNotRunning", "LaunchArguments", "LaunchTimeoutMs" }) obj.Remove(key);
                string path = Path.Combine(root,"old-"+version+".json");
                File.WriteAllText(path,new JsonObject { ["Version"] = version, ["Macros"] = new JsonArray(obj) }.ToJsonString());
                string before = File.ReadAllText(path); var s = new WindowsMacroStore(path); var p = s.Definitions.Single();
                Check(s.Error == null && !p.LaunchIfNotRunning && p.LaunchArguments == "" && p.LaunchTimeoutMs == 15000 && before == File.ReadAllText(path), "Old profile not compatible.");
            }
        });
        test("launch_schema_store_copy_mappings_and_draft_restore", () => {
            var p = Plan(); p.LaunchTimeoutMs = 60000; string path = Path.Combine(root,"roundtrip.json"); new WindowsMacroStore(path).Save(p);
            var loaded = new WindowsMacroStore(path).Definitions.Single(); var common = AutomationMapping.FromWindows(loaded);
            var draft = new WindowsDraft(); draft.Load(loaded); draft.New(); draft.RestorePrevious();
            // PreserveDirty only snapshots dirty drafts; exercise the explicit edit/new/restore path.
            draft.Load(loaded); draft.SetName("changed"); draft.New(); draft.RestorePrevious();
            var generic = new AutomationDraft(); generic.Load(common);
            foreach (var copy in new[] { loaded, AutomationMapping.ToWindows(AutomationMapping.Copy(common)), draft.Definition(), AutomationMapping.ToWindows(generic.Definition()) })
                Check(copy.LaunchIfNotRunning && copy.LaunchArguments == p.LaunchArguments && copy.LaunchTimeoutMs == 60000, "Copy/draft/store lost launch fields.");
            draft.New(); Check(!draft.LaunchIfNotRunning && draft.LaunchArguments == "" && draft.LaunchTimeoutMs == 15000, "New draft retained launch config.");
        });
        test("launch_validation_timeout_arguments_and_nonwindows", () => {
            foreach (int timeout in new[] { 1999,60001 }) { var p = Plan(); p.LaunchTimeoutMs = timeout; Reject(() => WindowsMacroStore.Validate(p)); }
            foreach (string? arguments in new string?[] { null, "bad\0arg", new string('a',32768) }) { var p = Plan(); p.LaunchArguments = arguments!; Reject(() => WindowsMacroStore.Validate(p)); }
            foreach (int timeout in new[] { 2000,15000,60000 }) { var p = Plan(); p.LaunchTimeoutMs = timeout; WindowsMacroStore.Validate(p); }
            var common = AutomationMapping.FromWindows(Plan()); common.Target = new(AutomationTechnology.System); Reject(() => AutomationMacroStore.Validate(common));
        });
    }
}
