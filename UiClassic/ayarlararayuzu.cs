#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CustomTouchpad;

public sealed class AyarlarArayuzu : Form
{
    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private sealed record MacroRow(string App, string Gesture, string Keys) { public override string ToString() => $"{App} → {Gesture} [{Keys}]"; }

    private readonly ComboBox _mode = Combo();
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new Padding(8) };
    private readonly TextBox _name = new() { Dock = DockStyle.Top };
    private readonly TextBox _app = new() { Dock = DockStyle.Top };
    private readonly TextBox _keys = new() { Dock = DockStyle.Top };
    private readonly ComboBox _trigger = Combo();
    private readonly ComboBox _left = EdgeCombo();
    private readonly ComboBox _bottom = EdgeCombo();
    private readonly ListBox _gestures = new() { Dock = DockStyle.Fill };
    private readonly ListBox _macros = new() { Dock = DockStyle.Fill };
    private readonly Button _start = new() { Text = "Öğret", AutoSize = true };
    private readonly Button _cancel = new() { Text = "İptal", AutoSize = true, Enabled = false };
    private readonly Label _training = new() { Text = "Aynı şekli aynı parça sırası ve yönde üç kez çizin. Parçalar arası 500 ms'den kısa; şekil bitince en az 500 ms bekleyin.", AutoSize = true, MaximumSize = new Size(650, 0) };
    private readonly CheckBox _block = new() { Text = "Windows 3/4 parmak jestlerini kapat", AutoSize = true };
    private readonly CheckBox _clickBlock = new() { Name = "blockTouchpadClicks", Text = "Fiziksel tıkları yalnız makroya gönder", AutoSize = true };
    private readonly CheckBox _capture = new() { Name = "captureCursor", Text = "Temas sırasında imleci sabitle", AutoSize = true };
    private readonly CheckBox _orientation = new() { Name = "orientationSensitive", Text = "Yön duyarlı", AutoSize = true };
    private readonly GesturePreview _firstPreview = new() { Name = "firstPreview" };
    private readonly FlowLayoutPanel _confirmation = new() { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
    private readonly Button _deleteGesture = new() { Text = "Sil", AutoSize = true };
    private readonly Button _retrainGesture = new() { Name = "retrainGesture", Text = "Yeniden öğret", AutoSize = true };
    private readonly FlowLayoutPanel _gestureActions = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel _conflictDecision = new() { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
    private readonly HashSet<string> _orientedGestures = new(StringComparer.Ordinal);
    private bool _refreshing;
    private readonly WindowsMacroPage _windows;
    private readonly TabControl _tabs = new();
    private readonly Button[] _navButtons = new Button[5];
    private readonly Label _overviewModeLabel = new() { AutoSize = true };
    private readonly Label _overviewClickGuardLabel = new() { AutoSize = true };
    private readonly Label _summaryLabel = new() { AutoSize = true };
    private readonly CheckBox _startWithWindows = new() { Name = "startWithWindows", Text = "Windows açılışında başlat", AutoSize = true };
    private readonly CheckBox _minimizeToTray = new() { Name = "minimizeToTray", Text = "Kapatınca bildirim alanına küçült", AutoSize = true };
    private readonly CheckBox _startInTray = new() { Name = "startInTray", Text = "Tepside sessiz başlat (pencere açma)", AutoSize = true };
    private readonly CheckBox _gameGuard = new() { Name = "gameGuard", Text = "Oyunlarda makroları kapat", AutoSize = true };
    private readonly CheckBox _clipboardPreview = new() { Name = "clipboardPreview", Text = "Kaplamada yuva önizlemesini göster", AutoSize = true };
    private readonly ListBox _soundList = new() { Name = "soundList", Width = 360, Height = 140, IntegralHeight = false };
    private readonly CheckBox _soundBroadcast = new() { Name = "soundBroadcast", Text = "Karşı taraf da duysun (VB-Cable üzerinden)", AutoSize = true };
    private readonly Label _soundBroadcastStatus = UiTheme.Hint(SoundBoard.StatusOff);
    private readonly CheckBox _soundInGames = new() { Name = "soundInGames", Text = "Oyunlarda da çalışsın (yalnız ses makroları; diğer makrolar oyunda yine durur)", AutoSize = true };
    private bool _soundStatusHooked;
    private readonly ComboBox _startupMode = Combo();
    private readonly ComboBox _themeSelect = Combo();
    private readonly ToolTip _toolTip = new();

    protected override bool ShowWithoutActivation => Program.PreviewOnly;

    public AyarlarArayuzu()
    {
        Text = "Touchpad";
        Icon = AppIcons.App;
        Size = new Size(1080, 720);
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.Body;

        _name.Name = "gestureName";
        _start.Name = "startTraining";
        _cancel.Name = "cancelTraining";
        _training.Name = "trainingStatus";
        _gestures.Name = "gestureList";
        _deleteGesture.Name = "deleteGesture";
        _app.Name = "applicationName";
        _keys.Name = "shortcut";
        _trigger.Name = "trigger";
        _macros.Name = "macroList";
        _startupMode.Name = "startupMode";
        _themeSelect.Name = "themeSelect";

        // Eski kontroller sınıfta kalır ve RefreshLists'te kullanılır; Controls.Find uyumluluğu için görünmez eklenir.
        var compatibilityPanel = new Panel { Visible = false };
        compatibilityPanel.Controls.AddRange(new Control[] { _app, _keys, _trigger, _macros });
        Controls.Add(compatibilityPanel);

        // Kök TableLayoutPanel: satır 0 ÜST ŞERİT (56 px), satır 1 GÖVDE (%100)
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // ÜST ŞERİT
        var topBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(16, 8, 16, 8)
        };
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleLabel = new Label
        {
            Text = "Touchpad",
            Font = UiTheme.Title,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 24, 0)
        };
        topBar.Controls.Add(titleLabel, 0, 0);

        _mode.Width = 200;
        _mode.Dock = DockStyle.None;
        _mode.Anchor = AnchorStyles.Left;
        foreach (CalismaModu mode in Enum.GetValues<CalismaModu>())
            _mode.Items.Add(new Choice(mode.ToString(), Program.ModeLabel(mode)));
        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (!_refreshing && _mode.SelectedItem is Choice item)
                Program.SetMode(Enum.Parse<CalismaModu>(item.Key));
        };
        topBar.Controls.Add(_mode, 1, 0);

        _status.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        topBar.Controls.Add(_status, 2, 0);

        topBar.Paint += (s, e) =>
        {
            using var pen = new Pen(UiTheme.Border, 1);
            e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
        };
        root.Controls.Add(topBar, 0, 0);

        // GÖVDE: sol GEZİNME (190 px), sağ İÇERİK (%100)
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // SOL GEZİNME
        var navPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(8, 12, 8, 12),
            Margin = new Padding(0)
        };
        navPanel.Paint += (s, e) =>
        {
            using var pen = new Pen(UiTheme.Border, 1);
            e.Graphics.DrawLine(pen, navPanel.Width - 1, 0, navPanel.Width - 1, navPanel.Height);
        };

        string[] navNames = { "navOverview", "navGestures", "navMacros", "navBindings", "navSettings" };
        string[] navTexts = { "Genel bakış", "Jestler", "Makrolar", "Bağlar", "Ayarlar" };

        for (int i = 0; i < 5; i++)
        {
            int index = i;
            var btn = new Button
            {
                Name = navNames[i],
                Text = navTexts[i],
                Width = 174,
                Height = 40,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 4)
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (_, _) => _tabs.SelectedIndex = index;
            btn.Paint += (s, e) =>
            {
                if (_tabs.SelectedIndex == index)
                {
                    using var brush = new SolidBrush(UiTheme.Accent);
                    e.Graphics.FillRectangle(brush, 0, 0, 3, btn.Height);
                }
            };
            _navButtons[i] = btn;
            navPanel.Controls.Add(btn);
        }
        body.Controls.Add(navPanel, 0, 0);

        // İÇERİK: TabControl
        _tabs.Dock = DockStyle.Fill;
        _tabs.Appearance = TabAppearance.FlatButtons;
        _tabs.ItemSize = new Size(0, 1);
        _tabs.SizeMode = TabSizeMode.Fixed;

        // Sayfa 0: Genel bakış
        _tabs.TabPages.Add(OverviewPage());

        // Sayfa 1: Jestler
        _tabs.TabPages.Add(TrainingPage());

        // Sayfa 2: Makrolar
        _windows = new WindowsMacroPage(WindowsMacroRuntime.Service, WindowsMacroRuntime.Triggers) { Dock = DockStyle.Fill };
        var macroPage = CreateTabPage("Makrolar");
        macroPage.Padding = new Padding(0); macroPage.AutoScroll = false;
        var library = new MacroLibraryPage(WindowsMacroRuntime.Service, WindowsMacroRuntime.Profile, _windows, WindowsMacroRuntime.Triggers);
        macroPage.Controls.Add(library);
        _tabs.TabPages.Add(macroPage);

        // Sayfa 3: Bağlar
        var bindingsPage = CreateTabPage("Bağlar");
        var bindings = new ProfileBindingsPage(WindowsMacroRuntime.Profile, WindowsMacroRuntime.Service) { Dock = DockStyle.Fill };
        bindingsPage.Controls.Add(bindings);
        library.BindRequested += id => { _tabs.SelectedIndex = 3; bindings.BeginForMacro(id); };
        bindings.BindingsChanged += library.RefreshLibrary;
        _tabs.TabPages.Add(bindingsPage);

        // Sayfa 4: Ayarlar
        _tabs.TabPages.Add(SettingsPage());

        _tabs.SelectedIndexChanged += (_, _) => UpdateNavButtons();

        // Hosted with a negative offset so the TabControl's own flat-mode border and 1 px header strip stay hidden.
        var tabHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0) };
        _tabs.Dock = DockStyle.None; tabHost.Controls.Add(_tabs);
        tabHost.Resize += (_, _) => _tabs.Bounds = new Rectangle(-4, -6, tabHost.ClientSize.Width + 8, tabHost.ClientSize.Height + 10);
        body.Controls.Add(tabHost, 1, 0);
        root.Controls.Add(body, 0, 1);
        Controls.Add(root);

        Program.StateChanged += RefreshStatus;
        if (!Program.PreviewOnly)
        {
            SoundEngine.Board.StatusChanged += OnSoundStatusChanged;
            _soundStatusHooked = true;
        }
        FormClosing += (_, args) =>
        {
            if (Program.Exiting) return;
            if (Program.Tuval?.EgitimModundaMi == true) Program.Tuval.EgitimiIptalEt();
            if (AyarlarYoneticisi.AktifAyarlar.tepsiye_kucult)
            {
                args.Cancel = true;
                Hide();
            }
            else
            {
                Program.ExitApplication();
            }
        };

        UpdateNavButtons();
        RefreshLists();
        RefreshStatus();

        Resize += (_, _) => _status.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 450), 0);
        _status.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 450), 0);

        UiTheme.Apply(this);
    }

    private void UpdateNavButtons()
    {
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool selected = _tabs.SelectedIndex == i;
            _navButtons[i].BackColor = selected ? UiTheme.NavSelected : UiTheme.Back;
            _navButtons[i].ForeColor = selected ? UiTheme.Text : UiTheme.Muted;
            _navButtons[i].Invalidate();
        }
    }

    private TabPage OverviewPage()
    {
        var page = CreateTabPage("Genel bakış");
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };

        // Kart 1: Durum
        var statusCard = UiTheme.Card("Durum");
        _overviewModeLabel.Font = UiTheme.Title;
        _overviewModeLabel.Margin = new Padding(0, 4, 0, 4);
        var statusHint = UiTheme.Hint("Durum çubuğunda son olay görünür");
        statusHint.Margin = new Padding(0, 0, 0, 8);
        _overviewClickGuardLabel.Font = UiTheme.Body;
        _overviewClickGuardLabel.Margin = new Padding(0, 4, 0, 4);

        var statusFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        statusFlow.Controls.AddRange(new Control[] { _overviewModeLabel, statusHint, _overviewClickGuardLabel });
        statusCard.Controls.Add(statusFlow);

        // Kart 2: Hızlı işlemler
        var actionsCard = UiTheme.Card("Hızlı işlemler");
        var actionsFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        var btnPause = UiTheme.Secondary("Duraklat");
        btnPause.Click += (_, _) => Program.SetMode(CalismaModu.Duraklatildi);
        var btnDiag = UiTheme.Secondary("Tanı");
        btnDiag.Click += (_, _) => Program.SetMode(CalismaModu.Tani);
        var btnActive = UiTheme.Secondary("Etkin");
        btnActive.Click += (_, _) => Program.SetMode(CalismaModu.Etkin);
        var btnReload = UiTheme.Secondary("Ayarları yeniden oku");
        btnReload.Click += (_, _) => ReloadSettings();

        actionsFlow.Controls.AddRange(new Control[] { btnPause, btnDiag, btnActive, btnReload });
        actionsCard.Controls.Add(actionsFlow);

        // Kart 3: Özet
        var summaryCard = UiTheme.Card("Özet");
        _summaryLabel.Font = UiTheme.Body;
        _summaryLabel.Margin = new Padding(0, 4, 0, 4);
        _summaryLabel.Dock = DockStyle.Top; // undocked AutoSize label sat at (0,0) under the card title
        summaryCard.Controls.Add(_summaryLabel);

        // Sıralı yerleşim: en alttan üste eklenir (Dock.Top mantığı)
        scroll.Controls.Add(summaryCard);
        scroll.Controls.Add(actionsCard);
        scroll.Controls.Add(statusCard);

        page.Controls.Add(scroll);
        return page;
    }

    private void ReloadSettings()
    {
        Program.SetMode(CalismaModu.Tani);
        Program.Tuval?.EgitimiIptalEt();
        var result = AyarlarYoneticisi.Yukle();
        if (result.Basarili)
        {
            try { WindowsMacroRuntime.Profile.Reload(); }
            catch (Exception ex) { Program.SetStatus("Profil yeniden okunamadı: " + ex.Message); }
            Program.Tuval?.SablonlariYenidenYukle(); RefreshLists(); ApplySoundBroadcast();
        }
        Program.RefreshClickGuard();
        Report(result, "Ayarlar yeniden okundu.");
    }

    private TabPage TrainingPage()
    {
        var page = CreateTabPage("Jestler");
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(16)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Sol Kart "Jestler"
        var leftCard = UiTheme.Card("Jestler");
        leftCard.Dock = DockStyle.Fill;
        leftCard.AutoSize = false;

        var leftTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        leftTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        leftTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _gestures.MinimumSize = new Size(0, 280);
        leftTable.Controls.Add(_gestures, 0, 0);

        _toolTip.SetToolTip(_retrainGesture, "makrolar ve bağlar korunur");
        _toolTip.SetToolTip(_deleteGesture, "bağlar korunur");

        _retrainGesture.Text = "Yeniden öğret";
        UiTheme.Style(_retrainGesture, "secondary");

        _deleteGesture.Text = "Sil";
        UiTheme.Style(_deleteGesture, "danger");

        var rename = new Button { Name = "renameGesture", Text = "Yeniden adlandır", AutoSize = true };
        UiTheme.Style(rename, "secondary");
        _toolTip.SetToolTip(rename, "kimliği ve bağları korunur");

        _gestureActions.FlowDirection = FlowDirection.LeftToRight;
        _gestureActions.Controls.Clear();
        _gestureActions.Controls.AddRange(new Control[] { _retrainGesture, _deleteGesture, rename });
        leftTable.Controls.Add(_gestureActions, 0, 1);
        leftCard.Controls.Add(leftTable);
        split.Controls.Add(leftCard, 0, 0);

        // Sağ Kart "Yeni jest"
        var rightCard = UiTheme.Card("Yeni jest");
        rightCard.Dock = DockStyle.Fill;
        rightCard.AutoSize = false;
        rightCard.AutoScroll = true;

        var rightPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };

        var lblName = new Label { Text = "Ad", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        _name.Width = 360;
        _name.Dock = DockStyle.None;

        _orientation.Text = "Yön duyarlı";
        var orientHint = UiTheme.Hint("döndürülmüş hali ayrı jest sayılır (yaklaşık ±20°)");
        orientHint.Margin = new Padding(0, 0, 0, 8);

        _start.Text = "Öğret";
        UiTheme.Style(_start, "primary");
        _cancel.Text = "İptal";
        UiTheme.Style(_cancel, "secondary");

        var btnPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 2) };
        btnPanel.Controls.AddRange(new Control[] { _start, _cancel });

        var startHint = UiTheme.Hint("Aynı şekli üç kez çizin");
        startHint.Margin = new Padding(0, 0, 0, 8);

        _training.ForeColor = UiTheme.Muted;
        _training.Margin = new Padding(0, 4, 0, 8);

        _firstPreview.Height = 160;
        _firstPreview.Width = 360;
        _firstPreview.Margin = new Padding(0, 4, 0, 8);

        var confirm = new Button { Name = "confirmFirstDrawing", Text = "Evet, bu çizimi kullan", AutoSize = true };
        UiTheme.Style(confirm, "primary");
        confirm.Click += (_, _) => Program.Tuval?.IlkCizimiOnayla();

        var retry = new Button { Name = "retryFirstDrawing", Text = "Hayır, yeniden çiz", AutoSize = true };
        UiTheme.Style(retry, "secondary");
        retry.Click += (_, _) => Program.Tuval?.IlkCizimiTekrarCiz();

        _confirmation.Controls.Clear();
        _confirmation.Controls.AddRange(new Control[] { confirm, retry });
        _confirmation.Margin = new Padding(0, 4, 0, 8);

        var saveAnyway = new Button { Name = "saveDespiteConflict", Text = "Yine de kaydet", AutoSize = true };
        UiTheme.Style(saveAnyway, "primary");
        saveAnyway.Click += (_, _) => Program.Tuval?.CakismayaRagmenKaydet();

        var discard = new Button { Name = "discardConflicting", Text = "Kaydetme", AutoSize = true };
        UiTheme.Style(discard, "secondary");
        discard.Click += (_, _) => Program.Tuval?.CakismaliKaydiReddet();

        _conflictDecision.Controls.Clear();
        _conflictDecision.Controls.AddRange(new Control[] { saveAnyway, discard });
        _conflictDecision.Margin = new Padding(0, 4, 0, 8);

        _start.Click += (_, _) =>
        {
            string name = _name.Text.Trim().ToUpperInvariant();
            if (name.Length == 0) { Program.SetStatus("Jest adını yazın."); return; }
            if (AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey(name)) { Program.SetStatus("Bu ad kayıtlı; farklı ad kullanın veya eski jesti silin."); return; }
            _start.Enabled = _name.Enabled = _orientation.Enabled = false; _cancel.Enabled = true;
            Program.Tuval?.EgitimModunuBaslat(name, _orientation.Checked);
        };
        _cancel.Click += (_, _) => Program.Tuval?.EgitimiIptalEt();

        _deleteGesture.Click += (_, _) =>
        {
            if (_gestures.SelectedItem is not string name) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => {
                model.ozel_sablonlar.Remove(name); model.jest_profilleri?.Remove(name);
            });
            if (result.Basarili) { Program.Tuval?.SablonlariYenidenYukle(); RefreshLists(); }
            Program.RefreshClickGuard();
            Report(result, "Jest silindi.");
        };

        _retrainGesture.Click += (_, _) =>
        {
            if (_gestures.SelectedItem is not string name) { Program.SetStatus("Yeniden öğretilecek jesti listeden seçin."); return; }
            _name.Text = name;
            _start.Enabled = _name.Enabled = _orientation.Enabled = false; _cancel.Enabled = true;
            Program.Tuval?.EgitimModunuBaslat(name, _orientation.Checked);
        };

        _gestures.FormattingEnabled = true;
        _gestures.Format += (_, args) => { if (args.ListItem is string name && _orientedGestures.Contains(name)) args.Value = name + "  (yön duyarlı)"; };

        rename.Click += (_, _) =>
        {
            try
            {
                if (_gestures.SelectedItem is not string oldName) return;
                string newName = _name.Text.Trim().ToUpperInvariant();
                if (newName == oldName) return;
                if (newName.Length is < 1 or > 128 || AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey(newName)) { Program.SetStatus("Geçerli, kullanılmayan bir jest adı yazın."); return; }
                var store = WindowsMacroRuntime.Profile; store.Synchronize(AyarlarYoneticisi.KopyaAl(), WindowsMacroRuntime.Service.AutomationDefinitions);
                var gesture = store.Snapshot().Gestures.SingleOrDefault(g => string.Equals(g.Name, oldName, StringComparison.Ordinal));
                if (gesture == null) { Program.SetStatus("Jest profilde bulunamadı; Ayarları yeniden okuyun."); return; }
                try { store.RenameGesture(gesture.Id, newName); }
                catch (Exception ex) { Program.SetStatus("Jest adı değiştirilmedi: " + ex.Message); return; }
                var result = AyarlarYoneticisi.GuncelleVeKaydet(model => {
                    model.ozel_sablonlar[newName] = model.ozel_sablonlar[oldName]; model.ozel_sablonlar.Remove(oldName);
                    if (model.jest_profilleri.Remove(oldName, out var profile)) model.jest_profilleri[newName] = profile;
                });
                if (!result.Basarili) { try { store.RenameGesture(gesture.Id, oldName); } catch (Exception ex) { Program.SetStatus("Ad göçü yarım kaldı; bağlar çözümlenmeden çalışmaz: " + ex.Message); return; } }
                if (result.Basarili) { Program.Tuval?.SablonlariYenidenYukle(); RefreshLists(); }
                Report(result, "Jest adı değişti; kimliği ve bağları korundu.");
            }
            catch (Exception ex)
            {
                Program.SetStatus("Jest yeniden adlandırılamadı: " + ex.Message);
            }
        };

        rightPanel.Controls.AddRange(new Control[]
        {
            lblName, _name,
            _orientation, orientHint,
            btnPanel, startHint,
            _training,
            _confirmation, _conflictDecision,
            _firstPreview
        });
        rightCard.Controls.Add(rightPanel);
        split.Controls.Add(rightCard, 1, 0);

        page.Controls.Add(split);
        return page;
    }

    private TabPage SettingsPage()
    {
        var page = CreateTabPage("Ayarlar");
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };

        // Kart 1: Genel
        var generalCard = UiTheme.Card("Genel");
        var generalFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        _startWithWindows.CheckedChanged += (_, _) =>
        {
            if (_refreshing || Program.PreviewOnly) return;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null)
                {
                    if (_startWithWindows.Checked)
                        key.SetValue("CustomTouchpad", "\"" + Application.ExecutablePath + "\"");
                    else
                        key.DeleteValue("CustomTouchpad", false);
                }
            }
            catch (Exception ex)
            {
                Program.SetStatus("Açılış kaydı güncellenemedi: " + ex.Message);
            }
        };

        _minimizeToTray.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.tepsiye_kucult = _minimizeToTray.Checked);
            RefreshLists();
            Report(result, "Pencere kapatma tercihi kaydedildi.");
        };

        _startInTray.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.tepside_baslat = _startInTray.Checked);
            RefreshLists();
            Report(result, "Sessiz başlangıç tercihi kaydedildi.");
        };

        var lblStartup = new Label { Text = "Başlangıç modu", AutoSize = true, Margin = new Padding(0, 8, 0, 2) };
        _startupMode.Width = 260;
        _startupMode.Dock = DockStyle.None;
        _startupMode.Items.Clear();
        _startupMode.Items.AddRange(new object[]
        {
            new Choice("Tani", "Tanı (komut göndermez)"),
            new Choice("SonMod", "Son modu hatırla (ilk dokunuşta)"),
            new Choice("IlkDokunustaEtkin", "İlk dokunuşta Komut modu"),
            new Choice("Duraklatildi", "Duraklatıldı")
        });
        _startupMode.SelectedIndexChanged += (_, _) =>
        {
            if (_refreshing || _startupMode.SelectedItem is not Choice choice) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.baslangic_modu = choice.Key);
            RefreshLists();
            Report(result, "Başlangıç modu kaydedildi.");
        };
        var startupHint = UiTheme.Hint("Komut modu cihaz doğrulaması için touchpad'e ilk dokunuşta etkinleşir.");
        startupHint.Margin = new Padding(0, 2, 0, 8);

        _gameGuard.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.oyun_korumasi = _gameGuard.Checked);
            RefreshLists();
            Report(result, "Oyun koruması tercihi kaydedildi.");
        };
        var gameGuardHint = UiTheme.Hint("Tam ekran oyunlarda ve hile koruması (Vanguard, EasyAntiCheat, BattlEye…) çalışırken makro gönderilmez; hesap yasağı riskini önler.");
        gameGuardHint.Margin = new Padding(0, 2, 0, 8);

        generalFlow.Controls.AddRange(new Control[] { _startWithWindows, _minimizeToTray, _startInTray, lblStartup, _startupMode, startupHint, _gameGuard, gameGuardHint });
        generalCard.Controls.Add(generalFlow);

        // Kart 2: Touchpad
        var touchpadCard = UiTheme.Card("Touchpad");
        var touchpadFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var lblLeft = new Label { Text = "Sol kenar (dikey)", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        _left.Width = 240; _left.Dock = DockStyle.None;
        var lblBottom = new Label { Text = "Alt kenar (yatay)", AutoSize = true, Margin = new Padding(0, 8, 0, 2) };
        _bottom.Width = 240; _bottom.Dock = DockStyle.None;

        _left.SelectedIndexChanged += (_, _) => SaveEdge(true);
        _bottom.SelectedIndexChanged += (_, _) => SaveEdge(false);

        _block.Text = "Windows 3/4 parmak jestlerini kapat";
        var blockHint = UiTheme.Hint("yalnız Etkin modda");
        blockHint.Margin = new Padding(0, 0, 0, 6);
        _block.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.bloke_jestleri = _block.Checked);
            if (result.Basarili && Program.Mode == CalismaModu.Etkin) Program.SetMode(Program.Mode);
            RefreshLists();
            Report(result, "Jest tercihi kaydedildi; yalnız komut modunda uygulanır.");
        };

        _capture.Text = "Temas sırasında imleci sabitle";
        _capture.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            Program.CancelInput("cursor-setting-changed");
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.imlec_yakalama = _capture.Checked);
            Program.RefreshClickGuard();
            RefreshLists();
            Report(result, "İmleç tercihi kaydedildi; yeni temasta uygulanır.");
        };

        _clickBlock.Text = "Fiziksel tıkları yalnız makroya gönder";
        var clickHint = UiTheme.Hint("Parmak touchpad'deyken yapılan sol/sağ tık Windows'a gitmez; parmak pad'deyken dış fareyle yapılan tık da engellenebilir.");
        clickHint.Margin = new Padding(0, 0, 0, 8);
        _clickBlock.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.tik_engelleme = _clickBlock.Checked);
            Program.RefreshClickGuard();
            RefreshLists();
            Report(result, "Tık tercihi kaydedildi.");
        };

        touchpadFlow.Controls.AddRange(new Control[]
        {
            lblLeft, _left,
            lblBottom, _bottom,
            _block, blockHint,
            _capture,
            _clickBlock, clickHint
        });
        touchpadCard.Controls.Add(touchpadFlow);

        // Kart 3: Görünüm
        var appearanceCard = UiTheme.Card("Görünüm");
        var appearanceFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var lblTheme = new Label { Text = "Tema", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        _themeSelect.Width = 240; _themeSelect.Dock = DockStyle.None;
        _themeSelect.Items.Clear();
        _themeSelect.Items.AddRange(new object[] { new Choice("Koyu", "Koyu"), new Choice("Acik", "Açık"), new Choice("Sistem", "Sistem") });
        _themeSelect.SelectedIndexChanged += (_, _) =>
        {
            if (_refreshing || _themeSelect.SelectedItem is not Choice choice) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.tema = choice.Key);
            UiTheme.SetTheme(choice.Key);
            UiTheme.Apply(this);
            UpdateNavButtons();
            foreach (Form form in Application.OpenForms)
            {
                if (form != this && form != Program.Tuval) UiTheme.Apply(form);
            }
            RefreshLists();
            Report(result, "Görünüm teması güncellendi.");
        };

        appearanceFlow.Controls.AddRange(new Control[] { lblTheme, _themeSelect });
        appearanceCard.Controls.Add(appearanceFlow);

        // Kart 4: Pano
        var clipboardCard = UiTheme.Card("Pano");
        var clipboardFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        _clipboardPreview.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.pano_onizleme = _clipboardPreview.Checked);
            RefreshLists();
            Report(result, "Pano önizleme tercihi kaydedildi.");
        };

        var clipboardHint = UiTheme.Hint("C çiz: kopyala • V çiz / 3 parmak dokunuş: yapıştır • X çiz: sil • katmanda hücreye dokun ya da tıkla • basılı tut: yuvayı sil • 4 parmak: iptal");
        clipboardHint.Margin = new Padding(0, 4, 0, 8);

        var btnClipboardSetup = UiTheme.Secondary("Önerilen pano bağlarını kur", "clipboardSetup");
        btnClipboardSetup.Click += (_, _) =>
        {
            if (Program.PreviewOnly) return;
            string msg = ClipboardSetup.Apply();
            Program.SetStatus(msg);
            Report(new AyarIslemSonucu(true, AyarlarYoneticisi.DosyaYolu), msg);
            RefreshLists();
        };

        clipboardFlow.Controls.AddRange(new Control[] { _clipboardPreview, clipboardHint, btnClipboardSetup });
        clipboardCard.Controls.Add(clipboardFlow);

        // Kart 4b: Ses efektleri
        var soundCard = UiTheme.Card("Ses efektleri");
        var soundFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        _soundList.Margin = new Padding(0, 4, 0, 4);

        var soundButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 4) };
        var btnSoundAdd = UiTheme.Secondary("Ses ekle…", "soundAdd");
        var btnSoundTest = UiTheme.Secondary("Dene", "soundTest");
        var btnSoundStop = UiTheme.Secondary("Durdur", "soundStop");
        var btnSoundDelete = UiTheme.Danger("Sil", "soundDelete");
        btnSoundAdd.Click += (_, _) => AddSounds();
        btnSoundTest.Click += async (_, _) =>
        {
            if (Program.PreviewOnly) return;
            var item = SelectedSound();
            if (item == null) { Program.SetStatus("Önce listeden bir ses seçin."); return; }
            try { Program.SetStatus((await SoundEngine.Board.PlayAsync(item.Id, monitorOnly: true)).Message); }
            catch (Exception ex) { Program.SetStatus("Ses çalınamadı: " + ex.GetType().Name); }
        };
        btnSoundStop.Click += (_, _) =>
        {
            if (Program.PreviewOnly) return;
            Program.SetStatus(SoundEngine.BoardCreated ? SoundEngine.Board.StopAll().Message : "Çalan ses yok.");
        };
        btnSoundDelete.Click += async (_, _) =>
        {
            if (Program.PreviewOnly) return;
            var item = SelectedSound();
            if (item == null) { Program.SetStatus("Önce listeden bir ses seçin."); return; }
            if (SoundEngine.BoardCreated && SoundEngine.Board.IsPlaying(item.Id))
            {
                SoundEngine.Board.Stop(item.Id);
                await Task.Delay(200); // yumuşak durdurma bitsin, dosya serbest kalsın
            }
            string? error = SoundEngine.Library.Remove(item.Id, out string? warning);
            RefreshSounds();
            Program.SetStatus(error ?? warning ?? "Ses silindi: " + item.Name);
        };
        soundButtons.Controls.AddRange(new Control[] { btnSoundAdd, btnSoundTest, btnSoundStop, btnSoundDelete });

        _soundBroadcast.Margin = new Padding(0, 8, 0, 0);
        _soundBroadcast.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.ses_yayin = _soundBroadcast.Checked);
            RefreshLists();
            Report(result, "Ses yayını tercihi kaydedildi.");
            if (result.Basarili) ApplySoundBroadcast();
        };
        _soundBroadcastStatus.Name = "soundBroadcastStatus";
        _soundBroadcastStatus.Margin = new Padding(0, 2, 0, 8);

        _soundInGames.CheckedChanged += (_, _) =>
        {
            if (_refreshing) return;
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => model.ses_oyunlarda = _soundInGames.Checked);
            RefreshLists();
            Report(result, "Oyunlarda ses tercihi kaydedildi.");
        };

        var soundHint = UiTheme.Hint("Sesleri Makrolar > Sistem… penceresinden 'Ses efektleri' komutlarıyla bir harekete bağlayın.");
        soundHint.Margin = new Padding(0, 8, 0, 8);

        soundFlow.Controls.AddRange(new Control[] { _soundList, soundButtons, _soundBroadcast, _soundBroadcastStatus, _soundInGames, soundHint });
        soundCard.Controls.Add(soundFlow);

        // Kart 5: Gelişmiş
        var advancedCard = UiTheme.Card("Gelişmiş");
        var advancedFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var lblConfig = UiTheme.Hint("Ayar dosyası");
        var pathBox = new TextBox { Text = AyarlarYoneticisi.DosyaYolu, ReadOnly = true, Width = 480, Dock = DockStyle.None };

        var btnAdvancedFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 8, 0, 4) };
        var btnOpenFolder = UiTheme.Secondary("Klasörü aç");
        btnOpenFolder.Click += (_, _) =>
        {
            if (Program.PreviewOnly) return;
            try
            {
                Process.Start("explorer.exe", $"/select,\"{AyarlarYoneticisi.DosyaYolu}\"");
            }
            catch (Exception ex)
            {
                Program.SetStatus("Klasör açılamadı: " + ex.Message);
            }
        };

        var btnReloadAdv = UiTheme.Secondary("Ayarları yeniden oku");
        btnReloadAdv.Click += (_, _) => ReloadSettings();

        var btnExit = UiTheme.Secondary("Çıkış");
        btnExit.Click += (_, _) => Program.ExitApplication();

        btnAdvancedFlow.Controls.AddRange(new Control[] { btnOpenFolder, btnReloadAdv, btnExit });
        var emergencyHint = UiTheme.Hint("Acil durdurma: Ctrl+Alt+Esc");
        emergencyHint.Margin = new Padding(0, 4, 0, 4);

        advancedFlow.Controls.AddRange(new Control[] { lblConfig, pathBox, btnAdvancedFlow, emergencyHint });
        advancedCard.Controls.Add(advancedFlow);

        // Sıralı yerleşim: en alttan üste eklenir (Dock.Top mantığı)
        var traceCard = UiTheme.Card("Hata günlüğü");
        var traceFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var tracePath = new TextBox { Name = "macroTracePath", ReadOnly = true, Text = MacroTrace.Folder ?? "Günlük kapalı", Width = 280 };
        var traceOpen = UiTheme.Secondary("Günlük klasörünü aç");
        var traceCopy = UiTheme.Secondary("Son makro raporunu kopyala");
        var traceLive = UiTheme.Secondary("Canlı günlük");
        traceLive.Click += (_, _) => { if (!Program.PreviewOnly) MacroTraceLiveForm.ShowSingle(); };
        traceOpen.Click += (_, _) => {
            if (Program.PreviewOnly || MacroTrace.Folder == null) return;
            try { var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true }; start.ArgumentList.Add(MacroTrace.Folder); Process.Start(start); }
            catch (Exception ex) { Program.SetStatus("Günlük klasörü açılamadı: " + ex.Message); }
        };
        traceCopy.Click += (_, _) => {
            if (Program.PreviewOnly) return;
            try { Clipboard.SetText(MacroTrace.Summarize()); Program.SetStatus("Son makro raporu panoya kopyalandı."); }
            catch (Exception ex) { Program.SetStatus("Rapor kopyalanamadı: " + ex.Message); }
        };
        traceFlow.Controls.AddRange(new Control[] { tracePath, traceOpen, traceCopy, traceLive }); traceCard.Controls.Add(traceFlow);
        traceCard.SizeChanged += (_, _) => tracePath.Width = Math.Max(80, traceCard.ClientSize.Width - traceCard.Padding.Horizontal - 20);
        scroll.Controls.Add(traceCard);
        scroll.Controls.Add(advancedCard);
        scroll.Controls.Add(soundCard);
        scroll.Controls.Add(clipboardCard);
        scroll.Controls.Add(appearanceCard);
        scroll.Controls.Add(touchpadCard);
        scroll.Controls.Add(generalCard);

        page.Controls.Add(scroll);
        return page;
    }

    private SoundItem? SelectedSound()
    {
        if (_soundList.SelectedItem is not string name) return null;
        try { return SoundEngine.Library.FindByName(name); }
        catch (Exception) { return null; }
    }

    private void AddSounds()
    {
        if (Program.PreviewOnly) return;
        using var dialog = new OpenFileDialog
        {
            Title = "Ses ekle",
            Filter = "Ses dosyaları (mp3, wav, flac, m4a, aac)|*.mp3;*.wav;*.flac;*.m4a;*.aac",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var library = SoundEngine.Library;
        int added = 0;
        string? last = null;
        var errors = new List<string>();
        foreach (string file in dialog.FileNames)
        {
            var result = library.Add(file);
            if (result.Item != null) { added++; last = result.Item.Name; }
            else if (result.Error != null) errors.Add(result.Error);
        }
        RefreshSounds();
        if (last != null) _soundList.SelectedItem = last;
        string message = added > 0 ? added + " ses eklendi." : "Ses eklenmedi.";
        if (errors.Count > 0) message += " " + string.Join(" ", errors.Take(3)) + (errors.Count > 3 ? " (+" + (errors.Count - 3) + " hata daha)" : "");
        Program.SetStatus(message);
    }

    private void RefreshSounds()
    {
        string? selected = _soundList.SelectedItem as string;
        _soundList.BeginUpdate();
        try
        {
            _soundList.Items.Clear();
            try
            {
                var library = SoundEngine.Library;
                foreach (var item in library.Items) _soundList.Items.Add(item.Name);
                if (library.Error != null) _soundList.Items.Add("(" + library.Error + ")");
            }
            catch (Exception ex) { _soundList.Items.Add("(Ses kütüphanesi okunamadı: " + ex.GetType().Name + ")"); }
            if (selected != null && _soundList.Items.Contains(selected)) _soundList.SelectedItem = selected;
        }
        finally { _soundList.EndUpdate(); }
    }

    private void ApplySoundBroadcast()
    {
        if (Program.PreviewOnly) return;
        var settings = AyarlarYoneticisi.KopyaAl();
        if (!settings.ses_yayin && !SoundEngine.BoardCreated) { UpdateSoundStatus(); return; }
        _soundBroadcastStatus.Text = settings.ses_yayin ? "Yayın hazırlanıyor…" : SoundBoard.StatusOff;
        _ = Task.Run(() => SoundEngine.Board.ApplyAsync(settings));
    }

    private void OnSoundStatusChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(UpdateSoundStatus); } catch (InvalidOperationException) { }
    }

    private void UpdateSoundStatus()
    {
        if (IsDisposed) return;
        bool wanted = AyarlarYoneticisi.AktifAyarlar.ses_yayin;
        string status = Program.PreviewOnly || !SoundEngine.BoardCreated ? SoundBoard.StatusOff : SoundEngine.Board.BroadcastStatus;
        if (wanted && status == SoundBoard.StatusOff) status = "Yayın hazırlanıyor…";
        _soundBroadcastStatus.Text = status;
    }

    private void SaveEdge(bool left)
    {
        if (_refreshing || (left ? _left : _bottom).SelectedItem is not Choice choice) return;
        var result = AyarlarYoneticisi.GuncelleVeKaydet(model => { if (left) model.sol_kenar_modu = choice.Key; else model.alt_kenar_modu = choice.Key; });
        Program.Tuval?.CancelContact("edge-setting-changed"); RefreshLists(); Report(result, "Kenar tercihi kaydedildi.");
    }

    public void EgitimDurumu(string message, bool finished)
    {
        if (IsDisposed) return;
        _training.Text = message;
        _start.Enabled = _name.Enabled = _orientation.Enabled = finished;
        _cancel.Enabled = !finished;
        _gestures.Visible = _gestureActions.Visible = finished;
        if (finished) { EgitimOrnegiGoster(null, false); RefreshLists(); }
    }

    public void CakismaOnayiGoster(bool visible)
    {
        if (IsDisposed) return;
        _conflictDecision.Visible = visible;
    }

    public void EgitimOrnegiGoster(IReadOnlyList<PointF2D>? points, bool onayBekliyor)
    {
        if (IsDisposed) return;
        _firstPreview.SetDrawing(points);
        _confirmation.Visible = onayBekliyor;
    }

    private void RefreshLists()
    {
        _refreshing = true;
        try
        {
            var model = AyarlarYoneticisi.KopyaAl();
            string? selected = (_trigger.SelectedItem as Choice)?.Key;
            _gestures.Items.Clear();
            _trigger.Items.Clear();
            _macros.Items.Clear();
            _orientedGestures.Clear();

            foreach (var profile in model.jest_profilleri)
                if (profile.Value.yon_duyarli) _orientedGestures.Add(profile.Key);

            foreach (string gesture in model.ozel_sablonlar.Keys)
            {
                _gestures.Items.Add(gesture);
                _trigger.Items.Add(new Choice(gesture, gesture));
            }
            _trigger.Items.AddRange(new object[] {
                new Choice("SOL_KENAR_YUKARI", "Sol kenar • yukarı"),
                new Choice("SOL_KENAR_ASAGI", "Sol kenar • aşağı"),
                new Choice("ALT_KENAR_SOLA", "Alt kenar • sola"),
                new Choice("ALT_KENAR_SAGA", "Alt kenar • sağa")
            });
            for (int region = 1; region <= 6; region++)
            {
                for (int count = 1; count <= 3; count++)
                    _trigger.Items.Add(new Choice($"BOLGE_{region}_TAP_{count}", $"Bölge {region} • {count} dokunuş"));
                _trigger.Items.Add(new Choice($"BOLGE_{region}_LEFT_CLICK", $"Bölge {region} • sol tık"));
                _trigger.Items.Add(new Choice($"BOLGE_{region}_RIGHT_CLICK", $"Bölge {region} • sağ tık"));
            }
            if (selected != null) Select(_trigger, selected);

            foreach (var app in model.uygulamalar)
                foreach (var gesture in app.Value)
                    _macros.Items.Add(new MacroRow(app.Key, gesture.Key, string.Join(" → ", gesture.Value.infaz_plani.Select(step => step.tus))));

            _block.Checked = model.bloke_jestleri;
            _capture.Checked = model.imlec_yakalama;
            _clickBlock.Checked = model.tik_engelleme;
            _gameGuard.Checked = model.oyun_korumasi;
            _clipboardPreview.Checked = model.pano_onizleme;
            _soundBroadcast.Checked = model.ses_yayin;
            _soundInGames.Checked = model.ses_oyunlarda;
            RefreshSounds();
            UpdateSoundStatus();
            Select(_left, model.sol_kenar_modu);
            Select(_bottom, model.alt_kenar_modu);

            _startWithWindows.Checked = CheckStartWithWindows();
            _minimizeToTray.Checked = model.tepsiye_kucult;
            _startInTray.Checked = model.tepside_baslat;
            Select(_startupMode, model.baslangic_modu);
            Select(_themeSelect, model.tema);

            string gestureCount = "—";
            string macroCount = "—";
            string bindingCount = "—";
            try { gestureCount = model.ozel_sablonlar.Count.ToString(); } catch { }
            try { macroCount = WindowsMacroRuntime.Service.AutomationDefinitions.Count.ToString(); } catch { }
            try { bindingCount = WindowsMacroRuntime.Profile.Snapshot().Bindings.Count.ToString(); } catch { }
            _summaryLabel.Text = $"Jestler: {gestureCount}\nMakrolar (toplam): {macroCount}\nBağlar: {bindingCount}";

            _windows.RefreshTriggers();
            try { WindowsMacroRuntime.Profile.Synchronize(model, WindowsMacroRuntime.Service.AutomationDefinitions); }
            catch (Exception ex) { Program.SetStatus("InvalidProfile • " + ex.Message); }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshStatus()
    {
        if (IsDisposed) return;
        bool previous = _refreshing;
        _refreshing = true;
        _mode.SelectedIndex = (int)Program.Mode;
        _status.Text = Program.Status;
        _overviewModeLabel.Text = Program.ModeLabel(Program.Mode);
        _overviewClickGuardLabel.Text = "Fiziksel tık engelleme: " + (AyarlarYoneticisi.AktifAyarlar.tik_engelleme ? "Açık" : "Kapalı");
        _refreshing = previous;
    }

    private static bool CheckStartWithWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            return key?.GetValue("CustomTouchpad") != null;
        }
        catch
        {
            return false;
        }
    }

    private static void Report(AyarIslemSonucu result, string message) => Program.SetStatus(result.Basarili ? message : "Kaydedilmedi: " + result.Hata);
    private static ComboBox Combo() => new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private static ComboBox EdgeCombo()
    {
        var combo = Combo();
        combo.Items.AddRange(new object[] { new Choice("Volume", "Ses düzeyi"), new Choice("Brightness", "Ekran parlaklığı"), new Choice("CustomMacro", "Yönlere atanmış makrolar") });
        return combo;
    }
    private static void Select(ComboBox combo, string key)
    {
        for (int i = 0; i < combo.Items.Count; i++)
            if (combo.Items[i] is Choice item && item.Key == key) { combo.SelectedIndex = i; return; }
    }
    private static TabPage CreateTabPage(string text) => new(text) { BackColor = UiTheme.Back, ForeColor = UiTheme.Text, Padding = new Padding(16), AutoScroll = true };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Program.StateChanged -= RefreshStatus;
            if (_soundStatusHooked) { SoundEngine.Board.StatusChanged -= OnSoundStatusChanged; _soundStatusHooked = false; }
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
