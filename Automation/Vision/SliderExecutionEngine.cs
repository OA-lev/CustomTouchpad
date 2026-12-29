#nullable enable
using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

public interface ISliderUiaBridge
{
    bool TryReadRange(SliderTargetSpec spec, IntPtr hwnd, out double min, out double max, out double current, out Rectangle bounds);
    bool TryWriteRange(SliderTargetSpec spec, IntPtr hwnd, double value);
    bool TryGetBounds(SliderTargetSpec spec, IntPtr hwnd, out Rectangle bounds);
}

public interface ISliderPointerBridge
{
    Point GetCursor();
    void Move(Point screenPoint, Rectangle virtualDesktop);
    void LeftDown();
    void LeftUp();
    void Click(Point screenPoint, Rectangle virtualDesktop);
    void Wheel(Point screenPoint, Rectangle virtualDesktop, bool horizontal, int delta);
    Rectangle GetVirtualDesktop();
    bool GetWindowBounds(IntPtr hwnd, out Rectangle bounds);
    double GetWindowDpiScale(IntPtr hwnd);
    bool IsPointOnWindow(Point screenPoint, IntPtr hwnd);
    IntPtr GetForegroundWindow();
    IntPtr FindWindowForProcess(string processName);
}

public interface ISliderAnchorFinder
{
    bool TryFindTemplateCenter(string templateId, IntPtr hwnd, double minScore, out Point screenCenter);
}

public sealed class NativeSliderUiaBridge : ISliderUiaBridge
{
    public static NativeSliderUiaBridge Instance { get; } = new();

    public bool TryReadRange(SliderTargetSpec spec, IntPtr hwnd, out double min, out double max, out double current, out Rectangle bounds)
    {
        min = 0; max = 100; current = 50; bounds = Rectangle.Empty;
        if (spec.Uia == null || hwnd == IntPtr.Zero) return false;
        try
        {
            using var automation = new UIA3Automation();
            var el = FindElement(automation, spec.Uia, hwnd);
            if (el == null) return false;
            try { bounds = el.BoundingRectangle; } catch { bounds = Rectangle.Empty; }
            var range = el.Patterns.RangeValue.PatternOrDefault;
            if (range == null) return false;
            min = range.Minimum.Value;
            max = range.Maximum.Value;
            current = range.Value.Value;
            return double.IsFinite(min) && double.IsFinite(max) && max > min && double.IsFinite(current);
        }
        catch { return false; }
    }

    public bool TryWriteRange(SliderTargetSpec spec, IntPtr hwnd, double value)
    {
        if (spec.Uia == null || hwnd == IntPtr.Zero || !double.IsFinite(value)) return false;
        try
        {
            using var automation = new UIA3Automation();
            var el = FindElement(automation, spec.Uia, hwnd);
            var range = el?.Patterns.RangeValue.PatternOrDefault;
            if (range == null || range.IsReadOnly.Value) return false;
            double clamped = Math.Clamp(value, range.Minimum.Value, range.Maximum.Value);
            range.SetValue(clamped);
            return true;
        }
        catch { return false; }
    }

    public bool TryGetBounds(SliderTargetSpec spec, IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (spec.Uia == null || hwnd == IntPtr.Zero) return false;
        try
        {
            using var automation = new UIA3Automation();
            var el = FindElement(automation, spec.Uia, hwnd);
            if (el == null) return false;
            try { if (el.IsOffscreen) return false; }
            catch (FlaUI.Core.Exceptions.PropertyNotSupportedException) { }
            bounds = el.BoundingRectangle;
            return bounds.Width >= 8 && bounds.Height >= 4;
        }
        catch { return false; }
    }

    private static AutomationElement? FindElement(UIA3Automation automation, UiaSliderLocator locator, IntPtr hwnd)
    {
        var root = automation.FromHandle(hwnd);
        if (root == null) return null;
        var cf = automation.ConditionFactory;
        var conds = new System.Collections.Generic.List<ConditionBase>(3);
        if (!string.IsNullOrWhiteSpace(locator.AutomationId))
            conds.Add(cf.ByAutomationId(locator.AutomationId));
        if (!string.IsNullOrWhiteSpace(locator.Name))
            conds.Add(cf.ByName(locator.Name));
        if (Enum.TryParse<ControlType>(locator.ControlType, true, out var ct))
            conds.Add(cf.ByControlType(ct));
        if (conds.Count == 0) return null;
        ConditionBase combined = conds.Count == 1 ? conds[0] : new AndCondition(conds.ToArray());
        var found = root.FindFirstDescendant(combined);
        if (found != null) return found;
        if (!string.IsNullOrWhiteSpace(locator.AutomationId))
            return root.FindFirstDescendant(cf.ByAutomationId(locator.AutomationId));
        if (!string.IsNullOrWhiteSpace(locator.Name))
            return root.FindFirstDescendant(cf.ByName(locator.Name));
        return null;
    }
}

