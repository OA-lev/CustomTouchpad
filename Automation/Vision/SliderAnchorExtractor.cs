#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

/// <summary>
/// Tek çizgiyle yakalanan çubuk (slider) için doluluktan bağımsız otomatik çapa (NCC),
/// DIP ray vektörleri, en yakın pencere köşesi yedeği ve isteğe bağlı UIA3 denetim bilgisi üretir.
/// </summary>
public static class SliderAnchorExtractor
{
    public const double MinAnchorEdgeEnergy = 8.0;

    public static SliderTargetSpec BuildSpecFromCapture(
        SliderTrackCaptureResult capture,
        ImageTemplateStore templateStore,
        bool probeUia = true)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(templateStore);

        var frame = capture.Frame;
        double dpi = capture.DpiScale > 0 && double.IsFinite(capture.DpiScale) ? capture.DpiScale : Math.Max(1.0, frame.DpiScale);

        int dx = capture.LocalEnd.X - capture.LocalStart.X;
        int dy = capture.LocalEnd.Y - capture.LocalStart.Y;
        SliderOrientation orientation = Math.Abs(dx) >= Math.Abs(dy)
            ? SliderOrientation.Horizontal
            : SliderOrientation.Vertical;

        // Yatayda P0 = sol (%0), P1 = sağ (%100)
        // Dikeyde P0 = alt (%0), P1 = üst (%100)
        Point p0 = capture.LocalStart;
        Point p1 = capture.LocalEnd;
        if (orientation == SliderOrientation.Horizontal && p1.X < p0.X)
            (p0, p1) = (p1, p0);
        else if (orientation == SliderOrientation.Vertical && p1.Y > p0.Y)
            (p0, p1) = (p1, p0);

        Rectangle? startAnchorRect = FindBestExternalAnchorRect(frame, p0, p1, orientation, isStart: true, out _);
        Rectangle? endAnchorRect = FindBestExternalAnchorRect(frame, p0, p1, orientation, isStart: false, out double endEnergy);
        if (endEnergy < MinAnchorEdgeEnergy * 1.4)
            endAnchorRect = null;

        // Yedek: Start tarafında yeterli kenar yoksa End tarafını ana çapa olarak dene
        VisualTrackSpec? visualTrack = null;
        string baseName = string.IsNullOrWhiteSpace(capture.Name) ? "Çubuk" : capture.Name.Trim();
        if (startAnchorRect.HasValue)
        {
            var startTpl = templateStore.CreateFromCapture(
                frame,
                startAnchorRect.Value,
                $"{baseName} (çapa)",
                censored: false,
                appHint: capture.AppHint);
            PointF startCenter = RectCenter(startAnchorRect.Value);

            string? endTplId = null;
            double endOffX;
            double endOffY;
            if (endAnchorRect.HasValue && endAnchorRect.Value != startAnchorRect.Value)
            {
                var endTpl = templateStore.CreateFromCapture(
                    frame,
                    endAnchorRect.Value,
                    $"{baseName} (son çapa)",
                    censored: false,
                    appHint: capture.AppHint);
                endTplId = endTpl.Id;
                PointF endCenter = RectCenter(endAnchorRect.Value);
                endOffX = (p1.X - endCenter.X) / dpi;
                endOffY = (p1.Y - endCenter.Y) / dpi;
            }
            else
            {
                endOffX = (p1.X - startCenter.X) / dpi;
                endOffY = (p1.Y - startCenter.Y) / dpi;
            }

            visualTrack = new VisualTrackSpec(
                StartAnchorTemplateId: startTpl.Id,
                EndAnchorTemplateId: endTplId,
                StartOffsetXDip: Math.Round((p0.X - startCenter.X) / dpi, 2),
                StartOffsetYDip: Math.Round((p0.Y - startCenter.Y) / dpi, 2),
                EndOffsetXDip: Math.Round(endOffX, 2),
                EndOffsetYDip: Math.Round(endOffY, 2),
                MinNccScore: 0.78);
        }
        else if (endAnchorRect.HasValue)
        {
            var anchorTpl = templateStore.CreateFromCapture(
                frame,
                endAnchorRect.Value,
                $"{baseName} (çapa)",
                censored: false,
                appHint: capture.AppHint);
            PointF c = RectCenter(endAnchorRect.Value);
            visualTrack = new VisualTrackSpec(
                StartAnchorTemplateId: anchorTpl.Id,
                EndAnchorTemplateId: null,
                StartOffsetXDip: Math.Round((p0.X - c.X) / dpi, 2),
                StartOffsetYDip: Math.Round((p0.Y - c.Y) / dpi, 2),
                EndOffsetXDip: Math.Round((p1.X - c.X) / dpi, 2),
                EndOffsetYDip: Math.Round((p1.Y - c.Y) / dpi, 2),
                MinNccScore: 0.78);
        }

