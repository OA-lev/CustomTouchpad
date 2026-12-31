using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

// Offscreen own controls + a fake external provider. No hook is armed and no application receives input.
internal static class WindowsUiVerification
{
    private sealed class PreviewHost : Form { protected override bool ShowWithoutActivation => true; }
    private sealed class PreviewTree : WindowsTreeForm
    {
        public PreviewTree(WindowsDraft draft) : base(draft) { }
        public override void PositionBeside(Rectangle bounds, Form? owner) => Location = new Point(-20000, -20000);
    }
    private sealed class Driver : IWindowsDriver
    {
        public WindowsInspection Inspection = null!;
        public Exception? InspectionError, ExecutionError;
        public int Executions, Inspections, WindowContextReads;
        public ManualResetEventSlim? InspectionStarted, InspectionGate;
        public Func<int, WindowsInspection>? InspectionProvider;
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) {
            token.ThrowIfCancellationRequested(); int number = Interlocked.Increment(ref Inspections);
            if (number == 1) { InspectionStarted?.Set(); InspectionGate?.Wait(token); }
            if (InspectionError != null) throw InspectionError;
            return InspectionProvider?.Invoke(number) ?? Inspection;
        }
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsInspection ReadWindowContext(IntPtr window, WindowsWindowTarget expected, CancellationToken token)
        {
            Interlocked.Increment(ref WindowContextReads); InspectionStarted?.Set(); InspectionGate?.Wait(token); token.ThrowIfCancellationRequested();
            if (InspectionError != null) throw InspectionError;
            return Inspection;
        }
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) { token.ThrowIfCancellationRequested(); if (ExecutionError != null) throw ExecutionError; Executions++; return new(true, "Yalıtılmış kontrol doğrulandı."); }
        public void Dispose() { }
    }
    private static readonly WindowsWindowTarget Target = new(41, 1001, 123456,
        Path.Combine(Environment.SystemDirectory, "windows-fixture.exe"), "FixtureWindow", "Örnek uygulama") { FrameworkId = "WinForm", Technology = "Windows Forms" };
    private static WindowsElementInfo Editor()
    {
        var selector = new WindowsElementSelector("edit-1", "message", "Edit", "EDIT", "Mesaj") {
            ScopeClassName = "FixtureWindow", Ancestors = new() { new("panel", "Pane", "Panel", "İçerik") },
            SelectedTabs = new() { new("doc", "TabItem", "Tab", "Belge") }, SelectedTabRuntimeIds = new() { "tab-1" },
        };
        return new("edit-1", "panel", 2, "Mesaj", "Edit", selector, new Rectangle(20, 40, 200, 100), true, true,
            "Bu alan metin değiştirme, sona ekleme ve metin doğrulama sunuyor.") {
            Actions = new() { WindowsStepKind.SetText, WindowsStepKind.AppendText, WindowsStepKind.ClearText, WindowsStepKind.WaitForText, WindowsStepKind.WaitForElement },
        };
    }
    private static WindowsElementInfo ActionElement() => new("button-1", null, 1, "Gönder", "Button",
        new WindowsElementSelector("button-1", "send", "Button", "BUTTON", "Gönder") { ScopeClassName = "FixtureWindow" },
        new Rectangle(40, 160, 90, 30), false, false, "Bu düğme çalıştırma ve görünmesini bekleme işlemlerini sunuyor.") {
            CanInvoke = true, Actions = new() { WindowsStepKind.InvokeElement, WindowsStepKind.WaitForElement },
        };
    private static WindowsInspection Snapshot(WindowsElementInfo selected) => new(Target, new[] { Editor(), ActionElement(), selected }.DistinctBy(e => e.Selector.RuntimeId).ToArray(), "Yalıtılmış uygulama.") { PointElement = selected };
    private static void Check(bool condition, string text) { if (!condition) throw new InvalidOperationException(text); }
    private static void Pump(Task task)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && timer.ElapsedMilliseconds < 8000) { Application.DoEvents(); Thread.Sleep(3); }
        if (!task.IsCompleted) throw new TimeoutException("Arayüz işlemi tamamlanmadı.");
        task.GetAwaiter().GetResult(); Application.DoEvents();
    }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static PreviewHost Host(Control page, Size size)
    {
        var host = new PreviewHost { Size = size, Location = new Point(-20000, -20000), StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
        host.Controls.Add(page); host.Show(); Application.DoEvents(); return host;
    }
    private static void Image(Form form, string path)
    {
        using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(path);
    }
    public static void RunCases(Action<string, Action> Case, string folder)
    {
        MacroLibraryVerification.RunCases(Case, folder);
        WindowsSimpleEditorVerification.RunCases(Case, folder);
        string root = Path.Combine(folder, "ui"); Directory.CreateDirectory(root);
        string Profile() => Path.Combine(root, Guid.NewGuid().ToString("N"), "macros.json");
        foreach (var size in new[] { new Size(660, 530), new Size(760, 640) }) {
            var dimensions = size;
            Case("ui_window_scope_controls_layout_" + dimensions.Width, () => {
                using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
                using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
                using var host = Host(page, dimensions); page.DraftModel.Load(WindowsVerification.Plan(WindowsStepKind.InvokeElement));
                var current = Find<RadioButton>(page, "windowsScopeCurrent"); var listed = Find<RadioButton>(page, "windowsScopeListed");
                var ask = Find<CheckBox>(page, "windowsAskMissingWindow");
                Check(ask.Checked && ask.Text == "Pencere bulunamazsa sor", "Rescue default checkbox missing.");
                ask.Checked = false; Check(page.DraftModel.SuppressWindowRescue, "Suppression not bound.");
                ask.Checked = true; Check(!page.DraftModel.SuppressWindowRescue, "Re-enable failed.");
                Check(listed.Checked && !current.Checked && current.Text == "Hangi belge açıksa onda çalış" && listed.Text == "Yalnız bu pencerede çalış", "Scope radios/defaults missing.");
                for (int i = 0; i < 16; i++) page.DraftModel.AddExtraWindow(new(new string('ğ', 2048), new() { new("", "TabItem", "", "Ek belge") }, DateTimeOffset.Now.ToString("O")));
                Find<Button>(page, "windowsTargetSettings").PerformClick(); host.PerformLayout(); Application.DoEvents();
                var settings = Find<TableLayoutPanel>(page, "windowsScopeSettings"); var extras = Find<FlowLayoutPanel>(page, "windowsExtraWindows");
                var add = Find<Button>(page, "windowsAddExtraWindow"); var view = Find<Panel>(page, "windowsViewport");
                Check(extras.Controls.Count == 16 && extras.AutoScroll && view.AutoScroll && view.Height > 0 && !add.Enabled, "Extra list/limit/scroll missing.");
                Check(settings.Right <= settings.Parent!.ClientSize.Width && current.Right <= settings.ClientSize.Width && add.Right <= settings.ClientSize.Width, "Scope controls overflow horizontally.");
                foreach (Control row in extras.Controls) Check(row.Right <= extras.ClientSize.Width && row.Controls[1].Right <= row.ClientSize.Width && row.Controls[1].Bottom <= row.ClientSize.Height, "Extra row overflow: " + row.Bounds + "; button=" + row.Controls[1].Bounds);
                var save = Find<Button>(page, "windowsSave");
                var saveBounds = page.RectangleToClient(save.RectangleToScreen(save.ClientRectangle));
                var viewBounds = page.RectangleToClient(view.RectangleToScreen(view.ClientRectangle));
                Check(saveBounds.Bottom <= viewBounds.Top && saveBounds.Bottom <= page.ClientSize.Height, "Footer overflow.");
                Find<Button>(page, "windowsRemoveExtra0").PerformClick(); Check(page.DraftModel.ExtraWindows.Count == 15 && add.Enabled, "Remove failed.");
                current.Checked = true; Check(page.DraftModel.WindowScope == WindowsWindowScope.CurrentDocument && !extras.Visible && !add.Visible, "Current scope not bound.");
                using var tree = new WindowsTreeForm(page.DraftModel);
                Check(Find<Label>(tree, "windowsTreeState").Text.Contains("Hangi belge açıksa onda çalış"), "Small editor scope missing.");
                listed.Checked = true; Check(extras.Visible && page.DraftModel.ExtraWindows.Count == 15, "Scope switch lost extras.");
            });
        }
        Case("ui_window_scope_add_same_app_save_other_app_cancel", () => {
            string path = Profile(); var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            WindowsInspection SnapshotFor(WindowsWindowTarget target) => new(target, new[] { new WindowsElementInfo("0", null, 0, target.Title, "Window",
                new("root", "", "Window", target.ClassName, target.Title) { SelectedTabs = new() { new("", "TabItem", "", "Ek sekme") } }, Rectangle.Empty, false, false, "") }, "");
            var driver = new Driver { Inspection = SnapshotFor(plan.Target with { Handle = 998, Title = "Ek pencere" }) };
            using var service = new WindowsMacroService(path, () => driver, () => true); service.Save(plan);
            byte[] before = File.ReadAllBytes(path);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
            using var host = Host(page, new Size(760, 640)); page.DraftModel.Load(plan);
            Pump(page.AddExtraWindowAsync((IntPtr)998));
            Check(page.DraftModel.ExtraWindows.Single().SelectedTabs.Single().Name == "Ek sekme" && page.DraftModel.Steps.Count == 1
                && page.DraftModel.Dirty && driver.WindowContextReads == 1 && driver.Inspections == 0 && driver.Executions == 0, "Window picker inspected/recorded an element.");
            Check(before.SequenceEqual(File.ReadAllBytes(path)), "Unsaved extra wrote profile.");
            driver.Inspection = SnapshotFor(plan.Target with { ExecutablePath = @"C:\Other\Other.exe" }); Pump(page.AddExtraWindowAsync((IntPtr)999));
            Check(page.DraftModel.ExtraWindows.Count == 1 && Find<Label>(page, "windowsStatus").Text.Contains("Aynı uygulamanın"), "Other application accepted.");
            using var entered = new ManualResetEventSlim(); using var gate = new ManualResetEventSlim();
            driver.InspectionStarted = entered; driver.InspectionGate = gate;
            var pending = page.AddExtraWindowAsync((IntPtr)998);
            Check(entered.Wait(1000), "Window read not started.");
            Find<Button>(page, "windowsCancel").PerformClick(); gate.Set(); Pump(pending);
            Check(page.DraftModel.ExtraWindows.Count == 1 && before.SequenceEqual(File.ReadAllBytes(path)), "Cancelled selection changed draft/disk.");
            Find<Button>(page, "windowsSave").PerformClick();
            Check(new WindowsMacroStore(path).Definitions.Single().ExtraWindows.Count == 1 && !page.DraftModel.Dirty, "Save lost extra.");
            Check(!AltGrWindowPicker.IsAnyArmed && driver.Executions == 0, "UI test armed hook or dispatched.");
        });
        Case("ui_name_rule_controls_effect_note_and_calibration", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => false);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(760, 640));
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            page.DraftModel.Load(plan);
            var match = Find<ComboBox>(page, "windowsNameMatch"); var pattern = Find<TextBox>(page, "windowsNamePattern");
            Check(!match.Enabled && !pattern.Enabled && Find<Label>(page, "windowsNameNote").Text.Contains("ad kullanılmıyor"), "Identifying id had editable name.");
            plan.Steps[0] = plan.Steps[0] with { Element = plan.Steps[0].Element with { AutomationId = "" }, Calibration = WindowsCalibrationState.Confirmed };
            page.DraftModel.Load(plan);
            Check(match.Enabled && match.SelectedIndex == 0 && !pattern.Enabled && pattern.Text == plan.Steps[0].Element.Name, "Exact not prefilled/disabled.");
            match.SelectedIndex = 1; pattern.Text = "Baş";
            Check(page.DraftModel.Selected!.Element.NameMatch == WindowsNameMatch.Contains && page.DraftModel.Selected.Element.NamePattern == "Baş"
                && page.DraftModel.Selected.Calibration == WindowsCalibrationState.None && pattern.Enabled, "UI rule not saved/reset.");
            pattern.Text = "x"; Check(!page.DraftModel.Ready && Find<Label>(page, "windowsNameNote").Text.Contains("2–512"), "Invalid pattern UI hid error.");
            Check(driver.Executions == 0, "Rule editor dispatched.");
        });
        Case("ui_locate_both_editors_small_host_and_non_element_disabled", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => false);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(660, 530));
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); page.DraftModel.Load(plan);
            var locate = Find<Button>(page, "windowsLocate"); var tryButton = Find<Button>(page, "windowsTry"); var stop = Find<Button>(page, "windowsCancel");
            Check(locate.Enabled && locate.Left >= tryButton.Right && !stop.Visible, "Step actions or idle stop visibility changed.");
            using var tree = new PreviewTree(page.DraftModel) { Size = new Size(340, 420) }; tree.CreateControl(); tree.PerformLayout();
            var small = Find<Button>(tree, "windowsTreeLocate");
            Check(small.Enabled && small.Right <= small.Parent!.ClientSize.Width && small.Left >= 0, "Small editor locate overflow.");
            Check(Find<TextBox>(page, "windowsNamePattern").Parent!.ClientSize.Width > 0, "Name editor collapsed.");
            plan.Steps[0] = plan.Steps[0] with { Kind = WindowsStepKind.Delay, Text = "500", AvailableActions = new() { WindowsStepKind.Delay } };
            page.DraftModel.Load(plan); Check(!locate.Enabled && !small.Enabled, "Non-element locate enabled.");
            Check(driver.Executions == 0, "UI sent action.");
        });
        Case("ui_locate_diagnostic_status_panel_without_approval_or_dispatch", () => {
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            var selected = ActionElement() with { Selector = plan.Steps[0].Element, Bounds = new Rectangle(-20000, -20000, 50, 30) };
            var driver = new Driver { Inspection = new(plan.Target, new[] { selected }, "fixture") };
            using var service = new WindowsMacroService(Profile(), () => driver, () => false);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(760, 640)); page.DraftModel.Load(plan);
            Pump(page.LocateSelectedAsync());
            Check(Find<Label>(page, "windowsStatus").Text.Contains("Bulundu: 1 öğe") && Find<Label>(page, "windowsStatus").Text.Contains("gösterilemiyor")
                && page.DraftModel.Selected!.Calibration == plan.Steps[0].Calibration && driver.Executions == 0 && driver.Inspections == 1, "UI locate dispatched/approved/looped or lost status.");
        });
        Case("ui_launch_settings_edit_load_reset_and_note", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            page.DraftModel.Load(WindowsVerification.Plan(WindowsStepKind.WaitForElement));
            var launch = Find<CheckBox>(page, "windowsLaunch"); var args = Find<TextBox>(page, "windowsLaunchArguments"); var seconds = Find<NumericUpDown>(page, "windowsLaunchTimeout");
            Check(!launch.Checked && !args.Enabled && !seconds.Enabled && seconds.Value == 15, "Launch defaults not visible.");
            launch.Checked = true; args.Text = "--inprivate"; seconds.Value = 60;
            var saved = page.DraftModel.Definition();
            Check(saved.LaunchIfNotRunning && saved.LaunchArguments == "--inprivate" && saved.LaunchTimeoutMs == 60000
                && Find<Label>(page, "windowsLaunchNote").Text.Contains("Example.exe başlatılır"), "Launch UI lost values/note.");
            page.DraftModel.New(); Check(!launch.Checked && args.Text == "" && seconds.Value == 15, "New draft kept launch fields.");
            page.DraftModel.Load(saved); Check(launch.Checked && args.Text == "--inprivate" && seconds.Value == 60, "Load did not refresh launch controls.");
            Check(driver.Executions == 0, "Editing launch options executed actions.");
        });
        Case("ui_launch_small_host_settings_stay_inside_scroll_viewport", () => {
            using var service = new WindowsMacroService(Profile(), () => new Driver(), () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(660, 530));
            Find<Button>(page, "windowsTargetSettings").PerformClick(); host.PerformLayout(); Application.DoEvents();
            var settings = Find<TableLayoutPanel>(page, "windowsLaunchSettings"); var args = Find<TextBox>(page, "windowsLaunchArguments");
            var view = Find<Panel>(page, "windowsViewport");
            Check(view.AutoScroll && view.Height > 0 && args.Left >= 0 && args.Right <= settings.ClientSize.Width
                && args.Width >= 100 && settings.Right <= settings.Parent!.ClientSize.Width, $"Launch settings overflowed small host: viewport={view.Bounds}; args={args.Bounds}; settings={settings.Bounds}; parent={settings.Parent!.ClientSize}");
        });
        Case("ui_continuity_record_refusal_and_notice_visible_in_both_editors", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            PreviewTree? sidecar = null;
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => sidecar = new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            var unnamed = ActionElement() with { Selector = new("anonymous", "", "Button", "", "") { Web = true, FrameworkId = "Chrome", WebHost = "https://fixture.test" } };
            driver.Inspection = Snapshot(unnamed) with { Notice = "Deneme: ağaç sınırına ulaşıldı.", Complete = false };
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            var status = Find<Label>(page, "windowsStatus"); var main = Find<TextBox>(page, "windowsDiagnosticsText");
            Check(page.DraftModel.Steps.Count == 1 && status.Text.Contains("kalıcı kimliği") && main.Text.Contains("ağaç sınırına")
                && main.Text == Find<TextBox>(sidecar!, "windowsDiagnosticsText").Text, "record rejection or notice missing from user feedback");
            Check(driver.Executions == 0, "Recording dispatched an action.");
        });
        Case("ui_continuity_missing_window_refusal_allows_explicit_retry", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()), ExecutionError = new WindowsOperationException("fixture açık değil; önce pencereyi açın.") };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170))); Pump(page.RunDraftAsync());
            Check(driver.Executions == 0 && !page.DraftModel.Stale && Find<Button>(page, "windowsRun").Enabled, "missing window permanently locked a rediscoverable draft");
            driver.ExecutionError = null; Pump(page.RunDraftAsync());
            Check(driver.Executions == 1 && page.DraftModel.Ready, "explicit retry did not resume after the window became available");
        });
        Case("ui_continuity_wait_only_step_is_explicit", () => {
            var wait = ActionElement() with { Actions = new() { WindowsStepKind.WaitForElement, WindowsStepKind.WaitForElementGone } };
            var driver = new Driver { Inspection = Snapshot(wait) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            string status = Find<Label>(page, "windowsStatus").Text;
            Check(page.DraftModel.Steps.Single().Kind == WindowsStepKind.Unsupported && !page.DraftModel.Ready && status.Contains("Dene") && status.Contains("üst öğeyi seçin"), "actionless element silently became a wait step");
        });
        foreach (string kind in new[] { "MenuItem", "Popup", "#32768" }) {
            string popup = kind;
            foreach (bool disappeared in new[] { false, true }) {
                bool closed = disappeared;
                Case("fix11_menu_preview_" + popup + "_closed_" + closed, () => {
                    var button = ActionElement();
                    var menu = button with { ControlType = popup == "MenuItem" ? "MenuItem" : "Button",
                        Selector = button.Selector with { RuntimeId = "menu-item", ControlType = popup == "MenuItem" ? "MenuItem" : "Button",
                            ScopeIsMain = popup != "#32768", ScopeClassName = popup == "MenuItem" ? Target.ClassName : popup } };
                    var expected = Snapshot(menu);
                    var driver = new Driver { Inspection = closed ? Snapshot(button) : expected };
                    using var service = new WindowsMacroService(Profile(), () => driver, () => true);
                    using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
                    using var host = Host(page, new Size(900, 720));
                    var point = new Point(50, 170);
                    page.RememberPreview(expected, point);
                    // A later hover snapshot of the page behind the dismissed menu must not erase the evidence.
                    if (closed) page.RememberPreview(driver.Inspection, point);
                    Pump(page.PickAtAsync((IntPtr)Target.Handle, point));
                    Check(driver.Executions == 0, "Picker dispatched input");
                    if (closed) {
                        Check(page.DraftModel.Steps.Count == 0 && !page.DraftModel.Ready, "Wrong background item recorded ready");
                        Check(Find<Label>(page, "windowsStatus").Text.Contains(WindowsRecording.MenuClosed), "Menu closure notice missing");
                    }
                    else Check(page.DraftModel.Steps.Count == 1 && page.DraftModel.Steps[0].Element.RuntimeId == "menu-item", "Unchanged menu item rejected");
                });
            }
        }
        Case("fix11_menu_hover_leaving_bounds_allows_normal_selection", () => {
            var button = ActionElement();
            var menu = button with { Bounds = new Rectangle(10, 10, 30, 30),
                Selector = button.Selector with { RuntimeId = "old-menu", ControlType = "MenuItem" } };
            var driver = new Driver { Inspection = Snapshot(button) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            page.RememberPreview(Snapshot(menu), new Point(20, 20));
            page.RememberPreview(driver.Inspection, new Point(50, 170));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            Check(page.DraftModel.Steps.Count == 1, "Stale popup evidence blocked a different point");
        });
        Case("ui_continuity_busy_pick_without_preview_reports_retry", () => {
            using var started = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var driver = new Driver { Inspection = Snapshot(Editor()), InspectionStarted = started, InspectionGate = release };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Task first = page.PickAtAsync((IntPtr)Target.Handle, new Point(30, 50));
            try {
                Check(started.Wait(1000), "fake inspector did not start");
                Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
                Check(Find<Label>(page, "windowsStatus").Text.Contains("Önceki öğe inceleniyor"), "busy click disappeared silently");
            } finally { release.Set(); }
            Pump(first); Check(page.DraftModel.Steps.Count == 1 && driver.Inspections == 2, "unverified coordinate was queued");
        });
        Case("ui_continuity_one_queued_pick_revalidates_original_identity", () => {
            foreach (bool changed in new[] { false, true }) {
                using var started = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
                var expected = Snapshot(ActionElement());
                var actual = changed ? Snapshot(ActionElement() with { Selector = ActionElement().Selector with { RuntimeId = "replacement-button" } }) : expected;
                var driver = new Driver { Inspection = Snapshot(Editor()), InspectionStarted = started, InspectionGate = release,
                    InspectionProvider = n => n <= 2 ? Snapshot(Editor()) : actual };
                using var service = new WindowsMacroService(Profile(), () => driver, () => true);
                using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
                using var host = Host(page, new Size(900, 720));
                Task first = page.PickAtAsync((IntPtr)Target.Handle, new Point(30, 50));
                try {
                    Check(started.Wait(1000), "fake inspector did not start");
                    Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170), expectedPreview: expected));
                    Check(Find<Label>(page, "windowsStatus").Text.Contains("sıraya alındı"), "proved click was not queued");
                    Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170), expectedPreview: expected));
                    Check(Find<Label>(page, "windowsStatus").Text.Contains("Yeni tık eklenmedi"), "queue accepted more than one click");
                } finally { release.Set(); }
                Pump(first);
                Check(page.DraftModel.Steps.Count == (changed ? 1 : 2) && driver.Inspections == 4 && driver.Executions == 0, "queued pick lost, duplicated, or accepted a replacement element");
            }
        });
        Case("ui_runtime_tap_refusal_reaches_both_diagnostic_views", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            PreviewTree? sidecar = null;
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => sidecar = new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            string before = Program.Status;
            try {
                Program.SetStatus("Komut engellendi: Bölge 1 • AltGr ile öğe seçimi açık. Esc ile bitirin.");
                Application.DoEvents();
                var main = Find<TextBox>(page, "windowsDiagnosticsText");
                Check(main.Text.Contains("Dokunuş / bağ / çalışma") && main.Text.Contains("Esc ile bitirin")
                    && main.Text == Find<TextBox>(sidecar!, "windowsDiagnosticsText").Text, "runtime refusal is absent from diagnostics");
                Check(page.DraftModel.Diagnostics.LastIssue.Contains("Komut engellendi"), "runtime block not marked as issue");
                Check(driver.Executions == 0 && page.DraftModel.Steps.Count == 1, "diagnostic reporting dispatched or changed draft");
            } finally { Program.SetStatus(before); }
        });
        Case("ui_explicit_new_window_inserts_marker_and_keeps_original_steps", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            PreviewTree? tree = null;
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => tree = new PreviewTree(draft));
            using var host = Host(page, new Size(1080, 850));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            driver.Inspection = Snapshot(ActionElement()) with { Target = Target with { Handle = 42, Title = "Yeni pencere" } };
            Pump(page.PickAtAsync((IntPtr)42, new Point(50, 170), newWindow: true));
            Check(page.DraftModel.Target == Target && page.DraftModel.Steps.Count == 3 && page.DraftModel.Ready, "original target overwritten or transition not added");
            Check(Find<ListBox>(page, "windowsSteps").Items[1]!.ToString()!.Contains("YENİ PENCERE"), "transition not visible in editor");
            Check(Find<Button>(tree!, "windowsTreeNewWindow").Visible && Find<Button>(page, "windowsNewWindow").Enabled, "new window action unavailable");
            page.DraftModel.Select(1); Application.DoEvents();
            Check(Find<TextBox>(page, "windowsText").Text == "Yeni pencere" && Find<TextBox>(page, "windowsText").Enabled, "window title cannot be edited");
            Image(host, Path.Combine(root, "new-window-transition.png"));
        });
        Case("ui_second_pick_failure_visible_in_both_editors_and_preserves_first_step", () => {
            var driver = new Driver { Inspection = Snapshot(ActionElement()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            PreviewTree? sidecar = null;
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => sidecar = new PreviewTree(draft));
            using var host = Host(page, new Size(900, 720));
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            Check(page.DraftModel.Steps.Count == 1 && sidecar != null, "first pick was not recorded");
            driver.InspectionError = new InvalidOperationException("Deneme: sonraki sayfanın öğesi okunamadı.");
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            var mainLog = Find<TextBox>(page, "windowsDiagnosticsText");
            var sideLog = Find<TextBox>(sidecar!, "windowsDiagnosticsText");
            Check(mainLog.ReadOnly && sideLog.ReadOnly && mainLog.Text == sideLog.Text, "diagnostics not shared by both editors");
            Check(mainLog.Text.Contains("Noktadaki öğeyi inceleme") && mainLog.Text.Contains("InvalidOperationException")
                && mainLog.Text.Contains("sonraki sayfanın öğesi okunamadı") && mainLog.Text.Contains("adım=1"), "failure lost stage, cause or draft count");
            Check(page.DraftModel.Steps.Count == 1 && Find<Button>(page, "windowsPick").Enabled, "failed second pick damaged draft or locked picker");
            Find<Button>(page, "windowsProblemDetails").PerformClick();
            Find<Button>(page, "windowsDiagnosticsDetails").PerformClick();
            Check(mainLog.Visible, "diagnostic details cannot be opened");
            string lastIssue = page.DraftModel.Diagnostics.LastIssue;
            driver.InspectionError = null;
            driver.Inspection = Snapshot(ActionElement()) with { Target = Target with { Handle = 42 } };
            Pump(page.PickAtAsync((IntPtr)42, new Point(50, 170)));
            Check(page.DraftModel.Steps.Count == 3 && mainLog.Text.Contains("Uygulama değişti")
                && page.DraftModel.Steps[1].WindowSection, "window change was not recorded as a visible section");
            page.DraftModel.Diagnostics.Record("Durum", "Yeni bilgi");
            Check(page.DraftModel.Diagnostics.LastIssue == lastIssue, "successful section notice erased last failure");
            Image(host, Path.Combine(root, "diagnostics-second-pick.png"));
            Find<Button>(page, "windowsDiagnosticsClear").PerformClick();
            Check(mainLog.Text.Length == 0 && sideLog.Text.Length == 0 && page.DraftModel.Steps.Count == 3, "clear did not synchronize or erased draft");
        });
        Case("ui_pick_shared_edit_sidecar_save_reload_reorder_delete", () => {
            var driver = new Driver { Inspection = Snapshot(Editor()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            WindowsTreeForm? sidecar = null;
            using var page = new WindowsMacroPage(service, () => new[] { "TEST_JEST" }, draft => sidecar = new PreviewTree(draft));
            using var host = Host(page, new Size(1080, 850));
            Check(!AltGrWindowPicker.IsAnyArmed && page.DraftModel.Steps.Count == 0, "startup armed or added phantom step");
            Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(30, 50)));
            Check(page.DraftModel.Steps.Count == 1 && sidecar != null, "pick was not an immediate shared step");
            Check(!Find<Button>(page, "windowsRun").Enabled && Find<Button>(page, "windowsSave").Enabled, "pending text can run or cannot save");
            Find<TextBox>(page, "windowsName").Text = "Gerçek kontrol akışı";
            Find<TextBox>(page, "windowsText").Text = "İlk metin ğüşİ";
            Find<NumericUpDown>(page, "windowsTimeout").Value = 4500;
            Check(Find<Button>(page, "windowsRun").Enabled && page.DraftModel.Steps[0].TimeoutMs == 4500, "text/timeout not bound");
            driver.Inspection = Snapshot(ActionElement()); Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(50, 170)));
            var tree = Find<TreeView>(sidecar!, "windowsTree");
            Check(tree.Nodes.Count == 2 && page.DraftModel.Steps.Count == 2, "sidecar is disconnected");
            Check(sidecar!.Controls.Find("windowsChosenSteps", true).Length == 0, "second list exists");
            Find<Button>(sidecar, "windowsTreeUp").PerformClick();
            Check(page.DraftModel.Steps[0].Kind == WindowsStepKind.InvokeElement && Find<ListBox>(page, "windowsSteps").SelectedIndex == 0, "sidecar reorder did not update main order/selection");
            Find<Button>(sidecar, "windowsTreeSave").PerformClick();
            var saved = new WindowsMacroStore(service.StorePath).Definitions.Single();
            Check(saved.Steps.Count == 2 && saved.Steps[0].Kind == WindowsStepKind.InvokeElement && saved.Steps[1].Text == "İlk metin ğüşİ", "shared save lost payload/order");
            tree.SelectedNode = tree.Nodes[1];
            Check(Find<ListBox>(page, "windowsSteps").SelectedIndex == 1 && Find<TextBox>(page, "windowsText").Text == "İlk metin ğüşİ", "tree row did not choose main editor step");
            Find<TextBox>(page, "windowsText").Text = "İkinci metin";
            Check(tree.Nodes[1].Text.Contains("İkinci metin"), "edit did not update shared sidecar");
            Find<ComboBox>(page, "windowsMacros").SelectedIndex = 0;
            Check(page.DraftModel.Selected!.Text == "İkinci metin", "browsing saved list discarded dirty draft");
            Find<Button>(page, "windowsLoad").PerformClick();
            Check(page.DraftModel.Steps[1].Text == "İlk metin ğüşİ" && page.DraftModel.CanRestorePrevious && tree.Nodes.Count == 2, "saved load not connected/recoverable");
            ((ToolStripMenuItem)Find<Button>(page, "windowsMore").ContextMenuStrip!.Items[1]).PerformClick();
            Check(page.DraftModel.Steps[1].Text == "İkinci metin", "dirty draft recovery lost payload");
            tree.SelectedNode = tree.Nodes[0]; Find<Button>(sidecar, "windowsTreeRemove").PerformClick();
            Check(page.DraftModel.Steps.Count == 1 && Find<ListBox>(page, "windowsSteps").Items.Count == 1, "sidecar deletion not connected");
            Find<Button>(page, "windowsSave").PerformClick();
            Check(new WindowsMacroStore(service.StorePath).Definitions.Single().Steps.Single().Text == "İkinci metin", "main save did not persist recovered/edited payload");
            Image(host, Path.Combine(root, "connected-editor.png")); Image(sidecar, Path.Combine(root, "single-sidecar.png"));
        });
        Case("ui_rebind_is_explicit_same_app_preserves_semantic_guards", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, Target, Editor()); draft.SetText("korunacak");
            var other = Target with { Handle = 42, ProcessId = 1002, ProcessStartTicks = 654321 };
            var sections = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(sections, Target, Editor());
            WindowsContinuityVerification.RecordFixture(sections, other, Editor());
            Check(sections.Steps.Count == 3 && sections.Target == Target && sections.Steps[1].WindowSection, "ordinary pick did not preserve explicit sections");
            bool rejected = false; try { draft.Rebind(other with { ExecutablePath = Path.Combine(Environment.SystemDirectory, "other.exe") }); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && draft.Target!.Handle == Target.Handle, "wrong application rebound");
            draft.Rebind(other);
            Check(draft.Target!.Handle == 42 && draft.Steps[0].Element.RuntimeId == "" && draft.Steps[0].Element.SelectedTabRuntimeIds.Count == 0, "session identities not reset");
            Check(draft.Steps[0].Text == "korunacak" && draft.Steps[0].Element.Ancestors.Count == 1 && draft.Steps[0].Element.SelectedTabs.Count == 1, "semantic guards/payload lost");
        });
        Case("ui_explicit_rebind_updates_one_document_but_keeps_multi_document_steps", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, Target, Editor()); draft.SetText("ilk belge"); draft.AddDelay();
            var rebound = Target with { Handle = 43, ProcessId = 1003, ProcessStartTicks = 777777, Title = "Yeniden açılan belge" };
            var context = Editor().Selector with { SelectedTabs = new() { new("", "TabItem", "Tab", "Yeni belge • değiştirildi") }, SelectedTabRuntimeIds = new() { "new-tab" } };
            Check(!draft.HasMultipleContexts, "copied delay unexpectedly has another context");
            draft.Rebind(rebound, context);
            Check(draft.Steps.All(step => step.Element.SelectedTabs.Single().Name == "Yeni belge • değiştirildi" && step.Element.SelectedTabRuntimeIds.Single() == "new-tab"), "explicit single-document rebind kept obsolete caption/context");
            var multiple = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(multiple, Target, Editor()); multiple.SetText("ilk");
            var second = Editor() with { Selector = Editor().Selector with { SelectedTabs = new() { new("", "TabItem", "Tab", "İkinci belge") }, SelectedTabRuntimeIds = new() { "tab-2" } } };
            WindowsContinuityVerification.RecordFixture(multiple, Target, second); multiple.SetText("ikinci"); Check(multiple.HasMultipleContexts, "multiple document context not detected");
            multiple.Rebind(rebound, context);
            Check(multiple.Steps[0].Element.SelectedTabs.Single().Name == "Belge" && multiple.Steps[1].Element.SelectedTabs.Single().Name == "İkinci belge", "multi-document workflow collapsed into chosen tab");
            Check(multiple.Steps.All(step => step.Element.SelectedTabRuntimeIds.Count == 0), "obsolete multi-context runtime IDs kept");
        });
        Case("ui_generated_framework_class_rebind_stays_same_application", () => {
            var original = Target with { ClassName = "HwndWrapper[fixture;;11111111-1111-1111-1111-111111111111]" };
            var next = original with { Handle = 44, ProcessId = 1004, ProcessStartTicks = 888888, ClassName = "HwndWrapper[fixture;;22222222-2222-2222-2222-222222222222]" };
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, original, Editor() with { Selector = Editor().Selector with { ScopeClassName = original.ClassName } }); draft.SetText("yeniden bağlanan");
            draft.Rebind(next);
            Check(draft.Target!.Handle == next.Handle && draft.Steps.Single().Element.ScopeClassName == next.ClassName, "generated WPF class prevented explicit restart bind");
            bool rejected = false; try { draft.Rebind(next with { ClassName = "UnrelatedWindow" }); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && draft.Target.ClassName == next.ClassName, "unrelated class accepted as framework restart");
            rejected = false; try { draft.Rebind(next with { ExecutablePath = Path.Combine(Environment.SystemDirectory, "different.exe") }); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && draft.Target.ExecutablePath == original.ExecutablePath, "generated class bypassed app identity");
            var uiaRoot = new WindowsElementSelector("wpf-root", "", "Window", "Window", original.Title) { ScopeClassName = original.ClassName };
            var rootInfo = new WindowsElementInfo("wpf-root", null, 0, original.Title, "Window", uiaRoot, new Rectangle(0, 0, 400, 300), false, false, "WPF ana penceresi") {
                Actions = new() { WindowsStepKind.FocusWindow, WindowsStepKind.WaitForElement },
            };
            var rootDraft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(rootDraft, original, rootInfo); rootDraft.Rebind(next);
            Check(rootDraft.Steps.Single().Element.ClassName == "Window", "rebind without context replaced UIA root class with native WPF class");
            rootDraft.Rebind(original, uiaRoot with { RuntimeId = "new-root", ScopeClassName = original.ClassName });
            Check(rootDraft.Steps.Single().Element.ClassName == "Window" && rootDraft.Steps.Single().Element.ScopeClassName == original.ClassName,
                "explicit root context conflated UIA class with native HWND class");
        });
        Case("ui_root_window_capability_and_unsupported_reason", () => {
            var selector = new WindowsElementSelector("root", "", "Window", "FixtureWindow", Target.Title) { ScopeClassName = Target.ClassName };
            var rootInfo = new WindowsElementInfo("root", null, 0, Target.Title, "Window", selector, new Rectangle(10, 10, 400, 300), false, false, "Ana pencere; Pencereyi öne getir kullanılabilir.") {
                Actions = new() { WindowsStepKind.FocusWindow, WindowsStepKind.WaitForElement },
            };
            var driver = new Driver { Inspection = Snapshot(rootInfo) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(1080, 850)); Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(15, 15)));
            Check(page.DraftModel.Selected!.Kind == WindowsStepKind.WaitForElement && Find<ComboBox>(page, "windowsAction").Text.Contains("Wait", StringComparison.OrdinalIgnoreCase), "root mislabeled unsupported");
            var unsupported = new WindowsElementInfo("canvas", null, 1, "Özel çizim", "Custom", new("canvas", "", "Custom", "Canvas", "Özel çizim"), new Rectangle(20, 20, 100, 100), false, false, "Bu çizim alanı erişilebilir işlem sunmuyor; görüntü tabanlı bağlayıcı gerekiyor.");
            driver.Inspection = Snapshot(unsupported); Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(25, 25)));
            Check(page.DraftModel.Selected!.Kind == WindowsStepKind.Unsupported && !Find<Button>(page, "windowsRun").Enabled, "unsupported step executable");
            Check(page.DraftModel.Selected.SupportReason.Contains("görüntü"), "unsupported reason lost");
            Check(Find<Label>(page, "windowsTarget").Text.StartsWith("windows-fixture · "), "short application name not identified");
            Image(host, Path.Combine(root, "unsupported-reason.png"));
        });
        Case("ui_pending_edit_never_clears_without_clear_action", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, Target, Editor());
            Check(!draft.Ready, "empty editable pick is executable");
            draft.SetKind(WindowsStepKind.SetText); Check(!draft.Ready, "empty SetText implicitly clears field");
            draft.SetKind(WindowsStepKind.ClearText); Check(draft.Ready, "explicit clear not usable");
            draft.SetKind(WindowsStepKind.SetText); draft.SetText("yeni metin"); Check(draft.Ready, "configured text unavailable");
            draft.New(); Check(draft.CanRestorePrevious && draft.Steps.Count == 0, "New silently destroyed dirty draft");
            draft.RestorePrevious(); Check(draft.Steps.Single().Text == "yeni metin" && draft.Dirty, "New recovery failed");
        });
        Case("ui_small_host_keeps_footer_outside_scrolling_editor", () => {
            var driver = new Driver { Inspection = Snapshot(Editor()) };
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>(), draft => new PreviewTree(draft));
            using var host = Host(page, new Size(760, 640)); Pump(page.PickAtAsync((IntPtr)Target.Handle, new Point(30, 50)));
            Find<TextBox>(page, "windowsText").Text = "Küçük pencerede değer"; host.PerformLayout(); Application.DoEvents();
            var viewport = Find<Panel>(page, "windowsViewport"); var save = Find<Button>(page, "windowsSave");
            Rectangle viewBounds = page.RectangleToClient(viewport.RectangleToScreen(viewport.ClientRectangle));
            Rectangle saveBounds = page.RectangleToClient(save.RectangleToScreen(save.ClientRectangle));
            Check(saveBounds.Bottom <= viewBounds.Top && saveBounds.Bottom <= page.ClientSize.Height, "save overlaps scrolling editor or escapes host");
            Find<Button>(page, "windowsProblemDetails").PerformClick(); Application.DoEvents();
            var copyDiagnostic = Find<Button>(page, "windowsDiagnosticsCopy");
            Rectangle copyBounds = page.RectangleToClient(copyDiagnostic.RectangleToScreen(copyDiagnostic.ClientRectangle));
            Image(host, Path.Combine(root, "editor-minimum.png"));
            Check(copyBounds.Bottom <= page.ClientSize.Height && copyDiagnostic.Height >= copyDiagnostic.PreferredSize.Height,
                $"diagnostic copy button is clipped or outside the small editor: bounds={copyBounds}; client={page.ClientSize}; height={copyDiagnostic.Height}; preferred={copyDiagnostic.PreferredSize}");
            Image(host, Path.Combine(root, "editor-minimum.png"));
            var table = page.Controls.OfType<TableLayoutPanel>().Single();
            Check(viewport.Height >= 180 && viewport.AutoScroll, "small host gives too little room to the scrolling editor: " + viewport.Height + "; rows=" + string.Join(",", table.GetRowHeights())
                + "; header=" + string.Join(",", ((TableLayoutPanel)table.GetControlFromPosition(0, 0)!).GetRowHeights()) + "; footer=" + string.Join(",", ((TableLayoutPanel)table.GetControlFromPosition(0, 2)!).GetRowHeights()));
        });
    }
}
