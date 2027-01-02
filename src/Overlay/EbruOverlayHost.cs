#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class EbruOverlayHost : IDisposable
{
    private const int BadgeBoxSize = 72;
    private const int BadgeDrawSize = 52;
    private const int BadgePadRight = 6;
    private const int BadgePadBottom = 6;
    private const int BadgeFadeInMs = 100;
    private const int BadgeHoldMs = 750;
    private const int PillHoldMs = 1000;
    private const int BadgeFadeOutMs = 280;
    private const int BadgeTotalMs = BadgeFadeInMs + BadgeHoldMs + BadgeFadeOutMs;
    private const int PillTotalMs = BadgeFadeInMs + PillHoldMs + BadgeFadeOutMs;
    private static readonly int BadgeX0 = EbruTapEngine.Size - BadgeBoxSize - BadgePadRight;
    private static readonly int BadgeY0 = EbruTapEngine.Size - BadgeBoxSize - BadgePadBottom;
    private const int FailBadgeBoxSize = 44;
    private const int FailBadgeDrawSize = 30;
    internal const int FailBadgeFadeInMs = 90;
    internal const int FailBadgeHoldMs = 2000;
    internal const int FailBadgeFadeOutMs = 500;
    private const int FailBadgeTotalMs = FailBadgeFadeInMs + FailBadgeHoldMs + FailBadgeFadeOutMs;
    private static readonly int FailBadgeX0 = EbruTapEngine.Size - FailBadgeBoxSize - BadgePadRight;
    private static readonly int FailBadgeY0 = EbruTapEngine.Size - FailBadgeBoxSize - BadgePadBottom;

    private readonly System.Windows.Forms.Timer? _timer;
    private readonly EbruLayeredWindow? _gestureWindow;
    private readonly EbruLayeredWindow? _tapWindow;
    private byte[]? _badgeSourceRgba;
    private byte[]? _badgeFrameRgba;
    private int _badgeX0;
    private int _badgeY0;
    private int _badgeW;
    private int _badgeH;
    private int _badgeFadeInMs = BadgeFadeInMs;
    private int _badgeFadeOutMs = BadgeFadeOutMs;
    private int _badgeTotalMs = BadgeTotalMs;
    private long _badgeStartMs;
    private bool _badgeActive;
    private bool _disposed;

    public bool WindowsEnabled { get; }
    public EbruGestureEngine Gesture { get; } = new();
    public EbruTapEngine Tap { get; } = new();
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    public EbruOverlayHost(bool windowsEnabled)
    {
        WindowsEnabled = windowsEnabled;
        if (!windowsEnabled) return;

        var gesturePos = BottomRightGesturePosition();
        var tapPos = BottomRightTapPosition();
        _gestureWindow = new EbruLayeredWindow(EbruGestureEngine.CanvasWidth, EbruGestureEngine.CanvasHeight, gesturePos.X, gesturePos.Y);
        _tapWindow = new EbruLayeredWindow(EbruTapEngine.Size, EbruTapEngine.Size, tapPos.X, tapPos.Y);

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += (_, _) => StepFrame();
    }

    public void OnTapSplash()
    {
        if (_disposed) return;
        ClearBadgeState();
        PositionTapWindow();
        Tap.TriggerTap(Clock());
        EnsureRunning();
        StepFrame();
    }

    public void OnTapResult(bool valid)
    {
        if (_disposed) return;
        if (!Tap.IsActive) return;
        Tap.TriggerClimax(valid, Clock());
        EnsureRunning();
    }

    public void OnQuickActionSplash(bool valid = true)
    {
        if (_disposed) return;
        ClearBadgeState();
        PositionTapWindow(false);
        Tap.TriggerTap(Clock(), autoSettle: true, autoSettleValid: valid);
        EnsureRunning();
        StepFrame();
    }

    public void OnHoldActionSplash(bool valid = true, float radiusScale = 1.5f, bool bottomLeft = false)
    {
        if (_disposed) return;
        ClearBadgeState();
        PositionTapWindow(bottomLeft);
        Tap.TriggerTap(Clock(), autoSettle: true, autoSettleValid: valid, radiusScale: radiusScale);
        EnsureRunning();
        StepFrame();
    }

    public void ShowModeBadge(CalismaModu mode)
    {
        if (_disposed) return;
        Tap.ClearAll();
        _tapWindow?.ClearSurface();
        PositionTapWindow(false);
        _badgeSourceRgba = RenderModeBadgeRgba(mode);
        _badgeFrameRgba ??= new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        _badgeX0 = BadgeX0;
        _badgeY0 = BadgeY0;
        _badgeW = BadgeBoxSize;
        _badgeH = BadgeBoxSize;
        _badgeFadeInMs = BadgeFadeInMs;
        _badgeFadeOutMs = BadgeFadeOutMs;
        _badgeTotalMs = BadgeTotalMs;
        _badgeStartMs = Clock();
        _badgeActive = true;
        EnsureRunning();
        StepFrame();
    }

    public void ShowCornerPill(string text)
    {
        if (_disposed) return;
        Tap.ClearAll();
        _tapWindow?.ClearSurface();
        PositionTapWindow(false);
        _badgeSourceRgba = RenderCornerPillRgba(text, out _badgeX0, out _badgeY0, out _badgeW, out _badgeH);
        _badgeFrameRgba ??= new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        _badgeFadeInMs = BadgeFadeInMs;
        _badgeFadeOutMs = BadgeFadeOutMs;
        _badgeTotalMs = PillTotalMs;
        _badgeStartMs = Clock();
        _badgeActive = true;
        EnsureRunning();
        StepFrame();
    }

    public void ShowMacroFailBadge()
    {
        if (_disposed) return;
        Tap.ClearAll();
        _tapWindow?.ClearSurface();
        PositionTapWindow(false);
        _badgeSourceRgba = RenderMacroFailBadgeRgba();
        _badgeFrameRgba ??= new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        _badgeX0 = FailBadgeX0;
        _badgeY0 = FailBadgeY0;
        _badgeW = FailBadgeBoxSize;
        _badgeH = FailBadgeBoxSize;
        _badgeFadeInMs = FailBadgeFadeInMs;
        _badgeFadeOutMs = FailBadgeFadeOutMs;
        _badgeTotalMs = FailBadgeTotalMs;
        _badgeStartMs = Clock();
        _badgeActive = true;
        EnsureRunning();
        StepFrame();
    }

    internal static byte[] RenderMacroFailBadgeRgba()
    {
        var rgba = new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        using var bmp = new Bitmap(FailBadgeBoxSize, FailBadgeBoxSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float left = (FailBadgeBoxSize - FailBadgeDrawSize) / 2f;
            float top = (FailBadgeBoxSize - FailBadgeDrawSize) / 2f;
            float cx = left + FailBadgeDrawSize / 2f;

            using (var shadowBrush = new SolidBrush(Color.FromArgb(65, 0, 0, 0)))
                g.FillEllipse(shadowBrush, left, top + 1.5f, FailBadgeDrawSize, FailBadgeDrawSize);

            using (var fill = new SolidBrush(Color.FromArgb(242, 185, 38, 38)))
            using (var border = new Pen(Color.FromArgb(255, 130, 24, 24), 1.25f))
            {
                g.FillEllipse(fill, left, top, FailBadgeDrawSize, FailBadgeDrawSize);
                g.DrawEllipse(border, left, top, FailBadgeDrawSize, FailBadgeDrawSize);
            }

            using (var pen = new Pen(Color.FromArgb(255, 250, 247, 242), 2.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                g.DrawLine(pen, cx, top + 8f, cx, top + 17.5f);
            }

            const float dotSize = 3.2f;
            using (var dotBrush = new SolidBrush(Color.FromArgb(255, 250, 247, 242)))
                g.FillEllipse(dotBrush, cx - dotSize / 2f, top + 22.5f - dotSize / 2f, dotSize, dotSize);
        }

        var data = bmp.LockBits(new Rectangle(0, 0, FailBadgeBoxSize, FailBadgeBoxSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] bgra = new byte[Math.Abs(data.Stride) * FailBadgeBoxSize];
            Marshal.Copy(data.Scan0, bgra, 0, bgra.Length);
            int dstStride = EbruTapEngine.Size * 4;
            for (int y = 0; y < FailBadgeBoxSize; y++)
            {
                int srcOff = y * data.Stride;
                int dstOff = (FailBadgeY0 + y) * dstStride + FailBadgeX0 * 4;
                for (int x = 0; x < FailBadgeBoxSize; x++)
                {
                    int si = srcOff + x * 4;
                    int di = dstOff + x * 4;
                    rgba[di] = bgra[si + 2];
                    rgba[di + 1] = bgra[si + 1];
                    rgba[di + 2] = bgra[si];
                    rgba[di + 3] = bgra[si + 3];
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return rgba;
    }

    internal static float ComputeBadgeAlpha(long elapsedMs, int fadeInMs, int totalMs, int fadeOutMs)
    {
        if (elapsedMs <= 0 || elapsedMs >= totalMs) return 0f;
        if (fadeInMs > 0 && elapsedMs < fadeInMs)
            return Math.Clamp(elapsedMs / (float)fadeInMs, 0f, 1f);
        int holdEnd = totalMs - fadeOutMs;
        if (elapsedMs < holdEnd) return 1f;
        return fadeOutMs > 0 ? Math.Clamp(1f - (elapsedMs - holdEnd) / (float)fadeOutMs, 0f, 1f) : 0f;
    }

    internal static byte[] RenderCornerPillRgba(string text, out int x0, out int y0, out int boxW, out int boxH)
    {
        string label = string.IsNullOrWhiteSpace(text) ? "Test" : text.Trim();
        if (label.Length > 40) label = label[..40];

        const int pillH = 34;
        const int shadowPadX = 8;
        const int shadowPadY = 7;

        using var font = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Point);
        SizeF measured;
        using (var probe = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
        using (var pg = Graphics.FromImage(probe))
        {
            pg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            measured = pg.MeasureString(label, font);
        }

        int pillW = Math.Clamp((int)Math.Ceiling(measured.Width) + 38, 72, EbruTapEngine.Size - 24);
        boxW = Math.Min(EbruTapEngine.Size - 12, pillW + shadowPadX * 2);
        boxH = pillH + shadowPadY * 2;
        x0 = EbruTapEngine.Size - boxW - BadgePadRight;
        y0 = EbruTapEngine.Size - boxH - BadgePadBottom;

        var rgba = new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        using var bmp = new Bitmap(boxW, boxH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            var rect = new RectangleF(shadowPadX, shadowPadY - 1f, pillW, pillH);
            var shadowRect = new RectangleF(shadowPadX, shadowPadY + 1f, pillW, pillH);

            using (var shadowPath = CreateRoundedRect(shadowRect, 10f))
            using (var shadowBrush = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillPath(shadowBrush, shadowPath);

            using (var path = CreateRoundedRect(rect, 10f))
            using (var fill = new SolidBrush(Color.FromArgb(245, 28, 26, 24)))
            using (var border = new Pen(Color.FromArgb(255, 59, 53, 48), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            float dotSize = 8f;
            float dotX = rect.X + 13f;
            float dotY = rect.Y + (rect.Height - dotSize) / 2f;
            using (var dotBrush = new SolidBrush(Color.FromArgb(255, 34, 160, 91)))
                g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);

            var textRect = new RectangleF(dotX + dotSize + 7f, rect.Y, rect.Right - (dotX + dotSize + 15f), rect.Height);
            using var textBrush = new SolidBrush(Color.FromArgb(255, 250, 247, 242));
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            g.DrawString(label, font, textBrush, textRect, format);
        }

        var data = bmp.LockBits(new Rectangle(0, 0, boxW, boxH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] bgra = new byte[Math.Abs(data.Stride) * boxH];
            Marshal.Copy(data.Scan0, bgra, 0, bgra.Length);
            int dstStride = EbruTapEngine.Size * 4;
            for (int y = 0; y < boxH; y++)
            {
                int srcOff = y * data.Stride;
                int dstOff = (y0 + y) * dstStride + x0 * 4;
                for (int x = 0; x < boxW; x++)
                {
                    int si = srcOff + x * 4;
                    int di = dstOff + x * 4;
                    rgba[di] = bgra[si + 2];
                    rgba[di + 1] = bgra[si + 1];
                    rgba[di + 2] = bgra[si];
                    rgba[di + 3] = bgra[si + 3];
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return rgba;
    }

    private void ClearBadgeState()
    {
        if (!_badgeActive) return;
        _badgeActive = false;
        _tapWindow?.ClearSurface();
    }

    internal static byte[] RenderModeBadgeRgba(CalismaModu mode)
    {
        var rgba = new byte[EbruTapEngine.Size * EbruTapEngine.Size * 4];
        using var bmp = new Bitmap(BadgeBoxSize, BadgeBoxSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float left = (BadgeBoxSize - BadgeDrawSize) / 2f;
            float top = (BadgeBoxSize - BadgeDrawSize) / 2f;
            var rect = new RectangleF(left, top, BadgeDrawSize, BadgeDrawSize);
            var shadowRect = new RectangleF(left, top + 2f, BadgeDrawSize, BadgeDrawSize);

            using (var shadowPath = CreateRoundedRect(shadowRect, 13f))
            using (var shadowBrush = new SolidBrush(Color.FromArgb(65, 0, 0, 0)))
                g.FillPath(shadowBrush, shadowPath);

            Color fillColor = mode == CalismaModu.Etkin
                ? Color.FromArgb(255, 31, 138, 80)
                : Color.FromArgb(255, 230, 126, 34);
            Color borderColor = mode == CalismaModu.Etkin
                ? Color.FromArgb(255, 20, 98, 55)
                : Color.FromArgb(255, 180, 83, 9);

            using (var path = CreateRoundedRect(rect, 13f))
            using (var fill = new SolidBrush(fillColor))
            using (var border = new Pen(borderColor, 1.5f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            if (mode == CalismaModu.Etkin)
            {
                using var pen = new Pen(Color.FromArgb(255, 250, 247, 242), 3.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(left + 15f, top + 17f),
                    new PointF(left + 24f, top + 26f),
                    new PointF(left + 15f, top + 35f)
                });
                g.DrawLine(pen, left + 27f, top + 35f, left + 38f, top + 35f);
            }
            else
            {
                using var pen = new Pen(Color.FromArgb(255, 23, 20, 18), 3.8f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(pen, left + 16f, top + 16f, left + 36f, top + 36f);
                g.DrawLine(pen, left + 36f, top + 16f, left + 16f, top + 36f);
            }
        }

        var data = bmp.LockBits(new Rectangle(0, 0, BadgeBoxSize, BadgeBoxSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int srcRowBytes = Math.Abs(data.Stride);
            byte[] bgra = new byte[srcRowBytes * BadgeBoxSize];
            Marshal.Copy(data.Scan0, bgra, 0, bgra.Length);
            int dstStride = EbruTapEngine.Size * 4;
            for (int y = 0; y < BadgeBoxSize; y++)
            {
                int srcOff = y * data.Stride;
                int dstOff = (BadgeY0 + y) * dstStride + BadgeX0 * 4;
                for (int x = 0; x < BadgeBoxSize; x++)
                {
                    int si = srcOff + x * 4;
                    int di = dstOff + x * 4;
                    rgba[di] = bgra[si + 2];
                    rgba[di + 1] = bgra[si + 1];
                    rgba[di + 2] = bgra[si];
                    rgba[di + 3] = bgra[si + 3];
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return rgba;
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void OnGestureStrokeStart(IReadOnlyList<PointF2D> pendingPoints, PointF2D currentPoint, bool isContinuation)
    {
        if (_disposed) return;
        if (!isContinuation)
        {
            if (Gesture.HasContent)
            {
                _gestureWindow?.ClearSurface();
                Gesture.ClearAll();
            }
            PositionGestureWindow();
        }

        long now = Clock();
        bool started = false;
        if (pendingPoints != null && pendingPoints.Count > 0)
        {
            var first = EbruGestureEngine.MapTouchpadPoint(pendingPoints[0]);
            Gesture.BeginStroke(first.X, first.Y, now, isContinuation);
            started = true;
            for (int i = 1; i < pendingPoints.Count; i++)
            {
                var p = EbruGestureEngine.MapTouchpadPoint(pendingPoints[i]);
                Gesture.MoveTo(p.X, p.Y, now);
            }
        }

        var cur = EbruGestureEngine.MapTouchpadPoint(currentPoint);
        if (!started) Gesture.BeginStroke(cur.X, cur.Y, now, isContinuation);
        else Gesture.MoveTo(cur.X, cur.Y, now);

        EnsureRunning();
        StepFrame();
    }

    public void OnGestureMove(PointF2D point)
    {
        if (_disposed || !Gesture.IsDrawing) return;
        var p = EbruGestureEngine.MapTouchpadPoint(point);
        Gesture.MoveTo(p.X, p.Y, Clock());
        EnsureRunning();
    }

    public void OnGestureStrokeEnd()
    {
        if (_disposed || !Gesture.IsDrawing) return;
        Gesture.EndStroke(Clock());
        EnsureRunning();
    }

    public void OnGestureClimax(bool valid)
    {
        if (_disposed || !Gesture.IsActive) return;
        Gesture.TriggerClimax(valid, Clock());
        EnsureRunning();
    }

    public void ClearGesture()
    {
        if (_disposed) return;
        Gesture.ClearAll();
        _gestureWindow?.ClearAndHide();
        if (!Tap.IsActive) _timer?.Stop();
    }

    public void CancelAll()
    {
        if (_disposed) return;
        Gesture.ClearAll();
        Tap.ClearAll();
        _badgeActive = false;
        _gestureWindow?.ClearAndHide();
        _tapWindow?.ClearAndHide();
        _timer?.Stop();
    }

    private void EnsureRunning()
    {
        if (_timer != null && !_timer.Enabled)
            _timer.Start();
    }

    private void StepFrame()
    {
        if (_disposed) return;
        long now = Clock();

        bool gestureAlive = Gesture.Tick(now, out int gx0, out int gy0, out int gx1, out int gy1);
        if (_gestureWindow != null)
        {
            if (gestureAlive && gx1 > gx0 && gy1 > gy0)
                _gestureWindow.PresentRgba(Gesture.Pixels, gx0, gy0, gx1, gy1);
            else if (!gestureAlive)
                _gestureWindow.ClearAndHide();
        }

        bool tapAlive = Tap.Tick(now, out int tx0, out int ty0, out int tx1, out int ty1);
        if (_tapWindow != null)
        {
            if (tapAlive && tx1 > tx0 && ty1 > ty0)
            {
                _tapWindow.PresentRgba(Tap.DisplayPixels, tx0, ty0, tx1, ty1);
            }
            else if (_badgeActive && _badgeSourceRgba != null && _badgeFrameRgba != null)
            {
                long dt = now - _badgeStartMs;
                if (dt >= _badgeTotalMs)
                {
                    _badgeActive = false;
                    _tapWindow.ClearAndHide();
                }
                else
                {
                    float alpha = ComputeBadgeAlpha(dt, _badgeFadeInMs, _badgeTotalMs, _badgeFadeOutMs);
                    int stride = EbruTapEngine.Size * 4;
                    int x1 = _badgeX0 + _badgeW;
                    int y1 = _badgeY0 + _badgeH;
                    for (int y = _badgeY0; y < y1; y++)
                    {
                        int rowStart = y * stride + _badgeX0 * 4;
                        for (int x = 0; x < _badgeW; x++)
                        {
                            int i = rowStart + x * 4;
                            _badgeFrameRgba[i] = _badgeSourceRgba[i];
                            _badgeFrameRgba[i + 1] = _badgeSourceRgba[i + 1];
                            _badgeFrameRgba[i + 2] = _badgeSourceRgba[i + 2];
                            _badgeFrameRgba[i + 3] = (byte)Math.Clamp((int)(_badgeSourceRgba[i + 3] * alpha + 0.5f), 0, 255);
                        }
                    }
                    _tapWindow.PresentRgba(_badgeFrameRgba, _badgeX0, _badgeY0, x1, y1);
                }
            }
            else if (!tapAlive)
            {
                _tapWindow.ClearAndHide();
            }
        }

        if (!gestureAlive && !tapAlive && !_badgeActive)
            _timer?.Stop();
    }

    private void PositionGestureWindow()
    {
        if (_gestureWindow == null) return;
        var pos = BottomRightGesturePosition();
        _gestureWindow.MoveTo(pos.X, pos.Y);
    }

    private void PositionTapWindow(bool bottomLeft = false)
    {
        if (_tapWindow == null) return;
        var pos = bottomLeft ? BottomLeftTapPosition() : BottomRightTapPosition();
        _tapWindow.MoveTo(pos.X, pos.Y);
    }

    private static Rectangle ActiveWorkingArea()
    {
        try { return Screen.FromPoint(Cursor.Position).WorkingArea; }
        catch { return Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768); }
    }

    private static Point BottomLeftTapPosition()
    {
        Rectangle area = ActiveWorkingArea();
        int x = area.Left + 10;
        int y = area.Bottom - EbruTapEngine.Size - 4;
        return new Point(x, y);
    }

    private static Point BottomRightGesturePosition()
    {
        Rectangle area = ActiveWorkingArea();
        int x = area.Right - EbruGestureEngine.CanvasWidth - 14;
        int y = area.Bottom - EbruGestureEngine.CanvasHeight - 10;
        return new Point(x, y);
    }

    private static Point BottomRightTapPosition()
    {
        Rectangle area = ActiveWorkingArea();
        int x = area.Right - EbruTapEngine.Size - 10;
        int y = area.Bottom - EbruTapEngine.Size - 4;
        return new Point(x, y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
        _timer?.Dispose();
        _gestureWindow?.Dispose();
        _tapWindow?.Dispose();
    }
}
