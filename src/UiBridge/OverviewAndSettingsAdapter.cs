#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CustomTouchpad;

internal sealed record StatusEventDto(string Time, string Text);

internal sealed class OverviewAndSettingsAdapter
{
    private const int MaxRecentEvents = 10;
    private static readonly object RecentEventsLock = new();
    private static readonly List<StatusEventDto> RecentEvents = new();

    private readonly Func<ClipboardSlotService> _clipboardFactory;
    private readonly Func<SoundLibrary> _soundLibraryFactory;
    private readonly MacroTrace.TraceSubscription _traceSub = MacroTrace.Subscribe();
    private readonly TraceViewModel _traceModel = new();
    private readonly object _traceLock = new();

    public OverviewAndSettingsAdapter() : this(null, null) { }

    public OverviewAndSettingsAdapter(
        Func<ClipboardSlotService>? clipboardFactory,
        Func<SoundLibrary>? soundLibraryFactory)
    {
        _clipboardFactory = clipboardFactory ?? (() => ClipboardEngine.Service);
        _soundLibraryFactory = soundLibraryFactory ?? (() => SoundEngine.Library);
    }

    static OverviewAndSettingsAdapter()
    {
        RecordCurrentStatus();
        Program.StateChanged += RecordCurrentStatus;
    }

    private static void RecordCurrentStatus()
    {
        string text = (Program.Status ?? string.Empty).Trim();
        if (text.Length == 0) return;

        lock (RecentEventsLock)
        {
            if (RecentEvents.Count > 0 && string.Equals(RecentEvents[0].Text, text, StringComparison.Ordinal))
                return;

            RecentEvents.Insert(0, new StatusEventDto(DateTime.Now.ToString("HH:mm:ss"), text));
            if (RecentEvents.Count > MaxRecentEvents)
                RecentEvents.RemoveRange(MaxRecentEvents, RecentEvents.Count - MaxRecentEvents);
        }
    }

    private static StatusEventDto[] GetRecentEventsSnapshot()
    {
        RecordCurrentStatus();
        lock (RecentEventsLock)
        {
            return RecentEvents.ToArray();
        }
    }

    internal static bool ComputeHasExistingUserProfile(
        JsonVeriModeli? model,
        IReadOnlyList<AutomationMacroDefinition> macros,
        IReadOnlyList<BindingDefinition> bindings,
        int gestureCount)
    {
        int nonStarterMacros = macros.Count(m => !StarterProfileSeeder.IsStarterMacroId(m.Id));
        int nonStarterBindings = bindings.Count(b => !StarterProfileSeeder.IsStarterBindingId(b.Id));
        if (nonStarterMacros > 0 || nonStarterBindings > 0 || gestureCount > 0) return true;
        if (model == null) return false;
        if (model.kapali_bolgeler != null && model.kapali_bolgeler.Length > 0) return true;
        bool sagKenarCustomized = !string.IsNullOrWhiteSpace(model.sag_kenar_modu)
            && model.sag_kenar_modu != "CustomMacro"
            && !(model.baslangic_varsayilanlari_uygulandi && model.sag_kenar_modu == "Volume");
        if (sagKenarCustomized) return true;
        if (!string.IsNullOrWhiteSpace(model.ust_kenar_modu) && model.ust_kenar_modu != "CustomMacro") return true;
        if (model.alt_kenar_degisken_bar) return true;
        if (!string.IsNullOrWhiteSpace(model.yuzey_modu) && model.yuzey_modu != HybridSurfacePolicy.SurfaceFull) return true;
        return false;
    }

