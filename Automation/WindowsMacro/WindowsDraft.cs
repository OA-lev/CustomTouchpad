using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace CustomTouchpad;

// A pick is a step. Both editor windows share this one model; neither maintains its own history.
public sealed partial class WindowsDraft
{
    public WindowsMacroDiagnostics Diagnostics { get; } = new();
    private readonly List<WindowsMacroStep> _steps = new();
    private sealed record Snapshot(WindowsMacroDefinition Definition, int Index, bool Dirty, bool Stale, WindowsMacroDefinition? Baseline);
    private WindowsMacroDefinition? _baseline;
    internal WindowsMacroDefinition? EditBase => _baseline == null ? null : Copy(_baseline);
    private Snapshot? _previous;
    public event Action? Changed;
    public IReadOnlyList<WindowsMacroStep> Steps => _steps.AsReadOnly();
    public WindowsWindowTarget? Target { get; private set; }
    public string Id { get; private set; } = Guid.NewGuid().ToString("N");
    public string Name { get; private set; } = "New Macro";
    public bool BringToFrontBeforeRun { get; private set; }
    public WindowsWindowScope WindowScope { get; private set; } = WindowsWindowScope.CurrentDocument;
    public IReadOnlyList<WindowsExtraWindow> ExtraWindows => Copy(_extraWindows).AsReadOnly();
    private List<WindowsExtraWindow> _extraWindows = new();
    public bool SuppressWindowRescue { get; private set; }
    public void SetSuppressWindowRescue(bool value) { if (SuppressWindowRescue == value) return; SuppressWindowRescue = value; Edit(); }
    public bool LaunchIfNotRunning { get; private set; }
    public string LaunchArguments { get; private set; } = "";
    public int LaunchTimeoutMs { get; private set; } = 15000;
    public int SelectedIndex { get; private set; } = -1;
    public bool Dirty { get; private set; }
    public bool Stale { get; private set; }
    public bool RecordedReordered { get; private set; }
    public bool CanRestorePrevious => _previous != null;
    public bool CanRevertToBaseline => _baseline != null && Dirty;
    public bool HasMultipleContexts => _steps.Where(s => s.WindowBinding == null).Skip(1).Any(step => !SameContext(_steps[0].Element, step.Element));
    public bool Ready => !Stale && _steps.Count > 0 && _steps.All(StepReady)
        && MacroFlow.Error(_steps.Select(AutomationMapping.Step)) == null
        && (Target != null
            ? WindowsWindowFlow.Error(_steps, Target) == null
            : _steps.All(s => !StepRequiresTarget(s)));
    public bool IsSystemOnly => Target == null && _steps.Count > 0 && _steps.All(s => !StepRequiresTarget(s));
    public WindowsWindowTarget? RecordingTarget => _steps.LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.NewWindow ?? Target;
    private string? RecordingBinding => _steps.LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.WindowBinding;
    public WindowsMacroStep? Selected => SelectedIndex >= 0 && SelectedIndex < _steps.Count ? _steps[SelectedIndex] : null;
    public string StateText => _steps.Count == 0 ? "Pick an element inside the target app using AltGr + Click."
        : (Dirty ? "Unsaved" : "Saved") + $" • {_steps.Count} steps" + (Stale ? " • rebind target" : (Target != null ? WindowsWindowFlow.Error(_steps, Target) : null) is { } error ? " • " + error : Ready ? " • ready to run" : " • missing or unsupported step");

