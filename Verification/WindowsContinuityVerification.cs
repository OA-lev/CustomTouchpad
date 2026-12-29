using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomTouchpad;

internal static class WindowsContinuityVerification
{
    private static readonly WindowsWindowTarget A = new(101, 1001, 111, @"C:\Apps\A\A.exe", "FrameA", "Belge A");
    private static readonly WindowsWindowTarget B = new(202, 2002, 222, @"C:\Apps\B\B.exe", "FrameB", "Belge B");
    private static WindowsElementSelector Selector(string id = "go") => new("runtime-" + id, id, "Button", "BUTTON", "Devam");
    private static WindowsElementInfo Element(WindowsElementSelector? selector = null) => new("pick", null, 1, "Devam", "Button", selector ?? Selector(), new Rectangle(0, 0, 60, 30), false, false, "Düğme") {
        Actions = new() { WindowsStepKind.InvokeElement, WindowsStepKind.WaitForElement },
    };
    // Explicit complete synthetic observation; never used by the product capture paths.
    internal static WindowsElementInfo VerifiedFixture(WindowsWindowTarget target, WindowsElementInfo element) => element with {
        RecordCheck = WindowsRecording.Match(target, element.Selector, new[] { element.Selector }, true),
    };
    internal static void RecordFixture(WindowsDraft draft, WindowsWindowTarget target, WindowsElementInfo element)
        => draft.Record(target, VerifiedFixture(target, element));
    internal static void NewWindowFixture(WindowsDraft draft, WindowsWindowTarget target, WindowsElementInfo element)
        => draft.RecordNewWindow(target, VerifiedFixture(target, element));
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static string Reject(Action action) {
        try { action(); } catch (Exception ex) when (ex is InvalidOperationException or WindowsOperationException or WindowsObservationUnknownException or InvalidDataException) { return ex.Message; }
        throw new InvalidOperationException("Expected a safe refusal.");
    }
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery
    {
        internal readonly List<WindowsWindowTarget> Windows = new();
        internal readonly List<(WindowsWindowTarget Target, WindowsMacroStep Step)> Calls = new();
        internal int Discoveries, Inventories;
        internal Action? AfterFirst;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false) {
            Discoveries++;
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "Discovery left the MTA.");
            return WindowsWindowDiscovery.Resolve(recorded, handle => Windows.SingleOrDefault(w => w.Handle == handle),
                (_, _) => { Inventories++; return Windows.ToArray(); }, token, requireSingle);
        }
        public WindowsInspection Inspect(IntPtr handle, CancellationToken token) => new(A, Array.Empty<WindowsElementInfo>(), "synthetic");
        public WindowsInspection InspectPoint(IntPtr handle, Point point, CancellationToken token) => Inspect(handle, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => new(target, Array.Empty<WindowsElementInfo>(), "synthetic");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (!Windows.Any(w => WindowsDraft.SameTarget(target, w))) throw new WindowsOperationException("Pinned target disappeared; no action sent.");
            Calls.Add((target, step)); if (Calls.Count == 1) AfterFirst?.Invoke(); return new(true, "synthetic", true);
        }
        public void Dispose() { }
    }
    private sealed class WakeNative : IChromiumAccessibilityNative
    {
        internal int Enumerations, Requests;
        public IReadOnlyList<IntPtr> RenderChildren(IntPtr window) { Enumerations++; return new[] { (IntPtr)2, (IntPtr)3 }; }
        public bool RequestRoot(IntPtr child, int timeoutMs) { Check(timeoutMs is > 0 and <= 100, "Unbounded native request."); Requests++; return true; }
    }
    private sealed record FakeNode(string Type, string Id = "", string Name = "", string Origin = "", FakeNode[]? Children = null);
    private static IReadOnlyList<FakeNode> Find(FakeNode root, WindowsScopedSearch.Query query) {
        var result = new List<FakeNode>();
        void Visit(FakeNode node) {
            if (node.Type == query.ControlType && (query.AutomationId.Length == 0 || node.Id == query.AutomationId)
                && (query.Name.Length == 0 || node.Name == query.Name)) result.Add(node);
            foreach (var child in node.Children ?? Array.Empty<FakeNode>()) Visit(child);
        }
        Visit(root); return result;
    }
    public static void RunCases(Action<string, Action> test, string folder)
    {
        string Profile() => Path.Combine(folder, "continuity", Guid.NewGuid().ToString("N"), "windows.json");
        WindowsRunResult Run(Driver driver, WindowsMacroDefinition definition) {
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            return service.RunAsync(definition).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        }
        WindowsDraft TwoApps() { var draft = new WindowsDraft(); RecordFixture(draft, A, Element()); RecordFixture(draft, B, Element()); return draft; }
        var web = Selector() with { Web = true, FrameworkId = "Chrome", ClassName = "", WebHost = "https://example.test", WebAnchors = Array.Empty<WindowsSelectorPart>() };

        test("continuity_A_unnamed_web_refused_with_actionable_message", () => {
            var unnamed = Element(web with { AutomationId = "", Name = "" }); var draft = new WindowsDraft();
            string reason = Reject(() => RecordFixture(draft, A, unnamed));
            Check(draft.Steps.Count == 0 && draft.Target == null && reason.Contains("kalıcı kimliği") && reason.Contains("üst öğeyi"), "Dead selector accepted or reason lost.");
        });
        test("continuity_A_unique_accepted_duplicate_missing_and_incomplete_rejected", () => {
            foreach (var state in new[] { "unique", "duplicate", "absent", "incomplete" }) {
                var e = Element(web); var candidates = state == "absent" ? Array.Empty<WindowsElementSelector>()
                    : state == "duplicate" ? new[] { web, web with { RuntimeId = "twin" } } : new[] { web };
                e = e with { RecordCheck = WindowsRecording.Match(A, web, candidates, state != "incomplete") };
                var draft = new WindowsDraft();
                if (state == "unique") { draft.Record(A, e); Check(draft.Ready, "Unique selector rejected."); }
                else { Reject(() => draft.Record(A, e)); Check(draft.Steps.Count == 0 && draft.Target == null, "Invalid record partially changed draft."); }
            }
        });
        test("continuity_A_record_proof_cannot_cross_window_or_changed_element", () => {
            var e = VerifiedFixture(A, Element()); var draft = new WindowsDraft();
            Reject(() => draft.Record(B, e)); Reject(() => draft.Record(A, e with { Selector = Selector("other") }));
            Reject(() => draft.Record(A, Element())); Check(draft.Steps.Count == 0, "Unproved record accepted.");
        });
        test("continuity_B_live_binding_preferred_without_inventory", () => {
            int inventories = 0;
            var found = WindowsWindowDiscovery.Resolve(A, _ => A, (_, _) => { inventories++; return new[] { A, A with { Handle = 303 } }; }, default);
            Check(found == A && inventories == 0, "Valid pinned window reselected.");
        });
        test("continuity_B_dead_hwnd_unique_rediscovery_and_runtime_reset", () => {
            var draft = new WindowsDraft(); RecordFixture(draft, A, Element());
            var driver = new Driver(); driver.Windows.Add(A with { Handle = 303, ProcessId = 3003, ProcessStartTicks = 333 });
            string before = JsonSerializer.Serialize(draft.Definition());
            var result = Run(driver, draft.Definition());
            Check(result.Status == WindowsRunStatus.Verified && driver.Calls.Single().Target.Handle == 303 && driver.Calls[0].Step.Element.RuntimeId == "", "New binding or runtime reset missing.");
            Check(before == JsonSerializer.Serialize(draft.Definition()), "Rediscovery silently edited saved definition.");
        });
        test("continuity_B_multiple_windows_unique_exact_title", () => {
            var chosen = WindowsWindowDiscovery.Choose(A, new[] { A with { Handle = 303 }, A with { Handle = 404, Title = "Başka belge" } }, true);
            Check(chosen.Handle == 303, "Exact title did not uniquely disambiguate.");
        });
        test("continuity_B_exact_long_caption_is_not_a_prefix_match", () => {
            string prefix = new('x', 700); var recorded = A with { Title = prefix + " one" };
            var chosen = WindowsWindowDiscovery.Choose(recorded, new[] { recorded with { Handle = 303 }, A with { Handle = 404, Title = prefix + " two" } }, true);
            Check(chosen.Handle == 303 && chosen.Title.Length > 512, "Caption was truncated or compared by prefix.");
        });
        test("continuity_B_duplicate_or_missing_title_stops", () => {
            foreach (bool duplicate in new[] { false, true }) {
                string title = duplicate ? A.Title : "Başka";
                Check(Reject(() => WindowsWindowDiscovery.Choose(A, new[] { A with { Handle = 303, Title = title }, A with { Handle = 404, Title = title } }, true)).Contains("birden çok"), "Ambiguous title selected a window.");
            }
        });
        test("continuity_B_no_candidates_and_incomplete_inventory_stop", () => {
            Check(Reject(() => WindowsWindowDiscovery.Choose(A, Array.Empty<WindowsWindowTarget>(), true)).Contains("önce"), "Hidden/missing hint absent.");
            Reject(() => WindowsWindowDiscovery.Choose(A, new[] { A }, false));
        });
        test("continuity_B_squirrel_version_change_and_install_root_boundary", () => {
            var old = A with { ExecutablePath = @"C:\Users\fixture\Discord\app-1.2.3\Discord.exe" };
            var next = old with { ExecutablePath = @"c:\users\fixture\discord\app-2.3.4\DISCORD.EXE", Handle = 303 };
            Check(WindowsWindowDiscovery.Choose(old, new[] { next }, true) == next, "Squirrel update not recognized.");
            Reject(() => WindowsWindowDiscovery.Choose(old, new[] { next with { ExecutablePath = @"C:\Elsewhere\app-2.3.4\Discord.exe" } }, true));
            Check(A.Rediscovery.InstallationRoot == @"C:\Apps\A", "Non-Squirrel root broadened.");
        });
        test("continuity_B_hosted_and_application_frame_never_rediscovered", () => {
            foreach (var target in new[] { A with { ClassName = "ApplicationFrameWindow" }, A with { ExecutablePath = @"C:\Windows\ApplicationFrameHost.exe" },
                A with { HostedContent = new("package!app", "CoreWindow", 505, 5005, 555, @"C:\Apps\Content.exe") } }) {
                bool enumerated = false;
                Reject(() => WindowsWindowDiscovery.Resolve(target, _ => null, (_, _) => { enumerated = true; return new[] { target }; }, default));
                Check(enumerated == (WindowsPackageIdentity.Id(target) != null), "Package inventory must only classify rescue, never silently rebind.");
            }
        });
        test("continuity_B_identity_race_and_unreadable_inventory_stop", () => {
            var candidate = A with { Handle = 303 };
            Reject(() => WindowsWindowDiscovery.Resolve(A, h => h == 303 ? candidate with { ProcessStartTicks = 999 } : null, (_, _) => new[] { candidate }, default));
            Reject(() => WindowsWindowDiscovery.Resolve(A, _ => null, (_, _) => throw new WindowsObservationUnknownException("unreadable plausible twin"), default));
        });
        test("continuity_B_reused_hwnd_process_identity_requires_rediscovery", () => {
            var replacement = A with { ProcessId = 9009, ProcessStartTicks = 999 };
            var correct = A with { Handle = 303, ProcessId = 3003, ProcessStartTicks = 333 };
            var chosen = WindowsWindowDiscovery.Resolve(A, h => h == A.Handle ? replacement : correct, (_, _) => new[] { correct }, default);
            Check(chosen == correct, "Reused handle's new process inherited the old binding.");
        });
        test("continuity_B_old_v1_to_v4_load_derive_recipe_without_writing", () => {
            for (int version = 1; version <= 4; version++) {
                var draft = new WindowsDraft(); RecordFixture(draft, A, Element());
                var doc = JsonSerializer.SerializeToNode(new { Version = version, Macros = new[] { draft.Definition() } })!.AsObject();
                doc["Macros"]![0]!["Target"]!.AsObject().Remove("Rediscovery");
                string path = Profile(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, doc.ToJsonString());
                byte[] bytes = File.ReadAllBytes(path); var store = new WindowsMacroStore(path);
                Check(store.Error == null && store.Definitions.Single().Target.Rediscovery.ExecutableName == "A.exe", "Legacy format failed.");
                Check(bytes.SequenceEqual(File.ReadAllBytes(path)), "Read migrated disk silently.");
            }
        });
        test("continuity_C_document_scoped_unique_duplicate_absent", () => {
            foreach (int count in new[] { 0, 1, 2 }) {
                var doc = new FakeNode("Document", Origin: web.WebHost!, Children: Enumerable.Range(0, count).Select(i => new FakeNode("Button", "go", "Devam")).ToArray());
                var root = new FakeNode("Window", Children: new[] { new FakeNode("Button", "go", "Devam"), doc });
                var found = WindowsScopedSearch.Find(root, web, Find, d => d.Origin, default);
                Check(found.Count == count, "Query escaped Document scope or lost duplicates.");
                Check(WindowsObservation.Summarize(found.Count, 0) == (count == 0 ? WindowsObservation.SelectorState.Absent : count == 1 ? WindowsObservation.SelectorState.Present : WindowsObservation.SelectorState.Ambiguous), "Wrong cardinality.");
            }
        });
        test("continuity_C_document_origin_duplicate_and_unreadable_refused", () => {
            var doc = new FakeNode("Document", Origin: web.WebHost!);
            var wrong = doc with { Origin = "https://other.test" };
            Check(WindowsScopedSearch.Find(new FakeNode("Window", Children: new[] { wrong }), web, Find, d => d.Origin, default).Count == 0, "Wrong origin used.");
            // Nested same-origin Documents (frames) are all searched; every candidate reaches the caller's ambiguity check.
            var hit = new FakeNode("Button", "go", "Devam");
            var both = WindowsScopedSearch.Find(new FakeNode("Window", Children: new[] { doc with { Children = new[] { hit } }, doc with { Children = new[] { hit } } }), web, Find, d => d.Origin, default);
            Check(both.Count == 2, "Same-origin documents hid a candidate from the ambiguity check.");
            Reject(() => WindowsScopedSearch.Find(new FakeNode("Window", Children: new[] { doc }), web, Find, d => throw new WindowsObservationUnknownException("origin unreadable"), default));
        });
        test("continuity_C_large_5000_node_tree_and_depth_64_query", () => {
            var target = new FakeNode("Button", "go", "Devam"); var branch = target;
            for (int i = 0; i < 60; i++) branch = new("Group", Children: new[] { branch });
            var children = Enumerable.Range(0, 5000).Select(i => new FakeNode("Group", i.ToString())).Append(branch).ToArray();
            var document = new FakeNode("Document", Origin: web.WebHost!, Children: children);
            var root = new FakeNode("Window", Children: new[] { document }); var calls = new List<WindowsScopedSearch.Query>();
            var found = WindowsScopedSearch.Find(root, web, (r, q) => { calls.Add(q); return Find(r, q); }, d => d.Origin, default);
            Check(found.Single() == target && calls.Count == 2 && calls[1].AutomationId == "go" && WindowsScopedSearch.MaximumDepth >= 64, "Large scoped query regressed to bounded full walk.");
        });
        test("continuity_C_desktop_stable_id_and_web_name_query", () => {
            Check(WindowsScopedSearch.Conditional(Selector())
                && WindowsScopedSearch.Conditional(Selector() with { AutomationId = "" })
                && !WindowsScopedSearch.Conditional(Selector() with { AutomationId = "", ControlType = "" }),
                "Desktop search plan incorrect.");
            var selected = web with { AutomationId = "generated:123", Name = "Devam" };
            var target = new FakeNode("Button", "changed:456", "Devam");
            var root = new FakeNode("Window", Children: new[] { new FakeNode("Document", Origin: web.WebHost!, Children: new[] { target }) });
            Check(WindowsScopedSearch.Find(root, selected, Find, d => d.Origin, default).Single() == target, "Unstable web id not replaced by semantic name.");
        });
        test("continuity_C_web_tab_guard_only_inside_ancestor_container", () => {
            var tab = new WindowsSelectorPart("tab", "TabItem", "", "Belge");
            var recorded = web with { SelectedTabs = new() { tab }, SelectedTabRuntimeIds = new() { "old-tab" } };
            var entries = new[] { new WindowsTabContext.Entry(tab, "new-tab", "0/tabs", true) };
            Check(WindowsTabContext.Matches(recorded, entries, "0/document/button"), "Unrelated web tab blocked action.");
            Check(!WindowsTabContext.Matches(recorded, entries, "0/tabs/pane/button"), "Changed owning tab was ignored.");
            Check(!WindowsTabContext.Matches(recorded with { Web = false, FrameworkId = "Win32" }, entries, "0/document/button"), "Desktop document guard was broadened.");
            // Chromium's own toolbar/tab strip acts on the current tab; its tab names change continuously.
            Check(WindowsTabContext.Matches(recorded with { Web = false, FrameworkId = "Chrome" }, entries, "0/tabs/pane/button"), "Browser toolbar was tab-guarded.");
        });
        test("continuity_C_ancestry_semantics_and_unknown_twin_preserved", () => {
            var anchor = new WindowsSelectorPart("form", "Group", "", "Form"); var expected = web with { WebAnchors = new[] { anchor } };
            Check(!WindowsSelectorMatching.Element(expected, web), "Missing recorded ancestor accepted.");
            var state = WindowsObservation.Classify(() => A.ProcessId, A.ProcessId, () => "Button", "Button", () => "go", "go",
                () => throw new WindowsObservationUnknownException("ancestor unreadable"), true);
            Check(state == WindowsObservation.NodeVerdict.Possible && WindowsObservation.Summarize(1, 1) == WindowsObservation.SelectorState.Unknown, "Unknown twin produced false uniqueness.");
        });
        test("continuity_D_only_chromium_native_request_and_fill_wait", () => {
            var native = new WakeNative(); int reads = 0;
            ChromiumAccessibility.Wake((IntPtr)1, "Notepad", native, _ => throw new InvalidOperationException("Must not read"), default);
            Check(native.Requests == 0 && native.Enumerations == 0, "Desktop target received wake.");
            ChromiumAccessibility.Wake((IntPtr)1, "Chrome_WidgetWin_1", native, _ => ++reads < 2 ? 0 : 5, default);
            Check(native.Requests == 2 && reads == 2, "Chromium wake or populated document wait missing.");
        });
        test("continuity_D_cancel_and_short_budget_do_not_wait_forever", () => {
            using var cancel = new CancellationTokenSource(); cancel.Cancel(); bool cancelled = false;
            try { ChromiumAccessibility.Wake((IntPtr)1, "Chrome_WidgetWin_0", new WakeNative(), _ => 0, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            var timer = System.Diagnostics.Stopwatch.StartNew(); ChromiumAccessibility.Wake((IntPtr)1, "Chrome_WidgetWin_0", new WakeNative(), _ => 0, default, 100);
            Check(cancelled && timer.ElapsedMilliseconds < 600, "Wake ignored cancellation/budget.");
        });
        test("continuity_E_two_apps_sections_persist_v5_and_roundtrip_mapping", () => {
            var draft = TwoApps(); Check(draft.Steps.Count == 3 && draft.Ready && draft.Steps[1].WindowSection && draft.RecordingTarget == B, "Missing application section.");
            Check(WindowsDraft.Label(draft.Steps[1], 1).Contains("Switched app"), "Section marker hidden.");
            string path = Profile(); new WindowsMacroStore(path).Save(draft.Definition());
            var store = new WindowsMacroStore(path); var copy = store.Definitions.Single();
            Check(store.Error == null && copy.Steps[1].WindowSection && JsonNode.Parse(File.ReadAllText(path))!["Version"]!.GetValue<int>() == 5, "v5 section roundtrip failed.");
            Check(AutomationMapping.ToWindows(AutomationMapping.FromWindows(copy)).Steps[1].WindowSection, "Common mapping lost section flag.");
        });
        test("continuity_E_each_section_own_rediscovered_target_and_return", () => {
            var draft = TwoApps(); RecordFixture(draft, A, Element()); var driver = new Driver();
            driver.Windows.Add(A with { Handle = 303, ProcessStartTicks = 333 }); driver.Windows.Add(B with { Handle = 404, ProcessStartTicks = 444 });
            var result = Run(driver, draft.Definition());
            Check(result.Status == WindowsRunStatus.Verified && result.Steps.Count == 5 && driver.Calls.Select(c => c.Target.Handle).SequenceEqual(new long[] { 303, 404, 303 }), "Section target routing incorrect.");
            Check(driver.Calls.All(c => c.Step.Element.RuntimeId.Length == 0) && driver.Discoveries == 3, "Stale IDs or missing section discovery.");
        });
        test("continuity_E_deleted_reordered_marker_and_missing_target_zero_fallback", () => {
            foreach (bool remove in new[] { true, false }) {
                var draft = TwoApps(); draft.Select(remove ? 1 : 2); if (remove) draft.RemoveSelected(); else draft.MoveSelected(-1);
                var driver = new Driver(); driver.Windows.Add(A); driver.Windows.Add(B);
                var result = Run(driver, draft.Definition()); Check(!draft.Ready && result.Status == WindowsRunStatus.Failed && driver.Calls.Count == 0, "Broken sequence sent an action.");
            }
            var missing = new Driver(); missing.Windows.Add(A);
            var stopped = Run(missing, TwoApps().Definition());
            Check(stopped.Status == WindowsRunStatus.Failed && stopped.Steps.Count == 2 && missing.Calls.Count == 1 && stopped.Message.Contains("B.exe"), "Missing section fell back or lost reason.");
        });
        test("continuity_E_old_single_window_pin_and_midrun_loss_no_reselection", () => {
            var draft = new WindowsDraft(); RecordFixture(draft, A, Element()); RecordFixture(draft, A, Element());
            var driver = new Driver(); driver.Windows.Add(A); var result = Run(driver, draft.Definition());
            Check(result.Status == WindowsRunStatus.Verified && driver.Calls.Count == 2 && driver.Inventories == 0 && driver.Calls.All(c => c.Target == A && c.Step.Element.RuntimeId.Length > 0), "Old single-window behavior changed.");
            var lost = new Driver(); lost.Windows.Add(A); lost.AfterFirst = () => { lost.Windows.Clear(); lost.Windows.Add(A with { Handle = 303 }); };
            var stopped = Run(lost, draft.Definition());
            Check(stopped.Status == WindowsRunStatus.Failed && lost.Calls.Count == 1 && lost.Discoveries == 1, "Mid-section target switched.");
        });
        test("continuity_E_future_window_after_app_switch_and_invalid_section_rejected", () => {
            var draft = TwoApps(); NewWindowFixture(draft, B with { Handle = 303, Title = "B ikinci" }, Element());
            Check(draft.Ready && !draft.Steps[3].WindowSection, "Existing future-window flow cannot follow an application section.");
            var corrupt = TwoApps().Definition(); corrupt.Steps[0] = corrupt.Steps[0] with { WindowSection = true };
            Reject(() => WindowsMacroStore.Validate(corrupt));
            corrupt = TwoApps().Definition();
            corrupt.Steps[1] = corrupt.Steps[1] with { NewWindow = B with { HostedContent = new("", "CoreWindow", 505, 5005, 555, @"C:\Apps\Content.exe") } };
            Reject(() => WindowsMacroStore.Validate(corrupt));
        });
        test("continuity_F_diagnostic_notice_hidden_only_30_second_limit", () => {
            var notice = new DiagnosticModeNotice();
            Check(!notice.ShouldShow(false, true, 0) && !notice.ShouldShow(true, false, 0), "Notification escaped diagnostic/hidden gate.");
            Check(notice.ShouldShow(true, true, 0) && !notice.ShouldShow(true, true, 29999) && notice.ShouldShow(true, true, 30000), "30 second rate limit incorrect.");
            Check(DiagnosticModeNotice.Message.Contains("Switch to Command mode"), "No actionable notice.");
        });
        test("continuity_trace_new_decisions_and_written_text_privacy", () => {
            string traceFolder = Path.Combine(folder, "continuity-trace");
            MacroTrace.Configure(traceFolder);
            try {
                MacroTrace.ProtectStep(WindowsStepKind.SetText, "continuity-private-value-7163");
                WindowsWindowDiscovery.Resolve(A, _ => A, (_, _) => new[] { A }, default);
                Reject(() => WindowsWindowDiscovery.Resolve(A, _ => null, (_, _) => Array.Empty<WindowsWindowTarget>(), default));
                var root = new FakeNode("Window", Children: new[] { new FakeNode("Document", Origin: web.WebHost!, Children: new[] { new FakeNode("Button", "go", "Devam") }) });
                WindowsScopedSearch.Find(root, web, Find, d => d.Origin, default);
                ChromiumAccessibility.Wake((IntPtr)1, "Chrome_WidgetWin_1", new WakeNative(), _ => 3, default);
                Reject(() => new WindowsDraft().Record(A, Element(web with { AutomationId = "", Name = "" })));
                MacroTrace.Flush();
                var lines = Directory.GetFiles(traceFolder, "*.jsonl").SelectMany(File.ReadAllLines).ToArray();
                var stages = lines.Select(line => JsonDocument.Parse(line)).Select(doc => { using (doc) return doc.RootElement.GetProperty("stage").GetString(); }).ToHashSet();
                Check(new[] { "rediscovery.begin", "rediscovery.live", "rediscovery", "rediscovery.refused", "search.document", "search.scoped", "accessibility.wake", "record.refused" }.All(stages.Contains), "A new decision was absent from MacroTrace.");
                Check(!string.Join("\n", lines).Contains("continuity-private-value-7163"), "Written text leaked into diagnostics.");
            }
            finally { MacroTrace.Shutdown(); }
        });
    }
}
