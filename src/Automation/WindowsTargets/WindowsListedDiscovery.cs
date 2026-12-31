namespace CustomTouchpad;

// Read-only identity selection, before any action. Every allowed live window participates in uniqueness.
internal sealed record WindowsWindowSelection(IReadOnlyList<WindowsElementSelector> Selectors, IReadOnlyList<WindowsExtraWindow> Extras, WindowsWindowScope Scope = WindowsWindowScope.OnlyListed);
internal static class WindowsListedDiscovery
{
    internal static WindowsWindowTarget Resolve(WindowsWindowTarget recorded, WindowsWindowSelection selection,
        Func<CancellationToken, IReadOnlyList<WindowsWindowTarget>> inventory,
        Func<WindowsWindowTarget, CancellationToken, WindowsInspection> read, CancellationToken token,
        Func<WindowsWindowTarget, CancellationToken, WindowsWindowTarget>? prepare = null, Func<long>? foreground = null)
    {
        var observed = inventory(token);
        WindowsPackageIdentity.RequireKnownInventory(recorded, observed);
        bool packagePresent = WindowsPackageIdentity.Present(recorded, observed);
        var candidates = observed.Select(w => prepare == null ? w : prepare(w, token)).Where(w => WindowsScopeRules.SameApplication(recorded, w)).GroupBy(w => w.Handle).Select(g => g.Single()).ToArray();
        if (WindowsPackageIdentity.Legacy(recorded) && !candidates.Any(w => WindowsPackageIdentity.SameSession(recorded, w)))
            throw new WindowsOperationException(candidates.Length == 0 ? WindowsPackageIdentity.LegacyMessage : "Uygulama oturumu değişti. Pencerenizin adı değişti mi?") {
                NoWindowCandidates = candidates.Length == 0, IdentityMismatch = IdentityMismatch.WindowMissing };
        if (selection.Scope == WindowsWindowScope.CurrentDocument && candidates.Length > 0) {
            // Inventory is native EnumWindows Z-order: first candidate is the most recently active eligible window.
            var active = Current(candidates, foreground?.Invoke() ?? 0);
            var checkedActive = read(active, token);
            if (!checkedActive.Complete || !WindowsDraft.SameTarget(active, checkedActive.Target))
                throw new WindowsObservationUnknownException("Öndeki pencerenin kimliği değişti; gönderim yapılmadı.");
            return checkedActive.Target;
        }
        var matches = new List<WindowsWindowTarget>();
        foreach (var candidate in candidates) {
            token.ThrowIfCancellationRequested();
            var snapshot = read(candidate, token);
            if (!snapshot.Complete || !WindowsDraft.SameTarget(candidate, snapshot.Target))
                throw new WindowsObservationUnknownException("Pencere bağlamı tam okunamadı; tekillik doğrulanmadı.");
            var actual = WindowsScopeRules.Capture(recorded, snapshot);
            if (Matches(recorded, selection, actual, WindowsDraft.SameTarget(recorded, snapshot.Target))) matches.Add(snapshot.Target);
        }
        MacroTrace.Info("window", "listed.candidates", "Kayıtlı ve ek pencere bağlamları karşılaştırıldı.", new { candidates = candidates.Length, matches = matches.Count });
        if (matches.Count != 1) throw new WindowsOperationException(matches.Count > 1
            ? "İzin verilen bağlama uyan birden çok pencere var; hedef belirsiz."
            : "Kayıtlı veya ek pencere bağlamı bulunamadı; pencerenizin adı değişti mi?") {
                NoWindowCandidates = candidates.Length == 0 && !packagePresent,
                IdentityMismatch = matches.Count > 1 ? IdentityMismatch.Ambiguous : IdentityMismatch.WindowMissing };
        // Re-read after the complete inventory; a changing window must not inherit an earlier match.
        var chosen = matches[0]; var again = read(chosen, token);
        if (!again.Complete || !WindowsDraft.SameTarget(chosen, again.Target)
            || !Matches(recorded, selection, WindowsScopeRules.Capture(recorded, again), WindowsDraft.SameTarget(recorded, again.Target)))
            throw new WindowsOperationException("Pencere bağlamı arama sırasında değişti; işlem gönderilmedi.") { IdentityMismatch = IdentityMismatch.WindowMissing };
        return again.Target;
    }
    internal static WindowsWindowTarget Current(IReadOnlyList<WindowsWindowTarget> candidates, long foreground)
    {
        var chosen = candidates.FirstOrDefault(w => w.Handle == foreground) ?? candidates[0];
        MacroTrace.Info("window", "current.selected", "Açık belge için öndeki veya Z sırasındaki son etkin uygulama penceresi seçildi.", new { chosen.Handle, foreground, candidates = candidates.Count });
        return chosen;
    }
    internal static bool Matches(WindowsWindowTarget recorded, WindowsWindowSelection selection, WindowsExtraWindow actual, bool sameRecordedWindow = false)
    {
        var web = selection.Selectors.FirstOrDefault(s => s.Web);
        if (web != null) {
            if (string.IsNullOrEmpty(actual.WebDocument)) return false;
            bool requireTitle = WindowsScopeRules.RequiresTitle(recorded, selection);
            bool recordedPairOk = web.WebDocument == actual.WebDocument
                && (sameRecordedWindow || !requireTitle || recorded.Title == actual.Title);
            if (recordedPairOk) return true;
            return selection.Extras.Any(e =>
                e.WebDocument == actual.WebDocument
                && (!requireTitle || e.Title == actual.Title));
        }
        var selector = selection.Selectors.FirstOrDefault(s => s.SelectedTabs.Count > 0);
        bool Tabs(IReadOnlyList<WindowsSelectorPart> expected) => WindowsTabContext.Matches(
            new("", "", "", "", "") { SelectedTabs = expected.ToList() },
            actual.SelectedTabs.Select((p, i) => new WindowsTabContext.Entry(p, i.ToString(), "tabs", true)).ToArray(), null);
        bool recordedMatch = selector != null ? Tabs(selector.SelectedTabs) : recorded.Title == actual.Title && actual.SelectedTabs.Count == 0;
        return recordedMatch || selection.Extras.Any(e => e.SelectedTabs.Count > 0 ? Tabs(e.SelectedTabs) : e.Title == actual.Title && actual.SelectedTabs.Count == 0);
    }
}
