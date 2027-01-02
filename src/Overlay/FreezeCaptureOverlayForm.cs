using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed record FreezeCaptureResult(CapturedFrame Frame, Rectangle LocalButtonRect, string Name, bool Censored, string? AppHint = null, AppWindowState? WindowState = null);

public sealed record SliderTrackCaptureResult(
    CapturedFrame Frame,
    Point LocalStart,
    Point LocalEnd,
    string Name,
    string? AppHint,
    IntPtr TargetHwnd,
    double DpiScale,
    Point? LocalWakePoint);

/// <summary>Freezes a captured window or desktop for drawing a button box, with optional outside-area redaction.</summary>
public sealed class FreezeCaptureOverlayForm : Form
{
    private readonly CapturedFrame _frame;
    private readonly Bitmap _backdrop;
    private readonly TextBox _nameInput;
    private readonly CheckBox _censorCheck;
    private readonly Button _saveButton;
    private readonly Button _cancelButton;
    private readonly Label _hintLabel;
    private readonly FlowLayoutPanel _toolbar;

    private bool _dragging;
    private bool _hasHover;
    private Point _hoverPos;
    private Point _dragStart;
    private Rectangle _selectedRect;

    private sealed class BufferedToolbarPanel : FlowLayoutPanel
    {
        public BufferedToolbarPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = false;
        }
    }

    private readonly bool _trackMode;
    private readonly bool _clickPointMode;
    private readonly Rectangle _anchorRect;
    private Point? _trackStart;
    private Point? _trackEnd;
    private Point? _trackWakePoint;
    private System.Windows.Forms.Timer? _escPollTimer;
    private bool _escWasDownOnShow;

    public Rectangle SelectedLocalRect => _selectedRect;
    public FreezeCaptureResult? Result { get; private set; }
    public SliderTrackCaptureResult? TrackResult { get; private set; }
    public PointF? ClickOffsetRatio { get; private set; }

    private readonly bool _dark;
    private readonly float _dpiScale;
    private int S(int px) => (int)Math.Round(px * _dpiScale);

    public FreezeCaptureOverlayForm(
        CapturedFrame frozenFrame,
        string? defaultName = null,
        bool trackMode = false,
        bool clickPointMode = false,
        Rectangle? anchorLocalRect = null)
    {
        _frame = frozenFrame ?? throw new ArgumentNullException(nameof(frozenFrame));
        _backdrop = frozenFrame.ToBitmap();
        UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        _dark = UiTheme.Dark;
        _dpiScale = Math.Max(1f, DeviceDpi / 96f);
        _trackMode = trackMode && !clickPointMode;
        _clickPointMode = clickPointMode;
        var fullFrame = new Rectangle(0, 0, _frame.Width, _frame.Height);
        _anchorRect = anchorLocalRect.HasValue ? Rectangle.Intersect(anchorLocalRect.Value, fullFrame) : fullFrame;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = frozenFrame.Bounds;
        Cursor = Cursors.Cross;

        Color barBg = _dark ? Color.FromArgb(0x13, 0x1A, 0x24) : Color.FromArgb(0xF5, 0xEF, 0xE4);
        Color fg = _dark ? Color.FromArgb(0xEC, 0xE7, 0xDC) : Color.FromArgb(0x1D, 0x1A, 0x16);
        Color muted = _dark ? Color.FromArgb(0xB5, 0xB0, 0xA4) : Color.FromArgb(0x52, 0x4B, 0x41);
        Color inputBg = _dark ? Color.FromArgb(0x19, 0x22, 0x2E) : Color.FromArgb(0xFF, 0xFD, 0xF9);
        Color saveBg = _dark ? Color.FromArgb(0x26, 0x5C, 0x82) : Color.FromArgb(0x16, 0x33, 0x57);
        Color saveFg = Color.FromArgb(0xFB, 0xF8, 0xF1);
        Color cancelBg = _dark ? Color.FromArgb(0x23, 0x30, 0x40) : Color.FromArgb(0xE3, 0xDA, 0xCB);

        var toolbar = new BufferedToolbarPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(S(12), S(8), S(12), S(8)),
            BackColor = barBg,
            Cursor = Cursors.Default
        };
        _toolbar = toolbar;

        _hintLabel = new Label
        {
            Text = _clickPointMode
                ? (string.IsNullOrWhiteSpace(defaultName)
                    ? "Click the exact point to tap inside the box"
                    : $"Click the exact point to tap inside \"{defaultName.Trim()}\"")
                : _trackMode
                    ? "Drag along the slider track · Right-click: wake point"
                    : "Drag to select the button box",
            ForeColor = fg,
            AutoSize = true,
            MinimumSize = new Size(S(210), S(28)),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, S(2), S(12), S(2))
        };

        var nameLabel = new Label
        {
            Text = "Name:",
            ForeColor = muted,
            AutoSize = true,
            MinimumSize = new Size(0, S(28)),
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = !_clickPointMode,
            Margin = new Padding(0, S(2), S(6), S(2))
        };

        _nameInput = new TextBox
        {
            Width = S(175),
            Text = string.IsNullOrWhiteSpace(defaultName) ? (_trackMode ? "Slider" : "Button") : defaultName.Trim(),
            BackColor = inputBg,
            ForeColor = fg,
            BorderStyle = BorderStyle.FixedSingle,
            Visible = !_clickPointMode,
            Margin = new Padding(0, S(3), S(12), S(2))
        };

        _censorCheck = new CheckBox
        {
            AutoSize = true,
            MinimumSize = new Size(0, S(28)),
            Text = "Mask outer area",
            ForeColor = fg,
            Checked = false,
            Visible = !_trackMode && !_clickPointMode,
            Margin = new Padding(0, S(2), S(14), S(2))
        };
        _censorCheck.CheckedChanged += (_, _) => InvalidateCanvas();

        _saveButton = new Button
        {
            Width = _clickPointMode ? S(136) : S(96),
            Height = S(28),
            Text = _clickPointMode ? "Use center (Enter)" : "Save",
            Enabled = _clickPointMode,
            FlatStyle = FlatStyle.Flat,
            BackColor = saveBg,
            ForeColor = saveFg,
            Margin = new Padding(0, S(1), S(8), S(1))
        };
        _saveButton.FlatAppearance.BorderSize = 0;
        _saveButton.Click += (_, _) => ConfirmFromUi();

        _cancelButton = new Button
        {
            Width = S(96),
            Height = S(28),
            Text = "Cancel (Esc)",
            FlatStyle = FlatStyle.Flat,
            BackColor = cancelBg,
            ForeColor = fg,
            Margin = new Padding(0, S(1), 0, S(1))
        };
        _cancelButton.FlatAppearance.BorderSize = 0;
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        toolbar.Controls.AddRange(new Control[] { _hintLabel, nameLabel, _nameInput, _censorCheck, _saveButton, _cancelButton });
        Controls.Add(toolbar);
        CancelButton = _cancelButton;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                CancelCapture();
            }
            else if (e.KeyCode == Keys.Enter && _saveButton.Enabled && !_nameInput.Focused)
            {
                ConfirmFromUi();
            }
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN: prevent toolbar flicker during canvas redraws
            return cp;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) == Keys.Escape)
        {
            CancelCapture();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        BringToFront();
        Focus();
        _escWasDownOnShow = (Win32SharedNative.GetAsyncKeyState(0x1B) & 0x8000) != 0;
        _escPollTimer?.Dispose();
        _escPollTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _escPollTimer.Tick += (_, _) =>
        {
            bool down = (Win32SharedNative.GetAsyncKeyState(0x1B) & 0x8000) != 0;
            if (!down)
                _escWasDownOnShow = false;
            else if (!_escWasDownOnShow)
                CancelCapture();
        };
        _escPollTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _escPollTimer?.Stop();
        _escPollTimer?.Dispose();
        _escPollTimer = null;
        base.OnFormClosed(e);
    }

    private void CancelCapture()
    {
        if (IsDisposed) return;
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private void InvalidateCanvas()
    {
        int top = _toolbar?.Bottom ?? 0;
        Invalidate(new Rectangle(0, top, ClientSize.Width, Math.Max(0, ClientSize.Height - top)));
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static string? TryGetWindowProcessName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            using var proc = Process.GetProcessById((int)pid);
            return string.IsNullOrWhiteSpace(proc.ProcessName) ? null : proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public static FreezeCaptureResult? CaptureAndSelect(
        IScreenCaptureProvider capture,
        IntPtr? targetHwnd,
        string? defaultName = null,
        IWin32Window? owner = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        CapturedFrame frame;
        string? appHint = null;
        AppWindowState? windowState = null;
        if (targetHwnd is { } hwnd && hwnd != IntPtr.Zero && capture.TryGetWindowBounds(hwnd, out var winBounds))
        {
            appHint = TryGetWindowProcessName(hwnd);
            windowState = WindowGeometryInspector.Inspect(hwnd)?.State;
            using (HoverGuard.ParkIfInside(winBounds, 30))
                frame = capture.CaptureWindow(hwnd);
        }
        else
        {
            frame = capture.CaptureVirtualDesktop();
        }

        using var overlay = new FreezeCaptureOverlayForm(frame, defaultName);
        var dr = owner != null ? overlay.ShowDialog(owner) : overlay.ShowDialog();
        if (dr != DialogResult.OK || overlay.Result == null)
            return null;
        return overlay.Result with { AppHint = appHint ?? overlay.Result.AppHint, WindowState = windowState };
    }

    public static SliderTrackCaptureResult? CaptureSliderTrack(
        IScreenCaptureProvider capture,
        IntPtr? targetHwnd,
        string? defaultName = null,
        IWin32Window? owner = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        CapturedFrame frame;
        string? appHint = null;
        IntPtr resolvedHwnd = IntPtr.Zero;
        if (targetHwnd is { } hwnd && hwnd != IntPtr.Zero && capture.TryGetWindowBounds(hwnd, out var winBounds))
        {
            resolvedHwnd = hwnd;
            appHint = TryGetWindowProcessName(hwnd);
            using (HoverGuard.ParkIfInside(winBounds, 30))
                frame = capture.CaptureWindow(hwnd);
        }
        else
        {
            frame = capture.CaptureVirtualDesktop();
        }

        using var overlay = new FreezeCaptureOverlayForm(frame, defaultName ?? "Slider", trackMode: true);
        var dr = owner != null ? overlay.ShowDialog(owner) : overlay.ShowDialog();
        if (dr != DialogResult.OK || overlay.TrackResult == null)
            return null;

        return overlay.TrackResult with
        {
            AppHint = appHint ?? overlay.TrackResult.AppHint,
            TargetHwnd = resolvedHwnd
        };
    }

    public static PointF? PickClickPoint(
        CapturedFrame frozenFrame,
        Rectangle anchorLocalRect,
        string? templateName = null,
        IWin32Window? owner = null)
    {
        ArgumentNullException.ThrowIfNull(frozenFrame);
        using var overlay = new FreezeCaptureOverlayForm(
            frozenFrame,
            templateName,
            trackMode: false,
            clickPointMode: true,
            anchorLocalRect: anchorLocalRect);
        var dr = owner != null ? overlay.ShowDialog(owner) : overlay.ShowDialog();
        if (dr != DialogResult.OK || !overlay.ClickOffsetRatio.HasValue)
            return null;
        return overlay.ClickOffsetRatio.Value;
    }

    internal static PointF ComputeClickOffsetRatio(Rectangle anchorRect, Point localClickPoint)
    {
        float rx = anchorRect.Width <= 1
            ? 0.5f
            : Math.Clamp((localClickPoint.X - anchorRect.X) / (float)(anchorRect.Width - 1), 0f, 1f);
        float ry = anchorRect.Height <= 1
            ? 0.5f
            : Math.Clamp((localClickPoint.Y - anchorRect.Y) / (float)(anchorRect.Height - 1), 0f, 1f);
        return new PointF(rx, ry);
    }

    internal bool TryConfirmTrackSelection(Point start, Point end, string name, Point? wakePoint, out string error)
    {
        var p0 = ClampToFrame(start);
        var p1 = ClampToFrame(end);
        double length = Math.Sqrt(Math.Pow(p1.X - p0.X, 2) + Math.Pow(p1.Y - p0.Y, 2));
        if (length < 20)
        {
            error = "Slider track must be at least 20 pixels long.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
        {
            error = "Slider name must be 1–120 characters.";
            return false;
        }

        _trackStart = p0;
        _trackEnd = p1;
        _trackWakePoint = wakePoint.HasValue ? ClampToFrame(wakePoint.Value) : null;
        _nameInput.Text = name.Trim();
        _saveButton.Enabled = true;

        TrackResult = new SliderTrackCaptureResult(
            _frame,
            p0,
            p1,
            name.Trim(),
            null,
            IntPtr.Zero,
            Math.Max(1.0, _frame.DpiScale),
            _trackWakePoint);
        error = "";
        return true;
    }

    internal bool TryConfirmSelection(Rectangle localRect, string name, bool censored, out string error)
    {
        var full = new Rectangle(0, 0, _frame.Width, _frame.Height);
        var clipped = Rectangle.Intersect(localRect, full);
        if (clipped.Width < 4 || clipped.Height < 4)
        {
            error = "Button selection must be at least 4×4 pixels.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
        {
            error = "Template name must be 1–120 characters.";
            return false;
        }

        _selectedRect = clipped;
        _nameInput.Text = name.Trim();
        _censorCheck.Checked = censored;
        _saveButton.Enabled = true;

        Result = new FreezeCaptureResult(_frame, clipped, name.Trim(), censored);
        error = "";
        return true;
    }

    private void ConfirmFromUi()
    {
        if (_clickPointMode)
        {
            ClickOffsetRatio = new PointF(0.5f, 0.5f);
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        if (_trackMode)
        {
            if (_trackStart.HasValue && _trackEnd.HasValue
                && TryConfirmTrackSelection(_trackStart.Value, _trackEnd.Value, _nameInput.Text, _trackWakePoint, out string trackError))
            {
                DialogResult = DialogResult.OK;
                Close();
                return;
            }
            _hintLabel.Text = "Drag along the slider track (at least 20 px).";
            return;
        }
        if (TryConfirmSelection(_selectedRect, _nameInput.Text, _censorCheck.Checked, out string error))
        {
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        _hintLabel.Text = error;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_clickPointMode)
        {
            if (e.Button != MouseButtons.Left || e.Y <= _toolbar.Bottom)
                return;
            var pt = ClampToFrame(e.Location);
            if (!_anchorRect.Contains(pt))
                return;
            ClickOffsetRatio = ComputeClickOffsetRatio(_anchorRect, pt);
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        if (_trackMode)
        {
            if (e.Button == MouseButtons.Right)
            {
                _trackWakePoint = ClampToFrame(e.Location);
                UpdateSelectionState();
                InvalidateCanvas();
                return;
            }
            if (e.Button != MouseButtons.Left)
                return;
            _dragging = true;
            var pt = ClampToFrame(e.Location);
            _dragStart = pt;
            _trackStart = pt;
            _trackEnd = pt;
            UpdateSelectionState();
            InvalidateCanvas();
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = true;
        _dragStart = ClampToFrame(e.Location);
        _selectedRect = new Rectangle(_dragStart, Size.Empty);
        UpdateSelectionState();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hoverPos = ClampToFrame(e.Location);
        _hasHover = e.Y > _toolbar.Bottom;
        if (_clickPointMode)
        {
            Cursor = !_hasHover
                ? Cursors.Default
                : (_anchorRect.Contains(_hoverPos) ? Cursors.Cross : Cursors.No);
            InvalidateCanvas();
            return;
        }
        if (_dragging)
        {
            if (_trackMode)
            {
                _trackEnd = SnapTrackPoint(_dragStart, _hoverPos);
            }
            else
            {
                _selectedRect = NormalizeRect(_dragStart, _hoverPos);
            }
            UpdateSelectionState();
        }
        if (_hasHover || _dragging)
            InvalidateCanvas();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hasHover)
        {
            _hasHover = false;
            InvalidateCanvas();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_clickPointMode)
            return;
        if (!_dragging || e.Button != MouseButtons.Left)
            return;
        _dragging = false;
        var current = ClampToFrame(e.Location);
        if (_trackMode)
            _trackEnd = SnapTrackPoint(_dragStart, current);
        else
            _selectedRect = NormalizeRect(_dragStart, current);
        UpdateSelectionState();
        InvalidateCanvas();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImage(_backdrop, new Rectangle(0, 0, _backdrop.Width, _backdrop.Height), 0, 0, _backdrop.Width, _backdrop.Height, GraphicsUnit.Pixel);

        if (_clickPointMode)
        {
            using var outerRegion = new Region(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
            if (_anchorRect.Width >= 1 && _anchorRect.Height >= 1)
                outerRegion.Exclude(_anchorRect);
            using (var dimBrush = new SolidBrush(Color.FromArgb(165, 0x0A, 0x0E, 0x16)))
                g.FillRegion(dimBrush, outerRegion);

            Color borderColor = _dark ? Color.FromArgb(255, 0x5B, 0xC0, 0xCC) : Color.FromArgb(255, 0x1B, 0x5A, 0x6E);
            using (var borderPen = new Pen(borderColor, 2f))
                g.DrawRectangle(borderPen, _anchorRect);

            DrawAnchorCenterReference(g);
            if (_hasHover && _anchorRect.Contains(_hoverPos))
            {
                DrawTargetReticle(g, _hoverPos);
                DrawMagnifier(g);
            }
            base.OnPaint(e);
            return;
        }

        if (_trackMode)
        {
            using var dimBrush = new SolidBrush(Color.FromArgb(115, 0x0A, 0x0E, 0x16));
            g.FillRectangle(dimBrush, 0, 0, ClientSize.Width, ClientSize.Height);
            DrawTrackOverlay(g);
            if (_hasHover)
                DrawMagnifier(g);
            base.OnPaint(e);
            return;
        }

        using var region = new Region(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
        if (_selectedRect.Width >= 1 && _selectedRect.Height >= 1)
            region.Exclude(_selectedRect);

        if (_censorCheck.Checked)
        {
            using var maskBrush = new SolidBrush(Color.FromArgb(245, 0x0E, 0x15, 0x20));
            g.FillRegion(maskBrush, region);
            using var gridPen = new Pen(Color.FromArgb(35, 255, 255, 255), 1f);
            g.SetClip(region, CombineMode.Replace);
            for (int x = 32; x < ClientSize.Width; x += 32)
                g.DrawLine(gridPen, x, 0, x, ClientSize.Height);
            for (int y = 32; y < ClientSize.Height; y += 32)
                g.DrawLine(gridPen, 0, y, ClientSize.Width, y);
            g.ResetClip();
        }
        else
        {
            using var dimBrush = new SolidBrush(Color.FromArgb(135, 0x0A, 0x0E, 0x16));
            g.FillRegion(dimBrush, region);
        }

        if (_selectedRect.Width >= 2 && _selectedRect.Height >= 2)
        {
            Color borderColor = _dark ? Color.FromArgb(255, 0x5B, 0xC0, 0xCC) : Color.FromArgb(255, 0x1B, 0x5A, 0x6E);
            using var borderPen = new Pen(borderColor, 2f);
            g.DrawRectangle(borderPen, _selectedRect);
        }

        if (_hasHover)
            DrawMagnifier(g);

        base.OnPaint(e);
    }

    private void DrawTrackOverlay(Graphics g)
    {
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color trackColor = _dark ? Color.FromArgb(255, 0x5B, 0xC0, 0xCC) : Color.FromArgb(255, 0x20, 0x88, 0xA2);
        Color wakeColor = Color.FromArgb(245, 0xE5, 0xA9, 0x3C);

        if (_trackStart.HasValue && _trackEnd.HasValue)
        {
            var p0 = _trackStart.Value;
            var p1 = _trackEnd.Value;
            using var haloPen = new Pen(Color.FromArgb(210, 14, 20, 28), 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var linePen = new Pen(trackColor, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(haloPen, p0, p1);
            g.DrawLine(linePen, p0, p1);

                float dx = p1.X - p0.X;
            float dy = p1.Y - p0.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len >= 40f)
            {
                float nx = -dy / len * S(6);
                float ny = dx / len * S(6);
                using var tickPen = new Pen(Color.FromArgb(220, 245, 242, 234), 1.5f);
                foreach (float f in new[] { 0.25f, 0.5f, 0.75f })
                {
                    float mx = p0.X + dx * f;
                    float my = p0.Y + dy * f;
                    g.DrawLine(tickPen, mx - nx, my - ny, mx + nx, my + ny);
                }
            }

                int r = S(6);
            using var fillStart = new SolidBrush(Color.FromArgb(240, 0xF5, 0xF1, 0xE8));
            using var fillEnd = new SolidBrush(trackColor);
            using var ringPen = new Pen(Color.FromArgb(230, 18, 22, 28), 2f);
            g.FillEllipse(fillStart, p0.X - r, p0.Y - r, r * 2, r * 2);
            g.DrawEllipse(ringPen, p0.X - r, p0.Y - r, r * 2, r * 2);
            g.FillEllipse(fillEnd, p1.X - r, p1.Y - r, r * 2, r * 2);
            g.DrawEllipse(ringPen, p1.X - r, p1.Y - r, r * 2, r * 2);
        }

        if (_trackWakePoint.HasValue)
        {
            var wp = _trackWakePoint.Value;
            int r = S(7);
            using var wpPen = new Pen(wakeColor, 2f) { DashStyle = DashStyle.Dash };
            using var wpBrush = new SolidBrush(Color.FromArgb(220, 20, 22, 24));
            using var wpText = new SolidBrush(wakeColor);
            using var font = new Font("Segoe UI", 8.5f * _dpiScale, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawEllipse(wpPen, wp.X - r, wp.Y - r, r * 2, r * 2);
            var tagRect = new Rectangle(wp.X + r + S(4), wp.Y - S(9), S(62), S(18));
            g.FillRectangle(wpBrush, tagRect);
            g.DrawString("Wake", font, wpText, tagRect.X + S(4), tagRect.Y + S(3));
        }

        g.SmoothingMode = prevSmooth;
    }

    private static Point SnapTrackPoint(Point start, Point current)
    {
        int dx = current.X - start.X;
        int dy = current.Y - start.Y;
        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            if (Math.Abs(dy) <= Math.Max(8, Math.Abs(dx) * 0.12))
                return new Point(current.X, start.Y);
        }
        else
        {
            if (Math.Abs(dx) <= Math.Max(8, Math.Abs(dy) * 0.12))
                return new Point(start.X, current.Y);
        }
        return current;
    }

    private void DrawMagnifier(Graphics g)
    {
        const int sampleSize = 33; // 33x33 keeps the center pixel exact.
        const int halfSample = sampleSize / 2;
        int zoomSize = S(sampleSize * 4);
        int footerH = S(22);
        int totalH = zoomSize + footerH;
        int gap = S(22);
        int edge = S(10);

        int lx = _hoverPos.X + gap;
        if (lx + zoomSize > ClientSize.Width - edge)
            lx = _hoverPos.X - gap - zoomSize;
        lx = Math.Clamp(lx, edge, Math.Max(edge, ClientSize.Width - zoomSize - edge));

        int ly = _hoverPos.Y + gap;
        if (ly + totalH > ClientSize.Height - edge)
            ly = _hoverPos.Y - gap - totalH;
        int minTop = _toolbar.Bottom + S(8);
        ly = Math.Clamp(ly, minTop, Math.Max(minTop, ClientSize.Height - totalH - edge));

        var lensRect = new Rectangle(lx, ly, zoomSize, zoomSize);
        var footerRect = new Rectangle(lx, ly + zoomSize, zoomSize, footerH);

        // Neutral fill for out-of-bounds pixels.
        using (var bg = new SolidBrush(Color.FromArgb(242, 18, 17, 16)))
            g.FillRectangle(bg, lx, ly, zoomSize, totalH);

        var srcDesired = new Rectangle(_hoverPos.X - halfSample, _hoverPos.Y - halfSample, sampleSize, sampleSize);
        var frameBounds = new Rectangle(0, 0, _backdrop.Width, _backdrop.Height);
        var srcClipped = Rectangle.Intersect(srcDesired, frameBounds);
        if (srcClipped.Width > 0 && srcClipped.Height > 0)
        {
            float pxScale = zoomSize / (float)sampleSize;
            var dstRect = new RectangleF(
                lx + (srcClipped.X - srcDesired.X) * pxScale,
                ly + (srcClipped.Y - srcDesired.Y) * pxScale,
                srcClipped.Width * pxScale,
                srcClipped.Height * pxScale);

            var prevInterp = g.InterpolationMode;
            var prevOffset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_backdrop, dstRect, srcClipped, GraphicsUnit.Pixel);
            g.InterpolationMode = prevInterp;
            g.PixelOffsetMode = prevOffset;
        }

        float cell = zoomSize / (float)sampleSize;
        float centerX = lx + halfSample * cell;
        float centerY = ly + halfSample * cell;
        float midX = centerX + cell * 0.5f;
        float midY = centerY + cell * 0.5f;

        using (var crossPen = new Pen(Color.FromArgb(145, 212, 163, 94), 1f))
        {
            g.DrawLine(crossPen, lx, midY, centerX - 1f, midY);
            g.DrawLine(crossPen, centerX + cell + 1f, midY, lx + zoomSize, midY);
            g.DrawLine(crossPen, midX, ly, midX, centerY - 1f);
            g.DrawLine(crossPen, midX, centerY + cell + 1f, midX, ly + zoomSize);
        }
        using (var pxPen = new Pen(Color.FromArgb(245, 242, 192, 87), 1.4f))
            g.DrawRectangle(pxPen, centerX, centerY, cell, cell);

        string label;
        if (_clickPointMode && _anchorRect.Contains(_hoverPos))
        {
            var ratio = ComputeClickOffsetRatio(_anchorRect, _hoverPos);
            label = $"{(int)Math.Round(ratio.X * 100)}%, {(int)Math.Round(ratio.Y * 100)}% · 4×";
        }
        else if (_trackMode && _dragging && _trackStart.HasValue && _trackEnd.HasValue)
        {
            int lenPx = (int)Math.Round(Math.Sqrt(Math.Pow(_trackEnd.Value.X - _trackStart.Value.X, 2) + Math.Pow(_trackEnd.Value.Y - _trackStart.Value.Y, 2)));
            string orient = Math.Abs(_trackEnd.Value.X - _trackStart.Value.X) >= Math.Abs(_trackEnd.Value.Y - _trackStart.Value.Y) ? "Horizontal" : "Vertical";
            label = $"{orient} {lenPx} px · 4×";
        }
        else
        {
            label = _dragging && _selectedRect.Width >= 2 && _selectedRect.Height >= 2
                ? $"{_selectedRect.Width}×{_selectedRect.Height} px · 4×"
                : $"{_hoverPos.X}, {_hoverPos.Y} · 4×";
        }
        using (var fBg = new SolidBrush(Color.FromArgb(248, 22, 20, 18)))
            g.FillRectangle(fBg, footerRect);
        using (var fFont = new Font("Segoe UI", 8.5f * _dpiScale, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fBrush = new SolidBrush(Color.FromArgb(238, 237, 232, 223)))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(label, fFont, fBrush, footerRect, sf);

        using (var sepPen = new Pen(Color.FromArgb(75, 212, 163, 94), 1f))
            g.DrawLine(sepPen, lx, ly + zoomSize, lx + zoomSize, ly + zoomSize);
        using (var outerPen = new Pen(Color.FromArgb(235, 18, 17, 16), 2f))
            g.DrawRectangle(outerPen, lx - 1, ly - 1, zoomSize + 2, totalH + 2);
        using (var rimPen = new Pen(Color.FromArgb(225, 212, 163, 94), 1.4f))
            g.DrawRectangle(rimPen, lx, ly, zoomSize, totalH);
    }

    private void DrawAnchorCenterReference(Graphics g)
    {
        if (_anchorRect.Width < 12 || _anchorRect.Height < 12) return;
        float cx = _anchorRect.X + (_anchorRect.Width - 1) * 0.5f;
        float cy = _anchorRect.Y + (_anchorRect.Height - 1) * 0.5f;
        int arm = S(5);
        using var shadow = new Pen(Color.FromArgb(140, 14, 18, 24), 2f);
        using var pen = new Pen(Color.FromArgb(150, 245, 242, 234), 1f);
        g.DrawLine(shadow, cx - arm, cy, cx + arm, cy);
        g.DrawLine(shadow, cx, cy - arm, cx, cy + arm);
        g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
        g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
    }

    private void DrawTargetReticle(Graphics g, Point center)
    {
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = S(10);
        int tick = S(5);
        int gap = S(3);
        Color targetGold = Color.FromArgb(245, 0xF2, 0xC0, 0x57);

        using (var halo = new Pen(Color.FromArgb(220, 12, 16, 22), 3.2f))
        {
            g.DrawEllipse(halo, center.X - r, center.Y - r, r * 2, r * 2);
            g.DrawLine(halo, center.X - r - tick, center.Y, center.X - gap, center.Y);
            g.DrawLine(halo, center.X + gap, center.Y, center.X + r + tick, center.Y);
            g.DrawLine(halo, center.X, center.Y - r - tick, center.X, center.Y - gap);
            g.DrawLine(halo, center.X, center.Y + gap, center.X, center.Y + r + tick);
        }
        using (var ring = new Pen(targetGold, 1.6f))
        {
            g.DrawEllipse(ring, center.X - r, center.Y - r, r * 2, r * 2);
            g.DrawLine(ring, center.X - r - tick, center.Y, center.X - gap, center.Y);
            g.DrawLine(ring, center.X + gap, center.Y, center.X + r + tick, center.Y);
            g.DrawLine(ring, center.X, center.Y - r - tick, center.X, center.Y - gap);
            g.DrawLine(ring, center.X, center.Y + gap, center.X, center.Y + r + tick);
        }
        using (var dot = new SolidBrush(targetGold))
            g.FillEllipse(dot, center.X - 2, center.Y - 2, 4, 4);

        g.SmoothingMode = prevSmooth;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _escPollTimer?.Stop();
            _escPollTimer?.Dispose();
            _escPollTimer = null;
            _backdrop.Dispose();
        }
        base.Dispose(disposing);
    }

    private void UpdateSelectionState()
    {
        if (_trackMode)
        {
            bool validTrack = false;
            if (_trackStart.HasValue && _trackEnd.HasValue)
            {
                int dx = _trackEnd.Value.X - _trackStart.Value.X;
                int dy = _trackEnd.Value.Y - _trackStart.Value.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                validTrack = len >= 20;
                if (validTrack)
                {
                    string orient = Math.Abs(dx) >= Math.Abs(dy) ? "Horizontal" : "Vertical";
                    string wake = _trackWakePoint.HasValue ? " · Wake point set" : "";
                    _hintLabel.Text = $"{orient} slider: {(int)Math.Round(len)} px{wake}";
                }
                else
                {
                    _hintLabel.Text = "Drag along the slider track (at least 20 px)";
                }
            }
            _saveButton.Enabled = validTrack;
            return;
        }
        bool valid = _selectedRect.Width >= 4 && _selectedRect.Height >= 4;
        _saveButton.Enabled = valid;
        _hintLabel.Text = valid
            ? $"Selection: {_selectedRect.Width}×{_selectedRect.Height} px"
            : "Drag to select the button box";
    }

    private Point ClampToFrame(Point p)
        => new(Math.Clamp(p.X, 0, Math.Max(0, _frame.Width - 1)), Math.Clamp(p.Y, 0, Math.Max(0, _frame.Height - 1)));

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        int x = Math.Min(a.X, b.X);
        int y = Math.Min(a.Y, b.Y);
        int w = Math.Abs(b.X - a.X);
        int h = Math.Abs(b.Y - a.Y);
        return new Rectangle(x, y, w, h);
    }
}
