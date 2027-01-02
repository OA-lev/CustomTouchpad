using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

public interface IImagePointerInput
{
    void Click(Point screenPoint, Rectangle virtualDesktop, string clickType);
    void Hover(Point screenPoint, Rectangle virtualDesktop, int jigglePx, bool restoreCursor) { }
    void Scroll(Point? screenPoint, Rectangle virtualDesktop, bool horizontal, int wheelDelta) { }
}

/// <summary>Dispatches clicks via SendInput across the virtual desktop, including negative multi-monitor coordinates.</summary>
public sealed class NativeImagePointerInput : IImagePointerInput
{
    public void Click(Point screenPoint, Rectangle virtualDesktop, string clickType)
    {
        VisualNative.Move(screenPoint, virtualDesktop);
        string norm = (clickType ?? "Sol").Trim();
        if (norm.Equals("Sağ", StringComparison.OrdinalIgnoreCase) || norm.Equals("Right", StringComparison.OrdinalIgnoreCase))
        {
            VisualNative.Button("Right", true);
            VisualNative.Button("Right", false);
            return;
        }

        int count = norm.Equals("Çift", StringComparison.OrdinalIgnoreCase) || norm.Equals("Double", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        for (int i = 0; i < count; i++)
        {
            VisualNative.Button("Left", true);
            VisualNative.Button("Left", false);
            if (i + 1 < count)
                Thread.Sleep(45);
        }
    }

    public void Hover(Point screenPoint, Rectangle virtualDesktop, int jigglePx, bool restoreCursor)
    {
        Point saved = Cursor.Position;
        VisualNative.Move(screenPoint, virtualDesktop);
        Point lastPlaced = screenPoint;
        if (jigglePx > 0)
        {
            Thread.Sleep(35);
            var jiggled = new Point(
                Math.Clamp(screenPoint.X + jigglePx, virtualDesktop.Left, Math.Max(virtualDesktop.Left, virtualDesktop.Right - 1)),
                screenPoint.Y);
            VisualNative.Move(jiggled, virtualDesktop);
            lastPlaced = jiggled;
        }
        if (restoreCursor)
        {
            Thread.Sleep(180);
            Point now = Cursor.Position;
            if (Math.Abs(now.X - lastPlaced.X) <= 12 && Math.Abs(now.Y - lastPlaced.Y) <= 12)
                VisualNative.Move(saved, virtualDesktop);
        }
    }

    public void Scroll(Point? screenPoint, Rectangle virtualDesktop, bool horizontal, int wheelDelta)
    {
        if (screenPoint.HasValue)
        {
            VisualNative.Move(screenPoint.Value, virtualDesktop);
            Thread.Sleep(20);
        }
        VisualNative.Wheel(horizontal, wheelDelta);
    }
}

public sealed class ImageMacroEngine
{
    private readonly IScreenCaptureProvider _capture;
    private readonly Func<ImageTemplateStore> _storeFactory;
    private readonly IImagePointerInput _input;
    private readonly ImageTemplateMatcher _matcher;
    private readonly Func<IntPtr> _getForegroundWindow;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly Func<Rectangle> _getVirtualDesktop;
    private readonly Func<IntPtr, bool> _isWindowObstructed;
    private readonly Func<IntPtr, WindowGeometrySnapshot?, (bool Changed, string Message)>? _windowRecovery;
    private readonly Func<Point, IntPtr, bool> _isPointOnTargetWindow;
    private readonly Func<IntPtr, GameGuardDecision> _gameGuardCheck;
    private readonly ConcurrentDictionary<string, Point> _lastKnownLocal = new(StringComparer.Ordinal);

    public static ImageMacroEngine Default { get; } = new(
        new GdiScreenCaptureProvider(),
        () => new ImageTemplateStore(ImageTemplateStore.DefaultRootForSettings(AyarlarYoneticisi.DosyaYolu)),
        new NativeImagePointerInput(),
        windowRecovery: WindowGeometryInspector.TryRecoverWindow,
        isPointOnTargetWindow: (pt, hwnd) => hwnd == IntPtr.Zero || VisualNative.ExactRootOrOwnedPopup(pt, hwnd.ToInt64()));