    public object BuildStatePayload()
    {
        var model = AyarlarYoneticisi.KopyaAl();
        UiTheme.SetTheme(model.tema);
        int gestures = 0, macros = 0, bindings = 0, sounds = 0;
        IReadOnlyList<AutomationMacroDefinition> macroList = Array.Empty<AutomationMacroDefinition>();
        IReadOnlyList<BindingDefinition> bindingList = Array.Empty<BindingDefinition>();
        try { gestures = model.ozel_sablonlar.Count; }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("bridge", "state.gestures-count", "Could not read gesture count.", error: ex); }
        try
        {
            macroList = WindowsMacroRuntime.Service.AutomationDefinitions;
            macros = macroList.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("bridge", "state.macros-count", "Could not read macro count.", error: ex); }
        try
        {
            bindingList = WindowsMacroRuntime.Profile.Snapshot().Bindings;
            bindings = bindingList.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("bridge", "state.bindings-count", "Could not read binding count.", error: ex); }
        try { sounds = _soundLibraryFactory().Items.Count; }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("bridge", "state.sounds-count", "Could not read sound count.", error: ex); }

        bool hasExistingProfile = ComputeHasExistingUserProfile(model, macroList, bindingList, gestures);

        object[] radialMacroOptions = Array.Empty<object>();
        try
        {
            radialMacroOptions = WindowsMacroRuntime.Service.AutomationDefinitions
                .Where(m => !(m.Steps.Count > 0 && m.Steps.All(s =>
                    s.Kind == WindowsStepKind.SystemCommand
                    && SystemCommandCall.TryParse(s.Text, out var call, out _)
                    && string.Equals(call.Id, "menu.show", StringComparison.OrdinalIgnoreCase))))
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(m => (object)new { id = m.Id, name = m.Name })
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "state.radial-options", "Could not read radial menu macro options.", error: ex);
        }

        return new
        {
            mode = Program.Mode.ToString(),
            modeLabel = Program.ModeLabel(Program.Mode),
            status = Program.Status,
            resolvedTheme = UiTheme.Dark ? "dark" : "light",
            deviceMissing = Program.CommandDeviceMissingNow,
            externalMouseDetected = ExternalMouseDetector.IsExternalMouseConnected(),
            clickGuardActive = Program.ClickGuard.Active,
            clickGuardInstalled = Program.ClickGuard.Installed,
            startWithWindows = IsStartWithWindowsEnabled(),
            settingsPath = AyarlarYoneticisi.DosyaYolu,
            traceFolder = MacroTrace.Folder,
            broadcastStatus = SoundEngine.BoardCreated ? SoundEngine.Board.BroadcastStatus : SoundBoard.StatusOff,
            hasExistingProfile,
            recentEvents = GetRecentEventsSnapshot(),
            lastTriggeredEvent = Program.LastTriggeredEvent is { } ev ? new { trigger = ev.Trigger, tickMs = ev.TickMs } : null,
            radialMacroOptions,
            settings = new
            {
                bloke_jestleri = model.bloke_jestleri,
                iki_parmak_yakinlastirma_engelle = model.iki_parmak_yakinlastirma_engelle,
                iki_parmak_kaydirma_engelle = model.iki_parmak_kaydirma_engelle,
                iki_parmak_tik_engelle = model.iki_parmak_tik_engelle,
                imlec_yakalama = model.imlec_yakalama,
                tik_engelleme = model.tik_engelleme,
                fiziksel_tik_engelleme = ClickBlockPolicy.ResolvePhysicalClickBlock(model),
                tepsiye_kucult = model.tepsiye_kucult,
                tepside_baslat = model.tepside_baslat,
                baslangic_modu = model.baslangic_modu,
                son_calisma_modu = model.son_calisma_modu,
                tema = model.tema,
                dil = UiLanguagePolicy.Normalize(model.dil),
                oyun_korumasi = model.oyun_korumasi,
                pano_onizleme = model.pano_onizleme,
                pano_overlay_konum = ClipboardPolicy.NormalizeOverlayPosition(model.pano_overlay_konum),
                pano_temizleme_modu = ClipboardPolicy.NormalizeClearMode(model.pano_temizleme_modu),
                pano_temizleme_dk = ClipboardPolicy.NormalizeClearMinutes(model.pano_temizleme_dk),
                pano_tumunu_sil_onay = ClipboardPolicy.NormalizeClearAllConfirm(model.pano_tumunu_sil_onay),
                pano_otomatik_yakala = model.pano_otomatik_yakala,
                pano_gecmis_log = model.pano_gecmis_log,
                pano_gecmis_gorsel_kaydet = model.pano_gecmis_gorsel_kaydet,
                ses_yayin = model.ses_yayin,
                ses_yayin_mikrofon = model.ses_yayin_mikrofon,
                ses_oyunlarda = model.ses_oyunlarda,
                sol_kenar_modu = EdgeModePolicy.ResolveLeftEdgeMode(model),
                alt_kenar_modu = EdgeModePolicy.ResolveBottomEdgeMode(model),
                sag_kenar_modu = EdgeModePolicy.ResolveRightEdgeMode(model.sag_kenar_modu),
                ust_kenar_modu = EdgeModePolicy.ResolveTopEdgeMode(model.ust_kenar_modu),
                kapali_bolgeler = DisabledRegionPolicy.Normalize(model.kapali_bolgeler),
                ebru_ses_duzeyi = EbruSoundPolicy.Resolve(model.ebru_ses_duzeyi),
                ebru_ses_karakteri = EbruSoundCharacterPolicy.Resolve(model.ebru_ses_karakteri),
                uc_parmak_modu = ThreeFingerModePolicy.Resolve(model.uc_parmak_modu),
                yuzey_modu = HybridSurfacePolicy.ResolveSurfaceMode(model.yuzey_modu),
                yuzey_kurulum_tamam = model.yuzey_kurulum_tamam,
                baslangic_varsayilanlari_uygulandi = model.baslangic_varsayilanlari_uygulandi,
                giris_rehberi_kapatildi = model.giris_rehberi_kapatildi,
                hibrit_duyuru_kapatildi = model.hibrit_duyuru_kapatildi,
                hibrit_el = HybridSurfacePolicy.ResolveHandedness(model.hibrit_el),
                hibrit_alt_tik = HybridSurfacePolicy.ResolveBottomPhysicalClick(model),
                hibrit_birincil_ses = HybridSurfacePolicy.ResolvePrimaryRailVolume(model),
                hibrit_ikincil_kenar = HybridSurfacePolicy.ResolveSecondaryRailOptIn(model),
                hibrit_cizim_tetigi = HybridSurfacePolicy.ResolveDrawTrigger(model.hibrit_cizim_tetigi),
                hibrit_bolge_modlari = model.hibrit_bolge_modlari,
                hibrit_cozulmus_bolgeler = HybridSurfacePolicy.ResolveAllZoneModes(model),
                jest_bekleme_ms = GestureCooldownPolicy.ResolveMs(model.jest_bekleme_ms),
                jest_tanima_sikiligi = GestureStrictnessPolicy.ResolvePercent(model.jest_tanima_sikiligi),
                hibrit_cerceve_duzeni = HybridFrameLayoutPolicy.Normalize(model.hibrit_cerceve_duzeni),
                tap_bekleme_ms = TouchTunablesPolicy.ResolveTapTimeoutMs(model.tap_bekleme_ms),
                basili_tutma_ms = TouchTunablesPolicy.ResolveHoldMs(model.basili_tutma_ms),
                kenar_surgu_hassasiyet = TouchTunablesPolicy.ResolveEdgeSensitivity(model.kenar_surgu_hassasiyet),
                pad_genislik_mm = TouchTunablesPolicy.ResolvePadWidthMm(model.pad_genislik_mm),
                pad_yukseklik_mm = TouchTunablesPolicy.ResolvePadHeightMm(model.pad_yukseklik_mm),
                halka_menu_tetik = RadialMenuTriggerPolicy.ResolveTrigger(model.halka_menu_tetik),
                halka_menu_geri_ileri_koru = model.halka_menu_geri_ileri_koru,
                halka_menu_slotlar = RadialMenuTriggerPolicy.NormalizePinnedSlots(model.halka_menu_slotlar) ?? new string?[8],
                gizli_one_getir = model.gizli_one_getir,
                hata_sonrasi_arkaya_at = model.hata_sonrasi_arkaya_at,
                hata_sonrasi_arkaya_bekle_ms = Math.Clamp(model.hata_sonrasi_arkaya_bekle_ms <= 0 ? 1000 : model.hata_sonrasi_arkaya_bekle_ms, 200, 5000)
            },
            counts = new { gestures, macros, bindings, sounds }
        };
    }

    public async Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        return method switch
        {
            "app.bootstrap" => BuildStatePayload(),
            "app.setMode" => SetMode(payload),
            "app.reloadSettings" => ReloadSettings(),
            "app.openClassicUi" => OpenClassicUi(),
            "app.exit" => ExitApp(),
            "settings.patch" => PatchSettings(payload),
            "settings.previewEbruSound" => PreviewEbruSound(payload),
            "settings.previewRadialMenu" => PreviewRadialMenu(),
            "ui.setPassiveTelemetry" => SetPassiveTelemetry(payload),
            "clipboard.setupRecommended" => new { message = ClipboardSetup.Apply() },
            "clipboard.list" => BuildClipboardList(),
            "clipboard.setText" => SetClipboardSlotText(payload),
            "clipboard.setFromPath" => SetClipboardSlotFromPath(payload),
            "clipboard.pasteFromSystem" => PasteToClipboardSlot(payload),
            "clipboard.copyToSystem" => CopyFromClipboardSlot(payload),
            "clipboard.clearSlot" => ClearClipboardSlot(payload),
            "clipboard.clearAll" => ClearAllClipboardSlots(),
            "clipboard.openHistoryLog" => OpenClipboardHistoryLog(),
            "clipboard.clearHistoryLog" => ClearClipboardHistoryLog(),
            "clipboard.openPracticeWindows" => OpenClipboardPracticeWindows(),
            "sound.list" => BuildSoundList(),
            "sound.addDialog" => await AddSoundFromDialogAsync(),
            "sound.addPath" => AddSoundFromPath(payload),
            "sound.update" => UpdateSound(payload),
            "sound.bindTrigger" => BindSoundTrigger(payload),
            "sound.unbindTrigger" => UnbindSoundTrigger(payload),
            "sound.delete" => DeleteSound(payload),
            "sound.play" => await PlaySoundAsync(payload),
            "sound.stopAll" => StopAllSounds(),
            "logs.snapshot" => BuildLogsSnapshot(payload),
            "logs.clearView" => ClearLogsView(),
            "logs.openFolder" => OpenLogsFolder(),
            "logs.openFailureBundle" => OpenFailureBundle(payload),
            "dialog.pickPath" => await PickPathFromDialogAsync(payload),
            _ => throw new InvalidOperationException("Unknown bridge method: " + method)
        };
    }

    private object SetMode(JsonElement? payload)
    {
        string? raw = payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object && payload.Value.TryGetProperty("mode", out var m)
            ? m.GetString()
            : null;
        if (!Enum.TryParse<CalismaModu>(raw, ignoreCase: true, out var mode))
            throw new InvalidOperationException("Invalid working mode: " + (raw ?? ""));
        Program.SetMode(mode);
        return BuildStatePayload();
    }

    private object ReloadSettings()
    {
        var result = AyarlarYoneticisi.Yukle();
        if (!result.Basarili)
            throw new InvalidOperationException(result.Hata ?? "Could not read settings.");
        try { WindowsMacroRuntime.Profile.Reload(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "settings.profile-reload", "Could not reload profile.", error: ex);
        }
        Program.Tuval?.SablonlariYenidenYukle();
        UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        Program.RefreshClickGuard();
        Program.RadialMenu.Configure(
            AyarlarYoneticisi.AktifAyarlar.halka_menu_tetik,
            AyarlarYoneticisi.AktifAyarlar.halka_menu_geri_ileri_koru,
            AyarlarYoneticisi.AktifAyarlar.halka_menu_slotlar);
        return BuildStatePayload();
    }

    private object OpenClassicUi()
    {
        Program.SettingsHost?.OpenClassicUi();
        return new { opened = true };
    }

    private object ExitApp()
    {
        Program.ExitApplication();
        return new { exiting = true };
    }

    private object PatchSettings(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Settings update object is required.");

        var obj = payload.Value;
        bool themeChanged = false;
        bool clickGuardChanged = false;
        bool blockGesturesChanged = false;
        bool soundBroadcastChanged = false;
        bool clipboardListenerChanged = false;
        bool surfaceModeChanged = false;
        bool radialChanged = false;

        if (obj.TryGetProperty("startWithWindows", out var startWin) && startWin.ValueKind is JsonValueKind.True or JsonValueKind.False)
            SetStartWithWindows(startWin.GetBoolean());

        var result = AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            if (TryGetBool(obj, "bloke_jestleri", out bool b1)) { model.bloke_jestleri = b1; blockGesturesChanged = true; }
            if (TryGetBool(obj, "iki_parmak_yakinlastirma_engelle", out bool b10)) { model.iki_parmak_yakinlastirma_engelle = b10; blockGesturesChanged = true; }
            if (TryGetBool(obj, "iki_parmak_kaydirma_engelle", out bool b11)) { model.iki_parmak_kaydirma_engelle = b11; blockGesturesChanged = true; }
            if (TryGetBool(obj, "iki_parmak_tik_engelle", out bool b12)) { model.iki_parmak_tik_engelle = b12; blockGesturesChanged = true; }
            if (TryGetBool(obj, "imlec_yakalama", out bool b2)) { model.imlec_yakalama = b2; clickGuardChanged = true; }
            if (TryGetBool(obj, "tik_engelleme", out bool b3))
            {
                if (model.fiziksel_tik_engelleme == null)
                    model.fiziksel_tik_engelleme = model.tik_engelleme;
                model.tik_engelleme = b3;
                clickGuardChanged = true;
            }
            if (TryGetBool(obj, "fiziksel_tik_engelleme", out bool bPhys)) { model.fiziksel_tik_engelleme = bPhys; clickGuardChanged = true; }
            if (TryGetBool(obj, "tepsiye_kucult", out bool b4)) model.tepsiye_kucult = b4;
            if (TryGetBool(obj, "tepside_baslat", out bool b5)) model.tepside_baslat = b5;
            if (TryGetBool(obj, "oyun_korumasi", out bool b6)) model.oyun_korumasi = b6;
            if (TryGetBool(obj, "gizli_one_getir", out bool bGhost)) model.gizli_one_getir = bGhost;
            if (TryGetBool(obj, "hata_sonrasi_arkaya_at", out bool bErrBehind)) model.hata_sonrasi_arkaya_at = bErrBehind;
            if (TryGetStringOrInt(obj, "hata_sonrasi_arkaya_bekle_ms", out string? sErrWait)
                && int.TryParse(sErrWait, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int errWait))
                model.hata_sonrasi_arkaya_bekle_ms = Math.Clamp(errWait, 200, 5000);
            if (TryGetBool(obj, "pano_onizleme", out bool b7)) model.pano_onizleme = b7;
            if (TryGetString(obj, "pano_overlay_konum", out string? sClipPos) && sClipPos != null)
                model.pano_overlay_konum = ClipboardPolicy.NormalizeOverlayPosition(sClipPos);
            if (TryGetString(obj, "pano_temizleme_modu", out string? sClipClear) && sClipClear != null)
                model.pano_temizleme_modu = ClipboardPolicy.NormalizeClearMode(sClipClear);
            if (TryGetStringOrInt(obj, "pano_temizleme_dk", out string? sClipMin)
                && int.TryParse(sClipMin, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int clipMin))
                model.pano_temizleme_dk = ClipboardPolicy.NormalizeClearMinutes(clipMin);
            if (TryGetString(obj, "pano_tumunu_sil_onay", out string? sClipConfirm) && sClipConfirm != null)
                model.pano_tumunu_sil_onay = ClipboardPolicy.NormalizeClearAllConfirm(sClipConfirm);
            if (TryGetBool(obj, "pano_otomatik_yakala", out bool bClipAuto))
            {
                model.pano_otomatik_yakala = bClipAuto;
                clipboardListenerChanged = true;
            }
            if (TryGetBool(obj, "pano_gecmis_log", out bool bClipLog)) model.pano_gecmis_log = bClipLog;
            if (TryGetBool(obj, "pano_gecmis_gorsel_kaydet", out bool bClipImg)) model.pano_gecmis_gorsel_kaydet = bClipImg;
            if (TryGetBool(obj, "ses_yayin", out bool b8)) { model.ses_yayin = b8; soundBroadcastChanged = true; }
            if (TryGetBool(obj, "ses_yayin_mikrofon", out bool bMic)) { model.ses_yayin_mikrofon = bMic; soundBroadcastChanged = true; }
            if (TryGetBool(obj, "ses_oyunlarda", out bool b9)) model.ses_oyunlarda = b9;
            if (TryGetString(obj, "baslangic_modu", out string? s1) && s1 != null) model.baslangic_modu = s1;
            if (TryGetString(obj, "tema", out string? s2) && s2 != null) { model.tema = s2; themeChanged = true; }
            if (TryGetString(obj, "dil", out string? sDil) && sDil != null) model.dil = UiLanguagePolicy.NormalizeForStorage(sDil);
            if (TryGetString(obj, "sol_kenar_modu", out string? s3) && s3 != null && EdgeModePolicy.IsValid(s3)) EdgeModePolicy.ApplyLeftEdgeMode(model, s3);
            if (TryGetString(obj, "alt_kenar_modu", out string? s4) && s4 != null) EdgeModePolicy.ApplyBottomEdgeMode(model, s4);
            if (TryGetString(obj, "sag_kenar_modu", out string? s5) && EdgeModePolicy.IsValid(s5)) model.sag_kenar_modu = s5;
            if (TryGetString(obj, "ust_kenar_modu", out string? s7) && EdgeModePolicy.IsValidHorizontal(s7)) model.ust_kenar_modu = s7;
            if (TryGetStringOrInt(obj, "ebru_ses_duzeyi", out string? s6) && EbruSoundPolicy.IsValid(s6))
                model.ebru_ses_duzeyi = EbruSoundPolicy.NormalizeForStorage(s6);
            if (TryGetString(obj, "ebru_ses_karakteri", out string? s9) && EbruSoundCharacterPolicy.IsValid(s9))
                model.ebru_ses_karakteri = EbruSoundCharacterPolicy.NormalizeForStorage(s9);
            if (TryGetStringOrInt(obj, "jest_bekleme_ms", out string? sCooldown)
                && int.TryParse(sCooldown, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int cooldownMs))
                model.jest_bekleme_ms = GestureCooldownPolicy.NormalizeForStorage(cooldownMs);
            if (TryGetStringOrInt(obj, "jest_tanima_sikiligi", out string? sStrict)
                && int.TryParse(sStrict, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int strictPct))
                model.jest_tanima_sikiligi = GestureStrictnessPolicy.NormalizeForStorage(strictPct);
            if (TryGetStringOrInt(obj, "tap_bekleme_ms", out string? sTap)
                && int.TryParse(sTap, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int tapMs))
                model.tap_bekleme_ms = TouchTunablesPolicy.NormalizeTapTimeoutMs(tapMs);
            if (TryGetStringOrInt(obj, "basili_tutma_ms", out string? sHold)
                && int.TryParse(sHold, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int holdMs))
                model.basili_tutma_ms = TouchTunablesPolicy.NormalizeHoldMs(holdMs);
            if (TryGetStringOrInt(obj, "kenar_surgu_hassasiyet", out string? sSens)
                && double.TryParse(sSens, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sensVal))
                model.kenar_surgu_hassasiyet = TouchTunablesPolicy.NormalizeEdgeSensitivity(sensVal);
            else if (obj.TryGetProperty("kenar_surgu_hassasiyet", out var sensProp) && sensProp.ValueKind == JsonValueKind.Number && sensProp.TryGetDouble(out double sensNum))
                model.kenar_surgu_hassasiyet = TouchTunablesPolicy.NormalizeEdgeSensitivity(sensNum);
            if (TryGetStringOrInt(obj, "pad_genislik_mm", out string? sPadW)
                && int.TryParse(sPadW, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int padW))
                model.pad_genislik_mm = TouchTunablesPolicy.NormalizePadWidthMm(padW);
            if (TryGetStringOrInt(obj, "pad_yukseklik_mm", out string? sPadH)
                && int.TryParse(sPadH, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int padH))
                model.pad_yukseklik_mm = TouchTunablesPolicy.NormalizePadHeightMm(padH);
            if (TryGetString(obj, "halka_menu_tetik", out string? sRadial))
            {
                string trimmed = sRadial?.Trim() ?? "";
                string resolved = RadialMenuTriggerPolicy.ResolveTrigger(trimmed);
                if (trimmed.Length > 0
                    && !string.Equals(trimmed, RadialMenuTriggerPolicy.Off, StringComparison.OrdinalIgnoreCase)
                    && resolved == RadialMenuTriggerPolicy.Off)
                {
                    throw new InvalidOperationException("Invalid shortcut. Examples: Ctrl+Q, Alt+Space, Ctrl+Shift+M, or F8 (single letters are not allowed).");
                }
                model.halka_menu_tetik = resolved == RadialMenuTriggerPolicy.Off ? null : resolved;
                radialChanged = true;
            }
            if (TryGetBool(obj, "halka_menu_geri_ileri_koru", out bool bRadialBack))
            {
                model.halka_menu_geri_ileri_koru = bRadialBack;
                radialChanged = true;
            }
            if (obj.TryGetProperty("halka_menu_slotlar", out var slotsProp))
            {
                if (slotsProp.ValueKind == JsonValueKind.Null)
                {
                    model.halka_menu_slotlar = null;
                    radialChanged = true;
                }
                else if (slotsProp.ValueKind == JsonValueKind.Array)
                {
                    var arr = new string?[8];
                    int idx = 0;
                    foreach (var el in slotsProp.EnumerateArray())
                    {
                        if (idx >= 8) break;
                        arr[idx++] = el.ValueKind == JsonValueKind.String ? el.GetString() : null;
                    }
                    model.halka_menu_slotlar = RadialMenuTriggerPolicy.NormalizePinnedSlots(arr);
                    radialChanged = true;
                }
            }
            if (TryGetString(obj, "uc_parmak_modu", out string? s8) && ThreeFingerModePolicy.IsValid(s8))
            {
                model.uc_parmak_modu = s8 == "Discrete" ? null : s8;
                if (!ThreeFingerModePolicy.IsDrag(s8))
                    Program.ThreeFingerDrag.ForceRelease("mode-changed");
            }
            if (obj.TryGetProperty("kapali_bolgeler", out var disabledProp) && disabledProp.ValueKind == JsonValueKind.Array)
            {
                var list = new List<int>();
                foreach (var item in disabledProp.EnumerateArray())
                    if (item.TryGetInt32(out int r)) list.Add(r);
                model.kapali_bolgeler = DisabledRegionPolicy.NormalizeForStorage(list);
            }
            if (TryGetString(obj, "yuzey_modu", out string? sSurface) && sSurface != null)
            {
                model.yuzey_modu = HybridSurfacePolicy.NormalizeSurfaceModeForStorage(sSurface);
                surfaceModeChanged = true;
                clickGuardChanged = true;
                blockGesturesChanged = true;
            }
            if (TryGetBool(obj, "yuzey_kurulum_tamam", out bool bSetup)) model.yuzey_kurulum_tamam = bSetup;
            if (TryGetBool(obj, "giris_rehberi_kapatildi", out bool bOnboardDone)) model.giris_rehberi_kapatildi = bOnboardDone;
            if (TryGetBool(obj, "hibrit_duyuru_kapatildi", out bool bAnn)) model.hibrit_duyuru_kapatildi = bAnn;
            if (TryGetString(obj, "hibrit_el", out string? sHand) && sHand != null)
                HybridSurfacePolicy.ApplyHandednessMirror(model, sHand);
            if (TryGetBool(obj, "hibrit_alt_tik", out bool bBottom))
                model.hibrit_alt_tik = bBottom ? null : false;
            if (TryGetBool(obj, "hibrit_birincil_ses", out bool bVol))
            {
                model.hibrit_birincil_ses = bVol ? null : false;
                if (HybridSurfacePolicy.ResolveHandedness(model.hibrit_el) == HybridSurfacePolicy.HandLeft)
                    model.sag_kenar_modu = bVol ? "Volume" : "CustomMacro";
                else
                    EdgeModePolicy.ApplyLeftEdgeMode(model, bVol ? "Volume" : "CustomMacro");
            }
            if (TryGetBool(obj, "hibrit_ikincil_kenar", out bool bSec))
                model.hibrit_ikincil_kenar = bSec;
            if (TryGetString(obj, "hibrit_cizim_tetigi", out string? sDraw) && sDraw != null)
                model.hibrit_cizim_tetigi = HybridSurfacePolicy.NormalizeDrawTriggerForStorage(sDraw);
            if (obj.TryGetProperty("hibrit_bolge_modlari", out var zoneProp) && zoneProp.ValueKind == JsonValueKind.Object)
            {
                var map = model.hibrit_bolge_modlari != null
                    ? new Dictionary<string, string>(model.hibrit_bolge_modlari, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var prop in zoneProp.EnumerateObject())
                {
                    if (!HybridSurfacePolicy.ConfigurableZones.Contains(prop.Name, StringComparer.Ordinal)) continue;
                    if (prop.Value.ValueKind == JsonValueKind.Null)
                        map.Remove(prop.Name);
                    else if (prop.Value.ValueKind == JsonValueKind.String
                        && HybridSurfacePolicy.TryParseZoneMode(prop.Value.GetString(), out var zMode))
                        map[prop.Name] = HybridSurfacePolicy.ZoneModeToString(zMode);
                }
                model.hibrit_bolge_modlari = map.Count == 0 ? null : map;
            }
            if (obj.TryGetProperty("hibrit_cerceve_duzeni", out var layoutProp))
            {
                if (layoutProp.ValueKind == JsonValueKind.Null)
                {
                    model.hibrit_cerceve_duzeni = null;
                }
                else if (layoutProp.ValueKind == JsonValueKind.Object)
                {
                    var cur = HybridFrameLayoutPolicy.Normalize(model.hibrit_cerceve_duzeni);
                    double ReadD(string name, double fallback)
                        => layoutProp.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) ? d : fallback;
                    model.hibrit_cerceve_duzeni = HybridFrameLayoutPolicy.NormalizeForStorage(new HybridFrameLayout
                    {
                        TopHeightPct = ReadD("topHeightPct", cur.TopHeightPct),
                        LeftWidthPct = ReadD("leftWidthPct", cur.LeftWidthPct),
                        RightWidthPct = ReadD("rightWidthPct", cur.RightWidthPct),
                        K1WidthPct = ReadD("k1WidthPct", cur.K1WidthPct),
                        K2WidthPct = ReadD("k2WidthPct", cur.K2WidthPct),
                        K1HeightPct = ReadD("k1HeightPct", cur.K1HeightPct),
                        K2HeightPct = ReadD("k2HeightPct", cur.K2HeightPct),
                        LeftBottomGapPct = ReadD("leftBottomGapPct", cur.LeftBottomGapPct),
                        RightBottomGapPct = ReadD("rightBottomGapPct", cur.RightBottomGapPct)
                    });
                }
            }
        });

        if (!result.Basarili)
            throw new InvalidOperationException(result.Hata ?? "Ayarlar kaydedilemedi.");

        if (surfaceModeChanged)
        {
            Program.HybridEngine.Reset();
            Program.Tuval?.UpdateTray();
        }
        Program.HybridEngine.Layout = HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni);
        Program.HybridEngine.PadWidthMm = TouchTunablesPolicy.ResolvePadWidthMm(AyarlarYoneticisi.AktifAyarlar.pad_genislik_mm);
        Program.HybridEngine.PadHeightMm = TouchTunablesPolicy.ResolvePadHeightMm(AyarlarYoneticisi.AktifAyarlar.pad_yukseklik_mm);
        if (clickGuardChanged)
        {
            Program.CancelInput("cursor-setting-changed");
            Program.RefreshClickGuard();
        }
        if (radialChanged)
        {
            Program.RadialMenu.Configure(
                AyarlarYoneticisi.AktifAyarlar.halka_menu_tetik,
                AyarlarYoneticisi.AktifAyarlar.halka_menu_geri_ileri_koru,
                AyarlarYoneticisi.AktifAyarlar.halka_menu_slotlar);
        }
        if (blockGesturesChanged && Program.Mode == CalismaModu.Etkin)
            Program.SetMode(Program.Mode);
        if (themeChanged)
            UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        if (soundBroadcastChanged)
        {
            var copy = AyarlarYoneticisi.KopyaAl();
            _ = Task.Run(() => SoundEngine.Board.ApplyAsync(copy));
        }
        if (clipboardListenerChanged)
        {
            Program.SetClipboardListener(ClipboardLayer.IsActiveMode && AyarlarYoneticisi.AktifAyarlar.pano_otomatik_yakala);
        }

        return BuildStatePayload();
    }

    private object SetPassiveTelemetry(JsonElement? payload)
    {
        bool active = false;
        if (payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object)
            TryGetBool(payload.Value, "active", out active);
        Program.SetOnboardingPassiveMode(active);
        return new { active };
    }

    private object PreviewEbruSound(JsonElement? payload)
    {
        var current = AyarlarYoneticisi.AktifAyarlar;
        string? rawChar = null;
        string? rawLevel = null;
        if (payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object)
        {
            TryGetString(payload.Value, "character", out rawChar);
            TryGetStringOrInt(payload.Value, "level", out rawLevel);
        }

        string charResolved = EbruSoundCharacterPolicy.Resolve(rawChar ?? current.ebru_ses_karakteri);
        string levelResolved = EbruSoundPolicy.Resolve(rawLevel ?? current.ebru_ses_duzeyi);
        float gain = levelResolved == "Kapali"
            ? EbruSoundPolicy.GainOf(EbruSoundPolicy.DefaultPercent.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : EbruSoundPolicy.GainOf(levelResolved);
        var profile = charResolved == "Basit" ? EbruSoundProfile.Basit : EbruSoundProfile.Ebru;
        EbruAudioEngine.PlayPreview(profile, gain);
        return new { played = true, character = charResolved, level = levelResolved };
    }

    private object PreviewRadialMenu()
    {
        Program.RadialMenu.ShowToggleAtCursor("Otomatik (aktif uygulama + genel)");
        return new { opened = true };
    }

    private object[] BuildClipboardSlotDtos()
    {
        var service = _clipboardFactory();
        var slots = new List<object>(ClipboardSlotService.SlotCount);
        for (int s = 1; s <= ClipboardSlotService.SlotCount; s++)
        {
            var p = service.Preview(s);
            slots.Add(new
            {
                slot = p.Slot,
                filled = p.Filled,
                kind = p.Kind,
                textPreview = p.TextPreview,
                fullText = service.GetFullText(s),
                imageDataUrl = service.GetImageDataUrl(s),
                bytes = p.Bytes,
                zoneStatus = ClipboardLayer.ResolveSlotStatus(s, AyarlarYoneticisi.AktifAyarlar)
            });
        }
        return slots.ToArray();
    }

    private object BuildClipboardList() => new { slots = BuildClipboardSlotDtos() };

    private static int ReadRequiredSlot(JsonElement? payload) =>
        payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object && payload.Value.TryGetProperty("slot", out var sEl) && sEl.ValueKind == JsonValueKind.Number
            ? sEl.GetInt32()
            : throw new InvalidOperationException("Slot number is required.");

    private object SetClipboardSlotText(JsonElement? payload)
    {
        int slot = ReadRequiredSlot(payload);
        string text = payload.HasValue && payload.Value.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String
            ? tEl.GetString() ?? ""
            : "";
        var result = _clipboardFactory().SetText(slot, text);
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private object SetClipboardSlotFromPath(JsonElement? payload)
    {
        int slot = ReadRequiredSlot(payload);
        string path = payload.HasValue && payload.Value.TryGetProperty("path", out var pEl) && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString() ?? ""
            : "";
        string ext = Path.GetExtension(path.Trim().Trim('"')).ToLowerInvariant();
        bool isImage = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";
        var service = _clipboardFactory();
        var result = isImage ? service.SetImageFromFile(slot, path) : service.SetFileDrop(slot, path);
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private object PasteToClipboardSlot(JsonElement? payload)
    {
        int slot = ReadRequiredSlot(payload);
        var result = _clipboardFactory().CaptureFromSystemClipboard(slot);
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private object CopyFromClipboardSlot(JsonElement? payload)
    {
        int slot = ReadRequiredSlot(payload);
        var result = _clipboardFactory().Load(slot);
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private object ClearClipboardSlot(JsonElement? payload)
    {
        int slot = ReadRequiredSlot(payload);
        var result = _clipboardFactory().Clear(slot);
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private object ClearAllClipboardSlots()
    {
        var result = _clipboardFactory().ClearAll();
        return new { ok = result.Status != AutomationStatus.Failed, message = result.Message, slots = BuildClipboardSlotDtos() };
    }

    private static object OpenClipboardHistoryLog()
    {
        bool ok = ClipboardHistoryLog.Default.OpenLocation();
        return new { ok, path = ClipboardHistoryLog.Default.LogFilePath, message = ok ? "Opened clipboard history folder." : "Could not open clipboard history folder." };
    }

    private static object ClearClipboardHistoryLog()
    {
        var res = ClipboardHistoryLog.Default.ClearAll();
        return new { ok = res.Ok, deletedCount = res.DeletedCount, failedCount = res.FailedCount, message = res.Message };
    }

    private static object OpenClipboardPracticeWindows()
    {
        void Launch() => ClipboardPracticeWindows.OpenAll(() =>
            Program.SettingsHost?.PostEvent("clipboard.practiceCompleted", new { completed = true }));

        var tuval = Program.Tuval;
        if (tuval != null && !tuval.IsDisposed && tuval.IsHandleCreated)
        {
            if (tuval.InvokeRequired)
                tuval.BeginInvoke(Launch);
            else
                Launch();
        }
        else
        {
            Launch();
        }
        return new { opened = true };
    }

    private object BuildSoundList(string? warning = null)
    {
        var library = _soundLibraryFactory();
        var items = library.Items;
        var doc = SafeProfileSnapshot();
        var defs = SafeAutomationDefs();

        var enriched = items.Select(item =>
        {
            string macroStoreId = SoundMacroId(item.Id);
            bool hasMacro = defs.Any(d => string.Equals(d.Id, macroStoreId, StringComparison.OrdinalIgnoreCase));
            var boundTriggers = new List<object>();
            if (doc != null)
            {
                var profileMacroIds = doc.Macros
                    .Where(m => m.Kind == ProfileMacroKind.System && string.Equals(m.StoreId, macroStoreId, StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.Id)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var b in doc.Bindings.Where(b => b.Enabled && profileMacroIds.Contains(b.MacroId)))
                {
                    boundTriggers.Add(new { bindingId = b.Id, label = FormatSoundTriggerLabel(b.TriggerRef, doc) });
                }
            }
            return new
            {
                id = item.Id,
                name = item.Name,
                fileName = item.FileName,
                gain = item.Gain,
                mode = item.Mode.ToString(),
                loop = item.Loop,
                macroId = macroStoreId,
                hasMacro,
                boundTriggers = boundTriggers.ToArray()
            };
        }).ToArray();

        var bState = SoundEngine.BoardCreated
            ? SoundEngine.Board.GetBroadcastState()
            : new SoundBoard.BroadcastStateSnapshot(false, false, false, null, SoundBoard.StatusOff);

        return new
        {
            items = enriched,
            broadcastStatus = bState.StatusText,
            broadcastState = new
            {
                outputReady = bState.OutputReady,
                microphoneRequested = bState.MicrophoneRequested,
                microphoneConnected = bState.MicrophoneConnected,
                warning = bState.Warning,
                statusText = bState.StatusText
            },
            error = library.Error,
            warning
        };
    }

    private static string SoundMacroId(string soundId) => "snd-" + soundId;

    private static ProfileDocument? SafeProfileSnapshot()
    {
        try { return WindowsMacroRuntime.Profile.Snapshot(); }
        catch { return null; }
    }

    private static IReadOnlyList<AutomationMacroDefinition> SafeAutomationDefs()
    {
        try { return WindowsMacroRuntime.Service.AutomationDefinitions; }
        catch { return Array.Empty<AutomationMacroDefinition>(); }
    }

    private static string FormatSoundTriggerLabel(TriggerRef t, ProfileDocument? doc = null) => t.Kind switch
    {
        TriggerKind.RegionHold => $"Zone {t.Region} Hold",
        TriggerKind.RegionTap => t.Count > 1 ? $"Zone {t.Region} ({t.Count}× Tap)" : $"Zone {t.Region} Tap",
        TriggerKind.RegionFlick => $"Zone {t.Region} Flick ({t.Direction})",
        TriggerKind.CornerTap => $"Corner {t.Region}",
        TriggerKind.MultiTap => $"{t.Fingers}-Finger Tap",
        TriggerKind.MultiSwipe => $"{t.Fingers}-Finger Swipe ({t.Direction})",
        TriggerKind.Gesture => doc?.Gestures.FirstOrDefault(g => string.Equals(g.Id, t.GestureId, StringComparison.Ordinal))?.Name is { Length: > 0 } gName
            ? $"Gesture • {gName}"
            : t.ToString(),
        _ => t.ToString()
    };

    private static TriggerRef ParseSoundTrigger(JsonElement trigEl)
    {
        string kindStr = trigEl.TryGetProperty("kind", out var kEl) && kEl.ValueKind == JsonValueKind.String ? kEl.GetString() ?? "" : "";
        int region = trigEl.TryGetProperty("region", out var rEl) && rEl.ValueKind == JsonValueKind.Number ? rEl.GetInt32() : 1;
        int count = trigEl.TryGetProperty("count", out var cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt32() : 1;
        int fingers = trigEl.TryGetProperty("fingers", out var fEl) && fEl.ValueKind == JsonValueKind.Number ? fEl.GetInt32() : 3;
        string dirStr = trigEl.TryGetProperty("direction", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() ?? "Right" : "Right";
        var dir = Enum.TryParse<SwipeDirection>(dirStr, ignoreCase: true, out var parsedDir) ? parsedDir : SwipeDirection.Right;
        return kindStr switch
        {
            "RegionHold" => TriggerRef.Hold(Math.Clamp(region, 1, 9)),
            "RegionTap" => TriggerRef.Tap(Math.Clamp(region, 1, 9), Math.Max(1, count)),
            "CornerTap" => TriggerRef.Corner(Math.Clamp(region, 1, 4)),
            "MultiTap" => TriggerRef.MultiTap(Math.Clamp(fingers, 3, 4), Math.Max(1, count)),
            "MultiSwipe" => TriggerRef.MultiSwipe(Math.Clamp(fingers, 3, 4), dir),
            _ => throw new InvalidOperationException("Unsupported trigger type: " + kindStr)
        };
    }

    private object UpdateSound(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object
            || !payload.Value.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Sound ID to update is required.");

        var obj = payload.Value;
        string id = idEl.GetString() ?? "";
        var library = _soundLibraryFactory();
        var existing = library.Items.FirstOrDefault(i => i.Id == id)
            ?? throw new InvalidOperationException("Sound not found.");

        string name = TryGetString(obj, "name", out var nStr) && !string.IsNullOrWhiteSpace(nStr) ? nStr.Trim() : existing.Name;
        double gain = existing.Gain;
        if (obj.TryGetProperty("gain", out var gEl) && gEl.ValueKind == JsonValueKind.Number && gEl.TryGetDouble(out double gVal))
            gain = Math.Clamp(gVal, 0.1, 2.0);
        SoundRepeatMode mode = existing.Mode;
        if (TryGetString(obj, "mode", out var mStr) && Enum.TryParse<SoundRepeatMode>(mStr, ignoreCase: true, out var mParsed))
            mode = mParsed;
        bool loop = TryGetBool(obj, "loop", out bool lVal) ? lVal : existing.Loop;

        var updatedItem = existing with { Name = name, Gain = gain, Mode = mode, Loop = loop };
        string? err = library.Update(updatedItem, out string? oldName);
        if (err != null) throw new InvalidOperationException(err);

        var refreshed = library.Items.FirstOrDefault(i => i.Id == id);
        if (refreshed != null && oldName != null && !string.Equals(oldName, refreshed.Name, StringComparison.Ordinal))
        {
            SyncRenamedSoundMacros(id, oldName, refreshed.Name);
        }

        Program.SettingsHost?.NotifyStateChanged();
        return BuildSoundList();
    }

    private static void SyncRenamedSoundMacros(string soundId, string oldName, string newName)
    {
        try
        {
            string ownMacroId = SoundMacroId(soundId);
            var service = WindowsMacroRuntime.Service;
            foreach (var def in service.AutomationDefinitions)
            {
                if (def.Target.Technology != AutomationTechnology.System) continue;
                bool macroChanged = false;
                var nextSteps = new List<AutomationStep>(def.Steps.Count);
                foreach (var step in def.Steps)
                {
                    if (step.Kind == WindowsStepKind.SystemCommand
                        && SystemCommandCall.TryParse(step.Text, out var call, out _)
                        && call.Id is "sound.play" or "sound.stop"
                        && call.Args.TryGetValue("sound", out var refName)
                        && string.Equals(refName, oldName, StringComparison.OrdinalIgnoreCase))
                    {
                        var nextArgs = new Dictionary<string, string>(call.Args, StringComparer.Ordinal) { ["sound"] = newName };
                        nextSteps.Add(step with { Text = new SystemCommandCall(call.Id, nextArgs).ToJson() });
                        macroChanged = true;
                    }
                    else
                    {
                        nextSteps.Add(step);
                    }
                }
                string nextTitle = string.Equals(def.Id, ownMacroId, StringComparison.OrdinalIgnoreCase)
                    ? "Sound: " + newName
                    : def.Name;
                if (macroChanged || !string.Equals(nextTitle, def.Name, StringComparison.Ordinal))
                {
                    var copy = new AutomationMacroDefinition
                    {
                        Id = def.Id,
                        Name = nextTitle,
                        ExecutionPolicy = def.ExecutionPolicy,
                        BringToFrontBeforeRun = def.BringToFrontBeforeRun,
                        WindowScope = def.WindowScope,
                        ExtraWindows = new List<WindowsExtraWindow>(def.ExtraWindows),
                        SuppressWindowRescue = def.SuppressWindowRescue,
                        LaunchIfNotRunning = def.LaunchIfNotRunning,
                        LaunchArguments = def.LaunchArguments,
                        LaunchTimeoutMs = def.LaunchTimeoutMs,
                        Target = def.Target,
                        Steps = nextSteps
                    };
                    service.Save(copy);
                }
            }
            WindowsMacroRuntime.Profile.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "sound.rename-sync", "Could not propagate sound rename to macros.", error: ex);
        }
    }

    private object BindSoundTrigger(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object
            || !payload.Value.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Sound ID is required.");

        var obj = payload.Value;
        string id = idEl.GetString() ?? "";
        var item = _soundLibraryFactory().Items.FirstOrDefault(i => i.Id == id)
            ?? throw new InvalidOperationException("Sound not found.");

        bool macroOnly = TryGetBool(obj, "macroOnly", out bool mo) && mo;
        string conflictMode = TryGetString(obj, "conflictMode", out var cm) && cm != null ? cm.Trim().ToLowerInvariant() : "alternative";

        string macroStoreId = SoundMacroId(item.Id);
        var service = WindowsMacroRuntime.Service;
        var profile = WindowsMacroRuntime.Profile;

        var macroDef = new AutomationMacroDefinition
        {
            Id = macroStoreId,
            Name = "Sound: " + item.Name,
            Target = new AutomationTarget(AutomationTechnology.System),
            ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
            BringToFrontBeforeRun = false,
            Steps = new()
            {
                new AutomationStep(
                    WindowsStepKind.SystemCommand,
                    null,
                    new SystemCommandCall("sound.play", new() { ["sound"] = item.Name }).ToJson())
                { Palette = true }
            }
        };
        service.Save(macroDef);
        profile.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions);

        if (macroOnly)
        {
            Program.SettingsHost?.NotifyStateChanged();
            return new { macroOnly = true, macroId = macroStoreId, message = $"Macro created for '{item.Name}'.", list = BuildSoundList() };
        }

        if (!obj.TryGetProperty("trigger", out var trigEl) || trigEl.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("No trigger selected for binding.");

        var requestedTrigger = ParseSoundTrigger(trigEl);
        var doc = profile.Snapshot();
        var profileMacro = doc.Macros.FirstOrDefault(m =>
            m.Kind == ProfileMacroKind.System && string.Equals(m.StoreId, macroStoreId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Ses makrosu profile eklenemedi.");

        var conflicts = doc.Bindings.Where(b =>
            b.Enabled && b.TriggerRef == requestedTrigger && b.ContextCondition.Kind == ContextKind.Global).ToList();

        TriggerRef finalTrigger = requestedTrigger;
        if (conflicts.Count > 0)
        {
            if (conflictMode == "overwrite")
            {
                foreach (var c in conflicts)
                    profile.DeleteBinding(c.Id);
            }
            else
            {
                var alt = BlueprintCatalog.FindAlternativeFreeTrigger(requestedTrigger, doc.Bindings)
                    ?? throw new InvalidOperationException("Selected trigger is busy and no free alternative was found.");
                finalTrigger = alt;
            }
        }

        string bindingId = "snd-bind-" + item.Id + "-" + Guid.NewGuid().ToString("N")[..6];
        profile.SaveBinding(new BindingDefinition
        {
            Id = bindingId,
            TriggerRef = finalTrigger,
            MacroId = profileMacro.Id,
            ContextCondition = new ContextCondition(ContextKind.Global),
            Enabled = true,
            Priority = 0,
            MigrationTrigger = ""
        });

        Program.SettingsHost?.NotifyStateChanged();
        var latestDoc = SafeProfileSnapshot();
        string finalLabel = FormatSoundTriggerLabel(finalTrigger, latestDoc);
        string msg = finalTrigger == requestedTrigger
            ? $"Bound '{item.Name}' → {finalLabel}."
            : $"Requested trigger was busy; bound '{item.Name}' → {finalLabel} instead.";
        return new { macroOnly = false, macroId = macroStoreId, bindingId, triggerLabel = finalLabel, message = msg, list = BuildSoundList() };
    }

    private object UnbindSoundTrigger(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Unbind details are required.");

        var obj = payload.Value;
        var profile = WindowsMacroRuntime.Profile;
        if (TryGetString(obj, "bindingId", out var bindingId) && !string.IsNullOrWhiteSpace(bindingId))
        {
            profile.DeleteBinding(bindingId);
        }
        else if (TryGetString(obj, "id", out var soundId) && !string.IsNullOrWhiteSpace(soundId))
        {
            string macroStoreId = SoundMacroId(soundId);
            var doc = profile.Snapshot();
            var macroIds = doc.Macros
                .Where(m => m.Kind == ProfileMacroKind.System && string.Equals(m.StoreId, macroStoreId, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var b in doc.Bindings.Where(b => macroIds.Contains(b.MacroId)).ToArray())
                profile.DeleteBinding(b.Id);
        }
        Program.SettingsHost?.NotifyStateChanged();
        return BuildSoundList();
    }

    private async Task<object> AddSoundFromDialogAsync()
    {
        string? selectedPath = await PickAudioFileOnUiThreadAsync();
        if (string.IsNullOrWhiteSpace(selectedPath))
            return new { cancelled = true, list = BuildSoundList() };

        var res = _soundLibraryFactory().Add(selectedPath);
        return new
        {
            cancelled = false,
            item = res.Item,
            error = res.Error,
            list = BuildSoundList()
        };
    }

    private object AddSoundFromPath(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object || !payload.Value.TryGetProperty("path", out var pEl) || pEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Ses dosya yolu gerekli.");
        string path = pEl.GetString() ?? "";
        string? name = payload.Value.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
        var res = _soundLibraryFactory().Add(path, name);
        return new
        {
            item = res.Item,
            error = res.Error,
            list = BuildSoundList()
        };
    }

    private object DeleteSound(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object || !payload.Value.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Sound ID to delete is required.");
        string id = idEl.GetString() ?? "";
        string? error = _soundLibraryFactory().Remove(id, out string? warning);
        if (error != null)
            throw new InvalidOperationException(error);
        return BuildSoundList(warning);
    }

    private static async Task<object> PlaySoundAsync(JsonElement? payload)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object || !payload.Value.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Sound ID to play is required.");
        string id = idEl.GetString() ?? "";
        bool monitorOnly = !payload.Value.TryGetProperty("monitorOnly", out var mEl) || mEl.ValueKind != JsonValueKind.False;
        var result = await SoundEngine.Board.PlayAsync(id, monitorOnly);
        return new { status = result.Status.ToString(), message = result.Message };
    }

    private static object StopAllSounds()
    {
        var result = SoundEngine.Board.StopAll();
        return new { status = result.Status.ToString(), message = result.Message };
    }

    private object BuildLogsSnapshot(JsonElement? payload)
    {
        bool[] enabled = { true, true, true, true, true, true };
        bool warningsOnly = false;
        string query = "";
        int limit = 200;

        if (payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object)
        {
            var obj = payload.Value;
            if (obj.TryGetProperty("categories", out var catEl) && catEl.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var item in catEl.EnumerateArray())
                {
                    if (i < enabled.Length && item.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        enabled[i] = item.GetBoolean();
                    i++;
                }
            }
            if (obj.TryGetProperty("warningsOnly", out var wEl) && wEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                warningsOnly = wEl.GetBoolean();
            if (obj.TryGetProperty("query", out var qEl) && qEl.ValueKind == JsonValueKind.String)
                query = (qEl.GetString() ?? "").Trim();
            if (obj.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number)
                limit = Math.Clamp(lEl.GetInt32(), 1, 500);
        }

        MacroTrace.Flush();
        lock (_traceLock)
        {
            var fresh = _traceSub.Take();
            if (fresh.Length > 0)
                _traceModel.Add(fresh);

            var filtered = _traceModel.Filter(enabled, warningsOnly)
                .Where(r => query.Length == 0
                    || r.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || r.Area.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || r.Stage.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || r.Data.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var rows = filtered
                .Reverse()
                .Take(limit)
                .Select(r => new
                {
                    time = r.Time,
                    level = r.Level,
                    area = r.Area,
                    stage = r.Stage,
                    category = TraceViewModel.Category(r),
                    message = r.Message,
                    group = r.Group,
                    data = r.Data
                })
                .ToArray();

            return new
            {
                rows,
                totalCount = _traceModel.Rows.Count,
                filteredCount = filtered.Length,
                folder = MacroTrace.Folder,
                currentFile = MacroTrace.CurrentFile,
                writeFailures = MacroTrace.WriteFailures,
                failureBundles = MacroFailureBundle.ListRecent(limit: 6)
            };
        }
    }

    private object ClearLogsView()
    {
        lock (_traceLock)
        {
            _traceSub.Take();
            _traceModel.Rows.Clear();
        }
        return new { cleared = true, totalCount = 0 };
    }

    private object OpenLogsFolder()
    {
        if (!string.IsNullOrWhiteSpace(MacroTrace.Folder) && Directory.Exists(MacroTrace.Folder) && !Program.PreviewOnly)
            Process.Start("explorer.exe", MacroTrace.Folder);
        return new { opened = true };
    }

    private object OpenFailureBundle(JsonElement? payload)
    {
        if (payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object
            && payload.Value.TryGetProperty("folderName", out var fn) && fn.ValueKind == JsonValueKind.String)
        {
            string? leaf = Path.GetFileName(fn.GetString());
            string root = MacroFailureBundle.RootFolder;
            if (!string.IsNullOrWhiteSpace(leaf) && !string.IsNullOrWhiteSpace(root))
            {
                string full = Path.Combine(root, leaf);
                if (Directory.Exists(full) && !Program.PreviewOnly)
                    Process.Start("explorer.exe", full);
            }
        }
        return new { opened = true };
    }

    private static Task<string?> PickAudioFileOnUiThreadAsync()
    {
        Control? anchor = Application.OpenForms.Cast<Control?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        string? ShowDialog()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Select audio file",
                Filter = "Audio Files (*.mp3;*.wav;*.flac;*.m4a;*.aac)|*.mp3;*.wav;*.flac;*.m4a;*.aac",
                Multiselect = false
            };
            return (anchor != null ? dlg.ShowDialog(anchor) : dlg.ShowDialog()) == DialogResult.OK ? dlg.FileName : null;
        }

        if (anchor != null && anchor.InvokeRequired)
        {
            var tcs = new TaskCompletionSource<string?>();
            anchor.BeginInvoke(() =>
            {
                try { tcs.SetResult(ShowDialog()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        return Task.FromResult(ShowDialog());
    }

    private static async Task<object> PickPathFromDialogAsync(JsonElement? payload)
    {
        string mode = "file";
        string? initialPath = null;
        if (payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object)
        {
            if (TryGetString(payload.Value, "mode", out var m) && !string.IsNullOrWhiteSpace(m))
                mode = m.Trim();
            if (TryGetString(payload.Value, "initialPath", out var ip) && !string.IsNullOrWhiteSpace(ip))
                initialPath = ip.Trim();
        }

        string? initialDir = null;
        if (!string.IsNullOrWhiteSpace(initialPath) && !initialPath.Contains("{{", StringComparison.Ordinal))
        {
            try
            {
                if (Directory.Exists(initialPath))
                    initialDir = initialPath;
                else
                {
                    string? parent = Path.GetDirectoryName(initialPath);
                    if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                        initialDir = parent;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("bridge", "dialog.pick-path-initial", "Could not resolve initial folder.", error: ex);
            }
        }

        Control? anchor = Application.OpenForms.Cast<Control?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        string? ShowDialog()
        {
            if (string.Equals(mode, "folder", StringComparison.OrdinalIgnoreCase))
            {
                using var dlg = new FolderBrowserDialog
                {
                    Description = "Select folder",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = true
                };
                if (!string.IsNullOrEmpty(initialDir))
                    dlg.SelectedPath = initialDir;
                return (anchor != null ? dlg.ShowDialog(anchor) : dlg.ShowDialog()) == DialogResult.OK ? dlg.SelectedPath : null;
            }

            string title = mode switch
            {
                "exe" => "Select application (.exe)",
                "noteFile" => "Select text file",
                "image" => "Select image file",
                _ => "Select file"
            };
            string filter = mode switch
            {
                "exe" => "Applications (*.exe)|*.exe|All Files (*.*)|*.*",
                "noteFile" => "Text Files (*.txt;*.md;*.csv)|*.txt;*.md;*.csv|All Files (*.*)|*.*",
                "image" => "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All Files (*.*)|*.*",
                _ => "All Files (*.*)|*.*"
            };
            using var fileDlg = new OpenFileDialog
            {
                Title = title,
                Filter = filter,
                Multiselect = false,
                CheckFileExists = !string.Equals(mode, "noteFile", StringComparison.OrdinalIgnoreCase) && !string.Equals(mode, "file", StringComparison.OrdinalIgnoreCase)
            };
            if (!string.IsNullOrEmpty(initialDir))
                fileDlg.InitialDirectory = initialDir;
            return (anchor != null ? fileDlg.ShowDialog(anchor) : fileDlg.ShowDialog()) == DialogResult.OK ? fileDlg.FileName : null;
        }

        string? selected;
        if (anchor != null && anchor.InvokeRequired)
        {
            var tcs = new TaskCompletionSource<string?>();
            anchor.BeginInvoke(() =>
            {
                try { tcs.SetResult(ShowDialog()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            selected = await tcs.Task;
        }
        else
        {
            selected = ShowDialog();
        }

        return new { cancelled = selected == null, path = selected ?? "" };
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = prop.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }

    private static bool TryGetString(JsonElement obj, string name, out string? value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString();
            return true;
        }
        value = null;
        return false;
    }

    private static bool TryGetStringOrInt(JsonElement obj, string name, out string? value)
    {
        if (obj.TryGetProperty(name, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.String)
            {
                value = prop.GetString();
                return true;
            }
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int num))
            {
                value = num.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
        }
        value = null;
        return false;
    }

    private static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            return key?.GetValue("CustomTouchpad") != null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "settings.startup-read", "Could not read Windows startup entry.", error: ex);
            return false;
        }
    }

    private static void SetStartWithWindows(bool enabled)
    {
        if (Program.PreviewOnly) return;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        if (key == null) return;
        if (enabled) key.SetValue("CustomTouchpad", "\"" + Application.ExecutablePath + "\"");
        else key.DeleteValue("CustomTouchpad", false);
    }
}
