using System.Drawing;
using System.Reflection;
using System.Text.Json;
namespace CustomTouchpad;

// duzeltme-12: toplu tur 1 bulguları için ekransız testler (bırakma noktaları, parametre penceresi, örnekler, menü, zamanlayıcı, günlük).
internal static class MacroBlockFix12Verification
{
    private sealed class Driver : IWindowsDriver {
        public WindowsInspection Inspect(IntPtr h, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr h, Point p, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget h, CancellationToken t) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget h, WindowsMacroStep s, CancellationToken t) => throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose() { }
    }
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static WindowsDraft Draft(bool empty = false) { var plan = WindowsVerification.Plan(); if (empty) plan.Steps.Clear(); var d = new WindowsDraft(); d.Load(plan); return d; }
    private static WindowsMacroStep Local(WindowsDraft d, string id, params (string, string)[] args)
        => new(WindowsStepKind.SystemCommand, d.Target == null ? WindowsVerification.Plan().Steps[0].Element : new WindowsElementSelector("", "", "Window", d.Target.ClassName, d.Target.Title), new SystemCommandCall(id, args.ToDictionary(a => a.Item1, a => a.Item2)).ToJson()) { Palette = true };
    private static WindowsMacroStep IfHeader(WindowsDraft d) => new(WindowsStepKind.IfBegin, new WindowsElementSelector("", "", "Window", d.Target!.ClassName, d.Target.Title), JsonSerializer.Serialize(new MacroCondition("less", "pil", "20"))) { Palette = true };
    private static IEnumerable<Control> AllControls(Control root) { foreach (Control c in root.Controls) { yield return c; foreach (var child in AllControls(c)) yield return child; } }
    private static Control Find(Control root, string name) => AllControls(root).FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException("Denetim yok: " + name);
    private static void Press(Control root, string text) => typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(AllControls(root).OfType<Button>().First(b => b.Text == text), new object[] { EventArgs.Empty });
    private static void Paint(Control control) {
        using var bitmap = new Bitmap(400, 600); using var g = Graphics.FromImage(bitmap);
        using var args = new PaintEventArgs(g, new Rectangle(0, 0, 400, 600));
        typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, new object[] { args });
    }

    internal static void RunCases(Action<string, Action> test, string folder) {
        int count = 0; string Profile() => Path.Combine(folder, "duzeltme12", (++count) + ".json");
        MacroBlockForm Form(WindowsDraft draft, out WindowsMacroPage editor, out WindowsMacroService service) {
            service = new WindowsMacroService(Profile(), () => new Driver(), () => true); editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            var plan = draft.Definition(); editor.DraftModel.Load(plan);
            return new MacroBlockForm(editor, service, () => { }, () => { });
        }
        test("fix12_a_palette_steps_enter_every_group_body", () => {
            var d = Draft(); int n = d.Steps.Count;
            d.InsertIfGroup(IfHeader(d), n);
            d.InsertPalette(Local(d, "speech.say", ("text", "a")), n + 1);
            Check(d.Steps.Skip(n).Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.IfBegin, WindowsStepKind.SystemCommand, WindowsStepKind.Else, WindowsStepKind.EndIf }), "if arm");
            d.InsertPalette(Local(d, "speech.say", ("text", "b")), n + 3);
            Check(d.Steps.Skip(n).Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.IfBegin, WindowsStepKind.SystemCommand, WindowsStepKind.Else, WindowsStepKind.SystemCommand, WindowsStepKind.EndIf }), "else arm (before Eğer sonu)");
            int m = d.Steps.Count;
            d.InsertLoopGroup(new(WindowsStepKind.LoopBegin, d.Steps[0].Element, MacroBlock4B.RepeatJson(2)) { Palette = true }, m);
            d.InsertPalette(Local(d, "speech.say", ("text", "c")), m + 1);
            Check(d.Steps.Skip(m).Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.LoopBegin, WindowsStepKind.SystemCommand, WindowsStepKind.LoopEnd }), "loop body");
            d.InsertLoopGroup(new(WindowsStepKind.TimeLimitBegin, d.Steps[0].Element, MacroBlock4B.TimeLimitJson(5)) { Palette = true }, d.Steps.Count);
            d.InsertPalette(Local(d, "speech.say", ("text", "d")), d.Steps.Count - 1);
            Check(d.Steps[^2].Kind == WindowsStepKind.SystemCommand && d.Steps[^1].Kind == WindowsStepKind.TimeLimitEnd, "time limit body");
            Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) == null, "flow balanced");
            int endIf = d.Steps.ToList().FindIndex(n, s => s.Kind == WindowsStepKind.EndIf), ifBegin = n;
            Check(!d.MoveBlock(endIf, ifBegin) && !d.MoveBlock(endIf, 0) && !d.MoveBlock(n + 2, ifBegin), "Eğer sonu / Değilse işareti tek başına taşınmaz");
            Check(!d.MoveBlock(ifBegin, n + 2), "Eğer grubu kendi içine taşınmaz");
        });
        test("fix12_a_drop_position_reaches_else_arm_end_and_empty_else", () => {
            var d = Draft(); int n = d.Steps.Count;
            d.InsertIfGroup(IfHeader(d), n); d.InsertPalette(Local(d, "speech.say", ("text", "a")), n + 1); d.InsertPalette(Local(d, "speech.say", ("text", "b")), n + 3);
            int e = d.Steps.Count; d.InsertIfGroup(IfHeader(d), e); // boş Değilse kolu: Eğer, Değilse, Eğer sonu
            using var form = Form(d, out var editor, out var service); using var _1 = editor; using var _2 = service;
            var cards = form.Sequence.Cards;
            Check(cards.Count == d.Steps.Count && cards[n + 4].Step.Kind == WindowsStepKind.EndIf && cards[n + 4].FlowHidden, "layout");
            int Lower(int i) => cards[i].Top + cards[i].Height - 3;
            int Upper(int i) => cards[i].Top + 3;
            Check(form.Sequence.InsertionAt(Lower(n + 3)) == n + 4, "lower half of last Değilse card -> before Eğer sonu, got " + form.Sequence.InsertionAt(Lower(n + 3)));
            Check(form.Sequence.InsertionAt(Upper(n + 3)) == n + 3 && form.Sequence.InsertionAt(Lower(n + 1)) == n + 2 && form.Sequence.InsertionAt(Upper(n + 2)) == n + 2, "other positions unchanged");
            Check(form.Sequence.InsertionAt(Lower(e + 1)) == e + 2, "empty Değilse arm: lower half of Değilse -> before Eğer sonu, got " + form.Sequence.InsertionAt(Lower(e + 1)));
            int insertion = form.Sequence.InsertionAt(Lower(n + 3)); d.InsertPalette(Local(d, "speech.say", ("text", "x")), insertion);
            Check(d.Steps[n + 4].Kind == WindowsStepKind.SystemCommand && d.Steps[n + 5].Kind == WindowsStepKind.EndIf, "dropped card is inside the Değilse arm");
        });
        test("fix12_b_overlay_and_wait_forms_keep_system_command_text", () => {
            var d = Draft(); int n = d.Steps.Count;
            var overlay = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "overlay.show"));
            Check(WindowsDraft.StepReady(overlay), "default overlay.show step is ready");
            using (var form = new BlockParameterForm(overlay, draft: d, insertion: n)) {
                Press(form, "OK"); Check(form.DialogResult == DialogResult.OK, "OK accepted");
                Check(SystemCommandCall.TryParse(form.Result.Text, out var call, out _) && call.Id == "overlay.show" && call.Args["seconds"] == "3" && call.Args["size"] == "büyük" && call.Args["text"] == "Hello", "stored args: " + form.Result.Text);
                Check(WindowsDraft.StepReady(form.Result), "stored overlay.show step is ready");
                d.InsertPalette(form.Result, n);
            }
            Check(d.Ready && d.Definition().IsReady && !MacroBlockCatalog.ParameterText(d.Steps[n]).Contains("enter value"), "macro with overlay.show is ready (not Unsupported)");
            var wait = Local(d, "wait.fileUpdated", ("path", @"C:\x.txt"), ("seconds", "10"));
            using (var form = new BlockParameterForm(wait, draft: d, insertion: n)) {
                ((NumericUpDown)Find(form, "blockParam_seconds")).Value = 20; Press(form, "OK");
                Check(SystemCommandCall.TryParse(form.Result.Text, out var call, out _) && call.Id == "wait.fileUpdated" && call.Args["seconds"] == "20" && call.Args["path"] == @"C:\x.txt", "wait.fileUpdated keeps JSON: " + form.Result.Text);
            }
            var delay = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Kind == WindowsStepKind.Delay));
            using (var form = new BlockParameterForm(delay, draft: d, insertion: n)) { ((NumericUpDown)Find(form, "blockParam_seconds")).Value = 2; Press(form, "OK"); Check(form.Result.Text == "2000", "Delay still stores milliseconds"); }
        });
        test("fix12_c_every_example_keeps_cards_in_sync_and_paints", () => {
            foreach (bool empty in new[] { true, false }) foreach (var example in MacroBlockExamples.All) {
                var d = Draft(empty);
                using var form = Form(d, out var editor, out var service); using var _1 = editor; using var _2 = service;
                form.AddExample(example.Id);
                var live = editor.DraftModel;
                Check(form.Sequence.Cards.Count == live.Steps.Count, $"{example.Id} (empty={empty}): cards {form.Sequence.Cards.Count} / steps {live.Steps.Count}");
                Paint(form.Sequence);
                if (live.Steps.Count > 0) { live.Select(0); form.Sequence.Sync(); Paint(form.Sequence); }
            }
        });
        test("fix12_c_paint_survives_cards_behind_the_draft", () => {
            var d = Draft(); int n = d.Steps.Count;
            using var form = Form(d, out var editor, out var service); using var _1 = editor; using var _2 = service;
            var live = editor.DraftModel; live.InsertIfGroup(IfHeader(live), live.Steps.Count);
            // Kartlar çizim sırasında taslaktan geride kalsa bile boyama istisna atmaz.
            var cards = (System.Collections.IList)typeof(MacroBlockSequence).GetField("_cards", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form.Sequence)!;
            while (cards.Count > n + 1) { var c = (Control)cards[^1]!; cards.RemoveAt(cards.Count - 1); form.Sequence.Controls.Remove(c); c.Dispose(); }
            Check(cards.Count < live.Steps.Count, "stale setup"); Paint(form.Sequence); form.Sequence.Sync(); Paint(form.Sequence);
            Check(form.Sequence.Cards.Count == live.Steps.Count, "resynced");
        });
        test("fix12_d_value_menu_is_disposed_after_closed_not_inside_it", () => {
            using var owner = new Button(); using var menu = new ContextMenuStrip(); menu.Items.Add("pil");
            Action? deferred = null; MacroValueInput.DisposeWhenClosed(menu, owner, run => deferred = run);
            typeof(ToolStripDropDown).GetMethod("OnClosed", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, new object[] { new ToolStripDropDownClosedEventArgs(ToolStripDropDownCloseReason.AppClicked) });
            Check(deferred != null && !menu.IsDisposed, "Closed olayı menüyü hemen atmaz (öğe tıklaması sonra işlenir)");
            bool clicked = false; menu.Items[0].Click += (_, _) => clicked = true; menu.Items[0].PerformClick(); Check(clicked, "tıklama Closed sonrası güvenli");
            deferred!(); Check(menu.IsDisposed, "ertelenen atım menüyü atar");
            using var input = new MacroValueInput("", new[] { "metin1", "pil" }); using var built = input.BuildValueMenu(); Check(built.Items.Count > 0, "menu builds");
        });
        test("fix12_e_timer_elapsed_notifies_and_writes_trace_line_and_title_has_unit", () => {
            var now = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc); Action? fire = null; var notified = new List<string>();
            var service = new MacroTimerService(() => now, (due, callback) => { fire = callback; return new Noop(); }, e => notified.Add(e.Name + ":" + e.Message + ":" + e.Minutes));
            string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-fix12-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            AyarlarYoneticisi.Yapilandir(Path.Combine(root, "settings", "ayarlar.json"));
            try {
                MacroTrace.Configure(Path.Combine(root, "log"));
                service.Start("çalışma", 1, "1 dk doldu", false); Check(fire != null, "scheduled");
                fire!(); Check(notified.SequenceEqual(new[] { "çalışma:1 dk doldu:1" }) && service.List().Count == 0, "notification called: " + string.Join("|", notified));
                MacroTrace.Flush();
                string log = string.Join("\n", Directory.GetFiles(MacroTrace.Folder!, "gunluk-*.jsonl").Select(File.ReadAllText));
                var line = log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonDocument.Parse(s).RootElement).Single(r => r.GetProperty("stage").GetString() == "timer.elapsed");
                Check(line.GetProperty("data").GetProperty("name").GetString() == "çalışma" && line.GetProperty("data").GetProperty("minutes").GetInt32() == 1, "trace line has name and duration: " + line);
            } finally { MacroTrace.Shutdown(); try { Directory.Delete(root, true); } catch (IOException) { } }
            Check(ReferenceEquals(((IMacroTimerHost)new DesktopMacroLocalHost()).Timers, DesktopMacroLocalHost.SharedTimers), "real host uses the shared timers whose elapsed callback shows the toast");
            Check(MacroBlockCatalog.All.Any(s => s.Command == "timer.remaining" && s.Title == "Timer remaining (min)"), "remaining title states the unit");
        });
        test("fix12_time_format_default_is_a_valid_ready_step", () => {
            var d = Draft(); var step = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "time.format"));
            Check(SystemCommandCall.TryParse(step.Text, out var call, out _) && call.Args["format"] == "yyyy-MM-dd" && call.Args["addDays"] == "0", "defaults: " + step.Text);
            Check(WindowsDraft.StepReady(step), "time.format default step is ready");
        });
        test("fix12_trace_keeps_own_timestamp_when_a_protected_value_is_a_date", () => {
            string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-fix12-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            AyarlarYoneticisi.Yapilandir(Path.Combine(root, "settings", "ayarlar.json"));
            try {
                MacroTrace.Configure(Path.Combine(root, "log")); MacroTrace.Protect(DateTime.Now.ToString("yyyy-MM-dd"));
                MacroTrace.Info("app", "fix12.probe", "zaman damgası denemesi"); MacroTrace.Flush();
                string log = string.Join("\n", Directory.GetFiles(MacroTrace.Folder!, "gunluk-*.jsonl").Select(File.ReadAllText));
                var line = log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonDocument.Parse(s).RootElement).Single(r => r.GetProperty("stage").GetString() == "fix12.probe");
                Check(DateTimeOffset.TryParse(line.GetProperty("t").GetString(), out _), "t kept: " + line.GetProperty("t"));
            } finally { MacroTrace.Shutdown(); try { Directory.Delete(root, true); } catch (IOException) { } }
        });
    }
    private sealed class Noop : IDisposable { public void Dispose() { } }
}
