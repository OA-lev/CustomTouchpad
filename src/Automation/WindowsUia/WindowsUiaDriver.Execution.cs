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
    public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken cancellationToken)
    {
        if (step.Kind == WindowsStepKind.ContextMenu) {
            EnsureThread(); using var contextDeadline = Deadline(cancellationToken,step.TimeoutMs);
            return TargetContextMenu.Execute(new ContextMenuSession(this,target,step),step,contextDeadline.Token);
        }
        if (WindowsVisual.Kind(step.Kind)) {
            EnsureThread(); using var visualDeadline = Deadline(cancellationToken, step.TimeoutMs);
            return VisualMouse.Execute(new VisualSession(this, target, step), step, visualDeadline.Token);
        }
        if (TargetKeyboard.Kind(step.Kind)) return TargetKeyboard.Execute(new KeyboardSession(this, target, step), step, cancellationToken);
        MacroTrace.Stage("resolve-window"); MacroTrace.ProtectStep(step.Kind, step.Text);
        IntPtr before = WebFocusGuarded(step) ? Win32SharedNative.GetAncestor(Win32SharedNative.GetForegroundWindow(), 2) : IntPtr.Zero;
        // Disposed after the focus hand-back below: restores z-order and opacity.
        using var veil = before != IntPtr.Zero ? WebVeil.Hide((IntPtr)target.Handle, before) : null;
        try {
            EnsureThread(); using var wakeDeadline = Deadline(cancellationToken, step.Kind == WindowsStepKind.Delay ? Timeout.Infinite : step.TimeoutMs);
            ValidateTarget(target, wakeDeadline.Token); WakeAccessibility(target, wakeDeadline.Token);
            if (!WindowsMethods.Compatible(step.Kind, step.Method)) throw new WindowsOperationException("Step type and method are incompatible; re-repair with Try.");
            var outcome = ExecuteCore(target, step, wakeDeadline.Token);
            if (outcome.Method == WindowsActionMethod.Auto) outcome = outcome with { Method = WindowsMethods.ForKind(step.Kind) };
            return WithFocusReport(outcome, target, before);
        }
        catch (WindowsOperationException ex) when (before != IntPtr.Zero)
        {
            MacroTrace.Error("driver", MacroTrace.CurrentStage, "Windows operation failed.", new { window = MacroTrace.WindowState((IntPtr)target.Handle) }, ex);
            string note = ReturnFocus(target, before);
            if (note.Length == 0) throw;
            throw MacroTrace.Failure(new WindowsOperationException(ex.Message + note, ex.MayHaveChangedApplication, ex) { Method = ex.Method, IdentityMismatch = ex.IdentityMismatch, Observation = ex.Observation, ElementAbsent = ex.ElementAbsent }, "driver", "Execute");
        }
        catch (WindowsOperationException ex) { MacroTrace.Error("driver", MacroTrace.CurrentStage, "Windows operation failed.", new { window = MacroTrace.WindowState((IntPtr)target.Handle) }, ex); throw; }
        catch (OperationCanceledException ex) { throw MacroTrace.Failure(new WindowsOperationException("Operation stopped before sending.", false, ex), "driver", "Execute"); }
        // Every dispatch below is enclosed by an attempted=true guard. Other provider
        // failures happened during discovery/preflight and cannot have sent an action.
        catch (Exception ex) { throw MacroTrace.Failure(new WindowsOperationException("Element could not be read before action; action was not sent. " + ex.Message, false, ex), "driver", "Execute"); }
    }

    // Chromium focuses the element before a UIA action, even in a minimized window, so the browser
    // silently takes the keyboard (measured with Edge/Chrome; the user's typing was then lost).
    // Web actions therefore hand the foreground back to whatever window had it before the step.
    // Chromium's own toolbar, bookmarks and tab strip (FrameworkId "Chrome", not web) also activate the browser on a UIA
    // Invoke (measured 30 Oct: bookmark, new-tab button). Opening a menu is excluded: a menu closes as soon as it loses focus.
    private static bool WebFocusGuarded(WindowsMacroStep step)
        => step.Element?.TabGuard?.RunFocusManaged != true
            && (step.Element?.Web == true || step.Element?.FrameworkId == "Chrome")
            && step.Kind is not (WindowsStepKind.FocusWindow or WindowsStepKind.FocusElement or WindowsStepKind.Delay
                or WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText or WindowsStepKind.Expand)
            && step.Method != WindowsActionMethod.Expand
            && step.Method != WindowsActionMethod.ElementCenterClick;

    private static WindowsActionResult WithFocusReport(WindowsActionResult result, WindowsWindowTarget target, IntPtr before)
        => before == IntPtr.Zero ? result : result with { Message = result.Message + ReturnFocus(target, before) };

    // A visible browser behind the user's window would flash to the front while it holds the focus
    // (seen by the user). Making it fully transparent for the step hides that flash; minimized
    // browsers do not flash and are left alone. Verified on Edge: page still renders normally after.
    private sealed class WebVeil : IDisposable
    {
        private readonly IntPtr _browser, _before, _exStyle;
        private readonly bool _wasLayered; private readonly uint _key, _flags; private readonly byte _alpha;
        private WebVeil(IntPtr browser, IntPtr before, IntPtr exStyle, bool wasLayered, uint key, byte alpha, uint flags)
        { _browser = browser; _before = before; _exStyle = exStyle; _wasLayered = wasLayered; _key = key; _alpha = alpha; _flags = flags; }
        public static WebVeil? Hide(IntPtr browser, IntPtr before)
        {
            if (browser == before || !Native.IsWindowVisible(browser) || Native.IsIconic(browser)) return null;
            IntPtr ex = Native.ExStyle(browser); bool layered = (ex.ToInt64() & 0x80000) != 0;
            uint key = 0, flags = 0; byte alpha = 255;
            if (layered && !Native.GetLayeredWindowAttributes(browser, out key, out alpha, out flags)) return null;
            if (!layered) Native.SetExStyle(browser, (IntPtr)(ex.ToInt64() | 0x80000));
            if (!Native.SetLayeredWindowAttributes(browser, 0, 0, 0x2)) { if (!layered) Native.SetExStyle(browser, ex); return null; }
            return new(browser, before, ex, layered, key, alpha, flags);
        }
        public void Dispose()
        {
            if (Native.IsWindow(_before)) Native.SetWindowPos(_browser, _before, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            Thread.Sleep(150);
            if (_wasLayered) Native.SetLayeredWindowAttributes(_browser, _key, _alpha, _flags);
            else Native.SetExStyle(_browser, _exStyle);
        }
    }

    // Returns a short status suffix; empty when the step was not a guarded web step.
    private static string ReturnFocus(WindowsWindowTarget target, IntPtr before)
    {
        IntPtr browser = (IntPtr)target.Handle;
        if (before == browser) return " • Done in foreground (browser was already focused).";
        IntPtr now = Win32SharedNative.GetAncestor(Win32SharedNative.GetForegroundWindow(), 2);
        if (now == before) return " • Done in background; focus did not change.";
        Native.GetWindowThreadProcessId(browser, out uint browserPid);
        Native.GetWindowThreadProcessId(now, out uint nowPid);
        // Only undo the browser's own focus grab; if the user moved elsewhere meanwhile, leave it.
        if (now == IntPtr.Zero || nowPid != browserPid || !Native.IsWindow(before))
            return " • Done in background; focus moved to another window, left untouched.";
        uint me = Win32SharedNative.GetCurrentThreadId();
        for (int attempt = 0; attempt < 15; attempt++)
        {
            IntPtr foreground = Win32SharedNative.GetForegroundWindow();
            if (Win32SharedNative.GetAncestor(foreground, 2) == before) return " • Done in background; focus restored.";
            uint fgThread = Native.GetWindowThreadProcessId(foreground, out _), targetThread = Native.GetWindowThreadProcessId(before, out _);
            bool fgOk = Native.IsWindowResponsive(foreground), toOk = Native.IsWindowResponsive(before);
            bool a = fgOk && me != fgThread && Native.AttachThreadInput(me, fgThread, true), b = fgOk && toOk && fgThread != targetThread && Native.AttachThreadInput(fgThread, targetThread, true);
            try { Native.BringWindowToTop(before); Native.SetForegroundWindow(before); }
            finally { if (b) Native.AttachThreadInput(fgThread, targetThread, false); if (a) Native.AttachThreadInput(me, fgThread, false); }
            if (Win32SharedNative.GetAncestor(Win32SharedNative.GetForegroundWindow(), 2) == before) return " • Done in background; focus restored.";
            Thread.Sleep(30);
        }
        MacroTrace.Warn("driver", "focus-return", "Focus remained on browser.", new { before = $"0x{before.ToInt64():X}" });
        return " • Done in background but focus stayed on browser; click your working window before typing.";
    }

    private WindowsActionResult ExecuteCore(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken cancellationToken)
    {
        using var deadline = Deadline(cancellationToken, step.Kind == WindowsStepKind.Delay ? Timeout.Infinite : Math.Clamp(step.TimeoutMs, 100, 30000));
        var token = deadline.Token;
        if (step.Kind != WindowsStepKind.Delay && step.Kind != WindowsStepKind.FocusWindow && Native.IsWindow((IntPtr)target.Handle))
        {
            uint outerCloak = WindowsPreflight.ReadCloakState((IntPtr)target.Handle);
            uint hostedCloak = target.HostedContent is { } hc && Native.IsWindow((IntPtr)hc.Handle) ? WindowsPreflight.ReadCloakState((IntPtr)hc.Handle) : 0u;
            if (WindowsPreflight.CloakReason(outerCloak, hostedCloak) is { } cloakReason)
                throw MacroTrace.Failure(new WindowsOperationException(cloakReason), "preflight", "window-cloaked");
        }
        ValidateTarget(target, token);
        if (step.Kind != WindowsStepKind.Delay && step.Kind != WindowsStepKind.FocusWindow)
        {
            if (WindowsPreflight.CollapsesTreeInBackground(target)
                && Win32SharedNative.GetAncestor(Win32SharedNative.GetForegroundWindow(), 2) != (IntPtr)target.Handle)
                throw MacroTrace.Failure(new WindowsOperationException("Steam/CEF collapses its accessibility tree in the background; enable 'Bring to front' in the block editor."), "preflight", "background-tree-collapsed");
        }
        if (step.Kind == WindowsStepKind.Delay)
        {
            if (!MacroDelay.TryParseMilliseconds(step.Text, out int delay, out string delayError))
                throw MacroTrace.Failure(new WindowsOperationException(delayError), "driver", "action-preflight");
            MacroDelay.WaitBlocking(delay, token);
            ValidateTarget(target, token); return new(true, "Wait completed.");
        }
        if (step.Kind is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText)
            return Wait(target, step, token);
        MacroTrace.Stage("find-element");
        if (SupportsUnifiedDirectVisual(step.Kind)
            && step.Element.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback, VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 } utDirect)
        {
            return ExecuteUnifiedVisual(target, step, utDirect, token);
        }
        bool hasShadowFallback = step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.SelectItem or WindowsStepKind.Expand
            && step.Element.UnifiedTarget is { Mode: UnifiedTargetMode.UiaPrimaryWithShadow, VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 };
        Resolved found;
        try
        {
            if (hasShadowFallback)
            {
                using var uiaBudget = Deadline(token, Math.Min(450, Math.Max(150, step.TimeoutMs / 3)));
                found = ResolveForAction(target, step, uiaBudget.Token);
            }
            else
            {
                found = ResolveForAction(target, step, token);
            }
        }
        catch (Exception ex) when (hasShadowFallback && ShouldFallbackToShadowVisual(ex, token))
        {
            MacroTrace.Info("driver", "unified.shadow-fallback", "UIA target not found after SPA/screen change; falling back to ShadowVisual.");
            return ExecuteUnifiedVisual(target, step, step.Element.UnifiedTarget!, token);
        }
        if (IsPassword(found.Element)) throw MacroTrace.Failure(new WindowsOperationException("Action was not sent to password / protected field."), "driver", "action-preflight");
        if (step.Kind != WindowsStepKind.FocusWindow && (!ActionVisible(target, step, found) && step.Kind != WindowsStepKind.ScrollIntoView
            || !ElementEnabled(found.Element) || !ActionScopeUsable(step, found.Scope)))
            throw MacroTrace.Failure(new WindowsOperationException("Selected element must be visible and enabled. The window may be minimized or blocked by a dialog."), "driver", "not-enabled");
        if (step.Kind is WindowsStepKind.SetText or WindowsStepKind.ClearText or WindowsStepKind.AppendText)
            while (true)
            {
                try { return WriteText(target, step, found, token); }
                catch (WindowsObservationUnknownException ex) { PauseObserving(token, 65, ex.Message); found = ResolveForAction(target, step, token); }
            }
        bool attempted = false;
        try
        {
            ValidateTarget(target, token); token.ThrowIfCancellationRequested();
            MacroTrace.Stage(step.Kind.ToString());
            switch (step.Kind)
            {
                case WindowsStepKind.InvokeElement:
                case WindowsStepKind.SelectItem:
                case WindowsStepKind.ToggleOn:
                case WindowsStepKind.ToggleOff:
                case WindowsStepKind.Expand:
                case WindowsStepKind.Collapse:
                case WindowsStepKind.FocusElement:
                    if (step.Kind == WindowsStepKind.InvokeElement && step.Element.Web)
                        found = FreshWebInvokeTarget(target, step.Element, found, token);
                    return ActionProvider(found, target, step, token).Execute(step, token);
                case WindowsStepKind.SetRangeValue:
                    string rawRangeText = (step.Text ?? "").Trim();
                    bool isRelativeRange = TryParseRelativeRangeDelta(rawRangeText, out double relativeDelta);
                    double parsedNumber = 0;
                    if (!isRelativeRange && (!double.TryParse(rawRangeText, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNumber) || !double.IsFinite(parsedNumber)))
                        throw MacroTrace.Failure(new WindowsOperationException("Invalid numeric value; use a decimal number for absolute or +10 / -5 for relative."), "driver", "action-preflight");
                    var range = found.Element.Patterns.RangeValue.PatternOrDefault ?? throw MacroTrace.Failure(new WindowsOperationException("Element does not support range values."), "driver", "action-preflight");
                    double number = isRelativeRange
                        ? Math.Clamp(range.Value.Value + relativeDelta, range.Minimum.Value, range.Maximum.Value)
                        : parsedNumber;
                    if (range.IsReadOnly.Value || number < range.Minimum.Value || number > range.Maximum.Value)
                        throw MacroTrace.Failure(new WindowsOperationException("Numeric value is read-only or out of range."), "driver", "action-preflight");
                    if (Math.Abs(range.Value.Value - number) < 1e-9) return new(true, "Numeric value is already at the requested value.") { AlreadySatisfied = true };
                    attempted = true; range.SetValue(number);
                    return VerifyRead(() => Math.Abs(range.Value.Value - number) < 1e-9, "Numeric value verified.", token);
                case WindowsStepKind.ScrollIntoView:
                    var scroll = found.Element.Patterns.ScrollItem.PatternOrDefault ?? throw MacroTrace.Failure(new WindowsOperationException("Element does not support ScrollIntoView."), "driver", "action-preflight");
                    attempted = true; scroll.ScrollIntoView();
                    return VerifyRead(() => Visible(found.Element, target), "Element scrolled into view.", token);
                case WindowsStepKind.FocusWindow when step.Element.ContentScope == WindowsContentScope.HostedContent:
                    throw MacroTrace.Failure(new WindowsOperationException("Hosted content cannot be focused alone; use the window frame bring-to-front step."), "driver", "action-preflight");
                case WindowsStepKind.FocusWindow:
                    if (step.Element.ControlType != "Window") throw MacroTrace.Failure(new WindowsOperationException("Bring-to-front can only be used on an explicitly selected window step."), "driver", "action-preflight");
                    if (Native.IsIconic(found.Scope)) { attempted = true; Native.ShowWindow(found.Scope, 9); }
                    token.ThrowIfCancellationRequested(); attempted = true; bool accepted = Native.SetForegroundWindow(found.Scope);
                    if (!accepted && Win32SharedNative.GetForegroundWindow() != found.Scope) return new(false, "Bring-to-front requested; Windows did not confirm focus change.", true);
                    return new(Win32SharedNative.GetForegroundWindow() == found.Scope, "Bring-to-front result checked.", true);
                default: throw MacroTrace.Failure(new WindowsOperationException("This step type is not supported by the Windows driver."), "driver", "action-preflight");
            }
        }
        catch (Exception ex) when (attempted)
        { throw MacroTrace.Failure(new WindowsOperationException("Action may have been sent; not retried. " + ex.Message, true, ex) { Method = WindowsMethods.ForKind(step.Kind) }, "driver", "action-preflight"); }
    }

    internal static bool ShouldFallbackToShadowVisual(Exception ex, CancellationToken outerToken)
    {
        if (outerToken.IsCancellationRequested) return false;
        if (ex is OperationCanceledException)
            return true;
        if (ex is WindowsOperationException winEx)
        {
            if (winEx.MayHaveChangedApplication || winEx.IdentityMismatch != IdentityMismatch.None)
                return false;
            return winEx.ElementAbsent || winEx.InnerException is OperationCanceledException;
        }
        return false;
    }

    internal static bool TryParseRelativeRangeDelta(string? raw, out double delta)
    {
        delta = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();
        if (trimmed[0] is not ('+' or '-')) return false;
        if (trimmed.EndsWith("%", StringComparison.Ordinal))
            trimmed = trimmed[..^1].Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out delta)
            && double.IsFinite(delta);
    }

    private WindowsActionProvider ActionProvider(Resolved found, WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
    {
        var element = found.Element;
        var button = NativeButton(element, target, found.Scope);
        string fw = Read(() => element.Properties.FrameworkId.ValueOrDefault ?? "", "");
        string cls = Read(() => element.Properties.ClassName.ValueOrDefault ?? "", "");
        string ct = SelectorType(element);
        bool preferLegacySelect = step.Kind == WindowsStepKind.SelectItem
            && (fw.Equals("Qt", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("SysTabControl32", StringComparison.OrdinalIgnoreCase)
                || step.Element.Ancestors.Any(a => a.ClassName.Equals("SysTabControl32", StringComparison.OrdinalIgnoreCase))
                || (fw.Equals("Win32", StringComparison.OrdinalIgnoreCase) && ct == "TabItem")
                || (ct == "TreeItem" && fw.Equals("VCL", StringComparison.OrdinalIgnoreCase)));
        HashSet<long>? initialPopups = null;
        if (step.Kind == WindowsStepKind.InvokeElement)
        {
            try { initialPopups = VisibleProcessWindows(target.ProcessId); }
            catch { initialPopups = null; }
        }
        var provider = new WindowsActionProvider {
            AllowSoftPinFallback = true,
            PreferLegacySelect = preferLegacySelect,
            ModalWindowAppeared = initialPopups == null ? null : () => {
                try { return VisibleProcessWindows(target.ProcessId).Any(h => !initialPopups.Contains(h)); }
                catch { return false; }
            },
            NativeButtonVerified = button != IntPtr.Zero, MenuButton = TypeOf(element) == ControlType.Button,
            Verify = state => SkipWebReadback(target, step) ? MinimizedWebDispatch()
                : VerifyRead(state, "Action state verified.", token, step.Element.Web ? () => SkipWebReadback(target, step) : null),
        };
        if (button != IntPtr.Zero) provider.Send[WindowsActionMethod.NativeButtonClick] = () => {
            // Re-prove the HWND immediately before the one BM_CLICK, with exactly the existing native rule.
            if (NativeButton(element, target, found.Scope) != button) throw new WindowsOperationException("Standard button identity changed.");
            token.ThrowIfCancellationRequested();
            if (!Native.PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero)) throw new WindowsOperationException("Could not queue click message to standard button.");
        };
        if (element.Patterns.Invoke.PatternOrDefault is { } invoke) provider.Send[WindowsActionMethod.Invoke] = () => { Native.AllowSetForegroundWindow(target.ProcessId); invoke.Invoke(); };
        if (LegacyAction(element)) provider.Send[WindowsActionMethod.LegacyDefault] = () => { Native.AllowSetForegroundWindow(target.ProcessId); element.Patterns.LegacyIAccessible.Pattern.DoDefaultAction(); };
        if (element.Patterns.SelectionItem.PatternOrDefault is { } selection) {
            provider.Send[WindowsActionMethod.Select] = () => { Native.AllowSetForegroundWindow(target.ProcessId); selection.Select(); };
            provider.Desired[WindowsActionMethod.Select] = () => selection.IsSelected.Value;
        }
        if (element.Patterns.Toggle.PatternOrDefault is { } toggle) {
            foreach (var method in new[] { WindowsActionMethod.ToggleOn, WindowsActionMethod.ToggleOff }) {
                var desired = method == WindowsActionMethod.ToggleOn ? ToggleState.On : ToggleState.Off;
                provider.Desired[method] = () => toggle.ToggleState.Value == desired;
                provider.Send[method] = () => {
                    if (toggle.ToggleState.Value == ToggleState.Indeterminate) throw new WindowsOperationException("Three-state control is indeterminate; toggle was not changed blindly.");
                    Native.AllowSetForegroundWindow(target.ProcessId);
                    toggle.Toggle();
                };
            }
        }
        if (element.Patterns.ExpandCollapse.PatternOrDefault is { } expansion) {
            var current = expansion.ExpandCollapseState.Value;
            if (current != ExpandCollapseState.LeafNode || TypeOf(element) == ControlType.Button) {
                provider.Send[WindowsActionMethod.Expand] = () => { Native.AllowSetForegroundWindow(target.ProcessId); expansion.Expand(); };
                if (current != ExpandCollapseState.LeafNode) provider.Desired[WindowsActionMethod.Expand] = () => expansion.ExpandCollapseState.Value == ExpandCollapseState.Expanded;
            }
            if (current != ExpandCollapseState.LeafNode) {
                provider.Send[WindowsActionMethod.Collapse] = () => { Native.AllowSetForegroundWindow(target.ProcessId); expansion.Collapse(); };
                provider.Desired[WindowsActionMethod.Collapse] = () => expansion.ExpandCollapseState.Value == ExpandCollapseState.Collapsed;
            }
        }
        if (element.Properties.IsKeyboardFocusable.ValueOrDefault) {
            provider.Send[WindowsActionMethod.Focus] = () => { Native.AllowSetForegroundWindow(target.ProcessId); element.FrameworkAutomationElement.SetFocus(); };
            provider.Desired[WindowsActionMethod.Focus] = () => element.Properties.HasKeyboardFocus.Value;
        }
        if (!IsPassword(element) && TypeOf(element) is not (ControlType.Window or ControlType.Document))
            provider.Send[WindowsActionMethod.ElementCenterClick] = () => ClickElementCenter(found, target, token);
        if (step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.Expand
            && provider.Send.ContainsKey(WindowsActionMethod.ElementCenterClick)
            && !SkipWebReadback(target, step))
        {
            provider.ExecuteWithFakeInvokeGuard = (method, send, ct) => ExecuteWithFakeInvokeGuard(found, element, target, step, ct, method, send);
        }
        return provider;
    }

    private static bool IsElementUnavailable(Exception ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            if (cur is COMException com && com.HResult == unchecked((int)0x80040201)
                || cur.GetType().Name.Contains("ElementNotAvailable", StringComparison.Ordinal))
                return true;
        return false;
    }

    private static InvokeStructuralSnapshot CaptureStructuralSnapshot(AutomationElement element, WindowsWindowTarget target)
    {
        try
        {
            string name = Read(() => element.Properties.Name.ValueOrDefault ?? "", "");
            bool offscreen = Read(() => element.IsOffscreen, false);
            bool hasFocus = Read(() => element.Properties.HasKeyboardFocus.ValueOrDefault, false);
            int toggleState = -1;
            if (element.Patterns.Toggle.PatternOrDefault is { } toggle)
                toggleState = Read(() => (int)toggle.ToggleState.Value, -1);
            int expandState = -1;
            if (element.Patterns.ExpandCollapse.PatternOrDefault is { } expand)
                expandState = Read(() => (int)expand.ExpandCollapseState.Value, -1);
            bool selected = false;
            if (element.Patterns.SelectionItem.PatternOrDefault is { } selection)
                selected = Read(() => selection.IsSelected.Value, false);
            string value = "";
            if (element.Patterns.Value.PatternOrDefault is { } val)
                value = Read(() => val.Value.ValueOrDefault ?? "", "");
            int windowCount = 0;
            try { windowCount = VisibleProcessWindows(target.ProcessId).Count; } catch { }
            return new InvokeStructuralSnapshot(true, name, offscreen, hasFocus, toggleState, expandState, selected, value,
                Win32SharedNative.GetForegroundWindow(), FakeInvokeDetector.CurrentClipboardSequence(), windowCount);
        }
        catch (Exception ex) when (IsElementUnavailable(ex))
        {
            return new InvokeStructuralSnapshot(false, "", true, false, -1, -1, false, "",
                Win32SharedNative.GetForegroundWindow(), FakeInvokeDetector.CurrentClipboardSequence(), 0);
        }
    }

    private static WindowsActionResult ExecuteWithFakeInvokeGuard(
        Resolved found,
        AutomationElement element,
        WindowsWindowTarget target,
        WindowsMacroStep step,
        CancellationToken token,
        WindowsActionMethod method,
        Action send)
    {
        string elName = Read(() => element.Properties.Name.ValueOrDefault ?? "", "");
        string elHelp = Read(() => element.Properties.HelpText.ValueOrDefault ?? "", "");
        string ct = SelectorType(element);
        bool hasExpand = Read(() => element.Patterns.ExpandCollapse.IsSupported, false);
        bool isModal = !step.Element.ScopeIsMain;
        var risk = DestructiveGuard.Evaluate(
            elName,
            elHelp,
            step.Element.UnifiedTarget?.OcrFallbackText,
            step.Element.ScopeName,
            ct,
            hasExpand,
            isModal,
            step.Element.UnifiedTarget?.TemplatePngBytes);

        var dispatched = new WindowsActionResult(
            false,
            method == WindowsActionMethod.LegacyDefault ? "Legacy invoke sent once; result cannot be verified." : "Action sent once; result was not verified.",
            true) { Method = method };

        if (!DestructiveGuard.AllowsPhysicalFallback(risk))
        {
            send();
            return dispatched;
        }

        var bounds = Read(() => element.BoundingRectangle, Rectangle.Empty);
        var preStruct = CaptureStructuralSnapshot(element, target);
        byte[]? pre0 = null, pre1 = null;
        if (bounds.Width >= 8 && bounds.Height >= 8)
        {
            pre0 = FakeInvokeDetector.TryCaptureScreenLumaPatch(bounds, target.Handle);
            if (pre0 != null)
            {
                if (token.WaitHandle.WaitOne(16)) token.ThrowIfCancellationRequested();
                pre1 = FakeInvokeDetector.TryCaptureScreenLumaPatch(bounds, target.Handle);
            }
        }

        send();

        if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
        var s1 = FakeInvokeDetector.DetectStructuralChange(preStruct, CaptureStructuralSnapshot(element, target));
        if (s1.Confirmed)
        {
            MacroTrace.Info("driver", "fake-invoke.confirmed", "Action response verified.", new { signal = s1.Signal, ms = 25 });
            return new(true, "Action response verified.", true) { Method = method };
        }

        if (token.WaitHandle.WaitOne(30)) token.ThrowIfCancellationRequested();
        var s2 = FakeInvokeDetector.DetectStructuralChange(preStruct, CaptureStructuralSnapshot(element, target));
        if (s2.Confirmed)
        {
            MacroTrace.Info("driver", "fake-invoke.confirmed", "Action response verified.", new { signal = s2.Signal, ms = 55 });
            return new(true, "Action response verified.", true) { Method = method };
        }

        if (pre0 != null && pre1 != null)
        {
            var postLuma = FakeInvokeDetector.TryCaptureScreenLumaPatch(bounds, target.Handle);
            var v = FakeInvokeDetector.DetectMaskedVisualChange(pre0, pre1, postLuma);
            if (v.Confirmed)
            {
                MacroTrace.Info("driver", "fake-invoke.visual-confirmed", "Action verified via visual change.", new { ratio = Math.Round(v.ChangedRatio, 3) });
                return new(true, "Action verified via visual change.", true) { Method = method };
            }
        }

        MacroTrace.Warn("driver", "fake-invoke.fallback", "UIA invoke produced no response; falling back to one-shot physical center click.",
            new { method = method.ToString(), risk = risk.Reason });
        try
        {
            ClickElementCenter(found, target, token);
            return new(false, "UIA invoke produced no response; sent one-shot physical click at element center.", true) { Method = WindowsActionMethod.ElementCenterClick };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("driver", "fake-invoke.fallback-skipped", "Physical center click could not be applied; kept initial UIA result.", error: ex);
            return dispatched;
        }
    }

    private static void ActivateWindowForPhysicalClick(WindowsWindowTarget target, string actionLabel, CancellationToken token)
    {
        IntPtr h = (IntPtr)target.Handle;
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
        if (Win32SharedNative.GetForegroundWindow() != h)
        {
            IntPtr curFg = Win32SharedNative.GetForegroundWindow();
            uint current = Win32SharedNative.GetCurrentThreadId(), other = Native.GetWindowThreadProcessId(curFg, out _);
            bool fgOk = curFg == IntPtr.Zero || Native.IsWindowResponsive(curFg);
            bool attached = fgOk && other != 0 && other != current && Native.AttachThreadInput(current, other, true);
            try { Native.BringWindowToTop(h); Native.SetForegroundWindow(h); }
            finally { if (attached) Native.AttachThreadInput(current, other, false); }
        }
        for (int i = 0; i < 16 && Win32SharedNative.GetForegroundWindow() != h; i++)
            if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
        ValidateTarget(target, token);
        if (Win32SharedNative.GetForegroundWindow() != h)
            throw new WindowsOperationException($"Could not bring target window to front; {actionLabel} was not sent.");
    }

    private static void EnsureNoModifiersOrButtonsPressed(CancellationToken token)
    {
        for (int i = 0; i < 8 && VisualNative.Keys(); i++)
            if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
        if (VisualNative.Keys())
            throw new WindowsOperationException("Mouse button or modifier key is held down; action skipped.");
    }

    internal static void ClickLeftAndRestoreCursorCore(
        Point clickPoint,
        Rectangle desktop,
        CancellationToken token,
        Func<Point> getCursor,
        Action<Point, Rectangle> moveCursor,
        Action<string, bool> setButton,
        Func<bool>? prePressCheck = null,
        Action<int>? postClickWait = null)
    {
        token.ThrowIfCancellationRequested();
        Point saved = getCursor();
        bool moved = false, held = false;
        try
        {
            moved = true; moveCursor(clickPoint, desktop);
            token.ThrowIfCancellationRequested();
            if (prePressCheck != null && !prePressCheck())
                throw new WindowsOperationException("Target window moved, lost focus, or was covered before mouse press; click was not sent.");
            held = true; setButton("Left", true);
            setButton("Left", false); held = false;
            if (postClickWait != null) postClickWait(15);
            else token.WaitHandle.WaitOne(15);
        }
        finally
        {
            try { if (held) setButton("Left", false); }
            finally { if (moved) moveCursor(saved, desktop); }
        }
    }

    private static void ClickLeftAndRestoreCursor(Point clickPoint, Rectangle desktop, CancellationToken token, Func<bool>? prePressCheck = null)
    {
        ClickLeftAndRestoreCursorCore(
            clickPoint,
            desktop,
            token,
            VisualNative.Cursor,
            VisualNative.Move,
            VisualNative.Button,
            prePressCheck);
    }

    private static void ClickElementCenter(Resolved found, WindowsWindowTarget target, CancellationToken token)
    {
        ValidateTarget(target, token);
        if (IsPassword(found.Element)) throw new WindowsOperationException("Password field was not clicked.");
        if (target.ProcessId == Environment.ProcessId) throw new WindowsOperationException("The macro editor itself cannot be targeted.");

        ActivateWindowForPhysicalClick(target, "center click", token);
        EnsureNoModifiersOrButtonsPressed(token);

        if (Read(() => found.Element.IsOffscreen, false) && found.Element.Patterns.ScrollItem.PatternOrDefault is { } scrollPattern)
        {
            try { scrollPattern.ScrollIntoView(); token.WaitHandle.WaitOne(60); } catch { }
        }

        var bounds = found.Element.BoundingRectangle;
        var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
        if (bounds.Width < 2 || bounds.Height < 2)
            throw new WindowsOperationException("Element screen bounds are invalid; center click was not sent.");
        var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (!desktop.Contains(center) || !VisualNative.ExactRootOrOwnedPopup(center, target.Handle))
            throw new WindowsOperationException("Element center is off-screen or covered by another window; click was not sent.");

        ClickLeftAndRestoreCursor(
            center,
            desktop,
            token,
            () => !token.IsCancellationRequested
                && Native.IsWindow((IntPtr)target.Handle)
                && !Native.IsIconic((IntPtr)target.Handle)
                && Win32SharedNative.GetForegroundWindow() == (IntPtr)target.Handle
                && desktop.Contains(center)
                && VisualNative.ExactRootOrOwnedPopup(center, target.Handle));
    }

    private WindowsElementInfo TryAttachUnifiedTarget(
        WindowsElementInfo info,
        Scan path,
        WindowsWindowTarget target,
        IntPtr scopeHandle,
        Context scopedContext,
        Point clickPoint,
        CancellationToken token)
    {
        try
        {
            // Security Rule 2: never capture password fields as visual templates.
            if (info.IsPassword) return info;

            WindowsElementSelector? scopeContainer = null;
            Rectangle? containerBounds = null;
            var byKey = path.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal);
            for (int i = path.Nodes.Count - 2; i >= 0; i--)
            {
                var ancNode = path.Nodes[i];
                string ct = SelectorType(ancNode.Element);
                if (ct is "Document" or "Window") break;
                var b = Read(() => ancNode.Element.BoundingRectangle, Rectangle.Empty);
                if (b.Width < 48 || b.Height < 48) continue;
                var ancSel = CaptureSelectorFromScan(ancNode, byKey, new(), target, scopeHandle, scopedContext, token, strict: false, evidence: false);
                bool hasIdentity = WindowsRecording.IdentityError(ancSel) == null
                    && (!string.IsNullOrWhiteSpace(ancSel.Name)
                        || (ancSel.AutomationId.Length > 0 && !WindowsSelectorMatching.UnstableWebId(ancSel.AutomationId))
                        || ancSel.LandmarkType is > 0);
                if (hasIdentity)
                {
                    scopeContainer = ancSel with { UnifiedTarget = null };
                    containerBounds = b;
                    break;
                }
            }

            var capture = new GdiScreenCaptureProvider();
            bool winForeground = Win32SharedNative.GetForegroundWindow() == (IntPtr)target.Handle;
            string tplName = string.IsNullOrWhiteSpace(info.Name) ? info.ControlType : info.Name;
            var winFrame = capture.CaptureWindowFastRoi((IntPtr)target.Handle);
            var built = UnifiedTargetRouter.TryBuildMicroTemplate(
                winFrame,
                info.Bounds,
                clickPoint,
                containerBounds,
                tplName);

            bool hoverParked = false;
            bool usedCleanFrame = false;

            var winStats = UnifiedTargetRouter.ComputeFrameLumaStats(winFrame);
            if (built == null)
            {
                MacroTrace.Warn("driver", "unified.capture-empty", "Could not generate hybrid micro-template.", new {
                    captureApi = winFrame.CaptureApi, winForeground, frameBounds = winFrame.Bounds,
                    frameMeanLuma = winStats.MeanLuma, frameBlank = winStats.IsBlank, targetBounds = info.Bounds, containerBounds });
                return info;
            }

            bool needsVisualPrimary = WindowsRecording.IdentityError(info.Selector) != null;
            var mode = !needsVisualPrimary
                ? UnifiedTargetMode.UiaPrimaryWithShadow
                : scopeContainer != null ? UnifiedTargetMode.ContainerScopedVisual : UnifiedTargetMode.WindowRelativeFallback;

            var localBounds = Rectangle.Intersect(
                new Rectangle(info.Bounds.X - winFrame.Bounds.X, info.Bounds.Y - winFrame.Bounds.Y, info.Bounds.Width, info.Bounds.Height),
                new Rectangle(0, 0, winFrame.Width, winFrame.Height));
            var winRoi = localBounds.Width > 0 && localBounds.Height > 0
                ? NormalizedRect.FromPixelRect(
                    Rectangle.Inflate(localBounds, 48, 48),
                    winFrame.Width,
                    winFrame.Height)
                : null;

            var packet = new UnifiedTargetPacket
            {
                Mode = mode,
                ScopeContainerUia = scopeContainer,
                VisualMicroTemplate = built.Value.Template,
                TemplatePngBytes = built.Value.PngBytes,
                WindowRelativeRoi = winRoi,
                OcrFallbackText = string.IsNullOrWhiteSpace(info.Name) ? null : info.Name
            };
            MacroTrace.Info("driver", "unified.capture", "Hybrid visual template captured.", new
            {
                mode = mode.ToString(),
                captureApi = winFrame.CaptureApi,
                winForeground,
                frameBounds = winFrame.Bounds,
                frameDpi = winFrame.DpiScale,
                frameMeanLuma = winStats.MeanLuma,
                frameStdDev = winStats.StdDev,
                frameBlank = winStats.IsBlank,
                targetBounds = info.Bounds,
                clickPoint,
                containerBounds,
                containerName = scopeContainer?.Name ?? "",
                containerType = scopeContainer?.ControlType ?? "",
                templateSize = $"{built.Value.Template.Geometry.ButtonWidth}x{built.Value.Template.Geometry.ButtonHeight}",
                templateMeanChroma = Math.Round(built.Value.Template.Context.ColorRegions5.MeanChroma, 2),
                pngBytes = built.Value.PngBytes.Length,
                ocrTextLen = packet.OcrFallbackText?.Length ?? 0,
                hoverParked,
                usedCleanFrame
            });
            return info with { Selector = info.Selector with { UnifiedTarget = packet } };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            MacroTrace.Warn("driver", "unified.capture-skip", "Could not create hybrid visual packet; keeping pure UIA.", error: ex);
            return info;
        }
    }

    internal static bool ShouldBlockUnifiedVisualTarget(
        UnifiedTargetMode mode,
        string? recordedName,
        string? recordedOcr,
        string? liveName,
        string? liveHelpText,
        string? liveOcrText,
        string? scopeName,
        string? liveControlType,
        bool hasExpandCollapse,
        bool isInModalDialog,
        byte[]? templatePngBytes,
        out string reason)
    {
        if (mode == UnifiedTargetMode.UiaPrimaryWithShadow)
        {
            var shadowRisk = DestructiveGuard.Evaluate(
                liveName ?? recordedName,
                liveHelpText,
                liveOcrText ?? recordedOcr,
                scopeName,
                liveControlType,
                hasExpandCollapse,
                isInModalDialog,
                templatePngBytes);
            if (shadowRisk.Level == ActionRiskLevel.Blocked)
            {
                reason = shadowRisk.Reason;
                return true;
            }
            reason = "";
            return false;
        }

        var liveRisk = DestructiveGuard.Evaluate(
            liveName,
            liveHelpText,
            null,
            null,
            liveControlType,
            hasExpandCollapse,
            false);
        if (liveRisk.Level == ActionRiskLevel.Blocked && liveRisk.Reason.StartsWith("keyword:", StringComparison.Ordinal))
        {
            var recordedRisk = DestructiveGuard.Evaluate(
                recordedName,
                null,
                recordedOcr,
                null,
                liveControlType,
                hasExpandCollapse,
                false);
            if (recordedRisk.Level != ActionRiskLevel.Blocked)
            {
                reason = "shifted-" + liveRisk.Reason;
                return true;
            }
        }

        reason = "";
        return false;
    }

    private WindowsActionResult ExecuteUnifiedVisual(
        WindowsWindowTarget target,
        WindowsMacroStep step,
        UnifiedTargetPacket packet,
        CancellationToken token)
    {
        ValidateTarget(target, token);
        if (target.ProcessId == Environment.ProcessId)
            throw new WindowsOperationException("The macro editor itself cannot be targeted.");

        Rectangle? liveContainerBounds = null;
        if (packet.ScopeContainerUia != null)
        {
            try
            {
                var containerFound = Resolve(target, packet.ScopeContainerUia, token);
                if (containerFound != null)
                {
                    var cb = Read(() => containerFound.Element.BoundingRectangle, Rectangle.Empty);
                    if (cb.Width >= 24 && cb.Height >= 24) liveContainerBounds = cb;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        IntPtr h = (IntPtr)target.Handle;
        bool temporarilyUnhidGhost = false;
        uint savedGhostKey = 0, savedGhostFlags = 0;
        byte savedGhostAlpha = 255;
        IntPtr ghostExStyle = Native.ExStyle(h);
        if ((ghostExStyle.ToInt64() & 0x80000L) != 0
            && Native.GetLayeredWindowAttributes(h, out savedGhostKey, out savedGhostAlpha, out savedGhostFlags)
            && savedGhostAlpha < 250)
        {
            temporarilyUnhidGhost = Native.SetLayeredWindowAttributes(h, savedGhostKey, 255, savedGhostFlags != 0 ? savedGhostFlags : 0x2u);
        }
        try
        {
            ActivateWindowForPhysicalClick(target, "hybrid visual click", token);

            var capture = new GdiScreenCaptureProvider();
            var frame = capture.CaptureWindowFastRoi(h, liveContainerBounds);
            var hit = UnifiedTargetRouter.TryFindVisualTarget(frame, packet, liveContainerBounds, token, dumpOnFailure: true);
            MacroTrace.Write("driver", "unified.visual-diag", hit.Found ? TraceLevel.Info : TraceLevel.Warn,
                hit.Found ? "Hybrid visual match diagnostic (found)." : "Hybrid visual match diagnostic (not found).",
                new { found = hit.Found, source = hit.Source, mode = packet.Mode.ToString(), score = Math.Round(hit.Score, 4), diag = hit.Diag });
            if (!hit.Found)
                throw MacroTrace.Failure(new WindowsOperationException($"Hybrid visual target not found on screen (Best={hit.Score:F3}): {hit.Reason}") { ElementAbsent = true }, "driver", "unified-visual");

            var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (!desktop.Contains(hit.ClickPoint) || !VisualNative.ExactRootOrOwnedPopup(hit.ClickPoint, target.Handle))
                throw new WindowsOperationException("Hybrid target click point is off-screen or covered by another window; click was not sent.");

            var fgGameDecision = GameGuard.CheckWindow(Win32SharedNative.GetForegroundWindow().ToInt64());
            if (fgGameDecision.Blocked)
                throw MacroTrace.Failure(new WindowsOperationException("Hybrid visual click blocked by GameGuard: " + fgGameDecision.Reason), "driver", "unified-visual-game-guard");
            var targetGameDecision = GameGuard.CheckWindow(target.Handle, target.ExecutablePath);
            if (targetGameDecision.Blocked)
                throw MacroTrace.Failure(new WindowsOperationException("Hybrid visual click blocked by GameGuard: " + targetGameDecision.Reason), "driver", "unified-visual-game-guard");

            FlaUI.Core.AutomationElements.AutomationElement? liveEl = null;
            try
            {
                liveEl = _automation.FromPoint(hit.ClickPoint);
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            if (liveEl != null)
            {
                if (IsPassword(liveEl))
                    throw MacroTrace.Failure(new WindowsOperationException("Action was not sent to password / protected field."), "driver", "unified-visual-password");

                string? liveName = Read(() => liveEl.Properties.Name.ValueOrDefault, null);
                string? liveHelp = Read(() => liveEl.Properties.HelpText.ValueOrDefault, null);
                string liveCt = Read(() => SelectorType(liveEl), "");
                bool hasExpand = Read(() => liveEl.Patterns.ExpandCollapse.IsSupported, false);
                if (ShouldBlockUnifiedVisualTarget(
                        packet.Mode,
                        step.Element.Name,
                        packet.OcrFallbackText,
                        liveName,
                        liveHelp,
                        hit.Diag?.OcrMatchedText,
                        step.Element.ScopeName,
                        liveCt,
                        hasExpand,
                        !step.Element.ScopeIsMain,
                        packet.TemplatePngBytes,
                        out string blockReason))
                {
                    throw MacroTrace.Failure(new WindowsOperationException("Hybrid visual click blocked by safety guard (" + blockReason + ")."), "driver", "unified-visual-guard");
                }
            }
            else if (packet.Mode == UnifiedTargetMode.UiaPrimaryWithShadow
                     && ShouldBlockUnifiedVisualTarget(
                            packet.Mode,
                            step.Element.Name,
                            packet.OcrFallbackText,
                            null,
                            null,
                            hit.Diag?.OcrMatchedText,
                            step.Element.ScopeName,
                            step.Element.ControlType,
                            false,
                            !step.Element.ScopeIsMain,
                            packet.TemplatePngBytes,
                            out string shadowBlockReason))
            {
                throw MacroTrace.Failure(new WindowsOperationException("Hybrid visual click blocked by safety guard (" + shadowBlockReason + ")."), "driver", "unified-visual-guard");
            }

            EnsureNoModifiersOrButtonsPressed(token);
            ClickLeftAndRestoreCursor(
                hit.ClickPoint,
                desktop,
                token,
                () => !token.IsCancellationRequested
                    && Native.IsWindow((IntPtr)target.Handle)
                    && !Native.IsIconic((IntPtr)target.Handle)
                    && Win32SharedNative.GetForegroundWindow() == (IntPtr)target.Handle
                    && desktop.Contains(hit.ClickPoint)
                    && VisualNative.ExactRootOrOwnedPopup(hit.ClickPoint, target.Handle));

            MacroTrace.Info("driver", "unified.visual-clicked", "Hybrid visual target clicked.", new { source = hit.Source, score = hit.Score, mode = packet.Mode.ToString() });
            return new WindowsActionResult(true, "Hybrid visual target clicked (" + hit.Source + ").", true) { Method = WindowsActionMethod.ElementCenterClick };
        }
        finally
        {
            if (temporarilyUnhidGhost && Native.IsWindow(h))
                Native.SetLayeredWindowAttributes(h, savedGhostKey, savedGhostAlpha, savedGhostFlags != 0 ? savedGhostFlags : 0x2u);
        }
    }

    // At the step deadline an unresolved Unknown is reported as such (never as "absent" or "gone").
    private static void PauseObserving(CancellationToken token, int milliseconds, string? unknown)
    {
        if (!token.WaitHandle.WaitOne(milliseconds)) return;
        if (unknown != null) throw MacroTrace.Failure(new WindowsOperationException("Target could not be verified: " + unknown + " Action was not sent.", false, new OperationCanceledException(token)), "driver", "PauseObserving");
        token.ThrowIfCancellationRequested();
    }

    private WindowsActionResult Wait(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
    {
        if (step.Kind == WindowsStepKind.WaitForText && string.IsNullOrEmpty(step.Text)) throw MacroTrace.Failure(new WindowsOperationException("Expected text cannot be empty."), "driver", "wait-condition");
        string? unknown = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var found = Resolve(target, step.Element, token); unknown = null;
                if (step.Kind == WindowsStepKind.WaitForElementGone && (found == null || found.Visibility == WindowsObservation.Visibility.Hidden))
                    return new(true, "Element confirmed absent.");
                if (found?.Visibility == WindowsObservation.Visibility.Unknown) unknown = "Element visibility could not be read.";
                if (found != null && found.Visible)
                {
                    if (IsPassword(found.Element)) throw MacroTrace.Failure(new WindowsOperationException("Password / protected field was not read."), "driver", "wait-condition");
                    if (step.Kind == WindowsStepKind.WaitForElement) return new(true, "Element found visible.");
                    if (step.Kind == WindowsStepKind.WaitForText) MacroTrace.Stage("wait-text");
                    if (step.Kind == WindowsStepKind.WaitForText && ReadText(found, token).Contains(Normalize(step.Text), StringComparison.Ordinal))
                        return new(true, "Expected text verified from element.");
                }
            }
            // A hung application is "not yet", not "gone" or "failed": keep observing until the step deadline.
            catch (Exception ex) when (ex is not (OperationCanceledException or WindowsOperationException) && IsProviderTimeout(ex)) { MacroTrace.Limited("driver", "provider-timeout", "Waiting for provider; keeping current timeout.", error: ex); }
            catch (WindowsObservationUnknownException ex) { unknown = ex.Message; }
            PauseObserving(token, 75, unknown);
        }
    }

    internal static WindowsActionResult VerifyRead(Func<bool> state, string message, CancellationToken token, Func<bool>? skipReadback = null)
    {
        MacroTrace.Stage("verify-read");
        var clock = Stopwatch.StartNew();
        do
        {
            if (skipReadback?.Invoke() == true) return MinimizedWebDispatch();
            token.ThrowIfCancellationRequested();
            try
            {
                if (state()) return new(true, message, true);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return new(false, "Action sent; read-back skipped because target closed or refreshed.", true);
            }
            if (token.WaitHandle.WaitOne(50)) token.ThrowIfCancellationRequested();
        } while (clock.ElapsedMilliseconds < 350);
        return new(false, "Action sent (read-back differs/delayed).", true);
    }

    internal static bool SupportsUnifiedDirectVisual(WindowsStepKind kind)
        => kind is WindowsStepKind.InvokeElement or WindowsStepKind.SelectItem or WindowsStepKind.Expand;

    internal static bool IsChromiumUiaBackgroundCapable(WindowsElementSelector selector, WindowsActionMethod method)
        => (selector.Web || selector.FrameworkId == "Chrome") && method != WindowsActionMethod.ElementCenterClick;

    private static bool SkipWebReadback(WindowsWindowTarget target, WindowsMacroStep step)
        => false;
    private static WindowsActionResult MinimizedWebDispatch()
        => new(false, "Page is minimized; action sent, read-back skipped.", true);
    private static bool ActionVisible(WindowsWindowTarget target, WindowsMacroStep step, Resolved found)
        => found.Visible || SkipWebReadback(target, step);
    private static bool ActionScopeUsable(WindowsMacroStep step, IntPtr scope)
    {
        if (!IsChromiumUiaBackgroundCapable(step.Element, step.Method)) return ScopeUsable(scope);
        IntPtr root = Win32SharedNative.GetAncestor(scope, 2);
        return Native.IsWindowEnabled(scope) && !Native.IsIconic(scope) && !WindowsPreflight.IsWindowCloaked(scope)
            && (root == IntPtr.Zero || Native.IsWindowEnabled(root) && !Native.IsIconic(root) && !WindowsPreflight.IsWindowCloaked(root));
    }

    private WindowsActionResult WriteText(WindowsWindowTarget target, WindowsMacroStep step, Resolved found, CancellationToken token)
    {
        MacroTrace.Stage("set-value");
        string value = step.Kind == WindowsStepKind.ClearText ? "" : step.Text;
        if (value == null || value.Length > MaximumInputLength || value.Contains('\0') || step.Kind == WindowsStepKind.AppendText && value.Length == 0)
            throw MacroTrace.Failure(new WindowsOperationException("Text is empty, too long, or invalid."), "driver", "set-value");
        if (!Writable(found.Element, found.NativeEditor)) throw MacroTrace.Failure(new WindowsOperationException("Selected field does not support direct text input."), "driver", "set-value");
        string before = ReadText(found, token);
        string desired = step.Kind == WindowsStepKind.AppendText ? before + Normalize(value) : Normalize(value);
        if (desired.Length > MaximumTextLength) throw MacroTrace.Failure(new WindowsOperationException("Resulting text exceeds the length limit for this version."), "driver", "set-value");
        var method = found.NativeEditor != IntPtr.Zero ? WindowsActionMethod.NativeText : WindowsActionMethod.Value;
        if (step.Method != WindowsActionMethod.Auto && step.Method != method)
            MacroTrace.Info("driver", "method.soft-pin-fallback", "Text input method updated.", new { pinned = step.Method.ToString(), used = method.ToString() });
        if (desired == before && !SkipWebReadback(target, step)) return new(true, "Text is already at the requested value.") { Method = method, AlreadySatisfied = true };
        // Re-resolve all selectors and context immediately before the single write. Never retry an uncertain mutation.
        var checkedFound = Resolve(target, step.Element, token) ?? throw MacroTrace.Failure(new WindowsOperationException("Text field changed; text was not sent."), "driver", "set-value");
        // Not yet visible/enabled (e.g. a window still restoring) is transient: nothing was sent, observe again.
        if (!ActionVisible(target, step, checkedFound) || !ElementEnabled(checkedFound.Element) || step.Element.Web && !ActionScopeUsable(step, checkedFound.Scope))
            throw MacroTrace.Failure(new WindowsObservationUnknownException("Text field is not yet visible and enabled."), "driver", "set-value");
        // Someone else changed the text or the field: do not fight the user/app.
        if ((checkedFound.NativeEditor != IntPtr.Zero ? WindowsActionMethod.NativeText : WindowsActionMethod.Value) != method)
            throw new WindowsObservationUnknownException("Text input method changed after last read; text was not sent.");
        if (IsPassword(checkedFound.Element) || !Writable(checkedFound.Element, checkedFound.NativeEditor))
            throw MacroTrace.Failure(new WindowsOperationException("Field became read-only or password; text was not sent."), "driver", "set-value");
        bool attempted = false;
        bool skipWriteReadback = SkipWebReadback(target, step);
        try
        {
            ValidateTarget(target, token); token.ThrowIfCancellationRequested();
            MacroTrace.Stage("set-value");
            // Native fallback is selected BEFORE any mutation and is restricted to independently proven standard child HWNDs.
            if (checkedFound.NativeEditor != IntPtr.Zero)
            {
                IntPtr native = NativeEditor(checkedFound.Element, target, checkedFound.Scope, true);
                if (native == IntPtr.Zero || native != checkedFound.NativeEditor) throw MacroTrace.Failure(new WindowsOperationException("Standard text field identity changed."), "driver", "set-value");
                string raw = Native.ReadEditor(native);
                token.ThrowIfCancellationRequested();
                if (step.Kind == WindowsStepKind.AppendText)
                {
                    attempted = true; Native.SendScalar(native, 0x00B1, new IntPtr(raw.Length), new IntPtr(raw.Length), true);
                    token.ThrowIfCancellationRequested(); Native.SendString(native, 0x00C2, new IntPtr(1), Normalize(value).Replace("\n", "\r\n"));
                }
                else
                {
                    // Not WM_SETTEXT: a multiline edit sends no EN_CHANGE for it and it clears the modified flag, so
                    // the application may never learn about the change. Select-all + replace
                    // behaves like typing: EN_CHANGE, EM_GETMODIFY=TRUE, undoable. Selection alone changes no text.
                    Native.SendScalar(native, 0x00B1, IntPtr.Zero, new IntPtr(-1), false); // EM_SETSEL all
                    token.ThrowIfCancellationRequested();
                    attempted = true; Native.SendString(native, 0x00C2, new IntPtr(1), desired.Replace("\n", "\r\n")); // EM_REPLACESEL, can undo
                }
            }
            else
            {
                var pattern = checkedFound.Element.Patterns.Value.PatternOrDefault;
                if ((pattern == null || pattern.IsReadOnly.Value) && !LegacyWritable(checkedFound.Element)) throw MacroTrace.Failure(new WindowsOperationException("Alan salt okunur hale geldi."), "driver", "set-value");
                token.ThrowIfCancellationRequested(); attempted = true;
                if (pattern != null && !pattern.IsReadOnly.Value) pattern.SetValue(desired);
                else checkedFound.Element.Patterns.LegacyIAccessible.Pattern.SetValue(desired);
            }
            if (skipWriteReadback || SkipWebReadback(target, step)) return MinimizedWebDispatch() with { Method = method };
            return VerifyRead(() => {
                var after = Resolve(target, step.Element, token);
                MacroTrace.Stage("verify-read");
                return after != null && ReadText(after, token) == desired;
            }, "Text verified by reading back from element.", token, step.Element.Web ? () => SkipWebReadback(target, step) : null) with { Method = method };
        }
        catch (Exception ex) when (attempted)
        { throw MacroTrace.Failure(new WindowsOperationException("Text action may have been sent; not retried. " + ex.Message, true, ex) { Method = method }, "driver", "set-value"); }
    }
}
