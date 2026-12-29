using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class MacroBlockCard : Control
{
    internal WindowsMacroStep Step { get; private set; }
    internal string? TrialOutput { get; set; }
    internal int ExtraHeight => TrialOutput != null ? 90 : 0;
    internal int Index { get; set; }
    internal bool Selected { get; set; }
    internal bool Collapsed { get; set; }
    internal bool FlowHidden { get; set; }
    // Bir döngünün içinde mi (aç-kapa / tek seferlik adımlara sarı not için).
    internal bool InLoop { get; set; }
    internal bool LoopNote => InLoop && MacroBlock4B.RepeatsEachRound(Step);
    internal event Action<MacroBlockCard, MouseEventArgs>? Pressed;
    internal event Action<int, string, WindowsStepKind?>? Requested;
    private readonly MacroValueChip _output = new();
    private Bitmap? _visualPreview;
    private string? _visualPng;
    private readonly ContextMenuStrip _menu = new();
    internal MacroBlockCard(WindowsMacroStep step, int index)
    {
        Step = step; Index = index; TabStop = true; DoubleBuffered = true; ResizeRedraw = true;
        SetStyle(ControlStyles.Selectable, true); Font = new Font("Segoe UI", 10.5f);
        Controls.Add(_output); _output.Click += (_,_) => Requested?.Invoke(Index,"rename",null);
        ContextMenuStrip = _menu; _menu.Opening += (_, _) => BuildMenu(); UpdateStep(step);
    }
    internal void UpdateStep(WindowsMacroStep step)
    {
        if(Step!=step)TrialOutput=null;
        if (_visualPng != step.Visual?.Patch.Png) {
            _visualPng = step.Visual?.Patch.Png; _visualPreview?.Dispose(); _visualPreview = null;
            try { if (_visualPng != null) { using var stream = new MemoryStream(Convert.FromBase64String(_visualPng)); using var original = new Bitmap(stream); _visualPreview = new Bitmap(original); } } catch { }
        }
        Step = step; _output.Visible = !string.IsNullOrEmpty(step.Output); _output.Text = "→ " + step.Output; _output.AccessibleName = step.Output + " değeri"; _output.Name = "blockOutput_" + step.Output;
        _output.SetBounds(Math.Max(0,Width-Px(150)),Height-Px(25),Px(138),Px(22));
        AccessibleName = MacroBlockCatalog.Text(step); AccessibleRole = AccessibleRole.ListItem; Invalidate();
    }
    private int Px(int n) => Math.Max(1, (int)Math.Round(n * DeviceDpi / 96.0));
    private Rectangle Badge => new(Width - Px(56), Px(6), Px(46), Px(26));
    private Rectangle Parameter => new(Math.Max(Px(150), Width / 2), Px(8), Math.Max(Px(60), Width / 2 - Px(78)), Px(28));
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if(_output!=null)_output.SetBounds(Math.Max(0,Width-Px(150)),Height-Px(25),Px(138),Px(22)); }
    internal static GraphicsPath Round(Rectangle r, int radius)
    {
        var path = new GraphicsPath(); int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = ClientRectangle; r.Inflate(-1, -1); if (r.Width < 20 || r.Height < 20) return;
        using var path = Round(r, Px(8)); using var fill = new SolidBrush(Step.Skip ? UiTheme.Back : UiTheme.CardBg);
        g.FillPath(fill, path); using var border = new Pen(Selected ? UiTheme.Accent : UiTheme.Border, Px(Selected ? 2 : 1)); g.DrawPath(border, path);
        if (Step.Kind is WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd) {
            // Döngü / süre grubunun alt şeridi: içine bırakmak için görünür kalır.
            TextRenderer.DrawText(g, (Step.Kind == WindowsStepKind.LoopEnd ? "↻ " : "⏱ ") + MacroBlockCatalog.Text(Step), UiTheme.Small, new Rectangle(Px(12), 0, Math.Max(1, Width - Px(24)), Height), UiTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return;
        }
        using var stripe = new SolidBrush(MacroBlockCatalog.LoopGroup(Step.Kind) ? MacroBlockCatalog.GroupLight : MacroBlockCatalog.ColorFor(Step)); g.FillRectangle(stripe, Px(4), Px(9), Px(4), Height - Px(18));
        Color foreground = Step.Skip ? UiTheme.Muted : UiTheme.Text;
        if(StepRepetition.Error(Step.Kind,Step.Repeatable,Step.Repeat,Step.Text) is { } repeatError) {
            TextRenderer.DrawText(g,repeatError,Font,new Rectangle(Px(42),Height-Px(22),Width-Px(48),Px(20)),UiTheme.DangerColor,TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Step.Kind==WindowsStepKind.IfBegin ? Collapsed?"▸":"▾" : Step.Kind==WindowsStepKind.LoopBegin ? Collapsed?"▸":"↻" : Step.Kind==WindowsStepKind.TimeLimitBegin ? Collapsed?"▸":"⏱" : MacroBlockCatalog.Icon(Step), Font, new Rectangle(Px(15), 0, Px(25), Height), foreground, flags);
        if (LoopNote) TextRenderer.DrawText(g, "Döngüde her turda yeniden yapılır", UiTheme.Small, new Rectangle(Px(42), Height - Px(24), Math.Max(1, Width - Px(200)), Px(20)), Color.FromArgb(232, 182, 60), TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        bool parameter = MacroBlockCatalog.HasParameters(Step);
        int textRight = parameter ? Parameter.Left - Px(8) : Width - Px(65);
        bool script = Step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(Step.Text,out var scriptCall,out _) && scriptCall.Id == "script.powershell";
        bool immediate = Step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(Step.Text,out var powerCall,out _) && powerCall.Id == "power.shutdown" && powerCall.Args.GetValueOrDefault("action") is "kapat" or "yeniden başlat" && (!int.TryParse(powerCall.Args.GetValueOrDefault("delayMin"),out int delay)||delay==0);
        bool visual = WindowsVisual.Kind(Step.Kind);
        int titleX = visual ? Px(88) : Px(43);
        TextRenderer.DrawText(g, MacroBlockCatalog.Text(Step), Font, new Rectangle(titleX, 0, Math.Max(1, textRight - titleX), visual || script || immediate || TrialOutput != null || Step.Palette && Step.Kind==WindowsStepKind.SendShortcut && Step.SupportReason.Length>0 ? Px(38) : Height), foreground, flags);
        if (visual) {
            var preview = new Rectangle(Px(43), Px(8), Px(32), Px(32));
            if (_visualPreview != null) g.DrawImage(_visualPreview, preview);
            if (Step.Kind == WindowsStepKind.PointDrag && Step.Visual is { Points.Length: > 1 } v) {
                using var line = new Pen(Color.Orange, Px(2));
                var points = v.Points.Select(p => new PointF(preview.X + (float)p[0] * preview.Width, preview.Y + (float)p[1] * preview.Height)).ToArray();
                g.DrawLines(line, points);
            }
            TextRenderer.DrawText(g, "Bu adım pencereyi öne getirir ve fareyi kısa süre kullanır", UiTheme.Small,
                new Rectangle(Px(43), Px(44), Width - Px(55), Px(32)), UiTheme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
        if (immediate) {
            using var red = new SolidBrush(UiTheme.DangerColor); g.FillRectangle(red,Px(10),Px(42),Width-Px(20),Px(26));
            TextRenderer.DrawText(g,"Hemen kapatır; kaydedilmemiş işler kaybolabilir",UiTheme.Small,new Rectangle(Px(16),Px(44),Width-Px(32),Px(23)),Color.White,flags);
        }
        if(Step.Palette && Step.Kind==WindowsStepKind.SendShortcut && Step.SupportReason.Length>0) TextRenderer.DrawText(g,Step.SupportReason,UiTheme.Small,new Rectangle(Px(42),Px(44),Width-Px(55),Px(32)),UiTheme.Muted,TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        if (TrialOutput != null) TextRenderer.DrawText(g,TrialOutput,UiTheme.Small,new Rectangle(Px(42),Px(76),Width-Px(60),Px(70)),UiTheme.Muted,TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        if (parameter) {
            using var pill = Step.Kind == WindowsStepKind.IfBegin ? new GraphicsPath() : Round(Parameter, Px(12));
            if(Step.Kind==WindowsStepKind.IfBegin) { var q=Parameter;int tip=Px(12);pill.AddPolygon(new[]{new Point(q.X+tip,q.Y),new(q.Right-tip,q.Y),new(q.Right,q.Y+q.Height/2),new(q.Right-tip,q.Bottom),new(q.X+tip,q.Bottom),new(q.X,q.Y+q.Height/2)}); }
            using var pf = new SolidBrush(Color.FromArgb(30, 30, 30)); g.FillPath(pf, pill);
            using var pp = new Pen(UiTheme.Muted); g.DrawPath(pp, pill);
            var inner = Parameter; inner.Inflate(-Px(10), 0);
            string parameterText=MacroBlockCatalog.ParameterText(Step);
            var token=System.Text.RegularExpressions.Regex.Match(parameterText,@"\{\{([^{}]+)\}\}");
            if(token.Success) {
                if(token.Index>0) { // değerden önceki metin ("Pil yüzde {{pil}}") atlanmaz
                    string prefix=parameterText[..token.Index];int lead=Math.Min(Math.Max(0,inner.Width-Px(20)),TextRenderer.MeasureText(prefix,Font,new Size(int.MaxValue,int.MaxValue),TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix).Width);
                    TextRenderer.DrawText(g,prefix,Font,new Rectangle(inner.Left,inner.Top,lead,inner.Height),Color.FromArgb(242,242,242),flags);inner.X+=lead;inner.Width-=lead;
                }
                string value=token.Groups[1].Value;int width=Math.Min(inner.Width,TextRenderer.MeasureText(value,Font).Width+Px(12));var chip=new Rectangle(inner.Left,inner.Top+Px(3),width,inner.Height-Px(6));
                using var chipPath=Round(chip,Px(10));using var chipFill=new SolidBrush(Color.FromArgb(57,73,102));g.FillPath(chipFill,chipPath);TextRenderer.DrawText(g,value,Font,chip,UiTheme.Text,flags|TextFormatFlags.HorizontalCenter);
                var remainder=inner;remainder.X+=width+Px(3);remainder.Width=Math.Max(1,inner.Right-remainder.Left);TextRenderer.DrawText(g,parameterText[(token.Index+token.Length)..],Font,remainder,UiTheme.Muted,flags);
            }else TextRenderer.DrawText(g, parameterText, Font, inner, script || Step.Skip ? UiTheme.Muted : Color.FromArgb(242, 242, 242), flags);
        }
        if (StepRepetition.Error(Step.Kind, Step.Repeatable, 2, Step.Text) == null) {
            using var badge = Round(Badge, Px(10)); using var bf = new SolidBrush(UiTheme.Back); g.FillPath(bf, badge);
            TextRenderer.DrawText(g, "×" + Math.Max(1, Step.Repeat), Font, Badge, Step.Repeat > 1 ? foreground : UiTheme.Muted, flags | TextFormatFlags.HorizontalCenter);
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); Pressed?.Invoke(this, e); }
    internal bool HitRepeat(Point point) => StepRepetition.Error(Step.Kind, Step.Repeatable, 2, Step.Text) == null && Badge.Contains(point);
    internal bool HitParameter(Point point) => MacroBlockCatalog.HasParameters(Step) && Parameter.Contains(point);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e); string? command = e.KeyCode switch {
            Keys.Delete => "delete", Keys.Enter => "edit", Keys.Up => e.Control ? "moveUp" : "up", Keys.Down => e.Control ? "moveDown" : "down", _ => null
        };
        if (command != null) { e.Handled = e.SuppressKeyPress = true; Requested?.Invoke(Index, command, null); }
    }
    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Up or Keys.Down || base.IsInputKey(keyData);
    private void BuildMenu()
    {
        _menu.Items.Clear();
        void Add(string label, string command) => _menu.Items.Add(label, null, (_, _) => Requested?.Invoke(Index, command, null));
        if(!WindowsDraft.GroupTail(Step.Kind)) Add("Sil", "delete");
        if(WindowsDraft.GroupBegin(Step.Kind))Add("Grubu katla / aç", "fold"); if(!WindowsDraft.GroupTail(Step.Kind)) Add(Step.Skip ? "Atlamayı kaldır" : "Atla", "skip");
        if (WindowsLocate.HasElement(Step)) Add("Öğeyi göster", "locate");
        if (WindowsVisual.Kind(Step.Kind)) Add("Yeniden kaydet", "rerecord");
        if (WindowsVisual.Kind(Step.Kind) && Step.Visual != null)
            Add(Step.Visual.RelaxedVisual ? "Sıkı görüntü denetimini aç" : "Görüntü/boyut kilidini gevşet", "toggleRelaxedVisual");
        Add(WindowsVisual.Kind(Step.Kind) ? "Dene" : "Bu adımı dene", "try");
        if (Step.AvailableActions.Count > 1) {
            var actions = new ToolStripMenuItem("İşlemi değiştir");
            foreach (var kind in Step.AvailableActions) {
                var action = kind;
                actions.DropDownItems.Add(WindowsDraft.ActionLabel(kind, Step.Element.ControlType), null, (_, _) => Requested?.Invoke(Index, "kind", action));
            }
            _menu.Items.Add(actions);
        }
    }
    protected override void Dispose(bool disposing) { if (disposing) { _menu.Dispose(); _visualPreview?.Dispose(); } base.Dispose(disposing); }
}

internal sealed class MacroBlockSequence : Panel
{
    private readonly WindowsDraft _draft;
    private readonly List<MacroBlockCard> _cards = new();
    private readonly System.Windows.Forms.Timer _spring = new() { Interval = 15 };
    private readonly System.Windows.Forms.Timer _edgeScroll = new() { Interval = 35 };
    private int _dragIndex = -1, _insertion = -1;
    private BlockSpec? _palette;
    private Point _start, _last;
    private Rectangle _origin;
    private bool _moved, _dragging;
    private MacroDragGhost? _ghost;
    private readonly HashSet<int> _collapsed = new();
    internal bool DragActive => _dragging;
    internal bool HasGhost => _ghost != null;
    internal int Insertion => _insertion;
    private long _springStart;
    private Point _springFrom;
    private MacroBlockCard? _returning;
    internal event Action<int, string, WindowsStepKind?>? Requested;
    internal event Action<BlockSpec, int>? PaletteDropped;
    internal event Action<string>? Note;
    internal IReadOnlyList<MacroBlockCard> Cards => _cards;
    private int Px(int n) => Math.Max(1, (int)Math.Round(n * DeviceDpi / 96.0));
    internal MacroBlockSequence(WindowsDraft draft)
    {
        _draft = draft; Name = "blockSequence"; AccessibleName = "Makro blokları";
        Dock = DockStyle.Fill; AutoScroll = true; DoubleBuffered = true; BackColor = UiTheme.Back;
        _spring.Tick += (_, _) => {
            if (_returning == null || _returning.IsDisposed) { _spring.Stop(); return; }
            double progress = Math.Min(1, (Environment.TickCount64 - _springStart) / 180.0);
            double eased = 1 - Math.Pow(1 - progress, 3);
            _returning.Location = new Point((int)(_springFrom.X + (_origin.X - _springFrom.X) * eased),
                (int)(_springFrom.Y + (_origin.Y - _springFrom.Y) * eased));
            Invalidate();
            if (progress >= 1) { _spring.Stop(); _returning = null; LayoutCards(); }
        };
        _edgeScroll.Tick += (_, _) => {
            if (!_dragging || !_moved) return;
            int delta = _last.Y < Px(30) ? -Px(16) : _last.Y > ClientSize.Height - Px(30) ? Px(16) : 0;
            if (delta != 0) { AutoScrollPosition = new Point(0, Math.Max(0, -AutoScrollPosition.Y + delta)); _insertion = ValidDrop(_last) ? InsertionAt(_last.Y) : -1; Invalidate(); }
        };
        Sync();
    }
    internal void Sync()
    {
        while (_cards.Count > _draft.Steps.Count) { var c = _cards[^1]; _cards.RemoveAt(_cards.Count - 1); Controls.Remove(c); c.Dispose(); }
        while (_cards.Count < _draft.Steps.Count) {
            var card = new MacroBlockCard(_draft.Steps[_cards.Count], _cards.Count);
            card.Pressed += Press; card.Requested += (i, action, kind) => Requested?.Invoke(i, action, kind);
            _cards.Add(card); Controls.Add(card);
        }
        for (int i = 0; i < _cards.Count; i++) { _cards[i].Index = i; _cards[i].Selected = _draft.SelectedIndex == i; _cards[i].UpdateStep(_draft.Steps[i]); }
        if (!_dragging && !_spring.Enabled) LayoutCards();
        Invalidate();
    }
    internal void SetTrialOutput(int index,string text) { if(index<0||index>=_cards.Count)return;_cards[index].TrialOutput=text;LayoutCards();_cards[index].Invalidate(); }
    private void LayoutCards()
    {
        int y = Px(14) + AutoScrollPosition.Y;
        int depth=0,hiddenDepth=0;
        var open=new Stack<WindowsStepKind>();
        foreach (var card in _cards) {
            if(card.Step.Kind==WindowsStepKind.EndIf) { if(open.Count>0)open.Pop();depth=Math.Max(0,depth-1);if(hiddenDepth>depth)hiddenDepth=0;card.FlowHidden=true;card.Visible=false;card.SetBounds(Px(16+24*depth),y,1,0);continue; }
            if(card.Step.Kind is WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd) {
                if(open.Count>0)open.Pop();depth=Math.Max(0,depth-1);bool footerHidden=hiddenDepth>0;if(hiddenDepth>depth)hiddenDepth=0;
                card.FlowHidden=footerHidden;card.Visible=!footerHidden;card.InLoop=false;
                if(footerHidden)card.SetBounds(Px(16+24*depth),y,1,0);
                else { card.SetBounds(Px(16+24*depth),y,Math.Max(Px(200),ClientSize.Width-Px(36)-Px(24*depth)),Px(26));y+=Px(26)+Px(8); }
                continue;
            }
            if(card.Step.Kind==WindowsStepKind.Else)depth=Math.Max(0,depth-1);
            bool hidden=hiddenDepth>0;
            card.InLoop=open.Contains(WindowsStepKind.LoopBegin);
            card.FlowHidden=hidden;card.Visible=!hidden;
            bool systemWarning = card.Step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(card.Step.Text,out var call,out _) && call.Id is "power.shutdown" or "script.powershell";
            int h=Px(card.ExtraHeight + (systemWarning||card.Step.Palette&&card.Step.Kind==WindowsStepKind.SendShortcut&&card.Step.SupportReason.Length>0?88:WindowsVisual.Kind(card.Step.Kind)?88:!string.IsNullOrEmpty(card.Step.Output)?66:MacroBlockCatalog.HasParameters(card.Step)?48:44)+(card.LoopNote?22:0));
            int indent=Px(24*depth);card.SetBounds(Px(16)+indent,y,Math.Max(Px(200),ClientSize.Width-Px(36)-indent),h);
            if(!hidden)y+=h+Px(10);
            if(WindowsDraft.GroupBegin(card.Step.Kind)) {open.Push(card.Step.Kind);depth++;if(_collapsed.Contains(card.Index)&&!hidden)hiddenDepth=depth;}
            if(card.Step.Kind==WindowsStepKind.Else)depth++;
        }
        AutoScrollMinSize = new Size(0, y - AutoScrollPosition.Y + Px(14));
    }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (_cards != null) LayoutCards(); }
    protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); if(_dragging) _insertion=ValidDrop(_last)?InsertionAt(_last.Y):-1; Invalidate(); }
    internal void ToggleGroup(int index) { if(!_collapsed.Add(index))_collapsed.Remove(index);_cards[index].Collapsed=_collapsed.Contains(index);_cards[index].Invalidate();LayoutCards();Invalidate(); }
    private void Press(MacroBlockCard card, MouseEventArgs e)
    {
        _draft.Select(card.Index);
        if (e.Button != MouseButtons.Left) return;
        if(card.Step.Kind==WindowsStepKind.IfBegin && e.X<card.Width/2){ToggleGroup(card.Index);return;}
        if (card.HitRepeat(e.Location)) { Requested?.Invoke(card.Index, "repeat", null); return; }
        if (card.HitParameter(e.Location)) { Requested?.Invoke(card.Index, "edit", null); return; }
        _dragIndex = card.Index; _palette = null; _origin = card.Bounds;
        _start = PointToClient(card.PointToScreen(e.Location)); _last = _start; _moved = false; _dragging = true; if(FindForm()?.Visible==true)Capture=true; _edgeScroll.Start();
    }
    internal void BeginPaletteDrag(BlockSpec spec, Point screen)
    {
        CancelDrag(); _ghost = new MacroDragGhost(spec);_ghost.Follow(screen);if(FindForm()?.Visible==true)_ghost.Show();
        _palette = spec; _dragIndex = -1; _start = _last = PointToClient(screen); _moved = false; _dragging = true; if(FindForm()?.Visible==true)Capture=true; _edgeScroll.Start();
    }
    internal int InsertionAt(int y)
    {
        for (int i = 0; i < _cards.Count; i++) {
            var card = _cards[i]; if(card.FlowHidden||card.Step.Kind==WindowsStepKind.EndIf)continue; int top = i == _dragIndex ? _origin.Top : card.Top;
            if (y < top + card.Height / 2) return i;
            // "Eğer sonu" işareti gizli olduğundan kendi başına bir bırakma noktası yoktu: Değilse kolunun son kartının alt yarısı işaretin önüne (kolun içine) bırakır.
            if (i + 1 < _cards.Count && _cards[i + 1].Step.Kind == WindowsStepKind.EndIf && y < top + card.Height + Px(5)) return i + 1;
        }
        return _cards.Count;
    }
    private bool ValidDrop(Point point) => ClientRectangle.Contains(point);
    internal void UpdateDrag(Point point) {
        if(!_dragging)return;_last=point;
        _moved|=Math.Abs(point.X-_start.X)+Math.Abs(point.Y-_start.Y)>Px(6);
        _ghost?.Follow(PointToScreen(point));if(!_moved)return;
        _insertion=ValidDrop(point)?InsertionAt(point.Y):-1;
        if(_dragIndex>=0&&_dragIndex<_cards.Count){_cards[_dragIndex].Location=new(_origin.X+Math.Clamp(point.X-_start.X,-Px(12),Px(12)),_origin.Y+point.Y-_start.Y);_cards[_dragIndex].BringToFront();}
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) {base.OnMouseMove(e);UpdateDrag(e.Location);}
    internal void CompleteDrag(Point point) {
        if(!_dragging)return;
        var palette=_palette;int from=_dragIndex;bool moved=_moved;int insertion=ValidDrop(point)?InsertionAt(point.Y):-1;
        Point previous=from>=0&&from<_cards.Count?_cards[from].Location:Point.Empty;
        CancelDrag();
        if(insertion<0)return;
        if(palette!=null)PaletteDropped?.Invoke(palette,insertion);
        else if(from>=0&&from<_cards.Count&&moved&&!_draft.MoveBlock(from,insertion)) {
            _returning=_cards[from];_returning.Location=previous;_springFrom=previous;_springStart=Environment.TickCount64;_spring.Start();
            Note?.Invoke(_returning.Step.Palette?"Bu bırakma akış veya pencere sırasını bozuyor.":WindowsDraft.RecordedOrderNote);
        }
        if(!_spring.Enabled)LayoutCards();Invalidate();
    }
    internal void CancelDrag() {
        _dragging=false;_edgeScroll.Stop();_ghost?.Dispose();_ghost=null;_dragIndex=_insertion=-1;_palette=null;
        if(Capture)Capture=false;
        if(!IsDisposed&&!Disposing){LayoutCards();Invalidate();}
    }
    protected override void OnMouseUp(MouseEventArgs e) {base.OnMouseUp(e);CompleteDrag(e.Location);}
    protected override void OnMouseCaptureChanged(EventArgs e) {base.OnMouseCaptureChanged(e);if(!Capture&&_dragging)CancelDrag();}
    protected override bool ProcessCmdKey(ref Message msg,Keys data) {if(data==Keys.Escape&&_dragging){CancelDrag();return true;}return base.ProcessCmdKey(ref msg,data);}
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Taslak değişir değişmez (kartlar Sync ile yetişmeden) gelen boyama, kart listesi dışına taşan indekse dokunmaz; Sync yeniden çizdirir.
        if(_cards.Count!=_draft.Steps.Count)return;
        using var line = new Pen(UiTheme.Border, Px(2));
        using var groupPen=new Pen(Color.FromArgb(171,101,216),Px(3));
        using var loopPen=new Pen(MacroBlockCatalog.GroupLight,Px(3));
        for(int i=0;i<_cards.Count;i++)if(!_cards[i].FlowHidden&&WindowsDraft.GroupBegin(_cards[i].Step.Kind)) {
            int end=_draft.GroupEnd(i);if(end<0||end>=_cards.Count)continue;var card=_cards[i];int x=card.Left-Px(7);
            bool loop=card.Step.Kind!=WindowsStepKind.IfBegin;var pen=loop?loopPen:groupPen;
            // Döngü ve süre grubunun alt şeridi görünür: çerçeve şeridin ortasında kapanır.
            int endY=loop?_cards[end].Top+_cards[end].Height/2:_cards[end].Top;
            e.Graphics.DrawLine(pen,x,card.Top+Px(8),x,endY);e.Graphics.DrawLine(pen,x,endY,x+Px(18),endY);
        }
        for (int i = 0; i + 1 < _cards.Count; i++) {
            if(_cards[i].FlowHidden||_cards[i+1].FlowHidden)continue;
            int bottom = i == _dragIndex ? _origin.Bottom : _cards[i].Bottom;
            e.Graphics.DrawLine(line, Px(38), bottom, Px(38), bottom + Px(10));
        }
        if (_insertion >= 0 && _insertion <= _cards.Count) {
            int y = _insertion < _cards.Count ? (_insertion == _dragIndex ? _origin.Top : _cards[_insertion].Top) - Px(5)
                : _cards.Count > 0 ? _cards[^1].Bottom + Px(5) : Px(14);
            using var marker = new Pen(UiTheme.Accent, Px(3));
            e.Graphics.DrawLine(marker, Px(12), y, ClientSize.Width - Px(14), y);
            using var dot = new SolidBrush(UiTheme.Accent); e.Graphics.FillEllipse(dot, Px(9), y - Px(3), Px(6), Px(6));
            e.Graphics.FillEllipse(dot, ClientSize.Width - Px(17), y - Px(3), Px(6), Px(6));
        }
        if (_cards.Count == 0) TextRenderer.DrawText(e.Graphics, "Soldan blok ekle veya uygulamada AltGr + tık ile öğe seç.", Font,
            new Rectangle(Px(24), Px(20), Width - Px(40), Px(70)), UiTheme.Muted, TextFormatFlags.WordBreak);
    }
    protected override void Dispose(bool disposing) { if (disposing) { CancelDrag(); _spring.Dispose(); _edgeScroll.Dispose(); } base.Dispose(disposing); }
}
