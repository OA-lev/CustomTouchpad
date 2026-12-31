using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;
using E = CustomTouchpad.Electron;

namespace CustomTouchpad;

public enum AutomationTechnology { Windows, Electron, System }
public enum AutomationStatus { Verified, Dispatched, Uncertain, Failed, Cancelled, Busy, Unsupported, Stopped }

// BindingId is a live-session capability, never permission to reconnect from a saved profile.
public sealed record ElectronTarget(E.ProcessIdentity Process, Uri Endpoint, E.PageIdentity Page, string BindingId);
public sealed record AutomationTarget(AutomationTechnology Technology, WindowsWindowTarget? Windows = null, ElectronTarget? Electron = null);
public sealed record AutomationSelector(AutomationTechnology Technology, WindowsElementSelector? Windows = null, E.ElementSelector? Electron = null);
public sealed record AutomationPostcondition(AutomationSelector Element, string Text);
public sealed record AutomationStep(WindowsStepKind Kind, AutomationSelector? Element, string Text = "", int TimeoutMs = 3000)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WindowsVisual? Visual { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int Repeat { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Output { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("Output")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SerializedOutput { get => string.IsNullOrEmpty(Output) ? null : Output; init => Output = value; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Palette { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("Repeat")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int SerializedRepeat { get => Repeat > 1 ? Repeat : 0; init => Repeat = value; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Skip { get; init; }
    [JsonIgnore] public WindowsTabGuardOptions? TabGuard { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public WindowsWindowTarget? NewWindow { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WindowBinding { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool WindowSection { get; init; }
    public WindowsActionMethod Method { get; init; }
    public WindowsActionMethod InvokeMethodHint { get; init; }
    public WindowsRepeatable Repeatable { get; init; }
    public bool RepeatabilityAsked { get; init; }
    public WindowsCalibrationState Calibration { get; init; }
    public AutomationPostcondition? After { get; init; }
    public IReadOnlyList<WindowsStepKind> AvailableActions { get; init; } = Array.Empty<WindowsStepKind>();
    public string SupportReason { get; init; } = "";
}

internal interface IAutomationWindowTransitions
{
    Task<IReadOnlySet<long>> CaptureWindowsAsync(CancellationToken token);
    Task<AutomationTarget> WaitForNewWindowAsync(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token);
}
internal interface IAutomationWindowDiscovery
{
    Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, CancellationToken token);
    Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, WindowsLaunchSession launch, CancellationToken token)
        => ResolveWindowAsync(recorded, token);
    Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, WindowsWindowSelection selection, WindowsLaunchSession? launch, CancellationToken token)
        => launch == null ? ResolveWindowAsync(recorded, token) : ResolveWindowAsync(recorded, launch, token);
}

public sealed class AutomationMacroDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public ExecutionPolicy ExecutionPolicy { get; set; } = ExecutionPolicy.ForegroundForbidden;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BringToFrontBeforeRun { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsWindowScope WindowScope { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public List<WindowsExtraWindow> ExtraWindows { get; set; } = new();
    [System.Text.Json.Serialization.JsonPropertyName("ExtraWindows")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<WindowsExtraWindow>? SerializedExtraWindows { get => ExtraWindows is { Count: > 0 } ? ExtraWindows : null; set => ExtraWindows = value!; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SuppressWindowRescue { get; set; }
    public bool LaunchIfNotRunning { get; set; }
    public string LaunchArguments { get; set; } = "";
    public int LaunchTimeoutMs { get; set; } = 15000;
    public AutomationTarget Target { get; set; } = null!;
    public List<AutomationStep> Steps { get; set; } = new();
    [JsonIgnore] internal HashSet<string>? InheritedVariables { get; set; }
    [JsonIgnore] public bool IsReady => Steps.Count > 0 && Steps.All(AutomationDraft.StepReady) && MacroFlow.Error(Steps, InheritedVariables) == null;
    public override string ToString() => Name + (IsReady ? " • hazır" : " • taslak");
}
public enum MacroStopReason { None, DeliberateStop, TimeLimitExpired }
public sealed record AutomationActionResult(AutomationStatus Status, string Message, bool Sent = false)
{ [JsonIgnore] public string? Value { get; init; } public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; } public WindowsActionMethod Method { get; init; } public bool AlreadySatisfied { get; init; } public MacroStopReason StopReason { get; init; } }
public sealed record AutomationStepResult(int Number, AutomationStatus Status, string Message, bool Sent = false)
{ [JsonIgnore] public string? Value { get; init; } public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; } public WindowsActionMethod Method { get; init; } public bool AlreadySatisfied { get; init; } }
public sealed record AutomationRunResult(AutomationStatus Status, string Message, IReadOnlyList<AutomationStepResult> Steps) { public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; } public MacroStopReason StopReason { get; init; } }
public sealed record AutomationElementInfo(AutomationSelector Selector, string Name, IReadOnlyList<WindowsStepKind> Actions,
    bool Ambiguous, bool Enabled, bool Visible, double X, double Y, double Width, double Height);
public sealed record AutomationInspection(AutomationTarget Target, IReadOnlyList<AutomationElementInfo> Elements, string Notice)
{
    public AutomationElementInfo? PointElement { get; init; }
}

// InspectPoint: desktop pixels for Windows; viewport CSS pixels for Electron. No focus or input synthesis.
public interface IAutomationDriver
{
    AutomationTechnology Technology { get; }
    IReadOnlyList<WindowsStepKind> Capabilities { get; }
    Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default);
    Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default);
    Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default);
    Task<AutomationActionResult> BringToFrontAsync(AutomationTarget target, CancellationToken token = default)
        => Task.FromResult(new AutomationActionResult(AutomationStatus.Unsupported, "Bu motor pencereyi öne getirmeyi desteklemiyor."));
}

internal interface IAutomationPageReadiness
{
    bool SupportsAdaptiveWait(AutomationTarget target);
    Task<bool> WaitForPageReadyAsync(AutomationTarget target, CancellationToken token);
}

internal static class AutomationMapping
{
    internal static AutomationStep Step(WindowsMacroStep s) => new(s.Kind, Selector(s.Element), s.Text, s.TimeoutMs) { Visual = s.Visual, Output = s.Output, Skip = s.Skip };
    internal static bool IsPageStep(WindowsStepKind kind) => kind is WindowsStepKind.Delay or WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog or WindowsStepKind.SystemCommand || MacroFlow.Marker(kind);
    internal static string ActionLabel(WindowsStepKind kind) => kind switch {
        WindowsStepKind.AcceptDialog => "Diyaloğu onayla",
        WindowsStepKind.DismissDialog => "Diyaloğu iptal et",
        _ => WindowsDraft.ActionLabel(kind)
    };
    internal static AutomationTarget Target(WindowsWindowTarget target) => new(AutomationTechnology.Windows, Windows: target);
    internal static AutomationSelector Selector(WindowsElementSelector selector) => new(AutomationTechnology.Windows, Windows: selector);
    internal static AutomationMacroDefinition FromWindows(WindowsMacroDefinition source) => new() {
        Id = source.Id, Name = source.Name, ExecutionPolicy = source.ExecutionPolicy, BringToFrontBeforeRun = source.BringToFrontBeforeRun, WindowScope = source.WindowScope, ExtraWindows = Copy(source.ExtraWindows), SuppressWindowRescue = source.SuppressWindowRescue, LaunchIfNotRunning = source.LaunchIfNotRunning, LaunchArguments = source.LaunchArguments, LaunchTimeoutMs = source.LaunchTimeoutMs, Target = Target(source.Target),
        Steps = source.Steps.Select(s => new AutomationStep(s.Kind, Selector(s.Element), s.Text, s.TimeoutMs) {
            Visual = s.Visual, Output = s.Output, Palette = s.Palette, Repeat = s.Repeat, Skip = s.Skip, Method = s.Method, InvokeMethodHint = s.InvokeMethodHint, Repeatable = s.Repeatable, RepeatabilityAsked = s.RepeatabilityAsked, Calibration = s.Calibration, AvailableActions = s.AvailableActions.ToArray(), SupportReason = s.SupportReason, NewWindow = s.NewWindow, WindowBinding = s.WindowBinding, WindowSection = s.WindowSection }).ToList()
    };
    internal static WindowsMacroDefinition ToWindows(AutomationMacroDefinition source)
    {
        if (source.Target.Technology != AutomationTechnology.Windows || source.Target.Windows == null || source.Target.Electron != null)
            throw new InvalidDataException("Windows hedef gövdesi geçersiz.");
        return new() { Id = source.Id, Name = source.Name, ExecutionPolicy = source.ExecutionPolicy, BringToFrontBeforeRun = source.BringToFrontBeforeRun, WindowScope = source.WindowScope, ExtraWindows = Copy(source.ExtraWindows), SuppressWindowRescue = source.SuppressWindowRescue, LaunchIfNotRunning = source.LaunchIfNotRunning, LaunchArguments = source.LaunchArguments, LaunchTimeoutMs = source.LaunchTimeoutMs, Target = source.Target.Windows,
            Steps = source.Steps.Select(s => new WindowsMacroStep(s.Kind,
                s.Element is { Technology: AutomationTechnology.Windows, Windows: not null, Electron: null } ? s.Element.Windows : throw new InvalidDataException("Windows seçicisi geçersiz."), s.Text) {
                    TimeoutMs = s.TimeoutMs, Visual = s.Visual, Output = s.Output, Palette = s.Palette, Repeat = s.Repeat, Skip = s.Skip, Method = s.Method, InvokeMethodHint = s.InvokeMethodHint, Repeatable = s.Repeatable, RepeatabilityAsked = s.RepeatabilityAsked, Calibration = s.Calibration, AvailableActions = s.AvailableActions.ToList(), SupportReason = s.SupportReason, NewWindow = s.NewWindow, WindowBinding = s.WindowBinding, WindowSection = s.WindowSection }).ToList() };
    }
    internal static AutomationStatus Status(E.RunStatus status) => status switch {
        E.RunStatus.Verified => AutomationStatus.Verified, E.RunStatus.Dispatched => AutomationStatus.Dispatched,
        E.RunStatus.Uncertain => AutomationStatus.Uncertain, E.RunStatus.Failed => AutomationStatus.Failed,
        E.RunStatus.Cancelled => AutomationStatus.Cancelled, E.RunStatus.Busy => AutomationStatus.Busy,
        E.RunStatus.Unsupported => AutomationStatus.Unsupported, _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
}