    public void Record(WindowsWindowTarget target, WindowsElementInfo element)
    {
        WindowsRecording.Require(target, element);
        if (RecordingTarget is { } active && !SameTarget(active, target) && _steps.Count > 0) {
            RecordSection(target, element); return;
        }
        if (_steps.Count >= 64) throw MacroTrace.Failure(new InvalidOperationException("A macro can have at most 64 steps."), "editor", "record.refused");
        Target ??= target;
        var actions = element.IsPassword ? new List<WindowsStepKind>() : element.Actions.Where(Enum.IsDefined).Distinct().ToList();
        var kind = DefaultAction(element.ControlType, actions, element.Methods, element.IsToggledOn);
        _steps.Add(new WindowsMacroStep(kind, Copy(element.Selector) with { NameMatch = WindowsNameMatch.Exact, NamePattern = null }, "") {
            AvailableActions = actions, InvokeMethodHint = element.PreferredInvokeMethod, Method = kind == WindowsStepKind.InvokeElement ? element.PreferredInvokeMethod : WindowsActionMethod.Auto, SupportReason = kind == WindowsStepKind.Unsupported && !element.Method.Contains("Bu öğe bir işlem sunmuyor", StringComparison.Ordinal) ? element.Method + " Bu öğe bir işlem sunmuyor; Dene ile deneyin veya üst öğeyi seçin" : element.Method, WindowBinding = RecordingBinding,
        });
        MacroTrace.Info("editor", "step.added", "Selected element added to draft.", new { id = Id, number = _steps.Count, kind = kind.ToString(), target = MacroTrace.Target(target), selector = MacroTrace.Selector(element.Selector), element.Depth, element.IsPassword });
        SelectedIndex = _steps.Count - 1; Stale = false; Edit();
    }

    public bool RecordNewWindow(WindowsWindowTarget target, WindowsElementInfo element)
    {
        WindowsRecording.Require(target, element);
        if (Target == null || _steps.Count == 0) throw MacroTrace.Failure(new InvalidOperationException("Add a step from the first window first."), "editor", "new-window.refused");
        if (SameTarget(Target, target) || _steps.Any(s => s.NewWindow is { } recorded && SameTarget(recorded, target))) {
            Record(target, element); return false;
        }
        if (_steps.Count > 62) throw MacroTrace.Failure(new InvalidOperationException("Two free step slots are required for the window switch and element (max 64)."), "editor", "new-window.refused");
        if (!WindowsWindowFlow.SameApplication(RecordingTarget!, target) || target.HostedContent != null)
            throw MacroTrace.Failure(new InvalidOperationException("The new window must belong to the same application; did not switch to another app or embedded content."), "editor", "new-window.refused");
        if (string.IsNullOrWhiteSpace(target.Title) || target.Title.Length > 2048)
            throw MacroTrace.Failure(new InvalidOperationException("The new window must have a distinctive title."), "editor", "new-window.refused");
        string binding = Guid.NewGuid().ToString("N");
        var marker = new WindowsMacroStep(WindowsStepKind.WaitForNewWindow,
            new("", "", "Window", target.ClassName, target.Title), target.Title) {
            NewWindow = target, WindowBinding = binding, TimeoutMs = 10000,
            AvailableActions = new() { WindowsStepKind.WaitForNewWindow },
            SupportReason = "Waits for a window of the same app with this title opened after the macro starts; continues only on a unique match. Previous steps are preserved.",
        };
        _steps.Add(marker);
        try { Record(target, element); }
        catch { _steps.Remove(marker); throw; }
        return true;
    }

    private void RecordSection(WindowsWindowTarget target, WindowsElementInfo element)
    {
        if (_steps.Count > 62) throw MacroTrace.Failure(new InvalidOperationException("Two free step slots are required for the app switch and element (max 64)."), "editor", "record.refused");
        string label = "Switched app: " + System.IO.Path.GetFileName(target.HostedContent?.ExecutablePath ?? target.ExecutablePath);
        var marker = new WindowsMacroStep(WindowsStepKind.WaitForNewWindow,
            new("", "", "Window", target.ClassName, target.Title), label) {
            NewWindow = target, WindowBinding = Guid.NewGuid().ToString("N"), WindowSection = true,
            AvailableActions = new() { WindowsStepKind.WaitForNewWindow },
            SupportReason = "Verifies the saved application window at the start of this section; stops if no unique match is found.",
        };
        _steps.Add(marker);
        try { Record(target, element); }
        catch { _steps.Remove(marker); throw; }
        MacroTrace.Info("editor", "section.added", label, new { binding = marker.WindowBinding, target = MacroTrace.Target(target) });
    }

