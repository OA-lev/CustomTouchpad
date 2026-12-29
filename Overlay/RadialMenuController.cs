#nullable enable
using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// Halka menü oturum denetleyicisi: varsayılan tetikleyici kapalıdır ("Kapali").
/// Fare yan tuşları (TouchpadClickGuard kancası), klavye tuşu (hafif WH_KEYBOARD_LL) veya
/// menu.show komutu üzerinden açılır; 5 güvenlik sigortasıyla imleç kilidinin takılı kalmasını önler.
/// </summary>
internal sealed class RadialMenuController : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkEscape = 0x1B;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkMenu = 0x12;
    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const uint InputMouse = 0;
    private const uint MouseEventfXDown = 0x0080;
    private const uint MouseEventfXUp = 0x0100;
    private const uint DesktopReadObjects = 0x0001;
    private const uint ProcessQueryLimitedInfo = 0x1000;
    private const long TypingGuardMs = 300;
    private const int WatchdogIntervalMs = 150;

    private readonly TouchpadClickGuard _clickGuard;
    private readonly RadialSelectionStateMachine _sm = new();
    private readonly object _sync = new();

    private RadialRingOverlay? _overlay;
    private System.Windows.Forms.Timer? _watchdogTimer;
    private string _triggerSetting = RadialMenuTriggerPolicy.Off;
    private bool _preserveBackForward;
    private string?[]? _pinnedSlots;
    private string _activeHeader = "Radial Menu";
    private int _activeTriggerVk;
    private int _activeTriggerXButton;
    private IntPtr _sessionStartFgHwnd;
    private string _lastFilterMode = "Otomatik (aktif uygulama + genel)";
    private volatile bool _visualShown;
    private volatile bool _disposed;

    // Klavye tetikleyicisi yalnızca kullanıcı klavye tuşu seçtiğinde açılır.
    private Thread? _kbThread;
    private uint _kbThreadId;
    private IntPtr _kbHook;
    private HookProc? _kbProc;
    private readonly ManualResetEventSlim _kbReady = new();
    private volatile int _kbTargetVk;
    private volatile bool _kbRequireCtrl;
    private volatile bool _kbRequireAlt;
    private volatile bool _kbRequireShift;
    private volatile bool _kbSwallowed;
    private long _lastTypingTick = long.MinValue;

    public RadialMenuController(TouchpadClickGuard clickGuard)
    {
        _clickGuard = clickGuard;
        _clickGuard.RadialXButtonEvent += OnXButtonFromHook;
        _clickGuard.RadialClickWhileLocked += OnClickWhileLockedFromHook;
    }

    public bool IsSessionActive
    {
        get { lock (_sync) return _sm.IsActive; }
    }

    public void Configure(string? triggerSetting, bool preserveBackForward, string?[]? pinnedSlots)
    {
        string resolved = RadialMenuTriggerPolicy.ResolveTrigger(triggerSetting);
        _triggerSetting = resolved;
        _preserveBackForward = preserveBackForward;
        _pinnedSlots = RadialMenuTriggerPolicy.NormalizePinnedSlots(pinnedSlots);

        int xb = RadialMenuTriggerPolicy.GetXButtonNumber(resolved);
        _clickGuard.RadialTriggerXButton = xb;

        if (RadialMenuTriggerPolicy.TryGetKeyboardTrigger(resolved, out int vk, out bool reqCtrl, out bool reqAlt, out bool reqShift))
        {
            _kbTargetVk = vk;
            _kbRequireCtrl = reqCtrl;
            _kbRequireAlt = reqAlt;
            _kbRequireShift = reqShift;
            EnsureKeyboardHook();
        }
        else
        {
            _kbTargetVk = 0;
            _kbRequireCtrl = false;
            _kbRequireAlt = false;
            _kbRequireShift = false;
            StopKeyboardHook();
        }
    }

    public void ShowToggleAtCursor(string filterMode = "Otomatik (aktif uygulama + genel)")
    {
        if (_disposed) return;
        PostToUi(() => StartSessionOnUi(isHold: false, triggerXButton: 0, triggerVk: 0, filterMode));
    }

    public void OnRawMouseDelta(int dx, int dy)
    {
        if (!_clickGuard.RadialCursorLocked || _disposed) return;
        PostToUi(() =>
        {
            RadialStepOutcome outcome;
            RadialSlotItem?[] slots;
            int activeSlot;
            lock (_sync)
            {
                if (!_sm.IsActive) return;
                float gain = _sm.Config.MouseRawGain;
                outcome = _sm.ApplyMouseDelta(dx * gain, dy * gain, Environment.TickCount64);
                slots = _sm.Slots;
                activeSlot = _sm.ActiveSlot;
            }
            if (outcome.Kind == RadialOutcomeKind.SelectionChanged && _visualShown)
                _overlay?.UpdateSelection(slots, activeSlot, _activeHeader);
        });
    }

    public void ForceCancel()
    {
        _clickGuard.RadialCursorLocked = false;
        PostToUi(ForceCancelOnUi);
    }

    private void OnXButtonFromHook(int xButton, bool isDown)
    {
        if (_disposed) return;
        if (isDown)
            PostToUi(() => StartSessionOnUi(isHold: true, triggerXButton: xButton, triggerVk: 0, _lastFilterMode));
        else
            PostToUi(() => ReleaseTriggerOnUi(isTouchpadLift: false));
    }

    private void OnClickWhileLockedFromHook(bool isLeft)
    {
        if (_disposed) return;
        PostToUi(() =>
        {
            RadialStepOutcome outcome;
            lock (_sync)
            {
                if (!_sm.IsActive) return;
                outcome = isLeft ? _sm.OnConfirmClick() : _sm.ForceCancel();
            }
            ApplyOutcomeOnUi(outcome);
        });
    }

    private void StartSessionOnUi(bool isHold, int triggerXButton, int triggerVk, string filterMode)
    {
        if (_disposed) return;
        if (IsSessionActive)
        {
            ForceCancelOnUi();
            return;
        }
        if (ShouldBypassForeground())
        {
            ForceCancelOnUi();
            if (isHold && triggerXButton != 0)
                ReinjectXButton(triggerXButton);
            return;
        }

        _lastFilterMode = string.IsNullOrWhiteSpace(filterMode) ? "Otomatik (aktif uygulama + genel)" : filterMode;
        var anchor = Cursor.Position;
        var fg = ForegroundContextReader.Capture();
        _sessionStartFgHwnd = Win32SharedNative.GetForegroundWindow();

        string header = "Radial Menu";
        try
        {
            if (fg.Readable && !string.IsNullOrWhiteSpace(fg.ExecutablePath))
                header = System.IO.Path.GetFileNameWithoutExtension(fg.ExecutablePath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("radial", "session.header", "Could not resolve foreground application header.", error: ex);
        }

        RadialSlotItem?[] slots;
        try
        {
            var doc = WindowsMacroRuntime.Profile.Snapshot();
            var macros = WindowsMacroRuntime.Service.AutomationDefinitions;
            slots = RadialCompassBuilder.BuildRing(doc, macros, fg, _lastFilterMode, _pinnedSlots);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Error("radial", "session.build-ring", "Failed to build radial menu slices.", error: ex);
            slots = new RadialSlotItem?[RadialCompassBuilder.SlotCount];
        }

        long now = Environment.TickCount64;
        bool revealNow;
        lock (_sync)
        {
            if (_sm.IsActive)
            {
                var cancel = _sm.ForceCancel();
                _ = cancel;
            }
            _activeHeader = header;
            _activeTriggerXButton = triggerXButton;
            _activeTriggerVk = triggerVk != 0 ? triggerVk : (triggerXButton == 1 ? 0x05 : triggerXButton == 2 ? 0x06 : 0);

            if (isHold)
            {
                bool preserveTap = _preserveBackForward && triggerXButton != 0;
                _sm.BeginHold(slots, now, preserveTap);
                revealNow = false;
            }
            else
            {
                _sm.BeginToggle(slots, now);
                revealNow = true;
            }
        }

        _visualShown = false;
        _clickGuard.RadialCursorLocked = true;
        EnsureWatchdog();

        if (revealNow)
            ShowVisualOnUi(anchor, slots, -1, header);
        else
            PrepareVisualPosition(anchor);
    }

    private void ReleaseTriggerOnUi(bool isTouchpadLift)
    {
        RadialStepOutcome outcome;
        lock (_sync)
        {
            if (!_sm.IsActive) return;
            outcome = _sm.OnTriggerReleased(Environment.TickCount64, isTouchpadLift);
        }
        ApplyOutcomeOnUi(outcome);
    }

    private void ApplyOutcomeOnUi(RadialStepOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case RadialOutcomeKind.RevealVisual:
                RadialSlotItem?[] slots;
                int active;
                lock (_sync)
                {
                    slots = _sm.Slots;
                    active = _sm.ActiveSlot;
                }
                ShowVisualOnUi(Cursor.Position, slots, active, _activeHeader);
                break;

            case RadialOutcomeKind.Confirm:
                EndSessionOnUi(playConfirm: true, confirmedSlot: outcome.ActiveSlot);
                if (outcome.ConfirmedItem != null)
                {
                    var chosen = outcome.ConfirmedItem;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var def = WindowsMacroRuntime.Service.AutomationDefinitions.FirstOrDefault(m => m.Id == chosen.MacroId);
                            if (def != null)
                                await WindowsMacroRuntime.Service.RunInteractiveAsync(def, CancellationToken.None);
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            MacroTrace.Error("radial", "session.execute", "Failed to execute radial menu macro.", new { macroId = chosen.MacroId }, ex);
                        }
                    });
                }
                break;

            case RadialOutcomeKind.ReinjectOriginalTrigger:
                int xb = _activeTriggerXButton;
                EndSessionOnUi();
                if (xb != 0)
                    ReinjectXButton(xb);
                break;

            case RadialOutcomeKind.Cancel:
                EndSessionOnUi(playCancel: true);
                break;
        }
    }

    private void WatchdogTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            ForceCancelOnUi();
            return;
        }

        RadialSessionPhase phase;
        int triggerVk;
        lock (_sync)
        {
            if (!_sm.IsActive)
            {
                _watchdogTimer?.Stop();
                _clickGuard.RadialCursorLocked = false;
                return;
            }
            phase = _sm.Phase;
            triggerVk = _activeTriggerVk;
        }

        // Sigorta 1: UAC / Secure Desktop / ekran kilidi
        if (!IsInputDesktopAccessible())
        {
            ForceCancelOnUi();
            return;
        }

        // Sigorta 2: Esc / Win tuşları
        if ((Win32SharedNative.GetAsyncKeyState(VkEscape) & 0x8000) != 0
            || (Win32SharedNative.GetAsyncKeyState(VkLWin) & 0x8000) != 0
            || (Win32SharedNative.GetAsyncKeyState(VkRWin) & 0x8000) != 0)
        {
            ForceCancelOnUi();
            return;
        }

        // Sigorta 3: Tam ekran oyun veya ön plan penceresi yükseltilmiş/değişmiş
        IntPtr fg = Win32SharedNative.GetForegroundWindow();
        if (WindowGeometryInspector.IsFullscreenD3DGameActive()
            || (fg != IntPtr.Zero && _sessionStartFgHwnd != IntPtr.Zero && fg != _sessionStartFgHwnd))
        {
            ForceCancelOnUi();
            return;
        }

        // Sigorta 4: Hold kipinde dead-man tuş bırakma denetimi (kanca UP kaçırırsa kilidi açar)
        if (phase is RadialSessionPhase.HoldPendingReveal or RadialSessionPhase.HoldVisible && triggerVk != 0)
        {
            if ((Win32SharedNative.GetAsyncKeyState(triggerVk) & 0x8000) == 0)
            {
                ReleaseTriggerOnUi(isTouchpadLift: false);
                return;
            }
        }

        // Sigorta 5: Zaman aşımı + görsel açılış gecikmesi (55 ms)
        RadialStepOutcome tick;
        lock (_sync)
        {
            tick = _sm.OnTick(Environment.TickCount64);
        }
        if (tick.Kind != RadialOutcomeKind.None)
            ApplyOutcomeOnUi(tick);
    }

    private void PrepareVisualPosition(Point anchor)
    {
        if (_overlay == null) _overlay = new RadialRingOverlay();
        _overlay.PositionNear(anchor);
    }

    private void ShowVisualOnUi(Point anchor, RadialSlotItem?[] slots, int activeSlot, string header)
    {
        if (_overlay == null) _overlay = new RadialRingOverlay();
        bool wasShown = _visualShown;
        if (!wasShown)
            _overlay.PositionNear(anchor);
        _visualShown = true;
        if (wasShown)
            _overlay.UpdateSelection(slots, activeSlot, header);
        else
            _overlay.OpenAndRender(slots, activeSlot, header);
    }

    private void ForceCancelOnUi()
    {
        lock (_sync) { _sm.ForceCancel(); }
        EndSessionOnUi();
    }

    private void EndSessionOnUi(bool playConfirm = false, int confirmedSlot = -1, bool playCancel = false)
    {
        bool hadVisual = _visualShown;
        _clickGuard.RadialCursorLocked = false;
        _visualShown = false;
        _activeTriggerXButton = 0;
        _activeTriggerVk = 0;
        _sessionStartFgHwnd = IntPtr.Zero;
        _watchdogTimer?.Stop();

        if (playConfirm && hadVisual && confirmedSlot >= 0)
            _overlay?.PlayConfirmAndHide(confirmedSlot);
        else if (playCancel && hadVisual)
            _overlay?.PlayCancelAndHide();
        else
            _overlay?.HideOverlay();
    }

    private void EnsureWatchdog()
    {
        if (_watchdogTimer == null)
        {
            _watchdogTimer = new System.Windows.Forms.Timer { Interval = WatchdogIntervalMs };
            _watchdogTimer.Tick += WatchdogTick;
        }
        _watchdogTimer.Start();
    }

    private bool ShouldBypassForeground()
    {
        if (WindowGeometryInspector.IsFullscreenD3DGameActive())
            return true;
        IntPtr fg = Win32SharedNative.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        try
        {
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            IntPtr hProc = OpenProcess(ProcessQueryLimitedInfo, false, pid);
            if (hProc == IntPtr.Zero)
            {
                // Erişim reddedildi → yüksek bütünlük seviyesi (Admin/UIPI) olabilir
                return Marshal.GetLastWin32Error() == 5;
            }
            CloseHandle(hProc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("radial", "session.fg-check", "Foreground integrity check failed.", error: ex);
        }
        return false;
    }

    private static bool IsInputDesktopAccessible()
    {
        IntPtr desk = Win32SharedNative.OpenInputDesktop(0, false, DesktopReadObjects);
        if (desk == IntPtr.Zero) return false;
        Win32SharedNative.CloseDesktop(desk);
        return true;
    }

    private static void ReinjectXButton(int xButton)
    {
        uint xData = xButton == 1 ? 1u : 2u;
        var inputs = new INPUT[]
        {
            new()
            {
                Type = InputMouse,
                Data = new INPUTUNION
                {
                    Mouse = new MOUSEINPUT { Data = xData, Flags = MouseEventfXDown, Extra = (UIntPtr)TouchpadClickGuard.RadialInjectedExtraInfo }
                }
            },
            new()
            {
                Type = InputMouse,
                Data = new INPUTUNION
                {
                    Mouse = new MOUSEINPUT { Data = xData, Flags = MouseEventfXUp, Extra = (UIntPtr)TouchpadClickGuard.RadialInjectedExtraInfo }
                }
            }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private void EnsureKeyboardHook()
    {
        if (_kbThread != null) return;
        _kbReady.Reset();
        _kbThread = new Thread(RunKeyboardHook) { IsBackground = true, Name = "RadialKeyboardHook" };
        _kbThread.Start();
        _kbReady.Wait(1500);
    }

    private void StopKeyboardHook()
    {
        if (_kbThread == null) return;
        if (_kbThreadId != 0) Win32SharedNative.PostThreadMessage(_kbThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero);
        _kbThread.Join(1000);
        _kbThread = null;
        _kbThreadId = 0;
        _kbSwallowed = false;
    }

    private void RunKeyboardHook()
    {
        _kbThreadId = Win32SharedNative.GetCurrentThreadId();
        _kbProc = KeyboardHookCallback;
        _kbHook = SetWindowsHookEx(WhKeyboardLl, _kbProc, GetModuleHandle(null), 0);
        _kbReady.Set();
        if (_kbHook == IntPtr.Zero) return;
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(_kbHook);
        _kbHook = IntPtr.Zero;
    }

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = wParam.ToInt32();
            bool isDown = msg is WmKeyDown or WmSysKeyDown;
            bool isUp = msg is WmKeyUp or WmSysKeyUp;
            int targetVk = _kbTargetVk;
            if (targetVk != 0 && (isDown || isUp))
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                bool injected = (info.Flags & 0x10) != 0 || (ulong)info.ExtraInfo.ToInt64() == TouchpadClickGuard.RadialInjectedExtraInfo;
                if (!injected)
                {
                    long now = Environment.TickCount64;
                    int vk = (int)info.VkCode;
                    if (isDown && vk != targetVk && IsTypingKey(vk))
                        Volatile.Write(ref _lastTypingTick, now);

                    if (vk == targetVk)
                    {
                        if (isUp && _kbSwallowed)
                        {
                            _kbSwallowed = false;
                            PostToUi(() => ReleaseTriggerOnUi(isTouchpadLift: false));
                            return (IntPtr)1;
                        }
                        if (isDown && _kbSwallowed)
                            return (IntPtr)1;
                        if (isDown && !_kbSwallowed)
                        {
                            bool ctrlHeld = !_kbRequireCtrl || (Win32SharedNative.GetAsyncKeyState(VkControl) & 0x8000) != 0;
                            bool altHeld = !_kbRequireAlt || (Win32SharedNative.GetAsyncKeyState(VkMenu) & 0x8000) != 0;
                            bool shiftHeld = !_kbRequireShift || (Win32SharedNative.GetAsyncKeyState(VkShift) & 0x8000) != 0;
                            if (ctrlHeld && altHeld && shiftHeld && !AltGrWindowPicker.IsAnyArmed && !_clickGuard.RadialBypassActive)
                            {
                                if (IsSessionActive)
                                {
                                    _kbSwallowed = true;
                                    PostToUi(ForceCancelOnUi);
                                    return (IntPtr)1;
                                }
                                long lastTyping = Volatile.Read(ref _lastTypingTick);
                                bool typingRecent = !_kbRequireCtrl && !_kbRequireAlt && !_kbRequireShift
                                    && vk == RadialMenuTriggerPolicy.VkOem3
                                    && lastTyping != long.MinValue && now >= lastTyping && now - lastTyping <= TypingGuardMs;
                                if (!typingRecent)
                                {
                                    _kbSwallowed = true;
                                    PostToUi(() => StartSessionOnUi(isHold: true, triggerXButton: 0, triggerVk: targetVk, _lastFilterMode));
                                    return (IntPtr)1;
                                }
                            }
                        }
                    }
                }
            }
        }
        return CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    private static bool IsTypingKey(int vk)
        => (vk >= 0x30 && vk <= 0x5A) || vk == 0x20 || vk == 0x08 || vk == 0x0D || (vk >= 0xBA && vk <= 0xDF);

    private static void PostToUi(Action action)
    {
        Form? anchor = Program.Tuval ?? Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        if (anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated)
        {
            if (anchor.InvokeRequired)
            {
                try { anchor.BeginInvoke(action); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("radial", "ui.post", "Failed to post message to UI thread.", error: ex);
                }
            }
            else
                action();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clickGuard.RadialCursorLocked = false;
        _clickGuard.RadialTriggerXButton = 0;
        _clickGuard.RadialXButtonEvent -= OnXButtonFromHook;
        _clickGuard.RadialClickWhileLocked -= OnClickWhileLockedFromHook;
        StopKeyboardHook();
        try { _watchdogTimer?.Stop(); _watchdogTimer?.Dispose(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("radial", "dispose.timer", "Error while disposing radial menu timer.", error: ex);
        }
        try { _overlay?.Dispose(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("radial", "dispose.overlay", "Error while disposing radial menu overlay.", error: ex);
        }
        _overlay = null;
        _kbReady.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public IntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint Type; public INPUTUNION Data; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
