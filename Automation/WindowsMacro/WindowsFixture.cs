using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

// Explicit owned integration fixture; not part of the recorder or an alternate way of selecting user applications.
internal static class WindowsFixture
{
    private sealed class FixtureForm : Form { protected override bool ShowWithoutActivation => true; }
    public static int Run(string directory)
    {
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
        using var form = new FixtureForm { Text = "Windows makro deneme uygulaması", Name = "fixtureRoot", Size = new Size(820, 580), StartPosition = FormStartPosition.CenterScreen };
        var input = new TextBox { Name = "fixtureInput", AccessibleName = "Girdi", Text = "ilk metin", Multiline = true, Bounds = new Rectangle(24, 60, 410, 32) };
        var status = new TextBox { Name = "fixtureStatus", AccessibleName = "Durum", Text = "ready", ReadOnly = true, Bounds = new Rectangle(24, 110, 410, 32) };
        var button = new Button { Name = "fixtureButton", Text = "Güncelle", Bounds = new Rectangle(24, 160, 130, 38) };
        button.Click += (_, _) => { status.Text = "button-clicked"; form.Text = "Windows makro deneme uygulaması • işlem yapıldı"; };
        var check = new CheckBox { Name = "fixtureCheck", Text = "Seçenek", Bounds = new Rectangle(180, 160, 150, 38) };
        var list = new ListBox { Name = "fixtureList", AccessibleName = "Liste", Bounds = new Rectangle(24, 215, 250, 110) }; list.Items.AddRange(new object[] { "alpha", "beta" });
        var number = new NumericUpDown { Name = "fixtureNumber", AccessibleName = "Sayı", Minimum = 0, Maximum = 100, Value = 5, Bounds = new Rectangle(310, 215, 120, 35) };
        var tree = new TreeView { Name = "fixtureTree", AccessibleName = "Dallar", Bounds = new Rectangle(465, 60, 280, 200) };
        tree.Nodes.Add("Parent", "Üst dal").Nodes.Add("Leaf", "Alt dal");
        var password = new TextBox { Name = "fixturePassword", AccessibleName = "Parola", UseSystemPasswordChar = true, Text = "test-only", Bounds = new Rectangle(24, 365, 250, 32) };
        var menu = new MenuStrip { Name = "fixtureMenu" }; var operations = new ToolStripMenuItem("İşlemler") { Name = "fixtureMenuRoot" };
        var menuItem = new ToolStripMenuItem("Mesajı değiştir") { Name = "fixtureMenuAction" }; menuItem.Click += (_, _) => status.Text = "menu-clicked";
        operations.DropDownItems.Add(menuItem); menu.Items.Add(operations); form.MainMenuStrip = menu;
        // Popup scenario controls. Screen positions are published so the live test selects popup
        // elements the same way a user does (by point), not by hand-written selectors.
        var openDialog = new Button { Name = "fixtureOpenDialog", Text = "Diyalog aç", Bounds = new Rectangle(465, 280, 130, 38) };
        var openSecond = new Button { Name = "fixtureOpenSecond", Text = "İkinci pencere", Bounds = new Rectangle(615, 280, 130, 38) };
        // Delayed element: a button that only exists 1.5 s after it is requested, like content loaded later by an app.
        var lateCreate = new Button { Name = "fixtureLateCreate", Text = "Geç öğe oluştur", Bounds = new Rectangle(465, 330, 130, 38) };
        Button? late = null;
        using var lateTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        lateTimer.Tick += (_, _) => {
            lateTimer.Stop();
            if (late != null) return;
            late = new Button { Name = "fixtureLateButton", Text = "Geç düğme", Bounds = new Rectangle(615, 330, 130, 38) };
            late.Click += (_, _) => status.Text = "late-clicked";
            form.Controls.Add(late);
        };
        lateCreate.Click += (_, _) => { if (late == null) lateTimer.Start(); };
        // Visibility/scroll/occlusion: an element that can be hidden after recording, a long list whose items start scrolled out,
        // and a top-most overlay that covers the window (occlusion, not invisibility).
        var hideable = new Button { Name = "fixtureHideable", Text = "Gizlenebilir", Bounds = new Rectangle(24, 420, 130, 36) };
        hideable.Click += (_, _) => status.Text = "hideable-clicked";
        var longList = new ListBox { Name = "fixtureLongList", AccessibleName = "Uzun liste", Bounds = new Rectangle(465, 380, 280, 90) };
        for (int index = 1; index <= 60; index++) longList.Items.Add("öğe " + index);
        Form? overlay = null;
        // Ambiguity: indistinguishable buttons (no Name/AutomationId, same text, same parent), the same text
        // inside differently titled groups, and a unique button that later gets an identical twin.
        var saveA = new Button { Text = "Kaydet", Bounds = new Rectangle(24, 480, 110, 34) }; saveA.Click += (_, _) => status.Text = "save-a";
        var saveB = new Button { Text = "Kaydet", Bounds = new Rectangle(150, 480, 110, 34) }; saveB.Click += (_, _) => status.Text = "save-b";
        GroupBox Group(string title, int x, string result)
        {
            var group = new GroupBox { Text = title, Bounds = new Rectangle(x, 470, 170, 70) };
            var apply = new Button { Text = "Uygula", Bounds = new Rectangle(15, 25, 110, 34) }; apply.Click += (_, _) => status.Text = result;
            group.Controls.Add(apply); return group;
        }
        var leftGroup = Group("Sol grup", 290, "apply-left"); var rightGroup = Group("Sağ grup", 475, "apply-right");
        var send = new Button { Text = "Gönder", Bounds = new Rectangle(24, 530, 110, 34) }; send.Click += (_, _) => status.Text = "send-1";
        Button? sendTwin = null;
        // Interference: "normalize" rewrites the macro's text synchronously (app/user changes it at once),
        // "lockcheck" immediately unchecks the box, "typer" keeps typing like a user every 15 ms. Counters prove no retry.
        const string MacroText = "makro metni";
        bool normalize = false, lockCheck = false; int macroWrites = 0, checkAttempts = 0, typed = 0;
        int inputChanges = 0, singleChanges = 0;
        input.TextChanged += (_, _) => {
            inputChanges++;
            if (input.Text == MacroText) { macroWrites++; if (normalize) input.Text = MacroText + " (kullanıcı)"; }
        };
        // Single-line twin of the multiline input: EN_CHANGE/modify-flag behaviour differs between the two (WM_SETTEXT).
        var single = new TextBox { Name = "fixtureSingle", AccessibleName = "Tek satır", Text = "tek satır", Bounds = new Rectangle(290, 560, 250, 30) };
        single.TextChanged += (_, _) => singleChanges++;
        bool Modified(TextBox box) => SendMessage(box.Handle, 0x00B8, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero; // EM_GETMODIFY
        check.CheckedChanged += (_, _) => { if (check.Checked && lockCheck) { checkAttempts++; check.Checked = false; } };
        using var typer = new System.Windows.Forms.Timer { Interval = 15 };
        typer.Tick += (_, _) => input.Text = "yazıyor " + (++typed);
        bool dialogOpen = false; Form? second = null; TextBox? secondInput = null;
        void Publish(string name, object value) => File.WriteAllText(Path.Combine(folder, name), JsonSerializer.Serialize(value));
        object Center(Control control) { var rect = control.RectangleToScreen(control.ClientRectangle); return new { x = rect.X + rect.Width / 2, y = rect.Y + rect.Height / 2 }; }
        void ShowDetailDialog()
        {
            using var dialog = new Form { Text = "Ayrıntı diyaloğu", Name = "fixtureDialog", Size = new Size(420, 220), StartPosition = FormStartPosition.CenterParent,
                TopMost = true, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false };
            var dialogInput = new TextBox { Name = "dialogInput", AccessibleName = "Diyalog girdisi", Bounds = new Rectangle(20, 20, 360, 30) };
            var ok = new Button { Name = "dialogOk", Text = "Tamam", DialogResult = DialogResult.OK, Bounds = new Rectangle(180, 100, 90, 36) };
            var cancel = new Button { Name = "dialogCancel", Text = "Vazgeç", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(290, 100, 90, 36) };
            dialog.Controls.AddRange(new Control[] { dialogInput, ok, cancel }); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
            dialog.Shown += (_, _) => { dialogOpen = true; Publish("dialog.json", new { input = Center(dialogInput), ok = Center(ok), cancel = Center(cancel) }); };
            var result = dialog.ShowDialog(form);
            dialogOpen = false; File.Delete(Path.Combine(folder, "dialog.json"));
            status.Text = result == DialogResult.OK ? "dialog:" + dialogInput.Text : "dialog-cancelled";
        }
        openDialog.Click += (_, _) => ShowDetailDialog();
        // Feedback scenario: the same dialog after 5 s while the app stays responsive, or after a 5 s UI-thread hang.
        var slowDialog = new Button { Name = "fixtureSlowDialog", Text = "Yavaş diyalog", Bounds = new Rectangle(600, 560, 100, 30) };
        var hangDialog = new Button { Name = "fixtureHangDialog", Text = "Donan diyalog", Bounds = new Rectangle(705, 560, 100, 30) };
        using var slowTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        slowTimer.Tick += (_, _) => { slowTimer.Stop(); ShowDetailDialog(); };
        slowDialog.Click += (_, _) => { status.Text = "slow-waiting"; slowTimer.Start(); };
        hangDialog.Click += (_, _) => { status.Text = "hang-waiting"; form.Refresh(); System.Threading.Thread.Sleep(5000); ShowDetailDialog(); };
        operations.DropDownOpened += (_, _) => Publish("menu.json", new { item = new { x = menuItem.Owner!.PointToScreen(menuItem.Bounds.Location).X + menuItem.Width / 2,
            y = menuItem.Owner!.PointToScreen(menuItem.Bounds.Location).Y + menuItem.Height / 2 } });
        operations.DropDownClosed += (_, _) => File.Delete(Path.Combine(folder, "menu.json"));
        openSecond.Click += (_, _) => {
            if (second != null) return;
            // Same process, same title and class, independent top-level window (not owned by the first).
            second = new FixtureForm { Text = form.Text, Name = "fixtureRoot", Size = new Size(480, 220), StartPosition = FormStartPosition.Manual, Location = new Point(form.Left + 40, form.Top + 40) };
            secondInput = new TextBox { Name = "fixtureInput", AccessibleName = "Girdi", Text = "ikinci ilk metin", Multiline = true, Bounds = new Rectangle(24, 30, 410, 32) };
            second.Controls.Add(secondInput);
            second.Shown += (_, _) => {
                using var process = Process.GetCurrentProcess();
                Publish("second.json", Target(second, process));
            };
            second.FormClosed += (_, _) => { second = null; File.Delete(Path.Combine(folder, "second.json")); };
            second.Show();
        };
        form.Controls.AddRange(new Control[] { menu, input, status, button, check, list, number, tree, password, openDialog, openSecond, lateCreate, hideable, longList, saveA, saveB, leftGroup, rightGroup, send, single, slowDialog, hangDialog });
        form.Height = 680;
        bool Take(string name) { string path = Path.Combine(folder, name); if (!File.Exists(path)) return false; File.Delete(path); return true; }
        using var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) => {
            if (File.Exists(Path.Combine(folder, "close.signal"))) { timer.Stop(); second?.Close(); overlay?.Close(); form.Close(); return; }
            // Opens the modal from the app's own UI thread, like a physical user click (diagnostic for UIA-invoked modals).
            if (!dialogOpen && File.Exists(Path.Combine(folder, "open-dialog.signal"))) { File.Delete(Path.Combine(folder, "open-dialog.signal")); form.BeginInvoke(openDialog.PerformClick); }
            if (Take("duplicate-send.signal") && sendTwin == null)
            {
                sendTwin = new Button { Text = "Gönder", Bounds = new Rectangle(150, 530, 110, 34) }; sendTwin.Click += (_, _) => status.Text = "send-2";
                form.Controls.Add(sendTwin);
            }
            if (Take("unduplicate-send.signal") && sendTwin != null) { form.Controls.Remove(sendTwin); sendTwin.Dispose(); sendTwin = null; }
            if (Take("reset-status.signal")) status.Text = "ready";
            if (Take("normalize-on.signal")) normalize = true;
            if (Take("normalize-off.signal")) normalize = false;
            if (Take("lockcheck-on.signal")) lockCheck = true;
            if (Take("lockcheck-off.signal")) lockCheck = false;
            if (Take("typer-on.signal")) typer.Start();
            if (Take("typer-off.signal")) typer.Stop();
            if (Take("minimize.signal")) form.WindowState = FormWindowState.Minimized;
            if (Take("restore.signal")) form.WindowState = FormWindowState.Normal;
            if (Take("hide-button.signal")) hideable.Visible = false;
            if (Take("show-button.signal")) hideable.Visible = true;
            if (Take("overlay.signal") && overlay == null)
            {
                overlay = new FixtureForm { Text = "Örtü", Name = "fixtureOverlay", FormBorderStyle = FormBorderStyle.None, TopMost = true, ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual, Bounds = form.RectangleToScreen(form.ClientRectangle), BackColor = Color.DimGray };
                overlay.Show();
            }
            if (Take("overlay-off.signal") && overlay != null) { overlay.Close(); overlay.Dispose(); overlay = null; }
            if (late != null && File.Exists(Path.Combine(folder, "reset-late.signal")))
            { File.Delete(Path.Combine(folder, "reset-late.signal")); form.Controls.Remove(late); late.Dispose(); late = null; status.Text = "ready"; }
            if (second != null && File.Exists(Path.Combine(folder, "close-second.signal"))) { File.Delete(Path.Combine(folder, "close-second.signal")); second.Close(); }
            File.WriteAllText(Path.Combine(folder, "state.json"), JsonSerializer.Serialize(new { text = input.Text, status = status.Text, check = check.Checked, selection = list.SelectedItem?.ToString(), value = number.Value,
                dialogOpen, secondOpen = second != null, secondText = secondInput?.Text, lateExists = late != null,
                minimized = form.WindowState == FormWindowState.Minimized, hideableVisible = hideable.Visible, longSelection = longList.SelectedItem?.ToString(),
                longTopIndex = longList.TopIndex, overlay = overlay != null, sendTwin = sendTwin != null,
                macroWrites, checkAttempts, typing = typer.Enabled,
                inputChanges, singleChanges, singleText = single.Text, inputModified = Modified(input), singleModified = Modified(single) }));
        };
        form.Shown += (_, _) => {
            using var process = Process.GetCurrentProcess();
            File.WriteAllText(Path.Combine(folder, "fixture.json"), JsonSerializer.Serialize(Target(form, process))); timer.Start();
        };
        Application.Run(form); return 0;
    }

    private static WindowsWindowTarget Target(Form window, Process process)
    {
        // Capture the actual native class (WinForms includes runtime suffixes).
        var className = new System.Text.StringBuilder(256); GetClassName(window.Handle, className, className.Capacity);
        return new WindowsWindowTarget(window.Handle.ToInt64(), Environment.ProcessId, process.StartTime.ToUniversalTime().Ticks,
            process.MainModule!.FileName!, className.ToString(), window.Text) { FrameworkId = "WinForm", Technology = "Windows Forms" };
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wp, IntPtr lp);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int count);
}
