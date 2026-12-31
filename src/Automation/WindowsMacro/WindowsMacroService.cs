using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

// All provider calls, including discovery, stay on one non-window-owning MTA worker.
public sealed class WindowsMacroService : IWindowsMacroService, IAsyncDisposable
{
    private sealed record Work(Action<IWindowsDriver> Execute, Action Cancel, Action<Exception> Fail, Func<bool> Cancelled, long RunId, object? TraceContext);
    private readonly Queue<Work> _queue = new();
    private readonly Queue<Work> _runQueue = new();
    private bool _runActive;
    private readonly Func<IWindowsDriver> _factory;
    private readonly Func<bool> _canRun;
    internal Func<string>? AdmissionDeniedReason { get; set; }
    public string? RunBlockedReason => _canRun() ? null : AdmissionDeniedReason?.Invoke() ?? AdmissionMessage(false, AltGrWindowPicker.IsAnyArmed);
    internal static string AdmissionMessage(bool deviceMissing, bool picking) => deviceMissing
        ? "Touchpad not detected yet; touch the touchpad once."
        : picking ? "Finish selecting an element before running."
        : "Commands are paused. Enable Command mode and finish element selection to run.";
    internal IProcessLauncher ProcessLauncher { get; set; } = new WindowsProcessLauncher();
    private readonly Thread _worker;
    private readonly object _sync = new();
    private readonly WindowsMacroStore _store;
    private readonly AutomationMacroStore _electronStore;
    private readonly AutomationMacroStore _systemStore;
    private readonly IAutomationDriver _systemDriver = new SystemAutomationDriver();
    private readonly IAutomationDriver _windowsDriver;
    private readonly List<CustomTouchpad.Electron.BrowserSession> _sessions = new();
    private readonly Dictionary<string, (AutomationTarget Target, IAutomationDriver Driver)> _electronDrivers = new();
    private CancellationTokenSource _epoch = new();
    private bool _disposed;
    private int _busy;
    private int _picking;
    private Task _cleanupTask = Task.CompletedTask;
    public event Action<string>? Notice;
    internal event Action<string, AutomationRunResult>? RunCompleted;
    public bool IsBusy => Volatile.Read(ref _busy) != 0;
    public bool IsPicking => Volatile.Read(ref _picking) > 0;
    public string StorePath => _store.Path;
    public IReadOnlyList<WindowsMacroDefinition> Definitions => _store.Definitions;
    public string? LoadError => _store.Error ?? _electronStore.Error ?? _systemStore.Error;
    public string ElectronStorePath => _electronStore.Path;
    public IReadOnlyList<AutomationMacroDefinition> AutomationDefinitions => _store.Definitions.Select(AutomationMapping.FromWindows).Concat(_electronStore.Definitions).Concat(_systemStore.Definitions).ToArray();
    public IAutomationDriver WindowsDriver => _windowsDriver;
    // "Run macro" step resolves the callee by id from the library (three stores).
    private IMacroLibrary Library => new DelegateMacroLibrary(id => AutomationDefinitions.FirstOrDefault(d => d.Id == id));

    public WindowsMacroService(string path, Func<IWindowsDriver> factory, Func<bool> canRun)
    {
        _store = new WindowsMacroStore(path); _factory = factory; _canRun = canRun;
        string root = path.EndsWith(".windows.json", StringComparison.OrdinalIgnoreCase) ? path[..^13] : path;
        _electronStore = new AutomationMacroStore(root + ".electron.json");
        _systemStore = new AutomationMacroStore(root + ".system.json", AutomationTechnology.System);
        _windowsDriver = new WindowsAutomationDriver(this);
        _worker = new Thread(WorkerLoop) { Name = "Windows UI Automation", IsBackground = true };
        _worker.SetApartmentState(ApartmentState.MTA); _worker.Start();
    }

