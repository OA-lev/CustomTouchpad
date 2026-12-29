namespace CustomTouchpad.Electron;

public enum StepKind
{
    InvokeElement, SetText, AppendText, ClearText, WaitForText, WaitForElement,
    WaitForElementGone, SelectItem, ToggleOn, ToggleOff, ScrollIntoView, Delay, Unsupported,
    // Append only: earlier persisted enum values stay unchanged. Text = expected dialog message fragment.
    AcceptDialog, DismissDialog
}
public enum RunStatus { Verified, Dispatched, Uncertain, Failed, Cancelled, Busy, Unsupported }
public sealed record ProcessIdentity(int ProcessId, long StartTimeUtcTicks, string ExecutablePath);
public sealed record BrowserIdentity(ProcessIdentity Process, string Product, string ProtocolVersion);
public sealed record PageIdentity(string TargetId, string Origin, string FrameId, string LoaderId, string Url);
public sealed record FrameSelector(string Css, string Origin);
public sealed record ElementSelector(string Css, string Role, string Name, string Origin)
{
    public IReadOnlyList<FrameSelector> Frames { get; init; } = Array.Empty<FrameSelector>();
}
public sealed record Postcondition(ElementSelector Element, string Text);
public sealed record MacroStep(StepKind Kind, ElementSelector? Element = null, string Text = "", int TimeoutMs = 3000)
{
    public Postcondition? After { get; init; }
}
public sealed record StepResult(int Number, RunStatus Status, string Message, bool Sent = false);
public sealed record RunResult(RunStatus Status, string Message, IReadOnlyList<StepResult> Steps);
public sealed record ElementInfo(ElementSelector Selector, bool Ambiguous, bool Enabled, bool Visible,
    double X, double Y, double Width, double Height)
{
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
}
public sealed record Inspection(IReadOnlyList<ElementInfo> Elements, string Notice);
public class MotorException(string message, bool unsupported = false) : Exception(message)
{
    public bool Unsupported { get; } = unsupported;
}
