using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomTouchpad;

internal static class WindowsSelectorVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    private static string Reject(Action action) { try { action(); } catch (InvalidDataException ex) { return ex.Message; } throw new InvalidOperationException("Expected invalid data."); }
    private sealed class Launcher : IProcessLauncher
    {
        internal int Calls;
        public long ForegroundWindow { get { Calls++; return 0; } }
        public int Start(ProcessStartInfo info) { Calls++; throw new InvalidOperationException("Must not start."); }
    }
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery, IWindowsWindowTransitions
    {
        internal WindowsInspection Snapshot = null!;
        internal List<WindowsWindowTarget> Windows = new();
        internal int Sends, Reads, Discoveries, Transitions, CapabilityReads;
        internal WindowsWindowTarget? LastTarget;
        internal WindowsMacroStep? LastStep;
        internal ManualResetEventSlim Entered = new(), Release = new();
        internal bool Block, IgnoreCancellation;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget target, CancellationToken token, bool requireSingle = false)
        {
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "Locate left MTA.");
            Discoveries++; token.ThrowIfCancellationRequested();
            return WindowsWindowDiscovery.Choose(target, Windows, true, requireSingle);
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No broad inspection.");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token)
        {
            Reads++; LastTarget = target; Entered.Set();
            if (Block) Release.Wait(IgnoreCancellation ? CancellationToken.None : token);
            token.ThrowIfCancellationRequested(); return Snapshot with { Target = target };
        }
        public WindowsLocateResult Locate(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        { LastStep = step; return WindowsLocate.Observe(Refresh(target, token), step.Element); }
        public WindowsElementInfo DescribeAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        { CapabilityReads++; throw new InvalidOperationException("Must not prepare action."); }
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        { Sends++; Entered.Set(); if (Block) Release.Wait(token); return new(true, "fixture"); }
        public IReadOnlySet<long> CaptureWindows(CancellationToken token) { Transitions++; throw new InvalidOperationException("No new windows."); }
        public WindowsWindowTarget WaitForNewWindow(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token)
        { Transitions++; throw new InvalidOperationException("No transitions."); }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        var baseline = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
        var target = baseline.Target;
        WindowsElementSelector Selector(bool web = false) => new("one", web ? ":r1:" : "", "Button", "Button", "Gelen Kutusu (3)") {
            FrameworkId = web ? "Chrome" : "Win32", Web = web, WebHost = web ? "https://example.test" : null, ScopeClassName = target.ClassName,
        };
        WindowsMacroDefinition Plan(WindowsElementSelector? selector = null) {
            var p = WindowsMacroStore.Clone(baseline);
            p.Steps[0] = p.Steps[0] with { Element = selector ?? Selector(), Calibration = WindowsCalibrationState.Confirmed, Repeatable = WindowsRepeatable.Yes, Method = WindowsActionMethod.Invoke };
            return p;
        }
        WindowsElementInfo Item(WindowsElementSelector s) => new(s.RuntimeId, null, 0, s.Name, s.ControlType, s,
            new Rectangle(-20000, -20000, 40, 30), false, false, "fixture") { Actions = new() { WindowsStepKind.InvokeElement } };
        Driver Provider(params WindowsElementSelector[] selectors) => new() { Snapshot = new(target, selectors.Select(Item).ToArray(), ""), Windows = new() { target } };
        string PathFor() => Path.Combine(folder, "selector", Guid.NewGuid().ToString("N"), "windows.json");
        WindowsLocateResult Locate(Driver driver, WindowsMacroDefinition plan, out Launcher launcher) {
            launcher = new(); using var service = new WindowsMacroService(PathFor(), () => driver, () => throw new InvalidOperationException("Locate must not read command mode.")) { ProcessLauncher = launcher };
            return Wait(service.LocateAsync(plan, 0));
        }
        foreach (bool web in new[] { false, true }) foreach (var rule in new[] { WindowsNameMatch.Contains, WindowsNameMatch.StartsWith }) {
            string prefix = $"selector_{web}_{rule}";
            var expected = Selector(web) with { NameMatch = rule, NamePattern = "Gelen Kutusu" };
            test(prefix + "_one_zero_and_ordinal", () => {
                Check(WindowsSelectorMatching.Element(expected, Selector(web) with { Name = "Gelen Kutusu (99)", AutomationId = web ? ":r9:" : "" }), "Variable suffix lost.");
                Check(WindowsSelectorMatching.Element(expected, Selector(web) with { Name = "Önce Gelen Kutusu" }) == (rule == WindowsNameMatch.Contains), "Contains/StartsWith conflated.");
                Check(!WindowsSelectorMatching.Element(expected, Selector(web) with { Name = "gelen Kutusu" }), "Ordinal changed.");
                Check(!WindowsSelectorMatching.Element(expected, Selector(web) with { Name = "Giden Kutusu" }), "Different name passed.");
                Check(WindowsSelectorMatching.Differences(expected, Selector(web) with { Name = "Gelen Kutusu (99)" }).All(d => d != "Name"), "Differences used exact name.");
            });
            test(prefix + "_ambiguous_and_unknown_zero_dispatch", () => {
                var a = expected with { RuntimeId = "a", Name = "Gelen Kutusu (5)" };
                var b = a with { RuntimeId = "b", Name = "Gelen Kutusu (8)" };
                var driver = Provider(a, b); var result = Locate(driver, Plan(expected), out var launcher);
                Check(result.Status == WindowsLocateStatus.Ambiguous && result.Count == 2 && result.Message.StartsWith("2 öğe eşleşiyor"), "Two candidates lost.");
                driver.Snapshot = driver.Snapshot with { Complete = false, Elements = new[] { Item(a) } };
                var unknown = Locate(driver, Plan(expected), out _);
                Check(unknown.Status == WindowsLocateStatus.Unknown && !unknown.Message.Contains("Bulunamadı"), "Incomplete observation became absent.");
                Check(driver.Sends == 0 && driver.CapabilityReads == 0 && driver.Transitions == 0 && launcher.Calls == 0, "Read dispatched/prepared/launched.");
            });
        }
        test("selector_exact_legacy_names_and_special_ids", () => {
            var s = Selector();
            Check(WindowsSelectorMatching.Element(s, s) && !WindowsSelectorMatching.Element(s, s with { Name = "Gelen Kutusu (4)" }), "Exact changed.");
            foreach (bool web in new[] { false, true }) {
                var id = Selector(web) with { AutomationId = "inbox", NameMatch = WindowsNameMatch.Contains, NamePattern = "not present" };
                Check(!WindowsNameRule.UsesName(id) && WindowsSelectorMatching.Element(id, id with { Name = "Different" }), "Stable id used name.");
            }
            var chrome = s with { AutomationId = "view_1044", FrameworkId = "Chrome", NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen" };
            Check(WindowsNameRule.UsesName(chrome) && WindowsSelectorMatching.Element(chrome, chrome with { Name = "Gelen (7)" })
                && !WindowsSelectorMatching.Element(chrome, chrome with { AutomationId = "view_1045" }), "ChromiumViewId changed.");
            var root = s with { ClassName = "BrowserRootView" };
            Check(!WindowsNameRule.UsesName(root) && WindowsSelectorMatching.Element(root, root with { Name = "Other" }), "BrowserRootView changed.");
        });
        test("selector_own_rule_does_not_relax_scopes_ancestors_tabs_or_origin", () => {
            var part = new WindowsSelectorPart("", "Pane", "Pane", "Kutu (1)");
            var expected = Selector() with { NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen", Ancestors = new() { part }, ScopeIsMain = false, ScopeName = "Açılır (1)" };
            Check(!WindowsSelectorMatching.Element(expected, expected with { Ancestors = new() { part with { Name = "Kutu (2)" } } })
                && !WindowsSelectorMatching.Element(expected, expected with { ScopeName = "Açılır (2)" }), "Scope/ancestor relaxed.");
            var web = Selector(true) with { NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen", WebAnchors = new[] { part } };
            Check(!WindowsSelectorMatching.Element(web, web with { WebAnchors = new[] { part with { Name = "Kutu (2)" } } })
                && !WindowsSelectorMatching.Element(web, web with { WebHost = "https://other.test" }), "Web anchors/origin relaxed.");
            var tab = part with { ControlType = "TabItem" };
            var tabs = expected with { SelectedTabs = new() { tab }, SelectedTabRuntimeIds = new() { "old" } };
            Check(!WindowsTabContext.Matches(tabs, new[] { new WindowsTabContext.Entry(tab with { Name = "Kutu (2)" }, "new", "0/tabs", true) }, "0/tabs/button"), "Tab relaxed.");
        });
        foreach (string pattern in new[] { "", " ", "x", new string('x', 513), "ab\0cd", "ab\ncd", "ab\tcd" }) test("selector_invalid_pattern_" + pattern.Length + "_" + (pattern.Length > 1 ? (int)pattern[1] : 0), () => {
            var s = Selector() with { Name = "", NameMatch = WindowsNameMatch.Contains, NamePattern = pattern };
            Check(WindowsNameRule.Error(s) != null && !WindowsDraft.StepReady(Plan(s).Steps[0]), "Invalid pattern ready.");
            Check(Reject(() => WindowsMacroStore.Validate(Plan(s))).Contains("Ad deseni"), "No Turkish validation.");
        });
        test("selector_pattern_fallback_and_limits", () => {
            var s = Selector() with { NameMatch = WindowsNameMatch.Contains, NamePattern = null };
            Check(WindowsNameRule.Error(s) == null && WindowsNameRule.Pattern(s) == s.Name, "Null fallback lost.");
            Check(WindowsNameRule.Error(s with { NamePattern = new string('x', 512) }) == null, "512 rejected.");
            Check(WindowsNameRule.Error(s with { NamePattern = "ab" }) == null, "2 rejected.");
        });
        test("selector_unknown_enum_preserved_but_not_executed", () => {
            var p = Plan(Selector() with { NameMatch = (WindowsNameMatch)99 }); string path = PathFor();
            new WindowsMacroStore(path).Save(p); var store = new WindowsMacroStore(path); var loaded = store.Definitions.Single();
            Check(store.Error == null && (int)loaded.Steps[0].Element.NameMatch == 99 && !loaded.IsReady && !AutomationMapping.FromWindows(loaded).IsReady, "Unknown coerced/ready.");
            var driver = Provider(Selector()); using var service = new WindowsMacroService(PathFor(), () => driver, () => true);
            Check(Wait(service.RunAsync(loaded)).Status == WindowsRunStatus.Unsupported && driver.Sends == 0, "Unknown dispatched.");
            Check(Wait(service.LocateAsync(loaded, 0)).Message.Contains("bilinmiyor"), "Unknown locate accepted.");
        });
        test("selector_v1_to_v5_read_no_write_and_default_json_shape", () => {
            var p = Plan(); var selector = p.Steps[0].Element;
            string json = JsonSerializer.Serialize(selector);
            Check(!json.Contains("NameMatch") && !json.Contains("NamePattern") && JsonSerializer.Serialize(JsonSerializer.Deserialize<WindowsElementSelector>(json)) == json, "Default shape changed.");
            for (int version = 1; version <= 5; version++) {
                string path = PathFor(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(new { Version = version, Macros = new[] { p } }));
                byte[] before = File.ReadAllBytes(path); var store = new WindowsMacroStore(path);
                Check(store.Error == null && store.Definitions.Single().Steps[0].Element.NameMatch == WindowsNameMatch.Exact && before.SequenceEqual(File.ReadAllBytes(path)), "Old version changed: " + version);
            }
        });
        test("selector_copy_mapping_store_drafts_restore_and_reset_approval", () => {
            var s = Selector() with { NameMatch = WindowsNameMatch.StartsWith, NamePattern = "Gelen" }; var p = Plan(s);
            string path = PathFor(); new WindowsMacroStore(path).Save(p); var back = new WindowsMacroStore(path).Definitions.Single();
            Check(JsonSerializer.Serialize(back.Steps[0].Element) == JsonSerializer.Serialize(s) && WindowsMacroStore.Clone(back).Steps[0].Element.NamePattern == "Gelen", "Store clone lost rule.");
            var mapped = AutomationMapping.FromWindows(back); Check(AutomationMapping.ToWindows(AutomationMapping.Copy(mapped)).Steps[0].Element.NameMatch == s.NameMatch, "Mapping lost rule.");
            var draft = new WindowsDraft(); draft.Load(back); draft.SetName("changed"); draft.New(); draft.RestorePrevious();
            Check(draft.Selected!.Element.NamePattern == "Gelen", "Windows restore lost pattern.");
            var old = draft.Selected; draft.SetNameRule(WindowsNameMatch.Contains, "Kutusu");
            Check(draft.Selected!.Calibration == WindowsCalibrationState.None && draft.Selected.Method == old.Method && draft.Selected.Kind == old.Kind && draft.Selected.Repeatable == old.Repeatable, "Rule changed action/method/repeat or kept approval.");
            Check(WindowsDraft.Label(draft.Selected, 0).Contains("ad içerir \"Kutusu\""), "Rule missing from label.");
            var common = new AutomationDraft(); common.Load(mapped); common.SetName("changed"); common.New(AutomationTechnology.Windows); common.RestorePrevious();
            Check(common.Selected!.Element!.Windows!.NamePattern == "Gelen", "Common restore lost pattern.");
        });
        test("selector_recording_identity_and_new_pick_is_exact", () => {
            var empty = Selector(true) with { Name = "", AutomationId = "" };
            Check(WindowsRecording.IdentityError(empty) != null && WindowsRecording.IdentityError(empty with { AutomationId = ":r1:" }) != null, "Nameless web accepted.");
            var s = Selector() with { NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen" }; var element = Item(s);
            element = element with { RecordCheck = new(target, s, true, "fixture") };
            var draft = new WindowsDraft(); draft.Record(target, element);
            Check(draft.Steps.Single().Element is { NameMatch: WindowsNameMatch.Exact, NamePattern: null }, "Pick kept relaxed rule.");
        });
        test("selector_conditional_query_never_uses_exact_name_for_relaxed_rule", () => {
            foreach (bool web in new[] { false, true }) foreach (var rule in Enum.GetValues<WindowsNameMatch>()) {
                var s = Selector(web) with { NameMatch = rule, NamePattern = "Gelen" };
                if (!web) s = s with { AutomationId = "view_1044", FrameworkId = "Chrome" };
                var queries = new List<WindowsScopedSearch.Query>();
                var result = WindowsScopedSearch.Find(0, s, (root, query) => { queries.Add(query); return new[] { 1 }; }, _ => "https://example.test", default);
                var q = queries.Last();
                Check(result.Count == 1 && (rule == WindowsNameMatch.Exact || q.Name.Length == 0), "Exact ByName lost relaxed candidate.");
            }
        });
        test("selector_shared_web_freshness_query_retains_relaxed_candidates", () => {
            foreach (var rule in Enum.GetValues<WindowsNameMatch>()) {
                var expected = Selector(true) with { NameMatch = rule, NamePattern = "Gelen" };
                var query = WindowsScopedSearch.ElementQuery(expected);
                var candidates = new[] { Selector(true) with { Name = rule == WindowsNameMatch.Exact ? "Gelen" : "Gelen Kutusu (99)" } };
                var found = candidates.Where(c => c.ControlType == query.ControlType && (query.Name.Length == 0 || c.Name == query.Name)
                    && (query.AutomationId.Length == 0 || c.AutomationId == query.AutomationId)).Where(c => WindowsSelectorMatching.Element(expected, c)).ToArray();
                Check(found.Length == 1, "Freshness exact query lost flexible candidate.");
            }
        });
        test("selector_conditional_candidate_and_document_limits_unknown", () => {
            var s = Selector(true) with { NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen" };
            foreach (bool docs in new[] { false, true }) {
                bool unknown = false;
                try { WindowsScopedSearch.Find(0, s, (_, q) => Enumerable.Range(0, q.ControlType == "Document" ? (docs ? 65 : 1) : 8193).ToArray(), _ => "https://example.test", default); }
                catch (WindowsObservationUnknownException) { unknown = true; }
                Check(unknown, "Search limit not Unknown.");
            }
            Check(WindowsScopedSearch.MaximumCandidates == 8192 && WindowsScopedSearch.MaximumDepth == 64 && WindowsScopedSearch.MaximumDocuments == 64, "Limits changed.");
        });
        test("selector_explicit_pattern_nameless_desktop_and_unsupported_locate", () => {
            var expected = Selector() with { Name = "", NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen" };
            Check(WindowsSelectorMatching.Element(expected, Selector()) && !WindowsSelectorMatching.Element(expected, Selector() with { Name = "Başka" }), "Explicit pattern ignored on nameless desktop selector.");
            var p = Plan(); p.Steps[0] = p.Steps[0] with { Kind = WindowsStepKind.Unsupported };
            Check(WindowsLocate.HasElement(p.Steps[0]) && Locate(Provider(Selector()), p, out _).Status == WindowsLocateStatus.Found, "Unsupported action prevented read-only locate.");
        });
        test("locate_one_absent_max_eight_and_no_action_or_launch", () => {
            var p = Plan(); p.LaunchIfNotRunning = true; p.BringToFrontBeforeRun = true; p.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            var driver = Provider(Selector()); var found = Locate(driver, p, out var launcher);
            Check(found.Status == WindowsLocateStatus.Found && found.Count == 1 && found.Message.StartsWith("Bulundu: 1 öğe"), "Found message.");
            Check(p.Steps[0].Calibration == WindowsCalibrationState.Confirmed && driver.Sends == 0 && driver.CapabilityReads == 0 && driver.Transitions == 0 && launcher.Calls == 0 && driver.Reads == 1, "Read mutated/looped.");
            var absent = Locate(Provider(), p, out _); Check(absent.Count == 0 && absent.Message == "Bulunamadı. " + WindowsLocate.MenuHint, "Absent message.");
            var many = Locate(Provider(Enumerable.Range(1, 12).Select(i => Selector() with { RuntimeId = i.ToString() }).ToArray()), p, out _);
            Check(many.Count == 12 && many.Items.Count == 8, "Frames/count not bounded.");
        });
        test("locate_missing_ambiguous_window_and_section_target", () => {
            var driver = Provider(); driver.Windows.Clear();
            var missing = Locate(driver, Plan(), out var launcher);
            Check(missing.Status == WindowsLocateStatus.Failed && missing.Message.Contains("açık değil") && driver.Reads == 0 && launcher.Calls == 0, "Missing window launched/read.");
            driver.Windows.AddRange(new[] { target with { Handle = 501 }, target with { Handle = 502 } });
            var ambiguous = Locate(driver, Plan(), out _); Check(ambiguous.Status == WindowsLocateStatus.Failed && ambiguous.Message.Contains("birden") && driver.Reads == 0, "Window guessed.");
            var p = Plan(); var second = target with { Handle = 600, ProcessId = 601, ExecutablePath = @"C:\Applications\Other.exe", ClassName = "Other" };
            p.Steps.Insert(0, new(WindowsStepKind.WaitForNewWindow, Selector(), "Uygulama değişti") { WindowSection = true, WindowBinding = "b", NewWindow = second });
            p.Steps[1] = p.Steps[1] with { WindowBinding = "b" };
            driver = Provider(Selector()); driver.Windows.Add(second);
            using var service = new WindowsMacroService(PathFor(), () => driver, () => false);
            Check(Wait(service.LocateAsync(p, 1)).Count == 1 && driver.LastTarget == second && driver.Transitions == 0, "Section target wrong.");
            p.Steps[0] = p.Steps[0] with { WindowSection = false, NewWindow = target with { Handle = 888 } };
            Check(Wait(service.LocateAsync(p, 1)).Message.Contains("tek adımda doğrulanamaz"), "New window guessed.");
        });
        test("locate_rebind_clears_runtime_ids_without_mutating_saved_selector", () => {
            var driver = Provider(Selector()); var p = Plan(); driver.Windows = new() { target with { Handle = 909, ProcessStartTicks = 999 } };
            Check(Locate(driver, p, out _).Count == 1 && driver.LastStep!.Element.RuntimeId == "" && driver.LastStep.Element.SelectedTabRuntimeIds.Count == 0
                && p.Steps[0].Element.RuntimeId == "one", "Runtime rebind contaminated source.");
        });
        test("locate_diagnostic_busy_cancel_and_macro_admission", () => {
            var driver = Provider(Selector()); driver.Block = true;
            using var service = new WindowsMacroService(PathFor(), () => driver, () => false);
            var task = service.LocateAsync(Plan(), 0);
            Check(driver.Entered.Wait(1000), "No read in diagnostic mode.");
            Check(Wait(service.LocateAsync(Plan(), 0)).Status == WindowsLocateStatus.Busy && Wait(service.RunAsync(Plan())).Status == WindowsRunStatus.Busy, "Busy not held.");
            service.CancelPending(); Check(Wait(task).Status == WindowsLocateStatus.Cancelled && driver.Sends == 0, "Stop failed.");
            Check(SpinWait.SpinUntil(() => !service.IsBusy, 1000), "Busy not released.");
            driver.Block = false; Check(Wait(service.LocateAsync(Plan(), 0)).Status == WindowsLocateStatus.Found, "Cannot read after cancel.");
        });
        test("locate_macro_running_is_busy", () => {
            var driver = Provider(Selector()); driver.Block = true;
            using var service = new WindowsMacroService(PathFor(), () => driver, () => true);
            var run = service.RunAsync(Plan()); Check(driver.Entered.Wait(1000), "Macro not started.");
            Check(Wait(service.LocateAsync(Plan(), 0)).Status == WindowsLocateStatus.Busy && driver.Reads == 0, "Read interleaved macro.");
            driver.Release.Set(); Wait(run);
        });
        test("locate_five_second_deadline_keeps_stuck_worker_busy", () => {
            var driver = Provider(Selector()); driver.Block = driver.IgnoreCancellation = true;
            using var service = new WindowsMacroService(PathFor(), () => driver, () => false);
            var watch = Stopwatch.StartNew(); var result = Wait(service.LocateAsync(Plan(), 0));
            try {
                Check(result.Status == WindowsLocateStatus.Cancelled && watch.ElapsedMilliseconds is >= 4500 and < 6500 && service.IsBusy, "Deadline/gate failed.");
                Check(Wait(service.LocateAsync(Plan(), 0)).Status == WindowsLocateStatus.Busy && driver.Sends == 0, "Stuck worker released early.");
            } finally { driver.Release.Set(); }
            Check(SpinWait.SpinUntil(() => !service.IsBusy, 1000), "Worker not released after provider exits.");
        });
        test("locate_pre_cancel_close_no_element_and_display_geometry", () => {
            var driver = Provider(Selector()); using var service = new WindowsMacroService(PathFor(), () => driver, () => false);
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Check(Wait(service.LocateAsync(Plan(), 0, cancel.Token)).Status == WindowsLocateStatus.Cancelled && driver.Reads == 0, "Precancel read.");
            foreach (var kind in new[] { WindowsStepKind.Delay, WindowsStepKind.FocusWindow, WindowsStepKind.WaitForNewWindow, WindowsStepKind.SystemCommand })
                Check(!WindowsLocate.HasElement(Plan().Steps[0] with { Kind = kind }), "Non-element enabled.");
            var item = new WindowsLocateItem(Rectangle.Empty, "Button", "Gelen");
            Check(WindowsLocate.Result(1, new[] { item }, true).Message.Contains("simge durumunda")
                && !WindowsLocateOverlay.CanShow(Rectangle.Empty, new Rectangle(0, 0, 100, 100))
                && !WindowsLocateOverlay.CanShow(new Rectangle(500, 500, 20, 20), new Rectangle(0, 0, 100, 100)), "Display geometry changed window.");
            service.Dispose(); Check(Wait(service.LocateAsync(Plan(), 0)).Message.Contains("closing"), "Closed service admitted.");
        });
        test("fallback_identity_preserves_uniqueness_and_ambiguity", () => {
            Check(WindowsUiaDriver.FallbackIdentity("42.100", new IntPtr(999), "0/1") == "42.100", "Native RuntimeId must take priority.");
            Check(WindowsUiaDriver.FallbackIdentity("", new IntPtr(12345), "0/1") == "hwnd:12345", "HWND fallback failed.");
            Check(WindowsUiaDriver.FallbackIdentity("", IntPtr.Zero, "0/3/1") == "path:0/3/1", "Path fallback failed.");
            Check(WindowsUiaDriver.FallbackIdentity("", IntPtr.Zero, "") == "", "Empty inputs must return empty identity.");
            var first = WindowsUiaDriver.FallbackIdentity("", IntPtr.Zero, "0/3/1");
            var second = WindowsUiaDriver.FallbackIdentity("", IntPtr.Zero, "0/3/2");
            Check(first != second, "Distinct structural paths must stay distinct so ambiguity is preserved.");
        });
        test("locate_trace_has_counts_rule_duration_and_redacts_step_text", () => {
            string logs = Path.Combine(folder, "selector-trace"); MacroTrace.Configure(logs);
            try {
                var p = Plan(Selector() with { NameMatch = WindowsNameMatch.Contains, NamePattern = "Gelen" });
                p.Steps[0] = p.Steps[0] with { Kind = WindowsStepKind.SetText, Text = "private-step-value-391729", Method = WindowsActionMethod.Auto };
                Locate(Provider(Selector()), p, out _); MacroTrace.Flush();
                string jsonl = string.Join("\n", Directory.GetFiles(logs, "*.jsonl").Select(File.ReadAllText));
                Check(jsonl.Contains("\"area\":\"locate\"") && jsonl.Contains("\"nameMatch\":\"Contains\"") && jsonl.Contains("\"count\":1")
                    && jsonl.Contains("elapsedMs") && !jsonl.Contains("private-step-value-391729"), "Locate trace missing or leaked text.");
            } finally { MacroTrace.Shutdown(); }
        });
    }
}
