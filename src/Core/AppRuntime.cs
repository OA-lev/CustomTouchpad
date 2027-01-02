using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CustomTouchpad;

public enum CalismaModu { Tani, Etkin, Duraklatildi }

internal static class Program
{
    public static readonly MakroYoneticisi MakroMotoru = new();
    public static CanvasForm Tuval = null!;
    public static AyarlarArayuzu KontrolMerkezi = null!;
    internal static ISettingsWindowHost? SettingsHost { get; private set; }
    public static CursorCaptureController? PointerCapture { get; private set; }
    public static bool KendiGonderdigimizTusMu;
    public static DateTime SonSistemJestZamani = DateTime.MinValue;
    public static CalismaModu Mode { get; private set; } = CalismaModu.Tani;
    public static bool Exiting { get; private set; }
    public static bool PreviewOnly { get; set; }
    internal static bool TestHookEnabled { get; private set; }
    private static TestHookServer? _testHook;
    public static string Status { get; private set; } = "Diagnostic mode: touches are previewed without sending commands.";
    public static event Action? StateChanged;
    private static InputLayer? _input;
    private static bool _cleaned;
    private static bool _autoEnableOnFirstTouch;
    private static bool _resumeActiveAfterPower;
    private static readonly object _displaySignatureLock = new();
    private static string _lastDisplayLayoutSignature = "";
    private static readonly DiagnosticModeNotice DiagnosticNotice = new();
    private static void NotifyDiagnosticMode()
    {
        if (Tuval == null || Tuval.IsDisposed) return;
        void Notify() {
            bool uiVisible = SettingsHost?.IsVisible ?? (KontrolMerkezi != null && !KontrolMerkezi.IsDisposed && KontrolMerkezi.Visible);
            if (DiagnosticNotice.ShouldShow(Mode == CalismaModu.Tani, !uiVisible, Environment.TickCount64))
                Tuval.ShowDiagnosticModeNotice();
        }
        if (Tuval.InvokeRequired) Tuval.BeginInvoke((Action)Notify); else Notify();
    }
    private static readonly TouchpadFrameRouter Router = CreateRouter();
    internal static readonly TouchpadClickGuard ClickGuard = new();
    internal static readonly RadialMenuController RadialMenu = new(ClickGuard);
    internal static readonly HybridFrameEngine HybridEngine = new();
    private static HybridSessionState _lastHybridState = HybridSessionState.Idle;
    private static bool _radialSuppressedInput;
    private static HybridFrameLayout? _cachedHybridLayoutRaw;
    private static HybridFrameLayout _cachedHybridLayout = HybridFrameLayoutPolicy.Normalize(null);
    private static readonly Func<HybridZoneId, HybridZoneMode> CachedHybridZoneResolver = zone =>
        ClipboardLayer.IsActiveMode
            ? ClipboardLayer.ResolveHybridZoneMode(zone)
            : HybridSurfacePolicy.ResolveZoneMode(AyarlarYoneticisi.AktifAyarlar, zone);
    internal static volatile bool OnboardingPassiveMode;
    private static long _lastLiveTouchPostAt;
    private static bool _lastLiveTouchActive;
    internal static ThreeFingerDragEngine ThreeFingerDrag { get; private set; } = new(new NativeThreeFingerMouseOutput());
    internal sealed record TriggerEventSnapshot(string Trigger, long TickMs);
    internal static TriggerEventSnapshot? LastTriggeredEvent { get; private set; }
    internal static bool TipTapTracking => TipTap.IsTracking;
    internal static void TriggerEmergencyStop()
    {
        SetMode(CalismaModu.Duraklatildi);
        CancelInput("emergency-stop");
        Tuval?.AppSliderRail.ForceRelease();
        ClickGuard.ResetButtonState();
        ClickGuard.Armed = false;
    }
    private static readonly MouseDeviceIdentity MouseDevices = new();
    private static readonly MultiContactClassifier Multi = CreateMulti();
    private static readonly TipTapDetector TipTap = CreateTipTap();