    internal static ImageMacroEngine Current { get; set; } = Default;

    public ImageMacroEngine(
        IScreenCaptureProvider capture,
        Func<ImageTemplateStore> storeFactory,
        IImagePointerInput input,
        ImageTemplateMatcher? matcher = null,
        Func<IntPtr>? getForegroundWindow = null,
        Func<int, CancellationToken, Task>? delayAsync = null,
        Func<Rectangle>? getVirtualDesktop = null,
        Func<IntPtr, bool>? isWindowObstructed = null,
        Func<IntPtr, WindowGeometrySnapshot?, (bool Changed, string Message)>? windowRecovery = null,
        Func<Point, IntPtr, bool>? isPointOnTargetWindow = null,
        Func<IntPtr, GameGuardDecision>? gameGuardCheck = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _matcher = matcher ?? new ImageTemplateMatcher();
        _getForegroundWindow = getForegroundWindow ?? GetForegroundWindowNative;
        _delayAsync = delayAsync ?? ((ms, t) => Task.Delay(ms, t));
        _getVirtualDesktop = getVirtualDesktop ?? (() => SystemInformation.VirtualScreen);
        _isWindowObstructed = isWindowObstructed ?? DefaultIsWindowObstructed;
        _windowRecovery = windowRecovery;
        _isPointOnTargetWindow = isPointOnTargetWindow ?? ((_, _) => true);
        _gameGuardCheck = gameGuardCheck ?? (hwnd => GameGuard.CheckWindow(hwnd != IntPtr.Zero ? hwnd.ToInt64() : Win32SharedNative.GetForegroundWindow().ToInt64()));
    }

    internal static int ComputeAdaptivePollDelayMs(long elapsedMs, int boundedTimeoutMs)
    {
        if (boundedTimeoutMs <= 5000) return 60;
        if (elapsedMs < 3_000) return 100;
        if (elapsedMs < 30_000) return 350;
        if (elapsedMs < 180_000) return 750;
        return 1200;
    }

    internal IScreenCaptureProvider CaptureProvider => _capture;
    internal ImageTemplateStore GetStore() => _storeFactory();

    internal static IDisposable UseForTests(ImageMacroEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var previous = Current;
        Current = engine;
        return new ScopeReset(previous);
    }

    public CapturedFrame CaptureForTemplate(ImageTemplate template, IntPtr? explicitHwnd = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.SearchScope?.Mode == SearchScopeMode.VirtualDesktop)
            return _capture.CaptureVirtualDesktop();

        IntPtr hwnd = explicitHwnd ?? _getForegroundWindow();
        if (hwnd != IntPtr.Zero && _capture.TryGetWindowBounds(hwnd, out _))
            return _capture.CaptureWindow(hwnd);

        return _capture.CaptureVirtualDesktop();
    }

    public MatchDiagnosticResult FindOnce(string templateId, IntPtr? explicitHwnd = null, bool fallbackToVirtualDesktop = false)
    {
        if (string.IsNullOrWhiteSpace(templateId))
            return EmptyFail("Şablon kimliği boş.");

        var store = _storeFactory();
        var template = store.Get(templateId.Trim());
        if (template == null)
            return EmptyFail($"Şablon bulunamadı: {templateId}");

        var button = store.LoadButtonFrame(template.Id);
        var frame = CaptureForTemplate(template, explicitHwnd);
        Point? lastKnown = _lastKnownLocal.TryGetValue(template.Id, out var lk) ? lk : null;
        var result = _matcher.Find(frame, template, button, lastKnown);
        if (result.Found && result.Match != null)
        {
            _lastKnownLocal[template.Id] = result.Match.LocalBounds.Location;
            return result;
        }

        if (fallbackToVirtualDesktop && explicitHwnd == null && template.SearchScope?.Mode != SearchScopeMode.VirtualDesktop)
        {
            var desktopFrame = _capture.CaptureVirtualDesktop();
            var desktopTemplate = template with { SearchScope = new SearchScopePolicy { Mode = SearchScopeMode.VirtualDesktop } };
            var fallbackResult = _matcher.Find(desktopFrame, desktopTemplate, button, null);
            if (fallbackResult.Found && fallbackResult.Match != null)
            {
                _lastKnownLocal[template.Id] = fallbackResult.Match.LocalBounds.Location;
                return fallbackResult;
            }
        }

        return result;
    }

