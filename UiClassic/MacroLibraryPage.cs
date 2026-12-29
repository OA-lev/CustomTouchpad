using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

// Presentation only: identity, binding persistence and execution stay in their existing stores.
internal sealed class MacroLibraryPage : UserControl
{
    internal sealed record Entry(ProfileMacroReference Macro, string Target, string Gestures, string Application = "")
    {
        public string Detail => Application + (Gestures.Length == 0 ? "" : " · " + Gestures);
        public override string ToString() => Macro.Name + " — " + Detail + " — " + Target + " — " + Macro.Kind;
    }
    private sealed class SearchBox : TextBox
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr showWhenFocused, string text);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SendMessage(Handle, 0x1501, (IntPtr)1, PlaceholderText); // EM_SETCUEBANNER, own edit only.
        }
    }
    private sealed class LibraryList : ListBox
    {
        internal LibraryList() { DrawMode = DrawMode.OwnerDrawVariable; IntegralHeight = false; }
        private const TextFormatFlags LineFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        internal bool Measuring { get; private set; }
        private static int LineHeight(string text, Font font) => TextRenderer.MeasureText(
            string.IsNullOrEmpty(text) ? "Ag" : text.Replace('\r', ' ').Replace('\n', ' '), font, Size.Empty, LineFlags).Height;
        internal int NameHeight(Entry entry) => LineHeight(entry.Macro.Name, Font);
        internal int DetailHeight(Entry entry) => LineHeight(entry.Detail, UiTheme.Small);
        private int HeightAt(int index) => Items[index] is Entry entry ? Math.Min(255, NameHeight(entry) + DetailHeight(entry) + 10) : ItemHeight;
        protected override void OnMeasureItem(MeasureItemEventArgs e)
        {
            if (e.Index >= 0 && e.Index < Items.Count) e.ItemHeight = HeightAt(e.Index);
            base.OnMeasureItem(e);
        }
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr index, IntPtr height);
        private void Remeasure()
        {
            if (!IsHandleCreated) return;
            for (int i = 0; i < Items.Count; i++) SendMessage(Handle, 0x01A0, (IntPtr)i, (IntPtr)HeightAt(i));
            Invalidate();
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Remeasure(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Remeasure(); }
        protected override void OnFontChanged(EventArgs e)
        {
            Measuring = true;
            try { base.OnFontChanged(e); Remeasure(); }
            finally { Measuring = false; }
        }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Remeasure(); }
    }
    private readonly WindowsMacroService _service;
    private readonly ProfileStore _profile;
    private readonly WindowsMacroPage _editor;
    private readonly Func<IReadOnlyList<string>> _triggers;
    private readonly SearchBox _search = new() { Name = "macroLibrarySearch", PlaceholderText = "Makro, uygulama ya da jest ara", Dock = DockStyle.Fill, AccessibleName = "Makro kütüphanesinde ara" };
    private readonly LibraryList _list = new() { Name = "macroLibraryList", Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Tüm makrolar" };
    private readonly Action<ProfileMacroKind, string?>? _openForm;
    private readonly ContextMenuStrip _menu = new();
    private bool _refreshing;
    private string? _selected;
    internal event Action<string>? BindRequested;
    private MacroBlockForm? _block;
    private readonly Panel _summary = new() { Name = "macroLibrarySummary", Dock = DockStyle.Fill, Padding = new Padding(24) };
    private readonly Label _summaryName = new() { Name = "macroSummaryName", Font = UiTheme.Title, Dock = DockStyle.Top, Height = 62, AutoEllipsis = true };
    private readonly Label _summaryInfo = new() { Name = "macroSummaryInfo", Dock = DockStyle.Top, Height = 130, ForeColor = UiTheme.Muted };
    private readonly Label _summaryStatus = new() { Name = "macroSummaryStatus", Dock = DockStyle.Top, Height = 80, ForeColor = UiTheme.Muted };
    private readonly Button _editBlock = UiTheme.Primary("Düzenle", "macroLibraryEdit");
    private readonly Button _runMacro = UiTheme.Secondary("Çalıştır", "macroLibraryRun");
    internal void ShowDetailedEditor()
    {
        _summary.Visible = false; _editor.Visible = true; _editor.BringToFront();
    }
    internal void ShowSummary()
    {
        _editor.Visible = false; _summary.Visible = true; _summary.BringToFront(); RefreshSummary();
    }
    private void RefreshSummary()
    {
        var entry = _list.Items.Cast<Entry>().FirstOrDefault(e => e.Macro.Id == _selected);
        var definition = entry == null ? null : _service.AutomationDefinitions.FirstOrDefault(a => a.Id == entry.Macro.StoreId);
        _summaryName.Text = entry?.Macro.Name ?? "Makronu seç";
        _summaryInfo.Text = entry == null ? "Soldaki kütüphaneden bir makro seç veya Yeni ile başla."
            : "Uygulama: " + entry.Application + "\n\nJest: " + (entry.Gestures.Length == 0 ? "Bağlı değil" : entry.Gestures) + "\n\nAdım: " + (definition?.Steps.Count.ToString() ?? "—");
        _editBlock.Enabled = definition != null; _runMacro.Enabled = definition?.IsReady == true && !_service.IsBusy;
    }
    internal void EditSelected()
    {
        var entry = _list.Items.Cast<Entry>().FirstOrDefault(e => e.Macro.Id == _selected);
        if (entry?.Macro.Kind == ProfileMacroKind.Windows || entry == null && _editor.DraftModel.Target == null) OpenBlock(false);
        else if (entry != null) OpenForm(entry.Macro.Kind, entry.Macro.StoreId);
    }
    private void OpenBlock(bool select)
    {
        if (_block is { IsDisposed: false }) { _block.Activate(); return; }
        ShowSummary();
        _editor.BlockEditorActive = true;
        _block = new MacroBlockForm(_editor, _service, BindCurrent, ShowDetailedEditor, () => {
            var doc = _profile.Snapshot();
            string? id = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == _editor.DraftModel.Id)?.Id;
            string names = Bound(doc, id); return names.Length == 0 ? "Bağlı değil" : names;
        });
        var opened = _block;
        opened.FormClosed += (_, _) => { _block = null; RefreshLibrary(); };
        if (select) opened.Shown += (_, _) => opened.StartSelection();
        if (FindForm() is { } owner) opened.Show(owner); else opened.Show();
    }
    private void CreateAndEdit(ProfileMacroKind kind)
    {
        CreateMacro(kind);
        if (kind == ProfileMacroKind.Windows) OpenBlock(true);
    }
    private async Task RunSelectedAsync()
    {
        var entry = _list.Items.Cast<Entry>().FirstOrDefault(e => e.Macro.Id == _selected);
        var definition = entry == null ? null : _service.AutomationDefinitions.FirstOrDefault(a => a.Id == entry.Macro.StoreId);
        if (definition == null) return;
        _runMacro.Enabled = false;
        try { _summaryStatus.Text = (await _service.RunAsync(definition)).Message; }
        catch (Exception ex) { _summaryStatus.Text = ex.Message; }
        finally { RefreshSummary(); }
    }
    internal IReadOnlyList<Entry> Entries => _list.Items.Cast<Entry>().ToArray();

    internal MacroLibraryPage(WindowsMacroService service, ProfileStore profile, WindowsMacroPage editor,
        Func<IReadOnlyList<string>> triggers, Action<ProfileMacroKind, string?>? openForm = null)
    {
        _service = service; _profile = profile; _editor = editor; _triggers = triggers; _openForm = openForm;
        Name = "macroLibraryPage"; Dock = DockStyle.Fill; Font = UiTheme.Body;
        var split = new SplitContainer { Name = "macroLibrarySplit", Dock = DockStyle.Fill, Size = new Size(1060, 650), SplitterDistance = 280, FixedPanel = FixedPanel.Panel1, SplitterWidth = 6, Panel1MinSize = 180, Panel2MinSize = 430 };
        bool initialWidth = false;
        // The page can be created hidden or narrower than both panels' minimums; SplitContainer then has no valid
        // distance and the setter throws. Apply the DPI-scaled initial width once the split is wide enough.
        void ApplyInitialWidth() {
            if (initialWidth || !IsHandleCreated || !split.IsHandleCreated || split.Width < split.Panel1MinSize + split.Panel2MinSize + split.SplitterWidth) return;
            initialWidth = true;
            split.SplitterDistance = Math.Clamp(280 * DeviceDpi / 96, split.Panel1MinSize, split.Width - split.Panel2MinSize - split.SplitterWidth);
        }
        Load += (_, _) => ApplyInitialWidth();
        split.HandleCreated += (_, _) => ApplyInitialWidth();
        split.SizeChanged += (_, _) => ApplyInitialWidth();
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize)); left.RowStyles.Add(new RowStyle(SizeType.AutoSize)); left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var fresh = new Button { Name = "macroLibraryNew", Text = "Yeni ▾", AutoSize = true, AccessibleName = "Yeni makro" };
        UiTheme.Style(fresh, "secondary");
        var newMenu = new ContextMenuStrip(); fresh.ContextMenuStrip = newMenu;
        foreach (var kind in new[] { ProfileMacroKind.Windows, ProfileMacroKind.System, ProfileMacroKind.Electron }) {
            var type = kind;
            string label = kind switch { ProfileMacroKind.Windows => "Uygulamada bir işlem yap", ProfileMacroKind.System => "Bilgisayarda bir işlem yap", _ => "Gelişmiş…" };
            newMenu.Items.Add(label, null, (_, _) => CreateAndEdit(type));
        }
        fresh.Click += (_, _) => newMenu.Show(fresh, new Point(0, fresh.Height));
        left.Controls.Add(_search, 0, 0); left.Controls.Add(fresh, 0, 1); left.Controls.Add(_list, 0, 2);
        split.Panel1.Controls.Add(left); _editor.UseLibrary(); split.Panel2.Controls.Add(_editor);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 74, WrapContents = false };
        _editBlock.MinimumSize = _runMacro.MinimumSize = new Size(150, 52);
        actions.Controls.AddRange(new Control[] { _editBlock, _runMacro });
        var advanced = UiTheme.Secondary("Gelişmiş…", "macroLibraryAdvanced");
        advanced.Click += (_, _) => OpenForm(ProfileMacroKind.Electron, null);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50 }; footer.Controls.Add(advanced);
        _summary.Controls.Add(_summaryStatus); _summary.Controls.Add(actions); _summary.Controls.Add(_summaryInfo); _summary.Controls.Add(_summaryName); _summary.Controls.Add(footer);
        _editBlock.Click += (_, _) => EditSelected(); _runMacro.Click += async (_, _) => await RunSelectedAsync();
        split.Panel2.Controls.Add(_summary); _editor.Visible = false; Controls.Add(split);
        _search.TextChanged += (_, _) => RefreshLibrary();
        _list.DrawItem += DrawEntry;
        _list.DoubleClick += (_, _) => { if (_list.SelectedItem != null) EditSelected(); };
        _list.SelectedIndexChanged += (_, _) => { if (!_refreshing && !_list.Measuring && _list.SelectedItem is Entry entry && entry.Macro.Id != _selected) SelectMacro(entry.Macro); };
        _menu.Items.Add("Kaydı sil", null, (_, _) => DeleteSelected()); _list.ContextMenuStrip = _menu;
        _list.MouseDown += (_, e) => {
            if (e.Button != MouseButtons.Right) return;
            int index = _list.IndexFromPoint(e.Location);
            if (index < 0) return;
            _refreshing = true;
            try { _list.SelectedIndex = index; _selected = ((Entry)_list.Items[index]).Macro.Id; }
            finally { _refreshing = false; }
        };
        _service.CatalogChanged += CatalogChanged; _editor.DraftModel.Changed += DraftChanged; _editor.BindGestureRequested += BindCurrent;
        VisibleChanged += (_, _) => { if (Visible) RefreshLibrary(); };
        UiTheme.Apply(this); RefreshLibrary();
    }

    internal static string ApplicationName(string? executable)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(executable ?? "");
        return name.ToLowerInvariant() switch {
            "mspaint" => "Paint", "sumatrapdf" => "SumatraPDF", "notepad" => "Not Defteri",
            "msedge" => "Edge", "chrome" => "Chrome", "calculatorapp" or "calc" => "Hesap Makinesi",
            "" => "Hedef seçilmedi", _ => name
        };
    }
    private string Bound(ProfileDocument doc, string? macroId)
    {
        var names = doc.Bindings.Where(b => b.MacroId == macroId).Select(b => b.TriggerRef.Kind == TriggerKind.Gesture
            ? doc.Gestures.FirstOrDefault(g => g.Id == b.TriggerRef.GestureId)?.Name ?? b.TriggerRef.GestureId
            : b.TriggerRef.ToString()).Distinct();
        return string.Join(", ", names);
    }
    internal void RefreshLibrary()
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired) { BeginInvoke((Action)RefreshLibrary); return; }
        _refreshing = true;
        try {
            var doc = _profile.Snapshot(); var available = _service.AutomationDefinitions;
            // Read live stores to avoid displaying deleted catalog references as available macros.
            var macros = available.Select(a => doc.Macros.FirstOrDefault(m => m.StoreId == a.Id && m.Kind == MacroKindMapping.KindOf(a.Target.Technology))
                ?? new ProfileMacroReference("", MacroKindMapping.KindOf(a.Target.Technology), a.Id, a.Name))
                .Concat(doc.Macros.Where(m => m.Kind == ProfileMacroKind.LegacyShortcut));
            string query = _search.Text.Trim();
            _list.BeginUpdate(); _list.Items.Clear();
            foreach (var macro in macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)) {
                var definition = available.FirstOrDefault(a => a.Id == macro.StoreId && MacroKindMapping.KindOf(a.Target.Technology) == macro.Kind);
                string target = definition?.Target.Windows?.Title ?? definition?.Target.Electron?.Page.Url ?? (macro.Kind == ProfileMacroKind.System ? "Windows" : macro.LegacyTarget);
                string bound = Bound(doc, macro.Id);
                string app = definition?.Target.Windows is { } window ? ApplicationName(window.ExecutablePath)
                    : definition?.Target.Electron is { } electron ? ApplicationName(electron.Process.ExecutablePath)
                    : macro.Kind == ProfileMacroKind.System ? "Windows" : ApplicationName(macro.LegacyTarget);
                var entry = new Entry(macro, target, bound, app);
                if (entry.ToString().Contains(query, StringComparison.CurrentCultureIgnoreCase)) _list.Items.Add(entry);
            }
            _list.SelectedItem = _list.Items.Cast<Entry>().FirstOrDefault(e => e.Macro.Id == _selected);
            _list.EndUpdate();
            string? id = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == _editor.DraftModel.Id)?.Id;
            string gestures = Bound(doc, id);
            _editor.SetBoundGestures(gestures.Length == 0 ? "Jest bağlı değil" : "Bağlı jest: " + gestures);
            RefreshSummary();
        }
        catch (Exception ex) { _editor.ShowLibraryMessage("Kütüphane okunamadı: " + ex.Message); }
        finally { _refreshing = false; }
    }
    private void DrawEntry(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var entry = (Entry)_list.Items[e.Index]; e.DrawBackground();
        var box = e.Bounds; box.Inflate(-6, -4);
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics, entry.Macro.Name.Replace('\n', ' ').Replace('\r', ' '), _list.Font,
            new Rectangle(box.X, box.Y, Math.Max(1, box.Width), _list.NameHeight(entry)), e.ForeColor, flags);
        TextRenderer.DrawText(e.Graphics, entry.Detail.Replace('\n', ' ').Replace('\r', ' '), UiTheme.Small,
            new Rectangle(box.X, box.Y + _list.NameHeight(entry) + 2, Math.Max(1, box.Width), _list.DetailHeight(entry)), e.ForeColor, flags);
        e.DrawFocusRectangle();
    }
    internal void SelectMacro(ProfileMacroReference macro)
    {
        _block?.Close();
        _selected = macro.Id;
        if (macro.Kind == ProfileMacroKind.Windows) {
            if (_editor.DraftModel.Id != macro.StoreId) _editor.OpenDefinition(macro.StoreId);
        }
        else if (macro.Kind == ProfileMacroKind.LegacyShortcut) _editor.ShowLibraryMessage("Eski kısayol: inceleme gerekli. Bağlar sayfasından inceleyin.");
        ShowSummary(); RefreshLibrary();
    }
    internal void CreateMacro(ProfileMacroKind kind)
    {
        if (kind == ProfileMacroKind.Windows) {
            _block?.Close(); _selected = null; _editor.NewDefinition(); ShowSummary();
        } else OpenForm(kind, null);
        RefreshLibrary();
    }
    private void OpenForm(ProfileMacroKind kind, string? id)
    {
        if (_openForm != null) { _openForm(kind, id); return; }
        if (kind == ProfileMacroKind.System) {
            using var form = new SystemMacroForm(_service); if (id != null) form.OpenDefinition(id); form.ShowDialog(FindForm());
        } else {
            using var form = new ElectronMacroForm(_service, _triggers()); if (id != null) form.OpenDefinition(id); form.ShowDialog(FindForm());
        }
    }
    internal void BindCurrent()
    {
        var draft = _editor.DraftModel;
        if (draft.Dirty || !_service.Definitions.Any(d => d.Id == draft.Id)) { _editor.ShowLibraryMessage("Önce makroyu kaydedin."); return; }
        var macro = _profile.Snapshot().Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == draft.Id);
        if (macro == null) { _editor.ShowLibraryMessage("Önce makroyu kaydedin."); return; }
        BindRequested?.Invoke(macro.Id);
    }
    private void DeleteSelected()
    {
        if (_list.SelectedItem is not Entry entry) return;
        if (entry.Macro.Kind == ProfileMacroKind.Windows) {
            _editor.DeleteDefinition(entry.Macro.StoreId);
            if (_service.FindDefinition(entry.Macro.StoreId) == null)
                _profile.RemoveMacroAndBindings(entry.Macro.Kind, entry.Macro.StoreId);
        } else if (entry.Macro.Kind is ProfileMacroKind.System or ProfileMacroKind.Electron) {
            // Existing System/Electron deletion has no confirmation dialog.
            var tech = entry.Macro.Kind == ProfileMacroKind.System ? AutomationTechnology.System : AutomationTechnology.Electron;
            _service.Delete(tech, entry.Macro.StoreId);
            if (!_service.AutomationDefinitions.Any(d => MacroKindMapping.KindOf(d.Target.Technology) == entry.Macro.Kind && d.Id == entry.Macro.StoreId))
                _profile.RemoveMacroAndBindings(entry.Macro.Kind, entry.Macro.StoreId);
        }
        RefreshLibrary();
    }
    private void CatalogChanged() { if (IsHandleCreated) { if (InvokeRequired) BeginInvoke((Action)RefreshLibrary); else RefreshLibrary(); } }
    private void DraftChanged()
    {
        var macro = _profile.Snapshot().Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == _editor.DraftModel.Id);
        if (macro != null) _selected = macro.Id;
        RefreshLibrary();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _block?.Close(); _summary.Dispose(); _service.CatalogChanged -= CatalogChanged; _editor.DraftModel.Changed -= DraftChanged; _editor.BindGestureRequested -= BindCurrent; _menu.Dispose(); }
        base.Dispose(disposing);
    }
}
