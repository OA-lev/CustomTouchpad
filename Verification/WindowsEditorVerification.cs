using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class WindowsEditorVerification
{
    private sealed class BitmapHost : Form { protected override bool ShowWithoutActivation => true; }
    private static void Check(bool value, string why) { if (!value) throw new InvalidOperationException(why); }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    internal static void RunCases(Action<string, Action> Case, string folder)
    {
        Case("editor_selection_save_escape", () => {
            var model = new WindowsEditorState(); model.Sync(0, false, true, "");
            model.Sync(1, true, true, "Tıkla → düğme"); model.Sync(2, true, true, "Metin yaz → Arama kutusu");
            model.Sync(2, false, true, "");
            Check(model.Phase == WindowsEditorPhase.Selecting && model.Text == "Seçim açık · 2 adım · son: Metin yaz → Arama kutusu" && model.Action == "Seçimi bitir", model.Text);
            model.Sync(2, false, false, ""); model.Finish();
            Check(model.Phase == WindowsEditorPhase.Editing && model.Text == "Düzenleniyor" && model.Action == "", model.Text);
        });
        Case("editor_run_error_recovery_trial_modes", () => {
            var model = new WindowsEditorState(); model.Sync(2, true, false, "");
            Check(model.Text == "Kaydedilmemiş değişiklik" && model.Action == "Kaydet", model.Text);
            model.Begin(WindowsEditorPhase.Running, 5); model.Progress(2, 5);
            Check(model.Text == "Çalışıyor · 2/5 adım" && model.Action == "Durdur", model.Text);
            foreach (var mode in new[] { "Komut", "Tanı", "Duraklatıldı" }) { model.SetMode(mode); Check(model.Mode == mode && model.Phase == WindowsEditorPhase.Running, "mode changed phase"); }
            model.Finish(); Check(model.Phase == WindowsEditorPhase.Unsaved, model.Text);
            model.Fail(3, "öğe bulunamadı"); Check(model.Text == "Hata · 3. adım: öğe bulunamadı", model.Text);
            model.Recover("pencere seçin"); Check(model.Phase == WindowsEditorPhase.AwaitingRecovery && model.Text.Contains("pencere seçin"), model.Text);
            model.Begin(WindowsEditorPhase.AwaitingTrial); Check(model.Text == "Deneme sonucu bekleniyor", model.Text);
            model.Begin(WindowsEditorPhase.Inspecting); Check(model.Text.Contains("İnceleniyor"), model.Text);
            model.Finish(); Check(model.Phase == WindowsEditorPhase.Unsaved, model.Text);
        });
        Case("editor_messages_bounded_and_trial_summary", () => {
            var model = new WindowsEditorState(); for (int i = 0; i < 8; i++) model.Report("mesaj " + i);
            Check(model.History.Count == 5 && model.History[0] == "mesaj 3" && model.Message == "mesaj 7", "history");
            Check(WindowsTrialQuestion.OutcomeText(3, "Metin yaz → Arama").Equals("3. adım: Metin yaz → Arama — beklenen oldu mu?"), "trial summary");
        });
        Case("editor_progress_without_disk_logging", () => {
            int observed = 0; long run = 0;
            void Observe(long id, int step, int total) { run = id; observed = step * 10 + total; }
            MacroTrace.StepObserved += Observe;
            try { using var scope = MacroTrace.RunScope(123456); MacroTrace.BeginStep(2, 5, AutomationMapping.FromWindows(WindowsVerification.Plan()).Steps[0]); }
            finally { MacroTrace.StepObserved -= Observe; }
            Check(observed == 25 && run == 123456, "missing progress");
        });
        Case("editor_cards_type_name_status_matrix", () => {
            foreach (var kind in Enum.GetValues<WindowsStepKind>()) foreach (bool named in new[] { true, false }) {
                var step = WindowsVerification.Plan(kind).Steps[0];
                step = step with { Element = step.Element with { Name = named ? "Arama kutusu" : "", AutomationId = "field-id" } };
                string card = WindowsStepCard.Text(step, 2);
                Check(card.StartsWith("3 · " + WindowsDraft.ActionLabel(kind) + " → ") && card.Contains(named ? "Arama kutusu" : "Edit · field-id"), card);
                Check(card.Contains("Eksik / desteklenmeyen") == !WindowsDraft.StepReady(step), card);
                card = WindowsStepCard.Text(step with { WindowBinding = "next", Element = step.Element with { Ancestors = new() { new("", "Menu", "", "Dosya") } } }, 2);
                Check(card.Contains("YENİ PENCERE") && card.Contains("Menü zinciri"), card);
            }
            var unnamed = WindowsVerification.Plan().Steps[0];
            foreach (var selector in new[] { unnamed.Element with { Name = "", AutomationId = "", NativeControlId = 42 }, unnamed.Element with { Name = "", AutomationId = "", SiblingOrdinal = 2 } })
                Check(WindowsStepCard.Text(unnamed with { Element = selector }, 0).Contains(selector.NativeControlId != null ? "denetim 42" : "sıra 2"), "anonymous hint");
        });
        Case("editor_cards_selection_order_delete_and_settings", () => {
            using var service = new WindowsMacroService(Path.Combine(folder, Guid.NewGuid().ToString("N"), "windows.json"), () => throw new InvalidOperationException("No provider"), () => true);
            using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
            page.DraftModel.Load(WindowsVerification.Plan(WindowsStepKind.SetText, WindowsStepKind.WaitForText, WindowsStepKind.InvokeElement));
            var cards = Find<ListBox>(page, "windowsSteps");
            void Consistent() { Check(cards.Items.Count == page.DraftModel.Steps.Count && cards.SelectedIndex == page.DraftModel.SelectedIndex, "selection/count"); for (int i = 0; i < cards.Items.Count; i++) Check((string)cards.Items[i] == WindowsStepCard.Text(page.DraftModel.Steps[i], i), "order"); }
            cards.SelectedIndex = 1; Check(page.DraftModel.SelectedIndex == 1, "card selection"); Consistent();
            Find<Button>(page, "windowsStepUp").PerformClick(); Consistent(); Check(page.DraftModel.SelectedIndex == 0 && page.DraftModel.Selected!.Kind == WindowsStepKind.WaitForText, "up");
            Find<Button>(page, "windowsStepDown").PerformClick(); Consistent(); Check(page.DraftModel.SelectedIndex == 1, "down");
            Find<Button>(page, "windowsRemoveStep").PerformClick(); Consistent(); Check(cards.Items.Count == 2, "delete");
            Check(!Find<FlowLayoutPanel>(page, "windowsTargetSettingsBody").Visible, "settings default open");
            Find<Button>(page, "windowsTargetSettings").PerformClick(); Check(Find<FlowLayoutPanel>(page, "windowsTargetSettingsBody").Visible, "settings not opened");
            Find<Button>(page, "windowsTargetSettings").PerformClick(); Check(!Find<FlowLayoutPanel>(page, "windowsTargetSettingsBody").Visible, "settings not closed");
        });
        foreach (float scale in new[] { 1f, 1.5f, 2f }) foreach (var size in new[] { new Size(900, 650), new Size(1280, 800) }) {
            var dimensions = size; float factor = scale;
            Case($"editor_bitmap_{dimensions.Width}_{factor}", () => {
                using var service = new WindowsMacroService(Path.Combine(folder, Guid.NewGuid().ToString("N"), "windows.json"), () => throw new InvalidOperationException("No provider in bitmap tests"), () => true);
                using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
                page.DraftModel.Load(WindowsVerification.Plan());
                using var host = new BitmapHost { AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.None, ClientSize = dimensions, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-25000, -25000) };
                host.Controls.Add(page); host.Show(); Application.DoEvents();
                if (factor != 1) {
                    var fonts = new System.Collections.Generic.List<(Control Control, Font Font)>();
                    void Gather(Control control) { fonts.Add((control, control.Font)); foreach (Control child in control.Controls) Gather(child); }
                    Gather(page);
                    void ScaleFonts(Control control) { foreach (var item in fonts) item.Control.Font = new Font(item.Font.FontFamily, item.Font.Size * factor, item.Font.Style); }
                    // Font scaling at a fixed physical viewport exercises 150% text layout without changing the user's display.
                    ScaleFonts(page);
                }
                page.Size = host.ClientSize;
                page.Presentation.Sync(2, false, true, "Metin yaz → Arama kutusu");
                using var tree = new WindowsTreeForm(page.DraftModel); tree.BindPresentation(page.Presentation);
                Check(Find<Label>(page, "windowsEditorSummary").Text == Find<Label>(tree, "windowsEditorSummary").Text, "views disagree");
                page.Presentation.Sync(2, false, false, ""); page.Presentation.Finish();
                Check(Find<Label>(page, "windowsEditorSummary").Text == Find<Label>(tree, "windowsEditorSummary").Text, "escape differs");
                page.Presentation.Sync(2, false, true, "Metin yaz → Arama kutusu");
                page.Presentation.Report(string.Join(" ", Enumerable.Repeat("Uzun hata açıklaması: öğe bulunamadı; taslak korunuyor.", 25)));
                host.PerformLayout(); page.PerformLayout(); Application.DoEvents(); host.Invalidate(true); host.Update();
                using var bitmap = new Bitmap(dimensions.Width, dimensions.Height);
                host.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dimensions));
                string output = Path.Combine(Environment.CurrentDirectory, "audit", "arayuz-2", "ekran"); Directory.CreateDirectory(output);
                if (factor <= 1.5f) bitmap.Save(Path.Combine(output, $"editor-{dimensions.Width}-{(int)(factor * 100)}.png"));
                Check(Find<ListBox>(page, "windowsSteps").SelectedIndex == page.DraftModel.SelectedIndex, "resize changed selection");
                foreach (string name in new[] { "windowsEditorStrip", "windowsSteps", "windowsDetailScroll", "windowsTargetSummary", "windowsSave", "windowsRun", "windowsTry", "windowsLocate", "windowsMessage", "windowsEditorAction" }) {
                    var control = page.Controls.Find(name, true).Single();
                    Point location = Point.Empty; for (Control? c = control; c != page && c != null; c = c.Parent) location.Offset(c.Left, c.Top);
                    Check(control.Visible && control.Width > 0 && control.Height > 0 && page.ClientRectangle.Contains(new Rectangle(location, control.Size)), name + " outside " + new Rectangle(location, control.Size) + " page=" + page.ClientSize);
                    if (control is Button button) Check(button.Width >= button.PreferredSize.Width && button.Height >= button.PreferredSize.Height, name + " clipped");
                }
                var summary = Find<Label>(page, "windowsEditorSummary");
                Check(summary.Parent!.ClientRectangle.Contains(summary.Bounds), "summary outside strip: " + summary.Bounds);
                var measure = TextRenderer.MeasureText(summary.Text, summary.Font, new Size(summary.Width, int.MaxValue), TextFormatFlags.WordBreak);
                Check(summary.Height >= measure.Height, "summary clipped: " + summary.Size + " required=" + measure);
                var message = Find<TextBox>(page, "windowsMessage"); Check(message.Multiline && message.WordWrap && message.ScrollBars == ScrollBars.None && message.Text == page.Presentation.Message, "message lost");
                Check(Find<Button>(page, "windowsRun").AccessibleName == "Çalıştır" && Find<Button>(page, "windowsTry").AccessibleName == "Dene" && Find<Button>(page, "windowsLocate").AccessibleName == "Bul ve göster", "legacy names");
            });
        }
    }
}
