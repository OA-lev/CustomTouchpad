using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class ClipboardLayerController
{
    private readonly ClipboardSlotService _service;
    private readonly Func<IntPtr> _foreground;
    private readonly Action<string> _status;
    private readonly int _timeoutMs;
    private readonly Func<string> _clearMode;
    private readonly Func<int> _clearMinutes;
    private readonly Func<string> _clearAllConfirmMode;
    private readonly Func<long> _clock;
    private long _deadline;

    public const int SlotFlashDurationMs = 800;

    public ClipboardLayerMode Mode { get; private set; } = ClipboardLayerMode.None;
    public bool IsOpen => Mode != ClipboardLayerMode.None;
    public bool IsActiveMode => Mode == ClipboardLayerMode.Active;
    public int? PendingSlot { get; private set; }
    public bool ClearAllPending { get; private set; }
    private long _clearAllArmedMs;
    public (int Slot, string Label, bool Ok, long ExpiresAtMs)? SlotFlash { get; private set; }
    public IntPtr Target { get; private set; }
    public Task? LastOperation { get; private set; }
    public bool Busy { get; private set; }
    private CancellationTokenSource? _activeCopyCts;

    public event Action? Changed;
    public event Action? Closed;

    private void CancelActiveCopy()
    {
        var cts = Interlocked.Exchange(ref _activeCopyCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    public ClipboardLayerController(
        ClipboardSlotService service,
        Func<IntPtr> foreground,
        Action<string> status,
        int timeoutMs = 5000,
        Func<string>? clearMode = null,
        Func<int>? clearMinutes = null,
        Func<string>? clearAllConfirmMode = null,
        Func<long>? clock = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _foreground = foreground ?? throw new ArgumentNullException(nameof(foreground));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _timeoutMs = timeoutMs > 0 ? timeoutMs : 5000;
        _clearMode = clearMode ?? (() => ClipboardPolicy.ClearNever);
        _clearMinutes = clearMinutes ?? (() => ClipboardPolicy.DefaultClearMinutes);
        _clearAllConfirmMode = clearAllConfirmMode ?? (() => ClipboardPolicy.ConfirmAsk);
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public void SetFlash(int slot, string label, bool ok, long nowMs)
    {
        SlotFlash = (slot, label, ok, nowMs + SlotFlashDurationMs);
        Changed?.Invoke();
    }

    public void NotifyAutoCaptured(int slot, long nowMs)
    {
        if (!IsActiveMode) return;
        SetFlash(slot, "Auto", true, nowMs);
        _status($"Auto-captured to slot {slot}.");
    }

    public void Open(ClipboardLayerMode mode, long nowMs)
    {
        if (Busy)
        {
            _status("Clipboard action in progress.");
            return;
        }

        if (mode == ClipboardLayerMode.Active)
        {
            if (Mode == ClipboardLayerMode.Active)
            {
                Close("toggled off");
                return;
            }
            Target = _foreground();
            Mode = ClipboardLayerMode.Active;
            PendingSlot = null;
            ClearAllPending = false;
            _clearAllArmedMs = 0;
            _deadline = long.MaxValue;
            ReportTitle();
            Changed?.Invoke();
            return;
        }

        if (IsOpen)
        {
            Mode = mode;
            PendingSlot = null;
            ClearAllPending = false;
            _clearAllArmedMs = 0;
            _deadline = nowMs + _timeoutMs;
            ReportTitle();
            Changed?.Invoke();
            return;
        }

        Target = _foreground();
        if (Target == IntPtr.Zero)
        {
            _status("Could not read active window; clipboard layer not opened.");
            return;
        }

        Mode = mode;
        PendingSlot = null;
        ClearAllPending = false;
        _clearAllArmedMs = 0;
        _deadline = nowMs + _timeoutMs;
        ReportTitle();
        Changed?.Invoke();
    }

    private void ReportTitle()
    {
        string title = Mode switch
        {
            ClipboardLayerMode.Copy => "Clipboard • Copy: tap a slot",
            ClipboardLayerMode.Paste => "Clipboard • Paste: tap a slot",
            ClipboardLayerMode.Delete => "Clipboard • Delete: tap a slot; swipe bottom edge right = clear all",
            ClipboardLayerMode.Active => "Clipboard Mode active • 1× tap: Paste, 2× tap: Copy, Hold: Clear, 2F hold: Clear all, 3F tap/Esc: Exit",
            _ => string.Empty
        };

        if (!string.IsNullOrEmpty(title))
        {
            _status(title);
        }
    }

    public void Close(string reason)
    {
        if (Mode == ClipboardLayerMode.None) return;
        CancelActiveCopy();
        bool wasActive = Mode == ClipboardLayerMode.Active;
        Mode = ClipboardLayerMode.None;
        PendingSlot = null;
        ClearAllPending = false;
        _clearAllArmedMs = 0;
        SlotFlash = null;
        if (wasActive && string.Equals(ClipboardPolicy.NormalizeClearMode(_clearMode()), ClipboardPolicy.ClearOnModeClose, StringComparison.Ordinal))
        {
            _service.ClearBySource(ClipboardSlotSource.ActiveMode);
        }
        Changed?.Invoke();
        Closed?.Invoke();
        if (!string.IsNullOrEmpty(reason))
        {
            _status("Clipboard layer closed: " + reason);
        }
    }

    public void Tick(long nowMs)
    {
        if (string.Equals(ClipboardPolicy.NormalizeClearMode(_clearMode()), ClipboardPolicy.ClearTtl, StringComparison.Ordinal))
        {
            int mins = ClipboardPolicy.NormalizeClearMinutes(_clearMinutes());
            _service.PurgeExpired(TimeSpan.FromMinutes(mins));
        }

        if (SlotFlash is { } flash && nowMs >= flash.ExpiresAtMs)
        {
            SlotFlash = null;
            Changed?.Invoke();
        }

        if (!IsOpen) return;
        if (Mode == ClipboardLayerMode.Active)
        {
            if (ClearAllPending && nowMs - _clearAllArmedMs > 5000)
            {
                ClearAllPending = false;
                Changed?.Invoke();
            }
            return;
        }
        if (nowMs > _deadline)
        {
            Close("timeout");
            return;
        }

        if (_foreground() != Target)
        {
            Close("window changed");
        }
    }

    public bool Handle(TriggerRef t, long nowMs)
    {
        if (!IsOpen) return false;
        if (Busy)
        {
            _status("Clipboard action in progress; wait a moment.");
            return true;
        }

        if (Mode == ClipboardLayerMode.Active)
        {
            if (t.Kind == TriggerKind.MultiTap && t.Fingers == 3)
            {
                Close("exited");
                return true;
            }

            if (t.Kind == TriggerKind.MultiHold && t.Fingers == 2)
            {
                string confirmMode = ClipboardPolicy.NormalizeClearAllConfirm(_clearAllConfirmMode());
                if (confirmMode == ClipboardPolicy.ConfirmAsk && !ClearAllPending)
                {
                    ClearAllPending = true;
                    _clearAllArmedMs = nowMs;
                    _status("Hold 2 fingers again within 5s to confirm clearing all slots.");
                    Changed?.Invoke();
                    return true;
                }
                CancelActiveCopy();
                _service.ClearAll();
                ClearAllPending = false;
                _clearAllArmedMs = 0;
                SetFlash(0, "Cleared", true, nowMs);
                _status("All clipboard slots cleared.");
                return true;
            }

            if (t.Kind == TriggerKind.RegionHold && t.Region is >= 1 and <= ClipboardSlotService.SlotCount)
            {
                ClearAllPending = false;
                _clearAllArmedMs = 0;
                CancelActiveCopy();
                var res = _service.Clear(t.Region);
                _status(res.Message);
                SetFlash(t.Region, "Cleared", true, nowMs);
                return true;
            }

            if (t.Kind == TriggerKind.RegionTap && t.Region is >= 1 and <= ClipboardSlotService.SlotCount)
            {
                ClearAllPending = false;
                _clearAllArmedMs = 0;
                int slot = t.Region;
                if (t.Count >= 2)
                {
                    Busy = true;
                    CancelActiveCopy();
                    var copyCts = new CancellationTokenSource();
                    _activeCopyCts = copyCts;
                    var copyToken = copyCts.Token;
                    Changed?.Invoke();
                    LastOperation = RunAsync(
                        () => _service.CopySelectionAsync(slot, copyToken, ClipboardSlotSource.ActiveMode),
                        slot,
                        "Copied",
                        "Failed");
                }
                else
                {
                    IntPtr fg = _foreground();
                    if (fg == IntPtr.Zero)
                    {
                        _status("No active foreground window to paste into.");
                        SetFlash(slot, "No window", false, nowMs);
                        return true;
                    }
                    Busy = true;
                    Changed?.Invoke();
                    LastOperation = RunAsync(
                        () => _service.PasteAsync(slot, fg, CancellationToken.None),
                        slot,
                        "Pasted",
                        "Empty");
                }
                return true;
            }

            return false;
        }

        if (t.Kind == TriggerKind.RegionTap || (t.Kind == TriggerKind.RegionClick && t.Button == RegionButton.Left))
        {
            Act(t.Region, nowMs);
            return true;
        }

        if (t.Kind == TriggerKind.RegionHold)
        {
            _service.Clear(t.Region);
            _status($"Slot {t.Region} cleared.");
            Close("");
            return true;
        }

        if (t.Kind == TriggerKind.EdgeSwipe && t.Edge == TouchpadEdge.Bottom && t.Direction == SwipeDirection.Right)
        {
            if (Mode == ClipboardLayerMode.Delete)
            {
                if (!ClearAllPending)
                {
                    ClearAllPending = true;
                    _clearAllArmedMs = nowMs;
                    _deadline = nowMs + _timeoutMs;
                    _status("Swipe bottom edge right again to clear all slots.");
                    Changed?.Invoke();
                }
                else
                {
                    if (nowMs - _clearAllArmedMs < 600)
                    {
                        _status("Lift your finger and swipe right again.");
                        return true;
                    }
                    CancelActiveCopy();
                _service.ClearAll();
                    _status("All slots cleared.");
                    Close("");
                }
            }
            return true;
        }

        if ((t.Kind == TriggerKind.EdgeSwipe && t.Edge == TouchpadEdge.Bottom && t.Direction == SwipeDirection.Left) ||
            (t.Kind == TriggerKind.MultiTap && t.Fingers == 4) ||
            (t.Kind == TriggerKind.RegionClick && t.Button == RegionButton.Right))
        {
            Close("cancelled");
            return true;
        }

        if (t.Kind == TriggerKind.MultiTap && t.Fingers == 3 && t.Count == 1)
        {
            if (Mode == ClipboardLayerMode.Paste)
            {
                Close("cancelled");
            }
            else
            {
                Open(ClipboardLayerMode.Paste, nowMs);
            }
            return true;
        }

        return false;
    }

    private void Act(int slot, long nowMs)
    {
        if (_foreground() != Target)
        {
            Close("window changed");
            return;
        }

        switch (Mode)
        {
            case ClipboardLayerMode.Copy:
                if (_service.IsFilled(slot) && PendingSlot != slot)
                {
                    PendingSlot = slot;
                    _deadline = nowMs + _timeoutMs;
                    _status($"Slot {slot} is full; tap it again to overwrite.");
                    Changed?.Invoke();
                    return;
                }

                Close("");
                Busy = true;
                Changed?.Invoke();
                LastOperation = RunAsync(() => _service.CopySelectionAsync(slot, CancellationToken.None));
                break;

            case ClipboardLayerMode.Paste:
                Close("");
                Busy = true;
                Changed?.Invoke();
                LastOperation = RunAsync(() => _service.PasteAsync(slot, Target, CancellationToken.None));
                break;

            case ClipboardLayerMode.Delete:
                var res = _service.Clear(slot);
                _status(res.Message);
                Close("");
                break;
        }
    }

    private async Task RunAsync(Func<Task<AutomationActionResult>> operation, int flashSlot = 0, string okLabel = "", string failLabel = "")
    {
        try
        {
            var result = await operation().ConfigureAwait(false);
            _status(result.Message);
            if (flashSlot > 0 && IsActiveMode)
            {
                bool ok = result.Status is AutomationStatus.Verified or AutomationStatus.Dispatched;
                SlotFlash = (flashSlot, ok ? okLabel : failLabel, ok, _clock() + SlotFlashDurationMs);
            }
        }
        catch (Exception ex)
        {
            _status("Clipboard action failed: " + ex.Message);
            if (flashSlot > 0 && IsActiveMode)
                SlotFlash = (flashSlot, "Error", false, _clock() + SlotFlashDurationMs);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }
}

internal sealed class ClipboardOverlayForm : Form
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const int HitLeft = 1;
    private const int HitRight = 2;
    private const int HitTop = 4;
    private const int HitBottom = 8;

    private ClipboardLayerController? _controller;
    private ClipboardSlotService? _service;

    private bool _dragging;
    private int _dragEdges;
    private Point _dragStartCursor;
    private Rectangle _dragStartBounds;
    private Rectangle? _customBounds;
    private string? _customBoundsPos;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x80000;    // WS_EX_LAYERED
            cp.ExStyle |= 0x8;        // WS_EX_TOPMOST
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

    private int S(int v) => (int)Math.Round(v * Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96) / 96f));

    private sealed record OverlayPalette(
        Color Back,
        Color CellBack,
        Color MouseBack,
        Color OuterBorderActive,
        Color OuterBorder,
        Color CellBorder,
        Color Accent,
        Color Title,
        Color Text,
        Color Muted,
        Color Empty,
        Color Warn,
        Color Danger,
        Color OkPillBack,
        Color FailPillBack);

    private static OverlayPalette GetPalette() => UiTheme.Dark
        ? new OverlayPalette(
            Back: Color.FromArgb(0x15, 0x14, 0x12),
            CellBack: Color.FromArgb(0x1B, 0x19, 0x17),
            MouseBack: Color.FromArgb(0x12, 0x11, 0x10),
            OuterBorderActive: Color.FromArgb(0x2F, 0x5D, 0x48),
            OuterBorder: Color.FromArgb(0x38, 0x34, 0x2E),
            CellBorder: Color.FromArgb(0x2A, 0x27, 0x23),
            Accent: Color.FromArgb(0x6B, 0xAF, 0x8D),
            Title: Color.FromArgb(0xED, 0xE8, 0xDF),
            Text: Color.FromArgb(0xED, 0xE8, 0xDF),
            Muted: Color.FromArgb(0x8E, 0x88, 0x7E),
            Empty: Color.FromArgb(0x6E, 0x69, 0x61),
            Warn: Color.FromArgb(0xD9, 0xA4, 0x41),
            Danger: Color.FromArgb(0xDC, 0x6A, 0x56),
            OkPillBack: Color.FromArgb(0x23, 0x59, 0x40),
            FailPillBack: Color.FromArgb(0xB5, 0x40, 0x2E))
        : new OverlayPalette(
            Back: Color.FromArgb(0xF5, 0xEF, 0xE4),
            CellBack: Color.FromArgb(0xFB, 0xF8, 0xF1),
            MouseBack: Color.FromArgb(0xED, 0xE5, 0xD6),
            OuterBorderActive: Color.FromArgb(0x89, 0xA8, 0x98),
            OuterBorder: Color.FromArgb(0xC6, 0xBC, 0xAC),
            CellBorder: Color.FromArgb(0xDD, 0xD4, 0xC4),
            Accent: Color.FromArgb(0x1A, 0x59, 0x3E),
            Title: Color.FromArgb(0x1D, 0x1A, 0x16),
            Text: Color.FromArgb(0x1D, 0x1A, 0x16),
            Muted: Color.FromArgb(0x5C, 0x54, 0x49),
            Empty: Color.FromArgb(0x8A, 0x80, 0x72),
            Warn: Color.FromArgb(0x8F, 0x54, 0x07),
            Danger: Color.FromArgb(0x9C, 0x32, 0x23),
            OkPillBack: Color.FromArgb(0x1A, 0x59, 0x3E),
            FailPillBack: Color.FromArgb(0x9C, 0x32, 0x23));

    public ClipboardOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Opacity = 0.96;
        Size = new Size(364, 196);
    }

    private int HitTestEdges(Point p)
    {
        int grip = S(7);
        int corner = S(14);
        if (p.X >= Width - corner && p.Y >= Height - corner)
            return HitRight | HitBottom;

        int edges = 0;
        if (p.X < grip) edges |= HitLeft;
        else if (p.X >= Width - grip) edges |= HitRight;
        if (p.Y < grip) edges |= HitTop;
        else if (p.Y >= Height - grip) edges |= HitBottom;
        return edges;
    }

    private static Cursor CursorForEdges(int edges) => edges switch
    {
        HitLeft | HitTop or HitRight | HitBottom => Cursors.SizeNWSE,
        HitRight | HitTop or HitLeft | HitBottom => Cursors.SizeNESW,
        HitLeft or HitRight => Cursors.SizeWE,
        HitTop or HitBottom => Cursors.SizeNS,
        _ => Cursors.SizeAll
    };

    private Rectangle ClampBoundsToVirtualScreen(Rectangle r)
    {
        Rectangle vs = SystemInformation.VirtualScreen;
        int minVisible = S(48);
        int x = Math.Clamp(r.X, vs.Left - r.Width + minVisible, vs.Right - minVisible);
        int y = Math.Clamp(r.Y, vs.Top, vs.Bottom - minVisible);
        return new Rectangle(x, y, r.Width, r.Height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragEdges = HitTestEdges(e.Location);
        _dragStartCursor = Cursor.Position;
        _dragStartBounds = Bounds;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            Cursor = CursorForEdges(HitTestEdges(e.Location));
            return;
        }

        Point cur = Cursor.Position;
        int dx = cur.X - _dragStartCursor.X;
        int dy = cur.Y - _dragStartCursor.Y;

        string pos = ClipboardPolicy.NormalizeOverlayPosition(AyarlarYoneticisi.AktifAyarlar.pano_overlay_konum);
        bool leftStrip = pos == ClipboardPolicy.PosLeftStrip;

        Rectangle next;
        if (_dragEdges == 0)
        {
            next = new Rectangle(_dragStartBounds.X + dx, _dragStartBounds.Y + dy, _dragStartBounds.Width, _dragStartBounds.Height);
            next = ClampBoundsToVirtualScreen(next);
        }
        else
        {
            int minW = leftStrip ? S(150) : S(260);
            int minH = leftStrip ? S(240) : S(148);
            int maxW = S(760);
            int maxH = S(680);

            int left = _dragStartBounds.Left;
            int top = _dragStartBounds.Top;
            int right = _dragStartBounds.Right;
            int bottom = _dragStartBounds.Bottom;

            if ((_dragEdges & HitLeft) != 0)
                left = Math.Clamp(left + dx, right - maxW, right - minW);
            if ((_dragEdges & HitRight) != 0)
                right = Math.Clamp(right + dx, left + minW, left + maxW);
            if ((_dragEdges & HitTop) != 0)
                top = Math.Clamp(top + dy, bottom - maxH, bottom - minH);
            if ((_dragEdges & HitBottom) != 0)
                bottom = Math.Clamp(bottom + dy, top + minH, top + maxH);

            next = ClampBoundsToVirtualScreen(Rectangle.FromLTRB(left, top, right, bottom));
        }

        Bounds = next;
        _customBounds = next;
        _customBoundsPos = pos;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        string pos = ClipboardPolicy.NormalizeOverlayPosition(AyarlarYoneticisi.AktifAyarlar.pano_overlay_konum);
        _customBounds = Bounds;
        _customBoundsPos = pos;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && e.Y < S(46))
        {
            _customBounds = null;
            _customBoundsPos = null;
            PositionWindow();
            Invalidate();
        }
    }

    public void Bind(ClipboardLayerController controller, ClipboardSlotService service)
    {
        _controller = controller;
        _service = service;
        controller.Changed += Sync;
        service.SlotsChanged += Sync;
    }

    private void Sync()
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(Sync); } catch { }
            return;
        }

        if (_controller?.IsOpen == true)
        {
            if (!_dragging) PositionWindow();
            if (!Visible)
            {
                Show();
                if (!_dragging) PositionWindow();
            }
            Invalidate();
        }
        else
        {
            if (Visible)
            {
                _dragging = false;
                Capture = false;
                Hide();
            }
        }
    }

    private void PositionWindow()
    {
        if (_controller == null) return;
        string pos = ClipboardPolicy.NormalizeOverlayPosition(AyarlarYoneticisi.AktifAyarlar.pano_overlay_konum);
        double targetOpacity = pos == ClipboardPolicy.PosLeftStrip ? 0.98 : 0.96;
        if (Math.Abs(Opacity - targetOpacity) > 0.001) Opacity = targetOpacity;

        if (_customBounds.HasValue && _customBoundsPos == pos)
        {
            Rectangle restored = ClampBoundsToVirtualScreen(_customBounds.Value);
            if (Bounds != restored) Bounds = restored;
            return;
        }

        IntPtr target = _controller.Target;
        Screen screen = target != IntPtr.Zero ? Screen.FromHandle(target) : Screen.PrimaryScreen ?? Screen.AllScreens[0];
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        Rectangle safeWa = ClipboardPolicy.AdjustWorkingAreaForTaskbar(screen.Bounds, screen.WorkingArea, dpi);
        var (loc, sz) = ClipboardPolicy.CalculateOverlayBounds(safeWa, pos, S(364), S(196), S(184));
        if (Size != sz) Size = sz;
        Location = loc;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        OverlayPalette pal = GetPalette();
        bool isActiveMode = _controller?.Mode == ClipboardLayerMode.Active;

        using (var backBrush = new SolidBrush(pal.Back))
        {
            g.FillRectangle(backBrush, ClientRectangle);
        }

        using (var borderPen = new Pen(isActiveMode ? pal.OuterBorderActive : pal.OuterBorder, 1))
        {
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        }

        if (_controller == null || _service == null) return;

        bool showPreview = AyarlarYoneticisi.AktifAyarlar.pano_onizleme;
        int pad = S(8);
        int gap = S(4);

        if (isActiveMode)
        {
            string overlayPos = ClipboardPolicy.NormalizeOverlayPosition(AyarlarYoneticisi.AktifAyarlar.pano_overlay_konum);
            bool leftStrip = overlayPos == ClipboardPolicy.PosLeftStrip;

            int dot = S(6);
            using (var badgeBrush = new SolidBrush(pal.Accent))
            {
                g.FillEllipse(badgeBrush, pad + S(1), S(12), dot, dot);
            }
            using (var titleFontA = new Font(UiTheme.Body.FontFamily, 9.5f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(pal.Title))
            {
                g.DrawString("Clipboard", titleFontA, textBrush, new PointF(pad + dot + S(6), S(6)));
            }

            if (_controller.ClearAllPending)
            {
                string hintA = leftStrip ? "2F hold again: clear all" : "Hold 2 fingers again to clear all";
                using var hintBrush = new SolidBrush(pal.Warn);
                using var sfHint = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(hintA, UiTheme.Small, hintBrush, new RectangleF(pad, S(26), Width - pad * 2, S(16)), sfHint);
            }
            else
            {
                bool anyFilled = false;
                for (int s = 1; s <= ClipboardSlotService.SlotCount; s++)
                {
                    if (_service.IsFilled(s)) { anyFilled = true; break; }
                }
                (string Text, bool Active)[] segs = leftStrip
                    ? new[] { ("1× Paste", anyFilled), (" · ", false), ("2× Copy", !anyFilled), (" · Hold", false) }
                    : new[] { ("1× Paste", anyFilled), (" · ", false), ("2× Copy", !anyFilled), (" · Hold Clear · 2F All · 3F/Esc Close", false) };
                using var boldHintFont = new Font(UiTheme.Small, FontStyle.Bold);
                using var mutedBrush = new SolidBrush(pal.Muted);
                using var accentBrush = new SolidBrush(pal.Accent);
                using var sfSeg = StringFormat.GenericTypographic;
                float cursorX = pad;
                float maxRight = Width - pad;
                foreach (var (text, active) in segs)
                {
                    if (cursorX >= maxRight) break;
                    var fnt = active ? boldHintFont : UiTheme.Small;
                    var br = active ? accentBrush : mutedBrush;
                    var sz = g.MeasureString(text, fnt, int.MaxValue, sfSeg);
                    g.DrawString(text, fnt, br, new PointF(cursorX, S(26)), sfSeg);
                    cursorX += sz.Width;
                }
            }

            if (leftStrip)
            {
                int topY = S(44);
                int rowGap = S(4);
                int availH = Math.Max(S(160), Height - topY - pad);
                int rowH = Math.Max(S(24), (availH - rowGap * 5) / 6);
                for (int i = 1; i <= 6; i++)
                {
                    int h = i == 6 ? (Height - pad - (topY + 5 * (rowH + rowGap))) : rowH;
                    var cellRect = new Rectangle(pad, topY + (i - 1) * (rowH + rowGap), Width - pad * 2, Math.Max(S(20), h));
                    DrawSlotCell(g, pal, i, i.ToString(), cellRect, showPreview, pal.CellBorder, 1);
                }
                DrawResizeGrip(g, pal);
                return;
            }

            bool isHybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            int gridTopY = S(46);
            int cellH = Math.Max(S(38), (Height - gridTopY - pad - gap) / 2);
            if (!isHybrid)
            {
                int cellW = Math.Max(S(50), (Width - pad * 2 - gap * 2) / 3);
                for (int i = 1; i <= 6; i++)
                {
                    int col = (i - 1) % 3;
                    int row = (i - 1) / 3;
                    int w = col == 2 ? (Width - pad * 2 - gap * 2 - cellW * 2) : cellW;
                    int h = row == 1 ? (Height - gridTopY - pad - gap - cellH) : cellH;
                    var cellRect = new Rectangle(pad + col * (cellW + gap), gridTopY + row * (cellH + gap), w, h);
                    DrawSlotCell(g, pal, i, i.ToString(), cellRect, showPreview, pal.CellBorder, 1);
                }
            }
            else
            {
                int topW = Math.Max(S(50), (Width - pad * 2 - gap * 2) / 3);
                int topLastW = Width - pad * 2 - gap * 2 - topW * 2;
                int botY = gridTopY + cellH + gap;
                int botH = Math.Max(S(38), Height - botY - pad);
                int sideW = Math.Max(S(50), (Width - pad * 2 - gap * 2) / 4);
                int midW = Math.Max(S(60), Width - pad * 2 - gap * 2 - sideW * 2);

                DrawSlotCell(g, pal, 1, "1 • TL", new Rectangle(pad, gridTopY, topW, cellH), showPreview, pal.CellBorder, 1);
                DrawSlotCell(g, pal, 2, "2 • TC", new Rectangle(pad + topW + gap, gridTopY, topW, cellH), showPreview, pal.CellBorder, 1);
                DrawSlotCell(g, pal, 3, "3 • TR", new Rectangle(pad + (topW + gap) * 2, gridTopY, topLastW, cellH), showPreview, pal.CellBorder, 1);
                DrawSlotCell(g, pal, 4, "4 • L", new Rectangle(pad, botY, sideW, botH), showPreview, pal.CellBorder, 1);
                DrawSlotCell(g, pal, 5, "5 • R", new Rectangle(pad + sideW + gap + midW + gap, botY, sideW, botH), showPreview, pal.CellBorder, 1);

                var mouseRect = new Rectangle(pad + sideW + gap, botY, midW, botH);
                using (var mouseBg = new SolidBrush(pal.MouseBack))
                using (var mousePen = new Pen(pal.CellBorder, 1) { DashStyle = DashStyle.Dash })
                using (var mouseBrush = new SolidBrush(pal.Muted))
                using (var sfMouse = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillRectangle(mouseBg, mouseRect);
                    g.DrawRectangle(mousePen, mouseRect);
                    g.DrawString("Mouse area", UiTheme.Small, mouseBrush, mouseRect, sfMouse);
                }
            }
            DrawResizeGrip(g, pal);
            return;
        }

        string title = _controller.Mode switch
        {
            ClipboardLayerMode.Copy => "Copy",
            ClipboardLayerMode.Paste => "Paste",
            ClipboardLayerMode.Delete => "Delete",
            _ => ""
        };

        using (var titleFont = new Font(UiTheme.Body.FontFamily, 9.5f, FontStyle.Bold))
        using (var textBrush = new SolidBrush(pal.Title))
        {
            g.DrawString("Clipboard • " + title, titleFont, textBrush, new PointF(pad, S(6)));
        }

        string hint;
        Color hintColor = pal.Muted;
        if (_controller.PendingSlot.HasValue)
        {
            hint = $"Slot {_controller.PendingSlot.Value} is full; tap again to overwrite.";
            hintColor = pal.Warn;
        }
        else if (_controller.ClearAllPending)
        {
            hint = "Swipe bottom edge right again to clear all slots.";
            hintColor = pal.Danger;
        }
        else
        {
            hint = "Hold = clear slot • 4 fingers = cancel";
        }

        using (var hintBrush = new SolidBrush(hintColor))
        using (var sfHint = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.DrawString(hint, UiTheme.Small, hintBrush, new RectangleF(pad, S(26), Width - pad * 2, S(16)), sfHint);
        }

        int legTopY = S(46);
        int legCellW = Math.Max(S(50), (Width - pad * 2 - gap * 2) / 3);
        int legCellH = Math.Max(S(38), (Height - legTopY - pad - gap) / 2);
        for (int i = 1; i <= 6; i++)
        {
            int col = (i - 1) % 3;
            int row = (i - 1) / 3;
            int w = col == 2 ? (Width - pad * 2 - gap * 2 - legCellW * 2) : legCellW;
            int h = row == 1 ? (Height - legTopY - pad - gap - legCellH) : legCellH;
            int cellX = pad + col * (legCellW + gap);
            int cellY = legTopY + row * (legCellH + gap);
            var cellRect = new Rectangle(cellX, cellY, w, h);

            Color cellBorder = pal.CellBorder;
            int borderWidth = 1;
            if (_controller.PendingSlot == i)
            {
                cellBorder = pal.Warn;
                borderWidth = 2;
            }
            else if (_controller.Mode == ClipboardLayerMode.Delete)
            {
                cellBorder = pal.Danger;
            }

            DrawSlotCell(g, pal, i, i.ToString(), cellRect, showPreview, cellBorder, borderWidth);
        }
        DrawResizeGrip(g, pal);
    }

    private void DrawResizeGrip(Graphics g, OverlayPalette pal)
    {
        using var gripPen = new Pen(Color.FromArgb(140, pal.Muted), 1);
        int x = Width - 3;
        int y = Height - 3;
        g.DrawLine(gripPen, x - S(3), y, x, y - S(3));
        g.DrawLine(gripPen, x - S(7), y, x, y - S(7));
        g.DrawLine(gripPen, x - S(11), y, x, y - S(11));
    }

    private void DrawSlotCell(Graphics g, OverlayPalette pal, int slot, string label, Rectangle cellRect, bool showPreview, Color cellBorder, int borderWidth)
    {
        if (_service == null) return;
        string zoneStatus = ClipboardLayer.ResolveSlotStatus(slot, AyarlarYoneticisi.AktifAyarlar);
        if (zoneStatus is "disabled" or "mouse")
        {
            using var offBg = new SolidBrush(pal.MouseBack);
            using var offPen = new Pen(pal.CellBorder, 1) { DashStyle = DashStyle.Dash };
            using var offBrush = new SolidBrush(pal.Muted);
            using var sfOff = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.FillRectangle(offBg, cellRect);
            g.DrawRectangle(offPen, cellRect);
            g.DrawString(label, UiTheme.Small, offBrush, new PointF(cellRect.X + S(4), cellRect.Y + S(2)));
            g.DrawString(zoneStatus == "disabled" ? "Disabled" : "Mouse area", UiTheme.Small, offBrush, cellRect, sfOff);
            return;
        }
        using (var cellBrush = new SolidBrush(pal.CellBack))
        {
            g.FillRectangle(cellBrush, cellRect);
        }

        using (var cellPen = new Pen(cellBorder, borderWidth))
        {
            g.DrawRectangle(cellPen, cellRect);
        }

        var flash = _controller?.SlotFlash;
        bool hasFlash = flash.HasValue && (flash.Value.Slot == slot || flash.Value.Slot == 0);
        if (hasFlash)
        {
            Color flashCol = flash!.Value.Ok ? pal.Accent : pal.Danger;
            using var flashPen = new Pen(flashCol, 2);
            g.DrawRectangle(flashPen, cellRect.X + 1, cellRect.Y + 1, cellRect.Width - 2, cellRect.Height - 2);
        }

        using (var numBrush = new SolidBrush(pal.Muted))
        {
            g.DrawString(label, UiTheme.Small, numBrush, new PointF(cellRect.X + S(4), cellRect.Y + S(2)));
        }

        if (hasFlash)
        {
            Color pillBg = flash!.Value.Ok ? pal.OkPillBack : pal.FailPillBack;
            int pw = Math.Min(S(64), cellRect.Width - S(22));
            var pillRect = new Rectangle(cellRect.Right - pw - S(3), cellRect.Y + S(3), Math.Max(S(24), pw), S(15));
            using var pb = new SolidBrush(pillBg);
            using var tb = new SolidBrush(Color.White);
            using var sfP = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.FillRectangle(pb, pillRect);
            g.DrawString(flash.Value.Label, UiTheme.Small, tb, pillRect, sfP);
        }

        var preview = _service.CapturePreviewForPaint(slot);
        using var ownedThumbnail = preview.Thumbnail;
        if (!preview.Filled)
        {
            using var emptyBrush = new SolidBrush(pal.Empty);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("empty", UiTheme.Small, emptyBrush, cellRect, sf);
            return;
        }

        if (showPreview)
        {
            if (preview.Thumbnail != null)
            {
                int maxThumbW = Math.Max(8, cellRect.Width - S(12));
                int maxThumbH = Math.Max(8, cellRect.Height - S(28));
                int tw = preview.Thumbnail.Width;
                int th = preview.Thumbnail.Height;
                double scale = Math.Min(1.0, Math.Min((double)maxThumbW / tw, (double)maxThumbH / th));
                int drawW = Math.Max(1, (int)(tw * scale));
                int drawH = Math.Max(1, (int)(th * scale));
                int drawX = cellRect.X + (cellRect.Width - drawW) / 2;
                int drawY = cellRect.Y + S(15) + (maxThumbH - drawH) / 2;

                g.DrawImage(preview.Thumbnail, drawX, drawY, drawW, drawH);

                if (cellRect.Height >= S(42))
                {
                    using var kindBrush = new SolidBrush(pal.Muted);
                    using var sfKind = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
                    var kindRect = new Rectangle(cellRect.X, cellRect.Bottom - S(16), cellRect.Width, S(14));
                    g.DrawString(preview.Kind, UiTheme.Small, kindBrush, kindRect, sfKind);
                }
            }
            else
            {
                int bottomReserve = cellRect.Height >= S(42) ? S(30) : S(18);
                var textRect = new Rectangle(cellRect.X + S(5), cellRect.Y + S(16), Math.Max(8, cellRect.Width - S(10)), Math.Max(10, cellRect.Height - bottomReserve));
                using var textBrush = new SolidBrush(pal.Text);
                using var sfText = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Near,
                    Trimming = StringTrimming.EllipsisWord,
                    FormatFlags = 0
                };
                g.DrawString(preview.TextPreview, UiTheme.Small, textBrush, textRect, sfText);

                if (cellRect.Height >= S(42))
                {
                    using var kindBrush = new SolidBrush(pal.Muted);
                    using var sfKind = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
                    var kindRect = new Rectangle(cellRect.X, cellRect.Bottom - S(16), cellRect.Width, S(14));
                    g.DrawString(preview.Kind, UiTheme.Small, kindBrush, kindRect, sfKind);
                }
            }
        }
        else
        {
            using var kindBrush = new SolidBrush(pal.Text);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(preview.Kind, UiTheme.Body, kindBrush, cellRect, sf);
        }
    }
}