    public async Task<(bool Satisfied, MatchDiagnosticResult Last)> WaitForImageAsync(
        string templateId,
        bool waitUntilGone,
        int timeoutMs,
        int stableFramesRequired,
        CancellationToken token,
        IntPtr? explicitHwnd = null)
    {
        if (string.IsNullOrWhiteSpace(templateId))
            return (false, EmptyFail("Şablon kimliği boş."));

        var store = _storeFactory();
        var template = store.Get(templateId.Trim());
        if (template == null)
            return (false, EmptyFail($"Şablon bulunamadı: {templateId}"));

        var button = store.LoadButtonFrame(template.Id);
        int boundedTimeout = Math.Clamp(timeoutMs, 100, 3_600_000);
        int requiredFrames = Math.Max(1, stableFramesRequired);
        var sw = Stopwatch.StartNew();

        int consecutiveStable = 0;
        Point? previousClick = null;
        MatchDiagnosticResult? last = null;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (waitUntilGone && template.SearchScope?.Mode != SearchScopeMode.VirtualDesktop)
            {
                IntPtr targetHwnd = explicitHwnd ?? _getForegroundWindow();
                if (targetHwnd != IntPtr.Zero && _isWindowObstructed(targetHwnd))
                {
                    consecutiveStable = 0;
                    last = EmptyFail("Hedef pencere örtülü veya simge durumunda; bekleniyor.");
                    if (sw.ElapsedMilliseconds >= boundedTimeout)
                        break;
                    await _delayAsync(ComputeAdaptivePollDelayMs(sw.ElapsedMilliseconds, boundedTimeout), token).ConfigureAwait(false);
                    continue;
                }
            }
            var frame = CaptureForTemplate(template, explicitHwnd);
            Point? lastKnown = _lastKnownLocal.TryGetValue(template.Id, out var lk) ? lk : null;
            last = _matcher.Find(frame, template, button, lastKnown);

            if (!waitUntilGone)
            {
                if (last.Found && last.Match != null)
                {
                    _lastKnownLocal[template.Id] = last.Match.LocalBounds.Location;
                    bool stablePos = previousClick == null || (
                        Math.Abs(last.Match.ClickPoint.X - previousClick.Value.X) <= 2
                        && Math.Abs(last.Match.ClickPoint.Y - previousClick.Value.Y) <= 2);

                    if (stablePos)
                        consecutiveStable++;
                    else
                        consecutiveStable = 1;

                    previousClick = last.Match.ClickPoint;
                    if (consecutiveStable >= requiredFrames)
                        return (true, last);
                }
                else
                {
                    consecutiveStable = 0;
                    previousClick = null;
                }
            }
            else
            {
                if (!last.Found && last.Outcome == MatchOutcome.NotFound)
                {
                    consecutiveStable++;
                    if (consecutiveStable >= requiredFrames)
                    {
                        return (true, last with { Reason = "Görsel ekrandan kayboldu." });
                    }
                }
                else
                {
                    consecutiveStable = 0;
                }
            }

            if (sw.ElapsedMilliseconds >= boundedTimeout)
                break;

            await _delayAsync(ComputeAdaptivePollDelayMs(sw.ElapsedMilliseconds, boundedTimeout), token).ConfigureAwait(false);
        }

        string timeoutReason = waitUntilGone
            ? (last?.Outcome is MatchOutcome.Ambiguous or MatchOutcome.InvalidScope or MatchOutcome.InvalidTemplate
                ? $"Zaman aşımı ({boundedTimeout} ms): {last.Reason}"
                : $"Zaman aşımı ({boundedTimeout} ms): görsel ekrandan kaybolmadı.")
            : $"Zaman aşımı ({boundedTimeout} ms): {last?.Reason ?? "görsel bulunamadı."}";

