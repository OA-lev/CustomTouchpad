using System.Diagnostics;
using System.Runtime.InteropServices;
namespace CustomTouchpad;

internal readonly record struct GhostWindowSnapshot(bool Applied, bool WasLayered, uint OldKey, byte OldAlpha, uint OldFlags);

internal interface IWindowsRunNative
{
    IntPtr Foreground { get; }
    bool Valid(WindowsWindowTarget target);
    bool Iconic(IntPtr window);
    bool Related(IntPtr target, IntPtr foreground);
    void RestoreBehind(IntPtr window);
    void Minimize(IntPtr window);
    bool ReturnFocus(IntPtr window, Func<bool> mayContinue);
    bool TrySetGhostAlpha(IntPtr window, out GhostWindowSnapshot saved) { saved = default; return false; }
    void RestoreGhostAlpha(IntPtr window, GhostWindowSnapshot saved) { }
    IntPtr GetPreviousZOrderWindow(IntPtr window) => IntPtr.Zero;
    void RestoreZOrderBehind(IntPtr window, IntPtr prevWindow) { }
    bool IsUserDragging() => false;
    void Sleep(int ms) { }
    bool TryGetCursorPos(out int x, out int y) { x = 0; y = 0; return false; }
    void SetCursorPos(int x, int y) { }
}

// One owner for an entire run, including menu chains and exceptional exits.
internal sealed class WindowsRunWindowState : IDisposable
{
    private readonly record struct TrackedTarget(WindowsWindowTarget Target, bool Minimized, bool WasForeground, IntPtr PrevZOrder, GhostWindowSnapshot Ghost);

    private readonly IWindowsRunNative _native;
    private readonly bool _enabled;
    private readonly bool _ghostForeground;
    private readonly IntPtr _before;
    private readonly bool _hasSavedCursor;
    private readonly int _savedCursorX, _savedCursorY;
    private readonly Dictionary<IntPtr, TrackedTarget> _targets = new();
    private readonly object _sync = new();
    private readonly System.Threading.Timer? _watch;
    private bool _userChanged, _menuOpen, _disposed, _hasChromiumTarget, _cursorMovedByMacro;
    private long _lastActionTickMs;

