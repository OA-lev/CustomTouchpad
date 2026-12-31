using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

public sealed partial class WindowsUiaDriver
{
    /// <summary>ScrollItemPattern -> up to 7 ancestor ScrollPatterns -> classic Win32 (SysListView32 / ListBox / SysTreeView32) scroll fallback.</summary>
    private bool TryScrollIntoViewWithFallback(AutomationElement element, WindowsWindowTarget target, CancellationToken token)
    {
        if (element.Patterns.ScrollItem.PatternOrDefault is { } scrollItem)
        {
            scrollItem.ScrollIntoView();
            return true;
        }
        try
        {
            var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
            var cur = element;
            for (int hop = 0; hop < 7; hop++)
            {
                token.ThrowIfCancellationRequested();
                cur = walker.GetParent(cur);
                if (cur == null) break;
                if (Read(() => cur.Properties.ProcessId.Value, 0) != target.ProcessId) break;
                if (cur.Patterns.Scroll.PatternOrDefault is { } sp && Read(() => sp.VerticallyScrollable.Value, false))
                {
                    for (int step = 0; step < 6; step++)
                    {
                        token.ThrowIfCancellationRequested();
                        var elemRect = Read(() => element.BoundingRectangle, Rectangle.Empty);
                        var containerRect = Read(() => cur.BoundingRectangle, Rectangle.Empty);
                        var amount = !elemRect.IsEmpty && !containerRect.IsEmpty && elemRect.Bottom <= containerRect.Top
                            ? ScrollAmount.LargeDecrement
                            : ScrollAmount.LargeIncrement;
                        sp.Scroll(ScrollAmount.NoAmount, amount);
                        if (token.WaitHandle.WaitOne(35)) token.ThrowIfCancellationRequested();
                        if (!Read(() => element.IsOffscreen, true)) break;
                    }
                    return true;
                }
                IntPtr hwnd = Read(() => cur.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
                if (hwnd != IntPtr.Zero && Native.IsWindow(hwnd))
                {
                    Native.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == target.ProcessId)
                    {
                        string cls = Native.ClassName(hwnd);
                        if (cls.Equals("SysListView32", StringComparison.OrdinalIgnoreCase))
                        {
                            Native.PostMessage(hwnd, 0x1013 /* LVM_ENSUREVISIBLE */, IntPtr.Zero, IntPtr.Zero);
                            return true;
                        }
                        if (cls.Equals("ListBox", StringComparison.OrdinalIgnoreCase))
                        {
                            Native.PostMessage(hwnd, 0x0197 /* LB_SETTOPINDEX */, IntPtr.Zero, IntPtr.Zero);
                            return true;
                        }
                        if (cls.Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase))
                        {
                            Native.PostMessage(hwnd, 0x1114 /* TVM_ENSUREVISIBLE */, IntPtr.Zero, IntPtr.Zero);
                            return true;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return false;
    }

    private Resolved FreshWebInvokeTarget(WindowsWindowTarget target, WindowsElementSelector selector, Resolved found, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
            string scopeId = RuntimeIdentity(_automation.FromHandle(found.Scope));
            string expectedId = RuntimeIdentity(found.Element);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            AutomationElement? nearestDocument = null, topDocument = null, current = found.Element;
            bool reached = false;
            for (int depth = 0; current != null && depth <= WindowsScopedSearch.MaximumDepth; depth++, current = walker.GetParent(current))
            {
                token.ThrowIfCancellationRequested();
                string id = RuntimeIdentity(current);
                if (id.Length == 0 || !seen.Add(id)) break;
                if (id == scopeId) { reached = true; break; }
                if (current.Properties.ProcessId.Value != ScopeOf(target, found.Scope).ProcessId) break;
                if (TypeOf(current) == ControlType.Document) { nearestDocument ??= current; topDocument = current; }
            }
            if (!reached || nearestDocument == null || topDocument == null || expectedId.Length == 0)
                throw MacroTrace.Failure(new WindowsOperationException("Could not verify live document binding for web element; action was not sent."), "driver", "stale");

            string url = nearestDocument.Patterns.Value.PatternOrDefault?.Value.Value ?? "";
            string actualHost = WindowsSelectorMatching.WebOrigin(url);
            string? actualDoc = WindowsSelectorMatching.WebDocumentFingerprint(url);
            if (selector.TabGuard?.Scope == WindowsWindowScope.OnlyListed
                && WindowsTabContext.WebDocumentDecision(selector, actualDoc) == "mismatch")
                throw WindowsTabContext.Mismatch(Native.WindowText(found.Scope), Array.Empty<WindowsSelectorPart>());
            if (!WindowsSelectorMatching.WebOriginMatches(selector, actualHost)
                && WindowsTabContext.WebDocumentDecision(selector, actualDoc) != "matched-extra")
                throw MacroTrace.Failure(new WindowsOperationException("Page origin changed; action was not sent to another site."), "driver", "stale");

            var fresh = found.Element;
            var visibility = VisibilityOf(fresh, target);
            bool offscreen = Read(() => fresh.IsOffscreen, false);
            var bounds = fresh.BoundingRectangle;
            if (!ElementEnabled(fresh) || !Native.IsIconic((IntPtr)target.Handle)
                && (offscreen || bounds.Width <= 0 || bounds.Height <= 0 || visibility != WindowsObservation.Visibility.Visible))
                throw MacroTrace.Failure(new WindowsOperationException("Could not verify web element is live and enabled; action was not sent."), "driver", "stale");
            ValidateTarget(target, token); token.ThrowIfCancellationRequested();
            return new(fresh, found.Scope, IntPtr.Zero, visibility);
        }
        catch (OperationCanceledException) { throw; }
        catch (WindowsOperationException) { throw; }
        catch (Exception ex) { throw MacroTrace.Failure(new WindowsOperationException("Page did not update: web element could not be re-verified; action was not sent. " + ex.Message, false, ex), "driver", "stale"); }
    }

    private static HashSet<long> VisibleProcessWindows(int targetPid)
    {
        var result = new HashSet<long>();
        Native.EnumWindows((hwnd, _) => {
            if (!Native.IsWindowVisible(hwnd)) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)targetPid) result.Add(hwnd.ToInt64());
            return result.Count < 256;
        }, IntPtr.Zero);
        return result;
    }

    internal static string? DetectBlindSurfaceWarning(string controlType, string frameworkId, bool isWeb,
        Rectangle elementBounds, WindowsVisualSize clientBounds, bool hasChildren)
    {
        if (isWeb && string.Equals(controlType, "ComboBox", StringComparison.Ordinal)
            && string.Equals(frameworkId, "Chrome", StringComparison.OrdinalIgnoreCase))
            return "HTML dropdown (<select>) does not expose a UIA option tree; use Visual Target or Keyboard/Value step.";
        if (!hasChildren && controlType is "Pane" or "Group" or "Image" or "Custom"
            && clientBounds.Width > 0 && clientBounds.Height > 0)
        {
            double ratio = (double)elementBounds.Width * elementBounds.Height
                / ((double)clientBounds.Width * clientBounds.Height);
            if (ratio >= 0.30)
                return "This surface does not expose UIA accessibility (canvas/custom-drawn); use Visual Target (ROI/NCC) or Shortcut mode.";
        }
        return null;
    }

    private bool TryRealizeVirtualizedItem(WindowsWindowTarget target, WindowsElementSelector selector, CancellationToken token)
    {
        try
        {
            IntPtr scope = selector.ContentScope == WindowsContentScope.HostedContent && target.HostedContent != null
                ? (IntPtr)target.HostedContent.Handle
                : (IntPtr)target.Handle;
            var root = _automation.FromHandle(scope);
            var cf = _automation.ConditionFactory;
            var containerCond = cf.ByControlType(ControlType.List)
                .Or(cf.ByControlType(ControlType.DataGrid))
                .Or(cf.ByControlType(ControlType.Tree))
                .Or(cf.ByControlType(ControlType.Table));
            var containers = root.FindAllDescendants(containerCond);
            int limit = Math.Min(containers.Length, 12);

            string normName = WindowsNameRule.NormalizeName(WindowsNameRule.Pattern(selector));
            string stableId = WindowsSelectorMatching.IdentifyingId(selector);
            bool anyItemContainer = false;

            for (int i = 0; i < limit; i++)
            {
                token.ThrowIfCancellationRequested();
                var container = containers[i];
                var icp = container.Patterns.ItemContainer.PatternOrDefault;
                if (icp == null) continue;
                anyItemContainer = true;
                AutomationElement? found = null;
                if (stableId.Length > 0)
                    found = icp.FindItemByProperty(null, _automation.PropertyLibrary.Element.AutomationId, stableId);
                else if (normName.Length > 0)
                    found = icp.FindItemByProperty(null, _automation.PropertyLibrary.Element.Name, normName);
                if (found == null) continue;
                if (found.Patterns.VirtualizedItem.PatternOrDefault is { } vip)
                {
                    vip.Realize();
                    if (token.WaitHandle.WaitOne(60)) token.ThrowIfCancellationRequested();
                    MacroTrace.Info("driver", "virtualized.realized", "Virtualized list item realized into view.");
                    return true;
                }
            }

            if (!anyItemContainer && selector.ControlType is "ListItem" or "TreeItem" or "DataItem")
            {
                for (int i = 0; i < limit; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var sp = containers[i].Patterns.Scroll.PatternOrDefault;
                    if (sp == null || !Read(() => sp.VerticallyScrollable.Value, false)) continue;
                    for (int step = 0; step < 5; step++)
                    {
                        token.ThrowIfCancellationRequested();
                        sp.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement);
                        if (token.WaitHandle.WaitOne(45)) token.ThrowIfCancellationRequested();
                        if (Resolve(target, selector, token) != null)
                        {
                            MacroTrace.Info("driver", "virtualized.scroll-found", "Element found via progressive scrolling.");
                            return true;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return false;
    }

    private Resolved ResolveForAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
    {
        // Discovery may be repeated while a prior asynchronous invocation is creating its popup.
        // No action is sent until exactly one usable target exists, and a sent action is never retried.
        string? unknown = null; bool absent = false;
        bool chromium = WebReadinessProbe.IsChromiumApp(target);
        AutomationElement? cachedRoot = null;
        long idleSince = Environment.TickCount64;
        int idleBudgetMs = Math.Max(100, step.TimeoutMs);
        bool autoScrolled = false;
        bool virtualizedTried = false;
        try {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var found = Resolve(target, step.Element, token); unknown = null; absent = found == null;
                    if (found == null && !virtualizedTried
                        && step.Kind is not (WindowsStepKind.FocusWindow or WindowsStepKind.Delay)
                        && !Native.IsIconic((IntPtr)target.Handle))
                    {
                        virtualizedTried = true;
                        if (TryRealizeVirtualizedItem(target, step.Element, token))
                        {
                            found = Resolve(target, step.Element, token);
                            absent = found == null;
                        }
                    }
                    if (found?.Visibility == WindowsObservation.Visibility.Unknown) unknown = "Element visibility could not be read.";
                    if (found != null)
                    {
                        if (IsPassword(found.Element)) throw MacroTrace.Failure(new WindowsOperationException("Action was not sent to password / protected field."), "driver", "find-element");
                        if (step.Kind == WindowsStepKind.FocusWindow || (ActionVisible(target, step, found) || step.Kind == WindowsStepKind.ScrollIntoView)
                            && ElementEnabled(found.Element) && ActionScopeUsable(step, found.Scope)) return found;
                        if (!autoScrolled && step.Kind is not (WindowsStepKind.FocusWindow or WindowsStepKind.ScrollIntoView)
                            && !ActionVisible(target, step, found) && ElementEnabled(found.Element)
                            && !Native.IsIconic((IntPtr)target.Handle) && ActionScopeUsable(step, found.Scope))
                        {
                            autoScrolled = true;
                            try
                            {
                                if (TryScrollIntoViewWithFallback(found.Element, target, token))
                                {
                                    MacroTrace.Info("driver", "auto.scroll-into-view", "Off-screen element automatically scrolled into view.");
                                    if (!token.WaitHandle.WaitOne(80))
                                    {
                                        var afterScroll = Resolve(target, step.Element, token);
                                        if (afterScroll != null && !IsPassword(afterScroll.Element)
                                            && ActionVisible(target, step, afterScroll) && ElementEnabled(afterScroll.Element)
                                            && ActionScopeUsable(step, afterScroll.Scope))
                                            return afterScroll;
                                    }
                                }
                            }
                            catch (OperationCanceledException) { throw; }
                            catch { }
                        }
                        MacroTrace.Stage("not-enabled");
                        MacroTrace.Limited("driver", "not-enabled", "Element found; visibility or enabled conditions were not met.",
                            new { candidates = 1, visibility = found.Visibility.ToString(), window = MacroTrace.WindowState((IntPtr)target.Handle) });
                        idleSince = Environment.TickCount64;
                    }
                }
                // Nothing has been sent yet; an unresponsive provider is retried within the step deadline.
                catch (Exception ex) when (ex is not (OperationCanceledException or WindowsOperationException) && IsProviderTimeout(ex)) { absent = false; MacroTrace.Limited("driver", "provider-timeout", "Waiting for provider; keeping current timeout.", error: ex); }
                catch (WindowsObservationUnknownException ex) { absent = false; unknown = ex.Message; }

                bool loading = false;
                if (chromium && (absent || unknown != null))
                {
                    try
                    {
                        cachedRoot ??= _automation.FromHandle((IntPtr)target.Handle);
                        loading = WebReadinessProbe.IsPageLoading(cachedRoot);
                    }
                    catch { loading = false; }
                    if (loading)
                    {
                        MacroTrace.Stage("page-loading");
                        idleSince = Environment.TickCount64;
                    }
                    else if (absent && unknown == null && Environment.TickCount64 - idleSince >= idleBudgetMs)
                    {
                        throw new WindowsOperationException(WindowsLocate.MenuHint, false) { ElementAbsent = true };
                    }
                }

                PauseObserving(token, loading ? 80 : 65, unknown);
            }
        }
        catch (OperationCanceledException ex) when (absent && unknown == null) {
            throw new WindowsOperationException(WindowsLocate.MenuHint, false, ex) { ElementAbsent = true };
        }
    }

    private Resolved? Resolve(WindowsWindowTarget target, WindowsElementSelector selector, CancellationToken token, Action<IReadOnlyList<Resolved>, IReadOnlyList<string>?>? observation = null)
    {
        MacroTrace.Stage("find-element");
        ValidateTarget(target, token);
        if (WindowsScopedSearch.Conditional(selector)) return ResolveConditional(target, selector, token, observation);
        var main = (IntPtr)target.Handle;
        var mainScan = Walk(_automation.FromHandle(main), token);
        if (!mainScan.Complete && observation != null) throw new WindowsObservationUnknownException("Application tree scan did not complete; observation incomplete.");
        if (!mainScan.Complete && mainScan.ProviderTimedOut) throw new ProviderUnresponsiveException();
        bool anyIncomplete = !mainScan.Complete;
        Context context;
        // An unreadable tab is "not known yet", not a permanent failure: observe again within the step deadline.
        // (The guard itself is too broad — it reads every selected tab in the window.)
        try { context = ScanContext(mainScan, target, main, token); }
        catch (WindowsOperationException ex) { MacroTrace.Limited("driver", "tab-context", "Could not read tab context.", error: ex); throw MacroTrace.Failure(new WindowsObservationUnknownException(ex.Message), "driver", "find-element"); }
        bool tabMismatch = false; IReadOnlyList<WindowsSelectorPart> mismatchTabs = Array.Empty<WindowsSelectorPart>();
        var strictMatches = new List<(Resolved Item, WindowsElementSelector Actual)>();
        var coreMatches = new List<(Resolved Item, WindowsElementSelector Actual)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int possible = 0;
        IReadOnlyList<string>? nearestDifferences = null;
        WindowsObservation.BeginDiagnostic();
        string requiredId = (WindowsSelectorMatching.AppliesUnstableId(selector) && WindowsSelectorMatching.UnstableWebId(selector.AutomationId))
            || (!selector.Web && WindowsSelectorMatching.VolatileNumericListId(selector.ControlType, selector.AutomationId, selector.Name))
            ? "" : selector.AutomationId;
        IntPtr[] windows;
        if (selector.ContentScope == WindowsContentScope.HostedContent)
        {
            // ValidateTarget above re-proved the binding; embedded popups are not supported in this version.
            if (target.HostedContent == null || !selector.ScopeIsMain) throw MacroTrace.Failure(new WindowsOperationException("Hosted content step cannot be resolved without a verified content target."), "driver", "find-element");
            windows = new[] { (IntPtr)target.HostedContent.Handle };
        }
        else windows = selector.ScopeIsMain ? new[] { main } : WindowsWindowResolver.OwnedWindows(main).Where(handle => handle != main).ToArray();
        if (windows.Length > MaximumScopes) throw MacroTrace.Failure(new WindowsOperationException("Application window scope limit exceeded; target not chosen from partial scope."), "driver", "find-element");
        foreach (var scope in windows)
        {
            token.ThrowIfCancellationRequested();
            if (selector.ScopeClassName.Length > 0 && !WindowsSelectorMatching.ClassMatches(selector.ScopeClassName, Native.ClassName(scope))) continue;
            if (!selector.ScopeIsMain && selector.ScopeName.Length > 0 && Native.WindowText(scope) != selector.ScopeName) continue;
            var scan = scope == main ? mainScan : Walk(_automation.FromHandle(scope), token);
            int scopeProcess = ScopeOf(target, scope).ProcessId;
            if (!scan.Complete && observation != null) throw new WindowsObservationUnknownException("Popup tree scan did not complete; observation incomplete.");
            if (!scan.Complete && scan.ProviderTimedOut) throw new ProviderUnresponsiveException();
            if (!scan.Complete) anyIncomplete = true;
            var nodes = scan.Nodes.ToDictionary(item => item.Key, StringComparer.Ordinal);
            var parts = new Dictionary<string, WindowsSelectorPart>(StringComparer.Ordinal);
            var webCache = new WebCaptureCache();
            foreach (var node in scan.Nodes)
            {
                token.ThrowIfCancellationRequested();
                WindowsElementSelector? actual = null; bool isStrict = false;
                // An unreadable candidate used to be skipped, which could make its twin look unique.
                var verdict = WindowsObservation.Classify(
                    () => node.Element.Properties.ProcessId.Value, scopeProcess,
                    () => SelectorType(node.Element), selector.ControlType,
                    () => node.Element.Properties.AutomationId.Value ?? "", requiredId,
                    () => {
                        if (!selector.Web) {
                            var part = Part(node.Element); parts[node.Key] = part;
                            if (part.ControlType == selector.ControlType) {
                                var differences = WindowsSelectorMatching.Differences(selector, part);
                                if (differences.Count > 0 && (nearestDifferences == null || differences.Count < nearestDifferences.Count)) nearestDifferences = differences;
                            }
                            if (!WindowsSelectorMatching.Part(new(selector.AutomationId, selector.ControlType,
                                    WindowsSelectorMatching.IdentifyingId(selector).Length > 0 ? "" : selector.ClassName,
                                    selector.ScopeIsMain && selector.ControlType == "Window" && selector.Ancestors.Count == 0 ? "" : selector.Name), part, selector))
                                return WindowsObservation.NodeVerdict.Excluded;
                        }
                        actual = CaptureSelectorFromScan(node, nodes, parts, target, scope, context, token, strict: true, webCache: webCache, evidence: WindowsSelectorMatching.HasDiscriminator(selector));
                        var fullDifferences = WindowsSelectorMatching.Differences(selector, actual);
                        if (nearestDifferences == null || fullDifferences.Count < nearestDifferences.Count) nearestDifferences = fullDifferences;
                        isStrict = WindowsSelectorMatching.Element(selector, actual);
                        bool isCore = isStrict || WindowsSelectorMatching.CoreElement(selector, actual);
                        if (!isCore) return WindowsObservation.NodeVerdict.Excluded;
                        // The same element in another document/tab is not this target (guard scoped to its own tab containers).
                        if (!WindowsTabContext.Guard(selector, context.Entries, TabKey(target, scope, node.Key), actual.WebDocument))
                        { nearestDifferences = new[] { "SelectedTabContext" }; tabMismatch = true; mismatchTabs = context.Entries.Where(e => e.Selected).Select(e => e.Part).ToArray(); return WindowsObservation.NodeVerdict.Excluded; }
                        // A semantic match without a runtime identity cannot be de-duplicated: it stays a possible twin.
                        return actual.RuntimeId.Length == 0 ? WindowsObservation.NodeVerdict.Possible : WindowsObservation.NodeVerdict.Match;
                    }, prefilterId: selector.Web);
                if (verdict == WindowsObservation.NodeVerdict.Possible) { possible++; continue; }
                if (verdict == WindowsObservation.NodeVerdict.Excluded || !seen.Add(actual!.RuntimeId)) continue;
                var resolved = new Resolved(node.Element, scope, NativeEditor(node.Element, target, scope, false), VisibilityOf(node.Element, target));
                coreMatches.Add((resolved, actual));
                if (isStrict) strictMatches.Add((resolved, actual));
            }
        }
        if (selector.ControlType == "TabItem" && (coreMatches.Count > 1 || strictMatches.Count > 1))
        {
            var snapshotCore = coreMatches;
            strictMatches = CollapseResolvedTabItems(strictMatches, snapshotCore).ToList();
            coreMatches = CollapseResolvedTabItems(coreMatches, snapshotCore).ToList();
        }
        var chosen = WindowsSelectorMatching.SelectByFunnel(selector, strictMatches, coreMatches, out string funnelStage);
        if (chosen.Count == 0 && !anyIncomplete && !tabMismatch && observation == null
            && selector.ControlType != "Window" && windows.Length == 1 && windows[0] == main)
        {
            var adaptive = TryResolveAdaptiveFallback(selector, target, main, mainScan, context, token);
            if (adaptive != null)
            {
                chosen = new[] { adaptive.Value.Winner };
                funnelStage = adaptive.Value.Stage;
            }
        }
        if (chosen.Count == 1 && anyIncomplete)
            MacroTrace.Info("driver", "scan.partial-unique", "UIA tree hit scan limit, but a unique target was found.", new { mainNodes = mainScan.Nodes.Count });
        if (chosen.Count == 0 && anyIncomplete && !tabMismatch)
            throw MacroTrace.Failure(new WindowsOperationException($"UI tree scan hit the limit before locating '{selector.ControlType}'; target could not be verified."), "driver", "find-element");
        if (funnelStage is "core-unique" or "tie-breaker")
            MacroTrace.Info("driver", "funnel." + funnelStage, "Flexible funnel matching verified target.", new { stage = funnelStage, coreCandidates = coreMatches.Count, selector.Web });
        int effectivePossible = chosen.Count == 1 ? 0 : possible;
        if (chosen.Count == 1 && possible > 0)
            MacroTrace.Info("driver", "search.possible-ignored", "Ignored unreadable sibling nodes while a unique live match exists.", new { possible });
        var state = WindowsObservation.Summarize(chosen.Count, effectivePossible);
        if (state != WindowsObservation.SelectorState.Present)
            MacroTrace.Limited("driver", state == WindowsObservation.SelectorState.Ambiguous ? "ambiguous" : "find-element",
                "Could not verify a unique target for selector.", new { state = state.ToString(), candidates = chosen.Count, possible, funnelStage,
                    nearestDifferences, selector = MacroTrace.Selector(selector), window = MacroTrace.WindowState(main), readErrors = WindowsObservation.DiagnosticCount }, WindowsObservation.DiagnosticError);
        if (observation != null && state != WindowsObservation.SelectorState.Unknown && !(state == WindowsObservation.SelectorState.Absent && tabMismatch)) {
            ValidateTarget(target, token); observation(chosen, nearestDifferences); return null;
        }
        switch (state)
        {
            // An old runtime id is never allowed to bypass duplicate semantic matches or changed ancestry/context.
            case WindowsObservation.SelectorState.Ambiguous:
                throw MacroTrace.Failure(new WindowsOperationException($"Selector matches multiple elements ({chosen.Count}× {selector.ControlType}{(string.IsNullOrWhiteSpace(selector.Name) ? "" : $" '{selector.Name}'")}). Pick a more specific element or use CAPTURE SCREEN REGION."), "driver", "find-element");
            case WindowsObservation.SelectorState.Unknown:
                throw MacroTrace.Failure(new WindowsObservationUnknownException($"{possible} candidate element(s) could not be read from the app's UIA tree; target uniqueness could not be verified."), "driver", "find-element");
            case WindowsObservation.SelectorState.Absent when tabMismatch:
                throw MacroTrace.Failure(WindowsTabContext.Mismatch(Native.WindowText((IntPtr)target.Handle), mismatchTabs), "driver", "find-element");
        }
        ValidateTarget(target, token);
        return chosen.SingleOrDefault();
    }

    private (Resolved Item, WindowsElementSelector Actual)[] CollapseResolvedTabItems(
        IReadOnlyList<(Resolved Item, WindowsElementSelector Actual)> list,
        IReadOnlyList<(Resolved Item, WindowsElementSelector Actual)> allCoreMatches)
    {
        if (list.Count <= 1) return list as (Resolved, WindowsElementSelector)[] ?? list.ToArray();
        var walkerForTab = _automation.TreeWalkerFactory.GetRawViewWalker();
        var byRuntime = new Dictionary<string, Resolved>(allCoreMatches.Count, StringComparer.Ordinal);
        foreach (var m in allCoreMatches)
            if (m.Actual.RuntimeId.Length > 0) byRuntime[m.Actual.RuntimeId] = m.Item;
        var items = list.Select(x => x.Item).ToArray();
        var meta = new Dictionary<Resolved, (string ControlType, string Name, string AutomationId)>(list.Count);
        foreach (var x in list) meta[x.Item] = (x.Actual.ControlType, x.Actual.Name, x.Actual.AutomationId);
        var kept = new HashSet<Resolved>(CollapseDuplicateTabItems(items, it => meta[it], it =>
        {
            var par = Read(() => walkerForTab.GetParent(it.Element), null);
            if (par == null) return null;
            string pid = Read(() => RuntimeIdentity(par), "");
            return pid.Length > 0 && byRuntime.TryGetValue(pid, out var hit) ? hit : null;
        }), ReferenceEqualityComparer.Instance);
        return list.Where(x => kept.Contains(x.Item)).ToArray();
    }

    private (Resolved Winner, string Stage)? TryResolveAdaptiveFallback(
        WindowsElementSelector selector,
        WindowsWindowTarget target,
        IntPtr main,
        Scan mainScan,
        Context context,
        CancellationToken token)
    {
        const int maxAdaptiveCandidates = 64;
        int scopeProcess = ScopeOf(target, main).ProcessId;
        var nodes = mainScan.Nodes.ToDictionary(item => item.Key, StringComparer.Ordinal);
        var parts = new Dictionary<string, WindowsSelectorPart>(StringComparer.Ordinal);
        var webCache = new WebCaptureCache();
        bool hasWinRect = Native.GetWindowRect(main, out var winRect)
            && winRect.Right > winRect.Left && winRect.Bottom > winRect.Top;
        double winW = hasWinRect ? winRect.Right - winRect.Left : 1.0;
        double winH = hasWinRect ? winRect.Bottom - winRect.Top : 1.0;

        var pool = new List<(Resolved Item, WindowsElementSelector Actual, NormalizedRect? RelBounds)>();
        foreach (var node in mainScan.Nodes)
        {
            if (pool.Count >= maxAdaptiveCandidates) break;
            token.ThrowIfCancellationRequested();
            try
            {
                if (Read(() => node.Element.Properties.ProcessId.Value, 0) != scopeProcess) continue;
                string actualType = Read(() => SelectorType(node.Element), "");
                if (!AdaptiveSelectorScorer.CompatibleControlType(selector.ControlType, actualType)) continue;
                var actual = CaptureSelectorFromScan(node, nodes, parts, target, main, context, token, strict: false, webCache: webCache, evidence: true);
                NormalizedRect? rel = null;
                if (hasWinRect)
                {
                    var br = Read(() => node.Element.BoundingRectangle, Rectangle.Empty);
                    if (br.Width > 0 && br.Height > 0)
                    {
                        rel = new NormalizedRect(
                            Math.Clamp((br.Left - winRect.Left) / winW, 0.0, 1.0),
                            Math.Clamp((br.Top - winRect.Top) / winH, 0.0, 1.0),
                            Math.Clamp(br.Width / winW, 0.0, 1.0),
                            Math.Clamp(br.Height / winH, 0.0, 1.0));
                    }
                }
                var resolved = new Resolved(node.Element, main, NativeEditor(node.Element, target, main, false), VisibilityOf(node.Element, target));
                pool.Add((resolved, actual, rel));
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        if (pool.Count == 0) return null;

        Func<Resolved, double?>? verifyVisual = null;
        if (selector.UnifiedTarget is { VisualMicroTemplate: not null } packet && !Native.IsIconic(main))
        {
            verifyVisual = candidate =>
            {
                try
                {
                    var candBounds = Read(() => candidate.Element.BoundingRectangle, Rectangle.Empty);
                    if (candBounds.Width < 4 || candBounds.Height < 4) return null;
                    var capture = new GdiScreenCaptureProvider();
                    var frame = capture.CaptureWindowFastRoi(main, candBounds);
                    var hit = UnifiedTargetRouter.TryFindVisualTarget(frame, packet, candBounds, token, dumpOnFailure: false);
                    return hit.Found ? hit.Score : null;
                }
                catch { return null; }
            };
        }

        var result = AdaptiveSelectorScorer.SelectBestAdaptive(
            selector,
            pool,
            selector.UnifiedTarget?.WindowRelativeRoi,
            verifyVisual);

        if (result.Accepted && result.Winner != null)
        {
            MacroTrace.Info("driver", "funnel." + result.Stage, "Adaptive Bayesian selector recovered target.",
                new { stage = result.Stage, top1 = Math.Round(result.Top1Score, 1), top2 = Math.Round(result.Top2Score, 1), poolCount = pool.Count });
            return (result.Winner, result.Stage);
        }

        MacroTrace.Info("driver", "funnel.adaptive-rejected", "Adaptive selector did not pass safety gate.",
            new { reason = result.Reason, top1 = Math.Round(result.Top1Score, 1), top2 = Math.Round(result.Top2Score, 1), poolCount = pool.Count });
        return null;
    }

    private WindowsElementSelector CaptureSelector(AutomationElement element, WindowsWindowTarget target, IntPtr scope, Context context, CancellationToken token, string? nodeKey = null, bool strictWeb = false)
    {
        token.ThrowIfCancellationRequested();
        var part = Part(element);
        var ancestors = new List<WindowsSelectorPart>();
        var parentElements = new List<AutomationElement>();
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        string scopeId = RuntimeIdentity(_automation.FromHandle(scope));
        if (scopeId.Length == 0) throw MacroTrace.Failure(new WindowsOperationException("Element window scope identity could not be read."), "driver", "CaptureSelector");
        string rawId = Read(() => RuntimeIdentity(element), "");
        bool atRoot = rawId.Length > 0 && rawId == scopeId;
        var parent = atRoot ? null : walker.GetParent(element);
        bool scopeReached = atRoot;
        var seen = new HashSet<string>();
        for (int depth = 0; parent != null && depth < WindowsScopedSearch.MaximumDepth; depth++)
        {
            token.ThrowIfCancellationRequested();
            string id = RuntimeIdentity(parent);
            if (id == scopeId) { scopeReached = true; break; } // Scope root title/class is represented independently.
            if (id.Length > 0 && !seen.Add(id)) throw MacroTrace.Failure(new WindowsOperationException("Element ancestor chain contains a cycle."), "driver", "CaptureSelector");
            if (parent.Properties.ProcessId.Value != ScopeOf(target, scope).ProcessId) throw MacroTrace.Failure(new WindowsOperationException("Element is not in the selected window subtree."), "driver", "CaptureSelector");
            parentElements.Add(parent);
            var anchor = Part(parent);
            if (MeaningfulAnchor(anchor)) ancestors.Add(anchor);
            parent = walker.GetParent(parent);
        }
        if (!scopeReached) throw MacroTrace.Failure(new WindowsOperationException("Element window scope could not be verified or ancestor limit exceeded."), "driver", "CaptureSelector");
        string fallbackPath = !string.IsNullOrEmpty(nodeKey)
            ? nodeKey
            : string.Join("/", parentElements.AsEnumerable().Reverse().Select(p =>
            {
                string pid = Read(() => RuntimeIdentity(p), "");
                return pid.Length > 0 ? pid : SelectorType(p);
            }).Append(part.ControlType + ":" + part.Name));
        string elemId = EffectiveIdentity(element, fallbackPath);
        if (elemId.Length == 0) throw MacroTrace.Failure(new WindowsOperationException("Element identity could not be read (no RuntimeId and ancestor path to the target window could not be verified)."), "driver", "CaptureSelector");
        var web = TryCaptureWebSelector(element, parentElements, target, scope, context, token, nodeKey, strictWeb);
        if (web != null) return web;
        if (ancestors.Count > 16) throw MacroTrace.Failure(new WindowsOperationException("Selector exceeds ancestor limit."), "driver", "CaptureSelector");
        ancestors.Reverse();
        return new(elemId, part.AutomationId, part.ControlType, part.ClassName, part.Name) {
            FrameworkId = Read(() => element.Properties.FrameworkId.ValueOrDefault ?? "", ""),
            ScopeIsMain = IsMainScope(target, scope), ContentScope = ScopeOf(target, scope).Content, ScopeClassName = Native.ClassName(scope),
            ScopeName = IsMainScope(target, scope) ? "" : Native.WindowText(scope),
            Ancestors = ancestors, SelectedTabs = context.SelectedFor(nodeKey).Select(entry => entry.Part).ToList(),
            SelectedTabRuntimeIds = context.SelectedFor(nodeKey).Select(entry => entry.RuntimeId).Where(id => id.Length > 0).ToList()
        };
    }

    // strict: execution-time matching. A failed FrameworkId read must surface (→ Possible), not become "" and exclude
    // a twin. Inspection keeps the tolerant read.
    private WindowsElementSelector CaptureSelectorFromScan(Node node, Dictionary<string, Node> nodes,
        Dictionary<string, WindowsSelectorPart> parts, WindowsWindowTarget target, IntPtr scope, Context context, CancellationToken token, bool strict = false, WebCaptureCache? webCache = null, bool evidence = true)
    {
        // Both the tree inspector and AltGr point picker use the same web capture rules.
        string framework = strict ? node.Element.Properties.FrameworkId.ValueOrDefault ?? "" : Read(() => node.Element.Properties.FrameworkId.ValueOrDefault ?? "", "");
        if (framework == "Chrome")
        {
            var parents = new List<AutomationElement>();
            for (string? key = node.ParentKey; key != null && nodes.TryGetValue(key, out var ancestor); key = ancestor.ParentKey)
            {
                token.ThrowIfCancellationRequested(); parents.Add(ancestor.Element);
            }
            var web = TryCaptureWebSelector(node.Element, parents, target, scope, context, token, TabKey(target, scope, node.Key), strict, framework, webCache);
            if (web != null) return web;
        }
        WindowsSelectorPart Cached(Node item) {
            if (!parts.TryGetValue(item.Key, out var value)) parts[item.Key] = value = Part(item.Element);
            return value;
        }
        token.ThrowIfCancellationRequested(); var part = Cached(node);
        var ancestors = new List<WindowsSelectorPart>();
        string? parentKey = node.ParentKey; int depth = 0;
        while (parentKey != null && nodes.TryGetValue(parentKey, out var parent)) {
            token.ThrowIfCancellationRequested();
            if (++depth > WindowsScopedSearch.MaximumDepth) throw MacroTrace.Failure(new WindowsOperationException("Selector exceeds ancestor limit."), "driver", "CaptureSelectorFromScan");
            if (parent.ParentKey == null) break;
            var anchor = Cached(parent); if (MeaningfulAnchor(anchor)) ancestors.Add(anchor);
            parentKey = parent.ParentKey;
        }
        if (ancestors.Count > 16) throw MacroTrace.Failure(new WindowsOperationException("Selector exceeds ancestor limit."), "driver", "CaptureSelectorFromScan");
        ancestors.Reverse();
        string elemId = FallbackIdentity(
            node.RuntimeId,
            node.RuntimeId.Length > 0 ? IntPtr.Zero : Read(() => node.Element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero),
            node.Key);
        var selector = new WindowsElementSelector(elemId, part.AutomationId, part.ControlType, part.ClassName, part.Name) {
            FrameworkId = framework,
            ScopeIsMain = IsMainScope(target, scope), ContentScope = ScopeOf(target, scope).Content, ScopeClassName = Native.ClassName(scope),
            ScopeName = IsMainScope(target, scope) ? "" : Native.WindowText(scope), Ancestors = ancestors,
            SelectedTabs = context.SelectedFor(TabKey(target, scope, node.Key)).Select(entry => entry.Part).ToList(),
            SelectedTabRuntimeIds = context.SelectedFor(TabKey(target, scope, node.Key)).Select(entry => entry.RuntimeId).Where(id => id.Length > 0).ToList()
        };
        return evidence ? ComputeSiblingEvidence(selector, node.Element, token) : selector;
    }

    private WindowsElementInfo? TryBuildOrdinalCandidate(AutomationElement selected, WindowsElementInfo baseInfo, WindowsWindowTarget target, IntPtr scopeHandle, CancellationToken token)
    {
        if (baseInfo.Selector.SiblingOrdinal != null) return null;
        try
        {
            var ordSel = ComputeSiblingEvidence(baseInfo.Selector, selected, token);
            return ordSel.SiblingOrdinal == null ? null : Describe(selected, ordSel, baseInfo.Key, baseInfo.ParentKey, baseInfo.Depth, target, scopeHandle, token);
        }
        catch (WindowsObservationUnknownException) { return null; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private WindowsElementSelector UnnamedEvidence(WindowsElementSelector selector, AutomationElement element, CancellationToken token)
    {
        if (selector.Web || selector.Name.Length > 0 || selector.AutomationId.Length > 0) return selector;
        return ComputeSiblingEvidence(selector, element, token);
    }

    private WindowsElementSelector ComputeSiblingEvidence(WindowsElementSelector selector, AutomationElement element, CancellationToken token)
    {
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        var parent = walker.GetParent(element);
        if (parent == null) return selector;
        bool isSyntheticPath = selector.RuntimeId.StartsWith("path:", StringComparison.Ordinal);
        bool isSyntheticHwnd = selector.RuntimeId.StartsWith("hwnd:", StringComparison.Ordinal);
        var targetBounds = isSyntheticPath ? Read(() => element.BoundingRectangle, Rectangle.Empty) : Rectangle.Empty;
        var targetPart = isSyntheticPath ? Part(element) : default;
        var siblings = new List<(string RawId, string EffectiveId, string Type, string Name, bool IsTarget)>();
        for (var child = walker.GetFirstChild(parent); child != null; child = walker.GetNextSibling(child)) {
            token.ThrowIfCancellationRequested();
            if (siblings.Count >= 512) throw new WindowsObservationUnknownException("Sibling limit exceeded; order could not be verified.");
            string rawId = Read(() => RuntimeIdentity(child), "");
            string effId = rawId.Length > 0 ? rawId : EffectiveIdentity(child);
            bool isTarget;
            if (!isSyntheticPath && !isSyntheticHwnd)
                isTarget = rawId.Length > 0 && rawId == selector.RuntimeId;
            else if (isSyntheticHwnd)
                isTarget = effId == selector.RuntimeId;
            else
                isTarget = Read(() => child.Equals(element), false)
                    || (!targetBounds.IsEmpty && Read(() => child.BoundingRectangle, Rectangle.Empty) == targetBounds && Part(child) == targetPart);
            siblings.Add((rawId, effId, SelectorType(child), WindowsUiaProperties.Optional("Name", () => child.Properties.Name.ValueOrDefault ?? "", ""), isTarget));
        }
        int index = siblings.FindIndex(s => s.IsTarget);
        var nonEmptyRawIds = siblings.Where(s => s.RawId.Length > 0).Select(s => s.RawId).ToList();
        if (selector.RuntimeId.Length == 0 || index < 0 || siblings.Count(s => s.IsTarget) != 1
            || nonEmptyRawIds.Distinct(StringComparer.Ordinal).Count() != nonEmptyRawIds.Count)
            throw new WindowsObservationUnknownException("Sibling element identities could not be verified.");
        var handle = element.Properties.NativeWindowHandle.ValueOrDefault;
        int id = handle == IntPtr.Zero ? 0 : GetDlgCtrlID(handle);
        return selector with {
            NativeControlId = id == 0 ? null : id,
            SiblingOrdinal = siblings.Take(index + 1).Count(s => s.Type == selector.ControlType),
            PreviousSiblingName = index > 0 && siblings[index - 1].Name.Length > 0 ? siblings[index - 1].Name : null,
            NextSiblingName = index + 1 < siblings.Count && siblings[index + 1].Name.Length > 0 ? siblings[index + 1].Name : null,
        };
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);

    private static bool MeaningfulAnchor(WindowsSelectorPart part) => part.AutomationId.Length > 0 || part.Name.Length > 0
        || part.ControlType is "Tab" or "TabItem" or "Menu" or "MenuBar" or "List" or "Tree" or "DataGrid" or "Group";
    private WindowsElementSelector? TryCaptureWebSelector(AutomationElement element, IReadOnlyList<AutomationElement> parents,
        WindowsWindowTarget target, IntPtr scope, Context context, CancellationToken token, string? nodeKey, bool strict,
        string? framework = null, WebCaptureCache? cache = null)
    {
        framework ??= strict ? element.Properties.FrameworkId.ValueOrDefault ?? "" : Read(() => element.Properties.FrameworkId.ValueOrDefault ?? "", "");
        if (framework != "Chrome") return null;
        WindowsSelectorPart WebPart(AutomationElement item) {
            if (cache == null) return Part(item, web: true);
            if (!cache.Parts.TryGetValue(item, out var value)) cache.Parts[item] = value = Part(item, web: true);
            return value;
        }
        // Nearest Document is the element's web document; no browser chrome ancestor is retained.
        var part = WebPart(element);
        AutomationElement? document = part.ControlType == "Document" ? element : null;
        var anchors = new List<WindowsSelectorPart>();
        if (document == null)
            foreach (var parent in parents)
            {
                token.ThrowIfCancellationRequested();
                var anchor = WebPart(parent);
                if (anchor.ControlType == "Document") { document = parent; break; }
                if (WindowsSelectorMatching.MeaningfulWebAnchor(anchor)
                    && (strict || (anchor.AutomationId.Length <= 1024 && anchor.ClassName.Length <= 256 && anchor.Name.Length <= 2048)))
                    anchors.Add(anchor);
            }
        if (document == null) return null;
        if (!strict && ReferenceEquals(document, element))
        {
            if (!_webFreshness.TryGetValue(scope, out var freshness)) _webFreshness[scope] = freshness = new();
            freshness.Observe(RuntimeIdentity(document), document.Properties.Name.ValueOrDefault ?? "", Native.WindowText(scope));
        }
        // Read errors surface as Possible during resolution; never turn an unreadable URL into an unguarded match.
        if (cache == null || !cache.Origins.TryGetValue(document, out var identity)) {
            string url = document.Patterns.Value.PatternOrDefault?.Value.Value ?? "";
            identity = (WindowsSelectorMatching.WebOrigin(url), WindowsSelectorMatching.WebDocumentFingerprint(url));
            if (cache != null) cache.Origins[document] = identity;
        }
        var tabs = WindowsTabContext.IsScoped(context.Entries, nodeKey) ? context.SelectedFor(nodeKey) : new List<WindowsTabContext.Entry>();
        var aria = FastUia3Scanner.ReadAriaMetadata(element);
        return new(RuntimeIdentity(element), part.AutomationId, part.ControlType, "", part.Name) {
            Web = true, WebHost = identity.Origin, WebDocument = identity.Document,
            AriaRole = aria.AriaRole, AriaProperties = aria.AriaProperties, HelpText = aria.HelpText,
            FullDescription = aria.FullDescription, LandmarkType = aria.LandmarkType,
            // Capture four, but compare against ALL candidate anchors so inserted wrappers cannot push an anchor out.
            WebAnchors = strict ? anchors : anchors.Take(4).ToArray(), FrameworkId = framework,
            ScopeIsMain = IsMainScope(target, scope), ContentScope = ScopeOf(target, scope).Content,
            ScopeClassName = Native.ClassName(scope), ScopeName = IsMainScope(target, scope) ? "" : Native.WindowText(scope),
            SelectedTabs = tabs.Select(entry => entry.Part with { Name = "" }).ToList(),
            SelectedTabRuntimeIds = tabs.Select(entry => entry.RuntimeId).Where(id => id.Length > 0).ToList()
        };
    }

    private static ControlType TypeOf(AutomationElement element) => WindowsUiaProperties.Optional("ControlType/30003", () => element.ControlType, ControlType.Unknown);
    private static string SelectorType(AutomationElement element) => TypeOf(element) is var type && type != ControlType.Unknown ? type.ToString() : "";
    private static WindowsSelectorPart Part(AutomationElement element, bool web = false)
    {
        string type = SelectorType(element);
        // Native edit/document Name is often its *current text*, not a durable label.
        string name = type == "Document" || !web && type == "Edit" ? "" : WindowsUiaProperties.Optional("Name", () => element.Properties.Name.ValueOrDefault ?? "", "");
        return new(WindowsUiaProperties.Optional("AutomationId", () => element.Properties.AutomationId.ValueOrDefault ?? "", ""), type, WindowsUiaProperties.Optional("ClassName", () => element.Properties.ClassName.ValueOrDefault ?? "", ""), name);
    }
    private Context ScanContext(Scan scan, WindowsWindowTarget target, IntPtr scope, CancellationToken token)
    {
        var context = ConditionalContext(new Scan(new[] { scan.Nodes[0] }, true), target, scope, false, token);
        var keys = scan.Nodes.Where(n => n.RuntimeId.Length > 0).GroupBy(n => n.RuntimeId).ToDictionary(g => g.Key, g => g.Single().Key);
        keys["0"] = scan.Nodes[0].Key; // The query's scope root is the same pinned window root.
        return new(WindowsTabContext.Remap(context.Entries, keys));
    }
    private Context CaptureContext(Scan scan, CancellationToken token, IReadOnlySet<string>? queriedTabs = null)
    {
        var byKey = scan.Nodes.ToDictionary(item => item.Key, StringComparer.Ordinal);
        var entries = WindowsTabContext.Read(scan.Nodes, node => {
            token.ThrowIfCancellationRequested();
            if (TypeOf(node.Element) != ControlType.TabItem && queriedTabs?.Contains(node.RuntimeId) != true) return null;
            if (InsideDocument(node, byKey)) return null;
            bool selected = node.Element.Patterns.SelectionItem.PatternOrDefault?.IsSelected.Value
                ?? throw new WindowsObservationUnknownException("Tab selection could not be read; tab was not ignored.");
            string container = node.ParentKey ?? "";
            for (string? key = node.ParentKey; key != null && byKey.TryGetValue(key, out var ancestor); key = ancestor.ParentKey)
                if (TypeOf(ancestor.Element) == ControlType.Tab) { container = key; break; }
            var part = Part(node.Element);
            if (part.ControlType.Length == 0 && queriedTabs?.Contains(node.RuntimeId) == true) part = part with { ControlType = "TabItem" };
            return new WindowsTabContext.Entry(part, node.RuntimeId, container, selected);
        });
        return new(entries);
    }
    private static bool InsideDocument(Node node, Dictionary<string, Node> byKey)
    {
        try {
            for (string? key = node.ParentKey; key != null && byKey.TryGetValue(key, out var ancestor); key = ancestor.ParentKey)
                if (TypeOf(ancestor.Element) == ControlType.Document) return true;
        }
        catch { }
        return false;
    }
    // Tab containers come from the main scan; only main-scope node keys can be related to them.
    private static string? TabKey(WindowsWindowTarget target, IntPtr scope, string nodeKey) => scope.ToInt64() == target.Handle ? nodeKey : null;

    internal static (IReadOnlyList<string> Visited, bool Complete) WalkGraphIds<T>(
        T root, Func<T, string> getId, Func<T, IEnumerable<T>> getChildren,
        int maxNodes = MaximumNodes, int maxDepth = MaximumDepth)
    {
        var visited = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var activePath = new HashSet<string>(StringComparer.Ordinal);
        bool complete = true;
        void Visit(T element, int depth)
        {
            if (visited.Count >= maxNodes) { complete = false; return; }
            string id = getId(element);
            if (id.Length > 0)
            {
                if (activePath.Contains(id)) { complete = false; return; }
                if (!seen.Add(id)) return; // Duplicate RuntimeId from another branch: skip without marking the tree incomplete.
            }
            visited.Add(id);
            bool addedToPath = id.Length > 0 && activePath.Add(id);
            try
            {
                foreach (var child in getChildren(element))
                {
                    if (depth >= maxDepth) { complete = false; return; }
                    if (visited.Count >= maxNodes) { complete = false; return; }
                    Visit(child, depth + 1);
                }
            }
            finally
            {
                if (addedToPath) activePath.Remove(id);
            }
        }
        Visit(root, 0);
        return (visited, complete);
    }

    private Scan Walk(AutomationElement root, CancellationToken token, string keyPrefix = "")
    {
        ITreeWalker walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        var nodes = new List<Node>(); var seen = new HashSet<string>(StringComparer.Ordinal); var activePath = new HashSet<string>(StringComparer.Ordinal); var timer = Stopwatch.StartNew(); bool complete = true, timedOut = false; Exception? scanError = null;
        void Visit(AutomationElement element, string key, string? parent, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Count >= MaximumNodes || timer.ElapsedMilliseconds > 4500) { complete = false; return; }
            string id = Read(() => RuntimeIdentity(element), "");
            if (id.Length > 0)
            {
                if (activePath.Contains(id)) { complete = false; return; }
                if (!seen.Add(id)) return; // Duplicate RuntimeId from another branch (e.g. WinUI3 Paint): skip without marking the tree incomplete.
            }
            nodes.Add(new(element, key, parent, depth, id));
            bool addedToPath = id.Length > 0 && activePath.Add(id);
            try {
                var child = walker.GetFirstChild(element);
                if (child != null && depth >= MaximumDepth) { complete = false; return; }
                int index = 0;
                while (child != null) {
                    token.ThrowIfCancellationRequested();
                    if (nodes.Count >= MaximumNodes || timer.ElapsedMilliseconds > 4500) { complete = false; return; }
                    Visit(child, key + "/" + index++, key, depth + 1); child = walker.GetNextSibling(child);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { complete = false; timedOut |= IsProviderTimeout(ex); scanError ??= ex; }
            finally { if (addedToPath) activePath.Remove(id); }
        }
        Visit(root, keyPrefix + "0", null, 0);
        if (!complete) MacroTrace.Limited("driver", "scan-incomplete", "UIA tree scan incomplete.", new { count = nodes.Count, timedOut, elapsedMs = timer.ElapsedMilliseconds }, scanError);
        return new(nodes, complete, timedOut);
    }
}
