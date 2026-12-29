using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CustomTouchpad;

internal static class WindowsMethods
{
    internal static bool Compatible(WindowsStepKind kind, WindowsActionMethod method)
    {
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(method)) return false;
        if (method == WindowsActionMethod.Auto) return true;
        return kind switch {
            WindowsStepKind.InvokeElement => method is WindowsActionMethod.Invoke or WindowsActionMethod.Expand or WindowsActionMethod.Select or WindowsActionMethod.LegacyDefault or WindowsActionMethod.NativeButtonClick or WindowsActionMethod.ElementCenterClick,
            WindowsStepKind.Expand => method == WindowsActionMethod.Expand,
            WindowsStepKind.Collapse => method == WindowsActionMethod.Collapse,
            WindowsStepKind.SelectItem => method is WindowsActionMethod.Select or WindowsActionMethod.LegacyDefault or WindowsActionMethod.ElementCenterClick,
            WindowsStepKind.ToggleOn => method == WindowsActionMethod.ToggleOn,
            WindowsStepKind.ToggleOff => method == WindowsActionMethod.ToggleOff,
            WindowsStepKind.FocusElement => method == WindowsActionMethod.Focus,
            WindowsStepKind.AppendText or WindowsStepKind.SetText or WindowsStepKind.ClearText => method is WindowsActionMethod.Value or WindowsActionMethod.NativeText,
            WindowsStepKind.SetRangeValue => method == WindowsActionMethod.RangeValue,
            WindowsStepKind.ScrollIntoView => method == WindowsActionMethod.Scroll,
            WindowsStepKind.FocusWindow => method == WindowsActionMethod.WindowFocus,
            WindowsStepKind.WaitForText => method == WindowsActionMethod.ReadText,
            WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone => method == WindowsActionMethod.Observe,
            WindowsStepKind.Delay => method == WindowsActionMethod.Delay,
            _ => false,
        };
    }
    internal static string Name(WindowsActionMethod method) => method switch {
        WindowsActionMethod.Auto => "Auto", WindowsActionMethod.Invoke => "Invoke",
        WindowsActionMethod.NativeButtonClick => "Button click", WindowsActionMethod.LegacyDefault => "Legacy default",
        WindowsActionMethod.Expand => "Expand", WindowsActionMethod.Collapse => "Collapse",
        WindowsActionMethod.Focus => "Focus", WindowsActionMethod.Select => "Select",
        WindowsActionMethod.ToggleOn => "Toggle on", WindowsActionMethod.ToggleOff => "Toggle off",
        WindowsActionMethod.Value => "UIA value", WindowsActionMethod.NativeText => "Text field",
        WindowsActionMethod.RangeValue => "Slider value", WindowsActionMethod.Scroll => "Scroll into view",
        WindowsActionMethod.WindowFocus => "Window focus", WindowsActionMethod.ReadText => "Read text",
        WindowsActionMethod.Observe => "Check visibility", WindowsActionMethod.Delay => "Wait",
        WindowsActionMethod.ElementCenterClick => "Center click", _ => "Unknown method",
    };
    internal static string Label(WindowsMacroStep step) =>
        (step.Method == WindowsActionMethod.Auto ? step.Kind == WindowsStepKind.InvokeElement ? " • auto" : "" : " • " + Name(step.Method))
        + (Compatible(step.Kind, step.Method) ? "" : " • incompatible method; not ready")
        + (step.Kind == WindowsStepKind.FocusElement ? " • may bring window to front" : "")
        + (step.Calibration switch { WindowsCalibrationState.Confirmed => " • confirmed", WindowsCalibrationState.Unconfirmed => " • warning: unconfirmed", WindowsCalibrationState.Failed => " • warning: last attempt failed", _ => "" });
    internal static IReadOnlyList<WindowsActionMethod> OptimalInvokeOrder(bool nativeButtonVerified, bool includeExtended = true)
    {
        var list = new List<WindowsActionMethod>(6);
        if (nativeButtonVerified) list.Add(WindowsActionMethod.NativeButtonClick);
        list.Add(WindowsActionMethod.Invoke);
        if (includeExtended) list.Add(WindowsActionMethod.Expand);
        if (includeExtended) list.Add(WindowsActionMethod.Select);
        list.Add(WindowsActionMethod.LegacyDefault);
        if (includeExtended) list.Add(WindowsActionMethod.ElementCenterClick);
        return list;
    }

    internal static WindowsStepKind Kind(WindowsActionMethod method) => method switch {
        WindowsActionMethod.Expand => WindowsStepKind.Expand, WindowsActionMethod.Collapse => WindowsStepKind.Collapse,
        WindowsActionMethod.Select => WindowsStepKind.SelectItem, WindowsActionMethod.ToggleOn => WindowsStepKind.ToggleOn,
        WindowsActionMethod.ToggleOff => WindowsStepKind.ToggleOff, WindowsActionMethod.Focus => WindowsStepKind.FocusElement,
        _ => WindowsStepKind.InvokeElement,
    };
    internal static WindowsActionMethod ForKind(WindowsStepKind kind) => kind switch {
        WindowsStepKind.Expand => WindowsActionMethod.Expand, WindowsStepKind.Collapse => WindowsActionMethod.Collapse,
        WindowsStepKind.SelectItem => WindowsActionMethod.Select, WindowsStepKind.ToggleOn => WindowsActionMethod.ToggleOn,
        WindowsStepKind.ToggleOff => WindowsActionMethod.ToggleOff, WindowsStepKind.FocusElement => WindowsActionMethod.Focus,
        WindowsStepKind.SetRangeValue => WindowsActionMethod.RangeValue, WindowsStepKind.ScrollIntoView => WindowsActionMethod.Scroll,
        WindowsStepKind.FocusWindow => WindowsActionMethod.WindowFocus, WindowsStepKind.WaitForText => WindowsActionMethod.ReadText,
        WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone => WindowsActionMethod.Observe,
        WindowsStepKind.Delay => WindowsActionMethod.Delay, _ => WindowsActionMethod.Auto,
    };
}