    [STAThread]
    private static int Main(string[] args)
    {
        int testSend = Array.IndexOf(args, "--test-send");
        if (testSend >= 0) return TestHookProtocol.SendAsync(args.Skip(testSend + 1).ToArray()).GetAwaiter().GetResult();
        if (args.Contains("--test-hook")) {
            if (!TestHookProtocol.ValidateStartup(args, out _, out string error)) { Console.Error.WriteLine(error); return 2; }
            TestHookEnabled = true;
        }
        int traceReport = Array.IndexOf(args, "--trace-report");
        if (traceReport >= 0) return traceReport + 1 < args.Length
            ? MacroTrace.Report(args[traceReport + 1], traceReport + 2 < args.Length && int.TryParse(args[traceReport + 2], out int requested) ? requested : 5) : 0;
        if (args.Length == 0 && string.Equals(Path.GetFileName(Environment.ProcessPath), "N-profile-acceptance.exe", StringComparison.OrdinalIgnoreCase))
            return ProfileInteractiveAcceptance.Run();
        int anythingLlmTest = Array.IndexOf(args, "--electron-anythingllm-test");
        if (anythingLlmTest >= 0 && anythingLlmTest + 1 < args.Length) return CustomTouchpad.Electron.ElectronAnythingLlmVerification.RunAsync(args[anythingLlmTest + 1]).GetAwaiter().GetResult();
        int electronTest = Array.IndexOf(args, "--electron-self-test");
        if (electronTest >= 0 && electronTest + 1 < args.Length) return CustomTouchpad.Electron.ElectronMotorVerification.RunAsync(args[electronTest + 1]).GetAwaiter().GetResult();
        if (args.Contains("--block2-drag-measure")) return MacroBlock2Verification.MeasureDrag();
        int visualBitmap = Array.IndexOf(args, "--visual-bitmap-test");
        if (visualBitmap >= 0) return visualBitmap + 1 < args.Length ? WindowsVisualRecordingVerification.BitmapWorker(args[visualBitmap + 1]) : 2;
        int block3Bitmap = Array.IndexOf(args, "--block3-bitmap-test");
        if (block3Bitmap >= 0) return block3Bitmap + 1 < args.Length ? MacroBlock3UiVerification.BitmapWorker(args[block3Bitmap + 1]) : 2;
        int block5Bitmap = Array.IndexOf(args, "--block5-bitmap-test");
        if (block5Bitmap >= 0) return block5Bitmap + 1 < args.Length ? MacroBlock5CVerification.BitmapWorker(args[block5Bitmap + 1]) : 2;
        int block4Bitmap = Array.IndexOf(args, "--block4-bitmap-test");
        if (block4Bitmap >= 0) return block4Bitmap + 1 < args.Length ? MacroBlock4BVerification.BitmapWorker(args[block4Bitmap + 1]) : 2;
        int block2Bitmap = Array.IndexOf(args, "--block2-bitmap-test");
        if (block2Bitmap >= 0) return block2Bitmap + 1 < args.Length ? MacroBlock2Verification.BitmapWorker(args[block2Bitmap + 1]) : 2;
        int blockBitmap = Array.IndexOf(args, "--block-bitmap-test");
        if (blockBitmap >= 0) return blockBitmap + 1 < args.Length ? MacroBlockVerification.BitmapWorker(args[blockBitmap + 1]) : 2;
        int simpleBitmap = Array.IndexOf(args, "--simple-editor-bitmap-test");
        if (simpleBitmap >= 0) return WindowsSimpleEditorVerification.RunBitmapWorker(args.Skip(simpleBitmap + 1).ToArray());
        int libraryBitmap = Array.IndexOf(args, "--library-bitmap-test");
        if (libraryBitmap >= 0) return MacroLibraryVerification.RunBitmapWorker(args.Skip(libraryBitmap + 1).ToArray());
        if (args.Contains("--windows-self-test")) return WindowsVerification.Run();
        int windowsFixture = Array.IndexOf(args, "--windows-fixture");
        if (windowsFixture >= 0 && windowsFixture + 1 < args.Length) return WindowsFixture.Run(args[windowsFixture + 1]);
        int nativeFixture = Array.IndexOf(args, "--windows-native-fixture");
        if (nativeFixture >= 0 && nativeFixture + 1 < args.Length) return WindowsNativeFixture.Run(args[nativeFixture + 1]);
        int windowsLive = Array.IndexOf(args, "--windows-live-test");
        if (windowsLive >= 0 && windowsLive + 1 < args.Length) return WindowsLiveVerification.Run(args[windowsLive + 1]);
        int webFocus = Array.IndexOf(args, "--web-focus-check");
        if (webFocus >= 0 && webFocus + 2 < args.Length) return WebFocusCheck.Run(args[webFocus + 1], args[webFocus + 2]);
        int webLive = Array.IndexOf(args, "--web-live-test");
        if (webLive >= 0) return webLive + 1 < args.Length ? WebLiveVerification.Run(args[webLive + 1]) : 2;
        int windowsScenarios = Array.IndexOf(args, "--windows-scenario-test");
        if (windowsScenarios >= 0 && windowsScenarios + 1 < args.Length) return WindowsLiveScenarios.Run(args[windowsScenarios + 1]);
        int profileScenarios = Array.IndexOf(args, "--profile-scenario-test");
        if (profileScenarios >= 0 && profileScenarios + 1 < args.Length) return WindowsLiveScenarios.Run(args[profileScenarios + 1], "profile_");
        int realApps = Array.IndexOf(args, "--windows-real-app-test");
        if (realApps >= 0 && realApps + 1 < args.Length) return WindowsRealAppScenarios.Run(args[realApps + 1]);
        int scripted = Array.IndexOf(args, "--scripted-record");
        if (scripted >= 0 && scripted + 2 < args.Length) return ScriptedRecorder.Run(args[scripted + 1], args[scripted + 2]);
        int runSaved = Array.IndexOf(args, "--run-saved-macro");
        if (runSaved >= 0 && runSaved + 2 < args.Length) return ScriptedRecorder.RunSaved(args[runSaved + 1], args[runSaved + 2]);
        int windowsLab = Array.IndexOf(args, "--windows-lab");
        if (windowsLab >= 0 && windowsLab + 1 < args.Length) return WindowsWorkbench.Run(args[windowsLab + 1]);
        if (args.Contains("--system-probe")) return MediaSystemProvider.RunProbe();
        if (args.Contains("--sound-probe")) return AudioGraphSoundOutput.RunProbe();
        if (args.Contains("--self-test")) return CoreVerification.Run();
        int exportManifest = Array.IndexOf(args, "--export-bridge-manifest");
        if (exportManifest >= 0 && exportManifest + 1 < args.Length) return BridgeCommandManifest.RunExportCli(args[exportManifest + 1], checkOnly: false);
        int checkManifest = Array.IndexOf(args, "--check-bridge-manifest");
        if (checkManifest >= 0 && checkManifest + 1 < args.Length) return BridgeCommandManifest.RunExportCli(args[checkManifest + 1], checkOnly: true);
        if (args.Contains("--sta-lifecycle-test")) return StaLifecycleVerification.Run();
        if (args.Contains("--hostile-target")) return HostileTargetApp.Run(args);
        if (args.Contains("--os-gauntlet")) return OsGauntletVerification.Run();
        int cdpHost = Array.IndexOf(args, "--ui-cdp-host");
        if (cdpHost >= 0 && cdpHost + 1 < args.Length && int.TryParse(args[cdpHost + 1], out int cdpPort))
            return RunUiCdpHost(args, cdpPort);
        bool strictTestMode = args.Contains("--test-mode");
        if (args.Contains("--clipboard-self-test")) return ClipboardVerification.Run();
        if (args.Contains("--sound-self-test")) return SoundVerification.Run();
        if (args.Contains("--image-self-test")) return ImageTemplateVerification.Run();
        if (args.Contains("--fuzz-test")) return FuzzVerification.Run(args);
        if (args.Contains("--last-failures")) return MacroFailureBundle.PrintLastFailuresCli();
        if (args.Contains("--ebru-bench")) return CoreVerification.RunEbruBenchmark();
        if (args.Contains("--gesture-bench")) return CoreVerification.RunGestureV2Benchmark();
        int cursorSmoke = Array.IndexOf(args, "--cursor-smoke");
        if (cursorSmoke >= 0 && cursorSmoke + 1 < args.Length) return CoreVerification.CursorSmoke(args[cursorSmoke + 1]);
        int nativeSmoke = Array.IndexOf(args, "--native-input-smoke");
        if (nativeSmoke >= 0 && nativeSmoke + 1 < args.Length) return CoreVerification.NativeInputSmoke(args[nativeSmoke + 1]);
        int snapshot = Array.IndexOf(args, "--ui-snapshot");
        if (snapshot >= 0 && snapshot + 1 < args.Length) return CoreVerification.CaptureUi(args[snapshot + 1]);
        int settingsIndex = Array.IndexOf(args, "--settings");
        if (settingsIndex >= 0 && settingsIndex + 1 < args.Length) AyarlarYoneticisi.Yapilandir(args[settingsIndex + 1]);
        int deviceTrace = Array.IndexOf(args, "--device-trace");
        if (deviceTrace >= 0 && deviceTrace + 1 < args.Length) DeviceTrace.Start(args[deviceTrace + 1]);
        using var mutex = new Mutex(true, @"Local\CustomTouchpad.SettingsAndInput.v1", out bool firstInstance);
        uint showMessage = RegisterWindowMessage("CustomTouchpad.ShowSettings.v1");
        if (!firstInstance)
        {
            if (TestHookEnabled) { Console.Error.WriteLine("Failed to open test hook: another N instance is running; use --test-send to send commands to the existing window."); return 2; }
            SendMessageTimeout((IntPtr)0xffff, showMessage, IntPtr.Zero, IntPtr.Zero, 2, 100, out _);
            return 0;
        }
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (strictTestMode) Control.CheckForIllegalCrossThreadCalls = true;
            try {
                MacroTrace.StartupScreens = Screen.AllScreens.Select(screen => new { name = screen.DeviceName, dpi = MacroTrace.ScreenDpi(screen.DeviceName) }).ToArray();
            } catch { }
            MacroTrace.Configure(Path.Combine(Path.GetDirectoryName(AyarlarYoneticisi.DosyaYolu)!, "gunluk"));
            Application.ApplicationExit += (_, _) => Cleanup();
            AppDomain.CurrentDomain.UnhandledException += (_, e) => {
                MacroTrace.Crash("appdomain", e.ExceptionObject as Exception);
                if (strictTestMode) {
                    Console.Error.WriteLine("[TEST-MODE FATAL] AppDomain: " + e.ExceptionObject);
                    Environment.Exit(3);
                }
            };
            TaskScheduler.UnobservedTaskException += (_, e) => MacroTrace.Crash("unobserved-task", e.Exception);
            Application.ThreadException += (_, eventArgs) => {
                MacroTrace.Crash("ui-thread", eventArgs.Exception);
                if (strictTestMode) {
                    Console.Error.WriteLine("[TEST-MODE FATAL] ThreadException: " + eventArgs.Exception);
                    Environment.Exit(3);
                }
                SetMode(CalismaModu.Duraklatildi);
                SetStatus("Operation stopped: " + eventArgs.Exception.Message);
            };
            var loaded = AyarlarYoneticisi.Yukle();
            HybridEngine.Layout = HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni);
            HybridEngine.PadWidthMm = TouchTunablesPolicy.ResolvePadWidthMm(AyarlarYoneticisi.AktifAyarlar.pad_genislik_mm);
            HybridEngine.PadHeightMm = TouchTunablesPolicy.ResolvePadHeightMm(AyarlarYoneticisi.AktifAyarlar.pad_yukseklik_mm);
            UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
            RegisterSystemCommandProviders();
            if (loaded.Basarili && !TestHookEnabled && !PreviewOnly)
            {
                try { StarterProfileSeeder.TrySeedFreshProfile(WindowsMacroRuntime.Service, WindowsMacroRuntime.Profile); }
                catch (Exception ex) { MacroTrace.Warn("startup", "starter-seeder", "Failed to seed starter defaults.", error: ex); }
            }
            if (loaded.Basarili && AyarlarYoneticisi.AktifAyarlar.ses_yayin)
            {
                var soundSettings = AyarlarYoneticisi.KopyaAl();
                _ = Task.Run(() => SoundEngine.Board.ApplyAsync(soundSettings));
            }
            if (File.Exists(AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json") && !TouchpadAyarlari.Kurtar())
                SetStatus("Failed to revert previous preference change: " + TouchpadAyarlari.SonHata);
            ModulatorDenetleyici.OutputsAllowed = () => Mode == CalismaModu.Etkin && !Exiting;
            ModulatorDenetleyici.Error += SetStatus;
            ModulatorDenetleyici.Tamamlandi += (kind, result) => {
                Tuval?.ApplySliderResult(kind, result);
                if (result.Basarili) SetStatus(kind + " verified level: " + result.Deger + "%");
            };
            Tuval = new CanvasForm();
            ClipboardLayer.Initialize();
            ClickGuard.Blocked += (left, point) => { try { Tuval?.BeginInvoke(() => GuardBlocked(left, point)); } catch (InvalidOperationException) { } };
            ClickGuard.Start();
            RefreshClickGuard();
            RadialMenu.Configure(
                AyarlarYoneticisi.AktifAyarlar.halka_menu_tetik,
                AyarlarYoneticisi.AktifAyarlar.halka_menu_geri_ileri_koru,
                AyarlarYoneticisi.AktifAyarlar.halka_menu_slotlar);
            UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
            bool useClassicUi = SettingsHostPolicy.ShouldUseClassicUi(args.Contains("--classic-ui"), TestHookEnabled, PreviewOnly, SettingsHostPolicy.IsWebView2RuntimeAvailable());
            if (useClassicUi)
            {
                KontrolMerkezi = new AyarlarArayuzu();
                SettingsHost = new LegacySettingsHost(KontrolMerkezi);
            }
            else
            {
                SettingsHost = new WebSettingsHost(new BridgeRouter());
            }
            StateChanged += () => SettingsHost?.NotifyStateChanged();
            ConfigureCursorCapture(new WindowsCursorCaptureBackend(), true);
            if (!loaded.Basarili) SetStatus("Settings preserved; saving disabled: " + loaded.Hata);
            if (!args.Contains("--no-input"))
            {
                try
                {
                    _input = new InputLayer(Tuval.Handle, showMessage);
                    try { ChangeWindowMessageFilterEx(Tuval.Handle, showMessage, 1u, IntPtr.Zero); } catch { }
                    _input.ReportReceived += AcceptReport;
                    _input.MouseActivity += AcceptMouse;
                    _input.RawMouseDelta += (dx, dy) => RadialMenu.OnRawMouseDelta(dx, dy);
                    _input.DeviceRemoved += DeviceRemoved;
                    _input.ClipboardUpdated += () => ClipboardLayer.OnSystemClipboardUpdated();
                    _input.Status += SetStatus;
                }
                catch (Exception ex) { SetStatus("Input unavailable: " + ex.Message); }
            }
            SystemEvents.PowerModeChanged += PowerChanged;
            lock (_displaySignatureLock) _lastDisplayLayoutSignature = CaptureDisplayLayoutSignature();
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.SessionSwitch += SessionChanged;
            Tuval.Show();
            if (StartupModePolicy.ShouldShowControlCenterOnStart(AyarlarYoneticisi.AktifAyarlar.tepside_baslat, TestHookEnabled, args))
                SettingsHost?.Show();
            var initialMode = StartupModePolicy.ResolveInitialMode(
                AyarlarYoneticisi.AktifAyarlar.baslangic_modu,
                AyarlarYoneticisi.AktifAyarlar.son_calisma_modu,
                out _autoEnableOnFirstTouch);
            if (initialMode == CalismaModu.Duraklatildi) SetMode(CalismaModu.Duraklatildi);
            else if (_autoEnableOnFirstTouch) SetStatus("Ready: Command mode will activate on first touchpad touch.");
            if (TestHookEnabled) {
                var commands = new TestHookCommands();
                _testHook = new TestHookServer((request, token) => TestHookCommands.OnUiAsync(Tuval, () => commands.ExecuteAsync(request, token), token),
                    () => { try { Tuval.BeginInvoke((Action)ExitApplication); } catch (InvalidOperationException) { } });
                _testHook.Start(); Tuval.UpdateTray();
                MacroTrace.Info("testhook", "opened", "TEST HOOK OPEN", new { pipe = TestHookProtocol.PipeName });
            }
            Application.Run();
            return 0;
        }
        catch (Exception ex)
        {
            MacroTrace.Crash("startup", ex);
            Console.Error.WriteLine(ex);
            MessageBox.Show(ex.Message, "CustomTouchpad failed to start", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally { Cleanup(); MacroTrace.Info("app", "app.exit", "Application exited."); MacroTrace.Shutdown(); mutex.ReleaseMutex(); }
    }

    public static string ModeLabel(CalismaModu mode) => mode switch {
        CalismaModu.Tani => "Diagnostic", CalismaModu.Etkin => "Command Mode", _ => "Paused" };

    public static void SetStatus(string message)
    {
        if (Tuval != null && !Tuval.IsDisposed && Tuval.IsHandleCreated && Tuval.InvokeRequired)
        {
            try { Tuval.BeginInvoke(() => SetStatus(message)); } catch (InvalidOperationException) { }
            return;
        }
        MacroTrace.Info("status", "message", message);
        Status = message;
        DeviceTrace.Event("status", new { length = message?.Length ?? 0 });
        StateChanged?.Invoke();
    }

    internal static bool CommandDeviceMissing(bool testHook, bool inputAvailable, IntPtr selectedDevice)
        => !testHook && (!inputAvailable || selectedDevice == IntPtr.Zero);

    internal static bool CommandDeviceMissingNow => CommandDeviceMissing(TestHookEnabled, _input != null, Router.SelectedDevice);
    internal static void SetClipboardEscHotkey(bool enabled) => _input?.SetClipboardEscHotkey(enabled);
    internal static void SetClipboardListener(bool enabled) => _input?.SetClipboardListener(enabled);

    public static void SetMode(CalismaModu mode, bool cancelRunningMacros = true, bool persistMode = true)
    {
        if (Exiting) return;
        if (Tuval != null && !Tuval.IsDisposed && Tuval.IsHandleCreated && Tuval.InvokeRequired)
        {
            try { Tuval.BeginInvoke(() => SetMode(mode, cancelRunningMacros, persistMode)); } catch (InvalidOperationException) { }
            return;
        }
        DeviceTrace.Event("mode", new { mode = mode.ToString() });
        if (mode == CalismaModu.Etkin && AyarlarYoneticisi.YazmaEngelli)
        { SetStatus("Resolve the settings load error first: " + AyarlarYoneticisi.SonHata); return; }
        if (mode == CalismaModu.Etkin && CommandDeviceMissing(TestHookEnabled, _input != null, Router.SelectedDevice))
        {
            SetStatus("Touch the touchpad once before switching to Command mode (device not detected yet).");
            return;
        }
        if (Tuval?.EgitimModundaMi == true) Tuval.EgitimiIptalEt();
        Tuval?.CancelContact("application-mode-changed");
        Multi.Cancel("application-mode-changed");
        TipTap.Cancel("application-mode-changed");
        ThreeFingerDrag.ForceRelease("mode-changed");
        ClipboardLayer.Close("mode changed");
        SetClipboardEscHotkey(false);
        SetClipboardListener(false);
        Tuval?.SyncClipboardHoldMs();
        _pendingMultiTap = null;
        ModulatorDenetleyici.CancelPending();
        if (cancelRunningMacros) WindowsMacroRuntime.CancelPending();
        RadialMenu.ForceCancel();
        HybridEngine.Reset();
        ClickGuard.ResetButtonState();
        ReleaseCursor();
        MacroTrace.Info("mode", "changed", "Mode changed.", new { from = Mode.ToString(), to = mode.ToString() });
        Mode = mode;
        Router.Enabled = mode != CalismaModu.Duraklatildi || WindowsMacroRuntime.HasWakeBinding();
        var keys = mode == CalismaModu.Etkin ? TouchpadAyarlari.BuildKeysForSettings(AyarlarYoneticisi.AktifAyarlar) : Array.Empty<string>();
        bool preferencesOk = TestHookEnabled ? true : TouchpadAyarlari.Uygula(keys);
        InvalidateTouchpadSessionMarkerCache();
        if (!preferencesOk)
        {
            Mode = CalismaModu.Duraklatildi;
            Router.Enabled = false;
            SetStatus("Could not apply/restore touchpad preferences: " + TouchpadAyarlari.SonHata);
        }
        else
        {
            _autoEnableOnFirstTouch = false;
            string detail = Mode == CalismaModu.Duraklatildi
                ? " · Touchpad commands paused. Emergency stop: Ctrl+Alt+Esc."
                : HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar)
                    ? " · Hybrid Frame active (center stays normal mouse). Emergency stop: Ctrl+Alt+Esc."
                    : AyarlarYoneticisi.AktifAyarlar.imlec_yakalama
                        ? " · Cursor locked during touch; external mouse takes priority. Emergency stop: Ctrl+Alt+Esc."
                        : " · Cursor capture off. Emergency stop: Ctrl+Alt+Esc.";
            SetStatus(ModeLabel(Mode) + detail);
            if (persistMode && !Exiting && !AyarlarYoneticisi.YazmaEngelli && AyarlarYoneticisi.AktifAyarlar.baslangic_modu == "SonMod"
                && AyarlarYoneticisi.AktifAyarlar.son_calisma_modu != Mode.ToString())
                AyarlarYoneticisi.GuncelleVeKaydet(m => m.son_calisma_modu = Mode.ToString());
        }
        Tuval?.UpdateTray();
        RefreshClickGuard();
    }

    public static void RefreshClickGuard()
    {
        Router.Enabled = Mode != CalismaModu.Duraklatildi || WindowsMacroRuntime.HasWakeBinding();
        bool hybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
        bool passive = OnboardingPassiveMode;
        bool pickerActive = AltGrWindowPicker.IsAnyArmed;
        bool trainingDrawing = Tuval?.EgitimModundaMi == true && Tuval?.EgitimKarariBekleniyor != true;
        ClickGuard.PassiveOnboarding = passive || pickerActive;
        ClickGuard.HybridMode = hybrid;
        if (pickerActive)
        {
            ClickGuard.Armed = false;
            ClickGuard.BlockTapClick = false;
            ClickGuard.BlockPhysicalClick = false;
            ClickGuard.SuppressTouchpadMove = false;
            ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        }
        else if (hybrid)
        {
            ClickGuard.Armed = !Exiting && Mode != CalismaModu.Duraklatildi && !passive;
            ClickGuard.SuppressTouchpadMove = !Exiting && Mode != CalismaModu.Duraklatildi && !passive;
            if (Tuval?.EgitimModundaMi == true)
                ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
            else
                ClickGuard.SetHybridState((int)HybridEngine.State, HybridEngine.EdgeDrainUntilMs);
        }
        else
        {
            bool activeWindow = !Exiting && Mode != CalismaModu.Duraklatildi && !passive;
            bool tapBlock = activeWindow && AyarlarYoneticisi.AktifAyarlar.tik_engelleme;
            bool physBlock = activeWindow && ClickBlockPolicy.ResolvePhysicalClickBlock(AyarlarYoneticisi.AktifAyarlar);
            ClickGuard.Armed = tapBlock || physBlock;
            ClickGuard.BlockTapClick = tapBlock;
            ClickGuard.BlockPhysicalClick = physBlock;
            ClickGuard.SuppressTouchpadMove = activeWindow && AyarlarYoneticisi.AktifAyarlar.imlec_yakalama;
            ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        }
        DeviceTrace.Event("clickguard-armed", new { armed = ClickGuard.Armed, moveGuard = ClickGuard.SuppressTouchpadMove, hybrid, passive, installed = ClickGuard.Installed });
        if ((ClickGuard.Armed || ClickGuard.SuppressTouchpadMove) && !ClickGuard.Installed) SetStatus("Could not start touchpad click/cursor guard; clicks are passing through to Windows.");
    }

    internal static void SetOnboardingPassiveMode(bool active)
    {
        OnboardingPassiveMode = active;
        HybridEngine.PassiveOnly = active;
        if (active)
        {
            HybridEngine.Reset();
            CancelInput("onboarding-passive");
        }
        RefreshClickGuard();
    }

    internal static void SetSurfaceMode(string? surfaceMode)
    {
        string normalized = HybridSurfacePolicy.ResolveSurfaceMode(surfaceMode);
        if (!AyarlarYoneticisi.YazmaEngelli)
        {
            AyarlarYoneticisi.GuncelleVeKaydet(m =>
                m.yuzey_modu = HybridSurfacePolicy.NormalizeSurfaceModeForStorage(normalized));
        }
        HybridEngine.Reset();
        CancelInput("surface-mode-changed");
        RefreshClickGuard();
        if (Mode == CalismaModu.Etkin && !TestHookEnabled)
            TouchpadAyarlari.Uygula(TouchpadAyarlari.BuildKeysForSettings(AyarlarYoneticisi.AktifAyarlar));
        Tuval?.UpdateTray();
        SetStatus(normalized == HybridSurfacePolicy.SurfaceHybrid
            ? "Surface layout: Hybrid Frame (center mouse, edge commands)."
            : "Surface layout: Full Surface (3×2 macro grid).");
        StateChanged?.Invoke();
    }

    private static void PostLiveTouchTelemetry(TouchpadReport frame, long now)
    {
        if (SettingsHost?.IsVisible != true) return;
        TouchpadContact? primary = null;
        int touching = 0;
        foreach (var c in frame.Contacts)
        {
            if (c != null && c.IsTouching)
            {
                touching++;
                primary ??= c;
            }
        }
        bool active = touching > 0 && primary != null;
        bool stateFlip = active != _lastLiveTouchActive;
        if (!stateFlip && active && now - _lastLiveTouchPostAt < 16) return;
        _lastLiveTouchActive = active;
        _lastLiveTouchPostAt = now;

        float nx = primary != null ? Math.Clamp(primary.Point.X / TouchContactEngine.Width, 0f, 1f) : 0f;
        float ny = primary != null ? Math.Clamp(primary.Point.Y / TouchContactEngine.Height, 0f, 1f) : 0f;
        string zone = primary != null
            ? HybridSurfacePolicy.ZoneKey(HybridFrameEngine.ClassifyPoint(primary.Point, HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni)))
            : "Merkez";
        SettingsHost.PostEvent("touch.live", new { nx = Math.Round(nx, 4), ny = Math.Round(ny, 4), active, count = touching, zone });
    }

