#nullable enable
namespace CustomTouchpad;

internal static class StatusFormatter
{
    public static string FormatResolution(BindingResolution resolution) => resolution.Kind switch
    {
        BindingResolutionKind.Selected => !string.IsNullOrWhiteSpace(resolution.Macro?.Name)
            ? resolution.Macro.Name + " running..."
            : "Running macro...",
        BindingResolutionKind.NoMatch => "No active macro for this trigger.",
        BindingResolutionKind.Ambiguous => "Conflicting macros match this trigger; not run.",
        BindingResolutionKind.ContextUnknown => "Active window could not be read; macro skipped.",
        _ => "Profile error: " + resolution.Message
    };

    public static string FormatRunResult(BindingResolution resolution, AutomationRunResult? run)
    {
        if (run == null) return FormatResolution(resolution);
        string name = !string.IsNullOrWhiteSpace(resolution.Macro?.Name) ? resolution.Macro.Name : "Macro";
        return run.Status switch
        {
            AutomationStatus.Verified or AutomationStatus.Dispatched => name + ": done.",
            AutomationStatus.Cancelled => name + ": cancelled.",
            AutomationStatus.Busy => name + ": another macro is already running.",
            AutomationStatus.Uncertain => name + ": sent (unverified).",
            _ => name + ": " + run.Message
        };
    }

    public static string FormatFriendlyError(string? macroName, AutomationRunResult run)
    {
        string name = !string.IsNullOrWhiteSpace(macroName) ? macroName : "Macro";
        string msg = run.Message ?? "";
        bool Has(string needle) => msg.Contains(needle, StringComparison.OrdinalIgnoreCase);

        if (run.Status == AutomationStatus.Busy)
            return $"{name}: Another macro is currently running.";
        if (run.IdentityMismatch != IdentityMismatch.None
            || Has("window not found") || Has("app not found") || Has("not open")
            || Has("pencere bulunamadı") || Has("uygulama bulunamadı") || Has("açık değil"))
            return $"{name}: Target app or window is not open.";
        if (Has("multiple elements") || Has("ambiguous") || Has("birden fazla öğeyle") || Has("çakışan"))
            return $"{name}: Multiple similar elements matched; stopped to avoid clicking the wrong one.";
        if (Has("not found") || Has("timed out") || Has("bulunamadı") || Has("zaman aşımına") || Has("görünmedi") || Has("ekranda bulunamadı"))
            return $"{name}: Target element was not found on screen (the page may have changed).";
        if (Has("covered") || Has("hidden") || Has("virtual desktop") || Has("örtülü") || Has("gizli") || Has("sanal masaüstünde"))
            return $"{name}: Target element is covered by another window or hidden.";
        if (Has("could not bring") || Has("öne getirilemedi"))
            return $"{name}: Could not bring target window to the front.";

        string shortMsg = msg.Length > 140 ? msg[..137].TrimEnd() + "..." : msg;
        return string.IsNullOrWhiteSpace(shortMsg) ? $"{name}: Failed to run." : $"{name}: {shortMsg}";
    }
}