    public Task<WindowsInspection> ReadWindowContextAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token = default)
        => Submit((driver, t) => driver.ReadWindowContext(window, expected, t), token, 10000);
    public Task<WindowsVisualRecording> CaptureVisualAsync(WindowsVisualCapture request, CancellationToken token = default)
        => Submit((driver, t) => driver.CaptureVisual(request, t), token, 10000);
    public Task<WindowsInspection> InspectAsync(IntPtr window, CancellationToken cancellationToken = default)
        => Submit((driver, token) => driver.Inspect(window, token), cancellationToken, 10000);
    public Task<WindowsInspection> InspectPointPreviewAsync(IntPtr window, System.Drawing.Point point, CancellationToken cancellationToken = default)
        => Submit((driver, token) => driver.InspectPointPreview(window, point, token), cancellationToken, 1500);
    public async Task<WindowsInspection> InspectPointAsync(IntPtr window, System.Drawing.Point point, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _picking);
        try
        {
            return await Submit((driver, token) => {
                var inspection = driver.InspectPoint(window, point, token);
                if (inspection.PointElement is { } element)
                {
                    var check = driver.ValidateRecording(inspection.Target, element, token);
                    element = ApplyRecordCheck(element, check);
                    WindowsElementInfo? ord = inspection.OrdinalCandidate;
                    if (!check.Unique
                        && (check.Message.Contains("multiple elements", StringComparison.OrdinalIgnoreCase) || check.Message.Contains("birden fazla öğeyle", StringComparison.OrdinalIgnoreCase))
                        && ord != null)
                    {
                        var ordCheck = driver.ValidateRecording(inspection.Target, ord, token);
                        ord = ApplyRecordCheck(ord, ordCheck);
                    }
                    inspection = inspection with { PointElement = element, OrdinalCandidate = ord };
                }
                return inspection;
            }, cancellationToken, 10000).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _picking);
        }
    }
    private static WindowsElementInfo ApplyRecordCheck(WindowsElementInfo element, WindowsRecordCheck check)
    {
        var updated = element with { Selector = check.Selector, RecordCheck = check };
        if (check.Unique
            && check.Selector.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback }
            && !updated.IsPassword
            && updated.ControlType is not ("Document" or "Window")
            && !updated.Actions.Contains(WindowsStepKind.InvokeElement))
        {
            var actions = new List<WindowsStepKind>(updated.Actions.Count + 1) { WindowsStepKind.InvokeElement };
            actions.AddRange(updated.Actions);
            var methods = new List<WindowsActionMethod>(updated.Methods);
            if (!methods.Contains(WindowsActionMethod.ElementCenterClick))
                methods.Add(WindowsActionMethod.ElementCenterClick);
            updated = updated with
            {
                Actions = actions,
                Methods = methods,
                CanInvoke = true,
                PreferredInvokeMethod = WindowsActionMethod.ElementCenterClick
            };
        }
        return updated;
    }
    internal Task<WindowsElementInfo> ValidateRecordingAsync(WindowsWindowTarget target, WindowsElementInfo element, CancellationToken token = default)
        => Submit((driver, t) => ApplyRecordCheck(element, driver.ValidateRecording(target, element, t)), token, 10000);
    public Task<WindowsInspection> RefreshAsync(WindowsWindowTarget target, CancellationToken cancellationToken = default)
        => Submit((driver, token) => driver.Refresh(target, token), cancellationToken, 10000);
    public IReadOnlyDictionary<string, string> LegacyWindowsTriggers => _store.LegacyTriggers;
    public IReadOnlyDictionary<string, string> LegacyElectronTriggers => _electronStore.LegacyTriggers;
    internal void ConfirmProfileMigration(ProfileDocument profile)
    {
        ProfileStore.Validate(profile, false);
        bool Confirm(ProfileMacroKind kind, string path, IReadOnlyDictionary<string, string> triggers) => triggers.Count == 0
            || profile.Sources.Any(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && s.Hash != "ABSENT")
                && triggers.Keys.All(id => profile.MigrationIds.ContainsKey("binding:" + kind + ":" + id));
        _store.LegacyMigrationConfirmed = Confirm(ProfileMacroKind.Windows, _store.Path, _store.LegacyTriggers);
        _electronStore.LegacyMigrationConfirmed = Confirm(ProfileMacroKind.Electron, _electronStore.Path, _electronStore.LegacyTriggers);
        _systemStore.LegacyMigrationConfirmed = true;
    }
    public event Action? CatalogChanged;
    public WindowsMacroDefinition? FindDefinition(string id) => _store.Find(id);
    public async Task<WindowsMacroDefinition> SaveEditedAsync(WindowsMacroDefinition draft, WindowsMacroDefinition? baseline, CancellationToken token)
    {
        var copy = WindowsMacroStore.Clone(draft);
        if (WindowsPackageIdentity.Legacy(copy.Target)) {
            try {
                var live = await SubmitDriver((driver, t) => driver.ReadLegacyPackageTarget(copy.Target, t), token, 10000).ConfigureAwait(false);
                copy.Target = WindowsPackageIdentity.Migrate(copy.Target, live);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { MacroTrace.Warn("editor", "legacy-package.migration-skipped", "Could not read live identity; kept previous target.", error: ex); }
        }
        token.ThrowIfCancellationRequested();
        return SaveEdited(copy, baseline);
    }
    public WindowsMacroDefinition SaveEdited(WindowsMacroDefinition draft, WindowsMacroDefinition? baseline)
    {
        MacroTrace.Info("editor", "save.begin", "Saving Windows macro from editor.", MacroTrace.Definition(draft));
        var saved = _store.SaveEdited(draft, baseline); CatalogChanged?.Invoke();
        MacroTrace.Info("editor", "save.end", "Windows macro saved from editor."); return saved;
    }
    public void Save(WindowsMacroDefinition definition) { MacroTrace.Info("editor", "save.begin", "Windows makrosu kaydediliyor.", MacroTrace.Definition(definition)); _store.Save(definition); CatalogChanged?.Invoke(); MacroTrace.Info("editor", "save.end", "Windows makrosu kaydedildi."); }
    public void Save(AutomationMacroDefinition definition) {
        MacroTrace.Info("editor", "save.begin", "Otomasyon makrosu kaydediliyor.", MacroTrace.Definition(definition));
        AutomationMacroStore.Validate(definition);
        if (definition.Target.Technology == AutomationTechnology.Windows) _store.Save(AutomationMapping.ToWindows(definition));
        else if (definition.Target.Technology == AutomationTechnology.Electron) _electronStore.Save(definition);
        else if (definition.Target.Technology == AutomationTechnology.System) _systemStore.Save(definition);
        else throw new ArgumentOutOfRangeException(nameof(definition.Target.Technology));
        CatalogChanged?.Invoke();
    }
    public const string BuiltInTouchpadTestId = "builtin-touchpad-test";
    public const string BuiltInAppTogglePauseId = "builtin-app-toggle-pause";
    public const string BuiltInHybridGestureModeId = "builtin-hybrid-gesture-mode";
    public const string BuiltInClipboardModeId = "builtin-clipboard-mode";
    public static bool IsBuiltInProtected(string? id)
        => string.Equals(id, BuiltInTouchpadTestId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BuiltInAppTogglePauseId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BuiltInHybridGestureModeId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BuiltInClipboardModeId, StringComparison.OrdinalIgnoreCase);

    public static AutomationMacroDefinition CreateBuiltInTouchpadTestDefinition() => new()
    {
        Id = BuiltInTouchpadTestId,
        Name = "Touchpad Test",
        Target = new AutomationTarget(AutomationTechnology.System),
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        Steps = new()
        {
            new AutomationStep(
                WindowsStepKind.SystemCommand,
                null,
                new SystemCommandCall("overlay.show", new() { ["text"] = "Test", ["seconds"] = "2", ["size"] = "küçük", ["position"] = "sağ alt" }).ToJson())
            { Palette = true }
        }
    };

    public static AutomationMacroDefinition CreateBuiltInAppTogglePauseDefinition() => new()
    {
        Id = BuiltInAppTogglePauseId,
        Name = "Pause / Resume CustomTouchpad",
        Target = new AutomationTarget(AutomationTechnology.System),
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        Steps = new()
        {
            new AutomationStep(
                WindowsStepKind.SystemCommand,
                null,
                new SystemCommandCall("app.pauseMode", new() { ["action"] = "değiştir" }).ToJson())
            { Palette = true }
        }
    };

    public static AutomationMacroDefinition CreateBuiltInHybridGestureModeDefinition() => new()
    {
        Id = BuiltInHybridGestureModeId,
        Name = "Enter Gesture Mode",
        Target = new AutomationTarget(AutomationTechnology.System),
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        Steps = new()
        {
            new AutomationStep(
                WindowsStepKind.SystemCommand,
                null,
                new SystemCommandCall("app.gestureMode", new()).ToJson())
            { Palette = true }
        }
    };

    public static AutomationMacroDefinition CreateBuiltInClipboardModeDefinition() => new()
    {
        Id = BuiltInClipboardModeId,
        Name = "Clipboard Mode",
        Target = new AutomationTarget(AutomationTechnology.System),
        ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
        Steps = new()
        {
            new AutomationStep(
                WindowsStepKind.SystemCommand,
                null,
                new SystemCommandCall("clipboard.openLayer", new() { ["mode"] = "toggle" }).ToJson())
            { Palette = true }
        }
    };

    public void EnsureBuiltInTouchpadTestMacro()
    {
        bool changed = false;
        var existingTest = _systemStore.Definitions.FirstOrDefault(d => string.Equals(d.Id, BuiltInTouchpadTestId, StringComparison.OrdinalIgnoreCase));
        if (existingTest == null)
        {
            _systemStore.Save(CreateBuiltInTouchpadTestDefinition());
            changed = true;
        }
        else if (existingTest.Steps.Count == 1
            && SystemCommandCall.TryParse(existingTest.Steps[0].Text, out var existingCall, out _)
            && existingCall.Id == "overlay.show"
            && string.Equals(existingCall.Args.GetValueOrDefault("text"), "Touchpad aktif", StringComparison.Ordinal))
        {
            _systemStore.Save(CreateBuiltInTouchpadTestDefinition());
            changed = true;
        }
        if (!_systemStore.Definitions.Any(d => string.Equals(d.Id, BuiltInAppTogglePauseId, StringComparison.OrdinalIgnoreCase)))
        {
            _systemStore.Save(CreateBuiltInAppTogglePauseDefinition());
            changed = true;
        }
        if (!_systemStore.Definitions.Any(d => string.Equals(d.Id, BuiltInHybridGestureModeId, StringComparison.OrdinalIgnoreCase)))
        {
            _systemStore.Save(CreateBuiltInHybridGestureModeDefinition());
            changed = true;
        }
        if (!_systemStore.Definitions.Any(d => string.Equals(d.Id, BuiltInClipboardModeId, StringComparison.OrdinalIgnoreCase)))
        {
            _systemStore.Save(CreateBuiltInClipboardModeDefinition());
            changed = true;
        }
        if (changed) CatalogChanged?.Invoke();
    }

    public void Delete(AutomationTechnology technology, string id) {
        if (IsBuiltInProtected(id)) throw new InvalidOperationException("The built-in Touchpad Test macro cannot be deleted.");
        if (technology == AutomationTechnology.Windows) _store.Delete(id);
        else if (technology == AutomationTechnology.Electron) _electronStore.Delete(id);
        else if (technology == AutomationTechnology.System) _systemStore.Delete(id);
        else throw new ArgumentOutOfRangeException(nameof(technology));
        CatalogChanged?.Invoke();
    }
    public void Delete(string id) {
        if (IsBuiltInProtected(id)) throw new InvalidOperationException("The built-in Touchpad Test macro cannot be deleted.");
        _store.Delete(id); CatalogChanged?.Invoke();
    }

    public Task<WindowsElementInfo> InspectStepAsync(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token = default)
        => SubmitDriver((driver, t) => {
            var current = driver is IWindowsWindowDiscovery discovery ? discovery.ResolveWindow(target, t) : target;
            var action = WindowsDraft.SameTarget(current, target) ? step : step with { Element = step.Element with { RuntimeId = "", SelectedTabRuntimeIds = new() } };
            return driver.DescribeAction(current, action, t);
        }, token, 10000);

    public async Task<WindowsLocateResult> LocateAsync(WindowsMacroDefinition definition, int index, CancellationToken token = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return WindowsLocate.Failure(WindowsLocateStatus.Busy, "Busy: macro / Try / Locate is running.");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Task<WindowsLocateResult>? pending = null;
        WindowsLocateResult End(WindowsLocateResult result) {
            MacroTrace.Info("locate", "end", "Locate completed.", new { status = result.Status.ToString(), count = result.Count, elapsedMs = timer.ElapsedMilliseconds });
            return result;
        }
        try {
            var source = WindowsMacroStore.Clone(definition);
            var target = WindowsLocate.Target(source, index); var step = source.Steps[index];
            step = step with { Element = step.Element with { TabGuard = new(source.WindowScope,
                WindowsScopeRules.SameApplication(source.Target, target) ? source.ExtraWindows : Array.Empty<WindowsExtraWindow>()) } };
            MacroTrace.ProtectStep(step.Kind, step.Text);
            MacroTrace.Info("locate", "begin", "Locate started.", new { kind = step.Kind.ToString(), nameMatch = step.Element.NameMatch.ToString(), timeoutMs = 5000, providerConnectionMs = 650, providerTransactionMs = 900, selector = MacroTrace.Selector(step.Element) });
            if (WindowsNameRule.Error(step.Element) is { } error) return End(WindowsLocate.Failure(WindowsLocateStatus.Failed, error));
            using var limit = OperationToken(token, 5000);
            pending = SubmitDriver((driver, t) => {
                var current = driver is IWindowsWindowDiscovery discovery ? discovery.ResolveWindow(target, t) : target;
                var action = WindowsDraft.SameTarget(current, target) ? step : step with { Element = step.Element with { RuntimeId = "", SelectedTabRuntimeIds = new() } };
                return driver.Locate(current, action, t);
            }, limit.Token, 5000);
            return End(await pending.WaitAsync(limit.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { return End(WindowsLocate.Failure(WindowsLocateStatus.Cancelled, token.IsCancellationRequested ? "Locate cancelled." : WindowsUiaProperties.TimeoutMessage + "; 5-second search limit.")); }
        catch (WindowsObservationUnknownException ex) { return End(WindowsLocate.Failure(WindowsLocateStatus.Unknown, ex.Message)); }
        catch (Exception ex) { return End(WindowsLocate.Failure(WindowsLocateStatus.Failed, ex is ObjectDisposedException ? "Application is closing; Locate was not started." : WindowsUiaProperties.Timeout(ex) ? WindowsUiaProperties.TimeoutMessage + "; search could not complete." : ex.Message)); }
        finally {
            // A provider stuck inside a call still owns the single worker after the caller's deadline.
            if (pending is { IsCompleted: false }) _ = pending.ContinueWith(t => { _ = t.Exception; Volatile.Write(ref _busy, 0); }, TaskScheduler.Default);
            else Volatile.Write(ref _busy, 0);
        }
    }

    public Task<WindowsRunResult> RunAsync(WindowsMacroDefinition definition, CancellationToken cancellationToken = default)
        => RunWindowsAsync(definition, cancellationToken, bypassAdmissionGate: false);

    public Task<AutomationRunResult> RunAsync(AutomationMacroDefinition definition, CancellationToken cancellationToken = default)
        => RunCoreAsync(() => definition, cancellationToken, MacroTrace.Definition(definition), definition.Name);

    internal Task<WindowsRunResult> RunInteractiveAsync(WindowsMacroDefinition definition, CancellationToken cancellationToken = default)
        => RunWindowsAsync(definition, cancellationToken, bypassAdmissionGate: true);

    internal Task<AutomationRunResult> RunInteractiveAsync(AutomationMacroDefinition definition, CancellationToken cancellationToken = default)
        => RunCoreAsync(() => definition, cancellationToken, MacroTrace.Definition(definition), definition.Name, bypassAdmissionGate: true);

    private async Task<WindowsRunResult> RunWindowsAsync(WindowsMacroDefinition definition, CancellationToken cancellationToken, bool bypassAdmissionGate)
    {
        var result = await RunCoreAsync(() => {
            WindowsMacroStore.Validate(definition);
            return AutomationMapping.FromWindows(WindowsMacroStore.Clone(definition));
        }, cancellationToken, MacroTrace.Definition(definition), definition.Name, bypassAdmissionGate: bypassAdmissionGate).ConfigureAwait(false);
        return new(Enum.Parse<WindowsRunStatus>(result.Status.ToString()), result.Message,
            result.Steps.Select(s => new WindowsStepResult(s.Number, Enum.Parse<WindowsRunStatus>(s.Status.ToString()), s.Message) { Value = s.Value, Sent = s.Sent, Method = s.Method, AlreadySatisfied = s.AlreadySatisfied, IdentityMismatch = s.IdentityMismatch, Observation = s.Observation }).ToArray()) { IdentityMismatch = result.IdentityMismatch, Observation = result.Observation };
    }

    internal void SaveRescue(AutomationMacroDefinition source, WindowsExtraWindow? extra, bool suppress = false, WindowsWindowTarget? selected = null)
    {
        _store.UpdateRescue(AutomationMapping.ToWindows(source), extra, suppress, selected); CatalogChanged?.Invoke();
    }

    internal Task<AutomationRunResult> RunSelectedAsync(AutomationMacroDefinition definition, WindowsWindowTarget selected, Func<bool> gate, CancellationToken token)
        => RunCoreAsync(() => definition, token, MacroTrace.Definition(definition), definition.Name, selected, gate);

    internal static int ComputeRunDeadlineMs(IReadOnlyList<AutomationStep> steps, out string? budgetError)
    {
        budgetError = null;
        int runDeadline = 120000;
        foreach (var commandStep in steps) {
            if (commandStep.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(commandStep.Text, out var command, out _) && command.Id == "script.powershell")
                runDeadline = (int)Math.Min(int.MaxValue, (long)runDeadline + (int.TryParse(command.Args.GetValueOrDefault("timeoutSec"), out int seconds) ? seconds : 30) * 1000L + 5000);
        }

        var timeLimits = new Stack<(bool Skipped, int Seconds)>();
        foreach (var step in steps) {
            if (step.Kind == WindowsStepKind.TimeLimitBegin) {
                int sec = int.MaxValue;
                if (!step.Skip) {
                    try { sec = MacroTimeLimitSpec.Parse(step.Text).seconds; } catch { }
                }
                timeLimits.Push((step.Skip, sec));
                continue;
            }
            if (step.Kind == WindowsStepKind.TimeLimitEnd) {
                if (timeLimits.Count > 0) timeLimits.Pop();
                continue;
            }
            if (step.Skip || timeLimits.Any(t => t.Skipped)) continue;
            if (step.Kind == WindowsStepKind.Delay && MacroDelay.TryParseMilliseconds(step.Text, out int delayMs, out _)) {
                long effectiveDelayMs = delayMs;
                foreach (var tl in timeLimits)
                    if (!tl.Skipped && tl.Seconds < int.MaxValue)
                        effectiveDelayMs = Math.Min(effectiveDelayMs, tl.Seconds * 1000L);
                if (effectiveDelayMs > runDeadline) {
                    budgetError = $"Wait duration ({delayMs / 1000}s) exceeds the {runDeadline / 1000}s run budget; shorten the wait or wrap it in a time-limit group.";
                    break;
                }
            }
        }
        return runDeadline;
    }

    private async Task<AutomationRunResult> RunCoreAsync(Func<AutomationMacroDefinition> definitionFactory, CancellationToken cancellationToken, object? traceDefinition, string macroName,
        WindowsWindowTarget? selected = null, Func<bool>? extraGate = null, bool bypassAdmissionGate = false)
    {
        using var trace = MacroTrace.EnsureRun();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        MacroTrace.Info("run", "run.begin", "Macro request reached admission gate.", traceDefinition);
        AutomationRunResult Complete(AutomationRunResult result) {
            RunCompleted?.Invoke(macroName, result);
            MacroTrace.Info("run", "run.end", result.Message, new { status = result.Status.ToString(), stoppedStep = result.Steps.LastOrDefault()?.Number,
                stage = MacroTrace.CurrentStage, elapsedMs = watch.ElapsedMilliseconds });
            return result;
        }
        AutomationRunResult Result(AutomationStatus status, string message) {
            return Complete(new(status, message, Array.Empty<AutomationStepResult>()));
        }
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return Result(AutomationStatus.Busy, "Another macro is already running; new request was not sent.");
        try {
            var definition = definitionFactory();
            macroName = definition.Name;
            AutomationMacroStore.Validate(definition);
            if (!definition.IsReady) return Result(AutomationStatus.Unsupported, "Fix incomplete or unsupported steps. Draft can still be saved.");
            var copy = AutomationMapping.Copy(definition);
            if (definition.InheritedVariables != null) copy.InheritedVariables = new HashSet<string>(definition.InheritedVariables, StringComparer.Ordinal);
            int runDeadline = ComputeRunDeadlineMs(copy.Steps, out string? budgetError);
            if (budgetError != null) return Result(AutomationStatus.Failed, budgetError);
            using var linked = OperationToken(cancellationToken, runDeadline);
            linked.Token.ThrowIfCancellationRequested();
            bool Allowed() => (bypassAdmissionGate ? !Program.Exiting : _canRun()) && (extraGate?.Invoke() ?? true);
            if (!Allowed()) return Result(AutomationStatus.Cancelled, AdmissionDeniedReason?.Invoke() ?? AdmissionMessage(false, AltGrWindowPicker.IsAnyArmed));
            var driver = GetDriver(copy.Target);
            // Preserve Windows' original atomic MTA job: inspection cannot interleave between macro steps,
            // while async SystemCommand continuations keep dispatching UIA work back to the same MTA worker.
            if (copy.Target.Technology == AutomationTechnology.Windows)
            {
                lock (_sync) { _runActive = true; Monitor.PulseAll(_sync); }
                try
                {
                    if (selected != null)
                    {
                        await SubmitRunDriver((worker, token) => {
                            if (!Allowed()) throw new OperationCanceledException(token);
                            var live = worker.ReadWindowContext((IntPtr)selected.Handle, copy.Target.Windows!, token);
                            if (!live.Complete || !WindowsDraft.SameTarget(selected, live.Target) || selected.ClassName != live.Target.ClassName
                                || !WindowsScopeRules.SameApplication(copy.Target.Windows!, live.Target))
                                throw new WindowsOperationException("Selected window base identity changed; action was not sent.");
                            return true;
                        }, linked.Token, runDeadline).ConfigureAwait(false);
                    }
                    return Complete(await AutomationMacroRunner.ExecuteAsync(new WindowsAutomationDriver(this, useRunQueue: true),
                        copy, Allowed, Emit, linked.Token, selected, library: Library).ConfigureAwait(false));
                }
                finally
                {
                    lock (_sync) { _runActive = false; Monitor.PulseAll(_sync); }
                }
            }
            return Complete(await AutomationMacroRunner.ExecuteAsync(driver, copy, bypassAdmissionGate ? () => !Program.Exiting : _canRun, Emit, linked.Token, library: Library, interactiveTest: bypassAdmissionGate).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { return Result(AutomationStatus.Cancelled, "Macro cancelled before starting."); }
        catch (Exception ex) { MacroTrace.Error("run", "admission.fail", "Macro failed to start.", error: ex); return Result(AutomationStatus.Failed, "Macro failed to start: " + ex.Message); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private CancellationTokenSource OperationToken(CancellationToken token, int deadlineMs) {
        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var linked = CancellationTokenSource.CreateLinkedTokenSource(_epoch.Token, token); linked.CancelAfter(deadlineMs); return linked;
        }
    }
    private IAutomationDriver GetDriver(AutomationTarget target) {
        if (target is { Technology: AutomationTechnology.Windows, Windows: not null, Electron: null }) return _windowsDriver;
        if (target is { Technology: AutomationTechnology.System, Windows: null, Electron: null }) return _systemDriver;
        lock (_sync) {
            if (target is { Technology: AutomationTechnology.Electron, Windows: null, Electron: not null }
                && _electronDrivers.TryGetValue(target.Electron.BindingId, out var binding) && binding.Target == target) return binding.Driver;
        }
        throw new InvalidOperationException("Electron target was not explicitly attached in this session; re-select and attach the target.");
    }
    internal void RegisterDriverForTest(AutomationTarget target, IAutomationDriver driver) {
        lock (_sync) _electronDrivers.Add(target.Electron!.BindingId, (target, driver));
    }
    public async Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default) {
        using var limit = OperationToken(token, target.Technology == AutomationTechnology.Electron ? 12000 : 10000);
        return await GetDriver(target).InspectAsync(target, limit.Token).ConfigureAwait(false);
    }
    public async Task<AutomationInspection> InspectPointAsync(AutomationTarget target, System.Drawing.Point point, CancellationToken token = default) {
        using var limit = OperationToken(token, target.Technology == AutomationTechnology.Electron ? 12000 : 10000);
        return await GetDriver(target).InspectPointAsync(target, point, limit.Token).ConfigureAwait(false);
    }
    public async Task<CustomTouchpad.Electron.BrowserSession> AttachElectronAsync(Uri endpoint, CustomTouchpad.Electron.ProcessIdentity process,
        bool explicitUserConsent, CancellationToken token = default) {
        using var limit = OperationToken(token, 15000);
        var session = await CustomTouchpad.Electron.BrowserSession.AttachAsync(endpoint, process, explicitUserConsent, limit.Token).ConfigureAwait(false);
        return await TrackSessionAsync(session).ConfigureAwait(false);
    }
    public async Task<CustomTouchpad.Electron.BrowserSession> LaunchElectronAsync(string executable, string temporaryProfileRoot, CancellationToken token = default,
        bool retainTemporaryProfile = false, IReadOnlyDictionary<string, string>? environment = null) {
        using var limit = OperationToken(token, 70000);
        var session = await CustomTouchpad.Electron.BrowserSession.LaunchApplicationAsync(executable, temporaryProfileRoot, limit.Token,
            retainTemporaryProfile, environment).ConfigureAwait(false);
        return await TrackSessionAsync(session).ConfigureAwait(false);
    }
    private async Task<CustomTouchpad.Electron.BrowserSession> TrackSessionAsync(CustomTouchpad.Electron.BrowserSession session) {
        lock (_sync) { if (!_disposed && _sessions.Count < 8) { _sessions.Add(session); return session; } }
        await session.DisposeAsync().ConfigureAwait(false);
        throw new InvalidOperationException("Connection limit reached or service is closed.");
    }
    public async Task<AutomationTarget> BindElectronPageAsync(CustomTouchpad.Electron.BrowserSession session, string targetId, CancellationToken token = default) {
        lock (_sync) { if (!_sessions.Contains(session) || _disposed || _electronDrivers.Count >= 32) throw new InvalidOperationException("An active Electron connection owned by the service is required; up to 32 pages can be attached."); }
        using var limit = OperationToken(token, 10000);
        var adapter = await session.BindPageAsync(targetId, limit.Token).ConfigureAwait(false);
        var driver = new ElectronAutomationDriver(session, adapter);
        lock (_sync) { if (!_disposed && _electronDrivers.Count < 32) { _electronDrivers.Add(driver.Target.Electron!.BindingId, (driver.Target, driver)); return driver.Target; } }
        await driver.DisposeAsync().ConfigureAwait(false); throw new ObjectDisposedException(nameof(WindowsMacroService));
    }

    internal static bool IsMutation(WindowsStepKind kind) => kind is not (WindowsStepKind.WaitForText or WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.Delay or WindowsStepKind.Unsupported);
    private void EnsureAllowed(CancellationToken token)
    { token.ThrowIfCancellationRequested(); if (!_canRun()) throw new OperationCanceledException("Command mode closed.", token); }

    internal Task<T> SubmitDriver<T>(Func<IWindowsDriver, CancellationToken, T> action, CancellationToken token, int deadlineMs)
        => Submit(action, token, deadlineMs, runPriority: false);
    internal Task<T> SubmitRunDriver<T>(Func<IWindowsDriver, CancellationToken, T> action, CancellationToken token, int deadlineMs)
        => Submit(action, token, deadlineMs, runPriority: true);
    private Task<T> Submit<T>(Func<IWindowsDriver, CancellationToken, T> action, CancellationToken cancellationToken, int deadlineMs, bool runPriority = false)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            if (_disposed) return Task.FromException<T>(new ObjectDisposedException(nameof(WindowsMacroService)));
            if (!runPriority && _queue.Count >= 8)
                return Task.FromException<T>(new InvalidOperationException("Inspection queue is full; please wait a moment."));
            var linked = CancellationTokenSource.CreateLinkedTokenSource(_epoch.Token, cancellationToken); linked.CancelAfter(deadlineMs);
            var job = new Work(driver => {
                try {
                    linked.Token.ThrowIfCancellationRequested();
                    var result = action(driver, linked.Token);
                    if (linked.IsCancellationRequested) completion.TrySetCanceled();
                    else completion.TrySetResult(result);
                }
                catch (OperationCanceledException) { completion.TrySetCanceled(); }
                catch (Exception ex) { MacroTrace.Error("driver", MacroTrace.CurrentStage, "Worker task failed.", error: ex); completion.TrySetException(ex); }
                finally { linked.Dispose(); }
            }, () => { completion.TrySetCanceled(); linked.Dispose(); },
                error => { completion.TrySetException(error); linked.Dispose(); }, () => linked.IsCancellationRequested, MacroTrace.CurrentRunId, MacroTrace.CaptureContext());
            if (runPriority) _runQueue.Enqueue(job);
            else _queue.Enqueue(job);
            Monitor.PulseAll(_sync);
        }
        return completion.Task;
    }
    private void WorkerLoop()
    {
        IWindowsDriver? driver = null;
        try
        {
            while (true)
            {
                Work work;
                lock (_sync)
                {
                    while (true)
                    {
                        if (_runQueue.Count > 0) { work = _runQueue.Dequeue(); break; }
                        if (!_runActive && _queue.Count > 0) { work = _queue.Dequeue(); break; }
                        if (_disposed && _runQueue.Count == 0 && (_runActive || _queue.Count == 0)) return;
                        Monitor.Wait(_sync);
                    }
                }
                using var trace = MacroTrace.ResumeContext(work.TraceContext, work.RunId);
                if (work.Cancelled()) { work.Cancel(); continue; }
                try { driver ??= _factory(); }
                catch (Exception ex) { MacroTrace.Error("driver", "initialize", "Windows driver failed to initialize.", error: ex); work.Fail(ex); Emit("Windows access failed to start: " + ex.Message); continue; }
                work.Execute(driver);
            }
        }
        finally { try { driver?.Dispose(); } catch (Exception ex) { Emit("Error closing Windows access: " + ex.Message); } }
    }
    public void CancelPending()
    {
        CancellationTokenSource previous;
        var cancelled = new List<Work>();
        lock (_sync)
        {
            if (_disposed) return;
            previous = _epoch; _epoch = new();
            while (_runQueue.Count > 0) cancelled.Add(_runQueue.Dequeue());
            while (_queue.Count > 0) cancelled.Add(_queue.Dequeue());
            Monitor.PulseAll(_sync);
        }
        foreach (var pending in cancelled) pending.Cancel();
        previous.Cancel(); previous.Dispose();
    }
    public void Dispose()
    {
        CancellationTokenSource previous;
        var cancelled = new List<Work>();
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true; previous = _epoch;
            while (_runQueue.Count > 0) cancelled.Add(_runQueue.Dequeue());
            while (_queue.Count > 0) cancelled.Add(_queue.Dequeue());
            Monitor.PulseAll(_sync);
        }
        foreach (var pending in cancelled) pending.Cancel();
        previous.Cancel();
        _cleanupTask = Task.Run(CleanupElectronAsync);
        if (Thread.CurrentThread != _worker) _worker.Join(100);
        // An unresponsive out-of-process provider must never block application shutdown.
    }
    public async Task CleanupElectronAsync() {
        (AutomationTarget Target, IAutomationDriver Driver)[] drivers; CustomTouchpad.Electron.BrowserSession[] sessions;
        lock (_sync) { drivers = _electronDrivers.Values.ToArray(); _electronDrivers.Clear(); sessions = _sessions.ToArray(); _sessions.Clear(); }
        foreach (var item in drivers) if (item.Driver is IAsyncDisposable disposable) {
            try { await disposable.DisposeAsync().ConfigureAwait(false); } catch (Exception ex) { Emit("Error closing Electron access: " + ex.Message); }
        }
        foreach (var session in sessions) { try { await session.DisposeAsync().ConfigureAwait(false); } catch (Exception ex) { Emit("Error closing Electron connection: " + ex.Message); } }
    }
    public async ValueTask DisposeAsync() { Dispose(); await _cleanupTask.ConfigureAwait(false); }
    private void Emit(string message) { try { Notice?.Invoke(message); } catch { } }
    private static WindowsRunResult Result(WindowsRunStatus status, string message) => new(status, message, Array.Empty<WindowsStepResult>());
}
