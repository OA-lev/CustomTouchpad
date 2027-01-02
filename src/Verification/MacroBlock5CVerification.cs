using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
namespace CustomTouchpad;

// Headless tests: no real window move/close, app launch, or audio device; fake windowing environment only.
// Only exception: DrawToBitmap worker renders hidden (up to 2 PNGs).
internal static class MacroBlock5CVerification
{
    private const int OwnPid = 4242;
    private sealed class FakeWs : IWorkspace, IWindowPlacement
    {
        internal readonly Dictionary<long, WorkWindow> Windows = new(); internal readonly Dictionary<long, int> MonitorOfWindow = new();
        internal readonly HashSet<long> Min = new(), Max = new(), Top = new(), Hidden = new();
        internal readonly Dictionary<long, Rectangle> Bounds = new(); internal readonly List<string> Calls = new();
        internal readonly List<(long AppearAtMs, WorkWindow Window)> Pending = new();
        internal List<WorkMonitor> Mons = new() { new("DISPLAY1", new Rectangle(0, 0, 1920, 1040), true), new("DISPLAY2", new Rectangle(1920, 0, 2560, 1400), false) };
        internal long VirtualMs; internal bool IgnoreStateChanges, CloseSendFails; internal int CloseDelayMs = -1; internal readonly Dictionary<long, long> CloseAt = new();
        internal Func<long, Rectangle, Rectangle>? Accept;
        public int OwnProcessId => OwnPid;
        public int ProcessOf(long h) => Windows.TryGetValue(h, out var w) ? w.ProcessId : 0;
        private bool Gone(long h) => CloseAt.TryGetValue(h, out long at) && VirtualMs >= at;
        public bool Exists(long h) => Windows.ContainsKey(h) && !Gone(h);
        public bool IsMinimized(long h) => Min.Contains(h); public bool IsMaximized(long h) => Max.Contains(h); public bool IsTopmost(long h) => Top.Contains(h);
        public void Minimize(long h) { Calls.Add("min " + h); if (!IgnoreStateChanges) { Min.Add(h); Max.Remove(h); } }
        public void Maximize(long h) { Calls.Add("max " + h); if (!IgnoreStateChanges) { Max.Add(h); Min.Remove(h); } }
        public void Restore(long h) { Calls.Add("restore " + h); if (!IgnoreStateChanges) { Min.Remove(h); Max.Remove(h); } }
        public void SetTopmost(long h, bool on) { Calls.Add("top " + h + " " + on); if (!IgnoreStateChanges) { if (on) Top.Add(h); else Top.Remove(h); } }
        public bool RequestClose(long h) { Calls.Add("close " + h); if (CloseSendFails) return false; if (CloseDelayMs >= 0) CloseAt[h] = VirtualMs + CloseDelayMs; return true; }
        public IReadOnlyList<WorkWindow> VisibleWindows() => Windows.Values.Where(w => Exists(w.Handle) && !Hidden.Contains(w.Handle)).Concat(Pending.Where(p => p.AppearAtMs <= VirtualMs).Select(p => p.Window)).ToArray();
        public IReadOnlyList<WorkMonitor> Monitors() => Mons;
        public WorkMonitor MonitorOf(long h) => Mons[MonitorOfWindow.GetValueOrDefault(h, 0)];
        public Task Delay(TimeSpan span, CancellationToken token) { token.ThrowIfCancellationRequested(); VirtualMs += (long)span.TotalMilliseconds; return Task.CompletedTask; }
        public Rectangle WorkArea(long h) => MonitorOf(h).Work;
        public Rectangle GetVisible(long h) => Bounds.GetValueOrDefault(h);
        public void SetVisible(long h, Rectangle r) { Calls.Add("set " + h); Bounds[h] = Accept?.Invoke(h, r) ?? r; }
        internal WorkWindow Add(long handle, string exe, string title, int pid = 100, int monitor = 0, Rectangle? bounds = null) {
            var w = new WorkWindow(handle, pid == 100 ? 100 + (int)handle : pid, exe, title); Windows[handle] = w; MonitorOfWindow[handle] = monitor; Bounds[handle] = bounds ?? new Rectangle(100, 100, 800, 600); return w;
        }
    }
    private sealed class Host : IMacroLocalHost, IMacroWorkspaceHost, IMacroPlacementHost
    {
        internal readonly FakeWs Fake = new(); internal readonly List<string> Opened = new(), OpenedArgs = new(), Notices = new();
        internal Action<string>? OnOpen; internal bool OpenFails;
        public IWorkspace Workspace => Fake; public IWindowPlacement Placement => Fake;
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("x");
        public void Notify(string title, string text) => Notices.Add(text);
        public void Open(string path, string args) { if (OpenFails) throw new InvalidOperationException("açılamadı"); Opened.Add(path); OpenedArgs.Add(args); OnOpen?.Invoke(path); }
        public string? ForegroundApp() => null;
    }
    private sealed class Driver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, Point p, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token) => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "test", true));
    }
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static AutomationStep Local(string id, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson());
    private static WindowsMacroStep WLocal(string id, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, WindowsVerification.Plan().Steps[0].Element, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Palette = true };
    private static WindowsDraft Draft() { var d = new WindowsDraft(); d.Load(WindowsVerification.Plan()); return d; }
    private static AutomationRunResult Run(Host host, params AutomationStep[] steps) {
        var p = AutomationMapping.FromWindows(WindowsVerification.Plan()); p.Steps = steps.ToList();
        return AutomationMacroRunner.ExecuteAsync(new Driver(), p, () => true, _ => { }, default, p.Target.Windows, host).GetAwaiter().GetResult();
    }
    private static MacroWindowContext Context(WindowsWindowTarget target, string? layout = null) => new(target, (r, t) => Task.FromResult(target), layout == null ? null : _ => layout);
    private static AutomationActionResult Exec(Host host, AutomationStep step, WindowsWindowTarget target, string? layout = null) {
        SystemCommandCall.TryParse(step.Text, out var call, out _);
        return MacroBlock4B.Execute(step, call, new MacroValues(() => ""), host, Context(target, layout), default).GetAwaiter().GetResult();
    }
    private static WindowsWindowTarget Target(long handle, int pid) => new(handle, pid, 1, @"C:\Uygulama\Hedef.exe", "Cls", "Hedef");
    private static void RegisterProviders() { try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { } try { SystemCommandRegistry.Register(new OsSystemProvider()); } catch (InvalidOperationException) { } }
    private const string Notepad = @"C:\Windows\notepad.exe", Calc = @"C:\Windows\calc.exe";

    internal static void RunCases(Action<string, Action> test) {
        string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-blok5-test", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try {
            test("block5c_window_state_five_states_readback_and_uncertain", () => {
                var h = new Host(); var f = h.Fake; f.Add(10, Notepad, "Not");
                AutomationActionResult S(string state) => Exec(h, Local("window.state", ("window", "ana"), ("state", state)), Target(10, f.Windows[10].ProcessId));
                var r = S("küçült"); Check(r.Status == AutomationStatus.Verified && r.Sent && f.Min.Contains(10), "minimize " + r.Message);
                r = S("büyüt"); Check(r.Status == AutomationStatus.Verified && f.Max.Contains(10) && !f.Min.Contains(10), "maximize");
                r = S("normal"); Check(r.Status == AutomationStatus.Verified && !f.Max.Contains(10) && !f.Min.Contains(10), "normal");
                r = S("üstte tut"); Check(r.Status == AutomationStatus.Verified && f.Top.Contains(10), "topmost on");
                r = S("üstte tutmayı bırak"); Check(r.Status == AutomationStatus.Verified && !f.Top.Contains(10), "topmost off");
                f.IgnoreStateChanges = true; long before = f.VirtualMs;
                r = S("küçült"); Check(r.Status == AutomationStatus.Uncertain && r.Sent && f.VirtualMs > before, "readback mismatch is Uncertain: " + r.Status);
                bool refused = false; try { S("bozuk"); } catch (InvalidDataException) { refused = true; } Check(refused, "bad state refused");
                f.Windows.Remove(10); Check(f.ProcessOf(10) == 0, "fake sanity");
            });
            test("block5c_window_state_missing_window_and_own_window_rejected", () => {
                var h = new Host(); var f = h.Fake; f.Add(11, @"C:\N\N.exe", "N", OwnPid); f.Add(12, Notepad, "Not");
                f.Calls.Clear();
                bool refused = false; try { Exec(h, Local("window.state", ("window", "ana"), ("state", "küçült")), Target(11, OwnPid)); } catch (InvalidDataException ex) { refused = ex.Message.Contains("own window"); }
                Check(refused && f.Calls.Count == 0, "own window state rejected without touching it");
                refused = false; try { Exec(h, Local("window.close", ("window", "ana")), Target(11, OwnPid)); } catch (InvalidDataException ex) { refused = ex.Message.Contains("own window"); }
                Check(refused && f.Calls.Count == 0, "own window close rejected");
                f.Windows.Remove(12); refused = false; try { Exec(h, Local("window.state", ("window", "ana"), ("state", "büyüt")), Target(12, 112)); } catch (WindowsOperationException) { refused = true; }
                Check(refused, "missing window is an error, nothing sent");
            });
            test("block5c_window_close_closed_uncertain_and_never_killed", () => {
                var h = new Host(); var f = h.Fake; f.Add(20, Notepad, "Not"); f.Add(21, Calc, "Hesap"); f.Add(22, @"C:\Windows\mspaint.exe", "Boya");
                var t20 = Target(20, f.Windows[20].ProcessId); f.CloseDelayMs = 400;
                var r = Exec(h, Local("window.close", ("window", "ana")), t20); Check(r.Status == AutomationStatus.Verified && r.Sent && !f.Exists(20) && f.Calls.Contains("close 20"), "closed: " + r.Message);
                // Save prompt: window stays open; waits 3 s, returns Uncertain, never force-kills.
                f.CloseDelayMs = -1; long before = f.VirtualMs; var t21 = Target(21, f.Windows[21].ProcessId);
                r = Exec(h, Local("window.close", ("window", "ana")), t21);
                Check(r.Status == AutomationStatus.Uncertain && r.Message == "Window did not close (a save prompt may be open)" && r.Sent && f.Exists(21), "uncertain: " + r.Message);
                Check(f.VirtualMs - before is >= 3000 and <= 3200, "waited about 3 s: " + (f.VirtualMs - before));
                Check(f.Calls.Count(c => c.StartsWith("close")) == 2 && f.Calls.All(c => c.StartsWith("close") || c.StartsWith("restore") == false), "only close requests were made");
                f.CloseSendFails = true; bool failed = false; try { Exec(h, Local("window.close", ("window", "ana")), Target(22, f.Windows[22].ProcessId)); } catch (WindowsOperationException) { failed = true; }
                Check(failed && f.Exists(22), "request not sent is an error");
                var gone = Exec(h, Local("window.close", ("window", "ana")), Target(99, 5)); Check(gone.Status == AutomationStatus.Verified && !gone.Sent, "already closed");
            });
            test("block5c_window_close_uncertain_does_not_stop_the_run", () => {
                var h = new Host(); var f = h.Fake; f.Add(123, @"C:\Applications\Example.exe", "Örnek uygulama", 456); f.CloseDelayMs = -1;
                var r = Run(h, Local("window.close", ("window", "ana")), Local("notify.show", ("başlık", "x"), ("metin", "devam")));
                Check(r.Status == AutomationStatus.Dispatched && r.Steps[0].Status == AutomationStatus.Uncertain && h.Notices.SequenceEqual(new[] { "devam" }), "run continued after Uncertain close: " + r.Status + " " + r.Message);
                var state = Run(h, Local("window.state", ("window", "ana"), ("state", "üstte tut")), Local("notify.show", ("başlık", "x"), ("metin", "ikinci")));
                Check(state.Status == AutomationStatus.Verified && f.Top.Contains(123) && h.Notices.Contains("ikinci"), "window.state through the runner: " + state.Message);
            });
            test("block5c_layout_capture_fractions_title_only_when_ambiguous_and_refusals", () => {
                var h = new Host(); var f = h.Fake;
                var a = f.Add(30, Notepad, "Not A", bounds: new Rectangle(480, 260, 960, 520));
                f.Add(31, Notepad, "Not B"); var c = f.Add(32, Calc, "Hesap", monitor: 1, bounds: new Rectangle(1920 + 640, 350, 1280, 700));
                var entries = MacroBlock5C.CaptureAll(f, f, new[] { a, c });
                Check(entries[0] == new LayoutEntry(Notepad, "Not A", "DISPLAY1", 0.25, 0.25, 0.5, 0.5, "normal"), "first entry (two notepads: title kept): " + MacroBlock5C.EntriesJson(entries));
                Check(entries[1] == new LayoutEntry(Calc, "", "DISPLAY2", 0.25, 0.25, 0.5, 0.5, "normal"), "second entry (second monitor, no title)");
                f.Max.Add(32); Check(MacroBlock5C.CaptureAll(f, f, new[] { c })[0] is { state: "büyük", x: 0, y: 0, w: 1, h: 1 }, "maximized");
                f.Max.Remove(32); f.Min.Add(32);
                bool refused = false; try { MacroBlock5C.CaptureAll(f, f, new[] { c }); } catch (InvalidDataException ex) { refused = ex.Message.Contains("Minimized"); } Check(refused, "minimized refused");
                var own = f.Add(33, @"C:\N\N.exe", "N", OwnPid); refused = false; try { MacroBlock5C.CaptureAll(f, f, new[] { own }); } catch (InvalidDataException ex) { refused = ex.Message.Contains("own window"); } Check(refused, "own window refused");
                refused = false; try { MacroBlock5C.CaptureAll(f, f, Array.Empty<WorkWindow>()); } catch (InvalidDataException) { refused = true; } Check(refused, "empty selection refused");
                Check(MacroBlock5C.EntriesError(MacroBlock5C.EntriesJson(entries)) == null && MacroBlock5C.EntriesError("[]") != null && MacroBlock5C.EntriesError("bozuk") != null, "validation");
            });
            test("block5c_layout_apply_single_candidate_ambiguous_skip_missing_skip_primary_monitor", () => {
                var h = new Host(); var f = h.Fake; f.Add(40, Notepad, "Not"); f.Add(41, Calc, "Hesap 1"); f.Add(42, Calc, "Hesap 2"); f.Add(43, @"C:\Windows\mspaint.exe", "Boya", monitor: 1);
                var entries = new[] {
                    new LayoutEntry(Notepad, "", "DISPLAY2", 0.1, 0.2, 0.5, 0.5, "normal"),           // Single candidate, second monitor
                    new LayoutEntry(Calc, "", "DISPLAY1", 0, 0, 0.5, 1, "normal"),                    // Two candidates: leave untouched
                    new LayoutEntry(@"C:\Windows\winver.exe", "", "DISPLAY1", 0, 0, 0.5, 1, "normal"), // Missing, do not launch
                    new LayoutEntry(@"C:\Windows\mspaint.exe", "", "DISPLAY9", 0.5, 0, 0.5, 1, "normal") }; // No matching monitor: fall back to primary
                var r = MacroBlock5C.Apply(f, f, h, entries, false, default).GetAwaiter().GetResult();
                Check(r.Message.StartsWith("2 window(s) placed, 2 skipped, 0 launched") && r.Message.Contains("1 ambiguous, skipped") && r.Message.Contains("primary monitor"), r.Message);
                Check(r.Status == AutomationStatus.Verified && r.Sent, "status " + r.Status);
                Check(f.Bounds[40] == new Rectangle(1920 + 256, 280, 1280, 700), "second monitor rect " + f.Bounds[40]);
                Check(f.Bounds[43] == new Rectangle(960, 0, 960, 1040), "primary fallback rect " + f.Bounds[43]);
                Check(f.Bounds[41] == new Rectangle(100, 100, 800, 600) && f.Bounds[42] == new Rectangle(100, 100, 800, 600) && h.Opened.Count == 0, "ambiguous windows untouched, nothing launched");
                // Window title disambiguates.
                var narrowed = MacroBlock5C.Apply(f, f, h, new[] { new LayoutEntry(Calc, "Hesap 2", "DISPLAY1", 0, 0, 0.5, 1, "normal") }, false, default).GetAwaiter().GetResult();
                Check(narrowed.Message.StartsWith("1 window(s) placed") && f.Bounds[42] == new Rectangle(0, 0, 960, 1040) && f.Bounds[41] == new Rectangle(100, 100, 800, 600), "title narrows to one: " + narrowed.Message);
                // N's own window is never a candidate; minimized restores; maximized stays maximized.
                var own = f.Add(44, Notepad, "N içi", OwnPid); f.Add(45, @"C:\Windows\winver.exe", "Sürüm"); f.Min.Add(45);
                var big = MacroBlock5C.Apply(f, f, h, new[] { new LayoutEntry(@"C:\Windows\winver.exe", "", "DISPLAY1", 0, 0, 1, 1, "büyük") }, false, default).GetAwaiter().GetResult();
                Check(big.Status == AutomationStatus.Verified && f.Max.Contains(45) && !f.Min.Contains(45) && f.Calls.IndexOf("restore 45") < f.Calls.IndexOf("max 45"), "maximized entry: " + big.Message);
                f.IgnoreStateChanges = false; Check(f.Bounds.ContainsKey(own.Handle) && f.Bounds[44] == new Rectangle(100, 100, 800, 600), "own window never moved");
                f.Accept = (_, r2) => new Rectangle(r2.X + 40, r2.Y, r2.Width, r2.Height);
                var refused = MacroBlock5C.Apply(f, f, h, new[] { new LayoutEntry(Notepad, "Not", "DISPLAY1", 0, 0, 0.5, 1, "normal") }, false, default).GetAwaiter().GetResult();
                Check(refused.Status == AutomationStatus.Uncertain && refused.Message.Contains("did not accept"), "app rejects placement is Uncertain: " + refused.Message);
            });
            test("block5c_layout_apply_launch_missing_waits_for_exactly_one_new_window", () => {
                var h = new Host(); var f = h.Fake;
                var entry = new LayoutEntry(Calc, "", "DISPLAY1", 0, 0, 0.5, 1, "normal");
                h.OnOpen = _ => f.Pending.Add((f.VirtualMs + 5000, new WorkWindow(50, 150, Calc, "Hesap")));
                var r = MacroBlock5C.Apply(f, f, h, new[] { entry }, true, default).GetAwaiter().GetResult();
                Check(h.Opened.SequenceEqual(new[] { Calc }) && r.Message.StartsWith("1 window(s) placed, 0 skipped, 1 launched") && f.VirtualMs is >= 5000 and < 15000, "launched after 5 s: " + r.Message + " t=" + f.VirtualMs);
                Check(f.Bounds[50] == new Rectangle(0, 0, 960, 1040), "launched window placed: " + f.Bounds.GetValueOrDefault(50));
                // Skips if window does not appear within 15 s.
                var late = new Host(); var lf = late.Fake; late.OnOpen = _ => lf.Pending.Add((lf.VirtualMs + 20000, new WorkWindow(51, 151, Calc, "Hesap")));
                r = MacroBlock5C.Apply(lf, lf, late, new[] { entry }, true, default).GetAwaiter().GetResult();
                Check(r.Message.StartsWith("0 window(s) placed, 1 skipped, 0 launched") && lf.VirtualMs >= 15000 && r.Status == AutomationStatus.Uncertain, "late window skipped: " + r.Message + " t=" + lf.VirtualMs);
                // Two new windows = ambiguous: touch neither.
                var two = new Host(); var tf = two.Fake; two.OnOpen = _ => { tf.Pending.Add((tf.VirtualMs + 500, new WorkWindow(52, 152, Calc, "A"))); tf.Pending.Add((tf.VirtualMs + 500, new WorkWindow(53, 153, Calc, "B"))); };
                r = MacroBlock5C.Apply(tf, tf, two, new[] { entry }, true, default).GetAwaiter().GetResult();
                Check(r.Message.Contains("1 ambiguous") && !tf.Bounds.ContainsKey(52) && !tf.Bounds.ContainsKey(53), "two new windows skipped: " + r.Message);
                // launchMissing=false does not launch; launch error skips.
                var off = new Host(); MacroBlock5C.Apply(off.Fake, off.Fake, off, new[] { entry }, false, default).GetAwaiter().GetResult(); Check(off.Opened.Count == 0, "no launch without launchMissing");
                var broken = new Host { OpenFails = true }; r = MacroBlock5C.Apply(broken.Fake, broken.Fake, broken, new[] { entry }, true, default).GetAwaiter().GetResult(); Check(r.Message.StartsWith("0 window(s) placed, 1 skipped"), "launch error skips: " + r.Message);
                // Same window is never assigned to two rows: launches a new window for the second row.
                var dup = new Host(); var df = dup.Fake; df.Add(60, Calc, "Hesap"); dup.OnOpen = _ => df.Pending.Add((df.VirtualMs + 200, new WorkWindow(61, 161, Calc, "Hesap 2")));
                r = MacroBlock5C.Apply(df, df, dup, new[] { entry, entry with { x = 0.5 } }, true, default).GetAwaiter().GetResult();
                Check(r.Message.StartsWith("2 window(s) placed, 0 skipped, 1 launched") && dup.Opened.Count == 1, "second entry gets its own window: " + r.Message);
            });
            test("block5c_layout_uwp_aumid_launch_missing_bug_r3_4", () => {
                const string FrameHost = @"C:\Windows\System32\ApplicationFrameHost.exe";
                const string SettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
                const string CalcAumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
                var h = new Host(); var f = h.Fake;
                var settingsWin = new WorkWindow(200, 300, FrameHost, "Ayarlar", SettingsAumid);
                var calcWin = new WorkWindow(201, 300, FrameHost, "Hesap Makinesi", CalcAumid);
                f.Windows[200] = settingsWin; f.MonitorOfWindow[200] = 0; f.Bounds[200] = new Rectangle(0, 0, 960, 1040);
                f.Windows[201] = calcWin; f.MonitorOfWindow[201] = 0; f.Bounds[201] = new Rectangle(960, 0, 960, 1040);
                var captured = MacroBlock5C.CaptureAll(f, f, new[] { settingsWin, calcWin });
                Check(captured[0].aumid == SettingsAumid && captured[0].title == "", "Settings captured with AUMID and no ambiguous title");
                Check(captured[1].aumid == CalcAumid && captured[1].title == "", "Calc captured with AUMID and no ambiguous title");
                Check(MacroBlock5C.EntriesError(MacroBlock5C.EntriesJson(captured)) == null, "UWP layout entries valid");
                // Close Calculator while Settings (same ApplicationFrameHost.exe) stays open
                f.Windows.Remove(201);
                h.OnOpen = _ => {
                    var launched = new WorkWindow(202, 300, FrameHost, "Hesap Makinesi", CalcAumid);
                    f.Windows[202] = launched; f.MonitorOfWindow[202] = 0; f.Bounds[202] = new Rectangle(100, 100, 800, 600);
                };
                var r = MacroBlock5C.Apply(f, f, h, captured, launchMissing: true, default).GetAwaiter().GetResult();
                Check(r.Status == AutomationStatus.Verified && r.Message.StartsWith("2 window(s) placed, 0 skipped, 1 launched"), "UWP Calc should launch and place: " + r.Message);
                Check(h.Opened.Count == 1 && h.Opened[0].EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) && h.OpenedArgs[0] == "shell:AppsFolder\\" + CalcAumid,
                    $"Expected explorer.exe shell:AppsFolder\\{CalcAumid}, got: {h.Opened.FirstOrDefault()} {h.OpenedArgs.FirstOrDefault()}");
            });
            test("block5c_layout_uwp_legacy_title_resolves_aumid_bug_r3_4", () => {
                const string FrameHost = @"C:\Windows\System32\ApplicationFrameHost.exe";
                const string SettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
                const string CalcAumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
                var prevResolver = MacroBlock5C.ResolveUwpAumidByTitle;
                try {
                    MacroBlock5C.ResolveUwpAumidByTitle = title => title.Contains("Hesap", StringComparison.CurrentCultureIgnoreCase) ? CalcAumid : null;
                    var h = new Host(); var f = h.Fake;
                    var settingsWin = new WorkWindow(300, 400, FrameHost, "Ayarlar", SettingsAumid);
                    f.Windows[300] = settingsWin; f.MonitorOfWindow[300] = 0; f.Bounds[300] = new Rectangle(0, 0, 960, 1040);
                    var legacyEntries = new[] {
                        new LayoutEntry(FrameHost, "Ayarlar", "DISPLAY1", 0, 0, 0.5, 1, "normal"),
                        new LayoutEntry(FrameHost, "Hesap Makinesi", "DISPLAY1", 0.5, 0, 0.5, 1, "normal")
                    };
                    h.OnOpen = _ => {
                        var launched = new WorkWindow(301, 400, FrameHost, "Hesap Makinesi", CalcAumid);
                        f.Windows[301] = launched; f.MonitorOfWindow[301] = 0; f.Bounds[301] = new Rectangle(100, 100, 800, 600);
                    };
                    var r = MacroBlock5C.Apply(f, f, h, legacyEntries, launchMissing: true, default).GetAwaiter().GetResult();
                    Check(r.Status == AutomationStatus.Verified && r.Message.StartsWith("2 window(s) placed, 0 skipped, 1 launched"),
                        "Legacy UWP title entry should resolve AUMID and launch: " + r.Message);
                    Check(h.Opened.Count == 1 && h.Opened[0].EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) && h.OpenedArgs[0] == "shell:AppsFolder\\" + CalcAumid,
                        $"Expected explorer.exe shell:AppsFolder\\{CalcAumid}, got: {h.Opened.FirstOrDefault()} {h.OpenedArgs.FirstOrDefault()}");
                } finally {
                    MacroBlock5C.ResolveUwpAumidByTitle = prevResolver;
                }
            });
            test("block5c_layout_save_and_apply_through_runner_and_old_json_unchanged", () => {
                var h = new Host(); var f = h.Fake; f.Add(123, @"C:\Applications\Example.exe", "Örnek uygulama", 456); f.Add(70, Notepad, "Not");
                string entries = MacroBlock5C.EntriesJson(new[] { new LayoutEntry(Notepad, "", "DISPLAY1", 0, 0, 0.5, 0.5, "normal") });
                var r = Run(h, Local("layout.save", ("name", "Çalışma"), ("entries", entries)), Local("layout.apply", ("name", "çalışma"), ("launchMissing", "hayır")));
                Check(r.Status == AutomationStatus.Verified && f.Bounds[70] == new Rectangle(0, 0, 960, 520), "runner layout: " + r.Status + " " + r.Message + " " + f.Bounds[70]);
                var none = Run(h, Local("layout.apply", ("name", "yok"), ("launchMissing", "hayır")));
                Check(none.Status == AutomationStatus.Failed && none.Message.Contains("No layout named"), "unknown layout: " + none.Message);
                var skipped = Run(h, Local("layout.save", ("name", "Çalışma"), ("entries", entries)) with { Skip = true }, Local("layout.apply", ("name", "Çalışma")));
                Check(skipped.Status == AutomationStatus.Failed, "skipped save step gives no layout");
                // Legacy JSON: no new fields added; layout.save data stays in step text, no model field.
                var plan = WindowsVerification.Plan(); string json = JsonSerializer.Serialize(plan);
                Check(!json.Contains("layout") && !json.Contains("Layout"), "old macro json grew");
                var step = WLocal("layout.save", ("name", "Çalışma"), ("entries", entries)); var back = JsonSerializer.Deserialize<WindowsMacroStep>(JsonSerializer.Serialize(step))!;
                Check(JsonSerializer.Serialize(back) == JsonSerializer.Serialize(step) && back.Text == step.Text, "layout.save step round trip");
                var def = Draft().Definition(); Check(JsonSerializer.Serialize(JsonSerializer.Deserialize<WindowsMacroDefinition>(JsonSerializer.Serialize(def))) == JsonSerializer.Serialize(def), "definition round trip");
            });
            test("block5c_validation_and_registry", () => {
                RegisterProviders();
                bool Valid(string id, params (string, string)[] args) { SystemCommandCall.TryParse(Local(id, args).Text, out var call, out _); return SystemCommandRegistry.Validate(call) == null; }
                string ok = MacroBlock5C.EntriesJson(new[] { new LayoutEntry(Notepad, "", "DISPLAY1", 0, 0, 0.5, 1, "normal") });
                Check(Valid("window.state", ("window", "ana"), ("state", "küçült")) && !Valid("window.state", ("window", "ana"), ("state", "uç")) && !Valid("window.state", ("state", "küçült")), "window.state");
                Check(Valid("window.close", ("window", "ana")) && !Valid("window.close"), "window.close");
                Check(Valid("layout.save", ("name", "A"), ("entries", ok)) && !Valid("layout.save", ("name", "A"), ("entries", "[]")) && !Valid("layout.save", ("name", " "), ("entries", ok)) && !Valid("layout.save", ("name", "A"), ("entries", "{")), "layout.save");
                Check(!Valid("layout.save", ("name", "A"), ("entries", MacroBlock5C.EntriesJson(Enumerable.Range(0, 17).Select(_ => new LayoutEntry(Notepad, "", "D", 0, 0, 1, 1, "normal"))))), "17 entries refused");
                Check(!Valid("layout.save", ("name", "A"), ("entries", MacroBlock5C.EntriesJson(new[] { new LayoutEntry("notepad.exe", "", "D", 0, 0, 1, 1, "normal") }))), "relative exe refused");
                Check(Valid("layout.apply", ("name", "A"), ("launchMissing", "evet")) && Valid("layout.apply", ("name", "A")) && !Valid("layout.apply", ("name", "A"), ("launchMissing", "belki")) && !Valid("layout.apply"), "layout.apply");
                Check(MacroBlock4B.NeedsWindow("window.close") && MacroBlock4B.NeedsWindow("layout.apply") && MacroBlock4B.NeedsWindow("window.state"), "runner routes C commands with window context");
                Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, WLocal("window.close", ("window", "ana")).Text) != null && StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, WLocal("window.state", ("window", "ana"), ("state", "küçült")).Text) == null, "close not repeatable, state is");
            });
            test("block5c_palette_entries_classes_and_card_texts", () => {
                RegisterProviders();
                (string Cat, string Title)[] want = {
                    ("Variables", "Set variable"), ("Variables", "Adjust counter"), ("Variables", "Calculate"), ("Prompts & Alerts", "Show notification"), ("Prompts & Alerts", "Show on-screen alert"),
                    ("Timing", "Stopwatch"), ("Flow", "Run another macro"),
                    ("Audio & Media", "Mute / unmute microphone"), ("Audio & Media", "Select audio output"), ("Prompts & Alerts", "Speak text"), ("Audio & Media", "Save audio state"), ("Audio & Media", "Restore audio state"),
                    ("Windows", "Change window state"), ("Windows", "Close window"), ("Windows", "Save window layout"), ("Windows", "Apply window layout"), ("Windows", "Bring window to front"), ("Windows", "Arrange windows") };
                foreach (var (cat, title) in want) Check(MacroBlockCatalog.All.Count(s => s.Category == cat && s.Title == title) == 1, "palette entry: " + cat + "/" + title);
                Check(MacroBlockCatalog.All.Select(s => s.Command.Length > 0 ? s.Command : s.Kind.ToString()).GroupBy(x => x).All(g => g.Count() == 1 || g.Key is "SendShortcut"), "duplicate palette control names");
                var d = Draft(); WindowsMacroStep Make(string cmd) => MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == cmd));
                foreach (string cmd in new[] { "var.set", "var.add", "math.eval", "stopwatch", "macro.run", "audio.micMute", "speech.say", "state.save", "state.restore", "overlay.show", "window.state", "window.close", "layout.save", "layout.apply", "audio.setOutputDevice" }) Check(Make(cmd).Kind == WindowsStepKind.SystemCommand && MacroBlockCatalog.HasParameters(Make(cmd)), "creates with parameters: " + cmd);
                var set = Make("var.set"); Check(MacroBlockCatalog.Text(set) == "Set değer1" && MacroBlockCatalog.ParameterText(set) == "empty", MacroBlockCatalog.Text(set));
                var add = Make("var.add"); Check(MacroBlockCatalog.Text(add) == "Add to sayaç1" && MacroBlockCatalog.ParameterText(add) == "1", MacroBlockCatalog.Text(add));
                var withSet = Draft(); withSet.InsertPalette(set with { Text = new SystemCommandCall("var.set", new() { ["name"] = "sayaç", ["value"] = "0" }).ToJson() }, withSet.Steps.Count);
                var add2 = MacroBlockCatalog.Create(withSet, MacroBlockCatalog.All.Single(s => s.Command == "var.add")); Check(SystemCommandCall.TryParse(add2.Text, out var addCall, out _) && addCall.Args["name"] == "sayaç", "var.add picks the defined name");
                MacroBlockCatalog.MacroNameLookup = id => id == "m1" ? "Toplantı bitti" : null;
                try {
                    Check(MacroBlockCatalog.ParameterText(WLocal("macro.run", ("macroId", "m1"))) == "Toplantı bitti" && MacroBlockCatalog.ParameterText(WLocal("macro.run", ("macroId", "silinmiş"))) == "macro not found" && MacroBlockCatalog.ParameterText(WLocal("macro.run", ("macroId", ""))) == "select macro", "macro.run card shows the library name");
                } finally { MacroBlockCatalog.MacroNameLookup = _ => null; }
                Check(MacroBlockCatalog.ParameterText(WLocal("window.state", ("window", "ana"), ("state", "küçült"))) == "main window · minimize" && MacroBlockCatalog.ParameterText(WLocal("window.state", ("window", "ab"), ("windowName", "Word"), ("state", "büyüt"))) == "Word · maximize" && MacroBlockCatalog.ParameterText(WLocal("window.close", ("window", "ana"))) == "main window", "window cards");
                string entries = MacroBlock5C.EntriesJson(new[] { new LayoutEntry(Notepad, "", "D", 0, 0, 1, 1, "normal"), new LayoutEntry(Calc, "", "D", 0, 0, 1, 1, "normal") });
                Check(MacroBlockCatalog.ParameterText(WLocal("layout.save", ("name", "Ders"), ("entries", entries))) == "Ders · 2 windows" && !MacroBlockCatalog.ParameterText(WLocal("layout.save", ("name", "Ders"), ("entries", entries))).Contains("exe"), "layout.save card hides json");
                Check(MacroBlockCatalog.ParameterText(WLocal("layout.apply", ("name", "Ders"), ("launchMissing", "evet"))) == "Ders · launch missing" && MacroBlockCatalog.ParameterText(WLocal("speech.say", ("text", "Pil yüzde 15"), ("rate", "0"))) == "Pil yüzde 15" && MacroBlockCatalog.ParameterText(WLocal("overlay.show", ("text", "Mikrofon kapalı"), ("seconds", "3"))) == "Mikrofon kapalı · 3 s", "other cards");
                var cond = new WindowsMacroStep(WindowsStepKind.IfBegin, set.Element, JsonSerializer.Serialize(new MacroCondition("less", "pil", "20")));
                Check(MacroBlockCatalog.ConditionText(cond) == "[pil] < 20" && MacroBlockCatalog.ConditionText(cond with { Text = JsonSerializer.Serialize(new MacroCondition("greater", "x", "5")) }) == "[x] > 5" && MacroBlockCatalog.ConditionText(cond with { Text = JsonSerializer.Serialize(new MacroCondition("elementEnabled")) }) == "element is enabled", "condition texts");
                string Ab(string s) => MacroBlockCatalog.Ablative(s);
                Check(Ab("20") == "20'den" && Ab("10") == "10'dan" && Ab("30") == "30'dan" && Ab("40") == "40'tan" && Ab("50") == "50'den" && Ab("70") == "70'ten" && Ab("100") == "100'den" && Ab("3") == "3'ten" && Ab("6") == "6'dan" && Ab("15") == "15'ten" && Ab("{{x}}") == "{{x}} değerinden" && Ab("2,5") == "2,5 değerinden", "ablative suffixes");
            });
            test("block5c_value_menu_has_sistem_subheading_and_script_menu_omits_system", () => {
                var names = MacroValues.Builtins.Concat(new[] { "metin1", "sayaç" }).ToList();
                using var input = new MacroValueInput("", names); using var menu = input.BuildValueMenu();
                var items = menu.Items.Cast<ToolStripItem>().ToList(); int heading = items.FindIndex(i => i.Name == "valueMenuSystem");
                Check(heading > 0 && items[heading] is ToolStripLabel && items[heading].Text == "System", "System subheading");
                Check(items.Skip(heading + 1).Select(i => i.Text).SequenceEqual(new[] { "pil", "şarjda", "ağ", "öndeki" }), "system values follow the heading: " + string.Join(",", items.Skip(heading + 1).Select(i => i.Text)));
                Check(items.Take(heading).Where(i => i is not ToolStripSeparator).All(i => !MacroBlock5.SystemValues.Contains(i.Text)) && items.Any(i => i.Text == "tarih") && items.Any(i => i.Text == "metin1"), "other values stay above the heading");
                using var plain = new MacroValueInput("", new[] { "metin1" }); using var plainMenu = plain.BuildValueMenu(); Check(plainMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "valueMenuSystem"), "no heading without system values");
            });
            test("block5c_condition_editor_new_kinds_and_macro_list_excludes_self", () => {
                var d = Draft(); int n = d.Steps.Count;
                var begin = new WindowsMacroStep(WindowsStepKind.IfBegin, d.Steps[0].Element, JsonSerializer.Serialize(new MacroCondition("less", "pil", "20"))) { Palette = true };
                using (var form = new BlockParameterForm(begin, draft: d, insertion: n)) {
                    var kinds = (ComboBox)Find(form, "blockParam_conditionKind");
                    Check(kinds.Items.Cast<string>().SequenceEqual(BlockParameterForm.ConditionTitles) && kinds.Items.Contains("greater than") && kinds.Items.Contains("less than") && kinds.Items.Contains("element enabled") && kinds.SelectedIndex == Array.IndexOf(BlockParameterForm.ConditionKinds, "less"), "kinds listed, existing 'less' selected");
                    var names = (ComboBox)Find(form, "blockParam_conditionValue"); Check(names.Items.Contains("pil") && names.Enabled, "system value selectable");
                    kinds.SelectedIndex = Array.IndexOf(BlockParameterForm.ConditionKinds, "elementEnabled"); Check(!names.Enabled, "value disabled for elementEnabled");
                    kinds.SelectedIndex = Array.IndexOf(BlockParameterForm.ConditionKinds, "greater"); names.SelectedItem = "pil"; Find(form, "blockParam_conditionArg").Text = "80";
                    Press(form, "OK"); Check(form.DialogResult == DialogResult.OK && MacroCondition.Parse(form.Result.Text) is { kind: "greater", value: "pil", arg: "80" }, "greater saved: " + form.Result.Text);
                }
                foreach (var kind in new[] { "empty", "notEmpty", "contains", "equals", "elementVisible", "foregroundApp", "fileExists" }) Check(Array.IndexOf(BlockParameterForm.ConditionKinds, kind) is >= 0 and < 7, "old kinds keep their positions: " + kind);
                var macros = MacroBlockForm.MacroOptions(new[] { ("a", "Birinci"), ("self", "Bu makro"), ("c", "Üçüncü"), ("e", "") }, "self");
                Check(macros.Select(m => m.Value).SequenceEqual(new[] { "a", "c" }), "macro list excludes itself and unnamed");
                var run = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "macro.run"));
                using (var form = new BlockParameterForm(run with { Text = new SystemCommandCall("macro.run", new() { ["macroId"] = "c" }).ToJson() }, draft: d, insertion: n, environment: new BlockFormEnvironment(macros))) {
                    var pick = (MacroSectionInput)Find(form, "blockParam_macroId"); Check(pick.Text == "c" && pick.Label == "Üçüncü", "macro picker shows saved macro");
                    var combo = pick.Controls.OfType<ComboBox>().Single(); Check(combo.Items.Cast<string>().SequenceEqual(new[] { "Birinci", "Üçüncü" }), "dropdown lists library macros without itself");
                    Press(form, "OK"); Check(form.DialogResult == DialogResult.OK && SystemCommandCall.TryParse(form.Result.Text, out var saved, out _) && saved.Args["macroId"] == "c", "macro saved");
                }
                using (var empty = new BlockParameterForm(run, draft: d, insertion: n, environment: new BlockFormEnvironment(Array.Empty<(string, string)>()))) { Press(empty, "OK"); Check(empty.DialogResult != DialogResult.OK && Find(empty, "blockParam_macroId") is MacroSectionInput, "no macro chosen is refused"); }
            });
            test("block5c_parameter_forms_window_device_and_layout_capture", () => {
                RegisterProviders(); var d = Draft(); int n = d.Steps.Count;
                var h = new Host(); var f = h.Fake; f.Add(80, Notepad, "Not", bounds: new Rectangle(480, 260, 960, 520)); f.Add(81, Calc, "Hesap"); f.Add(82, @"C:\N\N.exe", "N", OwnPid);
                f.Add(83, @"C:\Applications\Example.exe", "Örnek uygulama", 456);
                var env = new BlockFormEnvironment(Array.Empty<(string, string)>(), f, f, () => new[] { "Hoparlörler (Realtek)", "Kulaklık (USB)" });
                var state = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "window.state"));
                using (var form = new BlockParameterForm(state, draft: d, insertion: n, environment: env)) {
                    ((ComboBox)Find(form, "blockParam_state")).SelectedItem = "üstte tut"; Press(form, "OK");
                    Check(SystemCommandCall.TryParse(form.Result.Text, out var call, out _) && call.Args["window"] == "ana" && call.Args["state"] == "üstte tut" && call.Args["windowName"].StartsWith("Main window"), "window.state form: " + form.Result.Text);
                }
                var device = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "audio.setOutputDevice"));
                using (var form = new BlockParameterForm(device with { Text = new SystemCommandCall("audio.setOutputDevice", new() { ["deviceName"] = "Eski Aygıt" }).ToJson() }, draft: d, insertion: n, environment: env)) {
                    var pick = (MacroDeviceInput)Find(form, "blockParam_deviceName"); Check(pick.Items.SequenceEqual(new[] { "Hoparlörler (Realtek)", "Kulaklık (USB)", "Eski Aygıt" }) && pick.Text == "Eski Aygıt", "device list = current devices + saved name");
                    pick.Text = "Kulaklık (USB)"; Press(form, "OK"); Check(SystemCommandCall.TryParse(form.Result.Text, out var call, out _) && call.Args["deviceName"] == "Kulaklık (USB)", "device saved");
                }
                var save = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "layout.save"));
                using (var form = new BlockParameterForm(save, draft: d, insertion: n, environment: env)) {
                    var layout = (MacroLayoutInput)Find(form, "blockParam_entries");
                    Check(layout.Windows.All(w => w.ProcessId != OwnPid) && layout.Windows.Count == 3, "own window not listed");
                    Check(layout.CheckedWindows().Select(w => w.Handle).SequenceEqual(new long[] { 83 }), "macro's own app preselected: " + string.Join(",", layout.CheckedWindows().Select(w => w.Handle)));
                    for (int i = 0; i < layout.List.Items.Count; i++) layout.List.SetItemChecked(i, layout.Windows[i].Handle is 80 or 81);
                    Press(form, "OK"); Check(form.DialogResult == DialogResult.OK, "layout form saved: " + form.Result.Text);
                    Check(SystemCommandCall.TryParse(form.Result.Text, out var call, out _) && MacroBlock5C.ParseEntries(call.Args["entries"]) is { Length: 2 } entries && entries[0].exe == Notepad && entries[0].x == 0.25 && entries[1].exe == Calc, "captured entries stored in the step: " + form.Result.Text);
                    var saved = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "layout.apply"));
                    var withSave = Draft(); withSave.InsertPalette(form.Result, withSave.Steps.Count);
                    var apply = MacroBlockCatalog.Create(withSave, MacroBlockCatalog.All.Single(s => s.Command == "layout.apply"));
                    Check(SystemCommandCall.TryParse(apply.Text, out var applyCall, out _) && applyCall.Args["name"] == "Çalışma alanı", "layout.apply defaults to the saved layout's name");
                    using var applyForm = new BlockParameterForm(apply, draft: withSave, insertion: withSave.Steps.Count, environment: env);
                    var names = (MacroSectionInput)Find(applyForm, "blockParam_name"); Check(names.Text == "Çalışma alanı" && Find(applyForm, "blockParam_launchMissing") is ComboBox, "apply form lists saved layout names");
                    // When nothing is checked, saved layout stays intact without blind rewrite.
                    using var keep = new BlockParameterForm(form.Result, draft: d, insertion: n, environment: env); var kept = (MacroLayoutInput)Find(keep, "blockParam_entries");
                    Check(kept.CheckedWindows().Count == 0 && kept.Text == call.Args["entries"], "stored layout is kept when nothing is checked");
                }
                // Form shows an error and refuses to close if a minimized window is checked.
                f.Min.Add(81);
                using (var form = new BlockParameterForm(save, draft: d, insertion: n, environment: env)) {
                    var layout = (MacroLayoutInput)Find(form, "blockParam_entries"); for (int i = 0; i < layout.List.Items.Count; i++) layout.List.SetItemChecked(i, layout.Windows[i].Handle == 81);
                    Press(form, "OK"); Check(form.DialogResult != DialogResult.OK && form.Controls.Find("blockParameterForm", true).Length >= 0 && AllControls(form).OfType<Label>().Any(l => l.Text.Contains("Minimized")), "minimized window error shown");
                }
            });
            test("block5c_examples_three_new_ready_and_valid", () => {
                RegisterProviders();
                foreach (string id in new[] { "meeting", "meetingEnd", "batteryLow" }) {
                    var d = Draft(); int n = d.Steps.Count; MacroBlockExamples.Insert(d, id, n);
                    Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) == null && d.Steps.Skip(n).All(s => WindowsDraft.StepReady(s)), id + ": " + MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) + " ready=" + string.Join(",", d.Steps.Skip(n).Select(WindowsDraft.StepReady)));
                }
                string[] Ids(WindowsDraft d, int from) => d.Steps.Skip(from).Select(s => s.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(s.Text, out var c, out _) ? c.Id : s.Kind.ToString()).ToArray();
                var meeting = Draft(); int m = meeting.Steps.Count; MacroBlockExamples.Insert(meeting, "meeting", m);
                Check(Ids(meeting, m).SequenceEqual(new[] { "state.save", "media.stop", "audio.micMute", "FocusWindow", "overlay.show" }), string.Join(",", Ids(meeting, m)));
                Check(SystemCommandCall.TryParse(meeting.Steps[m + 2].Text, out var mic, out _) && mic.Args["state"] == "sessiz" && SystemCommandCall.TryParse(meeting.Steps[m + 4].Text, out var big, out _) && big.Args["text"] == "Microphone muted" && big.Args["seconds"] == "3", "meeting arguments");
                var ended = Draft(); int e = ended.Steps.Count; MacroBlockExamples.Insert(ended, "meetingEnd", e);
                Check(Ids(ended, e).SequenceEqual(new[] { "state.restore", "notify.show" }), string.Join(",", Ids(ended, e)));
                var battery = Draft(); int b = battery.Steps.Count; MacroBlockExamples.Insert(battery, "batteryLow", b);
                Check(Ids(battery, b).SequenceEqual(new[] { "IfBegin", "notify.show", "flow.stop", "Else", "EndIf", "IfBegin", "speech.say", "notify.show", "Else", "EndIf" }), string.Join(",", Ids(battery, b)));
                var cond = MacroCondition.Parse(battery.Steps[b + 5].Text); Check(cond is { kind: "less", value: "pil", arg: "20" } && MacroBlockCatalog.ConditionText(battery.Steps[b + 5]) == "[pil] < 20", "battery condition: " + battery.Steps[b + 5].Text);
                Check(battery.Steps[b + 6].Text.Contains("Battery at {{pil}} percent"), "speech text uses the pil value");
                Check(new[] { "meeting", "meetingEnd", "batteryLow" }.All(id => MacroBlockExamples.All.Any(x => x.Id == id)) && MacroBlockExamples.All.Any(x => x.Title == "Join meeting mode") && MacroBlockExamples.All.Any(x => x.Title == "End meeting (restore audio)") && MacroBlockExamples.All.Any(x => x.Title == "Warn when battery is low"), "listed with titles");
                var full = Draft(); for (int i = full.Steps.Count; i < 62; i++) full.InsertPalette(WLocal("notify.show", ("metin", "x")), full.Steps.Count);
                bool refused = false; try { MacroBlockExamples.Insert(full, "batteryLow", full.Steps.Count); } catch (InvalidOperationException) { refused = true; } Check(refused, "64 step limit");
            });
            test("block5c_bitmap_120dpi_meeting_and_battery_examples", () => {
                string bitmapRoot = Path.Combine(root, "bitmap"); Directory.CreateDirectory(bitmapRoot);
                var info = new ProcessStartInfo(Path.ChangeExtension(typeof(MacroBlock5CVerification).Assembly.Location, ".exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("--block5-bitmap-test"); info.ArgumentList.Add(bitmapRoot);
                using var p = Process.Start(info) ?? throw new IOException("Bitmap işçisi başlamadı."); var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(90000)) { p.Kill(true); throw new TimeoutException("blok-5 DrawToBitmap süre aşımı"); }
                string log = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult(); Console.Write(log); Check(p.ExitCode == 0, log);
            });
            test("subwave_3c_window_title_shortcut_and_listed_pair_matching_fix27_28", () => {
                // Same live window (SameSession) must return current Beta instead of stale Alpha;
                // on a reused handle (different PID), requireTitle=true rejects and requireTitle=false accepts a single candidate.
                var rec = new WindowsWindowTarget(501, 5001, 1, @"C:\Apps\Demo\demo.exe", "DemoWnd", "Alpha");
                var liveBeta = new WindowsWindowTarget(501, 5001, 1, @"C:\Apps\Demo\demo.exe", "DemoWnd", "Beta");
                var reusedBeta = new WindowsWindowTarget(501, 9999, 2, @"C:\Apps\Demo\demo.exe", "DemoWnd", "Beta");

                var sameSessionResult = WindowsWindowDiscovery.Resolve(rec, _ => liveBeta, (_, _) => new[] { liveBeta }, CancellationToken.None, requireSingle: false, requireTitle: true);
                Check(sameSessionResult.Title == "Beta" && sameSessionResult.Handle == 501 && sameSessionResult.ClassName == "DemoWnd",
                    $"#27: Aynı canlı oturumda güncel başlık Beta dönmeli; got={sameSessionResult.Title}");

                bool rejected = false;
                try {
                    WindowsWindowDiscovery.Resolve(rec, _ => reusedBeta, (_, _) => new[] { reusedBeta }, CancellationToken.None, requireSingle: false, requireTitle: true);
                } catch (WindowsOperationException) { rejected = true; }
                Check(rejected, "#27: Yeniden kullanılan tanıtıcıda requireTitle=true iken değişmiş başlık Beta reddedilmeli.");

                var freeTitleResult = WindowsWindowDiscovery.Resolve(rec, _ => reusedBeta, (_, _) => new[] { reusedBeta }, CancellationToken.None, requireSingle: false, requireTitle: false);
                Check(freeTitleResult.Title == "Beta" && freeTitleResult.Handle == 501 && freeTitleResult.ClassName == "DemoWnd",
                    $"#27: requireTitle=false iken canlı başlık Beta ve kayıtlı kısıtlar korunmalı; got={freeTitleResult.Title}");

                // Alpha-Doc1 and Beta-Doc2 pairs must not cross-match (Code.exe -> RequiresTitle=true)
                string addedAt = DateTimeOffset.UtcNow.ToString("O");
                var selWeb = new WindowsWindowSelection(
                    new[] { new WindowsElementSelector("", "", "Button", "", "OK") { Web = true, WebDocument = "https://example.test/doc1" } },
                    new[] { new WindowsExtraWindow("Beta", new List<WindowsSelectorPart>(), addedAt) { WebDocument = "https://example.test/doc2" } },
                    WindowsWindowScope.OnlyListed);

                var alpha1 = new WindowsExtraWindow("Alpha", new List<WindowsSelectorPart>(), addedAt) { WebDocument = "https://example.test/doc1" };
                var beta2 = new WindowsExtraWindow("Beta", new List<WindowsSelectorPart>(), addedAt) { WebDocument = "https://example.test/doc2" };
                var alpha2 = new WindowsExtraWindow("Alpha", new List<WindowsSelectorPart>(), addedAt) { WebDocument = "https://example.test/doc2" };
                var beta1 = new WindowsExtraWindow("Beta", new List<WindowsSelectorPart>(), addedAt) { WebDocument = "https://example.test/doc1" };

                var recAlpha = new WindowsWindowTarget(601, 6001, 1, @"C:\Apps\Code.exe", "Chrome_WidgetWin_1", "Alpha");
                Check(WindowsListedDiscovery.Matches(recAlpha, selWeb, alpha1), "#28: Alpha-Doc1 eşleşmeli.");
                Check(WindowsListedDiscovery.Matches(recAlpha, selWeb, beta2), "#28: Beta-Doc2 eşleşmeli.");
                Check(!WindowsListedDiscovery.Matches(recAlpha, selWeb, alpha2), "#28: Alpha-Doc2 çapraz çifti reddedilmeli.");
                Check(!WindowsListedDiscovery.Matches(recAlpha, selWeb, beta1), "#28: Beta-Doc1 çapraz çifti reddedilmeli.");
                Check(WindowsListedDiscovery.Matches(recAlpha, selWeb, beta1, sameRecordedWindow: true), "#28: Aynı pencere istisnası korunmalı.");
            });
            test("subwave_3c_unresponsive_provider_late_success_and_single_close_fix29_30", () => {
                // Late-returning work must not succeed, expired B in queue must never start, then C runs once
                using var svc = new WindowsMacroService(Path.Combine(root, "fix29.windows.json"), () => new NoDesktop(), () => true);
                int callsA = 0, callsB = 0, callsC = 0;
                var taskA = svc.SubmitRunDriver((_, _) => { callsA++; Thread.Sleep(350); return 1; }, CancellationToken.None, 120);
                Thread.Sleep(20);
                var taskB = svc.SubmitRunDriver((_, _) => { callsB++; return 2; }, CancellationToken.None, 60);
                var taskC = svc.SubmitRunDriver((_, _) => { callsC++; return 3; }, CancellationToken.None, 5000);

                Check(Task.WhenAll(taskA.ContinueWith(_ => { }), taskB.ContinueWith(_ => { }), taskC.ContinueWith(_ => { })).Wait(5000),
                    "#29: İşler zamanında tamamlanmalı.");
                Check(taskA.IsCanceled && callsA == 1, $"#29: Geç dönen A iptal sayılmalı; status={taskA.Status}, callsA={callsA}");
                Check(taskB.IsCanceled && callsB == 0, $"#29: Kuyrukta süresi dolan B hiç başlamamalı; status={taskB.Status}, callsB={callsB}");
                Check(taskC.Status == TaskStatus.RanToCompletion && taskC.Result == 3 && callsC == 1,
                    $"#29: C tek kez çalışıp başarılı olmalı; status={taskC.Status}, callsC={callsC}");

                // RequestCloseCore single-send guarantee
                int wmSlow = 0;
                bool rSlow = Win32Workspace.RequestCloseCore(mark => { mark(); Thread.Sleep(250); return true; }, () => { wmSlow++; return true; }, TimeSpan.FromMilliseconds(40));
                Check(rSlow && wmSlow == 0, $"#30: Yavaş UIA onayında WM_CLOSE gönderilmemeli; wmSlow={wmSlow}");

                int wmUnsupported = 0;
                bool rUnsup = Win32Workspace.RequestCloseCore(_ => false, () => { wmUnsupported++; return true; }, TimeSpan.FromMilliseconds(40));
                Check(rUnsup && wmUnsupported == 1, $"#30: Desen yoksa WM_CLOSE tek kez gönderilmeli; wmUnsupported={wmUnsupported}");

                int wmAfterErr = 0;
                bool rErr = Win32Workspace.RequestCloseCore(mark => { mark(); throw new InvalidOperationException("post-invoke error"); }, () => { wmAfterErr++; return true; }, TimeSpan.FromMilliseconds(40));
                Check(rErr && wmAfterErr == 0, $"#30: Çağrı sonrası hatada WM_CLOSE gönderilmemeli; wmAfterErr={wmAfterErr}");
            });
            test("subwave_3c_skipped_transition_web_scope_and_chromium_timeout_fix31_32_33", () => {
                // After a skipped window switch, page.info bound to B must not execute on A
                var h = new Host();
                var baseDef = AutomationMapping.FromWindows(WindowsVerification.Plan());
                var winB = new WindowsWindowTarget(902, 9002, 1, @"C:\Apps\B.exe", "BCls", "B");
                var pageInfoStep = Local("web.pageInfo") with { WindowBinding = "b" };
                var skippedTrans = new AutomationStep(WindowsStepKind.WaitForNewWindow, null, "B") { WindowSection = true, WindowBinding = "b", NewWindow = winB, Skip = true };
                var def31 = AutomationMapping.Copy(baseDef);
                def31.Steps = new List<AutomationStep> { skippedTrans, pageInfoStep };
                var drv31 = new CapturingChromiumDriver();
                var res31 = AutomationMacroRunner.ExecuteAsync(drv31, def31, () => true, _ => { }, default, def31.Target.Windows, h).GetAwaiter().GetResult();
                Check(res31.Status == AutomationStatus.Failed && res31.Message.Contains("Window transition", StringComparison.Ordinal) && drv31.Steps.Count == 0,
                    $"#31: Atlanan geçiş sonrası B'ye bağlı page.info engellenmeli; status={res31.Status}, msg={res31.Message}");

                // Skipped web step must not open multiPageWeb; OnlyListed web SetText must not widen to CurrentDocument; Chromium 12 s timeout reaches inner driver
                var webSelA = new WindowsElementSelector("", "", "Edit", "", "Alan") { Web = true, WebHost = "app.test", WebDocument = "https://app.test/a" };
                var webSelB = new WindowsElementSelector("", "", "Button", "", "B") { Web = true, WebHost = "app.test", WebDocument = "https://app.test/b" };
                var writeStep = new AutomationStep(WindowsStepKind.SetText, AutomationMapping.Selector(webSelA), "merhaba", 3000);
                var skippedWebB = new AutomationStep(WindowsStepKind.InvokeElement, AutomationMapping.Selector(webSelB), "", 3000) { Skip = true };
                var invokeStep = new AutomationStep(WindowsStepKind.InvokeElement, AutomationMapping.Selector(webSelA), "", 3000);
                var typeStep = new AutomationStep(WindowsStepKind.TypeText, AutomationMapping.Selector(webSelA), "abc", 3000);
                var def3233 = AutomationMapping.Copy(baseDef);
                def3233.WindowScope = WindowsWindowScope.OnlyListed;
                def3233.Steps = new List<AutomationStep> { skippedWebB, writeStep, invokeStep, typeStep };
                var drv3233 = new CapturingChromiumDriver();
                var res3233 = AutomationMacroRunner.ExecuteAsync(drv3233, def3233, () => true, _ => { }, default, def3233.Target.Windows, h).GetAwaiter().GetResult();
                Check(res3233.Status == AutomationStatus.Verified && drv3233.Steps.Count == 3,
                    $"#32/#33 koşu Verified olmalı; status={res3233.Status}, msg={res3233.Message}");
                Check(drv3233.Steps[0].TabGuard?.Scope == WindowsWindowScope.OnlyListed,
                    $"#32: OnlyListed SetText kapsamı genişlememeli; got={drv3233.Steps[0].TabGuard?.Scope}");
                Check(drv3233.Steps[1].TimeoutMs == 12_000,
                    $"#33: Chromium InvokeElement 12000 ms alt sürücüye ulaşmalı; got={drv3233.Steps[1].TimeoutMs}");
                Check(drv3233.Steps[2].TimeoutMs == 3000,
                    $"#33: TypeText özgün süresini korumalı; got={drv3233.Steps[2].TimeoutMs}");
            });
            test("post_navigation_page_ready_waits_for_web_invoke_but_skips_chrome_shell", () => {
                var h = new Host();
                var baseDef = AutomationMapping.FromWindows(WindowsVerification.Plan());
                var webSel = new WindowsElementSelector("", "", "Hyperlink", "", "AI Modu") { Web = true, WebHost = "app.test", WebDocument = "https://app.test/a" };
                var shellSel = new WindowsElementSelector("", "", "Button", "", "Yeni Sekme") { Web = false };
                var navClick = new AutomationStep(WindowsStepKind.InvokeElement, AutomationMapping.Selector(webSel), "", 3000);
                var shellClick = new AutomationStep(WindowsStepKind.InvokeElement, AutomationMapping.Selector(shellSel), "", 3000);

                var defShell = AutomationMapping.Copy(baseDef);
                defShell.Steps = new List<AutomationStep> { navClick, shellClick };
                var drvShell = new CapturingChromiumDriver();
                var resShell = AutomationMacroRunner.ExecuteAsync(drvShell, defShell, () => true, _ => { }, default, defShell.Target.Windows, h).GetAwaiter().GetResult();
                Check(resShell.Status == AutomationStatus.Verified && drvShell.PageReadyCalls == 0,
                    $"Shell InvokeElement (Web=false) must skip WaitForPageReadyAsync; calls={drvShell.PageReadyCalls}, status={resShell.Status}");

                var defWeb = AutomationMapping.Copy(baseDef);
                defWeb.Steps = new List<AutomationStep> { navClick, navClick };
                var drvWeb = new CapturingChromiumDriver();
                var resWeb = AutomationMacroRunner.ExecuteAsync(drvWeb, defWeb, () => true, _ => { }, default, defWeb.Target.Windows, h).GetAwaiter().GetResult();
                Check(resWeb.Status == AutomationStatus.Verified && drvWeb.PageReadyCalls == 1,
                    $"Web InvokeElement (Web=true) after navigation must call WaitForPageReadyAsync once; calls={drvWeb.PageReadyCalls}, status={resWeb.Status}");
            });
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static IEnumerable<Control> AllControls(Control root) { foreach (Control c in root.Controls) { yield return c; foreach (var child in AllControls(c)) yield return child; } }
    private static Control Find(Control root, string name) => AllControls(root).FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException("Denetim yok: " + name);
    private static Button Button(Control root, string text) => AllControls(root).OfType<Button>().First(b => b.Text == text);
    // Button.PerformClick no-ops on a hidden form (CanSelect is false); invoke OnClick directly.
    private static void Press(Control root, string text) => typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Button(root, text), new object[] { EventArgs.Empty });

    // DrawToBitmap worker: 120 DPI, 1100x720, hidden; writes up to 2 PNGs.
    internal static int BitmapWorker(string root) {
        try {
            Check(Path.GetFullPath(root).StartsWith(Path.Combine(Path.GetTempPath(), "CustomTouchpad-blok5-test") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "isolated folder required");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
            RegisterProviders();
            using var service = new WindowsMacroService(Path.Combine(root, "settings.windows.json"), () => new NoDesktop(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            var plan = WindowsVerification.Plan(); plan.Steps.Clear(); editor.DraftModel.Load(plan);
            using var form = new MacroBlockForm(editor, service, () => { }, () => { });
            void Prepare(Form f, Size size) {
                f.StartPosition = FormStartPosition.Manual; f.Location = new(-25000, -25000); f.ShowInTaskbar = false; f.FormBorderStyle = FormBorderStyle.None; _ = f.Handle; f.ClientSize = size;
                void Layout(Control c) { _ = c.Handle; c.PerformLayout(); foreach (Control child in c.Controls) Layout(child); }
                Layout(f); f.PerformLayout(); Application.DoEvents();
                Check(f.DeviceDpi >= 96, "Geçersiz DPI: " + f.DeviceDpi); Check(!f.Visible, "Pencere gösterildi.");
            }
            string output = Path.GetFullPath("audit/blok-5/ekran"); Directory.CreateDirectory(output);
            void Save(string name) { using var bitmap = new Bitmap(1100, 720); bitmap.SetResolution(120, 120); form.DrawToBitmap(bitmap, new Rectangle(0, 0, 1100, 720)); bitmap.Save(Path.Combine(output, name)); }
            var draft = editor.DraftModel;
            form.AddExample("meeting"); form.SetPaletteSearch(""); form.Sequence.Sync(); Prepare(form, new(1100, 720));
            Check(draft.Steps.Count == 5, "meeting steps: " + draft.Steps.Count); Save("toplantiya-hazirlan-120.png");
            plan = WindowsVerification.Plan(); plan.Steps.Clear(); draft.Load(plan); form.AddExample("batteryLow"); form.Sequence.Sync(); Prepare(form, new(1100, 720));
            Check(draft.Steps.Count == 10, "battery steps: " + draft.Steps.Count); Save("pil-dusukse-uyar-120.png");
            Check(Directory.GetFiles(output, "*.png").Length <= 2, "En fazla 2 PNG"); Console.WriteLine("BLOCK5_BITMAP two 1100x720 dpi=120; hidden DrawToBitmap"); return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private sealed class CapturingChromiumDriver : IAutomationDriver, IAutomationPageReadiness
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        internal List<AutomationStep> Steps { get; } = new();
        internal int PageReadyCalls { get; private set; }
        public bool SupportsAdaptiveWait(AutomationTarget target) => true;
        public Task<bool> WaitForPageReadyAsync(AutomationTarget target, CancellationToken token) { PageReadyCalls++; return Task.FromResult(true); }
        public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token)
        {
            Steps.Add(step);
            return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "ok", true));
        }
    }
    private sealed class NoDesktop : IWindowsDriver
    {
        public WindowsInspection Inspect(IntPtr h, CancellationToken t) => throw new InvalidOperationException("Ekransız test masaüstünü okumaz.");
        public WindowsInspection InspectPoint(IntPtr h, Point p, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget w, CancellationToken t) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget w, WindowsMacroStep s, CancellationToken t) => throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose() { }
    }
}
