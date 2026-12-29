using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

// Pure identity rules, isolated stores, injected provider and offscreen editor controls only.
internal static class WindowsDocumentVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static string Finger(string url) => WindowsSelectorMatching.WebDocumentFingerprint(url)!;
    private static WindowsElementSelector Web(string? document) => new("runtime", "field", "Edit", "", "field") {
        Web = true, FrameworkId = "Chrome", WebHost = "https://example.test", WebDocument = document };
    private static WindowsExtraWindow Extra(string name = "extra", string? document = null) => new(name, new(), "2026-11-21T12:00:00.0000000+03:00") { WebDocument = document };
    private static WindowsMacroDefinition Plan(string? document = null) {
        var p = WindowsVerification.Plan(WindowsStepKind.SetText);
        p.Steps[0] = p.Steps[0] with { Element = Web(document) }; return p;
    }
    private sealed class Driver : IWindowsDriver
    {
        internal string? Document;
        internal int Sent;
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (!WindowsTabContext.Guard(step.Element, Array.Empty<WindowsTabContext.Entry>(), "0/field", Document))
                throw WindowsTabContext.Mismatch(target.Title, Array.Empty<WindowsSelectorPart>());
            Sent++; return new(true, "fixture", true);
        }
        public void Dispose() { }
    }
    private sealed class RescueHost : IWindowsRescueHost
    {
        private readonly WindowsMacroStore _store;
        internal WindowsInspection Snapshot;
        internal AutomationMacroDefinition? Temporary;
        internal RescueHost(WindowsMacroStore store, WindowsInspection snapshot) { _store = store; Snapshot = snapshot; }
        public bool CanContinue => true;
        public Task<int> AskAsync(string question, string[] answers, CancellationToken token) => Task.FromResult(0);
        public Task<IntPtr> PickAsync(CancellationToken token) => Task.FromResult((IntPtr)Snapshot.Target.Handle);
        public Task<WindowsInspection> ReadAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token) => Task.FromResult(Snapshot);
        public Task<AutomationRunResult> RunAsync(AutomationMacroDefinition temporary, WindowsWindowTarget selected, CancellationToken token) {
            Temporary = temporary;
            return Task.FromResult(new AutomationRunResult(AutomationStatus.Verified, "fixture", Array.Empty<AutomationStepResult>()));
        }
        public void Save(AutomationMacroDefinition source, WindowsExtraWindow? extra, bool suppress = false) => _store.UpdateRescue(AutomationMapping.ToWindows(source), extra, suppress);
        public void Notify(string message) { }
    }
    private static WindowsInspection Snapshot(WindowsWindowTarget target, string? document) => new(target, new[] {
        new WindowsElementInfo("0", null, 0, target.Title, "Window", new("root", "", "Window", target.ClassName, target.Title), Rectangle.Empty, false, false, "fixture"),
        new WindowsElementInfo("0/1", "0", 1, "", "Document", Web(document) with { ControlType = "Document", Name = "" }, Rectangle.Empty, false, false, "fixture") }, "fixture");

    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string Profile() => Path.Combine(folder, "document", Guid.NewGuid().ToString("N"), "windows.json");
        string first = Finger("https://example.test/one"), second = Finger("https://example.test/two");
        foreach (var pair in new[] {
            ("https://USER:secret@EXAMPLE.test:443/A?q=one#frag", "https://example.test/A"),
            ("http://example.test:80/A?secret", "http://example.test/A#other"),
            ("file:///c:/Private/Test.html?secret#frag", "file:///C:/Private/Test.html"),
            ("https://example.test/a/../A", "https://example.test/A"),
            ("file://SERVER/share/A", "file://server/share/A") }) {
            var item = pair;
            test("document_normalize_" + item.Item1.Split(':')[0] + "_" + Array.IndexOf(new[] { pair }, pair) + "_" + item.Item2, () =>
                Check(Finger(item.Item1) == Finger(item.Item2), "Normalization differs"));
        }
        test("document_hash_exact_16_sha256", () => Check(first == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("https://example.test/one")))[..16], "Wrong digest"));
        test("document_file_hash_canonical_path_and_escaped_separators", () => {
            Check(Finger("file:///c:/Private/Test.html?q=secret#frag") == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("file:///C:/Private/Test.html")))[..16], "File canonical hash differs");
            Check(Finger("file:///C:/A%3FB") != Finger("file:///C:/A?B"), "Escaped path separator stripped");
        });
        test("document_path_case_port_scheme_distinguish", () => {
            foreach (string url in new[] { "https://example.test/One", "https://example.test:8443/one", "http://example.test/one", "https://other.test/one", "https://example.test/two" })
                Check(first != Finger(url), "Identity collapsed: " + url);
            Check(Finger("file:///C:/A") != Finger("file:///C:/a"), "File path case folded");
        });
        test("document_unreadable_or_unsupported_is_unknown", () => {
            foreach (string? url in new[] { null, "", "relative/path", "about:blank", "javascript:alert(1)" }) Check(WindowsSelectorMatching.WebDocumentFingerprint(url) == null, "Unknown became known");
        });
        test("document_json_trace_privacy_and_mapping", () => {
            const string raw = "https://user:privatepassword@example.test/private-sensitive-file?q=querysecret#fragmentsecret";
            var p = Plan(Finger(raw)); string json = JsonSerializer.Serialize(p), trace;
            MacroTrace.Configure(Path.Combine(folder, "document", "trace"));
            try {
                var summary = MacroTrace.Selector(p.Steps[0].Element);
                MacroTrace.Info("test", "document.privacy", "Fingerprint privacy", summary);
                MacroTrace.Flush(); trace = JsonSerializer.Serialize(summary) + File.ReadAllText(MacroTrace.CurrentFile!);
            } finally { MacroTrace.Shutdown(); }
            foreach (string secret in new[] { raw, "privatepassword", "private-sensitive-file", "querysecret", "fragmentsecret" })
                Check(!json.Contains(secret) && !trace.Contains(secret), "Raw document leaked");
            Check(json.Contains(p.Steps[0].Element.WebDocument!) && trace.Contains(p.Steps[0].Element.WebDocument!), "Digest missing");
            var round = AutomationMapping.ToWindows(AutomationMapping.Copy(AutomationMapping.FromWindows(p)));
            Check(round.Steps[0].Element.WebDocument == p.Steps[0].Element.WebDocument, "Mapping lost digest");
            string path = Profile(); new WindowsMacroStore(path).Save(p);
            Check(new WindowsMacroStore(path).Definitions.Single().Steps[0].Element.WebDocument == p.Steps[0].Element.WebDocument, "Store lost digest");
        });
        foreach (var scope in Enum.GetValues<WindowsWindowScope>()) {
            var mode = scope;
            foreach (var scenario in new[] { "same", "other", "extra", "legacy", "unreadable" }) {
                string name = scenario;
                test("document_run_" + mode + "_" + name, () => {
                    var p = Plan(name == "legacy" ? null : first); p.WindowScope = mode;
                    var driver = new Driver { Document = name == "unreadable" ? null : name == "other" || name == "extra" ? second : first };
                    if (name == "extra") p.ExtraWindows.Add(Extra(document: second));
                    using var service = new WindowsMacroService(Profile(), () => driver, () => true);
                    var result = service.RunAsync(p).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    bool allowed = mode == WindowsWindowScope.CurrentDocument || name is "same" or "extra";
                    Check(allowed ? result.Status == WindowsRunStatus.Verified && driver.Sent == 1
                        : result.Status == WindowsRunStatus.Failed && result.IdentityMismatch == IdentityMismatch.Tab && driver.Sent == 0, result.Message);
                    if (!allowed) Check(WindowsRescuePolicy.Eligible(AutomationMapping.FromWindows(p),
                        new(AutomationStatus.Failed, result.Message, Array.Empty<AutomationStepResult>()) { IdentityMismatch = result.IdentityMismatch },
                        new(true, true, false, false, false, false, false)), "Rescue unreachable");
                    if (mode == WindowsWindowScope.CurrentDocument) {
                        var selector = p.Steps[0].Element with { TabGuard = new(mode, p.ExtraWindows) };
                        Check(WindowsTabContext.WebDocumentDecision(selector, driver.Document) == "skipped", "CurrentDocument fingerprint checked");
                        Check(!WindowsRescuePolicy.Eligible(AutomationMapping.FromWindows(p),
                            new(AutomationStatus.Failed, "fixture", Array.Empty<AutomationStepResult>()) { IdentityMismatch = IdentityMismatch.Tab },
                            new(true, true, false, false, false, false, false)), "CurrentDocument rescue exception retained");
                    }
                });
            }
        }
        test("document_unscoped_keeps_origin_matching", () => {
            var p = Web(first); var actual = Web(second);
            Check(WindowsSelectorMatching.Element(p, actual) && WindowsTabContext.WebDocumentDecision(p, second) == "skipped"
                && WindowsTabContext.Guard(p, Array.Empty<WindowsTabContext.Entry>(), "0/field", second), "Unscoped changed");
            Check(!WindowsSelectorMatching.Element(p, actual with { WebHost = "https://other.test" }), "Origin relaxed");
        });
        test("document_browser_chrome_exception_unchanged", () => {
            var p = Web(null) with { Web = false, TabGuard = new(WindowsWindowScope.OnlyListed, Array.Empty<WindowsExtraWindow>()) };
            Check(WindowsTabContext.Guard(p, Array.Empty<WindowsTabContext.Entry>(), "0/toolbar"), "Browser chrome guarded as document");
        });
        test("document_matching_keeps_page_tab_ownership", () => {
            var p = Web(first) with { TabGuard = new(WindowsWindowScope.CurrentDocument, Array.Empty<WindowsExtraWindow>()), SelectedTabRuntimeIds = new() { "before" } };
            var tabs = new[] { new WindowsTabContext.Entry(new("", "TabItem", "", "after"), "after", "0/tabs", true) };
            Check(!WindowsTabContext.Guard(p, tabs, "0/tabs/field", first), "Page tabs relaxed");
        });
        test("document_search_refuses_before_element_lookup", () => {
            int elementQueries = 0;
            var selector = Web(first) with { TabGuard = new(WindowsWindowScope.OnlyListed, Array.Empty<WindowsExtraWindow>()) };
            IReadOnlyList<string> Find(string root, WindowsScopedSearch.Query query) { if (query.ControlType == "Document") return new[] { "doc" }; elementQueries++; return new[] { "field" }; }
            try { WindowsScopedSearch.Find("root", selector, Find, _ => "https://example.test", CancellationToken.None, _ => second); }
            catch (WindowsOperationException ex) { Check(ex.IdentityMismatch == IdentityMismatch.Tab && elementQueries == 0, "Wrong refusal"); return; }
            throw new InvalidOperationException("Wrong document searched");
        });
        test("document_search_extra_and_global", () => {
            IReadOnlyList<string> Find(string root, WindowsScopedSearch.Query query) => query.ControlType == "Document" ? new[] { "doc" } : new[] { "field" };
            var selector = Web(first) with { TabGuard = new(WindowsWindowScope.OnlyListed, new[] { Extra(document: second) }) };
            Check(WindowsScopedSearch.Find("root", selector, Find, _ => "https://example.test", CancellationToken.None, _ => second).Count == 1, "Extra refused");
            Check(WindowsScopedSearch.Find("root", selector with { TabGuard = null }, Find, _ => "https://example.test", CancellationToken.None, _ => second).Count == 1, "Global refused");
            var current = selector with { TabGuard = new(WindowsWindowScope.CurrentDocument, Array.Empty<WindowsExtraWindow>()) };
            Check(WindowsScopedSearch.Find("root", current, Find, _ => "https://example.test", CancellationToken.None,
                _ => throw new InvalidOperationException("CurrentDocument fingerprint reader called")).Count == 1, "CurrentDocument refused");
        });
        test("document_capture_and_rescue_persist_legacy_migration", () => {
            var p = Plan(); var store = new WindowsMacroStore(Profile()); store.Save(p);
            var host = new RescueHost(store, Snapshot(p.Target, second));
            WindowsRescueFlow.RunAsync(AutomationMapping.FromWindows(p), IdentityMismatch.Tab, host, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            var saved = new WindowsMacroStore(store.Path).Definitions.Single();
            Check(saved.ExtraWindows.Single().WebDocument == second && host.Temporary!.ExtraWindows.Single().WebDocument == second, "Rescue lost document");
            Check(WindowsTabContext.WebDocumentDecision(saved.Steps[0].Element with { TabGuard = new(saved.WindowScope, saved.ExtraWindows) }, second) == "matched-extra", "Migration still refuses");
        });
        test("document_capture_rejects_unknown_page", () => {
            var p = Plan(); try { WindowsScopeRules.Capture(p.Target, Snapshot(p.Target, null)); }
            catch (InvalidOperationException) { return; } throw new InvalidOperationException("Unknown page captured");
        });
        test("document_invalid_raw_fingerprint_rejected", () => {
            foreach (string raw in new[] { "https://example.test/private", "C:/private", "abc", new string('X', 16) }) {
                bool refused = false; try { WindowsMacroStore.Validate(Plan(raw)); } catch (InvalidDataException) { refused = true; }
                Check(refused, "Invalid selector fingerprint persisted");
                refused = false; try { WindowsScopeRules.Validate(WindowsWindowScope.OnlyListed, new[] { Extra(document: raw) }); } catch (InvalidDataException) { refused = true; }
                Check(refused, "Invalid extra fingerprint persisted");
            }
        });
        test("editor_merge_rescue_add_preserves_other_draft_fields", () => {
            var store = new WindowsMacroStore(Profile()); var p = Plan(first); store.Save(p); var baseline = store.Find(p.Id)!;
            store.UpdateRescue(baseline, Extra(document: second), suppress: true);
            var draft = WindowsMacroStore.Clone(baseline); draft.Name = "edited name"; draft.LaunchIfNotRunning = true;
            var saved = store.SaveEdited(draft, baseline);
            Check(saved.ExtraWindows.Single().WebDocument == second && saved.SuppressWindowRescue && saved.Name == "edited name" && saved.LaunchIfNotRunning, "Concurrent rescue lost");
            Check(new WindowsMacroStore(store.Path).Find(p.Id)!.ExtraWindows.Single().WebDocument == second, "Not persisted");
        });
        test("editor_merge_user_delete_kept_rescue_add_retained", () => {
            var store = new WindowsMacroStore(Profile()); var p = Plan(first); p.ExtraWindows.Add(Extra("original", first)); store.Save(p);
            var baseline = store.Find(p.Id)!; store.UpdateRescue(baseline, Extra("new rescue", second));
            var draft = WindowsMacroStore.Clone(baseline); draft.ExtraWindows.Clear();
            var saved = store.SaveEdited(draft, baseline);
            Check(saved.ExtraWindows.Count == 1 && saved.ExtraWindows[0].Title == "new rescue", "Deletion or concurrent addition lost");
        });
        test("editor_merge_suppression_user_change_and_no_aliases", () => {
            var baseline = Plan(first); baseline.SuppressWindowRescue = true; baseline.ExtraWindows.Add(Extra());
            var current = WindowsMacroStore.Clone(baseline); var draft = WindowsMacroStore.Clone(baseline); draft.SuppressWindowRescue = false;
            var saved = WindowsMacroMerge.Merge(baseline, current, draft); saved.ExtraWindows[0].SelectedTabs.Add(new("", "TabItem", "", "changed"));
            Check(!saved.SuppressWindowRescue && current.ExtraWindows[0].SelectedTabs.Count == 0 && draft.ExtraWindows[0].SelectedTabs.Count == 0, "User change or copies lost");
        });
        test("editor_merge_deleted_macro_not_recreated", () => {
            var store = new WindowsMacroStore(Profile()); var p = Plan(first); store.Save(p); store.Delete(p.Id);
            try { store.SaveEdited(p, p); } catch (IOException) { Check(store.Definitions.Count == 0, "Recreated"); return; }
            throw new InvalidOperationException("Deletion ignored");
        });
        test("editor_open_current_catalog_and_save_merge", () => {
            using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
            var p = Plan(first); service.Save(p);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
            var latest = service.FindDefinition(p.Id)!; latest.ExtraWindows.Add(Extra("before open", first)); service.Save(latest);
            var list = (ComboBox)page.Controls.Find("windowsMacros", true).Single();
            Check(((WindowsMacroDefinition)list.Items[0]!).ExtraWindows.Count == 1, "Catalog subscription stale");
            // Inject an old list row to prove Open reads by identity, independent of refresh.
            list.Items.Clear(); list.Items.Add(p); list.SelectedIndex = 0;
            page.OpenDefinition(p.Id);
            Check(page.DraftModel.ExtraWindows.Count == 1, "Open used stale row");
            var source = AutomationMapping.FromWindows(service.FindDefinition(p.Id)!);
            service.SaveRescue(source, Extra("during edit", second), true);
            page.DraftModel.SetName("user edit"); page.SaveDraft();
            Check(page.DraftModel.ExtraWindows.Count == 2 && page.DraftModel.SuppressWindowRescue && !page.DraftModel.Dirty, "Editor save lost rescue");
            var saved = service.FindDefinition(p.Id)!;
            Check(saved.Name == "user edit" && saved.ExtraWindows.Count == 2 && saved.SuppressWindowRescue, "Store differs from editor");
            page.DraftModel.RemoveExtraWindow(0); page.SaveDraft();
            Check(service.FindDefinition(p.Id)!.ExtraWindows.Single().Title == "during edit", "Editor deletion resurrected");
        });
        test("editor_undo_keeps_original_merge_base", () => {
            var p = Plan(first); p.ExtraWindows.Add(Extra()); var draft = new WindowsDraft(); draft.Load(p); draft.RemoveExtraWindow(0); draft.New(); draft.RestorePrevious();
            Check(draft.EditBase!.ExtraWindows.Count == 1 && draft.ExtraWindows.Count == 0, "Undo lost merge baseline");
            var latest = WindowsMacroStore.Clone(p); latest.ExtraWindows.Add(Extra("rescue", second));
            Check(WindowsMacroMerge.Merge(draft.EditBase, latest, draft.Definition()).ExtraWindows.Single().Title == "rescue", "Undo resurrected deleted entry");
        });
    }
}
