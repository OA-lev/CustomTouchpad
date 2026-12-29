using System.Drawing;
using System.Windows.Forms;
using E = CustomTouchpad.Electron;

namespace CustomTouchpad;

// Small explicit attach/page picker. It never enumerates processes, ports, profiles or applications.
public sealed class ElectronMacroForm : Form
{
    private sealed record PageChoice(string Id, string Url) { public override string ToString() => Url + " • " + Id; }
    private sealed record ElementChoice(AutomationElementInfo Element) { public override string ToString() => Element.Selector.Electron!.Css + " • " + Element.Name + (Element.Ambiguous ? " • belirsiz" : ""); }
    private readonly WindowsMacroService _service;
    private readonly AutomationDraft _draft = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBox _endpoint = new() { Name = "electronEndpoint", Width = 230, Text = "http://127.0.0.1:9222" };
    private readonly NumericUpDown _pid = new() { Name = "electronPid", Minimum = 1, Maximum = int.MaxValue, Width = 90 };
    private readonly CheckBox _consent = new() { Name = "electronConsent", AutoSize = true, Text = "Bu debug hedefine bağlanmaya izin veriyorum" };
    private readonly ComboBox _pages = new() { Name = "electronPages", Width = 480, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListBox _elements = new() { Name = "electronElements", Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly ListBox _steps = new() { Name = "electronSteps", Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly TextBox _name = new() { Name = "electronName", Width = 240 };
    private readonly ComboBox _trigger = new() { Name = "electronExecutionPolicy", Enabled = false, Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _actions = new() { Name = "electronAction", Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _text = new() { Name = "electronText", Width = 240 };
    private readonly NumericUpDown _timeout = new() { Name = "electronTimeout", Minimum = 100, Maximum = 30000, Increment = 100, Value = 3000, Width = 85 };
    private readonly ComboBox _saved = new() { Name = "electronSaved", Width = 330, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _status = new() { Name = "electronStatus", AutoSize = true, MaximumSize = new Size(950, 0), Text = "Bağlantı izni → sayfayı seç → açıkça bağla → öğe ekle." };
    private readonly Label _state = new() { Name = "electronState", AutoSize = true };
    private readonly TableLayoutPanel _editor = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, AutoScroll = true, Padding = new Padding(10) };
    private E.BrowserSession? _session;
    private AutomationTarget? _target;
    private bool _binding, _busy, _disposed;
    internal AutomationDraft DraftModel => _draft;

    internal void OpenDefinition(string id)
    {
        _saved.SelectedItem = _saved.Items.Cast<AutomationMacroDefinition>().FirstOrDefault(d => d.Id == id);
        if (_saved.SelectedItem is AutomationMacroDefinition d) {
            _draft.Load(d); _target = null; _elements.Items.Clear();
            _status.Text = "Kaydedilen hedef geçmiş bilgidir; sayfayı açıkça yeniden bağlayın.";
        }
    }

    public ElectronMacroForm(WindowsMacroService service, IReadOnlyList<string> triggers)
    {
        _service = service; Name = "electronMacroForm"; Text = "Electron • hedef ve makro"; Width = 1060; Height = 740; MinimumSize = new Size(820, 640);
        StartPosition = FormStartPosition.CenterParent; Font = UiTheme.Body; BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        _status.Tag = "hint"; _status.ForeColor = UiTheme.Muted;
        _state.ForeColor = UiTheme.Muted;
        _editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) _editor.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, i == 3 ? 100 : 0));
        var attach = Row(); attach.Controls.AddRange(new Control[] { L("CDP"), _endpoint, L("PID"), _pid, _consent });
        Add(attach, "İzinle bağlan", "electronConnect", async () => {
            if (!_consent.Checked) throw new InvalidOperationException("Önce bu hedef için açık bağlantı iznini işaretleyin.");
            var process = E.BrowserSession.ReadProcessIdentity((int)_pid.Value);
            _session = await _service.AttachElectronAsync(new Uri(_endpoint.Text.Trim()), process, true, _lifetime.Token);
            _pages.Items.Clear();
            foreach (var page in await _session.ListPagesAsync(_lifetime.Token)) _pages.Items.Add(new PageChoice(page.TargetId, page.Url));
            _pages.SelectedIndex = -1; _status.Text = "Bağlantı kimliği doğrulandı. Sayfayı seçip açıkça bağlayın.";
        });
        _editor.Controls.Add(attach, 0, 0);
        var pageRow = Row(); pageRow.Controls.Add(_pages);
        Add(pageRow, "Sayfaya bağla / yeniden bağla", "electronBind", async () => {
            if (_session == null || _pages.SelectedItem is not PageChoice page) throw new InvalidOperationException("Bağlı oturumdan bir sayfayı açıkça seçin.");
            var target = await _service.BindElectronPageAsync(_session, page.Id, _lifetime.Token);
            if (_draft.Target != null) _draft.Rebind(target);
            _target = target; await Inspect();
        });
        Add(pageRow, "Öğeleri yenile", "electronInspect", Inspect); _editor.Controls.Add(pageRow, 0, 1);
        var identity = Row(); identity.Controls.AddRange(new Control[] { L("Makro"), _name, L("Eşleştirme: Bağlar sekmesi"), _trigger, _state }); _editor.Controls.Add(identity, 0, 2);
        var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, MinimumSize = new Size(740, 220) };
        lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        lists.RowStyles.Add(new RowStyle(SizeType.AutoSize)); lists.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lists.Controls.Add(L("Sayfadaki öğeler (CSS • ad)"), 0, 0); lists.Controls.Add(L("Makro adımları"), 1, 0);
        lists.Controls.Add(_elements, 0, 1); lists.Controls.Add(_steps, 1, 1); _editor.Controls.Add(lists, 0, 3);
        var edits = Row();
        Add(edits, "Seçili öğeyi ekle", "electronAdd", () => {
            if (_target == null || _elements.SelectedItem is not ElementChoice e) throw new InvalidOperationException("Bağlı sayfadan tekil öğe seçin.");
            _draft.Record(_target, e.Element); return Task.CompletedTask;
        });
        edits.Controls.AddRange(new Control[] { _actions, _text, L("En çok ms"), _timeout }); _editor.Controls.Add(edits, 0, 4);
        var order = Row();
        Add(order, "↑", "electronUp", () => Edit(() => _draft.MoveSelected(-1)));
        Add(order, "↓", "electronDown", () => Edit(() => _draft.MoveSelected(1)));
        Add(order, "Adımı sil", "electronRemove", () => Edit(_draft.RemoveSelected), "danger");
        Add(order, "Bekleme ekle", "electronDelay", () => Edit(() => _draft.AddDelay()));
        Add(order, "Diyaloğu onayla", "electronAcceptDialog", () => Edit(() => _draft.AddDialog(_target ?? throw new InvalidOperationException("Önce sayfayı bağlayın."), true)));
        Add(order, "Diyaloğu iptal et", "electronDismissDialog", () => Edit(() => _draft.AddDialog(_target ?? throw new InvalidOperationException("Önce sayfayı bağlayın."), false)));
        Add(order, "Yeni", "electronNew", () => Edit(() => { _draft.New(AutomationTechnology.Electron); _target = null; _elements.Items.Clear(); }));
        Add(order, "Önceki taslak", "electronRestore", () => Edit(() => { _draft.RestorePrevious(); _target = _draft.Target; _elements.Items.Clear(); }));
        Add(order, "Kaydet", "electronSave", () => Edit(() => { _service.Save(_draft.Definition()); _draft.MarkSaved(); RefreshSaved(); _status.Text = "Electron profiline kaydedildi."; }), "primary");
        Add(order, "Çalıştır", "electronRun", async () => {
            if (!_draft.Ready) throw new InvalidOperationException("Eksik adımları tamamlayın ve hedefi açıkça bağlayın.");
            var result = await _service.RunAsync(_draft.Definition(), _lifetime.Token); _status.Text = result.Status + " • " + result.Message;
            if (result.Status is AutomationStatus.Failed or AutomationStatus.Uncertain) _draft.MarkStale();
        });
        _editor.Controls.Add(order, 0, 5);
        var records = Row(); records.Controls.Add(_saved);
        Add(records, "Kaydı aç", "electronLoad", () => Edit(() => {
            if (_saved.SelectedItem is AutomationMacroDefinition d) { _draft.Load(d); _target = null; _elements.Items.Clear(); _status.Text = "Kaydedilen hedef geçmiş bilgidir; sayfayı açıkça yeniden bağlayın."; }
        }));
        Add(records, "Kaydı sil", "electronDelete", () => Edit(() => {
            if (_saved.SelectedItem is AutomationMacroDefinition d) { _service.Delete(AutomationTechnology.Electron, d.Id); RefreshSaved(); }
        }), "danger");
        _editor.Controls.Add(records, 0, 6);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10), WrapContents = true };
        var stop = new Button { Name = "electronStop", Text = "Durdur", AutoSize = true }; stop.Click += (_, _) => _service.CancelPending();
        UiTheme.Style(stop, "secondary");
        footer.Controls.Add(stop); footer.Controls.Add(_status); Controls.Add(_editor); Controls.Add(footer);
        _name.TextChanged += (_, _) => { if (!_binding) _draft.SetName(_name.Text); };
        _steps.SelectedIndexChanged += (_, _) => { if (!_binding) _draft.Select(_steps.SelectedIndex); };
        _text.TextChanged += (_, _) => { if (!_binding) _draft.SetText(_text.Text); };
        _timeout.ValueChanged += (_, _) => { if (!_binding) _draft.SetTimeout((int)_timeout.Value); };
        _actions.SelectedIndexChanged += (_, _) => { if (!_binding && _actions.SelectedItem is WindowsStepKind kind) _draft.SetKind(kind); };
        _actions.FormattingEnabled = true; _actions.Format += (_, e) => { if (e.ListItem is WindowsStepKind kind) e.Value = AutomationMapping.ActionLabel(kind); };
        _draft.Changed += RefreshDraft; _draft.New(AutomationTechnology.Electron); RefreshSaved();
        if (_service.LoadError != null) _status.Text = _service.LoadError;
        FormClosed += (_, _) => _lifetime.Cancel();
        UiTheme.Apply(this);
    }
    private static Label L(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(4, 7, 4, 4) };
    private static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
    private static Task Edit(Action edit) { edit(); return Task.CompletedTask; }
    private void Add(FlowLayoutPanel panel, string text, string name, Func<Task> action, string style = "secondary")
    {
        var button = new Button { Text = text, Name = name, AutoSize = true };
        UiTheme.Style(button, style);
        panel.Controls.Add(button);
        button.Click += async (_, _) => {
            if (_busy) return; _busy = true; _editor.Enabled = false;
            MacroTrace.Info("editor", "electron.action", "Electron editöründe işlem istendi.", new { action = name });
            try { await action(); MacroTrace.Info("editor", "electron.action.end", "Electron editör işlemi tamamlandı.", new { action = name }); } catch (OperationCanceledException) { if (!IsDisposed) _status.Text = "İşlem durduruldu; taslak korundu."; }
            catch (Exception ex) { MacroTrace.Error("editor", "electron.action.fail", "Electron editör işlemi kesildi.", new { action = name }, ex); if (!IsDisposed) _status.Text = ex.Message; }
            finally { _busy = false; if (!IsDisposed) _editor.Enabled = true; }
        };
    }
    private async Task Inspect()
    {
        if (_target == null) throw new InvalidOperationException("Önce sayfayı açıkça bağlayın.");
        var inspection = await _service.InspectAsync(_target, _lifetime.Token);
        _elements.Items.Clear(); foreach (var e in inspection.Elements) _elements.Items.Add(new ElementChoice(e));
        _status.Text = inspection.Notice + " • " + inspection.Elements.Count + " öğe";
    }
    private void RefreshSaved()
    {
        _saved.Items.Clear(); foreach (var d in _service.AutomationDefinitions.Where(d => d.Target.Technology == AutomationTechnology.Electron)) _saved.Items.Add(d);
        _saved.SelectedIndex = -1;
    }
    private void RefreshDraft()
    {
        if (IsDisposed) return; _binding = true;
        try {
            _name.Text = _draft.Name;
            _trigger.Items.Clear(); _trigger.Items.Add("Öne getirmek yasak (varsayılan)"); _trigger.SelectedIndex = 0; _steps.Items.Clear();
            for (int i = 0; i < _draft.Steps.Count; i++) _steps.Items.Add($"{i + 1} → {AutomationMapping.ActionLabel(_draft.Steps[i].Kind)} • {_draft.Steps[i].Element?.Electron?.Css}");
            _steps.SelectedIndex = _draft.SelectedIndex;
            _actions.Items.Clear(); if (_draft.Selected is { } s) {
                foreach (var action in s.AvailableActions) _actions.Items.Add(action);
                _actions.SelectedItem = s.Kind; _text.PlaceholderText = s.Kind is WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog ? "Beklenen diyalog metni parçası" : "Adım metni"; _text.Text = s.Text; _timeout.Value = s.TimeoutMs;
            } else { _text.Text = ""; }
            _state.Text = (_draft.Dirty ? "Kaydedilmedi" : "Kaydedildi") + (_draft.Stale ? " • hedefi yeniden bağlayın" : "");
        }
        finally { _binding = false; }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed) { _disposed = true; _lifetime.Cancel(); _draft.Changed -= RefreshDraft; _lifetime.Dispose(); }
        base.Dispose(disposing);
    }
}
