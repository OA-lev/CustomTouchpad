using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
namespace CustomTouchpad;

internal sealed class MacroValueChip : Control
{
    internal MacroValueChip() { DoubleBuffered = true; TabStop = true; Cursor = Cursors.Hand; BackColor = UiTheme.CardBg; ForeColor = UiTheme.Text; }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; var r = ClientRectangle; r.Inflate(-1,-1);
        if (r.Width < 4 || r.Height < 4) return;
        using var path = MacroBlockCard.Round(r, Height/2); using var fill = new SolidBrush(Color.FromArgb(57,73,102));
        e.Graphics.FillPath(fill,path); using var pen = new Pen(Color.FromArgb(108,159,230));e.Graphics.DrawPath(pen,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,r,UiTheme.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
    protected override void OnKeyDown(KeyEventArgs e) { if(e.KeyCode is Keys.Enter or Keys.Space) { OnClick(EventArgs.Empty); e.SuppressKeyPress=true; } base.OnKeyDown(e); }
}
internal sealed class MacroValueInput : UserControl
{
    private readonly RichTextBox _text = new() { BorderStyle=BorderStyle.FixedSingle, Dock=DockStyle.Fill, DetectUrls=false, Multiline=true, MaxLength=16384, BackColor=UiTheme.CardBg, ForeColor=UiTheme.Text };
    private readonly Button _plus = UiTheme.Secondary("＋ değer", "blockInsertValue");
    private readonly IReadOnlyList<string> _values;
    private readonly List<MacroValueChip> _chips = new();
    private bool _rendering;
    internal RichTextBox Editor => _text;
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => _text?.Text ?? base.Text; set { if(_text==null)base.Text=value;else _text.Text=value; } }
    internal MacroValueInput(string text,IReadOnlyList<string> values) {
        _values=values; Height=80; MinimumSize=new(130,60); Font=UiTheme.Body;
        _plus.Dock=DockStyle.Right; _plus.Width=90; Controls.Add(_text); Controls.Add(_plus);
        _plus.Click+=(_,_)=> {
            var menu=BuildValueMenu();
            ShowMenu(menu,_plus);
        };
        _text.TextChanged+=(_,_)=> { LayoutChips();OnTextChanged(EventArgs.Empty); };
        _text.VScroll+=(_,_)=>LayoutChips(); _text.SizeChanged+=(_,_)=>LayoutChips(); _text.HandleCreated+=(_,_)=>LayoutChips();
        Text=text;
    }
    // Menü kapanırken öğe tıklaması (ItemClicked/Click) Closed olayından sonra işlenir; menüyü Closed içinde atmak
    // "Cannot access a disposed object: ContextMenuStrip" hatasına yol açar. Atım, ileti döngüsüne ertelenir.
    internal static void DisposeWhenClosed(ContextMenuStrip menu,Control owner,Action<Action>? defer=null)
        => menu.Closed+=(_,_)=> {
            void Dispose()=>menu.Dispose();
            if(defer!=null)defer(Dispose);
            else if(owner.IsHandleCreated&&!owner.IsDisposed)owner.BeginInvoke(Dispose);
            else Dispose();
        };
    internal static void ShowMenu(ContextMenuStrip menu,Control anchor){DisposeWhenClosed(menu,anchor);menu.Show(anchor,new Point(0,anchor.Height));}
    // Hazır sistem değerleri (pil, şarjda, ağ, öndeki) menüde "Sistem" alt başlığı altında ayrı durur.
    internal ContextMenuStrip BuildValueMenu() {
        var menu=new ContextMenuStrip();
        foreach(string name in _values.Where(n=>!MacroBlock5.SystemValues.Contains(n))) { string captured=name; menu.Items.Add(name,null,(_,_)=>InsertValue(captured)); }
        var system=_values.Where(n=>MacroBlock5.SystemValues.Contains(n)).ToArray();
        if(system.Length>0) {
            if(menu.Items.Count>0)menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel("System"){Name="valueMenuSystem",ForeColor=UiTheme.Muted,Font=new Font(UiTheme.Body,FontStyle.Bold)});
            foreach(string name in system) { string captured=name; menu.Items.Add(name,null,(_,_)=>InsertValue(captured)); }
        }
        return menu;
    }
    internal void InsertValue(string name) { if(!_values.Contains(name))throw new InvalidOperationException("Değer bu noktada kullanılamaz."); _text.SelectedText="{{"+name+"}}";_text.Focus(); }
    private void LayoutChips() {
        if(_rendering||!_text.IsHandleCreated)return;_rendering=true;
        try {
            foreach(var c in _chips)c.Dispose();_chips.Clear();
            foreach(Match m in Regex.Matches(_text.Text,@"(?<!\{)\{\{([^{}]+)\}\}")) {
                var start=_text.GetPositionFromCharIndex(m.Index);var end=_text.GetPositionFromCharIndex(m.Index+m.Length);
                if(start.Y<0||start.Y>=_text.ClientSize.Height)continue;
                int width=end.Y==start.Y?Math.Max(35,end.X-start.X):90;
                var chip=new MacroValueChip {Text=m.Groups[1].Value,AccessibleName=m.Groups[1].Value+" değeri",Name="valueChip_"+m.Groups[1].Value,Font=_text.Font,Bounds=new(start.X,start.Y,width,_text.Font.Height+3)};
                int position=m.Index+m.Length;chip.Click+=(_,_)=>{_text.SelectionStart=position;_text.SelectionLength=0;_text.Focus();};
                _text.Controls.Add(chip);chip.BringToFront();_chips.Add(chip);
            }
        } finally {_rendering=false;}
    }
}
internal sealed class MacroPathInput : UserControl
{
    private readonly TextBox _path=new(){Dock=DockStyle.Fill};
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text {get=>_path?.Text??base.Text;set{if(_path==null)base.Text=value;else _path.Text=value;}}
    internal MacroPathInput(string value,bool executable) {
        Height=36;var select=UiTheme.Secondary("Seç…","blockSelectPath");select.Dock=DockStyle.Right;select.Width=88;
        Controls.Add(_path);Controls.Add(select);Text=value;
        select.Click+=(_,_)=>{
            using FileDialog dialog=executable?new OpenFileDialog{Filter="Uygulama (*.exe)|*.exe",CheckFileExists=true}:new SaveFileDialog{Filter="Not dosyası (*.txt;*.md)|*.txt;*.md",OverwritePrompt=false,AddExtension=true,DefaultExt="md"};
            if(dialog.ShowDialog(FindForm())==DialogResult.OK)Text=dialog.FileName;
        };
    }
}
internal sealed class ShortcutCaptureBox : TextBox
{
    private readonly string _original;
    internal ShortcutCaptureBox(string text) { _original=text;Text=text;ReadOnly=true;AccessibleName="Kısayolu yakala"; }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData) {
        if(!Focused)return base.ProcessCmdKey(ref msg,keyData);
        if((msg.LParam.ToInt64()&(1L<<30))!=0)return true;
        Keys key=keyData&Keys.KeyCode;
        if(key==Keys.Escape){Text=_original;return true;}
        if(key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LControlKey or Keys.RControlKey or Keys.LShiftKey or Keys.RShiftKey or Keys.LMenu or Keys.RMenu)return true;
        var parts=new List<string>();if(keyData.HasFlag(Keys.Control))parts.Add("Ctrl");if(keyData.HasFlag(Keys.Alt))parts.Add("Alt");if(keyData.HasFlag(Keys.Shift))parts.Add("Shift");parts.Add(key.ToString());
        string captured=string.Join(" + ",parts);if(TargetShortcut.TryParse(captured,out _,out _))Text=captured;return true;
    }
}
internal sealed class MacroDragGhost : Form
{
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x00000020;p.ExStyle|=0x80;return p;}}
    internal MacroDragGhost(BlockSpec spec) {
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;Opacity=.85;StartPosition=FormStartPosition.Manual;Size=new(230,48);BackColor=UiTheme.CardBg;ForeColor=UiTheme.Text;Font=UiTheme.Body;
        Controls.Add(new Label{Text=spec.Icon+"  "+spec.Title,Dock=DockStyle.Fill,Padding=new(12,8,4,4),BorderStyle=BorderStyle.FixedSingle});
    }
    internal void Follow(Point screen)=>Location=new(screen.X+14,screen.Y+12);
}

