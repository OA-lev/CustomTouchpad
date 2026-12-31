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
    private static bool HasDirectAction(AutomationElement element)
    {
        string ct = SelectorType(element);
        string fw = Read(() => element.Properties.FrameworkId.ValueOrDefault ?? "", "");
        if (ct == "Separator") return false;
        bool realInvoke = element.Patterns.Invoke.IsSupported && !WindowsAncestorPromotion.IsFakeInvokeAction(fw, ct);
        return realInvoke || element.Patterns.Toggle.IsSupported
            || element.Patterns.SelectionItem.IsSupported
            || element.Patterns.ExpandCollapse.PatternOrDefault is { } expansion && (expansion.ExpandCollapseState.Value != ExpandCollapseState.LeafNode || TypeOf(element) == ControlType.Button)
            || element.Patterns.Value.PatternOrDefault is { } value && !value.IsReadOnly.Value
            || element.Patterns.RangeValue.PatternOrDefault is { } range && !range.IsReadOnly.Value || LegacyAction(element);
    }
    private static bool LegacyAction(AutomationElement element) => TypeOf(element) is not (ControlType.Window or ControlType.Edit or ControlType.Document)
        && element.Patterns.LegacyIAccessible.PatternOrDefault is { } legacy && !string.IsNullOrWhiteSpace(legacy.DefaultAction.Value);
    private static bool IsPassword(AutomationElement element)
    {
        IntPtr hwnd = Read(() => element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
        if (hwnd != IntPtr.Zero && AllowedNativeClass(Native.ClassName(hwnd)) && (Native.Style(hwnd).ToInt64() & 0x0020) != 0) return true;
        return Read(() => element.Properties.IsPassword.Value, TypeOf(element) is ControlType.Edit or ControlType.Document or ControlType.Unknown);
    }
    internal static bool EvaluateEnabled(Func<bool> readEnabled)
    {
        try { return readEnabled(); }
        catch (FlaUI.Core.Exceptions.PropertyNotSupportedException) { return true; }
    }
    internal static bool ElementEnabled(AutomationElement element) => EvaluateEnabled(() => element.IsEnabled);
    internal static WindowsObservation.Visibility EvaluateVisibilityWhenOffscreenUnsupported(
        IntPtr hwnd,
        Rectangle bounds,
        bool windowIsValidAndVisible,
        bool resolvesToTargetWindow,
        bool targetWindowIsIconic)
    {
        if (hwnd != IntPtr.Zero)
        {
            if (!windowIsValidAndVisible) return WindowsObservation.Visibility.Hidden;
            return bounds.Width > 0 && bounds.Height > 0 && resolvesToTargetWindow
                ? WindowsObservation.Visibility.Visible : WindowsObservation.Visibility.Unknown;
        }
        return !targetWindowIsIconic && bounds.Width > 0 && bounds.Height > 0
            ? WindowsObservation.Visibility.Visible : WindowsObservation.Visibility.Unknown;
    }
    private static bool Visible(AutomationElement element, WindowsWindowTarget target) => VisibilityOf(element, target) == WindowsObservation.Visibility.Visible;
    // A failed read is Unknown, not Hidden: "gone" must be proven, never inferred from an error.
    private static WindowsObservation.Visibility VisibilityOf(AutomationElement element, WindowsWindowTarget target)
    {
        try { bool offscreen = element.IsOffscreen; var b = element.BoundingRectangle; return !offscreen && b.Width > 0 && b.Height > 0 ? WindowsObservation.Visibility.Visible : WindowsObservation.Visibility.Hidden; }
        catch (FlaUI.Core.Exceptions.PropertyNotSupportedException) {
            IntPtr hwnd = Read(() => element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
            var bounds = Read(() => element.BoundingRectangle, Rectangle.Empty);
            bool winOk = hwnd != IntPtr.Zero && Native.IsWindow(hwnd) && Native.IsWindowVisible(hwnd);
            bool resolves = hwnd != IntPtr.Zero && WindowsWindowResolver.Resolve(hwnd) == (IntPtr)target.Handle;
            bool targetIconic = Native.IsIconic((IntPtr)target.Handle);
            return EvaluateVisibilityWhenOffscreenUnsupported(hwnd, bounds, winOk, resolves, targetIconic);
        }
        catch (OperationCanceledException) { throw; }
        catch { return WindowsObservation.Visibility.Unknown; }
    }
    private static bool LegacyReadableValue(AutomationElement element) => !IsPassword(element)
        && Read(() => element.Patterns.LegacyIAccessible.PatternOrDefault is { } legacy && !string.IsNullOrEmpty(legacy.Value.Value), false);
    private static bool CanRead(AutomationElement element, IntPtr native) => native != IntPtr.Zero || LegacyWritable(element) || LegacyReadableValue(element)
        || Read(() => element.Patterns.Value.IsSupported || element.Patterns.Text.IsSupported || TypeOf(element) is ControlType.Text or ControlType.Button or ControlType.MenuItem, false);
    private static bool Writable(AutomationElement element, IntPtr native)
    {
        if (IsPassword(element)) return false;
        // The MSAA proxy may advertise writable Value on title bars or containers even
        // though SetValue is not a text-entry operation there. Require a data-bearing control.
        if (TypeOf(element).ToString() is not ("Edit" or "Document" or "ComboBox" or "Spinner" or "Custom" or "DataItem" or "ListItem")) return false;
        if (native != IntPtr.Zero && (Native.Style(native).ToInt64() & 0x0800) == 0) return true;
        return WindowsUiaProperties.TextWritable(SelectorType(element), IsPassword(element),
            () => Read(() => element.Patterns.Value.PatternOrDefault is { } pattern && !pattern.IsReadOnly.Value, false), () => LegacyWritable(element));
    }
    private static bool LegacyWritable(AutomationElement element) => Read(() =>
        SelectorType(element) is "Edit" or "Document" or "ComboBox" or "Spinner" or "Custom" or "DataItem" or "ListItem"
        && element.Patterns.LegacyIAccessible.PatternOrDefault is { } legacy && ((uint)legacy.State.Value & 0x40) == 0, false);
    private static string ReadText(Resolved found, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsPassword(found.Element)) throw MacroTrace.Failure(new WindowsOperationException("Parola alanı okunmadı."), "driver", "read-text");
        string value;
        if (found.NativeEditor != IntPtr.Zero) value = Native.ReadEditor(found.NativeEditor);
        else if (found.Element.Patterns.Value.PatternOrDefault is { } pattern) value = pattern.Value.Value;
        else if (LegacyWritable(found.Element)) value = found.Element.Patterns.LegacyIAccessible.Pattern.Value.Value;
        else if (found.Element.Patterns.Text.PatternOrDefault is { } text) value = text.DocumentRange.GetText(MaximumTextLength + 1);
        else if (found.Element.Patterns.LegacyIAccessible.PatternOrDefault is { } legacy && !string.IsNullOrEmpty(legacy.Value.Value)) value = legacy.Value.Value;
        else if (TypeOf(found.Element) is ControlType.Text or ControlType.Button or ControlType.MenuItem) value = WindowsUiaProperties.Optional("Name", () => found.Element.Properties.Name.ValueOrDefault ?? "", "");
        else throw MacroTrace.Failure(new WindowsOperationException("Seçilen öğe metin okuma yeteneği sunmuyor."), "driver", "read-text");
        token.ThrowIfCancellationRequested();
        if (value.Length > MaximumTextLength) throw MacroTrace.Failure(new WindowsOperationException("Öğe metni okuma sınırını aşıyor."), "driver", "read-text");
        return Normalize(value);
    }
    private static IntPtr NativeEditor(AutomationElement element, WindowsWindowTarget target, IntPtr scope, bool requireWritable)
    {
        if (TypeOf(element) is not (ControlType.Edit or ControlType.Document) || IsPassword(element)) return IntPtr.Zero;
        IntPtr handle = Read(() => element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == scope || !Native.IsWindow(handle) || !AllowedNativeClass(Native.ClassName(handle))
            || Win32SharedNative.GetAncestor(handle, 2) != scope || !Native.IsChild(scope, handle) || WindowsWindowResolver.Resolve(scope) != (IntPtr)target.Handle) return IntPtr.Zero;
        Native.GetWindowThreadProcessId(handle, out uint pid);
        if (pid != target.ProcessId || !Native.IsWindowVisible(handle) || requireWritable && (!Native.IsWindowEnabled(handle) || (Native.Style(handle).ToInt64() & 0x0800) != 0)) return IntPtr.Zero;
        return handle;
    }
    // Only real push buttons (not check/radio/group/split) that are visible, enabled children of the
    // resolved scope in the target process. WinForms buttons are owner-drawn push buttons and handle BM_CLICK as PerformClick.
    private static IntPtr NativeButton(AutomationElement element, WindowsWindowTarget target, IntPtr scope)
    {
        if (Read(() => TypeOf(element), ControlType.Unknown) != ControlType.Button) return IntPtr.Zero;
        IntPtr handle = Read(() => element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == scope || !Native.IsWindow(handle)) return IntPtr.Zero;
        string className = Native.ClassName(handle);
        if (!className.Equals("Button", StringComparison.OrdinalIgnoreCase) && !className.StartsWith("WindowsForms10.BUTTON.", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        long type = Native.Style(handle).ToInt64() & 0x000F; // BS_TYPEMASK
        if (type is not (0x0 or 0x1 or 0xB)) return IntPtr.Zero; // BS_PUSHBUTTON, BS_DEFPUSHBUTTON, BS_OWNERDRAW
        if (Win32SharedNative.GetAncestor(handle, 2) != scope || !Native.IsChild(scope, handle) || WindowsWindowResolver.Resolve(scope) != (IntPtr)target.Handle) return IntPtr.Zero;
        Native.GetWindowThreadProcessId(handle, out uint pid);
        if (pid != target.ProcessId || !Native.IsWindowEnabled(handle) || !Native.IsWindowVisible(handle)) return IntPtr.Zero;
        return handle;
    }
    private static bool AllowedNativeClass(string name) => name.Equals("Edit", StringComparison.OrdinalIgnoreCase)
        || name.Equals("RichEditD2DPT", StringComparison.OrdinalIgnoreCase) || name.Equals("RICHEDIT50W", StringComparison.OrdinalIgnoreCase)
        || name.Equals("RichEdit20W", StringComparison.OrdinalIgnoreCase) || name.Equals("RichEdit20A", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("WindowsForms10.RichEdit", StringComparison.OrdinalIgnoreCase);

    private static class Native
    {
        private const uint TimeoutFlags = 0x0001 | 0x0002 | 0x0020;
        public static bool IsWindowResponsive(IntPtr handle)
            => handle != IntPtr.Zero && SendMessageTimeoutScalar(handle, 0x0000, IntPtr.Zero, IntPtr.Zero, 0x0002, 40, out _) != IntPtr.Zero;
        public static string ReadEditor(IntPtr handle)
        {
            long length = SendScalar(handle, 0x000E, IntPtr.Zero, IntPtr.Zero, false).ToInt64();
            if (length < 0 || length > MaximumTextLength) throw MacroTrace.Failure(new WindowsOperationException("Metin uzunluğu okuma sınırını aşıyor."), "driver", "Deadline");
            var buffer = new StringBuilder(checked((int)length + 2));
            if (SendMessageTimeoutBuffer(handle, 0x000D, new IntPtr(buffer.Capacity), buffer, TimeoutFlags, 650, out UIntPtr copied) == IntPtr.Zero)
                throw MacroTrace.Failure(new WindowsOperationException("Standart yazı alanı okuma isteğine yanıt vermedi."), "driver", "Deadline");
            string text = buffer.ToString();
            if (text.Length != length || copied.ToUInt64() != (ulong)text.Length) throw MacroTrace.Failure(new WindowsOperationException("Metin okunurken değişti."), "driver", "Deadline");
            return text;
        }
        public static IntPtr SendScalar(IntPtr handle, uint message, IntPtr wp, IntPtr lp, bool mutation)
        {
            if (SendMessageTimeoutScalar(handle, message, wp, lp, TimeoutFlags, 650, out UIntPtr result) == IntPtr.Zero)
                throw MacroTrace.Failure(new WindowsOperationException("Standart Windows denetimi yanıt vermedi; otomatik tekrar yok.", mutation), "driver", "Deadline");
            return unchecked((IntPtr)(long)result.ToUInt64());
        }
        public static void SendString(IntPtr handle, uint message, IntPtr wp, string text)
        {
            if (SendMessageTimeoutString(handle, message, wp, text, TimeoutFlags, 650, out _) == IntPtr.Zero)
                throw MacroTrace.Failure(new WindowsOperationException("Metin isteği gönderilmiş olabilir; tekrar gönderilmedi.", true), "driver", "Deadline");
        }
        public static string ClassName(IntPtr window) { var value = new StringBuilder(256); GetClassName(window, value, value.Capacity); return value.ToString(); }
        public static string WindowText(IntPtr window) { var value = new StringBuilder(512); GetWindowText(window, value, value.Capacity); return value.ToString(); }
        public static IntPtr Style(IntPtr window) => IntPtr.Size == 8 ? GetWindowLongPtr(window, -16) : (IntPtr)GetWindowLong(window, -16);
        [StructLayout(LayoutKind.Sequential)] public struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct NativeRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(NativePoint point);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsChild(IntPtr parent, IntPtr child);
        public delegate bool WindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr parameter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool BringWindowToTop(IntPtr window);
        public static IntPtr ExStyle(IntPtr window) => IntPtr.Size == 8 ? GetWindowLongPtr(window, -20) : (IntPtr)GetWindowLong(window, -20);
        public static void SetExStyle(IntPtr window, IntPtr value) { if (IntPtr.Size == 8) SetWindowLongPtr(window, -20, value); else SetWindowLong(window, -20, value.ToInt32()); }
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder buffer, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder buffer, int count);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendMessageTimeoutScalar(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendMessageTimeoutBuffer(IntPtr hwnd, uint message, IntPtr wp, StringBuilder lp, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendMessageTimeoutString(IntPtr hwnd, uint message, IntPtr wp, string lp, uint flags, uint timeout, out UIntPtr result);
    }
}