    public void Rebind(WindowsWindowTarget target, WindowsElementSelector? selectedContext = null)
    {
        if (Target == null || _steps.Count == 0) throw MacroTrace.Failure(new InvalidOperationException("Create a macro or open a saved macro first."), "editor", "rebind.refused");
        if (!Target.ExecutablePath.Equals(target.ExecutablePath, StringComparison.OrdinalIgnoreCase)
            || !WindowsSelectorMatching.ClassMatches(Target.ClassName, target.ClassName))
            throw MacroTrace.Failure(new InvalidOperationException("Only a window of the same type in the same app can be rebound. Existing steps were kept."), "editor", "rebind.refused");
        // A shared frame host (ApplicationFrameHost) proves nothing about the app inside: the package identity must match.
        // Even a frame-only macro recorded on a window with embedded content stays bound to that app (Astra review #2).
        bool usesContent = Target.HostedContent != null || _steps.Any(step => step.Element.ContentScope == WindowsContentScope.HostedContent);
        if (usesContent && (target.HostedContent == null || Target.HostedContent == null
            || target.HostedContent.ApplicationIdentity != Target.HostedContent.ApplicationIdentity
            || target.HostedContent.RootClassName != Target.HostedContent.RootClassName))
            throw MacroTrace.Failure(new InvalidOperationException("The app inside this window does not match the saved macro; did not rebind. Existing steps were kept."), "editor", "rebind.refused");
        bool replaceSharedContext = selectedContext != null && !HasMultipleContexts;
        for (int index = 0; index < _steps.Count; index++) {
            var step = _steps[index]; var selector = step.Element;
            if (step.WindowBinding != null) continue; // Future-window templates retain their own contexts.
            bool hostedStep = selector.ContentScope == WindowsContentScope.HostedContent;
            bool rootStep = !hostedStep && selector.ScopeIsMain && selector.ControlType == "Window" && selector.Ancestors.Count == 0;
            string reboundClass = selector.ClassName;
            if (rootStep) {
                if (selectedContext is { ScopeIsMain: true, ControlType: "Window" }) reboundClass = selectedContext.ClassName;
                else if (selector.ClassName == Target.ClassName) reboundClass = target.ClassName;
            }
            _steps[index] = step with { Element = selector with {
                RuntimeId = "",
                SelectedTabs = replaceSharedContext ? selectedContext!.SelectedTabs.ToList() : selector.SelectedTabs.ToList(),
                SelectedTabRuntimeIds = replaceSharedContext ? selectedContext!.SelectedTabRuntimeIds.ToList() : new(),
                ScopeClassName = hostedStep ? target.HostedContent!.RootClassName : selector.ScopeIsMain ? target.ClassName : selector.ScopeClassName,
                ScopeName = selector.ScopeIsMain ? "" : selector.ScopeName,
                Name = rootStep ? target.Title : selector.Name,
                ClassName = reboundClass,
            } };
        }
        MacroTrace.Info("editor", "rebind.end", "Target rebound.", new { id = Id, target = MacroTrace.Target(target), count = _steps.Count });
        Target = target; Stale = false; Edit();
    }

