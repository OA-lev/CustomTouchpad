using System.Runtime.InteropServices;

namespace CustomTouchpad;

// Keeps the touchpad's physical button presses away from Windows so they only trigger macros (setting tik_engelleme).
// Rule (measured on hardware): a press belongs to the touchpad when a finger is on the pad at that
// moment — the contact frame precedes the press by at least one report, and external-mouse clicks never had a contact.
// The low-level hook has no device identity, so this is a heuristic with one accepted limit: an external-mouse click made
// without moving the mouse while a finger rests on the pad is blocked as well.
// The hook runs on its own thread: a busy UI thread never delays system input or trips LowLevelHooksTimeout. The hook itself
// only reads volatile state, records the decision and returns; tracing and macros happen on the UI thread.
public sealed class TouchpadClickGuard : IDisposable
{
    public const long FreshContactMs = 300;       // reports arrive every 8–16 ms while touching; largest measured gap 141 ms
    public const long MoveGraceMs = 80;
    public const long ExternalMouseGraceMs = 400;
    public const ulong RadialInjectedExtraInfo = 0x43545044UL; // "CTPD"
    private const int LeftBit = 1, RightBit = 2;
    private const int RadialLeftBit = 1, RadialRightBit = 2, RadialXb1Bit = 4, RadialXb2Bit = 8;
    private long _lastContactAt = long.MinValue;  // TickCount64 of the last frame with a touching contact on the selected pad
    private long _lastPhysicalButtonAt = long.MinValue;
    private long _lastPhysicalBlockedAt = long.MinValue;
    private long _lastMultiContactAt = long.MinValue;
    private long _lastExternalMouseAt = long.MinValue;
    private long _lastPoint;                      // packed contact point (pad units), read atomically by the hook thread
    private int _swallowed;                       // buttons whose DOWN was kept from Windows; their UP follows the same decision
    private int _radialSwallowedButtons;          // radial-locked/triggered buttons whose DOWN was swallowed
    private volatile bool _armed;
    private volatile bool _blockTapClick;
    private volatile bool _blockPhysicalClick;
    private volatile bool _suppressMove;
    private volatile bool _activeSingleTouch;
    private volatile bool _physicalButtonHeld;
    private volatile bool _hybridMode;
    private volatile bool _passiveOnboarding;
    private volatile bool _radialCursorLocked;
    private volatile int _radialTriggerXButton;
    private volatile bool _radialBypassActive;
    private int _hybridState;
    private long _edgeDrainUntilAt;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private HookProc? _proc;                      // rooted: the hook must not outlive its delegate
    private readonly ManualResetEventSlim _ready = new();

    /// <summary>Raised on the hook thread for every blocked press (left, pad point). Handlers must only post work.</summary>
    public event Action<bool, PointF2D>? Blocked;
    /// <summary>Raised on the hook thread for configured radial XBUTTON down/up. Handlers must only post work.</summary>
    public event Action<int, bool>? RadialXButtonEvent;
    /// <summary>Raised on the hook thread when user clicks left/right while radial cursor is locked.</summary>
    public event Action<bool>? RadialClickWhileLocked;

    public bool RadialCursorLocked { get => _radialCursorLocked; set => _radialCursorLocked = value; }
    public int RadialTriggerXButton { get => _radialTriggerXButton; set => _radialTriggerXButton = value; }
    public bool RadialBypassActive { get => _radialBypassActive; set => _radialBypassActive = value; }

    internal long LastContactAt => Volatile.Read(ref _lastContactAt);
    internal long LastPhysicalButtonAt => Volatile.Read(ref _lastPhysicalButtonAt);
    internal bool IsPhysicalButtonHeld => _physicalButtonHeld || Volatile.Read(ref _swallowed) != 0;
    internal bool WasPhysicalBlockedRecently(long nowMs, long windowMs = 150)
    {
        long last = Volatile.Read(ref _lastPhysicalBlockedAt);
        return last != long.MinValue && nowMs >= last && nowMs - last <= windowMs;
    }
    public bool Installed => _hook != IntPtr.Zero;
    public bool Active => _armed && Installed;