    private static void GuardBlocked(bool left, PointF2D point)
    {
        DeviceTrace.Event("clickguard", new { left, x = Math.Round(point.X, 1), y = Math.Round(point.Y, 1) });
        if (Tuval?.EgitimModundaMi != true)
        {
            Tuval?.CancelContact("physical-click");
            TapManager.RegisterPhysicalClick(left, point);
        }
    }

    public static void RequestMacro(string name)
    {
        LastTriggeredEvent = new("gesture:" + name, Environment.TickCount64);
        if (Mode == CalismaModu.Etkin)
            StateChanged?.Invoke();
        using var attempt = MacroTrace.EnsureAttempt();
        MacroTrace.Info("trigger", "request", "Gesture trigger received.", new { kind = "Gesture", name = MacroTrace.Short(name) });
        if (MacroRequestBlockReason(Mode, Exiting, Tuval?.EgitimModundaMi == true, AltGrWindowPicker.IsAnyArmed) is { } blocked)
        { MacroTrace.Warn("gate", "request-blocked", blocked); SetStatus("Blocked: " + blocked); return; }
        if (Mode == CalismaModu.Tani) { MacroTrace.Info("gate", "diagnostic-mode", "Skipped in Diagnostic mode."); SetStatus("Diagnostic: " + name + " detected; no command sent."); NotifyDiagnosticMode(); return; }
        var context = ForegroundContextReader.Capture(); // capture BEFORE profile I/O/await
        if (AyarlarYoneticisi.AktifAyarlar.oyun_korumasi && GameGuard.Check(context) is { Blocked: true } guard)
        {
            if (!AyarlarYoneticisi.AktifAyarlar.ses_oyunlarda)
            { MacroTrace.Warn("gate", "game-guard", guard.Reason); SetStatus("Game guard: " + guard.Reason + "; macro skipped (disable in Settings)."); return; }
            WindowsMacroRuntime.DispatchGesture(name, context, SoundEngine.IsSoundOnlyMacro, GameGuardSoundOnlyMessage(guard));
            return;
        }
        WindowsMacroRuntime.DispatchGesture(name, context);
    }

