using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// Ekran veya pencere yakalamasından üretilen ham BGRA32 piksel karesi ve koordinat metadatası.
/// </summary>
public sealed class CapturedFrame
{
    public const long MaxPixelCount = 64_000_000;

    public int Width { get; }
    public int Height { get; }
    public Rectangle Bounds { get; }
    public float DpiScale { get; }
    public byte[] BgraPixels { get; }
    public int Stride { get; }
    public string CaptureApi { get; }
    public DateTime CapturedAtUtc { get; }

    public CapturedFrame(
        int width,
        int height,
        Rectangle bounds,
        float dpiScale,
        byte[] bgraPixels,
        string captureApi,
        DateTime? capturedAtUtc = null)
    {
        if (width <= 0 || height <= 0 || width * (long)height > MaxPixelCount)
            throw new ArgumentOutOfRangeException(nameof(width), "Kare boyutları geçersiz veya izin verilen piksel sınırını aşıyor.");
        ArgumentNullException.ThrowIfNull(bgraPixels);
        int expectedStride = checked(width * 4);
        int expectedLength = checked(expectedStride * height);
        if (bgraPixels.Length != expectedLength)
            throw new ArgumentException($"BGRA piksel tamponu {expectedLength} bayt olmalı (gelen: {bgraPixels.Length}).", nameof(bgraPixels));

        Width = width;
        Height = height;
        Bounds = bounds;
        DpiScale = float.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0f;
        BgraPixels = bgraPixels;
        Stride = expectedStride;
        CaptureApi = string.IsNullOrWhiteSpace(captureApi) ? "Unknown" : captureApi;
        CapturedAtUtc = capturedAtUtc ?? DateTime.UtcNow;
    }

    public ReadOnlySpan<byte> AsSpan() => BgraPixels.AsSpan();

    public ReadOnlySpan<byte> GetRowSpan(int y)
    {
        if ((uint)y >= (uint)Height)
            throw new ArgumentOutOfRangeException(nameof(y));
        return BgraPixels.AsSpan(y * Stride, Stride);
    }

    public Point ToScreen(int localX, int localY) => new(Bounds.X + localX, Bounds.Y + localY);

    public Point ToLocal(Point screenPoint) => new(screenPoint.X - Bounds.X, screenPoint.Y - Bounds.Y);

    public CapturedFrame Crop(Rectangle localRect)
    {
        if (localRect.Width <= 0 || localRect.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(localRect), "Kırpma dikdörtgeni pozitif boyutlu olmalı.");
        var full = new Rectangle(0, 0, Width, Height);
        if (!full.Contains(localRect))
            throw new ArgumentOutOfRangeException(nameof(localRect), "Kırpma dikdörtgeni kare sınırlarının dışında.");

        int dstStride = checked(localRect.Width * 4);
        var cropped = new byte[checked(dstStride * localRect.Height)];
        int srcOffsetBase = localRect.X * 4;
        for (int y = 0; y < localRect.Height; y++)
        {
            int srcOffset = (localRect.Y + y) * Stride + srcOffsetBase;
            Buffer.BlockCopy(BgraPixels, srcOffset, cropped, y * dstStride, dstStride);
        }

        var shiftedBounds = new Rectangle(
            Bounds.X + localRect.X,
            Bounds.Y + localRect.Y,
            localRect.Width,
            localRect.Height);

        return new CapturedFrame(localRect.Width, localRect.Height, shiftedBounds, DpiScale, cropped, CaptureApi, CapturedAtUtc);
    }

    public Bitmap ToBitmap()
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, Width, Height);
        var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == Stride)
            {
                Marshal.Copy(BgraPixels, 0, data.Scan0, BgraPixels.Length);
            }
            else
            {
                for (int y = 0; y < Height; y++)
                {
                    IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(BgraPixels, y * Stride, rowPtr, Stride);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }

    public byte[] EncodePng()
    {
        using var bitmap = ToBitmap();
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public static CapturedFrame FromBitmap(Bitmap bitmap, Rectangle bounds, float dpiScale, string captureApi)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width <= 0 || height <= 0 || width * (long)height > MaxPixelCount)
            throw new InvalidOperationException("Yakalama bitmap boyutları geçersiz veya çok büyük.");

        Bitmap? converted = null;
        Bitmap source = bitmap;
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
        {
            converted = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(converted);
            g.DrawImage(bitmap, 0, 0, width, height);
            source = converted;
        }

        try
        {
            int stride = checked(width * 4);
            var pixels = new byte[checked(stride * height)];
            var rect = new Rectangle(0, 0, width, height);
            var data = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == stride)
                {
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(rowPtr, pixels, y * stride, stride);
                    }
                }
            }
            finally
            {
                source.UnlockBits(data);
            }

            float safeDpi = float.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0f;
            return new CapturedFrame(width, height, bounds, safeDpi, pixels, captureApi);
        }
        finally
        {
            converted?.Dispose();
        }
    }
}