// This provider boundary is shared by production UIA dispatch and headless tests. It never synthesizes input.
internal sealed class WindowsActionProvider
{
    internal Dictionary<WindowsActionMethod, Action> Send { get; } = new();
    internal Dictionary<WindowsActionMethod, Func<bool>> Desired { get; } = new();
    internal Func<Func<bool>, WindowsActionResult>? Verify { get; init; }
    internal bool NativeButtonVerified { get; init; }
    internal bool MenuButton { get; init; }
    internal bool AllowSoftPinFallback { get; init; }
    internal bool PreferLegacySelect { get; init; }
    internal bool NextStepWaitsForNewWindow { get; init; }
    internal Func<bool>? ModalWindowAppeared { get; init; }
    internal Func<WindowsActionMethod, Action, CancellationToken, WindowsActionResult>? ExecuteWithFakeInvokeGuard { get; set; }

    internal IReadOnlyList<WindowsActionMethod> AvailableOrderedMethods(WindowsStepKind kind)
    {
        if (kind == WindowsStepKind.InvokeElement)
            return WindowsMethods.OptimalInvokeOrder(NativeButtonVerified, MenuButton || AllowSoftPinFallback)
                .Where(m => (m != WindowsActionMethod.NativeButtonClick || NativeButtonVerified) && Send.ContainsKey(m))
                .ToArray();
        if (kind is WindowsStepKind.SetText or WindowsStepKind.AppendText or WindowsStepKind.ClearText)
            return new[] { WindowsActionMethod.NativeText, WindowsActionMethod.Value }.Where(Send.ContainsKey).ToArray();
        if (kind == WindowsStepKind.SelectItem)
        {
            var order = PreferLegacySelect
                ? new[] { WindowsActionMethod.LegacyDefault, WindowsActionMethod.Select, WindowsActionMethod.ElementCenterClick }
                : new[] { WindowsActionMethod.Select, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ElementCenterClick };
            return order.Where(Send.ContainsKey).ToArray();
        }
        if (kind == WindowsStepKind.Expand)
            return new[] { WindowsActionMethod.Expand, WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ElementCenterClick }
                .Where(Send.ContainsKey).ToArray();
        return new[] { WindowsMethods.ForKind(kind) }.Where(Send.ContainsKey).ToArray();
    }