internal sealed class MacroScriptInput : UserControl
{
    internal RichTextBox Editor { get; } = new() { Dock=DockStyle.Fill, Multiline=true, AcceptsTab=true, WordWrap=false, DetectUrls=false, MaxLength=100000, Font=new Font("Consolas",10), BackColor=UiTheme.CardBg, ForeColor=UiTheme.Text };
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get=>Editor?.Text??base.Text; set {if(Editor==null)base.Text=value;else Editor.Text=value;} }
    internal MacroScriptInput(string text,IReadOnlyList<string> values) {
        Height=240;MinimumSize=new(160,160);var plus=UiTheme.Secondary("＋ değer","blockScriptValue");plus.Dock=DockStyle.Bottom;
        Controls.Add(Editor);Controls.Add(plus);Text=text;
        plus.Click+=(_,_)=>{
            var menu=new ContextMenuStrip();foreach(string name in values.Where(n=>!MacroBlock5.SystemValues.Contains(n))){string captured=name;menu.Items.Add(name,null,(_,_)=>Editor.SelectedText=System.Text.RegularExpressions.Regex.IsMatch(captured,@"^[\p{L}_][\p{L}\p{Nd}_]*$")&&captured!="N"?"$"+captured:"$N['"+captured.Replace("'","''")+"']");}
            MacroValueInput.ShowMenu(menu,plus);
        };
    }
}
internal sealed class MacroFilePathInput : UserControl
{
    private readonly MacroValueInput _value;
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get=>_value?.Text??base.Text;set{if(_value==null)base.Text=value;else _value.Text=value;} }
    internal MacroFilePathInput(string text,IReadOnlyList<string> values,string kind) {
        Height=104;MinimumSize=new(130,100);_value=new MacroValueInput(text,values){Dock=DockStyle.Fill};
        var select=UiTheme.Secondary("Seç…","blockSelectFilePath");select.Dock=DockStyle.Bottom;select.AutoSize=false;select.Height=36;Controls.Add(_value);Controls.Add(select);
        select.Click+=(_,_)=>{
            if(kind=="folder"){using var folder=new FolderBrowserDialog();if(folder.ShowDialog(FindForm())==DialogResult.OK)Text=folder.SelectedPath;}
            else {using var file=new OpenFileDialog{CheckFileExists=true,Filter=kind=="exe"?"Uygulama (*.exe)|*.exe":"Tüm dosyalar (*.*)|*.*"};if(file.ShowDialog(FindForm())==DialogResult.OK)Text=file.FileName;}
        };
    }
}

