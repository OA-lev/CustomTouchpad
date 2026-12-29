using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

public sealed record WindowsWindowTarget(long Handle, int ProcessId, long ProcessStartTicks,
    string ExecutablePath, string ClassName, string Title)
{
    public WindowsWindowRecipe Rediscovery => WindowsWindowRecipe.From(this);
    public string FrameworkId { get; init; } = "";
    public string Technology { get; init; } = "Windows / UI Automation";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Aumid { get; init; }
    // At most one verified content root of ANOTHER process embedded in this window (UWP CoreWindow inside
    // ApplicationFrameHost). Null = the original single-process behaviour. DEVIR-REHBERI §18.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WindowsHostedContent? HostedContent { get; init; }
    public override string ToString() => Title + " • " + System.IO.Path.GetFileName(HostedContent?.ExecutablePath ?? ExecutablePath);
}

// Persistent part: ApplicationIdentity (package app user model id) + RootClassName. The rest is the live binding of
// the session it was captured in; on disk it is history only and is re-verified before every use.
public sealed record WindowsHostedContent(string ApplicationIdentity, string RootClassName, long Handle, int ProcessId,
    long ProcessStartTicks, string ExecutablePath);

public enum IdentityMismatch { None, Tab, WindowMissing, Ambiguous }
public sealed record WindowsIdentityObservation(string WindowTitle, IReadOnlyList<WindowsSelectorPart> SelectedTabs);
public sealed record WindowsTabGuardOptions(WindowsWindowScope Scope, IReadOnlyList<WindowsExtraWindow> ExtraWindows)
{
    internal bool RunFocusManaged { get; init; }
}

public enum WindowsNameMatch { Exact, Contains, StartsWith }

public enum WindowsContentScope { Host, HostedContent }

public sealed record WindowsSelectorPart(string AutomationId, string ControlType, string ClassName, string Name);

