using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CustomTouchpad;

// State is kept separately so that cancellation and AltGr-release cannot leak the
// mouse-up belonging to a selection mouse-down into the underlying application.
internal sealed class AltGrSelectionGate
{
    public bool Armed { get; private set; }
    public bool SuppressLeftUp { get; private set; }
    private long _activity;
    public void Arm() { Armed = true; Touch(Environment.TickCount64); }
    internal void Touch(long now) => _activity = now;
    internal bool Expired(long now) => Armed && now - _activity >= 120000;
    internal void Complete(bool continuous) { if (!continuous) Cancel(); else Touch(Environment.TickCount64); }
    public void Cancel() => Armed = false;
    public int LeftDown(bool rightAlt, bool eligible)
    {
        if (!Armed || !rightAlt) return 0;
        SuppressLeftUp = true;
        if (!eligible) return 1;
        return 2;
    }
    public bool LeftUp()
    {
        bool suppressed = SuppressLeftUp;
        SuppressLeftUp = false;
        return suppressed;
    }
}

/// <summary>
/// Explicitly armed, AltGr-only Windows application selection. This component does
/// not inspect a UI tree, activate a window, move the cursor or send input.
/// Construct and use it on the WinForms UI thread.
/// </summary>
public sealed class AltGrWindowPicker : IDisposable
{
    public event Action<IntPtr>? Selected;
    public event Action<IntPtr, Point>? PointSelected;
    public event Action<IntPtr>? PreviewRequested;
    public event Action<IntPtr, Point>? PointPreviewRequested;
    public event Action<int>? LayerStepRequested;
    public event Action<bool>? LatchedPickChanged;
    public Func<IntPtr, Point, (Rectangle Bounds, string Label)?>? ElementPreview { get; set; }
    public event Action<string>? Notice;
    internal event Action? PreviewEnded;
    public bool IsArmed => _gate.Armed;
    public bool LatchedPick => _latchedPick;
    public static bool IsAnyArmed => Volatile.Read(ref _activePickers) != 0;

