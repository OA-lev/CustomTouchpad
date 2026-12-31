namespace CustomTouchpad;

internal sealed class DiagnosticModeNotice
{
    internal const string Message = "Diagnostic mode: no commands sent. Switch to Command mode to run macros.";
    private long? _last;
    internal bool ShouldShow(bool diagnosticMode, bool settingsHidden, long now)
    {
        lock (this) {
            if (!diagnosticMode || !settingsHidden || _last is { } last && now - last < 30000) return false;
            _last = now; return true;
        }
    }
}