        Point mid = new((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
        AnchorEdge edge = NearestCornerEdge(mid, frame.Width, frame.Height);
        var (startDx, startDy) = OffsetFromEdgeDip(edge, p0, frame.Width, frame.Height, dpi);
        var (endDx, endDy) = OffsetFromEdgeDip(edge, p1, frame.Width, frame.Height, dpi);
        var edgeFallback = new EdgeDockedFallback(edge, startDx, startDy, endDx, endDy);

        WakeHint? wakeHint = null;
        if (capture.LocalWakePoint.HasValue)
        {
            var wp = capture.LocalWakePoint.Value;
            AnchorEdge wakeEdge = NearestCornerEdge(wp, frame.Width, frame.Height);
            var (wdx, wdy) = OffsetFromEdgeDip(wakeEdge, wp, frame.Width, frame.Height, dpi);
            wakeHint = new WakeHint(wakeEdge, wdx, wdy, 250);
        }

        UiaSliderLocator? uiaLocator = null;
        string? windowClass = null;
        if (probeUia && capture.TargetHwnd != IntPtr.Zero)
        {
            uiaLocator = TryProbeUiaSlider(capture.TargetHwnd, frame.ToScreen(mid.X, mid.Y));
            windowClass = TryGetWindowClassName(capture.TargetHwnd);
        }

        var now = DateTime.UtcNow;
        return new SliderTargetSpec(
            Id: SliderTargetStore.AllocateId(),
            Name: baseName,
            ProcessName: SliderTargetStore.NormalizeProcessName(capture.AppHint),
            WindowClass: string.IsNullOrWhiteSpace(windowClass) ? null : windowClass,
            Orientation: orientation,
            PreferredBackend: uiaLocator != null ? SliderBackendHint.UiaRangeValue : SliderBackendHint.Auto,
            Uia: uiaLocator,
            VisualTrack: visualTrack,
            EdgeFallback: edgeFallback,
            HoverWake: wakeHint,
            UiaWriteVerified: false,
            UiaWriteBroken: false,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);
    }

    /// <summary>
    /// Çubuğun kendi doluluk alanını dışlayarak P0 veya P1 hemen dışındaki en yüksek Sobel kenar enerjili statik yamayı seçer.
    /// </summary>
    internal static Rectangle? FindBestExternalAnchorRect(
        CapturedFrame frame,
        Point p0,
        Point p1,
        SliderOrientation orientation,
        bool isStart,
        out double bestEnergy)
    {
        bestEnergy = 0;
        var full = new Rectangle(0, 0, frame.Width, frame.Height);
        // Barın kendi doluluk kutusunu kesinlikle dışla (küçük bir güvenlik payıyla)
        Rectangle trackExclude = Rectangle.FromLTRB(
            Math.Min(p0.X, p1.X) - 2,
            Math.Min(p0.Y, p1.Y) - 4,
            Math.Max(p0.X, p1.X) + 2,
            Math.Max(p0.Y, p1.Y) + 4);

        var candidates = new List<Rectangle>(10);
        int[][] sizes = { new[] { 32, 28 }, new[] { 36, 28 }, new[] { 28, 28 } };

        if (orientation == SliderOrientation.Horizontal)
        {
            Point anchorPt = isStart ? p0 : p1;
            int dir = isStart ? -1 : 1; // start -> solunda ara, end -> sağında ara
            foreach (var sz in sizes)
            {
                int w = sz[0], h = sz[1];
                foreach (int gap in new[] { 6, 18, 34 })
                {
                    int x = dir < 0 ? anchorPt.X - gap - w : anchorPt.X + gap;
                    int y = anchorPt.Y - h / 2;
                    var rect = new Rectangle(x, y, w, h);
                    if (full.Contains(rect) && !rect.IntersectsWith(trackExclude))
                        candidates.Add(rect);
                }
            }
        }
        else
        {
            Point anchorPt = isStart ? p0 : p1;
            int dir = isStart ? 1 : -1; // dikeyde start=alt -> altında ara, end=üst -> üstünde ara
            foreach (var sz in sizes)
            {
                int w = sz[0], h = sz[1];
                foreach (int gap in new[] { 6, 18, 34 })
                {
                    int x = anchorPt.X - w / 2;
                    int y = dir > 0 ? anchorPt.Y + gap : anchorPt.Y - gap - h;
                    var rect = new Rectangle(x, y, w, h);
                    if (full.Contains(rect) && !rect.IntersectsWith(trackExclude))
                        candidates.Add(rect);
                }
            }
        }

        Rectangle? best = null;
        foreach (var rect in candidates)
        {
            double energy = ComputeSobelEnergy(frame, rect);
            if (energy > bestEnergy)
            {
                bestEnergy = energy;
                best = rect;
            }
        }

        return bestEnergy >= MinAnchorEdgeEnergy ? best : null;
    }

    internal static double ComputeSobelEnergy(CapturedFrame frame, Rectangle rect)
    {
        if (rect.Width < 4 || rect.Height < 4) return 0;
        int x0 = rect.Left + 1;
        int x1 = rect.Right - 2;
        int y0 = rect.Top + 1;
        int y1 = rect.Bottom - 2;
        if (x1 <= x0 || y1 <= y0) return 0;

        byte[] px = frame.BgraPixels;
        int stride = frame.Stride;
        double sum = 0;
        int count = 0;

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int tl = Luma(px, (y - 1) * stride + (x - 1) * 4);
                int tc = Luma(px, (y - 1) * stride + x * 4);
                int tr = Luma(px, (y - 1) * stride + (x + 1) * 4);
                int ml = Luma(px, y * stride + (x - 1) * 4);
                int mr = Luma(px, y * stride + (x + 1) * 4);
                int bl = Luma(px, (y + 1) * stride + (x - 1) * 4);
                int bc = Luma(px, (y + 1) * stride + x * 4);
                int br = Luma(px, (y + 1) * stride + (x + 1) * 4);

                int gx = -tl + tr - 2 * ml + 2 * mr - bl + br;
                int gy = -tl - 2 * tc - tr + bl + 2 * bc + br;
                sum += Math.Sqrt(gx * gx + gy * gy);
                count++;
            }
        }

