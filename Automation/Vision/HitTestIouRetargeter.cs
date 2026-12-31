using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using UIA = Interop.UIAutomationClient;

namespace CustomTouchpad;

internal readonly record struct HitTestRetargetResult(
    AutomationElement Element,
    CachedUiaSnapshot Snapshot,
    string Mode);

/// <summary>Redirects AltGr+click hits through transparent React/Electron Group wrappers to a meaningful child or ancestor (IoU >= 80%) using single-IPC caches. COM rule: GetParentElementBuildCache requires AutomationElementMode_Full.</summary>
internal static class HitTestIouRetargeter
{
    private static readonly int[] HitTestProps =
    {
        FastUia3Scanner.PropRuntimeId,
        FastUia3Scanner.PropBoundingRectangle,
        FastUia3Scanner.PropProcessId,
        FastUia3Scanner.PropControlType,
        FastUia3Scanner.PropName,
        FastUia3Scanner.PropAutomationId,
        FastUia3Scanner.PropClassName,
        FastUia3Scanner.PropHelpText,
        FastUia3Scanner.PropIsOffscreen,
        FastUia3Scanner.PropFrameworkId,
        FastUia3Scanner.PropAriaRole,
        FastUia3Scanner.PropAriaProperties,
        FastUia3Scanner.PropLandmarkType,
        FastUia3Scanner.PropFullDescription
    };

