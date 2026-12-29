using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace CustomTouchpad;

public sealed partial class WindowsUiaDriver
{
    private Scan PathToScope(AutomationElement element, IntPtr scope, CancellationToken token)
    {
        var root = _automation.FromHandle(scope);
        string rootId = RuntimeIdentity(root);
        int rootProcess = root.Properties.ProcessId.Value;
        if (rootId.Length == 0) throw new WindowsObservationUnknownException("Pencere kapsamının çalışma kimliği okunamadı.");
        var reversed = new List<AutomationElement>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        var current = element;
        for (int depth = 0; depth <= WindowsScopedSearch.MaximumDepth; depth++) {
            token.ThrowIfCancellationRequested();
            if (current.Properties.ProcessId.Value != rootProcess) throw new WindowsObservationUnknownException("Öğe ata zinciri doğrulanmış sürecin dışında; kapsam genişletilmedi.");
            string id = RuntimeIdentity(current);
            if (id.Length > 0 && !seen.Add(id)) throw new WindowsObservationUnknownException("Öğe ata zincirinin kimliği okunamadı veya döngülü.");
            reversed.Add(current);
            if (id == rootId) {
                reversed.Reverse(); var nodes = new List<Node>(); string? parent = null;
                foreach (var item in reversed) {
                    string itemId = RuntimeIdentity(item);
                    string keySeg = itemId.Length > 0 ? itemId : "noid:" + nodes.Count;
                    string key = parent == null ? "0" : parent + "/" + keySeg;
                    nodes.Add(new(item, key, parent, nodes.Count, itemId)); parent = key;
                }
                return new(nodes, true);
            }
            current = walker.GetParent(current) ?? throw new WindowsObservationUnknownException("Öğe doğrulanmış pencere kapsamına bağlanamadı.");
        }
        throw new WindowsObservationUnknownException("Öğe ata zinciri 64 derinlik sınırında tamamlanamadı.");
    }

