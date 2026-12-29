using System.Drawing;
using System.Text.Json;

namespace CustomTouchpad;

// Isolated model/service tests: no UIA, physical input, or native hook installation.
internal static class WindowsFix10Verification
{
    private static void Check(bool ok, string message) => WindowsFixesVerification.Check(ok, message);
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        test("fix10_continuous_two_picks_and_rejection_keep_armed", () => {
            var gate = new AltGrSelectionGate(); gate.Arm();
            for (int i = 0; i < 2; i++) {
                Check(gate.LeftDown(true, true) == 2, "Pick rejected");
                gate.Complete(true);
                Check(gate.Armed && gate.LeftUp(), "Selection ended or release leaked");
            }
            Check(gate.LeftDown(true, false) == 1 && gate.Armed && gate.LeftUp(), "Rejected pick ended session");
        });
        test("fix10_idle_deadline_activity_and_one_shot", () => {
            var gate = new AltGrSelectionGate(); gate.Arm(); gate.Touch(1000);
            Check(!gate.Expired(120999) && gate.Expired(121000), "Idle boundary wrong");
            gate.Touch(120000); Check(!gate.Expired(121000), "Activity did not extend deadline");
            gate.Complete(false); Check(!gate.Armed && !gate.Expired(999999), "One-shot selection stayed armed");
        });
        var target = WindowsFixesVerification.Target;
        var button = new WindowsElementInfo("button", null, 1, "go", "Button", new("runtime", "go", "Button", "BUTTON", "go"),
            Rectangle.Empty, false, false, "fixture") { Actions = new() { WindowsStepKind.InvokeElement } };
        test("fix10_existing_window_records_normal_step", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, target, button);
            Check(!draft.RecordNewWindow(target, WindowsContinuityVerification.VerifiedFixture(target, button)), "Existing window treated as new");
            Check(draft.Steps.Count == 2 && draft.Steps.All(s => s.Kind != WindowsStepKind.WaitForNewWindow), "Unexpected transition");
        });
        test("fix10_genuinely_new_window_keeps_transition", () => {
            var draft = new WindowsDraft(); WindowsContinuityVerification.RecordFixture(draft, target, button);
            var next = target with { Handle = 991, Title = "second" };
            Check(draft.RecordNewWindow(next, WindowsContinuityVerification.VerifiedFixture(next, button)), "New window lost transition");
            Check(draft.Steps.Count == 3 && draft.Steps[1].Kind == WindowsStepKind.WaitForNewWindow, "Transition missing");
            Check(!draft.RecordNewWindow(next, WindowsContinuityVerification.VerifiedFixture(next, button)) && draft.Steps.Count == 4, "Repeated second window rejected");
        });
        foreach (var reason in new[] { (Missing: true, Picking: false), (Missing: false, Picking: false), (Missing: false, Picking: true) }) {
            var state = reason;
            test("fix10_admission_and_trial_" + state.Missing + "_" + state.Picking, () => {
                int factories = 0;
                using var service = new WindowsMacroService(Path.Combine(folder, Guid.NewGuid() + ".windows.json"),
                    () => { factories++; throw new InvalidOperationException("Admission must not create driver"); }, () => false);
                string expected = WindowsMacroService.AdmissionMessage(state.Missing, state.Picking);
                service.AdmissionDeniedReason = () => expected;
                var result = service.RunAsync(WindowsVerification.Plan(WindowsStepKind.InvokeElement)).GetAwaiter().GetResult();
                Check(result.Status == WindowsRunStatus.Cancelled && result.Message == expected && result.Steps.Count == 0 && factories == 0, "Wrong admission reason or dispatch");
                using var page = new WindowsMacroPage(service, () => Array.Empty<string>());
                page.DraftModel.Load(WindowsVerification.Plan(WindowsStepKind.InvokeElement)); page.DraftModel.Select(0);
                var before = JsonSerializer.Serialize(page.DraftModel.Definition());
                page.TrySelectedAsync().GetAwaiter().GetResult();
                Check(before == JsonSerializer.Serialize(page.DraftModel.Definition()) && factories == 0, "Denied trial changed draft or touched driver");
            });
        }
        test("fix10_three_distinct_admission_messages", () => {
            Check(WindowsMacroService.AdmissionMessage(true, false) == "Touchpad not detected yet; touch the touchpad once.", "Missing-device message");
            Check(new[] { WindowsMacroService.AdmissionMessage(true, false), WindowsMacroService.AdmissionMessage(false, true), WindowsMacroService.AdmissionMessage(false, false) }.Distinct().Count() == 3, "Reasons merged");
        });
        var first = new WindowsElementSelector("a", "", "Edit", "Edit", "") { NativeControlId = 10, SiblingOrdinal = 1 };
        var second = first with { RuntimeId = "b", NativeControlId = 20, SiblingOrdinal = 2 };
        test("fix10_unnamed_control_id_precedes_ordinal", () => {
            var rule = WindowsSelectorMatching.Disambiguate(second, new[] { first, second });
            Check(rule.NativeControlId == 20 && rule.SiblingOrdinal == null && WindowsRecording.Match(target, rule, new[] { first, second }, true).Unique, "Control id did not disambiguate");
            Check(!WindowsSelectorMatching.Element(rule, second with { NativeControlId = 30 }), "Execution relaxed control id");
        });
        test("fix10_unnamed_ordinal_only_when_needed", () => {
            var a = first with { NativeControlId = 10 }; var b = second with { NativeControlId = 10 };
            var rule = WindowsSelectorMatching.Disambiguate(b, new[] { a, b });
            Check(rule.NativeControlId == null && rule.SiblingOrdinal == 2 && WindowsRecording.Match(target, rule, new[] { a, b }, true).Unique, "Ordinal failed");
            Check(!WindowsRecording.Match(target, rule, new[] { a with { SiblingOrdinal = 2 }, b }, true).Unique, "Ambiguous execution accepted");
        });
        test("fix10_unnamed_neighbor_fallback", () => {
            var a = first with { NativeControlId = null, SiblingOrdinal = 1, NextSiblingName = "/ 5" };
            var b = second with { NativeControlId = null, SiblingOrdinal = 1, NextSiblingName = "search" };
            var rule = WindowsSelectorMatching.Disambiguate(a, new[] { a, b });
            Check(rule.SiblingOrdinal == null && rule.NextSiblingName == "/ 5" && WindowsRecording.Match(target, rule, new[] { a, b }, true).Unique, "Neighbor failed");
        });
        test("fix10_unnamed_identical_or_incomplete_rejected", () => {
            var twin = first with { RuntimeId = "b" };
            var rule = WindowsSelectorMatching.Disambiguate(first, new[] { first, twin });
            Check(!WindowsRecording.Match(target, rule, new[] { first, twin }, true).Unique, "Identical candidates accepted");
            Check(!WindowsRecording.Match(target, first, new[] { first }, false).Unique, "Incomplete scan accepted");
        });
        test("fix10_unique_unnamed_does_not_store_ordinal", () => {
            var rule = WindowsSelectorMatching.Disambiguate(first, new[] { first });
            Check(!WindowsSelectorMatching.HasDiscriminator(rule), "Unneeded ordinal persisted");
        });
        test("fix10_discriminators_roundtrip_and_old_shape", () => {
            var rule = second with { PreviousSiblingName = "page", NextSiblingName = "/ 5" };
            var copy = JsonSerializer.Deserialize<WindowsElementSelector>(JsonSerializer.Serialize(rule))!;
            Check(copy.NativeControlId == rule.NativeControlId && copy.SiblingOrdinal == 2 && copy.NextSiblingName == "/ 5", "New fields lost");
            var basic = new WindowsElementSelector("a", "id", "Edit", "Edit", "");
            Check(!JsonSerializer.Serialize(basic).Contains("SiblingOrdinal") && !JsonSerializer.Serialize(basic).Contains("NativeControlId"), "Old JSON shape changed");
            var plan = WindowsVerification.Plan(WindowsStepKind.InvokeElement); plan.Steps[0] = plan.Steps[0] with { Element = rule };
            var cloned = WindowsMacroStore.Clone(plan).Steps[0].Element;
            Check(cloned.NativeControlId == 20 && cloned.SiblingOrdinal == 2 && cloned.PreviousSiblingName == "page", "Store clone lost evidence");
        });
    }
}
