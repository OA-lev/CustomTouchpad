using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CustomTouchpad;

// Isolated own-control rendering. No real application, input hook or external provider.
internal static class WindowsSimpleEditorVerification
{
    private sealed class BitmapHost : Form { protected override bool ShowWithoutActivation => true; }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    internal static void RunCases(Action<string, Action> Case, string folder)
    {
        foreach (int dpi in new[] { 96, 120 }) foreach (var size in new[] { new Size(1920, 1200), new Size(1280, 800) }) {
            int resolution = dpi; var dimensions = size;
            Case($"simple_editor_bitmap_{size.Width}_{dpi}dpi", () => {
                var start = new ProcessStartInfo(Path.ChangeExtension(typeof(WindowsSimpleEditorVerification).Assembly.Location, ".exe")) {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Environment.CurrentDirectory
                };
                foreach (string arg in new[] { "--simple-editor-bitmap-test", dimensions.Width.ToString(), dimensions.Height.ToString(), resolution.ToString(), Path.GetFullPath(folder) }) start.ArgumentList.Add(arg);
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Bitmap worker did not start.");
                var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
                if (!child.WaitForExit(60000)) { child.Kill(true); throw new TimeoutException("Bitmap worker timed out."); }
                string text = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult(); Console.Write(text);
                Check(child.ExitCode == 0, text);
            });
        }
    }
    internal static int RunBitmapWorker(string[] args)
    {
        try {
            Check(args.Length == 4 && int.TryParse(args[0], out _) && int.TryParse(args[1], out _) && int.TryParse(args[2], out _), "Expected width, height, DPI and isolated folder.");
            int width = int.Parse(args[0]), height = int.Parse(args[1]), dpi = int.Parse(args[2]);
            Check((width == 1920 && height == 1200 || width == 1280 && height == 800) && dpi is 96 or 120, "Unsupported bitmap dimensions.");
            string folder = Path.GetFullPath(args[3]);
            Check(folder.StartsWith(Path.GetFullPath("audit") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Fixture must stay under audit.");
            Check(Application.SetHighDpiMode(dpi == 96 ? HighDpiMode.DpiUnaware : HighDpiMode.PerMonitorV2), "DPI mode initialization failed.");
            Application.EnableVisualStyles();
            Draw(new Size(width, height), dpi, folder); return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static void Draw(Size size, int dpi, string folder)
    {
        string path = Path.Combine(folder, $"simple-{size.Width}-{dpi}", "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var service = new WindowsMacroService(path + ".windows.json", () => throw new InvalidOperationException("No external provider in bitmap verification"), () => true);
        var profile = new ProfileStore(path); profile.Initialize(new JsonVeriModeli(), service);
        var plan = WindowsVerification.Plan(WindowsStepKind.ToggleOn); plan.Name = "Paint — çizgi kalemi";
        plan.Target = plan.Target with { ExecutablePath = @"C:\Windows\System32\mspaint.exe", Title = "Adsız - Paint" };
        plan.Steps[0] = plan.Steps[0] with { Element = plan.Steps[0].Element with { Name = "Çizgi kalemi" }, Text = "", AvailableActions = new() { WindowsStepKind.ToggleOn, WindowsStepKind.SetText } };
        service.Save(plan); profile.Synchronize(new JsonVeriModeli(), service.AutomationDefinitions);
        using var editor = new WindowsMacroPage(service, () => Array.Empty<string>()); editor.DraftModel.Load(plan);
        using var library = new MacroLibraryPage(service, profile, editor, () => Array.Empty<string>(), (_, _) => { });
        library.ShowDetailedEditor();
        using var host = new BitmapHost { AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96), ClientSize = size, FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-25000, -25000) };
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = UiTheme.Back };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152)); shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 64)); shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = new Label { Text = "Touchpad       Tanı", ForeColor = UiTheme.Text, Font = UiTheme.Title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var nav = new Label { Text = "Genel bakış\n\nJestler\n\nMakrolar\n\nBağlar\n\nAyarlar", Dock = DockStyle.Fill, ForeColor = UiTheme.Text, Font = UiTheme.Body, Padding = new Padding(16) };
        shell.Controls.Add(title, 0, 0); shell.SetColumnSpan(title, 2); shell.Controls.Add(nav, 0, 1); shell.Controls.Add(library, 1, 1); host.Controls.Add(shell);
        host.Show(); host.ClientSize = size; Application.DoEvents(); host.PerformLayout();
        Check(dpi == 96 ? (host.DeviceDpi == 96 && editor.DeviceDpi == 96) : (host.DeviceDpi == editor.DeviceDpi && host.DeviceDpi >= 96), $"Expected consistent DPI (requested {dpi}); host={host.DeviceDpi}, editor={editor.DeviceDpi}.");
        Check(WindowsDraft.ActionLabel(WindowsStepKind.ToggleOn, "CheckBox") == "Check box" && WindowsDraft.ActionLabel(WindowsStepKind.ToggleOn, "Switch") == "Turn switch on", "Concrete toggle labels missing.");
        var cards = Find<ListBox>(editor, "windowsSteps");
        int selected = cards.SelectedIndex;
        foreach (string name in new[] { "windowsEditorStrip", "windowsCancel", "windowsText", "windowsAdvancedBody", "windowsProblemBody", "windowsActionBar", "windowsElectron", "windowsSystem", "windowsShowTree", "windowsModeBadge" })
            Check(!editor.Controls.Find(name, true).Single().Visible, name + " must be hidden while editing.");
        void InView(string name) {
            var c = editor.Controls.Find(name, true).Single();
            Rectangle box = editor.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
            Check(c.Visible && box.Width > 0 && box.Height > 0 && editor.ClientRectangle.Contains(box), name + " outside editor: " + box + " / " + editor.ClientSize);
            for (Control? parent = c.Parent; parent != null && parent != editor; parent = parent.Parent) {
                var local = parent.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
                Check(parent.ClientRectangle.Contains(local), name + " clipped by " + parent.Name + ": " + local + " / " + parent.ClientRectangle);
            }
        }
        foreach (string name in new[] { "windowsName", "windowsSave", "windowsRun", "windowsSteps", "windowsAction", "windowsTry", "windowsLocate", "windowsAddStep" }) InView(name);
        Check(!Find<Panel>(editor, "windowsDetailScroll").VerticalScroll.Visible && !Find<Panel>(editor, "windowsViewport").VerticalScroll.Visible, $"Basic editor requires scrolling: fields={Find<Panel>(editor, "windowsDetailScroll").ClientSize}; details={Find<TableLayoutPanel>(editor, "windowsStepDetails").Size}; viewport={Find<Panel>(editor, "windowsViewport").ClientSize}.");
        var listSplit = Find<SplitContainer>(library, "macroLibrarySplit"); Check(Math.Abs(listSplit.SplitterDistance - 280 * dpi / 96) <= 4, "Library initial width is not DPI-scaled 280 pixels: " + listSplit.SplitterDistance);
        Check(library.Entries.Single().Detail == "Paint", "Library contains raw title/type clutter: " + library.Entries.Single().Detail);
        Check(Find<Button>(editor, "windowsRun").AccessibleName == "Çalıştır" && Find<Button>(editor, "windowsTry").AccessibleName == "Dene" && Find<Button>(editor, "windowsLocate").AccessibleName == "Bul ve göster", "Accessible identities changed.");
        foreach (var identity in new (string Name, string Accessible)[] {
            ("windowsName", "Makro adı"),
            ("windowsBringToFront", "Çalıştırmadan önce hedef pencereyi öne getir"),
            ("windowsScopeCurrent", "Hangi belge açıksa onda çalış"),
            ("windowsScopeListed", "Yalnız bu pencerede çalış"),
            ("windowsExtraWindows", "windowsExtraWindows"),
            ("windowsAddExtraWindow", "Başka bir pencerede de çalışsın…"),
            ("windowsAskMissingWindow", "Pencere bulunamazsa sor"),
            ("windowsLaunch", "Uygulama açık değilse başlat"),
            ("windowsLaunchArguments", "Başlatma bağımsız değişkenleri"),
            ("windowsLaunchTimeout", "En çok bekleme (sn)"),
            ("windowsMacros", "Kayıtlı Windows makroları"),
            ("windowsSteps", "Makro adımları"),
            ("windowsText", "Adımın değeri"),
            ("windowsAction", "Adım işlemi"),
            ("windowsTimeout", "Adım zaman sınırı (milisaniye)"),
            ("windowsSave", "Kaydet"),
            ("windowsNameMatch", "Ad eşleşmesi"),
            ("windowsNamePattern", "Ad deseni"),
            ("windowsPick", "AltGr ile seç"),
            ("windowsRebind", "Yeniden bağla"),
            ("windowsCancel", "Durdur"),
            ("windowsRestoreDraft", "Taslağı geri al"),
            ("windowsNewWindow", "Yeni pencere adımı"),
            ("windowsLoad", "Aç"),
            ("windowsNew", "Yeni"),
            ("windowsDelete", "Kaydı sil"),
            ("windowsElectron", "Electron…"),
            ("windowsSystem", "Sistem…"),
            ("windowsTargetSettings", "Hedef ve kapsam ayarları ▸"),
            ("windowsStepUp", "↑"),
            ("windowsStepDown", "↓"),
            ("windowsRemoveStep", "Sil"),
            ("windowsAddDelay", "Bekleme ekle"),
            ("windowsShowTree", "Adım penceresi"),
            ("windowsMessageHistory", "Son 5 mesaj"),
            ("windowsDiagnosticsDetails", "Ayrıntı"),
            ("windowsDiagnosticsCopy", "Tanıyı kopyala"),
            ("windowsDiagnosticsClear", "Temizle"),
            ("windowsDiagnosticsText", "Makro tanı kaydı"),
        }) {
            var control = editor.Controls.Find(identity.Name, true).Single();
            Check(control.AccessibleName == identity.Accessible, identity.Name + " accessible identity changed: " + control.AccessibleName);
        }
        var more = Find<Button>(editor, "windowsMore").ContextMenuStrip!;
        Check(more.Items.Count == 2 && more.Items[1].Text == "Önceki taslağı geri getir", "More actions missing.");
        var add = Find<Button>(editor, "windowsAddStep").ContextMenuStrip!;
        Check(add.Items.Count == 3 && add.Items[0].Text == "Uygulamada öğe seç (AltGr)", "Add-step choices missing.");
        string output = Path.GetFullPath(Path.Combine("audit", "sade-1", "ekran")); Directory.CreateDirectory(output);
        void Image(string suffix) { using var bitmap = new Bitmap(size.Width, size.Height); host.DrawToBitmap(bitmap, new Rectangle(Point.Empty, size)); bitmap.Save(Path.Combine(output, $"makrolar-{size.Width}-{dpi}-{suffix}.png")); }
        if (size.Width != 1920 || dpi != 96) Image("adimlar");
        Find<Button>(editor, "windowsTargetSettings").PerformClick(); Application.DoEvents();
        Check(Find<Panel>(editor, "windowsTargetView").Visible && !Find<Panel>(editor, "windowsStepView").Visible, "Target settings did not replace steps.");
        foreach (string name in new[] { "windowsScopeCurrent", "windowsScopeListed", "windowsAskMissingWindow", "windowsBringToFront", "windowsLaunch", "windowsRebind" }) InView(name);
        Find<CheckBox>(editor, "windowsBringToFront").Checked = true;
        Find<CheckBox>(editor, "windowsAskMissingWindow").Checked = false;
        Find<CheckBox>(editor, "windowsLaunch").Checked = true;
        Find<TextBox>(editor, "windowsLaunchArguments").Text = "--fixture";
        Find<NumericUpDown>(editor, "windowsLaunchTimeout").Value = 12;
        Find<RadioButton>(editor, "windowsScopeCurrent").Checked = true;
        var draft = editor.DraftModel;
        Check(draft.BringToFrontBeforeRun && draft.SuppressWindowRescue && draft.LaunchIfNotRunning && draft.LaunchArguments == "--fixture" && draft.LaunchTimeoutMs == 12000 && draft.WindowScope == WindowsWindowScope.CurrentDocument, "Moved events did not edit the same draft.");
        Find<RadioButton>(editor, "windowsScopeListed").Checked = true;
        if (size.Width == 1920 && dpi == 120) Image("hedef");
        Find<Button>(editor, "windowsBackToSteps").PerformClick(); Application.DoEvents();
        Check(cards.SelectedIndex == selected && Find<Panel>(editor, "windowsStepView").Visible && !Find<Panel>(editor, "windowsTargetView").Visible, "Back changed step selection.");
        Check(Find<Label>(editor, "windowsDirty").Visible, "Dirty mark missing from header.");
        Find<Button>(editor, "windowsAdvancedStep").PerformClick(); Check(Find<NumericUpDown>(editor, "windowsTimeout").Visible, "Advanced controls unreachable.");
        Find<NumericUpDown>(editor, "windowsTimeout").Value = 4200; Check(draft.Selected!.TimeoutMs == 4200, "Timeout event detached.");
        Find<Button>(editor, "windowsAdvancedStep").PerformClick();
        editor.Presentation.Sync(1, true, true, "Çizgi kalemi"); Application.DoEvents();
        Check(Find<WindowsEditorStrip>(editor, "windowsEditorStrip").Visible && Find<Button>(editor, "windowsEditorAction").Visible && Find<Button>(editor, "windowsEditorAction").Text == "Seçimi bitir", "Selection controls missing.");
        editor.Presentation.Sync(1, true, false, ""); editor.Presentation.Finish();
        draft.SetKind(WindowsStepKind.SetText); Check(Find<TextBox>(editor, "windowsText").Visible, "Required text hidden.");
        draft.SetKind(WindowsStepKind.ToggleOn); Check(!Find<TextBox>(editor, "windowsText").Visible, "Unneeded text still shown.");
        ((ToolStripMenuItem)add.Items[1]).PerformClick(); Check(draft.Steps.Count == 2 && draft.Selected!.Kind == WindowsStepKind.Delay, "Add-delay menu detached.");
        Check(new WindowsMacroStore(path + ".windows.json").Definitions.Single().Steps.Count == 1, "Unsaved editor changed stored fixture.");
        Console.WriteLine($"SIMPLE_LAYOUT {size.Width}x{size.Height} dpi={dpi}; editor={editor.Size}; library={listSplit.SplitterDistance}; passed");
    }
}
