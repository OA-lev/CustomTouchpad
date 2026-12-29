using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class MacroLibraryVerification
{
    private sealed class BitmapHost : Form { protected override bool ShowWithoutActivation => true; }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, StringBuilder text, IntPtr capacity);
    private static void Click(Control c) => typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, new object[] { EventArgs.Empty });
    internal static void RunCases(Action<string, Action> Case, string folder)
    {
        Case("ui_library_binding_chain_search_and_forms", () => {
            string settingsPath = Path.Combine(folder, "library", "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            var settings = new JsonVeriModeli(); settings.ozel_sablonlar["Daire"] = new();
            using var service = new WindowsMacroService(settingsPath + ".windows.json", () => throw new InvalidOperationException("No external driver"), () => true);
            var profile = new ProfileStore(settingsPath); profile.Initialize(settings, service);
            service.CatalogChanged += () => profile.Synchronize(settings, service.AutomationDefinitions);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            int forms = 0; string? opened = null;
            using var library = new MacroLibraryPage(service, profile, editor, () => Array.Empty<string>(), (kind, id) => { forms++; opened = id; });
            using var bindings = new ProfileBindingsPage(profile, service, () => settings);
            string? linked = null; library.BindRequested += id => { linked = id; bindings.BeginForMacro(id); };
            bindings.BindingsChanged += library.RefreshLibrary;
            library.CreateMacro(ProfileMacroKind.Windows); library.BindCurrent();
            Check(linked == null, "Unsaved macro navigated.");
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); plan.Name = "Kütüphane örneği";
            editor.DraftModel.Load(plan); service.Save(plan); library.RefreshLibrary();
            library.BindCurrent();
            Check(linked != null && Find<ComboBox>(bindings, "bindingMacro").SelectedItem != null, "Binding macro not selected.");
            Check(Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex == -1, "Trigger must remain user choice.");
            Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex = 0;
            Click(Find<Button>(bindings, "bindingSave"));
            Check(profile.Snapshot().Bindings.Count == 1, "Binding save failed.");
            Check(library.Entries.Single().Gestures.Length > 0 && Find<Label>(editor, "windowsBoundGestures").Text.StartsWith("Bağlı jest: "), "Binding labels stale.");
            library.RefreshLibrary(); Check(editor.DraftModel.Id == plan.Id, "Return lost editor selection.");
            library.BindCurrent();
            Check(Find<DataGridView>(bindings, "profileBindings").SelectedRows.Count == 1, "Existing row not selected.");
            Check(Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex == -1, "Existing row overwrote new edit.");
            Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex = 1; Click(Find<Button>(bindings, "bindingSave"));
            Check(profile.Snapshot().Bindings.Count == 2, "New edit overwrote existing binding.");
            var search = Find<TextBox>(library, "macroLibrarySearch");
            search.Text = "kütüphane"; Check(library.Entries.Count == 1, "Name search failed.");
            search.Text = plan.Target.Title; Check(library.Entries.Count == 1, "Target search failed.");
            search.Text = "not-found"; Check(library.Entries.Count == 0, "Search did not filter."); search.Clear();
            var system = new AutomationMacroDefinition { Name = "Sistem örneği", Target = new(AutomationTechnology.System), Steps = new() { new(WindowsStepKind.Delay, null, "50") { AvailableActions = new[] { WindowsStepKind.Delay } } } };
            var electron = AutomationVerification.Plan(AutomationVerification.Target(), WindowsStepKind.InvokeElement); electron.Name = "Electron örneği";
            service.Save(system); service.Save(electron); library.RefreshLibrary();
            Check(library.Entries.Select(e => e.Macro.Kind).Distinct().Count() == 3, "Mixed catalog incomplete.");
            search.Text = "Daire"; Check(library.Entries.Count == 1, "Gesture name search failed."); search.Clear();
            foreach (var kind in new[] { ProfileMacroKind.System, ProfileMacroKind.Electron }) {
                var reference = library.Entries.Single(e => e.Macro.Kind == kind).Macro;
                library.SelectMacro(reference); library.EditSelected(); Check(opened == reference.StoreId, "Wrong modal selection."); library.CreateMacro(kind); Check(opened == null, "New reused saved modal.");
            }
            Check(forms == 4, "Modal dispatch count.");
            editor.DraftModel.SetName("Kaydedilmedi"); library.CreateMacro(ProfileMacroKind.Windows);
            editor.DraftModel.RestorePrevious(); Check(editor.DraftModel.Name == "Kaydedilmedi", "New macro lost dirty draft recovery.");
        });
        Case("ui_library_binding_navigation_ignores_other_rows", () => {
            string path = Path.Combine(folder, "existing-bindings", "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var settings = new JsonVeriModeli();
            using var service = new WindowsMacroService(path + ".windows.json", () => throw new InvalidOperationException("No external driver"), () => true);
            var profile = new ProfileStore(path); profile.Initialize(settings, service);
            var first = WindowsVerification.Plan(WindowsStepKind.InvokeElement); var second = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            service.Save(first); service.Save(second); profile.Synchronize(settings, service.AutomationDefinitions);
            var doc = profile.Snapshot();
            profile.SaveBinding(new BindingDefinition { MacroId = doc.Macros.Single(m => m.StoreId == first.Id).Id, TriggerRef = TriggerRef.Tap(1, 1) });
            using var bindings = new ProfileBindingsPage(profile, service, () => settings);
            bindings.BeginForMacro(doc.Macros.Single(m => m.StoreId == second.Id).Id);
            Check(Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex == -1, "An unrelated grid row replaced the new binding edit.");
            Find<ComboBox>(bindings, "bindingTrigger").SelectedIndex = 1;
            Click(Find<Button>(bindings, "bindingSave"));
            Check(profile.Snapshot().Bindings.Count == 2, "Unrelated binding was overwritten.");
        });
        foreach (var size in new[] { new Size(1280, 800), new Size(900, 650) }) {
            var dimensions = size;
            Case("ui_library_bitmap_" + size.Width, () => RunIsolatedBitmap(dimensions, folder));
        }
    }

    private static void RunIsolatedBitmap(Size size, string folder)
    {
        // WinForms caches process DPI before these cases run. A fresh process is required for a real 100% bitmap.
        string executable = Path.ChangeExtension(typeof(MacroLibraryVerification).Assembly.Location, ".exe");
        var start = new System.Diagnostics.ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory
        };
        foreach (string arg in new[] { "--library-bitmap-test", size.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
            size.Height.ToString(System.Globalization.CultureInfo.InvariantCulture), Path.GetFullPath(folder) }) start.ArgumentList.Add(arg);
        using var child = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Bitmap test process did not start.");
        var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(60000)) { child.Kill(entireProcessTree: true); throw new TimeoutException("Offscreen bitmap test timed out."); }
        string stdout = output.GetAwaiter().GetResult(), stderr = error.GetAwaiter().GetResult();
        Console.Write(stdout);
        Check(child.ExitCode == 0, "Isolated bitmap test failed: " + stderr + stdout);
    }

    internal static int RunBitmapWorker(string[] args)
    {
        try {
            if (args.Length != 3 || !int.TryParse(args[0], out int width) || !int.TryParse(args[1], out int height)
                || !((width == 1280 && height == 800) || (width == 900 && height == 650)))
                throw new ArgumentException("Bitmap test requires 1280x800 or 900x650 and an isolated audit folder.");
            string folder = Path.GetFullPath(args[2]);
            string audit = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "audit")) + Path.DirectorySeparatorChar;
            if (!folder.StartsWith(audit, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Bitmap test data must stay under audit.");
            Check(Application.SetHighDpiMode(HighDpiMode.DpiUnaware), "Bitmap worker DPI must be configured before WinForms initialization.");
            Application.EnableVisualStyles();
            DrawBitmap(new Size(width, height), folder);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void DrawBitmap(Size size, string folder)
    {
        string path = Path.Combine(folder, "library-" + size.Width, "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var service = new WindowsMacroService(path + ".windows.json", () => throw new InvalidOperationException("No external driver"), () => true);
        var profile = new ProfileStore(path); profile.Initialize(new JsonVeriModeli(), service);
        var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); service.Save(plan); profile.Synchronize(new JsonVeriModeli(), service.AutomationDefinitions);
        using var editor = new WindowsMacroPage(service, () => Array.Empty<string>()); editor.DraftModel.Load(plan);
        using var library = new MacroLibraryPage(service, profile, editor, () => Array.Empty<string>(), (_, _) => { });
        library.ShowDetailedEditor();
        using var host = new BitmapHost { Size = size, AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
        host.Controls.Add(library); host.Show(); Application.DoEvents(); UiTheme.Apply(host); host.PerformLayout();
        Check(host.DeviceDpi == 96 && editor.DeviceDpi == 96, "100% bitmap fixture must use 96 DPI.");
        var search = Find<TextBox>(library, "macroLibrarySearch");
        var cue = new StringBuilder(128); SendMessage(search.Handle, 0x1502, cue, (IntPtr)cue.Capacity);
        Check(search.PlaceholderText == "Makro, uygulama ya da jest ara" && cue.ToString() == search.PlaceholderText, "Native cue banner missing.");
        var list = Find<ListBox>(library, "macroLibraryList"); list.SelectedIndex = 0; library.ShowDetailedEditor();
        int height = list.GetItemHeight(0); var selection = (MacroLibraryPage.Entry)list.SelectedItem!;
        bool SameMacro() => list.SelectedItem is MacroLibraryPage.Entry selected && selected.Macro.Id == selection.Macro.Id;
        using (var larger = new Font(list.Font.FontFamily, list.Font.Size * 1.5f)) {
            var original = list.Font; list.Font = larger; Application.DoEvents();
            Check(list.GetItemHeight(0) > height && SameMacro(), "Font measurement lost height/selection: before=" + height + "; after=" + list.GetItemHeight(0) + "; selected=" + (SameMacro()));
            list.Font = original;
        }
        var split = Find<SplitContainer>(library, "macroLibrarySplit"); int distance = split.SplitterDistance;
        split.SplitterDistance = split.Panel1MinSize; Application.DoEvents();
        Check(list.GetItemHeight(0) == height && SameMacro(), "Narrow width clipped or rebuilt the single-line rows.");
        split.SplitterDistance = distance; Application.DoEvents();
        var header = Find<TableLayoutPanel>(editor, "windowsTargetSummary"); var delete = Find<Button>(editor, "windowsDelete");
        Check(header.RowCount == 2 && header.Height <= Math.Max(Find<TextBox>(editor, "windowsName").Height, Find<Button>(editor, "windowsRun").Height) + Find<Button>(editor, "windowsTargetSettings").Height + 12, "Header exceeds two compact rows: " + header.Height);
        Check(!delete.Visible && delete.AccessibleName == "Kaydı sil" && Find<Button>(editor, "windowsMore").Visible, "Delete menu/accessibility changed.");
        Check(Find<TableLayoutPanel>(editor, "windowsEditorLayout").GetRowHeights()[1] == 0, "Empty record toolbar still consumes space.");
        var viewport = Find<Panel>(editor, "windowsViewport");
        var layout = Find<TableLayoutPanel>(editor, "windowsEditorLayout");
        string geometry = $"viewport={viewport.Height}; host={host.Size}/{host.ClientSize}; editor={editor.Size}; dpi={host.DeviceDpi}; font={editor.Font.Size}; rows={string.Join(",", layout.GetRowHeights())}";
        Console.WriteLine("LIBRARY_LAYOUT " + size.Width + " " + geometry);
        Check(viewport.Height >= 240, "Step cards did not gain header space: " + geometry);
        using var bitmap = new Bitmap(size.Width, size.Height); host.DrawToBitmap(bitmap, new Rectangle(Point.Empty, size));
        string output = Path.Combine(Environment.CurrentDirectory, "audit", "arayuz-3", "ekran"); Directory.CreateDirectory(output);
        bitmap.Save(Path.Combine(output, "makrolar-" + size.Width + ".png"));
        Check(editor.Width >= 430 && Find<ListBox>(library, "macroLibraryList").Width >= 160, "Library/editor clipped.");
    }
}
