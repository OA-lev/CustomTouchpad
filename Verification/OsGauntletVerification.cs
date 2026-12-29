#nullable enable
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// Ayrı PID'li HostileTarget üzerinde gerçek OS/UIA3/NCC/SendInput/Focus entegrasyonunu sınayan
/// Katman 3 doğrulama koşucusu (Kapı 3 + Kapı 5).
/// </summary>
internal static class OsGauntletVerification
{
    private const int VkEscape = 0x1B;
    private const int VkLButton = 0x01;

    private sealed class LocalTemplateAnchorFinder(ImageTemplateStore store) : ISliderAnchorFinder
    {
        private readonly ImageTemplateMatcher _matcher = new();
        private readonly GdiScreenCaptureProvider _capture = new();

        public bool TryFindTemplateCenter(string templateId, IntPtr hwnd, double minScore, out Point screenCenter)
        {
            screenCenter = Point.Empty;
            if (string.IsNullOrWhiteSpace(templateId) || hwnd == IntPtr.Zero) return false;
            var template = store.Get(templateId);
            if (template == null) return false;
            var button = store.LoadButtonFrame(template.Id);
            if (button == null) return false;
            var frame = _capture.CaptureWindow(hwnd);
            var res = _matcher.Find(frame, template, button, null);
            if (!res.Found || res.Match == null || res.Match.Score < minScore)
                return false;
            var b = res.Match.ScreenBounds;
            screenCenter = new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
            return true;
        }
    }