    public void Select(int index) { if (index < -1 || index >= _steps.Count || index == SelectedIndex) return; SelectedIndex = index; Notify(); }
    public void SetName(string value) { if (Name == value) return; Name = value; Edit(); }
    public void SetInitialName(string value) { if (string.IsNullOrWhiteSpace(value)) return; Name = value.Trim(); Notify(); }
    public void SetBringToFront(bool value) { if (value == BringToFrontBeforeRun) return; BringToFrontBeforeRun = value; Edit(); }
    public void SetWindowScope(WindowsWindowScope value)
    {
        WindowsScopeRules.Validate(value, _extraWindows);
        if (WindowScope == value) return;
        WindowScope = value; Edit();
        MacroTrace.Info("editor", "windowScope.changed", "Window scope changed.", new { windowScope = value.ToString() });
    }
    internal void MigratePackage(WindowsWindowTarget live)
    {
        if (Target == null) return;
        var migrated = WindowsPackageIdentity.Migrate(Target, live);
        if (migrated == Target) return;
        Target = migrated; Edit();
    }
    public void AddExtraWindow(WindowsExtraWindow extra)
    {
        WindowsScopeRules.Validate(WindowScope, _extraWindows.Append(extra).ToArray());
        _extraWindows.Add(AutomationMapping.Copy(extra)); Edit();
        MacroTrace.Info("editor", "window.added", "Additional window added to draft.", new { title = extra.Title, tabs = extra.SelectedTabs.Select(t => t.Name).ToArray() });
    }
    public void RemoveExtraWindow(int index)
    {
        if (index < 0 || index >= _extraWindows.Count) return;
        _extraWindows.RemoveAt(index); Edit();
        MacroTrace.Info("editor", "window.removed", "Additional window removed from draft.", new { index });
    }
    public void SetLaunch(bool enabled, string arguments, int timeout)
    {
        WindowsLaunchOptions.Validate(arguments, timeout);
        if (LaunchIfNotRunning == enabled && LaunchArguments == arguments && LaunchTimeoutMs == timeout) return;
        LaunchIfNotRunning = enabled; LaunchArguments = arguments; LaunchTimeoutMs = timeout; Edit();
    }
    public void SetText(string value) { MacroTrace.ProtectStep(Selected?.Kind ?? WindowsStepKind.Unsupported, value); if (Selected is not { } item || item.Text == value) return; _steps[SelectedIndex] = item with { Text = value }; Edit(); }
    public void SetKind(WindowsStepKind kind)
    {
        if (Selected is not { } item || item.Kind == kind) return;
        if (!item.AvailableActions.Contains(kind)) throw MacroTrace.Failure(new InvalidOperationException("This element does not support the selected action. Pick it again from the app."), "editor", "SetKind");
        StepRepetition.Validate(kind, WindowsRepeatable.Unknown, item.Repeat);
        _steps[SelectedIndex] = item with { Kind = kind, Method = kind == WindowsStepKind.InvokeElement && WindowsMethods.Compatible(kind, item.InvokeMethodHint) ? item.InvokeMethodHint : WindowsActionMethod.Auto, Calibration = WindowsCalibrationState.None, RepeatabilityAsked = false, Repeatable = WindowsRepeatable.Unknown }; Edit();
    }
    public void UpdateSelected(WindowsMacroStep step)
    {
        if (Selected == null) throw new InvalidOperationException("No step selected.");
        StepRepetition.Validate(step.Kind, step.Repeatable, step.Repeat, step.Text);
        _steps[SelectedIndex] = step; Edit();
    }
    public void SetNameRule(WindowsNameMatch match, string? pattern)
    {
        if (Selected is not { } item || !WindowsLocate.HasElement(item) || !WindowsNameRule.UsesName(item.Element)) return;
        if (item.Element.NameMatch == match && item.Element.NamePattern == pattern) return;
        _steps[SelectedIndex] = item with { Element = item.Element with { NameMatch = match, NamePattern = pattern }, Calibration = WindowsCalibrationState.None }; Edit();
    }
    public void SetRepeat(int value)
    {
        if (Selected is not { } step) return;
        StepRepetition.Validate(step.Kind, step.Repeatable, value, step.Text);
        _steps[SelectedIndex] = step with { Repeat = value }; Edit();
    }
    public void SetSkip(bool value)
    {
        if (Selected is not { } step) return;
        _steps[SelectedIndex] = step with { Skip = value }; Edit();
    }
    public void SetTimeout(int milliseconds)
    {
        if (milliseconds is < 100 or > 30000) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (Selected is not { } item || item.TimeoutMs == milliseconds) return;
        _steps[SelectedIndex] = item with { TimeoutMs = milliseconds }; Edit();
    }
    public void AddDelay(int milliseconds = 500)
    {
        if (milliseconds is < 0 or > 30000) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (Target == null || _steps.Count == 0) throw MacroTrace.Failure(new InvalidOperationException("Pick an element from the target app first."), "editor", "AddDelay");
        if (_steps.Count >= 64) throw MacroTrace.Failure(new InvalidOperationException("A macro can have at most 64 steps."), "editor", "AddDelay");
        _steps.Add(new WindowsMacroStep(WindowsStepKind.Delay, Copy(Selected?.Element ?? _steps[^1].Element), milliseconds.ToString(CultureInfo.InvariantCulture)) {
            AvailableActions = new() { WindowsStepKind.Delay }, SupportReason = "Waits for the specified duration between steps.", TimeoutMs = Math.Max(3000, milliseconds), WindowBinding = RecordingBinding,
        });
        SelectedIndex = _steps.Count - 1; Edit();
    }
    public void RemoveSelected()
    {
        if (Selected == null) return; _steps.RemoveAt(SelectedIndex); SelectedIndex = Math.Min(SelectedIndex, _steps.Count - 1); ClearTargetIfEmpty(); Edit();
    }
    internal void ClearTargetIfEmpty()
    {
        if (_steps.Count > 0) return;
        Target = null;
        _extraWindows.Clear();
        Stale = false;
        RecordedReordered = false;
        BringToFrontBeforeRun = false;
    }
    public void MoveSelected(int delta)
    {
        int next = SelectedIndex + delta;
        if (Selected == null || next < 0 || next >= _steps.Count) return;
        (_steps[next], _steps[SelectedIndex]) = (_steps[SelectedIndex], _steps[next]); SelectedIndex = next; Edit();
    }
    public void MarkStale(bool stale) { if (Stale == stale) return; Stale = stale; Notify(); }
    public void MarkSaved() { MacroTrace.Info("editor", "save.end", "Makro kaydedildi.", new { id = Id, name = MacroTrace.Short(Name), count = _steps.Count }); Dirty = false; Notify(); }
    internal void AcceptSaved(WindowsMacroDefinition saved)
    {
        int index = SelectedIndex; bool stale = Stale;
        Apply(Copy(saved)); _baseline = Copy(saved); SelectedIndex = index; Stale = stale; MarkSaved();
    }
    public void New()
    {
        PreserveDirty(); _baseline = null; _steps.Clear(); Target = null; Id = Guid.NewGuid().ToString("N"); Name = "New Macro";
        SuppressWindowRescue = false; WindowScope = WindowsWindowScope.CurrentDocument; _extraWindows.Clear(); BringToFrontBeforeRun = false; LaunchIfNotRunning = false; LaunchArguments = ""; LaunchTimeoutMs = 15000;
        SelectedIndex = -1; Dirty = Stale = RecordedReordered = false; Notify();
    }
    public void Load(WindowsMacroDefinition definition)
    {
        var copy = Copy(definition); PreserveDirty(); _baseline = Copy(definition); Apply(copy); BringToFrontBeforeRun = definition.BringToFrontBeforeRun; Dirty = Stale = RecordedReordered = false; Notify();
    }
    public void LoadSystem(AutomationMacroDefinition definition)
    {
        if (definition.Target.Technology != AutomationTechnology.System)
            throw new InvalidOperationException("Only system macros can be loaded without a target window.");
        PreserveDirty();
        _baseline = null;
        _steps.Clear();
        foreach (var s in definition.Steps)
        {
            _steps.Add(new WindowsMacroStep(s.Kind, new WindowsElementSelector("", "", "Window", "", ""), s.Text)
            {
                TimeoutMs = Math.Clamp(s.TimeoutMs, 100, 30000),
                Visual = s.Visual,
                Output = s.Output,
                Palette = true,
                Repeat = Math.Max(1, s.Repeat),
                Skip = s.Skip,
                Method = s.Method,
                InvokeMethodHint = s.InvokeMethodHint,
                Repeatable = s.Repeatable,
                RepeatabilityAsked = s.RepeatabilityAsked,
                Calibration = s.Calibration,
                AvailableActions = new() { s.Kind },
                SupportReason = s.SupportReason
            });
        }
        Target = null;
        Id = definition.Id;
        Name = definition.Name;
        SuppressWindowRescue = false;
        WindowScope = WindowsWindowScope.OnlyListed;
        _extraWindows.Clear();
        BringToFrontBeforeRun = false;
        LaunchIfNotRunning = false;
        LaunchArguments = "";
        LaunchTimeoutMs = 15000;
        SelectedIndex = _steps.Count > 0 ? 0 : -1;
        Dirty = Stale = RecordedReordered = false;
        Notify();
    }
    internal void AcceptSavedSystem(AutomationMacroDefinition saved)
    {
        Id = saved.Id;
        Name = saved.Name;
        Target = null;
        _baseline = null;
        BringToFrontBeforeRun = false;
        MarkSaved();
    }
    public AutomationMacroDefinition SystemDefinition() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        BringToFrontBeforeRun = false,
        WindowScope = WindowsWindowScope.OnlyListed,
        Target = new AutomationTarget(AutomationTechnology.System),
        Steps = _steps.Select(s => AutomationMapping.Step(s) with
        {
            Element = null,
            TimeoutMs = Math.Clamp(s.TimeoutMs, 100, 30000),
            Palette = true,
            Repeat = Math.Max(1, s.Repeat),
            AvailableActions = new[] { s.Kind }
        }).ToList()
    };
    public void RestorePrevious()
    {
        if (_previous == null) return;
        var previous = _previous; _previous = Dirty ? Capture() : null;
        Apply(previous.Definition); _baseline = previous.Baseline == null ? null : Copy(previous.Baseline); SelectedIndex = previous.Index; Dirty = previous.Dirty; Stale = previous.Stale; Notify();
    }
    public void RevertToBaseline()
    {
        if (_baseline == null) return;
        var copy = Copy(_baseline);
        Apply(copy);
        BringToFrontBeforeRun = _baseline.BringToFrontBeforeRun;
        Dirty = Stale = RecordedReordered = false;
        Notify();
    }
    public WindowsMacroDefinition Definition() => Copy(new WindowsMacroDefinition {
        Id = Id, Name = Name.Trim(), ExecutionPolicy = BringToFrontBeforeRun || _steps.Any(s => s.Kind is WindowsStepKind.FocusWindow or WindowsStepKind.FocusElement or WindowsStepKind.SendShortcut or WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection or WindowsStepKind.PointClick or WindowsStepKind.PointDrag or WindowsStepKind.ContextMenu) ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden, BringToFrontBeforeRun = BringToFrontBeforeRun, WindowScope = WindowScope, ExtraWindows = Copy(_extraWindows), SuppressWindowRescue = SuppressWindowRescue, LaunchIfNotRunning = LaunchIfNotRunning, LaunchArguments = LaunchArguments, LaunchTimeoutMs = LaunchTimeoutMs, Target = Target!, Steps = _steps.ToList(),
    });
    public static bool StepRequiresTarget(WindowsMacroStep step)
    {
        if (step.Kind is WindowsStepKind.Delay or WindowsStepKind.Else or WindowsStepKind.EndIf
            or WindowsStepKind.LoopBegin or WindowsStepKind.LoopEnd
            or WindowsStepKind.TimeLimitBegin or WindowsStepKind.TimeLimitEnd)
            return false;
        if (step.Kind == WindowsStepKind.IfBegin)
        {
            try
            {
                var cond = MacroCondition.Parse(step.Text);
                return cond.kind is "elementVisible" or "elementEnabled";
            }
            catch { return false; }
        }
        if (step.Kind == WindowsStepKind.SystemCommand)
            return SystemCommandCall.TryParse(step.Text, out var call, out _) && MacroBlock4B.NeedsWindow(call.Id);
        return true;
    }
    public static bool StepReady(WindowsMacroStep step)
    {
        if (step == null || StepRepetition.Error(step.Kind, step.Repeatable, step.Repeat, step.Text) != null || step.Element == null || WindowsNameRule.Error(step.Element) != null || !WindowsMethods.Compatible(step.Kind, step.Method) || step.Element == null || step.Text == null || step.TimeoutMs is < 100 or > 30000
            || step.Kind == WindowsStepKind.Unsupported || !Enum.IsDefined(step.Kind)) return false;
        if (WindowsVisual.Kind(step.Kind)) return WindowsVisual.Valid(step.Visual, step.Kind);
        if (step.Visual != null) return false;
        if (step.Kind == WindowsStepKind.SendShortcut) return TargetShortcut.TryParse(step.Text, out _, out _);
        if (step.Kind == WindowsStepKind.ReadSelection) return !string.IsNullOrEmpty(step.Output);
        if (step.Kind == WindowsStepKind.ReplaceSelection) return step.Text.Length > 0;
        if (step.Kind == WindowsStepKind.WaitForNewWindow) return step.NewWindow != null && !string.IsNullOrWhiteSpace(step.Text) && !string.IsNullOrWhiteSpace(step.WindowBinding);
        if (step.Kind is WindowsStepKind.AppendText or WindowsStepKind.WaitForText or WindowsStepKind.SetText) return step.Text.Length > 0;
        if (step.Kind == WindowsStepKind.SetRangeValue) return double.TryParse(step.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
        if (step.Kind == WindowsStepKind.SystemCommand) return SystemCommandCall.TryParse(step.Text, out var call, out _) && SystemCommandRegistry.Validate(call) == null;
        if (step.Kind == WindowsStepKind.Delay) return MacroDelay.IsValidDefinition(step.Text);
        return true;
    }
    public static bool SameTarget(WindowsWindowTarget first, WindowsWindowTarget second) => first.Handle == second.Handle
        && first.ProcessId == second.ProcessId && first.ProcessStartTicks == second.ProcessStartTicks
        && first.ExecutablePath.Equals(second.ExecutablePath, StringComparison.OrdinalIgnoreCase)
        && first.HostedContent == second.HostedContent; // record equality: same embedded content binding (or none)
    private static bool SameContext(WindowsElementSelector first, WindowsElementSelector second)
        => first.SelectedTabs.SequenceEqual(second.SelectedTabs) && first.SelectedTabRuntimeIds.SequenceEqual(second.SelectedTabRuntimeIds);
    private static WindowsStepKind DefaultAction(string controlType, List<WindowsStepKind> actions, List<WindowsActionMethod> methods, bool? isToggledOn = null)
    {
        if (controlType == "Window" && actions.Contains(WindowsStepKind.WaitForElement)) return WindowsStepKind.WaitForElement;
        if (controlType == "Button" && actions.Contains(WindowsStepKind.Expand)
            && (!actions.Contains(WindowsStepKind.InvokeElement) || methods.Contains(WindowsActionMethod.Expand) && !methods.Contains(WindowsActionMethod.Invoke))) return WindowsStepKind.Expand;
        if (controlType == "Document" && actions.Contains(WindowsStepKind.SetText)) return WindowsStepKind.SetText;
        if (controlType == "ComboBox" && actions.Contains(WindowsStepKind.Expand)) return WindowsStepKind.Expand;
        if (controlType is "Edit" or "ComboBox" or "Document" && actions.Contains(WindowsStepKind.FocusElement)) return WindowsStepKind.FocusElement;
        if (controlType == "MenuItem" && actions.Contains(WindowsStepKind.Expand)) return WindowsStepKind.Expand;
        if (isToggledOn == true && actions.Contains(WindowsStepKind.ToggleOff)) return WindowsStepKind.ToggleOff;
        foreach (var kind in new[] { WindowsStepKind.ToggleOn, WindowsStepKind.SelectItem, WindowsStepKind.AppendText,
            // Focus is the default only for text fields (above) or when nothing else is offered: almost every button can
            // take focus, and "focused" is not "clicked".
            WindowsStepKind.SetText, WindowsStepKind.InvokeElement, WindowsStepKind.Expand, WindowsStepKind.FocusElement, WindowsStepKind.ScrollIntoView })
            if (actions.Contains(kind)) return kind;
        return WindowsStepKind.Unsupported;
    }
    public static string ActionLabel(WindowsStepKind kind) => kind switch {
        WindowsStepKind.ContextMenu => "Right-click element", WindowsStepKind.PointClick => "Click point", WindowsStepKind.PointDrag => "Drag / draw",
        WindowsStepKind.SendShortcut => "Send shortcut", WindowsStepKind.TypeText => "Type text", WindowsStepKind.ReadSelection => "Read selected text", WindowsStepKind.ReplaceSelection => "Replace selected text",
        WindowsStepKind.IfBegin => "If", WindowsStepKind.Else => "Else", WindowsStepKind.EndIf => "End If",
        WindowsStepKind.LoopBegin => "Loop", WindowsStepKind.LoopEnd => "End Loop", WindowsStepKind.TimeLimitBegin => "Time limit", WindowsStepKind.TimeLimitEnd => "End Time Limit",
        WindowsStepKind.SystemCommand => "System action",
        WindowsStepKind.AppendText => "Append text", WindowsStepKind.SetText => "Set text", WindowsStepKind.ClearText => "Clear text field",
        WindowsStepKind.WaitForText => "Wait for text", WindowsStepKind.InvokeElement => "Click / invoke",
        WindowsStepKind.SelectItem => "Select item", WindowsStepKind.ToggleOn => "Check / turn on", WindowsStepKind.ToggleOff => "Uncheck / turn off",
        WindowsStepKind.Expand => "Expand menu / item", WindowsStepKind.Collapse => "Collapse menu / item",
        WindowsStepKind.SetRangeValue => "Set numeric value", WindowsStepKind.WaitForElement => "Wait for element",
        WindowsStepKind.WaitForElementGone => "Wait until element disappears", WindowsStepKind.FocusWindow => "Bring window to front",
        WindowsStepKind.FocusElement => "Focus element", WindowsStepKind.Delay => "Wait", WindowsStepKind.ScrollIntoView => "Scroll into view", WindowsStepKind.WaitForNewWindow => "Wait for new window", _ => "Unsupported action",
    };
    public static string ActionLabel(WindowsStepKind kind, string controlType) => kind switch {
        WindowsStepKind.ToggleOn => controlType switch { "CheckBox" => "Check box", "Switch" => "Turn switch on", _ => ActionLabel(kind) },
        WindowsStepKind.ToggleOff => controlType switch { "CheckBox" => "Uncheck box", "Switch" => "Turn switch off", _ => ActionLabel(kind) },
        _ => ActionLabel(kind)
    };
    public static string Label(WindowsMacroStep step, int index)
    {
        static string Short(string value, int length) { value = value.Replace('\r', ' ').Replace('\n', ' '); return value.Length > length ? value[..(length - 1)] + "…" : value; }
        string name = Short(string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name, 45);
        string text = step.Kind is WindowsStepKind.AppendText or WindowsStepKind.WaitForText or WindowsStepKind.SetText or WindowsStepKind.SetRangeValue or WindowsStepKind.Delay
            ? " • " + (step.Text.Length > 0 ? Short(step.Text, 35) : "waiting for value") : "";
        if (step.WindowSection) return $"{index + 1} → {Short(step.Text, 65)}";
        if (step.Kind == WindowsStepKind.WaitForNewWindow) return $"{index + 1} → NEW WINDOW • {Short(step.Text, 65)}";
        return $"{index + 1} → {name} • {ActionLabel(step.Kind)}{text}{WindowsMethods.Label(step)}{WindowsNameRule.Label(step.Element)}" + (step.WindowBinding != null ? " • in new window" : "");
    }
    private void PreserveDirty() { if (Dirty) _previous = Capture(); }
    private Snapshot Capture() => new(Definition(), SelectedIndex, Dirty, Stale, EditBase);
    private void Apply(WindowsMacroDefinition copy)
    {
        _steps.Clear(); _steps.AddRange(copy.Steps); Target = copy.Target; Id = copy.Id; Name = copy.Name;
        WindowScope = copy.WindowScope; _extraWindows = Copy(copy.ExtraWindows); SuppressWindowRescue = copy.SuppressWindowRescue; BringToFrontBeforeRun = copy.BringToFrontBeforeRun; LaunchIfNotRunning = copy.LaunchIfNotRunning; LaunchArguments = copy.LaunchArguments; LaunchTimeoutMs = copy.LaunchTimeoutMs;
        SelectedIndex = _steps.Count > 0 ? 0 : -1;
    }
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
    private void Edit() { Dirty = true; Notify(); }
    private void Notify() => Changed?.Invoke();
}
