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
    internal static void SetPendingPickLayerIndex(int index) => SetPendingPickLayer(index, null);
    internal static void SetPendingPickLayer(int index, string? runtimeId)
    {
        Interlocked.Exchange(ref _pendingPickLayerIndex, index);
        Interlocked.Exchange(ref _pendingPickRuntimeId, string.IsNullOrEmpty(runtimeId) ? null : runtimeId);
    }
    internal IReadOnlyList<WindowsWindowTarget> PackageInventory(WindowsWindowTarget recorded, CancellationToken token)
        => WindowsWindowDiscovery.Inventory(recorded.Rediscovery, h => CaptureTarget(h, WindowsPackageIdentity.Legacy(recorded), true), token);
    private WindowsWindowTarget PrepareDiscoveryTarget(WindowsWindowTarget recorded, WindowsWindowTarget frame, CancellationToken token)
    {
        if (PreparePackageWindow == null || !Native.IsIconic((IntPtr)frame.Handle)) return frame;
        return WindowsPackageIdentity.PrepareFrame(recorded, frame, PreparePackageWindow,
            () => CaptureTarget((IntPtr)frame.Handle, WindowsPackageIdentity.Legacy(recorded)), token);
    }
    IReadOnlyList<WindowsWindowTarget> IWindowsPackageDiscovery.PackageInventory(WindowsWindowTarget recorded, CancellationToken token)
        => PackageInventory(recorded, token);
    IReadOnlyDictionary<long, WindowsLaunchFrame?> IWindowsPackageDiscovery.CapturePackageWindows(CancellationToken token)
    {
        var frames = new Dictionary<long, WindowsLaunchFrame?>();
        foreach (long handle in CaptureWindows(token)) {
            token.ThrowIfCancellationRequested();
            frames[handle] = null; // Unreadable metadata never proves a dormant frame.
            if (Native.ClassName((IntPtr)handle) != "ApplicationFrameWindow") continue;
            try { frames[handle] = new(CaptureTarget((IntPtr)handle, false, true), Native.IsWindowVisible((IntPtr)handle)); }
            catch (Exception ex) when (ex is WindowsOperationException or WindowsObservationUnknownException) { }
        }
        return frames;
    }
    bool IWindowsPackageDiscovery.PackageFrameVisible(long handle) => Native.IsWindowVisible((IntPtr)handle);
    internal IReadOnlyDictionary<long, bool> CaptureDesktopVisibility(CancellationToken token)
        => WindowsWindowFlow.Enumerate(token).ToDictionary(w => w.ToInt64(), w => Native.IsWindowVisible(w));
    public IReadOnlySet<long> CaptureWindows(CancellationToken token) => WindowsWindowFlow.Capture(token);
    public WindowsWindowTarget WaitForNewWindow(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token)
        => WindowsWindowFlow.Wait(expected, title, excluded, CaptureTarget, token);
    public WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
        => ResolveWindow(recorded, token, requireSingle, false);
    private WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle, bool requireTitle)
    {
        EnsureThread();
        var binding = recorded;
        var recordedHandle = (IntPtr)recorded.Handle;
        if (PreparePackageWindow != null && WindowsPackageIdentity.Id(recorded) != null
            && Native.IsWindow(recordedHandle) && Native.IsIconic(recordedHandle)) {
            var frame = CaptureTarget(recordedHandle, WindowsPackageIdentity.Legacy(recorded), true);
            if (frame.ClassName == "ApplicationFrameWindow" && WindowsPackageIdentity.FrameSession(recorded, frame)
                && WindowsPackageIdentity.Id(recorded) == WindowsPackageIdentity.Id(frame))
                binding = PrepareDiscoveryTarget(recorded, frame, token);
        }
        // A reattached CoreWindow may have a new HWND. The frame session and complete package/content
        // recipe were checked above; this binding belongs to this run and is never persisted.
        var found = WindowsWindowDiscovery.Resolve(binding, handle => {
            token.ThrowIfCancellationRequested();
            if (!Native.IsWindow((IntPtr)handle)) return null;
            if (!Native.IsWindowVisible((IntPtr)handle) && !WindowsWindowDiscovery.PackageClass(recorded.ClassName)) return null;
            var live = CaptureTarget((IntPtr)handle, WindowsPackageIdentity.Legacy(recorded), true);
            // A reused HWND is presence evidence, never permission to restore another session.
            return WindowsPackageIdentity.FrameSession(recorded, live) ? PrepareDiscoveryTarget(recorded, live, token) : live;
        }, (recipe, t) => PackageInventory(recorded, t), token, requireSingle, requireTitle);
        ValidateTarget(found, token); return found;
    }
    WindowsWindowTarget IWindowsWindowDiscovery.ResolveCurrentWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle)
    {
        EnsureThread();
        if (requireSingle) return ResolveWindow(recorded, token, true);
        return WindowsListedDiscovery.Resolve(recorded, new(Array.Empty<WindowsElementSelector>(), Array.Empty<WindowsExtraWindow>(), WindowsWindowScope.CurrentDocument),
            t => PackageInventory(recorded, t), (target, t) => {
                ValidateTarget(target, t);
                return new WindowsInspection(target, Array.Empty<WindowsElementInfo>(), "Window identity verified.");
            }, token, (target, t) => PrepareDiscoveryTarget(recorded, target, t), () => Win32SharedNative.GetForegroundWindow().ToInt64());
    }
    WindowsWindowTarget IWindowsWindowDiscovery.ResolveWindow(WindowsWindowTarget recorded, WindowsWindowSelection selection, CancellationToken token, bool requireSingle)
    {
        EnsureThread();
        if (selection.Extras.Count == 0)
            return ResolveWindow(recorded, token, requireSingle, WindowsScopeRules.RequiresTitle(recorded, selection));
        return WindowsListedDiscovery.Resolve(recorded, selection,
            t => PackageInventory(recorded, t),
            (target, t) => ReadWindowContext((IntPtr)target.Handle, recorded, t), token,
            (target, t) => PrepareDiscoveryTarget(recorded, target, t), () => Win32SharedNative.GetForegroundWindow().ToInt64());
    }
    public WindowsWindowTarget ReadLegacyPackageTarget(WindowsWindowTarget recorded, CancellationToken token)
    {
        EnsureThread(); using var deadline = Deadline(token, 3000);
        var candidates = WindowsWindowDiscovery.Inventory(recorded.Rediscovery, h => CaptureTarget(h, true), deadline.Token);
        var chosen = WindowsPackageIdentity.MigrationTarget(recorded, candidates);
        var again = CaptureTarget((IntPtr)chosen.Handle, true);
        deadline.Token.ThrowIfCancellationRequested();
        if (!WindowsDraft.SameTarget(chosen, again) || !WindowsScopeRules.SameApplication(recorded, again))
            throw new WindowsObservationUnknownException("Window changed while reading package identity; migration skipped.");
        return again;
    }
    internal bool LaunchReady(WindowsWindowTarget target, WindowsElementSelector? selector, CancellationToken token)
    {
        try {
            ValidateTarget(target, token);
            if (selector == null) return true;
            if (selector.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback } ut)
            {
                if (ut.ScopeContainerUia == null) return true;
                var container = Resolve(target, ut.ScopeContainerUia, token);
                return container != null && container.Visible;
            }
            var found = Resolve(target, selector, token);
            return found != null && found.Visible && ElementEnabled(found.Element);
        }
        catch (WindowsObservationUnknownException) { return false; }
        catch (WindowsOperationException) { return false; }
        catch (Exception ex) when (IsProviderTimeout(ex)) { return false; }
    }
    public WindowsRecordCheck ValidateRecording(WindowsWindowTarget target, WindowsElementInfo element, CancellationToken token)
    {
        EnsureThread(); using var deadline = Deadline(token, 4500);
        string? reason = WindowsRecording.IdentityError(element.Selector);
        try {
            if (reason != null) return new(target, element.Selector, false, reason);
            if (element.Selector.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback, VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 } utDirect)
            {
                if (utDirect.ScopeContainerUia != null)
                {
                    var containerFound = Resolve(target, utDirect.ScopeContainerUia, deadline.Token);
                    if (containerFound == null)
                        return new(target, element.Selector, false, "UIA container for hybrid visual target could not be found again; step was not added.");
                }
                MacroTrace.Info("editor", "record.unified-visual", "Element verified in hybrid visual ROI mode.", new { mode = utDirect.Mode.ToString() });
                return new(target, element.Selector, true, "Element made unique via in-container hybrid visual template.");
            }
            var found = Resolve(target, element.Selector, deadline.Token);
            bool unique = found != null && (
                element.Selector.RuntimeId.StartsWith("path:", StringComparison.Ordinal)
                    ? true
                    : element.Selector.RuntimeId.StartsWith("hwnd:", StringComparison.Ordinal)
                        ? EffectiveIdentity(found.Element) == element.Selector.RuntimeId
                        : RuntimeIdentity(found.Element) == element.Selector.RuntimeId);
            if (unique && element.Selector.SiblingOrdinal != null)
                MacroTrace.Warn("editor", "record.weak-ordinal", "weak discriminator (ordinal)");
            return new(target, element.Selector, unique, unique ? "Element uniquely verified under execution rules."
                : "Selected element could not be found again or changed; step was not added.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (WindowsOperationException ex) when (element.Selector.UnifiedTarget is { VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 } utShadow
            && (ex.Message.Contains("matches multiple elements", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("birden fazla öğeyle eşleşiyor", StringComparison.OrdinalIgnoreCase)))
        {
            var promotedMode = utShadow.ScopeContainerUia != null ? UnifiedTargetMode.ContainerScopedVisual : UnifiedTargetMode.WindowRelativeFallback;
            var promotedSel = element.Selector with { UnifiedTarget = utShadow with { Mode = promotedMode } };
            MacroTrace.Info("editor", "record.auto-promote-unified", "Ambiguous UIA match auto-promoted to hybrid visual ROI mode.", new { mode = promotedMode.ToString() });
            return new(target, promotedSel, true, "Element made unique via in-container hybrid visual template.");
        }
        catch (Exception ex) {
            MacroTrace.Warn("editor", "record.validation", "Recording validation rejected.", error: ex);
            return new(target, element.Selector, false, ex is OperationCanceledException ? "Element inspection timed out; step was not added." : ex.Message);
        }
    }
    private void WakeAccessibility(WindowsWindowTarget target, CancellationToken token)
    {
        IntPtr hwnd = (IntPtr)target.Handle;
        long now = Environment.TickCount64;
        if (_awakenedWindows.TryGetValue(hwnd, out long lastWake) && now - lastWake < 30_000)
            return;
        var native = new ChromiumAccessibility.Native();
        if (!ChromiumAccessibility.Applies(hwnd, target.ClassName, native)) return;
        ChromiumAccessibility.Wake(hwnd, target.ClassName, native, wakeToken => {
            wakeToken.ThrowIfCancellationRequested();
            var root = _automation.FromHandle(hwnd);
            var documents = root.FindAllDescendants(_automation.ConditionFactory.ByControlType(ControlType.Document));
            if (documents.Length > WindowsScopedSearch.MaximumDocuments) return -1;
            int count = 0;
            foreach (var doc in documents) { wakeToken.ThrowIfCancellationRequested(); count += doc.FindAllChildren().Length; }
            return count;
        }, token, fallbackDocumentWake: wakeToken => {
            wakeToken.ThrowIfCancellationRequested();
            var root = _automation.FromHandle(hwnd);
            return root.FindFirst(TreeScope.Children, _automation.ConditionFactory.ByControlType(ControlType.Document)) != null;
        }, allowEmbedded: true);
        _awakenedWindows[hwnd] = Environment.TickCount64;
    }

    private static WindowsWindowTarget CaptureTarget(IntPtr window) => CaptureTarget(window, false);
    private static WindowsWindowTarget CaptureTarget(IntPtr window, bool allowMissingIdentity, bool inventory = false)
    {
        if (window == IntPtr.Zero || !Native.IsWindow(window) || Win32SharedNative.GetAncestor(window, 2) != window
            || !Native.IsWindowVisible(window) && !(inventory && Native.ClassName(window) == "ApplicationFrameWindow"))
            throw MacroTrace.Failure(new WindowsOperationException("Window is closed, hidden, or in tray; open the app window first and re-select."), "driver", "resolve-window");
        Native.GetWindowThreadProcessId(window, out uint pid);
        if (pid == Environment.ProcessId) throw MacroTrace.Failure(new WindowsOperationException("The macro editor itself cannot be targeted."), "driver", "resolve-window");
        if (!inventory && WindowsPreflight.IsPidBlockedByUipi(checked((int)pid), out string uipiReason))
            throw MacroTrace.Failure(new WindowsOperationException(uipiReason), "preflight", "blocked-by-uipi");
        try {
            using var process = Process.GetProcessById(checked((int)pid));
            string path = process.MainModule?.FileName ?? "";
            if (path.Length == 0 || !Path.IsPathFullyQualified(path)) throw MacroTrace.Failure(new WindowsOperationException("Could not verify application executable path."), "driver", "resolve-window");
            string windowClass = Native.ClassName(window);
            if (windowClass.Length == 0) throw new WindowsObservationUnknownException("Window class could not be read; target identity unknown.");
            var context = ForegroundContextReader.ForWindow(window);
            return WindowsPackageIdentity.Captured(new(window.ToInt64(), process.Id, process.StartTime.ToUniversalTime().Ticks, Path.GetFullPath(path), windowClass, WindowsWindowDiscovery.ReadCaption(window)) {
                Aumid = WindowsPackageIdentity.ConsistentAumid(
                    windowClass == "ApplicationFrameWindow" ? WindowsPackageIdentity.WindowAumid(window) : null,
                    context.AumidState == IdentityReadState.Known ? context.Aumid : null),
                HostedContent = CaptureHostedContent(window, process.Id, out _, allowMissingIdentity) });
        }
        catch (WindowsOperationException) { throw; }
        catch (Exception ex) { throw MacroTrace.Failure(new WindowsOperationException("Window identity could not be read. App may be elevated or inaccessible. " + ex.Message, false, ex), "driver", "resolve-window"); }
    }
    private static void ValidateTarget(WindowsWindowTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); if (target == null) throw MacroTrace.Failure(new WindowsOperationException("Select an application window first."), "driver", "window-gone");
        var actual = CaptureTarget((IntPtr)target.Handle, WindowsPackageIdentity.Legacy(target));
        if (actual.ProcessId != target.ProcessId || actual.ProcessStartTicks != target.ProcessStartTicks || actual.ClassName != target.ClassName
            || !actual.ExecutablePath.Equals(target.ExecutablePath, StringComparison.OrdinalIgnoreCase)
            || target.Aumid != null && target.Aumid != actual.Aumid)
            throw MacroTrace.Failure(new WindowsOperationException("Application session changed. Open the saved macro and re-bind the target window."), "driver", "window-gone");
        if (WindowsWindowResolver.Resolve((IntPtr)target.Handle) != (IntPtr)target.Handle)
            throw MacroTrace.Failure(new WindowsOperationException("Window ownership changed; action was not sent to another window."), "driver", "window-gone");
        if (target.HostedContent is { } hosted) ValidateHosted((IntPtr)target.Handle, target.ProcessId, hosted, WindowsPackageIdentity.Legacy(target));
        token.ThrowIfCancellationRequested();
    }

    // Hosted content: exactly one visible DIRECT child window of the frame that
    // belongs to another process with a readable package identity. Anything else is reported, not guessed.
    private sealed record ScopeRoot(int ProcessId, WindowsContentScope Content);
    private static ScopeRoot ScopeOf(WindowsWindowTarget target, IntPtr scope)
        => target.HostedContent is { } hosted && scope.ToInt64() == hosted.Handle
            ? new(hosted.ProcessId, WindowsContentScope.HostedContent) : new(target.ProcessId, WindowsContentScope.Host);
    private static bool IsMainScope(WindowsWindowTarget target, IntPtr scope)
        => scope.ToInt64() == target.Handle || ScopeOf(target, scope).Content == WindowsContentScope.HostedContent;
    // The scope and its top-level frame must both accept input (a minimized/disabled frame blocks embedded content too).
    private static bool ScopeUsable(IntPtr scope)
    {
        IntPtr root = Win32SharedNative.GetAncestor(scope, 2);
        return Native.IsWindowEnabled(scope) && !Native.IsIconic(scope) && !WindowsPreflight.IsWindowCloaked(scope)
            && (root == IntPtr.Zero || Native.IsWindowEnabled(root) && !Native.IsIconic(root) && !WindowsPreflight.IsWindowCloaked(root));
    }

    private static WindowsHostedContent? CaptureHostedContent(IntPtr main, int hostProcessId, out string notice, bool allowMissingIdentity = false)
    {
        notice = "";
        var candidates = new List<IntPtr>();
        Native.EnumChildWindows(main, (child, _) => {
            if (Win32SharedNative.GetAncestor(child, 1) == main)
            {
                Native.GetWindowThreadProcessId(child, out uint pid);
                if (pid != 0 && pid != hostProcessId) candidates.Add(child);
            }
            return candidates.Count <= 8;
        }, IntPtr.Zero);
        if (candidates.Count == 0)
        {
            var boundaries = new List<(IntPtr Handle, uint Pid)>();
            int visited = 0;
            Native.EnumChildWindows(main, (child, _) => {
                if (++visited > 1024) return false;
                if (!Native.IsWindowVisible(child)) return true;
                Native.GetWindowThreadProcessId(child, out uint childPid);
                if (childPid == 0 || childPid == hostProcessId) return true;
                IntPtr parent = Win32SharedNative.GetAncestor(child, 1);
                if (parent == IntPtr.Zero) return true;
                Native.GetWindowThreadProcessId(parent, out uint parentPid);
                if (parentPid == hostProcessId) boundaries.Add((child, childPid));
                return boundaries.Count < 16;
            }, IntPtr.Zero);

            if (boundaries.Count > 0)
            {
                var webViewBoundaries = new List<(IntPtr Handle, uint Pid)>();
                var distinctPids = new HashSet<uint>();
                foreach (var boundary in boundaries)
                {
                    try
                    {
                        using var p = Process.GetProcessById(checked((int)boundary.Pid));
                        string exe = Path.GetFileName(p.MainModule?.FileName ?? "");
                        if (exe.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            webViewBoundaries.Add(boundary);
                            distinctPids.Add(boundary.Pid);
                        }
                    }
                    catch { }
                }

                if (distinctPids.Count > 1)
                {
                    notice = "Window contains multiple hosted contents from other processes; this version supports only one.";
                    return null;
                }
                if (webViewBoundaries.Count == 1)
                {
                    candidates.Add(webViewBoundaries[0].Handle);
                }
                else if (webViewBoundaries.Count > 1)
                {
                    static long RectArea(IntPtr h)
                        => Native.GetWindowRect(h, out var r) ? Math.Max(0L, (long)(r.Right - r.Left)) * Math.Max(0L, (long)(r.Bottom - r.Top)) : 0L;
                    static bool HasRenderChild(IntPtr h)
                    {
                        bool found = false;
                        int count = 0;
                        Native.EnumChildWindows(h, (sub, _) => {
                            if (++count > 256) return false;
                            if (Native.ClassName(sub) == "Chrome_RenderWidgetHostHWND") { found = true; return false; }
                            return true;
                        }, IntPtr.Zero);
                        return found;
                    }
                    var withRender = webViewBoundaries.Where(b => HasRenderChild(b.Handle)).ToList();
                    var pool = withRender.Count > 0 ? withRender : webViewBoundaries;
                    candidates.Add(pool.OrderByDescending(b => RectArea(b.Handle)).First().Handle);
                }
            }
        }
        if (candidates.Count == 0) return null;
        if (candidates.Count > 1) { notice = "Window contains multiple hosted contents from other processes; this version supports only one."; return null; }
        try
        {
            Native.GetWindowThreadProcessId(candidates[0], out uint contentPid);
            using var process = Process.GetProcessById(checked((int)contentPid));
            string path = process.MainModule?.FileName ?? "";
            string identity = ApplicationIdentity(process);
            if (!WindowsPackageIdentity.Valid(identity)) identity = WindowsPackageIdentity.WindowAumid(candidates[0])
                ?? WindowsPackageIdentity.WindowAumid(main) ?? "";
            if (path.Length == 0 || !Path.IsPathFullyQualified(path) || !allowMissingIdentity && identity.Length == 0)
            { notice = "Could not verify application identity of hosted content; unsupported."; return null; }
            return new(identity, Native.ClassName(candidates[0]), candidates[0].ToInt64(), process.Id, process.StartTime.ToUniversalTime().Ticks, Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { notice = "Could not read hosted content; unsupported. " + ex.Message; return null; }
    }

    private static void ValidateHosted(IntPtr main, int hostProcessId, WindowsHostedContent expected, bool allowMissingIdentity = false)
    {
        var live = CaptureHostedContent(main, hostProcessId, out _, allowMissingIdentity);
        if (live == null || live.Handle != expected.Handle || live.ProcessId != expected.ProcessId || live.ProcessStartTicks != expected.ProcessStartTicks
            || live.RootClassName != expected.RootClassName
            || live.ApplicationIdentity != expected.ApplicationIdentity && !(allowMissingIdentity && live.ApplicationIdentity.Length == 0)
            || !live.ExecutablePath.Equals(expected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            throw MacroTrace.Failure(new WindowsOperationException("Hosted app content changed or closed. Open the saved macro and re-bind the target; action was not sent to other content."), "driver", "ValidateHosted");
    }

    private static string ApplicationIdentity(Process process)
    {
        int length = 512; var buffer = new StringBuilder(length);
        return Native.GetApplicationUserModelId(process.Handle, ref length, buffer) == 0 ? buffer.ToString() : "";
    }
    private WindowsWindowTarget EnrichTarget(WindowsWindowTarget target, List<WindowsElementInfo> elements)
    {
        string framework = Read(() => _automation.FromHandle((IntPtr)target.Handle).Properties.FrameworkId.ValueOrDefault ?? "", "");
        var seen = elements.Select(item => item.Selector.FrameworkId).Where(id => id.Length > 0).Distinct().Take(5).ToArray();
        string Technology(string id) => id switch { "WinForm" => ".NET Windows Forms", "WPF" => ".NET WPF", "Win32" => "Win32", "XAML" => "WinUI / XAML", "Chrome" => "Chromium accessibility surface", _ => id };
        return target with { FrameworkId = framework, Technology = seen.Length == 0 ? "Windows / unknown provider" : string.Join(" + ", seen.Select(Technology)), Title = WindowsWindowDiscovery.ReadCaption((IntPtr)target.Handle) };
    }
    internal static IReadOnlyList<T> CollapseDuplicateTabItems<T>(
        IReadOnlyList<T> items,
        Func<T, (string ControlType, string Name, string AutomationId)> keyOf,
        Func<T, T?> parentOf) where T : class
    {
        if (items.Count <= 1) return items;
        var present = new HashSet<T>(items, ReferenceEqualityComparer.Instance);
        var toRemove = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (var item in items)
        {
            var key = keyOf(item);
            if (!string.Equals(key.ControlType, "TabItem", StringComparison.Ordinal)) continue;
            var parent = parentOf(item);
            if (parent == null || !present.Contains(parent)) continue;
            var parentKey = keyOf(parent);
            if (string.Equals(parentKey.ControlType, key.ControlType, StringComparison.Ordinal)
                && string.Equals(parentKey.Name, key.Name, StringComparison.Ordinal)
                && string.Equals(parentKey.AutomationId, key.AutomationId, StringComparison.Ordinal))
            {
                toRemove.Add(item);
            }
        }
        return toRemove.Count == 0 ? items : items.Where(x => !toRemove.Contains(x)).ToArray();
    }
}
