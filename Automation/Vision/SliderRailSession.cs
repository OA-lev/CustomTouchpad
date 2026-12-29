#nullable enable
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace CustomTouchpad;

public enum SliderRailPhase
{
    Idle,
    Priming,
    Active,
    Releasing
}

/// <summary>
/// Touchpad kenar rayından kayıtlı uygulama çubuğuna tek oturumlu canlı köprü.
/// HID iş parçacığından yalnız PushDelta çağrılır; UIA/SendInput tüketici zamanlayıcıda
/// hız sınırlı (PointerDrag/WASAPI ~60 Hz, UIA ~20 Hz inFlight kilitli) çalışır.
/// 300 ms paket gelmezse, Esc basılırsa veya ön plan penceresi değişirse sol tık güvenle bırakılır.
/// </summary>
public sealed class SliderRailSession : IDisposable
{
    public const int PointerIntervalMs = 16;
    public const int UiaIntervalMs = 50;
    public const int WatchdogTimeoutMs = 300;
    public const int ForegroundGraceMs = 200;
    public const int ReleaseDampingMs = 70;
    public const double DeadzonePercent = 0.3;
    public const int SessionMemoryTtlMs = 3000;

    private readonly ISliderUiaBridge _uia;
    private readonly ISliderPointerBridge _pointer;
    private readonly ISliderAnchorFinder _anchors;
    private readonly Func<SliderTargetStore> _storeFactory;
    private readonly Func<long> _clockMs;
    private readonly Func<bool> _isEscPressed;
    private readonly Action<string, int, bool, CancellationToken>? _wasapiWriter;
    private readonly Func<string, int?>? _wasapiReader;

    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, (double Percent, long TickMs)> _recentPercent = new(StringComparer.Ordinal);
    private System.Threading.Timer? _timer;

    private SliderRailPhase _phase = SliderRailPhase.Idle;
    private SliderBackendHint _activeBackend = SliderBackendHint.PointerDrag;
    private SliderTargetSpec? _spec;
    private IntPtr _hwnd;
    private Rectangle _desktop;
    private Rectangle _windowBoundsAtStart;
    private Point _savedCursor;
    private Point _p0;
    private Point _p1;
    private Point _lastSentCursor;
    private double _sensitivity = 1.0;
    private bool _restoreCursor = true;
    private bool _pointerDown;
    private bool _uiaInFlight;
    private bool _uiaCheckedOnce;
    private double _currentPercent = 50.0;
    private double _lastSentPercent = -1000.0;
    private double _pendingDelta;
    private long _lastPacketTick;
    private long _releaseAtTick;
    private long _sessionStartTick;
    private bool _seenTargetForeground;

    public SliderRailPhase Phase { get { lock (_sync) return _phase; } }
    public double CurrentPercent { get { lock (_sync) return _currentPercent; } }
    public bool IsPointerDown { get { lock (_sync) return _pointerDown; } }

    public event Action<string, int, bool>? ProgressChanged;
    public event Action<string>? SessionEnded;

    public SliderRailSession()
        : this(
            NativeSliderUiaBridge.Instance,
            NativeSliderPointerBridge.Instance,
            NativeSliderAnchorFinder.Instance,
            SliderTargetStore.DefaultStore,
            () => Environment.TickCount64,
            DefaultIsEscPressed,
            null,
            null)
    {
    }

    public SliderRailSession(
        ISliderUiaBridge uia,
        ISliderPointerBridge pointer,
        ISliderAnchorFinder anchors,
        Func<SliderTargetStore> storeFactory,
        Func<long> clockMs,
        Func<bool> isEscPressed,
        Action<string, int, bool, CancellationToken>? wasapiWriter = null,
        Func<string, int?>? wasapiReader = null)
    {
        _uia = uia ?? throw new ArgumentNullException(nameof(uia));
        _pointer = pointer ?? throw new ArgumentNullException(nameof(pointer));
        _anchors = anchors ?? throw new ArgumentNullException(nameof(anchors));
        _storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
        _clockMs = clockMs ?? (() => Environment.TickCount64);
        _isEscPressed = isEscPressed ?? (() => false);
        _wasapiWriter = wasapiWriter;
        _wasapiReader = wasapiReader;
    }

