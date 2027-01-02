#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record PickerHudStep(
    int Index,
    string Title,
    string ActionLabel,
    string ElementName,
    string ControlType,
    string SelectorSummary,
    string WindowTitle,
    bool CanDelete,
    bool CanApply,
    bool? LastApplyOk,
    bool IsApplying,
    string MethodLabel = "",
    bool IsMethodConfirmed = false,
    string? TrialMethodLabel = null,
    bool CanTryNextMethod = false,
    bool CanConfirmMethod = false);

internal sealed record PickerHudAmbiguous(string Label, int Ordinal);

internal sealed record PickerHudState(
    string Title,
    string? TargetSummary,
    IReadOnlyList<PickerHudStep> Steps,
    int SelectedIndex,
    string? Status,
    bool IsError,
    PickerHudAmbiguous? PendingAmbiguous,
    bool IsPickLatched = false,
    string? PendingCapturedTemplateId = null,
    string? PendingCapturedTemplateName = null,
    bool IsBusy = false);

internal sealed record PickerHudActions(
    Action<int>? OnSelectStep,
    Action<int>? OnDeleteStep,
    Action<int>? OnApplyStep,
    Action<string, string, bool>? OnAddQuickBlock,
    Action<bool>? OnInputFocusChanged,
    Action? OnConfirmAmbiguous,
    Action? OnDiscardAmbiguous,
    Action? OnFinish,
    Action<int>? OnTryNextMethod = null,
    Action<int>? OnConfirmMethod = null,
    Action? OnTogglePickLatch = null,
    Action? OnCaptureScreenArea = null,
    Action<string, string>? OnCommitCapturedAreaAction = null,
    Action? OnDismissCapturedArea = null,
    Action? OnCaptureSliderTrack = null);

