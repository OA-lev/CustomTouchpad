using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed class MacroBlockForm : Form
{
    private readonly WindowsMacroPage _editor;
    private readonly IWindowsMacroService _service;
    private readonly WindowsDraft _draft;
    private readonly Action _bind, _detailed;
    private readonly Func<string> _gestures;
    private readonly TextBox _name = new() { Name = "blockMacroName", AccessibleName = "Makro adı", Dock = DockStyle.Fill };
    private readonly Label _dirty = new() { Name = "blockDirty", AutoSize = true, ForeColor = UiTheme.Muted, Anchor = AnchorStyles.Left };
    private readonly Label _status = new() { Name = "blockStatus", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Button _end = UiTheme.Secondary("Seçimi bitir", "blockEndSelection");
    private readonly Button _save = UiTheme.Primary("Kaydet", "blockSave");
    private readonly Button _try = UiTheme.Secondary("Dene", "blockTry");
    private readonly Button[] _pills = new Button[5];
    private readonly ToolTip _tips = new() { AutoPopDelay = 20000 };
    private readonly ContextMenuStrip _more = new();
    private readonly System.Windows.Forms.Timer _noteTimer = new() { Interval = 3000 };
    private readonly MacroBlockSequence _sequence;
    private static readonly HashSet<string> CollapsedCategories = new(StringComparer.Ordinal);
    private readonly FlowLayoutPanel _palette = new() { Name = "blockPalette", Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 0, 12, 0) };
    private readonly TextBox _search = new() { Name = "blockPaletteSearch", AccessibleName = "Blok ara", PlaceholderText = "Blok ara…", Dock = DockStyle.Top };
    private bool _binding, _saving, _sizingPalette, _bypassClosePrompt;
    private string _note = "";
    internal Func<DialogResult>? ClosePromptOverride { get; set; }
    internal MacroBlockSequence Sequence => _sequence;
    internal WindowsDraft Draft => _draft;
    internal MacroBlockForm(WindowsMacroPage editor, IWindowsMacroService service, Action bind, Action detailed, Func<string>? gestures = null)
    {
        _editor = editor; _service = service; _draft = editor.DraftModel; _bind = bind; _detailed = detailed; _gestures = gestures ?? (() => "Bağlı değil");
        Name = "macroBlockForm"; Text = "Makro blokları"; Font = UiTheme.Body;
        BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1100, 720); MinimumSize = new Size(760, 480); StartPosition = FormStartPosition.CenterParent;
        _sequence = new(_draft);
        MacroBlockCatalog.MacroNameLookup = id => _service.FindDefinition(id)?.Name;
        var root = new TableLayoutPanel { Name = "blockLayout", Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 5; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _name.BackColor = UiTheme.CardBg; _name.ForeColor = UiTheme.Text; _name.BorderStyle = BorderStyle.FixedSingle;
        _name.Margin = new Padding(0, 6, 12, 0); _dirty.Margin = new Padding(0, 0, 12, 0);
        var more = UiTheme.Secondary("Diğer ▾", "blockMore"); more.ContextMenuStrip = _more;
        _more.Items.Add("Kaydı sil", null, (_, _) => _editor.DeleteDefinition(_draft.Id));
        _more.Items.Add("Kayıtlı hâline dön", null, (_, _) => { _editor.EndBlockSelection(); _draft.RevertToBaseline(); });
        _more.Items.Add("Önceki taslağı geri getir", null, (_, _) => { _editor.EndBlockSelection(); _draft.RestorePrevious(); });
        _more.Items.Add("Ayrıntılı düzenleyici", null, (_, _) => { _bypassClosePrompt = true; Close(); _detailed(); });
        _more.Opening += (_, _) => { _more.Items[0].Enabled = _service.FindDefinition(_draft.Id) != null; _more.Items[1].Enabled = _draft.CanRevertToBaseline; _more.Items[2].Enabled = _draft.CanRestorePrevious; };
        more.Click += (_, _) => _more.Show(more, new Point(0, more.Height));
        header.Controls.Add(_name, 0, 0); header.Controls.Add(_dirty, 1, 0); header.Controls.Add(_try, 2, 0); header.Controls.Add(_save, 3, 0); header.Controls.Add(more, 4, 0);
        root.Controls.Add(header, 0, 0);
        var settings = new TableLayoutPanel { Name = "blockSettings", Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (int width in new[] { 25, 23, 20, 17, 15 }) settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        for (int i = 0; i < 5; i++) {
            int index = i; var question = MacroBlockQuestions.All[i];
            var cell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 8, 4) };
            cell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); cell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
            var pill = new Button { Name = "blockSetting" + i, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, ForeColor = UiTheme.Text,
                BackColor = UiTheme.CardBg, AutoEllipsis = true, Margin = new Padding(0, 4, 2, 4) };
            pill.FlatAppearance.BorderColor = UiTheme.Border; _pills[i] = pill;
            var help = new BlockHelpButton { Name = "blockHelp" + i, Text = "?", Dock = DockStyle.Fill, AccessibleName = question.Help, Margin = new Padding(0, 6, 0, 6) };
            _tips.SetToolTip(help, question.Help); _tips.SetToolTip(pill, question.Title);
            help.Click += (_, _) => MessageBox.Show(this, question.Help, question.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            pill.Click += (_, _) => { if (index == 4) BindAndClose(); else AskSetting(index); };
            cell.Controls.Add(pill, 0, 0); cell.Controls.Add(help, 1, 0); settings.Controls.Add(cell, i, 0);
        }
        root.Controls.Add(settings, 0, 1);
        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250)); middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var paletteHost = new Panel { Dock = DockStyle.Fill };
        paletteHost.Controls.Add(_palette); paletteHost.Controls.Add(_search); _palette.Padding = new Padding(0, 34, 12, 0);
        _search.BackColor=UiTheme.CardBg;_search.ForeColor=UiTheme.Text;_search.BorderStyle=BorderStyle.FixedSingle;
        _palette.SizeChanged+=(_,_)=>SizePalette();
        _search.TextChanged += (_, _) => RefreshPalette(); RefreshPalette();
        middle.Controls.Add(paletteHost, 0, 0); middle.Controls.Add(_sequence, 1, 0); root.Controls.Add(middle, 0, 2);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(_status, 0, 0); footer.Controls.Add(_end, 1, 0); root.Controls.Add(footer, 0, 3);
        Controls.Add(root);
        _name.TextChanged += (_, _) => { if (!_binding) _draft.SetName(_name.Text); };
        _save.Click += async (_, _) => await SaveAsync();
        _try.Click += async (_, _) => { try { await _editor.RunDraftAsync(); } catch (Exception ex) { Note(ex.Message); } };
        _end.Click += (_, _) => _editor.EndBlockSelection();
        _sequence.Requested += CardAction; _sequence.PaletteDropped += AddPalette; _sequence.Note += Note;
        _noteTimer.Tick += (_, _) => { _noteTimer.Stop(); _note = ""; RefreshView(); };
        _draft.Changed += RefreshView; _editor.Presentation.Changed += RefreshView;
        FormClosing += (_, e) => {
            if (_bypassClosePrompt || e.CloseReason != CloseReason.UserClosing || !Visible || !_draft.Dirty || Program.PreviewOnly) return;
            var answer = ClosePromptOverride != null
                ? ClosePromptOverride()
                : MessageBox.Show(this, "Kaydedilmemiş değişiklikler var. Kapatmadan önce kaydetmek ister misin?", "Kaydedilmemiş değişiklikler", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.No) return;
            e.Cancel = true;
            if (answer != DialogResult.Yes) return;
            if (_draft.Target == null || _draft.Steps.Count == 0) { Note("Kaydedilecek hedef veya adım yok."); return; }
            BeginInvoke(async () => {
                await SaveAsync();
                if (!_draft.Dirty && !IsDisposed) { _bypassClosePrompt = true; Close(); }
            });
        };
        FormClosed += (_, _) => { _sequence.CancelDrag(); _editor.EndBlockSelection(); _editor.BlockEditorActive = false; };
        KeyPreview = true; KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { _sequence.CancelDrag(); _editor.EndBlockSelection(); e.Handled = true; } };
        RefreshView();
    }
    // Parametre penceresine kütüphane makroları (düzenlenen makro hariç; kendini çağırmasın) verilir.
    internal static List<(string Value, string Label)> MacroOptions(IEnumerable<(string Id, string Name)> macros, string selfId) => macros.Where(m => m.Id != selfId && !string.IsNullOrEmpty(m.Name)).Select(m => (m.Id, m.Name)).ToList();
    internal BlockFormEnvironment ParameterEnvironment() => new(MacroOptions(_service.Definitions.Select(d => (d.Id, d.Name)), _draft.Id));
    internal void SetPaletteSearch(string query) => _search.Text = query;
    internal void ToggleCategory(string category) { if (!CollapsedCategories.Add(category)) CollapsedCategories.Remove(category); RefreshPalette(); }
    private void SizePalette() {
        if(_sizingPalette||_palette.IsDisposed)return;_sizingPalette=true;_palette.SuspendLayout();
        try {
            int scale=Math.Max(1,DeviceDpi);
            foreach(Control c in _palette.Controls) {
                c.Width=Math.Max(100,_palette.ClientSize.Width-_palette.Padding.Horizontal-c.Margin.Horizontal-2);
                int measured=TextRenderer.MeasureText(c.Text,c.Font,new Size(Math.Max(1,c.Width-c.Padding.Horizontal-8),int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
                c.Height=Math.Max((c.Name.StartsWith("blockPalette_",StringComparison.Ordinal)?40:32)*scale/96,measured+c.Padding.Vertical+16);
            }
        } finally {_palette.ResumeLayout();_sizingPalette=false;}
    }
    private void RefreshPalette() {
        _palette.SuspendLayout(); foreach(Control c in _palette.Controls.Cast<Control>().ToArray()) c.Dispose();
        foreach(var group in MacroBlockCatalog.Search(_search.Text).GroupBy(s => s.Category)) {
            string category=group.Key; bool collapsed=_search.Text.Length==0 && CollapsedCategories.Contains(category);
            var heading=new Button { Text=(collapsed ? "▸ " : "▾ ")+category, AccessibleName=category, Size=new(220,32), AutoSize=false, AutoEllipsis=false, Padding=new(6,4,6,4), Margin=new(0,0,0,4), FlatStyle=FlatStyle.Flat, ForeColor=UiTheme.Muted, TextAlign=ContentAlignment.MiddleLeft };
            heading.FlatAppearance.BorderSize=0;heading.Click+=(_,_)=>ToggleCategory(category);_palette.Controls.Add(heading);
            if(collapsed)continue;
            foreach(var spec in group) {
                var captured=spec;
                var button=new Button { Name="blockPalette_"+(spec.Command.Length>0?spec.Command:spec.Kind.ToString()), Text=spec.Icon+"  "+spec.Title, AccessibleName=spec.Title, Size=new(220,40),AutoSize=false,AutoEllipsis=false,UseCompatibleTextRendering=false,Padding=new(8,6,8,6),TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat,BackColor=UiTheme.CardBg,ForeColor=UiTheme.Text,Margin=new(0,0,0,4) };
                button.FlatAppearance.BorderColor=UiTheme.Border;
                button.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)_sequence.BeginPaletteDrag(captured,button.PointToScreen(e.Location));};
                button.KeyDown+=(_,e)=>{if(e.KeyCode is Keys.Enter or Keys.Space){e.SuppressKeyPress=true;AddPalette(captured,_draft.SelectedIndex<0?_draft.Steps.Count:_draft.SelectedIndex+1);}};
                _palette.Controls.Add(button);
            }
        }
        var examples=MacroBlockExamples.All.Where(e=>_search.Text.Length==0||MacroBlockCatalog.SearchText(e.Title+" Örnekler",_search.Text)).ToArray();
        if(examples.Length>0) {
            _palette.Controls.Add(new Label {Name="blockExamplesHeading",Text="Örnekler",ForeColor=UiTheme.Muted,Margin=new(0,8,0,4),Padding=new(6,4,6,4)});
            foreach(var example in examples) {
                var captured=example;var button=new Button{Name="blockExample_"+example.Id,AccessibleName=example.Title,Text=example.Title,TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat,BackColor=UiTheme.CardBg,ForeColor=UiTheme.Text,AutoSize=false,AutoEllipsis=false,Padding=new(8,6,8,6),Margin=new(0,0,0,4)};
                button.Click+=(_,_)=>AddExample(captured.Id);_palette.Controls.Add(button);
            }
        }
        SizePalette(); _palette.ResumeLayout(); _palette.AutoScrollPosition=Point.Empty; _palette.PerformLayout();
    }
    internal void AddExample(string id) {
        try {
            _editor.EndBlockSelection();
            MacroBlockExamples.Insert(_draft,id,_draft.SelectedIndex<0?_draft.Steps.Count:_draft.SelectedIndex+1);
            Note(id=="edge"?"Edge: ilk iki adımı dene, ardından AltGr ile Şimdi temizle öğesini seç.":id=="meeting"?"Örnek eklendi; Teams penceresini makronun hedefi yap (öne getirilen pencere hedef penceredir).":"Örnek eklendi; yolları ve değerleri düzenleyebilirsin.");
        } catch(Exception ex){Note(ex.Message);}
    }
    internal void StartSelection() { _editor.BlockEditorActive = true; _editor.BeginBlockSelection(_draft.Steps.Count); }
    private void RefreshView()
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired) { BeginInvoke((Action)RefreshView); return; }
        _binding = true;
        try {
            if (_name.Text != _draft.Name) _name.Text = _draft.Name;
            _dirty.Text = _draft.Dirty || MacroBlockQuestions.NeedsFirstSave(_service, _draft) ? "● Kaydedilmedi" : "✓ Kaydedildi";
            for (int i = 0; i < 5; i++) _pills[i].Text = MacroBlockQuestions.All[i].ShortTitle + ": " + (i == 4 ? _gestures() : MacroBlockQuestions.Value(_draft, i) ? "Evet" : "Hayır");
            _end.Visible = _editor.Presentation.Selecting;
            _status.Text = _note.Length > 0 ? _note : _end.Visible && _editor.VisualSelecting ? AltGrWindowPicker.VisualHint : _end.Visible ? "Seçim açık · AltGr+tık adım ekler · Esc bitirir" : _editor.Presentation.Message;
            _save.Enabled = !_saving && _draft.Target != null && _draft.Steps.Count > 0;
            _try.Enabled = !_saving && _draft.Ready && !_service.IsBusy;
            _sequence.Sync();
        } finally { _binding = false; }
    }
    private void Note(string message) { _note = message; _noteTimer.Stop(); _noteTimer.Start(); RefreshView(); }
    private bool AskSetting(int index)
    {
        using var question = new BlockQuestionForm(index, MacroBlockQuestions.Value(_draft, index), _draft.LaunchArguments, _draft.LaunchTimeoutMs);
        if (question.ShowDialog(this) != DialogResult.OK) return false;
        MacroBlockQuestions.Apply(_draft, index, question.Answer, question.Arguments, question.TimeoutMs); return true;
    }
    internal async Task SaveAsync()
    {
        if (_saving || _draft.Target == null || _draft.Steps.Count == 0) return;
        _saving = true; RefreshView();
        try {
            _editor.EndBlockSelection();
            await _editor.SaveDraftAsync();
        } finally { _saving = false; RefreshView(); }
    }
    private void BindAndClose()
    {
        if (_draft.Dirty || _service.FindDefinition(_draft.Id) == null) { Note("Önce makroyu kaydedin."); return; }
        _bind(); _bypassClosePrompt = true; Close();
    }
    private async void AddPalette(BlockSpec spec, int insertion)
    {
        try {
            _editor.BlockEditorActive = true;
            if (WindowsVisual.Kind(spec.Kind)) { _editor.BeginVisualSelection(insertion); return; }
            if (spec.Kind == WindowsStepKind.Unsupported) { _editor.BeginBlockSelection(insertion); return; }
            if (spec.Kind == WindowsStepKind.WaitForNewWindow) { _editor.BeginBlockNewWindow(); return; }
            if(spec.Kind == WindowsStepKind.SendShortcut) _editor.EndBlockSelection();
            _draft.Select(Math.Min(insertion - 1, _draft.Steps.Count - 1));
            var step = MacroBlockCatalog.Create(_draft, spec);
            if (MacroBlockCatalog.HasParameters(step)) {
                using var parameters = new BlockParameterForm(step, draft: _draft, insertion: insertion, environment: ParameterEnvironment());
                if (parameters.ShowDialog(this) != DialogResult.OK) return;
                step = parameters.Result;
            }
            if(step.Kind == WindowsStepKind.IfBegin) _draft.InsertIfGroup(step, insertion); else if(step.Kind is WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin) _draft.InsertLoopGroup(step, insertion); else _draft.InsertPalette(step, insertion);
            bool autoBrought = MacroBlockQuestions.NeedsForegroundStep(step.Kind) && !_draft.BringToFrontBeforeRun;
            if (autoBrought) _draft.SetBringToFront(true);
            if(step.Kind == WindowsStepKind.ContextMenu) {
                Note("Sağ tıkla → şimdi menüden seç"); await _editor.RunBlockStepAsync();
                if(_editor.LastBlockVerified) _editor.BeginBlockSelection(insertion+1);
            }
            else if (autoBrought) Note("Bu adım ön plan istediği için 'Öne getir' otomatik açıldı (Ayarlar'dan değiştirilebilir).");
        } catch (Exception ex) { Note(ex.Message); }
    }
    internal async void CardAction(int index, string action, WindowsStepKind? kind)
    {
        if (index < 0 || index >= _draft.Steps.Count) return; _draft.Select(index);
        try {
            switch (action) {
                case "rerecord": _editor.BeginVisualSelection(index, index); break;
                case "toggleRelaxedVisual":
                    if (_draft.Selected is { Visual: { } vis } vs)
                        _draft.UpdateSelected(vs with { Visual = vis with { RelaxedVisual = !vis.RelaxedVisual } });
                    break;
                case "fold": _sequence.ToggleGroup(index); break;
                case "rename":
                    using (var rename=new Form { Text="Değer adı",Size=new(320,160),StartPosition=FormStartPosition.CenterParent,BackColor=UiTheme.Back,ForeColor=UiTheme.Text }) {
                        var name=new TextBox{Text=_draft.Selected!.Output,Dock=DockStyle.Top,AccessibleName="Değer adı"};var ok=UiTheme.Primary("Tamam");ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;rename.Controls.Add(name);rename.Controls.Add(ok);rename.AcceptButton=ok;
                        if(rename.ShowDialog(this)==DialogResult.OK)_draft.RenameOutput(index,name.Text ?? "");
                    } break;
                case "delete": _draft.RemoveBlock(index); break;
                case "skip": _draft.SetSkip(!_draft.Selected!.Skip); break;
                case "locate": await _editor.LocateSelectedAsync(); break;
                case "try":
                    if (_draft.Selected!.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(_draft.Selected.Text,out var scriptTrial,out _) && scriptTrial.Id == "script.powershell") {
                        await _editor.RunBlockStepAsync();if(_editor.LastBlockOutput is {} preview)_sequence.SetTrialOutput(index,preview);break;
                    }
                    if(_draft.Selected!.Kind == WindowsStepKind.ContextMenu) {
                        await _editor.RunBlockStepAsync();if(_editor.LastBlockVerified)_editor.BeginBlockSelection(index+1);break;
                    }
                    if (MacroFlow.Marker(_draft.Selected!.Kind) || SystemCommandCall.TryParse(_draft.Selected.Text, out var sectionTrial, out _) && sectionTrial.Id == "window.arrange" || !string.IsNullOrEmpty(_draft.Selected.Output) || MacroValues.Texts(AutomationMapping.Step(_draft.Selected)).Any(t => MacroValues.References(t).Any())) await _editor.RunDraftAsync();
                    else await _editor.RunBlockStepAsync(); break;
                case "up": _draft.Select(Math.Max(0, index - 1)); _sequence.Cards[_draft.SelectedIndex].Focus(); break;
                case "down": _draft.Select(Math.Min(_draft.Steps.Count - 1, index + 1)); _sequence.Cards[_draft.SelectedIndex].Focus(); break;
                case "moveUp": if (!_draft.MoveBlock(index, index - 1)) Note(WindowsDraft.RecordedOrderNote); break;
                case "moveDown": if (!_draft.MoveBlock(index, index + 2)) Note(WindowsDraft.RecordedOrderNote); break;
                case "kind": if (kind.HasValue) _draft.SetKind(kind.Value); break;
                case "repeat":
                case "edit":
                    var step = _draft.Selected!;
                    if(step.Kind==WindowsStepKind.SendShortcut)_editor.EndBlockSelection();
                    if (action == "repeat" || MacroBlockCatalog.HasParameters(step)) {
                        using var parameters = new BlockParameterForm(step, action == "repeat", _draft, index, ParameterEnvironment());
                        if (parameters.ShowDialog(this) == DialogResult.OK) _draft.UpdateSelected(parameters.Result);
                    } else { _bypassClosePrompt = true; Close(); _detailed(); }
                    break;
            }
        } catch (Exception ex) { Note(ex.Message); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _draft.Changed -= RefreshView; _editor.Presentation.Changed -= RefreshView; _tips.Dispose(); _more.Dispose(); _noteTimer.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class BlockHelpButton : Button
{
    internal BlockHelpButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = UiTheme.Back; ForeColor = UiTheme.Muted; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int diameter = Math.Min(Width, Height) - 2;
        if (diameter <= 0) return;
        var r = new Rectangle((Width - diameter) / 2, (Height - diameter) / 2, diameter, diameter);
        using var pen = new Pen(UiTheme.Muted); e.Graphics.DrawEllipse(pen, r);
        TextRenderer.DrawText(e.Graphics, "?", Font, r, UiTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
internal sealed class BlockBindQuestion : Form
{
    internal BlockBindQuestion()
    {
        Text = "Jest bağla"; ClientSize = new Size(570, 180); Font = UiTheme.Body; BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; StartPosition = FormStartPosition.CenterParent;
        var title = new Label { Text = "Şimdi bir jest bağlamak ister misin?", Dock = DockStyle.Top, Height = 70, TextAlign = ContentAlignment.MiddleCenter, Font = UiTheme.Section };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(90, 8, 0, 0) };
        var bind = UiTheme.Primary("Jest bağla"); bind.DialogResult = DialogResult.Yes;
        var later = UiTheme.Secondary("Sonra"); later.DialogResult = DialogResult.No;
        buttons.Controls.AddRange(new Control[] { bind, later }); Controls.Add(buttons); Controls.Add(title); AcceptButton = later; CancelButton = later;
    }
}