    private static int _activePickers;
    private static readonly HashSet<AltGrWindowPicker> ActivePickers = new();
    private static readonly HashSet<AltGrWindowPicker> TestPickers = new();
    internal Func<IntPtr, CancellationToken, Task>? TestWindowValidation { get; set; }
    internal static async Task<TestHookResponse> CompleteTestWindowAsync(IntPtr window, CancellationToken token)
    {
        if (!Program.TestHookEnabled) return TestHookResponse.Error("Test hook is disabled.");
        var pending = TestPickers.Where(p => p.IsArmed && p.WindowOnly && !p._disposeRequested).ToArray();
        if (pending.Length != 1) return TestHookResponse.Error("Exactly one pending window-only picker is required.");
        var picker = pending[0];
        if (!WindowsWindowResolver.TryResolve(window, out var root, out string reason) || root == IntPtr.Zero
            || !Win32SharedNative.IsWindow(root) || !Win32SharedNative.IsWindowVisible(root) || Win32SharedNative.IsIconic(root)) return TestHookResponse.Error("Could not select window: " + reason);
        Win32SharedNative.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return TestHookResponse.Error("The app cannot select itself as a target.");
        if (picker.TestWindowValidation == null) return TestHookResponse.Error("Selection validator is missing.");
        await picker.TestWindowValidation(root, token);
        token.ThrowIfCancellationRequested();
        if (!picker.IsArmed || picker._disposeRequested) return TestHookResponse.Error("Picker is no longer armed.");
        if (picker.PendingMouseUp) return TestHookResponse.Error("Physical selection is finishing; please retry.");
        Win32SharedNative.GetWindowRect(root, out Win32SharedNative.RectNative rect);
        var title = new StringBuilder(512); Win32SharedNative.GetWindowText(root, title, title.Capacity);
        picker.Cancel();
        picker.DeliverSelection(root, root, Point.Empty, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), title.ToString());
        return TestHookResponse.Success("Window forwarded to shared selection handler.");
    }

    private readonly AltGrSelectionGate _gate = new();
    private readonly TwoTickDwellGate _dwellGate = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 25 };
    private (Rectangle Bounds, string Label)? _cachedPreview;
    private IntPtr _cachedPreviewWindow;
    private readonly Control _dispatcher = new();
    private readonly PickerOverlay _overlay = new();
    private readonly MouseHookProc _mouseProc;
    private readonly AltGrKeyboardCapture _keyboard;
    private IntPtr _hook, _hoverWindow;
    private uint _hoverProcess;
    private bool _hoverEligible, _disposed, _disposeRequested, _rightAltWasDown;
    private volatile bool _paused;
    private volatile bool _latchedPick;
    private string _hoverTitle = "";
    private bool IsPickModifierActive => !_paused && (_latchedPick || _keyboard.RightAltDown || Down(0xA2) || Down(0xA3));

    public void SetLatchedPick(bool latched)
    {
        if (!_gate.Armed && latched) return;
        if (_latchedPick == latched) return;
        _latchedPick = latched;
        _gate.Touch(Environment.TickCount64);
        LatchedPickChanged?.Invoke(_latchedPick);
        if (_latchedPick)
            Say(VisualMode
                ? "Visual pick active — click or drag on the target (Esc: cancel)."
                : "Element pick active — click an element in the target app (Esc: cancel).");
        Tick();
    }
    private Rectangle _hoverBounds;
    private long _elementUntil, _mouseUpDeadline;
    private string _lastNotice = "";

    public AltGrWindowPicker()
    {
        _ = _dispatcher.Handle;
        _mouseProc = MouseHook;
        _keyboard = new AltGrKeyboardCapture(() => Post(() => { Cancel(); Say("Picker stopped; please start again."); }));
        _timer.Tick += (_, _) => Tick();
    }

    private readonly VisualCaptureState _visualCapture = new();
    private readonly HashSet<int> _visualExtraUps = new();
    public bool VisualMode { get; private set; }
    internal const string VisualHint = "Hold Ctrl and click (point) or drag (line) · Esc to cancel";
    public event Action<WindowsVisualCapture>? VisualSelected;
    private bool PendingMouseUp => _gate.SuppressLeftUp || _visualCapture.SuppressUp || _visualExtraUps.Count > 0;
    public bool WindowOnly { get; private set; }
    private Point _lastCursor;
    private bool _continuous;
    public void Arm(bool windowOnly = false, bool continuous = false, bool visual = false)
    {
        CancelAllExcept(this);
        Program.ReleaseCursor();
        _paused = false;
        if (_latchedPick) { _latchedPick = false; LatchedPickChanged?.Invoke(false); }
        VisualMode = visual;
        WindowOnly = windowOnly; _continuous = continuous && !windowOnly;
        ObjectDisposedException.ThrowIf(_disposed || _disposeRequested, this);
        ClearElement();
        if (_hook == IntPtr.Zero)
        {
            _hook = SetWindowsHookEx(14, _mouseProc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                Say("Could not start window picker. Mouse hook failed (" + Marshal.GetLastWin32Error() + ").");
                return;
            }
            Interlocked.Increment(ref _activePickers);
            Program.RefreshClickGuard();
        }
        try { _keyboard.Start(Down(0xA5)); }
        catch (Exception ex) { Cancel(); RemoveHook(); Say("Could not start window picker: " + ex.Message); return; }
        MacroTrace.Info("pick", "opened", "Element picker opened.");
        _gate.Arm();
        lock (ActivePickers) ActivePickers.Add(this);
        if (Program.TestHookEnabled) TestPickers.Add(this);
        _hoverWindow = IntPtr.Zero;
        _hoverEligible = false;
        _rightAltWasDown = false;
        _timer.Start();
        Say(VisualMode ? VisualHint : "Hold Ctrl (or click Pick element) and left-click an element in the target app. Esc finishes.");
        Tick();
    }

    public void Cancel()
    {
        if (_disposed) return;
        _paused = false;
        if (_latchedPick) { _latchedPick = false; LatchedPickChanged?.Invoke(false); }
        lock (ActivePickers) ActivePickers.Remove(this);
        TestPickers.Remove(this);
        bool armed = _gate.Armed;
        _visualCapture.Cancel();
        PreviewEnded?.Invoke();
        _keyboard.Stop();
        _gate.Cancel();
        _hoverWindow = IntPtr.Zero;
        _hoverEligible = false;
        _overlay.Hide();
        _elementUntil = 0;
        if (!PendingMouseUp) RemoveHook();
        if (armed) MacroTrace.Info("pick", "closed", "Element picker closed.");
        if (armed) Say("Element picking cancelled. Current target unchanged.");
        UpdateTimer();
    }

    internal static void CancelAllActive() => CancelAllExcept(null);

    private static void CancelAllExcept(AltGrWindowPicker? except)
    {
        AltGrWindowPicker[] snapshot;
        lock (ActivePickers) snapshot = ActivePickers.ToArray();
        foreach (var picker in snapshot)
        {
            if (ReferenceEquals(picker, except) || picker._disposed) continue;
            if (picker._dispatcher.IsHandleCreated && picker._dispatcher.InvokeRequired)
                picker._dispatcher.BeginInvoke(() => picker.Cancel());
            else
                picker.Cancel();
        }
    }

    public void ShowElement(Rectangle bounds, string label)
    {
        ObjectDisposedException.ThrowIf(_disposed || _disposeRequested, this);
        if (_gate.Armed || bounds.Width <= 0 || bounds.Height <= 0) return;
        _elementUntil = Environment.TickCount64 + 2000;
        _overlay.Show(bounds, string.IsNullOrWhiteSpace(label) ? "Selected element" : label, Color.DeepSkyBlue);
        _timer.Start();
    }

    public void ClearElement()
    {
        if (_disposed) return;
        _elementUntil = 0;
        _overlay.Hide();
        UpdateTimer();
    }

    public void SetPaused(bool paused)
    {
        if (_disposed) return;
        _paused = paused;
        if (paused)
        {
            _overlay.Hide();
            _hoverWindow = IntPtr.Zero;
            _hoverEligible = false;
        }
        _gate.Touch(Environment.TickCount64);
    }

    private void Tick()
    {
        if (_disposed) return;
        long now = Environment.TickCount64;
        if (_paused) { _gate.Touch(now); return; }
        if (now >= _mouseUpDeadline) _visualExtraUps.RemoveWhere(up => !Down(up == 0x0202 ? 1 : up == 0x0205 ? 2 : up == 0x0208 ? 4 : 5) && !Down(6));
        if (_visualCapture.SuppressUp && now >= _mouseUpDeadline && !Down(_visualCapture.Button == "Left" ? 0x01 : 0x02)) _visualCapture.LostRelease();
        if (PendingMouseUp && !_visualCapture.SuppressUp && now >= _mouseUpDeadline && !Down(0x01))
        {
            // A lost hook notification must not keep a hook alive indefinitely.
            _gate.LeftUp();
            if (!_gate.Armed && !PendingMouseUp) RemoveHook();
        }
        if (_disposeRequested && !PendingMouseUp) { FinishDispose(); return; }
        if (!_gate.Armed)
        {
            if (_elementUntil != 0 && now >= _elementUntil)
            {
                _elementUntil = 0;
                _overlay.Hide();
            }
            UpdateTimer();
            return;
        }
        if (Down(0x1B)) { Cancel(); return; }
        if (_gate.Expired(now)) { Cancel(); Say("No activity for two minutes; element picking ended."); return; }
        bool pickActive = IsPickModifierActive;
        if (pickActive != _rightAltWasDown) _gate.Touch(now);
        if (!pickActive)
        {
            if (_visualCapture.Capturing) { Cancel(); Say("Pick key released; visual capture cancelled."); return; }
            _hoverWindow = IntPtr.Zero;
            _hoverEligible = false;
            _dwellGate.Reset();
            _cachedPreview = null;
            _cachedPreviewWindow = IntPtr.Zero;
            _overlay.Hide();
            if (_rightAltWasDown) PreviewEnded?.Invoke();
            if (_rightAltWasDown) Say("Picker is open; hold Ctrl or use Pick element to point at a target.");
            _rightAltWasDown = false;
            return;
        }
        _rightAltWasDown = true;
        if (_visualCapture.Capturing) { _overlay.Hide(); return; }
        if (!Win32SharedNative.GetCursorPos(out Win32SharedNative.PointNative cursor)) return;
        var position = new Point(cursor.X, cursor.Y);
        if (position != _lastCursor) { _lastCursor = position; _gate.Touch(now); }
        IntPtr hitRoot = RootAt(cursor);
        bool resolved = WindowsWindowResolver.TryResolve(hitRoot, out IntPtr root, out string resolveReason);
        if (!resolved) root = hitRoot; // Invalid surface is framed red; never pick a window behind it.
        _hoverWindow = root;
        _hoverProcess = 0;
        _hoverEligible = false;
        _hoverTitle = "";
        Rectangle bounds = new(cursor.X - 45, cursor.Y - 28, 90, 56);
        string reason = resolveReason.Length == 0 ? "Hover over the target application." : resolveReason;
        if (root != IntPtr.Zero && Win32SharedNative.GetWindowRect(root, out Win32SharedNative.RectNative rect))
        {
            bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            Win32SharedNative.GetWindowThreadProcessId(root, out _hoverProcess);
            if (_hoverProcess == Environment.ProcessId)
                reason = "Macro editor cannot target itself. Point at another application.";
            else
            {
                bool blockedByUipi = WindowsPreflight.IsPidBlockedByUipi((int)_hoverProcess, out string uipiReason);
                bool cloaked = !blockedByUipi && WindowsPreflight.IsWindowCloaked(root);
                _hoverEligible = resolved && _hoverProcess != 0 && Win32SharedNative.IsWindow(root) && Win32SharedNative.IsWindowVisible(root) && !Win32SharedNative.IsIconic(root) && !blockedByUipi && !cloaked;
                var title = new StringBuilder(512);
                Win32SharedNative.GetWindowText(root, title, title.Capacity);
                _hoverTitle = title.ToString();
                reason = blockedByUipi ? uipiReason
                    : cloaked ? "Target window is hidden or on another virtual desktop; cannot be picked."
                    : _hoverEligible
                        ? (_latchedPick
                            ? (WindowOnly ? "Pick active • left-click to pick window: " : "Pick active • left-click to pick: ")
                            : (WindowOnly ? "Ctrl held • left-click to pick window: " : "Ctrl held • left-click to pick element: "))
                            + (_hoverTitle.Length == 0 ? "Application" : _hoverTitle)
                        : resolveReason.Length > 0 ? resolveReason : "Window must be visible and available.";
            }
        }
        _hoverBounds = bounds;
        if (!_hoverEligible || WindowOnly || VisualMode || root != _cachedPreviewWindow)
        {
            _cachedPreview = null;
            _cachedPreviewWindow = root;
        }
        if (_hoverEligible && !WindowOnly && !VisualMode && _dwellGate.ShouldQuery(position, root))
        {
            PreviewRequested?.Invoke(root);
            PointPreviewRequested?.Invoke(root, position);
            _cachedPreview = ElementPreview?.Invoke(root, position);
            _cachedPreviewWindow = root;
        }
        _overlay.Show(_cachedPreview?.Bounds ?? bounds, _cachedPreview?.Label ?? reason, _hoverEligible ? Color.LimeGreen : Color.OrangeRed);
        Say(VisualMode && _hoverEligible ? VisualHint : reason);
    }

    private IntPtr MouseHook(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || _disposed || _paused) return CallNextHookEx(_hook, code, message, data);
        try
        {
            int kind = unchecked((int)message.ToInt64());
            if ((VisualMode || _visualCapture.SuppressUp || _visualExtraUps.Count > 0) && VisualMouseEvent(kind, Marshal.PtrToStructure<MouseHookData>(data))) return (IntPtr)1;
            if (kind == 0x020A && _gate.Armed && IsPickModifierActive && _hoverEligible && !WindowOnly && !VisualMode)
            {
                MouseHookData wheelMouse = Marshal.PtrToStructure<MouseHookData>(data);
                short wheelDelta = unchecked((short)((wheelMouse.MouseData >> 16) & 0xFFFF));
                if (wheelDelta != 0)
                {
                    int step = wheelDelta < 0 ? 1 : -1;
                    Post(() =>
                    {
                        if (_disposed || !_gate.Armed) return;
                        LayerStepRequested?.Invoke(step);
                        _cachedPreview = ElementPreview?.Invoke(_hoverWindow, _lastCursor);
                        if (_hoverEligible)
                            _overlay.Show(_cachedPreview?.Bounds ?? _hoverBounds, _cachedPreview?.Label ?? "", Color.LimeGreen);
                    });
                    return (IntPtr)1;
                }
            }
            if (kind == 0x0202 && _gate.LeftUp())
            {
                Post(() => {
                    if (!_gate.Armed && !PendingMouseUp) RemoveHook();
                    if (_disposeRequested) FinishDispose(); else UpdateTimer();
                });
                return (IntPtr)1;
            }
            if (kind == 0x0201 && _gate.Armed && IsPickModifierActive)
            {
                MouseHookData mouse = Marshal.PtrToStructure<MouseHookData>(data);
                IntPtr rawHit = Win32SharedNative.WindowFromPoint(mouse.Point);
                IntPtr hitRoot = RootAt(mouse.Point);
                if (_latchedPick && hitRoot != IntPtr.Zero)
                {
                    Win32SharedNative.GetWindowThreadProcessId(hitRoot, out uint hitPid);
                    if (hitPid == Environment.ProcessId)
                        return CallNextHookEx(_hook, code, message, data);
                }
                bool resolved = WindowsWindowResolver.TryResolve(hitRoot, out IntPtr root, out _);
                uint pid = 0;
                if (root != IntPtr.Zero) Win32SharedNative.GetWindowThreadProcessId(root, out pid);
                bool valid = resolved && root != IntPtr.Zero && pid != 0 && pid != Environment.ProcessId
                    && Win32SharedNative.IsWindow(root) && Win32SharedNative.IsWindowVisible(root) && !Win32SharedNative.IsIconic(root)
                    && !WindowsPreflight.IsPidBlockedByUipi((int)pid, out _)
                    && !WindowsPreflight.IsWindowCloaked(root);
                _gate.Touch(Environment.TickCount64);
                int decision = _gate.LeftDown(true, valid);
                _mouseUpDeadline = Environment.TickCount64 + 2000;
                if (decision == 2)
                {
                    string title;
                    Rectangle bounds;
                    if (root == _hoverWindow)
                    {
                        title = _hoverTitle;
                        bounds = _hoverBounds;
                    }
                    else
                    {
                        var sb = new StringBuilder(512);
                        Win32SharedNative.GetWindowText(root, sb, sb.Capacity);
                        title = sb.ToString();
                        bounds = Win32SharedNative.GetWindowRect(root, out Win32SharedNative.RectNative rect)
                            ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
                            : _hoverBounds;
                    }
                    Point selectedPoint = new(mouse.Point.X, mouse.Point.Y);
                    Post(() => {
                        if (_disposed || _disposeRequested || !_gate.Armed) return;
                        if (_latchedPick) { _latchedPick = false; LatchedPickChanged?.Invoke(false); }
                        DeliverSelection(root, rawHit, selectedPoint, bounds, title);
                    });
                }
                else Post(() => { MacroTrace.Warn("pick", "rejected", "Pick point is not eligible or the window changed."); Say("No element picked. Use Ctrl + left-click or Pick element on a green-framed app."); });
                return (IntPtr)1;
            }
        }
        catch (Exception ex)
        {
            MacroTrace.Warn("pick", "hook.fail", "Selection hook stopped.", error: ex);
            // A hook callback must never terminate the application or throw into user32.
            Post(() => { Cancel(); Say("Window picker stopped; you can start it again."); });
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private bool VisualMouseEvent(int kind, MouseHookData mouse)
    {
        if (_visualExtraUps.Remove(kind)) { Post(() => { if(_disposeRequested && !PendingMouseUp)FinishDispose();else {if(!_gate.Armed && !PendingMouseUp)RemoveHook();UpdateTimer();} }); return true; }
        bool leftUp=kind==0x0202,rightUp=kind==0x0205;
        if (_visualCapture.SuppressUp) {
            if (kind==0x0200) { _gate.Touch(Environment.TickCount64); _mouseUpDeadline=Environment.TickCount64+2000; _visualCapture.Move(new(mouse.Point.X,mouse.Point.Y),Environment.TickCount64); return true; }
            if (leftUp && _visualCapture.Button=="Left" || rightUp && _visualCapture.Button=="Right") {
                var captured=_visualCapture.Release(new(mouse.Point.X,mouse.Point.Y),Environment.TickCount64);
                Post(() => {
                    if (_disposeRequested) { if(!PendingMouseUp)FinishDispose();else UpdateTimer();return; }
                    if (captured!=null && _gate.Armed) {
                        if (_latchedPick) { _latchedPick = false; LatchedPickChanged?.Invoke(false); }
                        _gate.Complete(false);_keyboard.Stop();_overlay.Hide();TestPickers.Remove(this);if(!PendingMouseUp)RemoveHook();UpdateTimer();
                        Say("Visual capture received; verifying anchor and image.");VisualSelected?.Invoke(captured);
                    } else { if (!_gate.Armed && !PendingMouseUp)RemoveHook();UpdateTimer(); }
                });
                return true;
            }
            if (kind is 0x0201 or 0x0204 or 0x0207 or 0x020b) {
                _visualCapture.Cancel(); _visualExtraUps.Add(kind+1); return true;
            }
            if (kind is 0x020a or 0x020e) return true;
            // A release belonging to a button held before recording must pass through.
        }
        if (!_gate.Armed || !IsPickModifierActive || kind is not (0x0201 or 0x0204)) return false;
        IntPtr root=Win32SharedNative.GetAncestor(Win32SharedNative.WindowFromPoint(mouse.Point),2);uint pid=0;
        if(root!=IntPtr.Zero)Win32SharedNative.GetWindowThreadProcessId(root,out pid);
        if (_latchedPick && pid == Environment.ProcessId) return false;
        bool valid=_hoverEligible && root==_hoverWindow && pid==_hoverProcess && pid!=Environment.ProcessId
            && Win32SharedNative.IsWindow(root) && Win32SharedNative.IsWindowVisible(root) && !Win32SharedNative.IsIconic(root)
            && !new[] { 1, 2, 4, 5, 6 }.Any(k => k != (kind == 0x0201 ? 1 : 2) && Down(k));
        _gate.Touch(Environment.TickCount64);_mouseUpDeadline=Environment.TickCount64+2000;
        _visualCapture.Begin(root.ToInt64(),new(mouse.Point.X,mouse.Point.Y),kind==0x0201?"Left":"Right",Environment.TickCount64,valid);
        Post(() => { _overlay.Hide(); if(!valid)Say("No visual target picked; select a green-framed area in another app."); });
        return true;
    }

    private void DeliverSelection(IntPtr root, IntPtr rawHit, Point selectedPoint, Rectangle bounds, string title)
    {
        _gate.Complete(_continuous);
        if (!_gate.Armed) {
            lock (ActivePickers) ActivePickers.Remove(this);
            _keyboard.Stop();
            if (!PendingMouseUp) RemoveHook();
            TestPickers.Remove(this);
        }
        _hoverWindow = IntPtr.Zero; _hoverEligible = false;
        _dwellGate.Reset(); _cachedPreview = null; _cachedPreviewWindow = IntPtr.Zero;
        SendModifierCleanseVkD8();
        ShowElement(bounds, "Selected: " + (title.Length == 0 ? "Application" : title));
        Say(WindowOnly ? "Window selected; reading tabs." : "Element selected. Inspecting supported actions.");
        MacroTrace.Info("pick", "clicked", "Target point picked.", new { x = selectedPoint.X, y = selectedPoint.Y,
            hwnd = $"0x{rawHit.ToInt64():X}", rootHwnd = $"0x{root.ToInt64():X}", window = MacroTrace.WindowState(root) });
        if (!WindowOnly) PointSelected?.Invoke(root, selectedPoint);
        Selected?.Invoke(root);
    }

    private IntPtr RootAt(Win32SharedNative.PointNative point)
    {
        IntPtr candidate = Win32SharedNative.WindowFromPoint(point);
        if (candidate == IntPtr.Zero) return IntPtr.Zero;
        candidate = Win32SharedNative.GetAncestor(candidate, 2);
        // Color-key overlay borders can be returned on some Windows versions.
        // Walk only below our own overlays, retaining normal own app windows as
        // invalid targets instead of accidentally picking an application behind them.
        if (!_overlay.Owns(candidate)) return candidate;
        for (int count = 0; count < 256; count++)
        {
            candidate = Win32SharedNative.GetWindow(candidate, 2);
            if (candidate == IntPtr.Zero) return IntPtr.Zero;
            if (_overlay.Owns(candidate) || !Win32SharedNative.IsWindowVisible(candidate) || Win32SharedNative.IsIconic(candidate)) continue;
            if (Win32SharedNative.GetWindowRect(candidate, out Win32SharedNative.RectNative rect)
                && point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom)
                return Win32SharedNative.GetAncestor(candidate, 2);
        }
        return IntPtr.Zero;
    }

    private static bool Down(int key) => (Win32SharedNative.GetAsyncKeyState(key) & 0x8000) != 0;
    private void Post(Action action)
    {
        if (_disposed || _dispatcher.IsDisposed) return;
        try { _dispatcher.BeginInvoke(action); } catch (InvalidOperationException) { }
    }
    private void Say(string message)
    {
        if (message == _lastNotice) return;
        _lastNotice = message;
        Notice?.Invoke(message);
    }
    private void UpdateTimer()
    {
        if (!_gate.Armed && !PendingMouseUp && _elementUntil == 0) _timer.Stop();
    }
    private void RemoveHook()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Interlocked.Decrement(ref _activePickers);
        Program.RefreshClickGuard();
    }
    public void Dispose()
    {
        if (_disposed || _disposeRequested) return;
        MacroTrace.Info("pick", "disposed", "Closing element picker.");
        TestPickers.Remove(this);
        _disposeRequested = true;
        _visualCapture.Cancel();
        _keyboard.Dispose();
        _gate.Cancel();
        _elementUntil = 0;
        _overlay.Hide();
        if (PendingMouseUp)
        {
            // A Selected subscriber can close the page before physical release.
            // Keep only the hook and message dispatcher until our paired up is
            // swallowed; never leave the actual overlay visible after disposal.
            _timer.Start();
            return;
        }
        FinishDispose();
    }
    private void FinishDispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (ActivePickers) ActivePickers.Remove(this);
        _keyboard.Dispose();
        _gate.Cancel();
        _timer.Stop();
        RemoveHook();
        _timer.Dispose();
        _overlay.Dispose();
        _dispatcher.Dispose();
    }

    internal sealed class PickerOverlay : IDisposable
    {
        private readonly OverlayForm _border = new(false);
        private readonly OverlayForm _caption = new(true);
        public bool Owns(IntPtr handle) => handle != IntPtr.Zero
            && ((_border.IsHandleCreated && _border.Handle == handle) || (_caption.IsHandleCreated && _caption.Handle == handle));
        public void Show(Rectangle target, string label, Color color)
        {
            Rectangle visible = Rectangle.Intersect(target, SystemInformation.VirtualScreen);
            if (visible.Width < 2 || visible.Height < 2) { Hide(); return; }
            _border.Bounds = visible;
            _border.FrameColor = color;
            _border.Invalidate();
            Rectangle area = Screen.FromRectangle(visible).WorkingArea;
            int width = Math.Min(560, Math.Max(200, area.Width - 24));
            int x = Math.Clamp(visible.Left + 8, area.Left + 8, Math.Max(area.Left + 8, area.Right - width - 8));
            int y = visible.Top >= area.Top + 54 ? visible.Top - 48 : visible.Top + 8;
            y = Math.Clamp(y, area.Top + 6, Math.Max(area.Top + 6, area.Bottom - 48));
            _caption.Bounds = new Rectangle(x, y, width, 42);
            _caption.FrameColor = color;
            _caption.Text = label;
            _caption.Invalidate();
            if (!_border.Visible) _border.Show();
            if (!_caption.Visible) _caption.Show();
        }
        public void Hide() { _border.Hide(); _caption.Hide(); }
        public void Dispose() { _border.Dispose(); _caption.Dispose(); }
    }

    internal sealed class OverlayForm : Form
    {
        public Color FrameColor { get; set; } = Color.LimeGreen;
        private readonly bool _caption;
        public OverlayForm(bool caption)
        {
            _caption = caption;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Fuchsia;
            TransparencyKey = Color.Fuchsia;
            DoubleBuffered = true;
            Font = new Font("Segoe UI", 9.5f);
        }
        internal bool NoActivation => ShowWithoutActivation;
        internal int ExtendedStyle => CreateParams.ExStyle;
        protected override bool ShowWithoutActivation => true;
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows 10 2004+ üzerinde ekran yakalama/şablon görüntülerine seçim çerçevesinin sızmasını engeller.
            try
            {
                if (!SetWindowDisplayAffinity(Handle, 0x00000011))
                    MacroTrace.Limited("pick", "overlay.display-affinity-failed", "Could not exclude selection overlay from screen capture.", new { error = Marshal.GetLastWin32Error() });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("pick", "overlay.display-affinity-error", "SetWindowDisplayAffinity call failed.", error: ex);
            }
        }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000 | 0x00080000;
                return cp;
            }
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084) { message.Result = (IntPtr)(-1); return; }
            if (message.Msg == 0x0021) { message.Result = (IntPtr)3; return; }
            base.WndProc(ref message);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_caption)
            {
                using var fill = new SolidBrush(Color.FromArgb(28, 31, 37));
                e.Graphics.FillRectangle(fill, ClientRectangle);
                using var pen = new Pen(FrameColor, 2);
                e.Graphics.DrawRectangle(pen, 1, 1, Math.Max(0, Width - 3), Math.Max(0, Height - 3));
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(10, 6, Math.Max(0, Width - 20), Height - 12),
                    Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
            else
            {
                using var pen = new Pen(FrameColor, 4);
                e.Graphics.DrawRectangle(pen, 2, 2, Math.Max(0, Width - 5), Math.Max(0, Height - 5));
            }
        }
    }

    private delegate IntPtr MouseHookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct MouseHookData { public Win32SharedNative.PointNative Point; public uint MouseData, Flags, Time; public UIntPtr ExtraInfo; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, MouseHookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, ref ModifierCleanseInput pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ModifierCleanseInput
    {
        public uint Type;
        public ModifierCleanseUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct ModifierCleanseUnion
    {
        [FieldOffset(0)] public ModifierCleanseKeyboard Ki;
        [FieldOffset(0)] private ModifierCleanseMousePad _mouseSizePad;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ModifierCleanseKeyboard
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModifierCleanseMousePad
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    internal static ModifierCleanseInput BuildModifierCleanseVkD8() => new()
    {
        Type = 1, // INPUT_KEYBOARD
        U = new ModifierCleanseUnion
        {
            Ki = new ModifierCleanseKeyboard
            {
                Vk = 0xD8, // Atanmamış VK (LibreAutomate kalıbı: AltGr/Alt bırakılınca menü/dil değişimini bastırır)
                Flags = 0x0002 // KEYEVENTF_KEYUP
            }
        }
    };

    private static void SendModifierCleanseVkD8()
    {
        try
        {
            var input = BuildModifierCleanseVkD8();
            if (SendInput(1, ref input, Marshal.SizeOf<ModifierCleanseInput>()) == 0)
                MacroTrace.Limited("pick", "modifier-cleanse-failed", "Could not send VK 0xD8 modifier-cleanse input.", new { error = Marshal.GetLastWin32Error() });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("pick", "modifier-cleanse-error", "VK 0xD8 modifier-cleanse call failed.", error: ex);
        }
    }
}