    public bool Begin(SliderTargetSpec spec, double sensitivity = 1.0, bool restoreCursor = true, bool autoTimer = true)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ForceRelease();

        // #45: Fixed target process must never fall back to an unrelated foreground window.
        IntPtr hwnd = SliderExecutionEngine.ResolveTargetWindow(_pointer, spec.ProcessName);
        if (spec.PreferredBackend != SliderBackendHint.WasapiAppVolume
            && SliderExecutionEngine.IsPinnedProcess(spec.ProcessName)
            && hwnd == IntPtr.Zero)
        {
            SessionEnded?.Invoke($"BarBulunamadı: hedef uygulama ('{spec.ProcessName}') bulunamadı.");
            return false;
        }

        var desktop = _pointer.GetVirtualDesktop();
        Point savedCursor = _pointer.GetCursor();
        long now = _clockMs();

        SliderBackendHint backend;
        double t0Pct = 50.0;
        Point p0 = Point.Empty;
        Point p1 = Point.Empty;
        bool pointerDown = false;
        Rectangle windowBoundsAtStart = Rectangle.Empty;

        if (spec.PreferredBackend == SliderBackendHint.WasapiAppVolume)
        {
            backend = SliderBackendHint.WasapiAppVolume;
            t0Pct = ReadWasapiPercent(spec.ProcessName) ?? LookupRecentPercent(spec.Id, now) ?? 50.0;
        }
        else if (spec.Uia != null && !spec.Uia.IsNeighborAnchor && !spec.UiaWriteBroken && hwnd != IntPtr.Zero
                 && _uia.TryReadRange(spec, hwnd, out double min, out double max, out double cur, out _))
        {
            backend = SliderBackendHint.UiaRangeValue;
            t0Pct = Math.Clamp((cur - min) / (max - min) * 100.0, 0.0, 100.0);
        }
        else
        {
            backend = SliderBackendHint.PointerDrag;
            var engine = new SliderExecutionEngine(_uia, _pointer, _anchors, _storeFactory);
            if (!engine.TryResolveEndpoints(spec, hwnd, allowBlindFallback: false, out p0, out p1, out _))
            {
                if (!TryWakeAndResolve(engine, spec, hwnd, desktop, out p0, out p1))
                {
                    if (restoreCursor) _pointer.Move(savedCursor, desktop);
                    SessionEnded?.Invoke("BarBulunamadı: slider could not be verified on screen.");
                    return false;
                }
            }

            Point mid = new((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
            if (hwnd != IntPtr.Zero && !_pointer.IsPointOnWindow(mid, hwnd))
            {
                SessionEnded?.Invoke("BarBulunamadı: target window is covered.");
                return false;
            }

            if (spec.Uia != null && hwnd != IntPtr.Zero && _uia.TryReadRange(spec, hwnd, out double rmin, out double rmax, out double rcur, out _))
                t0Pct = Math.Clamp((rcur - rmin) / (rmax - rmin) * 100.0, 0.0, 100.0);
            else
                t0Pct = LookupRecentPercent(spec.Id, now) ?? 50.0;

            Point startPt = SliderExecutionEngine.Lerp(p0, p1, t0Pct / 100.0);
            // #46: Verify the actual press point is uncovered, not just the midpoint.
            if (hwnd != IntPtr.Zero && !_pointer.IsPointOnWindow(startPt, hwnd))
            {
                SessionEnded?.Invoke("BarBulunamadı: slider start point is covered.");
                return false;
            }
            if (hwnd != IntPtr.Zero)
                _pointer.GetWindowBounds(hwnd, out windowBoundsAtStart);
            _pointer.Move(startPt, desktop);
            if (_pointer is NativeSliderPointerBridge) Thread.Sleep(20);
            _pointer.LeftDown();
            pointerDown = true;
            _lastSentCursor = startPt;
        }

        lock (_sync)
        {
            _spec = spec;
            _hwnd = hwnd;
            _desktop = desktop;
            _windowBoundsAtStart = windowBoundsAtStart;
            _savedCursor = savedCursor;
            _p0 = p0;
            _p1 = p1;
            _sensitivity = double.IsFinite(sensitivity) && sensitivity > 0 ? sensitivity : 1.0;
            _restoreCursor = restoreCursor;
            _activeBackend = backend;
            _pointerDown = pointerDown;
            _uiaInFlight = false;
            _uiaCheckedOnce = spec.UiaWriteVerified;
            _currentPercent = t0Pct;
            _lastSentPercent = t0Pct;
            _pendingDelta = 0.0;
            _lastPacketTick = now;
            _releaseAtTick = 0;
            _sessionStartTick = now;
            _seenTargetForeground = hwnd != IntPtr.Zero && _pointer.GetForegroundWindow() == hwnd;
            _phase = SliderRailPhase.Active;
        }

        ProgressChanged?.Invoke(spec.Name, (int)Math.Round(t0Pct), backend == SliderBackendHint.PointerDrag);

        if (autoTimer)
        {
            int interval = backend == SliderBackendHint.UiaRangeValue ? UiaIntervalMs : PointerIntervalMs;
            _timer = new System.Threading.Timer(_ => Tick(), null, interval, interval);
        }
        return true;
    }

    public void PushDelta(double deltaPercent)
    {
        if (!double.IsFinite(deltaPercent)) return;
        lock (_sync)
        {
            if (_phase != SliderRailPhase.Active) return;
            _pendingDelta += deltaPercent * _sensitivity;
            _lastPacketTick = _clockMs();
        }
    }

    public void End()
    {
        bool shouldImmediateRelease = false;
        SliderTargetSpec? flushSpec = null;
        SliderBackendHint flushBackend = SliderBackendHint.PointerDrag;
        IntPtr flushHwnd = IntPtr.Zero;
        Rectangle flushDesktop = Rectangle.Empty;
        Rectangle flushStartBounds = Rectangle.Empty;
        Point flushP0 = Point.Empty;
        Point flushP1 = Point.Empty;
        double flushNextPct = 0.0;
        double flushLastPct = 0.0;
        bool hasFlush = false;
        bool escDown = _isEscPressed();

        lock (_sync)
        {
            if (_phase is SliderRailPhase.Idle or SliderRailPhase.Releasing)
                return;

            // #39: On normal release (not Esc/ForceRelease), flush remaining pending delta once.
            if (!escDown && _phase == SliderRailPhase.Active && Math.Abs(_pendingDelta) >= 1e-6 && _spec != null
                && !(_activeBackend == SliderBackendHint.UiaRangeValue && _uiaInFlight))
            {
                double delta = _pendingDelta;
                _pendingDelta = 0.0;
                double nextPct = Math.Clamp(_currentPercent + delta, 0.0, 100.0);
                double lastPct = _lastSentPercent;
                _currentPercent = nextPct;
                if (Math.Abs(nextPct - lastPct) >= DeadzonePercent)
                {
                    hasFlush = true;
                    flushSpec = _spec;
                    flushBackend = _activeBackend;
                    flushHwnd = _hwnd;
                    flushDesktop = _desktop;
                    flushStartBounds = _windowBoundsAtStart;
                    flushP0 = _p0;
                    flushP1 = _p1;
                    flushNextPct = nextPct;
                    flushLastPct = lastPct;
                    if (flushBackend == SliderBackendHint.UiaRangeValue)
                        _uiaInFlight = true;
                }
            }

            if (_activeBackend == SliderBackendHint.PointerDrag)
            {
                _phase = SliderRailPhase.Releasing;
                _releaseAtTick = _clockMs() + ReleaseDampingMs;
            }
            else
            {
                shouldImmediateRelease = true;
            }
        }

        if (hasFlush && flushSpec != null)
        {
            if (flushBackend == SliderBackendHint.WasapiAppVolume)
            {
                int targetInt = (int)Math.Round(flushNextPct);
                if (targetInt != (int)Math.Round(flushLastPct))
                {
                    if (_wasapiWriter != null)
                        _wasapiWriter(flushSpec.ProcessName, targetInt, false, CancellationToken.None);
                    else
                        MediaSystemProvider.ApplyAppVolumeToProcesses(
                            SliderExecutionEngine.ResolveWasapiProcessNamesSync(flushSpec.ProcessName),
                            targetInt,
                            isRelativeDelta: false,
                            CancellationToken.None);
                    lock (_sync) _lastSentPercent = targetInt;
                    ProgressChanged?.Invoke(flushSpec.Name, targetInt, false);
                }
            }
            else if (flushBackend == SliderBackendHint.PointerDrag)
            {
                bool boundsOk = flushHwnd == IntPtr.Zero
                    || flushStartBounds == Rectangle.Empty
                    || (_pointer.GetWindowBounds(flushHwnd, out var curBounds) && curBounds == flushStartBounds);
                Point targetPt = SliderExecutionEngine.Lerp(flushP0, flushP1, flushNextPct / 100.0);
                if (boundsOk && (flushHwnd == IntPtr.Zero || _pointer.IsPointOnWindow(targetPt, flushHwnd)))
                {
                    _pointer.Move(targetPt, flushDesktop);
                    lock (_sync)
                    {
                        _lastSentCursor = targetPt;
                        _lastSentPercent = flushNextPct;
                    }
                    ProgressChanged?.Invoke(flushSpec.Name, (int)Math.Round(flushNextPct), true);
                }
            }
            else
            {
                try
                {
                    if (_uia.TryReadRange(flushSpec, flushHwnd, out double min, out double max, out _, out _) && max > min)
                    {
                        double targetVal = min + (max - min) * (flushNextPct / 100.0);
                        if (_uia.TryWriteRange(flushSpec, flushHwnd, targetVal))
                        {
                            lock (_sync) _lastSentPercent = flushNextPct;
                            ProgressChanged?.Invoke(flushSpec.Name, (int)Math.Round(flushNextPct), false);
                        }
                    }
                }
                finally
                {
                    lock (_sync) _uiaInFlight = false;
                }
            }
        }

        if (shouldImmediateRelease)
            ForceRelease();
    }

    public void ForceRelease()
    {
        System.Threading.Timer? timerToDispose;
        bool needLeftUp = false;
        bool needRestore = false;
        Point savedCursor = Point.Empty;
        Rectangle desktop = Rectangle.Empty;
        string? specId = null;
        double finalPct = 50.0;
        bool wasActive = false;

        lock (_sync)
        {
            timerToDispose = _timer;
            _timer = null;
            if (_phase != SliderRailPhase.Idle)
            {
                wasActive = true;
                needLeftUp = _pointerDown;
                _pointerDown = false;
                needRestore = _restoreCursor && _activeBackend == SliderBackendHint.PointerDrag;
                savedCursor = _savedCursor;
                desktop = _desktop;
                specId = _spec?.Id;
                finalPct = _currentPercent;
                _phase = SliderRailPhase.Idle;
                _spec = null;
                _windowBoundsAtStart = Rectangle.Empty;
                _pendingDelta = 0.0;
                _uiaInFlight = false;
            }
        }

        timerToDispose?.Dispose();

        if (needLeftUp)
        {
            try { _pointer.LeftUp(); } catch { }
            if (needRestore && _pointer is NativeSliderPointerBridge) Thread.Sleep(20);
        }
        if (needRestore)
        {
            try { _pointer.Move(savedCursor, desktop); } catch { }
        }
        if (specId != null)
            _recentPercent[specId] = (finalPct, _clockMs());
        if (wasActive)
            SessionEnded?.Invoke("");
    }

    /// <summary>
    /// Testler ve dahili zamanlayıcı tarafından çağrılan tek tüketici adımı.
    /// </summary>
    internal void Tick()
    {
        long now = _clockMs();
        SliderTargetSpec? spec;
        SliderBackendHint backend;
        IntPtr hwnd;
        Rectangle desktop;
        Point p0, p1, lastCursor;
        double nextPct, lastPct;
        bool checkUiaHealth;

        lock (_sync)
        {
            if (_phase == SliderRailPhase.Idle)
                return;

            // Watchdog: Esc, ön plan değişimi veya 300 ms paketsiz kalma
            if (_isEscPressed())
            {
                // lock dışında ForceRelease çağır
                goto ReleaseNow;
            }
            if (_activeBackend == SliderBackendHint.PointerDrag && _hwnd != IntPtr.Zero)
            {
                IntPtr fg = _pointer.GetForegroundWindow();
                if (fg == _hwnd)
                    _seenTargetForeground = true;
                else if (fg != IntPtr.Zero && (_seenTargetForeground || now - _sessionStartTick >= ForegroundGraceMs))
                    goto ReleaseNow;
                // #46: Release safely if the target window moved or resized during drag.
                if (_windowBoundsAtStart != Rectangle.Empty
                    && _pointer.GetWindowBounds(_hwnd, out var curBounds)
                    && curBounds != _windowBoundsAtStart)
                    goto ReleaseNow;
            }
            if (_phase == SliderRailPhase.Releasing)
            {
                if (now >= _releaseAtTick)
                    goto ReleaseNow;
                return;
            }
            if (now - _lastPacketTick >= WatchdogTimeoutMs)
                goto ReleaseNow;

            if (_activeBackend == SliderBackendHint.UiaRangeValue && _uiaInFlight)
                return;

            double delta = _pendingDelta;
            _pendingDelta = 0.0;
            if (Math.Abs(delta) < 1e-6)
                return;

            _currentPercent = Math.Clamp(_currentPercent + delta, 0.0, 100.0);
            nextPct = _currentPercent;
            lastPct = _lastSentPercent;
            if (Math.Abs(nextPct - lastPct) < DeadzonePercent)
                return;

            spec = _spec;
            backend = _activeBackend;
            hwnd = _hwnd;
            desktop = _desktop;
            p0 = _p0;
            p1 = _p1;
            lastCursor = _lastSentCursor;
            checkUiaHealth = !_uiaCheckedOnce;
            if (backend == SliderBackendHint.UiaRangeValue)
                _uiaInFlight = true;
        }

        if (spec == null) return;

        if (backend == SliderBackendHint.WasapiAppVolume)
        {
            int targetInt = (int)Math.Round(nextPct);
            if (targetInt != (int)Math.Round(lastPct))
            {
                if (_wasapiWriter != null)
                    _wasapiWriter(spec.ProcessName, targetInt, false, CancellationToken.None);
                else
                    MediaSystemProvider.ApplyAppVolumeToProcesses(
                        SliderExecutionEngine.ResolveWasapiProcessNamesSync(spec.ProcessName),
                        targetInt,
                        isRelativeDelta: false,
                        CancellationToken.None);
                lock (_sync) _lastSentPercent = targetInt;
                ProgressChanged?.Invoke(spec.Name, targetInt, false);
            }
            return;
        }

        if (backend == SliderBackendHint.PointerDrag)
        {
            Point targetPt = SliderExecutionEngine.Lerp(p0, p1, nextPct / 100.0);
            if (Math.Abs(targetPt.X - lastCursor.X) < 1 && Math.Abs(targetPt.Y - lastCursor.Y) < 1)
                return;
            // #46: Abort safely before moving if the target point is now covered.
            if (hwnd != IntPtr.Zero && !_pointer.IsPointOnWindow(targetPt, hwnd))
            {
                ForceRelease();
                return;
            }
            _pointer.Move(targetPt, desktop);
            lock (_sync)
            {
                _lastSentCursor = targetPt;
                _lastSentPercent = nextPct;
            }
            ProgressChanged?.Invoke(spec.Name, (int)Math.Round(nextPct), true);
            return;
        }

        // UIA RangeValue (inFlight korumalı)
        try
        {
            if (_uia.TryReadRange(spec, hwnd, out double min, out double max, out _, out _) && max > min)
            {
                double targetVal = min + (max - min) * (nextPct / 100.0);
                bool wrote = _uia.TryWriteRange(spec, hwnd, targetVal);
                if (wrote && checkUiaHealth)
                {
                    Thread.Sleep(35);
                    bool readOk = _uia.TryReadRange(spec, hwnd, out _, out _, out double after, out _);
                    double tol = SliderExecutionEngine.ComputeRangeTolerance(min, max);
                    if (readOk && Math.Abs(after - targetVal) <= tol)
                    {
                        _storeFactory().UpdateWriteHealth(spec.Id, verified: true, broken: false);
                        lock (_sync) _uiaCheckedOnce = true;
                    }
                    else
                    {
                        _storeFactory().UpdateWriteHealth(spec.Id, verified: false, broken: true);
                        lock (_sync) _uiaCheckedOnce = true;
                    }
                }
                lock (_sync) _lastSentPercent = nextPct;
                ProgressChanged?.Invoke(spec.Name, (int)Math.Round(nextPct), false);
            }
        }
        finally
        {
            lock (_sync) _uiaInFlight = false;
        }
        return;

    ReleaseNow:
        ForceRelease();
    }

    private bool TryWakeAndResolve(
        SliderExecutionEngine engine,
        SliderTargetSpec spec,
        IntPtr hwnd,
        Rectangle desktop,
        out Point p0,
        out Point p1)
    {
        p0 = Point.Empty;
        p1 = Point.Empty;
        if (spec.HoverWake == null || hwnd == IntPtr.Zero || !_pointer.GetWindowBounds(hwnd, out var wb))
            return false;

        double dpi = _pointer.GetWindowDpiScale(hwnd);
        Point wakePt = SliderAnchorExtractor.PointFromEdgeDip(wb, spec.HoverWake.Edge, spec.HoverWake.PointDxDip, spec.HoverWake.PointDyDip, dpi);
        if (!_pointer.IsPointOnWindow(wakePt, hwnd))
            return false;

        _pointer.Move(wakePt, desktop);
        Thread.Sleep(25);
        _pointer.Move(new Point(wakePt.X + 2, wakePt.Y), desktop);

        int maxWait = Math.Clamp(spec.HoverWake.MaxWaitMs, 25, 1000);
        int waited = 0;
        while (waited < maxWait)
        {
            Thread.Sleep(25);
            waited += 25;
            if (engine.TryResolveEndpoints(spec, hwnd, allowBlindFallback: false, out p0, out p1, out _))
                return true;
        }
        return false;
    }

    private double? ReadWasapiPercent(string processName)
    {
        if (_wasapiReader != null)
            return _wasapiReader(processName);
        string[] names = SliderExecutionEngine.ResolveWasapiProcessNamesSync(processName);
        if (MediaSystemProvider.TryReadAppVolume(names, out float scalar, out _))
            return Math.Clamp(scalar * 100.0, 0.0, 100.0);
        return null;
    }

    private double? LookupRecentPercent(string id, long nowMs)
    {
        if (_recentPercent.TryGetValue(id, out var entry) && nowMs - entry.TickMs <= SessionMemoryTtlMs)
            return entry.Percent;
        return null;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool DefaultIsEscPressed() => (GetAsyncKeyState(0x1B) & 0x8000) != 0;

    public void Dispose() => ForceRelease();
}
