#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class EbruLayeredWindow : NativeWindow, IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private const int WmEraseBkgnd = 0x0014;
    private const int WmMouseActivate = 0x0021;
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;
    private const int MaNoActivate = 3;

    private const uint SwHide = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopMost = new(-1);

    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;

    private readonly IntPtr _memDc;
    private readonly IntPtr _dibBitmap;
    private readonly IntPtr _oldBitmap;
    private readonly IntPtr _dibBits;
    private readonly byte[] _rowScratch;
    private readonly IntPtr _ulwScratch; // ptDst(8) + size(8) + ptSrc(8) + blend(4) + rect(16) = 44 bytes

    private int _x;
    private int _y;
    private bool _visible;
    private bool _needsFullCommit = true;
    private bool _disposed;

    public int Width { get; }
    public int Height { get; }

    public EbruLayeredWindow(int width, int height, int x, int y)
    {
        Width = width;
        Height = height;
        _x = x;
        _y = y;
        _rowScratch = new byte[width * 4];
        _ulwScratch = Marshal.AllocHGlobal(64);

        var cp = new CreateParams
        {
            Caption = "",
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Style = WsPopup,
            ExStyle = WsExLayered | WsExTransparent | WsExTopMost | WsExToolWindow | WsExNoActivate
        };
        CreateHandle(cp);

        IntPtr screenDc = Win32SharedNative.GetDC(IntPtr.Zero);
        try
        {
            _memDc = Win32SharedNative.CreateCompatibleDC(screenDc);
            var bmi = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };
            _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
                throw new InvalidOperationException("CreateDIBSection failed.");
            _oldBitmap = Win32SharedNative.SelectObject(_memDc, _dibBitmap);
        }
        finally
        {
            if (screenDc != IntPtr.Zero) Win32SharedNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void MoveTo(int x, int y)
    {
        if (_x == x && _y == y) return;
        _x = x;
        _y = y;
        _needsFullCommit = true;
    }

    public void ClearSurface()
    {
        if (_disposed || _dibBits == IntPtr.Zero) return;
        int stride = Width * 4;
        Array.Clear(_rowScratch, 0, _rowScratch.Length);
        for (int y = 0; y < Height; y++)
            Marshal.Copy(_rowScratch, 0, IntPtr.Add(_dibBits, y * stride), stride);
        _needsFullCommit = true;
    }

    public void PresentRgba(byte[] rgba, int dirtyX0, int dirtyY0, int dirtyX1, int dirtyY1)
    {
        if (_disposed || Handle == IntPtr.Zero) return;

        int x0 = Math.Clamp(dirtyX0, 0, Width);
        int y0 = Math.Clamp(dirtyY0, 0, Height);
        int x1 = Math.Clamp(dirtyX1, 0, Width);
        int y1 = Math.Clamp(dirtyY1, 0, Height);
        if (x1 <= x0 || y1 <= y0) return;

        int spanPx = x1 - x0;
        int spanBytes = spanPx * 4;
        int stride = Width * 4;

        for (int y = y0; y < y1; y++)
        {
            int srcOffset = y * stride + x0 * 4;
            for (int i = 0; i < spanBytes; i += 4)
            {
                byte a = rgba[srcOffset + i + 3];
                if (a == 0)
                {
                    _rowScratch[i] = 0;
                    _rowScratch[i + 1] = 0;
                    _rowScratch[i + 2] = 0;
                    _rowScratch[i + 3] = 0;
                }
                else if (a == 255)
                {
                    _rowScratch[i] = rgba[srcOffset + i + 2];
                    _rowScratch[i + 1] = rgba[srcOffset + i + 1];
                    _rowScratch[i + 2] = rgba[srcOffset + i];
                    _rowScratch[i + 3] = 255;
                }
                else
                {
                    int b = rgba[srcOffset + i + 2];
                    int g = rgba[srcOffset + i + 1];
                    int r = rgba[srcOffset + i];
                    _rowScratch[i] = (byte)((b * a + 127) / 255);
                    _rowScratch[i + 1] = (byte)((g * a + 127) / 255);
                    _rowScratch[i + 2] = (byte)((r * a + 127) / 255);
                    _rowScratch[i + 3] = a;
                }
            }
            IntPtr dstRow = IntPtr.Add(_dibBits, y * stride + x0 * 4);
            Marshal.Copy(_rowScratch, 0, dstRow, spanBytes);
        }

        if (!_visible)
        {
            SetWindowPos(Handle, HwndTopMost, _x, _y, Width, Height, SwpNoActivate | SwpShowWindow);
            _visible = true;
        }

        CommitLayered(x0, y0, x1, y1);
    }

    public void ClearAndHide()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        ClearSurface();
        if (_visible)
        {
            CommitLayered(0, 0, Width, Height);
            ShowWindow(Handle, SwHide);
            _visible = false;
            _needsFullCommit = true;
        }
    }

    private void CommitLayered(int dirtyX0, int dirtyY0, int dirtyX1, int dirtyY1)
    {
        IntPtr screenDc = Win32SharedNative.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var ptDst = new PointStruct { X = _x, Y = _y };
            var size = new SizeStruct { Cx = Width, Cy = Height };
            var ptSrc = new PointStruct { X = 0, Y = 0 };
            var blend = new BlendFunction { BlendOp = AcSrcOver, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = AcSrcAlpha };
            var dirty = new RectStruct { Left = dirtyX0, Top = dirtyY0, Right = dirtyX1, Bottom = dirtyY1 };

            IntPtr pDst = _ulwScratch;
            IntPtr pSize = IntPtr.Add(_ulwScratch, 8);
            IntPtr pSrc = IntPtr.Add(_ulwScratch, 16);
            IntPtr pBlend = IntPtr.Add(_ulwScratch, 24);
            IntPtr pDirty = IntPtr.Add(_ulwScratch, 32);

            Marshal.StructureToPtr(ptDst, pDst, false);
            Marshal.StructureToPtr(size, pSize, false);
            Marshal.StructureToPtr(ptSrc, pSrc, false);
            Marshal.StructureToPtr(blend, pBlend, false);
            Marshal.StructureToPtr(dirty, pDirty, false);

            var info = new UpdateLayeredWindowInfo
            {
                cbSize = (uint)Marshal.SizeOf<UpdateLayeredWindowInfo>(),
                hdcDst = screenDc,
                pptDst = pDst,
                psize = pSize,
                hdcSrc = _memDc,
                pptSrc = pSrc,
                crKey = 0,
                pblend = pBlend,
                dwFlags = UlwAlpha,
                prcDirty = _needsFullCommit ? IntPtr.Zero : pDirty
            };

            if (!UpdateLayeredWindowIndirect(Handle, ref info))
                UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref size, _memDc, ref ptSrc, 0, ref blend, UlwAlpha);
            _needsFullCommit = false;
        }
        finally
        {
            Win32SharedNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest) { m.Result = (IntPtr)HtTransparent; return; }
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        if (m.Msg == WmEraseBkgnd) { m.Result = (IntPtr)1; return; }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != IntPtr.Zero) DestroyHandle();
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) Win32SharedNative.SelectObject(_memDc, _oldBitmap);
            DeleteDC(_memDc);
        }
        if (_dibBitmap != IntPtr.Zero) DeleteObject(_dibBitmap);
        if (_ulwScratch != IntPtr.Zero) Marshal.FreeHGlobal(_ulwScratch);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeStruct { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct UpdateLayeredWindowInfo
    {
        public uint cbSize;
        public IntPtr hdcDst;
        public IntPtr pptDst;
        public IntPtr psize;
        public IntPtr hdcSrc;
        public IntPtr pptSrc;
        public uint crKey;
        public IntPtr pblend;
        public uint dwFlags;
        public IntPtr prcDirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader bmiHeader;
        public uint bmiColors;
    }

    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hDc, ref BitmapInfo pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, uint nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref PointStruct pptDst, ref SizeStruct psize, IntPtr hdcSrc, ref PointStruct pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindowIndirect(IntPtr hWnd, ref UpdateLayeredWindowInfo pUlwInfo);
}
