using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class WindowsVerification
{
    private static readonly WindowsWindowTarget Target = new(123, 456, 789, @"C:\Applications\Example.exe", "ExampleFrame", "Örnek uygulama") { FrameworkId = "Win32" };
    private static readonly WindowsElementSelector Field = new("1.2", "field", "Edit", "Edit", "Başlık") {
        ScopeClassName = "ExampleFrame", Ancestors = new() { new("panel", "Pane", "Panel", "Form") }
    };
    private sealed class FakeDriver : IWindowsDriver
    {
        public readonly List<int> Threads = new(); public readonly List<WindowsStepKind> Executed = new();
        public Func<WindowsMacroStep, CancellationToken, WindowsActionResult>? Handler;
        public WindowsInspection Snapshot = new(Target, Array.Empty<WindowsElementInfo>(), "örnek");
        public string Apartment = "";
        private void Track() { Threads.Add(Environment.CurrentManagedThreadId); Apartment = Thread.CurrentThread.GetApartmentState().ToString(); }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) { Track(); token.ThrowIfCancellationRequested(); return Snapshot; }
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            Track(); Executed.Add(step.Kind); return Handler?.Invoke(step, token) ?? new(true, step.Kind.ToString());
        }
        public void Dispose() { }
    }
    internal static WindowsMacroDefinition Plan(params WindowsStepKind[] kinds) => new() {
        Name = "Örnek windows makrosu", Target = Target, ExecutionPolicy = kinds.Contains(WindowsStepKind.FocusWindow) ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden,
        Steps = (kinds.Length == 0 ? new[] { WindowsStepKind.SetText, WindowsStepKind.WaitForText } : kinds)
            .Select(kind => new WindowsMacroStep(kind, Field with { Ancestors = Field.Ancestors.ToList() }, "örnek") { AvailableActions = new() { kind } }).ToList()
    };
    private static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    public static int Run()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
        string folder = Path.Combine(Environment.CurrentDirectory, "audit", "windows-verification", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var results = new List<object>(); int failures = 0, tests = 0;
        void Case(string name, Action action) {
            tests++; try { action(); results.Add(new { name, passed = true, error = "" }); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures++; results.Add(new { name, passed = false, error = ex.ToString() }); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
        }
        int count = 0; string Profile() => Path.Combine(folder, (++count).ToString(), "windows.json");
        WindowsMacroService Service(FakeDriver fake, Func<bool>? allowed = null) => new(Profile(), () => fake, allowed ?? (() => true));
        WindowsRunResult RunPlan(WindowsMacroService service, WindowsMacroDefinition plan, CancellationToken token = default)
            => service.RunAsync(plan, token).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

        WindowsContextMenuVerification.RunCases(Case);
        MacroBlock3Verification.RunCases(Case);
        MacroBlock4Verification.RunCases(Case);
        MacroBlock4BVerification.RunCases(Case);
        MacroBlock5Verification.RunCases(Case);
        MacroBlock5BVerification.RunCases(Case);
        MacroBlock5CVerification.RunCases(Case);
        TargetKeyboardVerification.RunCases(Case, folder);
        MacroValuesVerification.RunCases(Case, folder);
        BlockMotorVerification.RunCases(Case, folder);
        MacroTraceVerification.RunCases(Case, folder);
        MacroBlockFix12Verification.RunCases(Case, folder);
        MacroBlockFix13Verification.RunCases(Case, folder);
        WindowsContinuityVerification.RunCases(Case, folder);
        WindowsLaunchVerification.RunCases(Case, folder);
        WindowsSelectorVerification.RunCases(Case, folder);
        WindowsScopeVerification.RunCases(Case, folder);
        WindowsRescueVerification.RunCases(Case, folder);
        WindowsRescueFlowVerification.RunCases(Case, folder);
        TestHookVerification.RunCases(Case, folder);
        WindowsDocumentVerification.RunCases(Case, folder);
        WindowsFixesVerification.RunCases(Case, folder);
        WindowsRunStateVerification.RunCases(Case, folder);
        WindowsPackageVerification.RunCases(Case, folder);
        WindowsFix3Verification.RunCases(Case, folder);
        WindowsFix4Verification.RunCases(Case, folder);
        WindowsFix5Verification.RunCases(Case, folder);
        WindowsFix6Verification.RunCases(Case, folder);
        WindowsFix7Verification.RunCases(Case, folder);
        WindowsFix8Verification.RunCases(Case, folder);
        WindowsFix9Verification.RunCases(Case, folder);
        WindowsFix10Verification.RunCases(Case, folder);
        AltGrKeyboardVerification.RunCases(Case, folder);
        Case("net8_runtime", () => Check(Environment.Version.Major == 8, Environment.Version.ToString()));
        Case("generic_executable_store_not_app_name_allowlist", () => {
            string path = Profile(); var store = new WindowsMacroStore(path); store.Save(Plan());
            var loaded = new WindowsMacroStore(path).Definitions.Single(); Check(loaded.Target.ExecutablePath.EndsWith("Example.exe"), "app narrowed");
            Check(loaded.Steps[0].Element.Ancestors.Single().AutomationId == "panel", "semantic ancestry lost");
        });
        Case("profile_read_never_creates_file", () => { string path = Profile(); var store = new WindowsMacroStore(path); Check(!File.Exists(path) && store.Definitions.Count == 0, "created"); });
        Case("saved_definitions_are_deep_copies", () => {
            var store = new WindowsMacroStore(Profile()); var plan = Plan(); store.Save(plan); plan.Steps[0].Element.Ancestors.Clear(); plan.Steps.Clear();
            var copy = store.Definitions.Single(); copy.Steps[0].Element.Ancestors.Clear(); copy.Steps.Clear();
            Check(store.Definitions.Single().Steps[0].Element.Ancestors.Count == 1, "shared selector reference");
        });
        Case("independent_macros_save_without_trigger", () => {
            string path = Profile(); var store = new WindowsMacroStore(path); store.Save(Plan()); store.Save(Plan());
            Check(store.Definitions.Count == 2 && !File.ReadAllText(path).Contains("Trigger"), "macro still owns trigger");
        });
        Case("corrupt_and_future_profiles_protected", () => {
            foreach (string text in new[] { "{ invalid", "{\"Version\":99,\"Macros\":[]}" }) {
                string path = Profile(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text);
                var store = new WindowsMacroStore(path); bool refused = false; try { store.Save(Plan()); } catch (InvalidOperationException) { refused = true; }
                Check(refused && File.ReadAllText(path) == text, "protected input replaced");
            }
        });
        Case("external_writer_not_overwritten", () => {
            string path = Profile(); var store = new WindowsMacroStore(path); var plan = Plan(); store.Save(plan); string text = File.ReadAllText(path) + "\n "; File.WriteAllText(path, text);
            bool rejected = false; try { store.Delete(plan.Id); } catch (IOException) { rejected = true; }
            Check(rejected && File.ReadAllText(path) == text && store.Definitions.Count == 1, "lost external edit");
        });
        Case("empty_and_invalid_plans_never_construct_driver", () => {
            int created = 0; using var service = new WindowsMacroService(Profile(), () => { created++; return new FakeDriver(); }, () => true);
            var plan = Plan(); plan.Steps.Clear(); Check(RunPlan(service, plan).Status == WindowsRunStatus.Failed && created == 0, "empty plan dispatched");
            plan = Plan(); plan.Steps[0] = plan.Steps[0] with { TimeoutMs = 0 }; Check(RunPlan(service, plan).Status == WindowsRunStatus.Failed && created == 0, "invalid bounds dispatched");
        });
        Case("entire_plan_preflight_blocks_later_incomplete_step", () => {
            int created = 0; using var service = new WindowsMacroService(Profile(), () => { created++; return new FakeDriver(); }, () => true);
            var plan = Plan(WindowsStepKind.InvokeElement, WindowsStepKind.SetText); plan.Steps[1] = plan.Steps[1] with { Text = "" };
            Check(RunPlan(service, plan).Status == WindowsRunStatus.Unsupported && created == 0, "partial mutation before preflight");
        });
        Case("unsupported_step_can_save_but_never_run", () => {
            var fake = new FakeDriver(); using var service = Service(fake); var plan = Plan(WindowsStepKind.Unsupported); service.Save(plan);
            Check(service.Definitions.Count == 1 && RunPlan(service, plan).Status == WindowsRunStatus.Unsupported && fake.Executed.Count == 0, "unsupported dispatched");
        });
        Case("diagnostic_mode_never_constructs_driver", () => {
            int created = 0; using var service = new WindowsMacroService(Profile(), () => { created++; return new FakeDriver(); }, () => false);
            Check(RunPlan(service, Plan()).Status == WindowsRunStatus.Cancelled && created == 0, "diagnostic mutation");
        });
        Case("cancel_before_start_never_constructs_driver", () => {
            int created = 0; using var cancel = new CancellationTokenSource(); cancel.Cancel();
            using var service = new WindowsMacroService(Profile(), () => { created++; return new FakeDriver(); }, () => true);
            Check(RunPlan(service, Plan(), cancel.Token).Status == WindowsRunStatus.Cancelled && created == 0, "cancelled start");
        });
        Case("actions_order_status_and_mta_affinity", () => {
            var fake = new FakeDriver(); using var service = Service(fake); service.InspectAsync((IntPtr)123).GetAwaiter().GetResult();
            var plan = Plan(WindowsStepKind.InvokeElement, WindowsStepKind.SetText, WindowsStepKind.ToggleOn, WindowsStepKind.WaitForText);
            var result = RunPlan(service, plan);
            Check(result.Status == WindowsRunStatus.Verified && fake.Executed.SequenceEqual(plan.Steps.Select(s => s.Kind)) && result.Steps.Count == 4, "wrong sequence");
            Check(fake.Apartment == "MTA" && fake.Threads.Distinct().Count() == 1 && fake.Threads.All(t => t != Environment.CurrentManagedThreadId), "wrong provider thread");
        });
        Case("sent_action_not_falsely_verified", () => {
            var fake = new FakeDriver { Handler = (_, _) => new(false, "gönderildi") }; using var service = Service(fake);
            Check(RunPlan(service, Plan(WindowsStepKind.InvokeElement)).Status == WindowsRunStatus.Dispatched, "false verified");
        });
        Case("unknown_mutation_never_retries_or_continues", () => {
            var fake = new FakeDriver { Handler = (_, _) => throw new WindowsOperationException("gönderim sonrası bağlantı kaybı", true) }; using var service = Service(fake);
            var result = RunPlan(service, Plan(WindowsStepKind.InvokeElement, WindowsStepKind.SetText));
            Check(result.Status == WindowsRunStatus.Uncertain && fake.Executed.Count == 1 && result.Steps.Count == 1, "duplicate/next action");
        });
        Case("known_pre_dispatch_failure_is_failed", () => {
            var fake = new FakeDriver { Handler = (_, _) => throw new WindowsOperationException("tekil hedef yok") }; using var service = Service(fake);
            Check(RunPlan(service, Plan(WindowsStepKind.SetText)).Status == WindowsRunStatus.Failed && fake.Executed.Count == 1, "incorrect uncertainty");
        });
        Case("known_pre_dispatch_cancellation_is_cancelled", () => {
            var fake = new FakeDriver { Handler = (_, _) => throw new WindowsOperationException("iptal", false, new OperationCanceledException()) }; using var service = Service(fake);
            Check(RunPlan(service, Plan(WindowsStepKind.SetText)).Status == WindowsRunStatus.Cancelled, "incorrect cancellation");
        });
        Case("read_only_failure_is_never_mutation_uncertainty", () => {
            var fake = new FakeDriver { Handler = (_, _) => throw new InvalidOperationException("provider read failed") }; using var service = Service(fake);
            Check(RunPlan(service, Plan(WindowsStepKind.WaitForText)).Status == WindowsRunStatus.Failed, "read considered mutation");
        });
        Case("mode_change_stops_next_action", () => {
            bool allowed = true; var fake = new FakeDriver { Handler = (_, _) => { allowed = false; return new(true, "tamam"); } }; using var service = Service(fake, () => allowed);
            Check(RunPlan(service, Plan()).Status == WindowsRunStatus.Cancelled && fake.Executed.Count == 1, "continued after disabled");
        });
        Case("one_run_only_and_pending_cancel", () => {
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var fake = new FakeDriver { Handler = (_, token) => { entered.Set(); release.Wait(3000); token.ThrowIfCancellationRequested(); return new(true, "tamam"); } };
            using var service = Service(fake); var first = service.RunAsync(Plan(WindowsStepKind.WaitForText));
            try { Check(entered.Wait(2000), "worker missing"); Check(RunPlan(service, Plan()).Status == WindowsRunStatus.Busy, "concurrent accepted");
                var pending = service.InspectAsync((IntPtr)123); service.CancelPending(); Check(pending.IsCanceled, "queued work remains"); }
            finally { release.Set(); }
            Check(first.GetAwaiter().GetResult().Status == WindowsRunStatus.Cancelled && fake.Executed.Count == 1, "cancelled queue dispatched");
        });
        Case("driver_startup_failure_resolves_request", () => {
            using var service = new WindowsMacroService(Profile(), () => throw new InvalidOperationException("startup-test"), () => true);
            Check(RunPlan(service, Plan()).Message.Contains("startup-test"), "unresolved factory failure");
        });
        Case("step_deadline_stops_wait_and_later_actions", () => {
            var fake = new FakeDriver { Handler = (_, token) => { token.WaitHandle.WaitOne(1000); token.ThrowIfCancellationRequested(); return new(true, "tamam"); } }; using var service = Service(fake);
            var plan = Plan(WindowsStepKind.WaitForElement, WindowsStepKind.InvokeElement); plan.Steps[0] = plan.Steps[0] with { TimeoutMs = 100 };
            // A step deadline is a failed condition, not a user cancellation (audit/windows-kabul-1h).
            var deadlineResult = RunPlan(service, plan);
            Check(deadlineResult.Status == WindowsRunStatus.Failed && deadlineResult.Message.Contains("Timed out") && fake.Executed.Count == 1, "deadline ignored");
        });
        // Observation correctness (DEVIR-REHBERI §18): unreadable is never absent and never makes a twin look unique.
        Case("observation_unreadable_twin_blocks_false_uniqueness", () => {
            Func<int> pid = () => 7; Func<string> button = () => "Button", id = () => "";
            Func<int> fails = () => throw new System.Runtime.InteropServices.COMException("okunamadı");
            Func<string> failsText = () => throw new TimeoutException("UIA Timeout");
            var match = WindowsObservation.Classify(pid, 7, button, "Button", id, "", () => WindowsObservation.NodeVerdict.Match);
            var twin = WindowsObservation.Classify(pid, 7, failsText, "Button", failsText, "", () => WindowsObservation.NodeVerdict.Match);
            Check(match == WindowsObservation.NodeVerdict.Match && twin == WindowsObservation.NodeVerdict.Possible, "unreadable twin not kept as possible");
            Check(WindowsObservation.Summarize(1, 1) == WindowsObservation.SelectorState.Unknown, "remaining match treated as unique");
            Check(WindowsObservation.Classify(pid, 7, button, "Button", id, "", () => throw new TimeoutException()) == WindowsObservation.NodeVerdict.Possible, "failed selector capture excluded");
            Check(WindowsObservation.Classify(fails, 7, button, "Button", id, "", () => WindowsObservation.NodeVerdict.Match) == WindowsObservation.NodeVerdict.Possible, "unproven process accepted as match");
        });
        Case("observation_only_read_mismatch_excludes", () => {
            Func<int> pid = () => 7; Func<string> failsText = () => throw new TimeoutException();
            Func<WindowsObservation.NodeVerdict> neverCalled = () => throw new InvalidOperationException("full match evaluated");
            Check(WindowsObservation.Classify(() => 9, 7, failsText, "Button", failsText, "", neverCalled) == WindowsObservation.NodeVerdict.Excluded, "other process not excluded");
            Check(WindowsObservation.Classify(pid, 7, () => "Edit", "Button", failsText, "", neverCalled) == WindowsObservation.NodeVerdict.Excluded, "other type not excluded");
            Check(WindowsObservation.Classify(pid, 7, failsText, "Button", () => "other", "save", neverCalled) == WindowsObservation.NodeVerdict.Excluded, "readable different id not excluded");
            Check(WindowsObservation.Classify(pid, 7, failsText, "Button", () => "save", "save", neverCalled) == WindowsObservation.NodeVerdict.Possible, "same id with unknown type excluded");
            Check(WindowsObservation.Classify(pid, 7, failsText, "Button", failsText, "save", neverCalled) == WindowsObservation.NodeVerdict.Possible, "unreadable id excluded");
            Check(WindowsObservation.Classify(pid, 7, () => "Button", "Button", failsText, "", () => WindowsObservation.NodeVerdict.Excluded) == WindowsObservation.NodeVerdict.Excluded, "proven selector mismatch kept");
            bool cancelled = false;
            try { WindowsObservation.Classify(() => throw new OperationCanceledException(), 7, failsText, "Button", failsText, "", neverCalled); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "cancellation swallowed as unreadable");
        });
        Case("observation_summary_table", () => {
            Check(WindowsObservation.Summarize(0, 0) == WindowsObservation.SelectorState.Absent, "absent");
            Check(WindowsObservation.Summarize(1, 0) == WindowsObservation.SelectorState.Present, "present");
            Check(WindowsObservation.Summarize(0, 1) == WindowsObservation.SelectorState.Unknown, "possible-only treated as absent");
            Check(WindowsObservation.Summarize(2, 0) == WindowsObservation.SelectorState.Ambiguous && WindowsObservation.Summarize(2, 3) == WindowsObservation.SelectorState.Ambiguous, "two proven matches not ambiguous");
        });
        Case("observation_unknown_reason_reaches_user_at_deadline", () => {
            var fake = new FakeDriver { Handler = (_, token) => {
                token.WaitHandle.WaitOne(1000);
                throw new WindowsOperationException("Hedef doğrulanamadı: 1 olası aday okunamadı; hedefin varlığı veya tekilliği doğrulanamadı. İşlem gönderilmedi.", false, new OperationCanceledException(token));
            } }; using var service = Service(fake);
            var plan = Plan(WindowsStepKind.WaitForElement, WindowsStepKind.InvokeElement); plan.Steps[0] = plan.Steps[0] with { TimeoutMs = 100 };
            var result = RunPlan(service, plan);
            Check(result.Status == WindowsRunStatus.Failed && result.Message.Contains("Timed out") && result.Message.Contains("olası aday okunamadı") && fake.Executed.Count == 1,
                "unknown observation reported as plain timeout/absent or next step ran: " + result.Message);
        });
        // Hosted content, first version (DEVIR-REHBERI §18): one verified embedded app per window, store v2 only when used.
        var hostedContent = new WindowsHostedContent("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Windows.UI.Core.CoreWindow", 999, 555, 777,
            @"C:\Program Files\WindowsApps\Calculator\CalculatorApp.exe");
        WindowsMacroDefinition HostedPlan()
        {
            var plan = Plan(WindowsStepKind.InvokeElement, WindowsStepKind.FocusWindow);
            plan.Target = Target with { HostedContent = hostedContent };
            plan.Steps[0] = plan.Steps[0] with { Element = plan.Steps[0].Element with { ContentScope = WindowsContentScope.HostedContent, ScopeClassName = hostedContent.RootClassName } };
            plan.Steps[1] = plan.Steps[1] with { Element = new WindowsElementSelector("9", "", "Window", "ExampleFrame", "Örnek uygulama") { ScopeClassName = "ExampleFrame" } };
            return plan;
        }
        Case("hosted_store_v5_preserves_hosted_and_plain_scopes", () => {
            string path = Profile(); var store = new WindowsMacroStore(path);
            store.Save(Plan());
            string plain = File.ReadAllText(path);
            Check(plain.Contains("\"Version\": 5") && !plain.Contains("HostedContent") && !plain.Contains("ContentScope"), "plain v5 profile has invalid shape");
            var plan = HostedPlan(); store.Save(plan);
            string hosted = File.ReadAllText(path);
            Check(hosted.Contains("\"Version\": 5") && hosted.Contains("HostedContent"), "hosted v5 profile lost content");
            var reloaded = new WindowsMacroStore(path);
            var back = reloaded.Definitions.Single(item => item.Id == plan.Id);
            Check(reloaded.Error == null && back.Target.HostedContent == hostedContent && back.Steps[0].Element.ContentScope == WindowsContentScope.HostedContent
                && back.Steps[1].Element.ContentScope == WindowsContentScope.Host, "hosted round trip lost data");
            File.WriteAllText(path, hosted.Replace("\"Version\": 5", "\"Version\": 1"));
            Check(new WindowsMacroStore(path).Error != null, "v1 file with hosted content accepted");
        });
        Case("hosted_store_rejects_unbound_or_popup_content_steps", () => {
            bool Rejected(WindowsMacroDefinition plan) { try { WindowsMacroStore.Validate(plan); return false; } catch (InvalidDataException) { return true; } }
            var unbound = HostedPlan(); unbound.Target = Target;
            var popup = HostedPlan(); popup.Steps[0] = popup.Steps[0] with { Element = popup.Steps[0].Element with { ScopeIsMain = false } };
            var badIdentity = HostedPlan(); badIdentity.Target = badIdentity.Target with { HostedContent = hostedContent with { ApplicationIdentity = "" } };
            Check(Rejected(unbound) && Rejected(popup) && Rejected(badIdentity) && !Rejected(HostedPlan()), "invalid hosted content accepted or valid rejected");
        });
        Case("hosted_rebind_requires_same_package_identity", () => {
            var draft = new WindowsDraft(); draft.Load(HostedPlan());
            var stranger = Target with { Handle = 124, ProcessId = 457, ProcessStartTicks = 790,
                HostedContent = hostedContent with { ApplicationIdentity = "Contoso.Other_x!App", Handle = 1000, ProcessId = 556 } };
            bool refused = false; try { draft.Rebind(stranger); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "another app inside the same frame host was rebound");
            bool refusedMissing = false; try { draft.Rebind(Target with { Handle = 125 }); } catch (InvalidOperationException) { refusedMissing = true; }
            Check(refusedMissing, "frame without embedded content was rebound");
            var same = Target with { Handle = 126, ProcessId = 458, ProcessStartTicks = 791, Title = "Örnek uygulama",
                HostedContent = hostedContent with { Handle = 1001, ProcessId = 557, ProcessStartTicks = 778 } };
            draft.Rebind(same);
            var rebound = draft.Definition();
            Check(rebound.Target.HostedContent!.ProcessId == 557 && rebound.Steps[0].Element.ScopeClassName == hostedContent.RootClassName
                && rebound.Steps[0].Element.ContentScope == WindowsContentScope.HostedContent && rebound.Steps[1].Element.ContentScope == WindowsContentScope.Host,
                "rebinding changed hosted steps into frame steps");
            Check(!WindowsDraft.SameTarget(Target with { HostedContent = hostedContent }, Target with { HostedContent = hostedContent with { ProcessId = 1 } }), "different embedded content treated as same target");
        });
        Case("hosted_frame_only_macro_keeps_package_identity", () => {
            // Astra review #2: no content-scope step, but the recorded window had embedded content.
            var plan = Plan(WindowsStepKind.FocusWindow); plan.Target = Target with { HostedContent = hostedContent };
            plan.Steps[0] = plan.Steps[0] with { Element = new WindowsElementSelector("9", "", "Window", "ExampleFrame", "Örnek uygulama") { ScopeClassName = "ExampleFrame" } };
            var draft = new WindowsDraft(); draft.Load(plan);
            bool otherApp = false; try { draft.Rebind(Target with { Handle = 130, HostedContent = hostedContent with { ApplicationIdentity = "Contoso.Other_x!App" } }); } catch (InvalidOperationException) { otherApp = true; }
            bool noContent = false; try { draft.Rebind(Target with { Handle = 131 }); } catch (InvalidOperationException) { noContent = true; }
            Check(otherApp && noContent, "frame-only macro rebound to another app or to an empty frame");
        });
        Case("selector_content_scope_must_match", () =>
            Check(!WindowsSelectorMatching.Element(Field, Field with { ContentScope = WindowsContentScope.HostedContent })
                && WindowsSelectorMatching.Element(Field, Field with { RuntimeId = "other" }), "frame selector matched embedded content"));
        // Tab guard scoped to the element's own tab containers (DEVIR-REHBERI §18 step 4).
        WindowsTabContext.Entry Tab(string id, string container, bool selected) => new(new("", "TabItem", "", id), id, container, selected);
        var docTabs = "0/2"; var toolTabs = "0/5";
        var before = new List<WindowsTabContext.Entry> { Tab("doc1", docTabs, true), Tab("doc2", docTabs, false), Tab("toolA", toolTabs, true), Tab("toolB", toolTabs, false) };
        WindowsElementSelector Recorded(params string[] ids) => Field with { SelectedTabRuntimeIds = ids.ToList(), SelectedTabs = ids.Select(id => new WindowsSelectorPart("", "TabItem", "", id)).ToList() };
        Case("tab_guard_ignores_unrelated_tab_container", () => {
            var toolSwitched = new List<WindowsTabContext.Entry> { Tab("doc1", docTabs, true), Tab("doc2", docTabs, false), Tab("toolA", toolTabs, false), Tab("toolB", toolTabs, true) };
            // Element inside the document container: an old selector that recorded every selected tab still matches.
            Check(WindowsTabContext.Matches(Recorded("doc1", "toolA"), toolSwitched, "0/2/0/4") && WindowsTabContext.Matches(Recorded("doc1"), toolSwitched, "0/2/0/4"),
                "unrelated tool-panel tab stopped a document macro");
            var parts = Recorded("doc1", "toolA") with { SelectedTabRuntimeIds = new() };
            Check(WindowsTabContext.Matches(parts, toolSwitched, "0/2/0/4"), "name-based guard not scoped");
        });
        Case("tab_guard_still_refuses_own_document_change", () => {
            var docSwitched = new List<WindowsTabContext.Entry> { Tab("doc1", docTabs, false), Tab("doc2", docTabs, true), Tab("toolA", toolTabs, true), Tab("toolB", toolTabs, false) };
            var docClosed = new List<WindowsTabContext.Entry> { Tab("doc2", docTabs, true), Tab("toolA", toolTabs, true) };
            Check(!WindowsTabContext.Matches(Recorded("doc1", "toolA"), docSwitched, "0/2/0/4") && !WindowsTabContext.Matches(Recorded("doc1"), docClosed, "0/2/0/4"),
                "switched or closed own document accepted");
            Check(!WindowsTabContext.Matches(Recorded("doc1", "toolA") with { SelectedTabRuntimeIds = new() }, docSwitched, "0/2/0/4"), "name-based own document change accepted");
        });
        Case("tab_guard_outside_containers_stays_conservative", () => {
            // Notepad-like: the editor is a sibling of the TabView, so any selected-tab change refuses.
            var toolSwitched = new List<WindowsTabContext.Entry> { Tab("doc1", docTabs, true), Tab("doc2", docTabs, false), Tab("toolA", toolTabs, false), Tab("toolB", toolTabs, true) };
            Check(WindowsTabContext.Matches(Recorded("doc1", "toolA"), before, "0/7/1") && !WindowsTabContext.Matches(Recorded("doc1", "toolA"), toolSwitched, "0/7/1")
                && !WindowsTabContext.Matches(Recorded("doc1", "toolA"), toolSwitched, null), "element outside tab containers lost the whole-window guard");
            Check(WindowsTabContext.Relevant(before, "0/7/1").Count == 4 && WindowsTabContext.Relevant(before, "0/2/9").Count == 2, "relevance by container prefix wrong");
            Check(!WindowsTabContext.IsScoped(before, "0/20/1"), "prefix '0/2' matched '0/20'");
        });
        Case("altgr_gate_pairs_consumed_clicks", () => {
            var gate = new AltGrSelectionGate(); Check(gate.LeftDown(true, true) == 0, "unarmed accepted"); gate.Arm();
            Check(gate.LeftDown(false, true) == 0, "no modifier accepted"); Check(gate.LeftDown(true, true) == 2, "valid denied");
            gate.Cancel(); Check(gate.LeftUp() && !gate.LeftUp(), "release leak");
        });
        Case("generic_owner_chain_not_name_based", () => {
            Check(WindowsWindowResolver.ResolveOwned((IntPtr)3, 17, _ => "WpfWindowClass", h => h == (IntPtr)3 ? (IntPtr)2 : h == (IntPtr)2 ? (IntPtr)1 : IntPtr.Zero, _ => 17) == (IntPtr)1, "generic denied");
            Check(WindowsWindowResolver.ResolveOwned((IntPtr)3, 17, _ => "Edit", h => h, _ => 17) == IntPtr.Zero, "cycle accepted");
        });
        Case("selector_semantics_scope_and_generated_classes", () => {
            Check(WindowsSelectorMatching.Element(Field, Field with { RuntimeId = "new-runtime", Name = "changed dynamic caption" }), "stable id rejected");
            Check(!WindowsSelectorMatching.Element(Field, Field with { Ancestors = new() { new("other", "Pane", "Panel", "Form") } }), "wrong ancestor accepted");
            Check(!WindowsSelectorMatching.Element(Field, Field with { ScopeIsMain = false }), "popup/main scope crossed");
            Check(WindowsSelectorMatching.ClassMatches("WindowsForms10.EDIT.app.0.old", "WindowsForms10.EDIT.app.0.new"), "generated forms suffix rejected");
            Check(!WindowsSelectorMatching.ClassMatches("WindowsForms10.EDIT.app.0.old", "WindowsForms10.BUTTON.app.0.new"), "different native types merged");
            Check(WindowsSelectorMatching.ClassMatches("HwndWrapper[Example;;00000000-0000-0000-0000-000000000001]", "HwndWrapper[Example;;00000000-0000-0000-0000-000000000002]"), "WPF generated suffix rejected");
            Check(!WindowsSelectorMatching.ClassMatches("HwndWrapper[Example;;00000000-0000-0000-0000-000000000001]", "HwndWrapper[Other;;00000000-0000-0000-0000-000000000002]"), "different WPF family merged");
        });
        WindowsElementSelector Web(string id = "save", string name = "Kaydet") => new("old-runtime", id, "Button", "", name) {
            Web = true, FrameworkId = "Chrome", WebHost = "https://example.test:8443",
            WebAnchors = new[] { new WindowsSelectorPart("form", "Group", "", "Form") }
        };
        Case("web_json_roundtrip_and_isolated_store", () => {
            var plan = Plan(WindowsStepKind.InvokeElement); plan.Steps[0] = plan.Steps[0] with { Element = Web() };
            string path = Profile(); new WindowsMacroStore(path).Save(plan);
            var loaded = new WindowsMacroStore(path).Definitions.Single().Steps.Single().Element;
            Check(loaded.Web && loaded.WebHost == Web().WebHost && loaded.WebAnchors!.Single() == Web().WebAnchors!.Single()
                && loaded.Ancestors.Count == 0 && WindowsSelectorMatching.Element(Web(), loaded), "web seçici gidiş dönüşte değişti");
        });
        Case("web_legacy_json_unchanged", () => {
            string json = JsonSerializer.Serialize(Field);
            Check(!json.Contains("\"Web"), "eski seçiciye varsayılan web alanı eklendi");
            var loaded = JsonSerializer.Deserialize<WindowsElementSelector>(json)!;
            Check(!loaded.Web && loaded.WebHost == null && loaded.WebAnchors == null
                && JsonSerializer.Serialize(loaded) == json && WindowsSelectorMatching.Element(Field, loaded), "eski seçici değişti");
        });
        Case("web_unstable_id_examples", () => {
            foreach (string id in new[] { ":r1:", ":r7:", "48213792", "deadbeef", "button-a91f23bc", "item-48213", "c56a4180-65aa-42ec-a945-5fd21dec0538" })
                Check(WindowsSelectorMatching.UnstableWebId(id), "kararsız kimlik kabul edildi: " + id);
            foreach (string id in new[] { "", "save", "email", "btnA", "form-main", "item-42" })
                Check(!WindowsSelectorMatching.UnstableWebId(id), "kararlı kimlik elendi: " + id);
        });
        Case("web_stable_id_ignores_caption_css_runtime", () => {
            Check(WindowsSelectorMatching.Element(Web(), Web() with { RuntimeId = "new-runtime", Name = "Yeni başlık", ClassName = "new-css" }), "kararlı kimlik eşleşmedi");
            Check(!WindowsSelectorMatching.Element(Web(), Web("other")) && !WindowsSelectorMatching.Element(Web(), Web() with { ControlType = "Edit" }), "yanlış kimlik/tür kabul edildi");
        });
        Case("web_unstable_id_falls_back_to_nonempty_name", () => {
            Check(WindowsSelectorMatching.Element(Web(":r7:"), Web(":r99:")), "yeniden çizilen kararsız kimlik eşleşmedi");
            Check(!WindowsSelectorMatching.Element(Web(":r7:"), Web(":r7:", "Başka"))
                && !WindowsSelectorMatching.Element(Web(":r7:", ""), Web(":r7:", "")), "ad denetimi atlandı");
            var input = Web(":r7:", "E-posta") with { ControlType = "Edit" };
            Check(WindowsSelectorMatching.Element(input, input with { AutomationId = ":r8:" }), "edit etiketi eşleşmedi");
        });
        Case("web_anchors_ordered_subsequence", () => {
            var near = new WindowsSelectorPart("near", "Group", "", "Yakın");
            var far = new WindowsSelectorPart("far", "Pane", "", "Uzak");
            var wrapper = new WindowsSelectorPart("wrapper", "Group", "", "Yeni");
            var expected = Web() with { WebAnchors = new[] { near, far } };
            Check(WindowsSelectorMatching.Element(expected, Web() with { WebAnchors = new[] { wrapper, wrapper, wrapper, wrapper, near, wrapper, far } }), "yeni sarmalayıcı seçiciyi bozdu");
            Check(!WindowsSelectorMatching.Element(expected, Web() with { WebAnchors = new[] { near } })
                && !WindowsSelectorMatching.Element(expected, Web() with { WebAnchors = new[] { far, near } }), "eksik/ters ata kabul edildi");
        });
        Case("web_anchor_meaning_and_unstable_id", () => {
            Check(!WindowsSelectorMatching.MeaningfulWebAnchor(new(":r7:", "Group", "", ""))
                && !WindowsSelectorMatching.MeaningfulWebAnchor(new("root", "Document", "", "Başlık"))
                && WindowsSelectorMatching.MeaningfulWebAnchor(new("", "List", "", "Ürünler")), "anlamlı ata seçimi hatalı");
            Check(WindowsSelectorMatching.WebChain(new[] { new WindowsSelectorPart(":r7:", "Group", "", "Form") },
                new[] { new WindowsSelectorPart(":r8:", "Group", "", "Form") }), "ata için kararsız kimlik kullanıldı");
        });
        Case("web_host_and_chrome_document_scope_required", () => {
            Check(!WindowsSelectorMatching.Element(Web(), Web() with { WebHost = "https://other.test:8443" })
                && !WindowsSelectorMatching.Element(Web(), Web() with { WebHost = "https://example.test" })
                && !WindowsSelectorMatching.Element(Web(), Web() with { Web = false })
                && !WindowsSelectorMatching.Element(Web(), Web() with { FrameworkId = "Win32" })
                && !WindowsSelectorMatching.Element(Web(), Web() with { ScopeIsMain = false }), "başka köken/kapsam kabul edildi");
        });
        Case("web_origin_drops_private_url_parts", () => {
            Check(WindowsSelectorMatching.WebOrigin("https://user:secret@EXAMPLE.test:8443/private?q=secret#frag") == "https://example.test:8443"
                && WindowsSelectorMatching.WebOrigin("https://example.test:443/path") == "https://example.test"
                && WindowsSelectorMatching.WebOrigin("file:///C:/private/test.html") == "file://"
                && WindowsSelectorMatching.WebOrigin("about:blank") == "", "url kökeni hatalı veya özel bilgi sızıyor");
        });
        Case("web_duplicate_names_ambiguous_even_with_old_runtime", () => {
            var expected = Web("", "Aynı");
            int exact = new[] { expected, expected with { RuntimeId = "twin" } }.Count(candidate => WindowsSelectorMatching.Element(expected, candidate));
            Check(WindowsObservation.Summarize(exact, 0) == WindowsObservation.SelectorState.Ambiguous
                && WindowsObservation.Summarize(1, 1) == WindowsObservation.SelectorState.Unknown, "sahte tekillik üretildi");
        });
        Case("web_document_title_never_matches_by_name", () => {
            Check(!WindowsSelectorMatching.Element(Web("", "Başlık") with { ControlType = "Document" }, Web("", "Başlık") with { ControlType = "Document" }), "belge başlığı seçici yapıldı");
        });
        Case("web_store_rejects_path_and_excess_anchors", () => {
            var plan = Plan(WindowsStepKind.InvokeElement);
            foreach (var selector in new[] { Web() with { WebHost = "https://example.test/private?q=secret" },
                Web() with { WebAnchors = Enumerable.Repeat(Web().WebAnchors![0], 5).ToArray() }, Web() with { Ancestors = Field.Ancestors } }) {
                plan.Steps[0] = plan.Steps[0] with { Element = selector }; bool rejected = false;
                try { WindowsMacroStore.Validate(plan); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "geçersiz web seçicisi saklandı");
            }
        });
        Case("web_minimized_dispatch_does_not_retry", () => {
            var fake = new FakeDriver { Handler = (_, _) => new(false, "Sayfa simge durumunda; işlem gönderildi, geri okuma yapılmadı.", true) };
            using var service = Service(fake); var plan = Plan(WindowsStepKind.SetText, WindowsStepKind.ToggleOn);
            plan.Steps = plan.Steps.Select(s => s with { Element = Web() }).ToList();
            var result = RunPlan(service, plan);
            Check(result.Status == WindowsRunStatus.Dispatched && result.Steps.All(s => s.Sent && s.Status == WindowsRunStatus.Dispatched)
                && fake.Executed.Count == 2, "gönderim tekrarlandı veya belirsiz sayıldı");
        });
        Case("desktop_chain_remains_exact_with_chrome_toolbar", () => {
            Check(WindowsSelectorMatching.Element(Field, Field), "masaüstü seçicisi değişti");
            var changed = Field with { Ancestors = new(Field.Ancestors) { new("wrapper", "Pane", "", "Yeni") } };
            Check(!WindowsSelectorMatching.Element(Field, changed), "masaüstüne alt dizi eşleşmesi uygulandı");
            var toolbar = Field with { FrameworkId = "Chrome" };
            Check(!WindowsSelectorMatching.Element(toolbar, changed with { FrameworkId = "Chrome" }), "tarayıcı arayüzüne web kuralı uygulandı");
        });
        Case("web_id_prefilter_limits_full_reads_to_matching_rows", () => {
            int fullReads = 0, matches = 0;
            for (int row = 0; row < 200; row++)
            {
                string id = "row-" + row;
                var verdict = WindowsObservation.Classify(() => 7, 7, () => "Button", "Button", () => id, "row-199",
                    () => { fullReads++; return WindowsObservation.NodeVerdict.Match; }, prefilterId: true);
                if (verdict == WindowsObservation.NodeVerdict.Match) matches++;
            }
            Check(fullReads == 1 && matches == 1, "liste çözümlemesi farklı kimliklerin ata/belgesini okudu");
        });
        Case("web_id_prefilter_unreadable_twin_stays_unknown", () => {
            int reads = 0;
            var verdict = WindowsObservation.Classify(() => 7, 7, () => "Button", "Button", () => throw new IOException("unreadable"), "row-199",
                () => { reads++; return WindowsObservation.NodeVerdict.Match; }, prefilterId: true);
            Check(verdict == WindowsObservation.NodeVerdict.Possible && reads == 0
                && WindowsObservation.Summarize(1, 1) == WindowsObservation.SelectorState.Unknown, "okunamayan ikiz elendi");
        });
        Case("web_id_prefilter_does_not_hide_duplicates_or_use_unstable_ids", () => {
            foreach (string id in new[] { "row-199", "" })
            {
                int reads = 0;
                for (int i = 0; i < 2; i++)
                    Check(WindowsObservation.Classify(() => 7, 7, () => "Button", "Button", () => "row-199", id,
                        () => { reads++; return WindowsObservation.NodeVerdict.Match; }, prefilterId: true) == WindowsObservation.NodeVerdict.Match, "aday kayboldu");
                Check(reads == 2 && WindowsObservation.Summarize(reads, 0) == WindowsObservation.SelectorState.Ambiguous, "ikiz tekilleştirildi");
            }
        });
        Case("desktop_observation_read_path_unchanged", () => {
            int idReads = 0;
            Check(WindowsObservation.Classify(() => 7, 7, () => "Button", "Button", () => { idReads++; throw new IOException(); }, "button",
                () => WindowsObservation.NodeVerdict.Match) == WindowsObservation.NodeVerdict.Match && idReads == 0, "masaüstüne web ön filtresi uygulandı");
        });
        Case("web_frozen_document_title_rejects_even_same_runtime_tree", () => {
            var freshness = new WindowsWebFreshness();
            freshness.Observe("document-1", "state:0", "state:0 - Google Chrome");
            Check(!freshness.Contradicts("document-1", "state:0", "state:0 - Google Chrome"), "ilk gözlem reddedildi");
            Check(freshness.Contradicts("document-1", "state:0", "state:1 - Google Chrome"), "donmuş belge güncel sayıldı");
            Check(!freshness.Contradicts("document-1", "state:1", "state:1 - Google Chrome"), "güncellenmiş belge reddedildi");
        });
        Case("web_title_guard_does_not_learn_iframe_or_aria_label", () => {
            var freshness = new WindowsWebFreshness();
            freshness.Observe("iframe", "Çerçeve", "Sayfa - Microsoft Edge");
            Check(!freshness.Contradicts("iframe", "Çerçeve", "Yeni sayfa - Microsoft Edge"), "etiket pencere başlığı sanıldı");
            freshness.Observe("top", "Sayfa", "Sayfa - Microsoft Edge");
            freshness.Observe("iframe", "Çerçeve", "Sayfa - Microsoft Edge");
            Check(freshness.Contradicts("top", "Sayfa", "Yeni sayfa - Microsoft Edge"), "iframe üst belge korumasını sildi");
            Check(!freshness.Contradicts("new-document", "Yeni sayfa", "Yeni sayfa - Microsoft Edge"), "yeni runtime eski belge sanıldı");
        });
        WindowsEditorVerification.RunCases(Case, folder);
        WindowsUiVerification.RunCases(Case, folder);
        WindowsWindowFlowVerification.RunCases(Case, folder);
        AutomationVerification.RunCases(Case, folder);
        ProfileVerification.RunCases(Case, folder);
        WindowsCalibrationVerification.RunCases(Case, folder);
        MacroBlockVerification.RunCases(Case, folder);
        MacroBlock2Verification.RunCases(Case, folder);
        WindowsVisualVerification.RunCases(Case, folder);
        WindowsVisualRecordingVerification.RunCases(Case, folder);
        MacroBlock3UiVerification.RunCases(Case);
        File.WriteAllText(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), tests, failures, results,
            scope = "isolated model/service/store/WinForms tests; no real settings or physical AltGr input" }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Windows tests: {tests - failures}/{tests}; {folder}"); return failures == 0 ? 0 : 1;
    }
}