// Runtime identity accelerates the current session; semantic scope + ancestry remains available after explicit rebinding.
public sealed record WindowsElementSelector(string RuntimeId, string AutomationId, string ControlType, string ClassName, string Name)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsTabGuardOptions? TabGuard { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Web { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsNameMatch NameMatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? NamePattern { get; init; }
    // Null is the default so old desktop selectors keep their original JSON shape.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? WebHost { get; init; }
    // Truncated SHA-256 of normalized document identity; never a raw URL/path.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? WebDocument { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public IReadOnlyList<WindowsSelectorPart>? WebAnchors { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? NativeControlId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? SiblingOrdinal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? PreviousSiblingName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? NextSiblingName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? AriaRole { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? AriaProperties { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? HelpText { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? FullDescription { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? LandmarkType { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public UnifiedTargetPacket? UnifiedTarget { get; init; }
    public string FrameworkId { get; init; } = "";
    // Which root the selector resolves under; ancestry is relative to that root. ScopeIsMain keeps its own
    // meaning (main window vs owned popup) and is never reused for hosted content.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsContentScope ContentScope { get; init; } = WindowsContentScope.Host;
    public bool ScopeIsMain { get; init; } = true;
    public string ScopeClassName { get; init; } = "";
    public string ScopeName { get; init; } = "";
    public List<WindowsSelectorPart> Ancestors { get; init; } = new();
    public List<WindowsSelectorPart> SelectedTabs { get; init; } = new();
    public List<string> SelectedTabRuntimeIds { get; init; } = new();
}

public enum WindowsStepKind
{
    AppendText, WaitForText, InvokeElement, Unsupported, SetText, SelectItem, ToggleOn, ToggleOff,
    Expand, Collapse, SetRangeValue, WaitForElement, WaitForElementGone, FocusWindow, Delay, ScrollIntoView, ClearText,
    // Electron page dialogs; append only to preserve the Windows persisted values.
    AcceptDialog, DismissDialog,
    // Sistem makrosu komutu; Text = JSON {"id":..., "args":{...}}
    SystemCommand,
    WaitForNewWindow,
    FocusElement,
    IfBegin, Else, EndIf,
    SendShortcut, TypeText, ReadSelection,
    PointClick, PointDrag,
    ContextMenu,
    // blok-4: doğrusal grup işaretçileri (Eğer ile aynı model); yalnız sona eklenir.
    LoopBegin, LoopEnd, TimeLimitBegin, TimeLimitEnd,
    // blok-4 B: seçili metni yazılan metinle değiştirir (hedefe bağlı klavye, seçim okunamazsa gönderim yok).
    ReplaceSelection
}

public enum WindowsActionMethod { Auto, Invoke, Expand, Collapse, ToggleOn, ToggleOff, Select, LegacyDefault, NativeButtonClick, Focus, Value, NativeText, RangeValue, Scroll, WindowFocus, ReadText, Observe, Delay, ElementCenterClick }
public enum WindowsRepeatable { Unknown, Yes, No }
public enum WindowsCalibrationState { None, Confirmed, Unconfirmed, Failed }

public sealed record WindowsElementInfo(string Key, string? ParentKey, int Depth, string Name, string ControlType,
    WindowsElementSelector Selector, Rectangle Bounds, bool CanRead, bool CanAppend, string Method)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsRecordCheck? RecordCheck { get; init; }
    public List<WindowsActionMethod> Methods { get; init; } = new();
    public WindowsActionMethod PreferredInvokeMethod { get; init; }
    public bool CanInvoke { get; init; }
    public bool IsPassword { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool? IsToggledOn { get; init; }
    public List<WindowsStepKind> Actions { get; init; } = new();
    public override string ToString() => (string.IsNullOrWhiteSpace(Name) ? ControlType : Name) + " • " + ControlType;
}

public sealed record WindowsInspection(WindowsWindowTarget Target, IReadOnlyList<WindowsElementInfo> Elements, string Notice)
{
    public bool Complete { get; init; } = true;
    public WindowsElementInfo? PointElement { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsElementInfo? OrdinalCandidate { get; init; }
    public string? PromotedFrom { get; init; }
    public string? PromotedTo { get; init; }
}

public sealed record WindowsMacroStep(WindowsStepKind Kind, WindowsElementSelector Element, string Text)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WindowsVisual? Visual { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WindowsWindowTarget? NewWindow { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? WindowBinding { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WindowSection { get; init; }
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
    public WindowsActionMethod Method { get; init; } = WindowsActionMethod.Auto;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsActionMethod InvokeMethodHint { get; init; }
    public WindowsRepeatable Repeatable { get; init; }
    public bool RepeatabilityAsked { get; init; }
    public WindowsCalibrationState Calibration { get; init; }
    public int TimeoutMs { get; init; } = 3000;
    public List<WindowsStepKind> AvailableActions { get; init; } = new();
    public string SupportReason { get; init; } = "";
}

public interface IWindowsWindowTransitions
{
    IReadOnlySet<long> CaptureWindows(CancellationToken token);
    WindowsWindowTarget WaitForNewWindow(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token);
}

public enum WindowsWindowScope { OnlyListed, CurrentDocument }
public sealed record WindowsExtraWindow(string Title, List<WindowsSelectorPart> SelectedTabs, string AddedAt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? WebDocument { get; init; }
}

public sealed class WindowsMacroDefinition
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
    public WindowsWindowTarget Target { get; set; } = null!;
    public List<WindowsMacroStep> Steps { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public bool IsReady => Steps.Count > 0 && Steps.TrueForAll(WindowsDraft.StepReady) && MacroFlow.Error(Steps.Select(AutomationMapping.Step)) == null;
    public override string ToString() => Name + (IsReady ? " • hazır" : " • taslak");
}

public enum WindowsRunStatus { Verified, Failed, Uncertain, Cancelled, Busy, Unsupported, Dispatched, Stopped }
public sealed record WindowsActionResult(bool Verified, string Message, bool Sent = false)
{
    public WindowsActionMethod Method { get; init; }
    public bool AlreadySatisfied { get; init; }
    public bool Uncertain { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Value { get; init; }
}
public sealed record WindowsStepResult(int Number, WindowsRunStatus Status, string Message) { [System.Text.Json.Serialization.JsonIgnore] public string? Value { get; init; } public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; } public bool Sent { get; init; } public WindowsActionMethod Method { get; init; } public bool AlreadySatisfied { get; init; } }
public sealed record WindowsRunResult(WindowsRunStatus Status, string Message, IReadOnlyList<WindowsStepResult> Steps) { public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; } }
public sealed class WindowsOperationException : Exception
{
    internal bool NoWindowCandidates { get; init; }
    internal bool ElementAbsent { get; init; }
    public IdentityMismatch IdentityMismatch { get; init; } public WindowsIdentityObservation? Observation { get; init; }
    public WindowsActionMethod Method { get; init; }
    public bool MayHaveChangedApplication { get; }
    public WindowsOperationException(string message, bool mayHaveChangedApplication = false, Exception? inner = null)
        : base(message, inner) => MayHaveChangedApplication = mayHaveChangedApplication;
}

public interface IWindowsDriver : IDisposable
{
    WindowsInspection Inspect(IntPtr window, CancellationToken cancellationToken);
    WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken cancellationToken);
    WindowsInspection InspectPointPreview(IntPtr window, Point point, CancellationToken cancellationToken)
        => InspectPoint(window, point, cancellationToken);
    WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken cancellationToken);
    WindowsWindowTarget VerifyTargetForFocus(WindowsWindowTarget target, CancellationToken cancellationToken)
        => Refresh(target, cancellationToken).Target;
    bool IsPageLoading(WindowsWindowTarget target) => false;
    bool WaitForPageReady(WindowsWindowTarget target, CancellationToken token, int maxWaitMs = 10_000) => false;
    WindowsInspection ReadWindowContext(IntPtr window, WindowsWindowTarget expected, CancellationToken token)
        => throw new NotSupportedException("Bu sürücü yalnız pencere seçimini desteklemiyor.");
    WindowsWindowTarget ReadLegacyPackageTarget(WindowsWindowTarget recorded, CancellationToken token)
        => ReadWindowContext((IntPtr)recorded.Handle, recorded, token).Target;
    WindowsVisualRecording CaptureVisual(WindowsVisualCapture request, CancellationToken token)
        => throw new NotSupportedException("Görsel kayıt bu sürücüde desteklenmiyor.");
    WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken cancellationToken);
    WindowsElementInfo DescribeAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        => WindowsCalibrationCapabilities.Match(Refresh(target, token), step.Element);
    WindowsLocateResult Locate(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        => WindowsLocate.Observe(Refresh(target, token), step.Element);
    WindowsRecordCheck ValidateRecording(WindowsWindowTarget target, WindowsElementInfo element, CancellationToken token)
    {
        var inspection = Refresh(target, token);
        return WindowsRecording.Match(target, element.Selector, inspection.Elements.Select(e => e.Selector), inspection.Complete);
    }
}

public interface IWindowsMacroService : IDisposable
{
    event Action<string>? Notice;
    event Action? CatalogChanged { add { } remove { } }
    WindowsMacroDefinition? FindDefinition(string id) => Definitions.SingleOrDefault(m => m.Id == id);
    Task<WindowsMacroDefinition> SaveEditedAsync(WindowsMacroDefinition draft, WindowsMacroDefinition? baseline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(SaveEdited(draft, baseline));
    }
    WindowsMacroDefinition SaveEdited(WindowsMacroDefinition draft, WindowsMacroDefinition? baseline)
    {
        var merged = WindowsMacroMerge.Merge(baseline, FindDefinition(draft.Id), draft);
        Save(merged); return merged;
    }
    string? RunBlockedReason => null;
    bool IsBusy { get; }
    string StorePath { get; }
    string? LoadError { get; }
    IReadOnlyList<WindowsMacroDefinition> Definitions { get; }
    Task<WindowsVisualRecording> CaptureVisualAsync(WindowsVisualCapture request, CancellationToken token = default)
        => Task.FromException<WindowsVisualRecording>(new NotSupportedException("Görsel kayıt bu serviste desteklenmiyor."));
    Task<WindowsInspection> InspectAsync(IntPtr window, CancellationToken cancellationToken = default);
    Task<WindowsInspection> InspectPointAsync(IntPtr window, Point point, CancellationToken cancellationToken = default);
    Task<WindowsInspection> RefreshAsync(WindowsWindowTarget target, CancellationToken cancellationToken = default);
    Task<WindowsInspection> ReadWindowContextAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token = default)
        => Task.FromException<WindowsInspection>(new NotSupportedException("Yalnız pencere seçimi desteklenmiyor."));
    Task<WindowsRunResult> RunAsync(WindowsMacroDefinition definition, CancellationToken cancellationToken = default);
    async Task<WindowsElementInfo> InspectStepAsync(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token = default)
        => WindowsCalibrationCapabilities.Match(await RefreshAsync(target, token), step.Element);
    Task<WindowsLocateResult> LocateAsync(WindowsMacroDefinition definition, int index, CancellationToken token = default)
        => Task.FromResult(WindowsLocate.Failure(WindowsLocateStatus.Failed, "Bul ve göster bu serviste kullanılamıyor."));
    void Save(WindowsMacroDefinition definition);
    void Delete(string id);
    void CancelPending();
}