    public static void RequestMacro(TriggerRef trigger)
    {
        LastTriggeredEvent = new(trigger.ToString(), Environment.TickCount64);
        using var attempt = MacroTrace.EnsureAttempt();
        MacroTrace.Info("trigger", "request", "Trigger received.", new { trigger });
        if (Mode == CalismaModu.Duraklatildi
            && !Exiting && Tuval?.EgitimModundaMi != true && !AltGrWindowPicker.IsAnyArmed
            && WindowsMacroRuntime.IsWakeTrigger(trigger))
        {
            MacroTrace.Info("gate", "wake-trigger", "Woke from Paused mode.", new { trigger });
            SetMode(CalismaModu.Etkin);
            EbruAudioEngine.PlayValid();
            Tuval?.ShowModeBadge(CalismaModu.Etkin);
            return;
        }
        if (MacroRequestBlockReason(Mode, Exiting, Tuval?.EgitimModundaMi == true, AltGrWindowPicker.IsAnyArmed) is { } blocked)
        { MacroTrace.Warn("gate", "request-blocked", blocked, new { trigger }); SetStatus("Blocked: " + trigger + " • " + blocked); return; }
        if (ClipboardLayer.IsOpen && ClipboardLayer.Handle(trigger)) { MacroTrace.Info("gate", "clipboard-consumed", "Trigger handled by clipboard layer.", new { trigger }); return; }
        if (Mode == CalismaModu.Tani) { MacroTrace.Info("gate", "diagnostic-mode", "Skipped in Diagnostic mode."); SetStatus("Diagnostic: " + trigger + " detected; no command sent."); NotifyDiagnosticMode(); return; }
        var context = ForegroundContextReader.Capture();
        if (AyarlarYoneticisi.AktifAyarlar.oyun_korumasi && GameGuard.Check(context) is { Blocked: true } guard)
        {
            if (!AyarlarYoneticisi.AktifAyarlar.ses_oyunlarda)
            { MacroTrace.Warn("gate", "game-guard", guard.Reason); SetStatus("Game guard: " + guard.Reason + "; macro skipped (disable in Settings)."); return; }
            WindowsMacroRuntime.Dispatch(trigger, context, SoundEngine.IsSoundOnlyMacro, GameGuardSoundOnlyMessage(guard));
            return;
        }
        WindowsMacroRuntime.Dispatch(trigger, context);
    }