/// <summary>
/// Çoklu monitör (negatif koordinatlar dahil) sanal masaüstü sınır ve fare koordinatı yardımcıları.
/// </summary>
internal static class ScreenCaptureGeometry
{
    internal static Rectangle GetVirtualDesktopBounds() => SystemInformation.VirtualScreen;

    internal static bool TryIntersectWithDesktop(Rectangle requested, Rectangle virtualDesktop, out Rectangle clipped)
    {
        if (requested.Width <= 0 || requested.Height <= 0 || virtualDesktop.Width <= 0 || virtualDesktop.Height <= 0)
        {
            clipped = Rectangle.Empty;
            return false;
        }

        clipped = Rectangle.Intersect(requested, virtualDesktop);
        if (clipped.Width <= 0 || clipped.Height <= 0 || clipped.Width * (long)clipped.Height > CapturedFrame.MaxPixelCount)
        {
            clipped = Rectangle.Empty;
            return false;
        }

        return true;
    }

    internal static Point ToAbsoluteMouse(Point screenPoint, Rectangle virtualDesktop)
        => VisualGeometry.Absolute(screenPoint, virtualDesktop);
}

/// <summary>
/// Ekran ve pencere yakalama sağlayıcıları için ortak soyutlama (GDI, ileride DXGI/WGC).
/// </summary>
public interface IScreenCaptureProvider
{
    string ProviderName { get; }
    bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds);
    CapturedFrame CaptureWindow(IntPtr hwnd);
    CapturedFrame CaptureDesktopRegion(Rectangle bounds);
    CapturedFrame CaptureVirtualDesktop();
}

/// <summary>
/// Sıfır harici bağımlılıklı saf .NET 8 GDI yakalama sağlayıcısı.
/// </summary>
public sealed class GdiScreenCaptureProvider : IScreenCaptureProvider
{
    private const uint PwRenderFullContent = 2;
    private const int DwmwaExtendedFrameBounds = 9;
    private const uint Srccopy = 0x00CC0020;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    public string ProviderName => "Gdi";

