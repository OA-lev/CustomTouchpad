using System.Drawing;
using E = CustomTouchpad.Electron;

namespace CustomTouchpad;

// Every callback is submitted to WindowsMacroService's original single MTA worker, including construction/disposal.
internal sealed class WindowsAutomationDriver : IAutomationDriver, IAutomationWindowTransitions, IAutomationWindowDiscovery, IAutomationConditionObservation, IAutomationPageReadiness
{
    private readonly WindowsMacroService _service;
    private readonly IWindowsDriver? _workerDriver;
    private readonly bool _useRunQueue;
    internal WindowsAutomationDriver(WindowsMacroService service, IWindowsDriver? workerDriver = null, bool useRunQueue = false) { _service = service; _workerDriver = workerDriver; _useRunQueue = useRunQueue; }
    private Task<T> Submit<T>(Func<IWindowsDriver, CancellationToken, T> action, CancellationToken token, int deadlineMs)
        => _useRunQueue ? _service.SubmitRunDriver(action, token, deadlineMs) : _service.SubmitDriver(action, token, deadlineMs);
    internal Action<WindowsWindowTarget, CancellationToken>? PreparePackageWindow { get; private set; }
    internal IDisposable PrepareWindows(Action<WindowsWindowTarget, CancellationToken> prepare)
    {
        var previous = PreparePackageWindow; PreparePackageWindow = prepare;
        return new PreparationScope(() => PreparePackageWindow = previous);
    }
    private sealed class PreparationScope(Action restore) : IDisposable { public void Dispose() => restore(); }
    private T WithPreparation<T>(IWindowsDriver driver, Func<T> action)
    {
        if (driver is not WindowsUiaDriver uia) return action();
        var previous = uia.PreparePackageWindow; uia.PreparePackageWindow = PreparePackageWindow;
        try { return action(); } finally { uia.PreparePackageWindow = previous; }
    }
    private WindowsWindowTarget ResolveWithLaunch(IWindowsDriver driver, WindowsWindowTarget recorded, WindowsLaunchSession launch,
        Func<CancellationToken, bool, WindowsWindowTarget> rediscover, CancellationToken token)
        => launch.Resolve(recorded, rediscover, _service.ProcessLauncher, token,
            driver is IWindowsPackageDiscovery package && WindowsPackageIdentity.Id(recorded) != null
                ? t => package.PackageInventory(recorded, t) : null,
            driver is IWindowsPackageDiscovery native ? native.CapturePackageWindows : null,
            driver is IWindowsPackageDiscovery visibility ? visibility.PackageFrameVisible : null,
            driver is WindowsUiaDriver uia ? (target, t) => uia.LaunchReady(target, launch.FirstSelector(recorded), t) : null,
            driver is WindowsUiaDriver desktop && WindowsPackageIdentity.Id(recorded) == null ? desktop.CaptureDesktopVisibility : null);
    public AutomationTechnology Technology => AutomationTechnology.Windows;
    public IReadOnlyList<WindowsStepKind> Capabilities { get; } = Array.AsReadOnly(Enum.GetValues<WindowsStepKind>().Where(k => k is not (WindowsStepKind.Unsupported or WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog)).ToArray());
    private static WindowsWindowTarget Require(AutomationTarget target) => target is { Technology: AutomationTechnology.Windows, Windows: not null, Electron: null }
        ? target.Windows : throw new InvalidOperationException("Windows sürücüsüne başka teknoloji gönderilemez.");
    private static AutomationInspection Map(WindowsInspection inspection) => new(AutomationMapping.Target(inspection.Target), inspection.Elements.Select(Map).ToArray(), inspection.Notice) {
        PointElement = inspection.PointElement == null ? null : Map(inspection.PointElement) };
    private static AutomationElementInfo Map(WindowsElementInfo e) => new(AutomationMapping.Selector(e.Selector), e.Name, e.Actions.ToArray(), false,
        e.IsEnabled, !e.Bounds.IsEmpty, e.Bounds.X, e.Bounds.Y, e.Bounds.Width, e.Bounds.Height);
    public async Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default)
        => Map(await _service.RefreshAsync(Require(target), token).ConfigureAwait(false));
    public async Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default)
    {
        var expected = Require(target);
        return Map(await Submit((driver, t) => {
            var current = driver.VerifyTargetForFocus(expected, t);
            if (!WindowsDraft.SameTarget(expected, current)) throw new WindowsOperationException("Bağlı pencere kimliği değişti.");
            var picked = driver.InspectPoint((IntPtr)expected.Handle, point, t);
            if (!WindowsDraft.SameTarget(expected, picked.Target)) throw new WindowsOperationException("Nokta başka pencereye ait.");
            return picked;
        }, token, 10000).ConfigureAwait(false));
    }
    public Task<bool?> ElementVisible(AutomationTarget target, AutomationStep step, CancellationToken token) {
        bool? Read(IWindowsDriver driver, CancellationToken t) => driver is WindowsUiaDriver uia && step.Element?.Windows is { } selector ? uia.ObserveVisible(Require(target), selector with { TabGuard = step.TabGuard }, t) : null;
        return _workerDriver != null ? Task.FromResult(Read(_workerDriver, token)) : Submit(Read, token, 1000);
    }
    public Task<bool?> ElementEnabled(AutomationTarget target, AutomationStep step, CancellationToken token) {
        bool? Read(IWindowsDriver driver, CancellationToken t) => driver is WindowsUiaDriver uia && step.Element?.Windows is { } selector ? uia.ObserveEnabled(Require(target), selector with { TabGuard = step.TabGuard }, t) : null;
        return _workerDriver != null ? Task.FromResult(Read(_workerDriver, token)) : Submit(Read, token, 1000);
    }
    public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default)
    {
        var window = Require(target);
        if (step.Element is not { Technology: AutomationTechnology.Windows, Windows: not null, Electron: null } || step.After != null)
            return new AutomationActionResult(AutomationStatus.Unsupported, "Windows seçicisi veya sonuç koşulu desteklenmiyor.");
        if (step.Kind == WindowsStepKind.Delay && _workerDriver == null)
        {
            if (!MacroDelay.TryParseMilliseconds(step.Text, out int ms, out string delayError))
                throw new WindowsOperationException(delayError);
            await MacroDelay.WaitAsync(ms, token).ConfigureAwait(false);
            return new AutomationActionResult(AutomationStatus.Verified, "Bekleme tamamlandı.");
        }
        var action = new WindowsMacroStep(step.Kind, step.Element.Windows with { TabGuard = step.TabGuard }, step.Text) { Visual = step.Visual == null ? null : step.Visual with { Anchor = step.Element.Windows with { TabGuard = step.TabGuard } }, TimeoutMs = step.TimeoutMs, Method = step.Method };
        AutomationActionResult Execute(IWindowsDriver driver, CancellationToken t) {
            try {
                var result = driver.Execute(window, action, t);
                return new AutomationActionResult(result.Verified ? AutomationStatus.Verified : result.Uncertain ? AutomationStatus.Uncertain : AutomationStatus.Dispatched,
                    result.Message, result.Sent) { Value = result.Value, Method = result.Method, AlreadySatisfied = result.AlreadySatisfied };
            }
            catch (WindowsOperationException) { throw; }
            catch (Exception ex) {
                // Preserve the original service's conservative in-flight rule, including provider cancellation.
                throw new WindowsOperationException(ex.Message, WindowsMacroService.IsMutation(step.Kind), ex);
            }
        }
        return _workerDriver != null ? Execute(_workerDriver, token) : await Submit(Execute, token, 120000).ConfigureAwait(false);
    }
    public async Task<AutomationActionResult> BringToFrontAsync(AutomationTarget target, CancellationToken token = default)
    {
        var expected = Require(target);
        AutomationActionResult Focus(IWindowsDriver driver, CancellationToken t) {
            var current = driver.VerifyTargetForFocus(expected, t);
            if (!WindowsDraft.SameTarget(expected, current)) throw new WindowsOperationException("Bağlı pencere kimliği değişti; öne getirilmedi.");
            return FocusNative((IntPtr)expected.Handle, t);
        }
        return _workerDriver != null ? Focus(_workerDriver, token) : await Submit(Focus, token, 10000).ConfigureAwait(false);
    }
    public Task<IReadOnlySet<long>> CaptureWindowsAsync(CancellationToken token)
    {
        IReadOnlySet<long> Capture(IWindowsDriver driver, CancellationToken t) => driver is IWindowsWindowTransitions windows
            ? windows.CaptureWindows(t) : throw new WindowsOperationException("Bu sürücü yeni pencere geçişini desteklemiyor.");
        return _workerDriver != null ? Task.FromResult(Capture(_workerDriver, token)) : Submit(Capture, token, 10000);
    }
    public async Task<AutomationTarget> WaitForNewWindowAsync(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded, CancellationToken token)
    {
        WindowsWindowTarget Wait(IWindowsDriver driver, CancellationToken t) => driver is IWindowsWindowTransitions windows
            ? windows.WaitForNewWindow(expected, title, excluded, t) : throw new WindowsOperationException("Bu sürücü yeni pencere geçişini desteklemiyor.");
        var found = _workerDriver != null ? Wait(_workerDriver, token) : await Submit(Wait, token, 30000).ConfigureAwait(false);
        if (!WindowsWindowFlow.SameApplication(expected, found) || found.Title != title
            || !WindowsSelectorMatching.ClassMatches(expected.ClassName, found.ClassName) || excluded.Contains(found.Handle))
            throw new WindowsOperationException("Yeni pencere tarifi doğrulanmadı; hedef değiştirilmedi.");
        return AutomationMapping.Target(found);
    }
    public async Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, CancellationToken token)
    {
        WindowsWindowTarget Resolve(IWindowsDriver driver, CancellationToken t) => driver is IWindowsWindowDiscovery discovery
            ? WithPreparation(driver, () => discovery.ResolveWindow(recorded, t)) : recorded; // Existing injected drivers retain their exact-target contract.
        var found = _workerDriver != null ? Resolve(_workerDriver, token) : await Submit(Resolve, token, 30000).ConfigureAwait(false);
        return AutomationMapping.Target(found);
    }
    public async Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, WindowsLaunchSession launch, CancellationToken token)
    {
        WindowsWindowTarget Resolve(IWindowsDriver driver, CancellationToken t) => driver is IWindowsWindowDiscovery discovery
            ? WithPreparation(driver, () => ResolveWithLaunch(driver, recorded, launch, (ct, strict) => discovery.ResolveWindow(recorded, ct, strict), t))
            : recorded;
        var found = _workerDriver != null ? Resolve(_workerDriver, token)
            : await Submit(Resolve, token, 75000).ConfigureAwait(false);
        return AutomationMapping.Target(found);
    }
    public async Task<AutomationTarget> ResolveWindowAsync(WindowsWindowTarget recorded, WindowsWindowSelection selection, WindowsLaunchSession? launch, CancellationToken token)
    {
        WindowsWindowTarget Resolve(IWindowsDriver driver, CancellationToken t) {
            if (driver is not IWindowsWindowDiscovery discovery) return recorded;
            WindowsWindowTarget Discover(CancellationToken ct, bool strict) => selection.Scope == WindowsWindowScope.CurrentDocument
                ? discovery.ResolveCurrentWindow(recorded, ct, strict) : discovery.ResolveWindow(recorded, selection, ct, strict);
            return WithPreparation(driver, () => launch == null ? Discover(t, false)
                : ResolveWithLaunch(driver, recorded, launch, Discover, t));
        }
        var found = _workerDriver != null ? Resolve(_workerDriver, token) : await Submit(Resolve, token, 75000).ConfigureAwait(false);
        return AutomationMapping.Target(found);
    }
    public bool SupportsAdaptiveWait(AutomationTarget target)
        => _workerDriver == null && target.Technology == AutomationTechnology.Windows && WebReadinessProbe.IsChromiumApp(target.Windows);
    public Task<bool> WaitForPageReadyAsync(AutomationTarget target, CancellationToken token)
    {
        if (!SupportsAdaptiveWait(target)) return Task.FromResult(false);
        var expected = Require(target);
        return Submit((d, t) => d.WaitForPageReady(expected, t), token, 12000);
    }
    private static AutomationActionResult FocusNative(IntPtr window, CancellationToken token)
    {
        if (IsIconic(window)) ShowWindow(window, 9);
        IntPtr fg = Win32SharedNative.GetForegroundWindow(); uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _); uint self = Win32SharedNative.GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != self && AttachThreadInput(self, fgThread, true);
        try { BringWindowToTop(window); SetForegroundWindow(window); } finally { if (attached) AttachThreadInput(self, fgThread, false); }
        for (int i = 0; i < 20; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Win32SharedNative.GetAncestor(Win32SharedNative.GetForegroundWindow(), 2) == window)
                return new AutomationActionResult(AutomationStatus.Verified, "Hedef pencere öne getirildi ve doğrulandı.");
            Thread.Sleep(25);
        }
        return new AutomationActionResult(AutomationStatus.Failed, "Windows hedef pencereyi öne almayı reddetti; hiçbir adım gönderilmedi.");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
}