        return count == 0 ? 0 : sum / count;
    }

    internal static AnchorEdge NearestCornerEdge(Point localPoint, int width, int height)
    {
        bool right = localPoint.X > width / 2;
        bool bottom = localPoint.Y > height / 2;
        return (right, bottom) switch
        {
            (false, false) => AnchorEdge.TopLeft,
            (true, false) => AnchorEdge.TopRight,
            (false, true) => AnchorEdge.BottomLeft,
            _ => AnchorEdge.BottomRight
        };
    }

    internal static (double DxDip, double DyDip) OffsetFromEdgeDip(
        AnchorEdge edge,
        Point localPoint,
        int width,
        int height,
        double dpiScale)
    {
        double s = dpiScale > 0 && double.IsFinite(dpiScale) ? dpiScale : 1.0;
        double dx = edge is AnchorEdge.TopRight or AnchorEdge.BottomRight
            ? localPoint.X - width
            : localPoint.X;
        double dy = edge is AnchorEdge.BottomLeft or AnchorEdge.BottomRight
            ? localPoint.Y - height
            : localPoint.Y;
        return (Math.Round(dx / s, 2), Math.Round(dy / s, 2));
    }

    internal static Point PointFromEdgeDip(Rectangle windowBounds, AnchorEdge edge, double dxDip, double dyDip, double dpiScale)
    {
        double s = dpiScale > 0 && double.IsFinite(dpiScale) ? dpiScale : 1.0;
        int originX = edge is AnchorEdge.TopRight or AnchorEdge.BottomRight ? windowBounds.Right : windowBounds.Left;
        int originY = edge is AnchorEdge.BottomLeft or AnchorEdge.BottomRight ? windowBounds.Bottom : windowBounds.Top;
        return new Point(
            (int)Math.Round(originX + dxDip * s),
            (int)Math.Round(originY + dyDip * s));
    }

    private static UiaSliderLocator? TryProbeUiaSlider(IntPtr targetHwnd, Point screenMid)
    {
        try
        {
            using var automation = new UIA3Automation();
            var el = automation.FromPoint(screenMid);
            if (el == null) return null;

            for (int depth = 0; depth < 3 && el != null; depth++)
            {
                bool isSlider = false;
                try { isSlider = el.ControlType == ControlType.Slider; } catch { }
                bool hasRange = false;
                try { hasRange = el.Patterns.RangeValue.IsSupported; } catch { }

                if (isSlider || hasRange)
                {
                    string? aid = null;
                    string? name = null;
                    string ct = "Slider";
                    try { aid = el.AutomationId; } catch { }
                    try { name = el.Name; } catch { }
                    try { ct = el.ControlType.ToString(); } catch { }
                    if (string.IsNullOrWhiteSpace(aid) && string.IsNullOrWhiteSpace(name))
                        return null;
                    return new UiaSliderLocator(
                        string.IsNullOrWhiteSpace(aid) ? null : aid.Trim(),
                        string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
                        ct,
                        IsNeighborAnchor: false,
                        OffsetStartXDip: 0,
                        OffsetStartYDip: 0,
                        OffsetEndXDip: 0,
                        OffsetEndYDip: 0,
                        ThumbInsetDip: 4.0);
                }

                try { el = el.Parent; } catch { break; }
            }
        }
        catch { }
        return null;
    }

    private static int Luma(byte[] bgra, int idx) =>
        (bgra[idx + 2] * 77 + bgra[idx + 1] * 150 + bgra[idx] * 29) >> 8;

    private static PointF RectCenter(Rectangle r) => new(r.X + r.Width / 2f, r.Y + r.Height / 2f);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    private static string? TryGetWindowClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var sb = new System.Text.StringBuilder(256);
        int len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : null;
    }
}