        return (false, (last ?? EmptyFail(timeoutReason)) with { Reason = timeoutReason });
    }

    public async Task<AutomationActionResult> ScrollActiveWindowAsync(
        string direction,
        int amount,
        int stepDelayMs,
        CancellationToken token,
        IntPtr? explicitHwnd = null)
    {
        string dir = (direction ?? "Aşağı").Trim();
        bool horizontal;
        int sign;
        if (dir.Equals("Aşağı", StringComparison.OrdinalIgnoreCase) || dir.Equals("Down", StringComparison.OrdinalIgnoreCase))
        { horizontal = false; sign = -1; }
        else if (dir.Equals("Yukarı", StringComparison.OrdinalIgnoreCase) || dir.Equals("Up", StringComparison.OrdinalIgnoreCase))
        { horizontal = false; sign = 1; }
        else if (dir.Equals("Sağa", StringComparison.OrdinalIgnoreCase) || dir.Equals("Right", StringComparison.OrdinalIgnoreCase))
        { horizontal = true; sign = 1; }
        else if (dir.Equals("Sola", StringComparison.OrdinalIgnoreCase) || dir.Equals("Left", StringComparison.OrdinalIgnoreCase))
        { horizontal = true; sign = -1; }
        else
            return new AutomationActionResult(AutomationStatus.Unsupported, $"Geçersiz kaydırma yönü: {direction}");

        int clampedAmount = Math.Clamp(amount, 1, 50);
        int clampedDelay = Math.Clamp(stepDelayMs, 0, 1000);

        if (WindowGeometryInspector.IsFullscreenD3DGameActive())
            return new AutomationActionResult(AutomationStatus.Failed, "Tam ekran oyun algılandı; kaydırma yapılmadı.");

        IntPtr hwnd = explicitHwnd ?? _getForegroundWindow();
        var desktop = _getVirtualDesktop();
        Point? center = null;
        if (hwnd != IntPtr.Zero && _capture.TryGetWindowBounds(hwnd, out var bounds) && bounds.Width > 0 && bounds.Height > 0)
        {
            center = FindUncoveredScrollPoint(bounds, hwnd);
            if (center == null)
                return new AutomationActionResult(AutomationStatus.Failed, "Pencere başka bir pencere tarafından örtülü; kaydırılmadı.");
        }

        int remaining = clampedAmount;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int burst = Math.Min(3, remaining);
            _input.Scroll(center, desktop, horizontal, sign * burst * 120);
            remaining -= burst;
            if (remaining > 0 && clampedDelay > 0)
                await _delayAsync(clampedDelay, token).ConfigureAwait(false);
        }

        return new AutomationActionResult(AutomationStatus.Verified, $"Sayfa kaydırıldı ({dir} · {clampedAmount} adım).");
    }

    private Point? FindUncoveredScrollPoint(Rectangle bounds, IntPtr hwnd)
    {
        (double X, double Y)[] probes =
        {
            (0.50, 0.50),
            (0.50, 0.72),
            (0.25, 0.55),
            (0.75, 0.55),
            (0.25, 0.75),
            (0.75, 0.75),
            (0.50, 0.30)
        };
        int maxX = Math.Max(bounds.Left, bounds.Right - 1);
        int maxY = Math.Max(bounds.Top, bounds.Bottom - 1);
        foreach (var (rx, ry) in probes)
        {
            var pt = new Point(
                Math.Clamp(bounds.Left + (int)Math.Round(bounds.Width * rx), bounds.Left, maxX),
                Math.Clamp(bounds.Top + (int)Math.Round(bounds.Height * ry), bounds.Top, maxY));
            if (_isPointOnTargetWindow(pt, hwnd))
                return pt;
        }
        return null;
    }

    public async Task<(bool Satisfied, MatchDiagnosticResult Last)> FindWithRecoveryAsync(
        string templateId,
        int timeoutMs,
        int stableFramesRequired,
        string recoveryMode,
        CancellationToken token,
        IntPtr? explicitHwnd = null)
    {
        string mode = (recoveryMode ?? "Sadece pencereyi büyüt").Trim();
        bool doWindow = !mode.Equals("Kapalı", StringComparison.OrdinalIgnoreCase);
        bool doScroll = mode.StartsWith("Otomatik", StringComparison.OrdinalIgnoreCase);

        if (!doWindow)
            return await WaitForImageAsync(templateId, waitUntilGone: false, timeoutMs, stableFramesRequired, token, explicitHwnd).ConfigureAwait(false);

        var store = _storeFactory();
        var template = store.Get(templateId.Trim());
        if (template == null)
            return (false, EmptyFail($"Şablon bulunamadı: {templateId}"));

        int boundedTimeout = Math.Clamp(timeoutMs, 200, 3_600_000);
        if (template.SearchScope?.Mode == SearchScopeMode.VirtualDesktop)
        {
            MacroTrace.Info("vision", "recovery.skipped-virtual-desktop", "VirtualDesktop template skips window/scroll recovery and uses full timeout.", new { templateId = template.Id, timeoutMs = boundedTimeout });
            return await WaitForImageAsync(templateId, waitUntilGone: false, boundedTimeout, stableFramesRequired, token, explicitHwnd).ConfigureAwait(false);
        }
        var sw = Stopwatch.StartNew();

        // Phase 1: Try without touching the window
        int phase1Budget = Math.Min(boundedTimeout, 1500);
        var (ok1, last1) = await WaitForImageAsync(templateId, waitUntilGone: false, phase1Budget, stableFramesRequired, token, explicitHwnd).ConfigureAwait(false);
        if (ok1) return (true, last1);

        IntPtr hwnd = explicitHwnd ?? _getForegroundWindow();
        if (template.SearchScope?.Mode != SearchScopeMode.VirtualDesktop && _windowRecovery != null && hwnd != IntPtr.Zero)
        {
            // Phase 2: Safe window recovery (restore/maximize; never blind F11)
            var recorded = new WindowGeometrySnapshot(
                template.RecordedWindowState ?? AppWindowState.Normal,
                template.Geometry.CaptureWindowWidth,
                template.Geometry.CaptureWindowHeight,
                (int)Math.Round(template.Geometry.CaptureDpiScale * 96f),
                true);

            var (changed, _) = _windowRecovery(hwnd, recorded);
            if (changed)
            {
                await _delayAsync(180, token).ConfigureAwait(false);
                var prevSettle = CaptureForTemplate(template, explicitHwnd);
                int settleElapsed = 180;
                while (settleElapsed < 800)
                {
                    await _delayAsync(60, token).ConfigureAwait(false);
                    settleElapsed += 60;
                    var curSettle = CaptureForTemplate(template, explicitHwnd);
                    if (ScrollMotionAnalyzer.IsSettled(prevSettle, curSettle))
                        break;
                    prevSettle = curSettle;
                }

                int remainingAfterResize = Math.Max(200, boundedTimeout - (int)sw.ElapsedMilliseconds);
                var (ok2, last2) = await WaitForImageAsync(templateId, waitUntilGone: false, Math.Min(remainingAfterResize, 1500), stableFramesRequired, token, explicitHwnd).ConfigureAwait(false);
                if (ok2) return (true, last2);
                last1 = last2;
            }
        }

        // Phase 3: Auto-scroll recovery with multi-signal end-of-page detection
        if (doScroll && sw.ElapsedMilliseconds < boundedTimeout && template.SearchScope?.Mode != SearchScopeMode.VirtualDesktop)
        {
            if (WindowGeometryInspector.IsFullscreenD3DGameActive())
                return (false, last1);

            var desktop = _getVirtualDesktop();
            Point? center = null;
            if (hwnd != IntPtr.Zero && _capture.TryGetWindowBounds(hwnd, out var bounds) && bounds.Width > 0 && bounds.Height > 0)
            {
                var pt = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                if (!_isPointOnTargetWindow(pt, hwnd))
                    return (false, EmptyFail("Pencere başka bir pencere tarafından örtülü; kaydırarak arama yapılmadı."));
                center = pt;
            }

            var button = store.LoadButtonFrame(template.Id);
            const int maxSteps = 12;
            int stagnantCount = 0;

            for (int step = 0; step < maxSteps && sw.ElapsedMilliseconds < boundedTimeout; step++)
            {
                token.ThrowIfCancellationRequested();
                var before = CaptureForTemplate(template, explicitHwnd);
                _input.Scroll(center, desktop, horizontal: false, wheelDelta: -360);

                await _delayAsync(80, token).ConfigureAwait(false);
                var after = CaptureForTemplate(template, explicitHwnd);
                int waited = 80;
                while (waited < 350 && !ScrollMotionAnalyzer.IsSettled(before, after))
                {
                    await _delayAsync(60, token).ConfigureAwait(false);
                    waited += 60;
                    var settled = CaptureForTemplate(template, explicitHwnd);
                    if (ScrollMotionAnalyzer.IsSettled(after, settled))
                    {
                        after = settled;
                        break;
                    }
                    after = settled;
                }

                var found = _matcher.Find(after, template, button, null);
                if (found.Found && found.Match != null)
                {
                    _lastKnownLocal[template.Id] = found.Match.LocalBounds.Location;
                    if (stableFramesRequired <= 1)
                        return (true, found);

                    await _delayAsync(60, token).ConfigureAwait(false);
                    var confirmFrame = CaptureForTemplate(template, explicitHwnd);
                    var confirm = _matcher.Find(confirmFrame, template, button, found.Match.LocalBounds.Location);
                    if (confirm.Found && confirm.Match != null)
                        return (true, confirm);
                    last1 = confirm;
                    continue;
                }

                last1 = found;
                var metrics = ScrollMotionAnalyzer.Measure(before, after);
                if (ScrollMotionAnalyzer.IsStagnant(metrics))
                {
                    stagnantCount++;
                    if (stagnantCount == 1)
                    {
                        await _delayAsync(350, token).ConfigureAwait(false);
                    }
                    else
                    {
                        return (false, EmptyFail("Sayfa sonuna ulaşıldı; görsel bulunamadı."));
                    }
                }
                else
                {
                    stagnantCount = 0;
                }
            }
        }

        return (false, last1);
    }

    public async Task<AutomationActionResult> ClickImageAsync(
        string templateId,
        string clickType,
        int timeoutMs,
        CancellationToken token,
        IntPtr? explicitHwnd = null,
        string recoveryMode = "Sadece pencereyi büyüt")
    {
        var (satisfied, last) = recoveryMode.Equals("Kapalı", StringComparison.OrdinalIgnoreCase)
            ? await WaitForImageAsync(
                templateId,
                waitUntilGone: false,
                timeoutMs: timeoutMs,
                stableFramesRequired: 2,
                token: token,
                explicitHwnd: explicitHwnd).ConfigureAwait(false)
            : await FindWithRecoveryAsync(
                templateId,
                timeoutMs: timeoutMs,
                stableFramesRequired: 2,
                recoveryMode: recoveryMode,
                token: token,
                explicitHwnd: explicitHwnd).ConfigureAwait(false);

        if (!satisfied || last.Match == null)
            return new AutomationActionResult(AutomationStatus.Failed, last.Reason);

        var desktop = _getVirtualDesktop();
        var pt = last.Match.ClickPoint;
        if (!desktop.Contains(pt))
            return new AutomationActionResult(AutomationStatus.Failed, $"Bulunan nokta ({pt.X}, {pt.Y}) sanal masaüstünün dışında.");

        var template = _storeFactory().Get(templateId.Trim());
        IntPtr targetHwnd = template?.SearchScope?.Mode == SearchScopeMode.VirtualDesktop
            ? IntPtr.Zero
            : (explicitHwnd ?? _getForegroundWindow());
        var gameDecision = _gameGuardCheck(targetHwnd);
        if (gameDecision.Blocked)
            return new AutomationActionResult(AutomationStatus.Failed, "Oyun koruması etkin; görsel tıklama yapılmadı: " + gameDecision.Reason);
        if (targetHwnd != IntPtr.Zero && !_isPointOnTargetWindow(pt, targetHwnd))
            return new AutomationActionResult(AutomationStatus.Failed, "Hedef pencere başka bir pencere tarafından örtülü; görsel tıklama yapılmadı.");

        _input.Click(pt, desktop, clickType);
        return new AutomationActionResult(
            AutomationStatus.Verified,
            $"Görsele tıklandı ({clickType}) · {pt.X},{pt.Y} · {last.Stage} · skor {last.BestScore:F2}");
    }

    public async Task<AutomationActionResult> HoverImageAsync(
        string templateId,
        bool findVisually,
        int jigglePx,
        bool restoreCursor,
        int timeoutMs,
        CancellationToken token,
        IntPtr? explicitHwnd = null)
    {
        if (string.IsNullOrWhiteSpace(templateId))
            return new AutomationActionResult(AutomationStatus.Failed, "Şablon kimliği boş.");

        var store = _storeFactory();
        var template = store.Get(templateId.Trim());
        if (template == null)
            return new AutomationActionResult(AutomationStatus.Failed, $"Şablon bulunamadı: {templateId}");

        var desktop = _getVirtualDesktop();
        Point targetPt;
        string detail;

        if (findVisually)
        {
            var (satisfied, last) = await WaitForImageAsync(
                templateId,
                waitUntilGone: false,
                timeoutMs: timeoutMs,
                stableFramesRequired: 1,
                token: token,
                explicitHwnd: explicitHwnd).ConfigureAwait(false);

            if (!satisfied || last.Match == null)
                return new AutomationActionResult(AutomationStatus.Failed, last.Reason);

            targetPt = last.Match.ClickPoint;
            detail = $"görsel skor {last.BestScore:F2}";
        }
        else
        {
            var frame = CaptureForTemplate(template, explicitHwnd);
            var roi = ScreenOcrReader.ResolveTemplateRoiLocal(
                frame, template, MacroBlock6B.AnchorModeDirect, null, 0, 0, 0, 0);
            if (roi.Width < 1 || roi.Height < 1)
                return new AutomationActionResult(AutomationStatus.Failed, "Hedef bölgesi ekran sınırları dışında.");

            targetPt = frame.ToScreen(roi.Left + roi.Width / 2, roi.Top + roi.Height / 2);
            detail = "bölge merkezi";
        }

        if (!desktop.Contains(targetPt))
            return new AutomationActionResult(AutomationStatus.Failed, $"Hedef nokta ({targetPt.X}, {targetPt.Y}) sanal masaüstünün dışında.");

        IntPtr targetHwnd = template.SearchScope?.Mode == SearchScopeMode.VirtualDesktop
            ? IntPtr.Zero
            : (explicitHwnd ?? _getForegroundWindow());
        var gameDecision = _gameGuardCheck(targetHwnd);
        if (gameDecision.Blocked)
            return new AutomationActionResult(AutomationStatus.Failed, "Oyun koruması etkin; fare hareketi yapılmadı: " + gameDecision.Reason);
        if (targetHwnd != IntPtr.Zero && !_isPointOnTargetWindow(targetPt, targetHwnd))
            return new AutomationActionResult(AutomationStatus.Failed, "Hedef pencere başka bir pencere tarafından örtülü; fare hareketi yapılmadı.");

        _input.Hover(targetPt, desktop, jigglePx, restoreCursor);
        return new AutomationActionResult(
            AutomationStatus.Verified,
            $"Fare üzerine getirildi · {targetPt.X},{targetPt.Y} ({detail})");
    }

    public bool IsImageVisible(string templateId, IntPtr? explicitHwnd = null)
    {
        try
        {
            return FindOnce(templateId, explicitHwnd).Found;
        }
        catch
        {
            return false;
        }
    }

    private static MatchDiagnosticResult EmptyFail(string reason)
        => new(false, reason, MatchStage.None, 0, 0, 0, 0, null, Array.Empty<MatchCandidate>());

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    private static IntPtr GetForegroundWindowNative() => Win32SharedNative.GetForegroundWindow();

    private static bool DefaultIsWindowObstructed(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (IsIconic(hwnd)) return true;
        try
        {
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
        }
        catch { }
        return false;
    }

    private sealed class ScopeReset(ImageMacroEngine previous) : IDisposable
    {
        public void Dispose() => Current = previous;
    }
}
