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
    public WindowsInspection ReadWindowContext(IntPtr window, WindowsWindowTarget expected, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 7000); var token = deadline.Token;
        var main = WindowsWindowResolver.Resolve(window);
        var target = CaptureTarget(main, WindowsPackageIdentity.Legacy(expected));
        if (!WindowsScopeRules.SameApplication(expected, target))
            throw new WindowsOperationException("Select a window of the same app; exe, install root, and class family must match.");
        ValidateTarget(target, token);
        // Read only window/tab/document identity. No point lookup, action capability inspection or recording.
        var root = _automation.FromHandle(main);
        var path = new Scan(new[] { new Node(root, "0", null, 0, RuntimeIdentity(root)) }, true);
        var context = ConditionalContext(path, target, main, false, token);
        var selector = new WindowsElementSelector(RuntimeIdentity(root), "", "Window", target.ClassName, target.Title) {
            ScopeClassName = target.ClassName, SelectedTabs = context.SelectedFor(null).Select(e => e.Part).ToList() };
        var elements = new List<WindowsElementInfo> { new("0", null, 0, target.Title, "Window", selector,
            Rectangle.Empty, false, false, "Window context only") };
        // Window-only rescue also needs the current web page identity. Read only Documents and their
        // verified parent paths; no page text, point lookup or action-capability inspection is performed.
        var documents = root.FindAllDescendants(_automation.ConditionFactory.ByControlType(ControlType.Document));
        if (documents.Length > WindowsScopedSearch.MaximumDocuments) throw new WindowsObservationUnknownException("Web document search limit exceeded.");
        foreach (var document in documents) {
            token.ThrowIfCancellationRequested();
            if (document.Properties.FrameworkId.ValueOrDefault != "Chrome") continue;
            var documentPath = PathToScope(document, main, token);
            var node = documentPath.Nodes[^1];
            var documentSelector = CaptureSelectorFromScan(node, documentPath.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal),
                new(), target, main, context, token, strict: true);
            if (!documentSelector.Web) throw new WindowsObservationUnknownException("Web document scope could not be verified.");
            elements.Add(new(node.Key, node.ParentKey, node.Depth, "", "Document", documentSelector,
                Rectangle.Empty, false, false, "Web document ID only"));
        }
        ValidateTarget(target, token);
        if (Native.WindowText(main) != target.Title) throw new WindowsOperationException("Window title changed during selection; please re-select.");
        return new(target, elements, "Window, selected tabs, and web document ID read.");
    }

    public WindowsInspection Inspect(IntPtr window, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 7000);
        IntPtr main = WindowsWindowResolver.Resolve(window);
        var target = CaptureTarget(main);
        target = target with { HostedContent = CaptureHostedContent(main, target.ProcessId, out string hostedNotice) };
        WakeAccessibility(target, deadline.Token);
        return InspectTarget(target, deadline.Token, hostedNotice);
    }

    public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 7000);
        ValidateTarget(target, deadline.Token);
        WakeAccessibility(target, deadline.Token);
        return InspectTarget(target, deadline.Token);
    }

    public WindowsWindowTarget VerifyTargetForFocus(WindowsWindowTarget target, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 7000);
        ValidateTarget(target, deadline.Token);
        return CaptureTarget((IntPtr)target.Handle);
    }

    public bool IsPageLoading(WindowsWindowTarget target)
    {
        EnsureThread();
        if (!WebReadinessProbe.IsChromiumApp(target)) return false;
        try { return WebReadinessProbe.IsPageLoading(_automation.FromHandle((IntPtr)target.Handle)); }
        catch { return false; }
    }

    public bool WaitForPageReady(WindowsWindowTarget target, CancellationToken token, int maxWaitMs = 10_000)
    {
        EnsureThread();
        if (!WebReadinessProbe.IsChromiumApp(target)) return false;
        try { return WebReadinessProbe.WaitForPageReady(_automation.FromHandle((IntPtr)target.Handle), token, maxWaitMs); }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private const int RontgenMaxLayers = 14;

    private static List<(HitTestRetargetResult Layer, RontgenLayerScoreResult Score)> ScoreAndSortLayers(
        IReadOnlyList<HitTestRetargetResult> layers,
        Rectangle windowBounds)
    {
        var scored = new List<(HitTestRetargetResult Layer, RontgenLayerScoreResult Score, long Area, int OrigIdx)>(layers.Count);
        for (int i = 0; i < layers.Count; i++)
        {
            var snap = layers[i].Snapshot;
            bool isInteractive = HitTestIouRetargeter.IsInteractiveControlType(snap.ControlType);
            bool isButton = snap.ControlType is "Button" or "SplitButton" or "Hyperlink";
            bool isToggle = snap.ControlType is "CheckBox" or "RadioButton" or "ToggleSwitch";
            bool isRange = snap.ControlType is "Slider" or "Spinner";
            bool isEdit = string.Equals(snap.ControlType, "Edit", StringComparison.OrdinalIgnoreCase);
            bool isRichDoc = string.Equals(snap.ClassName, "RichEditD2DPT", StringComparison.OrdinalIgnoreCase);
            bool isCombo = string.Equals(snap.ControlType, "ComboBox", StringComparison.OrdinalIgnoreCase);
            bool isSelectable = snap.ControlType is "TabItem" or "ListItem" or "TreeItem" or "RadioButton";
            bool isOpaque = HitTestIouRetargeter.IsOpaqueOverlayCandidate(snap, childCount: 0)
                && !isInteractive && string.IsNullOrWhiteSpace(snap.Name);

            var res = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                Snapshot: snap,
                WindowBounds: windowBounds,
                HasInvoke: isButton || string.Equals(snap.ClassName, "AppBarButton", StringComparison.OrdinalIgnoreCase),
                IsFakeInvoke: false,
                HasToggle: isToggle,
                HasRangeValue: isRange,
                HasValue: isEdit || isCombo,
                HasText: isEdit || isRichDoc,
                HasExpandCollapse: isCombo,
                HasSelectionItem: isSelectable,
                IsReadOnly: false,
                IsOpaqueOverlay: isOpaque));

            long area = (long)Math.Max(0, snap.Bounds.Width) * Math.Max(0, snap.Bounds.Height);
            scored.Add((layers[i], res, area, i));
        }

        scored.Sort((a, b) =>
        {
            int cmp = b.Score.Score.CompareTo(a.Score.Score);
            if (cmp != 0) return cmp;
            cmp = a.Area.CompareTo(b.Area);
            if (cmp != 0) return cmp;
            return a.OrigIdx.CompareTo(b.OrigIdx);
        });

        var result = new List<(HitTestRetargetResult, RontgenLayerScoreResult)>(scored.Count);
        foreach (var item in scored)
            result.Add((item.Layer, item.Score));
        return result;
    }

    public WindowsInspection InspectPointPreview(IntPtr window, Point point, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 1200); var token = deadline.Token;
        IntPtr main = WindowsWindowResolver.Resolve(window);
        if (main == IntPtr.Zero)
            throw new WindowsOperationException("No application window found to preview.");
        var target = CaptureTarget(main);
        IntPtr hitHwnd = Native.WindowFromPoint(new Native.NativePoint { X = point.X, Y = point.Y });
        IntPtr scopeHandle = hitHwnd != IntPtr.Zero ? Win32SharedNative.GetAncestor(hitHwnd, 2) : IntPtr.Zero;
        if (scopeHandle == IntPtr.Zero || WindowsWindowResolver.Resolve(scopeHandle) != main)
            scopeHandle = main;
        Rectangle winBounds = Win32SharedNative.GetWindowRect(scopeHandle, out var wr)
            ? Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom)
            : Rectangle.Empty;
        var rawLayers = HitTestIouRetargeter.ResolveLayersAtPoint(_automation, point, target.ProcessId, token, scopeHandle, maxLayers: RontgenMaxLayers);
        if (rawLayers.Count > 0)
        {
            var sorted = ScoreAndSortLayers(rawLayers, winBounds);
            var infos = new List<WindowsElementInfo>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                var el = sorted[i].Layer.Element;
                var snap = sorted[i].Layer.Snapshot;
                string runtimeId = string.IsNullOrEmpty(snap.RuntimeId) ? Read(() => RuntimeIdentity(el), "") : snap.RuntimeId;
                string autoId = !string.IsNullOrEmpty(snap.AutomationId) ? snap.AutomationId : Read(() => el.Properties.AutomationId.ValueOrDefault ?? "", "");
                string ctrlType = !string.IsNullOrEmpty(snap.ControlType) ? snap.ControlType : Read(() => SelectorType(el), "");
                string className = !string.IsNullOrEmpty(snap.ClassName) ? snap.ClassName : Read(() => el.Properties.ClassName.ValueOrDefault ?? "", "");
                string name = !string.IsNullOrEmpty(snap.Name) ? snap.Name : Read(() => el.Properties.Name.ValueOrDefault ?? "", "");
                var bounds = !snap.Bounds.IsEmpty ? snap.Bounds : Read(() => el.BoundingRectangle, Rectangle.Empty);
                var sel = new WindowsElementSelector(runtimeId, autoId, ctrlType, className, name);
                string hint = RontgenLayerScorer.FormatPreviewHint(sorted[i].Score, snap);
                infos.Add(new WindowsElementInfo($"preview:{i}:{runtimeId}", null, i, name, ctrlType, sel, bounds, false, false, hint));
            }
            return new WindowsInspection(target, infos, "") { PointElement = infos[0] };
        }
        var fallback = _automation.FromPoint(point)
            ?? throw new WindowsOperationException("No accessible element found at this point.");
        string fbRid = Read(() => RuntimeIdentity(fallback), "");
        string fbAutoId = Read(() => fallback.Properties.AutomationId.ValueOrDefault ?? "", "");
        string fbCtrlType = Read(() => SelectorType(fallback), "");
        string fbClassName = Read(() => fallback.Properties.ClassName.ValueOrDefault ?? "", "");
        string fbName = Read(() => fallback.Properties.Name.ValueOrDefault ?? "", "");
        var fbBounds = Read(() => fallback.BoundingRectangle, Rectangle.Empty);
        var fbSel = new WindowsElementSelector(fbRid, fbAutoId, fbCtrlType, fbClassName, fbName);
        var fbInfo = new WindowsElementInfo("preview:" + fbRid, null, 0, fbName, fbCtrlType, fbSel, fbBounds, false, false, "");
        return new WindowsInspection(target, new List<WindowsElementInfo> { fbInfo }, "") { PointElement = fbInfo };
    }

    public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken cancellationToken)
    {
        EnsureThread(); using var deadline = Deadline(cancellationToken, 7000); var token = deadline.Token;
        int requestedLayer = Interlocked.Exchange(ref _pendingPickLayerIndex, -1);
        string? requestedRuntimeId = Interlocked.Exchange(ref _pendingPickRuntimeId, null);
        IntPtr main = WindowsWindowResolver.Resolve(window);
        var target = CaptureTarget(main);
        target = target with { HostedContent = CaptureHostedContent(main, target.ProcessId, out _) };
        WakeAccessibility(target, token);
        if (WindowsWindowResolver.At(point) != main)
            throw MacroTrace.Failure(new WindowsOperationException("Element at point does not belong to selected app; draft preserved."), "driver", "pick-element");
        IntPtr hit = Native.WindowFromPoint(new Native.NativePoint { X = point.X, Y = point.Y });
        IntPtr scopeHandle = Win32SharedNative.GetAncestor(hit, 2);
        if (WindowsWindowResolver.Resolve(scopeHandle) != main) throw MacroTrace.Failure(new WindowsOperationException("Could not verify popup window owner."), "driver", "pick-element");
        int expectedPid = target.HostedContent == null ? target.ProcessId : 0;
        HitTestRetargetResult? hitTest = null;
        if (requestedLayer >= 0 || !string.IsNullOrEmpty(requestedRuntimeId))
        {
            Rectangle winBounds = Win32SharedNative.GetWindowRect(main, out var wr)
                ? Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom)
                : Rectangle.Empty;
            var rawLayers = HitTestIouRetargeter.ResolveLayersAtPoint(_automation, point, expectedPid, token, scopeHandle, maxLayers: RontgenMaxLayers);
            if (rawLayers.Count > 0)
            {
                var sorted = ScoreAndSortLayers(rawLayers, winBounds);
                if (!string.IsNullOrEmpty(requestedRuntimeId))
                {
                    foreach (var item in sorted)
                    {
                        string rid = string.IsNullOrEmpty(item.Layer.Snapshot.RuntimeId)
                            ? Read(() => RuntimeIdentity(item.Layer.Element), "")
                            : item.Layer.Snapshot.RuntimeId;
                        if (string.Equals(rid, requestedRuntimeId, StringComparison.Ordinal))
                        {
                            hitTest = item.Layer;
                            break;
                        }
                    }
                }
                if (hitTest == null && requestedLayer >= 0)
                    hitTest = sorted[Math.Clamp(requestedLayer, 0, sorted.Count - 1)].Layer;
            }
        }
        else
        {
            hitTest = HitTestIouRetargeter.ResolveAtPoint(_automation, point, expectedPid, token, scopeHandle);
        }
        var selected = hitTest?.Element ?? _automation.FromPoint(point)
            ?? throw MacroTrace.Failure(new WindowsOperationException("No accessible element found at this point."), "driver", "pick-element");
        if (hitTest is { Mode: "iou-child" or "iou-parent" or "document-pierce" })
            MacroTrace.Info("driver", "hit-test.retarget", "Transparent wrapper retargeted via IoU to identified target.", new { mode = hitTest.Value.Mode, type = hitTest.Value.Snapshot.ControlType, name = hitTest.Value.Snapshot.Name });
        int selectedProcess = selected.Properties.ProcessId.Value;
        if (selectedProcess != target.ProcessId)
        {
            // Only the verified embedded content, and only when the point really lies inside its window.
            var hosted = target.HostedContent;
            if (hosted == null || selectedProcess != hosted.ProcessId || scopeHandle != main
                || hit.ToInt64() != hosted.Handle && !Native.IsChild((IntPtr)hosted.Handle, hit))
                throw MacroTrace.Failure(new WindowsOperationException("Element belongs to another process and is not verified window content; skipped."), "driver", "pick-element");
            scopeHandle = (IntPtr)hosted.Handle;
        }
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        if (TypeOf(selected) == ControlType.TitleBar) {
            var owner = walker.GetParent(selected);
            if (owner != null && TypeOf(owner) == ControlType.Window && owner.Properties.ProcessId.Value == selectedProcess) selected = owner;
        }
        var original = selected;
        if (scopeHandle != main && selectedProcess == target.ProcessId)
        {
            bool reachesScope = false;
            try { PathToScope(selected, scopeHandle, token); reachesScope = true; }
            catch (OperationCanceledException) { throw; }
            catch { reachesScope = false; }
            if (!reachesScope)
            {
                bool reachesMain = false;
                try { PathToScope(selected, main, token); reachesMain = true; }
                catch (OperationCanceledException) { throw; }
                catch { reachesMain = false; }
                if (reachesMain)
                {
                    MacroTrace.Info("driver", "pick.ghost-popup-fallback", "Used main window scope instead of ghost popup.", new { popupClass = Native.ClassName(scopeHandle) });
                    scopeHandle = main;
                }
            }
        }
        string scopeId = RuntimeIdentity(_automation.FromHandle(scopeHandle));
        if (scopeId.Length == 0) throw new WindowsOperationException("Selection scope identity could not be read.");
        bool InScope(AutomationElement e)
        {
            token.ThrowIfCancellationRequested();
            if (e.Properties.ProcessId.Value != selectedProcess) return false;
            PathToScope(e, scopeHandle, token); // must terminate at this exact root, never a neighbouring scope
            return true;
        }
        bool IsScopeRoot(AutomationElement e) => RuntimeIdentity(e) == scopeId;
        selected = WindowsAncestorPromotion.Promote(selected, e => walker.GetParent(e), e => SelectorType(e),
            HasDirectAction, InScope, IsScopeRoot);
        if (ReferenceEquals(original, selected) && SelectorType(selected) == "Edit")
            selected = WindowsAncestorPromotion.PromoteReadOnlyCell(selected, e => walker.GetParent(e), e => SelectorType(e),
                HasDirectAction, InScope, IsScopeRoot);
        bool promoted = !ReferenceEquals(original, selected);
        string? promotedFrom = promoted ? TypeOf(original) + " '" + Read(() => original.Name, "") + "'" : null;
        string? promotedTo = promoted ? TypeOf(selected) + " '" + Read(() => selected.Name, "") + "'" : null;
        string promotionNotice = promoted ? " Selected actionable parent instead of inner element: " + promotedTo : "";
        if (selected.Properties.FrameworkId.ValueOrDefault == "Chrome") {
            var path = PathToScope(selected, scopeHandle, token);
            var scopedContext = ConditionalContext(path, target, scopeHandle, true, token);
            var scopedSelector = CaptureSelectorFromScan(path.Nodes[^1], path.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal), new(),
                target, scopeHandle, scopedContext, token, strict: false);
            if (scopedSelector.Web) {
                var leafBounds = Read(() => selected.BoundingRectangle, Rectangle.Empty);
                long leafArea = Math.Max(1L, (long)leafBounds.Width * leafBounds.Height);
                if (WindowsRecording.IdentityError(scopedSelector) != null)
                {
                    var promotedWeb = WindowsAncestorPromotion.PromoteIdentifiable(
                        selected,
                        e => walker.GetParent(e),
                        e => SelectorType(e),
                        e => !string.IsNullOrWhiteSpace(Read(() => e.Name, ""))
                            || (Read(() => e.AutomationId, "") is { Length: > 0 } aid && !WindowsSelectorMatching.UnstableWebId(aid)),
                        HasDirectAction,
                        e => {
                            token.ThrowIfCancellationRequested();
                            if (e.Properties.ProcessId.Value != selectedProcess) return false;
                            var b = Read(() => e.BoundingRectangle, Rectangle.Empty);
                            if (!b.Contains(point)) return false;
                            string nt = SelectorType(e);
                            if (nt is "Group" or "Custom")
                            {
                                if (b.Width > 280 || b.Height > 120) return false;
                            }
                            else if ((b.Width > 600 && b.Height > 400) || (long)b.Width * b.Height > leafArea * 20L)
                                return false;
                            try { PathToScope(e, scopeHandle, token); return true; }
                            catch (OperationCanceledException) { throw; }
                            catch { return false; }
                        },
                        e => RuntimeIdentity(e) == scopeId);
                    if (!ReferenceEquals(promotedWeb, selected))
                    {
                        selected = promotedWeb;
                        path = PathToScope(selected, scopeHandle, token);
                        scopedContext = ConditionalContext(path, target, scopeHandle, true, token);
                        scopedSelector = CaptureSelectorFromScan(path.Nodes[^1], path.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal), new(),
                            target, scopeHandle, scopedContext, token, strict: false);
                        promoted = !ReferenceEquals(original, selected);
                        promotedTo = TypeOf(selected) + " '" + Read(() => selected.Name, "") + "'";
                        promotionNotice = " Selected identified parent instead of unnamed child element: " + promotedTo;
                    }
                }
                var webInfo = Describe(selected, scopedSelector, path.Nodes[^1].Key, path.Nodes[^1].ParentKey, path.Nodes[^1].Depth, target, scopeHandle, token);
                if (!webInfo.Bounds.Contains(point)) throw new WindowsOperationException("Element changed during selection; draft preserved.");
                ValidateTarget(target, token);
                IntPtr webAtPoint = WindowsWindowResolver.At(point);
                if (webAtPoint != main && webAtPoint != IntPtr.Zero) throw new WindowsOperationException("Window changed during selection; draft preserved.");
                string webNotice = "Web element document and ancestor scope read. Uniqueness is also verified during execution.";
                if (DetectBlindSurfaceWarning(webInfo.ControlType, webInfo.Selector.FrameworkId, true, webInfo.Bounds, VisualNative.Client(main), walker.GetFirstChild(selected) != null) is { } webBlindWarn)
                {
                    MacroTrace.Info("driver", "pick.blind-surface", webBlindWarn);
                    webNotice += " " + webBlindWarn;
                }
                var ordWeb = TryBuildOrdinalCandidate(selected, webInfo, target, scopeHandle, token);
                if (WindowsRecording.IdentityError(webInfo.Selector) != null
                    && ordWeb != null
                    && WindowsRecording.IdentityError(ordWeb.Selector) == null)
                {
                    webInfo = ordWeb;
                    ordWeb = null;
                }
                if (!webInfo.IsPassword && !Native.IsIconic(main) && webInfo.Bounds is { Width: >= 6, Height: >= 6 })
                {
                    webInfo = TryAttachUnifiedTarget(webInfo, path, target, scopeHandle, scopedContext, point, token);
                }
                if (webInfo.Selector.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback }
                    || (webInfo.Selector.SiblingOrdinal is > 0 && WindowsRecording.IdentityError(webInfo.Selector) == null))
                {
                    if (!webInfo.IsPassword
                        && webInfo.ControlType is not ("Document" or "Window")
                        && !webInfo.Actions.Contains(WindowsStepKind.InvokeElement)
                        && webInfo.Bounds is { Width: >= 6 and <= 240, Height: >= 6 and <= 240 })
                    {
                        var actions = new List<WindowsStepKind>(webInfo.Actions.Count + 1) { WindowsStepKind.InvokeElement };
                        actions.AddRange(webInfo.Actions);
                        var methods = new List<WindowsActionMethod>(webInfo.Methods);
                        if (!methods.Contains(WindowsActionMethod.ElementCenterClick))
                            methods.Add(WindowsActionMethod.ElementCenterClick);
                        webInfo = webInfo with
                        {
                            Actions = actions,
                            Methods = methods,
                            CanInvoke = true,
                            PreferredInvokeMethod = WindowsActionMethod.ElementCenterClick
                        };
                    }
                }
                MacroTrace.Info("driver", "pick.summary", "Web element selection summarized.", new
                {
                    hitMode = hitTest?.Mode ?? "fallback",
                    controlType = webInfo.ControlType,
                    name = webInfo.Name,
                    ariaRole = webInfo.Selector.AriaRole ?? "",
                    landmarkType = webInfo.Selector.LandmarkType ?? 0,
                    bounds = webInfo.Bounds,
                    unifiedMode = webInfo.Selector.UnifiedTarget?.Mode.ToString() ?? "None",
                    isPassword = webInfo.IsPassword
                });
                return new WindowsInspection(EnrichTarget(target, new List<WindowsElementInfo> { webInfo }), new List<WindowsElementInfo> { webInfo }, webNotice + promotionNotice) { PromotedFrom = promotedFrom, PromotedTo = promotedTo, PointElement = webInfo, OrdinalCandidate = ordWeb };
            }
        }
        var mainScan = Walk(_automation.FromHandle(main), token);
        var context = ScanContext(mainScan, target, main, token);
        var scopeScan = scopeHandle == main ? mainScan : Walk(_automation.FromHandle(scopeHandle), token, scopeHandle.ToInt64() == target.HostedContent?.Handle ? "c" : "p");
        string selectedId = RuntimeIdentity(selected);
        string? selectedKey = scopeHandle == main && selectedId.Length > 0 ? mainScan.Nodes.FirstOrDefault(node => node.RuntimeId == selectedId)?.Key : null;
        var selector = CaptureSelector(selected, target, scopeHandle, context, token, selectedKey);
        if (!selector.Web && scopeScan.Complete) {
            bool unnamed = selector.Name.Length == 0 && selector.AutomationId.Length == 0;
            var nodes = scopeScan.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal);
            var parts = new Dictionary<string, WindowsSelectorPart>(StringComparer.Ordinal);
            var candidates = scopeScan.Nodes.Where(n => SelectorType(n.Element) == selector.ControlType)
                .Select(n => CaptureSelectorFromScan(n, nodes, parts, target, scopeHandle, context, token, strict: true)).ToArray();
            if (unnamed)
                selector = WindowsSelectorMatching.Disambiguate(UnnamedEvidence(selector, selected, token), candidates);
            else if (candidates.Count(c => WindowsSelectorMatching.Element(selector, c)) > 1)
                selector = WindowsSelectorMatching.DisambiguateDuplicateNamed(ComputeSiblingEvidence(selector, selected, token), candidates);
        }
        var bounds = Read(() => selected.BoundingRectangle, Rectangle.Empty);
        if (!bounds.Contains(point)) throw MacroTrace.Failure(new WindowsOperationException("Element changed during selection; draft preserved."), "driver", "pick-element");
        var info = Describe(selected, selector, "point:" + selector.RuntimeId, null, 0, target, scopeHandle, token);
        if (!info.IsPassword && !Native.IsIconic(main)
            && info.ControlType is not ("Window" or "Document")
            && info.Bounds is { Width: >= 6 and <= 1600, Height: >= 6 and <= 1200 })
        {
            try
            {
                var nonWebPath = PathToScope(selected, scopeHandle, token);
                info = TryAttachUnifiedTarget(info, nonWebPath, target, scopeHandle, context, point, token);
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        ValidateTarget(target, token);
        IntPtr deskAtPoint = WindowsWindowResolver.At(point);
        if (deskAtPoint != main && deskAtPoint != IntPtr.Zero) throw MacroTrace.Failure(new WindowsOperationException("Window changed during selection; draft preserved."), "driver", "pick-element");
        List<WindowsElementInfo> elements;
        try
        {
            using var listBudget = Deadline(token, 1200);
            elements = DescribeScan(mainScan, target, main, context, listBudget.Token);
            if (target.HostedContent is { } content)
                elements.AddRange(DescribeScan(scopeHandle.ToInt64() == content.Handle ? scopeScan : Walk(_automation.FromHandle((IntPtr)content.Handle), listBudget.Token, "c"),
                    target, (IntPtr)content.Handle, context, listBudget.Token));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            elements = new List<WindowsElementInfo> { info };
        }
        string notice = mainScan.Complete && scopeScan.Complete ? "Element picked from app. Actions reflect the capabilities exposed by the app."
            : "Element picked; app tree exceeds inspection limit. Action will not run if target uniqueness cannot be verified.";
        if (DetectBlindSurfaceWarning(info.ControlType, info.Selector.FrameworkId, false, info.Bounds, VisualNative.Client(main), walker.GetFirstChild(selected) != null) is { } deskBlindWarn)
        {
            MacroTrace.Info("driver", "pick.blind-surface", deskBlindWarn);
            notice += " " + deskBlindWarn;
        }
        var ordInfo = TryBuildOrdinalCandidate(selected, info, target, scopeHandle, token);
        return new WindowsInspection(EnrichTarget(target, elements), elements, notice + promotionNotice) { PromotedFrom = promotedFrom, PromotedTo = promotedTo, PointElement = info, OrdinalCandidate = ordInfo, Complete = mainScan.Complete && scopeScan.Complete };
    }

    private WindowsInspection InspectTarget(WindowsWindowTarget target, CancellationToken token, string hostedNotice = "")
    {
        ValidateTarget(target, token);
        var scan = Walk(_automation.FromHandle((IntPtr)target.Handle), token);
        var context = ScanContext(scan, target, (IntPtr)target.Handle, token);
        var elements = DescribeScan(scan, target, (IntPtr)target.Handle, context, token);
        bool complete = scan.Complete;
        if (target.HostedContent is { } hosted)
        {
            var contentScan = Walk(_automation.FromHandle((IntPtr)hosted.Handle), token, "c");
            elements.AddRange(DescribeScan(contentScan, target, (IntPtr)hosted.Handle, context, token));
            complete &= contentScan.Complete;
            hostedNotice = "Hosted application content verified: " + hosted.ApplicationIdentity + ".";
        }
        ValidateTarget(target, token);
        string notice = complete ? "Windows accessibility tree read; method is chosen from each element's capabilities."
            : "Inspection limit reached; partial tree. Execution will not act on incomplete or ambiguous targets.";
        return new WindowsInspection(EnrichTarget(target, elements), elements, hostedNotice.Length == 0 ? notice : notice + " " + hostedNotice) { Complete = complete };
    }

    private List<WindowsElementInfo> DescribeScan(Scan scan, WindowsWindowTarget target, IntPtr scope, Context context, CancellationToken token)
    {
        var result = new List<WindowsElementInfo>(scan.Nodes.Count);
        var nodes = scan.Nodes.ToDictionary(item => item.Key, StringComparer.Ordinal);
        var parts = new Dictionary<string, WindowsSelectorPart>(StringComparer.Ordinal);
        var webCache = new WebCaptureCache();
        foreach (var node in scan.Nodes)
        {
            token.ThrowIfCancellationRequested();
            try {
                if (node.Element.Properties.ProcessId.Value != ScopeOf(target, scope).ProcessId) continue;
                result.Add(Describe(node.Element, CaptureSelectorFromScan(node, nodes, parts, target, scope, context, token, webCache: webCache), node.Key, node.ParentKey, node.Depth, target, scope, token));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* A disappearing read-only node does not erase the selected draft. */ }
        }
        if (scan.Complete && result.Count == scan.Nodes.Count) {
            var selectors = result.Select(e => e.Selector).ToArray();
            for (int i = 0; i < result.Count; i++) result[i] = result[i] with {
                Selector = WindowsSelectorMatching.Disambiguate(result[i].Selector, selectors)
            };
        }
        else {
            for (int i = 0; i < result.Count; i++) result[i] = result[i] with { Selector = result[i].Selector with {
                NativeControlId = null, SiblingOrdinal = null, PreviousSiblingName = null, NextSiblingName = null
            } };
        }
        return result;
    }

    internal static bool ShouldOfferCenterClickInvoke(string controlType, bool enabled, bool visible, Rectangle bounds, IReadOnlyCollection<WindowsStepKind> actions)
    {
        if (!enabled || !visible || bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (actions.Any(k => k is WindowsStepKind.InvokeElement or WindowsStepKind.SelectItem or WindowsStepKind.ToggleOn
            or WindowsStepKind.Expand or WindowsStepKind.SetText or WindowsStepKind.SetRangeValue))
            return false;
        return controlType is "Button" or "MenuItem" or "TabItem" or "ListItem" or "TreeItem"
            or "DataItem" or "Hyperlink" or "SplitButton" or "RadioButton" or "CheckBox";
    }

    private WindowsElementInfo Describe(AutomationElement element, WindowsElementSelector selector, string key, string? parent, int depth,
        WindowsWindowTarget target, IntPtr scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var diagnostics = new List<string>();
        T Probe<T>(string name, Func<T> read, T fallback)
        {
            try { token.ThrowIfCancellationRequested(); return read(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { diagnostics.Add(name + " unreadable"); return fallback; }
        }
        bool password = IsPassword(element);
        bool enabled = Probe("enabled", () => ElementEnabled(element), false);
        bool visible = Visible(element, target) || selector.Web && Native.IsIconic((IntPtr)target.Handle);
        var bounds = Probe("bounds", () => element.BoundingRectangle, Rectangle.Empty);
        IntPtr native = NativeEditor(element, target, scope, false);
        bool readable = !password && CanRead(element, native);
        bool writable = !password && enabled && visible && Writable(element, native);
        bool? isToggledOn = null;
        var actions = new List<WindowsStepKind>();
        if (!password)
        {
            // Focusing is a frame operation; an embedded content root is never brought to the foreground by itself.
            if (selector.ControlType == "Window" && Native.IsWindow(scope) && selector.ContentScope == WindowsContentScope.Host) actions.Add(WindowsStepKind.FocusWindow);
            if (writable) { actions.Add(WindowsStepKind.SetText); actions.Add(WindowsStepKind.ClearText); if (readable) actions.Add(WindowsStepKind.AppendText); }
            if (enabled && visible)
            {
                if (Probe("keyboard focus", () => element.Properties.IsKeyboardFocusable.Value, false) || selector.ControlType == "Document") actions.Add(WindowsStepKind.FocusElement);
                if (Probe("invoke", () => element.Patterns.Invoke.IsSupported, false)
                    || Probe("legacy action", () => LegacyAction(element), false)) actions.Add(WindowsStepKind.InvokeElement);
                if (Probe("selection", () => element.Patterns.SelectionItem.IsSupported, false)) actions.Add(WindowsStepKind.SelectItem);
                if (Probe("toggle", () => element.Patterns.Toggle.IsSupported, false))
                {
                    actions.Add(WindowsStepKind.ToggleOn);
                    actions.Add(WindowsStepKind.ToggleOff);
                    var toggleState = Probe("toggle state", () => element.Patterns.Toggle.Pattern.ToggleState.Value, ToggleState.Indeterminate);
                    if (toggleState == ToggleState.On) isToggledOn = true;
                    else if (toggleState == ToggleState.Off) isToggledOn = false;
                }
                var expandState = Probe("expand state", () => element.Patterns.ExpandCollapse.IsSupported ? element.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value : (ExpandCollapseState?)null, null);
                if (expandState is { } state && state != ExpandCollapseState.LeafNode) { actions.Add(WindowsStepKind.Expand); actions.Add(WindowsStepKind.Collapse); }
                // A LeafNode-reporting menu button (Edge "…") can only be opened; execution accepts Expand alone for it.
                else if (expandState == ExpandCollapseState.LeafNode && TypeOf(element) == ControlType.Button) actions.Add(WindowsStepKind.Expand);
                if (Probe("range value", () => element.Patterns.RangeValue.PatternOrDefault is { } range && !range.IsReadOnly.Value, false)) actions.Add(WindowsStepKind.SetRangeValue);
                if (ShouldOfferCenterClickInvoke(selector.ControlType, enabled, visible, bounds, actions)) actions.Add(WindowsStepKind.InvokeElement);
            }
            if (Probe("scroll into view", () => element.Patterns.ScrollItem.IsSupported, false)) actions.Add(WindowsStepKind.ScrollIntoView);
            if (readable) actions.Add(WindowsStepKind.WaitForText);
            actions.Add(WindowsStepKind.WaitForElement); actions.Add(WindowsStepKind.WaitForElementGone);
        }
        string method = password ? "Password / protected field; text reading and actions disabled."
            : !enabled ? "Element is currently disabled; only observation steps are available."
            : !visible ? "Element is not visible; only observation / scroll-into-view steps are available."
            : actions.Any(kind => kind is not (WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone))
                ? native != IntPtr.Zero && writable ? "UI Automation + verified standard Windows text control."
                    : "Available actions: " + string.Join(", ", actions.Where(kind => kind is not (WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone)).Select(WindowsDraft.ActionLabel))
                : "This element exposes no action; test with Try or pick a parent element";
        if (selector.ControlType == "Document" && !writable && actions.Contains(WindowsStepKind.FocusElement))
            method += " This field does not support text input; added focus step";
        MacroTrace.Info("driver", "element.capabilities", "Element type and text capabilities read.", new {
            controlType = selector.ControlType, localizedControlType = Probe("localized type", () => element.Properties.LocalizedControlType.ValueOrDefault, ""),
            value = Probe("Value", () => element.Patterns.Value.IsSupported, false), text = Probe("Text", () => element.Patterns.Text.IsSupported, false),
            legacy = Probe("LegacyIAccessible", () => element.Patterns.LegacyIAccessible.IsSupported, false), writable });
        if (diagnostics.Count > 0) method += " " + string.Join("; ", diagnostics.Distinct());
        var methods = Probe("action methods", () => ActionProvider(new Resolved(element, scope, native, WindowsObservation.Visibility.Visible), target,
            new WindowsMacroStep(WindowsStepKind.InvokeElement, selector, ""), token).Send.Keys.ToList(), new List<WindowsActionMethod>());
        var preferred = methods.Contains(WindowsActionMethod.NativeButtonClick) ? WindowsActionMethod.NativeButtonClick
            : methods.Contains(WindowsActionMethod.Invoke) ? WindowsActionMethod.Invoke
            : selector.ControlType == "Button" && methods.Contains(WindowsActionMethod.Expand) ? WindowsActionMethod.Expand
            : methods.Contains(WindowsActionMethod.LegacyDefault) ? WindowsActionMethod.LegacyDefault
            : methods.Contains(WindowsActionMethod.ElementCenterClick) ? WindowsActionMethod.ElementCenterClick : WindowsActionMethod.Auto;
        return new(key, parent, depth, Read(() => element.Properties.Name.ValueOrDefault ?? "", ""), selector.ControlType,
            selector, bounds, readable, writable && readable, method)
        { Methods = methods, PreferredInvokeMethod = preferred, CanInvoke = actions.Contains(WindowsStepKind.InvokeElement), IsPassword = password, IsEnabled = enabled, IsToggledOn = isToggledOn, Actions = actions.Distinct().ToList() };
    }

    public WindowsLocateResult Locate(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
    {
        EnsureThread(); ValidateTarget(target, token); WakeAccessibility(target, token);
        if (WindowsNameRule.Error(step.Element) is { } error) throw new WindowsOperationException(error);
        WindowsLocateResult? result = null;
        Resolve(target, step.Element, token, (matches, differences) => {
            try {
                var items = matches.Take(8).Select(m => new WindowsLocateItem(m.Element.BoundingRectangle,
                    TypeOf(m.Element).ToString(), WindowsUiaProperties.Optional("Name", () => m.Element.Properties.Name.ValueOrDefault ?? "", ""))).ToArray();
                result = WindowsLocate.Result(matches.Count, items, Native.IsIconic((IntPtr)target.Handle), differences);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new WindowsObservationUnknownException("Could not read bounds of found element; observation incomplete: " + ex.Message); }
        });
        token.ThrowIfCancellationRequested();
        return result ?? throw new WindowsObservationUnknownException("Observation could not complete; target not guessed.");
    }

    public WindowsElementInfo DescribeAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
    {
        EnsureThread(); ValidateTarget(target, token);
        bool hasUnifiedVisual = step.Element.UnifiedTarget is { VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 };
        if (hasUnifiedVisual && step.Element.UnifiedTarget!.Mode is UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback)
        {
            return new("trial", null, 0, string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name,
                step.Element.ControlType, step.Element, Rectangle.Empty, false, false, "hybrid visual ROI")
            {
                Methods = new() { WindowsActionMethod.ElementCenterClick },
                PreferredInvokeMethod = WindowsActionMethod.ElementCenterClick,
                CanInvoke = true,
                IsEnabled = true,
                Actions = new() { WindowsStepKind.InvokeElement }
            };
        }
        try
        {
            using var uiaBudget = hasUnifiedVisual ? Deadline(token, 450) : null;
            var found = ResolveForAction(target, step, uiaBudget?.Token ?? token);
            return Describe(found.Element, step.Element, "trial", null, 0, target, found.Scope, token);
        }
        catch (Exception ex) when (hasUnifiedVisual && ShouldFallbackToShadowVisual(ex, token))
        {
            return new("trial", null, 0, string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name,
                step.Element.ControlType, step.Element, Rectangle.Empty, false, false, "hybrid shadow visual")
            {
                Methods = new() { WindowsActionMethod.ElementCenterClick },
                PreferredInvokeMethod = WindowsActionMethod.ElementCenterClick,
                CanInvoke = true,
                IsEnabled = true,
                Actions = new() { WindowsStepKind.InvokeElement }
            };
        }
    }
}