    /// <summary>New presses are judged only while armed; a press already kept from Windows keeps its UP paired regardless.</summary>
    public bool Armed
    {
        get => _armed;
        set { _armed = value; _blockTapClick = value; _blockPhysicalClick = value; }
    }
    public bool BlockTapClick { get => _blockTapClick; set => _blockTapClick = value; }
    public bool BlockPhysicalClick { get => _blockPhysicalClick; set => _blockPhysicalClick = value; }
    public bool SuppressTouchpadMove { get => _suppressMove; set => _suppressMove = value; }
    public bool HybridMode { get => _hybridMode; set => _hybridMode = value; }
    public bool PassiveOnboarding { get => _passiveOnboarding; set => _passiveOnboarding = value; }
    public void SetHybridState(int state, long drainUntilMs)
    {
        Volatile.Write(ref _hybridState, state);
        Volatile.Write(ref _edgeDrainUntilAt, drainUntilMs);
    }
    public void NoteExternalMouse(long nowMs) => Volatile.Write(ref _lastExternalMouseAt, nowMs);

    public void ResetButtonState()
    {
        Interlocked.Exchange(ref _swallowed, 0);
        Interlocked.Exchange(ref _radialSwallowedButtons, 0);
        _physicalButtonHeld = false;
        _activeSingleTouch = false;
        Volatile.Write(ref _lastPhysicalButtonAt, long.MinValue);
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "TouchpadClickGuard" };
        _thread.Start();
        _ready.Wait(2000);
    }

    /// <summary>Called on the UI thread for every frame of the selected touchpad.</summary>
    public void Observe(TouchpadReport frame, long nowMs)
    {
        int touchingCount = 0;
        foreach (var contact in frame.Contacts)
            if (contact != null && contact.IsTouching) touchingCount++;
        _activeSingleTouch = touchingCount == 1;
        if (touchingCount >= 2) Volatile.Write(ref _lastMultiContactAt, nowMs);

        TouchpadContact? touching = null;
        foreach (var contact in frame.Contacts)
            if (contact != null && contact.IsTouching) { touching = contact; break; }
        if (touching != null) Interlocked.Exchange(ref _lastPoint, Pack(touching.Point));
        if (frame.HasButtonData)
        {
            _physicalButtonHeld = frame.LeftButton || frame.RightButton;
            if (_physicalButtonHeld) Volatile.Write(ref _lastPhysicalButtonAt, nowMs);
        }
        // Measured on the device: a press on the bottom edge reports the button bit with no contact (n=0), and Windows may
        // emit the click ~60 ms after the finger lifted. So the button bit counts as activity and a lift is not a reset:
        // freshness simply runs out FreshContactMs after the last touching/pressed frame.
        if (touching != null || frame.HasButtonData && (frame.LeftButton || frame.RightButton)) Volatile.Write(ref _lastContactAt, nowMs);
    }

    public static bool IsFreshPhysicalButton(long lastPhysicalButtonAt, long nowMs)
        => lastPhysicalButtonAt != long.MinValue && nowMs >= lastPhysicalButtonAt && nowMs - lastPhysicalButtonAt <= FreshContactMs;

    public static bool ShouldBlockMove(bool suppressMove, bool injected, IntPtr extraInfo, bool activeSingleTouch, long lastContactAt, long lastMultiContactAt, long lastExternalMouseAt, long nowMs)
    {
        if (!suppressMove || injected || IsTouchOrPen(extraInfo)) return false;
        if (lastExternalMouseAt != long.MinValue && nowMs >= lastExternalMouseAt && nowMs - lastExternalMouseAt <= ExternalMouseGraceMs) return false;
        if (lastMultiContactAt != long.MinValue && nowMs >= lastMultiContactAt && nowMs - lastMultiContactAt <= FreshContactMs) return false;
        if (activeSingleTouch) return true;
        return lastContactAt != long.MinValue && nowMs >= lastContactAt && nowMs - lastContactAt <= MoveGraceMs;
    }

    public static bool ShouldBlockMove(bool suppressMove, bool injected, IntPtr extraInfo, bool activeSingleTouch,
        bool physicalButtonHeld, long lastContactAt, long lastMultiContactAt, long lastExternalMouseAt, long nowMs)
    {
        if (!suppressMove || injected || IsTouchOrPen(extraInfo)) return false;
        if (physicalButtonHeld) return true;
        return ShouldBlockMove(suppressMove, injected, extraInfo, activeSingleTouch, lastContactAt, lastMultiContactAt, lastExternalMouseAt, nowMs);
    }

    /// <summary>Pure decision used by the hook and by tests for Hybrid Frame mode.</summary>
    public static bool ShouldBlockHybridMove(bool hybridMode, bool passive, int hybridState, bool injected, IntPtr extraInfo, long nowMs)
    {
        if (!hybridMode || passive || injected || IsTouchOrPen(extraInfo)) return false;
        return hybridState is (int)HybridSessionState.EdgePending or (int)HybridSessionState.EdgeLocked;
    }

    /// <summary>Pure decision used by the hook and by tests for Hybrid Frame mode physical/tap press blocking.</summary>
    public static bool ShouldBlockHybridPress(bool hybridMode, bool passive, int hybridState, bool injected, IntPtr extraInfo, long edgeDrainUntilAt, long nowMs)
    {
        if (!hybridMode || passive || injected || IsTouchOrPen(extraInfo)) return false;
        if (hybridState is (int)HybridSessionState.EdgePending or (int)HybridSessionState.EdgeLocked) return true;
        if (hybridState == (int)HybridSessionState.Idle && edgeDrainUntilAt > 0 && nowMs <= edgeDrainUntilAt) return true;
        return false;
    }

    /// <summary>Pure decision used by the hook and by tests.</summary>
    // No external-mouse exemption on purpose: tried on the device, a hand resting on the mouse kept the guard off (user decision).
    public static bool ShouldBlockPress(bool armed, bool injected, IntPtr extraInfo, long lastContactAt, long nowMs)
        => armed && !injected && !IsTouchOrPen(extraInfo) && lastContactAt != long.MinValue
           && nowMs >= lastContactAt && nowMs - lastContactAt <= FreshContactMs;

    // Multi-finger clicks (e.g. 2-finger right-click) pass through to Windows.
    public static bool ShouldBlockPress(bool armed, bool injected, IntPtr extraInfo, long lastContactAt, long lastMultiContactAt, long nowMs) => ShouldBlockPress(armed, injected, extraInfo, lastContactAt, nowMs) && !(lastMultiContactAt != long.MinValue && nowMs >= lastMultiContactAt && nowMs - lastMultiContactAt <= FreshContactMs);

    public static bool ShouldBlockTamYuzeyPress(
        bool blockTapClick, bool blockPhysicalClick, bool isPhysicalButton,
        bool injected, IntPtr extraInfo, long lastContactAt, long lastMultiContactAt, long nowMs)
    {
        bool want = isPhysicalButton ? blockPhysicalClick : blockTapClick;
        return ShouldBlockPress(want, injected, extraInfo, lastContactAt, lastMultiContactAt, nowMs);
    }

    // Mouse messages synthesized from touch/pen carry MI_WP_SIGNATURE in dwExtraInfo; those are not touchpad buttons.
    private static bool IsTouchOrPen(IntPtr extraInfo) => ((ulong)extraInfo.ToInt64() & 0xFFFFFF00UL) == 0xFF515700UL;

    private void Run()
    {
        _threadId = Win32SharedNative.GetCurrentThreadId();
        _proc = Hook;
        _hook = SetWindowsHookEx(14, _proc, GetModuleHandle(null), 0);
        _ready.Set();
        if (_hook == IntPtr.Zero) return;
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessage(ref message); }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            int m = message.ToInt32();
            bool pickerArmed = AltGrWindowPicker.IsAnyArmed;
            bool passive = _passiveOnboarding;

            // Radial menu interception (zero allocation, volatile reads only; never swallows injected CTPD events)
            if (m is 0x020B or 0x020C) // WM_XBUTTONDOWN / WM_XBUTTONUP
            {
                var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                bool injected = (info.Flags & 0x3) != 0 || (ulong)info.ExtraInfo.ToInt64() == RadialInjectedExtraInfo;
                if (!injected)
                {
                    int xb = (int)((info.MouseData >> 16) & 0xFFFF);
                    int bit = xb == 1 ? RadialXb1Bit : xb == 2 ? RadialXb2Bit : 0;
                    if (m == 0x020B && bit != 0 && !pickerArmed && !_radialBypassActive && xb == _radialTriggerXButton)
                    {
                        Interlocked.Or(ref _radialSwallowedButtons, bit);
                        try { RadialXButtonEvent?.Invoke(xb, true); } catch { }
                        return (IntPtr)1;
                    }
                    if (m == 0x020C && bit != 0 && (Interlocked.And(ref _radialSwallowedButtons, ~bit) & bit) != 0)
                    {
                        try { RadialXButtonEvent?.Invoke(xb, false); } catch { }
                        return (IntPtr)1;
                    }
                }
            }
            else if (_radialCursorLocked && m == 0x0200) // WM_MOUSEMOVE while radial cursor locked
            {
                var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                bool injected = (info.Flags & 0x3) != 0 || (ulong)info.ExtraInfo.ToInt64() == RadialInjectedExtraInfo;
                if (!injected)
                    return (IntPtr)1;
            }
            else if (m is 0x0201 or 0x0204 && _radialCursorLocked)
            {
                var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                bool injected = (info.Flags & 0x3) != 0 || (ulong)info.ExtraInfo.ToInt64() == RadialInjectedExtraInfo;
                if (!injected)
                {
                    int bit = m == 0x0201 ? RadialLeftBit : RadialRightBit;
                    Interlocked.Or(ref _radialSwallowedButtons, bit);
                    try { RadialClickWhileLocked?.Invoke(m == 0x0201); } catch { }
                    return (IntPtr)1;
                }
            }
            else if (m is 0x0202 or 0x0205)
            {
                int rBit = m == 0x0202 ? RadialLeftBit : RadialRightBit;
                if ((Interlocked.And(ref _radialSwallowedButtons, ~rBit) & rBit) != 0)
                    return (IntPtr)1;
            }

            if (m is 0x0201 or 0x0204)
            {
                if (!pickerArmed && !passive)
                {
                    var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                    bool injected = (info.Flags & 0x3) != 0;   // LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED
                    long now = Environment.TickCount64;
                    bool isPhysical = IsFreshPhysicalButton(Volatile.Read(ref _lastPhysicalButtonAt), now);
                    bool block = _hybridMode
                        ? _armed && ShouldBlockHybridPress(true, false, Volatile.Read(ref _hybridState), injected, info.ExtraInfo, Volatile.Read(ref _edgeDrainUntilAt), now)
                        : ShouldBlockTamYuzeyPress(_blockTapClick, _blockPhysicalClick, isPhysical, injected, info.ExtraInfo, Volatile.Read(ref _lastContactAt), Volatile.Read(ref _lastMultiContactAt), now);
                    if (block)
                    {
                        bool left = m == 0x0201;
                        Interlocked.Or(ref _swallowed, left ? LeftBit : RightBit);
                        if (isPhysical)
                        {
                            Volatile.Write(ref _lastPhysicalBlockedAt, now);
                            try { Blocked?.Invoke(left, Unpack(Interlocked.Read(ref _lastPoint))); } catch { }
                        }
                        return (IntPtr)1;
                    }
                }
            }
            else if (m == 0x0200 && !pickerArmed && !passive)
            {
                if (_hybridMode && _suppressMove)
                {
                    int hs = Volatile.Read(ref _hybridState);
                    if (hs is (int)HybridSessionState.EdgePending or (int)HybridSessionState.EdgeLocked)
                    {
                        var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                        bool injected = (info.Flags & 0x3) != 0;
                        if (ShouldBlockHybridMove(true, false, hs, injected, info.ExtraInfo, Environment.TickCount64))
                            return (IntPtr)1;
                    }
                }
                else if (_suppressMove)
                {
                    var info = Marshal.PtrToStructure<LowLevelMouse>(data);
                    bool injected = (info.Flags & 0x3) != 0;   // LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED
                    long now = Environment.TickCount64;
                    if (Volatile.Read(ref _swallowed) != 0 && !_physicalButtonHeld)
                    {
                        long lastBtn = Volatile.Read(ref _lastPhysicalButtonAt);
                        long lastTouch = Volatile.Read(ref _lastContactAt);
                        bool btnStale = lastBtn == long.MinValue || now < lastBtn || now - lastBtn > 1500;
                        bool touchStale = lastTouch == long.MinValue || now < lastTouch || now - lastTouch > 1500;
                        if (btnStale && touchStale)
                            Interlocked.Exchange(ref _swallowed, 0);
                    }
                    if (ShouldBlockMove(_suppressMove, injected, info.ExtraInfo, _activeSingleTouch,
                        _blockPhysicalClick && IsPhysicalButtonHeld,
                        Volatile.Read(ref _lastContactAt), Volatile.Read(ref _lastMultiContactAt),
                        Volatile.Read(ref _lastExternalMouseAt), now))
                        return (IntPtr)1;
                }
            }
            else if (m is 0x0202 or 0x0205)
            {
                int bit = m == 0x0202 ? LeftBit : RightBit;
                if ((Interlocked.And(ref _swallowed, ~bit) & bit) != 0) return (IntPtr)1;
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private static long Pack(PointF2D p) => ((long)BitConverter.SingleToInt32Bits(p.X) << 32) | (uint)BitConverter.SingleToInt32Bits(p.Y);
    private static PointF2D Unpack(long v) => new(BitConverter.Int32BitsToSingle((int)(v >> 32)), BitConverter.Int32BitsToSingle((int)v));

    public void Dispose()
    {
        _armed = false;
        _physicalButtonHeld = false;
        if (_thread == null) return;
        if (_threadId != 0) Win32SharedNative.PostThreadMessage(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);   // WM_QUIT
        _thread.Join(2000);
        _thread = null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LowLevelMouse { public int X, Y; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