    public bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd))
            return false;
        if (!GetWindowRect(hwnd, out var raw))
            return false;

        var rawRect = ToRectangle(raw);
        if (TryGetExtendedFrameBounds(hwnd, out var dwmRect) && dwmRect.Width > 0 && dwmRect.Height > 0)
        {
            bounds = dwmRect;
            return true;
        }

        if (rawRect.Width <= 0 || rawRect.Height <= 0)
            return false;

        bounds = rawRect;
        return true;
    }

    public CapturedFrame CaptureWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            throw new InvalidOperationException("Hedef pencere geçersiz veya kapatılmış.");
        if (IsIconic(hwnd))
            throw new InvalidOperationException("Pencere simge durumunda; görüntü alınamadı.");
        if (!GetWindowRect(hwnd, out var raw))
            throw new InvalidOperationException("Pencere konumu ve boyutu okunamadı.");

        var windowRect = ToRectangle(raw);
        if (windowRect.Width <= 0 || windowRect.Height <= 0 || windowRect.Width * (long)windowRect.Height > CapturedFrame.MaxPixelCount)
            throw new InvalidOperationException("Pencere boyutu yakalama için uygun değil.");

        uint dpi = VisualNative.GetDpiForWindow(hwnd);
        float dpiScale = dpi > 0 ? dpi / 96f : 1.0f;

        using var bitmap = new Bitmap(windowRect.Width, windowRect.Height, PixelFormat.Format32bppArgb);
        string api;
        using (var g = Graphics.FromImage(bitmap))
        {
            IntPtr dstDc = g.GetHdc();
            try
            {
                if (Win32SharedNative.PrintWindow(hwnd, dstDc, PwRenderFullContent))
                {
                    api = "Gdi.PrintWindow";
                }
                else if (Win32SharedNative.PrintWindow(hwnd, dstDc, 0))
                {
                    api = "Gdi.PrintWindowLegacy";
                }
                else
                {
                    // Chromium/Electron GPU pencerelerinde GetWindowDC + BitBlt tamamen siyah (mean=0) kare üretir; yasaktır.
                    throw new InvalidOperationException("Pencere görüntüsü PrintWindow ile alınamadı.");
                }
            }
            finally
            {
                g.ReleaseHdc(dstDc);
            }
        }

        var frame = CapturedFrame.FromBitmap(bitmap, windowRect, dpiScale, api);
        if (api == "Gdi.PrintWindow" && IsBlankBlackRgbFrame(frame))
        {
            using var fallbackBitmap = new Bitmap(windowRect.Width, windowRect.Height, PixelFormat.Format32bppArgb);
            bool fallbackOk;
            using (var g2 = Graphics.FromImage(fallbackBitmap))
            {
                IntPtr dstDc2 = g2.GetHdc();
                try
                {
                    fallbackOk = Win32SharedNative.PrintWindow(hwnd, dstDc2, 0);
                }
                finally
                {
                    g2.ReleaseHdc(dstDc2);
                }
            }
            if (fallbackOk)
            {
                var legacyFrame = CapturedFrame.FromBitmap(fallbackBitmap, windowRect, dpiScale, "Gdi.PrintWindowLegacy");
                if (!IsBlankBlackRgbFrame(legacyFrame))
                    frame = legacyFrame;
            }
        }

        if (TryGetExtendedFrameBounds(hwnd, out var dwmRect)
            && dwmRect != windowRect
            && windowRect.Contains(dwmRect))
        {
            var localCrop = new Rectangle(
                dwmRect.X - windowRect.X,
                dwmRect.Y - windowRect.Y,
                dwmRect.Width,
                dwmRect.Height);
            return frame.Crop(localCrop);
        }

        return frame;
    }

    private static bool IsBlankBlackRgbFrame(CapturedFrame frame)
    {
        var bytes = frame.BgraPixels;
        int step = Math.Max(4, (bytes.Length / 1024) & ~3);
        for (int i = 0; i + 3 < bytes.Length; i += step)
        {
            if ((bytes[i] | bytes[i + 1] | bytes[i + 2]) != 0)
                return false;
        }
        return true;
    }

    public CapturedFrame CaptureDesktopRegion(Rectangle bounds)
    {
        var desktop = ScreenCaptureGeometry.GetVirtualDesktopBounds();
        if (!ScreenCaptureGeometry.TryIntersectWithDesktop(bounds, desktop, out var clipped))
            throw new InvalidOperationException("Yakalama bölgesi masaüstü sınırlarının dışında veya geçersiz.");

        using var bitmap = new Bitmap(clipped.Width, clipped.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(clipped.Left, clipped.Top, 0, 0, clipped.Size, CopyPixelOperation.SourceCopy);
        }

        float dpiScale = TryGetMonitorDpiScale(clipped);
        return CapturedFrame.FromBitmap(bitmap, clipped, dpiScale, "Gdi.CopyFromScreen");
    }

    public CapturedFrame CaptureVirtualDesktop()
        => CaptureDesktopRegion(ScreenCaptureGeometry.GetVirtualDesktopBounds());

    /// <summary>
    /// 3-Katmanlı hızlı ROI yakalama:
    /// Katman A: Hedef pencere ön plandaysa doğrudan CopyFromScreen (~6 ms, Chromium GPU uyumlu).
    /// Katman B: Örtülüyse PrintWindow(PW_RENDERFULLCONTENT) (~12-18 ms) ve ROI kırpımı.
    /// </summary>
    public CapturedFrame CaptureWindowFastRoi(IntPtr hwnd, Rectangle? preferredScreenRoi = null)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd))
            throw new InvalidOperationException("Hedef pencere yakalama için uygun değil.");
        if (!TryGetWindowBounds(hwnd, out var winBounds))
            throw new InvalidOperationException("Hedef pencere sınırları okunamadı.");

        var desired = preferredScreenRoi is { Width: > 0, Height: > 0 } roi
            ? Rectangle.Intersect(roi, winBounds)
            : winBounds;
        if (desired.Width <= 0 || desired.Height <= 0)
            desired = winBounds;

        if (Win32SharedNative.GetForegroundWindow() == hwnd)
        {
            var desktop = ScreenCaptureGeometry.GetVirtualDesktopBounds();
            if (ScreenCaptureGeometry.TryIntersectWithDesktop(desired, desktop, out var clipped)
                && clipped.Width >= Math.Min(16, desired.Width)
                && clipped.Height >= Math.Min(16, desired.Height))
            {
                return CaptureDesktopRegion(clipped);
            }
        }

        var fullWindow = CaptureWindow(hwnd);
        var localCrop = Rectangle.Intersect(
            new Rectangle(desired.X - fullWindow.Bounds.X, desired.Y - fullWindow.Bounds.Y, desired.Width, desired.Height),
            new Rectangle(0, 0, fullWindow.Width, fullWindow.Height));
        return localCrop.Width >= 16 && localCrop.Height >= 16 && localCrop != new Rectangle(0, 0, fullWindow.Width, fullWindow.Height)
            ? fullWindow.Crop(localCrop)
            : fullWindow;
    }

    private static bool TryGetExtendedFrameBounds(IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        try
        {
            if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out var dwm, Marshal.SizeOf<Rect>()) == 0)
            {
                var rect = ToRectangle(dwm);
                if (rect.Width > 0 && rect.Height > 0)
                {
                    bounds = rect;
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private static float TryGetMonitorDpiScale(Rectangle bounds)
    {
        try
        {
            var nativeRect = new Rect
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Right = bounds.Right,
                Bottom = bounds.Bottom
            };
            IntPtr monitor = MonitorFromRect(ref nativeRect, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero && Win32SharedNative.GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96f;
        }
        catch
        {
        }
        return 1.0f;
    }

    private static Rectangle ToRectangle(Rect r) => Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect lprc, uint dwFlags);

}

