using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CustomTouchpad;

// First usable binding editor. It owns no macros and never infers a macro target from the condition.
public sealed class ProfileBindingsPage : UserControl
{
    private sealed record TriggerChoice(TriggerRef Trigger, string Label) { public override string ToString() => Label; }
    private sealed record MacroChoice(ProfileMacroReference Macro, string Label) { public override string ToString() => Label; }
    private sealed record ClassChoice(string Id, string Name) { public override string ToString() => Name; }
    private sealed record TemplateChoice(MacroTemplate Template) { public override string ToString() => Template.Name; }

    public event Action? BindingsChanged;
    private readonly ProfileStore _store;
    private readonly WindowsMacroService _service;
    private readonly Func<JsonVeriModeli> _settings;
    private readonly DataGridView _list = new() { Name = "profileBindings", Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = UiTheme.CardBg, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells, RowHeadersVisible = false, MinimumSize = new Size(0, 220), Height = 220 };
    private readonly ComboBox _trigger = Combo("bindingTrigger"), _macro = Combo("bindingMacro"), _condition = Combo("bindingCondition");
    private readonly ComboBox _class = new() { Name = "bindingClass", DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Label _classWarning = new() { AutoSize = true, Text = "Sınıf koşulu yalnız ne zaman çalışacağını seçer; makro kendi sabit hedefinde çalışır.", Visible = false, Tag = "hint" };
    private readonly NumericUpDown _priority = new() { Name = "bindingPriority", Minimum = -1000000, Maximum = 1000000, Width = 130 };
    private readonly CheckBox _enabled = new() { Name = "bindingEnabled", Text = "Etkin", AutoSize = true };
    private readonly Label _application = new() { Name = "bindingApplication", AutoSize = true, MaximumSize = new Size(650, 100) };
    private readonly Label _status = new() { Name = "bindingReason", Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(1100, 140), Tag = "hint" };
    private readonly AltGrWindowPicker _picker = new();

    private readonly ListBox _classes = new() { Name = "classList", Width = 200, Height = 130 };
    private readonly TextBox _className = new() { Name = "className", Width = 200 };
    private readonly ListBox _members = new() { Name = "classMembers", Width = 260, Height = 130 };
    private readonly ListBox _templates = new() { Name = "classTemplates", Width = 220, Height = 70 };
    private readonly TextBox _templateDetail = new() { Name = "templateDetail", ReadOnly = true, Multiline = true, Width = 260, Height = 70, ScrollBars = ScrollBars.Vertical };

    private ApplicationIdentity? _identity;
    private string? _editing;
    private bool _refreshing;
    private bool _pickingForClassMember;

    public ProfileBindingsPage(ProfileStore store, WindowsMacroService service, Func<JsonVeriModeli>? settings = null)
    {
        _store = store; _service = service; _settings = settings ?? AyarlarYoneticisi.KopyaAl;
        Name = "profileBindingsPage"; Dock = DockStyle.Fill; AutoScroll = true;
        BackColor = UiTheme.Back; ForeColor = UiTheme.Text; Font = UiTheme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // En üst açıklama tek satır Hint
        var title = UiTheme.Hint("Koşul ne zaman çalışacağını seçer; makro kendi sabit hedefinde çalışır.");
        title.Margin = new Padding(0, 0, 0, 8);
        root.Controls.Add(title, 0, 0);

        // 1. Kart "Bağlar"
        var bindingsCard = UiTheme.Card("Bağlar");
        bindingsCard.Dock = DockStyle.Top;
        bindingsCard.AutoSize = false;
        bindingsCard.Height = 280;
        bindingsCard.MinimumSize = new Size(0, 280);
        _list.Dock = DockStyle.Fill;
        _list.MinimumSize = new Size(0, 220);
        _list.Height = 220;
        _list.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _list.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        foreach (string column in new[] { "Tetikleyici", "Koşul", "Makro", "Öncelik", "Etkin", "Durum / çakışma" }) _list.Columns.Add(column, column);
        _list.SelectionChanged += (_, _) => LoadSelected();
        bindingsCard.Controls.Add(_list);
        root.Controls.Add(bindingsCard, 0, 1);

        // 2. Kart "Bağ düzenle"
        var editCard = UiTheme.Card("Bağ düzenle");
        editCard.Dock = DockStyle.Top;
        editCard.AutoSize = true;

        _condition.Items.AddRange(new object[] { "Her zaman", "Uygulama öndeyken", "Sınıftan bir uygulama öndeyken" }); _condition.SelectedIndex = 0;
        _class.Visible = false;
        _condition.SelectedIndexChanged += (_, _) => {
            bool isClass = _condition.SelectedIndex == 2;
            _class.Visible = isClass;
            _classWarning.Visible = isClass;
        };

        var editor = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 4, Margin = new Padding(0, 0, 0, 8) };
        for (int row = 0; row < 4; row++) editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        editor.Controls.Add(new Label { Text = "Tetikleyici", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text }, 0, 0);
        editor.Controls.Add(new Label { Text = "Makro (kendi sabit hedefi)", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text }, 1, 0);
        editor.Controls.Add(_trigger, 0, 1); editor.Controls.Add(_macro, 1, 1);

        var condPanel = Row();
        condPanel.Controls.Add(_condition);
        condPanel.Controls.Add(_class);
        condPanel.Controls.Add(_classWarning);
        editor.Controls.Add(condPanel, 0, 2);

        _trigger.AccessibleName = "Tetikleyici"; _macro.AccessibleName = "Makro"; _condition.AccessibleName = "Bağ koşulu"; _class.AccessibleName = "Koşul sınıfı";
        var appRow = Row();
        appRow.Controls.Add(Button("Uygulama seç (AltGr)", "bindingPickApplication", () => { _pickingForClassMember = false; _picker.Arm(); }, "secondary"));
        appRow.Controls.Add(_application);
        editor.Controls.Add(appRow, 1, 2);

        var rank = Row();
        rank.Controls.Add(new Label { Text = "Öncelik:", AutoSize = true, Margin = new Padding(0, 6, 6, 0), Font = UiTheme.Body, ForeColor = UiTheme.Text });
        rank.Controls.Add(_priority);
        rank.Controls.Add(_enabled);
        editor.Controls.Add(rank, 0, 3);

        var actions = Row();
        actions.Margin = new Padding(0, 8, 0, 8);
        actions.Controls.Add(Button("Kaydet", "bindingSave", Save, "primary"));
        actions.Controls.Add(Button("Yeni", "bindingNew", NewBinding, "secondary"));
        actions.Controls.Add(Button("Sil", "bindingDelete", () => { if (_editing != null) _store.DeleteBinding(_editing); Reload(); NewBinding(); BindingsChanged?.Invoke(); }, "danger"));
        actions.Controls.Add(Button("Yeniden oku", "bindingRefresh", () => { _store.Reload(); Reload(); }, "secondary"));
        actions.Controls.Add(Button("Neden seçildi?", "bindingExplain", Explain, "secondary"));

        _status.ForeColor = UiTheme.Muted;

        var editContent = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
        editContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        editContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editContent.Controls.Add(editor, 0, 0);
        editContent.Controls.Add(actions, 0, 1);
        editContent.Controls.Add(_status, 0, 2);
        editCard.Controls.Add(editContent);
        root.Controls.Add(editCard, 0, 2);

        // 3. Kart "Uygulama sınıfları"
        var classCard = UiTheme.Card("Uygulama sınıfları");
        classCard.Name = "applicationClasses";
        classCard.Dock = DockStyle.Top;
        classCard.AutoSize = true;

        var classLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2 };
        classLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        classLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        classLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        classLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Sol Sütun: classList + className + classAdd (secondary), classRename (secondary), classDelete (danger)
        var leftCol = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 12, 12) };
        leftCol.Controls.Add(new Label { Text = "Sınıflar", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text });
        leftCol.Controls.Add(_classes);
        var classNameRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        classNameRow.Controls.Add(new Label { Text = "Ad:", AutoSize = true, Margin = new Padding(0, 6, 6, 0), Font = UiTheme.Small, ForeColor = UiTheme.Muted });
        classNameRow.Controls.Add(_className);
        leftCol.Controls.Add(classNameRow);
        var leftBtns = Row();
        leftBtns.Controls.Add(Button("Ekle", "classAdd", () => {
            string name = _className.Text.Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Sınıf adı girin.");
            _store.SaveClass(new ApplicationClass { Name = name, Members = new() });
            _className.Clear(); Reload();
        }, "secondary"));
        leftBtns.Controls.Add(Button("Yeniden adlandır", "classRename", () => {
            if (_classes.SelectedItem is not ClassChoice sel) throw new InvalidOperationException("Yeniden adlandırılacak sınıfı seçin.");
            string name = _className.Text.Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Yeni sınıf adını kutuya girin.");
            var doc = _store.Snapshot();
            var cls = doc.Classes.SingleOrDefault(c => c.Id == sel.Id) ?? throw new InvalidOperationException("Sınıf bulunamadı.");
            cls.Name = name;
            _store.SaveClass(cls);
            _className.Clear(); Reload();
        }, "secondary"));
        leftBtns.Controls.Add(Button("Sil", "classDelete", () => {
            if (_classes.SelectedItem is not ClassChoice sel) throw new InvalidOperationException("Silinecek sınıfı seçin.");
            var confirm = MessageBox.Show("Sınıf ve taslakları silinecek, bağlar korunur. Devam?", "Sınıf Sil", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm == DialogResult.Yes) {
                _store.DeleteClass(sel.Id);
                Reload();
            }
        }, "danger"));
        leftCol.Controls.Add(leftBtns);
        classLayout.Controls.Add(leftCol, 0, 0);

        // Sağ Sütun: classMembers + classAddMember (secondary), classRemoveMember (secondary)
        var rightCol = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 0, 12) };
        rightCol.Controls.Add(new Label { Text = "Üyeler", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text });
        rightCol.Controls.Add(_members);
        var memberBtns = Row();
        memberBtns.Margin = new Padding(0, 4, 0, 0);
        memberBtns.Controls.Add(Button("Uygulama ekle (AltGr)", "classAddMember", () => {
            if (_classes.SelectedItem is not ClassChoice) throw new InvalidOperationException("Önce bir sınıf seçin.");
            _pickingForClassMember = true;
            _picker.Arm();
        }, "secondary"));
        memberBtns.Controls.Add(Button("Üyeyi çıkar", "classRemoveMember", () => {
            if (_classes.SelectedItem is not ClassChoice sel) throw new InvalidOperationException("Sınıf seçin.");
            if (_members.SelectedItem is not ApplicationIdentity member) throw new InvalidOperationException("Çıkarılacak üyeyi seçin.");
            var doc = _store.Snapshot();
            var cls = doc.Classes.SingleOrDefault(c => c.Id == sel.Id) ?? throw new InvalidOperationException("Sınıf bulunamadı.");
            cls.Members.RemoveAll(m => m.Key == member.Key);
            _store.SaveClass(cls);
            Reload();
        }, "secondary"));
        rightCol.Controls.Add(memberBtns);
        classLayout.Controls.Add(rightCol, 1, 0);

        // Altta: classTemplates + templateDetail + templateAdd (secondary), templateDelete (danger)
        var templateSection = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 8, 0, 0) };
        templateSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        templateSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        templateSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        templateSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var templLeft = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown };
        templLeft.Controls.Add(new Label { Text = "Taslaklar", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text });
        templLeft.Controls.Add(_templates);
        var templateBtns = Row();
        templateBtns.Margin = new Padding(0, 4, 0, 0);
        templateBtns.Controls.Add(Button("Taslak ekle", "templateAdd", () => {
            if (_classes.SelectedItem is not ClassChoice sel) throw new InvalidOperationException("Önce bir sınıf seçin.");
            string name = _className.Text.Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Taslak adı kutusuna metin girin.");
            _store.SaveTemplate(new MacroTemplate { Name = name, ClassId = sel.Id, Description = "", SuggestedSteps = new() });
            _className.Clear(); Reload();
        }, "secondary"));
        templateBtns.Controls.Add(Button("Taslağı sil", "templateDelete", () => {
            if (_templates.SelectedItem is not TemplateChoice tc) throw new InvalidOperationException("Silinecek taslağı seçin.");
            _store.DeleteTemplate(tc.Template.Id);
            Reload();
        }, "danger"));
        templLeft.Controls.Add(templateBtns);
        templateSection.Controls.Add(templLeft, 0, 0);

        var templRight = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown };
        templRight.Controls.Add(new Label { Text = "Taslak detayı:", AutoSize = true, Font = UiTheme.Body, ForeColor = UiTheme.Text });
        templRight.Controls.Add(_templateDetail);
        templateSection.Controls.Add(templRight, 1, 0);

        classLayout.Controls.Add(templateSection, 0, 1);
        classLayout.SetColumnSpan(templateSection, 2);

        classCard.Controls.Add(classLayout);
        root.Controls.Add(classCard, 0, 3);

        Controls.Add(root);

        _classes.SelectedIndexChanged += (_, _) => UpdateSelectedClassDetails();
        _templates.SelectedIndexChanged += (_, _) => {
            if (_templates.SelectedItem is TemplateChoice tc)
            {
                var lines = new List<string>();
                if (!string.IsNullOrWhiteSpace(tc.Template.Description)) lines.Add(tc.Template.Description);
                if (tc.Template.SuggestedSteps != null) lines.AddRange(tc.Template.SuggestedSteps);
                _templateDetail.Text = string.Join(Environment.NewLine, lines);
            }
            else
            {
                _templateDetail.Text = "";
            }
        };

        _picker.PointSelected += (window, _) => {
            var context = ForegroundContextReader.ForWindow(window); var identity = ForegroundContextReader.Application(context);
            if (identity == null) { _status.Text = "Uygulama kimliği doğrulanamadı; exe adıyla koşul kurulmadı. " + context.Reason; return; }
            if (_pickingForClassMember)
            {
                _pickingForClassMember = false;
                try
                {
                    if (_classes.SelectedItem is not ClassChoice sel) { _status.Text = "Sınıf seçilmedi."; return; }
                    var doc = _store.Snapshot();
                    var cls = doc.Classes.SingleOrDefault(c => c.Id == sel.Id);
                    if (cls == null) { _status.Text = "Sınıf bulunamadı."; return; }
                    if (!cls.Members.Any(m => m.Key == identity.Key))
                    {
                        cls.Members.Add(identity);
                        _store.SaveClass(cls);
                        Reload();
                        _status.Text = "Üye sınıfa eklendi: " + identity.Value;
                    }
                    else
                    {
                        _status.Text = "Uygulama zaten bu sınıfın üyesi: " + identity.Value;
                    }
                }
                catch (Exception ex) { _status.Text = ex.Message; }
            }
            else
            {
                _identity = identity; _condition.SelectedIndex = 1; _application.Text = identity.Value;
                _status.Text = "Doğrulanmış koşul: " + identity.Kind + " • " + identity.Value + ". Makro hedefi değişmedi.";
            }
        };
        _picker.Notice += message => _status.Text = message;
        Reload(); NewBinding(); VisibleChanged += (_, _) => { if (Visible) Reload(); };
        UiTheme.Apply(this);
    }

    private void UpdateSelectedClassDetails()
    {
        _members.Items.Clear();
        _templates.Items.Clear();
        _templateDetail.Clear();
        if (_classes.SelectedItem is not ClassChoice sel) return;
        var doc = _store.Snapshot();
        var cls = doc.Classes.SingleOrDefault(c => c.Id == sel.Id);
        if (cls != null)
        {
            foreach (var m in cls.Members) _members.Items.Add(m);
            foreach (var t in doc.Templates.Where(t => t.ClassId == sel.Id)) _templates.Items.Add(new TemplateChoice(t));
        }
    }

    private void Reload()
    {
        try {
            if (_service.LoadError != null) throw new InvalidDataException(_service.LoadError);
            _store.Synchronize(_settings(), _service.AutomationDefinitions);
            var doc = _store.Snapshot(); var settings = _settings(); var available = _service.AutomationDefinitions;
            _refreshing = true;
            try {
                _trigger.Items.Clear(); _macro.Items.Clear(); _list.Rows.Clear();
                string? prevClassId = (_classes.SelectedItem as ClassChoice)?.Id ?? (_class.SelectedItem as ClassChoice)?.Id;
                _class.Items.Clear();
                _classes.Items.Clear();
                foreach (var c in doc.Classes)
                {
                    var choice = new ClassChoice(c.Id, c.Name);
                    _class.Items.Add(choice);
                    _classes.Items.Add(choice);
                }
                if (prevClassId != null)
                {
                    var matchClass = _class.Items.Cast<ClassChoice>().FirstOrDefault(c => c.Id == prevClassId);
                    if (matchClass != null) _class.SelectedItem = matchClass;
                    var matchClasses = _classes.Items.Cast<ClassChoice>().FirstOrDefault(c => c.Id == prevClassId);
                    if (matchClasses != null) _classes.SelectedItem = matchClasses;
                }
                if (_class.SelectedItem == null && _class.Items.Count > 0) _class.SelectedIndex = 0;
                if (_classes.SelectedItem == null && _classes.Items.Count > 0) _classes.SelectedIndex = 0;

                string LabelFor(TriggerRef trigger) => trigger.Kind == TriggerKind.Gesture
                    ? "Jest • " + (doc.Gestures.SingleOrDefault(g => g.Id == trigger.GestureId)?.Name ?? trigger.GestureId)
                        + (doc.Gestures.Any(g => g.Id == trigger.GestureId && settings.ozel_sablonlar.ContainsKey(g.Name)) ? "" : " • çözümlenmemiş") : trigger.ToString();
                foreach (var g in doc.Gestures.Where(g => settings.ozel_sablonlar.ContainsKey(g.Name)))
                    _trigger.Items.Add(new TriggerChoice(TriggerRef.Gesture(g.Id), LabelFor(TriggerRef.Gesture(g.Id))));
                for (int region = 1; region <= 6; region++) {
                    for (int count = 1; count <= 3; count++) _trigger.Items.Add(new TriggerChoice(TriggerRef.Tap(region, count), TriggerRef.Tap(region, count).ToString()));
                    foreach (var button in Enum.GetValues<RegionButton>()) _trigger.Items.Add(new TriggerChoice(TriggerRef.Click(region, button), TriggerRef.Click(region, button).ToString()));
                    var hold = TriggerRef.Hold(region); _trigger.Items.Add(new TriggerChoice(hold, hold.ToString()));
                    foreach (var d in Enum.GetValues<SwipeDirection>()) { var flick = TriggerRef.Flick(region, d); _trigger.Items.Add(new TriggerChoice(flick, flick.ToString())); }
                }
                for (int corner = 1; corner <= 4; corner++) { var cornerTrigger = TriggerRef.Corner(corner); _trigger.Items.Add(new TriggerChoice(cornerTrigger, cornerTrigger.ToString()));
                }
                foreach (string edge in new[] { "SOL_KENAR_YUKARI", "SOL_KENAR_ASAGI", "ALT_KENAR_SOLA", "ALT_KENAR_SAGA" }) {
                    var trigger = TriggerCompatibility.SystemTrigger(edge)!; _trigger.Items.Add(new TriggerChoice(trigger, trigger.ToString()));
                }
                foreach (int f in new[] { 3, 4 }) {
                    for (int c = 1; c <= 2; c++) { var trigger = TriggerRef.MultiTap(f, c); _trigger.Items.Add(new TriggerChoice(trigger, trigger.ToString())); }
                    foreach (var d in Enum.GetValues<SwipeDirection>()) { var trigger = TriggerRef.MultiSwipe(f, d); _trigger.Items.Add(new TriggerChoice(trigger, trigger.ToString())); }
                }
                foreach (var b in doc.Bindings)
                    if (!_trigger.Items.Cast<TriggerChoice>().Any(c => c.Trigger == b.TriggerRef)) _trigger.Items.Add(new TriggerChoice(b.TriggerRef, LabelFor(b.TriggerRef)));
                var boundMacroIds = doc.Bindings.Select(b => b.MacroId).ToHashSet(StringComparer.Ordinal);
                foreach (var m in doc.Macros) {
                    bool exists = available.Any(a => a.Id == m.StoreId && MacroKindMapping.KindOf(a.Target.Technology) == m.Kind);
                    bool legacy = m.Kind == ProfileMacroKind.LegacyShortcut;
                    if ((legacy || !exists) && !boundMacroIds.Contains(m.Id)) continue;
                    _macro.Items.Add(new MacroChoice(m, m.Name + " • " + KindLabel(m.Kind) + (legacy ? " • eski motor: inceleme gerekli" : exists ? "" : " • silinmiş / çözümlenmemiş")));
                }
                foreach (var b in doc.Bindings) {
                    var macro = _macro.Items.Cast<MacroChoice>().SingleOrDefault(c => c.Macro.Id == b.MacroId);
                    bool conflict = b.Enabled && doc.Bindings.Any(other => other.Id != b.Id && other.Enabled && other.TriggerRef == b.TriggerRef
                        && other.ContextCondition.Key == b.ContextCondition.Key && other.Priority == b.Priority);
                    string state = conflict ? "ÇAKIŞMA: çalıştırılmaz" : b.ReviewRequired ? b.ReviewReason : "Bağ korundu";
                    string conditionText;
                    if (b.ContextCondition.Kind == ContextKind.ForegroundApplicationClass)
                    {
                        var foundClass = doc.Classes.SingleOrDefault(c => c.Id == b.ContextCondition.ClassId);
                        conditionText = "Sınıftan bir uygulama öndeyken: " + (foundClass != null ? foundClass.Name : "silinmiş sınıf");
                    }
                    else
                    {
                        conditionText = b.ContextCondition.ToString();
                    }
                    int row = _list.Rows.Add(LabelFor(b.TriggerRef), conditionText, macro?.Label ?? b.MacroId + " • çözümlenmemiş", b.Priority, b.Enabled ? "evet" : "hayır", state);
                    _list.Rows[row].Tag = b;
                }
                UpdateSelectedClassDetails();
            } finally { _refreshing = false; }
            _status.Text = "Profil etkin • " + doc.Bindings.Count + " bağ. Jest ve makro silinince bağlar korunur. Eski kısayollar inceleme için kapalıdır.";
        }
        catch (Exception ex) { _status.Text = "InvalidProfile • " + ex.Message; }
    }

    internal void BeginForMacro(string macroId)
    {
        Reload();
        // Show an existing row for context, but always prepare a NEW binding.
        var row = _list.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag is BindingDefinition b && b.MacroId == macroId);
        _refreshing = true;
        try {
            // Handle creation/scrolling can select the grid's first row. Finish that before resetting the editor.
            ScrollControlIntoView(_macro);
            NewBinding();
            _list.CurrentCell = null;
            if (row != null) row.Selected = true;
            _macro.SelectedItem = _macro.Items.Cast<MacroChoice>().FirstOrDefault(c => c.Macro.Id == macroId);
            _status.Text = "Yeni bağ: tetikleyiciyi seçin. Mevcut bağ değiştirilmez.";
        }
        finally { _refreshing = false; }
    }

    private void NewBinding()
    {
        _editing = null; _identity = null; _application.Text = "Uygulama seçilmedi"; _condition.SelectedIndex = 0; _priority.Value = 0;
        _enabled.Checked = true; _trigger.SelectedIndex = -1; _macro.SelectedIndex = -1;
        if (_class.Items.Count > 0) _class.SelectedIndex = 0; else _class.SelectedIndex = -1;
        _class.Visible = false; _classWarning.Visible = false;
        _list.ClearSelection();
    }

    private void LoadSelected()
    {
        if (_refreshing || _list.SelectedRows.Count != 1 || _list.SelectedRows[0].Tag is not BindingDefinition b) return;
        _editing = b.Id; _identity = b.ContextCondition.Application; _application.Text = _identity?.Value ?? "Uygulama seçilmedi";
        _condition.SelectedIndex = b.ContextCondition.Kind switch {
            ContextKind.ForegroundApplication => 1,
            ContextKind.ForegroundApplicationClass => 2,
            _ => 0
        };
        bool isClass = _condition.SelectedIndex == 2;
        _class.Visible = isClass;
        _classWarning.Visible = isClass;
        if (isClass)
        {
            var match = _class.Items.Cast<ClassChoice>().FirstOrDefault(c => c.Id == b.ContextCondition.ClassId);
            if (match != null) _class.SelectedItem = match;
        }
        _trigger.SelectedItem = _trigger.Items.Cast<TriggerChoice>().SingleOrDefault(c => c.Trigger == b.TriggerRef);
        _macro.SelectedItem = _macro.Items.Cast<MacroChoice>().SingleOrDefault(c => c.Macro.Id == b.MacroId);
        _priority.Value = b.Priority; _enabled.Checked = b.Enabled; _status.Text = b.ReviewRequired ? b.ReviewReason : "Bağ düzenleniyor. Makro hedefi kendi tanımında kalır.";
    }

    internal static void ValidateBindingForSave(ProfileMacroReference macro, TriggerRef trigger, bool enabled,
        IReadOnlyList<AutomationMacroDefinition> available, IReadOnlySet<string> availableGestures)
    {
        bool legacy = macro.Kind == ProfileMacroKind.LegacyShortcut;
        bool missingGesture = trigger.Kind == TriggerKind.Gesture && !availableGestures.Contains(trigger.GestureId);
        bool macroExists = available.Any(a => a.Id == macro.StoreId && MacroKindMapping.KindOf(a.Target.Technology) == macro.Kind);

        if (enabled)
        {
            if (legacy) throw new InvalidOperationException("Eski motor: inceleme gerekli. Bu dilimde etkinleştirilemez.");
            if (missingGesture) throw new InvalidOperationException("Çözümlenmemiş jest etkinleştirilemez; geçerli bir tetikleyici seçin.");
            if (!macroExists) throw new InvalidOperationException("Seçilen makro silinmiş; başka bir makro seçin.");
        }
    }

    private void Save()
    {
        if (_trigger.SelectedItem is not TriggerChoice t || _macro.SelectedItem is not MacroChoice m) throw new InvalidOperationException("Tetikleyici ve makro seçin.");
        if (_condition.SelectedIndex == 1 && _identity == null) throw new InvalidOperationException("Koşul için uygulamayı AltGr ile seçin.");
        if (_condition.SelectedIndex == 2 && _class.SelectedItem is not ClassChoice) throw new InvalidOperationException("Koşul için sınıf seçin.");
        bool legacy = m.Macro.Kind == ProfileMacroKind.LegacyShortcut;
        bool missing = t.Trigger.Kind == TriggerKind.Gesture && !_store.AvailableGestures(_settings()).Contains(t.Trigger.GestureId);
        bool exists = _service.AutomationDefinitions.Any(a => a.Id == m.Macro.StoreId && MacroKindMapping.KindOf(a.Target.Technology) == m.Macro.Kind);
        ValidateBindingForSave(m.Macro, t.Trigger, _enabled.Checked, _service.AutomationDefinitions, _store.AvailableGestures(_settings()));
        var condition = _condition.SelectedIndex switch {
            1 => new ContextCondition(ContextKind.ForegroundApplication, _identity),
            2 => new ContextCondition(ContextKind.ForegroundApplicationClass, null, ((ClassChoice)_class.SelectedItem!).Id),
            _ => new ContextCondition(ContextKind.Global)
        };
        var binding = new BindingDefinition { Id = _editing ?? Guid.NewGuid().ToString("N"), TriggerRef = t.Trigger, MacroId = m.Macro.Id,
            ContextCondition = condition,
            Priority = (int)_priority.Value, Enabled = _enabled.Checked, ReviewRequired = legacy || missing || !exists,
            ReviewReason = legacy ? "Eski motor: inceleme gerekli" : missing ? "Jest çözümlenemiyor" : !exists ? "Seçilen makro silinmiş" : "" };
        _store.SaveBinding(binding); Reload(); _editing = binding.Id; BindingsChanged?.Invoke(); _status.Text = "Bağ kaydedildi. Aynı tetik + koşul + öncelikte etkin çakışmaya izin verilmez.";
    }

    private void Explain()
    {
        if (_trigger.SelectedItem is not TriggerChoice t) throw new InvalidOperationException("Açıklama için tetikleyici seçin.");
        var context = ForegroundContextReader.Capture();
        var result = ProfileResolver.Resolve(_store.Snapshot(), t.Trigger, context, _store.AvailableGestures(_settings()));
        _status.Text = result.Kind + " • " + result.Message + " Ön plan: " + (ForegroundContextReader.Application(context)?.Value ?? context.Reason);
    }

    private Button Button(string text, string name, Action action, string style = "secondary")
    {
        var b = new Button { Text = text, Name = name, AutoSize = true };
        UiTheme.Style(b, style);
        b.Click += (_, _) => { try { action(); } catch (Exception ex) { _status.Text = ex.Message; } };
        return b;
    }

    private static string KindLabel(ProfileMacroKind k) => k switch
    {
        ProfileMacroKind.System => "Sistem",
        ProfileMacroKind.Windows => "Windows",
        ProfileMacroKind.Electron => "Electron",
        ProfileMacroKind.LegacyShortcut => "LegacyShortcut",
        _ => k.ToString()
    };

    private static ComboBox Combo(string name) => new() { Name = name, Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = 700 };
    private static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
    protected override void Dispose(bool disposing) { if (disposing) _picker.Dispose(); base.Dispose(disposing); }
}
