using System;
using System.Linq;

namespace CustomTouchpad;

internal static class WindowsMacroRuntime
{
    private static WindowsMacroService? _service;
    private static ProfileStore? _profile;
    private static readonly WindowsRescuePolicy RescuePolicy = new();
    private static CancellationTokenSource? _rescue;
    private static int _dispatching;
    internal static bool IsActive => Volatile.Read(ref _dispatching) != 0 || _rescue != null || _service?.IsBusy == true;
    public static WindowsMacroService Service => _service ??= Create();
    public static ProfileStore Profile
    {
        get {
            if (_profile == null || _profile.SettingsPath != AyarlarYoneticisi.DosyaYolu) _profile = new ProfileStore(AyarlarYoneticisi.DosyaYolu);
            try {
                if (AyarlarYoneticisi.YazmaEngelli) throw new InvalidOperationException("Ayarlar okunamadı; profil göçü ve eski motor kapalı.");
                _profile.Initialize(AyarlarYoneticisi.KopyaAl(), Service);
            }
            catch (Exception ex) { Program.SetStatus("InvalidProfile • " + ex.Message); }
            return _profile;
        }
    }
    private static WindowsMacroService Create()
    {
        var service = new WindowsMacroService(AyarlarYoneticisi.DosyaYolu + ".windows.json",
            () => new WindowsUiaDriver(),
            () => Program.Mode == CalismaModu.Etkin && !Program.Exiting
                && Program.Tuval?.EgitimModundaMi != true && !AltGrWindowPicker.IsAnyArmed);
        service.AdmissionDeniedReason = () => WindowsMacroService.AdmissionMessage(Program.CommandDeviceMissingNow, AltGrWindowPicker.IsAnyArmed);
        service.Notice += Program.SetStatus;
        service.CatalogChanged += () => {
            try { Profile.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions); }
            catch (Exception ex) { Program.SetStatus("Makro kaydedildi/silindi; profil güncellenemedi, bağları yeniden okuyun: " + ex.Message); }
        };
        if (service.LoadError == null) { try { service.EnsureBuiltInTouchpadTestMacro(); } catch { } }
        if (service.LoadError != null) Program.SetStatus(service.LoadError);
        return service;
    }

    public static void DispatchGesture(string name, TriggerContext context, Func<AutomationMacroDefinition, bool>? allow = null, string? deniedMessage = null)
    {
        try {
            Profile.Synchronize(AyarlarYoneticisi.KopyaAl(), Service.AutomationDefinitions);
            var gesture = Profile.Snapshot().Gestures.SingleOrDefault(g => g.Name == name);
            if (gesture == null) { Program.SetStatus("Jest kimliği çözümlenemedi; komut ve eski motor gönderilmedi."); return; }
            Dispatch(TriggerRef.Gesture(gesture.Id), context, allow, deniedMessage);
        }
        catch (Exception ex) { Program.SetStatus("InvalidProfile • " + ex.Message); }
    }
    public static async void Dispatch(TriggerRef trigger, TriggerContext context, Func<AutomationMacroDefinition, bool>? allow = null, string? deniedMessage = null)
    {
        Interlocked.Increment(ref _dispatching);
        using var trace = MacroTrace.EnsureRun();
        MacroTrace.Info("resolve", "dispatch", "Tetikleyici çözümleniyor.", new { trigger });
        try
        {
            if (Service.LoadError != null) throw new InvalidOperationException(Service.LoadError);
            var settings = AyarlarYoneticisi.KopyaAl();
            Profile.Synchronize(settings, Service.AutomationDefinitions);
            var doc = Profile.Snapshot();
            AutomationMacroDefinition? selected = null;
            var result = await ProfileDispatcher.DispatchAsync(doc, trigger, context, Profile.AvailableGestures(settings),
                Service.AutomationDefinitions, macro => { selected = macro; return Service.RunAsync(macro); }, allow,
                resolution => {
                    MacroTrace.Info("resolve", "selected", resolution.Kind + " • " + resolution.Message);
                    Program.SetStatus(StatusFormatter.FormatResolution(resolution));
                });
            if (result.Denied) { Program.SetStatus(deniedMessage ?? "Makro bu durumda çalıştırılamaz; gönderilmedi."); return; }
            MacroTrace.Info("resolve", "result", result.Resolution.Kind + " • " + result.Resolution.Message
                + (result.Run == null ? "" : " • " + result.Run.Status + " • " + result.Run.Message));
            Program.SetStatus(StatusFormatter.FormatRunResult(result.Resolution, result.Run));
            if (selected != null && result.Run != null && MacroFailureBundle.IsFailureStatus(result.Run.Status))
            {
                MacroFailureBundle.CaptureInBackground(selected, trigger, result.Run);
                if (result.Run.Status != AutomationStatus.Cancelled)
                    Program.Tuval?.ShowMacroErrorNotice(selected.Name, StatusFormatter.FormatFriendlyError(selected.Name, result.Run));
            }
            if (selected != null && result.Run != null) await OfferRescueAsync(selected, result.Run, allow);
        }
        catch (Exception ex) { MacroTrace.Error("resolve", "dispatch.fail", "Profil işlemi kesildi.", error: ex); Program.SetStatus("InvalidProfile • İşlem ve eski motor gönderilmedi: " + ex.Message); }
        finally { Interlocked.Decrement(ref _dispatching); }
    }
    public static bool HasEnabledBinding(TriggerRef trigger) { try { return Profile.Snapshot().Bindings.Any(b => b.Enabled && b.TriggerRef == trigger); } catch { return false; } }
    internal static BindingResolution ResolveBindingForContext(TriggerRef trigger, TriggerContext context)
    {
        try
        {
            var doc = Profile.Snapshot();
            var gestures = new HashSet<string>(AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.Keys, StringComparer.Ordinal);
            return ProfileResolver.Resolve(doc, trigger, context, gestures);
        }
        catch (Exception ex)
        {
            return new BindingResolution(BindingResolutionKind.InvalidProfile, "Profile could not be read: " + ex.Message);
        }
    }
    public static bool IsPushToTalkHoldBinding(int region)
    {
        try
        {
            var doc = Profile.Snapshot();
            if (!IsPushToTalkHoldBinding(doc, region, context: null)) return false;
            var context = ForegroundContextReader.Capture();
            var gestures = new HashSet<string>(AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.Keys, StringComparer.Ordinal);
            return IsPushToTalkHoldBinding(doc, region, context, gestures);
        }
        catch { return false; }
    }
    internal static bool IsPushToTalkHoldBinding(ProfileDocument doc, int region, TriggerContext? context = null, IReadOnlySet<string>? availableGestures = null)
    {
        if (doc == null || region <= 0) return false;
        var trigger = TriggerRef.Hold(region);
        string pttStoreId = BlueprintCatalog.CompiledMacroId("win.dictation_ptt");
        var pttMacroIds = doc.Macros
            .Where(m => m.Kind == ProfileMacroKind.System && string.Equals(m.StoreId, pttStoreId, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        pttMacroIds.Add(pttStoreId);

        if (context != null)
        {
            var resolution = ProfileResolver.Resolve(doc, trigger, context, availableGestures ?? new HashSet<string>(StringComparer.Ordinal));
            return resolution.Kind == BindingResolutionKind.Selected
                && resolution.Binding != null
                && pttMacroIds.Contains(resolution.Binding.MacroId);
        }

        return doc.Bindings.Any(b => b.Enabled && b.TriggerRef == trigger && pttMacroIds.Contains(b.MacroId));
    }
    private static bool IsPauseMacroId(string? macroId)
    {
        if (string.IsNullOrEmpty(macroId)) return false;
        try
        {
            string? storeId = Profile.Snapshot().Macros
                .FirstOrDefault(m => string.Equals(m.Id, macroId, StringComparison.OrdinalIgnoreCase))
                ?.StoreId ?? macroId;
            if (string.Equals(storeId, WindowsMacroService.BuiltInAppTogglePauseId, StringComparison.OrdinalIgnoreCase)) return true;
            var def = (_service ?? Service).AutomationDefinitions.FirstOrDefault(d => string.Equals(d.Id, storeId, StringComparison.OrdinalIgnoreCase));
            return def != null && def.Steps.Any(s => s.Kind == WindowsStepKind.SystemCommand
                && SystemCommandCall.TryParse(s.Text, out var call, out _)
                && call.Id == "app.pauseMode");
        }
        catch { return false; }
    }
    public static bool HasWakeBinding()
    {
        try { return Profile.Snapshot().Bindings.Any(b => b.Enabled && IsPauseMacroId(b.MacroId)); }
        catch { return false; }
    }
    public static bool IsWakeTrigger(TriggerRef trigger)
    {
        try { return Profile.Snapshot().Bindings.Any(b => b.Enabled && b.TriggerRef == trigger && IsPauseMacroId(b.MacroId)); }
        catch { return false; }
    }
    public static bool IsCornerFeedbackTrigger(TriggerRef trigger)
    {
        if (IsWakeTrigger(trigger)) return true;
        try
        {
            var snap = Profile.Snapshot();
            return snap.Bindings.Any(b =>
            {
                if (!b.Enabled || b.TriggerRef != trigger) return false;
                string? storeId = snap.Macros
                    .FirstOrDefault(m => string.Equals(m.Id, b.MacroId, StringComparison.OrdinalIgnoreCase))
                    ?.StoreId ?? b.MacroId;
                return string.Equals(storeId, WindowsMacroService.BuiltInTouchpadTestId, StringComparison.OrdinalIgnoreCase);
            });
        }
        catch { return false; }
    }
    public static bool HasRegionTapWakeBinding(int region)
    {
        if (region <= 0) return false;
        try
        {
            return Profile.Snapshot().Bindings.Any(b =>
                b.Enabled
                && b.TriggerRef.Kind == TriggerKind.RegionTap
                && b.TriggerRef.Region == region
                && IsPauseMacroId(b.MacroId));
        }
        catch { return false; }
    }
    public static void CancelPending()
    {
        try { _rescue?.Cancel(); } catch (ObjectDisposedException) { }
        _service?.CancelPending();
    }
    private static Task OfferRescueAsync(AutomationMacroDefinition macro, AutomationRunResult result, Func<AutomationMacroDefinition, bool>? allow)
    {
        var ui = Program.Tuval;
        if (ui == null || ui.IsDisposed || !ui.IsHandleCreated) return Task.CompletedTask;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var traceContext = MacroTrace.CaptureContext(); long runId = MacroTrace.CurrentRunId;
        try { ui.BeginInvoke(new Action(async () => {
            using var trace = MacroTrace.ResumeContext(traceContext, runId);
            var conditions = new WindowsRescueConditions(true, Program.Mode == CalismaModu.Etkin, Program.Exiting,
                Program.Tuval?.EgitimModundaMi == true, AltGrWindowPicker.IsAnyArmed, WindowsRescueActivity.TrialOpen, Service.IsBusy || _rescue != null);
            if (!RescuePolicy.TryBegin(macro, result, conditions, Environment.TickCount64)) { done.TrySetResult(); return; }
            using var cancellation = new CancellationTokenSource(); _rescue = cancellation;
            try {
                using var host = new WindowsRescueUi(Service, macro, allow, cancellation);
                await WindowsRescueFlow.RunAsync(macro, result.IdentityMismatch, host, cancellation.Token);
            }
            catch (Exception ex) { Program.SetStatus("Pencere kurtarma durdu: " + ex.Message); }
            finally { _rescue = null; RescuePolicy.End(macro.Id); done.TrySetResult(); }
        })); }
        catch (InvalidOperationException) { done.TrySetResult(); }
        return done.Task;
    }
    public static void Shutdown()
    {
        CancelPending();
        if (_service == null) return;
        _service.Notice -= Program.SetStatus;
        // CDP cleanup is bounded and never reconnects or kills. Windows provider shutdown keeps its original 100 ms bound.
        try { _service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); }
        catch (Exception ex) { Program.SetStatus("Otomasyon kapanışı tamamlanamadı: " + ex.Message); }
        _service = null;
        _profile = null;
    }

    public static string[] Triggers()
    {
        var items = AyarlarYoneticisi.KopyaAl().ozel_sablonlar.Keys.ToList();
        items.AddRange(new[] { "SOL_KENAR_YUKARI", "SOL_KENAR_ASAGI", "ALT_KENAR_SOLA", "ALT_KENAR_SAGA" });
        for (int region = 1; region <= 6; region++)
        {
            for (int count = 1; count <= 3; count++) items.Add($"BOLGE_{region}_TAP_{count}");
            items.Add($"BOLGE_{region}_LEFT_CLICK"); items.Add($"BOLGE_{region}_RIGHT_CLICK");
        }
        return items.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