internal sealed class ElectronAutomationDriver : IAutomationDriver, IAsyncDisposable
{
    private readonly E.ElectronAdapter _adapter;
    internal AutomationTarget Target { get; }
    internal ElectronAutomationDriver(E.BrowserSession session, E.ElectronAdapter adapter)
    {
        _adapter = adapter;
        Target = new(AutomationTechnology.Electron, Electron: new(session.Identity.Process, session.Endpoint, adapter.Page, Guid.NewGuid().ToString("N")));
    }
    public AutomationTechnology Technology => AutomationTechnology.Electron;
    public IReadOnlyList<WindowsStepKind> Capabilities { get; } = Array.AsReadOnly(Enum.GetValues<E.StepKind>()
        .Where(k => k != E.StepKind.Unsupported).Select(k => Enum.Parse<WindowsStepKind>(k.ToString())).ToArray());
    private void Require(AutomationTarget target)
    {
        if (target.Technology != Technology || target.Windows != null || target.Electron != Target.Electron)
            throw new InvalidOperationException("Electron canlı bağı değişti; hedefi açıkça yeniden bağlayın.");
    }
    private AutomationElementInfo Map(E.ElementInfo e) => new(new(Technology, Electron: e.Selector), e.Selector.Name,
        e.Actions.Where(a => Enum.TryParse<WindowsStepKind>(a, out var kind) && Capabilities.Contains(kind))
            .Select(Enum.Parse<WindowsStepKind>).Distinct().ToArray(), e.Ambiguous, e.Enabled, e.Visible, e.X, e.Y, e.Width, e.Height);
    public async Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default)
    {
        Require(target); var result = await _adapter.InspectAsync(token).ConfigureAwait(false);
        return new(Target, result.Elements.Select(Map).ToArray(), result.Notice);
    }
    public async Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default)
    {
        Require(target); var element = Map(await _adapter.InspectPointAsync(point.X, point.Y, token).ConfigureAwait(false));
        return new(Target, new[] { element }, "Electron • görünüm alanı CSS koordinatı") { PointElement = element };
    }
    public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default)
    {
        Require(target);
        if (!Capabilities.Contains(step.Kind) || !AutomationMapping.IsPageStep(step.Kind) && step.Element is not { Technology: AutomationTechnology.Electron, Electron: not null, Windows: null })
            return new(AutomationStatus.Unsupported, "Electron bu adımı veya seçiciyi desteklemiyor.");
        if (step.After is { Element: not { Technology: AutomationTechnology.Electron, Electron: not null, Windows: null } })
            return new(AutomationStatus.Unsupported, "Electron sonuç koşulunun teknolojisi geçersiz.");
        var request = new E.MacroStep(Enum.Parse<E.StepKind>(step.Kind.ToString()), step.Element?.Electron, step.Text, step.TimeoutMs) {
            After = step.After == null ? null : new E.Postcondition(step.After.Element.Electron!, step.After.Text) };
        var result = await _adapter.RunAsync(new[] { request }, token).ConfigureAwait(false);
        var last = result.Steps.LastOrDefault();
        // The step's own message carries the detail (dialog text, no-change, hidden element); the macro-level text is generic.
        return new(AutomationMapping.Status(result.Status), last?.Message ?? result.Message, last?.Sent ?? false);
    }
    public ValueTask DisposeAsync() => _adapter.DisposeAsync();
}

