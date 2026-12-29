namespace CustomTouchpad;

internal static class WindowsRescueVerification
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        var good = new WindowsRescueConditions(true, true, false, false, false, false, false);
        AutomationMacroDefinition Plan() => AutomationMapping.FromWindows(WindowsVerification.Plan());
        var failure = new AutomationRunResult(AutomationStatus.Failed, "fixture", Array.Empty<AutomationStepResult>()) { IdentityMismatch = IdentityMismatch.Tab };
        foreach (var bad in new[] { good with { Triggered = false }, good with { CommandMode = false }, good with { Exiting = true },
            good with { Training = true }, good with { Selecting = true }, good with { Trial = true }, good with { Busy = true } }) {
            var c = bad;
            test("rescue_gate_" + c, () => Check(!WindowsRescuePolicy.Eligible(Plan(), failure, c), "Gate bypassed."));
        }
        test("rescue_reason_enum_and_text", () => {
            foreach (var r in new[] { IdentityMismatch.Tab, IdentityMismatch.WindowMissing, IdentityMismatch.Ambiguous }) {
                Check(WindowsRescuePolicy.Eligible(Plan(), failure with { IdentityMismatch = r }, good), "Reason rejected.");
                Check(WindowsRescuePolicy.Question(r, "fixture").Contains("fixture"), "Missing macro name.");
            }
            Check(!WindowsRescuePolicy.Eligible(Plan(), failure with { IdentityMismatch = IdentityMismatch.None }, good), "Unknown accepted.");
        });
        test("rescue_scope_flag_status_and_prior_send", () => {
            var p = Plan(); p.WindowScope = WindowsWindowScope.CurrentDocument;
            Check(!WindowsRescuePolicy.Eligible(p, failure, good), "CurrentDocument asked.");
            p.WindowScope = WindowsWindowScope.OnlyListed; p.SuppressWindowRescue = true;
            Check(!WindowsRescuePolicy.Eligible(p, failure, good), "Suppression ignored.");
            foreach (var status in Enum.GetValues<AutomationStatus>().Where(s => s != AutomationStatus.Failed))
                Check(!WindowsRescuePolicy.Eligible(Plan(), failure with { Status = status }, good), "Status accepted.");
            var sent = failure with { Steps = new[] { new AutomationStepResult(1, AutomationStatus.Failed, "sent", true) } };
            Check(!WindowsRescuePolicy.Eligible(Plan(), sent, good), "Sent action replayable.");
        });
        test("rescue_active_and_30_second_boundary", () => {
            var p = Plan(); var policy = new WindowsRescuePolicy();
            Check(policy.TryBegin(p, failure, good, 100), "Initial refused.");
            Check(!policy.TryBegin(p, failure, good, 50000), "Active duplicated."); policy.End(p.Id);
            Check(!policy.TryBegin(p, failure, good, 30099), "Throttle ignored.");
            Check(policy.TryBegin(p, failure, good, 30100), "Boundary refused.");
            var other = Plan(); Check(policy.TryBegin(other, failure, good, 100), "Other macro throttled.");
        });
        test("rescue_flag_default_json_and_mapping", () => {
            var p = WindowsVerification.Plan();
            Check(!System.Text.Json.JsonSerializer.Serialize(p).Contains("SuppressWindowRescue"), "Default serialized.");
            p.SuppressWindowRescue = true;
            Check(AutomationMapping.ToWindows(AutomationMapping.Copy(AutomationMapping.FromWindows(p))).SuppressWindowRescue, "Flag lost.");
            string path = Path.Combine(folder, "rescue-flag", "windows.json"); var store = new WindowsMacroStore(path); store.Save(p);
            Check(new WindowsMacroStore(path).Definitions.Single().SuppressWindowRescue, "Flag not persistent.");
        });
    }
}
