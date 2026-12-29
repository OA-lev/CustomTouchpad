using System.Drawing;
using System.Text.Json;

namespace CustomTouchpad;

internal static class BlockMotorVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private sealed class Driver : IWindowsDriver
    {
        internal int Calls, FailAt;
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls++;
            if (Calls == FailAt) throw new WindowsOperationException("ikinci tekrar reddedildi");
            return new(true, "gönderildi", true);
        }
        public void Dispose() { }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        int sequence = 0;
        string Profile() => Path.Combine(folder, "blok-motor", (++sequence) + ".json");
        WindowsMacroDefinition Plan(WindowsMacroStep step) {
            var plan = WindowsVerification.Plan(step.Kind); plan.Steps = new() { step }; return plan;
        }
        WindowsRunResult Run(Driver driver, WindowsMacroStep step) {
            using var service = new WindowsMacroService(Profile(), () => driver, () => true);
            return service.RunAsync(Plan(step)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        var basic = WindowsVerification.Plan(WindowsStepKind.InvokeElement).Steps[0] with { Repeatable = WindowsRepeatable.Yes };
        test("block_motor_old_windows_json_byte_roundtrip", () => {
            string path = Profile(); var store = new WindowsMacroStore(path); store.Save(Plan(basic with { Repeat = 1 }));
            byte[] before = File.ReadAllBytes(path);
            Check(!System.Text.Encoding.UTF8.GetString(before).Contains("\"Repeat\"") && !System.Text.Encoding.UTF8.GetString(before).Contains("\"Skip\""), "new defaults serialized");
            var read = new WindowsMacroStore(path); read.Save(read.Definitions.Single());
            Check(before.SequenceEqual(File.ReadAllBytes(path)), "old bytes changed");
        });
        test("block_motor_old_automation_json_byte_roundtrip", () => {
            string path = Profile(); var store = new AutomationMacroStore(path, AutomationTechnology.System);
            store.Save(new() { Name = "bekle", Target = new(AutomationTechnology.System), Steps = new() { new(WindowsStepKind.Delay, null, "0") } });
            byte[] before = File.ReadAllBytes(path);
            var read = new AutomationMacroStore(path, AutomationTechnology.System); read.Save(read.Definitions.Single());
            Check(before.SequenceEqual(File.ReadAllBytes(path)) && !System.Text.Encoding.UTF8.GetString(before).Contains("\"Repeat\""), "automation old bytes changed");
        });
        test("block_motor_mapping_and_serialization_both_ways", () => {
            var plan = Plan(basic with { Repeat = 4, Skip = true });
            var automation = AutomationMapping.FromWindows(plan);
            var restored = AutomationMapping.ToWindows(AutomationMapping.Copy(automation));
            Check(restored.Steps[0].Repeat == 4 && restored.Steps[0].Skip && automation.Steps[0].Repeat == 4, "mapping lost");
            string json = JsonSerializer.Serialize(restored);
            Check(json.Contains("\"Repeat\":4") && json.Contains("\"Skip\":true"), "nondefaults omitted");
        });
        test("block_motor_skip_zero_calls_success", () => {
            var driver = new Driver(); var result = Run(driver, basic with { Repeat = 3, Skip = true });
            Check(driver.Calls == 0 && result.Status == WindowsRunStatus.Verified && !result.Steps.Single().Sent
                && result.Steps.Single().Message == "skipped", "skip sent or failed");
        });
        test("block_motor_repeat_three_distinct_results", () => {
            var driver = new Driver(); var result = Run(driver, basic with { Repeat = 3 });
            Check(driver.Calls == 3 && result.Steps.Count == 3 && result.Steps.All(s => s.Sent)
                && result.Steps[1].Message.Contains("2/3"), "repeat count/log lost");
        });
        test("block_motor_repeat_failure_stops_remaining_and_next_step", () => {
            var driver = new Driver { FailAt = 2 }; var result = Run(driver, basic with { Repeat = 3 });
            Check(driver.Calls == 2 && result.Steps.Count == 2 && result.Status == WindowsRunStatus.Failed
                && result.Steps[1].Message.Contains("2/3"), "failed repetition continued");
        });
        foreach (var kind in Enum.GetValues<WindowsStepKind>()) {
            test("block_motor_repeat_permission_" + kind, () => {
                bool allowed = kind is WindowsStepKind.Delay or WindowsStepKind.InvokeElement or WindowsStepKind.AppendText;
                Check((StepRepetition.Error(kind, WindowsRepeatable.Yes, 3) == null) == allowed, "permission mismatch");
                var draft = new WindowsDraft(); draft.Load(Plan(basic with { Kind = kind })); draft.Select(0);
                bool rejected = false; try { draft.SetRepeat(3); } catch (InvalidDataException ex) { rejected = ex.Message == StepRepetition.Refused || ex.Message == StepRepetition.Once; }
                Check(rejected == !allowed, "draft accepted forbidden repeat");
                if (!allowed) Check(!WindowsDraft.StepReady(basic with { Kind = kind, Repeat = 3 }), "ready accepted forbidden repeat");
            });
        }
        test("block_motor_unknown_repeatability_rejected_in_both_drafts_and_store", () => {
            foreach (var repeatable in new[] { WindowsRepeatable.Unknown, WindowsRepeatable.No }) {
                var step = basic with { Repeatable = repeatable, Repeat = 3 };
                Check(!WindowsDraft.StepReady(step) && !AutomationDraft.StepReady(AutomationMapping.FromWindows(Plan(step)).Steps[0]), "unconfirmed repeat accepted");
                bool rejected = false; try { WindowsMacroStore.Validate(Plan(step)); } catch (InvalidDataException ex) { rejected = ex.Message == StepRepetition.Refused || ex.Message == StepRepetition.Once; }
                Check(rejected, "store accepted forbidden repeat");
            }
        });
    }
}
