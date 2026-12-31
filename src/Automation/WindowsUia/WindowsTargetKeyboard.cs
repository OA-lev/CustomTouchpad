using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
namespace CustomTouchpad;

public sealed partial class WindowsUiaDriver
{
    private sealed class KeyboardSession(WindowsUiaDriver driver, WindowsWindowTarget target, WindowsMacroStep step) : ITargetKeyboardSession
    {
        private readonly Win32ClipboardBackend _clipboard = new();
        private AutomationElement? _field;
        private string? _focusId;
        public KeyboardChecks Check(bool focus, CancellationToken token) {
            driver.EnsureThread(); ValidateTarget(target, token);
            static bool AnyModifierDown() => new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(k => (Win32SharedNative.GetAsyncKeyState(k) & 0x8000) != 0);
            bool foreground = Win32SharedNative.GetForegroundWindow() == (IntPtr)target.Handle;
            bool modifiers = AnyModifierDown();
            for (int wait = 0; modifiers && foreground && wait < 10; wait++)
            {
                if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
                modifiers = AnyModifierDown();
            }
            bool modal = !KeyboardNative.IsWindowEnabled((IntPtr)target.Handle);
            if (!foreground || modifiers || modal) return new(Foreground: foreground, Modifiers: modifiers, Modal: modal);
            var found = driver.ResolveForAction(target, step, token);
            bool window = step.Element.ControlType == "Window";
            AutomationElement? field;
            if (window) { try { field = driver._automation.FocusedElement(); } catch (OperationCanceledException) { throw; } catch { field = null; } }
            else field = found.Element;
            bool isPassword = false, hasFocus = window, sameProcess = false;
            string identity = "";
            if (field != null) {
                isPassword = IsPassword(field);
                if (isPassword) return new(Password: true);
                hasFocus = Read(() => field.Properties.HasKeyboardFocus.Value, window);
                if (!window && !hasFocus && focus) {
                    Native.AllowSetForegroundWindow(target.ProcessId);
                    field.Focus(); token.ThrowIfCancellationRequested();
                    ValidateTarget(target, token);
                    hasFocus = Read(() => field.Properties.HasKeyboardFocus.Value, false);
                    for (int w = 0; !hasFocus && w < 6; w++) {
                        if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
                        hasFocus = Read(() => field.Properties.HasKeyboardFocus.Value, false);
                    }
                }
                identity = Read(() => RuntimeIdentity(field), "");
                int pid = Read(() => field.Properties.ProcessId.Value, 0);
                sameProcess = pid == target.ProcessId || pid == target.HostedContent?.ProcessId;
            }
            bool fgAfter = Win32SharedNative.GetForegroundWindow() == (IntPtr)target.Handle;
            bool modAfter = AnyModifierDown();
            bool modalAfter = !KeyboardNative.IsWindowEnabled((IntPtr)target.Handle);
            var check = EvaluateKeyboardFocus(window, field != null, isPassword, hasFocus, identity, window ? _focusId : null, sameProcess, fgAfter, modAfter, modalAfter);
            if (check.Error != null) return check;
            if (identity.Length > 0) _focusId = identity;
            _field = field;
            return new();
        }
        public int Send(IReadOnlyList<KeyboardStroke> strokes) => KeyboardNative.Send(strokes);
        public bool TrySelection(out string selection) {
            selection = "";
            if (_field?.Patterns.Text.PatternOrDefault is not { } pattern) return false;
            var ranges = pattern.GetSelection();
            if (ranges == null) return false;
            selection = string.Concat(ranges.Select(r => r.GetText(100000))); return true;
        }
        public string? ReadText() {
            try {
                if (_field?.Patterns.Value.PatternOrDefault is { } value) return value.Value.Value;
                return _field?.Patterns.Text.PatternOrDefault?.DocumentRange.GetText(100000);
            } catch { return null; }
        }
        public string? ExpectedText(string text) {
            try {
                if (_field?.Patterns.Text.PatternOrDefault is { } pattern) {
                    var ranges = pattern.GetSelection();
                    if (ranges is not { Length: 1 }) return null;
                    var before = pattern.DocumentRange.Clone(); var after = pattern.DocumentRange.Clone();
                    before.MoveEndpointByRange(TextPatternRangeEndpoint.End, ranges[0], TextPatternRangeEndpoint.Start);
                    after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, ranges[0], TextPatternRangeEndpoint.End);
                    return (before.GetText(100000) + text + after.GetText(100000)).Replace("\r\n", "\n").Replace('\r', '\n');
                }
                return ReadText() == "" ? text : null;
            } catch { return null; }
        }
        public KeyboardClipboardSnapshot CaptureClipboard() {
            uint seq = _clipboard.SequenceNumber;
            bool read = _clipboard.TryRead(out var formats, out _);
            if (!read && KeyboardNative.CountClipboardFormats() == 0) { read = true; formats = new(); }
            if (!read || seq != _clipboard.SequenceNumber) throw new WindowsOperationException("Pano güvenle saklanamadı; kopyalama gönderilmedi.");
            return new(seq, formats);
        }
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken token) {
            for (int i = 0; i < 12; i++) {
                token.ThrowIfCancellationRequested(); uint seq = _clipboard.SequenceNumber;
                if (seq != before) {
                    var owner = KeyboardNative.GetClipboardOwner(); KeyboardNative.GetWindowThreadProcessId(owner, out uint pid);
                    if (pid != target.ProcessId && pid != target.HostedContent?.ProcessId) return null;
                    if (_clipboard.TryRead(out var formats, out _) && seq == _clipboard.SequenceNumber) return new(seq, formats);
                    return null;
                }
                if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
            }
            return null;
        }
        public bool RestoreClipboard(KeyboardClipboardSnapshot saved, uint expected) => _clipboard.TryWriteExpected(saved.Formats, expected, out _);
        private static void GetWindowThreadProcessIdForKeyboard(IntPtr h, out uint id) => KeyboardNative.GetWindowThreadProcessId(h, out id);
    }
    internal static bool IsExtendedVirtualKey(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or // PageUp, PageDown, End, Home
        0x25 or 0x26 or 0x27 or 0x28 or // Left, Up, Right, Down
        0x2C or 0x2D or 0x2E or         // PrintScreen, Insert, Delete
        0x5B or 0x5C or 0x5D or         // LWin, RWin, Apps
        0x6F or 0x90 or                 // Divide, NumLock
        0xA3 or 0xA5;                   // RControl, RMenu

    internal static uint BuildKeyboardInputFlags(KeyboardStroke stroke)
    {
        if (stroke.Unicode)
            return 0x0004u | (stroke.Up ? 0x0002u : 0u);
        uint flags = stroke.Up ? 0x0002u : 0u;
        if (IsExtendedVirtualKey(stroke.Key))
            flags |= 0x0001u;
        return flags;
    }

    internal static KeyboardChecks EvaluateKeyboardFocus(
        bool windowLevel, bool hasField, bool isPassword, bool hasKeyboardFocus,
        string identity, string? previousFocusId, bool sameProcess,
        bool foreground, bool modifiers, bool modal)
    {
        if (!foreground || modifiers || modal)
            return new(Foreground: foreground, Modifiers: modifiers, Modal: modal);
        if (!hasField)
            return windowLevel && previousFocusId == null ? new() : new(Focus: false);
        if (isPassword)
            return new(Password: true);
        if (!sameProcess)
            return new(Identity: false);
        if (!hasKeyboardFocus)
            return new(Focus: false);
        if (previousFocusId != null && identity != previousFocusId)
            return new(Focus: false);
        return new();
    }
    private static class KeyboardNative
    {
        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public Union Data; }
        [StructLayout(LayoutKind.Explicit)] private struct Union { [FieldOffset(0)] public Keyboard Keyboard; [FieldOffset(0)] public Mouse Mouse; }
        [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X,Y; public uint Data,Flags,Time; public UIntPtr Extra; }
        internal static int Send(IReadOnlyList<KeyboardStroke> strokes) {
            var inputs = strokes.Select(s => new Input { Type = 1, Data = new Union { Keyboard = new Keyboard { Key = s.Key, Scan = s.Scan, Flags = BuildKeyboardInputFlags(s) } } }).ToArray();
            return (int)SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        }
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
        [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] internal static extern int CountClipboardFormats();
        [DllImport("user32.dll")] internal static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    }
}