public sealed class NativeSliderPointerBridge : ISliderPointerBridge
{
    public static NativeSliderPointerBridge Instance { get; } = new();

    public Point GetCursor() => VisualNative.Cursor();

    public void Move(Point screenPoint, Rectangle virtualDesktop) => VisualNative.Move(screenPoint, virtualDesktop);

    public void LeftDown() => VisualNative.Button("Left", true);

    public void LeftUp() => VisualNative.Button("Left", false);

    public void Click(Point screenPoint, Rectangle virtualDesktop)
    {
        VisualNative.Move(screenPoint, virtualDesktop);
        Thread.Sleep(25);
        VisualNative.Button("Left", true);
        Thread.Sleep(20);
        VisualNative.Button("Left", false);
        Thread.Sleep(25);
    }

    public void Wheel(Point screenPoint, Rectangle virtualDesktop, bool horizontal, int delta)
    {
        VisualNative.Move(screenPoint, virtualDesktop);
        Thread.Sleep(20);
        VisualNative.Wheel(horizontal, delta);
        Thread.Sleep(25);
    }

    public Rectangle GetVirtualDesktop() => SystemInformation.VirtualScreen;

    public bool GetWindowBounds(IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (hwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    public double GetWindowDpiScale(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 1.0;
        try
        {
            uint dpi = VisualNative.GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }

    public bool IsPointOnWindow(Point screenPoint, IntPtr hwnd)
        => hwnd == IntPtr.Zero || VisualNative.ExactRootOrOwnedPopup(screenPoint, hwnd.ToInt64());

    public IntPtr GetForegroundWindow() => Win32SharedNative.GetForegroundWindow();

    public IntPtr FindWindowForProcess(string processName)
    {
        string norm = SliderTargetStore.NormalizeProcessName(processName);
        if (norm.Length == 0) return IntPtr.Zero;
        IntPtr fg = Win32SharedNative.GetForegroundWindow();
        if (fg != IntPtr.Zero && MatchesProcess(fg, norm))
            return fg;
        try
        {
            foreach (var p in Process.GetProcessesByName(norm))
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero)
                        return p.MainWindowHandle;
                }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    private static bool MatchesProcess(IntPtr hwnd, string normName)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            using var proc = Process.GetProcessById((int)pid);
            return string.Equals(proc.ProcessName, normName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}

public sealed class NativeSliderAnchorFinder : ISliderAnchorFinder
{
    public static NativeSliderAnchorFinder Instance { get; } = new();

    public bool TryFindTemplateCenter(string templateId, IntPtr hwnd, double minScore, out Point screenCenter)
    {
        screenCenter = Point.Empty;
        if (string.IsNullOrWhiteSpace(templateId)) return false;
        var res = ImageMacroEngine.Current.FindOnce(templateId, hwnd == IntPtr.Zero ? null : hwnd);
        if (!res.Found || res.Match == null || res.Match.Score < minScore)
            return false;
        var b = res.Match.ScreenBounds;
        screenCenter = new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
        return true;
    }
}

/// <summary>
/// 3 kademeli çubuk/kaydırıcı çalıştırıcı:
/// 1) WASAPI / UIA RangeValue (45 ms geri okuma ile sessiz yutma tespiti)
/// 2) UIA kutusu veya otomatik NCC çapa + güncel DPI ölçeği ile fiziksel tık / tekerlek
/// 3) Gizli HUD uyandırma noktası (HoverWake) veya güvenli iptal ("BarBulunamadı")
/// </summary>
public sealed class SliderExecutionEngine
{
    private readonly ISliderUiaBridge _uia;
    private readonly ISliderPointerBridge _pointer;
    private readonly ISliderAnchorFinder _anchors;
    private readonly Func<SliderTargetStore> _storeFactory;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly Func<string, int, bool, CancellationToken, SliderExecutionResult>? _wasapiHandler;

    public static SliderExecutionEngine Default { get; } = new(
        NativeSliderUiaBridge.Instance,
        NativeSliderPointerBridge.Instance,
        NativeSliderAnchorFinder.Instance,
        SliderTargetStore.DefaultStore);

    internal static SliderExecutionEngine Current { get; set; } = Default;

    public SliderExecutionEngine(
        ISliderUiaBridge uia,
        ISliderPointerBridge pointer,
        ISliderAnchorFinder anchors,
        Func<SliderTargetStore> storeFactory,
        Func<int, CancellationToken, Task>? delayAsync = null,
        Func<string, int, bool, CancellationToken, SliderExecutionResult>? wasapiHandler = null)
    {
        _uia = uia ?? throw new ArgumentNullException(nameof(uia));
        _pointer = pointer ?? throw new ArgumentNullException(nameof(pointer));
        _anchors = anchors ?? throw new ArgumentNullException(nameof(anchors));
        _storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
        _delayAsync = delayAsync ?? ((ms, t) => Task.Delay(ms, t));
        _wasapiHandler = wasapiHandler;
    }

    internal static IDisposable UseForTests(SliderExecutionEngine engine)
    {
        var prev = Current;
        Current = engine;
        return new ScopeReset(prev);
    }

    private sealed class ScopeReset(SliderExecutionEngine prev) : IDisposable
    {
        public void Dispose() => Current = prev;
    }

    internal static async Task<string[]> ResolveWasapiProcessNamesAsync(
        string? processName,
        CancellationToken token,
        Func<string?, CancellationToken, Task<string?>>? gsmtcAppIdResolver = null)
    {
        if (!KnownMediaAppMatcher.IsAutoTarget(processName))
            return KnownMediaAppMatcher.ResolveCoreAudioProcessNames(processName);

        string? appId = null;
        try
        {
            if (gsmtcAppIdResolver != null)
                appId = await gsmtcAppIdResolver(processName, token).ConfigureAwait(false);
            else
                appId = (await MediaSessionResolver.ResolveAsync(processName, token).ConfigureAwait(false))?.SourceAppUserModelId;
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return KnownMediaAppMatcher.ResolveCoreAudioProcessNames(processName, appId);
    }

    internal static string[] ResolveWasapiProcessNamesSync(string? processName, string? resolvedGsmtcAppId = null)
        => KnownMediaAppMatcher.ResolveCoreAudioProcessNames(processName, resolvedGsmtcAppId);

    internal static IntPtr ResolveTargetWindow(ISliderPointerBridge pointer, string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)
            || string.Equals(processName.Trim(), "foreground", StringComparison.OrdinalIgnoreCase)
            || KnownMediaAppMatcher.IsAutoTarget(processName))
            return pointer.GetForegroundWindow();
        return pointer.FindWindowForProcess(processName);
    }

    internal static bool IsPinnedProcess(string? processName)
        => !string.IsNullOrWhiteSpace(processName)
           && !string.Equals(processName.Trim(), "foreground", StringComparison.OrdinalIgnoreCase)
           && !KnownMediaAppMatcher.IsAutoTarget(processName);

    internal static double ComputeRangeTolerance(double min, double max, double smallChange = 0.0)
    {
        double span = Math.Abs(max - min);
        if (span <= 0 || !double.IsFinite(span)) return 1e-4;
        double relTol = span * 0.02;
        double stepTol = smallChange > 0 && double.IsFinite(smallChange)
            ? Math.Min(smallChange * 0.55, span * 0.15)
            : 0.0;
        return Math.Max(1e-4, Math.Max(relTol, stepTol));
    }

    public async Task<SliderExecutionResult> ExecuteAsync(
        SliderTargetSpec spec,
        SliderActionMode mode,
        double valueOrDeltaPercent,
        bool restoreCursor,
        bool allowBlindFallback,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(spec);
        token.ThrowIfCancellationRequested();

        // #40: Relative zero change must not move cursor, click, or emit wheel events.
        if (mode == SliderActionMode.AdjustRelative && Math.Abs(valueOrDeltaPercent) < 1e-6)
            return new SliderExecutionResult(true, "Göreli değişim %0; giriş gönderilmedi.", null, false);

        // Kademe 1A: WASAPI uygulama sesi
        if (spec.PreferredBackend == SliderBackendHint.WasapiAppVolume)
        {
            bool isRel = mode == SliderActionMode.AdjustRelative;
            int val = (int)Math.Round(isRel ? Math.Clamp(valueOrDeltaPercent, -100, 100) : Math.Clamp(valueOrDeltaPercent, 0, 100));
            if (_wasapiHandler != null)
                return _wasapiHandler(spec.ProcessName, val, isRel, token);
            string[] names = await ResolveWasapiProcessNamesAsync(spec.ProcessName, token).ConfigureAwait(false);
            var res = MediaSystemProvider.ApplyAppVolumeToProcesses(names, val, isRel, token);
            return new SliderExecutionResult(res.Status == AutomationStatus.Verified, res.Message, isRel ? null : val, false);
        }

        // #45: Fixed target process must never fall back to an unrelated foreground window.
        IntPtr hwnd = ResolveTargetWindow(_pointer, spec.ProcessName);
        if (IsPinnedProcess(spec.ProcessName) && hwnd == IntPtr.Zero)
            return new SliderExecutionResult(false, $"BarBulunamadı: hedef uygulama ('{spec.ProcessName}') penceresi bulunamadı.", null, false);

        bool uiaMarkedBroken = false;

        // Kademe 1B: UIA RangeValue doğrudan okuma/yazma + geri-okuma doğrulaması (#37)
        if (spec.Uia != null && !spec.Uia.IsNeighborAnchor && !spec.UiaWriteBroken && hwnd != IntPtr.Zero)
        {
            if (_uia.TryReadRange(spec, hwnd, out double min, out double max, out double current, out _) && max > min)
            {
                double targetVal = mode == SliderActionMode.AdjustRelative
                    ? Math.Clamp(current + (max - min) * (valueOrDeltaPercent / 100.0), min, max)
                    : min + (max - min) * (Math.Clamp(valueOrDeltaPercent, 0, 100) / 100.0);

                if (_uia.TryWriteRange(spec, hwnd, targetVal))
                {
                    double tol = ComputeRangeTolerance(min, max);
                    if (!spec.UiaWriteVerified)
                    {
                        await _delayAsync(45, token).ConfigureAwait(false);
                        bool okRead = _uia.TryReadRange(spec, hwnd, out double rMin, out double rMax, out double after, out _) && rMax > rMin;
                        if (okRead && Math.Abs(after - targetVal) <= tol)
                        {
                            _storeFactory().UpdateWriteHealth(spec.Id, verified: true, broken: false);
                            double actualPct = (after - rMin) / (rMax - rMin) * 100.0;
                            return new SliderExecutionResult(true, $"Çubuk %{actualPct:0} düzeyine getirildi.", actualPct, false);
                        }

                        // Chromium / Electron sessizce yuttu -> kırık işaretle ve Kademe 2'ye düş
                        _storeFactory().UpdateWriteHealth(spec.Id, verified: false, broken: true);
                        uiaMarkedBroken = true;
                    }
                    else
                    {
                        // Do not trust prior verification forever; read back without auto-retrying physically.
                        bool okRead = _uia.TryReadRange(spec, hwnd, out double rMin, out double rMax, out double after, out _) && rMax > rMin;
                        if (okRead && Math.Abs(after - targetVal) <= tol)
                        {
                            double actualPct = (after - rMin) / (rMax - rMin) * 100.0;
                            return new SliderExecutionResult(true, $"Çubuk %{actualPct:0} düzeyine getirildi.", actualPct, false);
                        }
                        return new SliderExecutionResult(false, "UIA yazımı geri okumada doğrulanamadı.", null, false);
                    }
                }
            }
        }

        // Kademe 2 + Kademe 3: Konum çöz (+ gerekirse HoverWake) ve fiziksel girdi
        var desktop = _pointer.GetVirtualDesktop();
        Point savedCursor = _pointer.GetCursor();

        if (!TryResolveEndpoints(spec, hwnd, allowBlindFallback, out Point p0, out Point p1, out string resolveSource))
        {
            if (spec.HoverWake != null && hwnd != IntPtr.Zero && _pointer.GetWindowBounds(hwnd, out var wb))
            {
                double dpi = _pointer.GetWindowDpiScale(hwnd);
                Point wakePt = SliderAnchorExtractor.PointFromEdgeDip(wb, spec.HoverWake.Edge, spec.HoverWake.PointDxDip, spec.HoverWake.PointDyDip, dpi);
                if (_pointer.IsPointOnWindow(wakePt, hwnd))
                {
                    _pointer.Move(wakePt, desktop);
                    await _delayAsync(25, token).ConfigureAwait(false);
                    _pointer.Move(new Point(wakePt.X + 2, wakePt.Y), desktop);
                    int maxWait = Math.Clamp(spec.HoverWake.MaxWaitMs, 25, 1000);
                    int waited = 0;
                    bool foundAfterWake = false;
                    while (waited < maxWait)
                    {
                        await _delayAsync(25, token).ConfigureAwait(false);
                        waited += 25;
                        if (TryResolveEndpoints(spec, hwnd, allowBlindFallback: false, out p0, out p1, out resolveSource))
                        {
                            foundAfterWake = true;
                            break;
                        }
                    }
                    if (!foundAfterWake && !TryResolveEndpoints(spec, hwnd, allowBlindFallback, out p0, out p1, out resolveSource))
                    {
                        if (restoreCursor) _pointer.Move(savedCursor, desktop);
                        return new SliderExecutionResult(false, "BarBulunamadı: çubuk uyandırıldıktan sonra da ekranda doğrulanamadı.", null, false, uiaMarkedBroken);
                    }
                }
                else
                {
                    return new SliderExecutionResult(false, "BarBulunamadı: uyandırma noktası başka bir pencerenin altında örtülü.", null, false, uiaMarkedBroken);
                }
            }
            else
            {
                return new SliderExecutionResult(false, "BarBulunamadı: çubuk ekranda doğrulanamadı.", null, false, uiaMarkedBroken);
            }
        }

        Point mid = new((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
        if (hwnd != IntPtr.Zero && !_pointer.IsPointOnWindow(mid, hwnd))
        {
            if (restoreCursor) _pointer.Move(savedCursor, desktop);
            return new SliderExecutionResult(false, "BarBulunamadı: hedef pencere başka bir pencerenin altında örtülü.", null, false, uiaMarkedBroken);
        }

        if (mode == SliderActionMode.SetAbsolute)
        {
            double t = Math.Clamp(valueOrDeltaPercent / 100.0, 0.0, 1.0);
            Point targetPt = Lerp(p0, p1, t);
            if (hwnd != IntPtr.Zero && !_pointer.IsPointOnWindow(targetPt, hwnd))
            {
                if (restoreCursor) _pointer.Move(savedCursor, desktop);
                return new SliderExecutionResult(false, "BarBulunamadı: hedef nokta örtülü.", null, false, uiaMarkedBroken);
            }
            _pointer.Click(targetPt, desktop);
            if (restoreCursor) _pointer.Move(savedCursor, desktop);
            return new SliderExecutionResult(true, $"Çubuk %{t * 100:0} konumuna tıklandı ({resolveSource}).", t * 100.0, true, uiaMarkedBroken);
        }

        // AdjustRelative: Önce salt-okunur bile olsa UIA değerini okumayı dene
        if (spec.Uia != null && hwnd != IntPtr.Zero && _uia.TryReadRange(spec, hwnd, out double rmin, out double rmax, out double rcur, out _))
        {
            double currentPct = (rcur - rmin) / (rmax - rmin) * 100.0;
            double nextPct = Math.Clamp(currentPct + valueOrDeltaPercent, 0.0, 100.0);
            Point targetPt = Lerp(p0, p1, nextPct / 100.0);
            if (!_pointer.IsPointOnWindow(targetPt, hwnd))
            {
                if (restoreCursor) _pointer.Move(savedCursor, desktop);
                return new SliderExecutionResult(false, "BarBulunamadı: hedef nokta örtülü.", null, false, uiaMarkedBroken);
            }
            _pointer.Click(targetPt, desktop);
            if (restoreCursor) _pointer.Move(savedCursor, desktop);
            return new SliderExecutionResult(true, $"Çubuk %{currentPct:0} → %{nextPct:0} ayarlandı ({resolveSource}).", nextPct, true, uiaMarkedBroken);
        }

        // UIA değeri okunamıyorsa çubuk üzerinde fare tekerleği ile göreli kaydır
        int steps = Math.Max(1, (int)Math.Round(Math.Abs(valueOrDeltaPercent) / 5.0));
        int sign = valueOrDeltaPercent >= 0 ? 1 : -1;
        int wheelDelta = sign * steps * 120;
        bool horizontal = spec.Orientation == SliderOrientation.Horizontal;
        _pointer.Wheel(mid, desktop, horizontal, wheelDelta);
        if (restoreCursor) _pointer.Move(savedCursor, desktop);
        return new SliderExecutionResult(true, $"Çubuk üzerinde {valueOrDeltaPercent:+0;-0;0}% için kaydırma gönderildi ({resolveSource}).", null, true, uiaMarkedBroken);
    }

    public bool TryResolveEndpoints(
        SliderTargetSpec spec,
        IntPtr hwnd,
        bool allowBlindFallback,
        out Point p0,
        out Point p1,
        out string source)
    {
        p0 = Point.Empty;
        p1 = Point.Empty;
        source = "";

        double dpi = hwnd != IntPtr.Zero ? _pointer.GetWindowDpiScale(hwnd) : 1.0;
        if (dpi <= 0 || !double.IsFinite(dpi)) dpi = 1.0;

        // (a) UIA kutusu
        if (spec.Uia != null && hwnd != IntPtr.Zero && _uia.TryGetBounds(spec, hwnd, out var ub))
        {
            if (!spec.Uia.IsNeighborAnchor)
            {
                int inset = (int)Math.Round(spec.Uia.ThumbInsetDip * dpi);
                if (spec.Orientation == SliderOrientation.Horizontal)
                {
                    int cy = ub.Top + ub.Height / 2;
                    p0 = new Point(ub.Left + Math.Min(inset, ub.Width / 4), cy);
                    p1 = new Point(ub.Right - Math.Min(inset, ub.Width / 4), cy);
                }
                else
                {
                    int cx = ub.Left + ub.Width / 2;
                    p0 = new Point(cx, ub.Bottom - Math.Min(inset, ub.Height / 4));
                    p1 = new Point(cx, ub.Top + Math.Min(inset, ub.Height / 4));
                }
                source = "UIA";
                return true;
            }
            else
            {
                p0 = new Point(
                    (int)Math.Round(ub.Left + spec.Uia.OffsetStartXDip * dpi),
                    (int)Math.Round(ub.Top + spec.Uia.OffsetStartYDip * dpi));
                p1 = new Point(
                    (int)Math.Round(ub.Left + spec.Uia.OffsetEndXDip * dpi),
                    (int)Math.Round(ub.Top + spec.Uia.OffsetEndYDip * dpi));
                source = "UIA-çapa";
                return true;
            }
        }

        // (b) Otomatik görsel çapa (NCC) + güncel DPI
        if (spec.VisualTrack != null)
        {
            var vt = spec.VisualTrack;
            if (_anchors.TryFindTemplateCenter(vt.StartAnchorTemplateId, hwnd, vt.MinNccScore, out Point startAnchor))
            {
                p0 = new Point(
                    (int)Math.Round(startAnchor.X + vt.StartOffsetXDip * dpi),
                    (int)Math.Round(startAnchor.Y + vt.StartOffsetYDip * dpi));

                if (!string.IsNullOrWhiteSpace(vt.EndAnchorTemplateId))
                {
                    // #38: Two-anchor track must fail this path if the required second anchor is missing.
                    if (_anchors.TryFindTemplateCenter(vt.EndAnchorTemplateId, hwnd, vt.MinNccScore, out Point endAnchor))
                    {
                        p1 = new Point(
                            (int)Math.Round(endAnchor.X + vt.EndOffsetXDip * dpi),
                            (int)Math.Round(endAnchor.Y + vt.EndOffsetYDip * dpi));
                        source = "Çapa";
                        return true;
                    }
                }
                else
                {
                    p1 = new Point(
                        (int)Math.Round(startAnchor.X + vt.EndOffsetXDip * dpi),
                        (int)Math.Round(startAnchor.Y + vt.EndOffsetYDip * dpi));
                    source = "Çapa";
                    return true;
                }
            }
        }

        // (c) Yalnız açık izin verildiyse kenar-hizalı DIP yedeği
        if (allowBlindFallback && hwnd != IntPtr.Zero && _pointer.GetWindowBounds(hwnd, out var wb))
        {
            var ef = spec.EdgeFallback;
            p0 = SliderAnchorExtractor.PointFromEdgeDip(wb, ef.Edge, ef.StartDxDip, ef.StartDyDip, dpi);
            p1 = SliderAnchorExtractor.PointFromEdgeDip(wb, ef.Edge, ef.EndDxDip, ef.EndDyDip, dpi);
            source = "Pencere konumu";
            return true;
        }

        return false;
    }

    internal static Point Lerp(Point a, Point b, double t)
    {
        double c = Math.Clamp(t, 0.0, 1.0);
        return new Point(
            (int)Math.Round(a.X + (b.X - a.X) * c),
            (int)Math.Round(a.Y + (b.Y - a.Y) * c));
    }
}
