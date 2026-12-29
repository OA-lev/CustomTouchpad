using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomTouchpad;

// Pure rules and injected MTA driver; no real app, input, hook or production settings.
internal static class WindowsScopeVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static void Reject(Action action, string contains)
    {
        try { action(); } catch (InvalidDataException ex) { Check(ex.Message.Contains(contains), ex.Message); return; }
        throw new InvalidOperationException("Expected validation refusal: " + contains);
    }
    private static readonly WindowsSelectorPart Before = new("", "TabItem", "", "Yeni Metin Belgesi.txt. Değiştirilmedi.");
    private static readonly WindowsSelectorPart After = Before with { Name = "Yeni Metin Belgesi.txt. Değiştirildi." };
    private static WindowsExtraWindow Extra(WindowsSelectorPart? part = null) => new("Ek pencere", new() { part ?? After }, "2026-11-21T12:00:00.0000000+03:00");
    private static WindowsMacroDefinition Plan()
    {
        var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
        plan.Steps[0] = plan.Steps[0] with { Element = plan.Steps[0].Element with {
            SelectedTabs = new() { Before }, SelectedTabRuntimeIds = new() { "recorded-tab" } } };
        return plan;
    }
    private static IReadOnlyList<WindowsTabContext.Entry> Tabs(WindowsSelectorPart part, string id = "observed-tab")
        => new[] { new WindowsTabContext.Entry(part, id, "0/tabs", true) };
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery
    {
        internal readonly List<WindowsWindowTarget> Windows = new();
        internal WindowsSelectorPart Selected = After;
        internal WindowsWindowTarget? ChangedIdentity;
        internal int Sent, Calls;
        internal bool Complete = true;
        internal WindowsMacroStep? LastStep;
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
        {
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "Discovery left MTA.");
            token.ThrowIfCancellationRequested();
            return WindowsWindowDiscovery.Resolve(recorded, h => Windows.SingleOrDefault(w => w.Handle == h),
                (_, _) => { if (!Complete) throw new WindowsOperationException("Pencere araması tamamlanamadı."); return Windows.ToArray(); }, token, requireSingle);
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop.");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => new(target, Array.Empty<WindowsElementInfo>(), "fixture");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            Calls++; LastStep = step; token.ThrowIfCancellationRequested();
            var live = ChangedIdentity ?? Windows.Single(w => w.Handle == target.Handle);
            if (!WindowsDraft.SameTarget(target, live) || target.ClassName != live.ClassName) throw new WindowsOperationException("Pencere kimliği değişti.");
            var actual = step.Element with { WebHost = "https://other.test" };
            if (step.Element.Web && !WindowsSelectorMatching.Element(step.Element, actual)) throw new WindowsOperationException("Web origin değişti.");
            if (!WindowsTabContext.Guard(step.Element, Tabs(Selected), "0/menu")) throw WindowsTabContext.Mismatch(live.Title, new[] { Selected });
            Sent++; return new(true, "Fixture action verified", true);
        }
        public WindowsLocateResult Locate(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            LastStep = step;
            if (!WindowsTabContext.Guard(step.Element, Tabs(Selected), "0/menu")) throw WindowsTabContext.Mismatch(target.Title, new[] { Selected });
            return WindowsLocate.Result(1, new[] { new WindowsLocateItem(new Rectangle(1, 1, 10, 10), "Button", "fixture") });
        }
        public WindowsElementInfo DescribeAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            LastStep = step;
            if (!WindowsTabContext.Guard(step.Element, Tabs(Selected), "0/menu")) throw WindowsTabContext.Mismatch(target.Title, new[] { Selected });
            return new("fixture", null, 0, "fixture", "Button", step.Element, Rectangle.Empty, false, false, "fixture");
        }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string root = Path.Combine(folder, "scope"); Directory.CreateDirectory(root);
        string Profile() => Path.Combine(root, Guid.NewGuid().ToString("N"), "windows.json");
        Driver Fixture(WindowsMacroDefinition p) { var driver = new Driver(); driver.Windows.Add(p.Target with { Handle = p.Target.Handle + 100, ProcessId = p.Target.ProcessId + 1, ProcessStartTicks = p.Target.ProcessStartTicks + 1 }); return driver; }
        WindowsRunResult Run(Driver driver, WindowsMacroDefinition p, bool allowed = true) {
            using var service = new WindowsMacroService(Profile(), () => driver, () => allowed);
            return service.RunAsync(p).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        test("scope_default_json_shape_and_run_options_not_persisted", () => {
            var p = Plan(); string json = JsonSerializer.Serialize(p);
            Check(p.WindowScope == WindowsWindowScope.OnlyListed && p.ExtraWindows.Count == 0 && !json.Contains("WindowScope") && !json.Contains("ExtraWindows") && !json.Contains("TabGuard"), "Default JSON changed.");
            p.Steps[0] = p.Steps[0] with { Element = p.Steps[0].Element with { TabGuard = new(WindowsWindowScope.CurrentDocument, new[] { Extra() }) } };
            Check(!JsonSerializer.Serialize(p).Contains("TabGuard") && WindowsMacroStore.Clone(p).Steps[0].Element.TabGuard == null, "Run options leaked into profile.");
            string path = Profile(); new WindowsMacroStore(path).Save(p);
            Check(JsonNode.Parse(File.ReadAllBytes(path))!["Version"]!.GetValue<int>() == 5, "Schema changed.");
        });
        for (int version = 1; version <= 5; version++) {
            int v = version;
            test("scope_legacy_v" + v + "_read_does_not_write", () => {
                string path = Profile(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var macro = JsonSerializer.SerializeToNode(Plan())!;
                if (v < 3) macro["Trigger"] = "";
                var doc = new JsonObject { ["Version"] = v, ["Macros"] = new JsonArray(macro) };
                File.WriteAllText(path, doc.ToJsonString()); byte[] before = File.ReadAllBytes(path);
                var store = new WindowsMacroStore(path);
                Check(store.Error == null && store.Definitions.Single().WindowScope == WindowsWindowScope.OnlyListed && store.Definitions.Single().ExtraWindows.Count == 0, store.Error ?? "Legacy defaults lost.");
                Check(before.SequenceEqual(File.ReadAllBytes(path)) && !File.Exists(path + ".bak"), "Read wrote profile.");
            });
        }
        test("scope_current_document_21_november_rebound_action_runs", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument; var driver = Fixture(p);
            var result = Run(driver, p);
            Check(result.Status == WindowsRunStatus.Verified && driver.Sent == 1 && driver.LastStep!.Element.SelectedTabRuntimeIds.Count == 0
                && driver.LastStep.Element.TabGuard?.Scope == WindowsWindowScope.CurrentDocument, result.Message);
            Check(p.Steps[0].Element.SelectedTabRuntimeIds.Single() == "recorded-tab", "Source mutated by run.");
        });
        test("scope_only_listed_21_november_tab_identity_result", () => {
            var p = Plan(); var driver = Fixture(p); var result = Run(driver, p);
            Check(result.Status == WindowsRunStatus.Failed && result.IdentityMismatch == IdentityMismatch.Tab
                && result.Steps.Single().IdentityMismatch == IdentityMismatch.Tab && result.Observation?.SelectedTabs.Single() == After
                && result.Observation.WindowTitle == driver.Windows.Single().Title && driver.Sent == 0 && driver.Calls == 1, result.Message);
        });
        test("scope_only_listed_recorded_passes", () => {
            var p = Plan(); var driver = Fixture(p); driver.Selected = Before;
            Check(Run(driver, p).Status == WindowsRunStatus.Verified && driver.Sent == 1, "Recorded tab refused.");
        });
        test("scope_only_listed_extra_passes_and_uses_part_rule", () => {
            var p = Plan(); p.ExtraWindows.Add(Extra(After with { AutomationId = "stable-doc" }));
            var driver = Fixture(p); driver.Selected = After with { AutomationId = "stable-doc", Name = "Başlık değişti" };
            Check(Run(driver, p).Status == WindowsRunStatus.Verified && driver.Sent == 1, "Extra did not use Part matching.");
        });
        test("scope_common_api_preserves_tab_failure", () => {
            var p = Plan(); var driver = Fixture(p);
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            var result = service.RunAsync(AutomationMapping.FromWindows(p)).GetAwaiter().GetResult();
            Check(result.IdentityMismatch == IdentityMismatch.Tab && result.Steps.Single().Observation?.SelectedTabs.Single() == After, "Common result lost identity.");
        });
        foreach (var scope in Enum.GetValues<WindowsWindowScope>()) {
            var mode = scope;
            test("scope_missing_window_" + mode, () => {
                var p = Plan(); p.WindowScope = mode; var driver = new Driver(); var result = Run(driver, p);
                Check(result.IdentityMismatch == IdentityMismatch.WindowMissing && result.Steps.Single().IdentityMismatch == IdentityMismatch.WindowMissing
                    && driver.Calls == 0 && driver.Sent == 0, result.Message);
            });
            test("scope_ambiguous_window_refused_" + mode, () => {
                var p = Plan(); p.WindowScope = mode; var driver = Fixture(p);
                driver.Windows[0] = driver.Windows[0] with { Title = "A" }; driver.Windows.Add(driver.Windows[0] with { Handle = 9999, Title = "B" });
                var result = Run(driver, p); Check(result.Status == WindowsRunStatus.Failed && result.IdentityMismatch == IdentityMismatch.Ambiguous && driver.Sent == 0, result.Message);
            });
            test("scope_incomplete_inventory_refused_" + mode, () => {
                var p = Plan(); p.WindowScope = mode; var driver = Fixture(p); driver.Complete = false;
                var result = Run(driver, p); Check(result.Status == WindowsRunStatus.Failed && result.IdentityMismatch == IdentityMismatch.None && driver.Sent == 0, result.Message);
            });
        }
        test("scope_current_document_retains_all_window_identity_fields", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument;
            var baseDriver = Fixture(p); var live = baseDriver.Windows.Single();
            foreach (var changed in new[] { live with { Handle = 999 }, live with { ProcessId = 999 }, live with { ProcessStartTicks = 999 }, live with { ExecutablePath = @"C:\Other\app.exe" }, live with { ClassName = "OtherFrame" } }) {
                var driver = Fixture(p); driver.ChangedIdentity = changed;
                var result = Run(driver, p); Check(result.Status == WindowsRunStatus.Failed && driver.Sent == 0, "Window identity relaxed.");
            }
        });
        test("scope_current_document_retains_web_origin_and_scoped_tab", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument;
            var web = p.Steps[0].Element with { Web = true, FrameworkId = "Chrome", WebHost = "https://fixture.test", Ancestors = new(), ClassName = "" };
            p.Steps[0] = p.Steps[0] with { Element = web }; var driver = Fixture(p);
            Check(Run(driver, p).Status == WindowsRunStatus.Failed && driver.Sent == 0, "Web origin bypassed.");
            web = web with { TabGuard = new(WindowsWindowScope.CurrentDocument, new[] { Extra() }) };
            Check(!WindowsTabContext.Guard(web, Tabs(After), "0/tabs/content"), "CurrentDocument bypassed web tab ownership.");
            Check(WindowsObservation.Summarize(2, 0) == WindowsObservation.SelectorState.Ambiguous
                && WindowsObservation.Summarize(1, 1) == WindowsObservation.SelectorState.Unknown, "Uniqueness relaxed.");
        });
        test("scope_command_gate_blocks_current_document", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument; var driver = Fixture(p);
            Check(Run(driver, p, false).Status == WindowsRunStatus.Cancelled && driver.Calls == 0, "Command gate bypassed.");
        });
        test("scope_store_copy_mapping_drafts_and_restore", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument; p.ExtraWindows.Add(Extra());
            string path = Profile(); var store = new WindowsMacroStore(path); store.Save(p);
            var copies = new[] { store.Definitions.Single(), WindowsMacroStore.Clone(p), AutomationMapping.ToWindows(AutomationMapping.Copy(AutomationMapping.FromWindows(p))) };
            foreach (var copy in copies) { Check(copy.WindowScope == p.WindowScope && copy.ExtraWindows.Single().SelectedTabs.Single() == After, "Fields lost."); copy.ExtraWindows[0].SelectedTabs.Clear(); }
            Check(p.ExtraWindows[0].SelectedTabs.Count == 1 && new WindowsMacroStore(path).Definitions.Single().ExtraWindows[0].SelectedTabs.Count == 1, "Shared mutable copy.");
            var draft = new WindowsDraft(); draft.Load(p); draft.SetName("Dirty"); draft.New(); draft.RestorePrevious();
            Check(draft.WindowScope == p.WindowScope && draft.ExtraWindows.Single().SelectedTabs.Single() == After, "Windows restore lost scope.");
            draft.RemoveExtraWindow(0); draft.SetWindowScope(WindowsWindowScope.OnlyListed); Check(draft.Definition().ExtraWindows.Count == 0, "Windows edits lost.");
            var common = new AutomationDraft(); common.Load(AutomationMapping.FromWindows(p)); common.SetName("Dirty"); common.New(AutomationTechnology.Windows); common.RestorePrevious();
            Check(common.WindowScope == p.WindowScope && common.ExtraWindows.Count == 1, "Common restore lost scope.");
            common.RemoveExtraWindow(0); common.SetWindowScope(WindowsWindowScope.OnlyListed); common.AddExtraWindow(Extra());
            Check(common.Definition().ExtraWindows.Count == 1 && common.Dirty, "Common editing failed.");
            var single = WindowsCalibration.Single(p, 0, p.Steps[0]);
            Check(single.WindowScope == p.WindowScope && single.ExtraWindows.Single().SelectedTabs.Single() == After, "Trial conversion lost scope.");
        });
        test("scope_locate_and_trial_read_receive_run_options", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument; var driver = Fixture(p);
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            Check(service.LocateAsync(p, 0).GetAwaiter().GetResult().Status == WindowsLocateStatus.Found
                && driver.LastStep!.Element.TabGuard?.Scope == WindowsWindowScope.CurrentDocument && driver.Sent == 0, "Locate scope missing.");
            var step = p.Steps[0] with { Element = p.Steps[0].Element with { TabGuard = new(p.WindowScope, p.ExtraWindows) } };
            service.InspectStepAsync(p.Target, step).GetAwaiter().GetResult();
            Check(driver.LastStep!.Element.TabGuard?.Scope == WindowsWindowScope.CurrentDocument && driver.Sent == 0, "Trial read scope missing.");
        });
        test("scope_extra_limits_and_explicit_turkish_validation", () => {
            var p = Plan(); p.ExtraWindows = Enumerable.Range(0, 16).Select(_ => Extra()).ToList(); WindowsMacroStore.Validate(p);
            p.ExtraWindows.Add(Extra()); Reject(() => WindowsMacroStore.Validate(p), "16");
            p.ExtraWindows = new() { Extra() with { Title = new string('ğ', 2048), SelectedTabs = Enumerable.Repeat(After, 32).ToList() } }; WindowsMacroStore.Validate(p);
            p.ExtraWindows = new() { Extra() with { Title = new string('x', 2049) } }; Reject(() => WindowsMacroStore.Validate(p), "başlığı");
            p.ExtraWindows = new() { Extra() with { SelectedTabs = Enumerable.Repeat(After, 33).ToList() } }; Reject(() => WindowsMacroStore.Validate(p), "sekme");
            p.ExtraWindows = new() { Extra() with { AddedAt = "21.11.2026" } }; Reject(() => WindowsMacroStore.Validate(p), "ISO");
            p.ExtraWindows = new() { Extra() with { SelectedTabs = new() { After with { Name = new string('x', 2049) } } } }; Reject(() => WindowsMacroStore.Validate(p), "sekme");
            p.ExtraWindows = null!; Reject(() => new WindowsMacroStore(Profile()).Save(p), "kapsamı");
            var common = AutomationMapping.FromWindows(Plan()); common.ExtraWindows = null!; Reject(() => AutomationMacroStore.Validate(common), "kapsamı");
            p = Plan(); p.WindowScope = (WindowsWindowScope)999; Reject(() => WindowsMacroStore.Validate(p), "kapsamı");
        });
        test("scope_capture_same_app_recipe_and_refuse_other_app", () => {
            var p = Plan();
            WindowsInspection Inspection(WindowsWindowTarget t) => new(t, new[] { new WindowsElementInfo("0", null, 0, t.Title, "Window",
                new("root", "", "Window", t.ClassName, t.Title) { SelectedTabs = new() { After } }, Rectangle.Empty, false, false, "") }, "");
            Check(WindowsScopeRules.Capture(p.Target, Inspection(p.Target with { Handle = 999, Title = "Başka belge" })).SelectedTabs.Single() == After, "Same app refused.");
            foreach (var other in new[] { p.Target with { ExecutablePath = @"C:\Applications\Other.exe" }, p.Target with { ExecutablePath = @"C:\Elsewhere\Example.exe" }, p.Target with { ClassName = "OtherFrame" } }) {
                bool refused = false; try { WindowsScopeRules.Capture(p.Target, Inspection(other)); } catch (InvalidOperationException) { refused = true; }
                Check(refused, "Other app accepted.");
            }
            var versioned = p.Target with { ExecutablePath = @"C:\App\app-1.0.0\Example.exe" };
            Check(WindowsScopeRules.SameApplication(versioned, versioned with { ExecutablePath = @"C:\App\app-2.0.0\Example.exe" }), "Recipe root not used.");
        });
        test("scope_run_begin_and_all_guard_decisions_use_privacy_filter", () => {
            string log = Path.Combine(root, "trace"); MacroTrace.Configure(log);
            try {
                var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument; p.Steps[0] = p.Steps[0] with { Kind = WindowsStepKind.WaitForText, Text = "private-scope-token" };
                var driver = Fixture(p); driver.Selected = After with { Name = "private-scope-token" }; Run(driver, p);
                var selector = p.Steps[0].Element with { SelectedTabRuntimeIds = new() };
                WindowsTabContext.Guard(selector, Tabs(Before), "0/menu");
                WindowsTabContext.Guard(selector with { TabGuard = new(WindowsWindowScope.OnlyListed, new[] { Extra() }) }, Tabs(After), "0/menu");
                WindowsTabContext.Guard(selector, Tabs(After), "0/menu");
                var draft = new WindowsDraft(); draft.Load(Plan()); draft.SetWindowScope(WindowsWindowScope.CurrentDocument); draft.AddExtraWindow(Extra()); draft.RemoveExtraWindow(0);
                MacroTrace.Flush();
                string text = string.Join("\n", Directory.GetFiles(log, "gunluk-*.jsonl").Select(File.ReadAllText));
                Check(!text.Contains("private-scope-token"), "Secret leaked.");
                var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToArray();
                Check(rows.Any(r => r["stage"]?.ToString() == "run.begin" && r["data"]?["windowScope"]?.ToString() == "CurrentDocument"), "Run scope missing.");
                var decisions = rows.Where(r => r["stage"]?.ToString() == "tab.guard").Select(r => r["data"]?["decision"]?.ToString()).ToArray();
                Check(new[] { "skipped", "matched-recorded", "matched-extra", "mismatch" }.All(decisions.Contains), "Guard decision missing.");
                Check(new[] { "windowScope.changed", "window.added", "window.removed" }.All(stage => rows.Any(r => r["area"]?.ToString() == "editor" && r["stage"]?.ToString() == stage)), "Editor events missing.");
            } finally { MacroTrace.Shutdown(); }
        });
    }
}
