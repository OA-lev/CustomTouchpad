using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed partial class WindowsMacroPage : UserControl
{
    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private readonly WindowsEditorState _presentation = new();
    private readonly WindowsEditorStrip _strip = new(compact: true);
    private readonly TextBox _message = new() { Name = "windowsMessage", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true };
    private readonly Button _historyButton = Button("Son 5 mesaj", "windowsMessageHistory");
    private bool _showHistory;
    private readonly Label _dirty = new() { Name = "windowsDirty", Text = "● Kaydedilmedi", AutoSize = true, ForeColor = UiTheme.Muted, Anchor = AnchorStyles.Left };
    private Panel _stepView = null!, _targetView = null!;
    private Control _selectionTools = null!;
    private bool _targetSettingsOpen;
    private sealed class EditorButton : Button
    {
        internal void InvokeAction() { if (Enabled) OnClick(EventArgs.Empty); }
    }
    private static void InvokeButton(Button button) => ((EditorButton)button).InvokeAction();

    private long _editorRun;
    internal WindowsEditorState Presentation => _presentation;
    private readonly IWindowsMacroService _service;
    private readonly Func<IReadOnlyList<string>> _triggers;
    private readonly WindowsDraft _draft = new();
    private readonly Func<WindowsDraft, WindowsTreeForm> _treeFactory;
    private readonly AltGrWindowPicker _picker = new();
    private readonly TextBox _name = new() { Name = "windowsName", AccessibleName = "Makro adı", Dock = DockStyle.Fill };
    private readonly CheckBox _bringToFront = new() { Name = "windowsBringToFront", Text = "Çalıştırmadan önce hedef pencereyi öne getir", AccessibleName = "Çalıştırmadan önce hedef pencereyi öne getir", AutoSize = true };
    private readonly RadioButton _currentDocument = new() { Name = "windowsScopeCurrent", Text = "Hangi belge açıksa onda çalış", AutoSize = true };
    private readonly RadioButton _onlyListed = new() { Name = "windowsScopeListed", Text = "Yalnız bu pencerede çalış", AutoSize = true };
    private readonly FlowLayoutPanel _extraWindows = new() { Name = "windowsExtraWindows", Dock = DockStyle.Top, Height = 100, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Button _addExtraWindow = Button("Başka bir pencerede de çalışsın…", "windowsAddExtraWindow", "secondary");
    private readonly CheckBox _askMissingWindow = new() { Name = "windowsAskMissingWindow", Text = "Pencere bulunamazsa sor", AutoSize = true };
    private bool _extraWindowPick;
    private readonly CheckBox _launch = new() { Name = "windowsLaunch", Text = "Uygulama açık değilse başlat", AutoSize = true };
    private readonly TextBox _launchArguments = new() { Name = "windowsLaunchArguments", AccessibleName = "Başlatma bağımsız değişkenleri", PlaceholderText = "örn. Edge için --inprivate", MaxLength = 32767, Dock = DockStyle.Fill };
    private readonly NumericUpDown _launchTimeout = new() { Name = "windowsLaunchTimeout", AccessibleName = "En çok bekleme (sn)", Minimum = 2, Maximum = 60, Value = 15, Width = 60 };
    private readonly Label _launchNote = new() { Name = "windowsLaunchNote", Dock = DockStyle.Top, Height = 24, AutoEllipsis = true, ForeColor = UiTheme.Muted };
    private readonly ComboBox _macros = new() { Name = "windowsMacros", AccessibleName = "Kayıtlı Windows makroları", Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly WindowsStepCards _stepsView = new() { Name = "windowsSteps", AccessibleName = "Makro adımları", Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = false };
    private readonly TextBox _text = new() { Name = "windowsText", AccessibleName = "Adımın değeri", Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _action = new() { Name = "windowsAction", AccessibleName = "Adım işlemi", Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _timeout = new() { Name = "windowsTimeout", AccessibleName = "Adım zaman sınırı (milisaniye)", Minimum = 100, Maximum = 30000, Increment = 100, Value = 3000, Width = 100 };
    private readonly Label _selected = Label("Uygulamanın içinden AltGr + tıklama ile öğe seçin.");
    private readonly Label _method = Label("");
    private readonly Label _valueHint = Label("Bu adımın değeri");
    private readonly Label _target = new() { Name = "windowsTarget", Dock = DockStyle.Top, AutoEllipsis = true, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _state = new() { Name = "windowsState", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _status = Label("AltGr ile öğe seç → adımı düzenle → makroyu kaydet.");
    private readonly Button _save = Button("Kaydet", "windowsSave", "primary");
    private readonly WindowsLocateOverlay _locateOverlay = new();
    private readonly Button _locate = Button("Hedefi göster", "windowsLocate", "secondary");
    private readonly ComboBox _nameMatch = new() { Name = "windowsNameMatch", AccessibleName = "Ad eşleşmesi", Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _namePattern = new() { Name = "windowsNamePattern", AccessibleName = "Ad deseni", Dock = DockStyle.Top, MaxLength = 512 };
    private readonly Label _nameNote = Label("");
    private readonly Button _try = Button("Seçili adımı dene", "windowsTry", "secondary");
    private readonly Button _run = Button("Makroyu çalıştır", "windowsRun", "secondary");
    private readonly Button _pick = Button("AltGr ile seç", "windowsPick", "secondary");
    private readonly Button _rebind = Button("Yeniden bağla", "windowsRebind", "secondary");
    private readonly Button _stop = Button("Durdur", "windowsCancel", "secondary");
    private readonly Button _restore = Button("Taslağı geri al", "windowsRestoreDraft", "secondary");
    private readonly Button _newWindowButton = Button("Yeni pencere adımı", "windowsNewWindow", "secondary");
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 20000 };
    private WindowsTreeForm? _tree;
    private WindowsInspection? _inspection, _hoverInspection, _menuHoverInspection;
    private CancellationTokenSource? _operation, _hoverOperation;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int _uiThread = Environment.CurrentManagedThreadId;
    private long _hoverTime;
    private long _previewIssueTime;
    private string _previewIssue = "";
    private int _version;
    private bool _binding, _busy, _disposed, _rebinding, _newWindowPick, _inspectingPick;
    private (IntPtr Window, Point Point, bool NewWindow, WindowsInspection Preview)? _queuedPick;
    internal WindowsDraft DraftModel => _draft;
    internal bool BlockEditorActive { get; set; }
    private int? _blockInsertion;
    internal void BeginBlockSelection(int index) { _blockInsertion = Math.Clamp(index, 0, _draft.Steps.Count); Arm(false); }
    internal void BeginBlockNewWindow() { _blockInsertion = null; Arm(false, newWindow: true); }
    internal void EndBlockSelection() { _blockInsertion = null; CancelWork(); }
    internal bool LastBlockVerified { get; private set; }
    internal string? LastBlockOutput { get; private set; }
    internal Task RunBlockStepAsync() => _draft.Selected?.Kind is WindowsStepKind.Delay or WindowsStepKind.SystemCommand or WindowsStepKind.PointClick or WindowsStepKind.PointDrag or WindowsStepKind.ContextMenu
        ? RunPaletteStepAsync() : TrySelectedAsync();
    private async Task RunPaletteStepAsync()
    {
        LastBlockVerified = false; LastBlockOutput = null;
        if (_draft.Selected is not { } step || _service.IsBusy || !ConfirmPowerTrial(new[] { step })) return;
        var definition = _draft.Definition(); definition.Target = WindowsLocate.HasElement(step) ? WindowsLocate.Target(definition, _draft.SelectedIndex) : WindowsCalibration.Section(definition, _draft.SelectedIndex)?.NewWindow ?? definition.Target; definition.Steps = new() { step with { WindowBinding = null } };
        _picker.Cancel(); SyncPresentation();
        if (step.Kind == WindowsStepKind.ContextMenu) await HandForegroundForTrial(definition.Target);
        try {
            var result = await _service.RunAsync(definition, _lifetime.Token);
            LastBlockVerified = result.Status == WindowsRunStatus.Verified;
            LastBlockOutput = result.Steps.LastOrDefault()?.Value ?? result.Message;
            Status(result.Message);
        }
        catch (Exception ex) { Failure("Adımı deneme", ex); }
    }
    private bool ConfirmPowerTrial(IEnumerable<WindowsMacroStep> steps) {
        if (!steps.Any(s => !s.Skip && s.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(s.Text, out var c, out _) && c.Id is "power.shutdown" or "power.cancelShutdown")) return true;
        return MessageBox.Show(FindForm(), "Güç komutu şimdi denenecek. Devam edilsin mi?", "Güç komutunu dene", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }
    internal event Action? BindGestureRequested;
    private readonly Label _boundGestures = new() { Name = "windowsBoundGestures", AutoSize = true, MaximumSize = new Size(460, 0) };
    internal void SetBoundGestures(string text) {
        _boundGestures.Text = text;
        Controls.Find("windowsBindGesture", true).Single().Text = text == "Jest bağlı değil" ? "Bağla" : "Değiştir";
    }
    internal void UseLibrary()
    {
        var toolbar = Controls.Find("windowsRecordToolbar", true).Single();
        toolbar.Visible = false; toolbar.Margin = Padding.Empty;
        Controls.Find("windowsGestureRow", true).Single().Visible = true;
        MinimumSize = new Size(430, 430);
    }
    internal void ShowLibraryMessage(string text) => Status(text);

    public WindowsMacroPage(IWindowsMacroService service, Func<IReadOnlyList<string>> triggers,
        Func<WindowsDraft, WindowsTreeForm>? treeFactory = null)
    {
        _service = service; _triggers = triggers; _treeFactory = treeFactory ?? (draft => new WindowsTreeForm(draft));
        Name = "windowsMacroPage"; Dock = DockStyle.Fill; AutoScroll = false; MinimumSize = new Size(620, 430);
        BackColor = UiTheme.Back; ForeColor = UiTheme.Text; Font = UiTheme.Body;
        BuildLayout(); _draft.Changed += RefreshDraft;
        _strip.Bind(_presentation); _strip.ActionRequested += PresentationAction;
        _presentation.Changed += RefreshMessage;
        _historyButton.Click += (_, _) => { _showHistory = !_showHistory; _message.Height = _showHistory ? 96 : 28; _message.ScrollBars = _showHistory ? ScrollBars.Vertical : ScrollBars.None; RefreshMessage(); };
        _try.AccessibleName = "Dene"; _run.AccessibleName = "Çalıştır"; _locate.AccessibleName = "Bul ve göster";
        _toolTip.SetToolTip(_locate, "İşlem göndermez; yalnız öğeyi çerçeveler");
        MacroTrace.StepObserved += PresentationProgress; WindowsRescueUi.PresentationChanged += PresentationRecovery;
        _name.TextChanged += (_, _) => { if (!_binding) _draft.SetName(_name.Text); };
        _stepsView.SelectedIndexChanged += (_, _) => { if (!_binding) _draft.Select(_stepsView.SelectedIndex); };
        _text.TextChanged += (_, _) => { if (!_binding) _draft.SetText(_text.Text); };
        _timeout.ValueChanged += (_, _) => { if (!_binding) _draft.SetTimeout((int)_timeout.Value); };
        _action.SelectedIndexChanged += (_, _) => {
            if (!_binding && _action.SelectedItem is Choice choice) {
                try { _draft.SetKind(Enum.Parse<WindowsStepKind>(choice.Key)); } catch (Exception ex) { Failure("Adım işlemini değiştirme", ex); }
            }
        };
        _currentDocument.CheckedChanged += (_, _) => { if (!_binding && _currentDocument.Checked) _draft.SetWindowScope(WindowsWindowScope.CurrentDocument); };
        _onlyListed.CheckedChanged += (_, _) => { if (!_binding && _onlyListed.Checked) _draft.SetWindowScope(WindowsWindowScope.OnlyListed); };
        _askMissingWindow.CheckedChanged += (_, _) => { if (!_binding) _draft.SetSuppressWindowRescue(!_askMissingWindow.Checked); };
        _addExtraWindow.Click += (_, _) => ArmExtraWindow();
        _picker.Selected += async window => { if (_extraWindowPick) await AddExtraWindowAsync(window); };
        _picker.TestWindowValidation = async (window, token) => {
            if (!_extraWindowPick || _draft.Target == null) throw new InvalidOperationException("Ek pencere seçimi beklemiyor.");
            var inspection = await _service.ReadWindowContextAsync(window, _draft.Target, token);
            WindowsScopeRules.Capture(_draft.Target, inspection);
        };
        _bringToFront.CheckedChanged += (_, _) => { if (!_binding) _draft.SetBringToFront(_bringToFront.Checked); };
        _toolTip.SetToolTip(_bringToFront, "Kapalıyken pencere öne getirilmez (arka planda çalışır). Açıkken öne gelmesi doğrulanmazsa hiçbir adım çalışmaz.");
        void LaunchChanged() { if (!_binding) _draft.SetLaunch(_launch.Checked, _launchArguments.Text, (int)_launchTimeout.Value * 1000); }
        _launch.CheckedChanged += (_, _) => LaunchChanged();
        _launchArguments.TextChanged += (_, _) => LaunchChanged();
        _launchTimeout.ValueChanged += (_, _) => LaunchChanged();
        _toolTip.SetToolTip(_launch, "Bütün makroda en çok bir kez başlatır. Uygulama kendisini öne alabilir; başlatma odağı geri alınmaz.");
        _pick.Click += (_, _) => Arm(false); _rebind.Click += (_, _) => Arm(true);
        _newWindowButton.Click += (_, _) => Arm(false, newWindow: true);
        _nameMatch.Items.AddRange(new object[] { "Tam", "İçerir", "İle başlar" });
        void NameRuleChanged() {
            if (_binding || _nameMatch.SelectedIndex < 0) return;
            int selection = _namePattern.SelectionStart;
            _draft.SetNameRule((WindowsNameMatch)_nameMatch.SelectedIndex, _nameMatch.SelectedIndex == 0 ? null : _namePattern.Text);
            _namePattern.SelectionStart = Math.Min(selection, _namePattern.TextLength);
        }
        _nameMatch.SelectedIndexChanged += (_, _) => NameRuleChanged();
        _namePattern.TextChanged += (_, _) => NameRuleChanged();
        _locate.Click += async (_, _) => await LocateSelectedAsync();
        VisibleChanged += (_, _) => { if (!Visible) CancelWork(); };
        _try.Click += async (_, _) => await TrySelectedAsync();
        _save.Click += (_, _) => SaveDraft(); _run.Click += async (_, _) => await RunDraftAsync();
        _stop.Click += (_, _) => { CancelWork(); RefreshDraft(); Status("Durduruldu; taslak korundu."); };
        _restore.Click += (_, _) => { CancelWork(); _draft.RestorePrevious(); Status("Önceki taslak geri alındı. Kaydetmediğiniz değişiklikler bu pencere açıkken korunur."); };
        _picker.VisualSelected += PickedVisual;
        _picker.PointSelected += Picked; _picker.PointPreviewRequested += Preview; _picker.Notice += PickerNotice;
        _picker.PreviewEnded += ResetMenuPreview;
        _picker.ElementPreview = (window, point) => {
            var inspection = _hoverInspection?.Target.Handle == window.ToInt64() ? _hoverInspection : _inspection?.Target.Handle == window.ToInt64() ? _inspection : null;
            var element = inspection?.PointElement?.Bounds.Contains(point) == true ? inspection.PointElement
                : inspection?.Elements.Where(item => item.Bounds.Contains(point)).OrderByDescending(item => item.Depth).FirstOrDefault();
            return element == null ? null : (element.Bounds, _rebinding ? "AltGr • hedefi yeniden bağla" : "AltGr • makroya ekle: " + element.Name);
        };
        _service.Notice += ServiceNotice; _service.CatalogChanged += CatalogChanged; Program.StateChanged += RuntimeStateChanged; RefreshTriggers(); RefreshDefinitions(); RefreshDraft();
        if (_service.LoadError != null) Status(_service.LoadError);
        UiTheme.Apply(this);
        void CompactButtons(Control parent) {
            foreach (Control child in parent.Controls) { if (child is Button button) button.Padding = new Padding(6, 1, 6, 1); CompactButtons(child); }
        }
        CompactButtons(this); SyncPresentation();
    }

    private void BuildLayout()
    {
        TableLayoutPanel Stack(string name, params Control[] children) {
            var panel = new TableLayoutPanel { Name = name, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = Padding.Empty };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var child in children) { panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.Controls.Add(child, 0, panel.RowStyles.Count - 1); }
            return panel;
        }
        FlowLayoutPanel Row(params Control[] children) {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
            row.Controls.AddRange(children); return row;
        }
        Button Edit(string text, string name, Action action, string style = "secondary") {
            var button = Button(text, name, style);
            button.Click += (_, _) => { try { action(); } catch (Exception ex) { Failure("Adımları düzenleme", ex); } };
            return button;
        }
        void Menu(Button launcher, params Button[] buttons) {
            var menu = new ContextMenuStrip(); launcher.ContextMenuStrip = menu;
            foreach (var button in buttons) {
                var item = new ToolStripMenuItem(button.Text);
                item.Click += (_, _) => InvokeButton(button); menu.Items.Add(item);
                menu.Opening += (_, _) => item.Enabled = button.Enabled;
            }
            launcher.Click += (_, _) => menu.Show(launcher, new Point(0, launcher.Height));
        }
        var root = new TableLayoutPanel { Name = "windowsEditorLayout", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 8; i++) root.RowStyles.Add(new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
        root.Controls.Add(_strip, 0, 0);
        var load = Edit("Aç", "windowsLoad", () => { if (_macros.SelectedItem is WindowsMacroDefinition item) OpenDefinition(item.Id); });
        var fresh = Edit("Yeni", "windowsNew", NewDefinition);
        var delete = Edit("Kaydı sil", "windowsDelete", () => { if (_macros.SelectedItem is WindowsMacroDefinition item) DeleteDefinition(item.Id); }, "danger");
        var toolbar = Row(_macros, load, fresh); toolbar.Name = "windowsRecordToolbar"; root.Controls.Add(toolbar, 0, 1);
        var hidden = new FlowLayoutPanel { Name = "windowsActionBar", Visible = false, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        var electron = Edit("Electron…", "windowsElectron", () => { if (_service is WindowsMacroService shared) { using var form = new ElectronMacroForm(shared, _triggers()); form.ShowDialog(FindForm()); } });
        var system = Edit("Sistem…", "windowsSystem", () => { if (_service is WindowsMacroService shared) { using var form = new SystemMacroForm(shared); form.ShowDialog(FindForm()); } });
        electron.Enabled = system.Enabled = _service is WindowsMacroService;
        var delay = Edit("Bekleme ekle", "windowsAddDelay", () => _draft.AddDelay());
        hidden.Controls.AddRange(new Control[] { delete, _restore, electron, system, _pick, delay, _newWindowButton }); root.Controls.Add(hidden, 0, 7);
        var more = Button("Diğer ▾", "windowsMore");
        var settings = Button("Hedef ve kapsam ayarları ▸", "windowsTargetSettings");
        settings.Click += (_, _) => ShowTargetSettings(!_targetSettingsOpen);
        var bind = Button("Jest bağla", "windowsBindGesture"); bind.Click += (_, _) => BindGestureRequested?.Invoke();
        var summary = new TableLayoutPanel { Name = "windowsTargetSummary", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 5, RowCount = 2, Margin = Padding.Empty };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 5; i++) summary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        summary.RowStyles.Add(new RowStyle(SizeType.AutoSize)); summary.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _name.Anchor = AnchorStyles.Left | AnchorStyles.Right; _name.Margin = new Padding(0, 3, 6, 3);
        summary.Controls.Add(_name, 0, 0); summary.Controls.Add(_dirty, 1, 0); summary.Controls.Add(_run, 2, 0); summary.Controls.Add(_save, 3, 0); summary.Controls.Add(more, 4, 0);
        var targetRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = Padding.Empty };
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55)); targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45)); targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _target.Dock = DockStyle.Fill; _target.Margin = Padding.Empty;
        var bound = new Panel { Name = "windowsGestureRow", Dock = DockStyle.Fill, Size = new Size(1, 1), Margin = Padding.Empty };
        _boundGestures.AutoSize = false; _boundGestures.MaximumSize = Size.Empty; _boundGestures.AutoEllipsis = true; _boundGestures.Dock = DockStyle.Fill; _boundGestures.TextAlign = ContentAlignment.MiddleLeft; bound.Controls.Add(_boundGestures);
        targetRow.Controls.Add(_target, 0, 0); targetRow.Controls.Add(settings, 1, 0); targetRow.Controls.Add(bound, 2, 0); targetRow.Controls.Add(bind, 3, 0);
        summary.Controls.Add(targetRow, 0, 1); summary.SetColumnSpan(targetRow, 5); root.Controls.Add(summary, 0, 2);
        var show = Button("Adım penceresi", "windowsShowTree"); show.Click += (_, _) => ShowTree();
        _selectionTools = Row(show, _stop); _selectionTools.Visible = false; root.Controls.Add(_selectionTools, 0, 3);
        var viewport = new Panel { Name = "windowsViewport", Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        _stepView = new Panel { Name = "windowsStepView", Dock = DockStyle.Fill };
        var split = new SplitContainer { Name = "windowsEditorSplit", Dock = DockStyle.Fill, Size = new Size(850, 300), SplitterWidth = 7, SplitterDistance = 360, Panel1MinSize = 170, Panel2MinSize = 200 };
        _stepView.Controls.Add(split);
        var up = Edit("↑", "windowsStepUp", () => _draft.MoveSelected(-1));
        var down = Edit("↓", "windowsStepDown", () => _draft.MoveSelected(1));
        var remove = Edit("Sil", "windowsRemoveStep", _draft.RemoveSelected, "danger");
        var add = Button("+ Adım ekle ▾", "windowsAddStep");
        var stepList = Stack("windowsStepList", Row(up, down, remove), _stepsView, add); stepList.Dock = DockStyle.Fill;
        stepList.RowStyles[1] = new RowStyle(SizeType.Percent, 100); _stepsView.Dock = DockStyle.Fill; split.Panel1.Controls.Add(stepList);
        var stepMenu = new ContextMenuStrip(); _stepsView.ContextMenuStrip = stepMenu;
        foreach (var button in new[] { up, down, remove }) { var action = button; stepMenu.Items.Add(button.Text, null, (_, _) => InvokeButton(action)); }
        _stepsView.MouseDown += (_, e) => { if (e.Button == MouseButtons.Right) { int index = _stepsView.IndexFromPoint(e.Location); if (index >= 0) _stepsView.SelectedIndex = index; } };
        var detailScroll = new Panel { Name = "windowsDetailScroll", Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty }; var rightLayout = new TableLayoutPanel { Name = "windowsStepPanel", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        rightLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rightLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 180)); rightLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rightLayout.Controls.Add(detailScroll, 0, 0); split.Panel2.Controls.Add(rightLayout);
        var advancedToggle = Button("Gelişmiş adım ayarları ▸", "windowsAdvancedStep");
        var technicalToggle = Button("Teknik ayrıntılar ▸", "windowsTechnicalDetails");
        var technical = Stack("windowsTechnicalBody", _method); technical.Visible = false;
        technicalToggle.Click += (_, _) => { technical.Visible = !technical.Visible; technicalToggle.Text = "Teknik ayrıntılar " + (technical.Visible ? "▾" : "▸"); };
        var nameRule = Stack("windowsNameRule", Label("Öğeyi adına göre bul", "Ad eşleşmesi"), _nameMatch, Label("Aranacak ad", "Ad deseni"), _namePattern, _nameNote); _nameNote.Name = "windowsNameNote";
        var advanced = Stack("windowsAdvancedBody", Label("En fazla bekleme (milisaniye)", "Zaman aşımı (ms):"), _timeout, nameRule, technicalToggle, technical); advanced.Visible = false;
        advancedToggle.Click += (_, _) => { advanced.Visible = !advanced.Visible; advancedToggle.Text = "Gelişmiş adım ayarları " + (advanced.Visible ? "▾" : "▸"); };
        _text.Height = 80; _text.MinimumSize = new Size(0, 60); _action.Dock = DockStyle.Top;
        var details = Stack("windowsStepDetails", Label("Ne yapacak?"), _action, Label("Hangi öğede?"), _selected, _valueHint, _text);
        details.Padding = new Padding(8); detailScroll.Controls.Add(details);
        var stepActions = Row(_try, _locate); stepActions.Padding = new Padding(8, 0, 8, 0); rightLayout.Controls.Add(stepActions, 0, 1);
        var advancedScroll = new Panel { Name = "windowsAdvancedScroll", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8, 0, 8, 0) };
        advancedScroll.Controls.Add(Stack("windowsAdvancedSection", advancedToggle, advanced)); rightLayout.Controls.Add(advancedScroll, 0, 2);
        bool arranging = false;
        void ArrangeStepDetails() {
            if (arranging) return; arranging = true;
            try {
                int available = Math.Max(0, rightLayout.ClientSize.Height - stepActions.PreferredSize.Height - advancedToggle.PreferredSize.Height - 12);
                int wanted = details.GetPreferredSize(new Size(Math.Max(100, detailScroll.ClientSize.Width), 0)).Height;
                rightLayout.RowStyles[0].Height = Math.Min(wanted, available);
            } finally { arranging = false; }
        }
        rightLayout.SizeChanged += (_, _) => ArrangeStepDetails(); details.SizeChanged += (_, _) => ArrangeStepDetails(); stepActions.SizeChanged += (_, _) => ArrangeStepDetails();
        details.SizeChanged += (_, _) => { foreach (var label in new[] { _selected, _method, _valueHint, _nameNote }) label.MaximumSize = new Size(Math.Max(100, details.ClientSize.Width - 24), 0); };
        _targetView = new Panel { Name = "windowsTargetView", Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
        var back = Button("← Adımlara dön", "windowsBackToSteps"); back.Click += (_, _) => ShowTargetSettings(false);
        var scopeNote = Label("Pencere: açık belge menü ve araç çubuğu komutları; yalnız bu pencere belgeye metin yazan makrolar içindir.");
        var scopeSettings = Stack("windowsScopeSettings", _currentDocument, _onlyListed, scopeNote, _extraWindows, _addExtraWindow, _askMissingWindow);
        _extraWindows.SizeChanged += (_, _) => { foreach (Control row in _extraWindows.Controls) row.Width = Math.Max(100, _extraWindows.ClientSize.Width - 26); };
        var launchSettings = Stack("windowsLaunchSettings", _launch, Label("Başlatma bağımsız değişkenleri"), _launchArguments, Label("En çok bekleme (sn)"), _launchTimeout, _launchNote);
        var settingsBody = new FlowLayoutPanel { Name = "windowsTargetSettingsBody", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        settingsBody.Controls.AddRange(new Control[] { back, _rebind, scopeSettings, _bringToFront, launchSettings }); _targetView.Controls.Add(settingsBody);
        _targetView.SizeChanged += (_, _) => {
            int width = Math.Max(180, _targetView.ClientSize.Width - 28);
            foreach (Control child in settingsBody.Controls) { child.Width = width - child.Margin.Horizontal; child.MaximumSize = new Size(width - child.Margin.Horizontal, 0); }
            foreach (var child in new Control[] { _currentDocument, _onlyListed, _askMissingWindow, _addExtraWindow, _launch, _bringToFront, scopeNote }) child.MaximumSize = new Size(Math.Max(100, width - 20), 0);
        };
        viewport.Controls.Add(_stepView); viewport.Controls.Add(_targetView); root.Controls.Add(viewport, 0, 4);
        _message.Height = 28; _message.ScrollBars = ScrollBars.None; _message.Dock = DockStyle.Top;
        _message.Click += (_, _) => { _message.Height = _message.Height > 40 ? 28 : 96; _message.ScrollBars = _message.Height > 40 ? ScrollBars.Vertical : ScrollBars.None; };
        root.Controls.Add(_message, 0, 5);
        var diagnostics = new WindowsMacroDiagnosticsView(_draft.Diagnostics, compact: true) { Height = 120, Dock = DockStyle.Top };
        var problemBody = Stack("windowsProblemBody", _historyButton, diagnostics); problemBody.Visible = false;
        var problemToggle = Button("Sorun ayrıntıları ▸", "windowsProblemDetails");
        problemToggle.Click += (_, _) => { problemBody.Visible = !problemBody.Visible; problemToggle.Text = "Sorun ayrıntıları " + (problemBody.Visible ? "▾" : "▸"); if (!problemBody.Visible) { _showHistory = false; _message.Height = 28; _message.ScrollBars = ScrollBars.None; RefreshMessage(); } };
        root.Controls.Add(Stack("windowsProblems", problemToggle, problemBody), 0, 6);
        _state.Visible = _status.Visible = false; _status.Name = "windowsStatus"; Controls.Add(_status); Controls.Add(root);
        _stepsView.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete && !_busy) { _draft.RemoveSelected(); e.Handled = e.SuppressKeyPress = true; } };
        void Accessibility(Control parent) { foreach (Control child in parent.Controls) { if (string.IsNullOrWhiteSpace(child.AccessibleName)) child.AccessibleName = string.IsNullOrWhiteSpace(child.Text) ? (string.IsNullOrWhiteSpace(child.Name) ? "Adım ayrıntıları" : child.Name) : child.Text; Accessibility(child); } }
        Accessibility(this);
        settings.Text = "Hedef ayarları"; _rebind.Text = "Makronun hedefini yeniden seç"; _try.Text = "Bu adımı dene"; _locate.Text = "Öğeyi göster";
        remove.Text = "Adımı sil"; _pick.Text = "Uygulamada öğe seç (AltGr)"; _newWindowButton.Text = "Yeni pencereyi bekle"; _restore.Text = "Önceki taslağı geri getir"; show.Text = "Küçük pencereyi göster";
        Menu(more, delete, _restore); Menu(add, _pick, delay, _newWindowButton);
    }
    internal void ShowTargetSettings(bool open)
    {
        _targetSettingsOpen = open; _stepView.Visible = !open; _targetView.Visible = open;
        if (open) _targetView.BringToFront(); else _stepView.BringToFront();
        Controls.Find("windowsTargetSettingsBody", true).Single().AccessibleDescription = open ? "Açık" : "Kapalı";
    }

    public void RefreshTriggers()
    {
        bool before = _binding; _binding = true;
        try {
            _bringToFront.Checked = _draft.BringToFrontBeforeRun;
            _bringToFront.Enabled = !_busy;
            _currentDocument.Checked = _draft.WindowScope == WindowsWindowScope.CurrentDocument;
            _onlyListed.Checked = _draft.WindowScope == WindowsWindowScope.OnlyListed;
            _askMissingWindow.Checked = !_draft.SuppressWindowRescue;
            _askMissingWindow.Visible = _onlyListed.Checked; _askMissingWindow.Enabled = !_busy;
            _currentDocument.Enabled = _onlyListed.Enabled = !_busy;
            _extraWindows.Visible = _addExtraWindow.Visible = _onlyListed.Checked;
            _addExtraWindow.Enabled = !_busy && _draft.Target != null && _draft.ExtraWindows.Count < 16;
            RefreshExtraWindows();
            _launch.Checked = _draft.LaunchIfNotRunning;
            _launchArguments.Text = _draft.LaunchArguments;
            _launchTimeout.Value = _draft.LaunchTimeoutMs / 1000m;
            bool unsupportedLaunch = _draft.Target != null && WindowsLaunchOptions.UnsupportedTarget(_draft.Target);
            bool packageLaunch = _draft.Target != null && WindowsPackageIdentity.Packaged(_draft.Target);
            _launch.Enabled = !_busy && _draft.Target != null && !unsupportedLaunch;
            _launchTimeout.Enabled = !_busy && _draft.LaunchIfNotRunning && !unsupportedLaunch;
            _launchArguments.Enabled = _launchTimeout.Enabled && !packageLaunch;
            _launchNote.Visible = _draft.LaunchIfNotRunning || unsupportedLaunch;
            _launchNote.Text = _draft.Target == null ? "Önce hedef uygulamayı seçin."
                : unsupportedLaunch ? WindowsPackageIdentity.LegacyMessage
                : packageLaunch ? "Paket uygulaması AUMID ile başlatılır; başlatma bağımsız değişkenleri kullanılmaz."
                : $"Uygulama kapalıysa {System.IO.Path.GetFileName(_draft.Target.ExecutablePath)} başlatılır";
        } finally { _binding = before; }
    }

    public void RefreshDefinitions()
    {
        bool before = _binding; _binding = true;
        try {
            string? selected = (_macros.SelectedItem as WindowsMacroDefinition)?.Id;
            _macros.Items.Clear(); foreach (var item in _service.Definitions) _macros.Items.Add(item);
            _macros.SelectedIndex = _macros.Items.Cast<WindowsMacroDefinition>().ToList().FindIndex(item => item.Id == _draft.Id);
            if (_macros.SelectedIndex < 0 && selected != null) _macros.SelectedIndex = _macros.Items.Cast<WindowsMacroDefinition>().ToList().FindIndex(item => item.Id == selected);
        } finally { _binding = before; }
    }

    private void RefreshDraft()
    {
        if (_disposed) return; bool before = _binding; _binding = true;
        try {
            if (_name.Text != _draft.Name) _name.Text = _draft.Name;
            _stepsView.BeginUpdate(); _stepsView.Items.Clear();
            for (int i = 0; i < _draft.Steps.Count; i++) _stepsView.Items.Add(WindowsStepCard.Text(_draft.Steps[i], i));
            _stepsView.SelectedIndex = _draft.SelectedIndex; _stepsView.EndUpdate(); RefreshTriggers();
            var item = _draft.Selected;
            bool usesName = item != null && WindowsLocate.HasElement(item) && WindowsNameRule.UsesName(item.Element);
            _nameMatch.Enabled = !_busy && usesName;
            _nameMatch.SelectedIndex = item != null && Enum.IsDefined(item.Element.NameMatch) ? (int)item.Element.NameMatch : -1;
            _namePattern.Enabled = !_busy && usesName && item!.Element.NameMatch != WindowsNameMatch.Exact;
            _namePattern.Text = item == null ? "" : WindowsNameRule.Pattern(item.Element);
            _nameNote.Text = !usesName ? "Bu öğe kimliğiyle bulunuyor; ad kullanılmıyor."
                : WindowsNameRule.Error(item!.Element) ?? "Yalnız öğenin kendi adı karşılaştırılır.";
            _locate.Enabled = !_busy && WindowsLocate.HasElement(item);
            _selected.Text = item == null ? "AltGr + tık ile öğe seçin." : (string.IsNullOrWhiteSpace(item.Element.Name) ? item.Element.ControlType : item.Element.Name);
            _toolTip.SetToolTip(_selected, item?.Element.Name ?? "");
            _method.Text = item == null ? "Yazı alanı, düğme, menü veya pencere seçebilirsiniz." : item.SupportReason + WindowsMethods.Label(item);
            _toolTip.SetToolTip(_try, "Yalnız seçili adımı kullanıcı onayıyla dener; AltGr seçimini kapatır.");

            if (item?.Kind == WindowsStepKind.Unsupported && string.IsNullOrWhiteSpace(_method.Text)) _method.Text = "Bu öğe erişilebilir bir işlem sunmuyor. İçindeki gerçek kontrolü seçin.";
            _method.ForeColor = item?.Kind == WindowsStepKind.Unsupported ? Color.FromArgb(255, 199, 109) : UiTheme.Muted;
            _toolTip.SetToolTip(_method, item?.SupportReason ?? "");
            _action.Items.Clear();
            if (item != null) {
                foreach (var kind in item.AvailableActions.Distinct()) _action.Items.Add(new Choice(kind.ToString(), WindowsDraft.ActionLabel(kind, item.Element.ControlType)));
                if (!_action.Items.Cast<Choice>().Any(choice => choice.Key == item.Kind.ToString())) _action.Items.Add(new Choice(item.Kind.ToString(), WindowsDraft.ActionLabel(item.Kind)));
                _action.SelectedIndex = _action.Items.Cast<Choice>().ToList().FindIndex(choice => choice.Key == item.Kind.ToString());
            }
            bool hasValue = item?.WindowSection != true && item?.Kind is WindowsStepKind.SetText or WindowsStepKind.AppendText or WindowsStepKind.WaitForText or WindowsStepKind.SetRangeValue or WindowsStepKind.Delay or WindowsStepKind.WaitForNewWindow;
            _text.Visible = _valueHint.Visible = hasValue;
            _text.Enabled = !_busy && hasValue; _timeout.Enabled = !_busy && item != null && item.Kind != WindowsStepKind.Delay;
            _valueHint.Text = item?.WindowSection == true ? "Uygulama bölümü: hedef her çalıştırmada doğrulanır." : item?.Kind switch {
                WindowsStepKind.SetRangeValue => "Yeni sayı (ondalık ayırıcı: nokta)", WindowsStepKind.Delay => "Beklenecek süre (ms, 0–30000)",
                WindowsStepKind.WaitForNewWindow => "Beklenecek yeni pencerenin tam başlığı (aynı uygulama; tek eşleşme gerekir)",
                WindowsStepKind.ClearText => "Bu adım seçilen metin alanını boşaltır.", WindowsStepKind.SetText => "Alanın yerine yazılacak metin", WindowsStepKind.AppendText => "Sona eklenecek metin",
                WindowsStepKind.WaitForText => "Görünmesi beklenen metin", _ => "Bu işlem için metin gerekmez.",
            };
            string text = item?.Text ?? ""; if (_text.Text != text) _text.Text = text;
            _timeout.Value = Math.Clamp(item?.TimeoutMs ?? 3000, 100, 30000);
            _state.Text = _draft.StateText;
            _dirty.Visible = _draft.Dirty;
            _target.Text = MacroLibraryPage.ApplicationName(_draft.Target?.ExecutablePath)
                + " · " + (_draft.WindowScope == WindowsWindowScope.OnlyListed ? "Yalnız bu pencere" : "Hangi belge açıksa");
            _toolTip.SetToolTip(_target, _target.Text + "\n" + _draft.Target?.Title + "\n" + _draft.Target?.ExecutablePath
                + (_draft.RecordingTarget is { } recording ? "\nAdım eklenen pencere: " + recording.Title : ""));
            _save.Enabled = !_busy && _draft.Steps.Count > 0 && _service.LoadError == null;
            _try.Enabled = !_busy && _draft.Selected != null && !_draft.Stale && _service.LoadError == null;
            _run.Enabled = !_busy && _draft.Ready && _service.LoadError == null;
            _pick.Enabled = !_busy; _rebind.Enabled = !_busy && _draft.Target != null && _draft.Steps.Count > 0;
            _restore.Enabled = !_busy && _draft.CanRestorePrevious;
            _newWindowButton.Enabled = !_busy && _draft.Target != null && _draft.Steps.Count > 0;
            _stepsView.Enabled = _action.Enabled = !_busy; _name.Enabled = _bringToFront.Enabled = !_busy;
            if (_tree != null && !_tree.IsDisposed) _tree.Enabled = !_busy;
            SyncPresentation();
        } finally { _binding = before; }
    }

    private void RefreshExtraWindows()
    {
        _extraWindows.SuspendLayout();
        try {
            foreach (Control row in _extraWindows.Controls.Cast<Control>().ToArray()) row.Dispose();
            for (int i = 0; i < _draft.ExtraWindows.Count; i++) {
                int index = i; var extra = _draft.ExtraWindows[i];
                var row = new TableLayoutPanel { Name = "windowsExtraRow" + i, AccessibleName = "Ek pencere " + (i + 1), Height = 36, Width = Math.Max(200, _extraWindows.ClientSize.Width - 26), ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 2) };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var text = new Label { Name = "windowsExtraTitle" + i, AccessibleName = extra.Title, Text = extra.Title + " • " + string.Join(", ", extra.SelectedTabs.Select(t => t.Name)), Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
                var remove = Button("Kaldır", "windowsRemoveExtra" + i, "secondary"); remove.Enabled = !_busy;
                remove.Padding = new Padding(6, 1, 6, 1); remove.Click += (_, _) => _draft.RemoveExtraWindow(index);
                row.Controls.Add(text, 0, 0); row.Controls.Add(remove, 1, 0); _extraWindows.Controls.Add(row); UiTheme.Apply(row);
                row.Height = Math.Max(36, remove.PreferredSize.Height + remove.Margin.Vertical);
            }
        } finally { _extraWindows.ResumeLayout(); }
    }

    private void ArmExtraWindow()
    {
        if (_busy || _draft.Target == null || _draft.WindowScope != WindowsWindowScope.OnlyListed) return;
        CancelWork(); _extraWindowPick = true; _picker.Arm(windowOnly: true);
        Status("Aynı uygulamanın penceresini AltGr + tık ile seçin. Esc veya Durdur iptal eder; Kaydet kalıcı yapar.");
    }

    internal async Task AddExtraWindowAsync(IntPtr window)
    {
        if (_disposed || _busy || _draft.Target == null || _draft.WindowScope != WindowsWindowScope.OnlyListed) return;
        using var hookSelection = TestHookActivity.EnterSelection();
        _picker.Cancel(); _extraWindowPick = false; _hoverOperation?.Cancel();
        int version = ++_version; var expected = _draft.Target;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = cancellation; _busy = true; RefreshDraft();
        try {
            var inspection = await _service.ReadWindowContextAsync(window, expected, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var extra = WindowsScopeRules.Capture(expected, inspection);
            await UiAsync(() => {
                if (version != _version || _disposed || cancellation.IsCancellationRequested) return;
                _draft.MigratePackage(inspection.Target);
                _draft.AddExtraWindow(extra);
                Status("Pencere taslağa eklendi. Kalıcı olması için Kaydet'e basın.");
            });
        }
        catch (OperationCanceledException) { await UiAsync(() => { if (version == _version) Status("Pencere ekleme iptal edildi; taslak korundu."); }); }
        catch (Exception ex) { await UiAsync(() => { if (version == _version) Failure("Pencere ekleme", ex); }); }
        finally { await UiAsync(() => { if (ReferenceEquals(_operation, cancellation)) _operation = null; if (version == _version) { _busy = false; RefreshDraft(); } }); }
    }

    private void Arm(bool rebind, bool newWindow = false)
    {
        if (_busy) { Diagnostic("Seçim reddedildi", "Önceki işlem sürüyor; Durdur ile iptal edebilirsiniz.", issue: true); return; }
        _service.CancelPending(); _hoverOperation?.Cancel(); _hoverInspection = null; _extraWindowPick = false; _rebinding = rebind; _newWindowPick = newWindow; _picker.Arm(continuous: !rebind); SyncPresentation(); _presentation.Finish();
        Status(newWindow ? "Aynı uygulamanın yeni açılan penceresindeki ilk öğeyi AltGr + tıkla seçin. Önüne Yeni pencereyi bekle adımı eklenecek; önceki hedefler korunacak."
            : rebind ? "AltGr basılıyken başlangıç hedefini onaracak aynı tür pencereyi seçin. Yeni pencere geçişleri korunacak."
            : "AltGr basılıyken uygulamanın içindeki öğeye tıklayın. Her seçim adım ekler. Esc veya Durdur seçimi bitirir.");
    }
    private async void Picked(IntPtr window, Point point) { try { await PickAtAsync(window, point); } catch (Exception ex) { Failure("Seçim olayı", ex); } }
    internal async Task PickAtAsync(IntPtr window, Point point, bool newWindow = false, WindowsInspection? expectedPreview = null)
    {
        if (_disposed) return;
        expectedPreview ??= MenuPreviewAt(window, point) ?? _hoverInspection;
        if (_busy) {
            if (_inspectingPick && !_rebinding && _queuedPick == null && expectedPreview?.Target.Handle == window.ToInt64()
                && expectedPreview.PointElement is { } previewElement && previewElement.Bounds.Contains(point) && previewElement.Selector.RuntimeId.Length > 0) {
                _queuedPick = (window, point, newWindow, expectedPreview);
                Status("Önceki öğe inceleniyor, bekleyin. Bu tık sıraya alındı; öğe yeniden doğrulanacak.");
            }
            else Status("Önceki öğe inceleniyor, bekleyin. Yeni tık eklenmedi; inceleme bitince yeniden seçin.");
            return;
        }
        _hoverOperation?.Cancel(); _busy = true; _inspectingPick = true; int version = ++_version;
        var cancellation = new CancellationTokenSource(); _operation = cancellation; await UiAsync(() => { RefreshDraft(); _presentation.Begin(WindowsEditorPhase.Inspecting); });
        string stage = "Noktadaki öğeyi inceleme";
        Diagnostic(stage, $"Seçim alındı; pencere=0x{window.ToInt64():X}." );
        try {
            var expected = expectedPreview?.Target.Handle == window.ToInt64() && expectedPreview.PointElement?.Bounds.Contains(point) == true ? expectedPreview.PointElement.Selector : null;
            var inspection = await _service.InspectPointAsync(window, point, cancellation.Token);
            WindowsRecording.CheckMenuPreview(expectedPreview, inspection, point);
            MacroTracePick.Record(inspection, point);
            await UiAsync(() => { if (version == _version && inspection.Notice.Length > 0) Status(inspection.Notice); });
            stage = "Seçilen öğeyi doğrulama";
            var element = inspection.PointElement ?? inspection.Elements.Where(item => item.Bounds.Contains(point)).OrderByDescending(item => item.Depth).FirstOrDefault()
                ?? throw new InvalidOperationException("Bu noktada seçilebilir öğe bulunamadı.");
            if (!_rebinding && expected != null && expected.RuntimeId.Length > 0
                && (expected.RuntimeId != element.Selector.RuntimeId || !WindowsDraft.SameTarget(expectedPreview!.Target, inspection.Target)))
                throw new InvalidOperationException("Öğe seçim sırasında değişti; önceki adımlar korundu.");
            await UiAsync(() => {
                if (version != _version) return;
                if (_rebinding) {
                    stage = "Hedefi yeniden bağlama";
                    try {
                        bool multipleContexts = _draft.HasMultipleContexts;
                        var context = inspection.Elements.FirstOrDefault(item => item.Depth == 0 && item.Selector.ScopeIsMain && item.ControlType == "Window")?.Selector
                            ?? inspection.Elements.FirstOrDefault()?.Selector ?? element.Selector;
                        _draft.Rebind(inspection.Target, context);
                        Status(multipleContexts
                            ? "Hedef yeniden bağlandı. Birden fazla belge/sekme içeren adımların ayrı bağlamları korundu; değişen öğeleri yeniden seçmeniz gerekebilir."
                            : "Hedef ve ortak belge/sekme yeniden bağlandı. Adımlar korundu; çalıştırma her öğeyi yeni pencerede yeniden doğrular.");
                    }
                    catch (Exception ex) {
                        Failure(stage, ex);
                        return;
                    }
                    finally {
                        _rebinding = false;
                        _picker.Cancel();
                    }
                }
                else {
                    stage = "Makroya adım ekleme";
                    int recordedStart = _draft.Steps.Count;
                    bool existingWindow = false;
                    if (_newWindowPick || newWindow) {
                        existingWindow = !_draft.RecordNewWindow(inspection.Target, element); _newWindowPick = false;
                        Diagnostic("Yeni pencere geçişi", existingWindow ? "Bu pencere zaten makroda; normal adım olarak eklendi" : "Önceki adımlar korundu; yeni pencereyi bekleme ve seçilen öğe eklendi.");
                    }
                    else {
                        bool changedWindow = _draft.RecordingTarget is { } previous && !WindowsDraft.SameTarget(previous, inspection.Target);
                        _draft.Record(inspection.Target, element);
                        if (changedWindow) Diagnostic("Uygulama değişti", "Yeni uygulama bölümü eklendi; önceki adımlar kendi hedeflerinde korundu.");
                    }
                    if (BlockEditorActive && _blockInsertion is { } insertion) {
                        _blockInsertion = _draft.PlaceNewRecording(recordedStart, insertion);
                    }
                    Status(existingWindow ? "Bu pencere zaten makroda; normal adım olarak eklendi" : _draft.Selected?.Kind == WindowsStepKind.FocusElement && element.ControlType == "Document" && !element.Actions.Contains(WindowsStepKind.SetText)
                        ? "Bu alan metin yazmayı desteklemiyor; odaklama adımı eklendi. " + inspection.Notice
                        : _draft.Selected?.Kind == WindowsStepKind.WaitForElement
                        ? "‘Öğeyi bekle’ adımı eklendi. " + (_draft.Selected.AvailableActions.All(k => k is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone) ? "Öğe eylem sunmuyor. " : "") + inspection.Notice
                        : _draft.Selected?.Kind == WindowsStepKind.Unsupported
                        ? "Bu öğe bir işlem sunmuyor; Dene ile deneyin veya üst öğeyi seçin. " + inspection.Notice
                        : "Öğe makroya eklendi. İşlemi ve gerekiyorsa değerini sağdan düzenleyin; Kaydet ile saklayın. " + inspection.Notice);
                }
                stage = "Adım penceresini gösterme";
                _menuHoverInspection = null; _inspection = inspection; ShowTree();
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
            await UiAsync(() => Diagnostic(stage, "Seçim iptal edildi; yeni adım eklenmedi, mevcut taslak korundu."));
        }
        catch (Exception ex) { await UiAsync(() => Failure(stage, ex)); }
        finally {
            await UiAsync(() => { if (ReferenceEquals(_operation, cancellation)) _operation = null; if (version == _version) { _busy = false; _inspectingPick = false; if (_presentation.Phase != WindowsEditorPhase.Error) _presentation.Finish(); RefreshDraft(); } }); cancellation.Dispose();
            if (version == _version && _queuedPick is { } pending) {
                _queuedPick = null;
                await PickAtAsync(pending.Window, pending.Point, pending.NewWindow, pending.Preview);
            }
        }
    }
    private void ResetMenuPreview() => _menuHoverInspection = null;
    private WindowsInspection? MenuPreviewAt(IntPtr window, Point point)
    {
        if (_menuHoverInspection?.Target.Handle != window.ToInt64()
            || _menuHoverInspection.PointElement?.Bounds.Contains(point) != true) ResetMenuPreview();
        return _menuHoverInspection;
    }
    internal void RememberPreview(WindowsInspection snapshot, Point point)
    {
        MenuPreviewAt((IntPtr)snapshot.Target.Handle, point);
        _hoverInspection = snapshot;
        if (snapshot.PointElement is { } element && element.Bounds.Contains(point) && WindowsLocate.MenuScoped(element.Selector))
            _menuHoverInspection = snapshot;
    }
    private async void Preview(IntPtr window, Point point)
    {
        MenuPreviewAt(window, point);
        if (_extraWindowPick || _disposed || _busy || _service.IsBusy || _hoverOperation != null || Environment.TickCount64 - _hoverTime < 300) return;
        _hoverTime = Environment.TickCount64; var cancellation = new CancellationTokenSource(); _hoverOperation = cancellation;
        try {
            var snapshot = await _service.InspectPointAsync(window, point, cancellation.Token);
            await UiAsync(() => { if (!cancellation.IsCancellationRequested) RememberPreview(snapshot, point); });
        } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) {
            await UiAsync(() => {
                if (_disposed || cancellation.IsCancellationRequested) return;
                string signature = ex.GetType().FullName + ": " + ex.Message;
                if (signature != _previewIssue || Environment.TickCount64 - _previewIssueTime >= 5000) {
                    _previewIssue = signature; _previewIssueTime = Environment.TickCount64;
                    Diagnostic("AltGr öğe önizlemesi", "Önizleme okunamadı: " + ex.Message, ex, true);
                }
            });
        }
        finally { if (ReferenceEquals(_hoverOperation, cancellation)) _hoverOperation = null; cancellation.Dispose(); }
    }
    private void ShowTree()
    {
        if (BlockEditorActive) return;
        if (_disposed) return;
        if (_tree == null || _tree.IsDisposed) {
            var tree = _treeFactory(_draft); _tree = tree;
            tree.BindPresentation(_presentation); tree.SelectionEndRequested += PresentationAction;
            tree.SaveRequested += SaveDraft; tree.EditorRequested += () => FindForm()?.Activate();
            tree.TryRequested += async () => await TrySelectedAsync();
            tree.LocateRequested += async () => await LocateSelectedAsync();
            tree.NewWindowRequested += () => Arm(false, newWindow: true);
            tree.FormClosed += (_, _) => { CancelWork(); if (ReferenceEquals(_tree, tree)) _tree = null; };
            tree.PositionBeside(_inspection?.Elements.FirstOrDefault()?.Bounds ?? Rectangle.Empty, FindForm());
        }
        if (!_tree.Visible) { if (FindForm() is Form owner) _tree.Show(owner); else _tree.Show(); }
    }
    internal async void SaveDraft() => await SaveDraftAsync();
    internal async Task<bool> SaveDraftAsync()
    {
        if (_busy) { Status("İşlem tamamlandıktan sonra kaydedebilirsiniz."); return false; }
        bool success = false;
        // Saving preserves the explicit selection session; Esc or Durdur ends it.
        _busy = true; RefreshDraft();
        try { MacroTrace.Protect(AutomationMapping.FromWindows(_draft.Definition())); var saved = await _service.SaveEditedAsync(_draft.Definition(), _draft.EditBase, _lifetime.Token); _draft.AcceptSaved(saved); success = true; RefreshDefinitions();Status(_draft.Ready ? "Windows makrosu kaydedildi." : "Taslak kaydedildi. Eksik veya desteklenmeyen adımı tamamlayın."); }
        catch (Exception ex) { Failure("Makroyu kaydetme", ex); }
        finally { _busy = false; RefreshDraft(); }
        return success;
    }
    internal void DeleteDefinition(string id)
    {
        try { _service.Delete(id); RefreshDefinitions(); if (_draft.Id == id) _draft.New(); Status("Kayıt silindi. Açık taslak varsa Geri al ile geri getirilebilir."); }
        catch (Exception ex) { Failure("Makro kaydını silme", ex); }
    }
    internal void NewDefinition()
    {
        CancelWork(); _draft.New(); _inspection = _hoverInspection = null;
        Status("Yeni makro açıldı. Önceki taslağı Geri al ile kurtarabilirsiniz.");
    }
    internal void OpenDefinition(string id)
    {
        try {
            var current = _service.FindDefinition(id) ?? throw new IOException("Makro artık kayıtlı değil.");
            LoadDefinition(current);
        }
        catch (Exception ex) { Failure("Makroyu açma", ex); }
    }
    private void CatalogChanged() { _ = UiAsync(RefreshDefinitions); }
    private void LoadDefinition(WindowsMacroDefinition definition)
    {
        CancelWork(); _draft.Load(definition); _inspection = _hoverInspection = null;
        Status("Kayıt açıldı. Pencere çalıştırmada yeniden bulunur; belirsizlik varsa Yeniden bağla ile hedefi ayırt edin. Önceki kaydedilmemiş taslak Geri al ile korunur.");
    }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    private static bool IsStaleMessage(string? message)
    {
        if (string.IsNullOrEmpty(message)) return false;
        return message.Contains("oturum", StringComparison.OrdinalIgnoreCase)
            || message.Contains("hedef", StringComparison.OrdinalIgnoreCase)
            || message.Contains("yeniden bağla", StringComparison.OrdinalIgnoreCase)
            || message.Contains("kimliği değişti", StringComparison.OrdinalIgnoreCase)
            || message.Contains("sahipliği değişti", StringComparison.OrdinalIgnoreCase)
            || message.Contains("kapandı", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsTargetStale(string? message)
    {
        // A missing/ambiguous rediscoverable window is a run refusal, not a permanent editor lock.
        if (_draft.Target is { } target && !WindowsWindowDiscovery.Hosted(target)) return false;
        if (_draft.Target != null && !IsWindow((IntPtr)_draft.Target.Handle)) return true;
        return IsStaleMessage(message);
    }

    internal async Task RunDraftAsync()
    {
        if (_busy || !_draft.Ready) { Diagnostic("Çalıştırma reddedildi", _draft.StateText, issue: true); return; }
        if (_service.RunBlockedReason is { } reason) { Status(reason); return; }
        if (!ConfirmPowerTrial(_draft.Steps)) return;
        _locateOverlay.Clear(); _picker.Cancel(); _extraWindowPick = false; _rebinding = _newWindowPick = false; _hoverOperation?.Cancel(); _busy = true; int version = ++_version; RefreshDraft();
        Diagnostic("Makroyu çalıştırma", "Öğe seçimi kapatıldı. Sonrasında yeni adım eklemek için AltGr ile seç düğmesine yeniden basın.");
        var cancellation = new CancellationTokenSource(); _operation = cancellation;
        using var presentationRun = MacroTrace.EnsureRun(); _editorRun = MacroTrace.CurrentRunId;
        _presentation.Begin(WindowsEditorPhase.Running, _draft.Steps.Count);
        try {
            var result = await _service.RunAsync(_draft.Definition(), cancellation.Token);
            await UiAsync(() => {
                if (result.Status == WindowsRunStatus.Failed && IsTargetStale(result.Message))
                {
                    _draft.MarkStale(true);
                }
                Diagnostic("Makroyu çalıştırma", result.Status + ": " + result.Message, issue: result.Status is not WindowsRunStatus.Verified and not WindowsRunStatus.Dispatched);
                Status(result.Message);
                if (result.Status is WindowsRunStatus.Failed or WindowsRunStatus.Uncertain or WindowsRunStatus.Unsupported)
                    _presentation.Fail(result.Steps.LastOrDefault()?.Number ?? 0, result.Message);
                else _presentation.Finish();
            });
        }
        catch (Exception ex) {
            await UiAsync(() => {
                if (IsTargetStale(ex.Message))
                {
                    _draft.MarkStale(true);
                }
                Failure("Makroyu çalıştırma", ex);
            });
        }
        finally { await UiAsync(() => { if (ReferenceEquals(_operation, cancellation)) _operation = null; if (version == _version) { _busy = false; _editorRun = 0; RefreshDraft(); } }); cancellation.Dispose(); }
    }
    internal async Task TrySelectedAsync()
    {
        if (_busy || _draft.Selected is not { } selected || _draft.Target == null || _draft.Stale) return;
        if (_service.RunBlockedReason is { } reason) { Status(reason); return; }
        using var trial = WindowsRescueActivity.EnterTrial();
        _locateOverlay.Clear(); _picker.Cancel(); _extraWindowPick = false; _rebinding = _newWindowPick = false; _hoverOperation?.Cancel();
        _busy = true; int version = ++_version, index = _draft.SelectedIndex;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = cancellation; RefreshDraft();
        using var trace = MacroTrace.EnsureRun(); _editorRun = MacroTrace.CurrentRunId;
        _presentation.Begin(WindowsEditorPhase.Inspecting);
        var model = new WindowsCalibration(selected);
        bool effectChosen = false;
        var currentMethods = new List<WindowsActionMethod>();
        async Task<int> Ask(string id, string text, params string[] answers) {
            MacroTrace.Info("calibrate", "question", "Dene sorusu.", new { question = id, index = index + 1 });
            _presentation.Begin(WindowsEditorPhase.AwaitingTrial);
            int answer = await WindowsTrialQuestion.AskAsync(text, answers, cancellation.Token);
            _presentation.Begin(WindowsEditorPhase.Inspecting);
            MacroTrace.Info("calibrate", "answer", "Dene cevabı.", new { question = id, answer });
            cancellation.Token.ThrowIfCancellationRequested();
            if (answer < 0) throw new OperationCanceledException("Dene iptal edildi.");
            return answer;
        }
        async Task ReadMethods() {
            var single = WindowsCalibration.Single(_draft.Definition(), index, model.Step with { Calibration = WindowsCalibrationState.None });
            var target = single.Steps.FirstOrDefault(s => s.WindowSection)?.NewWindow ?? single.Target;
            var options = new WindowsTabGuardOptions(_draft.WindowScope,
                WindowsScopeRules.SameApplication(_draft.Target!, target!) ? _draft.ExtraWindows : Array.Empty<WindowsExtraWindow>());
            var info = await _service.InspectStepAsync(target!, model.Step with { Element = model.Step.Element with { TabGuard = options } }, cancellation.Token);
            currentMethods = info.Methods;
            MacroTrace.Info("calibrate", "capabilities", "Öğenin güncel yöntemleri okundu.", new { methods = currentMethods.Select(m => m.ToString()).ToArray() });
            Status(info.Method);
        }
        try {
            MacroTrace.Protect(AutomationMapping.FromWindows(_draft.Definition()));
            // Validate section/transition dependencies before asking for or dispatching any action.
            WindowsCalibration.Single(_draft.Definition(), index, selected with { Calibration = WindowsCalibrationState.None });
            while (model.Phase != WindowsTrialPhase.Done) {
                cancellation.Token.ThrowIfCancellationRequested();
                if (version != _version || index != _draft.SelectedIndex) throw new OperationCanceledException("Taslak değişti.");
                switch (model.Phase) {
                    case WindowsTrialPhase.Repeatability:
                        int repeat = await Ask("repeatability", "Bu işlem tekrar edilirse sorun olur mu? (gönder, sil, satın al gibi)", "Sorun olmaz", "Sorun olur", "Bilmiyorum");
                        model.Repeatability(repeat == 0 ? WindowsRepeatable.Yes : repeat == 1 ? WindowsRepeatable.No : WindowsRepeatable.Unknown);
                        _draft.UpdateSelected(model.Step);
                        break;
                    case WindowsTrialPhase.Initial:
                    case WindowsTrialPhase.Reset:
                        bool approved = false;
                        if (model.Phase == WindowsTrialPhase.Reset) {
                            await ReadMethods();
                            int reset = await Ask("reset", "Ekranı adımdan önceki hale getirin, sonra Devam'a basın. Yöntem: " + WindowsMethods.Name(model.Pending)
                                + (model.Pending == WindowsActionMethod.Focus ? " • bu adım pencereyi öne getirebilir" : ""), "Devam", "Vazgeç");
                            if (reset != 0) { model.Cancel(); break; }
                            approved = true;
                            await ReadMethods(); // A stale capability never authorizes dispatch.
                        }
                        var attempt = model.BeginAttempt(approved, currentMethods);
                        var temporary = WindowsCalibration.Single(_draft.Definition(), index, attempt);
                        MacroTrace.Info("calibrate", "attempt", "Yalnız seçili adım deneniyor.", new { kind = attempt.Kind.ToString(), method = attempt.Method.ToString() });
                        await HandForegroundForTrial(temporary.Target);
                        var run = await _service.RunAsync(temporary, cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        var result = run.Steps.LastOrDefault(s => s.Number == temporary.Steps.Count)
                            ?? new WindowsStepResult(1, run.Status, run.Message);
                        MacroTrace.Info("calibrate", "result", "Dene sonucu.", new { status = result.Status.ToString(), method = result.Method.ToString(), result.Sent, result.AlreadySatisfied });
                        model.Observe(result); Diagnostic("Dene sonucu", model.Message.Length > 0 ? model.Message : result.Message); Status(model.Message.Length > 0 ? model.Message : result.Message);
                        break;
                    case WindowsTrialPhase.Outcome:
                        int answer = await Ask("outcome", WindowsTrialQuestion.OutcomeText(index + 1, WindowsDraft.Label(selected, index)), "Oldu", "Olmadı", "Emin değilim");
                        model.Answer((WindowsTrialAnswer)answer);
                        break;
                    case WindowsTrialPhase.Effect:
                        await ReadMethods();
                        if (!effectChosen) {
                            int effect = await Ask("effect", "Ne olmalıydı?",
                                "Bir menü ya da liste açılmalıydı", "Yeni sayfa, sekme veya pencere açılmalıydı",
                                "Bir şey seçilmeli ya da işaretlenmeliydi", "Yazı yazılacak yere imleç gelmeliydi",
                                "Bir şey çalışmalıydı (oynat, kaydet gibi)", "Bilmiyorum");
                            model.Choose(effect == 5 ? WindowsExpectedEffect.Unknown : (WindowsExpectedEffect)(effect + 1), currentMethods);
                            effectChosen = true;
                        }
                        else model.Next(currentMethods);
                        break;
                }
            }
            if (version == _version && index == _draft.SelectedIndex) _draft.UpdateSelected(model.Step);
            MacroTrace.Info("calibrate", "end", model.Message, new { calibration = model.Step.Calibration.ToString(), method = model.Step.Method.ToString() });
            Diagnostic("Dene", model.Message, issue: model.Step.Calibration != WindowsCalibrationState.Confirmed); Status(model.Message);
            if (model.Step.Calibration == WindowsCalibrationState.Failed) _presentation.Fail(index + 1, model.Message);
            else _presentation.Finish();
        }
        catch (Exception ex) {
            model.Cancel();
            if (version == _version && index == _draft.SelectedIndex) _draft.UpdateSelected(model.Step);
            MacroTrace.Warn("calibrate", "stopped", "Dene kesildi; başka yöntem gönderilmedi.", new { reason = ex is OperationCanceledException ? "cancelled" : "precondition" });
            Failure("Dene", ex);
        }
        finally {
            if (ReferenceEquals(_operation, cancellation)) _operation = null;
            if (version == _version) { _busy = false; _editorRun = 0; RefreshDraft(); }
        }
    }

    // Pressing Dene makes this editor the foreground window; a menu or popup opened in a background window closes
    // at once and the user sees nothing. While we still own the foreground (the user's click), hand it to the target.
    // Only for a user-started trial; ordinary runs keep their foreground policy. No input is synthesized.
    private static async Task HandForegroundForTrial(WindowsWindowTarget? target)
    {
        if (target == null) return;
        var window = (IntPtr)target.Handle;
        if (!TrialNative.IsWindow(window)) return;
        if (TrialNative.IsIconic(window)) TrialNative.ShowWindow(window, 9); // SW_RESTORE
        bool handed = TrialNative.SetForegroundWindow(window);
        await Task.Delay(250);
        MacroTrace.Info("calibrate", "foreground", handed && Win32SharedNative.GetForegroundWindow() == window
            ? "Dene için hedef pencere öne alındı." : "Hedef pencere öne alınamadı; deneme arkadaki pencerede yapılacak.",
            new { hwnd = $"0x{target.Handle:X}" });
    }
    private static class TrialNative
    {
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    }

    internal async Task LocateSelectedAsync()
    {
        if (_busy) { Status("Meşgul: önceki işlem sürüyor."); return; }
        _locateOverlay.Clear();
        if (!WindowsLocate.HasElement(_draft.Selected)) return;
        _hoverOperation?.Cancel(); _busy = true; int version = ++_version;
        using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        RefreshDraft(); _presentation.Begin(WindowsEditorPhase.Inspecting);
        try {
            var result = await _service.LocateAsync(_draft.Definition(), _draft.SelectedIndex, cancellation.Token);
            await UiAsync(() => {
                if (version != _version || _disposed) return;
                string message = _locateOverlay.Show(result);
                Diagnostic("Bul ve göster", message, issue: result.Status != WindowsLocateStatus.Found); Status(message);
                if (result.Status == WindowsLocateStatus.Found) _presentation.Finish(); else _presentation.Fail(_draft.SelectedIndex + 1, message);
            });
        }
        catch (Exception ex) { await UiAsync(() => { if (version == _version) Failure("Bul ve göster", ex); }); }
        finally { await UiAsync(() => { if (version == _version) { _operation = null; _busy = false; RefreshDraft(); } }); }
    }

    private void CancelWork()
    {
        ResetMenuPreview();
        _visualReplace = null;
        _locateOverlay.Clear(); _picker.Cancel(); _extraWindowPick = false; _rebinding = _newWindowPick = false; _queuedPick = null; _inspectingPick = false;
        var operation = _operation; _operation = null;
        operation?.Cancel(); _hoverOperation?.Cancel(); _service.CancelPending(); ++_version; _busy = false; _editorRun = 0; SyncPresentation(); _presentation.Finish();
    }
    internal void RecoverUiError(string message) { CancelWork(); Diagnostic("Arayüz hatası", message, issue: true); Status("İşlem durduruldu; taslak korundu. " + message); RefreshDraft(); }
    private void ServiceNotice(string message) { _ = UiAsync(() => Status(message)); }
    private void RuntimeStateChanged()
    {
        string message = Program.Status;
        _ = UiAsync(() => { SyncPresentation(); Diagnostic("Dokunuş / bağ / çalışma", message, issue:
            message.StartsWith("Komut engellendi:", StringComparison.Ordinal)
            || message.StartsWith("Oyun koruması:", StringComparison.Ordinal) || message.StartsWith("NoMatch", StringComparison.Ordinal)
            || message.StartsWith("ContextUnknown", StringComparison.Ordinal) || message.StartsWith("Ambiguous", StringComparison.Ordinal)
            || message.StartsWith("InvalidProfile", StringComparison.Ordinal) || message.Contains(" • Failed • ", StringComparison.Ordinal)
            || message.Contains(" • Uncertain • ", StringComparison.Ordinal)); });
    }
    private void PickerNotice(string message) { _ = UiAsync(() => { SyncPresentation(); if (!_picker.IsArmed && !_busy) _presentation.Finish(); Status(message); }); }
    private void Status(string message) { if (!_disposed) { _status.Text = message; _presentation.Report(message); Diagnostic("Durum", message); } }
    private void Diagnostic(string stage, string message, Exception? error = null, bool issue = false)
    {
        if (!_disposed) _draft.Diagnostics.Record(stage,
            message + $" • adım={_draft.Steps.Count}, seçili={_draft.SelectedIndex + 1}, seçim={(_picker.IsArmed ? "açık" : "kapalı")}, işlem={(_busy ? "sürüyor" : "boşta")}", error, issue);
    }
    private void Failure(string stage, Exception error)
    {
        Diagnostic(stage, error.Message, error, true);
        Status(stage + " tamamlanamadı; taslak korundu. " + error.Message);
        if (error is OperationCanceledException) _presentation.Finish(); else _presentation.Fail(_draft.SelectedIndex + 1, error.Message);
    }
    private void SyncPresentation()
    {
        _presentation.SetMode(Program.Mode == CalismaModu.Etkin ? "Komut" : Program.Mode == CalismaModu.Tani ? "Tanı" : "Duraklatıldı");
        var last = _draft.Steps.LastOrDefault();
        _presentation.Sync(_draft.Steps.Count, _draft.Dirty, _picker.IsArmed,
            last == null ? "" : WindowsDraft.ActionLabel(last.Kind) + " → " + last.Element.Name);
    }
    private void PresentationAction()
    {
        if (_presentation.Selecting || _presentation.Phase == WindowsEditorPhase.Running) { CancelWork(); RefreshDraft(); Status("Seçim / işlem bitirildi; taslak korundu."); }
        else if (_busy) { CancelWork(); RefreshDraft(); }
    }
    private void RefreshMessage()
    {
        _stop.Visible = _busy || _presentation.Selecting;
        _selectionTools.Visible = _stop.Visible;
        Controls.Find("windowsShowTree", true).Single().Visible = _presentation.Selecting;
        string text = _showHistory ? string.Join(Environment.NewLine + Environment.NewLine, _presentation.History) : _presentation.Message;
        if (_message.Text != text) _message.Text = text;
    }
    private void PresentationProgress(long run, int step, int total)
    {
        int version = _version;
        _ = UiAsync(() => { if (_editorRun == run && _editorRun != 0 && version == _version && _busy) _presentation.Progress(step, total); });
    }
    private void PresentationRecovery(string id, string? question)
    {
        _ = UiAsync(() => { if (_draft.Id != id) return; if (question != null) _presentation.Recover(question); else _presentation.Finish(); });
    }
    private Task UiAsync(Action action)
    {
        if (_disposed) return Task.CompletedTask;
        if (Environment.CurrentManagedThreadId == _uiThread) { action(); return Task.CompletedTask; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = _lifetime.Token.Register(() => completion.TrySetResult());
        try {
            BeginInvoke(() => { try { if (!_disposed) action(); completion.TrySetResult(); } catch (Exception ex) { completion.TrySetException(ex); } finally { registration.Dispose(); } });
        } catch (InvalidOperationException) { registration.Dispose(); completion.TrySetResult(); }
        return completion.Task;
    }
    private static Label Label(string text, string? accessibleName = null) => new() { Text = text, AccessibleName = accessibleName, AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(900, 72), Padding = new Padding(0, 2, 0, 4), Tag = "hint", Font = UiTheme.Small, ForeColor = UiTheme.Muted };
    private static Button Button(string text, string name, string style = "secondary")
    {
        var b = new EditorButton { Text = text, Name = name, AccessibleName = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(3) };
        UiTheme.Style(b, style);
        return b;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed) {
            CancelWork(); MacroTrace.StepObserved -= PresentationProgress; WindowsRescueUi.PresentationChanged -= PresentationRecovery; _presentation.Changed -= RefreshMessage; _disposed = true; _lifetime.Cancel(); _draft.Changed -= RefreshDraft; _service.Notice -= ServiceNotice; _service.CatalogChanged -= CatalogChanged;
            Program.StateChanged -= RuntimeStateChanged;
            _picker.PreviewEnded -= ResetMenuPreview;
            _picker.VisualSelected -= PickedVisual;
            _picker.PointSelected -= Picked; _picker.PointPreviewRequested -= Preview; _picker.Notice -= PickerNotice;
            _locateOverlay.Dispose(); _tree?.Dispose(); _picker.Dispose(); _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