    private Context ConditionalContext(Scan path, WindowsWindowTarget target, IntPtr scope, bool web, CancellationToken token)
    {
        // Web guards only ancestor Tab containers. No unrelated tabs are even read.
        var roots = web ? path.Nodes.Where(n => TypeOf(n.Element) == ControlType.Tab).Select(n => n.Element).ToArray()
            : new[] { _automation.FromHandle((IntPtr)target.Handle) };
        if (roots.Length == 0) {
            MacroTrace.Info("driver", "tab-context.absent", "Öğe sekme kabında değil; sekme bağlamı yok.", new { state = "absent", web });
            return new(new());
        }
        IntPtr contextScope = web ? scope : (IntPtr)target.Handle;
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var queriedTabs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots) {
            token.ThrowIfCancellationRequested();
            var tabs = root.FindAllDescendants(_automation.ConditionFactory.ByControlType(ControlType.TabItem));
            if (tabs.Length > WindowsScopedSearch.MaximumCandidates) throw new WindowsObservationUnknownException("Sekme arama sınırı aşıldı.");
            foreach (var tab in tabs) {
                queriedTabs.Add(RuntimeIdentity(tab));
                foreach (var node in PathToScope(tab, contextScope, token).Nodes) nodes[node.Key] = node;
                if (nodes.Count > WindowsScopedSearch.MaximumCandidates) throw new WindowsObservationUnknownException("Sekme bağlamı düğüm sınırı aşıldı.");
            }
        }
        MacroTrace.Info("driver", "tab-context.read", "Sekme sorgusu tamamlandı.", new { state = nodes.Count == 0 ? "absent" : "present", nodes = nodes.Count });
        return CaptureContext(new(nodes.Values.ToArray(), true), token, queriedTabs);
    }

    private Resolved? ResolveConditional(WindowsWindowTarget target, WindowsElementSelector selector, CancellationToken token, Action<IReadOnlyList<Resolved>, IReadOnlyList<string>?>? observation = null)
    {
        var timer = Stopwatch.StartNew(); int possible = 0; bool tabMismatch = false; IReadOnlyList<WindowsSelectorPart> mismatchTabs = Array.Empty<WindowsSelectorPart>();
        var strictMatches = new Dictionary<string, (Resolved Item, WindowsElementSelector Actual)>(StringComparer.Ordinal);
        var coreMatches = new Dictionary<string, (Resolved Item, WindowsElementSelector Actual)>(StringComparer.Ordinal);
        var main = (IntPtr)target.Handle;
        IntPtr[] scopes;
        if (selector.ContentScope == WindowsContentScope.HostedContent) {
            if (target.HostedContent == null || !selector.ScopeIsMain) throw new WindowsOperationException("Gömülü kapsam doğrulanmadı.");
            scopes = new[] { (IntPtr)target.HostedContent.Handle };
        }
        else scopes = selector.ScopeIsMain ? new[] { main } : WindowsWindowResolver.OwnedWindows(main).Where(w => w != main).ToArray();
        if (scopes.Length > MaximumScopes) throw new WindowsObservationUnknownException("Pencere kapsamı sınırı aşıldı.");
        WindowsObservation.BeginDiagnostic();
        int prefilteredOut = 0, rawCandidates = 0;
        string searchGear = "gear2-full";
        bool canUseGear1 = selector.Web && selector.ScopeIsMain && selector.ContentScope == WindowsContentScope.Host
            && !Native.IsIconic(main) && selector.ControlType != "Document" && ChromiumAccessibility.Applies(target.ClassName);
        foreach (var scope in scopes) {
            token.ThrowIfCancellationRequested();
            if (selector.ScopeClassName.Length > 0 && !WindowsSelectorMatching.ClassMatches(selector.ScopeClassName, Native.ClassName(scope))) continue;
            if (!selector.ScopeIsMain && selector.ScopeName.Length > 0 && Native.WindowText(scope) != selector.ScopeName) continue;
            int scopeProcess = ScopeOf(target, scope).ProcessId;
            var snapshotMap = new Dictionary<AutomationElement, CachedUiaSnapshot>(ReferenceEqualityComparer.Instance);

            IReadOnlyList<AutomationElement> RunSearch(AutomationElement searchRoot, bool filterOffscreen, bool lightweightCache)
            {
                IReadOnlyList<AutomationElement> Find(AutomationElement root, WindowsScopedSearch.Query query) {
                    bool applyOffscreen = filterOffscreen && query.ControlType != "Document";
                    var cached = FastUia3Scanner.FindAllCached(_automation, root, query, applyOffscreen, lightweightCache, token);
                    var items = new AutomationElement[cached.Count];
                    for (int i = 0; i < cached.Count; i++)
                    {
                        items[i] = cached[i].Element;
                        if (cached[i].HasCachedSnapshot) snapshotMap[cached[i].Element] = cached[i].Snapshot;
                    }
                    return items;
                }
                return WindowsScopedSearch.Find(searchRoot, selector, Find,
                    doc => WindowsSelectorMatching.WebOrigin(doc.Patterns.Value.PatternOrDefault?.Value.Value ?? ""), token,
                    selector.TabGuard?.Scope == WindowsWindowScope.OnlyListed
                        ? doc => WindowsSelectorMatching.WebDocumentFingerprint(doc.Patterns.Value.PatternOrDefault?.Value.Value) : null);
            }

            IReadOnlyList<AutomationElement> candidates = Array.Empty<AutomationElement>();
            try {
                if (canUseGear1)
                {
                    var renderChildren = new ChromiumAccessibility.Native().RenderChildren(scope);
                    if (renderChildren.Count > 0)
                    {
                        var gear1List = new List<AutomationElement>();
                        foreach (var renderChild in renderChildren)
                        {
                            token.ThrowIfCancellationRequested();
                            var partFound = RunSearch(_automation.FromHandle(renderChild), filterOffscreen: true, lightweightCache: true);
                            if (partFound.Count > 0) gear1List.AddRange(partFound);
                        }
                        if (gear1List.Count > 0)
                        {
                            candidates = gear1List;
                            searchGear = "gear1-render";
                        }
                    }
                }
                if (candidates.Count == 0)
                {
                    snapshotMap.Clear();
                    searchGear = "gear2-full";
                    candidates = RunSearch(_automation.FromHandle(scope), filterOffscreen: false, lightweightCache: false);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (WindowsOperationException ex) when (ex.IdentityMismatch == IdentityMismatch.Tab) {
                throw WindowsTabContext.Mismatch(Native.WindowText(scope), Array.Empty<WindowsSelectorPart>());
            }
            catch (WindowsOperationException) { throw; }
            catch (Exception ex) {
                bool timeout = WindowsUiaProperties.Timeout(ex);
                MacroTrace.Warn("driver", "search.error", "Koşullu arama tamamlanamadı.", new { timeout, providerConnectionMs = DefaultConnectionTimeoutMs, providerTransactionMs = DefaultTransactionTimeoutMs }, ex);
                throw new WindowsObservationUnknownException(timeout ? WindowsUiaProperties.TimeoutMessage + "; arama tamamlanamadı." : "Koşullu belge/öğe araması okunamadı: " + ex.Message);
            }
            rawCandidates += candidates.Count;
            foreach (var element in candidates) {
                token.ThrowIfCancellationRequested();
                bool hasSnap = snapshotMap.TryGetValue(element, out var snap);
                if (hasSnap && !FastUia3Scanner.PassesFastPrefilter(selector, scopeProcess, in snap))
                {
                    prefilteredOut++;
                    continue;
                }
                WindowsElementSelector? actual = null; bool isStrict = false;
                var verdict = WindowsObservation.Classify(
                    () => hasSnap && snap.HasCoreIdentity ? snap.ProcessId : element.Properties.ProcessId.Value, scopeProcess,
                    () => hasSnap && snap.HasCoreIdentity ? snap.ControlType : SelectorType(element), selector.ControlType,
                    () => hasSnap && snap.HasCoreIdentity ? snap.AutomationId : element.Properties.AutomationId.Value ?? "",
                    WindowsSelectorMatching.AppliesUnstableId(selector) && WindowsSelectorMatching.UnstableWebId(selector.AutomationId) ? "" : selector.AutomationId,
                    () => {
                        var path = PathToScope(element, scope, token);
                        var context = ConditionalContext(path, target, scope, selector.Web, token);
                        var node = path.Nodes[^1];
                        actual = CaptureSelectorFromScan(node, path.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal), new(), target, scope, context, token, strict: true);
                        if (WindowsSelectorMatching.HasDiscriminator(selector))
                        {
                            bool preMatch = selector.Web
                                ? actual.Web && actual.ControlType == selector.ControlType
                                    && (string.IsNullOrWhiteSpace(selector.Name) || WindowsSelectorMatching.WebPart(new(selector.AutomationId, selector.ControlType, "", selector.Name), new(actual.AutomationId, actual.ControlType, "", actual.Name), selector))
                                : WindowsSelectorMatching.Element(selector with { NativeControlId = null, SiblingOrdinal = null, PreviousSiblingName = null, NextSiblingName = null }, actual)
                                  || WindowsSelectorMatching.CoreElement(selector with { NativeControlId = null, SiblingOrdinal = null, PreviousSiblingName = null, NextSiblingName = null }, actual);
                            if (preMatch)
                                actual = ComputeSiblingEvidence(actual, element, token);
                        }
                        isStrict = WindowsSelectorMatching.Element(selector, actual);
                        bool isCore = isStrict || WindowsSelectorMatching.CoreElement(selector, actual);
                        if (!isCore) return WindowsObservation.NodeVerdict.Excluded;
                        // The query's document is not enough: scope, ancestry and the tab owner are re-proved.
                        if (!WindowsTabContext.Guard(selector, context.Entries, selector.Web ? node.Key : TabKey(target, scope, node.Key), actual.WebDocument)) {
                            tabMismatch = true; mismatchTabs = context.Entries.Where(e => e.Selected).Select(e => e.Part).ToArray(); return WindowsObservation.NodeVerdict.Excluded;
                        }
                        return actual.RuntimeId.Length == 0 ? WindowsObservation.NodeVerdict.Possible : WindowsObservation.NodeVerdict.Match;
                    }, prefilterId: true);
                if (verdict == WindowsObservation.NodeVerdict.Possible) { possible++; continue; }
                if (verdict != WindowsObservation.NodeVerdict.Match) continue;
                string key = scope.ToInt64() + ":" + actual!.RuntimeId;
                var resolved = new Resolved(element, scope, NativeEditor(element, target, scope, false), VisibilityOf(element, target));
                coreMatches.TryAdd(key, (resolved, actual));
                if (isStrict) strictMatches.TryAdd(key, (resolved, actual));
                if (selector.ControlType != "TabItem" && strictMatches.Count > 1) break;
            }
        }
        var strictValues = strictMatches.Values.ToArray();
        var coreValues = coreMatches.Values.ToArray();
        if (selector.ControlType == "TabItem" && (coreValues.Length > 1 || strictValues.Length > 1))
        {
            var snapshotCore = coreValues;
            strictValues = CollapseResolvedTabItems(strictValues, snapshotCore);
            coreValues = CollapseResolvedTabItems(coreValues, snapshotCore);
        }
        var chosen = WindowsSelectorMatching.SelectByFunnel(selector, strictValues, coreValues, out string funnelStage);
        if (funnelStage is "core-unique" or "tie-breaker")
            MacroTrace.Info("driver", "funnel." + funnelStage, "Esnek huni eşleşmesi hedefi doğruladı.", new { stage = funnelStage, coreCandidates = coreMatches.Count, selector.Web });
        int effectivePossible = chosen.Count == 1 ? 0 : possible;
        if (chosen.Count == 1 && possible > 0)
            MacroTrace.Info("driver", "search.possible-ignored", "Tekil canlı eşleşme varken okunamayan yan düğümler yok sayıldı.", new { possible });
        var state = WindowsObservation.Summarize(chosen.Count, effectivePossible);
        MacroTrace.Write("driver", "search.result", state is WindowsObservation.SelectorState.Ambiguous or WindowsObservation.SelectorState.Unknown ? TraceLevel.Warn : TraceLevel.Info,
            "Kapsamlı arama sonucu.", new { state = state.ToString(), candidates = chosen.Count, rawCandidates, strictCount = strictMatches.Count, coreCount = coreMatches.Count, possible, funnelStage, searchGear, prefilteredOut, selector.Web, elapsedMs = timer.ElapsedMilliseconds });
        if (observation != null && state != WindowsObservation.SelectorState.Unknown && !(state == WindowsObservation.SelectorState.Absent && tabMismatch)) {
            ValidateTarget(target, token); observation(chosen, null); return null;
        }
        if (state == WindowsObservation.SelectorState.Ambiguous) throw new WindowsOperationException("Seçici birden fazla öğeyle eşleşiyor. Daha ayırt edici öğeyi yeniden seçin; ilk öğe kullanılmadı.");
        if (state == WindowsObservation.SelectorState.Unknown) throw new WindowsObservationUnknownException("Koşullu aramada olası aday veya ata zinciri okunamadı; hedefin tekilliği doğrulanamadı.");
        if (state == WindowsObservation.SelectorState.Absent && tabMismatch) throw WindowsTabContext.Mismatch(Native.WindowText((IntPtr)target.Handle), mismatchTabs);
        ValidateTarget(target, token);
        return chosen.SingleOrDefault();
    }
}