    internal static string? MacroRequestBlockReason(CalismaModu mode, bool exiting, bool training, bool selecting)
    {
        if (exiting) return "App is closing; action skipped.";
        if (mode == CalismaModu.Duraklatildi) return "App is paused; switch to Command mode.";
        if (training) return "Gesture training is active; finish or cancel it first.";
        if (selecting) return "Element picker is active. Press Esc or Stop to finish, then try again.";
        return null;
    }

    internal static string? CheckDynamicBarKeyboardGate(
        CalismaModu mode,
        bool exiting,
        bool training,
        bool selecting,
        bool gameGuardEnabled,
        TriggerContext context,
        IntPtr currentForegroundHwnd = default,
        Func<TriggerContext, GameGuardDecision>? gameGuardCheck = null)
    {
        if (MacroRequestBlockReason(mode, exiting, training, selecting) is { } blocked)
            return blocked;
        if (mode == CalismaModu.Tani)
            return "Diagnostic mode";
        if (currentForegroundHwnd != IntPtr.Zero && context.Window != 0 && (long)currentForegroundHwnd != context.Window)
            return "Foreground window changed";
        if (gameGuardEnabled && (gameGuardCheck ?? GameGuard.Check)(context) is { Blocked: true } guard)
            return "Game guard: " + guard.Reason;
        return null;
    }

