using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

// Tab/document guard (DEVIR-REHBERI §18 step 4). An element inside one or more tab containers is guarded only by
// THOSE containers' selected tabs; an element outside every container (e.g. Notepad's editor, a sibling of its
// TabView) keeps the conservative whole-window rule. Older selectors that recorded every selected tab stay valid:
// recorded tabs of unrelated containers are ignored when comparing.
internal static class WindowsTabContext
{
    internal static List<Entry> Read<T>(IEnumerable<T> nodes, Func<T, Entry?> read)
    {
        var entries = new List<Entry>();
        foreach (var node in nodes) {
            try { if (read(node) is { } entry) entries.Add(entry); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) {
                MacroTrace.Warn("driver", "tab-context.error", "Sekme bağlamı okunamadı; yok sayılmadı.", new { state = "unknown" }, ex);
                throw MacroTrace.Failure(new WindowsOperationException("Seçili sekme bağlamı okunamadı (" + ex.GetType().Name + "): " + ex.Message, false, ex), "driver", "tab-context");
            }
        }
        return entries;
    }
    internal static List<Entry> Remap(IReadOnlyList<Entry> entries, IReadOnlyDictionary<string, string> scanKeys)
    {
        return entries.Select(entry => {
            string id = entry.ContainerKey.Split('/')[^1];
            if (!scanKeys.TryGetValue(id, out string? key))
                throw new WindowsObservationUnknownException("Sekme kabı ağaç taramasına bağlanamadı; bağlam yok sayılmadı.");
            return entry with { ContainerKey = key };
        }).ToList();
    }
    public sealed record Entry(WindowsSelectorPart Part, string RuntimeId, string ContainerKey, bool Selected);

    // Containers that are ancestors of the element (node keys are "parent/child/..." paths of one scan).
    public static List<Entry> Relevant(IReadOnlyList<Entry> all, string? nodeKey)
    {
        if (nodeKey == null) return all.ToList();
        var containers = all.Select(entry => entry.ContainerKey).Distinct(StringComparer.Ordinal)
            .Where(container => nodeKey.StartsWith(container + "/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        return containers.Count == 0 ? all.ToList() : all.Where(entry => containers.Contains(entry.ContainerKey)).ToList();
    }

    public static bool IsScoped(IReadOnlyList<Entry> all, string? nodeKey) => nodeKey != null
        && all.Any(entry => nodeKey.StartsWith(entry.ContainerKey + "/", StringComparison.Ordinal));

    public static bool Matches(WindowsElementSelector recorded, IReadOnlyList<Entry> all, string? nodeKey)
    {
        bool scoped = IsScoped(all, nodeKey);
        if (recorded.Web && !scoped) return true;
        // Chromium's own toolbar, bookmarks and tab strip always act on whichever tab is current, and Edge renames
        // its tabs continuously ("… - Bellek kullanımı - 18,1 MB"). Page content keeps the web selector's own guard.
        if (!recorded.Web && recorded.FrameworkId == "Chrome") return true;
        var relevant = Relevant(all, nodeKey);
        var selected = relevant.Where(entry => entry.Selected).ToList();
        if (recorded.SelectedTabRuntimeIds.Count > 0)
        {
            var known = relevant.Select(entry => entry.RuntimeId).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            // Scoped: a recorded tab that no longer exists in these containers drops out, so a closed/replaced tab still mismatches.
            var expected = (scoped ? recorded.SelectedTabRuntimeIds.Where(known.Contains) : recorded.SelectedTabRuntimeIds)
                .OrderBy(id => id, StringComparer.Ordinal);
            return expected.SequenceEqual(selected.Select(entry => entry.RuntimeId).Where(id => id.Length > 0).OrderBy(id => id, StringComparer.Ordinal));
        }
        var expectedParts = scoped
            ? recorded.SelectedTabs.Where(part => relevant.Any(entry => WindowsSelectorMatching.Part(part, entry.Part))).ToList()
            : recorded.SelectedTabs;
        return SameParts(expectedParts, selected.Select(entry => entry.Part).ToList());
    }

    internal static string WebDocumentDecision(WindowsElementSelector recorded, string? actual)
    {
        if (!recorded.Web || recorded.TabGuard?.Scope != WindowsWindowScope.OnlyListed) return "skipped";
        if (string.IsNullOrEmpty(actual)) return "mismatch";
        if (!string.IsNullOrEmpty(recorded.WebDocument) && recorded.WebDocument == actual) return "matched-recorded";
        if (recorded.TabGuard.ExtraWindows.Any(e => !string.IsNullOrEmpty(e.WebDocument) && e.WebDocument == actual)) return "matched-extra";
        return "mismatch";
    }

    internal static string Decision(WindowsElementSelector recorded, IReadOnlyList<Entry> all, string? nodeKey, string? actualDocument = null)
    {
        if (recorded.Web && recorded.TabGuard != null) {
            string document = WebDocumentDecision(recorded, actualDocument);
            return document == "mismatch" || !Matches(recorded, all, nodeKey) ? "mismatch" : document;
        }
        if (!recorded.Web && recorded.TabGuard?.Scope == WindowsWindowScope.CurrentDocument) return "skipped";
        if (Matches(recorded, all, nodeKey)) return "matched-recorded";
        // Web document/origin and its tab ownership are never relaxed by desktop window choices.
        if (!recorded.Web && recorded.TabGuard is { } options && options.ExtraWindows.Any(extra =>
            Matches(recorded with { SelectedTabs = extra.SelectedTabs, SelectedTabRuntimeIds = new() }, all, nodeKey))) return "matched-extra";
        return "mismatch";
    }

    internal static bool Guard(WindowsElementSelector recorded, IReadOnlyList<Entry> all, string? nodeKey, string? actualDocument = null)
    {
        string decision = Decision(recorded, all, nodeKey, actualDocument);
        MacroTrace.Write("driver", "tab.guard", decision == "mismatch" ? TraceLevel.Warn : TraceLevel.Info,
            "Sekme koruması kararı.", new { decision, windowScope = (recorded.TabGuard?.Scope ?? WindowsWindowScope.OnlyListed).ToString(),
                webDocument = recorded.WebDocument, actualDocument,
                observedTabs = Relevant(all, nodeKey).Where(e => e.Selected).Select(e => e.Part.Name).ToArray() });
        return decision != "mismatch";
    }

    internal static WindowsOperationException Mismatch(string title, IReadOnlyList<WindowsSelectorPart> selected)
        => new("Uygulamanın seçili sekmesi değişti; başka belgeye işlem gönderilmedi.") {
            IdentityMismatch = IdentityMismatch.Tab, Observation = new(title, selected.ToArray()) };

    private static bool SameParts(List<WindowsSelectorPart> expected, List<WindowsSelectorPart> actual)
    {
        if (expected.Count != actual.Count) return false;
        var remaining = actual.ToList();
        foreach (var part in expected) { int index = remaining.FindIndex(item => WindowsSelectorMatching.Part(part, item)); if (index < 0) return false; remaining.RemoveAt(index); }
        return true;
    }
}
