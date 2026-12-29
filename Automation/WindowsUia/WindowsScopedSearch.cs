namespace CustomTouchpad;

// Provider-independent scope/query selection, used by UIA and the synthetic large-tree checks.
internal static class WindowsScopedSearch
{
    internal const int MaximumCandidates = 8192, MaximumDocuments = 64, MaximumDepth = 64;
    internal sealed record Query(string ControlType, string AutomationId = "", string Name = "");
    internal static bool Conditional(WindowsElementSelector selector) => selector.Web
        || selector.ControlType.Length > 0
        || selector.AutomationId.Length > 0 && !WindowsSelectorMatching.UnstableWebId(selector.AutomationId);

    internal static IReadOnlyList<T> Find<T>(T root, WindowsElementSelector selector,
        Func<T, Query, IReadOnlyList<T>> find, Func<T, string> origin, CancellationToken token, Func<T, string?>? documentIdentity = null)
    {
        token.ThrowIfCancellationRequested();
        T scope = root;
        if (selector.Web) {
            var documents = find(root, new("Document"));
            token.ThrowIfCancellationRequested();
            if (documents.Count > MaximumDocuments) throw new WindowsObservationUnknownException("Belge arama sınırı aşıldı; tekillik doğrulanamadı.");
            var matching = new List<T>();
            bool documentMismatch = false;
            foreach (var document in documents) {
                token.ThrowIfCancellationRequested();
                if (selector.TabGuard?.Scope == WindowsWindowScope.OnlyListed && documentIdentity != null && WindowsTabContext.WebDocumentDecision(selector, documentIdentity(document)) == "mismatch") {
                    documentMismatch = true; continue;
                }
                if (WindowsSelectorMatching.WebOriginMatches(selector, origin(document))
                    || selector.TabGuard?.Scope == WindowsWindowScope.OnlyListed && documentIdentity != null
                        && WindowsTabContext.WebDocumentDecision(selector, documentIdentity(document)) == "matched-extra") matching.Add(document);
            }
            MacroTrace.Info("driver", "search.document", "Belge kapsamı arandı.", new { candidates = matching.Count });
            if (matching.Count == 0 && documentMismatch) throw WindowsTabContext.Mismatch("", Array.Empty<WindowsSelectorPart>());
            if (matching.Count == 0) return Array.Empty<T>();
            // A real page exposes nested same-origin Documents (frames). Search each; the caller re-verifies every
            // candidate and de-duplicates by RuntimeId, so two genuine matches still stop as ambiguous.
            if (matching.Count > 1) {
                var all = new List<T>();
                foreach (var document in matching) all.AddRange(FindIn(document, selector, find, token));
                if (all.Count > MaximumCandidates) throw new WindowsObservationUnknownException("Koşullu arama aday sınırını aştı; hedef tahmin edilmedi.");
                MacroTrace.Info("driver", "search.scoped", "Koşullu seçici araması tamamlandı.", new { candidates = all.Count, selector.Web, documents = matching.Count });
                return all;
            }
            scope = matching[0];
        }
        var result = FindIn(scope, selector, find, token);
        if (result.Count > MaximumCandidates) throw new WindowsObservationUnknownException("Koşullu arama aday sınırını aştı; hedef tahmin edilmedi.");
        MacroTrace.Info("driver", "search.scoped", "Koşullu seçici araması tamamlandı.", new { candidates = result.Count, selector.Web });
        return result;
    }

    // Also used by the immediate pre-dispatch web freshness probe.
    internal static Query ElementQuery(WindowsElementSelector selector)
    {
        bool volatileId = !selector.Web && WindowsSelectorMatching.VolatileNumericListId(selector.ControlType, selector.AutomationId, selector.Name);
        string id = selector.AutomationId.Length > 0 && !volatileId && (!WindowsSelectorMatching.AppliesUnstableId(selector) || !WindowsSelectorMatching.UnstableWebId(selector.AutomationId)) ? selector.AutomationId : "";
        string name = id.Length == 0 ? WindowsNameRule.Pattern(selector) : "";
        if (WindowsRecording.IdentityError(selector) is { } identityError)
            throw new WindowsOperationException(identityError);
        return new(selector.ControlType, id, selector.NameMatch == WindowsNameMatch.Exact ? name : "");
    }

    private static IReadOnlyList<T> FindIn<T>(T scope, WindowsElementSelector selector, Func<T, Query, IReadOnlyList<T>> find, CancellationToken token)
    {
        var query = ElementQuery(selector);
        var result = find(scope, query);
        token.ThrowIfCancellationRequested();
        if (result.Count == 0 && query.AutomationId.Length == 0 && query.Name.Length >= 2 && selector.NameMatch == WindowsNameMatch.Exact)
        {
            result = find(scope, new(query.ControlType));
            token.ThrowIfCancellationRequested();
        }
        return result;
    }
}
