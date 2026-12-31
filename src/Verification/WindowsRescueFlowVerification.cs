using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

// Injected choices and MTA provider: no real app, input, hook or visible question.
internal static class WindowsRescueFlowVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
    private static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
    private static readonly WindowsSelectorPart Tab = new("doc", "TabItem", "", "Yeni belge");
    private static AutomationMacroDefinition Plan() => AutomationMapping.FromWindows(WindowsVerification.Plan(WindowsStepKind.InvokeElement));
    private static WindowsWindowTarget Selected(AutomationMacroDefinition p) => p.Target.Windows! with { Handle = 998, ProcessId = 999, ProcessStartTicks = 888, Title = "Yeni pencere" };
    private static WindowsInspection Snapshot(WindowsWindowTarget target) => new(target, new[] {
        new WindowsElementInfo("0", null, 0, target.Title, "Window", new("live", "", "Window", target.ClassName, target.Title) {
            ScopeClassName = target.ClassName, SelectedTabs = new() { Tab } }, Rectangle.Empty, false, false, "context") }, "fixture");
    private sealed class Host : IWindowsRescueHost
    {
        internal readonly Queue<int> Answers = new();
        internal readonly List<string> Questions = new();
        internal readonly List<string> Notices = new();
        internal WindowsInspection Inspection;
        internal Exception? PickError, ReadError;
        internal AutomationMacroDefinition? Temporary;
        internal WindowsWindowTarget? Pinned;
        internal AutomationRunResult Result = new(AutomationStatus.Verified, "fixture", Array.Empty<AutomationStepResult>());
        internal int Picks, Runs, Saves;
        internal bool Allowed = true, Suppressed, HoldQuestion, HoldPick;
        internal Action<AutomationMacroDefinition, WindowsExtraWindow?, bool>? OnSave;
        internal Action? AfterRead, AfterRun;
        internal Host(AutomationMacroDefinition p, params int[] answers) { Inspection = Snapshot(Selected(p)); foreach (int a in answers) Answers.Enqueue(a); }
        public bool CanContinue => Allowed;
        public Task<int> AskAsync(string question, string[] answers, CancellationToken token) {
            token.ThrowIfCancellationRequested(); Questions.Add(question);
            if (HoldQuestion) return new TaskCompletionSource<int>().Task;
            return Task.FromResult(Answers.Count == 0 ? -1 : Answers.Dequeue());
        }
        public Task<IntPtr> PickAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); Picks++; if (PickError != null) throw PickError; if (HoldPick) return new TaskCompletionSource<IntPtr>().Task; return Task.FromResult((IntPtr)Inspection.Target.Handle); }
        public Task<WindowsInspection> ReadAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token) {
            token.ThrowIfCancellationRequested(); if (ReadError != null) throw ReadError; AfterRead?.Invoke(); return Task.FromResult(Inspection);
        }
        public Task<AutomationRunResult> RunAsync(AutomationMacroDefinition temporary, WindowsWindowTarget selected, CancellationToken token) {
            token.ThrowIfCancellationRequested(); Runs++; Temporary = temporary; Pinned = selected; AfterRun?.Invoke(); return Task.FromResult(Result);
        }
        public void Save(AutomationMacroDefinition source, WindowsExtraWindow? extra, bool suppress = false) { OnSave?.Invoke(source, extra, suppress); Saves++; Suppressed = suppress; }
        public void Notify(string message) => Notices.Add(message);
    }
    private sealed class Driver : IWindowsDriver, IWindowsWindowDiscovery
    {
        internal WindowsInspection Live;
        internal int Sends, Discovery, Reads;
        internal WindowsWindowTarget? LastTarget;
        internal WindowsMacroStep? LastStep;
        internal string Refusal = "";
        internal Driver(WindowsWindowTarget target) { Live = Snapshot(target); }
        public WindowsWindowTarget ResolveWindow(WindowsWindowTarget target, CancellationToken token, bool requireSingle = false) {
            Discovery++; throw new InvalidOperationException("Pinned rescue must never rediscover another window.");
        }
        public WindowsInspection ReadWindowContext(IntPtr window, WindowsWindowTarget expected, CancellationToken token) {
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA, "Not MTA."); token.ThrowIfCancellationRequested(); Reads++; return Live;
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop.");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Live;
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            token.ThrowIfCancellationRequested(); LastTarget = target; LastStep = step;
            if (Refusal.Length > 0) throw new WindowsOperationException(Refusal);
            var tabs = new[] { new WindowsTabContext.Entry(Tab, "live-tab", "0/tabs", true) };
            if (!WindowsTabContext.Guard(step.Element, tabs, "0/menu")) throw WindowsTabContext.Mismatch(target.Title, new[] { Tab });
            if (step.Element.Web && !WindowsSelectorMatching.Element(step.Element, step.Element with { WebHost = "https://other.test" }))
                throw new WindowsOperationException("Web origin değişti.");
            Sends++; return new(true, "fixture verified", true);
        }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string root = Path.Combine(folder, "rescue-flow"); Directory.CreateDirectory(root);
        string PathFor() => Path.Combine(root, Guid.NewGuid().ToString("N"), "windows.json");
        void Flow(AutomationMacroDefinition p, Host h, IdentityMismatch reason = IdentityMismatch.Tab, CancellationToken token = default)
            => Wait(WindowsRescueFlow.RunAsync(p, reason, h, token));
        foreach (var choice in new[] { new[] { 1 }, new[] { -1 }, new[] { 0, 1 }, new[] { 0, -1 } }) {
            var answers = choice;
            test("rescue_no_or_cancel_" + string.Join("_", answers), () => {
                var p = Plan(); var h = new Host(p, answers); Flow(p, h);
                Check(h.Picks == 0 && h.Runs == 0 && h.Saves == 0, "Refusal sent or saved.");
            });
        }
        test("rescue_do_not_ask_persists_and_reenable_drafts", () => {
            var p = Plan(); string path = PathFor(); var store = new WindowsMacroStore(path); store.Save(AutomationMapping.ToWindows(p));
            var h = new Host(p, 2) { OnSave = (m, e, s) => store.UpdateRescue(AutomationMapping.ToWindows(m), e, s) }; Flow(p, h);
            var saved = new WindowsMacroStore(path).Definitions.Single();
            Check(saved.SuppressWindowRescue && h.Runs == 0 && h.Picks == 0, "Suppression not saved.");
            var d = new WindowsDraft(); d.Load(saved); Check(d.SuppressWindowRescue, "Draft lost suppression."); d.SetSuppressWindowRescue(false);
            Check(!d.Definition().SuppressWindowRescue, "Re-enable lost.");
            var a = new AutomationDraft(); a.Load(AutomationMapping.FromWindows(saved)); a.SetSuppressWindowRescue(false);
            Check(!a.Definition().SuppressWindowRescue, "Common draft lost re-enable.");
        });
        foreach (var failure in new Exception[] { new OperationCanceledException("Esc/timeout"), new WindowsOperationException("Hook refused") }) {
            var error = failure;
            test("rescue_pick_cancel_or_fail_" + error.GetType().Name, () => {
                var p = Plan(); var h = new Host(p, 0, 0) { PickError = error }; Flow(p, h);
                Check(h.Runs == 0 && h.Saves == 0, "Cancelled pick sent.");
            });
        }
        test("rescue_read_unknown_incomplete_and_foreign_app", () => {
            var p = Plan();
            var hosts = new[] { new Host(p, 0, 0) { ReadError = new WindowsOperationException("Unreadable") },
                new Host(p, 0, 0) { Inspection = Snapshot(Selected(p)) with { Complete = false } },
                new Host(p, 0, 0) { Inspection = Snapshot(Selected(p) with { ExecutablePath = @"C:\Other\Other.exe" }) } };
            foreach (var h in hosts) { Flow(p, h); Check(h.Runs == 0 && h.Saves == 0, "Invalid selection sent."); }
        });
        foreach (int answer in new[] { 1, -1 }) {
            int a = answer;
            test("rescue_temporary_only_no_save_" + a, () => {
                var p = Plan(); string path = PathFor(); var store = new WindowsMacroStore(path); store.Save(AutomationMapping.ToWindows(p)); byte[] before = File.ReadAllBytes(path);
                var h = new Host(p, 0, 0, a); Flow(p, h, IdentityMismatch.Ambiguous);
                Check(h.Runs == 1 && h.Saves == 0 && h.Temporary!.ExtraWindows.Count == 1 && p.ExtraWindows.Count == 0
                    && h.Pinned == h.Inspection.Target && before.SequenceEqual(File.ReadAllBytes(path)), "Temporary state leaked or wrong target.");
                Check(h.Questions[0].Contains("Multiple windows"), "Ambiguous text missing.");
            });
        }
        test("rescue_explicit_add_atomic_reload", () => {
            var p = Plan(); string path = PathFor(); var store = new WindowsMacroStore(path); store.Save(AutomationMapping.ToWindows(p));
            var h = new Host(p, 0, 0, 0) { OnSave = (m, e, s) => store.UpdateRescue(AutomationMapping.ToWindows(m), e, s) }; Flow(p, h);
            Check(h.Runs == 1 && h.Saves == 1 && new WindowsMacroStore(path).Definitions.Single().ExtraWindows.Single().SelectedTabs.Single() == Tab
                && p.ExtraWindows.Count == 0, "Explicit add failed.");
        });
        foreach (var status in new[] { AutomationStatus.Failed, AutomationStatus.Uncertain, AutomationStatus.Dispatched, AutomationStatus.Cancelled }) {
            var outcome = status;
            test("rescue_one_run_no_retry_" + status, () => {
                var p = Plan(); var h = new Host(p, 0, 0, 1) { Result = new(outcome, "short reason", Array.Empty<AutomationStepResult>()) }; Flow(p, h);
                Check(h.Runs == 1 && h.Saves == 0 && h.Questions.Count == 3, "Automatic retry or missing result.");
                Check(h.Questions[2].Contains(outcome == AutomationStatus.Dispatched ? "gönderildi" : "başarısız"), "Outcome wording wrong.");
            });
        }
        test("rescue_gate_closes_after_pick_or_run", () => {
            var p = Plan(); var h = new Host(p, 0, 0, 0); h.AfterRead = () => h.Allowed = false; Flow(p, h);
            Check(h.Runs == 0 && h.Saves == 0, "Closed gate sent.");
            h = new Host(p, 0, 0, 0); var second = h; h.AfterRun = () => second.Allowed = false; Flow(p, h);
            Check(h.Runs == 1 && h.Saves == 0 && h.Questions.Count == 2, "Closed gate saved.");
        });
        test("rescue_cancelled_before_question", () => {
            var p = Plan(); var h = new Host(p, 0, 0, 0); using var c = new CancellationTokenSource(); c.Cancel(); Flow(p, h, token: c.Token);
            Check(h.Questions.Count == 0 && h.Runs == 0 && h.Saves == 0, "Cancelled flow ran.");
        });
        test("rescue_store_stale_deleted_external_change_and_limit_refused", () => {
            foreach (string change in new[] { "edited", "deleted", "external", "limit" }) {
                var p = Plan(); if (change == "limit") for (int i = 0; i < 16; i++) p.ExtraWindows.Add(WindowsScopeRules.Capture(p.Target.Windows!, Snapshot(Selected(p))));
                string path = PathFor(); var store = new WindowsMacroStore(path); store.Save(AutomationMapping.ToWindows(p));
                if (change == "edited") { var edited = AutomationMapping.ToWindows(p); edited.Name += " edited"; store.Save(edited); }
                if (change == "deleted") store.Delete(p.Id);
                if (change == "external") File.AppendAllText(path, " ");
                byte[] before = File.ReadAllBytes(path); bool refused = false;
                try { store.UpdateRescue(AutomationMapping.ToWindows(p), WindowsScopeRules.Capture(p.Target.Windows!, Snapshot(Selected(p)))); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { refused = true; }
                Check(refused && before.SequenceEqual(File.ReadAllBytes(path)), "Stale/external/limit overwritten: " + change);
            }
        });
        test("rescue_selected_pinned_no_discovery_and_normal_guard", () => {
            var p = Plan(); var selected = Selected(p); p.ExtraWindows.Add(WindowsScopeRules.Capture(p.Target.Windows!, Snapshot(selected)));
            var d = new Driver(selected); using var service = new WindowsMacroService(PathFor(), () => d, () => true);
            var r = Wait(service.RunSelectedAsync(p, selected, () => true, default));
            Check(r.Status == AutomationStatus.Verified && d.Discovery == 0 && d.Reads == 1 && d.Sends == 1 && d.LastTarget == selected
                && d.LastStep!.Element.RuntimeId == "" && d.LastStep.Element.TabGuard!.Scope == WindowsWindowScope.OnlyListed, r.Message);
        });
        foreach (string field in new[] { "hwnd", "pid", "start", "path", "class", "incomplete" }) {
            string key = field;
            test("rescue_selected_identity_not_overridable_" + key, () => {
                var p = Plan(); var selected = Selected(p); var d = new Driver(selected);
                d.Live = key switch {
                    "hwnd" => Snapshot(selected with { Handle = selected.Handle + 1 }),
                    "pid" => Snapshot(selected with { ProcessId = selected.ProcessId + 1 }),
                    "start" => Snapshot(selected with { ProcessStartTicks = selected.ProcessStartTicks + 1 }),
                    "path" => Snapshot(selected with { ExecutablePath = @"C:\Other\Example.exe" }),
                    "class" => Snapshot(selected with { ClassName = "OtherClass" }),
                    _ => Snapshot(selected) with { Complete = false }
                };
                using var service = new WindowsMacroService(PathFor(), () => d, () => true);
                var r = Wait(service.RunSelectedAsync(p, selected, () => true, default));
                Check(r.Status == AutomationStatus.Failed && d.Sends == 0 && d.Discovery == 0, "Identity bypassed: " + key);
            });
        }
        foreach (bool mainGate in new[] { false, true }) {
            bool gate = mainGate;
            test("rescue_normal_and_extra_gate_" + gate, () => {
                var p = Plan(); var d = new Driver(Selected(p)); int factories = 0;
                using var service = new WindowsMacroService(PathFor(), () => { factories++; return d; }, () => gate);
                var r = Wait(service.RunSelectedAsync(p, Selected(p), () => !gate, default));
                Check(r.Status == AutomationStatus.Cancelled && factories == 0 && d.Sends == 0, "Admission gate bypassed.");
            });
        }
        foreach (string refusal in new[] { "Parola alanı", "Birden çok öğe" }) {
            string error = refusal;
            test("rescue_driver_refusal_not_retried_" + refusal, () => {
                var p = Plan(); var d = new Driver(Selected(p)) { Refusal = error }; using var service = new WindowsMacroService(PathFor(), () => d, () => true);
                var r = Wait(service.RunSelectedAsync(p, Selected(p), () => true, default));
                Check(r.Status == AutomationStatus.Failed && d.Sends == 0 && d.Discovery == 0, "Provider refusal bypassed.");
            });
        }
        test("rescue_web_origin_and_tab_guard_retained", () => {
            var p = Plan(); p.ExtraWindows.Add(WindowsScopeRules.Capture(p.Target.Windows!, Snapshot(Selected(p))));
            p.Steps[0] = p.Steps[0] with { Element = p.Steps[0].Element! with { Windows = p.Steps[0].Element!.Windows! with {
                Web = true, WebHost = "https://recorded.test", SelectedTabs = new() { Tab } } } };
            var d = new Driver(Selected(p)); using var service = new WindowsMacroService(PathFor(), () => d, () => true);
            var r = Wait(service.RunSelectedAsync(p, Selected(p), () => true, default));
            Check(r.Status == AutomationStatus.Failed && d.Sends == 0, "Web guard bypassed.");
        });
        test("rescue_question_and_pick_deadlines_discard_without_run", () => {
            Check(WindowsRescuePolicy.TimeoutMs == 30000, "Production deadline changed.");
            foreach (bool pick in new[] { false, true }) {
                var p = Plan(); var h = new Host(p, 0, 0) { HoldQuestion = !pick, HoldPick = pick };
                Wait(WindowsRescueFlow.RunAsync(p, IdentityMismatch.Tab, h, default, timeoutMs: 25));
                Check(h.Runs == 0 && h.Saves == 0 && h.Notices.Single().Contains("iptal"), "Timed out flow ran.");
            }
        });
        test("rescue_trial_activity_lifetime", () => {
            Check(!WindowsRescueActivity.TrialOpen, "Trial leaked before test.");
            using (WindowsRescueActivity.EnterTrial()) Check(WindowsRescueActivity.TrialOpen, "Trial invisible.");
            Check(!WindowsRescueActivity.TrialOpen, "Trial leaked after test.");
        });
        test("rescue_question_noactivation_style_without_show", () => {
            using var form = new WindowsTrialQuestion(new string('ğ', 160) + " penceresini bulamadı. Pencerenizin adı değişti mi?", new[] { "Evet", "Hayır", "Bu makro için bir daha sorma" }, "Pencere seçimi");
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            bool withoutActivation = (bool)typeof(WindowsTrialQuestion).GetProperty("ShowWithoutActivation", flags)!.GetValue(form)!;
            var cp = (CreateParams)typeof(WindowsTrialQuestion).GetProperty("CreateParams", flags)!.GetValue(form)!;
            Check(withoutActivation && (cp.ExStyle & 0x08000000) != 0 && !form.Visible && !form.ShowInTaskbar, "Question activates.");
            form.PerformLayout();
            var layout = (TableLayoutPanel)form.Controls[0]; layout.PerformLayout();
            foreach (Button button in layout.Controls.OfType<Button>()) {
                int row = layout.GetRow(button);
                Check(layout.RowStyles[row].Height >= button.PreferredSize.Height + button.Margin.Vertical, "Themed question button is clipped.");
            }
        });
        test("rescue_trace_attempt_and_required_stages", () => {
            string logs = Path.Combine(root, "trace"); MacroTrace.Configure(logs);
            try {
                using var subscription = MacroTrace.Subscribe(); using var attempt = MacroTrace.EnsureAttempt();
                const string secret = "rescue-private-step-value";
                MacroTrace.ProtectStep(WindowsStepKind.SetText, secret);
                var p = Plan(); var h = new Host(p, 0, 0, 0) { Result = new(AutomationStatus.Verified, secret, Array.Empty<AutomationStepResult>()) }; Flow(p, h);
                var failed = new Host(p, 0, 0, 0) { OnSave = (_, _, _) => throw new IOException("fixture conflict") }; Flow(p, failed);
                MacroTrace.Flush();
                var records = subscription.Take().Select(line => JsonDocument.Parse(line)).ToArray();
                try {
                    var rescue = records.Select(d => d.RootElement).Where(e => e.GetProperty("area").GetString() == "rescue").ToArray();
                    foreach (var stage in new[] { "asked", "answer", "pick.begin", "pick.end", "temp.added", "run", "persist.answer", "persist.saved", "persist.failed" })
                        Check(rescue.Any(e => e.GetProperty("stage").GetString() == stage), "Missing stage: " + stage);
                    Check(!string.Join("", rescue.Select(e => e.GetRawText())).Contains(secret), "Private step value leaked.");
                    Check(rescue.Select(e => e.GetProperty("attempt").GetInt64()).Distinct().Single() == MacroTrace.CurrentAttemptId && MacroTrace.CurrentAttemptId > 0, "Attempt changed.");
                } finally { foreach (var d in records) d.Dispose(); }
            } finally { MacroTrace.Shutdown(); }
        });
    }
}
