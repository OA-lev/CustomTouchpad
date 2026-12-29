using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

// Only this boundary may start a process. Verification replaces it with a fake.
internal interface IProcessLauncher
{
    int Start(ProcessStartInfo start);
    long ForegroundWindow { get; }
}

internal sealed class WindowsProcessLauncher : IProcessLauncher
{
    public int Start(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Süreç oluşturulamadı.");
        return process.Id; // Dispose releases our handle; never terminate the user's process.
    }
    public long ForegroundWindow => Win32SharedNative.GetForegroundWindow().ToInt64();
}

internal static class WindowsLaunchOptions
{
    internal static bool UnsupportedTarget(WindowsWindowTarget target) => WindowsPackageIdentity.Legacy(target);
    internal static ProcessStartInfo StartInfo(WindowsWindowTarget target, string arguments)
    {
        if (UnsupportedTarget(target)) throw new WindowsOperationException(WindowsPackageIdentity.LegacyMessage);
        if (WindowsPackageIdentity.Id(target) is { } id) {
            var start = new ProcessStartInfo { FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), UseShellExecute = false };
            start.ArgumentList.Add("shell:AppsFolder\\" + id);
            return start;
        }
        string exe = Executable(target);
        return new ProcessStartInfo { FileName = exe, Arguments = arguments, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
    }
    internal static void Validate(string arguments, int timeout)
    {
        if (arguments == null || arguments.Length > 32767 || arguments.Contains('\0') || timeout is < 2000 or > 60000)
            throw new InvalidDataException("Başlatma bağımsız değişkenleri veya bekleme süresi geçersiz (2–60 sn).");
    }

