using System;

namespace CustomTouchpad;

// Pure rules for turning a UIA scan into an observation. "Could not read" is never "absent" and never lets the
// remaining candidate look unique (audit/gozlem-dogrulugu; design reviewed with GPT-6 Astra, DEVIR-REHBERI §18).
internal static class WindowsObservation
{
    [ThreadStatic] private static Exception? _diagnosticError;
    [ThreadStatic] private static int _diagnosticCount;
    internal static Exception? DiagnosticError => _diagnosticError;
    internal static int DiagnosticCount => _diagnosticCount;
    internal static void BeginDiagnostic() { _diagnosticError = null; _diagnosticCount = 0; }
    private static void ObserveError(Exception error) { _diagnosticError ??= error; _diagnosticCount++; }
    public enum NodeVerdict { Excluded, Match, Possible }
    public enum SelectorState { Present, Absent, Ambiguous, Unknown }
    public enum Visibility { Visible, Hidden, Unknown }

    // A node is excluded only by information that was actually read and proves a mismatch.
    // Type mismatch excludes this node only; the walk still visits its children (no subtree pruning here).
    public static NodeVerdict Classify(Func<int> processId, int targetProcessId, Func<string> controlType, string expectedType,
        Func<string> automationId, string expectedAutomationId, Func<NodeVerdict> fullMatch, bool prefilterId = false)
    {
        bool processKnown = TryRead(processId, out int pid);
        if (processKnown && pid != targetProcessId) return NodeVerdict.Excluded;
        if (TryRead(controlType, out string? type))
        {
            if (expectedType.Length > 0 && !string.Equals(type, expectedType, StringComparison.Ordinal)) return NodeVerdict.Excluded;
        }
        else if (expectedType.Length > 0)
        {
            // Type unknown: only a readable, required AutomationId that differs can still rule the node out.
            if (expectedAutomationId.Length > 0 && TryRead(automationId, out string? id) && !string.Equals(id, expectedAutomationId, StringComparison.Ordinal))
                return NodeVerdict.Excluded;
            return NodeVerdict.Possible;
        }
        // Web selectors used to build every same-type candidate's complete ancestry before
        // rejecting a different HTML id. Keep the desktop read path unchanged.
        if (prefilterId && expectedAutomationId.Length > 0)
        {
            if (!TryRead(automationId, out string? id)) return NodeVerdict.Possible;
            if (!string.Equals(id, expectedAutomationId, StringComparison.Ordinal)) return NodeVerdict.Excluded;
        }
        NodeVerdict verdict;
        try { verdict = fullMatch(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { ObserveError(ex); return NodeVerdict.Possible; }
        // A full match whose process could not be read is not proven to belong to the target.
        return verdict == NodeVerdict.Match && !processKnown ? NodeVerdict.Possible : verdict;
    }

    public static SelectorState Summarize(int exact, int possible)
        => exact > 1 ? SelectorState.Ambiguous
         : exact == 1 && possible == 0 ? SelectorState.Present
         : exact == 0 && possible == 0 ? SelectorState.Absent
         : SelectorState.Unknown;

    private static bool TryRead<T>(Func<T> read, out T? value)
    {
        try { value = read(); return true; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { ObserveError(ex); value = default; return false; }
    }
}

// Before any dispatch: the target or its uniqueness could not be established from what was readable.
// The step keeps observing until its deadline; it is never treated as "absent" or "unique".
internal sealed class WindowsObservationUnknownException : Exception
{
    public WindowsObservationUnknownException(string message) : base(message) { }
}
