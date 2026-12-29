using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record BlockQuestion(string ShortTitle, string Title, string Yes, string No, string Help);
internal static class MacroBlockQuestions
{
    internal static readonly BlockQuestion[] All = {
        new("Other windows", "Run in other windows of the same app?", "Works in whichever window of the app is currently active", "Only runs in the recorded window; stops if it is missing", "No: only runs in the recorded window to avoid mistakes. Yes: runs in whichever window of the same app is in front (for example, the active Paint window)."),
        new("Ask if missing", "Ask if the window is missing?", "Asks if the window title changed; pick the right window once and it remembers", "Stops without doing anything", "If the recorded window closed or changed title: Yes asks you and remembers your choice. No stops quietly."),
        new("Launch if closed", "Launch the app if it is closed?", "Starts the app first and waits until it is ready", "Does not run and reports that the app is closed", "If the app is not running: Yes launches it and waits until ready. No skips running the macro."),
        new("Bring to front", "Bring the window to front before running?", "Brings the window to the foreground first (recommended)", "Tries in the background; many modern apps ignore background input", "Yes (recommended): brings the target window to the front before running. Required for Chrome, Spotify, Discord, Electron, and most modern apps."),
        new("Gesture", "Bound gesture", "—", "—", "Which touchpad gesture triggers this macro. Bind the same gesture to different macros per app on the Touchpad Map.")
    };
    internal static bool Value(WindowsDraft draft, int index) => index switch {
        0 => draft.WindowScope == WindowsWindowScope.CurrentDocument, 1 => !draft.SuppressWindowRescue,
        2 => draft.LaunchIfNotRunning, 3 => draft.BringToFrontBeforeRun, _ => false
    };
    internal static void Apply(WindowsDraft draft, int index, bool yes, string arguments = "", int timeout = 15000)
    {
        switch (index) {
            case 0: draft.SetWindowScope(yes ? WindowsWindowScope.CurrentDocument : WindowsWindowScope.OnlyListed); break;
            case 1: draft.SetSuppressWindowRescue(!yes); break;
            case 2: draft.SetLaunch(yes, arguments, timeout); break;
            case 3: draft.SetBringToFront(yes); break;
        }
    }
    internal static bool NeedsFirstSave(IWindowsMacroService service, WindowsDraft draft)
        => service.FindDefinition(draft.Id) == null
           && !(service is WindowsMacroService concrete
                && concrete.AutomationDefinitions.Any(a => string.Equals(a.Id, draft.Id, StringComparison.Ordinal)));
    internal static bool NeedsForegroundStep(WindowsStepKind kind) => kind is WindowsStepKind.TypeText
        or WindowsStepKind.SendShortcut or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection
        or WindowsStepKind.PointClick or WindowsStepKind.PointDrag or WindowsStepKind.ContextMenu;
    internal static bool NeedsForeground(WindowsMacroStep step)
    {
        if (step == null) return false;
        if (NeedsForegroundStep(step.Kind) || step.Kind == WindowsStepKind.FocusElement) return true;
        return step.Kind == WindowsStepKind.SystemCommand
            && SystemCommandCall.TryParse(step.Text, out var call, out _)
            && call.Id is "image.click" or "image.hover" or "image.wait" or "screen.readText" or "input.scroll" or "context.action" or "slider.set";
    }
    internal static bool NeedsBringToFrontBeforeRun(WindowsDraft draft)
    {
        if (draft?.Target == null) return false;
        if (WebReadinessProbe.IsChromiumApp(draft.Target)) return true;
        foreach (var step in draft.Steps)
        {
            if (step.Skip) continue;
            if (step.Kind == WindowsStepKind.FocusWindow) return false;
            if (NeedsForeground(step)) return true;
        }
        return false;
    }
}