    internal WindowsActionMethod ResolveEffectiveMethod(WindowsMacroStep step, out bool fellBackFromPin)
    {
        fellBackFromPin = false;
        if (step.Method == WindowsActionMethod.Auto)
        {
            if (step.Kind == WindowsStepKind.InvokeElement)
            {
                if (AllowSoftPinFallback)
                {
                    var ordered = AvailableOrderedMethods(step.Kind);
                    return ordered.Count > 0 ? ordered[0] : WindowsActionMethod.Auto;
                }
                return NativeButtonVerified && Send.ContainsKey(WindowsActionMethod.NativeButtonClick) ? WindowsActionMethod.NativeButtonClick
                    : Send.ContainsKey(WindowsActionMethod.Invoke) ? WindowsActionMethod.Invoke
                    : MenuButton && Send.ContainsKey(WindowsActionMethod.Expand) ? WindowsActionMethod.Expand
                    : Send.ContainsKey(WindowsActionMethod.LegacyDefault) ? WindowsActionMethod.LegacyDefault
                    : Send.ContainsKey(WindowsActionMethod.ElementCenterClick) ? WindowsActionMethod.ElementCenterClick
                    : WindowsActionMethod.Auto;
            }
            if (step.Kind == WindowsStepKind.SelectItem && PreferLegacySelect && Send.ContainsKey(WindowsActionMethod.LegacyDefault))
                return WindowsActionMethod.LegacyDefault;
            return WindowsMethods.ForKind(step.Kind);
        }
        bool usable = (step.Method != WindowsActionMethod.NativeButtonClick || NativeButtonVerified) && Send.ContainsKey(step.Method);
        if (usable) return step.Method;
        if (AllowSoftPinFallback)
        {
            var ordered = AvailableOrderedMethods(step.Kind);
            if (ordered.Count > 0)
            {
                fellBackFromPin = true;
                return ordered[0];
            }
        }
        return step.Method;
    }

    internal WindowsActionResult Execute(WindowsMacroStep step, CancellationToken token)
    {
        if (!WindowsMethods.Compatible(step.Kind, step.Method)) throw new WindowsOperationException("Adım türü ve yöntemi uyumsuz; Dene ile yeniden onarın.");
        var method = ResolveEffectiveMethod(step, out bool fellBack);
        if (fellBack)
            MacroTrace.Info("driver", "method.soft-pin-fallback", "Sabitlenmiş yöntem öğede bulunamadı; optimal karar ağacına dönüldü.", new { pinned = step.Method.ToString(), used = method.ToString() });
        if (method == WindowsActionMethod.Auto || method == WindowsActionMethod.NativeButtonClick && !NativeButtonVerified || !Send.TryGetValue(method, out var send))
            throw new WindowsOperationException($"Bu adım için onaylanmış yöntem ({WindowsMethods.Name(method)}) öğede artık yok; Dene ile yeniden onarın.") { Method = method };
        bool attempted = false;
        try {
            token.ThrowIfCancellationRequested();
            // An unchanged state never calibrates a method, including an already-focused element.
            if (Desired.TryGetValue(method, out var before) && before())
                return new(true, "Öğe zaten istenen durumdaydı.") { Method = method, AlreadySatisfied = true };
            token.ThrowIfCancellationRequested();
            if (!Desired.ContainsKey(method) && method is WindowsActionMethod.Invoke or WindowsActionMethod.LegacyDefault && ExecuteWithFakeInvokeGuard != null)
            {
                attempted = true;
                return ExecuteWithFakeInvokeGuard(method, send, token);
            }
            attempted = true; send();
            WindowsActionResult result;
            if (Desired.TryGetValue(method, out var desired)) {
                if (method == WindowsActionMethod.Focus)
                    result = Verify?.Invoke(desired) ?? new(desired(), "Klavye odağı geri okundu.", true) { Uncertain = true };
                else result = Verify?.Invoke(desired) ?? new(desired(), "İşlem durumu geri okundu.", true) { Uncertain = true };
            }
            else result = new(false, method == WindowsActionMethod.LegacyDefault ? "Eski yol bir kez gönderildi; sonucu doğrulanamaz." : "İşlem bir kez gönderildi; sonucu doğrulanmadı.", true);
            return result with { Method = method };
        }
        catch (Exception ex) when (attempted) {
            if (method == WindowsActionMethod.Invoke && WindowsUiaProperties.Timeout(ex)
                && (NextStepWaitsForNewWindow || ModalWindowAppeared?.Invoke() == true))
            {
                MacroTrace.Info("driver", "invoke.modal-timeout-recovered", "Invoke çağrısı modal diyalog açarken zaman aşımına uğradı; gönderildi kabul edildi.");
                return new(false, "İşlem modal pencere açtığı için zaman aşımına uğradı; gönderildi kabul edildi.", true) { Method = method };
            }
            throw new WindowsOperationException("İşlem gönderilmiş olabilir; tekrar gönderilmedi. " + ex.Message, true, ex) { Method = method };
        }
    }
}

