using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

// Editor-session diagnostics only: never persisted with a macro or collected automatically from a page.
public sealed class WindowsMacroDiagnostics
{
    private readonly Queue<string> _entries = new();
    public event Action? Changed;
    public string LastIssue { get; private set; } = "Henüz hata veya ret kaydı yok.";
    public string Text => string.Join(Environment.NewLine + Environment.NewLine, _entries);
    public void Record(string stage, string message, Exception? error = null, bool issue = false)
    {
        MacroTrace.Write("editor", stage, error != null ? TraceLevel.Error : issue ? TraceLevel.Warn : TraceLevel.Info, message, error: error);
        string detail = error == null ? message : message + Environment.NewLine + error;
        if (detail.Length > 6000) detail = detail[..6000] + " …";
        string heading = $"{DateTime.Now:HH:mm:ss.fff} • {stage}";
        if (issue || error != null) LastIssue = heading + " • " + message;
        _entries.Enqueue(heading + Environment.NewLine + detail);
        while (_entries.Count > 60) _entries.Dequeue();
        Changed?.Invoke();
    }
    public void Clear()
    {
        _entries.Clear(); LastIssue = "Henüz hata veya ret kaydı yok."; Changed?.Invoke();
    }
}

internal sealed class WindowsMacroDiagnosticsView : UserControl
{
    private sealed class DiagnosticButton : Button
    {
        public DiagnosticButton() { Font = UiTheme.Small; AutoSize = true; Margin = new Padding(2, 0, 2, 0); }
        public override Size GetPreferredSize(Size proposedSize) => TextRenderer.MeasureText(Text, Font) + new Size(10, 6);
        protected override void OnPaddingChanged(EventArgs e)
        {
            if (Padding != Padding.Empty) { Padding = Padding.Empty; return; }
            base.OnPaddingChanged(e);
        }
    }
    private readonly WindowsMacroDiagnostics _model;
    private readonly ToolTip _tip = new();
    public event Action<bool>? DetailsVisibilityChanged;
    private readonly Label _lastIssue = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox _details = new() { Name = "windowsDiagnosticsText", AccessibleName = "Makro tanı kaydı", Dock = DockStyle.Fill,
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false };
    public WindowsMacroDiagnosticsView(WindowsMacroDiagnostics model, bool compact = false)
    {
        _model = model; Name = "windowsDiagnostics"; Dock = DockStyle.Fill; AutoScaleMode = AutoScaleMode.None; Font = UiTheme.Small;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var details = new DiagnosticButton { Name = "windowsDiagnosticsDetails", Text = "Ayrıntı", Visible = compact };
        _details.Visible = !compact;
        details.Click += (_, _) => { _details.Visible = !_details.Visible; DetailsVisibilityChanged?.Invoke(_details.Visible); };
        var copy = new DiagnosticButton { Name = "windowsDiagnosticsCopy", Text = "Tanıyı kopyala" };
        var clear = new DiagnosticButton { Name = "windowsDiagnosticsClear", Text = "Temizle" };
        copy.Click += (_, _) => {
            try { if (_model.Text.Length > 0) Clipboard.SetText(_model.Text); }
            catch (Exception ex) { _model.Record("Tanıyı kopyalama", "Pano kullanılamadı; metni seçip Ctrl+C ile kopyalayabilirsiniz.", ex, true); }
        };
        clear.Click += (_, _) => _model.Clear();
        header.Controls.Add(_lastIssue, 0, 0); header.Controls.Add(details, 1, 0); header.Controls.Add(copy, 2, 0); header.Controls.Add(clear, 3, 0);
        layout.Controls.Add(header, 0, 0); layout.Controls.Add(_details, 0, 1); Controls.Add(layout);
        _model.Changed += RefreshLog; RefreshLog();
    }
    private void RefreshLog()
    {
        _lastIssue.Text = "Son sorun: " + _model.LastIssue;
        _tip.SetToolTip(_lastIssue, _lastIssue.Text);
        _details.Text = _model.Text;
        _details.SelectionStart = _details.TextLength; _details.ScrollToCaret();
    }
    protected override void Dispose(bool disposing) { if (disposing) { _model.Changed -= RefreshLog; _tip.Dispose(); } base.Dispose(disposing); }
}