    internal static bool HasVisualOrOcrStep(AutomationMacroDefinition definition)
    {
        if (definition?.Steps == null) return false;
        foreach (var step in definition.Steps)
        {
            if (step.Skip) continue;
            if (step.Visual != null) return true;
            if (step.Element?.Windows?.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback })
                return true;
            if (step.Kind == WindowsStepKind.SystemCommand
                && SystemCommandCall.TryParse(step.Text, out var call, out _)
                && (call.Id.StartsWith("image.", StringComparison.OrdinalIgnoreCase)
                    || call.Id.StartsWith("screen.", StringComparison.OrdinalIgnoreCase)
                    || call.Id.StartsWith("screenshot.", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    internal WindowsRunWindowState(bool enabled, IWindowsRunNative? native = null, bool monitor = true, bool ghostForeground = false)
    {
        _enabled = enabled; _ghostForeground = ghostForeground; _native = native ?? new Native();
        _before = enabled ? _native.Foreground : IntPtr.Zero;
        if (enabled) _hasSavedCursor = _native.TryGetCursorPos(out _savedCursorX, out _savedCursorY);
        if (enabled && monitor) _watch = new(_ => Observe(), null, 20, 20);
    }
    internal void Track(WindowsWindowTarget? target)
    {
        if (!_enabled || target == null) return;
        lock (_sync) {
            if (ChromiumAccessibility.Applies(target.ClassName) || WebReadinessProbe.IsChromiumApp(target))
                _hasChromiumTarget = true;
            var handle = (IntPtr)target.Handle;
            if (!_targets.ContainsKey(handle) && _native.Valid(target))
            {
                bool minimized = _native.Iconic(handle);
                bool wasForeground = _before != IntPtr.Zero && _native.Related(handle, _before);
                IntPtr prevZ = _native.GetPreviousZOrderWindow(handle);
                _targets.Add(handle, new(target, minimized, wasForeground, prevZ, default));
            }
        }
    }
    internal void WaitHumanYield(CancellationToken token, int maxWaitMs = 250)
    {
        if (maxWaitMs <= 0 || !_native.IsUserDragging()) return;
        var sw = Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            _native.Sleep(15);
        } while (sw.ElapsedMilliseconds < maxWaitMs && _native.IsUserDragging());
        MacroTrace.Info("window", "human-yield", "Kullanıcı fare sürüklemesi bitti veya zaman aşımına ulaştı.", new { waitedMs = sw.ElapsedMilliseconds });
    }
    internal void PrepareGhostForeground(WindowsWindowTarget? target)
    {
        if (!_enabled || !_ghostForeground || target == null) return;
        Track(target);
        lock (_sync)
        {
            var handle = (IntPtr)target.Handle;
            if (_targets.TryGetValue(handle, out var entry) && !entry.WasForeground && !entry.Ghost.Applied && _native.Valid(entry.Target))
            {
                if (_native.TrySetGhostAlpha(handle, out var saved) && saved.Applied)
                {
                    _targets[handle] = entry with { Ghost = saved };
                    MacroTrace.Info("window", "ghost-foreground.apply", "Hedef pencere hayalet modda görünmez yapıldı.");
                }
            }
        }
    }
    private bool IsTarget(IntPtr window) => _targets.Keys.Any(t => _native.Related(t, window));
    private void ObserveCore()
    {
        var now = _native.Foreground;
        if (now != IntPtr.Zero && now != _before && !IsTarget(now)) _userChanged = true;
    }
    internal void Observe() { lock (_sync) { if (_enabled && !_disposed) ObserveCore(); } }
    internal static int RestoreSettleDelayMs(bool isChromium) => isChromium ? 550 : 300;
    internal void EnsureRestored(AutomationTarget target, CancellationToken token)
    {
        if (!_enabled || target.Windows is not { } window) return;
        Track(window);
        bool isChromium;
        lock (_sync) {
            isChromium = _hasChromiumTarget;
            var handle = (IntPtr)window.Handle;
            if (!_targets.ContainsKey(handle) || !_native.Valid(window) || !_native.Iconic(handle)) return;
            _native.RestoreBehind(handle);
            MacroTrace.Info("window", "restore-minimized", "Simge durumundaki hedef odak verilmeden arkaya açıldı.");
        }
        if (token.WaitHandle.WaitOne(RestoreSettleDelayMs(isChromium))) token.ThrowIfCancellationRequested();
    }
    internal void Outcome(AutomationStep step, AutomationActionResult outcome)
    {
        if (!_enabled) return;
        lock (_sync) {
            ObserveCore();
            if (outcome.Sent || outcome.Status is AutomationStatus.Verified or AutomationStatus.Dispatched)
            {
                _lastActionTickMs = Environment.TickCount64;
                if (outcome.Method == WindowsActionMethod.ElementCenterClick)
                    _cursorMovedByMacro = true;
            }
            if (step.Kind is WindowsStepKind.Expand or WindowsStepKind.ContextMenu || outcome.Method == WindowsActionMethod.Expand) {
                if (outcome.Sent || outcome.Status is AutomationStatus.Verified or AutomationStatus.Dispatched) _menuOpen = true;
            } else if (outcome.Status is AutomationStatus.Verified or AutomationStatus.Dispatched
                && (outcome.Sent || step.Kind is WindowsStepKind.Collapse or WindowsStepKind.WaitForNewWindow)) _menuOpen = false;
        }
    }
    private void RestoreAllGhostAlphas()
    {
        foreach (var pair in _targets)
        {
            if (pair.Value.Ghost.Applied)
            {
                try { _native.RestoreGhostAlpha(pair.Key, pair.Value.Ghost); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Warn("window", "ghost-alpha.restore-failed", "Hedef pencere saydamlığı geri yüklenemedi.", new { hwnd = $"0x{pair.Key.ToInt64():X}" }, ex);
                }
            }
        }
    }
    public void Dispose()
    {
        lock (_sync) {
            if (_disposed) return;
            _disposed = true; _watch?.Dispose();
            if (!_enabled) return;
            try
            {
                ObserveCore();
                if (_userChanged || _menuOpen) {
                    MacroTrace.Info("window", "run-state.skipped", _menuOpen
                        ? "Son işlem menüyü açık bıraktı; menü kapanmasın diye odak ve simge durumu iade edilmedi."
                        : "Koşu sırasında ön plan başka pencereye geçti; odak ve simge durumuna dokunulmadı.");
                    return;
                }
                if (_hasChromiumTarget && _lastActionTickMs > 0)
                {
                    long elapsed = Environment.TickCount64 - _lastActionTickMs;
                    if (elapsed >= 0 && elapsed < 30)
                        _native.Sleep((int)Math.Clamp(30 - elapsed, 1, 35));
                }
                if (_cursorMovedByMacro && _hasSavedCursor)
                    _native.SetCursorPos(_savedCursorX, _savedCursorY);
                if (_before != IntPtr.Zero && _native.Foreground != _before && IsTarget(_native.Foreground)) {
                    bool restored = _native.ReturnFocus(_before, () => IsTarget(_native.Foreground));
                    MacroTrace.Info("window", "run-focus.return", "Koşu başlangıcındaki odağın iadesi.", new { restored });
                }
                // Recheck after focus restoration. Never minimize over an intervening unrelated foreground.
                var now = _native.Foreground;
                if (now != IntPtr.Zero && now != _before && !IsTarget(now)) return;
                foreach (var pair in _targets) {
                    if (pair.Value.Minimized && _native.Valid(pair.Value.Target) && !_native.Iconic(pair.Key)) {
                        _native.Minimize(pair.Key);
                        MacroTrace.Info("window", "minimize-again", "Hedef koşu başlangıcındaki simge durumuna döndürüldü.");
                    } else if (_ghostForeground && !pair.Value.WasForeground && _native.Valid(pair.Value.Target) && !_native.Iconic(pair.Key)) {
                        _native.RestoreZOrderBehind(pair.Key, pair.Value.PrevZOrder);
                        MacroTrace.Info("window", "zorder-restore", "Hedef koşu başlangıcındaki arka Z-sırasına döndürüldü.");
                    }
                }
            }
            finally
            {
                RestoreAllGhostAlphas();
            }
        }
    }
    internal static IntPtr CurrentForeground() => new Native().Foreground;
    internal static bool IsIconicWindow(IntPtr window) => new Native().Iconic(window);
    internal static bool IsRelatedWindow(IntPtr target, IntPtr foreground) => new Native().Related(target, foreground);
    internal static void SendWindowBehindOrMinimize(IntPtr target, IntPtr foreground, bool wasMinimized)
    {
        var n = new Native();
        if (wasMinimized) n.Minimize(target);
        else n.RestoreZOrderBehind(target, foreground);
    }
    internal static bool ReturnForeground(IntPtr previous, Func<bool> mayContinue) => new Native().ReturnFocus(previous, mayContinue);
    private sealed class Native : IWindowsRunNative
    {
        private const int GwlExStyle = -20;
        private const long WsExLayered = 0x00080000L;
        private const uint LwaAlpha = 0x02;
        private const uint GwHwndPrev = 3;

        public IntPtr Foreground => Win32SharedNative.GetForegroundWindow();
        public bool Valid(WindowsWindowTarget target) {
            var h = (IntPtr)target.Handle;
            if (!Win32SharedNative.IsWindow(h)) return false;
            Win32SharedNative.GetWindowThreadProcessId(h, out uint pid);
            if (pid != target.ProcessId) return false;
            try { using var p = Process.GetProcessById((int)pid); return p.StartTime.ToUniversalTime().Ticks == target.ProcessStartTicks; } catch { return false; }
        }
        public bool Iconic(IntPtr window) => Win32SharedNative.IsIconic(window);
        public bool Related(IntPtr target, IntPtr foreground) {
            if (foreground == IntPtr.Zero) return false;
            var root = Win32SharedNative.GetAncestor(foreground, 2);
            var seen = new HashSet<IntPtr>();
            for (int i = 0; root != IntPtr.Zero && i < 16 && seen.Add(root); i++) {
                if (root == target || IsChild(target, root)) return true;
                root = Win32SharedNative.GetWindow(root, 4);
                if (root != IntPtr.Zero) root = Win32SharedNative.GetAncestor(root, 2);
            }
            return false;
        }
        public void RestoreBehind(IntPtr window) {
            Win32SharedNative.ShowWindow(window, 4);
            SetWindowPos(window, (IntPtr)1, 0, 0, 0, 0, 0x0013);
        }
        public void Minimize(IntPtr window) => Win32SharedNative.ShowWindow(window, 7);
        public bool TrySetGhostAlpha(IntPtr window, out GhostWindowSnapshot saved)
        {
            saved = default;
            if (!Win32SharedNative.IsWindow(window)) return false;
            long exStyle = GetExStyle(window);
            bool wasLayered = (exStyle & WsExLayered) != 0;
            uint oldKey = 0, oldFlags = 0;
            byte oldAlpha = 255;
            if (wasLayered)
                GetLayeredWindowAttributes(window, out oldKey, out oldAlpha, out oldFlags);
            else
            {
                SetExStyle(window, exStyle | WsExLayered);
                if ((GetExStyle(window) & WsExLayered) == 0)
                    return false;
            }
            if (!SetLayeredWindowAttributes(window, 0, 1, LwaAlpha))
            {
                if (!wasLayered) SetExStyle(window, exStyle);
                return false;
            }
            saved = new(true, wasLayered, oldKey, oldAlpha, oldFlags);
            return true;
        }
        public void RestoreGhostAlpha(IntPtr window, GhostWindowSnapshot saved)
        {
            if (!saved.Applied || !Win32SharedNative.IsWindow(window)) return;
            if (saved.WasLayered)
            {
                SetLayeredWindowAttributes(window, saved.OldKey, saved.OldAlpha, saved.OldFlags != 0 ? saved.OldFlags : LwaAlpha);
            }
            else
            {
                SetLayeredWindowAttributes(window, 0, 255, LwaAlpha);
                long exStyle = GetExStyle(window);
                if ((exStyle & WsExLayered) != 0)
                    SetExStyle(window, exStyle & ~WsExLayered);
            }
        }
        public IntPtr GetPreviousZOrderWindow(IntPtr window) => Win32SharedNative.IsWindow(window) ? Win32SharedNative.GetWindow(window, GwHwndPrev) : IntPtr.Zero;
        public void RestoreZOrderBehind(IntPtr window, IntPtr prevWindow)
        {
            if (!Win32SharedNative.IsWindow(window)) return;
            IntPtr after = (prevWindow != IntPtr.Zero && Win32SharedNative.IsWindow(prevWindow) && prevWindow != window) ? prevWindow : (IntPtr)1;
            SetWindowPos(window, after, 0, 0, 0, 0, 0x0013);
        }
        private static bool IsResponsive(IntPtr window)
            => window != IntPtr.Zero && SendMessageTimeout(window, 0x0000, IntPtr.Zero, IntPtr.Zero, 0x0002, 40, out _) != IntPtr.Zero;
        public bool IsUserDragging()
            => (Win32SharedNative.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32SharedNative.GetAsyncKeyState(0x02) & 0x8000) != 0;
        public void Sleep(int ms) { if (ms > 0) Thread.Sleep(ms); }
        public bool TryGetCursorPos(out int x, out int y)
        {
            if (Win32SharedNative.GetCursorPos(out var pt)) { x = pt.X; y = pt.Y; return true; }
            x = 0; y = 0; return false;
        }
        public void SetCursorPos(int x, int y) => Win32SharedNative.SetCursorPos(x, y);
        public bool ReturnFocus(IntPtr window, Func<bool> mayContinue) {
            if (!Win32SharedNative.IsWindow(window)) return false;
            for (int i = 0; i < 15; i++) {
                IntPtr fgWindow = Foreground;
                if (fgWindow == window) return true;
                if (!mayContinue()) return false;
                uint me = Win32SharedNative.GetCurrentThreadId(), fg = Win32SharedNative.GetWindowThreadProcessId(fgWindow, out _), to = Win32SharedNative.GetWindowThreadProcessId(window, out _);
                bool fgOk = IsResponsive(fgWindow), toOk = IsResponsive(window);
                bool a = fgOk && me != fg && AttachThreadInput(me, fg, true), b = fgOk && toOk && fg != to && AttachThreadInput(fg, to, true);
                try { if (!mayContinue()) return false; BringWindowToTop(window); SetForegroundWindow(window); }
                finally { if (b) AttachThreadInput(fg, to, false); if (a) AttachThreadInput(me, fg, false); }
                if (Foreground == window) return true;
                Thread.Sleep(30);
            }
            return false;
        }
        private static long GetExStyle(IntPtr window)
            => Win32SharedNative.GetWindowLongPtrCompat(window, GwlExStyle);
        private static void SetExStyle(IntPtr window, long value)
            => Win32SharedNative.SetWindowLongPtrCompat(window, GwlExStyle, value);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint colorKey, out byte alpha, out uint flags);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
    }
}
