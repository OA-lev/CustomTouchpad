using System.Runtime.InteropServices;
namespace CustomTouchpad;
internal sealed class AltGrKeyboardFilter
{
    internal bool Active { get; private set; }
    internal bool RightAltDown { get; private set; }
    private bool _companionDown, _swallowedAlt, _swallowedCompanion;
    internal void Arm(bool alreadyDown = false) { Active = true; RightAltDown = alreadyDown; _companionDown = _swallowedAlt = _swallowedCompanion = false; }
    internal void Stop() { Active = RightAltDown = _companionDown = _swallowedAlt = _swallowedCompanion = false; }
    internal bool Process(int message, uint key, uint scanCode, uint flags)
    {
        if (!Active || message is not (0x100 or 0x101 or 0x104 or 0x105)) return false;
        bool down = message is 0x100 or 0x104;
        // VK_RMENU is authoritative even for injected input without LLKHF_EXTENDED.
        // A generic VK_MENU needs right-side evidence: extended scan/flag or an
        // already tracked AltGr/marked companion. Never infer AltGr from injection alone.
        if (key == 0xA5 || key == 0x12 && ((flags & 1) != 0
            || scanCode is 0x138 or 0xE038 || RightAltDown || _companionDown)) {
            // A release whose press reached the system before Arm must pass, otherwise
            // Windows keeps Right Alt logically held (stuck modifier).
            bool consume = down || _swallowedAlt;
            RightAltDown = down; _swallowedAlt = down;
            return consume;
        }
        // Windows marks the AltGr companion Ctrl with scan code 0x021D; a real left Ctrl is 0x001D.
        // Chromium's modifier_keyboard_hook_win.cc uses the same distinction. Never swallow real Ctrl.
        if (key is 0xA2 or 0x11 && scanCode == 0x021D) {
            bool consume = down || _swallowedCompanion;
            _companionDown = down;
            _swallowedCompanion = down;
            return consume;
        }
        return false;
    }
}
internal delegate IntPtr AltGrKeyboardHookProc(int code, IntPtr message, IntPtr data);
internal interface IAltGrKeyboardHooks
{
    IntPtr Install(AltGrKeyboardHookProc callback);
    void Remove(IntPtr hook);
    IntPtr Next(IntPtr hook, int code, IntPtr message, IntPtr data);
}
// Installed only by the explicitly armed picker. Tests replace the native boundary, never install a real hook.
internal sealed class AltGrKeyboardCapture : IDisposable
{
    private readonly IAltGrKeyboardHooks _native;
    private readonly AltGrKeyboardHookProc _callback;
    private readonly Action _failed;
    private readonly AltGrKeyboardFilter _filter = new();
    private IntPtr _hook;
    internal bool RightAltDown => _filter.RightAltDown;
    internal bool Installed => _hook != IntPtr.Zero;
    internal AltGrKeyboardCapture(Action failed, IAltGrKeyboardHooks? native = null) {
        _failed = failed; _native = native ?? new Native(); _callback = Hook;
    }
    internal void Start(bool alreadyDown)
    {
        if (Installed) return;
        try {
            _hook = _native.Install(_callback);
            if (_hook == IntPtr.Zero) throw new InvalidOperationException("AltGr klavye kancası kurulamadı.");
            _filter.Arm(alreadyDown);
        } catch { Stop(); throw; }
    }
    internal void Stop()
    {
        _filter.Stop();
        if (_hook == IntPtr.Zero) return;
        var hook = _hook; _hook = IntPtr.Zero; _native.Remove(hook);
    }
    private IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || !Installed) return _native.Next(_hook, code, message, data);
        try {
            var key = Marshal.PtrToStructure<KeyData>(data);
            if (_filter.Process(unchecked((int)message.ToInt64()), key.Key, key.ScanCode, key.Flags)) return (IntPtr)1;
        } catch (Exception ex) {
            MacroTrace.Warn("pick", "keyboard-hook.fail", "AltGr kancası durduruldu.", error: ex);
            Stop(); _failed();
        }
        return _native.Next(_hook, code, message, data);
    }
    public void Dispose() => Stop();
    [StructLayout(LayoutKind.Sequential)] private struct KeyData { public uint Key, ScanCode, Flags, Time; public UIntPtr Extra; }
    private sealed class Native : IAltGrKeyboardHooks
    {
        public IntPtr Install(AltGrKeyboardHookProc callback) => SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        public void Remove(IntPtr hook) => UnhookWindowsHookEx(hook);
        public IntPtr Next(IntPtr hook, int code, IntPtr message, IntPtr data) => CallNextHookEx(hook, code, message, data);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, AltGrKeyboardHookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
