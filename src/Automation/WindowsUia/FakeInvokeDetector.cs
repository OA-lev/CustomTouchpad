using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

internal readonly record struct InvokeStructuralSnapshot(
    bool Available,
    string Name,
    bool IsOffscreen,
    bool HasFocus,
    int ToggleState,
    int ExpandState,
    bool IsSelected,
    string Value,
    IntPtr ForegroundHwnd,
    uint ClipboardSeq,
    int VisibleWindowCount);

internal readonly record struct FakeInvokeCheckResult(bool Confirmed, string Signal, double ChangedRatio);

internal static class FakeInvokeDetector
{
    private const int Srccopy = 0x00CC0020;

    internal static FakeInvokeCheckResult DetectStructuralChange(InvokeStructuralSnapshot before, InvokeStructuralSnapshot after)
    {
        if (!after.Available) return new(true, "element-gone", 1.0);
        if (after.ClipboardSeq != before.ClipboardSeq) return new(true, "clipboard-changed", 1.0);
        if (after.VisibleWindowCount != before.VisibleWindowCount) return new(true, "window-count-changed", 1.0);
        if (after.ForegroundHwnd != before.ForegroundHwnd) return new(true, "foreground-changed", 1.0);
        if (after.ToggleState != before.ToggleState || after.ExpandState != before.ExpandState || after.IsSelected != before.IsSelected)
            return new(true, "uia-state-changed", 1.0);
        if (after.IsOffscreen != before.IsOffscreen || after.HasFocus != before.HasFocus)
            return new(true, "visibility-or-focus-changed", 1.0);
        if (!string.Equals(after.Name, before.Name, StringComparison.Ordinal)
            || !string.Equals(after.Value, before.Value, StringComparison.Ordinal))
            return new(true, "name-or-value-changed", 1.0);
        return new(false, "none", 0.0);
    }

    internal static FakeInvokeCheckResult DetectMaskedVisualChange(
        byte[]? pre0Luma,
        byte[]? pre1Luma,
        byte[]? postLuma,
        double minChangedRatio = 0.08)
    {
        if (pre0Luma == null || pre1Luma == null || postLuma == null
            || pre0Luma.Length == 0 || pre0Luma.Length != pre1Luma.Length || pre0Luma.Length != postLuma.Length)
            return new(false, "no-visual-data", 0.0);

        int staticCount = 0;
        int changedCount = 0;
        for (int i = 0; i < pre0Luma.Length; i++)
        {
            if (Math.Abs(pre1Luma[i] - pre0Luma[i]) > 12)
                continue;
            staticCount++;
            if (Math.Abs(postLuma[i] - pre1Luma[i]) > 18)
                changedCount++;
        }

        if (staticCount == 0) return new(false, "all-masked", 0.0);
        double ratio = (double)changedCount / staticCount;
        return ratio >= minChangedRatio
            ? new(true, "visual-changed", ratio)
            : new(false, "visual-unchanged", ratio);
    }

    internal static uint CurrentClipboardSequence() => Win32SharedNative.GetClipboardSequenceNumber();

    internal static byte[]? TryCaptureScreenLumaPatch(Rectangle bounds, long targetHandle, int insetPx = 4)
    {
        if (bounds.Width < 8 || bounds.Height < 8) return null;
        var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (!VisualNative.ExactRootOrOwnedPopup(center, targetHandle))
            return null;

        int pad = Math.Max(0, Math.Min(insetPx, Math.Min(bounds.Width, bounds.Height) / 4));
        var inner = Rectangle.Inflate(bounds, -pad, -pad);
        if (inner.Width > 64 || inner.Height > 64)
        {
            int w = Math.Min(64, inner.Width);
            int h = Math.Min(64, inner.Height);
            inner = new Rectangle(center.X - w / 2, center.Y - h / 2, w, h);
        }

        var rect = Rectangle.Intersect(inner, SystemInformation.VirtualScreen);
        if (rect.Width < 4 || rect.Height < 4) return null;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            screenDc = Win32SharedNative.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            memDc = Win32SharedNative.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;
            hBmp = CreateCompatibleBitmap(screenDc, rect.Width, rect.Height);
            if (hBmp == IntPtr.Zero) return null;
            oldBmp = Win32SharedNative.SelectObject(memDc, hBmp);
            if (!BitBlt(memDc, 0, 0, rect.Width, rect.Height, screenDc, rect.Left, rect.Top, Srccopy))
                return null;
            Win32SharedNative.SelectObject(memDc, oldBmp);
            oldBmp = IntPtr.Zero;

            using var bmp = Image.FromHbitmap(hBmp);
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var luma = new byte[bmp.Width * bmp.Height];
            try
            {
                int rowBytes = data.Width * 4;
                byte[] rowBuf = new byte[rowBytes];
                int outIdx = 0;
                for (int y = 0; y < data.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), rowBuf, 0, rowBytes);
                    for (int x = 0; x < data.Width; x++)
                    {
                        int idx = x * 4;
                        int b = rowBuf[idx];
                        int g = rowBuf[idx + 1];
                        int r = rowBuf[idx + 2];
                        luma[outIdx++] = (byte)((77 * r + 150 * g + 29 * b) >> 8);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return luma;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (oldBmp != IntPtr.Zero && memDc != IntPtr.Zero) Win32SharedNative.SelectObject(memDc, oldBmp);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) Win32SharedNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(
        IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
        IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);
}