    internal static double ComputeIoU(Rectangle a, Rectangle b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0) return 0;
        var inter = Rectangle.Intersect(a, b);
        if (inter.Width <= 0 || inter.Height <= 0) return 0;
        double interArea = (double)inter.Width * inter.Height;
        double unionArea = (double)a.Width * a.Height + (double)b.Width * b.Height - interArea;
        return unionArea > 0 ? interArea / unionArea : 0;
    }

    internal static bool HasDurableIdentity(in CachedUiaSnapshot s)
        => !string.IsNullOrWhiteSpace(s.Name)
        || (!string.IsNullOrWhiteSpace(s.AutomationId) && !WindowsSelectorMatching.UnstableWebId(s.AutomationId))
        || !string.IsNullOrWhiteSpace(s.HelpText)
        || !string.IsNullOrWhiteSpace(s.FullDescription)
        || s.AriaRole is "button" or "link" or "tab" or "menuitem" or "treeitem" or "checkbox" or "radio";

    internal static bool IsTightParentWrap(Rectangle hitBounds, Rectangle parentBounds)
    {
        if (hitBounds.Width <= 0 || hitBounds.Height <= 0 || parentBounds.Width <= 0 || parentBounds.Height <= 0)
            return false;
        if (ComputeIoU(hitBounds, parentBounds) >= 0.80) return true;
        return parentBounds.Contains(hitBounds) && parentBounds.Width <= 280 && parentBounds.Height <= 120;
    }

    internal static bool IsOpaqueOverlayCandidate(in CachedUiaSnapshot snap, int childCount)
        => childCount == 0
        && snap.ControlType is "Pane" or "Group" or "Custom"
        && snap.Bounds.Width >= 300
        && snap.Bounds.Height >= 200;

    internal static bool IsInteractiveControlType(string controlType)
        => controlType is "Button" or "Hyperlink" or "TabItem" or "MenuItem" or "Edit"
            or "ComboBox" or "CheckBox" or "RadioButton" or "Slider" or "ListItem"
            or "TreeItem" or "SplitButton" or "Spinner" or "Thumb";

    internal static int SelectBestDocumentHit(IReadOnlyList<CachedUiaSnapshot> candidates, Point pt, int expectedProcessId)
    {
        int bestIndex = -1;
        bool bestDurable = false;
        bool bestInteractive = false;
        long bestArea = long.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var snap = candidates[i];
            if (snap.IsOffscreen || snap.Bounds.Width <= 0 || snap.Bounds.Height <= 0) continue;
            if (!snap.Bounds.Contains(pt)) continue;
            if (snap.ControlType is "Document" or "Window") continue;
            if (expectedProcessId > 0 && snap.ProcessId != expectedProcessId) continue;

            bool durable = HasDurableIdentity(in snap);
            bool interactive = IsInteractiveControlType(snap.ControlType);
            long area = (long)snap.Bounds.Width * snap.Bounds.Height;

            if (bestIndex < 0)
            {
                bestIndex = i;
                bestDurable = durable;
                bestInteractive = interactive;
                bestArea = area;
                continue;
            }

            if (durable != bestDurable)
            {
                if (durable)
                {
                    bestIndex = i;
                    bestDurable = true;
                    bestInteractive = interactive;
                    bestArea = area;
                }
                continue;
            }

            bool take;
            if (area == bestArea)
            {
                take = interactive && !bestInteractive;
            }
            else if (!bestInteractive && interactive && area <= bestArea * 1.15)
            {
                take = true;
            }
            else if (bestInteractive && !interactive)
            {
                take = area < bestArea * 0.85;
            }
            else
            {
                take = area < bestArea;
            }

            if (take)
            {
                bestIndex = i;
                bestDurable = durable;
                bestInteractive = interactive;
                bestArea = area;
            }
        }

        return bestIndex;
    }

    private static HitTestRetargetResult? TryPierceDocumentOverlay(
        UIA3Automation automation,
        UIA.IUIAutomation uia,
        IntPtr scopeWindow,
        Point pt,
        int expectedProcessId,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var root = uia.ElementFromHandle(scopeWindow);
            if (root == null) return null;

            var docCond = uia.CreatePropertyCondition(FastUia3Scanner.PropControlType, 50030);
            var docs = root.FindAll(UIA.TreeScope.TreeScope_Descendants, docCond);
            if (docs == null || docs.Length == 0) return null;

            var docCache = uia.CreateCacheRequest();
            docCache.TreeScope = UIA.TreeScope.TreeScope_Element;
            docCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
            foreach (int pid in HitTestProps) docCache.AddProperty(pid);

            var trueCond = uia.CreateTrueCondition();
            int docLimit = Math.Min(docs.Length, 4);
            for (int d = 0; d < docLimit; d++)
            {
                token.ThrowIfCancellationRequested();
                var doc = docs.GetElement(d);
                var r = doc.CurrentBoundingRectangle;
                if (pt.X < r.left || pt.X >= r.right || pt.Y < r.top || pt.Y >= r.bottom)
                    continue;

                var descendants = doc.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, trueCond, docCache);
                if (descendants == null || descendants.Length == 0) continue;

                int limit = Math.Min(descendants.Length, 4000);
                var snaps = new List<CachedUiaSnapshot>(limit);
                for (int i = 0; i < limit; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    snaps.Add(FastUia3Scanner.ReadSnapshot(descendants.GetElement(i)));
                }

                int bestIdx = SelectBestDocumentHit(snaps, pt, expectedProcessId);
                if (bestIdx >= 0)
                    return new HitTestRetargetResult(automation.WrapNativeElement(descendants.GetElement(bestIdx)), snaps[bestIdx], "document-pierce");
            }
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.document-pierce", "Belge katmanı delme sorgusu başarısız.", error: ex);
            return null;
        }
    }

    private static int LayerRank(in CachedUiaSnapshot snap)
    {
        if (snap.ControlType is "ListItem" or "DataItem" or "TreeItem") return 2;
        if (IsInteractiveControlType(snap.ControlType)) return 0;
        if (snap.ControlType is "Text" or "Image") return 1;
        if (AdaptiveSelectorScorer.IsSemanticContainer(snap.ControlType)) return 3;
        return 4;
    }

    private static bool IsBetterClusterCandidate(in CachedUiaSnapshot candidate, in CachedUiaSnapshot current)
    {
        bool cInt = IsInteractiveControlType(candidate.ControlType);
        bool curInt = IsInteractiveControlType(current.ControlType);
        if (cInt != curInt) return cInt;

        bool cDur = HasDurableIdentity(in candidate);
        bool curDur = HasDurableIdentity(in current);
        if (cDur != curDur) return cDur;

        long cArea = (long)candidate.Bounds.Width * candidate.Bounds.Height;
        long curArea = (long)current.Bounds.Width * current.Bounds.Height;
        return cArea < curArea;
    }

    internal static IReadOnlyList<int> SelectPeeledLayerIndices(
        IReadOnlyList<CachedUiaSnapshot> candidates,
        Point pt,
        Rectangle windowBounds,
        int expectedProcessId,
        int maxLayers = 5)
    {
        if (candidates.Count == 0 || maxLayers <= 0) return Array.Empty<int>();
        long windowArea = windowBounds.Width > 0 && windowBounds.Height > 0
            ? (long)windowBounds.Width * windowBounds.Height
            : 0;

        var kept = new List<int>();
        int fallbackShellIdx = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            var snap = candidates[i];
            if (snap.IsOffscreen || snap.Bounds.Width <= 0 || snap.Bounds.Height <= 0) continue;
            long area = (long)snap.Bounds.Width * snap.Bounds.Height;
            if (area <= 4 || !snap.Bounds.Contains(pt)) continue;
            if (expectedProcessId > 0 && snap.ProcessId != expectedProcessId) continue;
            if (string.Equals(snap.ControlType, "Window", StringComparison.Ordinal)) continue;

            if (windowArea > 0 && area >= windowArea * 0.85)
            {
                if (fallbackShellIdx < 0) fallbackShellIdx = i;
                continue;
            }

            if (snap.ControlType is "Pane" or "Group" or "Custom" or "Document"
                && !HasDurableIdentity(in snap)
                && !IsInteractiveControlType(snap.ControlType))
                continue;

            kept.Add(i);
        }

        if (kept.Count == 0)
            return fallbackShellIdx >= 0 ? new[] { fallbackShellIdx } : Array.Empty<int>();

        // Collapse geometric wrappers (IoU > 0.90 with tight inner Text/Image leaves).
        int n = kept.Count;
        int[] parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[rb] = ra;
        }

        for (int i = 0; i < n; i++)
        {
            var a = candidates[kept[i]];
            long areaA = (long)a.Bounds.Width * a.Bounds.Height;
            bool aInt = IsInteractiveControlType(a.ControlType);
            for (int j = i + 1; j < n; j++)
            {
                var b = candidates[kept[j]];
                if (ComputeIoU(a.Bounds, b.Bounds) > 0.90)
                {
                    Union(i, j);
                    continue;
                }
                long areaB = (long)b.Bounds.Width * b.Bounds.Height;
                bool bInt = IsInteractiveControlType(b.ControlType);
                if (aInt && b.ControlType is "Text" or "Image"
                    && a.Bounds.Contains(b.Bounds) && areaB >= areaA * 0.70)
                    Union(i, j);
                else if (bInt && a.ControlType is "Text" or "Image"
                    && b.Bounds.Contains(a.Bounds) && areaA >= areaB * 0.70)
                    Union(i, j);
            }
        }

        var winnersByCluster = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            int idx = kept[i];
            if (!winnersByCluster.TryGetValue(root, out int curIdx)
                || IsBetterClusterCandidate(candidates[idx], candidates[curIdx]))
            {
                winnersByCluster[root] = idx;
            }
        }

        var ordered = new List<int>(winnersByCluster.Values);
        ordered.Sort((x, y) =>
        {
            var sx = candidates[x];
            var sy = candidates[y];
            int rx = LayerRank(in sx).CompareTo(LayerRank(in sy));
            if (rx != 0) return rx;
            long ax = (long)sx.Bounds.Width * sx.Bounds.Height;
            long ay = (long)sy.Bounds.Width * sy.Bounds.Height;
            return ax.CompareTo(ay);
        });

        if (ordered.Count > maxLayers)
            ordered.RemoveRange(maxLayers, ordered.Count - maxLayers);
        return ordered;
    }

    private static void TryCollectDocumentHitsAtPoint(
        UIA.IUIAutomation uia,
        IntPtr scopeWindow,
        Point pt,
        int expectedProcessId,
        CancellationToken token,
        List<(UIA.IUIAutomationElement Raw, CachedUiaSnapshot Snap, string Mode)> pool)
    {
        try
        {
            var root = uia.ElementFromHandle(scopeWindow);
            if (root == null) return;
            var docCond = uia.CreatePropertyCondition(FastUia3Scanner.PropControlType, 50030);
            var docs = root.FindAll(UIA.TreeScope.TreeScope_Descendants, docCond);
            if (docs == null || docs.Length == 0) return;

            var docCache = uia.CreateCacheRequest();
            docCache.TreeScope = UIA.TreeScope.TreeScope_Element;
            docCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
            foreach (int pid in HitTestProps) docCache.AddProperty(pid);

            var trueCond = uia.CreateTrueCondition();
            int docLimit = Math.Min(docs.Length, 4);
            for (int d = 0; d < docLimit; d++)
            {
                token.ThrowIfCancellationRequested();
                var doc = docs.GetElement(d);
                var r = doc.CurrentBoundingRectangle;
                if (pt.X < r.left || pt.X >= r.right || pt.Y < r.top || pt.Y >= r.bottom)
                    continue;
                var descendants = doc.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, trueCond, docCache);
                if (descendants == null || descendants.Length == 0) continue;
                int limit = Math.Min(descendants.Length, 4000);
                for (int i = 0; i < limit; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    var el = descendants.GetElement(i);
                    var snap = FastUia3Scanner.ReadSnapshot(el);
                    if (snap.IsOffscreen || !snap.Bounds.Contains(pt)) continue;
                    if (snap.ControlType is "Document" or "Window") continue;
                    if (expectedProcessId > 0 && snap.ProcessId != expectedProcessId) continue;
                    pool.Add((el, snap, "document-pierce"));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.document-collect", "Belge içi katman adayları toplanamadı.", error: ex);
        }
    }

    private static void TryCollectChildHitsAtPoint(
        UIA.IUIAutomation uia,
        UIA.IUIAutomationElement start,
        string startControlType,
        Point pt,
        int expectedProcessId,
        CancellationToken token,
        Action<UIA.IUIAutomationElement?, CachedUiaSnapshot, string> tryAdd)
    {
        if (startControlType is not ("Menu" or "MenuBar" or "ToolBar" or "Pane" or "Group" or "Window" or "List" or "Tab" or "Custom" or "ComboBox" or "Tree"))
            return;

        try
        {
            var cache = uia.CreateCacheRequest();
            cache.TreeScope = UIA.TreeScope.TreeScope_Element;
            cache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
            foreach (int pid in HitTestProps) cache.AddProperty(pid);
            var walker = uia.RawViewWalker;

            int visited = 0;
            void Walk(UIA.IUIAutomationElement node, int depth)
            {
                if (depth > 4 || visited >= 64) return;
                UIA.IUIAutomationElement? child;
                try { child = walker.GetFirstChildElementBuildCache(node, cache); }
                catch { return; }

                while (child != null && visited < 64)
                {
                    token.ThrowIfCancellationRequested();
                    visited++;
                    var snap = FastUia3Scanner.ReadSnapshot(child);
                    if (expectedProcessId <= 0 || snap.ProcessId == expectedProcessId)
                    {
                        bool hasBounds = snap.Bounds.Width > 0 && snap.Bounds.Height > 0;
                        if (!snap.IsOffscreen && hasBounds && snap.Bounds.Contains(pt))
                        {
                            tryAdd(child, snap, "layer-child");
                            if (depth < 4)
                                Walk(child, depth + 1);
                        }
                        else if (!hasBounds && depth == 0)
                        {
                            Walk(child, depth + 1);
                        }
                    }
                    try { child = walker.GetNextSiblingElementBuildCache(child, cache); }
                    catch { break; }
                }
            }

            Walk(start, 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.layer-child", "Bounded child hit-walk failed.", error: ex);
        }
    }

    internal static IReadOnlyList<HitTestRetargetResult> ResolveLayersAtPoint(
        UIA3Automation automation,
        Point pt,
        int expectedProcessId,
        CancellationToken token,
        IntPtr scopeWindow = default,
        int maxLayers = 5)
    {
        var primary = ResolveAtPoint(automation, pt, expectedProcessId, token, scopeWindow);
        if (!primary.HasValue) return Array.Empty<HitTestRetargetResult>();

        var uia = automation.NativeAutomation;
        var winBounds = Rectangle.Empty;
        if (scopeWindow != IntPtr.Zero)
        {
            try
            {
                var rootEl = uia.ElementFromHandle(scopeWindow);
                if (rootEl != null)
                {
                    var wr = rootEl.CurrentBoundingRectangle;
                    winBounds = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("vision", "hittest.window-bounds", "Pencere sınırları okunamadı.", error: ex);
            }
        }

        var pool = new List<(UIA.IUIAutomationElement Raw, CachedUiaSnapshot Snap, string Mode)>();
        var seenRuntime = new HashSet<string>(StringComparer.Ordinal);
        void TryAdd(UIA.IUIAutomationElement? rawEl, CachedUiaSnapshot snap, string mode)
        {
            if (rawEl == null) return;
            string rid = snap.RuntimeId;
            if (rid.Length > 0 && !seenRuntime.Add(rid)) return;
            pool.Add((rawEl, snap, mode));
        }

        if ((primary.Value.Element.FrameworkAutomationElement as UIA3FrameworkAutomationElement)?.NativeElement is { } primaryRaw)
        {
            TryAdd(primaryRaw, primary.Value.Snapshot, primary.Value.Mode);
            TryCollectChildHitsAtPoint(uia, primaryRaw, primary.Value.Snapshot.ControlType, pt, expectedProcessId, token, TryAdd);
        }
        if (pool.Count <= 1 && scopeWindow != IntPtr.Zero)
        {
            try
            {
                var scopeCache = uia.CreateCacheRequest();
                scopeCache.TreeScope = UIA.TreeScope.TreeScope_Element;
                scopeCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
                foreach (int pid in HitTestProps) scopeCache.AddProperty(pid);
                var scopeEl = uia.ElementFromHandleBuildCache(scopeWindow, scopeCache);
                if (scopeEl != null)
                {
                    var scopeSnap = FastUia3Scanner.ReadSnapshot(scopeEl);
                    if (expectedProcessId <= 0 || scopeSnap.ProcessId == expectedProcessId)
                        TryCollectChildHitsAtPoint(uia, scopeEl, scopeSnap.ControlType, pt, expectedProcessId, token, TryAdd);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("vision", "hittest.scope-child", "Scope child hit-walk failed.", error: ex);
            }
        }

        // Walk up to 6 ancestors above the primary hit target.
        try
        {
            var cache = uia.CreateCacheRequest();
            cache.TreeScope = UIA.TreeScope.TreeScope_Element;
            cache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
            foreach (int pid in HitTestProps) cache.AddProperty(pid);
            var walker = uia.RawViewWalker;
            if ((primary.Value.Element.FrameworkAutomationElement as UIA3FrameworkAutomationElement)?.NativeElement is { } cur)
            {
                for (int hop = 0; hop < 6; hop++)
                {
                    token.ThrowIfCancellationRequested();
                    var par = walker.GetParentElementBuildCache(cur, cache);
                    if (par == null) break;
                    var parSnap = FastUia3Scanner.ReadSnapshot(par);
                    if (expectedProcessId > 0 && parSnap.ProcessId != expectedProcessId) break;
                    if (parSnap.ControlType is "Document" or "Window") break;
                    TryAdd(par, parSnap, "layer-ancestor");
                    cur = par;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.layer-ancestor", "Katman ata taraması başarısız.", error: ex);
        }

        if (primary.Value.Mode == "document-pierce" && scopeWindow != IntPtr.Zero)
        {
            var docPool = new List<(UIA.IUIAutomationElement Raw, CachedUiaSnapshot Snap, string Mode)>();
            TryCollectDocumentHitsAtPoint(uia, scopeWindow, pt, expectedProcessId, token, docPool);
            foreach (var item in docPool)
                TryAdd(item.Raw, item.Snap, item.Mode);
        }

        if (pool.Count <= 1) return new[] { primary.Value };

        var snaps = new CachedUiaSnapshot[pool.Count];
        for (int i = 0; i < pool.Count; i++) snaps[i] = pool[i].Snap;
        var indices = SelectPeeledLayerIndices(snaps, pt, winBounds, expectedProcessId, maxLayers);
        if (indices.Count == 0) return new[] { primary.Value };

        var results = new List<HitTestRetargetResult>(indices.Count);
        foreach (int idx in indices)
        {
            var entry = pool[idx];
            results.Add(new HitTestRetargetResult(automation.WrapNativeElement(entry.Raw), entry.Snap, entry.Mode));
        }
        return results;
    }

    internal static HitTestRetargetResult? ResolveAtPoint(
        UIA3Automation automation,
        Point pt,
        int expectedProcessId,
        CancellationToken token,
        IntPtr scopeWindow = default)
    {
        token.ThrowIfCancellationRequested();
        var uia = automation.NativeAutomation;
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UIA.TreeScope.TreeScope_Element | UIA.TreeScope.TreeScope_Children;
        cache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
        foreach (int pid in HitTestProps) cache.AddProperty(pid);

        UIA.IUIAutomationElement? hit;
        try
        {
            hit = uia.ElementFromPointBuildCache(new UIA.tagPOINT { x = pt.X, y = pt.Y }, cache);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.from-point", "ElementFromPointBuildCache sorgusu başarısız.", error: ex);
            return null;
        }
        if (hit == null) return null;

        var hitSnap = FastUia3Scanner.ReadSnapshot(hit);
        if (HasDurableIdentity(in hitSnap))
        {
            if (string.Equals(hitSnap.ControlType, "ListItem", StringComparison.Ordinal))
            {
                try
                {
                    var children = hit.GetCachedChildren();
                    int count = children?.Length ?? 0;
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var ch = children!.GetElement(i);
                        var chSnap = FastUia3Scanner.ReadSnapshot(ch);
                        if (expectedProcessId > 0 && chSnap.ProcessId != expectedProcessId) continue;
                        if (string.Equals(chSnap.ControlType, "Button", StringComparison.Ordinal)
                            && ComputeIoU(hitSnap.Bounds, chSnap.Bounds) >= 0.80)
                            return new HitTestRetargetResult(automation.WrapNativeElement(ch), chSnap, "iou-child");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("vision", "hittest.listitem-children", "ListItem çocuk düğmesi taranamadı.", error: ex);
                }
            }
            return new HitTestRetargetResult(automation.WrapNativeElement(hit), hitSnap, "direct");
        }

        // Look for an identified level-1 cached child with IoU >= 80% (zero extra IPC).
        int hitChildCount = 0;
        try
        {
            var children = hit.GetCachedChildren();
            int count = children?.Length ?? 0;
            hitChildCount = count;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var ch = children!.GetElement(i);
                var chSnap = FastUia3Scanner.ReadSnapshot(ch);
                if (expectedProcessId > 0 && chSnap.ProcessId != expectedProcessId) continue;
                if (ComputeIoU(hitSnap.Bounds, chSnap.Bounds) >= 0.80 && HasDurableIdentity(in chSnap))
                    return new HitTestRetargetResult(automation.WrapNativeElement(ch), chSnap, "iou-child");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.iou-children", "IoU çocuk öğe taraması başarısız.", error: ex);
        }

        // Otherwise walk up to 3 ancestors via RawViewWalker.GetParentElementBuildCache.
        try
        {
            var walker = uia.RawViewWalker;
            var cur = hit;
            for (int hop = 0; hop < 3; hop++)
            {
                token.ThrowIfCancellationRequested();
                var par = walker.GetParentElementBuildCache(cur, cache);
                if (par == null) break;
                var parSnap = FastUia3Scanner.ReadSnapshot(par);
                if (expectedProcessId > 0 && parSnap.ProcessId != expectedProcessId) break;
                if (parSnap.ControlType is "Document" or "Window") break;
                if (IsTightParentWrap(hitSnap.Bounds, parSnap.Bounds) && HasDurableIdentity(in parSnap))
                    return new HitTestRetargetResult(automation.WrapNativeElement(par), parSnap, "iou-parent");
                cur = par;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("vision", "hittest.iou-parent", "IoU ata öğe taraması başarısız.", error: ex);
        }

        if (scopeWindow != IntPtr.Zero && IsOpaqueOverlayCandidate(in hitSnap, hitChildCount))
        {
            var pierced = TryPierceDocumentOverlay(automation, uia, scopeWindow, pt, expectedProcessId, token);
            if (pierced.HasValue) return pierced.Value;
        }

        return new HitTestRetargetResult(automation.WrapNativeElement(hit), hitSnap, "needs-container-roi");
    }
}

/// <summary>Two-tick hover debouncer: suppresses UIA queries while the cursor moves and allows evaluation once after two consecutive ticks at the same point (~98.5% fewer IPC calls).</summary>
internal sealed class TwoTickDwellGate
{
    private Point? _lastSampled;
    private Point? _lastEvaluated;
    private IntPtr _lastWindow;

    internal bool ShouldQuery(Point current, IntPtr window)
    {
        if (_lastSampled != current)
        {
            _lastSampled = current;
            return false;
        }
        if (_lastEvaluated == current && _lastWindow == window)
            return false;
        _lastEvaluated = current;
        _lastWindow = window;
        return true;
    }

    internal void Reset()
    {
        _lastSampled = null;
        _lastEvaluated = null;
        _lastWindow = IntPtr.Zero;
    }
}
