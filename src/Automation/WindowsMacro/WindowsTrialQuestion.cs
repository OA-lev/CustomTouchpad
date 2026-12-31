using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

// Modeless: showing the question never activates a window. Only the user's own click answers it.
internal sealed class WindowsTrialQuestion : Form
{
    internal static string OutcomeText(int number, string summary) => $"{number}. adım: {summary} — beklenen oldu mu?";
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000; return cp; } }
    private readonly TaskCompletionSource<int> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal WindowsTrialQuestion(string question, string[] answers, string title)
    {
        Text = title; Name = "windowsTrialQuestion"; ShowInTaskbar = false; TopMost = true;
        FormBorderStyle = FormBorderStyle.FixedToolWindow; StartPosition = FormStartPosition.CenterScreen;
        Font = UiTheme.Body;
        int textHeight = TextRenderer.MeasureText(question, Font, new Size(400, int.MaxValue), TextFormatFlags.WordBreak).Height;
        ClientSize = new Size(430, Math.Clamp(textHeight + 42 + answers.Length * 43, 180, 550));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = answers.Length + 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var label = new Label { Text = question, Dock = DockStyle.Fill, AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = UiTheme.Text };
        layout.Controls.Add(label, 0, 0); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (int i = 0; i < answers.Length; i++) {
            int index = i; var button = new Button { Text = answers[i], Font = UiTheme.Body, Dock = DockStyle.Fill, Height = 36, Margin = new Padding(0, 3, 0, 3) };
            UiTheme.Style(button, "secondary"); button.Click += (_, _) => { _answer.TrySetResult(index); Close(); };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(43, button.PreferredSize.Height + button.Margin.Vertical))); layout.Controls.Add(button, 0, i + 1);
        }
        Controls.Add(layout); UiTheme.Apply(this);
        foreach (Button button in layout.Controls.OfType<Button>())
            layout.RowStyles[layout.GetRow(button)].Height = Math.Max(43, button.PreferredSize.Height + button.Margin.Vertical);
        int buttonsHeight = layout.RowStyles.Cast<RowStyle>().Where(row => row.SizeType == SizeType.Absolute).Sum(row => (int)row.Height);
        ClientSize = new Size(430, Math.Clamp(textHeight + 42 + buttonsHeight, 180, 550));

        FormClosed += (_, _) => _answer.TrySetResult(-1);
    }
    internal static async Task<int> AskAsync(string question, string[] answers, CancellationToken token, string title = "Dene")
    {
        token.ThrowIfCancellationRequested();
        using var form = new WindowsTrialQuestion(question, answers, title);
        using var registration = token.Register(() => {
            form._answer.TrySetCanceled(token);
            try { if (form.IsHandleCreated) form.BeginInvoke(() => form.Close()); } catch (InvalidOperationException) { }
        });
        using var hookQuestion = TestHookQuestions.Register(question, answers, index =>
            form.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<Button>().ElementAt(index).PerformClick());
        form.Show();
        return await form._answer.Task;
    }
}