internal sealed class BlockQuestionForm : Form
{
    private readonly ToolTip _tip = new() { AutoPopDelay = 20000 };
    private readonly TextBox _arguments = new() { Name = "blockLaunchArguments", Dock = DockStyle.Fill, PlaceholderText = "Launch arguments (optional)" };
    private readonly NumericUpDown _timeout = new() { Name = "blockLaunchTimeout", Minimum = 2, Maximum = 60, Value = 15, Width = 75 };
    private readonly FlowLayoutPanel _launch = new() { Dock = DockStyle.Fill, AutoSize = true, Visible = false };
    internal bool Answer { get; private set; }
    internal string Arguments => _arguments.Text;
    internal int TimeoutMs => (int)_timeout.Value * 1000;
    internal BlockQuestionForm(int index, bool current, string arguments = "", int timeout = 15000)
    {
        var question = MacroBlockQuestions.All[index];
        Name = "blockQuestionForm"; Text = "Macro setting"; Font = UiTheme.Body; BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 300); MinimumSize = new Size(600, 260); StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = MaximizeBox = false;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 4 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        heading.Controls.Add(new Label { Text = question.Title, AutoSize = true, Font = UiTheme.Section, Margin = new Padding(0, 6, 8, 8) });
        var help = new BlockHelpButton { Text = "?", Name = "blockQuestionHelp", AccessibleName = question.Help, Size = new Size(28, 28), Margin = new Padding(4, 4, 0, 4) };
        _tip.SetToolTip(help, question.Help); help.Click += (_, _) => MessageBox.Show(this, question.Help, question.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        heading.Controls.Add(help); root.Controls.Add(heading, 0, 0); root.SetColumnSpan(heading, 2);
        Button Choice(bool yes) {
            var b = new BlockAnswerButton { AnswerTitle = yes ? "Yes" : "No", Description = yes ? question.Yes : question.No, Suggested = current == yes, Name = yes ? "blockAnswerYes" : "blockAnswerNo", Text = (yes ? "Yes" : "No") + "\n" + (yes ? question.Yes : question.No),
                Dock = DockStyle.Fill, Height = 56, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 2, 10, 2), BackColor = UiTheme.CardBg, ForeColor = UiTheme.Text,
                AccessibleName = (yes ? "Yes: " : "No: ") + (yes ? question.Yes : question.No) };
            b.FlatAppearance.BorderColor = current == yes ? UiTheme.Accent : UiTheme.Border; b.FlatAppearance.BorderSize = current == yes ? 2 : 1;
            _tip.SetToolTip(b, yes ? question.Yes : question.No);
            b.Click += (_, _) => {
                Answer = yes;
                if (index == 2 && yes) { _launch.Visible = true; _arguments.Focus(); }
                else { DialogResult = DialogResult.OK; Close(); }
            };
            if (current == yes) AcceptButton = b;
            return b;
        }
        root.Controls.Add(Choice(true), 0, 1); root.Controls.Add(Choice(false), 1, 1);
        _arguments.Text = arguments; _timeout.Value = Math.Clamp(timeout / 1000, 2, 60);
        _arguments.Width = 330;
        var next = UiTheme.Primary("OK"); next.Click += (_, _) => { Answer = true; DialogResult = DialogResult.OK; Close(); };
        _launch.Controls.AddRange(new Control[] { _arguments, new Label { Text = "Max wait (s)", AutoSize = true, Padding = new Padding(0, 8, 0, 0) }, _timeout, next });
        root.Controls.Add(_launch, 0, 2); root.SetColumnSpan(_launch, 2);
        var cancel = UiTheme.Secondary("Cancel"); cancel.DialogResult = DialogResult.Cancel; CancelButton = cancel;
        root.Controls.Add(cancel, 1, 3); Controls.Add(root);
    }
    protected override void Dispose(bool disposing) { if (disposing) _tip.Dispose(); base.Dispose(disposing); }
}

internal sealed class BlockAnswerButton : Button
{
    internal string AnswerTitle { get; init; } = "";
    internal string Description { get; init; } = "";
    internal bool Suggested { get; init; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int px = Math.Max(1, DeviceDpi / 96);
        var r = ClientRectangle; r.Inflate(-1, -1);
        using var path = MacroBlockCard.Round(r, 8 * px);
        using var fill = new SolidBrush(UiTheme.CardBg); e.Graphics.FillPath(fill, path);
        using var border = new Pen(Suggested ? UiTheme.Accent : UiTheme.Border, Suggested ? 2 : 1); e.Graphics.DrawPath(border, path);
        int titleHeight = Font.Height + 12 * px;
        var title = new Rectangle(12 * px, 5 * px, Width - 24 * px, titleHeight);
        var detail = new Rectangle(12 * px, titleHeight + 6 * px, Width - 24 * px, Height - titleHeight - 12 * px);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, AnswerTitle + (Suggested ? "  ✓" : ""), Font, title, UiTheme.Text, flags);
        TextRenderer.DrawText(e.Graphics, Description, Font, detail, UiTheme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }
}
