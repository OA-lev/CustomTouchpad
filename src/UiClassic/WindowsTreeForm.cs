using System;
using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

public class WindowsTreeForm : Form
{
    private readonly WindowsDraft _draft;
    private readonly TreeView _tree = new() { Name = "windowsTree", Dock = DockStyle.Fill, HideSelection = false,
        FullRowSelect = true, ShowLines = false, ShowRootLines = false, ShowPlusMinus = false,
        BorderStyle = BorderStyle.None, ItemHeight = 30, ShowNodeToolTips = true };
    private readonly Label _state = new() { Name = "windowsTreeState", Dock = DockStyle.Fill, AutoSize = true };
    private readonly WindowsEditorStrip _strip = new();
    public event Action? SelectionEndRequested;
    internal void BindPresentation(WindowsEditorState model) => _strip.Bind(model);
    private bool _updating;
    public event Action? TryRequested;
    public event Action? LocateRequested;
    private Button? _locate;
    public event Action? SaveRequested;
    public event Action? EditorRequested;
    public event Action? NewWindowRequested;
    protected override bool ShowWithoutActivation => true;

    public WindowsTreeForm(WindowsDraft draft)
    {
        _draft = draft; Text = "Windows • makro adımları"; Name = "windowsTreeWindow";
        StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true;
        FormBorderStyle = FormBorderStyle.SizableToolWindow; Size = new Size(460, 490); MinimumSize = new Size(340, 300);
        Font = UiTheme.Body; BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        _tree.BackColor = UiTheme.CardBg; _tree.ForeColor = UiTheme.Text;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        var hint = UiTheme.Hint("AltGr ile uygulamadan seç → makroya eklenir.\nSatıra bas → ana pencerede düzenle.");
        hint.Padding = new Padding(0, 0, 0, 10);
        layout.Controls.Add(hint, 0, 0); layout.Controls.Add(_tree, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        void Add(string text, string name, Action action, string style = "secondary") {
            var button = new Button { Text = text, Name = name, AutoSize = true };
            UiTheme.Style(button, style);
            if (name == "windowsTreeTry") button.AccessibleName = "Dene";
            if (name == "windowsTreeLocate") button.AccessibleName = "Bul ve göster";
            if (name == "windowsTreeLocate") _locate = button;
            button.Click += (_, _) => { MacroTrace.Info("editor", "tree.action", "Adım penceresinde işlem istendi.", new { action = name }); action(); }; buttons.Controls.Add(button);
        }
        Add("↑", "windowsTreeUp", () => _draft.MoveSelected(-1), "secondary");
        Add("↓", "windowsTreeDown", () => _draft.MoveSelected(1), "secondary");
        Add("Sil", "windowsTreeRemove", _draft.RemoveSelected, "danger");
        Add("Düzenle", "windowsTreeEdit", () => EditorRequested?.Invoke(), "secondary");
        Add("Seçili adımı dene", "windowsTreeTry", () => TryRequested?.Invoke(), "secondary");
        Add("Hedefi göster", "windowsTreeLocate", () => LocateRequested?.Invoke(), "secondary");
        Add("Kaydet", "windowsTreeSave", () => SaveRequested?.Invoke(), "primary");
        Add("Yeni pencere adımı", "windowsTreeNewWindow", () => NewWindowRequested?.Invoke(), "secondary");
        _state.ForeColor = UiTheme.Muted;
        layout.Controls.Add(buttons, 0, 2); layout.Controls.Add(_state, 0, 3); Controls.Add(layout);
        layout.Controls.Add(new WindowsMacroDiagnosticsView(_draft.Diagnostics), 0, 4);
        layout.SizeChanged += (_, _) => { hint.MaximumSize = _state.MaximumSize = new Size(Math.Max(200, layout.ClientSize.Width - 30), 0); };
        _tree.AfterSelect += (_, e) => { if (!_updating && e.Node != null) _draft.Select(e.Node.Index); };
        _tree.NodeMouseDoubleClick += (_, _) => EditorRequested?.Invoke(); _draft.Changed += RefreshDraft; RefreshDraft();
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); shell.RowStyles.Add(new RowStyle(SizeType.AutoSize)); shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Remove(layout); shell.Controls.Add(_strip, 0, 0); shell.Controls.Add(layout, 0, 1); Controls.Add(shell);
        _strip.ActionRequested += () => SelectionEndRequested?.Invoke();
        UiTheme.Apply(this);
    }
    private void RefreshDraft()
    {
        if (IsDisposed) return; _updating = true; _tree.BeginUpdate();
        try {
            _tree.Nodes.Clear();
            for (int i = 0; i < _draft.Steps.Count; i++) {
                var step = _draft.Steps[i];
                _tree.Nodes.Add(new TreeNode(WindowsDraft.Label(step, i)) { Tag = step, ToolTipText = step.SupportReason,
                    ForeColor = WindowsDraft.StepReady(step) ? ForeColor : Color.FromArgb(255, 199, 109) });
            }
            if (_draft.SelectedIndex >= 0 && _draft.SelectedIndex < _tree.Nodes.Count) {
                _tree.SelectedNode = _tree.Nodes[_draft.SelectedIndex]; _tree.SelectedNode.EnsureVisible();
            }
            if (_locate != null) _locate.Enabled = WindowsLocate.HasElement(_draft.Selected);
            Text = "Windows • " + _draft.Name; _state.Text = (_draft.WindowScope == WindowsWindowScope.CurrentDocument ? "Hangi belge açıksa onda çalış" : "Yalnız bu pencerede çalış") + " • " + _draft.StateText;
        } finally { _tree.EndUpdate(); _updating = false; }
    }
    public virtual void PositionBeside(Rectangle targetBounds, Form? owner)
    {
        var reference = targetBounds.Width > 0 ? targetBounds : owner?.Bounds ?? Screen.PrimaryScreen!.WorkingArea;
        var area = Screen.FromRectangle(reference).WorkingArea; int x = reference.Right + 10;
        if (x + Width > area.Right) x = reference.Left - Width - 10;
        Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(reference.Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }
    protected override void Dispose(bool disposing) { if (disposing) _draft.Changed -= RefreshDraft; base.Dispose(disposing); }
}