internal sealed class SystemAutomationDriver : IAutomationDriver
{
    public AutomationTechnology Technology => AutomationTechnology.System;
    public IReadOnlyList<WindowsStepKind> Capabilities { get; } = new[] { WindowsStepKind.SystemCommand, WindowsStepKind.Delay };

    public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default)
        => Task.FromResult(new AutomationInspection(target, Array.Empty<AutomationElementInfo>(), "Sistem makrolarında incelenecek öğe yoktur."));

    public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default)
        => InspectAsync(target, token);

    public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default)
    {
        MacroTrace.ProtectStep(step.Kind, step.Text); MacroTrace.Stage("system-command");
        MacroTrace.Info("driver", "system.begin", "Sistem adımı başladı.", new { kind = step.Kind.ToString(), text = new { len = step.Text.Length } });
        if (target.Technology != AutomationTechnology.System)
            return new AutomationActionResult(AutomationStatus.Unsupported, "Sistem sürücüsü yalnız System hedeflerini çalıştırabilir.");

        if (step.Kind == WindowsStepKind.Delay)
        {
            if (!MacroDelay.TryParseMilliseconds(step.Text, out int ms, out string err))
                return new AutomationActionResult(AutomationStatus.Unsupported, err);

            await MacroDelay.WaitAsync(ms, token).ConfigureAwait(false);
            return new AutomationActionResult(AutomationStatus.Verified, $"{ms} ms beklendi.");
        }

        if (step.Kind == WindowsStepKind.SystemCommand)
        {
            if (!SystemCommandCall.TryParse(step.Text, out var call, out string error))
                return new AutomationActionResult(AutomationStatus.Unsupported, error);

            MacroTrace.Info("driver", "system.command", "Sistem sağlayıcısına çağrı yapılıyor.", new { commandId = call.Id });
            var result = await SystemCommandRegistry.ExecuteAsync(call, token).ConfigureAwait(false);
            MacroTrace.Write("driver", "system.end", result.Status is AutomationStatus.Verified or AutomationStatus.Dispatched ? TraceLevel.Info : TraceLevel.Warn,
                result.Message, new { status = result.Status.ToString(), result.Sent });
            return result;
        }

        return new AutomationActionResult(AutomationStatus.Unsupported, "Sistem sürücüsü bu adım türünü desteklemiyor.");
    }
}