    internal static string Executable(WindowsWindowTarget target)
    {
        string original = target.ExecutablePath;
        if (!Path.IsPathFullyQualified(original) || !Path.GetExtension(original).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new WindowsOperationException("Başlatma hedefi tam bir exe yolu olmalı.");
        if (File.Exists(original)) return original;
        string folder = Path.GetDirectoryName(original)!;
        string leaf = Path.GetFileName(folder);
        if (WindowsWindowDiscovery.TryParseSquirrelAppFolder(leaf, out _)) {
            string root = target.Rediscovery.InstallationRoot;
            if (Directory.Exists(root)) {
                // The same immediate app-version layout as rediscovery. No PATH, shell, URI or recursive guessing.
                var choices = Directory.EnumerateDirectories(root, "app-*", SearchOption.TopDirectoryOnly)
                    .Select(p => new { Path = p, Version = WindowsWindowDiscovery.TryParseSquirrelAppFolder(Path.GetFileName(p), out var v) ? v : null })
                    .Where(p => p.Version != null).OrderByDescending(p => p.Version).ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase);
                if (choices.FirstOrDefault() is { } choice) {
                    string exe = Path.Combine(choice.Path, Path.GetFileName(original));
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        throw new WindowsOperationException($"{Path.GetFileName(original)} bulunamadı: {original}");
    }
}

// The same read-only boundary is implemented by the native driver and headless fixtures.
internal sealed record WindowsLaunchFrame(WindowsWindowTarget Target, bool Visible);

internal interface IWindowsPackageDiscovery
{
    IReadOnlyList<WindowsWindowTarget> PackageInventory(WindowsWindowTarget recorded, CancellationToken token);
    IReadOnlyDictionary<long, WindowsLaunchFrame?> CapturePackageWindows(CancellationToken token);
    bool PackageFrameVisible(long handle) => false;
}

// One instance belongs to an entire run, including all application sections. Waiting stays synchronous on the MTA.
internal sealed class WindowsLaunchSession(AutomationMacroDefinition definition, Func<bool> canRun)
{
    private bool _attempted;
    internal bool Started { get; private set; }
    internal WindowsElementSelector? FirstSelector(WindowsWindowTarget target)
    {
        var current = definition.Target.Windows;
        foreach (var step in definition.Steps) {
            if (step.WindowSection) { current = step.NewWindow; continue; }
            if (current != null && WindowsScopeRules.SameApplication(current, target) && step.Element?.Windows is { } selector)
                return selector with { RuntimeId = "", SelectedTabRuntimeIds = new(), TabGuard = new(definition.WindowScope, definition.ExtraWindows) };
        }
        return null;
    }
    internal Action? SuspendStepDeadline { get; set; }
    internal Action? RestartStepDeadline { get; set; }
    private void CheckRun(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!canRun()) throw new OperationCanceledException("Komut modu kapandı.", token);
    }

    internal WindowsWindowTarget Resolve(WindowsWindowTarget recorded,
        Func<CancellationToken, bool, WindowsWindowTarget> rediscover, IProcessLauncher launcher, CancellationToken token,
        Func<CancellationToken, IReadOnlyList<WindowsWindowTarget>>? packageInventory = null,
        Func<CancellationToken, IReadOnlyDictionary<long, WindowsLaunchFrame?>>? captureWindows = null,
        Func<long, bool>? frameVisible = null, Func<WindowsWindowTarget, CancellationToken, bool>? desktopReady = null,
        Func<CancellationToken, IReadOnlyDictionary<long, bool>>? desktopVisibility = null)
    {
        try { return rediscover(token, false); }
        catch (WindowsOperationException ex) when (ex.NoWindowCandidates && definition.LaunchIfNotRunning
            && !_attempted && !WindowsLaunchOptions.UnsupportedTarget(recorded)) { }

        CheckRun(token);
        var before = new HashSet<long>();
        IReadOnlyDictionary<long, bool>? beforeVisible = null;
        IReadOnlyDictionary<long, WindowsLaunchFrame?> beforeFrames = new Dictionary<long, WindowsLaunchFrame?>();
        void VerifyAbsent(CancellationToken t)
        {
            if (packageInventory == null) return;
            var observed = packageInventory(t);
            before.UnionWith(observed.Select(w => w.Handle));
            WindowsPackageIdentity.RequireKnownInventory(recorded, observed);
            if (WindowsPackageIdentity.Present(recorded, observed)) {
                MacroTrace.Warn("window", "launch.preexisting", "Başlatma yolu hatası: aynı AUMID için canlı pencere zaten var; ikinci örnek açılmadı.",
                    new { aumid = WindowsPackageIdentity.Id(recorded), windows = observed.Where(w => WindowsPackageIdentity.Id(w) == WindowsPackageIdentity.Id(recorded)).Select(w => w.Handle).ToArray() });
                throw new WindowsOperationException("Aynı paketin canlı penceresi zaten açık; yeni örnek başlatılmadı ve gönderim yapılmadı.");
            }
        }
        VerifyAbsent(token);
        SuspendStepDeadline?.Invoke(); // A launch gets its own budget; it must not consume the action's budget.
        _attempted = true;
        var watch = Stopwatch.StartNew();
        string exe = recorded.ExecutablePath, result = "failed";
        int? pid = null;
        string? waitingStage = null; long stageStart = 0;
        long foreground = launcher.ForegroundWindow;
        MacroTrace.Stage("launch");
        MacroTrace.Info("window", "launch.begin", "Uygulama bir kez başlatılacak; uygulama kendisini öne alabilir.",
            new { exe, argumentsLength = definition.LaunchArguments.Length, timeoutMs = definition.LaunchTimeoutMs });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(definition.LaunchTimeoutMs);
        try {
            var start = WindowsLaunchOptions.StartInfo(recorded, definition.LaunchArguments);
            exe = start.FileName;
            CheckRun(limit.Token);
            // Keep attachment and visibility evidence for reused shell frames, including unidentified ones.
            if (captureWindows != null) {
                beforeFrames = captureWindows(limit.Token);
                before.UnionWith(beforeFrames.Keys);
            }
            beforeVisible = desktopVisibility?.Invoke(limit.Token);
            VerifyAbsent(limit.Token); // Repeat immediately before the only process-start boundary.
            if (beforeFrames.Values.Any(f => f is { Visible: true } && f.Target.HostedContent != null
                && WindowsPackageIdentity.Id(f.Target) == WindowsPackageIdentity.Id(recorded)))
                throw new WindowsOperationException("Aynı paketin içerikli penceresi zaten açık; yeni örnek başlatılmadı ve gönderim yapılmadı.");
            CheckRun(limit.Token);
            try {
                pid = launcher.Start(start);
                Started = true;
            }
            catch (Exception ex) {
                // Process/OS exception text may echo Arguments. Never attach it to a trace or public exception.
                throw new WindowsOperationException($"{Path.GetFileName(exe)} başlatılamadı ({ex.GetType().Name}); tekrar denenmedi.");
            }
            if (packageInventory != null && WindowsPackageIdentity.Id(recorded) is { } aumid) {
                long? waitingFrame = null; bool? waitingExisted = null;
                void Stage(string stage, WindowsWindowTarget? frame = null) {
                    long? handle = frame?.Handle;
                    bool? existed = handle is { } h ? before.Contains(h) : null;
                    if (stage == waitingStage && handle == waitingFrame && existed == waitingExisted) return;
                    waitingFrame = handle; waitingExisted = existed;
                    MacroTrace.Info("window", "launch.wait", "Başlatılan paket penceresinin hazır olması bekleniyor.",
                        new { aumid, hwnd = handle, existedBefore = existed, stage, previousStage = waitingStage, previousStageMs = watch.ElapsedMilliseconds - stageStart, elapsedMs = watch.ElapsedMilliseconds });
                    waitingStage = stage; stageStart = watch.ElapsedMilliseconds;
                }
                IReadOnlyList<WindowsWindowTarget>? Observe() {
                    try { return packageInventory(limit.Token); }
                    catch (Exception ex) when (ex is WindowsOperationException or WindowsObservationUnknownException) {
                        Stage("identity"); return null;
                    }
                }
                WindowsWindowTarget? Ready(IReadOnlyList<WindowsWindowTarget> observed) {
                    bool Eligible(WindowsWindowTarget w) {
                        if (!before.Contains(w.Handle)) return true;
                        if (!beforeFrames.TryGetValue(w.Handle, out var old) || old == null) return false;
                        // A previously detached content root is postlaunch evidence even on an old HWND.
                        return old.Target.HostedContent == null
                            || w.HostedContent != old.Target.HostedContent
                            || !old.Visible && frameVisible?.Invoke(w.Handle) == true;
                    }
                    var frames = observed.Where(w => WindowsPackageIdentity.Id(w) == aumid
                        && WindowsSelectorMatching.ClassMatches(recorded.ClassName, w.ClassName)).GroupBy(w => w.Handle).Select(g => g.Single()).ToArray();
                    if (frames.Length > 1)
                        throw new WindowsOperationException("Uygulama açıldı ama aynı AUMID için birden çok yeni pencere oluştu; gönderim yapılmadı.");
                    try { WindowsPackageIdentity.RequireKnownInventory(recorded, observed); }
                    catch (WindowsObservationUnknownException) { Stage("identity"); return null; }
                    if (frames.Length == 0 || !Eligible(frames[0])) { Stage("frame", frames.FirstOrDefault()); return null; }
                    var frame = frames[0];
                    if (recorded.HostedContent != null || recorded.ClassName == "ApplicationFrameWindow") {
                        if (frame.HostedContent is not { } content) { Stage("hosted-content", frame); return null; }
                        if (content.ApplicationIdentity != aumid || !WindowsScopeRules.SameApplication(recorded, frame))
                            throw new WindowsOperationException("Uygulama açıldı ama gömülü içerik kimliği veya sınıfı eşleşmedi; gönderim yapılmadı.");
                    }
                    return frame;
                }
                while (true) {
                    CheckRun(limit.Token);
                    var observed = Observe();
                    var found = observed == null ? null : Ready(observed);
                    if (found != null) {
                        // A complete second inventory rechecks uniqueness and the bound content session.
                        var checkedInventory = Observe();
                        var again = checkedInventory == null ? null : Ready(checkedInventory);
                        if (again != null && WindowsDraft.SameTarget(found, again)) {
                            CheckRun(limit.Token); Stage("ready", again); result = "resolved"; return again;
                        }
                        Stage("revalidate");
                    }
                    if (limit.Token.WaitHandle.WaitOne(100)) limit.Token.ThrowIfCancellationRequested();
                }
            }
            while (true) {
                CheckRun(limit.Token);
                try {
                    var found = rediscover(limit.Token, true);
                    CheckRun(limit.Token);
                    bool newWindow = beforeVisible != null
                        ? !beforeVisible.TryGetValue(found.Handle, out bool shownBefore) || !shownBefore
                        : !beforeFrames.TryGetValue(found.Handle, out var previous) || previous is { Visible: false };
                    if (desktopReady == null) { result = "resolved"; return found; } // Non-native injected drivers retain their discovery contract.
                    bool sameExe = found.ExecutablePath.Equals(exe, StringComparison.OrdinalIgnoreCase);
                    bool ready = sameExe && newWindow && (desktopReady?.Invoke(found, limit.Token) ?? true);
                    MacroTrace.Info("window", "launch.wait", "Masaüstü pencere ve ilk öğe hazırlığı bekleniyor.",
                        new { found.Handle, newWindow, sameExe, ready, elapsedMs = watch.ElapsedMilliseconds, timeoutMs = definition.LaunchTimeoutMs, intervalMs = 100 });
                    if (ready) {
                        var again = rediscover(limit.Token, true);
                        if (WindowsDraft.SameTarget(found, again) && (desktopReady?.Invoke(again, limit.Token) ?? true)) {
                            result = "resolved"; return again;
                        }
                    }
                }
                catch (WindowsOperationException ex) when (ex.NoWindowCandidates) { }
                catch (WindowsObservationUnknownException) { }
                if (limit.Token.WaitHandle.WaitOne(100)) limit.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && canRun()) {
            result = "timeout";
            throw new WindowsOperationException(packageInventory != null
                ? $"Uygulama açıldı ama penceresi {definition.LaunchTimeoutMs / 1000.0:0.#} sn içinde hazır olmadı; gönderim ve ikinci başlatma yapılmadı."
                : $"{Path.GetFileName(exe)} başlatıldı ancak tekil penceresi {definition.LaunchTimeoutMs / 1000.0:0.#} sn içinde ilk adım öğesiyle hazır olmadı; ikinci başlatma yapılmadı.");
        }
        catch (OperationCanceledException) { result = "cancelled"; throw; }
        finally {
            MacroTrace.Write("window", "launch.end", result == "resolved" ? TraceLevel.Info : TraceLevel.Warn,
                "Başlatma denemesi tamamlandı; süreç kapatılmadı, başlatma için odak iadesi zorlanmadı.",
                new { exe, pid, elapsedMs = watch.ElapsedMilliseconds, result, stage = waitingStage, stageElapsedMs = watch.ElapsedMilliseconds - stageStart,
                    argumentsLength = definition.LaunchArguments.Length, foregroundChanged = foreground != launcher.ForegroundWindow });
            RestartStepDeadline?.Invoke();
        }
    }
}