internal sealed class MacroSectionInput : UserControl
{
    private readonly ComboBox _combo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly List<(string Value, string Label)> _options;
    internal MacroSectionInput(string value, IReadOnlyList<(string Value, string Label)> options) {
        _options = options.ToList(); Height = 32;
        foreach (var option in _options) _combo.Items.Add(option.Label);
        _combo.SelectedIndex = _options.FindIndex(o => o.Value == value);
        Controls.Add(_combo);
    }
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => _combo != null && _combo.SelectedIndex >= 0 ? _options[_combo.SelectedIndex].Value : ""; set { } }
    internal string Label => _combo.SelectedIndex >= 0 ? _options[_combo.SelectedIndex].Label : "";
}

internal sealed class MacroWindowInput : UserControl
{
    private readonly RadioButton _hidden=new(){Text="gizli",AutoSize=true,Checked=true};
    private readonly RadioButton _visible=new(){Text="görünür",AutoSize=true};
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text {get=>_visible?.Checked==true?"görünür":"gizli";set{if(_visible!=null){_visible.Checked=value=="görünür";_hidden.Checked=!_visible.Checked;}}}
    internal MacroWindowInput(string value) {
        Height=36;BackColor=UiTheme.Back;ForeColor=UiTheme.Text;var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,BackColor=UiTheme.Back};flow.Controls.AddRange(new Control[]{_hidden,_visible});Controls.Add(flow);Text=value;
    }
}