internal sealed class ClipboardToastForm : Form
{
    private const int HoldMs = 1050;
    private const int FadeMs = 200;
    private const int PillHeight = 32;
    private const int CornerRadius = 10;

    private readonly System.Windows.Forms.Timer _timer;
    private string _text = "";
    private bool _isSuccess = true;
    private long _shownAtMs;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x20;       // WS_EX_TRANSPARENT
            cp.ExStyle |= 0x80000;    // WS_EX_LAYERED
            cp.ExStyle |= 0x8;        // WS_EX_TOPMOST
            return cp;
        }
    }

    private int S(int v) => (int)Math.Round(v * Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96) / 96f));

    public ClipboardToastForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Opacity = 0.96;
        Size = new Size(168, PillHeight);

        _timer = new System.Windows.Forms.Timer { Interval = 33 };
        _timer.Tick += OnTick;
    }

    public void ShowToast(string text, bool isSuccess, IntPtr targetHwnd)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => ShowToast(text, isSuccess, targetHwnd)); } catch { }
            return;
        }

        _text = text ?? "";
        _isSuccess = isSuccess;
        _shownAtMs = Environment.TickCount64;

        {
            var font = UiTheme.Small;
            SizeF measured;
            using (var g = CreateGraphics())
            using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap })
            {
                measured = g.MeasureString(_text, font, S(420), sf);
            }
            int pillH = Math.Max(S(34), (int)Math.Ceiling(measured.Height) + S(14));
            int width = Math.Clamp((int)Math.Ceiling(measured.Width) + S(44), S(148), S(380));
            if (Width != width || Height != pillH)
            {
                Size = new Size(width, pillH);
                using var path = BuildRoundedRect(new Rectangle(0, 0, Width, Height), S(CornerRadius));
                var prev = Region;
                Region = new Region(path);
                prev?.Dispose();
            }
        }

        Screen screen = targetHwnd != IntPtr.Zero ? Screen.FromHandle(targetHwnd) : Screen.PrimaryScreen ?? Screen.AllScreens[0];
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        Rectangle safeWa = ClipboardPolicy.AdjustWorkingAreaForTaskbar(screen.Bounds, screen.WorkingArea, dpi);
        Location = ClipboardPolicy.CalculateToastLocation(safeWa, Size);

        Opacity = 0.96;
        if (!Visible)
        {
            Show();
            Location = ClipboardPolicy.CalculateToastLocation(safeWa, Size);
        }
        Invalidate();
        if (!_timer.Enabled) _timer.Start();
    }

    public void HideImmediate()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(HideImmediate); } catch { }
            return;
        }
        _timer.Stop();
        if (Visible) Hide();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        long elapsed = Environment.TickCount64 - _shownAtMs;
        if (elapsed >= HoldMs + FadeMs)
        {
            _timer.Stop();
            Hide();
            return;
        }
        if (elapsed > HoldMs)
        {
            double u = 1.0 - (double)(elapsed - HoldMs) / FadeMs;
            Opacity = Math.Max(0.02, 0.94 * u);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        Color backColor = UiTheme.Dark ? Color.FromArgb(0x1B, 0x19, 0x17) : Color.FromArgb(0xFB, 0xF8, 0xF1);
        Color borderColor = UiTheme.Dark ? Color.FromArgb(0x38, 0x34, 0x2E) : Color.FromArgb(0xC6, 0xBC, 0xAC);
        Color textColor = UiTheme.Dark ? Color.FromArgb(0xED, 0xE8, 0xDF) : Color.FromArgb(0x1D, 0x1A, 0x16);
        Color okDot = UiTheme.Dark ? Color.FromArgb(0x6B, 0xAF, 0x8D) : Color.FromArgb(0x1A, 0x59, 0x3E);
        Color failDot = UiTheme.Dark ? Color.FromArgb(0xDC, 0x6A, 0x56) : Color.FromArgb(0x9C, 0x32, 0x23);

        using (var backBrush = new SolidBrush(backColor))
        {
            g.FillRectangle(backBrush, ClientRectangle);
        }

        using (var path = BuildRoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), S(CornerRadius)))
        using (var borderPen = new Pen(borderColor, 1))
        {
            g.DrawPath(borderPen, path);
        }

        Color dotColor = _isSuccess ? okDot : failDot;
        int dotSize = S(7);
        using (var dotBrush = new SolidBrush(dotColor))
        {
            g.FillEllipse(dotBrush, S(12), (Height - dotSize) / 2, dotSize, dotSize);
        }

        var font = UiTheme.Small;
        using (var textBrush = new SolidBrush(textColor))
        using (var sf = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        })
        {
            var rect = new RectangleF(S(24), 0, Width - S(30), Height);
            g.DrawString(_text, font, textBrush, rect, sf);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    private static GraphicsPath BuildRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal static class ClipboardLayer
{
    public static ClipboardLayerController? Controller { get; private set; }
    public static ClipboardOverlayForm? Overlay { get; private set; }
    public static ClipboardToastForm? Toast { get; private set; }
    private static System.Windows.Forms.Timer? _timer;

    public static void Initialize()
    {
        if (Controller != null) return;

        Controller = new ClipboardLayerController(
            ClipboardEngine.Service,
            () => Win32SharedNative.GetForegroundWindow(),
            Program.SetStatus,
            clearMode: () => AyarlarYoneticisi.AktifAyarlar.pano_temizleme_modu ?? ClipboardPolicy.ClearNever,
            clearMinutes: () => AyarlarYoneticisi.AktifAyarlar.pano_temizleme_dk ?? ClipboardPolicy.DefaultClearMinutes,
            clearAllConfirmMode: () => AyarlarYoneticisi.AktifAyarlar.pano_tumunu_sil_onay ?? ClipboardPolicy.ConfirmAsk);
        Overlay = new ClipboardOverlayForm();
        _ = Overlay.Handle;
        Overlay.Bind(Controller, ClipboardEngine.Service);

        Toast = new ClipboardToastForm();
        _ = Toast.Handle;
        Controller.Changed += () =>
        {
            if (Controller.IsOpen) Toast?.HideImmediate();
            bool active = Controller.IsActiveMode;
            bool listen = active && AyarlarYoneticisi.AktifAyarlar.pano_otomatik_yakala;
            var f = Program.Tuval;
            if (f != null && f.IsHandleCreated && !f.IsDisposed)
            {
                try
                {
                    f.BeginInvoke(() =>
                    {
                        Program.SetClipboardEscHotkey(active);
                        Program.SetClipboardListener(listen);
                        f.SyncClipboardHoldMs();
                    });
                }
                catch { }
            }
            else
            {
                Program.SetClipboardEscHotkey(active);
                Program.SetClipboardListener(listen);
            }
        };
        Controller.Closed += TapManager.ResetTapQueue;
        ClipboardEngine.Service.ToastRaised += evt =>
        {
            if (!IsOpen) Toast?.ShowToast(evt.Text, evt.IsSuccess, Win32SharedNative.GetForegroundWindow());
        };

        _timer = new System.Windows.Forms.Timer { Interval = 250 };
        _timer.Tick += (_, _) => Controller.Tick(Environment.TickCount64);
        _timer.Start();

        ClipboardEngine.OpenLayer = mode =>
        {
            var f = Program.Tuval;
            if (f == null || !f.IsHandleCreated) return false;
            f.BeginInvoke(() => Open(mode));
            return true;
        };
    }

    public static void Shutdown()
    {
        try { _timer?.Stop(); } catch { }
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        try { Overlay?.Dispose(); } catch { }
        Overlay = null;
        try { Toast?.Dispose(); } catch { }
        Toast = null;
    }

    public static bool IsOpen => Controller?.IsOpen == true;
    public static bool IsActiveMode => Controller?.IsActiveMode == true;

    public static void OnSystemClipboardUpdated()
    {
        if (!IsActiveMode || !AyarlarYoneticisi.AktifAyarlar.pano_otomatik_yakala) return;
        if (ClipboardEngine.Service.CaptureAutoIfExternal(out int slot))
            Controller?.NotifyAutoCaptured(slot, Environment.TickCount64);
    }

    public static HybridZoneMode ResolveHybridZoneMode(HybridZoneId zone)
        => ResolveHybridZoneMode(zone, null);

    public static HybridZoneMode ResolveHybridZoneMode(HybridZoneId zone, JsonVeriModeli? settings)
    {
        bool isSlotZone = zone is HybridZoneId.K1 or HybridZoneId.TopCenter or HybridZoneId.K2 or HybridZoneId.LeftRail or HybridZoneId.RightRail;
        if (!isSlotZone)
            return HybridZoneMode.FareAlani;
        if (settings?.hibrit_bolge_modlari != null
            && settings.hibrit_bolge_modlari.TryGetValue(HybridSurfacePolicy.ZoneKey(zone), out var raw)
            && HybridSurfacePolicy.TryParseZoneMode(raw, out var explicitMode))
            return explicitMode;
        return HybridZoneMode.Aktif;
    }

    public static string ResolveSlotStatus(int slot, JsonVeriModeli? settings)
    {
        if (HybridSurfacePolicy.IsHybrid(settings))
        {
            HybridZoneId? zone = slot switch
            {
                1 => HybridZoneId.K1,
                2 => HybridZoneId.TopCenter,
                3 => HybridZoneId.K2,
                4 => HybridZoneId.LeftRail,
                5 => HybridZoneId.RightRail,
                _ => null
            };
            if (!zone.HasValue) return "mouse";
            return ResolveHybridZoneMode(zone.Value, settings) switch
            {
                HybridZoneMode.DevreDisi => "disabled",
                HybridZoneMode.FareAlani => "mouse",
                _ => "active"
            };
        }
        return DisabledRegionPolicy.IsDisabled(settings?.kapali_bolgeler, slot) ? "disabled" : "active";
    }

    public static bool TryGetHybridSlot(HybridZoneId zone, out int slot)
    {
        slot = zone switch
        {
            HybridZoneId.K1 => 1,
            HybridZoneId.TopCenter => 2,
            HybridZoneId.K2 => 3,
            HybridZoneId.LeftRail => 4,
            HybridZoneId.RightRail => 5,
            _ => 0
        };
        return slot > 0;
    }

    public static void Open(ClipboardLayerMode mode)
    {
        if (Program.Mode != CalismaModu.Etkin)
        {
            Program.SetStatus("Clipboard layer opens only in Command mode.");
            return;
        }
        Controller?.Open(mode, Environment.TickCount64);
    }

    public static bool Handle(TriggerRef t) => Controller?.Handle(t, Environment.TickCount64) == true;

    public static void Close(string reason) => Controller?.Close(reason);
}

internal static class ClipboardSetup
{
    public static string Apply()
    {
        try
        {
            var service = WindowsMacroRuntime.Service;
            var currentSystem = service.AutomationDefinitions
                .Where(d => d.Target.Technology == AutomationTechnology.System)
                .ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

            if (!currentSystem.ContainsKey("pano-kopyala"))
            {
                service.Save(new AutomationMacroDefinition
                {
                    Id = "pano-kopyala",
                    Name = "Clipboard: Copy layer",
                    Target = new AutomationTarget(AutomationTechnology.System),
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Steps = new List<AutomationStep>
                    {
                        new AutomationStep(
                            WindowsStepKind.SystemCommand,
                            null,
                            new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "copy" }).ToJson(),
                            10000)
                    }
                });
            }

            if (!currentSystem.ContainsKey("pano-yapistir"))
            {
                service.Save(new AutomationMacroDefinition
                {
                    Id = "pano-yapistir",
                    Name = "Clipboard: Paste layer",
                    Target = new AutomationTarget(AutomationTechnology.System),
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Steps = new List<AutomationStep>
                    {
                        new AutomationStep(
                            WindowsStepKind.SystemCommand,
                            null,
                            new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "paste" }).ToJson(),
                            10000)
                    }
                });
            }

            if (!currentSystem.ContainsKey("pano-sil"))
            {
                service.Save(new AutomationMacroDefinition
                {
                    Id = "pano-sil",
                    Name = "Clipboard: Delete layer",
                    Target = new AutomationTarget(AutomationTechnology.System),
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Steps = new List<AutomationStep>
                    {
                        new AutomationStep(
                            WindowsStepKind.SystemCommand,
                            null,
                            new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "delete" }).ToJson(),
                            10000)
                    }
                });
            }

            var settings = AyarlarYoneticisi.KopyaAl();
            WindowsMacroRuntime.Profile.Synchronize(settings, service.AutomationDefinitions);
            var doc = WindowsMacroRuntime.Profile.Snapshot();

            var refCopy = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == "pano-kopyala");
            var refPaste = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == "pano-yapistir");
            var refDelete = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == "pano-sil");

            if (refCopy == null || refPaste == null || refDelete == null)
            {
                return "Could not set up clipboard bindings: system macro references not found.";
            }

            var (added, existing) = ApplyBindingsCore(
                settings,
                doc,
                refCopy,
                refPaste,
                refDelete,
                binding => {
                    WindowsMacroRuntime.Profile.SaveBinding(binding);
                    doc = WindowsMacroRuntime.Profile.Snapshot();
                });

            return $"Clipboard bindings: {added} added, {existing} already existed. If C/V/X gestures are missing, teach them in Gesture Studio and try again.";
        }
        catch (Exception ex)
        {
            return "Could not set up clipboard bindings: " + ex.Message;
        }
    }

    internal static (int added, int existing) ApplyBindingsCore(
        JsonVeriModeli settings,
        ProfileDocument doc,
        ProfileMacroReference refCopy,
        ProfileMacroReference refPaste,
        ProfileMacroReference refDelete,
        Action<BindingDefinition> saveBinding)
    {
        int added = 0;
        int existing = 0;

        void TryAddBinding(TriggerRef trigger, ProfileMacroReference targetMacro)
        {
            bool hasGlobal = doc.Bindings.Any(b => b.TriggerRef == trigger && b.ContextCondition.Kind == ContextKind.Global);
            if (hasGlobal)
            {
                existing++;
            }
            else
            {
                var binding = new BindingDefinition
                {
                    TriggerRef = trigger,
                    MacroId = targetMacro.Id,
                    ContextCondition = new ContextCondition(),
                    Priority = 0,
                    Enabled = true
                };
                saveBinding(binding);
                doc.Bindings.Add(binding);
                added++;
            }
        }

        TryAddBinding(TriggerRef.MultiTap(3, 1), refPaste);

        bool HasTemplate(string name) => settings.ozel_sablonlar.ContainsKey(name) || settings.ozel_sablonlar.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

        if (HasTemplate("C"))
        {
            var gestureC = doc.Gestures.FirstOrDefault(g => string.Equals(g.Name, "C", StringComparison.OrdinalIgnoreCase));
            if (gestureC != null)
            {
                TryAddBinding(TriggerRef.Gesture(gestureC.Id), refCopy);
            }
        }

        if (HasTemplate("V"))
        {
            var gestureV = doc.Gestures.FirstOrDefault(g => string.Equals(g.Name, "V", StringComparison.OrdinalIgnoreCase));
            if (gestureV != null)
            {
                TryAddBinding(TriggerRef.Gesture(gestureV.Id), refPaste);
            }
        }

        if (HasTemplate("X"))
        {
            var gestureX = doc.Gestures.FirstOrDefault(g => string.Equals(g.Name, "X", StringComparison.OrdinalIgnoreCase));
            if (gestureX != null)
            {
                TryAddBinding(TriggerRef.Gesture(gestureX.Id), refDelete);
            }
        }

        return (added, existing);
    }
}