/// <summary>Non-activating top-center HUD shown during AltGr picking for step review, live testing, and quick block insertion.</summary>
internal sealed class PickerMiniHudForm : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int WmWindowPosChanging = 0x0046;
    private const uint SwpNoActivate = 0x0010;
    private bool _allowExplicitActivation;

    private const int MaxVisibleSteps = 7;

    private static PickerMiniHudForm? _active;

    private readonly Action _fallbackFinish;
    private readonly float _dpiScale;
    private readonly int _baseHudWidth;
    private readonly int _drawerWidth;
    private readonly int _minDrawerHeight;
    private readonly int _headerHeight;
    private readonly int _targetBarHeight;
    private readonly int _stepRowHeight;
    private readonly int _detailBoxHeight;
    private readonly int _detailBoxExpandedHeight;
    private readonly int _ambiguousBoxHeight;
    private readonly int _statusBarHeight;
    private readonly int _footerHeight;

    private readonly bool _dark;
    private readonly Color _bg;
    private readonly Color _surface;
    private readonly Color _surfaceSelected;
    private readonly Color _border;
    private readonly Color _fg;
    private readonly Color _muted;
    private readonly Color _accent;
    private readonly Color _primary;
    private readonly Color _primaryHover;
    private readonly Color _primaryActive;
    private readonly Color _primaryFg = Color.FromArgb(0xFB, 0xF8, 0xF1);
    private readonly Color _danger;
    private readonly Color _targetRed;
    private readonly Color _amber;
    private static readonly char[] SpinnerFrames = { '|', '/', '-', '\\' };
    private System.Windows.Forms.Timer? _spinnerTimer;
    private int _spinnerFrame;

    internal static string TruncateMiddle(string text, int head = 30, int tail = 15)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= head + tail + 3)
            return text;
        return text[..head] + "..." + text[^tail..];
    }
    private readonly Color _ok;
    private readonly Color _okFill;
    private readonly Color _okFillHover;
    private readonly Font _headerFont = new("Segoe UI", 9.5f, FontStyle.Bold);
    private readonly Font _badgeFont = new("Segoe UI", 8.0f, FontStyle.Regular);
    private readonly Font _btnFont = new("Segoe UI", 8.5f, FontStyle.Regular);
    private readonly Font _stepFont = new("Segoe UI", 8.8f, FontStyle.Regular);
    private readonly Font _metaFont = new("Segoe UI", 8.0f, FontStyle.Regular);
    private readonly Font _guideFont = new("Segoe UI", 13.0f, FontStyle.Bold);

    private bool IsGuideSummary()
        => !string.IsNullOrWhiteSpace(_state.TargetSummary)
           && (_state.TargetSummary.StartsWith("Guide:", StringComparison.OrdinalIgnoreCase)
               || _state.TargetSummary.StartsWith("Rehber:", StringComparison.OrdinalIgnoreCase));

    private int ActiveTargetBarHeight() => IsGuideSummary() ? S(62) : _targetBarHeight;

    private int S(int px) => (int)Math.Round(px * _dpiScale);

    private readonly TextBox _textInput;
    private readonly TextBox _shortcutInput;

    private PickerHudState _state = new(
        "Ctrl + click: Pick",
        "Hold Ctrl or click Pick element to capture · Esc: Finish",
        Array.Empty<PickerHudStep>(),
        -1,
        null,
        false,
        null);
    private PickerHudActions _actions = new(null, null, null, null, null, null, null, null);
    private int _scrollOffset;
    private int _leftHeight;
    private bool _drawerOpen = true;
    private IntPtr _prevForeground;

    private Rectangle _headerDragRect;
    private Rectangle _pickLatchRect;
    private Rectangle _drawerToggleRect;
    private Rectangle _finishBtnRect;
    private Rectangle _confirmBtnRect;
    private Rectangle _discardBtnRect;
    private Rectangle _trialConfirmRect;
    private Rectangle _trialNextRect;
    private readonly List<(int StepIndex, Rectangle RowRect, Rectangle ApplyRect, Rectangle DeleteRect)> _rowHitBoxes = new();
    private readonly List<(string Id, Rectangle Rect, string Label, bool Primary, Action OnClick)> _drawerButtons = new();

    private enum HoverTarget { None, Finish, ToggleDrawer, TogglePickLatch, ConfirmAmbiguous, DiscardAmbiguous, StepRow, ApplyStep, DeleteStep, DrawerButton, TrialConfirm, TrialNext }
    private HoverTarget _hoverKind = HoverTarget.None;
    private int _hoverStepIndex = -1;
    private string? _hoverDrawerBtnId;

    private bool _dragging;
    private Point _dragStartScreen;
    private Point _dragStartLocation;

    protected override bool ShowWithoutActivation => true;

    protected override void SetVisibleCore(bool value)
    {
        IntPtr prevFg = value && !_allowExplicitActivation ? Win32SharedNative.GetForegroundWindow() : IntPtr.Zero;
        base.SetVisibleCore(value);
        if (value && !_allowExplicitActivation && prevFg != IntPtr.Zero && prevFg != Handle
            && Win32SharedNative.GetForegroundWindow() == Handle && IsWindow(prevFg))
        {
            SetForegroundWindow(prevFg);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExNoActivate | WsExToolWindow;
            return cp;
        }
    }

    internal static bool IsActive => _active is { IsDisposed: false };
    internal static Form? CurrentForm => _active is { IsDisposed: false } ? _active : null;

    public PickerMiniHudForm(Action onCancel)
    {
        _fallbackFinish = onCancel;
        _dpiScale = Math.Max(1f, DeviceDpi / 96f);
        _baseHudWidth = S(590);
        _drawerWidth = S(232);
        _minDrawerHeight = S(396);
        _headerHeight = S(42);
        _targetBarHeight = S(26);
        _stepRowHeight = S(30);
        _detailBoxHeight = S(68);
        _detailBoxExpandedHeight = S(98);
        _ambiguousBoxHeight = S(66);
        _statusBarHeight = S(24);
        _footerHeight = S(36);

        UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        bool dark = UiTheme.Dark;
        _dark = dark;
        _bg = dark ? Color.FromArgb(0x13, 0x1A, 0x24) : Color.FromArgb(0xF5, 0xEF, 0xE4);
        _surface = dark ? Color.FromArgb(0x19, 0x22, 0x2E) : Color.FromArgb(0xEC, 0xE4, 0xD6);
        _surfaceSelected = dark ? Color.FromArgb(0x1F, 0x30, 0x42) : Color.FromArgb(0xDF, 0xEC, 0xF0);
        _border = dark ? Color.FromArgb(0x2A, 0x3B, 0x4E) : Color.FromArgb(0xC9, 0xC0, 0xB1);
        _fg = dark ? Color.FromArgb(0xEC, 0xE7, 0xDC) : Color.FromArgb(0x1D, 0x1A, 0x16);
        _muted = dark ? Color.FromArgb(0xB5, 0xB0, 0xA4) : Color.FromArgb(0x52, 0x4B, 0x41);
        _accent = dark ? Color.FromArgb(0x5B, 0xC0, 0xCC) : Color.FromArgb(0x1B, 0x5A, 0x6E);
        _primary = dark ? Color.FromArgb(0x26, 0x5C, 0x82) : Color.FromArgb(0x16, 0x33, 0x57);
        _primaryHover = dark ? Color.FromArgb(0x2E, 0x6E, 0x9A) : Color.FromArgb(0x26, 0x5C, 0x82);
        _primaryActive = dark ? Color.FromArgb(0x1D, 0x49, 0x69) : Color.FromArgb(0x10, 0x26, 0x42);
        _danger = dark ? Color.FromArgb(0xE0, 0x76, 0x5D) : Color.FromArgb(0x9C, 0x32, 0x23);
        _targetRed = dark ? Color.FromArgb(0xB8, 0x3A, 0x3A) : Color.FromArgb(0x9E, 0x26, 0x26);
        _amber = dark ? Color.FromArgb(0xEA, 0xB5, 0x48) : Color.FromArgb(0x8F, 0x54, 0x07);
        _ok = dark ? Color.FromArgb(0x5F, 0xB8, 0x8D) : Color.FromArgb(0x1A, 0x59, 0x3E);
        _okFill = dark ? Color.FromArgb(0x20, 0x6B, 0x4B) : Color.FromArgb(0x1A, 0x59, 0x3E);
        _okFillHover = dark ? Color.FromArgb(0x2D, 0x82, 0x5D) : Color.FromArgb(0x20, 0x6B, 0x4B);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable, false);
        Width = _baseHudWidth;
        BackColor = _bg;
        ForeColor = _fg;

        Rectangle wa;
        try { wa = Screen.FromPoint(Cursor.Position).WorkingArea; }
        catch { wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720); }
        Location = new Point(wa.Left + Math.Max(0, (wa.Width - _baseHudWidth) / 2), wa.Top + S(14));

        _textInput = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = _surface,
            ForeColor = _fg,
            Font = _stepFont,
            PlaceholderText = "Text to type...",
            Visible = false,
            TabStop = false,
            Location = new Point(_baseHudWidth + S(12), S(34)),
            Size = new Size(_drawerWidth - S(24), S(24))
        };
        HookInputBox(_textInput, isTextBlock: true);

        _shortcutInput = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = _surface,
            ForeColor = _fg,
            Font = _metaFont,
            PlaceholderText = "e.g. Ctrl+L",
            Visible = false,
            TabStop = false,
            Location = new Point(_baseHudWidth + S(12), S(204)),
            Size = new Size(_drawerWidth - S(78), S(22))
        };
        HookInputBox(_shortcutInput, isTextBlock: false);

        Controls.Add(_textInput);
        Controls.Add(_shortcutInput);

        _active = this;
        RecalculateLayout();
    }

    private void HookInputBox(TextBox box, bool isTextBlock)
    {
        box.MouseDown += (_, _) =>
        {
            RememberForegroundWindow();
            _allowExplicitActivation = true;
            try { SetForegroundWindow(Handle); }
            finally { _allowExplicitActivation = false; }
            if (!box.Focused) box.Focus();
            _actions.OnInputFocusChanged?.Invoke(true);
        };
        box.GotFocus += (_, _) => _actions.OnInputFocusChanged?.Invoke(true);
        box.LostFocus += (_, _) =>
        {
            if (!_textInput.Focused && !_shortcutInput.Focused)
                _actions.OnInputFocusChanged?.Invoke(false);
        };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                ReleaseInputFocus();
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (isTextBlock)
                    SubmitTextInput(andApply: e.Control);
                else
                    SubmitShortcutInput();
            }
        };
    }

    private void RememberForegroundWindow()
    {
        IntPtr fg = Win32SharedNative.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle) return;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid != 0 && pid != Environment.ProcessId)
            _prevForeground = fg;
    }

    private void ReleaseInputFocus()
    {
        ActiveControl = null;
        _actions.OnInputFocusChanged?.Invoke(false);
        if (_prevForeground != IntPtr.Zero && IsWindow(_prevForeground))
            SetForegroundWindow(_prevForeground);
    }

    private void SubmitTextInput(bool andApply)
    {
        string value = _textInput.Text;
        ReleaseInputFocus();
        if (string.IsNullOrEmpty(value))
        {
            _actions.OnAddQuickBlock?.Invoke("TypeText", "", andApply);
            return;
        }
        _textInput.Clear();
        _actions.OnAddQuickBlock?.Invoke("TypeText", value, andApply);
    }

    private void SubmitShortcutInput()
    {
        string value = _shortcutInput.Text.Trim();
        ReleaseInputFocus();
        _actions.OnAddQuickBlock?.Invoke("SendShortcut", value, false);
        if (!string.IsNullOrEmpty(value))
            _shortcutInput.Clear();
    }

    internal static void UpdateActive(PickerHudState state, PickerHudActions? actions = null)
    {
        var hud = _active;
        if (hud == null || hud.IsDisposed) return;

        void Apply()
        {
            if (hud.IsDisposed) return;
            hud.ApplyState(state, actions);
        }

        if (hud.IsHandleCreated && hud.InvokeRequired)
        {
            try { hud.BeginInvoke(Apply); } catch (InvalidOperationException) { }
        }
        else
        {
            Apply();
        }
    }

    internal static void UpdateSimple(string title, string? subtitle = null, bool isError = false, Action? onFinish = null)
    {
        UpdateActive(
            new PickerHudState(
                title,
                subtitle,
                Array.Empty<PickerHudStep>(),
                -1,
                null,
                isError,
                null),
            onFinish != null ? new PickerHudActions(null, null, null, null, null, null, null, onFinish) : null);
    }

    private void ApplyState(PickerHudState state, PickerHudActions? actions)
    {
        int prevCount = _state.Steps.Count;
        _state = state;
        if (actions != null)
            _actions = actions;

        int count = _state.Steps.Count;
        int maxScroll = Math.Max(0, count - MaxVisibleSteps);
        if (count > prevCount)
            _scrollOffset = maxScroll;
        else
            _scrollOffset = Math.Clamp(_scrollOffset, 0, maxScroll);

        if (_state.SelectedIndex >= 0 && _state.SelectedIndex < count)
        {
            if (_state.SelectedIndex < _scrollOffset)
                _scrollOffset = _state.SelectedIndex;
            else if (_state.SelectedIndex >= _scrollOffset + MaxVisibleSteps)
                _scrollOffset = _state.SelectedIndex - MaxVisibleSteps + 1;
        }

        RecalculateLayout();
        SyncSpinnerTimer();
        Invalidate();
    }

    private void SyncSpinnerTimer()
    {
        if (_state.IsBusy)
        {
            if (_spinnerTimer == null)
            {
                _spinnerTimer = new System.Windows.Forms.Timer { Interval = 110 };
                _spinnerTimer.Tick += (_, _) =>
                {
                    if (IsDisposed || !_state.IsBusy)
                    {
                        _spinnerTimer?.Stop();
                        return;
                    }
                    _spinnerFrame = (_spinnerFrame + 1) % SpinnerFrames.Length;
                    Invalidate(new Rectangle(0, Math.Max(0, _leftHeight - _footerHeight), _baseHudWidth, _footerHeight));
                };
            }
            if (!_spinnerTimer.Enabled)
            {
                _spinnerFrame = 0;
                _spinnerTimer.Start();
            }
        }
        else if (_spinnerTimer is { Enabled: true })
        {
            _spinnerTimer.Stop();
        }
    }

    private void RecalculateLayout()
    {
        bool hasQuickBlocks = _actions.OnAddQuickBlock != null;
        int targetWidth = (_drawerOpen && hasQuickBlocks) ? _baseHudWidth + _drawerWidth : _baseHudWidth;
        if (Width != targetWidth)
        {
            Width = targetWidth;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            if (Right > wa.Right - S(8))
                Left = Math.Max(wa.Left + S(8), wa.Right - Width - S(8));
        }

        _drawerToggleRect = hasQuickBlocks
            ? new Rectangle(_baseHudWidth - S(82), S(8), S(70), S(26))
            : Rectangle.Empty;
        int latchRight = hasQuickBlocks ? _drawerToggleRect.Left - S(6) : _baseHudWidth - S(12);
        _pickLatchRect = _actions.OnTogglePickLatch != null
            ? new Rectangle(latchRight - S(84), S(8), S(84), S(26))
            : Rectangle.Empty;
        int dragRight = !_pickLatchRect.IsEmpty
            ? _pickLatchRect.Left - S(6)
            : latchRight;
        _headerDragRect = new Rectangle(0, 0, Math.Max(S(100), dragRight), _headerHeight);

        int y = _headerHeight;
        if (!string.IsNullOrWhiteSpace(_state.TargetSummary))
            y += ActiveTargetBarHeight();

        int stepCount = _state.Steps.Count;
        if (stepCount > 0)
        {
            y += S(6);
            int visible = Math.Min(MaxVisibleSteps, stepCount);
            y += visible * _stepRowHeight;
            if (stepCount > MaxVisibleSteps)
                y += S(18);
            y += S(14);
        }

        if (_state.SelectedIndex >= 0 && _state.SelectedIndex < stepCount)
            y += (HasSelectedTrialBar() ? _detailBoxExpandedHeight : _detailBoxHeight) + S(8);

        if (_state.PendingAmbiguous != null)
            y += _ambiguousBoxHeight + S(8);

        int drawerMinH = _minDrawerHeight;
        if (_actions.OnCaptureScreenArea != null)
            drawerMinH = !string.IsNullOrWhiteSpace(_state.PendingCapturedTemplateId)
                ? (_actions.OnCaptureSliderTrack != null ? S(594) : S(560))
                : (_actions.OnCaptureSliderTrack != null ? S(500) : S(466));
        int leftHeight = Math.Max(_headerHeight + _footerHeight + S(4), y + _footerHeight + S(4));
        _leftHeight = leftHeight;
        int drawerHeight = (_drawerOpen && hasQuickBlocks) ? drawerMinH : 0;
        int targetHeight = Math.Max(leftHeight, drawerHeight);
        if (Height != targetHeight)
            Height = targetHeight;

        _finishBtnRect = new Rectangle(_baseHudWidth - S(84), _leftHeight - _footerHeight + S(5), S(72), S(26));

        if (_drawerOpen && hasQuickBlocks && _leftHeight < Height)
        {
            using var path = new GraphicsPath();
            path.AddRectangle(new Rectangle(0, 0, _baseHudWidth, _leftHeight));
            path.AddRectangle(new Rectangle(_baseHudWidth, 0, _drawerWidth, Height));
            var prev = Region;
            Region = new Region(path);
            prev?.Dispose();
        }
        else if (Region != null)
        {
            var prev = Region;
            Region = null;
            prev.Dispose();
        }

        bool showBoxes = _drawerOpen && hasQuickBlocks;
        if (_textInput.Visible != showBoxes) _textInput.Visible = showBoxes;
        if (_shortcutInput.Visible != showBoxes) _shortcutInput.Visible = showBoxes;
    }

    private bool HasSelectedTrialBar()
        => _state.SelectedIndex >= 0
            && _state.SelectedIndex < _state.Steps.Count
            && (_state.Steps[_state.SelectedIndex].CanConfirmMethod || _state.Steps[_state.SelectedIndex].CanTryNextMethod);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmWindowPosChanging && !_allowExplicitActivation && m.LParam != IntPtr.Zero)
        {
            var wp = Marshal.PtrToStructure<WindowPos>(m.LParam);
            wp.flags |= SwpNoActivate;
            Marshal.StructureToPtr(wp, m.LParam, false);
        }
        if (m.Msg == WmMouseActivate)
        {
            Point pt = PointToClient(Control.MousePosition);
            bool allowActivate = (_textInput.Visible && _textInput.Bounds.Contains(pt))
                || (_shortcutInput.Visible && _shortcutInput.Bounds.Contains(pt));
            if (!allowActivate)
            {
                m.Result = (IntPtr)MaNoActivate;
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.X >= _baseHudWidth) return;
        int maxScroll = Math.Max(0, _state.Steps.Count - MaxVisibleSteps);
        if (maxScroll == 0) return;
        int delta = e.Delta > 0 ? -1 : 1;
        int next = Math.Clamp(_scrollOffset + delta, 0, maxScroll);
        if (next != _scrollOffset)
        {
            _scrollOffset = next;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Point cur = Control.MousePosition;
            Location = new Point(
                _dragStartLocation.X + (cur.X - _dragStartScreen.X),
                _dragStartLocation.Y + (cur.Y - _dragStartScreen.Y));
            return;
        }

        var (kind, stepIdx, drawerBtnId) = HitTest(e.Location);
        if (kind != _hoverKind || stepIdx != _hoverStepIndex || drawerBtnId != _hoverDrawerBtnId)
        {
            _hoverKind = kind;
            _hoverStepIndex = stepIdx;
            _hoverDrawerBtnId = drawerBtnId;
            Cursor = kind == HoverTarget.None
                ? (_headerDragRect.Contains(e.Location) ? Cursors.SizeAll : Cursors.Default)
                : Cursors.Hand;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverKind != HoverTarget.None || _hoverStepIndex != -1 || _hoverDrawerBtnId != null)
        {
            _hoverKind = HoverTarget.None;
            _hoverStepIndex = -1;
            _hoverDrawerBtnId = null;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        var (kind, stepIdx, drawerBtnId) = HitTest(e.Location);
        switch (kind)
        {
            case HoverTarget.Finish:
                if (_textInput.Focused || _shortcutInput.Focused) ReleaseInputFocus();
                (_actions.OnFinish ?? _fallbackFinish)();
                return;
            case HoverTarget.TogglePickLatch:
                if (_textInput.Focused || _shortcutInput.Focused) ReleaseInputFocus();
                _actions.OnTogglePickLatch?.Invoke();
                return;
            case HoverTarget.ToggleDrawer:
                _drawerOpen = !_drawerOpen;
                if (!_drawerOpen && (_textInput.Focused || _shortcutInput.Focused))
                    ReleaseInputFocus();
                RecalculateLayout();
                Invalidate();
                return;
            case HoverTarget.ConfirmAmbiguous:
                _actions.OnConfirmAmbiguous?.Invoke();
                return;
            case HoverTarget.DiscardAmbiguous:
                _actions.OnDiscardAmbiguous?.Invoke();
                return;
            case HoverTarget.DeleteStep:
                _actions.OnDeleteStep?.Invoke(stepIdx);
                return;
            case HoverTarget.ApplyStep:
                _actions.OnApplyStep?.Invoke(stepIdx);
                return;
            case HoverTarget.TrialConfirm:
                _actions.OnConfirmMethod?.Invoke(stepIdx);
                return;
            case HoverTarget.TrialNext:
                _actions.OnTryNextMethod?.Invoke(stepIdx);
                return;
            case HoverTarget.StepRow:
                _actions.OnSelectStep?.Invoke(stepIdx);
                return;
            case HoverTarget.DrawerButton:
                foreach (var btn in _drawerButtons)
                {
                    if (btn.Id == drawerBtnId)
                    {
                        btn.OnClick();
                        return;
                    }
                }
                return;
            default:
                if (_headerDragRect.Contains(e.Location))
                {
                    _dragging = true;
                    _dragStartScreen = Control.MousePosition;
                    _dragStartLocation = Location;
                }
                return;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    private (HoverTarget Kind, int StepIndex, string? DrawerBtnId) HitTest(Point pt)
    {
        if (_finishBtnRect.Contains(pt))
            return (HoverTarget.Finish, -1, null);
        if (!_drawerToggleRect.IsEmpty && _drawerToggleRect.Contains(pt))
            return (HoverTarget.ToggleDrawer, -1, null);
        if (!_pickLatchRect.IsEmpty && _pickLatchRect.Contains(pt))
            return (HoverTarget.TogglePickLatch, -1, null);

        if (_drawerOpen)
        {
            foreach (var btn in _drawerButtons)
            {
                if (btn.Rect.Contains(pt))
                    return (HoverTarget.DrawerButton, -1, btn.Id);
            }
        }

        if (HasSelectedTrialBar())
        {
            if (!_trialConfirmRect.IsEmpty && _trialConfirmRect.Contains(pt))
                return (HoverTarget.TrialConfirm, _state.SelectedIndex, null);
            if (!_trialNextRect.IsEmpty && _trialNextRect.Contains(pt))
                return (HoverTarget.TrialNext, _state.SelectedIndex, null);
        }

        if (_state.PendingAmbiguous != null)
        {
            if (_confirmBtnRect.Contains(pt))
                return (HoverTarget.ConfirmAmbiguous, -1, null);
            if (_discardBtnRect.Contains(pt))
                return (HoverTarget.DiscardAmbiguous, -1, null);
        }

        foreach (var row in _rowHitBoxes)
        {
            if (!row.DeleteRect.IsEmpty && row.DeleteRect.Contains(pt))
                return (HoverTarget.DeleteStep, row.StepIndex, null);
            if (!row.ApplyRect.IsEmpty && row.ApplyRect.Contains(pt))
                return (HoverTarget.ApplyStep, row.StepIndex, null);
            if (row.RowRect.Contains(pt))
                return (HoverTarget.StepRow, row.StepIndex, null);
        }

        return (HoverTarget.None, -1, null);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        _rowHitBoxes.Clear();
        _drawerButtons.Clear();
        _confirmBtnRect = Rectangle.Empty;
        _discardBtnRect = Rectangle.Empty;
        _trialConfirmRect = Rectangle.Empty;
        _trialNextRect = Rectangle.Empty;

        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        const TextFormatFlags rightFlags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        const TextFormatFlags centerFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        using var borderPen = new Pen(_border, 1f);
        g.DrawRectangle(borderPen, 0, 0, _baseHudWidth - 1, _leftHeight - 1);
        if (_drawerOpen && _actions.OnAddQuickBlock != null)
            g.DrawRectangle(borderPen, _baseHudWidth, 0, _drawerWidth - 1, Height - 1);

        DrawHeaderTargetIcon(g, S(18), _headerHeight / 2f);

        int titleLimit = !_pickLatchRect.IsEmpty
            ? _pickLatchRect.Left - S(8)
            : (!_drawerToggleRect.IsEmpty ? _drawerToggleRect.Left - S(8) : _baseHudWidth - S(14));
        int titleX = S(32);
        int titleW = Math.Max(S(100), titleLimit - titleX);
        TextRenderer.DrawText(g, _state.Title, _headerFont, new Rectangle(titleX, S(5), titleW, S(32)), _fg, flags);

        if (!_pickLatchRect.IsEmpty)
        {
            bool latched = _state.IsPickLatched;
            bool hoverLatch = _hoverKind == HoverTarget.TogglePickLatch;
            Color latchBg = latched
                ? (hoverLatch ? _okFillHover : _okFill)
                : (hoverLatch ? _surfaceSelected : _surface);
            Color latchBorder = latched ? _ok : _targetRed;
            Color latchFg = latched ? _primaryFg : _fg;
            using (var lBrush = new SolidBrush(latchBg))
                g.FillRectangle(lBrush, _pickLatchRect);
            using var lPen = new Pen(latchBorder, 1.2f);
            g.DrawRectangle(lPen, _pickLatchRect);
            TextRenderer.DrawText(g, latched ? "Picking" : "Pick element", _btnFont, _pickLatchRect, latchFg, centerFlags);
        }

        if (!_drawerToggleRect.IsEmpty)
        {
            Color tbBg = _drawerOpen
                ? _surfaceSelected
                : (_hoverKind == HoverTarget.ToggleDrawer ? _surfaceSelected : _surface);
            using (var tbBrush = new SolidBrush(tbBg))
                g.FillRectangle(tbBrush, _drawerToggleRect);
            using var tbPen = new Pen(_drawerOpen ? _accent : _border, 1f);
            g.DrawRectangle(tbPen, _drawerToggleRect);
            TextRenderer.DrawText(g, _drawerOpen ? "Blocks ✕" : "+ Blocks", _btnFont, _drawerToggleRect, _fg, centerFlags);
        }

        int y = _headerHeight;
        g.DrawLine(borderPen, S(10), y, _baseHudWidth - S(10), y);

        if (!string.IsNullOrWhiteSpace(_state.TargetSummary))
        {
            int barH = ActiveTargetBarHeight();
            if (IsGuideSummary())
            {
                var guideRect = new Rectangle(S(10), y + S(4), _baseHudWidth - S(20), barH - S(8));
                Color guideBgColor = _dark ? Color.FromArgb(62, 46, 16) : Color.FromArgb(0xFD, 0xF3, 0xDF);
                Color guideBorderColor = _dark ? Color.FromArgb(232, 178, 72) : Color.FromArgb(0xB7, 0x79, 0x1F);
                Color guideTextColor = _dark ? Color.FromArgb(255, 243, 214) : Color.FromArgb(0x5B, 0x37, 0x06);
                using (var guideBg = new SolidBrush(guideBgColor))
                    g.FillRectangle(guideBg, guideRect);
                using (var guideBorder = new Pen(guideBorderColor, 2f))
                    g.DrawRectangle(guideBorder, guideRect);
                TextRenderer.DrawText(
                    g,
                    _state.TargetSummary,
                    _guideFont,
                    new Rectangle(guideRect.X + S(10), guideRect.Y + S(4), guideRect.Width - S(20), guideRect.Height - S(8)),
                    guideTextColor,
                    TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                y += barH;
            }
            else
            {
                y += S(2);
                TextRenderer.DrawText(
                    g,
                    _state.TargetSummary,
                    _metaFont,
                    new Rectangle(S(14), y, _baseHudWidth - S(28), barH - S(2)),
                    _muted,
                    flags);
                y += barH - S(2);
            }
        }

        int stepCount = _state.Steps.Count;
        if (stepCount > 0)
        {
            y += S(6);
            int listTopY = y;
            int visibleCount = Math.Min(MaxVisibleSteps, stepCount);
            int endIdx = Math.Min(stepCount, _scrollOffset + visibleCount);

            for (int i = _scrollOffset; i < endIdx; i++)
            {
                var step = _state.Steps[i];
                var rowRect = new Rectangle(S(10), y, _baseHudWidth - S(20), _stepRowHeight - S(2));
                bool isSelected = i == _state.SelectedIndex;
                bool isRowHovered = _hoverKind == HoverTarget.StepRow && _hoverStepIndex == i;
                bool isApplyHovered = _hoverKind == HoverTarget.ApplyStep && _hoverStepIndex == i;
                bool isDelHovered = _hoverKind == HoverTarget.DeleteStep && _hoverStepIndex == i;

                Color rowBg = isSelected
                    ? _surfaceSelected
                    : (isRowHovered || isApplyHovered || isDelHovered ? _surface : _bg);
                if (rowBg != _bg)
                {
                    using var rowBrush = new SolidBrush(rowBg);
                    g.FillRectangle(rowBrush, rowRect);
                }

                if (isSelected)
                {
                    using var accentBrush = new SolidBrush(_accent);
                    g.FillRectangle(accentBrush, rowRect.Left, rowRect.Top + S(3), S(3), rowRect.Height - S(6));
                }

                Rectangle delRect = step.CanDelete
                    ? new Rectangle(rowRect.Right - S(26), rowRect.Top + S(2), S(22), rowRect.Height - S(4))
                    : Rectangle.Empty;

                Rectangle applyRect = step.CanApply
                    ? new Rectangle((delRect.IsEmpty ? rowRect.Right - S(4) : delRect.Left - S(6)) - S(66), rowRect.Top + S(3), S(66), rowRect.Height - S(6))
                    : Rectangle.Empty;

                int typeRight = !applyRect.IsEmpty
                    ? applyRect.Left - S(6)
                    : (delRect.IsEmpty ? rowRect.Right - S(8) : delRect.Left - S(6));
                int typeWidth = S(74);
                var typeRect = new Rectangle(typeRight - typeWidth, rowRect.Top, typeWidth, rowRect.Height);
                var textRect = new Rectangle(rowRect.Left + S(10), rowRect.Top, Math.Max(S(40), typeRect.Left - (rowRect.Left + S(14))), rowRect.Height);

                string line = $"{step.Index + 1}. {step.Title}";
                TextRenderer.DrawText(g, line, _stepFont, textRect, _fg, flags);

                if (!string.IsNullOrWhiteSpace(step.ControlType))
                    TextRenderer.DrawText(g, step.ControlType, _metaFont, typeRect, _muted, rightFlags);

                if (!applyRect.IsEmpty)
                {
                    Color applyBg = step.IsApplying
                        ? _primaryActive
                        : (isApplyHovered ? _primaryHover : _primary);
                    using (var applyBrush = new SolidBrush(applyBg))
                        g.FillRectangle(applyBrush, applyRect);

                    if (step.LastApplyOk == true)
                    {
                        using var okPen = new Pen(_ok, 1.2f);
                        g.DrawRectangle(okPen, applyRect);
                    }
                    else if (step.LastApplyOk == false)
                    {
                        using var failPen = new Pen(_amber, 1.2f);
                        g.DrawRectangle(failPen, applyRect);
                    }

                    string applyLabel = step.IsApplying
                        ? "..."
                        : (step.LastApplyOk == true ? "✓ Apply" : step.LastApplyOk == false ? "! Apply" : "Apply");
                    TextRenderer.DrawText(g, applyLabel, _badgeFont, applyRect, _primaryFg, centerFlags);
                }

                if (!delRect.IsEmpty)
                {
                    if (isDelHovered)
                    {
                        using var delBg = new SolidBrush(Color.FromArgb(45, _danger.R, _danger.G, _danger.B));
                        g.FillRectangle(delBg, delRect);
                    }
                    TextRenderer.DrawText(
                        g,
                        "×",
                        _headerFont,
                        delRect,
                        isDelHovered ? _danger : _muted,
                        centerFlags);
                }

                _rowHitBoxes.Add((step.Index, rowRect, applyRect, delRect));
                y += _stepRowHeight;
            }

            if (stepCount > MaxVisibleSteps)
            {
                int trackH = visibleCount * _stepRowHeight - S(4);
                int trackX = _baseHudWidth - S(7);
                var trackRect = new Rectangle(trackX, listTopY + S(2), S(4), trackH);
                using (var trackBrush = new SolidBrush(_border))
                    g.FillRectangle(trackBrush, trackRect);
                int thumbH = Math.Max(S(18), trackH * visibleCount / stepCount);
                int maxScroll = stepCount - visibleCount;
                int thumbY = trackRect.Top + (maxScroll > 0 ? (trackH - thumbH) * _scrollOffset / maxScroll : 0);
                using (var thumbBrush = new SolidBrush(_accent))
                    g.FillRectangle(thumbBrush, trackX, thumbY, S(4), thumbH);

                string scrollInfo = $"Showing: {_scrollOffset + 1}–{endIdx} / {stepCount} (scroll with mouse wheel)";
                TextRenderer.DrawText(g, scrollInfo, _metaFont, new Rectangle(S(14), y, _baseHudWidth - S(28), S(18)), _muted, flags);
                y += S(18);
            }

            y += S(14);
        }

        if (_state.SelectedIndex >= 0 && _state.SelectedIndex < stepCount)
        {
            var sel = _state.Steps[_state.SelectedIndex];
            bool showTrialBar = sel.CanConfirmMethod || sel.CanTryNextMethod;
            int boxH = showTrialBar ? _detailBoxExpandedHeight : _detailBoxHeight;
            var box = new Rectangle(S(10), y, _baseHudWidth - S(20), boxH);
            using (var boxBrush = new SolidBrush(_surface))
                g.FillRectangle(boxBrush, box);
            using (var selPen = new Pen(_accent, 1f))
                g.DrawRectangle(selPen, box);

            string row1 = sel.IsMethodConfirmed && !string.IsNullOrWhiteSpace(sel.MethodLabel) && !showTrialBar
                ? $"Element: {sel.ActionLabel} → {sel.ElementName}  [✓ {sel.MethodLabel}]"
                : $"Element: {sel.ActionLabel} → {sel.ElementName}";
            string row2 = string.IsNullOrWhiteSpace(sel.WindowTitle)
                ? $"Type: {(string.IsNullOrWhiteSpace(sel.ControlType) ? "—" : sel.ControlType)}"
                : $"Type: {(string.IsNullOrWhiteSpace(sel.ControlType) ? "—" : sel.ControlType)}  ·  Window: {TruncateMiddle(sel.WindowTitle, 30, 15)}";
            string row3 = $"Selector: {(string.IsNullOrWhiteSpace(sel.SelectorSummary) ? "Auto" : sel.SelectorSummary)}";

            TextRenderer.DrawText(g, row1, _stepFont, new Rectangle(box.Left + S(10), box.Top + S(5), box.Width - S(20), S(20)), _fg, flags);
            TextRenderer.DrawText(g, row2, _metaFont, new Rectangle(box.Left + S(10), box.Top + S(25), box.Width - S(20), S(18)), _muted, flags);
            TextRenderer.DrawText(g, row3, _metaFont, new Rectangle(box.Left + S(10), box.Top + S(44), box.Width - S(20), S(18)), _muted, flags);

            if (showTrialBar)
            {
                int barY = box.Top + S(66);
                g.DrawLine(borderPen, box.Left + S(8), barY, box.Right - S(8), barY);

                int rightEdge = box.Right - S(10);
                if (sel.CanTryNextMethod)
                {
                    _trialNextRect = new Rectangle(rightEdge - S(112), barY + S(4), S(112), S(22));
                    rightEdge = _trialNextRect.Left - S(6);
                    bool hovNext = _hoverKind == HoverTarget.TrialNext;
                    using (var nBrush = new SolidBrush(hovNext ? _surfaceSelected : _bg))
                        g.FillRectangle(nBrush, _trialNextRect);
                    g.DrawRectangle(borderPen, _trialNextRect);
                    TextRenderer.DrawText(g, "↻ Try Another", _badgeFont, _trialNextRect, _fg, centerFlags);
                }

                if (sel.CanConfirmMethod)
                {
                    _trialConfirmRect = new Rectangle(rightEdge - S(86), barY + S(4), S(86), S(22));
                    rightEdge = _trialConfirmRect.Left - S(8);
                    bool hovConf = _hoverKind == HoverTarget.TrialConfirm;
                    Color confBg = hovConf ? _okFillHover : _okFill;
                    using (var confBrush = new SolidBrush(confBg))
                        g.FillRectangle(confBrush, _trialConfirmRect);
                    TextRenderer.DrawText(g, "✓ Worked", _badgeFont, _trialConfirmRect, _primaryFg, centerFlags);
                }

                string trialText = sel.IsMethodConfirmed && !string.IsNullOrWhiteSpace(sel.MethodLabel)
                    ? $"✓ Pinned: {sel.MethodLabel}"
                    : $"Trying: {sel.TrialMethodLabel ?? (string.IsNullOrWhiteSpace(sel.MethodLabel) ? "Auto" : sel.MethodLabel)}";
                TextRenderer.DrawText(
                    g,
                    trialText,
                    _metaFont,
                    new Rectangle(box.Left + S(10), barY + S(5), Math.Max(S(60), rightEdge - (box.Left + S(10))), S(20)),
                    sel.IsMethodConfirmed ? _ok : _fg,
                    flags);
            }

            y += boxH + S(8);
        }

        if (_state.PendingAmbiguous is { } amb)
        {
            var ambBox = new Rectangle(S(10), y, _baseHudWidth - S(20), _ambiguousBoxHeight);
            using (var ambBg = new SolidBrush(Color.FromArgb(24, _amber.R, _amber.G, _amber.B)))
                g.FillRectangle(ambBg, ambBox);
            using (var ambPen = new Pen(_amber, 1f))
                g.DrawRectangle(ambPen, ambBox);

            string ambText = $"Multiple elements matched: {amb.Label} (add as #{amb.Ordinal}?)";
            TextRenderer.DrawText(g, ambText, _stepFont, new Rectangle(ambBox.Left + S(10), ambBox.Top + S(6), ambBox.Width - S(20), S(22)), _fg, flags);

            _confirmBtnRect = new Rectangle(ambBox.Left + S(10), ambBox.Top + S(33), S(134), S(24));
            _discardBtnRect = new Rectangle(_confirmBtnRect.Right + S(8), ambBox.Top + S(33), S(86), S(24));

            Color cBg = _hoverKind == HoverTarget.ConfirmAmbiguous ? _primaryHover : _primary;
            using (var cBrush = new SolidBrush(cBg))
                g.FillRectangle(cBrush, _confirmBtnRect);
            TextRenderer.DrawText(g, "Confirm & Add", _btnFont, _confirmBtnRect, _primaryFg, centerFlags);

            Color dBg = _hoverKind == HoverTarget.DiscardAmbiguous ? _surfaceSelected : _surface;
            using (var dBrush = new SolidBrush(dBg))
                g.FillRectangle(dBrush, _discardBtnRect);
            g.DrawRectangle(borderPen, _discardBtnRect);
            TextRenderer.DrawText(g, "Cancel", _btnFont, _discardBtnRect, _fg, centerFlags);

            y += _ambiguousBoxHeight + S(8);
        }

        // Status/error on left (deduped against TargetSummary), Finish/Cancel on right.
        int footerTop = _leftHeight - _footerHeight;
        g.DrawLine(borderPen, S(10), footerTop, _baseHudWidth - S(10), footerTop);
        if (_state.IsBusy)
        {
            string busyText = string.IsNullOrWhiteSpace(_state.Status) ? "Working..." : _state.Status;
            string line = $"{SpinnerFrames[_spinnerFrame]} {busyText}";
            TextRenderer.DrawText(
                g,
                line,
                _metaFont,
                new Rectangle(S(14), footerTop + S(2), Math.Max(S(60), _finishBtnRect.Left - S(22)), _footerHeight - S(4)),
                _ok,
                flags);
        }
        else if (!string.IsNullOrWhiteSpace(_state.Status)
            && !string.Equals(_state.Status, _state.TargetSummary, StringComparison.Ordinal))
        {
            Color statusColor = _state.IsError ? _amber : _ok;
            TextRenderer.DrawText(
                g,
                _state.Status,
                _metaFont,
                new Rectangle(S(14), footerTop + S(2), Math.Max(S(60), _finishBtnRect.Left - S(22)), _footerHeight - S(4)),
                statusColor,
                flags);
        }

        Color finBg = _hoverKind == HoverTarget.Finish
            ? _primaryHover
            : (_state.Steps.Count > 0 ? _primary : _surface);
        Color finFg = (_hoverKind == HoverTarget.Finish || _state.Steps.Count > 0) ? _primaryFg : _fg;
        using (var finBrush = new SolidBrush(finBg))
            g.FillRectangle(finBrush, _finishBtnRect);
        g.DrawRectangle(_state.Steps.Count > 0 && _hoverKind != HoverTarget.Finish ? borderPen : borderPen, _finishBtnRect);
        string finishLabel = _state.Steps.Count > 0 ? "Finish" : "Cancel";
        TextRenderer.DrawText(g, finishLabel, _btnFont, _finishBtnRect, finFg, centerFlags);

        if (_drawerOpen && _actions.OnAddQuickBlock != null)
            PaintQuickDrawer(g, borderPen, flags, centerFlags);
    }

    private void PaintQuickDrawer(Graphics g, Pen borderPen, TextFormatFlags flags, TextFormatFlags centerFlags)
    {
        int dx = _baseHudWidth;
        g.DrawLine(borderPen, dx, S(6), dx, Height - S(6));

        int innerX = dx + S(12);
        int innerW = _drawerWidth - S(24);

        TextRenderer.DrawText(g, "Type text", _headerFont, new Rectangle(innerX, S(10), innerW, S(20)), _fg, flags);
        RegisterDrawerButton("text.add", new Rectangle(innerX, S(64), S(72), S(24)), "Add", false, () => SubmitTextInput(false));
        RegisterDrawerButton("text.apply", new Rectangle(innerX + S(78), S(64), innerW - S(78), S(24)), "Add + Apply", true, () => SubmitTextInput(true));

        g.DrawLine(borderPen, innerX, S(98), innerX + innerW, S(98));
        TextRenderer.DrawText(g, "Send shortcut", _headerFont, new Rectangle(innerX, S(106), innerW, S(20)), _fg, flags);

        string[] shortcuts = { "Enter", "Tab", "Esc", "Ctrl+A", "Ctrl+C", "Ctrl+V" };
        int chipGap = S(6);
        int chipW = (innerW - S(12)) / 3;
        for (int s = 0; s < shortcuts.Length; s++)
        {
            string sc = shortcuts[s];
            int col = s % 3;
            int row = s / 3;
            int bx = innerX + col * (chipW + chipGap);
            int by = S(132) + row * S(30);
            RegisterDrawerButton("sc." + sc, new Rectangle(bx, by, chipW, S(24)), sc, false,
                () => _actions.OnAddQuickBlock?.Invoke("SendShortcut", sc, false));
        }

        RegisterDrawerButton("sc.custom", new Rectangle(innerX + innerW - S(48), S(203), S(48), S(24)), "Add", false, SubmitShortcutInput);

        g.DrawLine(borderPen, innerX, S(236), innerX + innerW, S(236));
        TextRenderer.DrawText(g, "Wait", _headerFont, new Rectangle(innerX, S(244), innerW, S(20)), _fg, flags);

        (string Id, string Label, string Ms)[] delays =
        {
            ("delay.500", "0.5 s", "500"),
            ("delay.1000", "1 s", "1000"),
            ("delay.2000", "2 s", "2000")
        };
        for (int d = 0; d < delays.Length; d++)
        {
            var item = delays[d];
            int bx = innerX + d * (chipW + chipGap);
            RegisterDrawerButton(item.Id, new Rectangle(bx, S(270), chipW, S(24)), item.Label, false,
                () => _actions.OnAddQuickBlock?.Invoke("Delay", item.Ms, false));
        }

        RegisterDrawerButton("win.focus", new Rectangle(innerX, S(302), innerW, S(24)), "Bring window to front", false,
            () => _actions.OnAddQuickBlock?.Invoke("FocusWindow", "", false));

        g.DrawLine(borderPen, innerX, S(334), innerX + innerW, S(334));
        TextRenderer.DrawText(g, "Scroll page", _headerFont, new Rectangle(innerX, S(340), innerW, S(20)), _fg, flags);
        int halfW = (innerW - S(6)) / 2;
        RegisterDrawerButton("scroll.up", new Rectangle(innerX, S(364), halfW, S(24)), "↑ Up", false,
            () => _actions.OnAddQuickBlock?.Invoke("input.scroll", "Yukarı", true));
        RegisterDrawerButton("scroll.down", new Rectangle(innerX + halfW + S(6), S(364), innerW - halfW - S(6), S(24)), "↓ Down", true,
            () => _actions.OnAddQuickBlock?.Invoke("input.scroll", "Aşağı", true));

        if (_actions.OnCaptureScreenArea != null)
        {
            g.DrawLine(borderPen, innerX, S(396), innerX + innerW, S(396));
            TextRenderer.DrawText(g, "Capture screen region", _headerFont, new Rectangle(innerX, S(403), innerW, S(20)), _fg, flags);
            RegisterDrawerButton("area.capture", new Rectangle(innerX, S(427), innerW, S(26)), "Capture screen region", false,
                () => _actions.OnCaptureScreenArea?.Invoke());

            int pendingTopY = S(461);
            if (_actions.OnCaptureSliderTrack != null)
            {
                RegisterDrawerButton("slider.capture", new Rectangle(innerX, S(459), innerW, S(26)), "Capture screen slider", false,
                    () => _actions.OnCaptureSliderTrack?.Invoke());
                pendingTopY = S(493);
            }

            if (!string.IsNullOrWhiteSpace(_state.PendingCapturedTemplateId))
            {
                string tplId = _state.PendingCapturedTemplateId!;
                string tplName = string.IsNullOrWhiteSpace(_state.PendingCapturedTemplateName) ? "Captured region" : _state.PendingCapturedTemplateName!;
                var cardRect = new Rectangle(innerX, pendingTopY, innerW, S(88));
                using (var cardBg = new SolidBrush(_surfaceSelected))
                    g.FillRectangle(cardBg, cardRect);
                using (var cardPen = new Pen(_accent, 1f))
                    g.DrawRectangle(cardPen, cardRect);

                int cardPad = S(6);
                int cardInnerW = cardRect.Width - cardPad * 2;
                int cardHalfW = (cardInnerW - S(6)) / 2;
                string prompt = tplName.Length > 18 ? $"What to do with {tplName[..18]}…?" : $"What to do with {tplName}?";
                TextRenderer.DrawText(
                    g,
                    prompt,
                    _metaFont,
                    new Rectangle(cardRect.Left + cardPad, cardRect.Top + S(5), cardInnerW - S(20), S(18)),
                    _fg,
                    flags);

                RegisterDrawerButton("area.dismiss", new Rectangle(cardRect.Right - S(22), cardRect.Top + S(3), S(18), S(18)), "×", false,
                    () => _actions.OnDismissCapturedArea?.Invoke());
                RegisterDrawerButton("area.readText", new Rectangle(cardRect.Left + cardPad, cardRect.Top + S(27), cardInnerW, S(24)), "Read text (OCR)", true,
                    () => _actions.OnCommitCapturedAreaAction?.Invoke(tplId, "readText"));
                RegisterDrawerButton("area.click", new Rectangle(cardRect.Left + cardPad, cardRect.Top + S(56), cardHalfW, S(24)), "Click image", false,
                    () => _actions.OnCommitCapturedAreaAction?.Invoke(tplId, "click"));
                RegisterDrawerButton("area.wait", new Rectangle(cardRect.Left + cardPad + cardHalfW + S(6), cardRect.Top + S(56), cardInnerW - cardHalfW - S(6), S(24)), "Wait until visible", false,
                    () => _actions.OnCommitCapturedAreaAction?.Invoke(tplId, "wait"));
            }
        }

        foreach (var btn in _drawerButtons)
        {
            bool hovered = _hoverKind == HoverTarget.DrawerButton && _hoverDrawerBtnId == btn.Id;
            Color bg = btn.Primary
                ? (hovered ? _primaryHover : _primary)
                : (hovered ? _surfaceSelected : _surface);
            Color fg = btn.Primary ? _primaryFg : _fg;
            using (var brush = new SolidBrush(bg))
                g.FillRectangle(brush, btn.Rect);
            if (!btn.Primary)
                g.DrawRectangle(borderPen, btn.Rect);
            TextRenderer.DrawText(g, btn.Label, _badgeFont, btn.Rect, fg, centerFlags);
        }
    }

    private void RegisterDrawerButton(string id, Rectangle rect, string label, bool primary, Action onClick)
        => _drawerButtons.Add((id, rect, label, primary, onClick));

    private void DrawHeaderTargetIcon(Graphics g, float cx, float cy)
    {
        var prev = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float r = 5f * _dpiScale;
        float ext = r + 2.5f * _dpiScale;
        using var pen = new Pen(_targetRed, 1.6f);
        g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
        g.DrawLine(pen, cx - ext, cy, cx + ext, cy);
        g.DrawLine(pen, cx, cy - ext, cx, cy + ext);
        g.SmoothingMode = prev;
    }

    protected override void Dispose(bool disposing)
    {
        if (ReferenceEquals(_active, this))
            _active = null;
        if (disposing)
        {
            _spinnerTimer?.Stop();
            _spinnerTimer?.Dispose();
            _spinnerTimer = null;
            _headerFont.Dispose();
            _badgeFont.Dispose();
            _btnFont.Dispose();
            _stepFont.Dispose();
            _metaFont.Dispose();
            _guideFont.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }
}