    internal static void RegisterSystemCommandProviders()
    {
        try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new BlueprintMediaProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new OsSystemProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new OfficeComProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ClipboardCommandProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new SoundCommandProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ImageMacroProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new SliderMacroProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ContextActionProvider()); } catch (InvalidOperationException) { }
    }

    private static string GameGuardSoundOnlyMessage(GameGuardDecision guard) => "Game guard: " + guard.Reason + "; only sound macros allowed.";

    private static TouchpadFrameRouter CreateRouter()
    {
        var router = new TouchpadFrameRouter();
        router.Touch += (point, down) => { if (DeviceTrace.Enabled) DeviceTrace.Event("touch", new { x = Math.Round(point.X, 1), y = Math.Round(point.Y, 1), down }); };
        router.Cancelled += reason => { if (DeviceTrace.Enabled) DeviceTrace.Event("cancel", new { reason }); };
        router.PhysicalClick += (left, _) => { if (DeviceTrace.Enabled) DeviceTrace.Event("click", new { left, guard = ClickGuard.Active }); };
        router.Touch += (point, down) => Tuval?.ProcessExternalTouch((int)point.X, (int)point.Y, down);
        router.Cancelled += reason => {
            Tuval?.CancelContact(reason);
            // Router suppresses until all fingers lift, so this fires once per multi-finger touch, not per frame.
            if (reason == "multiple-or-palm-contact" && !Multi.IsTracking && !TipTap.IsTracking) SetStatus("Multiple fingers or palm detected; ignored. Draw with one finger.");
        };
        router.PhysicalClick += (left, point) => {
            // Do not repeat if the hook already triggered Blocked on a physical press; if the hook is not installed
            // or WH_MOUSE_LL silently swallowed it before the HID bit arrived, start the RegionClick macro here.
            if (ClickBlockPolicy.ResolvePhysicalClickBlock(AyarlarYoneticisi.AktifAyarlar) && Tuval?.EgitimModundaMi != true
                && (!ClickGuard.Active || !ClickGuard.WasPhysicalBlockedRecently(Environment.TickCount64)))
            {
                Tuval?.CancelContact("physical-click");
                TapManager.RegisterPhysicalClick(left, point);
            }
        };
        return router;
    }
    private static MultiContactClassifier CreateMulti()
    {
        var multi = new MultiContactClassifier();
        multi.Recognized += g => {
            DeviceTrace.Event("multi", new { kind = g.Kind.ToString(), g.Fingers, dir = g.Direction.ToString() });
            OnMultiFinger(g);
        };
        multi.Rejected += reason => {
            DeviceTrace.Event("multi-reject", new { reason });
            SetStatus(reason);
        };
        return multi;
    }

    private static TipTapDetector CreateTipTap()
    {
        var tipTap = new TipTapDetector();
        tipTap.Recognized += dir => {
            DeviceTrace.Event("tiptap", new { dir = dir.ToString() });
            OnTipTap(dir);
        };
        return tipTap;
    }

    private static void OnTipTap(SwipeDirection dir)
    {
        Multi.Cancel("tiptap");
        FlushMultiTap();
        EbruAudioEngine.PlayCornerTap();
        DispatchMulti(TriggerRef.TipTap(dir));
    }

    private static (int Fingers, long At)? _pendingMultiTap;
    private const int MultiDoubleTapMs = 300;
    private static void OnMultiFinger(MultiFingerGesture g)
    {
        if (g.Kind == MultiFingerKind.Swipe) { FlushMultiTap(); DispatchMulti(TriggerRef.MultiSwipe(g.Fingers, g.Direction)); return; }
        if (g.Kind == MultiFingerKind.Hold) { FlushMultiTap(); DispatchMulti(TriggerRef.MultiHold(g.Fingers)); return; }
        if (g.Kind == MultiFingerKind.Pinch) { FlushMultiTap(); EbruAudioEngine.PlayPinch(); DispatchMulti(TriggerRef.MultiPinch(g.Fingers)); return; }
        if (g.Kind == MultiFingerKind.Spread) { FlushMultiTap(); EbruAudioEngine.PlaySpread(); DispatchMulti(TriggerRef.MultiSpread(g.Fingers)); return; }
        if (_pendingMultiTap is { } p && p.Fingers == g.Fingers && g.CompletedAtMs - p.At <= MultiDoubleTapMs) { _pendingMultiTap = null; DispatchMulti(TriggerRef.MultiTap(g.Fingers, 2)); return; }
        FlushMultiTap();
        if (WindowsMacroRuntime.HasEnabledBinding(TriggerRef.MultiTap(g.Fingers, 2))) _pendingMultiTap = (g.Fingers, g.CompletedAtMs);
        else DispatchMulti(TriggerRef.MultiTap(g.Fingers, 1));
    }
    private static void FlushMultiTap() { if (_pendingMultiTap is { } p) { _pendingMultiTap = null; DispatchMulti(TriggerRef.MultiTap(p.Fingers, 1)); } }
    public static void TickMultiFinger(long nowMs)
    {
        ThreeFingerDrag.Tick(nowMs);
        if (_pendingMultiTap is { } p && nowMs - p.At > MultiDoubleTapMs) FlushMultiTap();
    }
    private static string _sessionMarkerPath = "";
    private static long _sessionMarkerCheckedAt = long.MinValue;
    private static bool _sessionMarkerExists;
    private const long SessionMarkerCacheTtlMs = 1000;

    internal static void InvalidateTouchpadSessionMarkerCache() => _sessionMarkerCheckedAt = long.MinValue;

    private static bool HasTouchpadSessionMarker()
    {
        string path = AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json";
        long now = Environment.TickCount64;
        if (!TestHookEnabled
            && string.Equals(path, _sessionMarkerPath, StringComparison.OrdinalIgnoreCase)
            && _sessionMarkerCheckedAt != long.MinValue
            && now >= _sessionMarkerCheckedAt
            && now - _sessionMarkerCheckedAt < SessionMarkerCacheTtlMs)
        {
            return _sessionMarkerExists;
        }
        bool exists = File.Exists(path);
        _sessionMarkerPath = path;
        _sessionMarkerCheckedAt = now;
        _sessionMarkerExists = exists;
        return exists;
    }

    // Windows multi-finger gestures are disabled only while the session log file exists (TouchpadAyarlari applied).
    internal static bool MultiFingerOwned => Mode == CalismaModu.Etkin && AyarlarYoneticisi.AktifAyarlar.bloke_jestleri && HasTouchpadSessionMarker();
    internal static bool ThreeFingerDragActive => MultiFingerOwned && ThreeFingerModePolicy.IsDrag(AyarlarYoneticisi.AktifAyarlar.uc_parmak_modu);
    internal static bool TwoFingerPinchOwned => Mode == CalismaModu.Etkin && AyarlarYoneticisi.AktifAyarlar.iki_parmak_yakinlastirma_engelle && HasTouchpadSessionMarker();
    internal static bool TwoFingerScrollOwned => Mode == CalismaModu.Etkin && AyarlarYoneticisi.AktifAyarlar.iki_parmak_kaydirma_engelle && HasTouchpadSessionMarker();
    internal static bool TwoFingerTapOwned => Mode == CalismaModu.Etkin && (AyarlarYoneticisi.AktifAyarlar.iki_parmak_tik_engelle || !HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar)) && HasTouchpadSessionMarker();
    private static void DispatchMulti(TriggerRef trigger)
    {
        using var attempt = MacroTrace.EnsureAttempt();
        MacroTrace.Info("trigger", "multi", "Multi-finger trigger received.", new { trigger });
        if (ClipboardLayer.IsActiveMode && trigger.Kind == TriggerKind.MultiTap && trigger.Fingers == 3 && ClipboardLayer.Handle(trigger))
        {
            MacroTrace.Info("gate", "clipboard-consumed", "Clipboard mode exited via 3-finger tap.", new { trigger });
            return;
        }
        if (Mode == CalismaModu.Etkin && trigger.Fingers >= 3 && !MultiFingerOwned)
        { MacroTrace.Warn("gate", "windows-gestures", "Windows gestures are enabled; app trigger is blocked.", new { trigger }); SetStatus(trigger + " detected; app trigger is disabled while Windows 3/4-finger gestures are enabled (Settings: Block Windows gestures)."); return; }
        LastTriggeredEvent = new(trigger.ToString(), Environment.TickCount64);
        if (ClipboardLayer.IsOpen && ClipboardLayer.Handle(trigger)) { MacroTrace.Info("gate", "clipboard-consumed", "Trigger consumed by clipboard layer.", new { trigger }); return; }
        RequestMacro(trigger);
    }
    internal static void SetAutoEnableForTest(bool value) => _autoEnableOnFirstTouch = value;
    internal static bool AutoEnableOnFirstTouchForTest => _autoEnableOnFirstTouch;
    internal static ThreeFingerDragEngine ReplaceThreeFingerDragForTest(ThreeFingerDragEngine engine)
    {
        var previous = ThreeFingerDrag;
        ThreeFingerDrag = engine ?? throw new ArgumentNullException(nameof(engine));
        return previous;
    }
    internal static void HandleDeviceRemovedForTest(IntPtr device) => DeviceRemoved(device);
    private static bool ProcessThreeFingerDrag(TouchpadReport frame, long now)
    {
        if (!ThreeFingerDragActive)
        {
            if (ThreeFingerDrag.IsActive)
                ThreeFingerDrag.ForceRelease("drag-disabled");
            return false;
        }
        return ThreeFingerDrag.Process(frame, now);
    }
    internal static void AcceptReport(TouchpadReport frame)
    {
        DeviceTrace.Frame(frame);
        long now = Environment.TickCount64;
        if (frame != null && frame.Device != IntPtr.Zero)
        {
            bool newlySelected = Router.SelectedDevice == IntPtr.Zero;
            Router.TrySelectDevice(frame.Device);
            newlySelected = newlySelected && Router.SelectedDevice == frame.Device;
            if (_autoEnableOnFirstTouch && Mode != CalismaModu.Etkin)
            {
                _autoEnableOnFirstTouch = false;
                SetMode(CalismaModu.Etkin);
            }
            else if (newlySelected)
            {
                StateChanged?.Invoke();
            }
            if (frame.Device == Router.SelectedDevice)
            {
                PostLiveTouchTelemetry(frame, now);
            }
        }
        if (OnboardingPassiveMode || AltGrWindowPicker.IsAnyArmed)
        {
            if (ThreeFingerDrag.IsActive)
                ThreeFingerDrag.ForceRelease(OnboardingPassiveMode ? "onboarding-passive" : "altgr-picker");
            return;
        }
        if (RadialMenu.IsSessionActive)
        {
            if (!_radialSuppressedInput)
            {
                _radialSuppressedInput = true;
                CancelInput("radial-menu-active");
            }
            return;
        }
        _radialSuppressedInput = false;
        if (frame != null && frame.Device == Router.SelectedDevice)
        {
            ClickGuard.Observe(frame, now);
            bool hybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            if (hybrid)
            {
                if (Tuval?.EgitimModundaMi == true)
                {
                    if (Tuval.EgitimKarariBekleniyor)
                    {
                        ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
                        Router.Cancel("training-decision");
                        return;
                    }
                    bool anyTouch = false;
                    foreach (var c in frame.Contacts)
                    {
                        if (c != null && c.IsTouching)
                        {
                            anyTouch = true;
                            break;
                        }
                    }
                    ClickGuard.SetHybridState(
                        (int)(anyTouch ? HybridSessionState.EdgeLocked : HybridSessionState.Idle),
                        anyTouch ? 0 : now + HybridFrameEngine.PostLiftEdgeDrainMs);
                    Router.Process(frame, now);
                    return;
                }
                var rawLayout = AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni;
                if (!ReferenceEquals(rawLayout, _cachedHybridLayoutRaw))
                {
                    _cachedHybridLayoutRaw = rawLayout;
                    _cachedHybridLayout = HybridFrameLayoutPolicy.Normalize(rawLayout);
                }
                HybridEngine.Layout = _cachedHybridLayout;
                var hState = HybridEngine.ObserveFrame(frame, CachedHybridZoneResolver, now);
                ClickGuard.SetHybridState((int)hState, HybridEngine.EdgeDrainUntilMs);

                // Multi-finger touches always belong to Windows (or explicit multi bindings) in Hybrid mode.
                bool consumedByDrag = ProcessThreeFingerDrag(frame, now);
                if (consumedByDrag)
                {
                    Multi.Cancel("three-finger-drag");
                    TipTap.Cancel("three-finger-drag");
                }
                else
                {
                    TipTap.Process(frame, now);
                    Multi.AllowTwoFingerHold = ClipboardLayer.IsActiveMode;
                    Multi.Process(frame, now);
                }

                if (hState == HybridSessionState.MouseAllowed)
                {
                    if (_lastHybridState != HybridSessionState.MouseAllowed)
                    {
                        _lastHybridState = HybridSessionState.MouseAllowed;
                        Router.Cancel("hybrid-mouse-allowed");
                    }
                    return;
                }
                _lastHybridState = hState;
                Router.Process(frame, now);
                return;
            }

            // Multi first: it must know a multi-contact touch is being tracked before the router cancels the single-finger path.
            bool dragConsumed = ProcessThreeFingerDrag(frame, now);
            if (dragConsumed)
            {
                Multi.Cancel("three-finger-drag");
                TipTap.Cancel("three-finger-drag");
            }
            else
            {
                TipTap.Process(frame, now);
                Multi.AllowTwoFingerHold = ClipboardLayer.IsActiveMode;
                Multi.Process(frame, now);
            }
        }
        Router.Process(frame, now);
    }
    public static void CancelInput(string reason)
    {
        ThreeFingerDrag.ForceRelease(reason);
        TipTap.Cancel(reason);
        HybridEngine.Reset();
        _lastHybridState = HybridSessionState.Idle;
        ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        Router.Cancel(reason);
    }
    private static void AcceptMouse(IntPtr source)
    {
        bool captureOrPending = PointerCapture?.IsCaptured == true || Tuval?.HasPendingGesture == true;
        if ((!captureOrPending && !ClickGuard.SuppressTouchpadMove) || source == IntPtr.Zero) return;
        var kind = MouseDevices.Classify(source, Router.SelectedDevice);
        if (DeviceTrace.Enabled) DeviceTrace.Event("mouse", new { kind = kind.ToString() });
        if (kind == MouseSourceKind.Ambiguous) return;
        long now = Environment.TickCount64;
        bool suppressUnknownDuringPhysicalClick = kind == MouseSourceKind.Unknown
            && ClickGuard.Armed
            && (ClickGuard.IsPhysicalButtonHeld || ClickGuard.WasPhysicalBlockedRecently(now, 450));
        if (kind != MouseSourceKind.Touchpad && !suppressUnknownDuringPhysicalClick)
            ClickGuard.NoteExternalMouse(now);
        if (!captureOrPending) return;
        if (PointerCapture?.IsCaptured == true) PointerCapture.ExternalMouseActivity(kind == MouseSourceKind.Touchpad, kind != MouseSourceKind.Unknown);
        else if (kind != MouseSourceKind.Touchpad)
        {
            Tuval?.CancelContact("external-mouse-priority");
            SetStatus("Mouse priority: pending gesture cancelled.");
        }
    }

    internal static void ConfigureCursorCapture(ICursorCaptureBackend? backend, bool watchdog = false)
    {
        PointerCapture?.Dispose();
        PointerCapture = backend == null ? null : new CursorCaptureController(backend, watchdog);
        if (PointerCapture != null)
        {
            PointerCapture.Notice += CaptureNotice;
            PointerCapture.ReassertDuringOwnActivity = () => WindowsMacroRuntime.IsActive;
        }
    }

    private static void CaptureNotice(CursorCaptureNotice notice)
    {
        void Apply()
        {
            // A delayed watchdog notification must not cancel a newer finger contact.
            if (Exiting || PointerCapture?.Episode != notice.Episode) return;
            if (notice.CancelContact) Router.Cancel(notice.Reason);
            SetStatus(notice.Reason.Contains("mouse-priority", StringComparison.Ordinal)
                ? "Mouse priority: drawing cancelled. Lift your finger and draw again."
                : "Cursor released; drawing cancelled. Lift your finger and try again. (" + notice.Reason + ")");
        }
        if (Tuval?.IsHandleCreated == true && !Tuval.IsDisposed && Tuval.InvokeRequired)
        {
            try { Tuval.BeginInvoke(Apply); } catch (InvalidOperationException) { }
        }
        else Apply();
    }

    public static void UpdateCursorContact(bool down)
    {
        bool hybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
        bool enabled = !OnboardingPassiveMode && Mode != CalismaModu.Duraklatildi && Tuval?.EgitimKarariBekleniyor != true
            && (hybrid
                ? HybridEngine.State == HybridSessionState.EdgeLocked
                : AyarlarYoneticisi.AktifAyarlar.imlec_yakalama);
        if (PointerCapture != null && !PointerCapture.Contact(down, Environment.TickCount64, enabled) && down && enabled)
            CancelInput("cursor-not-captured");
    }

    private static void DeviceRemoved(IntPtr device)
    {
        DeviceTrace.Event("device-removed", new { dev = device.ToInt64() & 0xffff, selected = device == Router.SelectedDevice });
        MouseDevices.Forget(device);
        if (device != Router.SelectedDevice) return;
        ThreeFingerDrag.ForceRelease("device-removed");
        Multi.Reset();
        Router.RemoveDevice(device);
        Tuval?.ForgetDevice();
        SetStatus("Touchpad disconnected; waiting for new touch.");
    }

    private static void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        DeviceTrace.Event("power", new { mode = args.Mode.ToString() });
        if (args.Mode == PowerModes.StatusChange) return;
        ReleaseCursor();
        RadialMenu.ForceCancel();
        ClickGuard.ResetButtonState();
        ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        if (Tuval == null || Tuval.IsDisposed || !Tuval.IsHandleCreated) return;
        try { Tuval.BeginInvoke(() => ApplyPowerModeChange(args.Mode)); } catch (InvalidOperationException) { }
    }

    internal static bool ApplyPowerModeChange(PowerModes mode)
    {
        if (mode == PowerModes.StatusChange) return false;
        HybridEngine.Reset();
        _lastHybridState = HybridSessionState.Idle;
        ClickGuard.ResetButtonState();
        ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        ReleaseCursor();
        if (mode == PowerModes.Suspend)
        {
            _resumeActiveAfterPower = Mode == CalismaModu.Etkin || _autoEnableOnFirstTouch;
            Tuval?.CancelContact("power-suspend");
            ThreeFingerDrag.ForceRelease("power-suspend");
            Multi.Cancel("power-suspend");
            if (Mode == CalismaModu.Etkin)
                SetMode(CalismaModu.Duraklatildi, persistMode: false);
            DeviceRemoved(Router.SelectedDevice);
            SetStatus("System entering sleep; will resume on first touch after wake.");
            return true;
        }
        if (mode == PowerModes.Resume)
        {
            DeviceRemoved(Router.SelectedDevice);
            if (_resumeActiveAfterPower && !AyarlarYoneticisi.YazmaEngelli)
            {
                _resumeActiveAfterPower = false;
                _autoEnableOnFirstTouch = true;
                SetStatus("System resumed; Command mode will activate on first touch.");
            }
            else
            {
                SetStatus("System resumed; waiting for new touch.");
            }
            return true;
        }
        return false;
    }

    internal static string CaptureDisplayLayoutSignature()
    {
        int monitors = GetSystemMetrics(80); // SM_CMONITORS
        int vx = GetSystemMetrics(76);       // SM_XVIRTUALSCREEN
        int vy = GetSystemMetrics(77);       // SM_YVIRTUALSCREEN
        int vw = GetSystemMetrics(78);       // SM_CXVIRTUALSCREEN
        int vh = GetSystemMetrics(79);       // SM_CYVIRTUALSCREEN
        int pw = GetSystemMetrics(0);        // SM_CXSCREEN
        int ph = GetSystemMetrics(1);        // SM_CYSCREEN
        if (monitors <= 0 || vw <= 0 || vh <= 0 || pw <= 0 || ph <= 0)
            return "";
        return $"{monitors}:{vx},{vy},{vw}x{vh}:{pw}x{ph}";
    }

    internal static bool ShouldCancelOnDisplayChange(ref string previousSignature, string currentSignature)
    {
        if (string.IsNullOrEmpty(currentSignature))
            return true;
        if (string.IsNullOrEmpty(previousSignature))
        {
            previousSignature = currentSignature;
            return false;
        }
        if (string.Equals(previousSignature, currentSignature, StringComparison.Ordinal))
            return false;
        previousSignature = currentSignature;
        return true;
    }

    private static void DisplayChanged(object? sender, EventArgs args)
    {
        string current = CaptureDisplayLayoutSignature();
        bool layoutChanged;
        lock (_displaySignatureLock)
            layoutChanged = ShouldCancelOnDisplayChange(ref _lastDisplayLayoutSignature, current);
        if (!layoutChanged)
        {
            DeviceTrace.Event("system", new { message = "display-change-ignored-unchanged", signature = current });
            return;
        }
        CancelForSystemChange("Display layout changed; waiting for new touch.");
    }
    private static void SessionChanged(object sender, SessionSwitchEventArgs args) => CancelForSystemChange("Session state changed; waiting for new touch.");
    private static void CancelForSystemChange(string message)
    {
        DeviceTrace.Event("system", new { message });
        WindowsMacroRuntime.CancelPending();
        RadialMenu.ForceCancel();
        ClickGuard.ResetButtonState();
        ClickGuard.SetHybridState((int)HybridSessionState.Idle, 0);
        ReleaseCursor();
        if (Tuval == null || Tuval.IsDisposed || !Tuval.IsHandleCreated) return;
        try { Tuval.BeginInvoke(() => { CancelInput("system-environment-changed"); SetStatus(message); }); }
        catch (InvalidOperationException) { }
    }

    public static void ShowSettings()
    {
        if (Exiting) return;
        if (SettingsHost != null) { SettingsHost.Show(); return; }
        if (KontrolMerkezi == null || KontrolMerkezi.IsDisposed) KontrolMerkezi = new AyarlarArayuzu();
        KontrolMerkezi.Show();
        KontrolMerkezi.WindowState = FormWindowState.Normal;
        KontrolMerkezi.Activate();
    }

    public static void ReleaseCursor()
    {
        PointerCapture?.Cancel();
    }
    private static int RunUiCdpHost(string[] args, int cdpPort)
    {
        int settingsIndex = Array.IndexOf(args, "--settings");
        if (settingsIndex >= 0 && settingsIndex + 1 < args.Length)
            AyarlarYoneticisi.Yapilandir(args[settingsIndex + 1]);
        int udfIndex = Array.IndexOf(args, "--user-data-dir");
        string? udf = udfIndex >= 0 && udfIndex + 1 < args.Length ? args[udfIndex + 1] : null;

        Control.CheckForIllegalCrossThreadCalls = true;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine("[CDP-HOST FATAL] AppDomain: " + e.ExceptionObject);
            Environment.Exit(3);
        };
        Application.ThreadException += (_, e) =>
        {
            Console.Error.WriteLine("[CDP-HOST FATAL] ThreadException: " + e.Exception);
            Environment.Exit(3);
        };

        AyarlarYoneticisi.Yukle();
        try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new BlueprintMediaProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new OsSystemProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new OfficeComProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ClipboardCommandProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new SoundCommandProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ImageMacroProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new SliderMacroProvider()); } catch (InvalidOperationException) { }
        try { SystemCommandRegistry.Register(new ContextActionProvider()); } catch (InvalidOperationException) { }
        try { StarterProfileSeeder.TrySeedFreshProfile(WindowsMacroRuntime.Service, WindowsMacroRuntime.Profile); }
        catch (Exception ex) { MacroTrace.Warn("startup", "starter-seeder-cdp", "Failed to seed starter defaults.", error: ex); }

        UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        using var form = new WebSettingsForm(
            new BridgeRouter(),
            () => { },
            skipWebViewInit: false,
            remoteDebuggingPort: cdpPort,
            customUserDataFolder: udf);
        Application.Run(form);
        return 0;
    }

    public static void ExitApplication() { Exiting = true; Cleanup(); Application.Exit(); }
    private static void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        ThreeFingerDrag.ForceRelease("shutdown");
        Tuval?.AppSliderRail.ForceRelease();
        _testHook?.Dispose();
        Exiting = true;
        Mode = CalismaModu.Duraklatildi;
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.SessionSwitch -= SessionChanged;
        _input?.Dispose();
        if (Tuval != null && !Tuval.IsDisposed) Tuval.CancelContact("application-exit");
        ModulatorDenetleyici.CancelPending();
        ModulatorDenetleyici.Shutdown();
        WindowsMacroRuntime.Shutdown();
        EbruAudioEngine.Shutdown();
        SoundEngine.Shutdown();
        ReleaseCursor();
        PointerCapture?.Dispose();
        RadialMenu.Dispose();
        ClickGuard.Dispose();
        DeviceTrace.Stop();
        string sessionMarker = AyarlarYoneticisi.DosyaYolu + ".touchpad-session.json";
        if (File.Exists(sessionMarker))
        {
            if (TestHookEnabled)
            {
                try { File.Delete(sessionMarker); } catch { }
            }
            else if (!TouchpadAyarlari.Kurtar())
            {
                Console.Error.WriteLine("Tercih kurtarma bekliyor: " + TouchpadAyarlari.SonHata);
            }
        }
        InvalidateTouchpadSessionMarkerCache();
        ClipboardLayer.Shutdown();
        SettingsHost?.Dispose();
        SettingsHost = null;
        KontrolMerkezi?.Dispose();
        Tuval?.Dispose();
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr changeFilterStruct);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
