namespace CustomTouchpad;

// Owned by WindowsMacroService: one admission gate and cancellation epoch across both technologies.
internal static class AutomationMacroRunner
{
    internal static async Task<AutomationRunResult> ExecuteAsync(IAutomationDriver driver, AutomationMacroDefinition definition,
        Func<bool> canRun, Action<string> emit, CancellationToken token, WindowsWindowTarget? selected = null, IMacroLocalHost? localHost = null,
        IMacroLibrary? library = null, MacroCallContext? callContext = null, IWindowsRunNative? runNative = null, bool interactiveTest = false)
    {
        localHost ??= new DesktopMacroLocalHost();
        var values = new MacroValues(localHost.ClipboardText);
        if (localHost is IMacroSystemInfoHost infoHost) values.SystemInfo = infoHost.SystemInfo;
        // Called macros start with a copy of the caller's values; their outputs do not flow back.
        if (callContext != null) foreach (var pair in callContext.Values) values.Set(pair.Key, pair.Value);
        callContext ??= new MacroCallContext(0, new[] { definition.Id }, new Dictionary<string, string>());
        using var stash = values.Stash; // The saved clipboard never outlives the run.
        bool completedNormally = false;
        using var stashAutoRestore = new StashAbortGuard(values.Stash, () => !completedNormally);
        using var stashScope = MacroClipboardStashContext.Use(values.Stash);
        using var groups = new GroupStack(); var run = token;
        if (MacroBlock4.LoopBudgetError(definition.Steps) is { } budgetError) return new(AutomationStatus.Failed, budgetError, new List<AutomationStepResult>());
        if (callContext.Depth == 0 && MacroBlock5.CallGraphError(definition, library) is { } callError) return new(AutomationStatus.Failed, callError, new List<AutomationStepResult>());
        var loopCosts = MacroBlock4.LoopBodyCosts(definition.Steps);
        var branches = new Stack<(bool Parent, bool Then, bool Disabled)>(); bool active = true;
        var results = new List<AutomationStepResult>(); int number = 0;
        bool windows = definition.Target.Technology == AutomationTechnology.Windows;
        IntPtr runStartForeground = runNative != null ? runNative.Foreground : WindowsRunWindowState.CurrentForeground();
        bool ghostForeground = !interactiveTest && windows && definition.BringToFrontBeforeRun
            && AyarlarYoneticisi.AktifAyarlar.gizli_one_getir
            && !WindowsRunWindowState.HasVisualOrOcrStep(definition);
        using var windowState = new WindowsRunWindowState(
            (windows && !definition.BringToFrontBeforeRun && definition.ExecutionPolicy == ExecutionPolicy.ForegroundForbidden)
            || ghostForeground,
            native: runNative,
            ghostForeground: ghostForeground);
        windowState.Track(selected ?? definition.Target.Windows);
        using var preparation = (driver as WindowsAutomationDriver)?.PrepareWindows(
            (target, t) => windowState.EnsureRestored(AutomationMapping.Target(target), t));
        string label = windows ? "Windows" : "Electron";
        var currentTarget = selected == null ? definition.Target : AutomationMapping.Target(selected);
        var launch = new WindowsLaunchSession(definition, canRun);
        string? currentBinding = null;
        bool rootResolved = !windows || selected != null, rootRebound = selected != null;
        AutomationTarget? mainTarget = rootResolved ? currentTarget : null;
        async Task ResolveRoot(CancellationToken t) {
            if (rootResolved) { windowState.Track(currentTarget.Windows); return; }
            if (driver is IAutomationWindowDiscovery discovery) {
                var selection = new WindowsWindowSelection(
                    definition.Steps.TakeWhile(s => s.Kind != WindowsStepKind.WaitForNewWindow).Where(s => s.Element?.Windows != null).Select(s => s.Element!.Windows!).ToArray(),
                    definition.ExtraWindows, definition.WindowScope);
                currentTarget = (definition.WindowScope == WindowsWindowScope.CurrentDocument || definition.ExtraWindows.Count > 0
                    || WindowsScopeRules.RequiresTitle(definition.Target.Windows!, selection))
                    ? await discovery.ResolveWindowAsync(definition.Target.Windows!, selection,
                        definition.LaunchIfNotRunning ? launch : null, t).ConfigureAwait(false)
                    : definition.LaunchIfNotRunning
                        ? await discovery.ResolveWindowAsync(definition.Target.Windows!, launch, t).ConfigureAwait(false)
                        : await discovery.ResolveWindowAsync(definition.Target.Windows!, t).ConfigureAwait(false);
                rootRebound = !WindowsDraft.SameTarget(definition.Target.Windows!, currentTarget.Windows!);
            }
            windowState.Track(currentTarget.Windows);
            rootResolved = true; mainTarget = currentTarget;
        }
        HashSet<long>? excludedWindows = null;
        if (definition.Steps.Any(s => !s.Skip && s.Kind == WindowsStepKind.WaitForNewWindow && !s.WindowSection)) {
            token.ThrowIfCancellationRequested();
            if (!canRun()) throw new OperationCanceledException("Command mode closed.", token);
            if (driver is not IAutomationWindowTransitions transitions) throw new InvalidOperationException("This driver does not support new-window transitions.");
            excludedWindows = (await transitions.CaptureWindowsAsync(token).ConfigureAwait(false)).ToHashSet();
        }
        bool broughtToFrontByRun = false;
        bool targetWasMinimized = false;
        IntPtr broughtTargetHandle = IntPtr.Zero;
        if (definition.BringToFrontBeforeRun)
        {
            AutomationActionResult focus;
            try
            {
                token.ThrowIfCancellationRequested();
                if (!canRun()) throw new OperationCanceledException("Command mode closed.", token);
                using var startTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                startTimeout.CancelAfter(definition.Steps[0].TimeoutMs);
                launch.SuspendStepDeadline = () => startTimeout.CancelAfter(Timeout.Infinite);
                launch.RestartStepDeadline = () => startTimeout.CancelAfter(definition.Steps[0].TimeoutMs);
                using var startPause = new System.Threading.Timer(_ => { if (!canRun()) { try { startTimeout.Cancel(); } catch (ObjectDisposedException) { } } }, null, 50, 50);
                await ResolveRoot(startTimeout.Token).ConfigureAwait(false);
                startTimeout.Token.ThrowIfCancellationRequested();
                if (!canRun()) throw new OperationCanceledException("Command mode closed.", startTimeout.Token);
                windowState.WaitHumanYield(startTimeout.Token);
                if (currentTarget.Windows is { } targetBeforeFocus)
                    targetWasMinimized = WindowsRunWindowState.IsIconicWindow((IntPtr)targetBeforeFocus.Handle);
                if (ghostForeground) windowState.PrepareGhostForeground(currentTarget.Windows);
                focus = await driver.BringToFrontAsync(currentTarget, startTimeout.Token).ConfigureAwait(false);
                if (focus.Status == AutomationStatus.Verified
                    && currentTarget.Windows is { } focusedTarget
                    && runStartForeground != IntPtr.Zero
                    && !WindowsRunWindowState.IsRelatedWindow((IntPtr)focusedTarget.Handle, runStartForeground))
                {
                    broughtToFrontByRun = true;
                    broughtTargetHandle = (IntPtr)focusedTarget.Handle;
                }
            }
            catch (OperationCanceledException) { focus = new(AutomationStatus.Cancelled, "Macro stopped; window was not brought forward and no steps were sent."); }
            catch (Exception ex) { MacroTrace.Error("driver", "focus-before-run", "Bring-to-front interrupted.", error: ex); focus = new(AutomationStatus.Failed, "Could not bring window to front: " + ex.Message + " No steps were sent.") {
                IdentityMismatch = launch.Started ? IdentityMismatch.None : (ex as WindowsOperationException)?.IdentityMismatch ?? IdentityMismatch.None, Observation = (ex as WindowsOperationException)?.Observation }; }
            if (launch.Started) focus = focus with { IdentityMismatch = IdentityMismatch.None };
            MacroTrace.Write("driver", "focus-before-run", focus.Status == AutomationStatus.Verified ? TraceLevel.Info : TraceLevel.Warn, focus.Message);
            emit($"{label} • focus: {focus.Message}");
            if (focus.Status != AutomationStatus.Verified)
                return new(focus.Status == AutomationStatus.Cancelled ? AutomationStatus.Cancelled : AutomationStatus.Failed, focus.Message, results) { IdentityMismatch = focus.IdentityMismatch, Observation = focus.Observation };
        }
        async Task<AutomationRunResult> FinishErrorAsync(AutomationRunResult res)
        {
            if (res.Status is AutomationStatus.Failed or AutomationStatus.Uncertain or AutomationStatus.Stopped
                && !interactiveTest
                && !ghostForeground
                && broughtToFrontByRun
                && broughtTargetHandle != IntPtr.Zero
                && runStartForeground != IntPtr.Zero
                && AyarlarYoneticisi.AktifAyarlar.hata_sonrasi_arkaya_at)
            {
                int cooldownMs = Math.Clamp(AyarlarYoneticisi.AktifAyarlar.hata_sonrasi_arkaya_bekle_ms <= 0 ? 1000 : AyarlarYoneticisi.AktifAyarlar.hata_sonrasi_arkaya_bekle_ms, 200, 5000);
                try { await Task.Delay(cooldownMs).ConfigureAwait(false); } catch { }
                IntPtr nowFg = WindowsRunWindowState.CurrentForeground();
                if (nowFg == IntPtr.Zero || WindowsRunWindowState.IsRelatedWindow(broughtTargetHandle, nowFg))
                {
                    WindowsRunWindowState.ReturnForeground(runStartForeground, () => WindowsRunWindowState.IsRelatedWindow(broughtTargetHandle, WindowsRunWindowState.CurrentForeground()));
                    WindowsRunWindowState.SendWindowBehindOrMinimize(broughtTargetHandle, runStartForeground, targetWasMinimized);
                    MacroTrace.Info("window", "error-return-behind", "Post-error cooldown elapsed; target window returned to back.", new { cooldownMs, targetWasMinimized });
                }
            }
            return res;
        }
        bool prevWasNavigation = false;
        bool multiPageWeb = definition.Steps.Where(s => !s.Skip && s.Element?.Windows is { Web: true })
            .Select(s => (s.Element!.Windows!.WebHost ?? "") + "|" + (s.Element.Windows.WebDocument ?? ""))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        async Task<bool> EvaluateConditionAsync(MacroCondition condition, AutomationStep condStep, CancellationToken ct)
        {
            bool? answer = condition.Evaluate(values);
            if (condition.kind == "foregroundApp") {
                static string NormExe(string s) => s.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Trim()[..^4] : s.Trim();
                string? exe = localHost.ForegroundApp(); answer = exe == null ? null : NormExe(exe).Equals(NormExe(values.Render(condition.arg)), StringComparison.OrdinalIgnoreCase);
            }
            if (condition.kind == "imageVisible") {
                if (windows && condStep.WindowBinding != currentBinding)
                    throw new InvalidOperationException("Window transition for step was not verified; not sent.");
                string tplId = values.Render(condition.arg).Trim();
                IntPtr? hwnd = currentTarget.Windows is { Handle: > 0 } w ? (IntPtr)w.Handle : null;
                answer = !string.IsNullOrEmpty(tplId) && ImageMacroEngine.Current.IsImageVisible(tplId, hwnd);
            }
            if (condition.kind is "elementVisible" or "elementEnabled") {
                if (windows && condStep.WindowBinding != currentBinding)
                    throw new InvalidOperationException("Window transition for step was not verified; not sent.");
                await ResolveRoot(ct).ConfigureAwait(false);
                using var observationTime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                observationTime.CancelAfter(750);
                var observed = condStep with { TabGuard = new(definition.WindowScope, definition.ExtraWindows) };
                try { answer = driver is IAutomationConditionObservation observer ? await (condition.kind == "elementEnabled" ? observer.ElementEnabled(currentTarget, observed, observationTime.Token) : observer.ElementVisible(currentTarget, observed, observationTime.Token)).ConfigureAwait(false) : null; }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested) { throw new InvalidDataException("Could not read condition: " + condition.kind); }
            }
            if (answer == null) throw new InvalidDataException("Could not read condition: " + condition.kind);
            return answer.Value;
        }
        for (int at = 0; at < definition.Steps.Count; at++)
        {
            var original = definition.Steps[at]; number = at + 1;
            var step = original;
            bool isWhileBegin = MacroBlock6C.IsWhileBegin(step);
            bool isWhileEnd = MacroBlock6C.IsWhileEnd(step);
            bool isBreak = MacroBlock6C.IsBreak(step);
            bool isContinue = MacroBlock6C.IsContinue(step);
            if (step.Kind == WindowsStepKind.IfBegin && (!active || step.Skip)) {
                branches.Push((active, false, true)); active = false;
            } else if (step.Kind == WindowsStepKind.Else) {
                if (branches.Count == 0) return new(AutomationStatus.Failed, "Unbalanced If group.", results);
                var b = branches.Peek(); active = b.Parent && !b.Then && !b.Disabled;
                results.Add(new(number, AutomationStatus.Verified, "Else", false)); continue;
            } else if (step.Kind == WindowsStepKind.EndIf) {
                if (branches.Count == 0) return new(AutomationStatus.Failed, "Unbalanced If group.", results);
                active = branches.Pop().Parent;
                results.Add(new(number, AutomationStatus.Verified, "If ended", false)); continue;
            } else if ((step.Kind is WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin || isWhileBegin) && (!active || step.Skip)) {
                groups.Push(new GroupFrame { Kind = isWhileBegin ? WindowsStepKind.LoopBegin : step.Kind, IsWhile = isWhileBegin, ParentActive = active, Disabled = true, BranchDepth = branches.Count }); active = false;
            } else if (step.Kind is WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd || isWhileEnd) {
                var expectedBegin = isWhileEnd ? WindowsStepKind.LoopBegin : step.Kind == WindowsStepKind.LoopEnd ? WindowsStepKind.LoopBegin : WindowsStepKind.TimeLimitBegin;
                if (groups.Count == 0 || groups.Peek().Kind != expectedBegin || (step.Kind == WindowsStepKind.LoopEnd && groups.Peek().IsWhile) || (isWhileEnd && !groups.Peek().IsWhile))
                    return new(AutomationStatus.Failed, "Grup dengesiz.", results);
                var g = groups.Peek();
                if (g.Disabled) { groups.Pop(); active = g.ParentActive; results.Add(new(number, AutomationStatus.Verified, "outside group", false)); continue; }
                if (step.Kind == WindowsStepKind.TimeLimitEnd) {
                    groups.Pop(); run = g.PrevToken; g.Cts?.Dispose();
                    results.Add(new(number, AutomationStatus.Verified, "Time-limit group ended", false)); continue;
                }
                if (token.IsCancellationRequested || !canRun()) return new(AutomationStatus.Cancelled, "Macro stopped; loop interrupted, completed steps preserved.", results);
                if (ExpiredSeconds(groups) is { } loopExpired) return new(AutomationStatus.Stopped, $"Time limit exceeded: group did not finish within {loopExpired}s; remaining steps skipped.", results) { StopReason = MacroStopReason.TimeLimitExpired };
                if (g.IsWhile) {
                    if (g.Round < g.WhileMaxRounds && g.WhileCondition != null) {
                        bool keepGoing;
                        try { keepGoing = await EvaluateConditionAsync(g.WhileCondition, definition.Steps[g.Start], run).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return new(AutomationStatus.Cancelled, "Macro stopped; loop interrupted, completed steps preserved.", results); }
                        catch (Exception ex) { return new(AutomationStatus.Failed, $"Step {number} (While loop): " + ex.Message, results); }
                        if (keepGoing) {
                            g.Round++;
                            values.Set("sıra", g.Round.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            string roundW = $"loop {g.Round}/{g.WhileMaxRounds}";
                            MacroTrace.Info("step", "loop.round", roundW, new { number, round = g.Round, total = g.WhileMaxRounds });
                            results.Add(new(number, AutomationStatus.Verified, roundW, false)); emit($"{label} • {number}/{definition.Steps.Count}: {roundW}");
                            at = g.Start; continue;
                        }
                    }
                    UnbindLoopValues(values, g); groups.Pop();
                    results.Add(new(number, AutomationStatus.Verified, "While loop ended", false)); continue;
                }
                if (g.Round < g.Total) {
                    g.Round++; BindLoopValues(values, g);
                    string round = $"loop {g.Round}/{g.Total}";
                    MacroTrace.Info("step", "loop.round", round, new { number, round = g.Round, total = g.Total });
                    results.Add(new(number, AutomationStatus.Verified, round, false)); emit($"{label} • {number}/{definition.Steps.Count}: {round}");
                    at = g.Start; continue;
                }
                UnbindLoopValues(values, g); groups.Pop();
                results.Add(new(number, AutomationStatus.Verified, "Loop ended", false)); continue;
            }
            if (!active) { results.Add(new(number, AutomationStatus.Verified, "outside branch", false)); continue; }

            if (isBreak || isContinue) {
                if (step.Skip) {
                    MacroTrace.BeginStep(number, definition.Steps.Count, step);
                    results.Add(new(number, AutomationStatus.Verified, "skipped", false));
                    MacroTrace.Info("step", "step.end", "skipped", new { number, sent = false, skipped = true });
                    emit($"{label} • {number}/{definition.Steps.Count}: skipped");
                    continue;
                }
                if (!groups.Any(f => f.Kind == WindowsStepKind.LoopBegin && !f.Disabled))
                    return new(AutomationStatus.Failed, $"Step {number}: Cannot be used outside a loop.", results);
                while (groups.Peek().Kind != WindowsStepKind.LoopBegin) {
                    var inner = groups.Pop();
                    if (inner.Cts != null) { run = inner.PrevToken; inner.Cts.Dispose(); }
                }
                var loopFrame = groups.Peek();
                while (branches.Count > loopFrame.BranchDepth) branches.Pop();
                int endIdx = FindMatchingLoopEnd(definition.Steps, loopFrame.Start);
                if (endIdx < 0) return new(AutomationStatus.Failed, "Grup dengesiz.", results);
                if (isBreak) {
                    active = loopFrame.ParentActive;
                    UnbindLoopValues(values, loopFrame);
                    groups.Pop();
                    results.Add(new(number, AutomationStatus.Verified, "Exited loop", false));
                    at = endIdx; continue;
                } else {
                    active = true;
                    results.Add(new(number, AutomationStatus.Verified, "Continued to next iteration", false));
                    at = endIdx - 1; continue;
                }
            }

            if (step.Kind is WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin || isWhileBegin) {
                try {
                    run.ThrowIfCancellationRequested();
                    if (!canRun()) throw new OperationCanceledException("Command mode closed.", run);
                    if (step.Kind == WindowsStepKind.TimeLimitBegin) {
                        int limit = MacroTimeLimitSpec.Parse(step.Text).seconds;
                        var limitSource = CancellationTokenSource.CreateLinkedTokenSource(run); limitSource.CancelAfter(TimeSpan.FromSeconds(limit));
                        groups.Push(new GroupFrame { Kind = step.Kind, ParentActive = active, Cts = limitSource, PrevToken = run, Seconds = limit, BranchDepth = branches.Count });
                        run = limitSource.Token;
                        results.Add(new(number, AutomationStatus.Verified, $"Time-limit group started ({limit}s)", false)); emit($"{label} • {number}/{definition.Steps.Count}: time limit ({limit}s)");
                        continue;
                    }
                    if (isWhileBegin && SystemCommandCall.TryParse(step.Text, out var whileCall, out _)) {
                        var whileCond = MacroBlock6C.ParseWhileCondition(whileCall);
                        int maxRounds = MacroBlock6C.ParseMaxRounds(whileCall);
                        bool firstOk = await EvaluateConditionAsync(whileCond, step, run).ConfigureAwait(false);
                        var wFrame = new GroupFrame { Kind = WindowsStepKind.LoopBegin, IsWhile = true, Start = at, ParentActive = active, Total = maxRounds, WhileMaxRounds = maxRounds, WhileCondition = whileCond, Round = 1, BranchDepth = branches.Count };
                        if (!firstOk) { wFrame.Disabled = true; active = false; groups.Push(wFrame); results.Add(new(number, AutomationStatus.Verified, "condition not met (0 iterations)", false)); continue; }
                        groups.Push(wFrame); SaveLoopValues(values, wFrame); values.Set("sıra", "1");
                        string firstW = $"loop 1/{maxRounds}";
                        MacroTrace.Info("step", "loop.round", firstW, new { number, round = 1, total = maxRounds });
                        results.Add(new(number, AutomationStatus.Verified, firstW, false)); emit($"{label} • {number}/{definition.Steps.Count}: {firstW}");
                        continue;
                    }
                    var spec = MacroLoopSpec.Parse(step.Text);
                    if (spec.Error() is { } specError) throw new InvalidDataException(specError);
                    string[]? items = spec.kind == "repeat" ? null : spec.source == "lines" ? MacroBlock4.Lines(values.Get(spec.value))
                        : MacroBlock4.ListFiles(values.Render(spec.folder), values.Render(spec.pattern));
                    int total = items?.Length ?? spec.count;
                    if (total > MacroLoopSpec.MaxRounds || Math.Max(1, loopCosts.GetValueOrDefault(at)) * total > MacroLoopSpec.MaxSteps)
                        return new(AutomationStatus.Failed, $"Step {number} (Loop): Loop too large: max {MacroLoopSpec.MaxRounds} iterations.", results);
                    var frame = new GroupFrame { Kind = step.Kind, Start = at, ParentActive = active, Items = items, Total = total, Round = 1, ItemName = MacroFlow.ItemName(step.Output), BranchDepth = branches.Count };
                    if (total == 0) { frame.Disabled = true; active = false; groups.Push(frame); results.Add(new(number, AutomationStatus.Verified, "loop 0/0", false)); continue; }
                    groups.Push(frame); SaveLoopValues(values, frame); BindLoopValues(values, frame);
                    string first = $"loop 1/{total}";
                    MacroTrace.Info("step", "loop.round", first, new { number, round = 1, total });
                    results.Add(new(number, AutomationStatus.Verified, first, false)); emit($"{label} • {number}/{definition.Steps.Count}: {first}");
                    continue;
                }
                catch (OperationCanceledException) { return new(AutomationStatus.Cancelled, "Macro stopped; group did not start, completed steps preserved.", results); }
                catch (Exception ex) { return new(AutomationStatus.Failed, $"Step {number} ({AutomationMapping.ActionLabel(step.Kind)}): " + ex.Message, results); }
            }

            if (step.Skip) {
                MacroTrace.BeginStep(number, definition.Steps.Count, step);
                results.Add(new(number, AutomationStatus.Verified, "skipped", false));
                MacroTrace.Info("step", "step.end", "skipped", new { number, sent = false, skipped = true });
                emit($"{label} • {number}/{definition.Steps.Count}: skipped");
                continue;
            }
            if (StepRepetition.Error(step.Kind, step.Repeatable, step.Repeat, step.Text) is { } repeatError)
                return new(AutomationStatus.Failed, repeatError, results);
            int repetitions = Math.Max(1, step.Repeat);
            for (long repetition = 1; repetition <= repetitions; repetition++)
            {
            foreach (var activeLoop in groups) {
                if (activeLoop.Kind == WindowsStepKind.LoopBegin && !activeLoop.Disabled) {
                    activeLoop.ExecutedSteps++;
                    if (activeLoop.ExecutedSteps > MacroLoopSpec.MaxSteps)
                        return await FinishErrorAsync(new(AutomationStatus.Failed, $"Step {number} (Loop): Loop exceeded {MacroLoopSpec.MaxSteps} total steps.", results)).ConfigureAwait(false);
                }
            }
            var stepWatch = System.Diagnostics.Stopwatch.StartNew();
            MacroTrace.BeginStep(number, definition.Steps.Count, step);
            int paused = 0;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(run);
            if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var timedCall, out _) && timedCall.Id == "script.powershell") {
                int seconds = int.TryParse(timedCall.Args.GetValueOrDefault("timeoutSec"), out var parsedSeconds) ? parsedSeconds : 30;
                step = step with { TimeoutMs = checked(seconds * 1000 + 5000) };
            }
            else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var waitCall, out _) && waitCall.Id == "wait.fileUpdated") {
                int seconds = int.TryParse(waitCall.Args.GetValueOrDefault("seconds"), out var parsedWait) ? parsedWait : 10;
                step = step with { TimeoutMs = checked(seconds * 1000 + 5000) };
            }
            else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var callCall, out _) && callCall.Id is "macro.run" or "image.wait" or "speech.say")
                step = step with { TimeoutMs = int.MaxValue }; // Called macros, image.wait, and speech.say enforce their own timeouts; skip the outer step timeout.
            else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var imgCall, out _) && imgCall.Id is "image.click" or "mouse.hover") {
                int imgTimeout = int.TryParse(imgCall.Args.GetValueOrDefault("timeoutMs"), out var parsedImg) ? Math.Clamp(parsedImg, 200, 30_000) : 5000;
                step = step with { TimeoutMs = imgTimeout + 5000 };
            }
            else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var layoutCallTimeout, out _) && layoutCallTimeout.Id == "layout.apply")
                step = step with { TimeoutMs = 45_000 };
            int effectiveTimeoutMs = step.TimeoutMs;
            if (driver is IAutomationPageReadiness adaptiveCheck && adaptiveCheck.SupportsAdaptiveWait(currentTarget)
                && step.Element?.Windows != null
                && !AutomationMapping.IsPageStep(step.Kind)
                && step.Kind is not (WindowsStepKind.IfBegin or WindowsStepKind.TypeText or WindowsStepKind.SendShortcut or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection or WindowsStepKind.PointClick or WindowsStepKind.PointDrag)
                && effectiveTimeoutMs < 12_000)
            {
                effectiveTimeoutMs = 12_000;
            }
            launch.SuspendStepDeadline = () => timeout.CancelAfter(Timeout.Infinite);
            launch.RestartStepDeadline = () => { if (step.Kind != WindowsStepKind.Delay) timeout.CancelAfter(effectiveTimeoutMs); };
            using var pauseWatch = new System.Threading.Timer(_ => {
                if (!canRun()) { Interlocked.Exchange(ref paused, 1); try { timeout.Cancel(); } catch (ObjectDisposedException) { } }
            }, null, 50, 50);
            AutomationActionResult outcome;
            try
            {
                run.ThrowIfCancellationRequested();
                if (!canRun()) throw new OperationCanceledException("Command mode closed.", run);
                if (driver.Technology != definition.Target.Technology) throw new InvalidOperationException("Driver technology does not match target.");
                step = original.Kind == WindowsStepKind.IfBegin ? original : values.Render(original);
                if (step.Kind is WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection)
                    effectiveTimeoutMs = ComputeKeyboardTimeoutMs(effectiveTimeoutMs, step.Text);
                if (step.Kind != WindowsStepKind.Delay) timeout.CancelAfter(effectiveTimeoutMs);
                if (step.Kind == WindowsStepKind.IfBegin) {
                    var condition = MacroCondition.Parse(step.Text);
                    bool answerVal = await EvaluateConditionAsync(condition, step, timeout.Token).ConfigureAwait(false);
                    branches.Push((active, answerVal, false)); active = answerVal;
                    outcome = new(AutomationStatus.Verified, answerVal ? "Yes" : "No");
                }
                else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var macroCall, out _) && macroCall.Id == "macro.run")
                    outcome = await MacroBlock5.RunMacro(step, macroCall, values, driver, localHost, library, callContext, canRun, emit, timeout.Token).ConfigureAwait(false);
                else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var windowCall, out _) && MacroBlock4B.NeedsWindow(windowCall.Id)) {
                    // Window arrangement, page info, and screenshots need the active section window and section resolver.
                    if (windows && step.WindowBinding != currentBinding)
                        throw new InvalidOperationException("Window transition for step was not verified; not sent.");
                    await ResolveRoot(timeout.Token).ConfigureAwait(false);
                    var context = new MacroWindowContext(currentTarget.Windows, async (reference, t) => {
                        if (string.IsNullOrEmpty(reference) || reference == "ana") return (mainTarget ?? currentTarget).Windows ?? throw new InvalidDataException("Main window not found.");
                        var section = definition.Steps.FirstOrDefault(s => s.WindowSection && s.WindowBinding == reference)?.NewWindow ?? throw new InvalidDataException("Window section not found.");
                        return driver is IAutomationWindowDiscovery discoverer ? (await discoverer.ResolveWindowAsync(section, t).ConfigureAwait(false)).Windows! : section;
                    }, name => definition.Steps.Where(s => !s.Skip && s.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(s.Text, out var layoutCall, out _) && layoutCall.Id == "layout.save"
                        && layoutCall.Args.GetValueOrDefault("name", "").Trim().Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase)).Select(s => SystemCommandCall.TryParse(s.Text, out var found, out _) ? found.Args.GetValueOrDefault("entries", "") : null).FirstOrDefault());
                    outcome = await MacroBlock4B.Execute(step, windowCall, values, localHost, context, timeout.Token).ConfigureAwait(false);
                }
                else if (step.Kind == WindowsStepKind.SystemCommand
                    && SystemCommandCall.TryParse(step.Text, out var retCall, out _)
                    && retCall.Id == "window.returnPrevious")
                {
                    if (runStartForeground != IntPtr.Zero)
                    {
                        bool ok = runNative != null ? runNative.ReturnFocus(runStartForeground, () => true) : WindowsRunWindowState.ReturnForeground(runStartForeground, () => true);
                        outcome = new(ok ? AutomationStatus.Verified : AutomationStatus.Dispatched,
                            ok ? "Returned to previous window." : "Focus request sent to previous window.", true);
                    }
                    else
                    {
                        outcome = new(AutomationStatus.Verified, "No previous window to return to.");
                    }
                }
                else if (step.Kind == WindowsStepKind.SystemCommand && MacroLocalCommands.Handles(step.Text))
                    outcome = await MacroLocalCommands.Execute(step, values, localHost, () => launch.SuspendStepDeadline?.Invoke(), () => launch.RestartStepDeadline?.Invoke(), timeout.Token).ConfigureAwait(false);
                else if (!driver.Capabilities.Contains(step.Kind)) outcome = new(AutomationStatus.Unsupported, "Selected driver does not support this action.");
                else if (windows && step.Kind == WindowsStepKind.SystemCommand) {
                    outcome = await new SystemAutomationDriver().ExecuteAsync(new(AutomationTechnology.System),
                        step with { Element = null }, timeout.Token).ConfigureAwait(false);
                }
                else {
                    if (step.Kind is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText)
                        emit($"{label} • {number}/{definition.Steps.Count}: {AutomationMapping.ActionLabel(step.Kind)} — waiting (up to {step.TimeoutMs / 1000.0:0.#}s)");
                    await ResolveRoot(timeout.Token).ConfigureAwait(false);
                    if (step.Kind == WindowsStepKind.WaitForNewWindow && step.WindowSection) {
                        if (driver is not IAutomationWindowDiscovery discovery || step.NewWindow == null)
                            throw new InvalidOperationException("App section target is missing or unsupported by driver.");
                        MacroTrace.Stage("section.resolve");
                        var next = definition.LaunchIfNotRunning
                            ? await discovery.ResolveWindowAsync(step.NewWindow, launch, timeout.Token).ConfigureAwait(false)
                            : await discovery.ResolveWindowAsync(step.NewWindow, timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (!canRun()) throw new OperationCanceledException("Command mode closed.", timeout.Token);
                        outcome = definition.BringToFrontBeforeRun ? await driver.BringToFrontAsync(next, timeout.Token).ConfigureAwait(false)
                            : new(AutomationStatus.Verified, "App section target verified; subsequent steps run in this window.");
                        if (outcome.Status == AutomationStatus.Verified) { currentTarget = next; currentBinding = step.WindowBinding; }
                        MacroTrace.Info("window", "section.resolved", outcome.Message, new { binding = step.WindowBinding, target = MacroTrace.Target(next) });
                    }
                    else if (step.Kind == WindowsStepKind.WaitForNewWindow) {
                        if (driver is not IAutomationWindowTransitions transitions || step.NewWindow == null || excludedWindows == null)
                            throw new InvalidOperationException("New window step is missing or unsupported.");
                        emit($"{label} • {number}/{definition.Steps.Count}: waiting for new window — {step.Text} (up to {step.TimeoutMs / 1000.0:0.#}s)");
                        MacroTrace.Stage("new-window-wait");
                        var next = await transitions.WaitForNewWindowAsync(step.NewWindow, step.Text, excludedWindows, timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (!canRun()) throw new OperationCanceledException("Command mode closed.", timeout.Token);
                        outcome = definition.BringToFrontBeforeRun ? await driver.BringToFrontAsync(next, timeout.Token).ConfigureAwait(false)
                            : new(AutomationStatus.Verified, "New window uniquely verified; subsequent steps run in this window.");
                        if (outcome.Status == AutomationStatus.Verified) {
                            currentTarget = next; currentBinding = step.WindowBinding; excludedWindows.Add(next.Windows!.Handle);
                        }
                    }
                    else {
                        if (windows && step.WindowBinding != currentBinding) throw new InvalidOperationException("Window transition for step was not verified; not sent.");
                        bool isRestrictedWebWrite = definition.WindowScope == WindowsWindowScope.OnlyListed
                            && step.Kind is WindowsStepKind.SetText or WindowsStepKind.ClearText or WindowsStepKind.AppendText
                            && !string.IsNullOrEmpty(step.Element?.Windows?.WebDocument);
                        var effectiveScope = !isRestrictedWebWrite && (prevWasNavigation || multiPageWeb) && step.Element?.Windows?.Web == true
                            ? WindowsWindowScope.CurrentDocument
                            : definition.WindowScope;
                        var action = windows ? step with { TimeoutMs = effectiveTimeoutMs, TabGuard = new(effectiveScope,
                            WindowsScopeRules.SameApplication(definition.Target.Windows!, currentTarget.Windows!)
                                ? definition.ExtraWindows : Array.Empty<WindowsExtraWindow>()) { RunFocusManaged = true } } : step with { TimeoutMs = effectiveTimeoutMs };
                        if (windows && (currentBinding != null || rootRebound) && step.Element?.Windows is { } selector) {
                            selector = selector with { RuntimeId = "", SelectedTabRuntimeIds = new() };
                            if (selector.ScopeIsMain && selector.ControlType == "Window" && selector.Ancestors.Count == 0)
                                selector = selector with { Name = currentTarget.Windows!.Title };
                            action = action with { Element = AutomationMapping.Selector(selector) };
                        }
                        windowState.EnsureRestored(currentTarget, timeout.Token);
                        bool needsAdaptivePageWait = step.Kind is WindowsStepKind.TypeText or WindowsStepKind.SendShortcut or WindowsStepKind.PointClick or WindowsStepKind.PointDrag
                            || (step.Element?.Windows?.Web == true
                                && step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.SelectItem or WindowsStepKind.Expand or WindowsStepKind.FocusElement or WindowsStepKind.SetText);
                        if (prevWasNavigation
                            && driver is IAutomationPageReadiness pageReadiness
                            && pageReadiness.SupportsAdaptiveWait(currentTarget)
                            && needsAdaptivePageWait)
                        {
                            using var readyCts = CancellationTokenSource.CreateLinkedTokenSource(run);
                            readyCts.CancelAfter(10_500);
                            launch.SuspendStepDeadline?.Invoke();
                            try
                            {
                                if (await pageReadiness.WaitForPageReadyAsync(currentTarget, readyCts.Token).ConfigureAwait(false))
                                    MacroTrace.Info("driver", "page.ready", "Waited for page load; continuing to next step.", new { number });
                            }
                            finally
                            {
                                launch.RestartStepDeadline?.Invoke();
                            }
                        }
                        outcome = await driver.ExecuteAsync(currentTarget, action, timeout.Token).ConfigureAwait(false);
                    }
                }
                if (step.Kind == WindowsStepKind.ReadSelection && outcome.Status == AutomationStatus.Verified && outcome.Value != null) {
                    if (string.IsNullOrEmpty(step.Output)) throw new InvalidDataException("Output variable name is missing.");
                    values.Set(step.Output, outcome.Value);
                }
                else if (step.Kind == WindowsStepKind.SystemCommand && outcome.Status == AutomationStatus.Verified && outcome.Value != null && !string.IsNullOrEmpty(step.Output)) {
                    values.Set(step.Output, outcome.Value);
                }
                // CDP's own result retains sent/uncertain. An outer timeout is not a user cancellation.
                if (outcome.Status == AutomationStatus.Cancelled && timeout.IsCancellationRequested && !token.IsCancellationRequested && paused == 0 && canRun())
                    outcome = outcome with { Status = outcome.Sent ? AutomationStatus.Uncertain : AutomationStatus.Failed,
                        Message = $"Timed out after {step.TimeoutMs} ms. " + outcome.Message };
            }
            catch (Exception ex)
            {
                MacroTrace.Error("driver", MacroTrace.CurrentStage, "Step failed in driver.", new { number }, MacroLocalCommands.Handles(original.Text) ? null : ex);
                bool uncertain = ex is WindowsOperationException { MayHaveChangedApplication: true };
                bool cancelled = ex is OperationCanceledException || ex.InnerException is OperationCanceledException;
                bool stopped = paused != 0 || !canRun();
                bool timedOut = (cancelled && timeout.IsCancellationRequested || ex is TimeoutException)
                    && !token.IsCancellationRequested && !stopped;
                bool menuHint = !uncertain && driver.Technology == AutomationTechnology.Windows
                    && (timedOut || !cancelled && ex is WindowsOperationException { ElementAbsent: true })
                    && (ex is WindowsOperationException { ElementAbsent: true } || step.Element?.Windows is { } selector && WindowsLocate.MenuScoped(selector));
                var status = uncertain ? AutomationStatus.Uncertain : timedOut ? AutomationStatus.Failed : cancelled ? AutomationStatus.Cancelled : AutomationStatus.Failed;
                string message = uncertain ? "Action result is uncertain; not retried. " + ex.Message
                    : timedOut && step.Kind == WindowsStepKind.WaitForNewWindow && !step.WindowSection ? $"New window titled '{step.Text}' was not found within {step.TimeoutMs / 1000.0:0.#}s. Previous step was not retried; subsequent steps skipped. Check title and timeout."
                    : menuHint ? WindowsLocate.MenuHint
                    : timedOut ? $"Timed out after {step.TimeoutMs / 1000.0:0.#}s (element/condition did not appear or app did not respond); action was not sent. Increase timeout if needed."
                        + (ex is WindowsOperationException { Message: var detail } && (detail.StartsWith("Target could not be verified", StringComparison.Ordinal) || detail.StartsWith("Hedef doğrulanamadı", StringComparison.Ordinal)) ? " " + detail : "")
                    : cancelled && stopped ? "Commands paused; pending step was not sent, completed steps preserved."
                    : cancelled ? "Macro stopped; pending step was not sent, completed steps preserved." : ex.Message;
                outcome = new(status, message, uncertain) { Method = (ex as WindowsOperationException)?.Method ?? WindowsActionMethod.Auto,
                    IdentityMismatch = launch.Started ? IdentityMismatch.None : (ex as WindowsOperationException)?.IdentityMismatch ?? IdentityMismatch.None,
                    Observation = (ex as WindowsOperationException)?.Observation };
            }
            // A time group that ran out is a deliberate stop, not a user cancellation or a step failure.
            if (outcome.Status is AutomationStatus.Cancelled or AutomationStatus.Failed && !outcome.Sent && !token.IsCancellationRequested && paused == 0 && canRun() && ExpiredSeconds(groups) is { } expiredSeconds)
                outcome = new(AutomationStatus.Stopped, $"Time limit exceeded: group did not finish within {expiredSeconds}s; remaining steps skipped.") { StopReason = MacroStopReason.TimeLimitExpired };
            // A driver must not describe a sent action as cancelled/failed. Never resubmit it or switch engines.
            if (outcome.Sent && outcome.Status is AutomationStatus.Cancelled or AutomationStatus.Failed)
                outcome = outcome with { Status = AutomationStatus.Uncertain };
            if (launch.Started) outcome = outcome with { IdentityMismatch = IdentityMismatch.None };
            windowState.Outcome(step, outcome);
            string finalMessage = outcome.Status is AutomationStatus.Verified or AutomationStatus.Dispatched ? outcome.Message
                : $"Step {number} ({AutomationMapping.ActionLabel(step.Kind)}): " + outcome.Message;
            if (repetitions > 1) finalMessage = $"{repetition}/{repetitions} • " + finalMessage;
            MacroTrace.Info("step", "step.end", MacroLocalCommands.Handles(original.Text) ? "Yerel blok: " + outcome.Status : finalMessage, new { number, repetition, repetitions, status = outcome.Status.ToString(), outcome.Sent, method = outcome.Method.ToString(), outcome.AlreadySatisfied, elapsedMs = stepWatch.ElapsedMilliseconds });
            if (outcome.Status is not (AutomationStatus.Verified or AutomationStatus.Dispatched))
                MacroTrace.Error("step", "step.fail", MacroLocalCommands.Handles(original.Text) ? "Local block failed." : finalMessage, new { number, stage = MacroTrace.CurrentStage, status = outcome.Status.ToString(), outcome.Sent });
            results.Add(new(number, outcome.Status, finalMessage, outcome.Sent) { Value = outcome.Value, Method = outcome.Method, AlreadySatisfied = outcome.AlreadySatisfied, IdentityMismatch = outcome.IdentityMismatch, Observation = outcome.Observation });
            emit($"{label} • {number}/{definition.Steps.Count}: {finalMessage}");
            // If window.close stays open on a save prompt, treat Uncertain as non-fatal so subsequent steps continue.
            bool softUncertain = outcome.Status == AutomationStatus.Uncertain && outcome.Sent && step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var closeCall, out _) && closeCall.Id == "window.close";
            if (outcome.Status is not (AutomationStatus.Verified or AutomationStatus.Dispatched) && !softUncertain)
                return await FinishErrorAsync(new(outcome.Status, finalMessage, results) { IdentityMismatch = outcome.IdentityMismatch, Observation = outcome.Observation, StopReason = outcome.StopReason }).ConfigureAwait(false);
            prevWasNavigation = step.Kind == WindowsStepKind.SendShortcut
                    && (step.Text.Contains("Enter", StringComparison.OrdinalIgnoreCase)
                        || step.Text.Contains("Return", StringComparison.OrdinalIgnoreCase))
                || (step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.SelectItem or WindowsStepKind.PointClick
                    && driver is IAutomationPageReadiness navCheck
                    && navCheck.SupportsAdaptiveWait(currentTarget));
        }
        }
        completedNormally = true;
        bool verified = results.All(r => r.Status == AutomationStatus.Verified);
        return new(verified ? AutomationStatus.Verified : AutomationStatus.Dispatched, verified ? "All macro steps verified."
            : "Steps sent. You can add a verification step for actions whose result cannot be read back.", results);
    }

    internal static int ComputeKeyboardTimeoutMs(int baseTimeoutMs, string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Any(c => c > 127))
            return baseTimeoutMs;
        int minBudget = Math.Clamp(5000 + text.Length * 90, 5000, 120_000);
        return Math.Max(baseTimeoutMs, minBudget);
    }

    private sealed class StashAbortGuard(MacroClipboardStash stash, Func<bool> shouldRestore) : IDisposable
    {
        public void Dispose() { if (shouldRestore()) stash.TryRestoreOnAbort(); }
    }

    private sealed class GroupFrame
    {
        internal WindowsStepKind Kind; internal int Start, Round, Total, Seconds, BranchDepth; internal bool ParentActive, Disabled, IsWhile;
        internal long ExecutedSteps;
        internal MacroCondition? WhileCondition; internal int WhileMaxRounds;
        internal string[]? Items; internal string ItemName = "öğe";
        internal CancellationTokenSource? Cts; internal CancellationToken PrevToken;
        internal string? PreviousItem, PreviousIndex;
    }
    private static int FindMatchingLoopEnd(IReadOnlyList<AutomationStep> steps, int startIdx)
    {
        int depth = 0;
        for (int i = startIdx; i < steps.Count; i++) {
            if (steps[i].Kind == WindowsStepKind.LoopBegin || MacroBlock6C.IsWhileBegin(steps[i])) depth++;
            else if (steps[i].Kind == WindowsStepKind.LoopEnd || MacroBlock6C.IsWhileEnd(steps[i])) {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }
    private sealed class GroupStack : Stack<GroupFrame>, IDisposable
    {
        public void Dispose() { foreach (var frame in this) frame.Cts?.Dispose(); Clear(); }
    }
    // Seconds of the outermost time group whose own timer fired (a user cancellation is not an expiry).
    private static int? ExpiredSeconds(Stack<GroupFrame> groups) => groups.Where(g => g.Cts is { IsCancellationRequested: true } && !g.PrevToken.IsCancellationRequested).Select(g => (int?)g.Seconds).FirstOrDefault();
    private static void SaveLoopValues(MacroValues values, GroupFrame frame) {
        frame.PreviousItem = values.TryGetValue(frame.ItemName, out var item) ? item : null;
        frame.PreviousIndex = values.TryGetValue("sıra", out var index) ? index : null;
    }
    private static void BindLoopValues(MacroValues values, GroupFrame frame) {
        string order = frame.Round.ToString(System.Globalization.CultureInfo.InvariantCulture);
        values.Set(frame.ItemName, frame.Items?[frame.Round - 1] ?? order); values.Set("sıra", order);
    }
    // The loop's values are undefined after the group; an outer loop's same-named values come back.
    private static void UnbindLoopValues(MacroValues values, GroupFrame frame) {
        if (frame.PreviousItem != null) values.Set(frame.ItemName, frame.PreviousItem); else values.Unset(frame.ItemName);
        if (frame.PreviousIndex != null) values.Set("sıra", frame.PreviousIndex); else values.Unset("sıra");
    }

}
