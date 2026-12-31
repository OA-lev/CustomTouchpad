using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Windows.Forms;
using FlaUI.UIA3;

namespace CustomTouchpad;

internal sealed class TestHookCommands
{
    private readonly WindowsMacroService _service;
    private readonly Func<ProfileStore> _profile;
    private readonly object _sync = new();
    private (string Name, AutomationRunResult Result)? _last;
    private bool _recording;
    internal Action<string> RequestGesture { get; init; } = Program.RequestMacro;
    internal Func<IntPtr, CancellationToken, Task<TestHookResponse>> PickWindow { get; init; } = AltGrWindowPicker.CompleteTestWindowAsync;
    internal Func<IntPtr, ScriptedRecorder.Step, CancellationToken, Task<Point>>? LocatePoint { get; init; }
    internal Action<TriggerRef> RequestRegion { get; init; } = Program.RequestMacro;
    internal Func<bool> RuntimeActive { get; init; } = () => WindowsMacroRuntime.IsActive;
    internal Func<SliderRailSession?> RailProvider { get; init; } = () => Program.Tuval?.AppSliderRail;
    internal Action TriggerEmergency { get; init; } = Program.TriggerEmergencyStop;
    internal TestHookCommands(WindowsMacroService? service = null, Func<ProfileStore>? profile = null)
    {
        _service = service ?? WindowsMacroRuntime.Service; _profile = profile ?? (() => WindowsMacroRuntime.Profile);
        _service.RunCompleted += (name, result) => { lock (_sync) _last = (name, result); };
    }
    internal static Task<T> OnUiAsync<T>(Control ui, Func<Task<T>> action, CancellationToken token)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = token.Register(() => done.TrySetCanceled(token));
        try { ui.BeginInvoke(new Action(async () => {
            try { token.ThrowIfCancellationRequested(); done.TrySetResult(await action()); }
            catch (OperationCanceledException) { done.TrySetCanceled(token); }
            catch (Exception ex) { done.TrySetException(ex); }
        })); }
        catch (InvalidOperationException ex) { done.TrySetException(ex); }
        return Finish();
        async Task<T> Finish() { try { return await done.Task.ConfigureAwait(false); } finally { registration.Dispose(); } }
    }
    private bool Busy => _recording || RuntimeActive() || _service.IsBusy || WindowsRescueActivity.TrialOpen
        || TestHookQuestions.IsOpen || AltGrWindowPicker.IsAnyArmed || TestHookActivity.IsSelecting;
    private object LastRun()
    {
        lock (_sync) {
            if (_last is not { } last) return new { macroName = "", status = "NoRun", message = Program.Status, steps = Array.Empty<object>(), identityMismatch = "None" };
            return new { macroName = last.Name, status = last.Result.Status.ToString(), message = last.Result.Message,
                steps = last.Result.Steps.Select(s => new { number = s.Number, status = s.Status.ToString(), s.Sent, method = s.Method.ToString(), message = s.Message }).ToArray(),
                identityMismatch = last.Result.IdentityMismatch.ToString() };
        }
    }
    private AutomationMacroDefinition Macro(string name)
    {
        var matches = _service.AutomationDefinitions.Where(m => m.Name == name).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidOperationException("Makro adı bulunamadı veya birden çok makro aynı adı taşıyor.");
    }
    internal static WindowsWindowScope Scope(string name) => name switch {
        "listed" => WindowsWindowScope.OnlyListed, "current" => WindowsWindowScope.CurrentDocument,
        _ => throw new InvalidDataException("Kapsam listed veya current olmalı.") };
    internal async Task<TestHookResponse> ExecuteAsync(TestHookRequest request, CancellationToken token)
    {
        try {
            token.ThrowIfCancellationRequested();
            // Also validate direct invocations: the transport is not the only caller in verification.
            request = TestHookProtocol.Parse(JsonSerializer.Serialize(request, TestHookProtocol.Json));
            string[] a = request.Args;
            switch (request.Cmd) {
                case "ping": return TestHookResponse.Success("TEST KANCASI AÇIK", new { version = typeof(Program).Assembly.GetName().Version?.ToString(), settingsPath = AyarlarYoneticisi.DosyaYolu, mode = Program.ModeLabel(Program.Mode) });
                case "mode":
                    CalismaModu mode = a[0] switch { "komut" => CalismaModu.Etkin, "tani" => CalismaModu.Tani, "duraklat" => CalismaModu.Duraklatildi, _ => throw new InvalidDataException("Mod komut, tani veya duraklat olmalı.") };
                    Program.SetMode(mode);
                    return new(Program.Mode == mode, Program.Status, new { mode = Program.ModeLabel(Program.Mode) });
                case "trigger":
                    lock (_sync) _last = null;
                    RequestGesture(a[0]); return TestHookResponse.Success("Tetik isteği mevcut çalışma zamanına iletildi; sonuç için wait-idle/last-run kullanın.", new { message = Program.Status });
                case "trigger-region":
                    if (!int.TryParse(a[0], out int region) || !int.TryParse(a[1], out int count) || !TriggerRef.Tap(region, count).IsValid)
                        throw new InvalidDataException("Bölge 1–6, sayı 1–3 arasında olmalı.");
                    lock (_sync) _last = null;
                    RequestRegion(TriggerRef.Tap(region, count)); return TestHookResponse.Success("Bölge tetik isteği mevcut çalışma zamanına iletildi.", new { message = Program.Status });
                case "last-run": return TestHookResponse.Success("Son koşu.", LastRun());
                case "wait-idle":
                    int milliseconds = a.Length == 0 ? 59000 : int.TryParse(a[0], out int parsed) && parsed is >= 0 and <= 60000 ? Math.Min(parsed, 59000) : throw new InvalidDataException("Bekleme 0–60000 ms arasında olmalı.");
                    long deadline = Environment.TickCount64 + milliseconds;
                    while (Busy) {
                        if (Environment.TickCount64 >= deadline) return new(false, "Bekleme süresi doldu; işlem/soru/seçim sürüyor.", LastRun());
                        await Task.Delay(25, token);
                    }
                    return TestHookResponse.Success("Makro, soru ve seçim boşta.", LastRun());
                case "questions": return TestHookResponse.Success("Açık sorular; answer sırası 1 tabanlıdır.", new { questions = TestHookQuestions.Snapshot() });
                case "answer": return TestHookQuestions.Answer(a[0]);
                case "pick-window":
                    long value = a[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? long.Parse(a[0][2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : long.Parse(a[0], CultureInfo.InvariantCulture);
                    return await PickWindow((IntPtr)value, token);
                case "setup-test-gesture":
                    RequireIsolated(); SetupGesture(a[0]); return TestHookResponse.Success("Test jesti hazır.");
                case "bind":
                    RequireIsolated(); Bind(a[0], a[1]); return TestHookResponse.Success("Global bağ kaydedildi.");
                case "set-scope":
                    RequireIsolated(); var definition = Macro(a[0]);
                    if (definition.Target.Technology != AutomationTechnology.Windows) throw new InvalidOperationException("Pencere kapsamı yalnız Windows makrosuna uygulanır.");
                    definition.WindowScope = Scope(a[1]); _service.Save(definition); return TestHookResponse.Success("Pencere kapsamı kaydedildi.");
                case "macros": return TestHookResponse.Success("Makrolar.", new { macros = _service.AutomationDefinitions.Select(m => new {
                    name = m.Name, stepCount = m.Steps.Count, ready = m.IsReady, scope = m.WindowScope == WindowsWindowScope.CurrentDocument ? "current" : "listed", extraWindowCount = m.ExtraWindows.Count }).ToArray() });
                case "record":
                    RequireIsolated(); if (Busy || Program.Tuval?.EgitimModundaMi == true) return TestHookResponse.Error("Makro/soru/seçim/eğitim sürerken kayıt başlatılamaz.");
                    _recording = true;
                    try { return await RecordAsync(a[0], token); } finally { _recording = false; }
                case "mark":
                    MacroTrace.Info("testhook", "mark", "Test işareti.", new { marker = MacroTrace.Short(a[0]) });
                    return TestHookResponse.Success("İşaret yazıldı.");
                case "inject-touch-seq":
                    RequireIsolated();
                    return await InjectTouchSeqAsync(a[0], token);
                case "rail-control":
                    RequireIsolated();
                    return ExecuteRailControl(a);
                case "trigger-emergency":
                    RequireIsolated();
                    TriggerEmergency();
                    return TestHookResponse.Success("Acil durdurma tetiklendi.", new { mode = Program.ModeLabel(Program.Mode) });
                case "set-setting":
                    RequireIsolated();
                    return ExecuteSetSetting(a[0], a[1]);
                case "input-state":
                    return TestHookResponse.Success("Giriş durumu.", BuildInputState());
                case "shutdown":
                    Program.CancelInput("test-hook-shutdown");
                    Program.ThreeFingerDrag.ForceRelease("test-hook-shutdown");
                    RailProvider()?.ForceRelease();
                    return TestHookResponse.Success("Normal çıkış istendi.");
                default: return TestHookResponse.Error("Bilinmeyen komut.");
            }
        }
        catch (OperationCanceledException) { return TestHookResponse.Error("Komut iptal edildi veya süre sınırına ulaştı."); }
        catch (Exception ex) { return TestHookResponse.Error(MacroTrace.Safe(ex.Message)); }
    }
    private sealed record SyntheticContactDto(int Id, double X, double Y, bool Touching = true, bool Confident = true);
    private sealed record SyntheticFrameDto(long Device, List<SyntheticContactDto>? Contacts, bool Left = false, bool Right = false, bool HasButtons = false, bool Complete = true);
    private sealed record SyntheticStepDto(int DelayMs, SyntheticFrameDto? Frame);
    private sealed record SyntheticSeqDto(List<SyntheticStepDto>? Steps);
    private async Task<TestHookResponse> InjectTouchSeqAsync(string json, CancellationToken token)
    {
        SyntheticSeqDto seq;
        try { seq = JsonSerializer.Deserialize<SyntheticSeqDto>(json, TestHookProtocol.Json) ?? throw new InvalidDataException("Dokunuş dizisi boş."); }
        catch (JsonException ex) { throw new InvalidDataException("Dokunuş dizisi JSON okunamadı: " + ex.Message, ex); }
        if (seq.Steps == null || seq.Steps.Count is < 1 or > 64)
            throw new InvalidDataException("Dokunuş dizisi 1–64 adım içermeli.");
        int totalDelay = 0;
        foreach (var step in seq.Steps) {
            if (step == null || step.Frame == null) throw new InvalidDataException("Dokunuş adımı veya kare boş.");
            if (step.DelayMs is < 0 or > 1000) throw new InvalidDataException("delayMs 0–1000 aralığında olmalı.");
            totalDelay += step.DelayMs;
            if (totalDelay > 5000) throw new InvalidDataException("Toplam delayMs 5000 ms sınırını aşamaz.");
            if (step.Frame.Device <= 0) throw new InvalidDataException("device > 0 olmalı.");
            var contacts = step.Frame.Contacts;
            if (contacts == null || contacts.Count > 10) throw new InvalidDataException("contacts sayısı 0–10 aralığında olmalı.");
            foreach (var c in contacts) {
                if (c == null || c.Id < 0 || !double.IsFinite(c.X) || !double.IsFinite(c.Y) || c.X is < 0 or > 1 || c.Y is < 0 or > 1)
                    throw new InvalidDataException("Her temas için id >= 0 ve x, y ∈ [0..1] olmalı.");
            }
        }
        bool completed = false;
        try {
            foreach (var step in seq.Steps) {
                token.ThrowIfCancellationRequested();
                if (step.DelayMs > 0) await Task.Delay(step.DelayMs, token);
                var frame = step.Frame!;
                var contactList = new List<TouchpadContact>(frame.Contacts!.Count);
                foreach (var c in frame.Contacts) {
                    var pt = new PointF2D((float)(c.X * TouchContactEngine.Width), (float)(c.Y * TouchContactEngine.Height), c.Id);
                    contactList.Add(new TouchpadContact(c.Id, pt, c.Touching, c.Confident));
                }
                var report = new TouchpadReport((IntPtr)frame.Device, contactList, contactList.Count, frame.Left, frame.Right, frame.HasButtons, frame.Complete);
                Program.AcceptReport(report);
                Program.TickMultiFinger(Environment.TickCount64);
            }
            completed = true;
            return TestHookResponse.Success($"Enjekte edildi: {seq.Steps.Count} kare.", new {
                steps = seq.Steps.Count,
                totalDelayMs = totalDelay,
                lastTriggeredEvent = Program.LastTriggeredEvent is { } ev ? new { trigger = ev.Trigger, tickMs = ev.TickMs } : null
            });
        }
        finally {
            if (!completed) {
                Program.CancelInput("inject-touch-seq-error");
                Program.ThreeFingerDrag.ForceRelease("inject-touch-seq-error");
            }
        }
    }
    private static object RailState(SliderRailSession rail) => new {
        phase = rail.Phase.ToString(),
        percent = Math.Round(rail.CurrentPercent, 2),
        pointerDown = rail.IsPointerDown
    };
    private TestHookResponse ExecuteRailControl(string[] a)
    {
        var rail = RailProvider() ?? throw new InvalidOperationException("Tuval/SliderRail hazır değil.");
        string op = a[0].ToLowerInvariant();
        switch (op) {
            case "start":
                if (a.Length != 2) throw new InvalidDataException("rail-control start <sliderId> gerektirir.");
                var spec = SliderTargetStore.DefaultStore().Get(a[1]) ?? throw new InvalidDataException("Kaydedilmiş çubuk bulunamadı: " + a[1]);
                bool started = rail.Begin(spec, sensitivity: 1.0, restoreCursor: true);
                return new(started, started ? "Ray oturumu başladı." : "Ray oturumu başlatılamadı.", RailState(rail));
            case "delta":
                if (a.Length != 2 || !double.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) || !double.IsFinite(delta) || delta is < -100 or > 100)
                    throw new InvalidDataException("rail-control delta [-100..100] aralığında bir sayı gerektirir.");
                rail.PushDelta(delta);
                return TestHookResponse.Success("Delta uygulandı.", RailState(rail));
            case "end":
                if (a.Length != 1) throw new InvalidDataException("rail-control end ek parametre almaz.");
                rail.End();
                return TestHookResponse.Success("Ray oturumu sonlandırıldı.", RailState(rail));
            case "cancel":
                if (a.Length != 1) throw new InvalidDataException("rail-control cancel ek parametre almaz.");
                rail.ForceRelease();
                return TestHookResponse.Success("Ray oturumu iptal edildi.", RailState(rail));
            case "state":
                if (a.Length != 1) throw new InvalidDataException("rail-control state ek parametre almaz.");
                return TestHookResponse.Success("Ray durumu.", RailState(rail));
            default:
                throw new InvalidDataException("Bilinmeyen rail-control alt komutu: " + op);
        }
    }
    private static readonly string[] ValidStartupModes = { "Tani", "SonMod", "IlkDokunustaEtkin", "Duraklatildi" };
    private static TestHookResponse ExecuteSetSetting(string key, string value)
    {
        bool ParseBool(string v) => bool.TryParse(v, out bool b) ? b : throw new InvalidDataException("Değer true veya false olmalı.");
        switch (key) {
            case "uc_parmak_modu":
                if (!ThreeFingerModePolicy.IsValid(value)) throw new InvalidDataException("uc_parmak_modu Discrete veya ThreeFingerDrag olmalı.");
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.uc_parmak_modu = value);
                break;
            case "bloke_jestleri": {
                bool b = ParseBool(value);
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.bloke_jestleri = b);
                break;
            }
            case "iki_parmak_yakinlastirma_engelle": {
                bool b = ParseBool(value);
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.iki_parmak_yakinlastirma_engelle = b);
                break;
            }
            case "iki_parmak_kaydirma_engelle": {
                bool b = ParseBool(value);
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.iki_parmak_kaydirma_engelle = b);
                break;
            }
            case "iki_parmak_tik_engelle": {
                bool b = ParseBool(value);
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.iki_parmak_tik_engelle = b);
                break;
            }
            case "baslangic_modu":
                if (!ValidStartupModes.Contains(value, StringComparer.Ordinal))
                    throw new InvalidDataException("baslangic_modu geçersiz.");
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.baslangic_modu = value);
                break;
            case "oyun_korumasi": {
                bool b = ParseBool(value);
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.oyun_korumasi = b);
                break;
            }
            default:
                throw new InvalidDataException("İzin verilmeyen ayar anahtarı: " + key);
        }
        string sessionFile = TestHookProtocol.IsolatedPath(AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json");
        var cur = AyarlarYoneticisi.AktifAyarlar;
        bool anyOwned = cur.bloke_jestleri || cur.iki_parmak_yakinlastirma_engelle || cur.iki_parmak_kaydirma_engelle || cur.iki_parmak_tik_engelle;
        if (anyOwned) {
            if (!File.Exists(sessionFile)) File.WriteAllText(sessionFile, "{}", new System.Text.UTF8Encoding(false));
        } else {
            if (File.Exists(sessionFile)) File.Delete(sessionFile);
        }
        return TestHookResponse.Success($"Ayar güncellendi: {key}={value}", new { key, value, sessionMarkerExists = File.Exists(sessionFile) });
    }
    private object BuildInputState()
    {
        var rail = RailProvider();
        return new {
            mode = Program.ModeLabel(Program.Mode),
            threeFingerMode = ThreeFingerModePolicy.Resolve(AyarlarYoneticisi.AktifAyarlar.uc_parmak_modu),
            multiFingerOwned = Program.MultiFingerOwned,
            twoFingerPinchOwned = Program.TwoFingerPinchOwned,
            twoFingerScrollOwned = Program.TwoFingerScrollOwned,
            twoFingerTapOwned = Program.TwoFingerTapOwned,
            threeFingerDragActive = Program.ThreeFingerDragActive,
            threeFingerDragHolding = Program.ThreeFingerDrag.IsActive,
            tipTapTracking = Program.TipTapTracking,
            clipboardLayerOpen = ClipboardLayer.IsOpen,
            clickGuardArmed = Program.ClickGuard.Armed,
            railPhase = (rail?.Phase ?? SliderRailPhase.Idle).ToString(),
            railPercent = rail != null ? Math.Round(rail.CurrentPercent, 2) : 0.0,
            railPointerDown = rail?.IsPointerDown ?? false,
            soundboardCreated = SoundEngine.BoardCreated,
            soundboardPlaying = SoundEngine.BoardCreated ? SoundEngine.Board.PlayingIds() : Array.Empty<string>(),
            lastTriggeredEvent = Program.LastTriggeredEvent is { } ev ? new { trigger = ev.Trigger, tickMs = ev.TickMs } : null,
            status = Program.Status
        };
    }
    private static void RequireIsolated() => TestHookProtocol.IsolatedPath(AyarlarYoneticisi.DosyaYolu);
    private void SetupGesture(string name)
    {
        if (name != name.Trim()) throw new InvalidDataException("Jest adının başında/sonunda boşluk olamaz.");
        if (!AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey(name)) {
            var points = Enumerable.Range(0, 40).Select(i => new PointF2D(i < 20 ? i * 10 : 190, i < 20 ? 0 : (i - 19) * 10)).ToList();
            var training = new GestureTrainingSession();
            if (!training.Submit(points).Accepted || !training.ConfirmFirst() || !training.Submit(points).Accepted || !training.Submit(points).Accepted
                || !SablonUretici.UcCizimiBirlestirVeKaydet(name, training.CopyCompletedSamples(), out string error))
                throw new InvalidOperationException("Test şekli eğitim API'siyle kaydedilemedi: " + SablonUretici.SonHata);
            Program.Tuval?.SablonlariYenidenYukle();
        }
        _profile().Synchronize(AyarlarYoneticisi.KopyaAl(), _service.AutomationDefinitions);
    }
    private void Bind(string gestureName, string macroName)
    {
        var macro = Macro(macroName); var store = _profile(); store.Synchronize(AyarlarYoneticisi.KopyaAl(), _service.AutomationDefinitions);
        var doc = store.Snapshot();
        var gesture = doc.Gestures.SingleOrDefault(g => g.Name == gestureName && store.AvailableGestures(AyarlarYoneticisi.KopyaAl()).Contains(g.Id))
            ?? throw new InvalidOperationException("Jest yok veya şablonu geçersiz; önce setup-test-gesture kullanın.");
        var reference = doc.Macros.Single(m => m.StoreId == macro.Id && m.Kind == MacroKindMapping.KindOf(macro.Target.Technology));
        var trigger = TriggerRef.Gesture(gesture.Id);
        var candidates = doc.Bindings.Where(b => b.TriggerRef == trigger && b.ContextCondition.Kind == ContextKind.Global && b.Priority == 0).ToArray();
        if (candidates.Length > 1) throw new InvalidOperationException("Birden çok global bağ var; otomatik seçim yapılmadı.");
        store.SaveBinding(new BindingDefinition { Id = candidates.SingleOrDefault()?.Id ?? Guid.NewGuid().ToString("N"), TriggerRef = trigger, MacroId = reference.Id, ContextCondition = new(), Priority = 0 });
    }
    private sealed record Script(string Hwnd, string MacroName, List<ScriptedRecorder.Step> Steps, string? Scope = null);
    private async Task<TestHookResponse> RecordAsync(string path, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(55000); token = timeout.Token;
        if (new FileInfo(path).Length > 1_000_000) throw new InvalidDataException("Betik 1 MB sınırını aşıyor.");
        var script = JsonSerializer.Deserialize<Script>(await File.ReadAllTextAsync(path, token), TestHookProtocol.Json) ?? throw new InvalidDataException("Betik okunamadı.");
        if (string.IsNullOrWhiteSpace(script.MacroName) || script.Steps == null || script.Steps.Count is < 1 or > 64 || script.Steps.Any(s => s == null)) throw new InvalidDataException("Betikte makro adı ve 1–64 adım zorunlu.");
        var scope = Scope(script.Scope ?? "listed");
        var window = (IntPtr)Convert.ToInt64(script.Hwnd.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? script.Hwnd[2..] : script.Hwnd, 16);
        var draft = new WindowsDraft(); draft.New(); draft.SetName(script.MacroName); draft.SetWindowScope(scope);
        foreach (var step in script.Steps) {
            token.ThrowIfCancellationRequested();
            Point point = LocatePoint != null ? await LocatePoint(window, step, token) : await _service.SubmitDriver((_, t) => {
                using var automation = new UIA3Automation();
                var found = ScriptedRecorder.Locate(automation, window, step, t); var bounds = found.BoundingRectangle;
                return new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            }, token, 12000).WaitAsync(token);
            var inspection = await _service.InspectPointAsync(window, point, token).WaitAsync(token);
            MacroTracePick.Record(inspection, point);
            var element = inspection.PointElement ?? inspection.Elements.Where(e => e.Bounds.Contains(point)).OrderByDescending(e => e.Depth).FirstOrDefault()
                ?? throw new InvalidOperationException("Bu noktada seçilebilir öğe bulunamadı.");
            draft.Record(inspection.Target, element);
            if (step.Kind != null) { draft.Select(draft.Steps.Count - 1); draft.SetKind(Enum.Parse<WindowsStepKind>(step.Kind)); }
            if (step.Perform) {
                var single = draft.Definition(); single.Id = Guid.NewGuid().ToString("N"); single.Steps = new() { draft.Steps[^1] };
                var result = await _service.RunAsync(single, token).WaitAsync(token);
                if (result.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched)) throw new InvalidOperationException("Kayıt tek adımı durdu: " + result.Message);
                await Task.Delay(2500, token);
            }
        }
        token.ThrowIfCancellationRequested(); _service.Save(draft.Definition());
        return TestHookResponse.Success("Makro kaydedildi.", new { name = draft.Name, stepCount = draft.Steps.Count, ready = draft.Ready });
    }
}
