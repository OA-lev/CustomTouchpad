using System.Diagnostics;
using System.Text.Json;

namespace CustomTouchpad;

// Pure view state: neither clearing nor pausing touches the writer or subscription.
internal sealed class TraceViewModel
{
    internal sealed record Row(string Json, string Area, string Stage, string Level, string Message, string Time, string Group, string Data);
    internal readonly List<Row> Rows = new();
    internal bool Paused;
    internal void Add(IEnumerable<string> lines)
    {
        if (Paused) return;
        foreach (var line in lines) {
            try {
                using var doc = JsonDocument.Parse(line); var e = doc.RootElement;
                string Get(string key) => e.TryGetProperty(key, out var v) ? v.ToString() : "";
                string group = "";
                foreach (string key in new[] { "attempt", "pick", "run" }) {
                    string id = Get(key); if (id.Length != 0 && id != "0") { group = key + ":" + id; break; }
                }
                string time = DateTimeOffset.TryParse(Get("t"), out var t) ? t.ToString("HH:mm:ss.fff") : Get("t");
                Rows.Add(new(line, Get("area"), Get("stage"), Get("lvl"), Get("msg"), time, group, Get("data")));
            } catch (JsonException) { }
        }
        if (Rows.Count > 2000) Rows.RemoveRange(0, Rows.Count - 2000);
    }
    internal static int Category(Row row)
    {
        string s = (row.Area + " " + row.Stage).ToLowerInvariant();
        if (new[] { "contact", "tap", "multi", "edge", "input" }.Any(s.Contains)) return 0;
        if (new[] { "trigger", "gate", "admission" }.Any(s.Contains)) return 1;
        if (s.Contains("resolv")) return 2;
        if (new[] { "pick", "editor", "record" }.Any(s.Contains)) return 3;
        if (new[] { "run", "step", "driver", "worker", "foreground" }.Any(s.Contains)) return 4;
        return 5;
    }
    internal IEnumerable<Row> Filter(bool[] enabled, bool warnings) => Rows.Where(r => enabled[Category(r)] && (!warnings || r.Level is "warn" or "error"));
    internal static string[] ForGroup(IEnumerable<string> lines, string group)
    {
        int colon = group.IndexOf(':'); if (colon < 1) return Array.Empty<string>();
        string key = group[..colon], id = group[(colon + 1)..];
        return lines.Where(line => { try { using var d = JsonDocument.Parse(line); return d.RootElement.TryGetProperty(key, out var v) && v.ToString() == id; } catch (JsonException) { return false; } }).ToArray();
    }
}

internal sealed class MacroTraceLiveForm : Form
{
    private static MacroTraceLiveForm? _instance;
    private readonly MacroTrace.TraceSubscription _subscription = MacroTrace.Subscribe();
    private readonly TraceViewModel _model = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly CheckBox[] _filters = new CheckBox[6];
    private readonly CheckBox _warnings = new() { Text = "Yalnız uyarı/hata", AutoSize = true };
    private readonly Label _footer = new() { AutoSize = true };
    private readonly Button _pause = UiTheme.Secondary("Durdur");
    private string _selectedGroup = "";
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
    protected override void WndProc(ref Message m) { if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } base.WndProc(ref m); }
    internal static void ShowSingle()
    {
        if (_instance == null || _instance.IsDisposed) _instance = new MacroTraceLiveForm();
        if (!_instance.Visible) _instance.Show();
    }
    private MacroTraceLiveForm()
    {
        Text = "Canlı günlük"; Name = "macroTraceLive"; ShowInTaskbar = false; TopMost = true;
        Size = new Size(1000, 620); MinimumSize = new Size(450, 350); StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        string[] names = { "Girdi", "Tetik ve kapılar", "Çözümleme", "Kayıt", "Çalıştırma", "Uygulama" };
        for (int i = 0; i < names.Length; i++) { var box = new CheckBox { Text = names[i], AutoSize = true, Checked = true }; box.CheckedChanged += (_, _) => RefreshRows(); _filters[i] = box; filters.Controls.Add(box); }
        _warnings.CheckedChanged += (_, _) => RefreshRows(); filters.Controls.Add(_warnings);
        var top = new CheckBox { Text = "En üstte tut", Checked = true, AutoSize = true }; top.CheckedChanged += (_, _) => TopMost = top.Checked; filters.Controls.Add(top);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _pause.Click += (_, _) => { _model.Paused = !_model.Paused; _pause.Text = _model.Paused ? "Devam" : "Durdur"; };
        var clear = UiTheme.Secondary("Temizle"); clear.Click += (_, _) => { _model.Rows.Clear(); _selectedGroup = ""; RefreshRows(); };
        var copy = UiTheme.Secondary("Seçili denemeyi kopyala"); copy.Click += (_, _) => {
            try { var rows = TraceViewModel.ForGroup(MacroTrace.RecentLines(), _selectedGroup); if (rows.Length > 0) Clipboard.SetText(string.Join("\n", rows)); }
            catch (Exception ex) { Program.SetStatus("Günlük kopyalanamadı: " + ex.Message); }
        };
        var open = UiTheme.Secondary("Günlük klasörünü aç"); open.Click += (_, _) => {
            try { if (MacroTrace.Folder != null) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + MacroTrace.Folder + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Program.SetStatus("Günlük klasörü açılamadı: " + ex.Message); }
        };
        actions.Controls.AddRange(new Control[] { _pause, clear, copy, open });
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedItem is TraceViewModel.Row row) { _selectedGroup = row.Group; _list.Invalidate(); } };
        _list.DrawItem += DrawRow;
        layout.Controls.Add(filters, 0, 0); layout.Controls.Add(_list, 0, 1); layout.Controls.Add(actions, 0, 2); layout.Controls.Add(_footer, 0, 3); Controls.Add(layout);
        UiTheme.Apply(this);
        _timer.Tick += (_, _) => { var lines = _subscription.Take(); if (!_model.Paused && lines.Length > 0) { _model.Add(lines); RefreshRows(); } UpdateFooter(); };
        _timer.Start(); FormClosed += (_, _) => { _timer.Stop(); _timer.Dispose(); _subscription.Dispose(); if (ReferenceEquals(_instance, this)) _instance = null; };
    }
    private void RefreshRows()
    {
        _list.BeginUpdate(); _list.Items.Clear(); foreach (var row in _model.Filter(_filters.Select(f => f.Checked).ToArray(), _warnings.Checked)) _list.Items.Add(row); _list.EndUpdate(); UpdateFooter();
    }
    private void UpdateFooter() => _footer.Text = $"Gösterilen: {_list.Items.Count} • canlı kayıp: {_subscription.Dropped} • disk kaybı: {MacroTrace.DiskDropped} • yazılamayan: {MacroTrace.WriteFailures} — test paketi henüz hazır değil";
    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _list.Items[e.Index] is not TraceViewModel.Row r) return;
        bool marked = r.Group.Length > 0 && r.Group == _selectedGroup;
        using var bg = new SolidBrush(marked ? Color.FromArgb(55, 70, 90) : _list.BackColor); e.Graphics.FillRectangle(bg, e.Bounds);
        var color = r.Level == "error" ? Color.IndianRed : r.Level == "warn" ? Color.DarkOrange : _list.ForeColor;
        string data = r.Data.Length > 160 ? r.Data[..160] + "…" : r.Data;
        TextRenderer.DrawText(e.Graphics, $"{r.Time} • {r.Group} • {r.Area}/{r.Stage} • {r.Message} • {data}", e.Font, e.Bounds, color, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }
}
