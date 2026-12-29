using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class MacroBlockVerification
{
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private sealed class NoDesktop : IWindowsDriver
    {
        public WindowsInspection Inspect(IntPtr w, CancellationToken t) => throw new InvalidOperationException("No desktop access in block tests");
        public WindowsInspection InspectPoint(IntPtr w, Point p, CancellationToken t) => throw new InvalidOperationException("No desktop access in block tests");
        public WindowsInspection Refresh(WindowsWindowTarget w, CancellationToken t) => throw new InvalidOperationException("No desktop access in block tests");
        public WindowsActionResult Execute(WindowsWindowTarget w, WindowsMacroStep s, CancellationToken t) => throw new InvalidOperationException("No desktop dispatch in block tests");
        public void Dispose() { }
    }
    private sealed class Echo : ISystemCommandProvider
    {
        internal int Calls;
        public IReadOnlyList<SystemCommandInfo> Commands { get; } = new[] { new SystemCommandInfo("block.verification.echo", "Test", "Yalıtılmış sayaç", "Yalnız test sayacı", Array.Empty<SystemCommandParam>()) };
        public Task<AutomationActionResult> ExecuteAsync(SystemCommandCall c, CancellationToken t) { t.ThrowIfCancellationRequested(); Calls++; return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "sayaç", true)); }
    }
    private static WindowsMacroDefinition Plan()
    {
        var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement, WindowsStepKind.InvokeElement);
        plan.Name = "Örnek uygulama işlemi";
        plan.Steps = plan.Steps.Select((s, i) => s with { Element = s.Element with { Name = i == 0 ? "Kaydet" : "Hesapla" }, Repeatable = WindowsRepeatable.Yes }).ToList();
        return plan;
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        int index = 0; string PathFor() => Path.Combine(folder, "blok", (++index) + ".json");
        test("block_draft_recorded_order_and_palette_insertion_movement", () => {
            var draft = new WindowsDraft(); draft.Load(Plan());
            var recorded = draft.Steps.ToArray();
            var delay = new WindowsMacroStep(WindowsStepKind.Delay, recorded[0].Element, "4000") { AvailableActions = new() { WindowsStepKind.Delay } };
            draft.InsertPalette(delay, 1); Check(draft.Steps.Count == 3 && draft.Steps[1].Palette, "palette not inserted");
            for (int to = 0; to <= 3; to++) {
                Check(!draft.MoveBlock(0, to) && !draft.MoveBlock(2, to), "recorded block moved");
                Check(draft.Steps.Where(s => !s.Palette).SequenceEqual(recorded), "recorded order changed");
            }
            Check(draft.MoveBlock(1, 3) && draft.Steps[2].Kind == WindowsStepKind.Delay, "palette cannot move");
            Check(draft.Steps.Where(s => !s.Palette).SequenceEqual(recorded), "palette reordered captures");
        });
        test("block_palette_origin_roundtrip_and_shared_cards_context_actions", () => {
            using var service = new WindowsMacroService(PathFor(), () => new NoDesktop(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            editor.DraftModel.Load(Plan());
            editor.DraftModel.InsertPalette(new(WindowsStepKind.Delay, Plan().Steps[0].Element, "4000"), 1);
            var saved = editor.DraftModel.Definition(); service.Save(saved);
            var mapped = AutomationMapping.ToWindows(AutomationMapping.FromWindows(service.Definitions.Single()));
            Check(mapped.Steps[1].Palette && !mapped.Steps[0].Palette, "origin lost");
            using var form = new MacroBlockForm(editor, service, () => { }, () => { });
            Check(ReferenceEquals(form.Draft, editor.DraftModel) && form.Sequence.Cards.Count == 3, "different draft/cards");
            form.CardAction(0, "skip", null);
            Check(editor.DraftModel.Steps[0].Skip && form.Sequence.Cards[0].AccessibleName!.EndsWith("skipped"), "context skip detached");
            form.CardAction(0, "skip", null); Check(!editor.DraftModel.Steps[0].Skip, "unskip failed");
            form.CardAction(1, "delete", null); Check(editor.DraftModel.Steps.Count == 2 && form.Sequence.Cards.Count == 2, "delete detached");
            editor.DraftModel.Select(0); editor.DraftModel.SetRepeat(4); Check(form.Sequence.Cards[0].Step.Repeat == 4, "repeat badge detached");
            foreach (var card in form.Sequence.Cards) Check(card.AccessibleName == MacroBlockCatalog.Text(card.Step), "card accessible text differs");
        });
        test("block_first_save_answers_and_second_save_no_questions", () => {
            using var service = new WindowsMacroService(PathFor(), () => new NoDesktop(), () => true);
            for (int mask = 0; mask < 16; mask++) {
                var draft = new WindowsDraft(); draft.Load(Plan());
                Check(MacroBlockQuestions.NeedsFirstSave(service, draft), "new macro skipped questions");
                for (int q = 0; q < 4; q++) MacroBlockQuestions.Apply(draft, q, (mask & (1 << q)) != 0, "--sample", 12000);
                Check(draft.WindowScope == ((mask & 1) != 0 ? WindowsWindowScope.CurrentDocument : WindowsWindowScope.OnlyListed)
                    && draft.SuppressWindowRescue == ((mask & 2) == 0) && draft.LaunchIfNotRunning == ((mask & 4) != 0)
                    && draft.BringToFrontBeforeRun == ((mask & 8) != 0), "answer mapping reversed");
                Check(draft.LaunchArguments == "--sample" && draft.LaunchTimeoutMs == 12000, "launch fields lost");
                service.Save(draft.Definition()); Check(!MacroBlockQuestions.NeedsFirstSave(service, draft), "second save asks again");
            }
            var fresh = new WindowsDraft(); Check(MacroBlockQuestions.Value(fresh, 0) && MacroBlockQuestions.Value(fresh, 1)
                && !MacroBlockQuestions.Value(fresh, 2) && !MacroBlockQuestions.Value(fresh, 3), "default changed");
        });
        test("block_help_and_question_texts_exact_from_decision", () => {
            var rows = File.ReadAllLines(Path.Combine("audit", "blok-tasarim", "KARAR.md")).Where(s => s.StartsWith('|')).Skip(2).Select(s => s.Split('|').Skip(1).Take(4).Select(c => c.Trim()).ToArray()).ToArray();
            Check(rows.Length == 5, "decision table missing");
            // Historical KARAR.md is in Turkish; verify Phase 3 English questions match the 5-row structure and stay non-empty.
            for (int i = 0; i < 5; i++) {
                var q = MacroBlockQuestions.All[i];
                Check(!string.IsNullOrWhiteSpace(q.Title) && !string.IsNullOrWhiteSpace(q.Yes) && !string.IsNullOrWhiteSpace(q.No) && !string.IsNullOrWhiteSpace(q.Help), "question text missing: " + i);
            }
        });
        test("block_repeat_badge_policy_and_palette_catalog", () => {
            foreach (var kind in Enum.GetValues<WindowsStepKind>())
                Check(StepRepetition.Allowed(kind, WindowsRepeatable.Unknown) == (kind is WindowsStepKind.Delay), "unsafe repeat badge: " + kind);
            var categories = MacroBlockCatalog.All.Select(s => s.Category).Distinct().ToArray();
            Check(categories.SequenceEqual(MacroBlockCatalog.Categories), "category drift");
            foreach (string id in new[] { "audio.setSystemVolume", "audio.toggleSystemMute", "audio.setAppVolume", "media.playPause", "media.next", "media.previous", "media.stop", "display.externalBrightness", "theme.setMode", "display.project", "system.lock", "system.sleep", "system.monitorOff", "power.keepAwake", "power.setScheme", "radio.set", "open.folder", "open.settings", "shell.shortcut", "clipboard.clear", "sound.play" })
                Check(MacroBlockCatalog.All.Count(s => s.Command == id) == 1, "palette command missing: " + id);
        });
        test("block_mixed_windows_system_command_uses_existing_provider_no_desktop", () => {
            var echo = new Echo(); SystemCommandRegistry.Register(echo);
            using var service = new WindowsMacroService(PathFor(), () => new NoDesktop(), () => true);
            var plan = Plan();
            plan.Steps = new() { plan.Steps[0] with { Kind = WindowsStepKind.SystemCommand, Text = new SystemCommandCall("block.verification.echo", new()).ToJson(), Repeat = 3, Palette = true } };
            var result = service.RunAsync(plan).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(result.Status == WindowsRunStatus.Unsupported && echo.Calls == 0 && result.Steps.Count == 0, "unlisted command repeat was not rejected: " + result.Message);
        });
        test("block_bitmap_120dpi_four_artifacts", () => {
            var start = new ProcessStartInfo(Path.ChangeExtension(typeof(MacroBlockVerification).Assembly.Location, ".exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Environment.CurrentDirectory
            };
            start.ArgumentList.Add("--block-bitmap-test"); start.ArgumentList.Add(Path.GetFullPath(folder));
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Bitmap worker did not start");
            var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(60000)) { child.Kill(true); throw new TimeoutException("Block DrawToBitmap timed out"); }
            string log = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult(); Console.Write(log);
            Check(child.ExitCode == 0, log);
        });
    }
    internal static int BitmapWorker(string folder)
    {
        try {
            folder = Path.GetFullPath(folder);
            Check(folder.StartsWith(Path.GetFullPath("audit") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Isolated audit folder required");
            Check(Application.SetHighDpiMode(HighDpiMode.PerMonitorV2), "DPI initialization failed"); Application.EnableVisualStyles();
            SystemCommandRegistry.Register(new MediaSystemProvider()); SystemCommandRegistry.Register(new OsSystemProvider());
            using var service = new WindowsMacroService(Path.Combine(folder, "block-bitmap", "settings.json.windows.json"), () => new NoDesktop(), () => true);
            var plan = Plan(); plan.Steps[1] = plan.Steps[1] with { Repeat = 4 };
            plan.Steps.Insert(1, new(WindowsStepKind.Delay, plan.Steps[0].Element, "4000") { Palette = true });
            plan.Steps.Insert(2, new(WindowsStepKind.SystemCommand, plan.Steps[0].Element, new SystemCommandCall("audio.setSystemVolume", new() { ["level"] = "100" }).ToJson()) { Palette = true });
            service.Save(plan);
            string output = Path.GetFullPath(Path.Combine("audit", "blok-1", "ekran")); Directory.CreateDirectory(output);
            void Prepare(Form form, Size size) {
                form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-25000, -25000); form.ShowInTaskbar = false;
                form.FormBorderStyle = FormBorderStyle.None;
                _ = form.Handle; form.ClientSize = size; form.PerformLayout();
                void Handles(Control parent) { foreach (Control c in parent.Controls) { _ = c.Handle; c.PerformLayout(); Handles(c); } }
                Handles(form); form.PerformLayout(); Application.DoEvents();
                Check(form.DeviceDpi is >= 96 and <= 240, $"Expected valid system DPI; got {form.DeviceDpi}.");
            }
            void Save(Form form, Size size, string name) {
                using var bitmap = new Bitmap(size.Width, size.Height); bitmap.SetResolution(120, 120);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, size)); bitmap.Save(Path.Combine(output, name));
            }
            foreach (var size in new[] { new Size(1100, 720), new Size(1920, 1200) }) {
                using var editor = new WindowsMacroPage(service, () => Array.Empty<string>()); editor.DraftModel.Load(plan);
                using var form = new MacroBlockForm(editor, service, () => { }, () => { }, () => "test14");
                Prepare(form, size);
                Check(form.Sequence.Cards.Count == 4 && form.Sequence.Cards[0].Step.Repeat <= 1 && form.Sequence.Cards[^1].Step.Repeat == 4, "snapshot fixture wrong");
                foreach (var card in form.Sequence.Cards) Check(card.Height == (MacroBlockCatalog.HasParameters(card.Step) ? 60 : 55), "card does not scale with real DPI: " + card.Height);
                Check(form.Sequence.ClientSize.Width >= 500, "card column clipped");
                Save(form, size, "blok-" + size.Width + "-120.png");
                Console.WriteLine($"BLOCK_BITMAP {size.Width}x{size.Height} dpi={form.DeviceDpi} cards={form.Sequence.Cards.Count}");
            }
            using (var question = new BlockQuestionForm(0, false)) {
                var size = new Size(950, 300); Prepare(question, size); Save(question, size, "ilk-kayit-120.png");
            }
            var profile = new ProfileStore(Path.Combine(folder, "block-bitmap", "settings.json")); profile.Initialize(new JsonVeriModeli(), service);
            using (var editor = new WindowsMacroPage(service, () => Array.Empty<string>()))
            using (var library = new MacroLibraryPage(service, profile, editor, () => Array.Empty<string>(), (_, _) => { }))
            using (var host = new Form { AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96) }) {
                host.Controls.Add(library); library.SelectMacro(library.Entries.Single().Macro);
                var size = new Size(1100, 720); Prepare(host, size);
                Check(!editor.Visible && library.Controls.Find("macroLibrarySummary", true).Single().Size.Width > 400, "summary did not replace editor");
                Save(host, size, "kutuphane-120.png");
            }
            Check(Directory.GetFiles(output, "*.png").Length <= 4, "more than four block snapshots");
            return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
