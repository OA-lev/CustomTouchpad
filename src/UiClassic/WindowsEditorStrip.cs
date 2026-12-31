using System;
using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class WindowsEditorStrip : TableLayoutPanel
{
    private WindowsEditorState? _model;
    private readonly bool _compact;
    private readonly Label _mode = new() { Name = "windowsModeBadge", Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _text = new() { Name = "windowsEditorSummary", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(8, 4, 8, 4) };
    private readonly Button _action = new() { Name = "windowsEditorAction", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
    public event Action? ActionRequested;
    internal WindowsEditorStrip(bool compact = false) {
        _compact = compact;
        Name = "windowsEditorStrip"; Dock = DockStyle.Top; AutoSize = true; Padding = new Padding(8); ColumnCount = 3; RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(_mode, 0, 0); Controls.Add(_text, 1, 0); Controls.Add(_action, 2, 0);
        UiTheme.Style(_action, "secondary"); _action.Click += (_, _) => ActionRequested?.Invoke();
        SizeChanged += (_, _) => ResizeText();
    }
    internal void Bind(WindowsEditorState model) {
        if (_model != null) _model.Changed -= RefreshState;
        _model = model; _model.Changed += RefreshState; RefreshState();
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = proposedSize.Width > 0 ? proposedSize.Width : Width;
        int action = _action.Text.Length > 0 ? _action.PreferredSize.Width + _action.Margin.Horizontal : 0;
        int available = Math.Max(80, width - Padding.Horizontal - (_compact ? 0 : _mode.PreferredSize.Width) - action - _text.Margin.Horizontal - 12);
        int textHeight = TextRenderer.MeasureText(_text.Text, _text.Font, new Size(available, int.MaxValue), TextFormatFlags.WordBreak).Height + _text.Margin.Vertical;
        return new Size(width, Padding.Vertical + Math.Max(textHeight, Math.Max(TextRenderer.MeasureText(_mode.Text, _mode.Font).Height, TextRenderer.MeasureText(_action.Text, _action.Font).Height + _action.Padding.Vertical + 8 + _action.Margin.Vertical)));
    }
    private void ResizeText() { _text.MaximumSize = new Size(Math.Max(80, ClientSize.Width - (_compact ? 0 : _mode.PreferredSize.Width) - (_action.Text.Length > 0 ? _action.PreferredSize.Width : 0) - 70), 0); }
    private void RefreshState() {
        if (_model == null || IsDisposed) return;
        bool active = _model.Selecting || _model.Phase is WindowsEditorPhase.Inspecting or WindowsEditorPhase.Running or WindowsEditorPhase.AwaitingTrial or WindowsEditorPhase.Error or WindowsEditorPhase.AwaitingRecovery;
        if (_compact) { Visible = active; _mode.Visible = false; ColumnStyles[0].SizeType = SizeType.Absolute; ColumnStyles[0].Width = 0; }
        _mode.Text = (_model.Mode == "Komut" ? "▶ " : _model.Mode == "Tanı" ? "◇ " : "Ⅱ ") + _model.Mode;
        _mode.ForeColor = _model.Selecting ? Color.White : _model.Mode == "Komut" ? UiTheme.Success : _model.Mode == "Tanı" ? UiTheme.Accent : UiTheme.DangerColor;
        BackColor = _model.Selecting ? UiTheme.Accent : UiTheme.CardBg;
        _text.ForeColor = _model.Selecting ? Color.White : UiTheme.Text;
        _text.Text = _model.Text;
        _action.Text = _compact ? (_model.Selecting ? "Seçimi bitir" : _model.Phase is WindowsEditorPhase.Inspecting or WindowsEditorPhase.Running or WindowsEditorPhase.AwaitingTrial ? "Durdur" : "") : _model.Action;
        _action.Visible = _action.Text.Length > 0; ResizeText();
    }
    protected override void Dispose(bool disposing) { if (disposing && _model != null) _model.Changed -= RefreshState; base.Dispose(disposing); }
}
