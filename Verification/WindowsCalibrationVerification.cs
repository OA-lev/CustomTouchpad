using System.Drawing;
using System.Text.Json;

namespace CustomTouchpad;

internal static class WindowsCalibrationVerification
{
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static bool Rejected(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
    private static WindowsMacroStep Step(WindowsStepKind kind = WindowsStepKind.InvokeElement, WindowsActionMethod method = WindowsActionMethod.Auto)
        => WindowsVerification.Plan(kind).Steps[0] with { Method = method };
    private sealed class ProviderDriver : IWindowsDriver
    {
        internal WindowsActionProvider Provider = new();
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => throw new InvalidOperationException("No desktop");
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) => Provider.Execute(step, token);
        public void Dispose() { }
    }
    private sealed class Node(string type, Node? parent = null)
    { internal string Type = type; internal Node? Parent = parent; internal bool Action, Scope = true, Root; }
    private static Node Promote(Node leaf) => WindowsAncestorPromotion.Promote(leaf, n => n.Parent, n => n.Type, n => n.Action, n => n.Scope, n => n.Root);
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string root = Path.Combine(folder, "dene"); Directory.CreateDirectory(root);
        var target = WindowsVerification.Plan().Target;
        int profile = 0; string PathFor() => Path.Combine(root, (++profile) + ".json");
        WindowsRunResult Run(ProviderDriver fake, WindowsMacroStep step) {
            using var service = new WindowsMacroService(PathFor(), () => fake, () => true);
            var definition = WindowsVerification.Plan(step.Kind); definition.Steps = new() { step };
            if (step.Kind == WindowsStepKind.FocusElement) definition.ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly;
            return service.RunAsync(definition).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        foreach (var method in new[] { WindowsActionMethod.Invoke, WindowsActionMethod.Expand, WindowsActionMethod.LegacyDefault, WindowsActionMethod.NativeButtonClick }) {
            test("dene_actual_method_" + method, () => {
                int sent = 0; var provider = new WindowsActionProvider { NativeButtonVerified = method == WindowsActionMethod.NativeButtonClick, MenuButton = true };
                provider.Send[method] = () => sent++;
                var result = Run(new ProviderDriver { Provider = provider }, Step()).Steps.Single();
                Check(result.Method == method && result.Sent && sent == 1, "actual method lost or multiple dispatches");
            });
        }
        test("dene_auto_native_before_invoke", () => {
            int native = 0, invoke = 0; var provider = new WindowsActionProvider { NativeButtonVerified = true };
            provider.Send[WindowsActionMethod.NativeButtonClick] = () => native++; provider.Send[WindowsActionMethod.Invoke] = () => invoke++;
            var result = Run(new ProviderDriver { Provider = provider }, Step()).Steps.Single();
            Check(native == 1 && invoke == 0 && result.Method == WindowsActionMethod.NativeButtonClick, "native precedence lost");
        });
        foreach (var method in new[] { WindowsActionMethod.Invoke, WindowsActionMethod.Expand, WindowsActionMethod.LegacyDefault, WindowsActionMethod.NativeButtonClick }) {
            test("dene_fixed_missing_zero_alternatives_" + method, () => {
                int sent = 0; var provider = new WindowsActionProvider();
                foreach (var other in new[] { WindowsActionMethod.Invoke, WindowsActionMethod.Expand, WindowsActionMethod.LegacyDefault }) if (other != method) provider.Send[other] = () => sent++;
                var result = Run(new ProviderDriver { Provider = provider }, Step(method: method));
                Check(result.Status == WindowsRunStatus.Failed && sent == 0 && !result.Steps.Single().Sent && result.Message.Contains("Dene"), "missing fixed method fell back");
            });
        }
        test("dene_fixed_invoke_bypasses_native_without_retry", () => {
            int native = 0, invoke = 0; var provider = new WindowsActionProvider { NativeButtonVerified = true };
            provider.Send[WindowsActionMethod.NativeButtonClick] = () => native++; provider.Send[WindowsActionMethod.Invoke] = () => invoke++;
            var result = Run(new ProviderDriver { Provider = provider }, Step(method: WindowsActionMethod.Invoke));
            Check(native == 0 && invoke == 1 && result.Steps[0].Method == WindowsActionMethod.Invoke, "fixed method overridden");
        });
        test("dene_sent_exception_keeps_method_no_retry", () => {
            int calls = 0; var provider = new WindowsActionProvider();
            provider.Send[WindowsActionMethod.Invoke] = () => { calls++; throw new IOException("provider stopped"); };
            provider.Send[WindowsActionMethod.LegacyDefault] = () => calls++;
            var result = Run(new ProviderDriver { Provider = provider }, Step());
            Check(result.Status == WindowsRunStatus.Uncertain && calls == 1 && result.Steps[0].Method == WindowsActionMethod.Invoke, "exception retried or method lost");
        });
        foreach (bool focused in new[] { true, false }) {
            test("dene_focus_readback_" + focused, () => {
                int sends = 0, reads = 0; var provider = new WindowsActionProvider();
                provider.Send[WindowsActionMethod.Focus] = () => sends++;
                provider.Desired[WindowsActionMethod.Focus] = () => ++reads > 1 && focused;
                var result = Run(new ProviderDriver { Provider = provider }, Step(WindowsStepKind.FocusElement));
                Check(sends == 1 && reads == 2 && result.Status == (focused ? WindowsRunStatus.Verified : WindowsRunStatus.Uncertain) && result.Steps[0].Method == WindowsActionMethod.Focus, "focus missing dispatch/readback");
            });
        }
        test("dene_focus_foreground_permission_required", () => {
            var definition = WindowsVerification.Plan(); definition.Steps = new() { Step(WindowsStepKind.FocusElement) };
            bool rejected = false; try { WindowsMacroStore.Validate(definition); } catch (InvalidDataException) { rejected = true; }
            var draft = new WindowsDraft(); draft.Load(definition);
            Check(rejected && draft.Definition().ExecutionPolicy == ExecutionPolicy.ForegroundAllowedExplicitly && WindowsDraft.Label(definition.Steps[0], 0).Contains("bring window to front"), "focus policy not explicit");
        });
        test("dene_enum_legacy_values_unchanged", () => {
            var names = new[] { "AppendText", "WaitForText", "InvokeElement", "Unsupported", "SetText", "SelectItem", "ToggleOn", "ToggleOff", "Expand", "Collapse", "SetRangeValue", "WaitForElement", "WaitForElementGone", "FocusWindow", "Delay", "ScrollIntoView", "ClearText", "AcceptDialog", "DismissDialog", "SystemCommand", "WaitForNewWindow" };
            for (int i = 0; i < names.Length; i++) Check((int)Enum.Parse<WindowsStepKind>(names[i]) == i, names[i]);
            Check((int)WindowsStepKind.FocusElement == 21 && (int)WindowsActionMethod.Auto == 0, "not append-only");
        });
        test("dene_method_save_load_and_mapping", () => {
            var definition = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
            definition.Steps[0] = Step(method: WindowsActionMethod.LegacyDefault) with { Calibration = WindowsCalibrationState.Confirmed, RepeatabilityAsked = true, Repeatable = WindowsRepeatable.No };
            string path = PathFor(); new WindowsMacroStore(path).Save(definition);
            var loaded = new WindowsMacroStore(path).Definitions.Single();
            var roundtrip = AutomationMapping.ToWindows(AutomationMapping.FromWindows(loaded)).Steps.Single();
            Check(roundtrip.Method == WindowsActionMethod.LegacyDefault && roundtrip.Calibration == WindowsCalibrationState.Confirmed && roundtrip.Repeatable == WindowsRepeatable.No && roundtrip.RepeatabilityAsked, "method metadata lost");
        });
        test("dene_old_document_without_method_is_auto", () => {
            var definition = WindowsVerification.Plan(WindowsStepKind.InvokeElement); string path = PathFor();
            var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new { Version = 5, Macros = new[] { definition } }))!;
            var step = node["Macros"]![0]!["Steps"]![0]!.AsObject();
            foreach (string name in new[] { "Method", "Repeatable", "RepeatabilityAsked", "Calibration" }) step.Remove(name);
            File.WriteAllText(path, node.ToJsonString());
            var store = new WindowsMacroStore(path);
            Check(store.Error == null && store.Definitions.Single().Steps[0].Method == WindowsActionMethod.Auto && store.Definitions.Single().IsReady, "legacy default lost");
        });
        foreach (var invalid in new[] { Step(method: (WindowsActionMethod)999), Step(WindowsStepKind.ToggleOn, WindowsActionMethod.Invoke) }) {
            test("dene_invalid_method_not_ready_" + invalid.Method + invalid.Kind, () => {
                var definition = WindowsVerification.Plan(); definition.Steps = new() { invalid }; string path = PathFor();
                new WindowsMacroStore(path).Save(definition); var loaded = new WindowsMacroStore(path).Definitions.Single();
                int calls = 0; var provider = new WindowsActionProvider(); provider.Send[WindowsActionMethod.Invoke] = () => calls++;
                Check(!loaded.IsReady && !AutomationMapping.FromWindows(loaded).IsReady && Run(new ProviderDriver { Provider = provider }, invalid).Status == WindowsRunStatus.Unsupported && calls == 0, "invalid method sent");
            });
        }
        foreach (var kind in new[] { WindowsStepKind.SelectItem, WindowsStepKind.ToggleOn, WindowsStepKind.Expand, WindowsStepKind.Collapse, WindowsStepKind.FocusElement }) {
            test("dene_already_satisfied_" + kind, () => {
                int sends = 0; var method = WindowsMethods.ForKind(kind); var provider = new WindowsActionProvider();
                provider.Send[method] = () => sends++; provider.Desired[method] = () => true;
                var result = Run(new ProviderDriver { Provider = provider }, Step(kind)).Steps.Single();
                Check(result.AlreadySatisfied && !result.Sent && result.Method == method && sends == 0, "no-op looked like dispatch");
                var model = new WindowsCalibration(Step(kind)); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>()); model.Observe(result);
                Check(model.Phase == WindowsTrialPhase.Outcome && model.Step.Calibration != WindowsCalibrationState.Confirmed, "no-op auto calibrated");
                model.Answer(WindowsTrialAnswer.Worked); Check(model.Step.Calibration == WindowsCalibrationState.None, "no-op changed previous calibration");
            });
        }
        test("dene_worked_pins_real_method", () => {
            var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.LegacyDefault }); model.Answer(WindowsTrialAnswer.Worked);
            Check(model.Phase == WindowsTrialPhase.Done && model.Step.Method == WindowsActionMethod.LegacyDefault && model.Step.Calibration == WindowsCalibrationState.Confirmed, "confirmation lost");
        });
        foreach (var repeat in new[] { WindowsRepeatable.No, WindowsRepeatable.Unknown }) {
            test("dene_repeat_harmful_or_unknown_one_attempt_" + repeat, () => {
                var model = new WindowsCalibration(Step()); model.Repeatability(repeat); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
                model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Invoke }); model.Answer(WindowsTrialAnswer.Failed);
                Check(model.Phase == WindowsTrialPhase.Done && Rejected(() => model.BeginAttempt(true, new[] { WindowsActionMethod.Expand })), "second send authorized");
                Check(new WindowsCalibration(model.Step).Phase == WindowsTrialPhase.Initial, "repeatability asked twice");
            });
        }
        test("dene_unsure_stops_second_send", () => {
            var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Uncertain, "unknown") { Sent = true, Method = WindowsActionMethod.Invoke }); model.Answer(WindowsTrialAnswer.Unsure);
            Check(model.Phase == WindowsTrialPhase.Done && model.Step.Calibration == WindowsCalibrationState.Unconfirmed && Rejected(() => model.BeginAttempt(true, new[] { WindowsActionMethod.Expand })), "unsure retried");
        });
        test("dene_verified_changed_auto_confirms", () => {
            var model = new WindowsCalibration(Step(WindowsStepKind.Expand)); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Verified, "opened") { Sent = true, Method = WindowsActionMethod.Expand });
            Check(model.Phase == WindowsTrialPhase.Done && model.Step.Calibration == WindowsCalibrationState.Confirmed, "verified asked again");
        });
        test("dene_menu_repair_reset_each_attempt_and_kind_saved", () => {
            var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.LegacyDefault }); model.Answer(WindowsTrialAnswer.Failed);
            model.Choose(WindowsExpectedEffect.Menu, new[] { WindowsActionMethod.Expand, WindowsActionMethod.LegacyDefault });
            Check(model.Phase == WindowsTrialPhase.Reset && model.Pending == WindowsActionMethod.Expand, "wrong candidate");
            var attempt = model.BeginAttempt(true, new[] { WindowsActionMethod.Expand }); Check(attempt.Kind == WindowsStepKind.Expand, "kind not mapped");
            Check(Rejected(() => model.BeginAttempt(true, new[] { WindowsActionMethod.Expand })), "concurrent attempt allowed");
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Expand }); model.Answer(WindowsTrialAnswer.Worked);
            Check(model.Step.Kind == WindowsStepKind.Expand && model.Step.Method == WindowsActionMethod.Expand, "repaired pair lost");
        });
        test("dene_unknown_effect_never_tries_all", () => {
            var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Invoke }); model.Answer(WindowsTrialAnswer.Failed);
            model.Choose(WindowsExpectedEffect.Unknown, Enum.GetValues<WindowsActionMethod>());
            Check(model.Phase == WindowsTrialPhase.Done && model.Step.Calibration == WindowsCalibrationState.Failed, "unknown tried everything");
        });
        test("dene_class_candidate_orders_and_filtering", () => {
            var methods = new[] { WindowsActionMethod.Expand, WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault, WindowsActionMethod.Select, WindowsActionMethod.ToggleOn, WindowsActionMethod.Focus };
            var expected = new Dictionary<WindowsExpectedEffect, WindowsActionMethod[]> {
                [WindowsExpectedEffect.Menu] = new[] { WindowsActionMethod.Expand, WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault },
                [WindowsExpectedEffect.NewPage] = new[] { WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault },
                [WindowsExpectedEffect.Selection] = new[] { WindowsActionMethod.Select, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ToggleOn, WindowsActionMethod.Invoke },
                [WindowsExpectedEffect.Caret] = new[] { WindowsActionMethod.Focus },
                [WindowsExpectedEffect.Action] = new[] { WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault },
            };
            foreach (var pair in expected) Check(WindowsCalibration.Candidates(pair.Key, methods).SequenceEqual(pair.Value), "candidate order " + pair.Key);
            Check(WindowsCalibration.Candidates(WindowsExpectedEffect.Menu, new[] { WindowsActionMethod.Invoke }).SequenceEqual(new[] { WindowsActionMethod.Invoke }), "missing capabilities guessed");
        });
        test("dene_native_candidates_before_invoke_only_after_proof", () => {
            foreach (var effect in new[] { WindowsExpectedEffect.Action, WindowsExpectedEffect.NewPage }) {
                var result = WindowsCalibration.Candidates(effect, new[] { WindowsActionMethod.Invoke, WindowsActionMethod.NativeButtonClick });
                Check(result[0] == WindowsActionMethod.NativeButtonClick && result[1] == WindowsActionMethod.Invoke, "native priority " + effect);
            }
            Check(!WindowsCalibration.Candidates(WindowsExpectedEffect.Menu, new[] { WindowsActionMethod.Invoke, WindowsActionMethod.NativeButtonClick }).Contains(WindowsActionMethod.NativeButtonClick), "native leaked to another effect class");
            int sends = 0; var provider = new WindowsActionProvider(); provider.Send[WindowsActionMethod.NativeButtonClick] = () => sends++;
            var result2 = Run(new ProviderDriver { Provider = provider }, Step(method: WindowsActionMethod.NativeButtonClick));
            Check(result2.Status == WindowsRunStatus.Failed && sends == 0, "unproven HWND accepted");
        });
        foreach (string type in new[] { "Text", "Image", "Group", "Custom", "Pane" }) {
            test("dene_promote_actionless_" + type, () => {
                var button = new Node("Button") { Action = true }; var middle = new Node("Group", button); var leaf = new Node(type, middle);
                Check(Promote(leaf) == button, "first actionable ancestor not selected");
            });
        }
        test("dene_promotion_eight_levels", () => {
            Node Chain(int levels) { var node = new Node("Button") { Action = true }; for (int i = 0; i < levels; i++) node = new Node("Text", node); return node; }
            var eight = Chain(8); var nine = Chain(9);
            Check(Promote(eight).Type == "Button" && Promote(nine) == nine, "depth cap changed");
        });
        foreach (string boundary in new[] { "Document", "Window", "Edit", "Root", "ProcessOrScope" }) {
            test("dene_promotion_boundary_" + boundary, () => {
                var button = new Node("Button") { Action = true }; var wall = new Node(boundary, button) { Root = boundary == "Root", Scope = boundary != "ProcessOrScope" }; var leaf = new Node("Text", wall);
                Check(Promote(leaf) == leaf, "boundary crossed");
            });
        }
        foreach (string type in new[] { "Edit", "Document" }) {
            test("dene_text_entry_never_promoted_" + type, () => { var leaf = new Node(type, new Node("Button") { Action = true }); Check(Promote(leaf) == leaf, "text entry promoted"); });
        }
        test("dene_promoted_duplicate_recording_refused", () => {
            var selector = Step().Element with { ControlType = "Button", RuntimeId = "promoted" };
            var check = WindowsRecording.Match(target, selector, new[] { selector, selector with { RuntimeId = "duplicate" } }, true);
            var info = new WindowsElementInfo("promoted", null, 0, "Save", "Button", selector, new Rectangle(0, 0, 20, 20), false, false, "promoted") { RecordCheck = check };
            var draft = new WindowsDraft(); Check(!check.Unique && Rejected(() => draft.Record(target, info)) && draft.Steps.Count == 0, "promotion bypassed uniqueness");
        });
        test("dene_expand_default_focus_default_no_silent_wait", () => {
            WindowsDraft Draft(string type, params WindowsStepKind[] actions) {
                var draft = new WindowsDraft(); var info = new WindowsElementInfo("picked", null, 0, "Picked", type, Step().Element with { ControlType = type }, new Rectangle(0, 0, 30, 20), false, false, "test") { Actions = actions.ToList(), Methods = type == "Button" ? new() { WindowsActionMethod.Expand, WindowsActionMethod.LegacyDefault } : new() };
                WindowsContinuityVerification.RecordFixture(draft, target, info); return draft;
            }
            Check(Draft("Button", WindowsStepKind.InvokeElement, WindowsStepKind.Expand).Selected!.Kind == WindowsStepKind.Expand, "button did not default Expand");
            var unknown = new WindowsDraft();
            var uncertain = new WindowsElementInfo("unknown", null, 0, "Unknown", "Button", Step().Element, new Rectangle(0, 0, 30, 20), false, false, "methods unreadable") {
                Actions = new() { WindowsStepKind.InvokeElement, WindowsStepKind.Expand },
            };
            WindowsContinuityVerification.RecordFixture(unknown, target, uncertain);
            Check(unknown.Selected!.Kind == WindowsStepKind.InvokeElement && unknown.Selected.Method == WindowsActionMethod.Auto, "unknown methods treated as absent Invoke");
            Check(Draft("Edit", WindowsStepKind.FocusElement, WindowsStepKind.SetText).Selected!.Kind == WindowsStepKind.FocusElement, "edit focus not prominent");
            // A focusable push button must still default to a click, not to Focus (live Edge report, 30 Oct).
            Check(Draft("Button", WindowsStepKind.FocusElement, WindowsStepKind.InvokeElement).Selected!.Kind == WindowsStepKind.InvokeElement, "focusable button defaulted to Focus");
            Check(Draft("ListItem", WindowsStepKind.FocusElement, WindowsStepKind.InvokeElement).Selected!.Kind == WindowsStepKind.InvokeElement, "focusable bookmark defaulted to Focus");
            var empty = Draft("Text", WindowsStepKind.WaitForElement, WindowsStepKind.WaitForElementGone);
            Check(empty.Selected!.Kind == WindowsStepKind.Unsupported && !empty.Ready, "silent wait default"); empty.SetKind(WindowsStepKind.WaitForElement); Check(empty.Ready, "explicit wait unavailable");
        });
        test("dene_single_section_validation_no_preceding_mutation", () => {
            var definition = WindowsVerification.Plan(WindowsStepKind.InvokeElement, WindowsStepKind.InvokeElement);
            var single = WindowsCalibration.Single(definition, 1, definition.Steps[1]); Check(single.Steps.Count == 1 && single.Target == definition.Target, "preceding action included");
            var marker = new WindowsMacroStep(WindowsStepKind.WaitForNewWindow, Step().Element, "New") { NewWindow = target, WindowBinding = "next" };
            definition.Steps = new() { Step(), marker, Step() with { WindowBinding = "next" } };
            Check(Rejected(() => WindowsCalibration.Single(definition, 2, definition.Steps[2])), "unverified new window bypassed");
            definition.Steps[1] = marker with { WindowSection = true };
            var section = WindowsCalibration.Single(definition, 2, definition.Steps[2]);
            Check(section.Steps.Count == 2 && section.Steps[0].WindowSection && section.Steps[1] == definition.Steps[2], "section verification missing");
        });
        test("dene_legacy_choice_shows_real_hint", () => {
            var draft = new WindowsDraft(); var selector = Step().Element;
            var info = new WindowsElementInfo("legacy", null, 0, "Legacy", "CheckBox", selector, new Rectangle(0, 0, 30, 20), false, false, "legacy") {
                Actions = new() { WindowsStepKind.ToggleOn, WindowsStepKind.InvokeElement }, PreferredInvokeMethod = WindowsActionMethod.LegacyDefault,
            };
            WindowsContinuityVerification.RecordFixture(draft, target, info); draft.SetKind(WindowsStepKind.InvokeElement);
            Check(draft.Selected!.Method == WindowsActionMethod.LegacyDefault && WindowsDraft.Label(draft.Selected, 0).Contains("Legacy default"), "legacy hint lost on choice");
            var copy = new WindowsDraft(); copy.Load(draft.Definition()); copy.SetKind(WindowsStepKind.ToggleOn); copy.SetKind(WindowsStepKind.InvokeElement);
            Check(copy.Selected!.Method == WindowsActionMethod.LegacyDefault, "legacy hint lost in snapshot");
        });
        test("dene_focus_forbidden_service_zero_driver_creation", () => {
            int created = 0; using var service = new WindowsMacroService(PathFor(), () => { created++; return new ProviderDriver(); }, () => true);
            var definition = WindowsVerification.Plan(); definition.Steps = new() { Step(WindowsStepKind.FocusElement) };
            var result = service.RunAsync(definition).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(result.Status == WindowsRunStatus.Failed && created == 0, "focus permission bypassed before driver");
        });
        test("dene_reset_required_and_vanished_capability_no_dispatch", () => {
            WindowsCalibration Model() {
                var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
                model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Invoke }); model.Answer(WindowsTrialAnswer.Failed);
                model.Choose(WindowsExpectedEffect.Menu, new[] { WindowsActionMethod.Expand }); return model;
            }
            var vanished = Model(); Check(Rejected(() => vanished.BeginAttempt(true, Array.Empty<WindowsActionMethod>())), "vanished method sent");
            var cancelled = Model(); bool stopped = false;
            try { cancelled.BeginAttempt(false, new[] { WindowsActionMethod.Expand }); } catch (OperationCanceledException) { stopped = true; }
            Check(stopped && cancelled.Phase == WindowsTrialPhase.Done && cancelled.Step.Calibration == WindowsCalibrationState.Unconfirmed, "reset was optional");
        });
        test("dene_tried_method_skipped_then_exhaustion", () => {
            var model = new WindowsCalibration(Step()); model.Repeatability(WindowsRepeatable.Yes); model.BeginAttempt(false, Array.Empty<WindowsActionMethod>());
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Invoke }); model.Answer(WindowsTrialAnswer.Failed);
            var methods = new[] { WindowsActionMethod.Expand, WindowsActionMethod.Invoke };
            model.Choose(WindowsExpectedEffect.Menu, methods); model.BeginAttempt(true, methods);
            model.Observe(new(1, WindowsRunStatus.Dispatched, "sent") { Sent = true, Method = WindowsActionMethod.Expand }); model.Answer(WindowsTrialAnswer.Failed); model.Next(methods);
            Check(model.Phase == WindowsTrialPhase.Done && model.Step.Calibration == WindowsCalibrationState.Failed, "tried method repeated");
        });
        test("dene_cancel_before_provider_send_zero_actions", () => {
            int calls = 0; var provider = new WindowsActionProvider(); provider.Send[WindowsActionMethod.Invoke] = () => calls++;
            using var token = new CancellationTokenSource(); token.Cancel(); bool stopped = false;
            try { provider.Execute(Step(), token.Token); } catch (OperationCanceledException) { stopped = true; }
            Check(stopped && calls == 0, "cancelled provider dispatched");
        });
        test("dene_step_end_trace_actual_method", () => {
            string log = Path.Combine(root, "trace"); MacroTrace.Configure(log);
            try {
                var provider = new WindowsActionProvider(); provider.Send[WindowsActionMethod.Invoke] = () => { };
                var result = Run(new ProviderDriver { Provider = provider }, Step()); MacroTrace.Flush();
                var records = Directory.GetFiles(log, "*.jsonl").SelectMany(File.ReadLines).Select(line => JsonDocument.Parse(line)).ToArray();
                try { Check(records.Any(d => d.RootElement.ToString().Contains("step.end") && d.RootElement.ToString().Contains("\"method\":\"Invoke\"")), "trace method absent"); }
                finally { foreach (var d in records) d.Dispose(); }
            }
            finally { MacroTrace.Shutdown(); }
        });
    }
}