// Ses çıkışı aygıtı: o anki aygıtlardan seçilir (tam ad saklanır); kayıtlı ad listede yoksa yine de gösterilir.
internal sealed class MacroDeviceInput : UserControl
{
    private readonly ComboBox _combo = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Name = "blockDeviceList", AccessibleName = "Aygıt" };
    private readonly Func<IReadOnlyList<string>> _devices;
    internal MacroDeviceInput(string value, Func<IReadOnlyList<string>> devices) {
        _devices = devices; Height = 36;
        var refresh = UiTheme.Secondary("Seç…", "blockDeviceRefresh"); refresh.Dock = DockStyle.Right; refresh.Width = 88;
        Controls.Add(_combo); Controls.Add(refresh);
        FillDevices(value); refresh.Click += (_, _) => { string keep = _combo.Text; FillDevices(keep); _combo.DroppedDown = true; };
    }
    private void FillDevices(string value) {
        _combo.Items.Clear();
        try { foreach (string name in _devices()) _combo.Items.Add(name); } catch (Exception) { }
        if (value.Length > 0 && !_combo.Items.Contains(value)) _combo.Items.Add(value);
        _combo.Text = value; if (value.Length > 0) _combo.SelectedItem = value;
    }
    internal IReadOnlyList<string> Items => _combo.Items.Cast<string>().ToArray();
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => _combo?.Text ?? base.Text; set { if (_combo == null) base.Text = value; else _combo.Text = value; } }
}

// Çalışma alanı: o anki görünür pencerelerden işaretlenenler, konum ve boyutlarıyla birlikte saklanır.
internal sealed class MacroLayoutInput : UserControl
{
    private readonly CheckedListBox _list = new() { Dock = DockStyle.Fill, CheckOnClick = true, Name = "blockLayoutList", AccessibleName = "Yerleşime eklenecek pencereler", IntegralHeight = false, BackColor = UiTheme.CardBg, ForeColor = UiTheme.Text, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _hint = new() { Dock = DockStyle.Top, AutoSize = false, Height = 38, ForeColor = UiTheme.Muted, Text = "Saklanacak pencereleri işaretle; konum ve boyut o anki hâliyle kaydedilir." };
    private readonly IWorkspace _workspace; private readonly IWindowPlacement _placement; private readonly IReadOnlyList<string> _preselect;
    private readonly string _stored; private List<WorkWindow> _windows = new();
    internal MacroLayoutInput(string value, IWorkspace workspace, IWindowPlacement placement, IEnumerable<string> preselectExes) {
        _workspace = workspace; _placement = placement; _stored = value; Height = 190; MinimumSize = new(160, 150);
        _preselect = preselectExes.ToList();
        var refresh = UiTheme.Secondary("Listeyi yenile", "blockLayoutRefresh"); refresh.Dock = DockStyle.Bottom; refresh.AutoSize = false; refresh.Height = 30;
        Controls.Add(_list); Controls.Add(_hint); Controls.Add(refresh);
        refresh.Click += (_, _) => Reload(true);
        Reload(false);
    }
    internal IReadOnlyList<WorkWindow> Windows => _windows;
    internal CheckedListBox List => _list;
    private void Reload(bool keepChecked) {
        var keep = keepChecked ? CheckedWindows().Select(w => w.Handle).ToHashSet() : new HashSet<long>();
        var saved = new List<string>(); if (_stored.Length > 0) { try { saved = MacroBlock5C.ParseEntries(_stored).Select(e => e.exe).ToList(); } catch (InvalidDataException) { } }
        try { _windows = _workspace.VisibleWindows().Where(w => w.ProcessId != _workspace.OwnProcessId).ToList(); } catch (Exception) { _windows = new(); }
        _list.Items.Clear();
        foreach (var window in _windows) {
            bool check = keepChecked ? keep.Contains(window.Handle) : _stored.Length > 0 ? false : _preselect.Any(e => e.Equals(window.ExePath, StringComparison.OrdinalIgnoreCase));
            _list.Items.Add(Path.GetFileNameWithoutExtension(window.ExePath) + " — " + window.Title, check);
        }
        _hint.Text = _stored.Length > 0 && !keepChecked ? $"Kayıtlı yerleşim: {saved.Count} pencere. Yeniden kaydetmek için pencereleri işaretle; işaretlemezsen kayıt korunur." : "Saklanacak pencereleri işaretle; konum ve boyut o anki hâliyle kaydedilir.";
    }
    internal IReadOnlyList<WorkWindow> CheckedWindows() { var list = new List<WorkWindow>(); foreach (int i in _list.CheckedIndices) if (i < _windows.Count) list.Add(_windows[i]); return list; }
    // İşaretli pencere varsa şimdi yakalanır (hata fırlatabilir; pencere formu mesajı gösterir); yoksa kayıtlı değer korunur.
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text {
        get { if (_list == null) return base.Text; var chosen = CheckedWindows(); return chosen.Count == 0 ? _stored : MacroBlock5C.EntriesJson(MacroBlock5C.CaptureAll(_workspace, _placement, chosen)); }
        set { }
    }
}