// Pure bounded ancestor policy; the production callbacks prove process and scope for every candidate.
internal static class WindowsAncestorPromotion
{
    internal static T Promote<T>(T leaf, Func<T, T?> parent, Func<T, string> type, Func<T, bool> action,
        Func<T, bool> inScope, Func<T, bool> root) where T : class
    {
        if (type(leaf) is "Edit" or "Document" || root(leaf) || action(leaf)) return leaf;
        T node = leaf;
        for (int depth = 0; depth < 8; depth++) {
            var next = parent(node);
            if (next == null || !inScope(next) || root(next) || type(next) is "Document" or "Window" or "Edit") break;
            if (action(next)) return next;
            node = next;
        }
        return leaf;
    }

    internal static T PromoteReadOnlyCell<T>(T leaf, Func<T, T?> parent, Func<T, string> type, Func<T, bool> action,
        Func<T, bool> inScope, Func<T, bool> root) where T : class
    {
        if (type(leaf) != "Edit" || root(leaf) || action(leaf)) return leaf;
        T node = leaf;
        for (int depth = 0; depth < 3; depth++)
        {
            var next = parent(node);
            if (next == null || !inScope(next) || root(next)) break;
            string nt = type(next);
            if (nt is "Document" or "Window" or "Edit") break;
            if (nt is "ListItem" or "TreeItem" or "DataItem" && action(next)) return next;
            node = next;
        }
        return leaf;
    }

    internal static bool IsFakeInvokeAction(string? frameworkId, string? controlType)
    {
        if (string.Equals(controlType, "Separator", StringComparison.Ordinal)) return true;
        if (string.Equals(frameworkId, "Qt", StringComparison.OrdinalIgnoreCase)
            && controlType is "Group" or "Pane" or "Text")
            return true;
        return false;
    }

    internal static bool IsInteractiveControlType(string type) => type is
        "Button" or "Hyperlink" or "MenuItem" or "TabItem" or "CheckBox" or "RadioButton"
        or "ListItem" or "TreeItem" or "ComboBox" or "Edit" or "SplitButton" or "Slider";

    internal static T PromoteIdentifiable<T>(T leaf, Func<T, T?> parent, Func<T, string> type,
        Func<T, bool> hasIdentity, Func<T, bool> hasAction, Func<T, bool> inScope, Func<T, bool> root) where T : class
    {
        if (root(leaf) || type(leaf) is "Document" or "Window" || hasIdentity(leaf)) return leaf;
        T node = leaf;
        T? fallback = null;
        for (int depth = 0; depth < 4; depth++) {
            var next = parent(node);
            if (next == null || !inScope(next) || root(next) || type(next) is "Document" or "Window") break;
            string nextType = type(next);
            if ((IsInteractiveControlType(nextType) || nextType is "Group" or "Custom") && hasIdentity(next)) {
                if (IsInteractiveControlType(nextType) && hasAction(next)) return next;
                fallback ??= next;
            }
            node = next;
        }
        return fallback ?? leaf;
    }
}
