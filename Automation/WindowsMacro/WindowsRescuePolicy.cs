namespace CustomTouchpad;

// Pure admission rules; monotonic time is supplied by the caller.
internal sealed record WindowsRescueConditions(bool Triggered, bool CommandMode, bool Exiting,
    bool Training, bool Selecting, bool Trial, bool Busy);
internal sealed class WindowsRescuePolicy
{
    internal const int TimeoutMs = 30000;
    private readonly Dictionary<string, long> _last = new();
    private readonly HashSet<string> _active = new();
    internal static bool Eligible(AutomationMacroDefinition macro, AutomationRunResult result, WindowsRescueConditions c)
        => c.Triggered && c.CommandMode && !c.Exiting && !c.Training && !c.Selecting && !c.Trial && !c.Busy
            && macro.Target.Technology == AutomationTechnology.Windows && macro.WindowScope == WindowsWindowScope.OnlyListed
            && !macro.SuppressWindowRescue && result.Status == AutomationStatus.Failed
            && result.IdentityMismatch is IdentityMismatch.Tab or IdentityMismatch.WindowMissing or IdentityMismatch.Ambiguous
            // A rescue starts from step one. A previously sent or completed action must never be replayed.
            && !result.Steps.Any(s => s.Sent || s.AlreadySatisfied || s.Status is AutomationStatus.Verified or AutomationStatus.Dispatched);
    internal bool TryBegin(AutomationMacroDefinition macro, AutomationRunResult result, WindowsRescueConditions c, long now)
    {
        if (!Eligible(macro, result, c) || _active.Contains(macro.Id)
            || _last.TryGetValue(macro.Id, out long last) && now - last < TimeoutMs) return false;
        _active.Add(macro.Id); _last[macro.Id] = now; return true;
    }
    internal void End(string id) => _active.Remove(id);
    internal static string Question(IdentityMismatch reason, string name) => reason switch {
        IdentityMismatch.Ambiguous => $"Multiple windows found for '{name}'; which one should it run on? Pick with AltGr.",
        IdentityMismatch.Tab => $"Saved document or selected tab did not match for '{name}'. Did the window title change?",
        IdentityMismatch.WindowMissing => $"Window not found for '{name}'. Did the window title change?",
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };
}