    public static int Run()
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string tempDir = Path.Combine(Path.GetTempPath(), "ct_gauntlet_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string stateFile = Path.Combine(tempDir, "hostile_state.json");
        string templateDir = Path.Combine(tempDir, "templates");
        string sliderDir = Path.Combine(tempDir, "sliders");
        Directory.CreateDirectory(templateDir);
        Directory.CreateDirectory(sliderDir);

        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Current executable path unavailable.");
        Process? hostileProc = null;
        int passed = 0;
        int failed = 0;
        bool aborted = false;

        bool EscPressed() => (GetAsyncKeyState(VkEscape) & 0x8000) != 0;

        bool WaitUntil(Func<bool> condition, int timeoutMs = 3000, int pollMs = 15)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (EscPressed())
                {
                    aborted = true;
                    return false;
                }
                Application.DoEvents();
                if (condition()) return true;
                Thread.Sleep(pollMs);
            }
            Application.DoEvents();
            return condition();
        }

        HostileTargetStateDto? ReadState()
        {
            try
            {
                if (!File.Exists(stateFile)) return null;
                string json = File.ReadAllText(stateFile);
                return JsonSerializer.Deserialize<HostileTargetStateDto>(json);
            }
            catch
            {
                return null;
            }
        }

        void BringToFrontAndWait(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
            if (GetForegroundWindow() != hwnd)
            {
                IntPtr curFg = GetForegroundWindow();
                uint current = Win32SharedNative.GetCurrentThreadId();
                uint fgThread = curFg != IntPtr.Zero ? GetWindowThreadProcessId(curFg, out _) : 0;
                uint targetThread = GetWindowThreadProcessId(hwnd, out _);
                bool attachedFg = fgThread != 0 && fgThread != current && AttachThreadInput(current, fgThread, true);
                bool attachedTarget = targetThread != 0 && targetThread != current && targetThread != fgThread && AttachThreadInput(current, targetThread, true);
                try
                {
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attachedTarget) AttachThreadInput(current, targetThread, false);
                    if (attachedFg) AttachThreadInput(current, fgThread, false);
                }
            }
            if (!WaitUntil(() => GetForegroundWindow() == hwnd, 1500))
            {
                if (aborted) throw new OperationCanceledException("User pressed Esc.");
                throw new InvalidOperationException($"Could not bring hostile target to foreground (fg=0x{GetForegroundWindow():X}, target=0x{hwnd:X}).");
            }
        }

        void Check(bool ok, string msg)
        {
            if (aborted) throw new OperationCanceledException("User pressed Esc.");
            if (!ok) throw new InvalidOperationException(msg);
        }

        void Case(string name, Action test)
        {
            if (aborted) return;
            try
            {
                test();
                passed++;
                Console.WriteLine("PASS " + name);
            }
            catch (OperationCanceledException)
            {
                aborted = true;
                Console.WriteLine("ABORTED " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                Arguments = $"--hostile-target --state-file \"{stateFile}\""
            };
            hostileProc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start HostileTarget process.");

            if (!WaitUntil(() =>
            {
                var s = ReadState();
                return s is { Ready: true } && IsWindowVisible(new IntPtr(s.Hwnd));
            }, 6000))
            {
                Console.Error.WriteLine(aborted ? "ABORTED during startup" : "FAIL HostileTarget did not become ready in time.");
                return aborted ? 2 : 1;
            }

            var initialState = ReadState()!;
            IntPtr hostileHwnd = new IntPtr(initialState.Hwnd);

            // 1. DPI & Freeze Capture color/bounds alignment
            Case("gauntlet_dpi_and_freeze_color_alignment", () =>
            {
                BringToFrontAndWait(hostileHwnd);
                var s = ReadState()!;
                var capture = new GdiScreenCaptureProvider();
                var frame = capture.CaptureVirtualDesktop();

                int lx = s.ColorBoxCenter.X - frame.Bounds.Left;
                int ly = s.ColorBoxCenter.Y - frame.Bounds.Top;
                Check(lx >= 0 && ly >= 0 && lx < frame.Width && ly < frame.Height,
                    $"ColorBoxCenter ({s.ColorBoxCenter.X},{s.ColorBoxCenter.Y}) outside captured frame {frame.Bounds}.");

                int idx = ly * frame.Stride + lx * 4;
                byte b = frame.BgraPixels[idx];
                byte g = frame.BgraPixels[idx + 1];
                byte r = frame.BgraPixels[idx + 2];
                Check(r >= 240 && g <= 15 && b >= 240,
                    $"ColorBox center pixel mismatch: expected #FF00FF, got R={r} G={g} B={b} at local ({lx},{ly}).");

                Check(capture.TryGetWindowBounds(hostileHwnd, out var gotBounds),
                    "TryGetWindowBounds failed for hostile target.");
                int cx1 = s.WindowBounds.X + s.WindowBounds.Width / 2;
                int cy1 = s.WindowBounds.Y + s.WindowBounds.Height / 2;
                int cx2 = gotBounds.Left + gotBounds.Width / 2;
                int cy2 = gotBounds.Top + gotBounds.Height / 2;
                int dx = Math.Abs(cx1 - cx2);
                int dy = Math.Abs(cy1 - cy2);
                Check(dx <= 4 && dy <= 4,
                    $"Window center mismatch: GetWindowRect=({cx1},{cy1}) vs DWM=({cx2},{cy2}), delta=({dx},{dy}).");
            });

            // 2. Overlay / Mini-HUD does not cause WM_KILLFOCUS on external process
            Case("gauntlet_overlay_no_killfocus", () =>
            {
                BringToFrontAndWait(hostileHwnd);
                int beforeKill = ReadState()!.KillFocusCount;

                using var hud = new PickerMiniHudForm(() => { });
                hud.Show();
                Check(WaitUntil(() => hud.IsHandleCreated && IsWindowVisible(hud.Handle), 1500),
                    "PickerMiniHudForm did not become visible.");

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 180)
                {
                    Application.DoEvents();
                    Thread.Sleep(15);
                }

                IntPtr fgWhileOpen = GetForegroundWindow();
                hud.Close();
                int afterKill = ReadState()!.KillFocusCount;
                Check(afterKill == beforeKill,
                    $"HostileTarget received WM_KILLFOCUS while HUD opened (before={beforeKill}, after={afterKill}).");
                Check(fgWhileOpen == hostileHwnd,
                    $"Foreground shifted while HUD opened (fg=0x{fgWhileOpen:X}, hostile=0x{hostileHwnd:X}).");
            });

            // 3. 10x self-capture race test
            Case("gauntlet_self_capture_race_10x", () =>
            {
                using var settings = new WebSettingsForm(new BridgeRouter(), () => { }, skipWebViewInit: true)
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(780, 100),
                    Size = new Size(380, 260),
                    MinimumSize = new Size(200, 150)
                };
                settings.Show();
                Check(WaitUntil(() => settings.IsHandleCreated && IsWindowVisible(settings.Handle), 1500),
                    "WebSettingsForm failed to show.");

                for (int round = 1; round <= 10; round++)
                {
                    settings.Activate();
                    WaitUntil(() => GetForegroundWindow() == settings.Handle, 800);

                    settings.SuspendForElementPicker(true);
                    bool leftOwn = WaitUntil(() =>
                    {
                        IntPtr fg = GetForegroundWindow();
                        if (fg == IntPtr.Zero) return false;
                        GetWindowThreadProcessId(fg, out uint pid);
                        return pid != Environment.ProcessId;
                    }, 1500);

                    IntPtr resolved = GetForegroundWindow();
                    GetWindowThreadProcessId(resolved, out uint resolvedPid);
                    Check(leftOwn && resolvedPid != (uint)Environment.ProcessId,
                        $"Self-capture on round {round}/10 (resolved=0x{resolved:X}, pid={resolvedPid}, ownPid={Environment.ProcessId}).");

                    settings.SuspendForElementPicker(false);
                    Check(WaitUntil(() => !IsIconic(settings.Handle) && IsWindowVisible(settings.Handle), 1500),
                        $"WebSettingsForm did not restore on round {round}/10.");
                }

                settings.Close();
            });

            // 4. Fake S_OK UIA Invoke must fall back to physical click
            Case("gauntlet_fake_invoke_physical_fallback", () =>
            {
                BringToFrontAndWait(hostileHwnd);
                var before = ReadState()!;

                var target = new WindowsWindowTarget(
                    Handle: hostileHwnd.ToInt64(),
                    ProcessId: hostileProc!.Id,
                    ProcessStartTicks: hostileProc.StartTime.ToUniversalTime().Ticks,
                    ExecutablePath: exePath,
                    ClassName: before.ClassName,
                    Title: HostileTargetApp.WindowTitle);

                var selector = new WindowsElementSelector(
                    RuntimeId: "",
                    AutomationId: "LiarButton",
                    ControlType: "Button",
                    ClassName: "",
                    Name: "Sonraki");

                var step = new WindowsMacroStep(WindowsStepKind.InvokeElement, selector, "")
                {
                    Method = WindowsActionMethod.Invoke,
                    TimeoutMs = 5000
                };

                var result = Task.Run(() =>
                {
                    using var driver = new WindowsUiaDriver();
                    return driver.Execute(target, step, CancellationToken.None);
                }).GetAwaiter().GetResult();

                bool clicked = WaitUntil(() => (ReadState()?.RealClickCount ?? 0) == before.RealClickCount + 1, 2000);
                var after = ReadState()!;
                Check(clicked,
                    $"Fake UIA Invoke did not trigger physical click fallback. before={before.RealClickCount}, after={after.RealClickCount}, method={result.Method}, msg={result.Message}");
            });

            // 5. Group-masked custom slider (external NCC anchor + DIP track + live rail)
            Case("gauntlet_custom_group_slider_and_60hz_rail", () =>
            {
                BringToFrontAndWait(hostileHwnd);
                var before = ReadState()!;
                var captureProvider = new GdiScreenCaptureProvider();
                var frame = captureProvider.CaptureWindow(hostileHwnd);

                var captureResult = new SliderTrackCaptureResult(
                    Frame: frame,
                    LocalStart: new Point(before.SliderP0.X - frame.Bounds.Left, before.SliderP0.Y - frame.Bounds.Top),
                    LocalEnd: new Point(before.SliderP1.X - frame.Bounds.Left, before.SliderP1.Y - frame.Bounds.Top),
                    Name: "HostileSlider",
                    AppHint: "N",
                    TargetHwnd: hostileHwnd,
                    DpiScale: before.DpiScale,
                    LocalWakePoint: null);

                var templateStore = new ImageTemplateStore(templateDir);
                var sliderStore = new SliderTargetStore(sliderDir);
                var spec = SliderAnchorExtractor.BuildSpecFromCapture(captureResult, templateStore, probeUia: false);
                Check(spec.VisualTrack != null && !string.IsNullOrWhiteSpace(spec.VisualTrack.StartAnchorTemplateId),
                    "SliderAnchorExtractor did not extract an external Sobel anchor template.");
                sliderStore.Save(spec);

                var anchorFinder = new LocalTemplateAnchorFinder(templateStore);
                var engine = new SliderExecutionEngine(
                    NativeSliderUiaBridge.Instance,
                    NativeSliderPointerBridge.Instance,
                    anchorFinder,
                    () => sliderStore);

                var execRes = engine.ExecuteAsync(
                    spec,
                    SliderActionMode.SetAbsolute,
                    75.0,
                    restoreCursor: true,
                    allowBlindFallback: false,
                    CancellationToken.None).GetAwaiter().GetResult();

                bool reached75 = WaitUntil(() => Math.Abs((ReadState()?.SliderPercent ?? -1) - 75.0) <= 8.0, 2000);
                double afterAbs = ReadState()!.SliderPercent;
                Check(execRes.Success && reached75,
                    $"Custom slider absolute set to 75% failed. ok={execRes.Success}, msg={execRes.Message}, applied={execRes.AppliedPercent}, actual={afterAbs:F1}%");

                // Now drive the 60 Hz rail session downward
                using var rail = new SliderRailSession(
                    NativeSliderUiaBridge.Instance,
                    NativeSliderPointerBridge.Instance,
                    anchorFinder,
                    () => sliderStore,
                    () => Environment.TickCount64,
                    EscPressed);

                Check(rail.Begin(spec, sensitivity: 1.0, restoreCursor: true, autoTimer: false),
                    "SliderRailSession.Begin failed.");

                for (int i = 0; i < 6; i++)
                {
                    if (EscPressed()) throw new OperationCanceledException("User pressed Esc.");
                    rail.PushDelta(-6.0);
                    rail.Tick();
                    Thread.Sleep(22);
                    Application.DoEvents();
                }

                rail.End();
                Thread.Sleep(SliderRailSession.ReleaseDampingMs + 45);
                rail.Tick();
                Application.DoEvents();

                double afterRail = ReadState()!.SliderPercent;
                bool lbuttonDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
                Check(afterRail < 62.0,
                    $"Rail session did not drag custom slider down (afterAbs={afterAbs:F1}%, afterRail={afterRail:F1}%).");
                Check(!rail.IsPointerDown, "Rail session still reports IsPointerDown=true after release.");
                Check(!lbuttonDown, "VK_LBUTTON remained physically stuck down after rail release!");
            });
        }
        finally
        {
            // Safety: never leave virtual left mouse button stuck down
            if ((GetAsyncKeyState(VkLButton) & 0x8000) != 0)
            {
                try { NativeSliderPointerBridge.Instance.LeftUp(); } catch { }
            }

            if (hostileProc != null)
            {
                try { if (!hostileProc.HasExited) hostileProc.Kill(entireProcessTree: true); } catch { }
                try { hostileProc.Dispose(); } catch { }
            }

            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }

        if (aborted)
        {
            Console.WriteLine($"ABORTED ({passed} passed, {failed} failed)");
            return 2;
        }
        Console.WriteLine($"SUMMARY {passed}/{passed + failed} PASS");
        return failed == 0 ? 0 : 1;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);
}