/// <summary>
/// Pencere dondurma yakalaması sırasında imleç hedef içindeyse geçici olarak dışarı park eder (hover kirlenmesi koruması).
/// </summary>
public sealed class HoverGuard : IDisposable
{
    private readonly Action<Point> _setCursor;
    private bool _disposed;

    public bool Moved { get; }
    public Point OriginalPosition { get; }
    public Point? ParkedPosition { get; }

    private HoverGuard(bool moved, Point originalPosition, Point? parkedPosition, Action<Point> setCursor)
    {
        Moved = moved;
        OriginalPosition = originalPosition;
        ParkedPosition = parkedPosition;
        _setCursor = setCursor;
    }

    public static HoverGuard ParkIfInside(Rectangle windowBounds, int settleMs = 30)
        => ParkIfInside(
            windowBounds,
            ScreenCaptureGeometry.GetVirtualDesktopBounds(),
            settleMs,
            GetNativeCursor,
            SetNativeCursor,
            Thread.Sleep);

    internal static HoverGuard ParkIfInside(
        Rectangle windowBounds,
        Rectangle virtualDesktop,
        int settleMs,
        Func<Point> getCursor,
        Action<Point> setCursor,
        Action<int> sleep)
    {
        ArgumentNullException.ThrowIfNull(getCursor);
        ArgumentNullException.ThrowIfNull(setCursor);
        ArgumentNullException.ThrowIfNull(sleep);

        Point original = getCursor();
        if (windowBounds.Width <= 0 || windowBounds.Height <= 0 || !windowBounds.Contains(original))
            return new HoverGuard(false, original, null, setCursor);

        Point? candidate = FindOutsideCorner(windowBounds, virtualDesktop);
        if (candidate == null)
            return new HoverGuard(false, original, null, setCursor);

        setCursor(candidate.Value);
        if (settleMs > 0)
            sleep(settleMs);

        return new HoverGuard(true, original, candidate.Value, setCursor);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (Moved)
            _setCursor(OriginalPosition);
    }

    private static Point? FindOutsideCorner(Rectangle windowBounds, Rectangle virtualDesktop)
    {
        if (virtualDesktop.Width <= 0 || virtualDesktop.Height <= 0)
            return null;

        Span<Point> candidates =
        [
            new Point(virtualDesktop.Right - 1, virtualDesktop.Bottom - 1),
            new Point(virtualDesktop.Left, virtualDesktop.Top),
            new Point(virtualDesktop.Right - 1, virtualDesktop.Top),
            new Point(virtualDesktop.Left, virtualDesktop.Bottom - 1)
        ];

        foreach (var point in candidates)
        {
            if (virtualDesktop.Contains(point) && !windowBounds.Contains(point))
                return point;
        }

        return null;
    }

    private static Point GetNativeCursor() => GetCursorPos(out var p) ? p : Point.Empty;
    private static void SetNativeCursor(Point p) => _ = SetCursorPos(p.X, p.Y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
}
