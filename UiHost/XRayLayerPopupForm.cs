#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// Non-activating, topmost X-Ray layer popup shown when scrolling the mouse wheel
/// during element picking. Uses WS_EX_NOACTIVATE + WM_MOUSEACTIVATE=MA_NOACTIVATE
/// so transient menus and popups stay open while browsing or clicking a layer.
/// </summary>
internal sealed class XRayLayerPopupForm : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const int HeaderHeight = 32;
    private const int RowHeight = 46;
    private const int MaxVisibleRows = 8;
    private const int PopupWidth = 396;
    private const int FooterHeight = 24;

    private float DpiScale => Math.Clamp(DeviceDpi / 96f, 1.0f, 3.0f);
    private int S(int px) => ScalePx(px, DpiScale);
    private static int ScalePx(int px, float dpiScale) => Math.Max(1, (int)Math.Round(px * Math.Clamp(dpiScale, 1.0f, 3.0f)));

    internal static Size ComputePopupSize(int visibleRows, float dpiScale)
    {
        int rows = Math.Clamp(visibleRows, 1, MaxVisibleRows);
        return new Size(
            ScalePx(PopupWidth, dpiScale),
            ScalePx(HeaderHeight, dpiScale) + rows * ScalePx(RowHeight, dpiScale) + ScalePx(FooterHeight, dpiScale));
    }

    internal static int HitTestRowAt(int y, int totalCount, int scrollOffset, float dpiScale)
    {
        int headerH = ScalePx(HeaderHeight, dpiScale);
        int rowH = ScalePx(RowHeight, dpiScale);
        if (y < headerH) return -1;
        int visibleCount = Math.Min(MaxVisibleRows, Math.Max(0, totalCount - scrollOffset));
        int rel = (y - headerH) / rowH;
        if (rel < 0 || rel >= visibleCount) return -1;
        return scrollOffset + rel;
    }

    private readonly Font _headerFont = new("Segoe UI", 8.75f, FontStyle.Bold);
    private readonly Font _rowTitleFont = new("Segoe UI", 8.75f, FontStyle.Bold);
    private readonly Font _rowMetaFont = new("Segoe UI", 7.75f, FontStyle.Regular);
    private readonly Font _scoreFont = new("Segoe UI", 8.0f, FontStyle.Bold);

    private IReadOnlyList<WindowsElementInfo> _layers = Array.Empty<WindowsElementInfo>();
    private int _selectedIndex;
    private int _scrollOffset;
    private int _hoverRowIndex = -1;
    private Action<int>? _onPickIndex;
    private Action? _onUnlock;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExNoActivate | WsExToolWindow | WsExTopMost;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }
        base.WndProc(ref m);
    }

    public XRayLayerPopupForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable, false);
        Size = ComputePopupSize(1, DpiScale);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (_layers.Count > 0)
        {
            Size = ComputePopupSize(_layers.Count, DpiScale);
            Invalidate();
        }
    }

    public void ShowLayers(
        Point anchorScreenPoint,
        IReadOnlyList<WindowsElementInfo> layers,
        int selectedIndex,
        Action<int> onPickIndex,
        Action onUnlock)
    {
        if (IsDisposed || layers == null || layers.Count == 0)
        {
            HidePopup();
            return;
        }

        _layers = layers;
        _selectedIndex = Math.Clamp(selectedIndex, 0, layers.Count - 1);
        _onPickIndex = onPickIndex;
        _onUnlock = onUnlock;

        if (_selectedIndex < _scrollOffset)
            _scrollOffset = _selectedIndex;
        else if (_selectedIndex >= _scrollOffset + MaxVisibleRows)
            _scrollOffset = _selectedIndex - MaxVisibleRows + 1;
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, layers.Count - MaxVisibleRows));

        int visibleCount = Math.Min(MaxVisibleRows, layers.Count);
        Size targetSize = ComputePopupSize(visibleCount, DpiScale);
        if (Size != targetSize)
            Size = targetSize;

        int offset = S(18);
        int margin = S(8);
        Rectangle wa = Screen.FromPoint(anchorScreenPoint).WorkingArea;
        int x = anchorScreenPoint.X + offset;
        int y = anchorScreenPoint.Y + offset;
        if (x + Width > wa.Right - margin) x = anchorScreenPoint.X - Width - offset;
        if (y + Height > wa.Bottom - margin) y = anchorScreenPoint.Y - Height - offset;
        x = Math.Clamp(x, wa.Left + margin, Math.Max(wa.Left + margin, wa.Right - Width - margin));
        y = Math.Clamp(y, wa.Top + margin, Math.Max(wa.Top + margin, wa.Bottom - Height - margin));
        Location = new Point(x, y);

        if (!Visible) Show();
        Invalidate();
    }

    public void HidePopup()
    {
        if (IsDisposed) return;
        _layers = Array.Empty<WindowsElementInfo>();
        _hoverRowIndex = -1;
        if (Visible) Hide();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = HitTestRow(e.Location);
        if (idx != _hoverRowIndex)
        {
            _hoverRowIndex = idx;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverRowIndex != -1)
        {
            _hoverRowIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            _onUnlock?.Invoke();
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitTestRow(e.Location);
            if (idx >= 0 && idx < _layers.Count)
                _onPickIndex?.Invoke(idx);
        }
    }

    private int HitTestRow(Point pt) => HitTestRowAt(pt.Y, _layers.Count, _scrollOffset, DpiScale);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool dark = UiTheme.Dark;
        Color bg = dark ? Color.FromArgb(0x13, 0x1A, 0x24) : Color.FromArgb(0xF5, 0xEF, 0xE4);
        Color headerBg = dark ? Color.FromArgb(0x19, 0x22, 0x2E) : Color.FromArgb(0xEC, 0xE4, 0xD6);
        Color selectedBg = dark ? Color.FromArgb(0x1F, 0x35, 0x4A) : Color.FromArgb(0xDC, 0xEB, 0xF0);
        Color hoverBg = dark ? Color.FromArgb(0x1A, 0x28, 0x37) : Color.FromArgb(0xE6, 0xE0, 0xD3);
        Color border = dark ? Color.FromArgb(0x2F, 0x43, 0x58) : Color.FromArgb(0xC2, 0xB8, 0xA8);
        Color fg = dark ? Color.FromArgb(0xEC, 0xE7, 0xDC) : Color.FromArgb(0x1D, 0x1A, 0x16);
        Color muted = dark ? Color.FromArgb(0xA6, 0xA2, 0x97) : Color.FromArgb(0x55, 0x4E, 0x44);
        Color green = Color.FromArgb(0x22, 0xC5, 0x5E);
        Color amber = Color.FromArgb(0xEA, 0xB5, 0x48);
        Color gray = dark ? Color.FromArgb(0x78, 0x82, 0x8D) : Color.FromArgb(0x8A, 0x84, 0x7A);

        int headerH = S(HeaderHeight);
        int rowH = S(RowHeight);
        int footerH = S(FooterHeight);

        using (var bgBrush = new SolidBrush(bg))
            g.FillRectangle(bgBrush, ClientRectangle);
        using (var hdrBrush = new SolidBrush(headerBg))
            g.FillRectangle(hdrBrush, 0, 0, Width, headerH);
        using (var borderPen = new Pen(border, 1))
        {
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            g.DrawLine(borderPen, 0, headerH, Width, headerH);
        }

        using (var hdrText = new SolidBrush(fg))
            g.DrawString($"X-Ray Layers (Locked · {_layers.Count})", _headerFont, hdrText, new PointF(S(10), S(8)));
        using (var escBrush = new SolidBrush(muted))
        using (var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            g.DrawString("Esc / R-Click: Unlock", _rowMetaFont, escBrush, new RectangleF(0, 0, Width - S(10), headerH), sfRight);

        int visibleCount = Math.Min(MaxVisibleRows, Math.Max(0, _layers.Count - _scrollOffset));
        for (int row = 0; row < visibleCount; row++)
        {
            int idx = _scrollOffset + row;
            var el = _layers[idx];
            int ry = headerH + row * rowH;
            var rowRect = new Rectangle(1, ry + 1, Width - 2, rowH - 1);

            if (idx == _selectedIndex)
            {
                using var selBrush = new SolidBrush(selectedBg);
                g.FillRectangle(selBrush, rowRect);
                using var barBrush = new SolidBrush(green);
                g.FillRectangle(barBrush, 1, ry + 1, S(3), rowH - 1);
            }
            else if (idx == _hoverRowIndex)
            {
                using var hovBrush = new SolidBrush(hoverBg);
                g.FillRectangle(hovBrush, rowRect);
            }

            if (row > 0)
            {
                using var sepPen = new Pen(Color.FromArgb(40, border), 1);
                g.DrawLine(sepPen, S(8), ry, Width - S(8), ry);
            }

            int score = XRayLayerScorer.ParseScore(el.Method, -1);
            Color dotColor = score >= 55 ? green : score >= 25 ? amber : gray;
            using (var dotBrush = new SolidBrush(dotColor))
                g.FillEllipse(dotBrush, S(11), ry + S(11), S(8), S(8));
            if (score >= 0)
            {
                using var scBrush = new SolidBrush(dotColor);
                g.DrawString(score.ToString(), _scoreFont, scBrush, new PointF(S(23), ry + S(7)));
            }

            string title = string.IsNullOrWhiteSpace(el.Name) ? el.ControlType : el.Name;
            string sizeText = el.Bounds.Width > 0 && el.Bounds.Height > 0
                ? $"{el.Bounds.Width}×{el.Bounds.Height} px"
                : "";

            using (var titleBrush = new SolidBrush(fg))
            using (var sfTitle = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(title, _rowTitleFont, titleBrush, new RectangleF(S(52), ry + S(6), Math.Max(10, Width - S(134)), S(18)), sfTitle);

            if (!string.IsNullOrEmpty(sizeText))
            {
                using var szBrush = new SolidBrush(muted);
                using var sfSz = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(sizeText, _rowMetaFont, szBrush, new RectangleF(Width - S(84), ry + S(7), S(74), S(16)), sfSz);
            }

            string idPart = !string.IsNullOrWhiteSpace(el.Selector.AutomationId) ? $" · #{el.Selector.AutomationId}" : "";
            string clsPart = !string.IsNullOrWhiteSpace(el.Selector.ClassName) ? $" · {el.Selector.ClassName}" : "";
            string meta = $"{el.ControlType}{clsPart}{idPart}";
            if (!string.IsNullOrWhiteSpace(el.Method))
                meta = $"{el.Method}  |  {meta}";

            using (var metaBrush = new SolidBrush(muted))
            using (var sfMeta = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(meta, _rowMetaFont, metaBrush, new RectangleF(S(52), ry + S(24), Math.Max(10, Width - S(62)), S(16)), sfMeta);
        }

        int fy = Height - footerH;
        using (var sepPen = new Pen(border, 1))
            g.DrawLine(sepPen, 0, fy, Width, fy);
        using (var ftrBrush = new SolidBrush(muted))
        using (var sfFtr = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            string ftr = _layers.Count > MaxVisibleRows
                ? $"Wheel: step ({_selectedIndex + 1}/{_layers.Count}) • Click: pick • Esc: unlock"
                : "Wheel: step • Click: pick • Right-click / Esc: unlock";
            g.DrawString(ftr, _rowMetaFont, ftrBrush, new RectangleF(S(10), fy, Math.Max(10, Width - S(20)), footerH), sfFtr);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _headerFont.Dispose();
            _rowTitleFont.Dispose();
            _rowMetaFont.Dispose();
            _scoreFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
