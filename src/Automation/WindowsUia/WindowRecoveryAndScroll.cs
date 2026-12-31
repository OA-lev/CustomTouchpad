using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppWindowState { Normal, Maximized, Fullscreen, Minimized }

public sealed record WindowGeometrySnapshot(
    AppWindowState State,
    int ClientWidth,
    int ClientHeight,
    int Dpi,
    bool HasMaximizeBox);

/// <summary>
/// Win32/DWM window-state detection and safe maximize/restore recovery.
/// Avoids blind F11 or style mutation and leaves fullscreen D3D games untouched.
/// </summary>
public static class WindowGeometryInspector
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int GWL_STYLE = -16;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int SW_MAXIMIZE = 3;
    private const int SW_RESTORE = 9;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    public static WindowGeometrySnapshot? Inspect(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return null;

        if (!GetClientRect(hwnd, out var clientRect))
            return null;
        int clientW = Math.Max(0, clientRect.Right - clientRect.Left);
        int clientH = Math.Max(0, clientRect.Bottom - clientRect.Top);

        int dpi = 96;
        try
        {
            uint rawDpi = VisualNative.GetDpiForWindow(hwnd);
            if (rawDpi > 0) dpi = (int)rawDpi;
        }
        catch { }

        long style = (IntPtr.Size == 8 ? GetWindowLongPtr(hwnd, GWL_STYLE) : (IntPtr)GetWindowLong(hwnd, GWL_STYLE)).ToInt64();
        bool hasMaximizeBox = (style & WS_MAXIMIZEBOX) != 0;
        bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;

        if (IsIconic(hwnd))
            return new WindowGeometrySnapshot(AppWindowState.Minimized, clientW, clientH, dpi, hasMaximizeBox);

        bool isZoomed = Win32SharedNative.IsZoomed(hwnd);
        RECT frame;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out frame, Marshal.SizeOf<RECT>()) != 0)
        {
            if (!GetWindowRect(hwnd, out frame))
                return new WindowGeometrySnapshot(isZoomed ? AppWindowState.Maximized : AppWindowState.Normal, clientW, clientH, dpi, hasMaximizeBox);
        }

        AppWindowState state = isZoomed ? AppWindowState.Maximized : AppWindowState.Normal;
        IntPtr monitor = Win32SharedNative.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                bool coversMonitor =
                    frame.Left <= info.rcMonitor.Left + 2
                    && frame.Top <= info.rcMonitor.Top + 2
                    && frame.Right >= info.rcMonitor.Right - 2
                    && frame.Bottom >= info.rcMonitor.Bottom - 2;

                bool workDiffers =
                    info.rcMonitor.Left != info.rcWork.Left
                    || info.rcMonitor.Top != info.rcWork.Top
                    || info.rcMonitor.Right != info.rcWork.Right
                    || info.rcMonitor.Bottom != info.rcWork.Bottom;

                bool coversTaskbar = workDiffers && coversMonitor;
                if (coversMonitor && (!isZoomed && (!hasCaption || coversTaskbar)))
                    state = AppWindowState.Fullscreen;
                else if (isZoomed)
                    state = AppWindowState.Maximized;
                else
                    state = AppWindowState.Normal;
            }
        }

        return new WindowGeometrySnapshot(state, clientW, clientH, dpi, hasMaximizeBox);
    }

    public static bool IsFullscreenD3DGameActive()
    {
        try
        {
            return SHQueryUserNotificationState(out int state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Changed, string Message) TryRecoverWindow(IntPtr hwnd, WindowGeometrySnapshot? recorded)
    {
        if (hwnd == IntPtr.Zero || IsFullscreenD3DGameActive())
            return (false, "");

        var current = Inspect(hwnd);
        if (current == null)
            return (false, "");

        if (current.State == AppWindowState.Minimized)
        {
            ShowWindow(hwnd, SW_RESTORE);
            return (true, "Pencere simge durumundan açıldı.");
        }

        if (recorded != null && current.State == AppWindowState.Normal && current.HasMaximizeBox)
        {
            bool shouldMaximize =
                recorded.State is AppWindowState.Maximized or AppWindowState.Fullscreen
                || (recorded.ClientWidth > 0 && current.ClientWidth < (int)(recorded.ClientWidth * 0.85))
                || (recorded.ClientHeight > 0 && current.ClientHeight < (int)(recorded.ClientHeight * 0.85));

            if (shouldMaximize)
            {
                ShowWindow(hwnd, SW_MAXIMIZE);
                return (true, "Pencere ekranı kaplayacak şekilde büyütüldü.");
            }
        }

        return (false, "");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int pquns);
}

public sealed record ScrollMotionMetrics(
    double ChangedTileRatio,
    int EstimatedVerticalShiftPx,
    double BestShiftSad);

/// <summary>
/// Measures scroll movement, settling, and end-of-page via an 8x8 tile L1 diff ratio and 1D vertical shift correlation
/// so corner GIFs or cursor blink are not mistaken for scrolling.
/// </summary>
public static class ScrollMotionAnalyzer
{
    public static Rectangle DefaultViewportRoi(int width, int height)
    {
        if (width < 32 || height < 32)
            return new Rectangle(0, 0, Math.Max(0, width), Math.Max(0, height));

        int x = width * 12 / 100;
        int y = height * 12 / 100;
        int w = Math.Max(16, width * 76 / 100);
        int h = Math.Max(16, height * 76 / 100);
        if (x + w > width) w = width - x;
        if (y + h > height) h = height - y;
        return new Rectangle(x, y, w, h);
    }

    public static ScrollMotionMetrics Measure(CapturedFrame before, CapturedFrame after, Rectangle? viewportRoi = null)
    {
        if (before == null || after == null
            || before.Width != after.Width || before.Height != after.Height
            || before.Width < 32 || before.Height < 32)
        {
            return new ScrollMotionMetrics(0, 0, 0);
        }

        var full = new Rectangle(0, 0, before.Width, before.Height);
        var roi = viewportRoi.HasValue ? Rectangle.Intersect(viewportRoi.Value, full) : DefaultViewportRoi(before.Width, before.Height);
        if (roi.Width < 16 || roi.Height < 16)
            return new ScrollMotionMetrics(0, 0, 0);

        byte[] p0 = before.BgraPixels;
        byte[] p1 = after.BgraPixels;
        int s0 = before.Stride;
        int s1 = after.Stride;

        // 1. 8x8 tile grid changed ratio
        const int grid = 8;
        int changedTiles = 0;
        int totalTiles = 0;

        for (int gy = 0; gy < grid; gy++)
        {
            int ty0 = roi.Top + (gy * roi.Height) / grid;
            int ty1 = roi.Top + ((gy + 1) * roi.Height) / grid;
            if (ty1 <= ty0) continue;

            for (int gx = 0; gx < grid; gx++)
            {
                int tx0 = roi.Left + (gx * roi.Width) / grid;
                int tx1 = roi.Left + ((gx + 1) * roi.Width) / grid;
                if (tx1 <= tx0) continue;

                long diffSum = 0;
                int count = 0;
                for (int y = ty0; y < ty1; y += 2)
                {
                    int r0 = y * s0;
                    int r1 = y * s1;
                    for (int x = tx0; x < tx1; x += 2)
                    {
                        int i0 = r0 + x * 4;
                        int i1 = r1 + x * 4;
                        int y0 = (54 * p0[i0 + 2] + 183 * p0[i0 + 1] + 19 * p0[i0]) >> 8;
                        int y1 = (54 * p1[i1 + 2] + 183 * p1[i1 + 1] + 19 * p1[i1]) >> 8;
                        diffSum += Math.Abs(y0 - y1);
                        count++;
                    }
                }

                if (count > 0)
                {
                    totalTiles++;
                    if (diffSum / (double)count > 4.0)
                        changedTiles++;
                }
            }
        }

        double changedTileRatio = totalTiles > 0 ? changedTiles / (double)totalTiles : 0.0;

        // 2. 1D vertical shift correlation on middle strip (35%..55% of ROI height)
        int stripTop = roi.Top + (roi.Height * 35) / 100;
        int stripBottom = roi.Top + (roi.Height * 55) / 100;
        if (stripBottom - stripTop < 8)
        {
            stripTop = roi.Top + roi.Height / 4;
            stripBottom = roi.Top + (roi.Height * 3) / 4;
        }

        int maxShift = Math.Min(120, Math.Max(8, roi.Height / 2));

        double EvalShift(int dy)
        {
            long sum = 0;
            int cnt = 0;
            for (int y = stripTop; y < stripBottom; y += 2)
            {
                int ny = y + dy;
                if (ny < roi.Top || ny >= roi.Bottom) continue;
                int r0 = y * s0;
                int r1 = ny * s1;
                for (int x = roi.Left; x < roi.Right; x += 4)
                {
                    int i0 = r0 + x * 4;
                    int i1 = r1 + x * 4;
                    int y0 = (54 * p0[i0 + 2] + 183 * p0[i0 + 1] + 19 * p0[i0]) >> 8;
                    int y1 = (54 * p1[i1 + 2] + 183 * p1[i1 + 1] + 19 * p1[i1]) >> 8;
                    sum += Math.Abs(y0 - y1);
                    cnt++;
                }
            }
            return cnt > 0 ? sum / (double)cnt : double.MaxValue;
        }

        double zeroSad = EvalShift(0);
        int bestDy = 0;
        double bestSad = zeroSad;

        for (int dy = -maxShift; dy <= maxShift; dy += 4)
        {
            double sad = EvalShift(dy);
            if (sad < bestSad)
            {
                bestSad = sad;
                bestDy = dy;
            }
        }

        int refineStart = Math.Max(-maxShift, bestDy - 3);
        int refineEnd = Math.Min(maxShift, bestDy + 3);
        for (int dy = refineStart; dy <= refineEnd; dy++)
        {
            double sad = EvalShift(dy);
            if (sad < bestSad)
            {
                bestSad = sad;
                bestDy = dy;
            }
        }

        if (bestDy != 0 && bestSad + 1.5 >= zeroSad)
        {
            bestDy = 0;
            bestSad = zeroSad;
        }

        return new ScrollMotionMetrics(changedTileRatio, bestDy, bestSad);
    }

    public static bool IsSettled(CapturedFrame f1, CapturedFrame f2, Rectangle? roi = null)
        => Measure(f1, f2, roi).ChangedTileRatio < 0.03;

    public static bool IsStagnant(ScrollMotionMetrics m)
        => Math.Abs(m.EstimatedVerticalShiftPx) <= 2 && m.ChangedTileRatio < 0.08;
}
