using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CustomTouchpad;

internal static partial class CoreVerification
{
    private static readonly List<object> Results = new();
    private static int _failures;
    private static void Check([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private static void Case(string name, Action test)
    {
        var prevSync = SynchronizationContext.Current;
        try { test(); Results.Add(new { name, passed = true, error = "" }); Console.WriteLine("PASS " + name); }
        catch (Exception ex) { _failures++; Results.Add(new { name, passed = false, error = ex.Message }); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
        finally { SynchronizationContext.SetSynchronizationContext(prevSync); }
    }
    private sealed class DelayedReadbackKeyboardSession(Func<int, string?> readText) : ITargetKeyboardSession
    {
        private int _reads;
        public KeyboardChecks Check(bool mayFocus, CancellationToken token) => new();
        public int Send(IReadOnlyList<KeyboardStroke> strokes) => strokes.Count;
        public string? ExpectedText(string text) => text;
        public string? ReadText() => readText(++_reads);
        public bool TrySelection(out string selection) { selection = ""; return false; }
        public KeyboardClipboardSnapshot CaptureClipboard() => new(0, new());
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken token) => null;
        public bool RestoreClipboard(KeyboardClipboardSnapshot saved, uint expected) => true;
    }
    private sealed class CellNode(string type, CellNode? parent = null)
    {
        internal string Type = type;
        internal CellNode? Parent = parent;
        internal bool Action, Scope = true;
        internal bool Root { get; set; }
    }
    private static TouchpadReport Frame(int device = 1, int count = 1, bool down = true, int id = 7,
        float x = 500, float y = 300, bool confident = true, bool buttons = false, bool left = false, bool right = false, bool complete = true)
        => new((IntPtr)device, complete && count > 0 ? new() { new TouchpadContact(id, new PointF2D(x, y), down, confident) } : new(), count, left, right, buttons, complete);

    public static int Run()
    {
        string folder = Path.GetFullPath(Path.Combine("audit", "runtime-verification", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        AyarlarYoneticisi.Yapilandir(Path.Combine(folder, "ayarlar.json"));
        Case("profile_input_sources_are_typed", () => {
            var gesture = TriggerRef.Gesture("BOLGE_1_TAP_1");
            var tap = TriggerRef.Tap(1, 1); var click = TriggerRef.Click(1, RegionButton.Left);
            Check(gesture != tap && tap != click && gesture.IsValid && tap.IsValid && click.IsValid, "input source collision");
            Check(TriggerCompatibility.SystemTrigger("BOLGE_1_TAP_1") == tap && !TriggerRef.Tap(7, 1).IsValid, "compatibility boundary");
        });
        Case("profile_diagnostic_gate_does_not_initialize_or_dispatch", () => {
            Program.RequestMacro("NO_MACRO"); Program.RequestMacro(TriggerRef.Tap(1, 1));
            Check(Program.Status.StartsWith("Diagnostic:") && !File.Exists(AyarlarYoneticisi.DosyaYolu + ".profile.json"), "diagnostic gate performed I/O or command");
        });
        Case("macro_request_blocks_explain_selection_training_and_pause", () => {
            Check(Program.MacroRequestBlockReason(CalismaModu.Etkin, false, false, true)!.Contains("Esc"), "picker refusal is silent");
            Check(Program.MacroRequestBlockReason(CalismaModu.Etkin, false, true, false)!.Contains("training"), "training refusal is silent");
            Check(Program.MacroRequestBlockReason(CalismaModu.Duraklatildi, false, false, false)!.Contains("paused"), "pause refusal is silent");
            Check(Program.MacroRequestBlockReason(CalismaModu.Etkin, false, false, false) == null, "command mode blocked without cause");
            Check(Program.MacroRequestBlockReason(CalismaModu.Tani, false, false, false) == null, "diagnostic mode no longer reaches its no-dispatch explanation");
        });
        Case("b3_set_mode_unselected_device_message", () => {
            var previousMode = Program.Mode;
            try {
                Program.SetMode(CalismaModu.Etkin);
                Check(Program.Status == "Touch the touchpad once before switching to Command mode (device not detected yet).",
                    "komut moduna gecis ret mesaji netlestirilmedi");
            } finally {
                Program.SetMode(previousMode);
            }
        });
        Case("first_touch_auto_enable_preserves_contact", () => {
            var router = new TouchpadFrameRouter();
            var phases = new List<bool>();
            var cancels = new List<string>();
            router.Touch += (_, down) => phases.Add(down);
            router.Cancelled += reason => cancels.Add(reason);

            Check(!router.TrySelectDevice(IntPtr.Zero), "sıfır cihaz seçilmemeli");
            Check(router.TrySelectDevice((IntPtr)42), "ilk geçerli cihaz bağlanmalı");
            Check(!router.TrySelectDevice((IntPtr)99), "ikinci farklı cihaz birincinin yerine geçmemeli");

            // Simulate switching mode BEFORE routing the first touch frame so the first tap is not cancelled mid-contact.
            router.Enabled = false;
            router.Enabled = true;
            cancels.Clear();

            router.Process(Frame(device: 42, count: 1, down: true, id: 1, x: 500, y: 300), 100);
            router.Process(Frame(device: 42, count: 0, down: false, id: 1, x: 500, y: 300), 150);

            Check(cancels.Count == 0, "ilk dokunuş iptal edilmemeli: " + string.Join(",", cancels));
            Check(phases.Count == 2 && phases[0] && !phases[1], "ilk dokunuş down+up tam iletilmeli");
            Check(StartupModePolicy.ResolveInitialMode("IlkDokunustaEtkin", null, out bool armed) == CalismaModu.Tani && armed,
                "IlkDokunustaEtkin başlangıç ilkesi ilk dokunuşu kurmalı");
            Check(Program.CommandDeviceMissing(false, true, IntPtr.Zero), "cihaz yokken eksik sayılmalı");
            Check(!Program.CommandDeviceMissing(false, true, (IntPtr)42), "cihaz seçilince komut modu açılabilmeli");
        });
        Case("b4_windows_draft_mark_stale_state", () => {
            var draft = new WindowsDraft();
            Check(!draft.Stale, "draft baslangicta stale olmamali");
            draft.MarkStale(true);
            Check(draft.Stale, "MarkStale(true) sonrasi stale true olmali");
            // StateText shows the rebind hint only once the draft has steps; an empty draft keeps its "pick an element" prompt.
            Check(!draft.Ready, "stale durumunda Ready false olmali");
            draft.MarkStale(false);
            Check(!draft.Stale, "MarkStale(false) sonrasi stale false olmali");
        });
        VerifyCursorCapture();
        VerifyGestureChanges();
        Case("touch_hold_classification", () => {
            var engine = new TouchContactEngine();
            var events = new List<TouchContactEvent>();
            int armedCount = 0;
            engine.HoldArmed += _ => armedCount++;
            engine.Changed += e => events.Add(e);

            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 100; t <= 700; t += 50)
            {
                engine.Process(new PointF2D(100, 100), true, t);
                engine.Tick(t);
            }
            Check(armedCount == 1, "HoldArmed should fire exactly once");
            engine.Process(new PointF2D(100, 100), false, 750);
            Check(events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Hold), "Completed kind Hold expected");

            engine = new TouchContactEngine();
            events.Clear();
            armedCount = 0;
            engine.HoldArmed += _ => armedCount++;
            engine.Changed += e => events.Add(e);
            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 100; t <= 700; t += 50)
            {
                float jitter = (t % 100 == 0) ? 15f : 0f;
                engine.Process(new PointF2D(100 + jitter, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(100, 100), false, 750);
            Check(armedCount == 1, "HoldArmed with jitter");
            Check(events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Hold), "Hold with jitter expected");

            engine = new TouchContactEngine();
            events.Clear();
            armedCount = 0;
            engine.HoldArmed += _ => armedCount++;
            engine.Changed += e => events.Add(e);
            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 100; t <= 700; t += 50)
            {
                float move = (t >= 300) ? 60f : 0f;
                engine.Process(new PointF2D(100 + move, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(160, 100), false, 750);
            Check(!events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Hold), "No Hold with 60px movement");

            engine = new TouchContactEngine();
            events.Clear();
            engine.Changed += e => events.Add(e);
            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 100; t <= 3000; t += 50)
            {
                engine.Process(new PointF2D(100, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(100, 100), false, 3050);
            Check(!events.Any(e => e.Phase == TouchContactPhase.Completed), "Completed yok on 3000ms hold");
            Check(events.Any(e => e.Phase == TouchContactPhase.Cancelled && e.Reason == "hold-too-long"), "Cancelled hold-too-long expected");

            engine = new TouchContactEngine();
            events.Clear();
            engine.Changed += e => events.Add(e);
            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 50; t <= 300; t += 50)
            {
                engine.Process(new PointF2D(100, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(100, 100), false, 300);
            Check(events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Tap), "Tap expected on 300ms stationary");

            engine = new TouchContactEngine { TrainingMode = true };
            events.Clear();
            engine.Changed += e => events.Add(e);
            engine.Process(new PointF2D(100, 100), true, 0);
            for (long t = 100; t <= 700; t += 50)
            {
                engine.Process(new PointF2D(100, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(100, 100), false, 750);
            Check(!events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Hold), "Hold not expected when TrainingMode=true");

            // Push-to-talk long hold in Zone 6 must not cancel after exceeding InactivityTimeoutMs (750) or HoldMaxMs (2500) once HoldArmed
            engine = new TouchContactEngine { IsLongHoldAllowed = r => r == 6 };
            events.Clear();
            armedCount = 0;
            engine.HoldArmed += _ => armedCount++;
            engine.Changed += e => events.Add(e);
            var reg6Pt = new PointF2D(1250, 700);
            engine.Process(reg6Pt, true, 0);
            engine.Tick(650);
            Check(armedCount == 1, "Bölge 6 uzun bas-konuşta HoldArmed tetiklenmeli");
            for (long t = 1500; t <= 4000; t += 500)
                engine.Tick(t);
            Check(!events.Any(e => e.Phase == TouchContactPhase.Cancelled), "Uzun bas-konuş Inactivity/HoldMaxMs ile iptal olmamalı");
            engine.Process(reg6Pt, false, 4100);
            Check(events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Hold), "Uzun bas-konuş kalkışta Completed/Hold vermeli");

            // Long hold in a disallowed zone (Zone 1) must still cancel as hold-too-long
            events.Clear();
            engine.Process(new PointF2D(100, 100), true, 5000);
            for (long t = 5100; t <= 8000; t += 100)
            {
                engine.Process(new PointF2D(100, 100), true, t);
                engine.Tick(t);
            }
            engine.Process(new PointF2D(100, 100), false, 8050);
            Check(events.Any(e => e.Phase == TouchContactPhase.Cancelled && e.Reason == "hold-too-long"), "İzinsiz bölgede hold-too-long sürmeli");
        });
        Case("touch_hold_1s_survives_inactivity_and_ebru_hold_splash_scales", () => {
            var engine = new TouchContactEngine { HoldMs = 1000 };
            int armedCount = 0;
            engine.HoldArmed += _ => armedCount++;
            engine.Process(new PointF2D(200, 200), true, 0);
            engine.Tick(800);
            Check(engine.HasContact && armedCount == 0, "1000ms HoldMs iken 800ms hareketsiz temas iptal olmamalı");
            engine.Tick(1000);
            Check(armedCount == 1, "1000ms'de HoldArmed tam 1 kez tetiklenmeli");

            var normalTap = new EbruTapEngine();
            normalTap.TriggerTap(100, autoSettle: true, autoSettleValid: true, radiusScale: 1.0f);
            Check(normalTap.Tick(260, out _, out _, out _, out _), "Normal damla aktif olmalı");
            int normalPixels = 0;
            for (int i = 3; i < normalTap.DisplayPixels.Length; i += 4)
                if (normalTap.DisplayPixels[i] > 40) normalPixels++;

            var holdTap = new EbruTapEngine();
            holdTap.TriggerTap(100, autoSettle: true, autoSettleValid: true, radiusScale: 1.5f);
            Check(holdTap.Tick(260, out _, out _, out _, out _), "1.5x hold damlası aktif olmalı");
            int holdPixels = 0;
            for (int i = 3; i < holdTap.DisplayPixels.Length; i += 4)
                if (holdTap.DisplayPixels[i] > 40) holdPixels++;
            Check(holdPixels > normalPixels * 1.45, $"1.5x hold damlası belirgin büyük olmalı (normalPx={normalPixels}, holdPx={holdPixels})");
        });
        Case("edge_mode_policy_app_audio_and_mic_volume_defaults", () => {
            Check(EdgeModePolicy.IsValid("AppAudio") && EdgeModePolicy.IsValid("MicVolume"),
                "EdgeModePolicy AppAudio ve MicVolume modlarını kabul etmeli");
            Check(EdgeModePolicy.IsValidHorizontal("AppAudio") && EdgeModePolicy.IsValidHorizontal("MicVolume"),
                "Yatay kenarlar AppAudio ve MicVolume modlarını kabul etmeli");
            Check(EdgeModePolicy.ResolveRightEdgeMode("AppAudio") == "AppAudio"
                && EdgeModePolicy.ResolveTopEdgeMode("MicVolume") == "MicVolume",
                "Sağ ve üst kenar çözücüler yeni modları korumalı");
            string rawJson = JsonSerializer.Serialize(new JsonVeriModeli());
            Check(!rawJson.Contains("kenar_ses_hedefleri") && !rawJson.Contains("kenar_mikrofon_hedefleri"),
                "Varsayılan JSON içinde boş kenar ses/mikrofon sözlükleri yazılmamalı");
        });
        Case("touch_corner_and_flick", () => {
            Check(TouchpadExtras.CornerOf(new PointF2D(10, 10)) == 1, "corner 1");
            Check(TouchpadExtras.CornerOf(new PointF2D(1490, 10)) == 2, "corner 2");
            Check(TouchpadExtras.CornerOf(new PointF2D(10, 890)) == 3, "corner 3");
            Check(TouchpadExtras.CornerOf(new PointF2D(1490, 890)) == 4, "corner 4");
            Check(TouchpadExtras.CornerOf(new PointF2D(750, 450)) == 0, "center not corner");

            var rightPts = new[] { new PointF2D(300, 450), new PointF2D(500, 450) };
            Check(TouchpadExtras.TryFlick(rightPts, 150, out var d1) && d1 == SwipeDirection.Right, "flick right 150ms");
            Check(!TouchpadExtras.TryFlick(rightPts, 600, out _), "flick 600ms false");

            var shortPts = new[] { new PointF2D(300, 450), new PointF2D(320, 450) };
            Check(!TouchpadExtras.TryFlick(shortPts, 150, out _), "flick short false");

            var longPts = new[] { new PointF2D(300, 450), new PointF2D(900, 450) };
            Check(!TouchpadExtras.TryFlick(longPts, 150, out _), "flick long false");

            var upPts = new[] { new PointF2D(750, 600), new PointF2D(750, 450) };
            Check(TouchpadExtras.TryFlick(upPts, 150, out var d2) && d2 == SwipeDirection.Up, "flick up 150ms");

            var diagPts = new[] { new PointF2D(300, 300), new PointF2D(500, 500) };
            Check(!TouchpadExtras.TryFlick(diagPts, 150, out _), "flick diagonal false");
        });
        Case("flick_defer_guard_and_fast_flick", () => {
            var fastRight = new[] { new PointF2D(300, 450), new PointF2D(450, 450) };
            Check(TouchpadExtras.TryFlick(fastRight, 30, out var df) && df == SwipeDirection.Right, "fast 30ms flick right");

            var pending = new[] { new PointF2D(300, 450) };
            Check(TouchpadExtras.CanStillBeFlick(pending, new PointF2D(420, 455), 100), "short straight motion stays deferred");
            Check(!TouchpadExtras.CanStillBeFlick(pending, new PointF2D(420, 455), 350), "slow motion >300ms releases draw");
            Check(!TouchpadExtras.CanStillBeFlick(pending, new PointF2D(750, 450), 100), "long motion releases draw");
            Check(!TouchpadExtras.CanStillBeFlick(pending, new PointF2D(450, 600), 100), "diagonal motion releases draw");
        });
        Case("actual_net8_runtime", () => Check(Environment.Version.Major == 8, Environment.Version.ToString()));
        Case("native_mouse_layout", () => {
            Check(Marshal.SizeOf<Win32.RAWMOUSE>() == 24, "size");
            Check(Marshal.OffsetOf<Win32.RAWMOUSE>(nameof(Win32.RAWMOUSE.usButtonFlags)).ToInt32() == 4, "flags");
            Check(Marshal.OffsetOf<Win32.RAWMOUSE>(nameof(Win32.RAWMOUSE.usButtonData)).ToInt32() == 6, "data");
        });
        Case("click_guard_rule", () => {
            long now = 10_000;
            Check(TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, now - 20, now), "fresh contact must block");
            Check(TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, now - TouchpadClickGuard.FreshContactMs, now), "boundary is fresh");
            Check(!TouchpadClickGuard.ShouldBlockPress(false, false, IntPtr.Zero, now - 20, now), "disarmed passes");
            Check(!TouchpadClickGuard.ShouldBlockPress(true, true, IntPtr.Zero, now - 20, now), "injected passes");
            Check(!TouchpadClickGuard.ShouldBlockPress(true, false, new IntPtr(0xFF515780L), now - 20, now), "touch/pen signature passes");
            Check(!TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, long.MinValue, now), "no contact passes (external mouse)");
            Check(!TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, now - TouchpadClickGuard.FreshContactMs - 1, now), "stale contact passes");
            Check(!TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, now + 5, now), "future contact time passes");
        });
        Case("click_guard_tracks_contact_button_and_lift", () => {
            using var guard = new TouchpadClickGuard();
            guard.Observe(Frame(x: 100, y: 800), 500);
            Check(guard.LastContactAt == 500, "contact time");
            guard.Observe(Frame(down: false, x: 100, y: 800), 520);
            Check(guard.LastContactAt == 500, "lift keeps the last contact time (Windows may click after the lift)");
            guard.Observe(Frame(count: 0, complete: false, buttons: true, left: true), 560);
            Check(guard.LastContactAt == 560, "button bit without contact (bottom edge) counts as activity");
        });
        Case("click_guard_tap_vs_physical_separation", () => {
            long now = 10_000;
            Check(TouchpadClickGuard.ShouldBlockTamYuzeyPress(true, false, false, false, IntPtr.Zero, now - 20, long.MinValue, now), "tap blocked when tap=true physical=false");
            Check(!TouchpadClickGuard.ShouldBlockTamYuzeyPress(true, false, true, false, IntPtr.Zero, now - 20, long.MinValue, now), "physical allowed when tap=true physical=false");
            Check(!TouchpadClickGuard.ShouldBlockTamYuzeyPress(false, true, false, false, IntPtr.Zero, now - 20, long.MinValue, now), "tap allowed when tap=false physical=true");
            Check(TouchpadClickGuard.ShouldBlockTamYuzeyPress(false, true, true, false, IntPtr.Zero, now - 20, long.MinValue, now), "physical blocked when tap=false physical=true");

            var legacy = new JsonVeriModeli { tik_engelleme = true, fiziksel_tik_engelleme = null };
            Check(ClickBlockPolicy.ResolvePhysicalClickBlock(legacy), "null inherits legacy tik_engelleme=true");
            var explicitOff = new JsonVeriModeli { tik_engelleme = true, fiziksel_tik_engelleme = false };
            Check(!ClickBlockPolicy.ResolvePhysicalClickBlock(explicitOff), "explicit false overrides legacy true");
            var explicitOn = new JsonVeriModeli { tik_engelleme = false, fiziksel_tik_engelleme = true };
            Check(ClickBlockPolicy.ResolvePhysicalClickBlock(explicitOn), "explicit true overrides legacy false");
        });
        MacroBlock6AVerification.RunCases(Case);
        Case("game_guard_rules", () => {
            Check(GameGuard.Evaluate(true, false, false, null).Blocked == true, "d3d full screen");
            Check(GameGuard.Evaluate(false, true, true, @"C:\x\a.exe").Blocked == true, "anti-cheat full screen");
            Check(GameGuard.Evaluate(false, true, true, @"C:\Program Files\Google\Chrome\Application\chrome.exe").Blocked == false, "browser full screen with anti-cheat allowed");
            Check(GameGuard.Evaluate(false, true, true, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe").Blocked == false, "edge full screen with anti-cheat allowed");
            Check(GameGuard.Evaluate(false, true, false, @"D:\SteamLibrary\steamapps\common\Game\g.exe").Blocked == true, "game library path full screen");
            Check(GameGuard.Evaluate(false, false, true, @"D:\SteamLibrary\steamapps\common\Game\g.exe").Blocked == false, "not full screen");
            Check(GameGuard.Evaluate(false, true, false, @"C:\Program Files\Notepad++\notepad++.exe").Blocked == false, "regular app full screen");
            Check(GameGuard.IsGameLibraryPath(null) == false, "null path");
        });
        Case("router_real_lift_completes_once", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int completed = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            Replay(router, Frame(), 0); Replay(router, Frame(down: false), 100); Replay(router, Frame(count: 0, down: false), 110);
            Check(completed == 1, "duplicate/missing completion");
        });
        Case("router_multicontact_requires_lift", () => {
            var router = new TouchpadFrameRouter(); int down = 0, cancelled = 0;
            router.Touch += (_, touching) => { if (touching) down++; }; router.Cancelled += _ => cancelled++;
            router.Process(Frame(count: 2), 0); router.Process(Frame(), 10); Check(down == 0 && cancelled > 0, "multi not suppressed");
            router.Process(Frame(count: 2, down: false), 20); router.Process(Frame(), 30); Check(down == 1, "all-up did not rearm");
        });
        Case("router_palm_rejected", () => {
            var router = new TouchpadFrameRouter(); int touch = 0;
            router.Touch += (_, down) => { if (down) touch++; }; router.Process(Frame(confident: false), 0);
            Check(touch == 0 && router.IsSuppressed, "palm accepted");
        });
        Case("router_contact_id_switch_cancelled", () => {
            var router = new TouchpadFrameRouter(); int touch = 0;
            router.Touch += (_, down) => { if (down) touch++; };
            router.Process(Frame(id: 7), 0); router.Process(Frame(id: 8), 10);
            Check(touch == 1 && router.IsSuppressed, "contacts fused");
        });
        Case("router_second_device_ignored", () => {
            var router = new TouchpadFrameRouter(); int touch = 0;
            router.Touch += (_, down) => { if (down) touch++; };
            router.Process(Frame(device: 1), 0); router.Process(Frame(device: 2), 10);
            Check(touch == 1 && router.SelectedDevice == (IntPtr)1, "devices fused");
        });
        Case("router_button_only_never_lifts", () => {
            var router = new TouchpadFrameRouter(); int up = 0;
            router.Touch += (_, down) => { if (!down) up++; };
            router.Process(Frame(), 0); router.Process(Frame(count: 0, buttons: true, complete: false), 10);
            Check(up == 0, "button-only synthesized lift");
        });
        Case("router_click_uses_contact_coordinates", () => {
            var router = new TouchpadFrameRouter(); int clicks = 0; PointF2D clicked = default;
            router.PhysicalClick += (_, point) => { clicks++; clicked = point; };
            router.Process(Frame(x: 123, y: 456), 0);
            router.Process(Frame(count: 0, buttons: true, left: true, complete: false), 10);
            Check(clicks == 1 && clicked.X == 123 && clicked.Y == 456, "wrong click point");
        });
        Case("router_click_without_contact_rejected", () => {
            var router = new TouchpadFrameRouter(); int clicks = 0;
            router.PhysicalClick += (_, _) => clicks++;
            router.Process(Frame(count: 0, buttons: true, left: true, complete: false), 10);
            Check(clicks == 0, "position invented");
        });
        Case("router_click_and_lift_never_tap", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int taps = 0, clicks = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            router.Cancelled += reason => contact.Cancel(reason);
            router.PhysicalClick += (_, _) => clicks++;
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed && change.Kind == TouchContactKind.Tap) taps++; };
            Replay(router, Frame(), 0); Replay(router, Frame(down: false, buttons: true, left: true), 100);
            Check(clicks == 1 && taps == 0, "click also completed tap");
        });
        Case("router_pause_lift_resume", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int completed = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            router.Cancelled += reason => contact.Cancel(reason);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            Replay(router, Frame(), 0); router.Enabled = false; Replay(router, Frame(down: false), 100);
            router.Enabled = true; Replay(router, Frame(), 200); Replay(router, Frame(down: false), 300);
            Check(completed == 1, "resume lost first contact");
        });
        Case("router_idle_cancel_does_not_swallow_next_touch", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int completed = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            router.Cancelled += reason => contact.Cancel(reason);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            router.Cancel("system-environment-changed");
            Replay(router, Frame(), 0); Replay(router, Frame(down: false), 100);
            Check(completed == 1 && !router.IsSuppressed, "idle cancel swallowed first touch");
        });
        Case("router_idle_pause_resume_does_not_swallow_next_touch", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int completed = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            router.Cancelled += reason => contact.Cancel(reason);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            router.Enabled = false; router.Enabled = true;
            Replay(router, Frame(), 0); Replay(router, Frame(down: false), 100);
            Check(completed == 1 && !router.IsSuppressed, "idle pause-resume swallowed first touch");
        });
        Case("router_pause_touch_resume_still_requires_lift", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); int completed = 0;
            router.Touch += (point, down) => contact.Process(point, down, _replayTime);
            router.Cancelled += reason => contact.Cancel(reason);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            router.Enabled = false; Replay(router, Frame(), 0);
            router.Enabled = true; Replay(router, Frame(), 10);
            Check(completed == 0 && router.IsSuppressed, "mid-touch pause did not suppress");
            Replay(router, Frame(down: false), 20); Check(!router.IsSuppressed, "lift did not rearm");
            Replay(router, Frame(), 30); Replay(router, Frame(down: false), 40);
            Check(completed == 1, "post-lift contact did not complete");
        });
        Case("inactivity_cancels_not_taps", () => {
            var contact = new TouchContactEngine(); int complete = 0;
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) complete++; };
            contact.Process(new PointF2D(200, 200), true, 0); contact.Tick(100); Check(contact.HasContact, "premature lift");
            contact.Tick(1000); contact.Process(new PointF2D(200, 200), false, 1100); Check(complete == 0, "timeout created tap");
        });
        Case("training_edge_is_drawing", () => {
            var contact = new TouchContactEngine { TrainingMode = true }; TouchContactKind? completed = null;
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed = change.Kind; };
            contact.Process(new PointF2D(20, 100), true, 0); contact.Process(new PointF2D(20, 240), true, 50);
            contact.Process(new PointF2D(25, 400), true, 100); contact.Process(new PointF2D(25, 400), false, 150);
            Check(completed == TouchContactKind.Drawing, "training edge escaped");
        });
        Case("settings_save_and_failed_transaction", () => {
            Check(AyarlarYoneticisi.Yukle().Basarili, "load failed");
            string before = File.ReadAllText(AyarlarYoneticisi.DosyaYolu);
            var result = AyarlarYoneticisi.GuncelleVeKaydet(model => { model.sol_kenar_modu = "Brightness"; throw new InvalidOperationException("synthetic"); });
            Check(!result.Basarili && File.ReadAllText(AyarlarYoneticisi.DosyaYolu) == before, "failed mutation persisted");
        });
        Case("diagnostic_dispatch_has_no_target_output", () => {
            Program.RequestMacro("SELF_TEST_ONLY");
            Check(Program.Mode == CalismaModu.Tani && Program.Status.Contains("no command sent"), "diagnostic boundary");
        });
        Case("cursor_preference_legacy_default_and_roundtrip", () => {
            Check(JsonSerializer.Deserialize<JsonVeriModeli>("{}")!.imlec_yakalama, "legacy settings disabled restored behavior");
            Check(AyarlarYoneticisi.GuncelleVeKaydet(model => model.imlec_yakalama = false).Basarili, "disable save failed");
            Check(AyarlarYoneticisi.Yukle().Basarili && !AyarlarYoneticisi.KopyaAl().imlec_yakalama, "disabled option lost on load");
            Check(AyarlarYoneticisi.GuncelleVeKaydet(model => model.imlec_yakalama = true).Basarili, "enable save failed");
        });
        Case("modulator_safe_off", () => {
            var backend = new FakeBackend(); using var worker = new ModulatorWorker(backend, () => false);
            var task = worker.OkuAsync("Volume"); Check(task.Wait(2000) && !task.Result.Basarili && backend.Reads == 0, "hardware invoked while off");
        });
        Case("modulator_latest_write_is_coalesced", () => {
            var backend = new FakeBackend { HoldRead = true }; using var worker = new ModulatorWorker(backend, () => true, 1, 1);
            var task = worker.OkuAsync("Volume"); Check(backend.Entered.Wait(2000), "read did not enter");
            for (int value = 1; value <= 99; value++) worker.Yaz("Volume", value);
            backend.Release.Set(); Check(backend.Written.Wait(2000), "write timeout");
            Check(backend.LastValue == 99 && backend.Writes == 1, "write backlog not coalesced");
        });
        Case("modulator_cancel_discards_pending_write", () => {
            var backend = new FakeBackend { HoldRead = true }; using var worker = new ModulatorWorker(backend, () => true, 1, 1);
            var task = worker.OkuAsync("Brightness"); Check(backend.Entered.Wait(2000), "read did not enter");
            worker.Yaz("Brightness", 88); worker.CancelPending();
            Check(task.Wait(2000) && !task.Result.Basarili, "cancelled read looked successful");
            backend.Release.Set(); Thread.Sleep(50); Check(backend.Writes == 0, "cancelled queued write executed");
        });
        Case("modulator_backend_error_is_not_fake_level", () => {
            var backend = new FakeBackend { Fail = true }; using var worker = new ModulatorWorker(backend, () => true);
            var task = worker.OkuAsync("Brightness"); Check(task.Wait(2000) && !task.Result.Basarili && task.Result.Hata.Contains("unsupported"), "false success");
        });
        Case("training_first_requires_explicit_confirmation", () => {
            var session = new GestureTrainingSession(); var first = TrainingV();
            Check(session.Submit(first).Accepted && session.Stage == GestureTrainingStage.FirstConfirmation && session.AcceptedCount == 0, "first implicitly accepted");
            Check(!session.Submit(first).Accepted && session.AcceptedCount == 0, "second accepted before confirmation");
            Check(session.ConfirmFirst() && session.AcceptedCount == 1 && !session.ConfirmFirst(), "confirmation repeated");
        });
        Case("training_retry_replaces_unapproved_first", () => {
            var session = new GestureTrainingSession(); session.Submit(TrainingV());
            Check(session.RetryFirst() && session.Stage == GestureTrainingStage.FirstDrawing && session.FirstDrawing.Count == 0, "retry retained old reference");
            Check(session.Submit(TrainingV()).Accepted && session.ConfirmFirst(), "replacement could not be approved");
        });
        Case("training_second_rejected_immediately_without_losing_first", () => {
            var session = new GestureTrainingSession(); var first = TrainingV(); session.Submit(first); session.ConfirmFirst();
            var reversed = TrainingV(); reversed.Reverse(); var result = session.Submit(reversed);
            Check(!result.Accepted && result.Similarity < session.SimilarityThreshold && session.AcceptedCount == 1 && session.Stage == GestureTrainingStage.SecondDrawing, "second advanced despite mismatch");
            Check(session.FirstDrawing[0].X == first[0].X && session.Submit(TrainingV()).Accepted, "first lost or retry blocked");
        });
        Case("training_third_retries_then_completes", () => {
            var session = new GestureTrainingSession(); session.Submit(TrainingV()); session.ConfirmFirst(); session.Submit(TrainingV());
            var reversed = TrainingV(); reversed.Reverse(); Check(!session.Submit(reversed).Accepted && session.AcceptedCount == 2, "bad third accepted");
            Check(session.Submit(TrainingV()).Accepted && session.Stage == GestureTrainingStage.Completed && session.CopyCompletedSamples().Count == 3, "valid third did not complete");
        });
        Case("training_invalid_first_does_not_request_confirmation", () => {
            var session = new GestureTrainingSession();
            Check(!session.Submit(Array.Empty<PointF2D>()).Accepted && session.Stage == GestureTrainingStage.FirstDrawing && !session.ConfirmFirst(), "empty first approved");
        });
        Case("training_orientation_sensitive_rejects_rotated_sample", () => {
            var loose = new GestureTrainingSession(); loose.Submit(TrainingV()); loose.ConfirmFirst();
            Check(loose.Submit(Rotate90(TrainingV())).Accepted, "rotation-invariant mode rejected rotated V");
            var strict = new GestureTrainingSession(orientationSensitive: true); strict.Submit(TrainingV()); strict.ConfirmFirst();
            var result = strict.Submit(Rotate90(TrainingV()));
            Check(!result.Accepted && strict.AcceptedCount == 1, "orientation-sensitive mode accepted rotated V");
            Check(strict.Submit(TrainingV()).Accepted && strict.AcceptedCount == 2, "orientation-sensitive mode rejected same V");
        });
        Case("settings_gesture_profile_roundtrip_and_stale_drop", () => {
            string profileFolder = Path.Combine(folder, "profile-" + Guid.NewGuid().ToString("N"));
            AyarlarYoneticisi.Yapilandir(Path.Combine(profileFolder, "ayarlar.json"));
            Check(AyarlarYoneticisi.Yukle().Basarili, "load failed");
            Check(SablonUretici.UcCizimiBirlestirVeKaydet("ORI", new() { TrainingV(), TrainingV(), TrainingV() }, true), SablonUretici.SonHata);
            Check(AyarlarYoneticisi.Yukle().Basarili, "reload failed");
            var saved = AyarlarYoneticisi.KopyaAl();
            Check(saved.jest_profilleri.TryGetValue("ORI", out var profile) && profile.yon_duyarli && profile.ornekler.Count == 3
                && profile.sablon != null && profile.sablon.SequenceEqual(saved.ozel_sablonlar["ORI"]), "profile not persisted");
            Check(SablonUretici.UcCizimiBirlestirVeKaydet("PLAIN", new() { TrainingV(), TrainingV(), TrainingV() }), SablonUretici.SonHata);
            // An older binary keeps jest_profilleri as unknown data but retrains/deletes only ozel_sablonlar.
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(AyarlarYoneticisi.DosyaYolu))!;
            var oldTemplate = root["ozel_sablonlar"]!["ORI"]!.AsArray();
            oldTemplate[0]!["X"] = oldTemplate[0]!["X"]!.GetValue<float>() + 1;
            root["ozel_sablonlar"]!.AsObject().Remove("PLAIN");
            root["jest_profilleri"]!["PLAIN"] = root["jest_profilleri"]!["ORI"]!.DeepClone();
            File.WriteAllText(AyarlarYoneticisi.DosyaYolu, root.ToJsonString());
            Check(AyarlarYoneticisi.Yukle().Basarili, "old-binary file rejected");
            var reloaded = AyarlarYoneticisi.KopyaAl();
            Check(reloaded.ozel_sablonlar.ContainsKey("ORI") && reloaded.jest_profilleri.Count == 0, "stale or orphan profile used");
            Check(AyarlarYoneticisi.GuncelleVeKaydet(_ => { }).Basarili && !File.ReadAllText(AyarlarYoneticisi.DosyaYolu).Contains("\"PLAIN\""), "orphan profile rewritten");
            AyarlarYoneticisi.Yapilandir(Path.Combine(folder, "ayarlar.json"));
        });
        Case("conflict_detection_checks_both_directions", () => {
            var right = Enumerable.Range(0, 9).Select(i => new PointF2D(100 + i * 50, 300)).ToList();
            var left = Enumerable.Range(0, 9).Select(i => new PointF2D(500 - i * 50, 300)).ToList();
            var existing = new List<GestureTemplate> { new("SAG", right, false, true) };
            var newLoose = new List<GestureTemplate> { new("SOL", left, false, false) };
            Check(!SablonUretici.EnYakinCakismayiBul(new[] { left }, null, existing, "SOL", out _, out _), "forward-only check unexpectedly saw conflict");
            Check(SablonUretici.EnYakinCakismayiBul(new[] { left }, newLoose, existing, "SOL", out var name, out var score) && name == "SAG" && score >= SablonUretici.CakismaEsigi,
                "loose new gesture swallowing oriented gesture was not reported");
            var newV = new List<GestureTemplate> { new("V", TrainingV(), false, true) };
            Check(!SablonUretici.EnYakinCakismayiBul(new[] { TrainingV() }, newV, existing, "V", out _, out _), "unrelated shapes reported as conflict");
            Check(!SablonUretici.EnYakinCakismayiBul(new[] { right }, new List<GestureTemplate> { new("SAG", right, false, true) }, existing, "sag", out _, out _), "same name compared with itself");
        });
        Case("recognition_uses_oriented_profile_samples", () => {
            var samples = new List<List<PointF2D>> { TrainingV(), TrainingV(), TrainingV() };
            Check(SablonUretici.TryCreateTemplate("ORI", samples, out _, out var normalized, out var error, true), error);
            var templates = normalized.Select(sample => new GestureTemplate("ORI", sample, true, true)).ToList();
            Check(Dollar1.RecognizeDetailed(TrainingV(), templates, 0.70f).Accepted, "same oriented shape not recognized");
            Check(!Dollar1.RecognizeDetailed(Rotate90(TrainingV()), templates, 0.70f).Accepted, "rotated shape recognized by oriented gesture");
        });
        Case("media_provider_catalog", () => {
            var provider = new MediaSystemProvider();
            var commands = provider.Commands;
            Check(commands != null, "Komut listesi null olamaz.");
            Check(commands.Count == 9, "9 komut olmalı; bulunan: " + commands.Count);

            var expectedIds = new[] {
                "media.playPause", "media.next", "media.previous", "media.stop",
                "audio.setAppVolume", "audio.toggleAppMute", "audio.setSystemVolume", "audio.toggleSystemMute",
                "display.externalBrightness"
            };

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cmd in commands)
            {
                Check(!string.IsNullOrWhiteSpace(cmd.Id), "Komut kimliği boş olamaz.");
                Check(set.Add(cmd.Id), "Komut kimliği benzersiz olmalı: " + cmd.Id);
                Check(!string.IsNullOrWhiteSpace(cmd.Category), "Kategori boş olamaz: " + cmd.Id);
                Check(!string.IsNullOrWhiteSpace(cmd.Title), "Başlık boş olamaz: " + cmd.Id);

                var levelParam = cmd.Params.FirstOrDefault(p => p.Name == "level");
                if (levelParam != null)
                {
                    Check(levelParam.Kind == "int", "level int olmalı: " + cmd.Id);
                    Check(levelParam.Min == 0 && levelParam.Max == 100, "level 0..100 olmalı: " + cmd.Id);
                }
            }

            foreach (var exp in expectedIds)
            {
                Check(set.Contains(exp), "Eksik komut kimliği: " + exp);
            }
        });
        Case("os_provider_catalog", () => {
            var commands = new OsSystemProvider().Commands;
            var ids = commands.Select(c => c.Id).ToArray();
            var expected = new[] { "system.lock", "system.monitorOff", "system.sleep", "power.keepAwake", "power.setScheme", "display.project",
                "theme.setMode", "radio.set", "shell.shortcut", "open.settings", "open.folder", "clipboard.clear", "desktop.switch" };
            Check(ids.Length == 13 && expected.All(ids.Contains) && ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 13, "OS katalog kimlikleri: " + string.Join(",", ids));
            Check(!ids.Intersect(new MediaSystemProvider().Commands.Select(c => c.Id), StringComparer.OrdinalIgnoreCase).Any(), "medya ve OS kimlikleri çakışıyor");
            foreach (var p in commands.SelectMany(c => c.Params).Where(p => p.Kind == "choice"))
                Check(p.Choices is { Count: > 0 } && p.Choices.All(v => v.All(ch => ch < 128)), "choice değeri boş veya ASCII değil: " + p.Name);
            Check(OsSystemProvider.SettingsPages.Values.All(v => v.StartsWith("ms-settings:", StringComparison.Ordinal)), "ayar sayfası tablosu ms-settings dışı URI içeriyor");
            Check(OsSystemProvider.FolderPaths.Values.All(v => v.StartsWith("shell:", StringComparison.Ordinal)), "klasör tablosu shell: dışı yol içeriyor");
            var page = commands.Single(c => c.Id == "open.settings").Params.Single(p => p.Kind == "choice");
            Check(page.Choices!.OrderBy(x => x).SequenceEqual(OsSystemProvider.SettingsPages.Keys.OrderBy(x => x)), "ayar seçenekleri tabloyla aynı değil");
        });
        Case("office_provider_catalog", () => {
            var provider = new OfficeComProvider();
            var commands = provider.Commands;
            var ids = commands.Select(c => c.Id).ToArray();
            var expected = new[] {
                "office.ppt.start", "office.ppt.next", "office.ppt.previous", "office.ppt.end",
                "office.excel.writeCell", "office.excel.runMacro", "office.word.insertText", "office.save"
            };
            Check(ids.Length == 8 && expected.All(ids.Contains) && ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 8,
                "Office katalog kimlikleri: " + string.Join(",", ids));
            Check(!ids.Intersect(new MediaSystemProvider().Commands.Select(c => c.Id), StringComparer.OrdinalIgnoreCase).Any(),
                "medya ve Office kimlikleri çakışıyor");
            Check(!ids.Intersect(new OsSystemProvider().Commands.Select(c => c.Id), StringComparer.OrdinalIgnoreCase).Any(),
                "OS ve Office kimlikleri çakışıyor");

            Check(OfficeComProvider.ValidateMacroName("Modul1.Makro") == null, "geçerli makro adı");
            Check(OfficeComProvider.ValidateMacroName("a b") != null, "boşluklu makro adı");
            Check(OfficeComProvider.ValidateMacroName("x;Shell") != null, "noktalı virgüllü makro adı");
            Check(OfficeComProvider.ValidateMacroName("") != null, "boş makro adı");

            Check(OfficeComProvider.ExcelSafeText("=1+1") == "'=1+1", "formül tek tırnakla kaçırılmalı");
            Check(OfficeComProvider.ExcelSafeText("abc") == "abc", "düz metin değişmemeli");

            if (!OfficeComProvider.IsInstalled("Excel.Application"))
            {
                var task = provider.ExecuteAsync(new SystemCommandCall("office.save", new() { ["app"] = "excel" }), CancellationToken.None);
                var result = task.GetAwaiter().GetResult();
                Check(result.Status == AutomationStatus.Failed && !result.Sent && result.Message.Contains("is not installed"),
                    "Excel yüklü değilken beklenen hata alınamadı: " + result.Message);
            }
        });
        Case("multi_tap_three_and_four", () => {
            var classifier = new MultiContactClassifier(); long b = 0;
            var recognized = new List<MultiFingerGesture>();
            var rejected = new List<string>();
            classifier.Recognized += g => recognized.Add(g);
            classifier.Rejected += r => rejected.Add(r);

            // 3 fingers: down at t=0, 10, 20; all lift at 150
            classifier.Process(F((1, 500, 400, true, true)), b + 0);
            classifier.Process(F((1, 500, 400, true, true), (2, 600, 400, true, true)), b + 10);
            classifier.Process(F((1, 500, 400, true, true), (2, 600, 400, true, true), (3, 700, 400, true, true)), b + 20);
            classifier.Process(F(), b + 150);

            Check(recognized.Count == 1, "tek Recognized olmalı (3 parmak)");
            Check(recognized[0].Kind == MultiFingerKind.Tap, "Kind Tap olmalı (3 parmak)");
            Check(recognized[0].Fingers == 3, "Fingers 3 olmalı");
            Check(recognized[0].CompletedAtMs == 150, "CompletedAtMs 150 olmalı (3 parmak)");
            Check(rejected.Count == 0, "Rejected çağrılmamalı (3 parmak)");

            recognized.Clear(); b += 10000;
            rejected.Clear();

            // 4 fingers: down at t=0, 10, 20, 30; all lift at 150
            classifier.Process(F((1, 400, 400, true, true)), b + 0);
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true)), b + 10);
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 20);
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true), (4, 700, 400, true, true)), b + 30);
            classifier.Process(F(), b + 150);

            Check(recognized.Count == 1, "tek Recognized olmalı (4 parmak)");
            Check(recognized[0].Kind == MultiFingerKind.Tap, "Kind Tap olmalı (4 parmak)");
            Check(recognized[0].Fingers == 4, "Fingers 4 olmalı");
            Check(recognized[0].CompletedAtMs == b + 150, "CompletedAtMs 150 olmalı (4 parmak)");
            Check(rejected.Count == 0, "Rejected çağrılmamalı (4 parmak)");
        });
        Case("multi_two_finger_silent", () => {
            var classifier = new MultiContactClassifier(); long b = 0;
            int rec = 0, rej = 0;
            classifier.Recognized += _ => rec++;
            classifier.Rejected += _ => rej++;

            Check(classifier.LastMultiContactAt == long.MinValue, "başlangıç LastMultiContactAt MinValue olmalı");

            // 2-finger tap
            classifier.Process(F((1, 500, 400, true, true), (2, 600, 400, true, true)), b + 100);
            Check(classifier.IsTracking, "2 parmak inerken IsTracking true olmalı");
            Check(classifier.LastMultiContactAt == 100, "LastMultiContactAt 100 olmalı");
            classifier.Process(F(), b + 200);
            Check(!classifier.IsTracking, "kalkış sonrası IsTracking false olmalı");
            Check(rec == 0 && rej == 0, "2 parmak dokunuşta olay çağrılmamalı");
            Check(classifier.LastMultiContactAt == 100, "LastMultiContactAt kalkıştan sonra korunmalı");

            // 2-finger vertical scroll
            classifier.Process(F((1, 500, 200, true, true), (2, 600, 200, true, true)), b + 300);
            Check(classifier.LastMultiContactAt == 300, "LastMultiContactAt 300 olmalı");
            classifier.Process(F((1, 500, 400, true, true), (2, 600, 400, true, true)), b + 350);
            Check(classifier.LastMultiContactAt == 350, "LastMultiContactAt 350 olmalı");
            classifier.Process(F(), b + 400);
            Check(rec == 0 && rej == 0, "2 parmak kaydırmada olay çağrılmamalı");
            Check(classifier.LastMultiContactAt == 350, "LastMultiContactAt 350 olarak kalmalı");
        });
        Case("multi_swipe_directions", () => {
            MultiFingerGesture? last = null;
            var classifier = new MultiContactClassifier(); long b = 0;
            classifier.Recognized += g => last = g;

            // x +20% (+300) -> Right
            last = null; b += 10000;
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 0);
            classifier.Process(F((1, 700, 400, true, true), (2, 800, 400, true, true), (3, 900, 400, true, true)), b + 300);
            classifier.Process(F(), b + 300);
            Check(last != null && last.Kind == MultiFingerKind.Swipe && last.Direction == SwipeDirection.Right && last.Fingers == 3, "Right swipe tanınmalı");

            // x -20% (-300) -> Left
            last = null; b += 10000;
            classifier.Process(F((1, 700, 400, true, true), (2, 800, 400, true, true), (3, 900, 400, true, true)), b + 0);
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 300);
            classifier.Process(F(), b + 300);
            Check(last != null && last.Kind == MultiFingerKind.Swipe && last.Direction == SwipeDirection.Left && last.Fingers == 3, "Left swipe tanınmalı");

            // y -20% (-180) -> Up
            last = null; b += 10000;
            classifier.Process(F((1, 500, 500, true, true), (2, 600, 500, true, true), (3, 700, 500, true, true)), b + 0);
            classifier.Process(F((1, 500, 320, true, true), (2, 600, 320, true, true), (3, 700, 320, true, true)), b + 300);
            classifier.Process(F(), b + 300);
            Check(last != null && last.Kind == MultiFingerKind.Swipe && last.Direction == SwipeDirection.Up && last.Fingers == 3, "Up swipe tanınmalı");

            // y +20% (+180) -> Down
            last = null; b += 10000;
            classifier.Process(F((1, 500, 320, true, true), (2, 600, 320, true, true), (3, 700, 320, true, true)), b + 0);
            classifier.Process(F((1, 500, 500, true, true), (2, 600, 500, true, true), (3, 700, 500, true, true)), b + 300);
            classifier.Process(F(), b + 300);
            Check(last != null && last.Kind == MultiFingerKind.Swipe && last.Direction == SwipeDirection.Down && last.Fingers == 3, "Down swipe tanınmalı");
        });
        Case("multi_rejections", () => {
            var classifier = new MultiContactClassifier(); long b = 0;
            var recognized = new List<MultiFingerGesture>();
            var rejected = new List<string>();
            classifier.Recognized += g => recognized.Add(g);
            classifier.Rejected += r => rejected.Add(r);

            // Palm (one contact with conf=false) -> no Recognized, 1 Rejected
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, false)), b + 0);
            Check(recognized.Count == 0, "palm recognized olmamalı");
            Check(rejected.Count == 1 && rejected[0] == "Palm detected; multi-finger gesture ignored.", "palm reddi 1 kez çağrılmalı");
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true)), b + 50);
            classifier.Process(F(), b + 100);
            Check(rejected.Count == 1, "kalkana kadar palm reddi tekrar çağrılmamalı");

            // Late finger (3rd finger at t=150) -> Rejected
            recognized.Clear(); rejected.Clear(); b += 10000;
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true)), b + 0);
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 150);
            Check(recognized.Count == 0, "geç parmak recognized olmamalı");
            Check(rejected.Count == 1 && rejected[0] == "Fingers did not touch down simultaneously.", "geç parmak reddi çağrılmalı");
            classifier.Process(F(), b + 200);

            // Slow tap (400 ms stationary) -> no Recognized
            recognized.Clear(); rejected.Clear(); b += 10000;
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 0);
            classifier.Process(F(), b + 400);
            Check(recognized.Count == 0, "yavaş dokunuş recognized olmamalı");
            Check(rejected.Count == 1, "yavaş dokunuş reddedilmeli");

            // Mixed swipe + pinch (fingers drift right >25% while shrinking 50%) -> neither Swipe nor Pinch
            recognized.Clear(); rejected.Clear(); b += 10000;
            classifier.Process(F((1, 300, 400, true, true), (2, 500, 400, true, true), (3, 700, 400, true, true)), b + 0);
            classifier.Process(F((1, 750, 400, true, true), (2, 850, 400, true, true), (3, 950, 400, true, true)), b + 200);
            classifier.Process(F(), b + 200);
            Check(recognized.Count == 0, "karma kaydırma+sıkıştırma recognized olmamalı");
            Check(rejected.Count == 1, "karma kaydırma+sıkıştırma reddedilmeli");

            // New finger after lift -> Rejected
            recognized.Clear(); rejected.Clear(); b += 10000;
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b + 0);
            classifier.Process(F((2, 500, 400, true, true), (3, 600, 400, true, true)), b + 50);
            classifier.Process(F((2, 500, 400, true, true), (3, 600, 400, true, true), (4, 700, 400, true, true)), b + 70);
            Check(recognized.Count == 0, "kalkış sonrası yeni parmak recognized olmamalı");
            Check(rejected.Count == 1 && rejected[0] == "New finger touched down during gesture.", "kalkış sonrası parmak reddi çağrılmalı");
            classifier.Process(F(), b + 100);

            // 5 fingers -> Rejected
            recognized.Clear(); rejected.Clear(); b += 10000;
            classifier.Process(F((1, 300, 400, true, true), (2, 400, 400, true, true), (3, 500, 400, true, true), (4, 600, 400, true, true), (5, 700, 400, true, true)), b + 0);
            classifier.Process(F(), b + 100);
            Check(recognized.Count == 0, "5 parmak recognized olmamalı");
            Check(rejected.Count == 1 && rejected[0] == "5 veya daha fazla parmak desteklenmiyor.", "5 parmak reddi çağrılmalı");
        });
        Case("multi_tap_ignores_padding_slots", () => {
            // Device reports have 5 fixed slots; slots past ContactCount are id 0, not touching.
            static TouchpadReport P(int count, params (int id, float x, float y, bool touch)[] c)
            {
                var list = c.Select(t => new TouchpadContact(t.id, new PointF2D(t.x, t.y), t.touch, t.touch)).ToList();
                while (list.Count < 5) list.Add(new TouchpadContact(0, new PointF2D(0, 0), false, false));
                return new TouchpadReport((IntPtr)1, list, count, false, false, false, true);
            }
            var classifier = new MultiContactClassifier(); int rec = 0, rej = 0;
            classifier.Recognized += g => { if (g.Kind == MultiFingerKind.Tap && g.Fingers == 3) rec++; };
            classifier.Rejected += _ => rej++;
            classifier.Process(P(3, (0, 685, 352, true), (1, 1020, 419, true), (2, 389, 480, true)), 1000);
            classifier.Process(P(3, (0, 685, 352, true), (1, 1020, 419, true), (2, 389, 480, true)), 1015);
            classifier.Process(P(3, (0, 685, 352, true), (1, 1020, 419, false), (2, 389, 480, true)), 1015);
            classifier.Process(P(2, (0, 685, 352, false), (2, 389, 480, true)), 1031);
            classifier.Process(P(1, (2, 389, 480, false)), 1031);
            Check(rec == 1 && rej == 0, $"dolgu yuvaları gerçek parmak sayıldı (tanındı {rec}, red {rej})");
        });
        Case("multi_ignores_single_finger", () => {
            var classifier = new MultiContactClassifier();
            int rec = 0, rej = 0;
            classifier.Recognized += _ => rec++;
            classifier.Rejected += _ => rej++;

            // Single-finger tap
            classifier.Process(F((1, 500, 400, true, true)), 0);
            Check(!classifier.IsTracking, "tek parmak IsTracking açmamalı");
            classifier.Process(F(), 100);
            Check(rec == 0 && rej == 0, "tek parmak dokunuş sessiz olmalı");
            Check(!classifier.IsTracking, "kalkıştan sonra IsTracking false kalmalı");
            Check(classifier.LastMultiContactAt == long.MinValue, "tek parmakta LastMultiContactAt değişmemeli");

            // Single-finger move
            classifier.Process(F((1, 500, 400, true, true)), 200);
            classifier.Process(F((1, 800, 400, true, true)), 300);
            classifier.Process(F(), 350);
            Check(rec == 0 && rej == 0, "tek parmak hareket sessiz olmalı");
            Check(!classifier.IsTracking, "hareket sonrası IsTracking false kalmalı");
            Check(classifier.LastMultiContactAt == long.MinValue, "tek parmak hareketinde LastMultiContactAt değişmemeli");
        });
        Case("click_guard_passes_multi_contact", () => {
            Check(!TouchpadClickGuard.ShouldBlockPress(armed: true, injected: false, extraInfo: IntPtr.Zero, lastContactAt: 1000, lastMultiContactAt: 950, nowMs: 1100), "çok parmak Windows'a bırakılmalı");
            Check(TouchpadClickGuard.ShouldBlockPress(armed: true, injected: false, extraInfo: IntPtr.Zero, lastContactAt: 1000, lastMultiContactAt: long.MinValue, nowMs: 1100), "çok parmak yokken bloklanmalı");
            Check(TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, 1000, 1100), "eski 5 parametreli aşırı yükleme hâlâ bloklamalı");
        });
        Case("click_guard_move_blocking", () => {
            long now = 5000;
            Check(TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, true, now - 10, long.MinValue, long.MinValue, now), "aktif tek parmak dokunuşunda imleç hareketi engellenmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(false, false, IntPtr.Zero, true, now - 10, long.MinValue, long.MinValue, now), "kapalıyken hareket geçmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, true, IntPtr.Zero, true, now - 10, long.MinValue, long.MinValue, now), "enjekte edilmiş hareket geçmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, false, new IntPtr(0xFF515780L), true, now - 10, long.MinValue, long.MinValue, now), "kalem/dokunma imzası geçmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, true, now - 10, long.MinValue, now - 100, now), "harici fare yakında hareket ettiyse geçmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, false, now - 10, now - 50, long.MinValue, now), "çoklu parmak hareketi geçmeli");
            Check(TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, false, now - 20, long.MinValue, long.MinValue, now), "son temastan MoveGraceMs içinde hareket engellenmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, false, now - TouchpadClickGuard.MoveGraceMs - 1, long.MinValue, long.MinValue, now), "MoveGraceMs sonrasında hareket geçmeli");
        });
        Case("startup_mode_policy_and_json_defaults", () => {
            Check(StartupModePolicy.ResolveInitialMode("Tani", null, out bool arm1) == CalismaModu.Tani && !arm1, "Tani modunda otomatik etkinlik olmamalı");
            Check(StartupModePolicy.ResolveInitialMode("Duraklatildi", null, out bool arm2) == CalismaModu.Duraklatildi && !arm2, "Duraklatildi ilk mod olmalı");
            Check(StartupModePolicy.ResolveInitialMode("IlkDokunustaEtkin", null, out bool arm3) == CalismaModu.Tani && arm3, "IlkDokunustaEtkin ilk dokunuşta Etkin beklemeli");
            Check(StartupModePolicy.ResolveInitialMode("SonMod", "Etkin", out bool arm4) == CalismaModu.Tani && arm4, "SonMod=Etkin ilk dokunuşta Etkin beklemeli");
            Check(StartupModePolicy.ResolveInitialMode("SonMod", "Duraklatildi", out bool arm5) == CalismaModu.Duraklatildi && !arm5, "SonMod=Duraklatildi açılışta Duraklatildi olmalı");
            Check(!StartupModePolicy.ShouldShowControlCenterOnStart(true, false, Array.Empty<string>()), "tepside_baslat=true iken pencere açılmamalı");
            Check(StartupModePolicy.ShouldShowControlCenterOnStart(true, true, Array.Empty<string>()), "test kancası varken pencere açılmalı");
            Check(StartupModePolicy.ShouldShowControlCenterOnStart(true, false, new[] { "--show-settings" }), "--show-settings varsa pencere açılmalı");
            string defaultJson = JsonSerializer.Serialize(new JsonVeriModeli());
            Check(!defaultJson.Contains("tepside_baslat") && !defaultJson.Contains("son_calisma_modu"), "varsayılan alanlar eski JSON çıktısını değiştirmemeli");
        });
        Case("settings_host_policy_fallbacks", () => {
            Check(SettingsHostPolicy.ShouldUseClassicUi(true, false, false, true), "--classic-ui klasik arayüz seçmeli");
            Check(SettingsHostPolicy.ShouldUseClassicUi(false, true, false, true), "TestHookEnabled klasik arayüz seçmeli");
            Check(SettingsHostPolicy.ShouldUseClassicUi(false, false, true, true), "PreviewOnly klasik arayüz seçmeli");
            Check(SettingsHostPolicy.ShouldUseClassicUi(false, false, false, false), "WebView2 Runtime yokken klasik arayüz seçmeli");
            Check(!SettingsHostPolicy.ShouldUseClassicUi(false, false, false, true), "normal koşulda WebView2 arayüzü seçilmeli");
        });
        Case("bridge_protocol_and_router", () => {
            Check(BridgeProtocol.TryParseRequest("""{"type":"req","id":"r-1","method":"app.bootstrap","payload":{}}""", out var req, out var err) && req != null && err == null, "geçerli köprü isteği ayrıştırılmalı");
            Check(BridgeProtocol.TryParseRequest(""" "{\"type\":\"req\",\"id\":\"r-2\",\"method\":\"app.bootstrap\"}" """, out var req2, out _) && req2?.Id == "r-2", "çift serileştirilmiş istek de çözülmeli");
            Check(!BridgeProtocol.TryParseRequest("""{"type":"req","id":"r-3"}""", out _, out _), "method eksikse reddedilmeli");

            var dir = Path.Combine(Path.GetTempPath(), "ct_bridge_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AyarlarYoneticisi.Yapilandir(Path.Combine(dir, "ayarlar.json"));
                AyarlarYoneticisi.Yukle();
                var router = new BridgeRouter();
                var okRes = router.HandleAsync(new BridgeRequest("req", "r-1", "app.bootstrap")).GetAwaiter().GetResult();
                Check(okRes.Ok && okRes.Id == "r-1" && okRes.Payload != null, "app.bootstrap başarılı olmalı");
                string serialized = BridgeProtocol.SerializeResponse(okRes);
                Check(serialized.Contains("\"ok\":true") && serialized.Contains("\"modeLabel\"")
                    && serialized.Contains("\"resolvedTheme\"") && serialized.Contains("\"recentEvents\""), "yanıt JSON beklenen alanları taşımalı: " + serialized);

                var patchPayload = JsonSerializer.Deserialize<JsonElement>("""{"tema":"Acik","tik_engelleme":true}""");
                var patchRes = router.HandleAsync(new BridgeRequest("req", "r-2", "settings.patch", patchPayload)).GetAwaiter().GetResult();
                string patchJson = BridgeProtocol.SerializeResponse(patchRes);
                Check(patchRes.Ok && patchJson.Contains("\"resolvedTheme\":\"light\"") && AyarlarYoneticisi.KopyaAl().tik_engelleme, "settings.patch tema ve hızlı anahtarı kalıcı güncellemeli");

                var badRes = router.HandleAsync(new BridgeRequest("req", "r-4", "unknown.method")).GetAwaiter().GetResult();
                Check(!badRes.Ok && badRes.Error != null && badRes.Error.Contains("Unknown bridge method"), "bilinmeyen metot hata döndürmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("touchpad_map_adapter_crud_conflict_and_explain", () => {
            var dir = Path.Combine(Path.GetTempPath(), "ct_map_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsFile = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsFile);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsFile + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var plan = WindowsVerification.Plan();
                service.Save(plan);
                var store = new ProfileStore(settingsFile);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);

                var adapter = new TouchpadMapAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);
                string snapJson = JsonSerializer.Serialize(adapter.HandleAsync("map.getSnapshot", null).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                using var snapDoc = JsonDocument.Parse(snapJson);
                var macros = snapDoc.RootElement.GetProperty("macros");
                var classes = snapDoc.RootElement.GetProperty("classes");
                Check(macros.GetArrayLength() == 1 && classes.GetArrayLength() >= 1, "harita özeti makro ve sınıfları içermeli");
                string macroId = macros[0].GetProperty("id").GetString()!;
                string classId = classes[0].GetProperty("id").GetString()!;

                var saveReq1 = JsonSerializer.Deserialize<JsonElement>($$"""
                    {
                      "trigger": { "kind": "RegionTap", "region": 2, "count": 1 },
                      "macroId": "{{macroId}}",
                      "condition": { "kind": "Global" },
                      "priority": 0,
                      "enabled": true
                    }
                    """);
                string savedJson = JsonSerializer.Serialize(adapter.HandleAsync("map.saveBinding", saveReq1).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                using var savedDoc = JsonDocument.Parse(savedJson);
                string savedId = savedDoc.RootElement.GetProperty("savedId").GetString()!;
                Check(!string.IsNullOrWhiteSpace(savedId) && savedDoc.RootElement.GetProperty("snapshot").GetProperty("bindings").GetArrayLength() == 1, "bağ kaydedilmeli");

                bool conflictThrew = false;
                try
                {
                    adapter.HandleAsync("map.saveBinding", saveReq1).GetAwaiter().GetResult();
                }
                catch (InvalidDataException ex)
                {
                    conflictThrew = ex.Message.Contains("Conflict");
                }
                Check(conflictThrew, "aynı tetik + koşul + öncelikte çakışma reddedilmeli");

                // A newly trained gesture passed by name before Synchronize must resolve to its profile Id and bind.
                Check(SablonUretici.UcCizimiBirlestirVeKaydet("TAZE_JEST", new() { TrainingV(), TrainingV(), TrainingV() }),
                    "test jesti eklenemedi: " + SablonUretici.SonHata);
                var saveGestureByName = JsonSerializer.Deserialize<JsonElement>($$"""
                    {
                      "trigger": { "kind": "Gesture", "gestureId": "TAZE_JEST" },
                      "macroId": "{{macroId}}",
                      "condition": { "kind": "Global" },
                      "priority": 0,
                      "enabled": true
                    }
                    """);
                using var savedGestureDoc = JsonDocument.Parse(JsonSerializer.Serialize(adapter.HandleAsync("map.saveBinding", saveGestureByName).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions));
                string savedGestureBindId = savedGestureDoc.RootElement.GetProperty("savedId").GetString()!;
                var canonicalGesture = store.Snapshot().Gestures.Single(g => g.Name == "TAZE_JEST");
                var savedGestureBinding = store.Snapshot().Bindings.Single(b => b.Id == savedGestureBindId);
                Check(savedGestureBinding.TriggerRef.GestureId == canonicalGesture.Id && canonicalGesture.Id != "TAZE_JEST",
                    "Yeni jest adıyla bağlandığında kanonik profil kimliğine çözümlenmeli");
                adapter.HandleAsync("map.deleteBinding", JsonSerializer.Deserialize<JsonElement>($$"""{"id":"{{savedGestureBindId}}"}""")).GetAwaiter().GetResult();

                var explainReq = JsonSerializer.Deserialize<JsonElement>("""{"trigger":{"kind":"RegionTap","region":2,"count":1}}""");
                string explainJson = JsonSerializer.Serialize(adapter.HandleAsync("map.explainTrigger", explainReq).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                Check(explainJson.Contains("\"kind\":\"Selected\"") && explainJson.Contains("Örnek windows makrosu"), "explainTrigger seçilen makroyu açıklamalı: " + explainJson);

                var clsCreate = JsonSerializer.Deserialize<JsonElement>("""{"name":"Özel Deneme Sınıfı"}""");
                using var clsDoc = JsonDocument.Parse(JsonSerializer.Serialize(adapter.HandleAsync("map.saveClass", clsCreate).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions));
                string customClassId = clsDoc.RootElement.GetProperty("savedId").GetString()!;
                var tplCreate = JsonSerializer.Deserialize<JsonElement>($$"""{"classId":"{{customClassId}}","name":"Hızlı taslak","description":"Açıklama"}""");
                using var tplDoc = JsonDocument.Parse(JsonSerializer.Serialize(adapter.HandleAsync("map.saveTemplate", tplCreate).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions));
                string tplId = tplDoc.RootElement.GetProperty("savedId").GetString()!;
                Check(!string.IsNullOrWhiteSpace(tplId) && !string.IsNullOrWhiteSpace(classId), "sınıf ve taslak oluşturulmalı");

                adapter.HandleAsync("map.deleteTemplate", JsonSerializer.Deserialize<JsonElement>($$"""{"id":"{{tplId}}"}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("map.deleteClass", JsonSerializer.Deserialize<JsonElement>($$"""{"id":"{{customClassId}}"}""")).GetAwaiter().GetResult();
                string afterDelete = JsonSerializer.Serialize(adapter.HandleAsync("map.deleteBinding", JsonSerializer.Deserialize<JsonElement>($$"""{"id":"{{savedId}}"}""")).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                using var afterDoc = JsonDocument.Parse(afterDelete);
                Check(afterDoc.RootElement.GetProperty("snapshot").GetProperty("bindings").GetArrayLength() == 0, "bağ silinmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("gesture_studio_adapter_list_rename_delete_and_training_events", () => {
            var dir = Path.Combine(Path.GetTempPath(), "ct_gesture_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsFile = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsFile);
                AyarlarYoneticisi.Yukle();
                Check(SablonUretici.UcCizimiBirlestirVeKaydet("TEST_V", new() { TrainingV(), TrainingV(), TrainingV() }, true),
                    "test jesti eklenemedi: " + SablonUretici.SonHata);

                using var service = new WindowsMacroService(settingsFile + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var plan = WindowsVerification.Plan();
                service.Save(plan);
                var store = new ProfileStore(settingsFile);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var gestureDef = store.Snapshot().Gestures.Single(g => g.Name == "TEST_V");
                store.SaveBinding(new BindingDefinition { TriggerRef = TriggerRef.Gesture(gestureDef.Id), MacroId = store.Snapshot().Macros[0].Id });

                var adapter = new GestureStudioAdapter(AyarlarYoneticisi.KopyaAl, () => store, () => service, () => null);
                string listJson = JsonSerializer.Serialize(adapter.HandleAsync("gesture.list", null).GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                using var listDoc = JsonDocument.Parse(listJson);
                var first = listDoc.RootElement.GetProperty("gestures").EnumerateArray().First(g => g.GetProperty("name").GetString() == "TEST_V");
                Check(first.GetProperty("orientationSensitive").GetBoolean() && first.GetProperty("bindingCount").GetInt32() == 1 && first.GetProperty("points").GetArrayLength() == 64, "gesture.list beklenen alanları içermeli");

                adapter.HandleAsync("gesture.rename", JsonSerializer.Deserialize<JsonElement>("""{"oldName":"TEST_V","newName":"TEST_V2"}""")).GetAwaiter().GetResult();
                Check(store.Snapshot().Gestures.Single(g => g.Id == gestureDef.Id).Name == "TEST_V2" && AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("TEST_V2"), "rename kimliği veya şablonu korumalı");

                adapter.HandleAsync("gesture.delete", JsonSerializer.Deserialize<JsonElement>("""{"name":"TEST_V2"}""")).GetAwaiter().GetResult();
                Check(!AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("TEST_V2"), "gesture.delete jesti silmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("macro_editor_adapter_catalog_draft_mutations_and_save", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-macro-adapter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var seed = WindowsVerification.Plan();
                seed.Id = "seed-macro-1";
                seed.Name = "İlk Makro";
                int baseCount = seed.Steps.Count;
                service.Save(seed);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);

                var adapter = new MacroEditorAdapter(() => service, () => store, (_, _) => { });
                var prevOfficeOverride = OfficeComProvider.AvailabilityOverride;
                JsonElement catJson;
                try
                {
                    OfficeComProvider.AvailabilityOverride = _ => true;
                    catJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.getCatalog", null).GetAwaiter().GetResult());
                }
                finally
                {
                    OfficeComProvider.AvailabilityOverride = prevOfficeOverride;
                }
                Check(catJson.GetProperty("categories").GetArrayLength() == MacroBlockCatalog.Categories.Length, "Katalog tüm kategorileri dönmeli");
                Check(catJson.GetProperty("blocks").GetArrayLength() == MacroBlockCatalog.All.Length, "Katalog tüm blokları dönmeli");
                Check(catJson.GetProperty("examples").GetArrayLength() == MacroBlockExamples.All.Length, "Katalog tüm örnekleri dönmeli");

                var listJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.list", null).GetAwaiter().GetResult());
                Check(listJson.GetProperty("macros").GetArrayLength() == 1, "macro.list kayıtlı makroyu görmeli");

                adapter.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>("""{"id":"seed-macro-1"}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"setName","name":"Güncel Makro"}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","kind":"Delay","insertion":1}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"updateStep","index":1,"delaySeconds":1.5}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","command":"notify.show","insertion":2}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"updateStep","index":2,"commandArgs":{"başlık":"Bilgi","metin":"Tamamlandı"}}""")).GetAwaiter().GetResult();
                var draftJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"setSetting","index":3,"yes":true}""")).GetAwaiter().GetResult());
                Check(draftJson.GetProperty("steps").GetArrayLength() == baseCount + 2, $"Taslakta {baseCount + 2} adım olmalı");
                Check(draftJson.GetProperty("bringToFront").GetBoolean(), "Ayar 3 öne getirmeyi açmalı");

                var chromiumTarget = new WindowsWindowTarget(101, 1000, 0, @"C:\Users\Test\AppData\Roaming\Spotify\Spotify.exe", "Chrome_WidgetWin_1", "Spotify");
                var chromiumDraft = new WindowsDraft();
                var chromiumSel = new WindowsElementSelector("42.101.4.1", "", "Button", "", "Oynat");
                var chromiumEl = new WindowsElementInfo("c1", null, 1, "Oynat", "Button", chromiumSel, new Rectangle(10, 10, 40, 20), false, false, "invoke")
                {
                    RecordCheck = new WindowsRecordCheck(chromiumTarget, chromiumSel, true, "ok"),
                    Actions = new() { WindowsStepKind.InvokeElement }
                };
                chromiumDraft.Record(chromiumTarget, chromiumEl);
                Check(MacroBlockQuestions.NeedsBringToFrontBeforeRun(chromiumDraft), "Chromium/Electron hedeflerinde otomatik öne getir açık olmalı");

                var plainTarget = new WindowsWindowTarget(102, 1001, 0, @"C:\Windows\notepad.exe", "Notepad", "Not Defteri");
                var scrollDraft = new WindowsDraft();
                var plainSel = new WindowsElementSelector("42.102.4.1", "", "Edit", "Edit", "Metin");
                var plainEl = new WindowsElementInfo("p1", null, 1, "Metin", "Edit", plainSel, new Rectangle(10, 10, 100, 40), false, false, "invoke")
                {
                    RecordCheck = new WindowsRecordCheck(plainTarget, plainSel, true, "ok"),
                    Actions = new() { WindowsStepKind.InvokeElement }
                };
                scrollDraft.Record(plainTarget, plainEl);
                scrollDraft.InsertPalette(new WindowsMacroStep(WindowsStepKind.SystemCommand, new WindowsElementSelector("", "", "", "", ""),
                    new SystemCommandCall("input.scroll", new Dictionary<string, string> { ["direction"] = "Aşağı", ["amount"] = "5", ["delayMs"] = "80" }).ToJson())
                { Palette = true }, 1);
                Check(MacroBlockQuestions.NeedsBringToFrontBeforeRun(scrollDraft), "input.scroll içeren taslakta otomatik öne getir açık olmalı");

                adapter.HandleAsync("macro.saveDraft", null).GetAwaiter().GetResult();
                var saved = service.FindDefinition("seed-macro-1");
                Check(saved != null && saved.Name == "Güncel Makro" && saved.Steps.Count == baseCount + 2, "macro.saveDraft diske kaydetmeli");
                Check(saved!.Steps[1].Kind == WindowsStepKind.Delay && saved.Steps[1].Text == "1500", "Gecikme parametresi 1500 ms yazılmalı");

                adapter.HandleAsync("macro.delete", JsonSerializer.Deserialize<JsonElement>("""{"id":"seed-macro-1"}""")).GetAwaiter().GetResult();
                Check(service.FindDefinition("seed-macro-1") == null, "macro.delete makroyu silmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("macro_editor_system_macro_without_target", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-macro-system-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { }
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new MacroEditorAdapter(() => service, () => store, (_, _) => { });

                var catJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.getCatalog", null).GetAwaiter().GetResult());
                var mediaBlock = catJson.GetProperty("blocks").EnumerateArray().First(b => b.GetProperty("command").GetString() == "media.next");
                var arrangeBlock = catJson.GetProperty("blocks").EnumerateArray().First(b => b.GetProperty("command").GetString() == "window.arrange");
                Check(!mediaBlock.GetProperty("requiresTarget").GetBoolean(), "media.next hedef gerektirmemeli");
                Check(arrangeBlock.GetProperty("requiresTarget").GetBoolean(), "window.arrange hedef gerektirmeli");

                adapter.HandleAsync("macro.newDraft", null).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"setName","name":"Sonraki Parça Kısa"}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","command":"media.next","insertion":0}""")).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","kind":"Delay","insertion":1}""")).GetAwaiter().GetResult();
                var d = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","command":"audio.toggleSystemMute","insertion":2}""")).GetAwaiter().GetResult());
                Check(d.GetProperty("target").ValueKind == JsonValueKind.Null, "Sistem taslağında target null olmalı");
                Check(d.GetProperty("isSystemOnly").GetBoolean(), "isSystemOnly true olmalı");
                Check(d.GetProperty("ready").GetBoolean(), "Hedefsiz sistem taslağı ready olmalı");

                bool targetRejected = false;
                try { adapter.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"insertBlock","kind":"FocusWindow","insertion":3}""")).GetAwaiter().GetResult(); }
                catch (InvalidOperationException ex) { targetRejected = ex.Message.Contains("target app", StringComparison.OrdinalIgnoreCase); }
                Check(targetRejected, "Hedef gerektiren blok hedefsiz taslakta reddedilmeli");

                var saveJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.saveDraft", null).GetAwaiter().GetResult());
                string savedId = saveJson.GetProperty("id").GetString()!;
                Check(saveJson.GetProperty("saved").GetBoolean(), "Sistem makrosu kaydedilmeli");

                var listJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.list", null).GetAwaiter().GetResult());
                var item = listJson.GetProperty("macros").EnumerateArray().First(m => m.GetProperty("id").GetString() == savedId);
                Check(item.GetProperty("technology").GetString() == "System", "Teknoloji System olmalı");
                Check(item.GetProperty("editableInBlockEditor").GetBoolean(), "Sistem makrosu blok editöründe açılabilmeli");

                var reopened = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>($$"""{"id":"{{savedId}}"}""")).GetAwaiter().GetResult());
                Check(reopened.GetProperty("steps").GetArrayLength() == 3 && reopened.GetProperty("isSystemOnly").GetBoolean(), "Açılan sistem makrosu 3 adımla yüklenmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("settings_clipboard_sound_and_logs_adapter", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-settings-adapter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var clipboard = new ClipboardSlotService(new FakeClipboardBackend());
                var sounds = new SoundLibrary(Path.Combine(dir, "sounds.json"), Path.Combine(dir, "sesler"));
                string wavPath = Path.Combine(dir, "test.wav");
                File.WriteAllBytes(wavPath, new byte[64]);
                MacroTrace.Configure(Path.Combine(dir, "gunluk"));
                var adapter = new OverviewAndSettingsAdapter(() => clipboard, () => sounds);

                var clipJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("clipboard.list", null).GetAwaiter().GetResult());
                Check(clipJson.GetProperty("slots").GetArrayLength() == ClipboardSlotService.SlotCount, "clipboard.list 6 yuvayı dönmeli");

                var clearJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("clipboard.clearAll", null).GetAwaiter().GetResult());
                Check(clearJson.GetProperty("slots").GetArrayLength() == ClipboardSlotService.SlotCount, "clipboard.clearAll güncel yuvaları dönmeli");

                adapter.HandleAsync("sound.addPath", JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new { path = wavPath, name = "DenemeSes" }))).GetAwaiter().GetResult();
                var soundList = JsonSerializer.SerializeToElement(adapter.HandleAsync("sound.list", null).GetAwaiter().GetResult());
                Check(soundList.GetProperty("items").GetArrayLength() == 1, "sound.addPath sesi kütüphaneye eklemeli");
                var firstSound = soundList.GetProperty("items")[0];
                string soundId = (firstSound.TryGetProperty("id", out var sidProp) ? sidProp.GetString()
                    : firstSound.TryGetProperty("Id", out var sIdProp) ? sIdProp.GetString()
                    : null) ?? "";
                Check(soundId.Length > 0, "Eklenen ses kimliği boş olmamalı");

                adapter.HandleAsync("sound.delete", JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new { id = soundId }))).GetAwaiter().GetResult();
                var soundAfterDelete = JsonSerializer.SerializeToElement(adapter.HandleAsync("sound.list", null).GetAwaiter().GetResult());
                Check(soundAfterDelete.GetProperty("items").GetArrayLength() == 0, "sound.delete sesi silmeli");

                MacroTrace.Info("editor", "bridge-verify", "Gunluk testi mesaji", new { step = 1 });
                var logsJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("logs.snapshot", JsonSerializer.Deserialize<JsonElement>("""{"query":"Gunluk testi mesaji"}""")).GetAwaiter().GetResult());
                Check(logsJson.GetProperty("filteredCount").GetInt32() >= 1, "logs.snapshot filtrelenmiş günlük satırını dönmeli");

                adapter.HandleAsync("logs.clearView", null).GetAwaiter().GetResult();
                var logsAfterClear = JsonSerializer.SerializeToElement(adapter.HandleAsync("logs.snapshot", null).GetAwaiter().GetResult());
                Check(logsAfterClear.GetProperty("totalCount").GetInt32() == 0, "logs.clearView görünüm satırlarını temizlemeli");
            }
            finally
            {
                MacroTrace.Shutdown();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("g0_screen_capture_frame_lockbits_and_crop", () => {
            using var bitmap = new Bitmap(16, 12, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bitmap.SetPixel(5, 4, Color.FromArgb(255, 18, 120, 210));
            var frame = CapturedFrame.FromBitmap(bitmap, new Rectangle(-1920, -200, 16, 12), 1.25f, "Test.Synthetic");
            Check(frame.Width == 16 && frame.Height == 12 && frame.Stride == 64 && frame.DpiScale == 1.25f, "kare boyutları veya DPI eşleşmeli");
            var row = frame.GetRowSpan(4);
            Check(row[5 * 4] == 210 && row[5 * 4 + 1] == 120 && row[5 * 4 + 2] == 18 && row[5 * 4 + 3] == 255, "BGRA LockBits piksel sırası doğru olmalı");
            Check(frame.ToScreen(5, 4) == new Point(-1915, -196), "yerelden ekran koordinatı doğru çevrilmeli");
            Check(frame.ToLocal(new Point(-1915, -196)) == new Point(5, 4), "ekrandan yerel koordinat doğru çevrilmeli");

            var cropped = frame.Crop(new Rectangle(2, 2, 6, 5));
            Check(cropped.Bounds == new Rectangle(-1918, -198, 6, 5), "kırpılan karenin Bounds koordinatı kaydırılmalı");
            var croppedRow = cropped.GetRowSpan(2);
            Check(croppedRow[3 * 4] == 210 && croppedRow[3 * 4 + 1] == 120 && croppedRow[3 * 4 + 2] == 18 && croppedRow[3 * 4 + 3] == 255, "kırpma hedef pikseli korumalı");

            using var roundTrip = cropped.ToBitmap();
            var px = roundTrip.GetPixel(3, 2);
            Check(px.R == 18 && px.G == 120 && px.B == 210 && px.A == 255, "ToBitmap geri dönüşümü BGRA pikseli korumalı");
        });
        Case("g0_screen_capture_negative_multimonitor_geometry", () => {
            var virtualDesktop = new Rectangle(-1920, -100, 3840, 1180);
            bool inside = ScreenCaptureGeometry.TryIntersectWithDesktop(new Rectangle(-2100, -150, 400, 300), virtualDesktop, out var clipped);
            Check(inside && clipped == new Rectangle(-1920, -100, 220, 250), "kısmen taşan bölge sanal masaüstüne kırpılmalı");
            bool outside = ScreenCaptureGeometry.TryIntersectWithDesktop(new Rectangle(-2500, 0, 200, 200), virtualDesktop, out _);
            Check(!outside, "sanal masaüstü dışındaki bölge reddedilmeli");

            var topLeft = ScreenCaptureGeometry.ToAbsoluteMouse(new Point(-1920, -100), virtualDesktop);
            var bottomRight = ScreenCaptureGeometry.ToAbsoluteMouse(new Point(virtualDesktop.Right - 1, virtualDesktop.Bottom - 1), virtualDesktop);
            Check(topLeft == new Point(0, 0) && bottomRight == new Point(65535, 65535), "negatif çoklu monitör köşeleri SendInput 0..65535 aralığına eşlenmeli");
        });
        Case("g0_screen_capture_hover_guard_parks_and_restores", () => {
            var desktop = new Rectangle(-1920, 0, 3840, 1080);
            var windowBounds = new Rectangle(100, 100, 500, 400);
            Point cursor = new(250, 250);
            var moves = new List<Point>();
            var sleeps = new List<int>();

            using (var guard = HoverGuard.ParkIfInside(windowBounds, desktop, 30, () => cursor, p => { cursor = p; moves.Add(p); }, ms => sleeps.Add(ms)))
            {
                Check(guard.Moved && guard.OriginalPosition == new Point(250, 250) && guard.ParkedPosition.HasValue, "imleç pencere içindeyken park edilmeli");
                Check(desktop.Contains(cursor) && !windowBounds.Contains(cursor), "park noktası masaüstü içinde ve pencere dışında olmalı");
                Check(sleeps.Count == 1 && sleeps[0] == 30, "park sonrası 30 ms bekleme çağrılmalı");
            }
            Check(cursor == new Point(250, 250) && moves.Count == 2, "Dispose sonrası imleç eski konumuna dönmeli");

            Point outsideCursor = new(-500, 200);
            moves.Clear();
            sleeps.Clear();
            using (var noopGuard = HoverGuard.ParkIfInside(windowBounds, desktop, 30, () => outsideCursor, p => { outsideCursor = p; moves.Add(p); }, ms => sleeps.Add(ms)))
            {
                Check(!noopGuard.Moved && noopGuard.ParkedPosition == null && moves.Count == 0 && sleeps.Count == 0, "pencere dışındaki imleç taşınmamalı");
            }
        });
        Case("g0_screen_capture_gdi_hidden_small_winforms_window", () => {
            var testForm = new Form
            {
                AutoScaleMode = AutoScaleMode.None,
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-30000, -30000),
                Size = new Size(160, 64),
                BackColor = Color.FromArgb(255, 20, 140, 220)
            };
            bool painted = false;
            testForm.Paint += (_, _) => painted = true;
            try
            {
                testForm.Show();
                testForm.Refresh();
                for (int i = 0; i < 10 && !painted; i++)
                {
                    Application.DoEvents();
                    if (!painted)
                        Thread.Sleep(10);
                }
                var frame = new GdiScreenCaptureProvider().CaptureWindow(testForm.Handle);
                Check(testForm.Width == 160 && testForm.Height == 64,
                    $"WinForms Form boyutu 160x64 olmalı (gelen={testForm.Bounds})");
                Check(frame.Width == 160 && frame.Height == 64 && frame.BgraPixels.Length == 160 * 64 * 4,
                    $"yakalanan küçük pencere boyutları eşleşmeli (form={testForm.Bounds}, frame={frame.Bounds}, api={frame.CaptureApi})");
                var row = frame.GetRowSpan(32);
                int idx = 80 * 4;
                byte b = row[idx], g = row[idx + 1], r = row[idx + 2];
                Check(Math.Abs(b - 220) <= 2 && Math.Abs(g - 140) <= 2 && Math.Abs(r - 20) <= 2,
                    $"yakalanan piksel rengi beklenenle eşleşmeli (beklenen B=220,G=140,R=20; gelen B={b},G={g},R={r}; api={frame.CaptureApi})");
            }
            finally
            {
                testForm.Close();
                testForm.Dispose();
            }
        });
        Case("g1_image_template_store_and_matcher_suite", () => ImageTemplateVerification.RunEmbedded());
        Case("g3_image_template_bridge_adapter_crud_policy_and_test_find", () => {
            var dir = Path.Combine(Path.GetTempPath(), "ct_tpl_bridge_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // Synthetic screen frame with a high-contrast button PNG
                using var sceneBmp = new Bitmap(320, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(sceneBmp))
                {
                    g.Clear(Color.FromArgb(255, 22, 26, 34));
                    g.FillRectangle(new SolidBrush(Color.FromArgb(255, 40, 128, 220)), 110, 70, 72, 28);
                    g.FillRectangle(Brushes.White, 124, 78, 44, 12);
                }
                var sceneFrame = CapturedFrame.FromBitmap(sceneBmp, new Rectangle(0, 0, 320, 200), 1.0f, "Test.Fixed");
                var btnFrame = sceneFrame.Crop(new Rectangle(110, 70, 72, 28));
                string pngPath = Path.Combine(dir, "sample-btn.png");
                File.WriteAllBytes(pngPath, btnFrame.EncodePng());

                var store = new ImageTemplateStore(Path.Combine(dir, "sablonlar"));
                Rectangle? highlighted = null;
                var engine = new ImageMacroEngine(
                    new FixedFrameCaptureProvider(sceneFrame),
                    () => store,
                    new NoopImagePointerInput(),
                    getForegroundWindow: () => (IntPtr)1,
                    getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));

                var router = new BridgeRouter();
                var adapter = new ImageTemplateAdapter(() => engine, () => null, () => null, r => highlighted = r);

                var imported = JsonSerializer.SerializeToElement(adapter.HandleAsync("template.importPng",
                    JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new { path = pngPath, name = "KöprüButon" }))).GetAwaiter().GetResult());
                Check(!imported.GetProperty("cancelled").GetBoolean(), "importPng iptal edilmemeli");
                string tplId = imported.GetProperty("template").GetProperty("id").GetString()!;
                string previewUrl = imported.GetProperty("template").GetProperty("previewDataUrl").GetString() ?? "";
                Check(previewUrl.StartsWith("data:image/png;base64,", StringComparison.Ordinal), "onizleme PNG data URL uretilmeli");

                var updated = JsonSerializer.SerializeToElement(adapter.HandleAsync("template.updatePolicy",
                    JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
                    {
                        id = tplId,
                        disambiguationMode = "FailOnAmbiguous",
                        searchScopeMode = "VirtualDesktop",
                        enableColorGate = false
                    }))).GetAwaiter().GetResult());
                Check(updated.GetProperty("template").GetProperty("disambiguationMode").GetString() == "FailOnAmbiguous"
                    && updated.GetProperty("template").GetProperty("searchScopeMode").GetString() == "VirtualDesktop"
                    && !updated.GetProperty("template").GetProperty("enableColorGate").GetBoolean(),
                    "updatePolicy alanlari kaydetmeli");

                var tested = JsonSerializer.SerializeToElement(adapter.HandleAsync("template.testFind",
                    JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new { id = tplId, hideSettingsWindow = false }))).GetAwaiter().GetResult());
                Check(tested.GetProperty("found").GetBoolean()
                    && tested.GetProperty("bestScore").GetDouble() >= 0.86
                    && tested.GetProperty("elapsedMs").GetDouble() >= 0
                    && highlighted == new Rectangle(110, 70, 72, 28),
                    "template.testFind butonu bulup highlight callback cagirmali");

                var deleted = JsonSerializer.SerializeToElement(adapter.HandleAsync("template.delete",
                    JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new { id = tplId }))).GetAwaiter().GetResult());
                Check(deleted.GetProperty("deleted").GetBoolean() && deleted.GetProperty("items").GetArrayLength() == 0,
                    "template.delete sablonu silmeli");

                // BridgeRouter template.list routing
                var routed = router.HandleAsync(new BridgeRequest("req", "t1", "template.list", null)).GetAwaiter().GetResult();
                Check(routed.Ok, "BridgeRouter template.list yonlendirmesini desteklemeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("edge_slider_left_bottom_right_and_sag_kenar_roundtrip", () => {
            var engine = new TouchContactEngine();
            TouchContactKind? kind = null;
            engine.Changed += c => { if (c.Phase == TouchContactPhase.Moved) kind = c.Kind; };

            // Right edge vertical swipe must trigger with 65f threshold
            engine.Process(new PointF2D(1420, 450), true, 0);
            engine.Process(new PointF2D(1420, 380), true, 40);
            Check(kind == TouchContactKind.RightEdge, $"sag kenar kaydirma RightEdge olmali (gelen={kind})");
            engine.Process(new PointF2D(1420, 380), false, 80);

            // Left edge swipe must trigger with 65f threshold
            kind = null;
            engine.Process(new PointF2D(60, 450), true, 200);
            engine.Process(new PointF2D(60, 380), true, 240);
            Check(kind == TouchContactKind.LeftEdge, $"sol kenar kaydirma LeftEdge olmali (gelen={kind})");
            engine.Process(new PointF2D(60, 380), false, 280);

            // Bottom edge swipe must trigger with 65f threshold
            kind = null;
            engine.Process(new PointF2D(700, 840), true, 400);
            engine.Process(new PointF2D(775, 840), true, 440);
            Check(kind == TouchContactKind.BottomEdge, $"alt kenar kaydirma BottomEdge olmali (gelen={kind})");
            engine.Process(new PointF2D(775, 840), false, 480);

            Check(TriggerRef.Swipe(TouchpadEdge.Right, SwipeDirection.Up).IsValid
                && TriggerRef.Swipe(TouchpadEdge.Right, SwipeDirection.Down).IsValid
                && !TriggerRef.Swipe(TouchpadEdge.Right, SwipeDirection.Left).IsValid,
                "sag kenar yalniz yukari/asagi yonlerini kabul etmeli");

            var dir = Path.Combine(Path.GetTempPath(), "ct_edge_right_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                Check(EdgeModePolicy.ResolveRightEdgeMode(AyarlarYoneticisi.KopyaAl().sag_kenar_modu) == "CustomMacro",
                    "varsayilan sag kenar modu CustomMacro olmali");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.sag_kenar_modu = "Volume").Basarili, "sag_kenar_modu kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili && AyarlarYoneticisi.KopyaAl().sag_kenar_modu == "Volume",
                    "sag_kenar_modu geri yuklenmeli");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("top_edge_and_dynamic_bar_settings", () => {
            var engine = new TouchContactEngine();
            TouchContactKind? kind = null;
            engine.Changed += e => { if (e.Phase == TouchContactPhase.Completed) kind = e.Kind; };

            // Horizontal swipe along top-center strip -> TopEdge
            engine.Process(new PointF2D(750, 40), true, 0);
            engine.Process(new PointF2D(900, 40), true, 40);
            engine.Process(new PointF2D(900, 40), false, 80);
            Check(kind == TouchContactKind.TopEdge, $"üst kenar yatay kaydırma TopEdge olmalı (gelen={kind})");

            // Horizontal move starting at top-left corner must not trigger TopEdge (CornerTap guard)
            kind = null;
            engine.Process(new PointF2D(30, 30), true, 200);
            engine.Process(new PointF2D(180, 30), true, 240);
            engine.Process(new PointF2D(180, 30), false, 280);
            Check(kind != TouchContactKind.TopEdge, $"üst köşe TopEdge olmamalı (gelen={kind})");

            // Pulling down from top-center edge must remain a vertical drawing stroke
            kind = null;
            engine.Process(new PointF2D(750, 40), true, 400);
            engine.Process(new PointF2D(750, 170), true, 440);
            engine.Process(new PointF2D(750, 300), true, 480);
            engine.Process(new PointF2D(750, 300), false, 520);
            Check(kind == TouchContactKind.Drawing, $"üst kenardan aşağı dikey çekiş Drawing olmalı (gelen={kind})");

            Check(TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Left).IsValid
                && TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Right).IsValid
                && !TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Up).IsValid,
                "üst kenar yalnız sola/sağa yönlerini kabul etmeli");

            Check(DynamicBarResolver.ResolveForExecutable(@"C:\Program Files\Google\Chrome\Application\chrome.exe").Kind == DynamicBarActionKind.BrowserTab,
                "chrome -> BrowserTab");
            Check(DynamicBarResolver.ResolveForExecutable(@"C:\Program Files\VideoLAN\VLC\vlc.exe").Kind == DynamicBarActionKind.MediaSeek,
                "vlc -> MediaSeek");
            Check(DynamicBarResolver.ResolveForExecutable(@"C:\Users\Test\AppData\Local\Programs\Microsoft VS Code\Code.exe").Kind == DynamicBarActionKind.EditorTab,
                "Code -> EditorTab");
            Check(DynamicBarResolver.ResolveForExecutable(@"C:\Windows\explorer.exe").Kind == DynamicBarActionKind.NavigateBackForward,
                "explorer -> NavigateBackForward");

            var dir = Path.Combine(Path.GetTempPath(), "ct_edge_top_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                Check(EdgeModePolicy.ResolveTopEdgeMode(AyarlarYoneticisi.KopyaAl().ust_kenar_modu) == "CustomMacro",
                    "varsayılan üst kenar modu CustomMacro olmalı");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => {
                    m.ust_kenar_modu = "DynamicBar";
                    m.alt_kenar_degisken_bar = true;
                }).Basarili, "ust_kenar_modu ve alt_kenar_degisken_bar kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili, "ayarlar tekrar yüklenebilmeli (kopru doğrulaması)");
                var loaded = AyarlarYoneticisi.KopyaAl();
                Check(loaded.ust_kenar_modu == "DynamicBar" && EdgeModePolicy.ResolveBottomEdgeMode(loaded) == "DynamicBar",
                    "DynamicBar ayarları geri yüklenmeli");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("touchpad_preference_session_granular_takeover_and_restore", () => {
            var dir = Path.Combine(Path.GetTempPath(), "ct_tp_prefs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            try
            {
                string journal = Path.Combine(dir, "session.json");
                var store = new FakePreferenceStore();
                store.Write("ThreeFingerSlideEnabled", 1);
                store.Write("FourFingerSlideEnabled", 1);
                store.Write("TwoFingerTapEnabled", 1);
                // ZoomStatus absent (null), PanEnabled=1
                store.Write("PanEnabled", 1);

                var session = new TouchpadPreferenceSession(store, journal);

                // Disallowed key must be rejected with zero writes
                Check(!session.Apply(new[] { "ZoomStatus", "BadKey" }, out _), "izinli olmayan anahtar reddedilmeli");
                Check(!File.Exists(journal) && store.Read("PanEnabled") == 1 && store.Read("ZoomStatus") == null,
                    "reddedilen Apply hiçbir şey yazmamalı");

                // Apply only to the 3 selected keys; leave others untouched
                Check(session.Apply(new[] { "ThreeFingerSlideEnabled", "ZoomStatus", "PanEnabled" }, out string applyErr),
                    "granüler Apply başarılı olmalı: " + applyErr);
                Check(store.Read("ThreeFingerSlideEnabled") == 0 && store.Read("ZoomStatus") == 0 && store.Read("PanEnabled") == 0,
                    "seçili 3 anahtar 0 yapılmalı");
                Check(store.Read("FourFingerSlideEnabled") == 1 && store.Read("TwoFingerTapEnabled") == 1,
                    "seçilmeyen anahtarlara dokunulmamalı");

                // If the user later changes PanEnabled=1, Restore must skip it and revert the other two
                store.Write("PanEnabled", 1);
                Check(session.Restore(out string restErr), "Restore başarılı olmalı: " + restErr);
                Check(store.Read("ThreeFingerSlideEnabled") == 1, "ThreeFingerSlideEnabled eski değerine (1) dönmeli");
                Check(store.Read("ZoomStatus") == null, "önceden olmayan ZoomStatus silinmeli");
                Check(store.Read("PanEnabled") == 1, "kullanıcının değiştirdiği PanEnabled korunmalı");
                Check(!File.Exists(journal), "günlük dosyası silinmeli");

                // BuildKeysForSettings
                var model = new JsonVeriModeli
                {
                    bloke_jestleri = false,
                    iki_parmak_yakinlastirma_engelle = true,
                    iki_parmak_kaydirma_engelle = false,
                    iki_parmak_tik_engelle = true
                };
                var keys = TouchpadAyarlari.BuildKeysForSettings(model);
                Check(keys.Count == 2 && keys.Contains("ZoomStatus") && keys.Contains("TwoFingerTapEnabled"),
                    "BuildKeysForSettings yalnız seçili 2-parmak anahtarlarını döndürmeli");

                // Isolated settings save/load without breaking bridge validation
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => {
                    m.iki_parmak_yakinlastirma_engelle = true;
                    m.iki_parmak_kaydirma_engelle = true;
                    m.iki_parmak_tik_engelle = true;
                }).Basarili, "2-parmak devralma bayrakları kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili, "ayarlar tekrar yüklenebilmeli");
                var loaded = AyarlarYoneticisi.KopyaAl();
                Check(loaded.iki_parmak_yakinlastirma_engelle && loaded.iki_parmak_kaydirma_engelle && loaded.iki_parmak_tik_engelle,
                    "2-parmak devralma bayrakları geri yüklenmeli");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("web_settings_form_suspend_picker_preserves_state", () => {
            using var form = new WebSettingsForm(new BridgeRouter(), () => { });
            form.WindowState = FormWindowState.Maximized;
            // Redundant suspend(false) when picker is inactive must not break Maximized state
            form.SuspendForElementPicker(false);
            Check(form.WindowState == FormWindowState.Maximized, "secici aktif degilken WindowState degismemeli");
            form.SuspendForElementPicker(true);
            Check(form.WindowState == FormWindowState.Minimized, "secici acilinca pencere kucultulmeli");
            form.SuspendForElementPicker(false);
            Check(form.WindowState == FormWindowState.Maximized && form.ShowInTaskbar, "secici kapaninca onceki Maximized durum geri donmeli");
        });
        Case("click_guard_separates_tap_to_click_from_physical_button", () => {
            using var guard = new TouchpadClickGuard();
            guard.Observe(Frame(x: 300, y: 300), 1000);
            Check(TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, guard.LastContactAt, 1050),
                "temas sirasindaki tap-to-click Windows'tan engellenmeli");
            Check(!TouchpadClickGuard.IsFreshPhysicalButton(guard.LastPhysicalButtonAt, 1050),
                "HID tus biti yokken fiziksel tik sayilmamali (RegionTap kuyrugu iptal edilmemeli)");

            guard.Observe(Frame(x: 300, y: 300, buttons: true, left: true), 1100);
            Check(TouchpadClickGuard.IsFreshPhysicalButton(guard.LastPhysicalButtonAt, 1140),
                "HID tus biti varken taze fiziksel basiş sayilmali");
            Check(!TouchpadClickGuard.IsFreshPhysicalButton(guard.LastPhysicalButtonAt, 1100 + TouchpadClickGuard.FreshContactMs + 1),
                "taze fiziksel tik suresi dolunca kapanmali");
        });
        Case("app_icons_embedded_resources_load", () => {
            var icons = new[]
            {
                AppIcons.App,
                AppIcons.TrayCommand,
                AppIcons.TrayDiagnostic,
                AppIcons.TrayPaused
            };
            Check(icons.All(i => i != null && i.Width > 0 && i.Height > 0 && !ReferenceEquals(i, SystemIcons.Application)),
                "gomulu Ebru uygulama ve tepsi ikonlari yuklenmeli");
            Check(!ReferenceEquals(AppIcons.ForMode(CalismaModu.Etkin), AppIcons.ForMode(CalismaModu.Tani))
                && !ReferenceEquals(AppIcons.ForMode(CalismaModu.Tani), AppIcons.ForMode(CalismaModu.Duraklatildi)),
                "komut, tani ve duraklatildi mod ikonlari ayrisik olmali");
        });
        Case("disabled_region_blocks_tap_and_drawing_start_but_allows_crossing_and_edge", () => {
            var events = new List<TouchContactEvent>();
            var engine = new TouchContactEngine { IsRegionDisabled = r => r == 1 || r == 4 };
            engine.Changed += e => events.Add(e);

            // Touch in disabled Zone 1 (outside edge) must emit no Started/Completed events
            engine.Process(new PointF2D(250, 200), true, 0);
            engine.Process(new PointF2D(250, 200), false, 40);
            Check(events.Count == 0, "kapali bolgede dokunus hic olay uretmemeli");

            // Drag from disabled Zone 1 into Zone 2 must not start Drawing
            engine.Process(new PointF2D(250, 200), true, 100);
            engine.Process(new PointF2D(750, 200), true, 130);
            engine.Process(new PointF2D(750, 200), false, 160);
            Check(events.All(e => e.Kind != TouchContactKind.Drawing && e.Phase != TouchContactPhase.Completed),
                "kapali bolgeden cizim baslamamali");

            // Drag starting in enabled Zone 2 and entering disabled Zone 1 stays allowed
            events.Clear();
            engine.Process(new PointF2D(750, 200), true, 200);
            engine.Process(new PointF2D(550, 200), true, 215);
            engine.Process(new PointF2D(250, 200), true, 230);
            engine.Process(new PointF2D(250, 200), false, 260);
            Check(events.Any(e => e.Phase == TouchContactPhase.Completed && e.Kind == TouchContactKind.Drawing),
                "acik bolgeden baslayan cizim kapali bolgeye girebilmeli");

            // Vertical drag inside left edge strip of disabled Zone 1 must still trigger LeftEdge
            events.Clear();
            engine.Process(new PointF2D(30, 200), true, 300);
            engine.Process(new PointF2D(30, 140), true, 330);
            Check(events.Any(e => e.Kind == TouchContactKind.LeftEdge), "kapali bolgedeki kenar kaydirma calismali");
            engine.Process(new PointF2D(30, 140), false, 360);

            // Short tap inside left edge strip of disabled Zone 1 must not emit Tap
            events.Clear();
            engine.Process(new PointF2D(30, 200), true, 400);
            engine.Process(new PointF2D(30, 200), false, 440);
            Check(events.All(e => e.Phase != TouchContactPhase.Completed), "kapali bolge kenarinda Tap tetiklenmemeli");
        });
        Case("edge_zone_delays_drawing_and_activates_edge_without_stray_draw", () => {
            var engine = new TouchContactEngine();
            TouchContactKind? movedKind = null;
            engine.Changed += e => { if (e.Phase == TouchContactPhase.Moved) movedKind = e.Kind; };
            // Slightly diagonal start (dx=30, dy=-45, length ~54 >= 40) must select LeftEdge, not Drawing
            engine.Process(new PointF2D(40, 500), true, 0);
            engine.Process(new PointF2D(70, 455), true, 30);
            Check(movedKind == TouchContactKind.LeftEdge, $"hafif capraz kenar kaydirma LeftEdge olmali (gelen={movedKind})");
            engine.Process(new PointF2D(70, 455), false, 60);

            using var canvas = new CanvasForm(false);
            long t = 1000;
            canvas.InputClock = () => t;
            canvas.ProcessExternalTouch(40, 500, true);
            t += 15; canvas.ProcessExternalTouch(40, 480, true);
            using (var beforeEdge = canvas.CopyTrace())
                Check(Enumerable.Range(0, 250).All(x => Enumerable.Range(0, 250).All(y => beforeEdge.GetPixel(x, y).ToArgb() == Color.Black.ToArgb())),
                    "kenar Pending asamasinda ekrana cizgi dusmemeli");
            t += 15; canvas.ProcessExternalTouch(40, 430, true);
            using (var afterEdge = canvas.CopyTrace())
                Check(Enumerable.Range(0, 250).All(x => Enumerable.Range(0, 250).All(y => afterEdge.GetPixel(x, y).ToArgb() == Color.Black.ToArgb())),
                    "kenar aktif olunca cizim temiz kalmali");
            t += 15; canvas.ProcessExternalTouch(40, 430, false);
        });
        Case("disabled_region_policy_json_default_stays_null", () => {
            Check(DisabledRegionPolicy.NormalizeForStorage(Array.Empty<int>()) == null, "bos liste null donmeli");
            var norm = DisabledRegionPolicy.Normalize(new[] { 4, 1, 9, 0, 1 });
            Check(norm.Length == 2 && norm[0] == 1 && norm[1] == 4, "gecersiz/yinelenen bolgeler temizlenmeli");

            var dir = Path.Combine(Path.GetTempPath(), "ct_disabled_reg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prev = AyarlarYoneticisi.DosyaYolu;
            try
            {
                AyarlarYoneticisi.Yapilandir(Path.Combine(dir, "ayarlar.json"));
                AyarlarYoneticisi.Yukle();
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.kapali_bolgeler = DisabledRegionPolicy.NormalizeForStorage(new[] { 4, 1 })).Basarili,
                    "kapali_bolgeler kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili, "kapali_bolgeler geri yuklenmeli");
                var loaded = AyarlarYoneticisi.KopyaAl().kapali_bolgeler;
                Check(loaded is { Length: 2 } && loaded[0] == 1 && loaded[1] == 4, "kapali_bolgeler sirali yuklenmeli");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.kapali_bolgeler = DisabledRegionPolicy.NormalizeForStorage(Array.Empty<int>())).Basarili,
                    "bos liste sifirlanabilmeli");
                string json = File.ReadAllText(AyarlarYoneticisi.DosyaYolu);
                Check(!json.Contains("kapali_bolgeler", StringComparison.Ordinal), "bos kapali_bolgeler JSON'da yazilmamali");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prev);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("power_mode_status_change_ignored_and_suspend_resume_rearms", () => {
            try
            {
                Program.SetAutoEnableForTest(true);
                Check(!Program.ApplyPowerModeChange(PowerModes.StatusChange) && Program.AutoEnableOnFirstTouchForTest,
                    "StatusChange (sarj/pil) modu bozmamali");
                Check(Program.ApplyPowerModeChange(PowerModes.Suspend), "Suspend islenmeli");
                Check(Program.ApplyPowerModeChange(PowerModes.Resume) && Program.AutoEnableOnFirstTouchForTest,
                    "Resume sonrasi ilk dokunus tekrar kurulmali");
            }
            finally
            {
                Program.SetAutoEnableForTest(false);
            }
        });
        Case("display_change_ignored_when_layout_signature_unchanged", () => {
            string prev = "1:0,0,1920x1080:1920x1080";
            Check(!Program.ShouldCancelOnDisplayChange(ref prev, "1:0,0,1920x1080:1920x1080"),
                "Spurious display event with identical layout must not cancel active input or macros");
            Check(Program.ShouldCancelOnDisplayChange(ref prev, "2:0,0,3840x1080:1920x1080")
                && prev == "2:0,0,3840x1080:1920x1080",
                "Real monitor layout change must cancel and update stored signature");
            Check(!Program.ShouldCancelOnDisplayChange(ref prev, "2:0,0,3840x1080:1920x1080"),
                "Repeat event after layout update must be ignored");
            Check(Program.ShouldCancelOnDisplayChange(ref prev, ""),
                "Unavailable display metrics must fail safe and cancel");
            Check(!string.IsNullOrEmpty(Program.CaptureDisplayLayoutSignature()),
                "Live display layout signature must be readable");
        });
        Case("paket_b_clickguard_reset_and_device_trace_flag", () => {
            Check(!DeviceTrace.Enabled, "DeviceTrace.Enabled must be false when recorder is not started");
            using var guard = new TouchpadClickGuard();
            guard.ResetButtonState();
            Check(!guard.IsPhysicalButtonHeld, "ResetButtonState must clear physical/swallowed held state");
        });
        Case("ebru_pigments_harmonic_pair_never_picks_muddy_or_same", () => {
            var rng = new Random(42);
            string lastKey = "";
            for (int i = 0; i < 100; i++)
            {
                var (a, b) = EbruPigments.PickHarmonicPair(rng, ref lastKey);
                Check(a.Id != b.Id && EbruPigments.IsHarmoniousPair(a, b), $"uyumsuz ebru pigment cifti secildi: {a.Name} + {b.Name}");
            }
        });
        Case("ebru_gesture_engine_draws_and_finishes_valid_and_invalid_climax_to_idle", () => {
            var engine = new EbruGestureEngine();
            void DrawSample(long t0)
            {
                engine.BeginStroke(80, 70, t0, false);
                engine.MoveTo(160, 85, t0 + 16);
                engine.MoveTo(250, 165, t0 + 32);
                engine.MoveTo(335, 80, t0 + 48);
                engine.EndStroke(t0 + 64);
            }

            DrawSample(100);
            Check(engine.Tick(180, out int dx0, out int dy0, out int dx1, out int dy1) && dx1 > dx0 && dy1 > dy0,
                "ebru cizimi gecerli dirty rect uretmeli");
            bool hasInk = false;
            for (int i = 3; i < engine.Pixels.Length; i += 4)
                if (engine.Pixels[i] > 0) { hasInk = true; break; }
            Check(hasInk, "ebru cizimi gorunur pigment piksel uretmeli");

            engine.TriggerClimax(true, 200);
            long t = 200;
            while (engine.Tick(t, out _, out _, out _, out _) && t < 2000) t += 20;
            Check(!engine.IsActive, "gecerli ebru finali sonunda bosta kalmali");
            Check(engine.Pixels.All(b => b == 0), "gecerli final bitince piksel tamponu temizlenmeli");

            DrawSample(3000);
            engine.TriggerClimax(false, 3100);
            t = 3100;
            while (engine.Tick(t, out _, out _, out _, out _) && t < 5000) t += 20;
            Check(!engine.IsActive, "gecersiz ebru girdap finali sonunda bosta kalmali");
            Check(engine.Pixels.All(b => b == 0), "gecersiz final bitince piksel tamponu temizlenmeli");
        });
        Case("ebru_tap_engine_multi_tap_push_and_climax_returns_to_idle", () => {
            var tap = new EbruTapEngine();
            tap.TriggerTap(0);
            tap.Tick(40, out _, out _, out _, out _);
            tap.TriggerTap(120);
            tap.Tick(160, out _, out _, out _, out _);
            tap.TriggerTap(240);
            Check(tap.TapCount == 3 && tap.Tick(280, out int x0, out int y0, out int x1, out int y1) && x1 > x0 && y1 > y0,
                "3x tik sonrasi ebru serpme aktif olmali");
            bool hasSplash = false;
            for (int i = 3; i < tap.DisplayPixels.Length; i += 4)
                if (tap.DisplayPixels[i] > 0) { hasSplash = true; break; }
            Check(hasSplash, "tik serpme piksel tamponu dolu olmali");

            tap.TriggerClimax(true, 320);
            long t = 320;
            while (tap.Tick(t, out _, out _, out _, out _) && t < 2500) t += 20;
            Check(!tap.IsActive && tap.DisplayPixels.All(b => b == 0), "gecerli tik finali bosa cikmali");

            tap.TriggerTap(3000);
            tap.TriggerClimax(false, 3120);
            t = 3120;
            while (tap.Tick(t, out _, out _, out _, out _) && t < 5000) t += 20;
            Check(!tap.IsActive && tap.DisplayPixels.All(b => b == 0), "gecersiz tik finali bosa cikmali");
        });
        Case("ebru_gesture_watchdog_auto_clears_orphaned_stroke", () => {
            var engine = new EbruGestureEngine();
            engine.BeginStroke(80, 70, 0, false);
            engine.MoveTo(180, 90, 20);
            engine.MoveTo(270, 160, 40);
            engine.EndStroke(60);
            Check(engine.IsActive && !engine.IsClimaxActive, "biten vurus beklerken aktif olmali");
            long t = 1300;
            while (engine.Tick(t, out _, out _, out _, out _) && t < 3000) t += 20;
            Check(!engine.IsActive && engine.Pixels.All(b => b == 0),
                "final cagirisi gelmeyen cizim bekci zamani asimiyla otomatik silinmeli");
        });
        Case("ebru_tap_watchdog_auto_clears_orphaned_splash", () => {
            var tap = new EbruTapEngine();
            tap.TriggerTap(0);
            long t = 20;
            for (; t <= 300; t += 20) tap.Tick(t, out _, out _, out _, out _);
            Check(tap.HasContent && !tap.IsClimaxActive, "yerlesmis damla mikro-salinimda olmali");
            t = 1500;
            while (tap.Tick(t, out _, out _, out _, out _) && t < 3500) t += 20;
            Check(!tap.IsActive && tap.DisplayPixels.All(b => b == 0),
                "final cagirisi gelmeyen damla bekci zamani asimiyla otomatik silinmeli");
        });
        Case("ebru_audio_policy_defaults_and_json_roundtrip", () => {
            Check(EbruSoundPolicy.Resolve(null) == "35" && EbruSoundPolicy.ResolvePercent(null) == 35,
                "varsayilan ebru sesi 35 olmali");
            Check(EbruSoundPolicy.NormalizeForStorage("35") == null && EbruSoundPolicy.NormalizeForStorage("Fisilti") == null,
                "varsayilan 35 JSON'a yazilmamali");
            Check(EbruSoundPolicy.GainOf("Kapali") == 0f && EbruSoundPolicy.GainOf("0") == 0f
                && EbruSoundPolicy.GainOf("15") > 0f
                && EbruSoundPolicy.GainOf("15") < EbruSoundPolicy.GainOf("Fisilti")
                && EbruSoundPolicy.GainOf("Fisilti") < EbruSoundPolicy.GainOf("Normal")
                && EbruSoundPolicy.GainOf("Normal") < EbruSoundPolicy.GainOf("100"),
                "ses kazanc sirasi Kapali < 15 < Fisilti(35) < Normal(70) < 100 olmali");

            var dir = Path.Combine(Path.GetTempPath(), "ct_ebru_aud_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prev = AyarlarYoneticisi.DosyaYolu;
            try
            {
                AyarlarYoneticisi.Yapilandir(Path.Combine(dir, "ayarlar.json"));
                AyarlarYoneticisi.Yukle();
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.ebru_ses_duzeyi = EbruSoundPolicy.NormalizeForStorage("20")).Basarili,
                    "ebru_ses_duzeyi kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili && EbruSoundPolicy.Resolve(AyarlarYoneticisi.KopyaAl().ebru_ses_duzeyi) == "20",
                    "20 duzeyi geri yuklenmeli");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.ebru_ses_duzeyi = EbruSoundPolicy.NormalizeForStorage("Kapali")).Basarili,
                    "Kapali kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili && EbruSoundPolicy.Resolve(AyarlarYoneticisi.KopyaAl().ebru_ses_duzeyi) == "Kapali",
                    "Kapali geri yuklenmeli");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.ebru_ses_duzeyi = EbruSoundPolicy.NormalizeForStorage("35")).Basarili,
                    "35 varsayilanina donulebilmeli");
                string json = File.ReadAllText(AyarlarYoneticisi.DosyaYolu);
                Check(!json.Contains("ebru_ses_duzeyi", StringComparison.Ordinal), "varsayilan 35 JSON'da yazilmamali");

                Check(EbruSoundCharacterPolicy.Resolve(null) == "Ebru" && EbruSoundCharacterPolicy.NormalizeForStorage("Ebru") == null,
                    "varsayilan ses karakteri Ebru olmali");
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.ebru_ses_karakteri = EbruSoundCharacterPolicy.NormalizeForStorage("Basit")).Basarili,
                    "ebru_ses_karakteri kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili && EbruSoundCharacterPolicy.Resolve(AyarlarYoneticisi.KopyaAl().ebru_ses_karakteri) == "Basit",
                    "Basit karakteri geri yuklenmeli");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prev);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("ebru_audio_engine_synthesizes_clean_bounded_pcm_for_all_kinds", () => {
            Check(EbruAudioEngine.SampleRate == 48_000, "EbruAudioEngine 48 kHz olmali");
            foreach (EbruSoundProfile profile in Enum.GetValues<EbruSoundProfile>())
            {
                foreach (EbruSoundKind kind in Enum.GetValues<EbruSoundKind>())
                {
                    for (int v = 0; v < EbruAudioEngine.VariantCount; v++)
                    {
                        float[] mono = EbruAudioEngine.Synthesize(kind, v, profile);
                        Check(mono.Length >= (int)(EbruAudioEngine.SampleRate * 0.005f) && mono.Length <= (int)(EbruAudioEngine.SampleRate * 0.30f),
                            $"{profile}/{kind} v{v} uzunlugu beklenen aralikta olmali ({mono.Length})");
                        double sumSq = 0;
                        foreach (float s in mono)
                        {
                            Check(float.IsFinite(s) && Math.Abs(s) <= 0.75f, $"{profile}/{kind} v{v} kirpma disinda olmali");
                            sumSq += s * s;
                        }
                        double rms = Math.Sqrt(sumSq / mono.Length);
                        Check(rms > 0.008, $"{profile}/{kind} v{v} sessiz olmamali (rms={rms:F4})");

                        byte[] pcm = EbruAudioEngine.BuildPcm16(kind, v, 0.26f, profile);
                        Check(pcm.Length == (mono.Length + EbruAudioEngine.TrailingSilenceSamples) * 2, $"{profile}/{kind} v{v} PCM16 boyutu eslesmeli");
                        int maxAbs = 0;
                        for (int i = 0; i < pcm.Length; i += 2)
                        {
                            short sample = (short)(pcm[i] | (pcm[i + 1] << 8));
                            maxAbs = Math.Max(maxAbs, Math.Abs((int)sample));
                        }
                        Check(maxAbs > 200 && maxAbs < 30000, $"{profile}/{kind} v{v} PCM16 genligi temiz olmali (peak={maxAbs})");
                    }
                }
            }

            // AntiFatigueGate: reject below min interval, decay on rapid repeat, recover after cooldown
            var gate = new AntiFatigueGate();
            Check(gate.TryAcquire(1000, 40, out float s0) && Math.Abs(s0 - 1f) < 0.001f, "ilk tetikleme tam kazanc vermeli");
            Check(!gate.TryAcquire(1020, 40, out _), "min aralik (40 ms) alti reddedilmeli");
            float sBurst = 1f;
            for (int k = 1; k <= 6; k++)
                Check(gate.TryAcquire(1000 + k * 60, 40, out sBurst), "hizli tekrar kabul edilmeli");
            Check(sBurst < 0.75f, $"hizli tekrarda AntiFatigueGate zayiflatmali (scale={sBurst:F3})");
            Check(gate.TryAcquire(3000, 40, out float sCool) && sCool > 0.95f, $"soguma sonrasi kazanc toparlanmali (scale={sCool:F3})");
        });
        Case("gesture_v2_distinguishes_u_vs_v_and_rejects_left_v", () => {
            var templates = new List<GestureTemplate>();
            templates.AddRange(BuildTrainedTemplates("V", i => SynthV(tiltDeg: (i - 1) * 3f, leftRatio: 0.49f + i * 0.01f)));
            templates.AddRange(BuildTrainedTemplates("U", i => SynthU(tiltDeg: (i - 1) * 3f, scaleX: 1f + (i - 1) * 0.04f)));
            var v2 = GestureRecognizerV2.Compile(templates);

            var vRes = v2.Recognize(SynthV(tiltDeg: 4f, leftRatio: 0.48f));
            Check(vRes.Accepted && vRes.Name == "V", $"Gecerli V taninmali (got {vRes.Name}, accepted={vRes.Accepted}, reason={vRes.Reason})");

            var uRes = v2.Recognize(SynthU(tiltDeg: -5f, scaleX: 1.05f));
            Check(uRes.Accepted && uRes.Name == "U", $"Gecerli U taninmali (got {uRes.Name}, accepted={uRes.Accepted}, reason={uRes.Reason})");

            // Even with only V trained, a wide/flat U and a left-facing V must be rejected
            var vOnly = GestureRecognizerV2.Compile(templates.Where(t => t.Name == "V").ToList());
            var uAgainstV = vOnly.Recognize(SynthU(tiltDeg: 0f, scaleX: 1.25f));
            Check(!uAgainstV.Accepted, $"Kocaman U, V olarak taninmamali (score={uAgainstV.Score:F2}, reason={uAgainstV.Reason})");

            var leftV = vOnly.Recognize(RotatePoints(SynthV(0f, 0.5f), 90f));
            Check(!leftV.Accepted, $"Sola bakan V reddedilmeli (score={leftV.Score:F2}, reason={leftV.Reason})");
            var rightV = vOnly.Recognize(RotatePoints(SynthV(0f, 0.5f), -90f));
            Check(!rightV.Accepted, $"Saga bakan V reddedilmeli (score={rightV.Score:F2}, reason={rightV.Reason})");
        });
        Case("gesture_v2_distinguishes_loop_vs_s_and_rejects_random_scribbles", () => {
            var templates = new List<GestureTemplate>();
            templates.AddRange(BuildTrainedTemplates("LOO", i => SynthLoo(tiltDeg: (i - 1) * 4f, openGap: 0.08f * i)));
            templates.AddRange(BuildTrainedTemplates("V", i => SynthV(tiltDeg: (i - 1) * 3f, leftRatio: 0.49f + i * 0.01f)));
            var v2 = GestureRecognizerV2.Compile(templates);

            var looValid = v2.Recognize(SynthLoo(tiltDeg: 6f, openGap: 0.12f));
            Check(looValid.Accepted && looValid.Name == "LOO", $"Hafif acik LOO ilmek taninmali (got {looValid.Name}, accepted={looValid.Accepted}, reason={looValid.Reason})");

            var sRes = v2.Recognize(SynthS(0f));
            Check(!sRes.Accepted, $"Alakasiz S cizimi reddedilmeli (got {sRes.Name}, score={sRes.Score:F2}, reason={sRes.Reason})");

            var uRes = v2.Recognize(SynthU(0f, 1.15f));
            Check(!uRes.Accepted, $"Kocaman U, LOO veya V olarak taninmamali (got {uRes.Name}, score={uRes.Score:F2}, reason={uRes.Reason})");

            var scribbles = BuildRandomScribbles(40);
            int falsePositives = 0;
            foreach (var scr in scribbles)
            {
                if (v2.Recognize(scr).Accepted) falsePositives++;
            }
            Check(falsePositives <= 2, $"40 rastgele karalamanin en az %95'i reddedilmeli (kabul edilen={falsePositives})");
        });
        Case("gesture_v2_accepts_asymmetric_legs_wrist_tilt_and_liftoff_hooks", () => {
            var templates = BuildTrainedTemplates("V", i => SynthV(tiltDeg: (i - 1) * 3f, leftRatio: 0.49f + i * 0.01f));
            var v2 = GestureRecognizerV2.Compile(templates);

            var asym = v2.Recognize(SynthV(tiltDeg: 2f, leftRatio: 0.40f));
            Check(asym.Accepted && asym.Name == "V", $"%40/%60 bacak asimetrisi kabul edilmeli (accepted={asym.Accepted}, reason={asym.Reason})");

            var tilted = v2.Recognize(SynthV(tiltDeg: 16f, leftRatio: 0.50f));
            Check(tilted.Accepted && tilted.Name == "V", $"+16 derece bilek egimi kabul edilmeli (accepted={tilted.Accepted}, reason={tilted.Reason})");

            var hooked = v2.Recognize(SynthV(tiltDeg: -10f, leftRatio: 0.48f, addLiftOffHook: true));
            Check(hooked.Accepted && hooked.Name == "V", $"Kalkis cengelli V kabul edilmeli (accepted={hooked.Accepted}, reason={hooked.Reason})");
        });
        Case("gesture_v2_supports_multistroke_and_rejects_half_drawn_or_extra_tail", () => {
            var templates = BuildTrainedTemplates("PLUS", i => SynthPlus2(offset: (i - 1) * 4f));
            var v2 = GestureRecognizerV2.Compile(templates);

            var valid = v2.Recognize(SynthPlus2(offset: 6f));
            Check(valid.Accepted && valid.Name == "PLUS", $"Gecerli 2 cizgili PLUS taninmali (accepted={valid.Accepted}, reason={valid.Reason})");

            var half = SynthPlus2(offset: 0f).Where(p => p.ID == 0).ToList();
            var halfRes = v2.Recognize(half);
            Check(!halfRes.Accepted, "Yarim cizilmis tek cizgili sekil reddedilmeli");

            var withTail = SynthPlus2(offset: 0f);
            withTail.Add(new PointF2D(290f, 290f, 1));
            withTail.Add(new PointF2D(360f, 80f, 1));
            withTail.Add(new PointF2D(120f, 350f, 1));
            var tailRes = v2.Recognize(withTail);
            Check(!tailRes.Accepted, $"Sonuna uzun karalama kuyrugu eklenen sekil reddedilmeli (reason={tailRes.Reason})");
        });
        Case("gesture_v2_runs_under_latency_budget", () => {
            var templates = new List<GestureTemplate>();
            for (int c = 0; c < 15; c++)
            {
                float ang = (c - 7) * 18f;
                templates.AddRange(BuildTrainedTemplates($"G{c}", i => RotatePoints(SynthV(tiltDeg: (i - 1) * 2f, leftRatio: 0.48f + c * 0.005f), ang)));
            }
            var v2 = GestureRecognizerV2.Compile(templates);
            Check(v2.ClassCount == 15, "15 sinif derlenmeli");

            var query = RotatePoints(SynthV(2f, 0.5f), 0f);
            _ = v2.Recognize(query);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int r = 0; r < 20; r++) _ = v2.Recognize(query);
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 20.0;
            Check(avgMs < 20.0, $"15 jest x 3 sablon tanima suresi 20 ms altinda olmali (ort={avgMs:F2} ms)");
        });
        Case("multi_hold_three_and_four_requires_500ms_and_stationary", () => {
            var classifier = new MultiContactClassifier();
            var recognized = new List<MultiFingerGesture>();
            classifier.Recognized += g => recognized.Add(g);

            long b = 0;
            // 3-finger 550 ms stationary hold
            classifier.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), b);
            classifier.Process(F(), b + 550);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Hold && recognized[0].Fingers == 3,
                "3 parmak 550ms basili tutma Hold olmali");
            Check(TriggerRef.MultiHold(3).IsValid, "TriggerRef.MultiHold(3) gecerli olmali");

            // 4-finger 600 ms stationary hold
            recognized.Clear(); b += 5000;
            classifier.Process(F((1, 350, 400, true, true), (2, 450, 400, true, true), (3, 550, 400, true, true), (4, 650, 400, true, true)), b);
            classifier.Process(F(), b + 600);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Hold && recognized[0].Fingers == 4,
                "4 parmak 600ms basili tutma Hold olmali");
            Check(TriggerRef.MultiHold(4).IsValid, "TriggerRef.MultiHold(4) gecerli olmali");

            // Save MultiHold binding via TouchpadMapAdapter
            string dir = Path.Combine(Path.GetTempPath(), "ct-mhold-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var plan = WindowsVerification.Plan();
                service.Save(plan);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                string macroId = store.Snapshot().Macros[0].Id;
                var adapter = new TouchpadMapAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);
                string savedJson = JsonSerializer.Serialize(adapter.HandleAsync("map.saveBinding",
                    JsonSerializer.Deserialize<JsonElement>($$"""{"trigger":{"kind":"MultiHold","fingers":3},"macroId":"{{macroId}}","condition":{"kind":"Global"},"priority":0,"enabled":true}"""))
                    .GetAwaiter().GetResult(), BridgeProtocol.JsonOptions);
                using var savedDoc = JsonDocument.Parse(savedJson);
                Check(savedDoc.RootElement.GetProperty("snapshot").GetProperty("bindings").EnumerateArray()
                    .Any(x => x.GetProperty("trigger").GetProperty("kind").GetString() == "MultiHold" && x.GetProperty("trigger").GetProperty("fingers").GetInt32() == 3),
                    "MultiHold bag TouchpadMapAdapter uzerinden kaydedilmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("click_guard_blocks_move_while_physical_button_held", () => {
            long now = 8000;
            Check(TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, false, true,
                now - 50, now - 20, now - 20, now),
                "engelli fiziksel tus basili tutulurken imlec hareketi engellenmeli");
            Check(!TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, false, false,
                now - 50, now - 20, now - 20, now),
                "fiziksel tus basili degilken coklu parmak/harici fare serbest kalmali");
        });
        Case("faz_s1_funnel_matching_unstable_web_id_and_youtube_title", () => {
            foreach (string id in new[] { "_-BUVa8WTNdGF7NYPof-MuAg_66", "_-BUVa8WTNdGF7NYPof-MuAg_73", "radix-r12", "btn-x9K2mP7qR4vL" })
                Check(WindowsSelectorMatching.UnstableWebId(id), "dinamik web id yakalanmalı: " + id);
            foreach (string id in new[] { "", "save", "searchInput", "submitButtonPrimary", "rso", "uLEOKb", "item-42" })
                Check(!WindowsSelectorMatching.UnstableWebId(id), "kararlı web id korunmalı: " + id);

            var unstableUnnamedAnchor = new WindowsSelectorPart("_-BUVa8WTNdGF7NYPof-MuAg_66", "Group", "lRPPDf", "");
            Check(WindowsSelectorMatching.WebChain(new[] { unstableUnnamedAnchor }, Array.Empty<WindowsSelectorPart>()),
                "isimsiz kararsız çapa WebChain'i kilitlememeli");

            var googleAnchor = new WindowsSelectorPart("_-BUVa8WTNdGF7NYPof-MuAg_73", "Group", "", "Vitrindeki sonuçlar");
            var googleExpected = new WindowsElementSelector("r1", "", "Hyperlink", "", "4:26 YouTube • Ersay Üner - Topic Selam")
            {
                Web = true, FrameworkId = "Chrome", WebHost = "https://www.google.com",
                WebAnchors = new[] { googleAnchor }
            };
            var googleLive = googleExpected with { RuntimeId = "r2", WebAnchors = Array.Empty<WindowsSelectorPart>() };
            Check(!WindowsSelectorMatching.Element(googleExpected, googleLive), "sıkı Element kontrolü beklendiği gibi false kalmalı");
            Check(WindowsSelectorMatching.CoreElement(googleExpected, googleLive), "CoreElement öz kimliği bulmalı");
            var googleChosen = WindowsSelectorMatching.SelectByFunnel(
                googleExpected,
                Array.Empty<(string, WindowsElementSelector)>(),
                new[] { ("link", googleLive) },
                out string googleStage);
            Check(googleChosen.Count == 1 && googleStage == "core-unique", "tekil Google linki core-unique ile seçilmeli");

            var formAnchor = new WindowsSelectorPart("form", "Group", "", "Form");
            var footerAnchor = new WindowsSelectorPart("footer", "Group", "", "Alt");
            var saveExpected = new WindowsElementSelector("s0", "", "Button", "", "Kaydet")
            {
                Web = true, FrameworkId = "Chrome", WebHost = "https://example.test",
                WebAnchors = new[] { formAnchor, footerAnchor }
            };
            var twin1 = saveExpected with { RuntimeId = "s1", WebAnchors = new[] { formAnchor } };
            var twin2 = saveExpected with { RuntimeId = "s2", WebAnchors = Array.Empty<WindowsSelectorPart>() };
            Check(!WindowsSelectorMatching.Element(saveExpected, twin1) && WindowsSelectorMatching.CoreElement(saveExpected, twin1), "twin1 core olmalı");
            Check(!WindowsSelectorMatching.Element(saveExpected, twin2) && WindowsSelectorMatching.CoreElement(saveExpected, twin2), "twin2 core olmalı");
            var tieWinner = WindowsSelectorMatching.SelectByFunnel(
                saveExpected,
                Array.Empty<(string, WindowsElementSelector)>(),
                new[] { ("first", twin1), ("second", twin2) },
                out string tieStage);
            Check(tieWinner.Count == 1 && tieWinner[0] == "first" && tieStage == "tie-breaker", "tie-breaker birinci adayı seçmeli");

            var tieEqual = WindowsSelectorMatching.SelectByFunnel(
                saveExpected,
                Array.Empty<(string, WindowsElementSelector)>(),
                new[] { ("first", twin1), ("second", twin1 with { RuntimeId = "s3" }) },
                out string ambigStage);
            Check(tieEqual.Count == 2 && ambigStage == "ambiguous", "eşit puanda ambiguous kalmalı");

            var deskExpected = new WindowsElementSelector("d0", "", "Button", "BtnClass", "Gönder")
            {
                FrameworkId = "WPF", ScopeClassName = "MainWin",
                Ancestors = new() { new("panel", "Pane", "Panel", "Panel") }
            };
            var deskWrapped = deskExpected with
            {
                RuntimeId = "d1",
                Ancestors = new() { new("extra", "Pane", "", ""), new("panel", "Pane", "Panel", "Panel") }
            };
            Check(!WindowsSelectorMatching.Element(deskExpected, deskWrapped) && WindowsSelectorMatching.CoreElement(deskExpected, deskWrapped),
                "ekstra sarmalayıcı sonrası masaüstü öğesi CoreElement ile kurtarılmalı");
            var deskChosen = WindowsSelectorMatching.SelectByFunnel(
                deskExpected,
                Array.Empty<(string, WindowsElementSelector)>(),
                new[] { ("btn", deskWrapped) },
                out string deskStage);
            Check(deskChosen.Count == 1 && deskStage == "core-unique", "masaüstü tekil adayı seçilmeli");

            var deskUnnamed = new WindowsElementSelector("u0", "", "Button", "IconBtn", "") { FrameworkId = "WPF", ScopeClassName = "MainWin" };
            Check(!WindowsSelectorMatching.CoreElement(deskUnnamed, deskUnnamed), "isimsiz/kimliksiz masaüstü öğesi CoreElement olmamalı");

            var freshness = new WindowsWebFreshness();
            freshness.Observe("doc-yt", "Selam - YouTube", "Selam - YouTube - Google Chrome");
            Check(!freshness.Contradicts("doc-yt", "Selam - YouTube", "Selam - YouTube - Ses çalınıyor - Google Chrome"),
                "YouTube Ses çalınıyor soneki çelişki sayılmamalı");
            var stale = new WindowsWebFreshness();
            stale.Observe("doc-1", "state:0", "state:0 - Google Chrome");
            Check(stale.Contradicts("doc-1", "state:0", "state:1 - Google Chrome"),
                "farklı belge başlığı hâlâ çelişki sayılmalı");
        });
        Case("faz_s2_store_compat_dispatched_readback_and_keyboard_format", () => {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct_faz_s2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string storePath = Path.Combine(tempDir, "windows.json");
                var legacyAnchor = new WindowsSelectorPart("_-BUVa8WTNdGF7NYPof-MuAg_66", "Group", "lRPPDf", "");
                var webSel = new WindowsElementSelector("r1", "", "Hyperlink", "", "4:26 YouTube • Ersay Üner - Topic Selam")
                {
                    Web = true, FrameworkId = "Chrome", WebHost = "https://www.google.com",
                    ScopeClassName = "Chrome_WidgetWin_1",
                    WebAnchors = new[] { legacyAnchor }
                };
                var def = new WindowsMacroDefinition
                {
                    Id = "faz-s2-compat",
                    Name = "Google Arama Uyumluluk",
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(123, 456, 789, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Chrome_WidgetWin_1", "Google Chrome"),
                    Steps = new() { new(WindowsStepKind.InvokeElement, webSel, "") { AvailableActions = new() { WindowsStepKind.InvokeElement } } }
                };
                new WindowsMacroStore(storePath).Save(def);
                var reloaded = new WindowsMacroStore(storePath);
                Check(reloaded.Error == null && reloaded.Definitions.Count == 1,
                    "eski dinamik WebAnchors içeren windows.json reddedilmemeli: " + reloaded.Error);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            var okRes = WindowsUiaDriver.VerifyRead(() => true, "ok", default);
            Check(okRes.Verified && okRes.Sent && !okRes.Uncertain, "VerifyRead true durumu");

            var excRes = WindowsUiaDriver.VerifyRead(() => throw new System.Runtime.InteropServices.COMException("closed"), "ok", default);
            Check(!excRes.Verified && excRes.Sent && !excRes.Uncertain, "VerifyRead istisnada Dispatched dönmeli");

            var falseRes = WindowsUiaDriver.VerifyRead(() => false, "ok", default);
            Check(!falseRes.Verified && falseRes.Sent && !falseRes.Uncertain, "VerifyRead false kaldığında Dispatched dönmeli");

            Check(TargetKeyboard.IsCompatibleReadback("1000", "1000", "1.000 TL"), "otomatik sayı biçimi uyumlu olmalı");
            Check(TargetKeyboard.IsCompatibleReadback("selam", "selam", "Selam"), "büyük/küçük harf uyumlu olmalı");
            Check(!TargetKeyboard.IsCompatibleReadback("abc", "abc", "xyz"), "gerçek yazım uyuşmazlığı reddedilmeli");

            // DestructiveGuard must safely read 32bpp bitmaps via signed-stride row-by-row copy.
            using (var redBmp = new System.Drawing.Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = System.Drawing.Graphics.FromImage(redBmp))
                    g.Clear(System.Drawing.Color.FromArgb(255, 220, 20, 20));
                using var ms = new MemoryStream();
                redBmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                double ratio = DestructiveGuard.ComputeSaturatedRedRatio(ms.ToArray());
                Check(ratio > 0.95, $"DestructiveGuard red ratio expected >0.95, got {ratio:0.00}");
            }

            Check(WindowsUiaDriver.MaximumNodes == 6000 && WindowsUiaDriver.MaximumDepth == 36, "UIA tarama sınırları 6000/36 olmalı");
        });
        Case("faz_s3_optimal_action_tree_soft_pin_and_center_click_order", () => {
            var orderWithNative = WindowsMethods.OptimalInvokeOrder(true, true);
            Check(orderWithNative.SequenceEqual(new[] {
                WindowsActionMethod.NativeButtonClick,
                WindowsActionMethod.Invoke,
                WindowsActionMethod.Expand,
                WindowsActionMethod.Select,
                WindowsActionMethod.LegacyDefault,
                WindowsActionMethod.ElementCenterClick
            }), "OptimalInvokeOrder(true, true) sırası yanlış");

            var orderNoNative = WindowsMethods.OptimalInvokeOrder(false, true);
            Check(!orderNoNative.Contains(WindowsActionMethod.NativeButtonClick)
                && orderNoNative[0] == WindowsActionMethod.Invoke
                && orderNoNative[^1] == WindowsActionMethod.ElementCenterClick, "OptimalInvokeOrder(false, true) sırası yanlış");

            Check(WindowsMethods.Compatible(WindowsStepKind.InvokeElement, WindowsActionMethod.ElementCenterClick)
                && WindowsMethods.Compatible(WindowsStepKind.InvokeElement, WindowsActionMethod.Select),
                "InvokeElement için ElementCenterClick/Select uyumlu olmalı");

            var softProvider = new WindowsActionProvider { AllowSoftPinFallback = true };
            int selectCalls = 0, centerCalls = 0;
            softProvider.Send[WindowsActionMethod.Select] = () => selectCalls++;
            softProvider.Send[WindowsActionMethod.ElementCenterClick] = () => centerCalls++;

            var pinnedMissingInvoke = WindowsVerification.Plan(WindowsStepKind.InvokeElement).Steps[0] with { Method = WindowsActionMethod.Invoke };
            var fallbackResult = softProvider.Execute(pinnedMissingInvoke, default);
            Check(fallbackResult.Sent && fallbackResult.Method == WindowsActionMethod.Select && selectCalls == 1 && centerCalls == 0,
                "Soft-Pin eksik Invoke yerine optimal ilk aday Select'e dönmeli");

            var pinnedCenter = WindowsVerification.Plan(WindowsStepKind.InvokeElement).Steps[0] with { Method = WindowsActionMethod.ElementCenterClick };
            var centerResult = softProvider.Execute(pinnedCenter, default);
            Check(centerResult.Sent && centerResult.Method == WindowsActionMethod.ElementCenterClick && centerCalls == 1,
                "Sabitlenen ElementCenterClick mevcutsa doğrudan onu kullanmalı");

            var strictProvider = new WindowsActionProvider { AllowSoftPinFallback = false };
            strictProvider.Send[WindowsActionMethod.Select] = () => { };
            bool strictRejected = false;
            try { strictProvider.Execute(pinnedMissingInvoke, default); }
            catch (WindowsOperationException) { strictRejected = true; }
            Check(strictRejected, "AllowSoftPinFallback=false eski test kontratını korumalı");

            var withCenter = new[] { WindowsActionMethod.Invoke, WindowsActionMethod.Expand, WindowsActionMethod.ElementCenterClick };
            Check(WindowsCalibration.Candidates(WindowsExpectedEffect.Action, withCenter).Last() == WindowsActionMethod.ElementCenterClick,
                "Action aday listesinin sonunda ElementCenterClick olmalı");
            Check(WindowsCalibration.Candidates(WindowsExpectedEffect.Menu, withCenter).Last() == WindowsActionMethod.ElementCenterClick,
                "Menu aday listesinin sonunda ElementCenterClick olmalı");
            Check(!WindowsCalibration.Candidates(WindowsExpectedEffect.Action, new[] { WindowsActionMethod.Invoke }).Contains(WindowsActionMethod.ElementCenterClick),
                "Sunulmayan yöntemlerde ElementCenterClick listeye eklenmemeli");

            // Dynamic web button (e.g. Spotify '+'): Expand-pinned step falls back to Invoke/ElementCenterClick when Expand is absent
            var expandFallbackProvider = new WindowsActionProvider { AllowSoftPinFallback = true };
            bool invokedFallback = false;
            expandFallbackProvider.Send[WindowsActionMethod.Invoke] = () => invokedFallback = true;
            expandFallbackProvider.Send[WindowsActionMethod.ElementCenterClick] = () => { };
            var pinnedExpand = new WindowsMacroStep(WindowsStepKind.Expand, new WindowsElementSelector("", "", "", "", ""), "") { Method = WindowsActionMethod.Expand };
            var expandFallbackRes = expandFallbackProvider.Execute(pinnedExpand, default);
            Check(invokedFallback && expandFallbackRes.Method == WindowsActionMethod.Invoke,
                "AllowSoftPinFallback=true iken Expand yoksa Invoke yöntemine düşülmeli");
        });
        Case("faz_s4_interactive_run_method_cycling_and_confirm_persistence", () => {
            string dir = Path.Combine(Path.GetTempPath(), "ct_faz_s4_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                var fakeDriver = new FazS4FakeDriver();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => fakeDriver, () => false);

                var seed = WindowsVerification.Plan(WindowsStepKind.InvokeElement);
                seed.Id = "faz-s4-seed";
                seed.Name = "S4 Öğrenme Testi";
                seed.Steps[0] = seed.Steps[0] with
                {
                    AvailableActions = new() { WindowsStepKind.InvokeElement }
                };
                service.Save(seed);

                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new MacroEditorAdapter(() => service, () => store, (_, _) => { });

                var savedDef = service.FindDefinition("faz-s4-seed")!;
                var normalRun = service.RunAsync(savedDef).GetAwaiter().GetResult();
                Check(normalRun.Status == WindowsRunStatus.Cancelled, $"canRun=false iken normal RunAsync iptal edilmeli (gelen={normalRun.Status})");

                var interactiveRun = service.RunInteractiveAsync(savedDef).GetAwaiter().GetResult();
                Check(interactiveRun.Status == WindowsRunStatus.Verified, $"RunInteractiveAsync başarılı olmalı (gelen={interactiveRun.Status}, {interactiveRun.Message})");
                fakeDriver.Executed.Clear();

                adapter.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>("""{"id":"faz-s4-seed"}""")).GetAwaiter().GetResult();

                var try1 = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft",
                    JsonSerializer.Deserialize<JsonElement>("""{"op":"applyStep","index":0}""")).GetAwaiter().GetResult());
                var step1 = try1.GetProperty("steps")[0];
                Check(fakeDriver.Executed.Count == 1
                    && fakeDriver.Executed[^1] == (WindowsStepKind.InvokeElement, WindowsActionMethod.Invoke),
                    "İlk deneme Invoke göndermeli");
                Check(step1.GetProperty("trial").GetProperty("usedMethod").GetString() == "Invoke"
                    && step1.GetProperty("trial").GetProperty("canTryNext").GetBoolean()
                    && step1.GetProperty("trial").GetProperty("canConfirm").GetBoolean(),
                    "İlk deneme sonrası trial durumu doğru olmalı");

                var try2 = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft",
                    JsonSerializer.Deserialize<JsonElement>("""{"op":"tryNextMethod","index":0}""")).GetAwaiter().GetResult());
                Check(fakeDriver.Executed.Count == 2
                    && fakeDriver.Executed[^1] == (WindowsStepKind.Expand, WindowsActionMethod.Expand),
                    "İkinci deneme Expand göndermeli");
                Check(try2.GetProperty("steps")[0].GetProperty("trial").GetProperty("usedMethod").GetString() == "Expand",
                    "İkinci deneme trial.usedMethod Expand olmalı");

                var try3 = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft",
                    JsonSerializer.Deserialize<JsonElement>("""{"op":"tryNextMethod","index":0}""")).GetAwaiter().GetResult());
                Check(fakeDriver.Executed.Count == 3
                    && fakeDriver.Executed[^1] == (WindowsStepKind.InvokeElement, WindowsActionMethod.ElementCenterClick),
                    "Üçüncü deneme ElementCenterClick göndermeli");
                Check(try3.GetProperty("steps")[0].GetProperty("trial").GetProperty("usedMethod").GetString() == "ElementCenterClick",
                    "Üçüncü deneme trial.usedMethod ElementCenterClick olmalı");

                var confirmed = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft",
                    JsonSerializer.Deserialize<JsonElement>("""{"op":"confirmStepMethod","index":0}""")).GetAwaiter().GetResult());
                var confStep = confirmed.GetProperty("steps")[0];
                Check(confStep.GetProperty("method").GetString() == "ElementCenterClick"
                    && confStep.GetProperty("calibration").GetString() == "Confirmed"
                    && !confirmed.GetProperty("dirty").GetBoolean(),
                    "confirmStepMethod mevcut makroda ElementCenterClick + Confirmed olarak hemen kaydetmeli");

                var persisted = service.FindDefinition("faz-s4-seed")!.Steps[0];
                Check(persisted.Method == WindowsActionMethod.ElementCenterClick
                    && persisted.Calibration == WindowsCalibrationState.Confirmed,
                    "Kalıcı windows.json kaydı Confirmed + ElementCenterClick içermeli");

                var reset = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft",
                    JsonSerializer.Deserialize<JsonElement>("""{"op":"resetStepMethod","index":0}""")).GetAwaiter().GetResult());
                var resetStep = reset.GetProperty("steps")[0];
                Check(resetStep.GetProperty("method").GetString() == "Auto"
                    && resetStep.GetProperty("calibration").GetString() == "None",
                    "resetStepMethod adımı Auto/None durumuna sıfırlamalı");
            }
            finally
            {
                if (!string.IsNullOrEmpty(prevSettings))
                {
                    AyarlarYoneticisi.Yapilandir(prevSettings);
                    AyarlarYoneticisi.Yukle();
                }
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("faz_s4_unnamed_web_leaf_promotes_to_identifiable_ancestor", () => {
            var doc = new FazS4UiNode("Document", false, false, null);
            var btn = new FazS4UiNode("Button", true, true, doc);
            var span = new FazS4UiNode("Group", false, false, btn);
            var leaf = new FazS4UiNode("Group", false, false, span);

            var promoted = WindowsAncestorPromotion.PromoteIdentifiable(
                leaf,
                n => n.Parent,
                n => n.Type,
                n => n.HasId,
                n => n.HasAction,
                _ => true,
                n => n.Type == "Document");
            Check(ReferenceEquals(promoted, btn), "İsimsiz web alt öğesi kimlikli/eylemli üst Button'a tırmanmalı");

            var onlyDoc = new FazS4UiNode("Document", true, false, null);
            var groupUnderDoc = new FazS4UiNode("Group", false, false, onlyDoc);
            var stuck = WindowsAncestorPromotion.PromoteIdentifiable(
                groupUnderDoc,
                n => n.Parent,
                n => n.Type,
                n => n.HasId,
                n => n.HasAction,
                _ => true,
                n => n.Type == "Document");
            Check(ReferenceEquals(stuck, groupUnderDoc), "Üstte yalnızca Document varsa leaf'te kalmalı");

            var namedGroup = new FazS4UiNode("Group", true, false, btn);
            var same = WindowsAncestorPromotion.PromoteIdentifiable(
                namedGroup,
                n => n.Parent,
                n => n.Type,
                n => n.HasId,
                n => n.HasAction,
                _ => true,
                n => n.Type == "Document");
            Check(ReferenceEquals(same, namedGroup), "Kimlikli öğe değiştirilmemeli");

            var namedPanel = new FazS4UiNode("Group", true, false, onlyDoc);
            var unnamedIconInPanel = new FazS4UiNode("Group", false, false, namedPanel);
            var stayedAtLeaf = WindowsAncestorPromotion.PromoteIdentifiable(
                unnamedIconInPanel,
                n => n.Parent,
                n => n.Type,
                n => n.HasId,
                n => n.HasAction,
                n => !ReferenceEquals(n, namedPanel), // Large 72x1000 panel rejected as out of scope
                n => n.Type == "Document");
            Check(ReferenceEquals(stayedAtLeaf, unnamedIconInPanel), "İsimsiz yaprak koca Group kapsayıcısına tırmanmamalı, en altta kalmalı");

            var smallGroupBtn = new FazS4UiNode("Group", true, false, namedPanel);
            var iconInGroupBtn = new FazS4UiNode("Group", false, false, smallGroupBtn);
            var promotedToSmallGroup = WindowsAncestorPromotion.PromoteIdentifiable(
                iconInGroupBtn,
                n => n.Parent,
                n => n.Type,
                n => n.HasId,
                n => n.HasAction,
                _ => true, // Small 48x48 Group button accepted within scope
                n => n.Type == "Document");
            Check(ReferenceEquals(promotedToSmallGroup, smallGroupBtn), "İsimsiz ikon küçük boyutlu isimli Group düğmesine (ör. Discord 48x48) tırmanabilmeli");

            var anchorPart = new WindowsSelectorPart("app-mount", "Group", "", "");
            var unnamedWebWithoutOrd = new WindowsElementSelector("", "", "Group", "", "")
            {
                Web = true,
                WebAnchors = new[] { anchorPart }
            };
            Check(WindowsRecording.IdentityError(unnamedWebWithoutOrd) != null, "Sırasız ve isimsiz web öğesi reddedilmeli");
            var unnamedWebWithOrd = unnamedWebWithoutOrd with { SiblingOrdinal = 2, FrameworkId = "Chrome", WebHost = "https://discord.com" };
            Check(WindowsRecording.IdentityError(unnamedWebWithOrd) == null, "Anlamlı çapalı ve SiblingOrdinal > 0 olan isimsiz web yaprağı kabul edilmeli");
            Check(WindowsScopedSearch.ElementQuery(unnamedWebWithOrd).ControlType == "Group", "Sıra numaralı isimsiz web öğesi ElementQuery'den geçebilmeli");
            Check(WindowsSelectorMatching.Element(unnamedWebWithOrd, unnamedWebWithOrd), "Aynı sıra numaralı isimsiz web yaprağı eşleşmeli");
            Check(!WindowsSelectorMatching.Element(unnamedWebWithOrd, unnamedWebWithOrd with { SiblingOrdinal = 3 }), "Farklı sıra numaralı isimsiz web yaprağı eşleşmemeli");

            Check(WindowsSelectorMatching.DynamicNameSuffixMatches("Direkt Mesajlar", "Direkt Mesajlar, 1 okunmamış"), "Virgüllü dinamik durum eki eşleşmeli");
            Check(WindowsSelectorMatching.DynamicNameSuffixMatches("Bildirimler", "Bildirimler (3)"), "Parantezli sayaç eki eşleşmeli");
            Check(!WindowsSelectorMatching.DynamicNameSuffixMatches("Kaydet", "Kaydetme"), "Farklı kelime kök devamı reddedilmeli");

            var expWebName = new WindowsElementSelector("", "", "Group", "", "Direkt Mesajlar") { Web = true, FrameworkId = "Chrome", WebHost = "https://discord.com" };
            var actWebUnread = expWebName with { Name = "Direkt Mesajlar, 1 okunmamış" };
            Check(!WindowsSelectorMatching.Element(expWebName, actWebUnread) && WindowsSelectorMatching.CoreElement(expWebName, actWebUnread),
                "Dinamik bildirim ekli web öğesi CoreElement hunisinden geçmeli");

            var queries = new List<WindowsScopedSearch.Query>();
            var fallbackFound = WindowsScopedSearch.Find(
                "root",
                expWebName,
                (s, q) => {
                    queries.Add(q);
                    if (q.ControlType == "Document") return new[] { "doc1" };
                    if (q.Name.Length > 0) return Array.Empty<string>();
                    return new[] { "el1" };
                },
                _ => "https://discord.com",
                default);
            Check(fallbackFound.Count == 1 && queries.Any(q => q.Name == "Direkt Mesajlar") && queries.Any(q => q.ControlType == "Group" && q.Name == ""),
                "Exact web araması 0 dönerse ControlType yedek sorgusu çalışmalı");
        });
        Case("faz_1_fast_uia3_prefilter_aria_context_and_chromium_fallback", () => {
            Check(FastUia3Scanner.TryGetControlTypeId("Button", out int btnId) && btnId == 50000, "Button ControlType ID 50000 olmalı");
            Check(FastUia3Scanner.TryGetControlTypeId("Group", out int grpId) && grpId == 50026, "Group ControlType ID 50026 olmalı");
            Check(FastUia3Scanner.ControlTypeName(50030) == "Document", "50030 Document dönmeli");

            var sel = new WindowsElementSelector("", "", "Group", "", "Direkt Mesajlar")
            {
                Web = true,
                FrameworkId = "Chrome",
                WebHost = "https://discord.com",
                AriaRole = "treeitem",
                HelpText = "Özel sohbetler",
                LandmarkType = 80002
            };
            var snapSame = new CachedUiaSnapshot(1234, 50026, "Group", "Direkt Mesajlar", "", "", "Chrome", new Rectangle(0, 0, 48, 48), false, "treeitem", "", "Özel sohbetler", "", 80002, "42.1");
            var snapUnread = snapSame with { Name = "Direkt Mesajlar, 3 okunmamış" };
            var snapOther = snapSame with { Name = "Sunucu Ayarları" };
            var snapWrongPid = snapSame with { ProcessId = 9999 };
            var snapInvalid = default(CachedUiaSnapshot);

            Check(FastUia3Scanner.PassesFastPrefilter(sel, 1234, in snapSame), "Tam eşleşen önbellek anlık görüntüsü geçmeli");
            Check(FastUia3Scanner.PassesFastPrefilter(sel, 1234, in snapUnread), "Dinamik bildirim ekli anlık görüntü geçmeli");
            Check(!FastUia3Scanner.PassesFastPrefilter(sel, 1234, in snapOther), "Farklı isimli anlık görüntü 0 IPC ile elenmeli");
            Check(!FastUia3Scanner.PassesFastPrefilter(sel, 1234, in snapWrongPid), "Farklı süreçteki anlık görüntü elenmeli");
            Check(FastUia3Scanner.PassesFastPrefilter(sel, 1234, in snapInvalid), "Eksik/okunamayan anlık görüntü sessizce elenmemeli");

            // ARIA / Landmark context tie-breaker
            var twinA = sel with { Name = "Direkt Mesajlar", HelpText = "Özel sohbetler", AriaRole = "treeitem" };
            var twinB = sel with { Name = "Direkt Mesajlar", HelpText = "Diğer", AriaRole = "group", LandmarkType = null };
            Check(WindowsSelectorMatching.ContextScore(sel, twinA) > WindowsSelectorMatching.ContextScore(sel, twinB),
                "ARIA Role / HelpText / Landmark bağlam skoru eşitlik bozmalı");

            // Backward-compatible JSON: omit empty ARIA fields
            var plainSel = new WindowsElementSelector("1.2", "", "Button", "", "Tamam");
            string plainJson = System.Text.Json.JsonSerializer.Serialize(plainSel);
            Check(!plainJson.Contains("AriaRole", StringComparison.Ordinal) && !plainJson.Contains("LandmarkType", StringComparison.Ordinal),
                "Boş ARIA alanları mevcut JSON biçimini değiştirmemeli");

            // On an occluded Chromium window with empty RenderChildren, fallbackDocumentWake must run
            bool fallbackCalled = false;
            int docReads = 0;
            ChromiumAccessibility.Wake((IntPtr)1, "Chrome_WidgetWin_1", new FakeEmptyChromiumNative(),
                _ => ++docReads == 1 ? 0 : 1,
                CancellationToken.None, budgetMs: 250,
                fallbackDocumentWake: _ => { fallbackCalled = true; return true; });
            Check(fallbackCalled, "RenderChildren boşken fallbackDocumentWake çağrılmalı");
        });
        Case("faz_2_hit_test_iou_retargeter_and_dwell_debounce", () => {
            var a = new Rectangle(10, 10, 48, 48);
            var b = new Rectangle(12, 12, 46, 46);
            var bigSidebar = new Rectangle(0, 0, 72, 1000);
            Check(Math.Abs(HitTestIouRetargeter.ComputeIoU(a, a) - 1.0) < 1e-6, "Özdeş dikdörtgen IoU 1.0 olmalı");
            Check(HitTestIouRetargeter.ComputeIoU(a, b) > 0.80, "Sıkı örtüşen dikdörtgenler IoU >= 0.80 olmalı");
            Check(HitTestIouRetargeter.ComputeIoU(a, new Rectangle(500, 500, 20, 20)) == 0, "Ayrık dikdörtgenler IoU 0 olmalı");
            Check(HitTestIouRetargeter.IsTightParentWrap(a, new Rectangle(8, 8, 56, 56)), "Küçük kapsayan ata kabul edilmeli");
            Check(!HitTestIouRetargeter.IsTightParentWrap(a, bigSidebar), "72x1000 kenar çubuğu sıkı ata sayılmamalı");

            var namelessGroup = new CachedUiaSnapshot(100, 50026, "Group", "", "radix-_r_1", "", "Chrome", a, false, "generic", "", "", "", 0, "1.1");
            var ariaButton = namelessGroup with { AriaRole = "button" };
            var helpTextGroup = namelessGroup with { HelpText = "Sunucu ekle" };
            Check(!HitTestIouRetargeter.HasDurableIdentity(in namelessGroup), "İsimsiz ve kararsız kimlikli Group kalıcı kimlik sayılmamalı");
            Check(HitTestIouRetargeter.HasDurableIdentity(in ariaButton), "AriaRole=button kalıcı kimlik sayılmalı");
            Check(HitTestIouRetargeter.HasDurableIdentity(in helpTextGroup), "HelpText kalıcı kimlik sayılmalı");

            var overlayPane = new CachedUiaSnapshot(100, 50033, "Pane", "", "", "View", "Chrome", new Rectangle(0, 0, 1920, 1200), false, "", "", "", "", 0, "1.2");
            var smallPane = overlayPane with { Bounds = new Rectangle(0, 0, 40, 40) };
            Check(HitTestIouRetargeter.IsOpaqueOverlayCandidate(in overlayPane, 0), "1920x1200 boş Pane şeffaf örtü adayı olmalı");
            Check(!HitTestIouRetargeter.IsOpaqueOverlayCandidate(in smallPane, 0), "40x40 küçük Pane örtü adayı olmamalı");
            Check(!HitTestIouRetargeter.IsOpaqueOverlayCandidate(in overlayPane, 1), "Çocuklu Pane örtü adayı olmamalı");

            var docCandidates = new List<CachedUiaSnapshot>
            {
                new(100, 50026, "Group", "Üst çubuk", "", "", "Chrome", new Rectangle(0, 0, 1920, 64), false, "", "", "", "", 0, "1.10"),
                new(100, 50000, "Button", "Ana sayfa", "", "", "Chrome", new Rectangle(684, 7, 51, 51), false, "button", "", "", "", 0, "1.11"),
                new(100, 50020, "Text", "Ana sayfa", "", "", "Chrome", new Rectangle(684, 7, 51, 51), false, "", "", "", "", 0, "1.12"),
                new(100, 50000, "Button", "Gizli", "", "", "Chrome", new Rectangle(684, 7, 20, 20), true, "button", "", "", "", 0, "1.13"),
                new(100, 50000, "Button", "Uzak", "", "", "Chrome", new Rectangle(100, 100, 20, 20), false, "button", "", "", "", 0, "1.14")
            };
            Check(HitTestIouRetargeter.SelectBestDocumentHit(docCandidates, new Point(709, 32), 100) == 1,
                "Belge delme aynı boyutlu Text ve kapsayan Group yerine Button seçmeli");
            Check(HitTestIouRetargeter.SelectBestDocumentHit(docCandidates, new Point(1500, 500), 100) == -1,
                "Noktayı içermeyen adaylarda -1 dönmeli");

            var dwell = new TwoTickDwellGate();
            int queries = 0;
            for (int x = 0; x < 50; x++)
                if (dwell.ShouldQuery(new Point(x, 100), (IntPtr)10)) queries++;
            Check(queries == 0, "Hareket halindeki imleçte 0 UIA sorgusu atılmalı");
            Check(dwell.ShouldQuery(new Point(49, 100), (IntPtr)10), "Aynı noktada 2. tikte 1 sorguya izin verilmeli");
            for (int t = 0; t < 10; t++)
                Check(!dwell.ShouldQuery(new Point(49, 100), (IntPtr)10), "Aynı noktada durağan kalırken tekrar sorgu atılmamalı");
            Check(dwell.ShouldQuery(new Point(49, 100), (IntPtr)20), "Aynı noktada pencere değişince yeni sorguya izin verilmeli");
            dwell.Reset();
            Check(!dwell.ShouldQuery(new Point(49, 100), (IntPtr)20), "Reset sonrası ilk tik yeniden beklemeli");
            Check(dwell.ShouldQuery(new Point(49, 100), (IntPtr)20), "Reset sonrası 2. tik tekrar tetiklenmeli");
        });
        Case("faz_3_unified_target_corner_masked_ncc_and_badge_immunity", () => {
            // Synthetic Discord sidebar with 3 distinct 48x48 server icons
            using var cleanBmp = new Bitmap(120, 260, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(cleanBmp))
            {
                g.Clear(Color.FromArgb(30, 31, 34));
                // Server 1 (y=20): blue circle + horizontal bar
                using (var b1 = new SolidBrush(Color.FromArgb(88, 101, 242))) g.FillEllipse(b1, 16, 20, 48, 48);
                using (var w = new SolidBrush(Color.White)) g.FillRectangle(w, 24, 40, 32, 8);
                // Server 2 (y=96): green circle + vertical bar + diagonal cross
                using (var b2 = new SolidBrush(Color.FromArgb(35, 165, 90))) g.FillEllipse(b2, 16, 96, 48, 48);
                using (var w = new SolidBrush(Color.White)) { g.FillRectangle(w, 36, 104, 8, 32); g.FillRectangle(w, 24, 114, 14, 12); }
                // Server 3 (y=172): orange circle + inner square
                using (var b3 = new SolidBrush(Color.FromArgb(240, 178, 50))) g.FillEllipse(b3, 16, 172, 48, 48);
                using (var w = new SolidBrush(Color.White)) g.FillRectangle(w, 30, 186, 20, 20);
            }
            var cleanFrame = CapturedFrame.FromBitmap(cleanBmp, new Rectangle(100, 100, 120, 260), 1.0f, "Test");
            var targetBounds = new Rectangle(116, 196, 48, 48);
            var containerBounds = new Rectangle(100, 100, 80, 260);
            var built = UnifiedTargetRouter.TryBuildMicroTemplate(cleanFrame, targetBounds, new Point(140, 220), containerBounds, "Sunucu 2");
            Check(built != null && built.Value.Template.Matching.IgnoreBadgeCorners, "Mikro-şablon IgnoreBadgeCorners=true ile üretilmeli");

            var packet = new UnifiedTargetPacket
            {
                Mode = UnifiedTargetMode.ContainerScopedVisual,
                VisualMicroTemplate = built!.Value.Template,
                TemplatePngBytes = built.Value.PngBytes
            };
            var mod2Sel = new WindowsElementSelector("", "", "Group", "", "") { Web = true, UnifiedTarget = packet };
            Check(WindowsRecording.IdentityError(mod2Sel) == null, "Mod 2 hibrit görsel paketli isimsiz Group kayda kabul edilmeli");

            // Draw a bright red "99+" badge on Server 2's bottom-right corner
            using var badgedBmp = (Bitmap)cleanBmp.Clone();
            using (var g = Graphics.FromImage(badgedBmp))
            {
                using var red = new SolidBrush(Color.FromArgb(242, 63, 66));
                g.FillEllipse(red, 44, 126, 22, 18);
                using var white = new SolidBrush(Color.White);
                g.FillRectangle(white, 49, 132, 12, 6);
            }
            var badgedFrame = CapturedFrame.FromBitmap(badgedBmp, new Rectangle(100, 100, 120, 260), 1.0f, "Test");
            var hit = UnifiedTargetRouter.TryFindVisualTarget(badgedFrame, packet, containerBounds, CancellationToken.None);
            Check(hit.Found, "Kırmızı rozet bindiğinde Köşe-Maskeli NCC hedefi bulabilmeli: " + hit.Reason);
            Check(Math.Abs(hit.ClickPoint.Y - 220) <= 6 && Math.Abs(hit.ClickPoint.X - 140) <= 6,
                $"Rozetli hedef doğru sunucuya (140,220) tıklamalı, gelen=({hit.ClickPoint.X},{hit.ClickPoint.Y})");
            Check(hit.Score >= 0.90, $"Köşe-Maskeli NCC skoru yüksek olmalı (gelen={hit.Score:F3})");

            // Self-healing signature list caps at 4 entries and deduplicates
            var healed = packet;
            for (int i = 0; i < 6; i++)
                healed = UnifiedTargetRouter.RecordSelfHealedSignature(healed, new WindowsElementSelector("", "", "Button", "", "Durum-" + i));
            healed = UnifiedTargetRouter.RecordSelfHealedSignature(healed, new WindowsElementSelector("", "", "Button", "", "Durum-5"));
            Check(healed.AlternateUiaSignatures.Count == UnifiedTargetRouter.MaxAlternateSignatures, "Self-healing imza listesi 4 ile sınırlı olmalı");

            var plainSel = new WindowsElementSelector("1.1", "", "Button", "", "Tamam");
            Check(!System.Text.Json.JsonSerializer.Serialize(plainSel).Contains("UnifiedTarget", StringComparison.Ordinal),
                "UnifiedTarget boşken mevcut JSON şeması değişmemeli");
        });
        Case("faz_4_hybrid_hid_frame_assembler_and_contact_quarantine", () => {
            var asm = new HybridFrameAssembler();
            var dev = (IntPtr)42;
            var part1 = new List<TouchpadContact>
            {
                new TouchpadContact(0, new PointF2D(100, 100, 0), true, true),
                new TouchpadContact(1, new PointF2D(200, 100, 1), true, true)
            };
            var part2 = new List<TouchpadContact>
            {
                new TouchpadContact(2, new PointF2D(300, 100, 2), true, true),
                new TouchpadContact(3, new PointF2D(400, 100, 3), true, true)
            };

            Check(asm.TryAccumulate(dev, part1, contactCount: 4, slotCount: 2, scanTime: 5000, false, false, false, out var f1, out string e1)
                && !f1.IsCompleteFrame && e1.Length == 0 && asm.IsPending,
                "İlk hibrit rapor (count=4, slots=2) bekleme moduna geçmeli");
            Check(asm.TryAccumulate(dev, part2, contactCount: 0, slotCount: 2, scanTime: 5000, false, false, false, out var f2, out string e2)
                && f2.IsCompleteFrame && f2.ContactCount == 4 && f2.Contacts.Count == 4 && !asm.IsPending,
                "Aynı ScanTime ile gelen devam raporu 4 temaslı tam çerçeve yayınlamalı");

            // A new ScanTime must cleanly reset any partial frame
            Check(asm.TryAccumulate(dev, part1, contactCount: 4, slotCount: 2, scanTime: 6000, false, false, false, out _, out _), "Yeni ScanTime hibrit çerçeve başlatılabilmeli");
            Check(asm.TryAccumulate(dev, part2, contactCount: 0, slotCount: 2, scanTime: 6100, false, false, false, out var fStale, out _)
                && !fStale.IsCompleteFrame && !asm.IsPending,
                "Farklı ScanTime devam raporu yarım çerçeveyi sıfırlamalı");

            // 24 ms contact quarantine
            var q = new TouchpadContactQuarantine(24);
            q.BeginFrame(); Check(q.ObserveAndIsQuarantined(7, 1000), "t=0 ms yeni parmak karantinada olmalı"); q.EndFrame();
            q.BeginFrame(); Check(q.ObserveAndIsQuarantined(7, 1016), "t=16 ms parmak hâlâ karantinada olmalı"); q.EndFrame();
            q.BeginFrame(); Check(!q.ObserveAndIsQuarantined(7, 1024), "t=24 ms parmak karantinadan çıkmalı"); q.EndFrame();
            q.BeginFrame(); q.EndFrame(); // Finger lifted
            q.BeginFrame(); Check(q.ObserveAndIsQuarantined(7, 1050), "Kalkıp yeniden inen parmak tekrar karantinaya girmeli"); q.EndFrame();
        });
        Case("faz_5_vk_d8_modifier_cleanse_layout", () => {
            var cleanse = AltGrWindowPicker.BuildModifierCleanseVkD8();
            Check(cleanse.Type == 1 && cleanse.U.Ki.Vk == 0xD8 && cleanse.U.Ki.Flags == 0x0002,
                "VK 0xD8 modifiye temizliği INPUT_KEYBOARD + KEYEVENTF_KEYUP olmalı");
            Check(Marshal.SizeOf<AltGrWindowPicker.ModifierCleanseInput>() == (IntPtr.Size == 8 ? 40 : 28),
                "SendInput INPUT yapı boyutu Win32 ABI ile tam eşleşmeli");
        });
        Case("faz_5_unified_visual_diagnostics_and_blank_frame_detection", () => {
            var blackBytes = new byte[64 * 64 * 4];
            var blackFrame = new CapturedFrame(64, 64, new Rectangle(0, 0, 64, 64), 1.25f, blackBytes, "Test.Black");
            var blackStats = UnifiedTargetRouter.ComputeFrameLumaStats(blackFrame);
            Check(blackStats.IsBlank && blackStats.MeanLuma == 0 && blackStats.StdDev == 0,
                "Tam siyah kare IsBlank=true, MeanLuma=0 olarak tespit edilmeli");

            var litBytes = new byte[64 * 64 * 4];
            for (int i = 0; i < litBytes.Length; i += 4)
            {
                byte v = (byte)((i / 4) % 2 == 0 ? 40 : 200);
                litBytes[i] = v; litBytes[i + 1] = v; litBytes[i + 2] = v; litBytes[i + 3] = 255;
            }
            var litFrame = new CapturedFrame(64, 64, new Rectangle(0, 0, 64, 64), 1.25f, litBytes, "Test.Lit");
            var litStats = UnifiedTargetRouter.ComputeFrameLumaStats(litFrame);
            Check(!litStats.IsBlank && litStats.MeanLuma > 50 && litStats.StdDev > 10,
                "Kontrastlı kare IsBlank=false ve yüksek StdDev dönmeli");

            var built = UnifiedTargetRouter.TryBuildMicroTemplate(litFrame, new Rectangle(16, 16, 32, 32), new Point(32, 32), null, "Diag");
            Check(built != null, "Kontrastlı kareden mikro-şablon üretilmeli");
            var packet = new UnifiedTargetPacket
            {
                Mode = UnifiedTargetMode.ContainerScopedVisual,
                VisualMicroTemplate = built!.Value.Template,
                TemplatePngBytes = built.Value.PngBytes
            };
            var miss = UnifiedTargetRouter.TryFindVisualTarget(blackFrame, packet, null, CancellationToken.None, dumpOnFailure: false);
            Check(!miss.Found && miss.Diag.HasValue && miss.Diag.Value.FrameBlank && miss.Diag.Value.DebugDumpDir == null,
                "Siyah karede başarısız eşleşme FrameBlank=true teşhisi dönmeli ve dumpOnFailure=false iken diske yazmamalı");
        });
        Case("dilim_t1_media_session_scoring_app_matcher_and_safe_ducking", () => {
            // 1. KnownMediaAppMatcher: Store + Win32 Spotify, YouTube Music PWA
            Check(KnownMediaAppMatcher.MatchesGsmtcApp("spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"), "Spotify Store AUMID eşleşmeli");
            Check(KnownMediaAppMatcher.MatchesGsmtcApp("spotify", "Spotify.exe"), "Spotify Win32 eşleşmeli");
            Check(KnownMediaAppMatcher.MatchesGsmtcApp("ytmusic_pwa", "Chrome._crx_cinhimbnkkae"), "YouTube Music PWA eşleşmeli");
            Check(KnownMediaAppMatcher.ResolveCoreAudioProcessNames("ytmusic_pwa").Contains("chrome"), "YT Music PWA CoreAudio chrome sürecine çözülmeli");

            // MediaSessionResolver scoring: playing Spotify beats an arbitrary Chrome video
            int spotifyPlaying = MediaSessionResolver.ScoreSession("Spotify.exe", isPlaying: true, isMusicType: true, isMru: false);
            int chromeVideo = MediaSessionResolver.ScoreSession("chrome.exe", isPlaying: true, isMusicType: false, isMru: false);
            int pausedMruSpotify = MediaSessionResolver.ScoreSession("Spotify.exe", isPlaying: false, isMusicType: true, isMru: true);
            int pausedChrome = MediaSessionResolver.ScoreSession("chrome.exe", isPlaying: false, isMusicType: false, isMru: false);
            Check(spotifyPlaying > chromeVideo, "Çalan müzik (Spotify) rastgele tarayıcı videosundan yüksek puan almalı");
            Check(pausedMruSpotify > pausedChrome, "Duraklatılmış MRU müzik oturumu rastgele duraklatılmış sekmeden yüksek puan almalı");

            // ComputeSeekTarget adds elapsed LastUpdatedTime and clamps to [Start, End]
            var t0 = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
            var seekPos = MediaSessionResolver.ComputeSeekTarget(
                TimeSpan.FromSeconds(30), TimeSpan.Zero, TimeSpan.FromSeconds(180),
                t0, t0.AddSeconds(20), isPlaying: true, TimeSpan.FromSeconds(10));
            Check(Math.Abs(seekPos.TotalSeconds - 60.0) < 0.01, $"Oynarken 30+20+10 = 60 sn olmalı (gelen={seekPos.TotalSeconds})");
            var clamped = MediaSessionResolver.ComputeSeekTarget(
                TimeSpan.FromSeconds(175), TimeSpan.Zero, TimeSpan.FromSeconds(180),
                t0, t0, isPlaying: false, TimeSpan.FromSeconds(20));
            Check(Math.Abs(clamped.TotalSeconds - 180.0) < 0.01, "Sarma üst sınıra (180 sn) kırpılmalı");

            // SafeAudioDuckingStore: revert only if the user did not manually change volume
            var duck = new SafeAudioDuckingStore();
            duck.SaveDuck("spotify", originalVolume: 0.80f, targetDuckVolume: 0.15f);
            Check(duck.IsDucked("spotify"), "Duck durumu kaydedilmeli");
            var r1 = duck.DecideRestore("spotify", currentVolume: 0.15f);
            Check(r1.ShouldRestore && Math.Abs(r1.VolumeToSet - 0.80f) < 0.001f && !r1.ClearedManualOverride,
                "Değişmemiş duck sesi orijinal %80 seviyesine geri alınmalı");

            duck.SaveDuck("spotify", originalVolume: 0.85f, targetDuckVolume: 0.15f);
            var r2 = duck.DecideRestore("spotify", currentVolume: 0.45f);
            Check(!r2.ShouldRestore && r2.ClearedManualOverride && !duck.IsDucked("spotify"),
                "Kullanıcı sesi elle %45 yaptıysa geri yüklemede %85 patlatılmamalı, sadece duck temizlenmeli");

            // BlueprintMediaProvider exposes 5 commands without collisions
            var bp = new BlueprintMediaProvider();
            Check(bp.Commands.Count == 5, "BlueprintMediaProvider 5 komut sunmalı");
            Check(!bp.Commands.Select(c => c.Id).Intersect(new MediaSystemProvider().Commands.Select(c => c.Id)).Any(),
                "BlueprintMediaProvider komutları MediaSystemProvider ile çakışmamalı");
        });
        Case("dilim_t2_blueprint_catalog_compiler_and_adapter_install_uninstall", () => {
            // All 23 blueprints must compile as valid System macros
            Check(BlueprintCatalog.Packs.Count == 3 && BlueprintCatalog.Blueprints.Count == 23,
                $"3 paket / 23 taslak bekleniyor (gelen={BlueprintCatalog.Packs.Count}/{BlueprintCatalog.Blueprints.Count})");
            foreach (var bp in BlueprintCatalog.Blueprints)
            {
                var compiled = BlueprintCatalog.CompileAutomation(bp);
                Check(bp.RecommendedTrigger.ToTriggerRef().IsValid, $"{bp.Id} önerilen tetikleyici geçerli olmalı");
                Check(compiled.Target.Technology == AutomationTechnology.System, $"{bp.Id} System teknolojisinde derlenmeli");
                Check(compiled.Steps.Count >= 1, $"{bp.Id} en az 1 adım içermeli");
                foreach (var st in compiled.Steps)
                    Check(SystemCommandCall.TryParse(st.Text, out var call, out _) && !string.IsNullOrWhiteSpace(call.Id),
                        $"{bp.Id} adımı geçerli SystemCommand JSON olmalı");
                if (!bp.StealsFocus)
                    Check(compiled.ExecutionPolicy == ExecutionPolicy.ForegroundForbidden, $"{bp.Id} ForegroundForbidden olmalı");
            }

            // Conflicting trigger picks an unused alternative trigger
            var occupiedTrigger = TriggerRef.Corner(4);
            var fakeBindings = new List<BindingDefinition>
            {
                new()
                {
                    Id = "b-occupied",
                    TriggerRef = occupiedTrigger,
                    MacroId = "m1",
                    ContextCondition = new ContextCondition(ContextKind.Global),
                    Enabled = true
                }
            };
            var alt = BlueprintCatalog.FindAlternativeFreeTrigger(occupiedTrigger, fakeBindings);
            Check(alt != null && alt != occupiedTrigger, "Dolu tetikleyici için farklı alternatif bulunmalı");

            // Isolated BlueprintAdapter flow: list -> install -> conflict alternative -> uninstallPack
            string dir = Path.Combine(Path.GetTempPath(), "ct-blueprint-t2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new BlueprintAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);

                var list1 = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.list", null).GetAwaiter().GetResult());
                Check(list1.GetProperty("packs").GetArrayLength() == 3 && list1.GetProperty("blueprints").GetArrayLength() == 23,
                    "blueprint.list 3 paket ve 23 taslak dönmeli");

                var inst1 = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.install",
                    JsonSerializer.Deserialize<JsonElement>("""{"blueprintId":"music.duck_toggle","params":{"app":"spotify","level":"20","showHud":"false"}}""")).GetAwaiter().GetResult());
                Check(!inst1.GetProperty("skipped").GetBoolean() && inst1.GetProperty("installedMacroId").GetString() == "bp-music-duck_toggle",
                    "music.duck_toggle kurulmalı");
                Check(service.AutomationDefinitions.Any(a => a.Id == "bp-music-duck_toggle" && a.Target.Technology == AutomationTechnology.System),
                    "Derlenen taslak System deposuna kaydedilmeli");

                // Installing a second blueprint on an occupied trigger in alternative mode picks a different trigger
                var inst2 = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.install",
                    JsonSerializer.Deserialize<JsonElement>("""{"blueprintId":"music.play_pause","conflictMode":"alternative","trigger":{"kind":"RegionTap","region":1,"count":2}}""")).GetAwaiter().GetResult());
                Check(!inst2.GetProperty("skipped").GetBoolean(), "Çakışan tetikleyici alternative moduyla kurulmalı");
                Check(inst2.GetProperty("triggerLabel").GetString() != inst1.GetProperty("triggerLabel").GetString(),
                    "Alternative modu çakışmayan başka tetikleyici atamalı");

                // Pack install (6 non-optional music blueprints)
                var packRes = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.installPack",
                    JsonSerializer.Deserialize<JsonElement>("""{"packId":"pack.background_music","conflictMode":"alternative"}""")).GetAwaiter().GetResult());
                Check(packRes.GetProperty("installedCount").GetInt32() == 6,
                    $"Müzik paketi 6 çekirdek taslağı kurmalı (gelen={packRes.GetProperty("installedCount").GetInt32()})");

                // Uninstall pack
                var uninstPack = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.uninstallPack",
                    JsonSerializer.Deserialize<JsonElement>("""{"packId":"pack.background_music"}""")).GetAwaiter().GetResult());
                Check(uninstPack.GetProperty("removedCount").GetInt32() >= 6, "uninstallPack tüm kurulu müzik taslaklarını kaldırmalı");
                Check(!service.AutomationDefinitions.Any(a => a.Id == "bp-music-duck_toggle"),
                    "Kaldırılan taslak makroları System deposundan silinmeli");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("subwave_1b_blueprints_validation_click_skip_and_param_preservation", () => {
            try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { }
            try { SystemCommandRegistry.Register(new OsSystemProvider()); } catch (InvalidOperationException) { }
            try { SystemCommandRegistry.Register(new BlueprintMediaProvider()); } catch (InvalidOperationException) { }
            try { SystemCommandRegistry.Register(new ContextActionProvider(_ => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "ok")))); } catch (InvalidOperationException) { }

            // All 23 blueprints compile, pass SystemCommandRegistry.Validate, AutomationMacroStore.Validate, IsReady, and preserve trigger kind.
            foreach (var bp in BlueprintCatalog.Blueprints)
            {
                var compiled = BlueprintCatalog.CompileAutomation(bp);
                AutomationMacroStore.Validate(compiled);
                Check(compiled.IsReady, $"Blueprint '{bp.Id}' must be IsReady after compile.");
                foreach (var st in compiled.Steps)
                {
                    Check(SystemCommandCall.TryParse(st.Text, out var call, out var parseErr), $"Blueprint '{bp.Id}' parse failed: {parseErr}");
                    string? vErr = SystemCommandRegistry.Validate(call);
                    Check(vErr == null, $"Blueprint '{bp.Id}' command '{call.Id}' failed validation: {vErr}");
                    if (string.Equals(call.Id, "overlay.show", StringComparison.OrdinalIgnoreCase) && call.Args.TryGetValue("size", out var sz))
                        Check(MacroBlock5B.OverlaySizes.Contains(sz, StringComparer.OrdinalIgnoreCase), $"Blueprint '{bp.Id}' emitted invalid overlay size '{sz}'.");
                }
                var trig = bp.RecommendedTrigger.ToTriggerRef();
                Check(trig.Kind == bp.RecommendedTrigger.Kind, $"Blueprint '{bp.Id}' trigger kind mismatch: expected {bp.RecommendedTrigger.Kind}, got {trig.Kind}.");
            }

            // RegionClick maps to Click(6, Left), not Tap; unsupported kind throws NotSupportedException.
            var ctxBp = BlueprintCatalog.FindBlueprint("win.custom_context_menu")!;
            var ctxTrig = ctxBp.RecommendedTrigger.ToTriggerRef();
            Check(ctxTrig == TriggerRef.Click(6, RegionButton.Left) && ctxTrig != TriggerRef.Tap(6, 1), "Custom context menu must map to physical RegionClick(6, Left).");
            bool threwUnsupported = false;
            try
            {
                new BlueprintTriggerPreset(TriggerKind.Gesture, 0, 0, default, 0, "Invalid").ToTriggerRef();
            }
            catch (NotSupportedException) { threwUnsupported = true; }
            Check(threwUnsupported, "Unsupported BlueprintTriggerPreset kind must throw NotSupportedException.");

            // Legacy overlay.show size='orta' validates compatibly; invalid size='devasa' rejected; custom 'çok büyük' preserved.
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("overlay.show", new() { ["text"] = "Hi", ["seconds"] = "2", ["size"] = "orta", ["position"] = "alt" })) == null,
                "Legacy overlay.show size='orta' must be accepted compatibly.");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("overlay.show", new() { ["text"] = "Hi", ["seconds"] = "2", ["size"] = "devasa", ["position"] = "alt" })) != null,
                "Invalid overlay.show size='devasa' must still be rejected.");
            Check(MacroBlock5B.NormalizeOverlaySize("çok büyük") == "çok büyük", "Custom overlay size 'çok büyük' must be preserved.");

            // Skip leaves .system.json untouched; reinstall without overrides keeps custom params; manual edits are not overwritten.
            string dir = Path.Combine(Path.GetTempPath(), "ct-1b-bp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new BlueprintAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);

                adapter.HandleAsync("blueprint.install", JsonSerializer.Deserialize<JsonElement>(
                    """{"blueprintId":"music.duck_toggle","params":{"app":"spotify","level":"25","showHud":"false"},"trigger":{"kind":"RegionTap","region":1,"count":2}}""")).GetAwaiter().GetResult();

                // Verify blueprint.list reports saved currentParams.
                var listJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.list", null).GetAwaiter().GetResult());
                var duckDto = listJson.GetProperty("blueprints").EnumerateArray().First(e => e.GetProperty("id").GetString() == "music.duck_toggle");
                Check(duckDto.GetProperty("currentParams").GetProperty("app").GetString() == "spotify"
                    && duckDto.GetProperty("currentParams").GetProperty("level").GetString() == "25"
                    && duckDto.GetProperty("currentParams").GetProperty("showHud").GetString() == "false"
                    && !duckDto.GetProperty("hasManualEdits").GetBoolean(),
                    "blueprint.list must expose extracted currentParams for music.duck_toggle.");

                // Re-install pack without overrides must preserve custom duck_toggle params.
                adapter.HandleAsync("blueprint.installPack", JsonSerializer.Deserialize<JsonElement>(
                    """{"packId":"pack.background_music","conflictMode":"alternative"}""")).GetAwaiter().GetResult();
                var savedDuck = service.AutomationDefinitions.Single(a => a.Id == "bp-music-duck_toggle");
                Check(savedDuck.Steps.Count == 1 && savedDuck.Steps[0].Text.Contains("\"level\":\"25\"") && savedDuck.Steps[0].Text.Contains("\"app\":\"spotify\""),
                    "Re-installing pack without overrides must preserve customized blueprint parameters.");

                // conflictMode='skip' on an occupied trigger must not modify .system.json bytes.
                string systemJsonPath = settingsPath + ".system.json";
                byte[] beforeSkip = File.ReadAllBytes(systemJsonPath);
                var skipRes = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.install", JsonSerializer.Deserialize<JsonElement>(
                    """{"blueprintId":"win.touchpad_wake","conflictMode":"skip","trigger":{"kind":"RegionTap","region":1,"count":2}}""")).GetAwaiter().GetResult());
                Check(skipRes.GetProperty("skipped").GetBoolean(), "Conflicting skip install must return skipped=true.");
                Check(beforeSkip.SequenceEqual(File.ReadAllBytes(systemJsonPath)), "Skipped blueprint install must not write to .system.json.");
                Check(!service.AutomationDefinitions.Any(a => a.Id == "bp-win-touchpad_wake"), "Skipped blueprint must not be created in store.");

                // Manual edit on a saved blueprint must not be silently overwritten on reinstall.
                var edited = AutomationMapping.Copy(savedDuck);
                edited.Steps.Add(new AutomationStep(WindowsStepKind.SystemCommand, null,
                    new SystemCommandCall("overlay.show", new() { ["text"] = "Custom Note", ["seconds"] = "1", ["size"] = "küçük", ["position"] = "alt" }).ToJson())
                { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } });
                service.Save(edited);
                var listAfterEdit = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.list", null).GetAwaiter().GetResult());
                var duckAfterEdit = listAfterEdit.GetProperty("blueprints").EnumerateArray().First(e => e.GetProperty("id").GetString() == "music.duck_toggle");
                Check(duckAfterEdit.GetProperty("hasManualEdits").GetBoolean(), "Manually edited blueprint must set hasManualEdits=true.");
                adapter.HandleAsync("blueprint.install", JsonSerializer.Deserialize<JsonElement>(
                    """{"blueprintId":"music.duck_toggle","params":{"app":"vlc","level":"10"},"trigger":{"kind":"RegionTap","region":1,"count":2}}""")).GetAwaiter().GetResult();
                var preserved = service.AutomationDefinitions.Single(a => a.Id == "bp-music-duck_toggle");
                Check(preserved.Steps.Count == 2 && preserved.Steps[1].Text.Contains("Custom Note"),
                    "Manually edited blueprint steps must not be silently overwritten.");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("subwave_1c_draft_scope_preservation_and_tech_migration", () => {
            try { SystemCommandRegistry.Register(new MediaSystemProvider()); } catch (InvalidOperationException) { }
            string dir = Path.Combine(Path.GetTempPath(), "ct-1c-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);

                // Seed two System macros with distinct IDs; second one will share the renamed display name later.
                var macroA = new AutomationMacroDefinition
                {
                    Id = "m-scope", Name = "Scope Macro", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { new AutomationStep(WindowsStepKind.SystemCommand, null,
                        new SystemCommandCall("overlay.show", new() { ["text"] = "Hi", ["seconds"] = "1", ["size"] = "küçük", ["position"] = "alt" }).ToJson())
                    { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } } }
                };
                var macroOther = new AutomationMacroDefinition
                {
                    Id = "m-other", Name = "Renamed Macro", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { new AutomationStep(WindowsStepKind.SystemCommand, null,
                        new SystemCommandCall("overlay.show", new() { ["text"] = "Other", ["seconds"] = "1", ["size"] = "küçük", ["position"] = "alt" }).ToJson())
                    { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } } }
                };
                service.Save(macroA);
                service.Save(macroOther);
                store.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions);

                var doc0 = store.Snapshot();
                var refA = doc0.Macros.Single(m => m.Kind == ProfileMacroKind.System && m.StoreId == "m-scope");
                var refOther = doc0.Macros.Single(m => m.Kind == ProfileMacroKind.System && m.StoreId == "m-other");
                var condAlpha = new ContextCondition(ContextKind.ForegroundApplication, new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\Alpha.exe"));
                var condBeta = new ContextCondition(ContextKind.ForegroundApplication, new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\Beta.exe"));
                var condGlobal = new ContextCondition(ContextKind.Global);

                store.SaveBinding(new BindingDefinition { Id = "b-alpha", TriggerRef = TriggerRef.Tap(1, 1), MacroId = refA.Id, ContextCondition = condAlpha, Priority = 5, Enabled = true });
                store.SaveBinding(new BindingDefinition { Id = "b-beta", TriggerRef = TriggerRef.Tap(2, 1), MacroId = refA.Id, ContextCondition = condBeta, Priority = 3, Enabled = false });
                store.SaveBinding(new BindingDefinition { Id = "b-glob", TriggerRef = TriggerRef.Tap(3, 1), MacroId = refA.Id, ContextCondition = condGlobal, Priority = 1, Enabled = true });
                store.SaveBinding(new BindingDefinition { Id = "b-other", TriggerRef = TriggerRef.Tap(4, 1), MacroId = refOther.Id, ContextCondition = condGlobal, Priority = 2, Enabled = true });

                var editor = new MacroEditorAdapter(() => service, () => store, (_, _) => { });

                // Rename and save without touching scope must not overwrite any binding condition, priority, or enabled flag.
                editor.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>("""{"id":"m-scope"}""")).GetAwaiter().GetResult();
                editor.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"setName","name":"Renamed Macro"}""")).GetAwaiter().GetResult();
                bool duplicateBlocked = false;
                try { editor.HandleAsync("macro.saveDraft", default).GetAwaiter().GetResult(); }
                catch (InvalidOperationException) { duplicateBlocked = true; }
                Check(duplicateBlocked, "Saving a macro with an existing macro name must be rejected.");
                editor.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>("""{"op":"setName","name":"Scope Macro Renamed"}""")).GetAwaiter().GetResult();
                editor.HandleAsync("macro.saveDraft", default).GetAwaiter().GetResult();

                var reopened1 = new ProfileStore(settingsPath);
                var doc1 = reopened1.Snapshot();
                var bAlpha = doc1.Bindings.Single(b => b.Id == "b-alpha");
                var bBeta = doc1.Bindings.Single(b => b.Id == "b-beta");
                var bGlob = doc1.Bindings.Single(b => b.Id == "b-glob");
                Check(bAlpha.ContextCondition.Kind == ContextKind.ForegroundApplication && bAlpha.ContextCondition.Application!.Value == @"C:\Apps\Alpha.exe" && bAlpha.Priority == 5 && bAlpha.Enabled,
                    "Renaming macro must preserve Alpha binding condition, priority, and enabled flag.");
                Check(bBeta.ContextCondition.Kind == ContextKind.ForegroundApplication && bBeta.ContextCondition.Application!.Value == @"C:\Apps\Beta.exe" && bBeta.Priority == 3 && !bBeta.Enabled,
                    "Renaming macro must preserve Beta binding condition, priority, and enabled flag.");
                Check(bGlob.ContextCondition.Kind == ContextKind.Global && bGlob.Priority == 1 && bGlob.Enabled,
                    "Renaming macro must preserve Global binding condition, priority, and enabled flag.");

                // setScope with applyToBindings=false updates DefaultCondition only.
                editor.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>(
                    """{"op":"setScope","kind":"ForegroundApplication","application":{"kind":"ExecutablePath","value":"C:\\Apps\\Notepad.exe"},"applyToBindings":false}""")).GetAwaiter().GetResult();
                editor.HandleAsync("macro.saveDraft", default).GetAwaiter().GetResult();
                var doc2 = store.Snapshot();
                var refA2 = doc2.Macros.Single(m => m.StoreId == "m-scope");
                Check(refA2.DefaultCondition?.Application?.Value == @"C:\Apps\Notepad.exe", "applyToBindings=false must update DefaultCondition.");
                Check(doc2.Bindings.Single(b => b.Id == "b-alpha").ContextCondition.Application?.Value == @"C:\Apps\Alpha.exe"
                    && doc2.Bindings.Single(b => b.Id == "b-glob").ContextCondition.Kind == ContextKind.Global,
                    "applyToBindings=false must leave existing bindings untouched.");

                // Explicit setScope (default applyToBindings=true) still bulk-updates all bindings for that macro.
                editor.HandleAsync("macro.mutateDraft", JsonSerializer.Deserialize<JsonElement>(
                    """{"op":"setScope","kind":"ForegroundApplication","application":{"kind":"ExecutablePath","value":"C:\\Apps\\Code.exe"}}""")).GetAwaiter().GetResult();
                editor.HandleAsync("macro.saveDraft", default).GetAwaiter().GetResult();
                var doc3 = store.Snapshot();
                Check(doc3.Bindings.Where(b => b.MacroId == refA.Id).All(b => b.ContextCondition.Kind == ContextKind.ForegroundApplication && b.ContextCondition.Application!.Value == @"C:\Apps\Code.exe"),
                    "Explicit setScope with default applyToBindings=true must update all macro bindings.");
                Check(doc3.Bindings.Single(b => b.Id == "b-other").ContextCondition.Kind == ContextKind.Global,
                    "Bulk scope update must not touch unrelated bindings.");

                // MigrateMacroReference preserves bindings, group assignment, DefaultCondition, and never merges same-named m-other.
                store.SaveMacroGroup(new MacroGroup { Id = "grp-work", Name = "Work" });
                store.AssignMacroGroup(refA.Id, "grp-work");
                bool migrated = store.MigrateMacroReference(ProfileMacroKind.System, "m-scope", ProfileMacroKind.Windows, "m-scope", "Renamed Macro");
                Check(migrated, "MigrateMacroReference must succeed for System -> Windows.");
                var reopened2 = new ProfileStore(settingsPath);
                var doc4 = reopened2.Snapshot();
                var migratedRef = doc4.Macros.Single(m => m.Kind == ProfileMacroKind.Windows && m.StoreId == "m-scope");
                Check(!doc4.Macros.Any(m => m.Kind == ProfileMacroKind.System && m.StoreId == "m-scope"), "Old System profile macro entry must be removed after migration.");
                Check(migratedRef.DefaultCondition?.Application?.Value == @"C:\Apps\Code.exe", "DefaultCondition must be preserved on migration.");
                Check(doc4.MacroGroupAssignments != null && doc4.MacroGroupAssignments.TryGetValue(migratedRef.Id, out var gId) && gId == "grp-work",
                    "Macro group assignment must be preserved on migration.");
                Check(doc4.Bindings.Where(b => b.Id is "b-alpha" or "b-beta" or "b-glob").All(b => b.MacroId == migratedRef.Id),
                    "All migrated macro bindings must point to the new profile macro ID.");
                Check(doc4.Bindings.Single(b => b.Id == "b-other").MacroId == refOther.Id,
                    "Same-named independent macro binding must never be merged during migration.");

                // Rollback on second write failure: caller providing shared_rb to callee cannot be deleted from System store during System->Windows save.
                var caller = new AutomationMacroDefinition
                {
                    Id = "m-caller-rb", Name = "CallerRB", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new()
                    {
                        new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("var.set", new() { ["name"] = "shared_rb", ["value"] = "ok" }).ToJson())
                        { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } },
                        new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("macro.run", new() { ["macroId"] = "m-callee-rb" }).ToJson())
                        { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } }
                    }
                };
                var callee = new AutomationMacroDefinition
                {
                    Id = "m-callee-rb", Name = "CalleeRB", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new()
                    {
                        new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("overlay.show", new() { ["text"] = "{{shared_rb}}", ["seconds"] = "1", ["size"] = "küçük", ["position"] = "alt" }).ToJson())
                        { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } }
                    }
                };
                var sysStorePath = settingsPath + ".system.json";
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                var existingSys = service.AutomationDefinitions.Where(a => a.Target.Technology == AutomationTechnology.System).ToList();
                existingSys.Add(caller);
                existingSys.Add(callee);
                File.WriteAllText(sysStorePath, JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = existingSys }, jsonOpts));
                using var service2 = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var editor2 = new MacroEditorAdapter(() => service2, () => store, (_, _) => { });
                editor2.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>("""{"id":"m-caller-rb"}""")).GetAwaiter().GetResult();
                var draftField = typeof(MacroEditorAdapter).GetField("_draft", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var draftObj = (WindowsDraft)draftField.GetValue(editor2)!;
                var rbTarget = new WindowsWindowTarget(100, 1234, 1, @"C:\Apps\Alpha.exe", "AlphaWin", "Alpha");
                var rbSel = new WindowsElementSelector("1.2", "Btn", "Button", "Button", "OK");
                draftObj.Record(
                    rbTarget,
                    new WindowsElementInfo("k1", null, 0, "OK", "Button", rbSel, new Rectangle(0, 0, 50, 20), false, false, "Invoke")
                    {
                        CanInvoke = true,
                        Actions = new List<WindowsStepKind> { WindowsStepKind.InvokeElement },
                        RecordCheck = new WindowsRecordCheck(rbTarget, rbSel, true, "ok")
                    });
                bool saveFailed = false;
                try { editor2.HandleAsync("macro.saveDraft", default).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { saveFailed = true; }
                Check(saveFailed, "Converting a provider macro whose variable is still needed by a callee must fail on System delete.");
                Check(service2.FindDefinition("m-caller-rb") == null, "Rolled-back Windows entry must not remain after second write failure.");
                Check(service2.AutomationDefinitions.Any(a => a.Target.Technology == AutomationTechnology.System && a.Id == "m-caller-rb"),
                    "Original System caller macro must remain intact after rollback.");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("subwave_1d_edge_disabled_mode_and_freeze_overlay_esc", () => {
            // 1. Edge Disabled mode (Full Surface & Hybrid)
            Check(EdgeModePolicy.IsValid(EdgeModePolicy.Disabled) && EdgeModePolicy.IsValidHorizontal(EdgeModePolicy.Disabled),
                "EdgeModePolicy must accept Disabled mode.");

            var fullModel = new JsonVeriModeli { yuzey_modu = HybridSurfacePolicy.SurfaceFull, sag_kenar_modu = "Volume", ust_kenar_modu = "DynamicBar" };
            EdgeModePolicy.ApplyLeftEdgeMode(fullModel, "Brightness");
            EdgeModePolicy.ApplyBottomEdgeMode(fullModel, "CustomMacro");
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(fullModel, TouchpadEdge.Left) == "Brightness"
                && HybridSurfacePolicy.ResolveEffectiveEdgeMode(fullModel, TouchpadEdge.Right) == "Volume"
                && HybridSurfacePolicy.ResolveEffectiveEdgeMode(fullModel, TouchpadEdge.Top) == "DynamicBar"
                && HybridSurfacePolicy.ResolveEffectiveEdgeMode(fullModel, TouchpadEdge.Bottom) == "CustomMacro",
                "Baseline full surface edge modes must resolve normally.");

            EdgeModePolicy.ApplyLeftEdgeMode(fullModel, EdgeModePolicy.Disabled);
            EdgeModePolicy.ApplyBottomEdgeMode(fullModel, EdgeModePolicy.Disabled);
            fullModel.sag_kenar_modu = EdgeModePolicy.Disabled;
            fullModel.ust_kenar_modu = EdgeModePolicy.Disabled;
            Check(fullModel.sol_kenar_modu == "CustomMacro" && fullModel.sol_kenar_ozel_mod == EdgeModePolicy.Disabled,
                "ApplyLeftEdgeMode(Disabled) must keep legacy sol_kenar_modu='CustomMacro' for kopru.cs compatibility.");
            Check(!fullModel.alt_kenar_degisken_bar && fullModel.alt_kenar_ozel_mod == EdgeModePolicy.Disabled,
                "ApplyBottomEdgeMode(Disabled) must clear DynamicBar and store Disabled in alt_kenar_ozel_mod.");
            foreach (var edge in new[] { TouchpadEdge.Left, TouchpadEdge.Right, TouchpadEdge.Top, TouchpadEdge.Bottom })
                Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(fullModel, edge) == null,
                    $"Full surface edge {edge} set to Disabled must resolve to null.");

            var hybridModel = new JsonVeriModeli
            {
                yuzey_modu = HybridSurfacePolicy.SurfaceHybrid,
                hibrit_el = HybridSurfacePolicy.HandLeft,
                sag_kenar_modu = EdgeModePolicy.Disabled,
                hibrit_bolge_modlari = new Dictionary<string, string> { ["SolKenar"] = "Aktif", ["SagKenar"] = "Aktif" }
            };
            EdgeModePolicy.ApplyLeftEdgeMode(hybridModel, "Brightness");
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hybridModel, TouchpadEdge.Right) == null,
                "Hybrid left-hand primary edge explicitly set to Disabled must resolve to null instead of falling back to Volume.");
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hybridModel, TouchpadEdge.Left) == "Brightness",
                "Non-disabled edge in Hybrid mode must keep its configured mode.");

            // 2. FreezeCaptureOverlayForm CancelButton & opaque toolbar (button + slider modes)
            var frame = new CapturedFrame(120, 80, new Rectangle(0, 0, 120, 80), 1f, new byte[120 * 80 * 4], "synthetic");
            foreach (bool trackMode in new[] { false, true })
            {
                using var form = new FreezeCaptureOverlayForm(frame, "Test", trackMode);
                Check(form.CancelButton != null, $"FreezeCaptureOverlayForm (trackMode={trackMode}) must expose CancelButton.");
                var toolbar = form.Controls.OfType<FlowLayoutPanel>().FirstOrDefault();
                Check(toolbar != null && toolbar.BackColor.A == 255,
                    $"FreezeCaptureOverlayForm (trackMode={trackMode}) toolbar must use opaque BackColor to avoid flicker.");
            }

            // 3. RadialMenuTriggerPolicy Alt+Oem3 (Turkish Q Alt+")
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("Alt+Oem3", out int vk, out bool reqCtrl, out bool reqAlt, out bool reqShift)
                && vk == 0xC0 && !reqCtrl && reqAlt && !reqShift,
                "Alt+Oem3 must resolve to VK_OEM_3 (0xC0) with Alt modifier only.");
        });
        Case("subwave_2a_ptt_identity_and_hybrid_layout_fix04_06_07", () => {
            // IsPushToTalkHoldBinding resolves through ProfileMacroReference.StoreId and respects foreground context.
            string pttStoreId = BlueprintCatalog.CompiledMacroId("win.dictation_ptt");
            var pttRef = new ProfileMacroReference(ProfileStore.StableId("macro:System:" + pttStoreId), ProfileMacroKind.System, pttStoreId, "Dictation PTT");
            var otherRef = new ProfileMacroReference(ProfileStore.StableId("macro:System:other-hold"), ProfileMacroKind.System, "other-hold", "Other Hold");
            var appA = new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\AppA.exe");
            var doc = new ProfileDocument
            {
                MigrationComplete = true,
                Macros = new List<ProfileMacroReference> { pttRef, otherRef },
                Bindings = new List<BindingDefinition>
                {
                    new() { Id = "b-ptt-global", TriggerRef = TriggerRef.Hold(6), MacroId = pttRef.Id, ContextCondition = new ContextCondition(ContextKind.Global), Priority = 0, Enabled = true },
                    new() { Id = "b-other-appa", TriggerRef = TriggerRef.Hold(6), MacroId = otherRef.Id, ContextCondition = new ContextCondition(ContextKind.ForegroundApplication, appA), Priority = 5, Enabled = true }
                }
            };
            Check(WindowsMacroRuntime.IsPushToTalkHoldBinding(doc, 6), "PTT hold binding must match by ProfileMacroReference.StoreId even when MacroId is a hash.");
            var ctxAppA = new TriggerContext(100, 10, 1, @"C:\Apps\AppA.exe", "", IdentityReadState.Known, IdentityReadState.Absent);
            var ctxAppB = new TriggerContext(200, 20, 1, @"C:\Apps\AppB.exe", "", IdentityReadState.Known, IdentityReadState.Absent);
            Check(!WindowsMacroRuntime.IsPushToTalkHoldBinding(doc, 6, ctxAppA), "When AppA overrides Hold(6) with another macro, PTT must return false.");
            Check(WindowsMacroRuntime.IsPushToTalkHoldBinding(doc, 6, ctxAppB), "When AppB falls through to Global PTT Hold(6), PTT must return true.");

            // Hybrid thick blocks stay separate from thin outer slide rails.
            var wideLeftLayout = new HybridFrameLayout { LeftWidthPct = 24.0, RightWidthPct = 15.0, TopHeightPct = 22.0 };
            var pt = new PointF2D(200f, 500f); // x=13.3%: inside custom 24% thick block (outside default 15%)
            Check(HybridFrameEngine.ClassifyPoint(pt, wideLeftLayout) == HybridZoneId.LeftRail, "Sanity: point must be LeftRail under wide-left layout.");

            TouchContactEvent? blockEdgeEvent = null;
            var blockEngine = new TouchContactEngine { HybridEdgeMode = true, HybridLayout = wideLeftLayout };
            blockEngine.Changed += ev => { if (ev.Phase == TouchContactPhase.Moved && ev.Kind == TouchContactKind.LeftEdge) blockEdgeEvent = ev; };
            blockEngine.Process(pt, true, 1000);
            blockEngine.Process(new PointF2D(200f, 400f), true, 1050);
            Check(blockEdgeEvent == null, "Sliding inside the thick Left block (outside thin rail) must NOT emit LeftEdge.");

            var railPt = new PointF2D(37.5f, 500f); // x=2.5% -> inside ThinRailSidePct (4.5%)
            TouchContactEvent? railEdgeEvent = null;
            var railEngine = new TouchContactEngine { HybridEdgeMode = true, HybridLayout = wideLeftLayout };
            railEngine.Changed += ev => { if (ev.Phase == TouchContactPhase.Moved && ev.Kind == TouchContactKind.LeftEdge) railEdgeEvent = ev; };
            railEngine.Process(railPt, true, 1000);
            railEngine.Process(new PointF2D(37.5f, 400f), true, 1050);
            Check(railEdgeEvent != null, "Sliding vertically inside the thin left rail (x=2.5%) MUST emit LeftEdge.");

            // Confirm CanvasInput.CancelContact clears _pendingEdgeTap and _pendingEdgeTapDeadline.
            string canvasSourcePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "src", "Core", "CanvasInput.cs");
            if (!File.Exists(canvasSourcePath))
                canvasSourcePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Core", "CanvasInput.cs");
            if (!File.Exists(canvasSourcePath))
                canvasSourcePath = Path.GetFullPath(Path.Combine("src", "Core", "CanvasInput.cs"));
            string canvasSrc = File.ReadAllText(canvasSourcePath);
            int cancelIdx = canvasSrc.IndexOf("public void CancelContact(", StringComparison.Ordinal);
            Check(cancelIdx >= 0, "CancelContact method must exist.");
            string cancelBody = canvasSrc.Substring(cancelIdx, Math.Min(900, canvasSrc.Length - cancelIdx));
            Check(cancelBody.Contains("_pendingEdgeTap = null;") && cancelBody.Contains("_pendingEdgeTapDeadline = 0;"),
                "CancelContact must clear _pendingEdgeTap and _pendingEdgeTapDeadline.");
        });
        Case("dilim_t3_windows_gems_pack_and_shortcuts", () => {
            foreach (var key in new[] { "dikte", "sescikisi", "yayinla", "monitoreatsol", "monitoreatsag", "yaslasol", "yaslasag" })
                Check(OsSystemProvider.ShortcutKeys.ContainsKey(key), $"ShortcutKeys '{key}' anahtarını içermeli");

            var gemsPack = BlueprintCatalog.FindPack("pack.windows_gems");
            Check(gemsPack != null && gemsPack.BlueprintIds.Count == 12, "pack.windows_gems 12 taslak içermeli");

            string dir = Path.Combine(Path.GetTempPath(), "ct-blueprint-t3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new BlueprintAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);

                var packRes = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.installPack",
                    JsonSerializer.Deserialize<JsonElement>("""{"packId":"pack.windows_gems","conflictMode":"alternative"}""")).GetAwaiter().GetResult());
                Check(packRes.GetProperty("installedCount").GetInt32() == 4,
                    $"Windows Hızlı Araçlar paketi 4 çekirdek taslağı kurmalı (gelen={packRes.GetProperty("installedCount").GetInt32()})");

                Check(service.AutomationDefinitions.Any(a => a.Id == "bp-win-dictation_ptt"), "bp-win-dictation_ptt kurulmalı");
                Check(service.AutomationDefinitions.Any(a => a.Id == "bp-win-audio_output"), "bp-win-audio_output kurulmalı");
                Check(service.AutomationDefinitions.Any(a => a.Id == "bp-win-move_monitor_left"), "bp-win-move_monitor_left kurulmalı");
                Check(service.AutomationDefinitions.Any(a => a.Id == "bp-win-move_monitor_right"), "bp-win-move_monitor_right kurulmalı");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("paket2_context_menu_builder_and_context_action_provider", () => {
            var doc = new ProfileDocument { Version = 2, MigrationComplete = true };
            var appChrome = new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Program Files\Google\Chrome\Application\chrome.exe");
            var appOther = new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Windows\notepad.exe");
            doc.Macros.Add(new("pm-menu", ProfileMacroKind.System, "m-menu", "Menüyü Aç"));
            doc.Macros.Add(new("pm-global", ProfileMacroKind.System, "m-global", "Genel İş"));
            doc.Macros.Add(new("pm-chrome", ProfileMacroKind.System, "m-chrome", "Chrome İş") { DefaultCondition = new(ContextKind.ForegroundApplication, appChrome) });
            doc.Macros.Add(new("pm-other", ProfileMacroKind.System, "m-other", "Notepad İş") { DefaultCondition = new(ContextKind.ForegroundApplication, appOther) });

            AutomationMacroDefinition MakeSys(string id, string name, string cmd) => new()
            {
                Id = id,
                Name = name,
                Target = new AutomationTarget(AutomationTechnology.System),
                Steps = new() { new(WindowsStepKind.SystemCommand, null) { Text = new SystemCommandCall(cmd, new()).ToJson() } }
            };
            var macros = new[]
            {
                MakeSys("m-menu", "Menüyü Aç", "menu.show"),
                MakeSys("m-global", "Genel İş", "notify.show"),
                MakeSys("m-chrome", "Chrome İş", "notify.show"),
                MakeSys("m-other", "Notepad İş", "notify.show")
            };
            var fg = new TriggerContext(10, 100, 1, appChrome.Value, "", IdentityReadState.Known, IdentityReadState.Absent, "");

            var autoEntries = CustomContextMenuBuilder.BuildEntries(doc, macros, fg, "Otomatik (aktif uygulama + genel)");
            Check(autoEntries.Count == 2 && autoEntries[0].MacroId == "m-chrome" && autoEntries[0].IsContextMatch && autoEntries[1].MacroId == "m-global",
                $"Otomatik liste sırası yanlış: {string.Join(",", autoEntries.Select(e => e.MacroId))}");

            var onlyApp = CustomContextMenuBuilder.BuildEntries(doc, macros, fg, "Sadece bu uygulama");
            Check(onlyApp.Count == 1 && onlyApp[0].MacroId == "m-chrome", "Sadece bu uygulama filtresi yalnız Chrome makrosunu döndürmeli");

            string? launchedFilter = null;
            var provider = new ContextActionProvider(f =>
            {
                launchedFilter = f;
                return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "ok"));
            });
            var menuRes = provider.ExecuteAsync(new SystemCommandCall("menu.show", new() { ["filter"] = "Sadece bu uygulama" }), CancellationToken.None).GetAwaiter().GetResult();
            Check(menuRes.Status == AutomationStatus.Verified && launchedFilter == "Sadece bu uygulama", "menu.show enjekte launcher ile çalışmalı");

            var emptyCtx = provider.ExecuteAsync(new SystemCommandCall("context.action", new() { ["strategy"] = "Otomatik" }), CancellationToken.None).GetAwaiter().GetResult();
            Check(emptyCtx.Status == AutomationStatus.Unsupported, "boş context.action Unsupported dönmeli");
            Check(ContextActionExecutor.NormalizeMenuLabel("&Bağlantıyı kopyala...\tCtrl+L") == "Bağlantıyı kopyala", "menü etiketi normalizasyonu");
            Check(ContextActionExecutor.MatchesMenuLabel("Sıralama ölçütü", null, "SIRALAMA ÖLÇÜTÜ"), "TR ı/İ menu label exact match");
            Check(ContextActionExecutor.MatchesMenuLabel("Sıralama ölçütü", null, "sıralama"), "TR ı/İ menu label prefix match");
            Check(ContextActionExecutor.MatchesMenuLabel("&Ad...\tCtrl+N", null, "ad"), "accelerator & ellipsis menu label match");
            Check(!ContextActionExecutor.MatchesMenuLabel("Sistem", null, "Sıralama ölçütü"), "unrelated menu label must not match");
        });
        Case("dilim1_radial_menu_physics_compass_and_watchdog", () => {
            // 1. Trigger policy defaults to Off ("Kapali")
            Check(RadialMenuTriggerPolicy.ResolveTrigger(null) == RadialMenuTriggerPolicy.Off, "default trigger must be Kapali");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("bilinmeyen") == RadialMenuTriggerPolicy.Off, "invalid trigger must resolve to Kapali");
            Check(RadialMenuTriggerPolicy.NormalizeForStorage("Kapali") == null, "Kapali normalizes to null for JSON");
            Check(RadialMenuTriggerPolicy.GetXButtonNumber("XButton2") == 2, "XButton2 number");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("Alt+Oem3", out int vk, out bool reqAlt)
                && vk == RadialMenuTriggerPolicy.VkOem3 && reqAlt, "Alt+Oem3 keyboard trigger");

            // 2. Fixed 8-slot compass builder: cardinals = global, diagonals = context, pinned honored, menu.show excluded
            var doc = new ProfileDocument { Version = 2, MigrationComplete = true };
            var appChrome = new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, @"C:\Program Files\Google\Chrome\Application\chrome.exe");
            doc.Macros.Add(new("pm-menu", ProfileMacroKind.System, "m-menu", "Menüyü Aç"));
            doc.Macros.Add(new("pm-g1", ProfileMacroKind.System, "m-g1", "Genel 1"));
            doc.Macros.Add(new("pm-g2", ProfileMacroKind.System, "m-g2", "Genel 2"));
            doc.Macros.Add(new("pm-c1", ProfileMacroKind.System, "m-c1", "Chrome 1") { DefaultCondition = new(ContextKind.ForegroundApplication, appChrome) });
            doc.Macros.Add(new("pm-c2", ProfileMacroKind.System, "m-c2", "Chrome 2") { DefaultCondition = new(ContextKind.ForegroundApplication, appChrome) });

            AutomationMacroDefinition MakeSys(string id, string name, string cmd) => new()
            {
                Id = id,
                Name = name,
                Target = new AutomationTarget(AutomationTechnology.System),
                Steps = new() { new(WindowsStepKind.SystemCommand, null) { Text = new SystemCommandCall(cmd, new()).ToJson() } }
            };
            var macros = new[]
            {
                MakeSys("m-menu", "Menüyü Aç", "menu.show"),
                MakeSys("m-g1", "Genel 1", "notify.show"),
                MakeSys("m-g2", "Genel 2", "notify.show"),
                MakeSys("m-c1", "Chrome 1", "notify.show"),
                MakeSys("m-c2", "Chrome 2", "notify.show")
            };
            var fg = new TriggerContext(10, 100, 1, appChrome.Value, "", IdentityReadState.Known, IdentityReadState.Absent, "");
            var pinned = new string?[8];
            pinned[(int)CompassSlot.West] = "m-g2";
            var ring = RadialCompassBuilder.BuildRing(doc, macros, fg, "Otomatik (aktif uygulama + genel)", pinned);
            Check(ring.Length == 8, "ring always has 8 slots");
            Check(!ring.Any(s => s?.MacroId == "m-menu"), "menu.show excluded from ring");
            Check(ring[(int)CompassSlot.West]?.MacroId == "m-g2", "pinned West slot honored");
            Check(ring[(int)CompassSlot.North]?.MacroId == "m-g1" && !ring[(int)CompassSlot.North]!.IsContextSlot, "cardinal North holds global macro");
            Check(ring[(int)CompassSlot.NorthEast]?.MacroId == "m-c1" && ring[(int)CompassSlot.NorthEast]!.IsContextSlot, "diagonal NE holds context macro");
            Check(ring[(int)CompassSlot.SouthEast]?.MacroId == "m-c2" && ring[(int)CompassSlot.SouthEast]!.IsContextSlot, "diagonal SE holds context macro");

            var manualOnly = RadialCompassBuilder.BuildRing(doc, macros, fg, "Otomatik (aktif uygulama + genel)", pinned, autoFill: false);
            Check(manualOnly[(int)CompassSlot.West]?.MacroId == "m-g2", "autoFill=false keeps pinned West slot");
            Check(manualOnly.Where((_, idx) => idx != (int)CompassSlot.West).All(s => s == null), "autoFill=false leaves unpinned slots empty");

            // 3. All 8 compass directions + angular hysteresis
            Check(RadialSelectionStateMachine.AngleToSlot(0, -100) == (int)CompassSlot.North, "North");
            Check(RadialSelectionStateMachine.AngleToSlot(70, -70) == (int)CompassSlot.NorthEast, "NorthEast");
            Check(RadialSelectionStateMachine.AngleToSlot(100, 0) == (int)CompassSlot.East, "East");
            Check(RadialSelectionStateMachine.AngleToSlot(70, 70) == (int)CompassSlot.SouthEast, "SouthEast");
            Check(RadialSelectionStateMachine.AngleToSlot(0, 100) == (int)CompassSlot.South, "South");
            Check(RadialSelectionStateMachine.AngleToSlot(-70, 70) == (int)CompassSlot.SouthWest, "SouthWest");
            Check(RadialSelectionStateMachine.AngleToSlot(-100, 0) == (int)CompassSlot.West, "West");
            Check(RadialSelectionStateMachine.AngleToSlot(-70, -70) == (int)CompassSlot.NorthWest, "NorthWest");
            // 24° from North is >22.5° but inside 22.5°+3.5° hysteresis when currentSlot is North
            double rad24 = 24.0 * Math.PI / 180.0;
            Check(RadialSelectionStateMachine.AngleToSlot(Math.Sin(rad24) * 100, -Math.Cos(rad24) * 100, (int)CompassSlot.North, 3.5f) == (int)CompassSlot.North,
                "hysteresis keeps North inside 26 deg");

            // 4. Short tap -> ToggleOpen; blind flick -> Confirm; preserveBackForward short tap -> ReinjectOriginalTrigger
            var sm = new RadialSelectionStateMachine();
            sm.BeginHold(ring, 1000, preserveOriginalTap: false);
            var tapOut = sm.OnTriggerReleased(1120);
            Check(tapOut.Kind == RadialOutcomeKind.RevealVisual && sm.Phase == RadialSessionPhase.ToggleOpen, "short tap switches to ToggleOpen");

            sm.BeginHold(ring, 2000, preserveOriginalTap: false);
            sm.ApplyMouseDelta(0, -60, 2020);
            var flickOut = sm.OnTriggerReleased(2040);
            Check(flickOut.Kind == RadialOutcomeKind.Confirm && flickOut.ConfirmedItem?.MacroId == "m-g1", "fast blind flick confirms North");

            sm.BeginHold(ring, 3000, preserveOriginalTap: true);
            sm.ApplyMouseDelta(5, 5, 3050);
            var backOut = sm.OnTriggerReleased(3100);
            Check(backOut.Kind == RadialOutcomeKind.ReinjectOriginalTrigger, "short XButton tap reinjects back/forward");

            // 5. Touchpad 35ms lift-off jitter discard keeps prior valid slot
            sm.BeginHold(ring, 4000, preserveOriginalTap: false);
            sm.ApplyTouchpadPositionMm(0, -10f, 4080); // North
            sm.OnTick(4100); // RevealVisual
            sm.ApplyTouchpadPositionMm(10f, 0f, 4120); // accidental lift-off jitter toward East
            var tpOut = sm.OnTriggerReleased(4135, isTouchpadLift: true);
            Check(tpOut.Kind == RadialOutcomeKind.Confirm && tpOut.ConfirmedItem?.MacroId == "m-g1", "touchpad lift-off discards last 35ms jitter");

            // 6. Toggle timeout cancels & ForceCancel resets cleanly
            sm.BeginToggle(ring, 5000);
            var timeoutOut = sm.OnTick(5000 + sm.Config.ToggleTimeoutMs + 1);
            Check(timeoutOut.Kind == RadialOutcomeKind.Cancel && !sm.IsActive, "toggle timeout cancels");
        });
        Case("multi_pinch_spread_and_desktop_switch", () => {
            var mc = new MultiContactClassifier();
            var recognized = new List<MultiFingerGesture>();
            var rejected = new List<string>();
            mc.Recognized += g => recognized.Add(g);
            mc.Rejected += r => rejected.Add(r);

            // 2-finger pinch in
            mc.Process(F((1, 300, 450, true, true), (2, 1200, 450, true, true)), 100);
            mc.Process(F((1, 600, 450, true, true), (2, 900, 450, true, true)), 260);
            mc.Process(F(), 300);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Pinch && recognized[0].Fingers == 2,
                "2 parmak büzme algılanmalı");

            // 2-finger pinch out
            recognized.Clear();
            mc.Process(F((1, 600, 450, true, true), (2, 900, 450, true, true)), 400);
            mc.Process(F((1, 300, 450, true, true), (2, 1200, 450, true, true)), 560);
            mc.Process(F(), 600);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Spread && recognized[0].Fingers == 2,
                "2 parmak açma algılanmalı");

            // 2-finger parallel scroll stays silent
            recognized.Clear();
            rejected.Clear();
            mc.Process(F((1, 600, 300, true, true), (2, 900, 300, true, true)), 700);
            mc.Process(F((1, 600, 600, true, true), (2, 900, 600, true, true)), 860);
            mc.Process(F(), 900);
            Check(recognized.Count == 0 && rejected.Count == 0,
                "2 parmak paralel kaydırma sessiz kalmalı");

            // 3-finger pinch in and out
            recognized.Clear();
            mc.Process(F((1, 300, 300, true, true), (2, 1200, 300, true, true), (3, 750, 750, true, true)), 1000);
            mc.Process(F((1, 650, 400, true, true), (2, 850, 400, true, true), (3, 750, 550, true, true)), 1180);
            mc.Process(F(), 1220);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Pinch && recognized[0].Fingers == 3,
                "3 parmak büzme algılanmalı");

            recognized.Clear();
            mc.Process(F((1, 650, 400, true, true), (2, 850, 400, true, true), (3, 750, 550, true, true)), 1400);
            mc.Process(F((1, 300, 300, true, true), (2, 1200, 300, true, true), (3, 750, 750, true, true)), 1580);
            mc.Process(F(), 1620);
            Check(recognized.Count == 1 && recognized[0].Kind == MultiFingerKind.Spread && recognized[0].Fingers == 3,
                "3 parmak açma algılanmalı");

            // TriggerRef validation
            foreach (int f in new[] { 2, 3, 4 })
                Check(TriggerRef.MultiPinch(f).IsValid && TriggerRef.MultiSpread(f).IsValid, $"{f} parmak büz/aç geçerli olmalı");
            Check(!TriggerRef.MultiPinch(1).IsValid && !TriggerRef.MultiSpread(5).IsValid, "1 ve 5 parmak büz/aç geçersiz olmalı");

            // OsSystemProvider.TryResolveDesktopSwitchDelta
            var g1 = Guid.NewGuid().ToByteArray();
            var g2 = Guid.NewGuid().ToByteArray();
            var g3 = Guid.NewGuid().ToByteArray();
            byte[] all = new byte[48];
            Buffer.BlockCopy(g1, 0, all, 0, 16);
            Buffer.BlockCopy(g2, 0, all, 16, 16);
            Buffer.BlockCopy(g3, 0, all, 32, 16);

            Check(OsSystemProvider.TryResolveDesktopSwitchDelta(all, g2, 1, out int d1, out int tot, out _) && d1 == -1 && tot == 3,
                "Masaüstü 2 -> 1 delta -1 olmalı");
            Check(OsSystemProvider.TryResolveDesktopSwitchDelta(all, g2, 2, out int d2, out _, out _) && d2 == 0,
                "Masaüstü 2 -> 2 delta 0 olmalı");
            Check(OsSystemProvider.TryResolveDesktopSwitchDelta(all, g2, 3, out int d3, out _, out _) && d3 == 1,
                "Masaüstü 2 -> 3 delta +1 olmalı");
            Check(!OsSystemProvider.TryResolveDesktopSwitchDelta(all, g2, 4, out _, out _, out _),
                "Var olmayan masaüstü 4 reddedilmeli");
        });
        Case("corner_pull_geometry_and_conflict_isolation", () => {
            var engine = new TouchContactEngine
            {
                IsCornerPullWanted = c => c == 1
            };
            TouchContactKind? completedKind = null;
            engine.Changed += e =>
            {
                if (e.Phase == TouchContactPhase.Completed) completedKind = e.Kind;
            };

            // Pull ~45 deg from bound corner (Top-Left) toward center -> CornerPull
            engine.Process(new PointF2D(30, 30), true, 0);
            engine.Process(new PointF2D(145, 115), true, 75);
            engine.Process(new PointF2D(260, 200), true, 150);
            engine.Process(new PointF2D(260, 200), false, 160);
            Check(completedKind == TouchContactKind.CornerPull, $"Sol-üst köşe çapraz çekiş CornerPull olmalı (gelen={completedKind})");

            // Vertical swipe from same corner -> LeftEdge (no conflict)
            completedKind = null;
            engine.Process(new PointF2D(30, 30), true, 300);
            engine.Process(new PointF2D(30, 220), true, 360);
            engine.Process(new PointF2D(30, 220), false, 380);
            Check(completedKind == TouchContactKind.LeftEdge, $"Köşeden dikey kaydırma LeftEdge kalmalı (gelen={completedKind})");

            // Stationary tap in same corner -> Tap (CornerTap preserved)
            completedKind = null;
            engine.Process(new PointF2D(30, 30), true, 500);
            engine.Process(new PointF2D(30, 30), false, 600);
            Check(completedKind == TouchContactKind.Tap, $"Köşede sabit dokunuş Tap kalmalı (gelen={completedKind})");

            // Diagonal pull from unbound corner (Top-Right = 2) must not emit CornerPull
            completedKind = null;
            engine.Process(new PointF2D(1470, 30), true, 800);
            engine.Process(new PointF2D(1355, 115), true, 875);
            engine.Process(new PointF2D(1240, 200), true, 950);
            engine.Process(new PointF2D(1240, 200), false, 960);
            Check(completedKind != TouchContactKind.CornerPull, $"Bağlı olmayan köşe CornerPull olmamalı (gelen={completedKind})");

            // TriggerRef validation
            for (int c = 1; c <= 4; c++)
                Check(TriggerRef.CornerPull(c).IsValid, $"CornerPull({c}) geçerli olmalı");
            Check(!TriggerRef.CornerPull(0).IsValid && !TriggerRef.CornerPull(5).IsValid, "CornerPull 0 ve 5 geçersiz olmalı");
        });
        Case("three_finger_drag_locking_and_safety_release", () => {
            var fake = new FakeThreeFingerMouseOutput();
            var drag = new ThreeFingerDragEngine(fake);

            // 3-finger down + move -> LeftDown once, MoveBy positive delta
            drag.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), 100);
            Check(!drag.IsButtonHeld && fake.DownCount == 0, "Eşik öncesi basılı olmamalı");
            drag.Process(F((1, 430, 410, true, true), (2, 530, 410, true, true), (3, 630, 410, true, true)), 120);
            Check(drag.IsButtonHeld && fake.DownCount == 1 && fake.UpCount == 0, "Eşik aşılınca LeftDown 1 kez çağrılmalı");
            Check(fake.TotalDx == 30 && fake.TotalDy == 10, $"Delta (+30,+10) bekleniyor (gelen={fake.TotalDx},{fake.TotalDy})");

            // 3-finger lift (Locking) -> IsButtonHeld stays true after 200 ms
            drag.Process(F(), 200);
            drag.Tick(400);
            Check(drag.IsButtonHeld && fake.UpCount == 0, "200 ms Locking penceresinde sol tuş bırakılmamalı");

            // Re-landing 3 fingers within 250 ms continues drag without another LeftDown
            drag.Process(F((1, 300, 300, true, true), (2, 400, 300, true, true), (3, 500, 300, true, true)), 450);
            drag.Process(F((1, 320, 315, true, true), (2, 420, 315, true, true), (3, 520, 315, true, true)), 470);
            Check(fake.DownCount == 1 && drag.IsButtonHeld && fake.TotalDx == 50 && fake.TotalDy == 25,
                "Locking sonrası ikinci inişte LeftDown yinelenmeden sürükleme devam etmeli");

            // Lift + 450 ms Tick -> LeftUp once
            drag.Process(F(), 500);
            drag.Tick(950);
            Check(!drag.IsButtonHeld && fake.UpCount == 1, "Locking süresi dolunca LeftUp çağrılmalı");

            // Palm (conf=false) mid-drag -> immediate LeftUp
            drag.Process(F((1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), 1100);
            drag.Process(F((1, 430, 400, true, true), (2, 530, 400, true, true), (3, 630, 400, true, true)), 1120);
            Check(drag.IsButtonHeld && fake.DownCount == 2, "İkinci sürükleme başlamalı");
            drag.Process(F((1, 440, 400, true, false), (2, 540, 400, true, true), (3, 640, 400, true, true)), 1140);
            Check(!drag.IsButtonHeld && fake.UpCount == 2, "Avuç algılanınca anında LeftUp yapılmalı");

            // Isolated settings save/load (uc_parmak_modu = ThreeFingerDrag)
            var dir = Path.Combine(Path.GetTempPath(), "ct_3drag_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                Check(AyarlarYoneticisi.GuncelleVeKaydet(m => m.uc_parmak_modu = "ThreeFingerDrag").Basarili,
                    "uc_parmak_modu kaydedilmeli");
                Check(AyarlarYoneticisi.Yukle().Basarili, "ayarlar tekrar yüklenebilmeli");
                Check(ThreeFingerModePolicy.Resolve(AyarlarYoneticisi.KopyaAl().uc_parmak_modu) == "ThreeFingerDrag",
                    "uc_parmak_modu geri yüklenmeli");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                AyarlarYoneticisi.Yukle();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("tiptap_one_plus_one_and_conflict_isolation", () => {
            var events = new List<SwipeDirection>();
            var det = new TipTapDetector();
            det.Recognized += d => events.Add(d);

            // Anchor held 60 ms + quick tap of 2nd finger on right -> Right
            det.Process(F((1, 500, 500, true, true)), 100);
            det.Process(F((1, 505, 502, true, true), (2, 700, 500, true, true)), 170);
            det.Process(F((1, 505, 502, true, true), (2, 704, 502, true, true)), 220);
            det.Process(F((1, 506, 502, true, true)), 260);
            Check(events.Count == 1 && events[0] == SwipeDirection.Right,
                $"Sağ TipTap algılanmalı (count={events.Count}, got={(events.Count > 0 ? events[0].ToString() : "none")})");

            // Rapid consecutive left tap while same anchor stays down -> Left
            det.Process(F((1, 506, 502, true, true), (3, 300, 500, true, true)), 340);
            det.Process(F((1, 506, 502, true, true)), 420);
            Check(events.Count == 2 && events[1] == SwipeDirection.Left,
                $"Ardışık sol TipTap algılanmalı (count={events.Count})");
            det.Process(F(), 460);

            // Simultaneous 2-finger touchdown (lead < 50 ms) is not TipTap
            events.Clear();
            det.Process(F((1, 400, 500, true, true)), 500);
            det.Process(F((1, 400, 500, true, true), (2, 650, 500, true, true)), 520);
            det.Process(F((1, 400, 500, true, true)), 600);
            det.Process(F(), 620);
            Check(events.Count == 0, "Eşzamanlı 2 parmak dokunuşu TipTap sayılmamalı");

            // Parallel scroll (anchor moves >3.5%) is not TipTap
            det.Process(F((1, 500, 500, true, true)), 700);
            det.Process(F((1, 500, 620, true, true)), 770); // 120/1000 = 12% movement
            det.Process(F((1, 500, 620, true, true), (2, 700, 620, true, true)), 800);
            det.Process(F((1, 500, 620, true, true)), 860);
            det.Process(F(), 900);
            Check(events.Count == 0, "Çapa parmak kayarken TipTap sayılmamalı");

            // 3rd finger or palm cancels
            det.Process(F((1, 500, 500, true, true)), 1000);
            det.Process(F((1, 500, 500, true, true), (2, 700, 500, true, true)), 1070);
            det.Process(F((1, 500, 500, true, true), (2, 700, 500, true, true), (3, 850, 500, true, true)), 1110);
            det.Process(F((1, 500, 500, true, true)), 1150);
            det.Process(F(), 1200);
            Check(events.Count == 0, "3. parmak inince TipTap iptal edilmeli");

            det.Process(F((1, 500, 500, true, true)), 1300);
            det.Process(F((1, 500, 500, true, true), (2, 700, 500, true, false)), 1370);
            det.Process(F((1, 500, 500, true, true)), 1420);
            det.Process(F(), 1460);
            Check(events.Count == 0, "Avuç algılanınca TipTap iptal edilmeli");

            // TriggerRef validation
            Check(TriggerRef.TipTap(SwipeDirection.Left).IsValid && TriggerRef.TipTap(SwipeDirection.Right).IsValid,
                "TipTap sol/sağ TriggerRef geçerli olmalı");
            Check(!new TriggerRef(TriggerKind.TipTap, Direction: SwipeDirection.Up, Fingers: 2).IsValid,
                "TipTap yukarı geçersiz olmalı");
        });
        Case("idle_cancel_does_not_suppress_next_multicontact_or_tiptap_bug_r9_1", () => {
            var mc = new MultiContactClassifier();
            var mcEvents = new List<MultiFingerGesture>();
            mc.Recognized += g => mcEvents.Add(g);

            // a) Idle Cancel on MultiContactClassifier must NOT swallow the next 2F Pinch
            mc.Cancel("mode-change");
            mc.Process(F((1, 300, 450, true, true), (2, 1200, 450, true, true)), 100);
            mc.Process(F((1, 600, 450, true, true), (2, 900, 450, true, true)), 260);
            mc.Process(F(), 300);
            Check(mcEvents.Count == 1 && mcEvents[0].Fingers == 2 && mcEvents[0].Kind == MultiFingerKind.Pinch,
                $"Idle Cancel sonrası ilk 2F Pinch algılanmalı (count={mcEvents.Count})");

            // b) Active Cancel on MultiContactClassifier must still suppress until all fingers lift
            mcEvents.Clear();
            mc.Process(F((1, 300, 450, true, true), (2, 1200, 450, true, true)), 400);
            mc.Cancel("active-cancel");
            mc.Process(F((1, 600, 450, true, true), (2, 900, 450, true, true)), 560);
            mc.Process(F(), 600);
            Check(mcEvents.Count == 0, "Aktif temas sırasında Cancel ilk hareketi bastırmalı");

            mc.Process(F((1, 300, 450, true, true), (2, 1200, 450, true, true)), 700);
            mc.Process(F((1, 600, 450, true, true), (2, 900, 450, true, true)), 860);
            mc.Process(F(), 900);
            Check(mcEvents.Count == 1 && mcEvents[0].Fingers == 2 && mcEvents[0].Kind == MultiFingerKind.Pinch,
                $"Tüm parmaklar kalktıktan sonraki 2F Pinch algılanmalı (count={mcEvents.Count})");

            // c) Idle Cancel on TipTapDetector must NOT swallow the next 1+1 right TipTap
            var det = new TipTapDetector();
            var ttEvents = new List<SwipeDirection>();
            det.Recognized += d => ttEvents.Add(d);

            det.Cancel("mode-change");
            det.Process(F((1, 500, 500, true, true)), 1000);
            det.Process(F((1, 505, 502, true, true), (2, 700, 500, true, true)), 1070);
            det.Process(F((1, 505, 502, true, true), (2, 704, 502, true, true)), 1120);
            det.Process(F((1, 506, 502, true, true)), 1160);
            det.Process(F(), 1200);
            Check(ttEvents.Count == 1 && ttEvents[0] == SwipeDirection.Right,
                $"Idle Cancel sonrası ilk sağ TipTap algılanmalı (count={ttEvents.Count})");

            // d) Active Cancel on TipTapDetector must still suppress until all fingers lift
            ttEvents.Clear();
            det.Process(F((1, 500, 500, true, true)), 1300);
            det.Cancel("active-cancel");
            det.Process(F((1, 505, 502, true, true), (2, 700, 500, true, true)), 1370);
            det.Process(F((1, 506, 502, true, true)), 1420);
            det.Process(F(), 1460);
            Check(ttEvents.Count == 0, "Aktif temas sırasında TipTap Cancel hareketi bastırmalı");

            det.Process(F((1, 500, 500, true, true)), 1500);
            det.Process(F((1, 505, 502, true, true), (2, 700, 500, true, true)), 1570);
            det.Process(F((1, 505, 502, true, true), (2, 704, 502, true, true)), 1620);
            det.Process(F((1, 506, 502, true, true)), 1660);
            det.Process(F(), 1700);
            Check(ttEvents.Count == 1 && ttEvents[0] == SwipeDirection.Right,
                $"Tüm parmaklar kalktıktan sonraki sağ TipTap algılanmalı (count={ttEvents.Count})");
        });
        Case("macro_failure_bundle_captures_report_hints_and_prunes_retention", () => {
            string tempRoot = Path.Combine(Path.GetTempPath(), "ct_fail_bundle_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                var target = new WindowsWindowTarget(101, 202, 0, @"C:\Users\Test\AppData\Local\Discord\Discord.exe", "Chrome_WidgetWin_1", "Discord");
                var macro = new AutomationMacroDefinition
                {
                    Id = "discord_mesaj",
                    Name = "Discord Mesaj",
                    Target = new AutomationTarget(AutomationTechnology.Windows, Windows: target)
                };
                var run = new AutomationRunResult(
                    AutomationStatus.Failed,
                    "Discord mesaj kutusu 15 sn içinde hazır olmadı (zaman aşımı).",
                    new[] { new AutomationStepResult(1, AutomationStatus.Failed, "Zaman aşımı", false) })
                {
                    IdentityMismatch = IdentityMismatch.WindowMissing
                };
                var provider = new FakeFailureSnapshotProvider(
                    new FailureWindowInfo(999, "Discord Updater", "#32770", 303, "Update", @"C:\Discord\Update.exe",
                        100, 100, 320, 260, false, false, 0, true, 999, 999, 0),
                    new[] { new FailureVisibleWindow(999, "Discord Updater", "#32770", "Update", 100, 100, 320, 260, false) },
                    "Window | \"Discord Updater\" [100,100,320x260]",
                    new byte[] { 137, 80, 78, 71, 1, 2, 3, 4 });

                var t0 = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
                var s1 = MacroFailureBundle.CaptureCore(tempRoot, macro, TriggerRef.Tap(3, 1), run, provider, t0, maxRetained: 2, selfElevatedOverride: false);
                Check(s1 != null && Directory.Exists(s1.FolderPath), "Hata paketi klasörü oluşturulmalı");
                Check(File.Exists(Path.Combine(s1!.FolderPath, "report.json")), "report.json yazılmalı");
                Check(File.Exists(Path.Combine(s1.FolderPath, "uia_summary.txt")), "uia_summary.txt yazılmalı");
                Check(File.Exists(Path.Combine(s1.FolderPath, "screen.png")), "screen.png yazılmalı");

                string reportJson = File.ReadAllText(Path.Combine(s1.FolderPath, "report.json"));
                Check(reportJson.Contains("UIPI:", StringComparison.Ordinal), "Yükseltilmiş pencere için UIPI ipucu üretilmeli");
                Check(reportJson.Contains("320×260", StringComparison.Ordinal), "Küçük splash pencere ipucu üretilmeli");
                Check(reportJson.Contains("Focus mismatch", StringComparison.Ordinal), "Odak uyuşmazlığı ipucu üretilmeli");
                Check(reportJson.Contains("WindowMissing", StringComparison.Ordinal), "IdentityMismatch kaydedilmeli");

                // Create 4 bundles; maxRetained=2 keeps only the 2 newest
                MacroFailureBundle.CaptureCore(tempRoot, macro, TriggerRef.Tap(3, 1), run, provider, t0.AddSeconds(1), maxRetained: 2, selfElevatedOverride: false);
                MacroFailureBundle.CaptureCore(tempRoot, macro, TriggerRef.Tap(3, 1), run, provider, t0.AddSeconds(2), maxRetained: 2, selfElevatedOverride: false);
                MacroFailureBundle.CaptureCore(tempRoot, macro, TriggerRef.Tap(3, 1), run, provider, t0.AddSeconds(3), maxRetained: 2, selfElevatedOverride: false);

                var listed = MacroFailureBundle.ListRecent(tempRoot, limit: 8);
                Check(Directory.GetDirectories(tempRoot).Length == 2 && listed.Length == 2,
                    $"Eski hata paketleri budanmalı (kalan={listed.Length})");
                Check(string.CompareOrdinal(listed[0].FolderName, listed[1].FolderName) > 0,
                    "ListRecent en yeniden eskiye sıralamalı");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        });
        Case("windows_draft_clears_target_when_last_step_removed", () => {
            var target = new WindowsWindowTarget(101, 202, 0, @"C:\Windows\explorer.exe", "CabinetWClass", "Explorer");
            var sel1 = new WindowsElementSelector("1.1", "btn1", "Button", "Button", "Tamam");
            var sel2 = new WindowsElementSelector("1.2", "btn2", "Button", "Button", "Iptal");
            var el1 = new WindowsElementInfo("k1", null, 1, "Tamam", "Button", sel1, new Rectangle(10, 10, 40, 20), false, false, "invoke")
            {
                RecordCheck = new WindowsRecordCheck(target, sel1, true, "ok"),
                Actions = new() { WindowsStepKind.InvokeElement }
            };
            var el2 = new WindowsElementInfo("k2", null, 1, "Iptal", "Button", sel2, new Rectangle(60, 10, 40, 20), false, false, "invoke")
            {
                RecordCheck = new WindowsRecordCheck(target, sel2, true, "ok"),
                Actions = new() { WindowsStepKind.InvokeElement }
            };

            var d1 = new WindowsDraft();
            d1.Record(target, el1);
            d1.Record(target, el2);
            d1.SetBringToFront(true);
            d1.Select(0);
            d1.RemoveSelected();
            Check(d1.Steps.Count == 1 && d1.Target != null, "Target must remain while steps stay");
            d1.RemoveSelected();
            Check(d1.Steps.Count == 0 && d1.Target == null && !d1.BringToFrontBeforeRun, "RemoveSelected on last step must clear Target");

            var d2 = new WindowsDraft();
            d2.Record(target, el1);
            d2.RemoveBlock(0);
            Check(d2.Steps.Count == 0 && d2.Target == null, "RemoveBlock on last step must clear Target");
        });
        Case("ghost_foreground_window_state_and_ocr_bypass", () => {
            var target = new WindowsWindowTarget(2000, 501, 0, @"C:\Apps\Spotify.exe", "Chrome_WidgetWin_1", "Spotify");
            var baseDef = new AutomationMacroDefinition
            {
                Id = "ghost-1",
                Name = "Ghost",
                Target = AutomationMapping.Target(target),
                BringToFrontBeforeRun = true,
                ExecutionPolicy = ExecutionPolicy.ForegroundAllowedExplicitly,
                Steps = new() { new AutomationStep(WindowsStepKind.InvokeElement, null, "") }
            };
            Check(!WindowsRunWindowState.HasVisualOrOcrStep(baseDef), "Saf UIA makrosunda görsel/OCR algılanmamalı");

            var imageDef = new AutomationMacroDefinition
            {
                Id = "ghost-2",
                Name = "Img",
                Target = AutomationMapping.Target(target),
                Steps = new() { new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("image.click", new() { ["target"] = "x" }).ToJson()) }
            };
            Check(WindowsRunWindowState.HasVisualOrOcrStep(imageDef), "image.click adımı görsel/OCR olarak algılanmalı");

            var ocrDef = new AutomationMacroDefinition
            {
                Id = "ghost-3",
                Name = "Ocr",
                Target = AutomationMapping.Target(target),
                Steps = new() { new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("screen.readText", new()).ToJson()) }
            };
            Check(WindowsRunWindowState.HasVisualOrOcrStep(ocrDef), "screen.readText adımı görsel/OCR olarak algılanmalı");

            // Minimized + background: alpha -> restore focus -> minimize -> restore alpha
            var minNative = new FakeGhostRunNative { Foreground = (IntPtr)1000, IsTargetMinimized = true, PrevZOrder = (IntPtr)999 };
            using (var ws = new WindowsRunWindowState(true, minNative, monitor: false, ghostForeground: true))
            {
                ws.PrepareGhostForeground(target);
                Check(minNative.Calls.SequenceEqual(new[] { "setAlpha" }), "Hayalet opaklık uygulanmalı");
                minNative.Foreground = (IntPtr)2000;
                minNative.IsTargetMinimized = false;
            }
            Check(minNative.Calls.SequenceEqual(new[] { "setAlpha", "returnFocus", "minimize", "restoreAlpha" }),
                "Sıra: setAlpha -> returnFocus -> minimize -> restoreAlpha olmalı; bulunan: " + string.Join(",", minNative.Calls));

            // Background (not minimized): alpha -> restore focus -> restore Z-order -> restore alpha
            var behindNative = new FakeGhostRunNative { Foreground = (IntPtr)1000, IsTargetMinimized = false, PrevZOrder = (IntPtr)777 };
            using (var ws = new WindowsRunWindowState(true, behindNative, monitor: false, ghostForeground: true))
            {
                ws.PrepareGhostForeground(target);
                behindNative.Foreground = (IntPtr)2000;
            }
            Check(behindNative.Calls.SequenceEqual(new[] { "setAlpha", "returnFocus", "zorder:777", "restoreAlpha" }),
                "Sıra: setAlpha -> returnFocus -> zorder:777 -> restoreAlpha olmalı; bulunan: " + string.Join(",", behindNative.Calls));

            // Already-foreground window must not activate ghost mode
            var fgNative = new FakeGhostRunNative { Foreground = (IntPtr)2000, IsTargetMinimized = false };
            using (var ws = new WindowsRunWindowState(true, fgNative, monitor: false, ghostForeground: true))
            {
                ws.PrepareGhostForeground(target);
            }
            Check(fgNative.Calls.Count == 0, "Zaten öndeki pencerede hayalet opaklık uygulanmamalı");

            // Opacity must be restored even if the user switches windows mid-run
            var switchNative = new FakeGhostRunNative { Foreground = (IntPtr)1000, IsTargetMinimized = false };
            using (var ws = new WindowsRunWindowState(true, switchNative, monitor: false, ghostForeground: true))
            {
                ws.PrepareGhostForeground(target);
                switchNative.Foreground = (IntPtr)3000;
                ws.Observe();
            }
            Check(switchNative.Calls.SequenceEqual(new[] { "setAlpha", "restoreAlpha" }),
                "Odak değişse bile restoreAlpha her koşulda çağrılmalı; bulunan: " + string.Join(",", switchNative.Calls));
        });
        Case("micro_handoff_human_yield_chromium_drain_and_cursor_restore", () => {
            var chromeTarget = new WindowsWindowTarget(2000, 501, 0, @"C:\Apps\Spotify.exe", "Chrome_WidgetWin_1", "Spotify");

            // Human-Yield: mouse held on first 2 checks -> 2x Sleep(15), exits on 3rd check.
            var yieldNative = new FakeMicroHandoffNative { DragChecksBeforeRelease = 2, Foreground = (IntPtr)1000 };
            using (var ws = new WindowsRunWindowState(true, yieldNative, monitor: false))
            {
                ws.WaitHumanYield(default);
            }
            Check(yieldNative.SleepCalls.SequenceEqual(new[] { 15, 15 }),
                "Human-Yield tam 2 kez Sleep(15) çağırmalı; bulunan: " + string.Join(",", yieldNative.SleepCalls));

            // Chromium + ElementCenterClick: drain Sleep -> SetCursorPos -> ReturnFocus -> Minimize
            var clickNative = new FakeMicroHandoffNative { Foreground = (IntPtr)1000, IsTargetMinimized = true, CursorX = 123, CursorY = 456 };
            using (var ws = new WindowsRunWindowState(true, clickNative, monitor: false))
            {
                ws.Track(chromeTarget);
                clickNative.Foreground = (IntPtr)2000;
                clickNative.IsTargetMinimized = false;
                ws.Outcome(
                    new AutomationStep(WindowsStepKind.InvokeElement, null, ""),
                    new AutomationActionResult(AutomationStatus.Verified, "ok", true) { Method = WindowsActionMethod.ElementCenterClick });
            }
            int drainIdx = clickNative.Events.FindIndex(e => e.StartsWith("sleep:"));
            int cursorIdx = clickNative.Events.IndexOf("setCursor:123,456");
            int focusIdx = clickNative.Events.IndexOf("returnFocus");
            int minIdx = clickNative.Events.IndexOf("minimize");
            Check(drainIdx >= 0 && cursorIdx > drainIdx && focusIdx > cursorIdx && minIdx > focusIdx,
                "Sıra sleep(IPC) -> setCursor -> returnFocus -> minimize olmalı; bulunan: " + string.Join(",", clickNative.Events));

            // Pure UIA Invoke must not touch the cursor
            var invokeNative = new FakeMicroHandoffNative { Foreground = (IntPtr)1000, IsTargetMinimized = false, CursorX = 50, CursorY = 60 };
            using (var ws = new WindowsRunWindowState(true, invokeNative, monitor: false))
            {
                ws.Track(chromeTarget);
                invokeNative.Foreground = (IntPtr)2000;
                ws.Outcome(
                    new AutomationStep(WindowsStepKind.InvokeElement, null, ""),
                    new AutomationActionResult(AutomationStatus.Verified, "ok", true) { Method = WindowsActionMethod.Invoke });
            }
            Check(!invokeNative.Events.Any(e => e.StartsWith("setCursor:")),
                "Saf UIA Invoke sonrası kullanıcı imlecine dokunulmamalı; bulunan: " + string.Join(",", invokeNative.Events));
        });
        Case("destructive_guard_keywords_red_icon_and_context_classification", () => {
            static byte[] SolidPng(Color color)
            {
                using var bmp = new Bitmap(24, 24);
                using (var g = Graphics.FromImage(bmp)) g.Clear(color);
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }

            foreach (string term in new[] { "Sil", "Ödemeyi Onayla", "Delete", "Submit" })
            {
                var r = DestructiveGuard.Evaluate(term, null, null, null, "Button", false, false);
                Check(r.Level == ActionRiskLevel.Blocked && !DestructiveGuard.AllowsPhysicalFallback(r),
                    $"Yıkıcı kelime '{term}' Blocked olmalı; bulunan: {r.Level}/{r.Reason}");
            }

            foreach (string safeName in new[] { "Beğenilen Şarkılar çalma listesine ekle", "Bitti" })
            {
                var r = DestructiveGuard.Evaluate(safeName, null, null, null, "Button", false, false);
                Check(r.Level == ActionRiskLevel.Safe && DestructiveGuard.AllowsPhysicalFallback(r),
                    $"Güvenli buton '{safeName}' Safe olmalı; bulunan: {r.Level}/{r.Reason}");
            }

            byte[] redPng = SolidPng(Color.FromArgb(220, 30, 30));
            byte[] bluePng = SolidPng(Color.FromArgb(30, 100, 220));
            Check(DestructiveGuard.Evaluate("İkon", null, null, null, "Button", false, false, redPng).Level == ActionRiskLevel.Blocked,
                "Doygun kırmızı ikon Blocked olmalı");
            Check(DestructiveGuard.Evaluate("İkon", null, null, null, "Button", false, false, bluePng).Level == ActionRiskLevel.Safe,
                "İsimli mavi ikon Safe olmalı");
            Check(DestructiveGuard.Evaluate("", null, null, null, "Button", false, false, bluePng).Level == ActionRiskLevel.Guarded,
                "İsimsiz mavi ikon Guarded olmalı");

            foreach (string navType in new[] { "TabItem", "CheckBox", "MenuItem" })
                Check(DestructiveGuard.Evaluate("", null, null, null, navType, false, false).Level == ActionRiskLevel.Safe,
                    $"{navType} Safe olmalı");

            Check(DestructiveGuard.Evaluate("Tamam", null, null, "Uyarı", "Button", false, true).Level == ActionRiskLevel.Blocked,
                "Modal dialog içindeki Button Blocked olmalı");
            Check(DestructiveGuard.Evaluate("", null, null, null, "Button", false, false).Level == ActionRiskLevel.Guarded,
                "İsimsiz düz Button Guarded olmalı");
        });
        Case("p0_1_and_p1_10_turkish_english_case_and_unified_debug_dir", () => {
            foreach (string term in new[] { "SIGN OUT", "CONFIRM", "SUBMIT", "PUBLISH", "OVERWRITE", "SİL", "KALDIR", "SIFIRLA" })
            {
                var r = DestructiveGuard.Evaluate(term, null, null, null, "Button", false, false);
                Check(r.Level == ActionRiskLevel.Blocked && !DestructiveGuard.AllowsPhysicalFallback(r),
                    $"Büyük harfli yıkıcı terim '{term}' Blocked olmalı; bulunan: {r.Level}/{r.Reason}");
            }

            Check(AdaptiveSelectorScorer.TextSimilarity("Sign In", "SIGN IN") == 1.0,
                "İngilizce büyük/küçük harf (I/i) TextSimilarity 1.0 olmalı");
            Check(AdaptiveSelectorScorer.TextSimilarity("Kaldır", "KALDIR") == 1.0,
                "Türkçe büyük/küçük harf (I/ı) TextSimilarity 1.0 olmalı");

            string? prevFolder = MacroTrace.Folder;
            string tempTrace = Path.Combine(Path.GetTempPath(), "ct-unified-dbg-" + Guid.NewGuid().ToString("N"));
            try
            {
                MacroTrace.Configure(tempTrace);
                string resolved = UnifiedTargetRouter.ResolveDebugDumpDirectory();
                string expected = Path.Combine(Path.GetFullPath(tempTrace), "unified-debug");
                Check(string.Equals(resolved, expected, StringComparison.OrdinalIgnoreCase),
                    $"UnifiedTargetRouter dump klasörü MacroTrace.Folder altında olmalı; beklenen={expected}, gelen={resolved}");
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(prevFolder)) MacroTrace.Configure(prevFolder);
                else MacroTrace.Shutdown();
                try { if (Directory.Exists(tempTrace)) Directory.Delete(tempTrace, true); } catch { }
            }
        });
        Case("p0_3_unified_visual_target_safety_guard", () => {
            byte[] SolidPng(Color color)
            {
                using var bmp = new Bitmap(16, 16);
                using (var g = Graphics.FromImage(bmp)) g.Clear(color);
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }

            // Mode 2 unnamed icon (Group) must not be blocked
            Check(!WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.ContainerScopedVisual, "", null, "", null, null, "", "Group", false, false, null, out _),
                "Mod 2 isimsiz Group ikonu engellenmemeli");

            // Mode 2/3 must block when a harmless recorded button resolves to a destructive live button
            Check(WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.ContainerScopedVisual, "Beğen", null, "SIGN OUT", null, null, "", "Button", false, false, null, out string reason1)
                && reason1.StartsWith("shifted-keyword:", StringComparison.Ordinal),
                $"Kaymış SIGN OUT hedefi engellenmeli; reason={reason1}");
            Check(WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.WindowRelativeFallback, "Beğen", null, "Sil", null, null, "", "Button", false, false, null, out string reason2)
                && reason2.StartsWith("shifted-keyword:", StringComparison.Ordinal),
                $"Kaymış Sil hedefi engellenmeli; reason={reason2}");

            // An intentionally recorded 'Kaydet' button must not be blocked in Mode 2/3
            Check(!WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.ContainerScopedVisual, "Kaydet", null, "Kaydet", null, null, "", "Button", false, false, null, out _),
                "Bilerek kaydedilmiş 'Kaydet' düğmesi engellenmemeli");

            // UiaPrimaryWithShadow fallback must block DELETE or red templates
            Check(WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.UiaPrimaryWithShadow, "DELETE", null, "DELETE", null, null, "", "Button", false, false, null, out string reason3)
                && reason3.StartsWith("keyword:", StringComparison.Ordinal),
                $"Shadow fallback DELETE hedefi engellenmeli; reason={reason3}");
            byte[] redPng = SolidPng(Color.FromArgb(220, 30, 30));
            Check(WindowsUiaDriver.ShouldBlockUnifiedVisualTarget(
                UnifiedTargetMode.UiaPrimaryWithShadow, "İkon", null, "İkon", null, null, "", "Button", false, false, redPng, out string reason4)
                && reason4 == "red-icon-fill",
                $"Shadow fallback kırmızı ikon hedefi engellenmeli; reason={reason4}");
        });
        Case("p1_2_and_p1_3_power_reset_and_three_finger_drag_safety_release", () => {
            static TouchpadReport DevFrame(IntPtr device, params (int id, float x, float y, bool touch, bool conf)[] c)
                => new(device, c.Select(t => new TouchpadContact(t.id, new PointF2D(t.x, t.y), t.touch, t.conf)).ToList(), c.Length, false, false, false, true);

            IntPtr dev = new(0x5555);
            var fake = new FakeThreeFingerMouseOutput();
            var drag = new ThreeFingerDragEngine(fake);
            var prevDrag = Program.ReplaceThreeFingerDragForTest(drag);
            bool prevPassive = Program.OnboardingPassiveMode;
            bool prevAutoEnable = Program.AutoEnableOnFirstTouchForTest;
            try
            {
                Program.OnboardingPassiveMode = false;
                Program.SetAutoEnableForTest(false);
                Program.HybridEngine.Reset();

                // StatusChange must not reset HybridEngine; Suspend must reset it
                Program.HybridEngine.ObserveFrame(DevFrame(dev, (1, 100, 100, true, true)), _ => HybridZoneMode.Aktif, 100);
                Check(Program.HybridEngine.BirthPositionCount > 0, "ObserveFrame sonrası BirthPositionCount > 0 olmalı");
                Check(!Program.ApplyPowerModeChange(PowerModes.StatusChange) && Program.HybridEngine.BirthPositionCount > 0,
                    "StatusChange HybridEngine durumunu sıfırlamamalı");
                Check(Program.ApplyPowerModeChange(PowerModes.Suspend)
                    && Program.HybridEngine.BirthPositionCount == 0
                    && Program.HybridEngine.State == HybridSessionState.Idle,
                    "Suspend HybridEngine durumunu sıfırlamalı");

                // DeviceRemoved while device selected and 3-finger drag active -> ForceRelease
                Program.AcceptReport(DevFrame(dev, (1, 400, 400, true, true)));
                drag.Process(DevFrame(dev, (1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), 200);
                drag.Process(DevFrame(dev, (1, 440, 410, true, true), (2, 540, 410, true, true), (3, 640, 410, true, true)), 220);
                Check(drag.IsButtonHeld && fake.DownCount == 1 && fake.UpCount == 0, "İlk sürükleme başlamalı");
                Program.HandleDeviceRemovedForTest(dev);
                Check(!drag.IsButtonHeld && fake.UpCount == 1, "DeviceRemoved sol tuşu bırakmalı");

                // Early return in OnboardingPassiveMode calls ForceRelease
                drag.Process(DevFrame(dev, (1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), 300);
                drag.Process(DevFrame(dev, (1, 440, 410, true, true), (2, 540, 410, true, true), (3, 640, 410, true, true)), 320);
                Check(drag.IsButtonHeld && fake.DownCount == 2 && fake.UpCount == 1, "İkinci sürükleme başlamalı");
                Program.OnboardingPassiveMode = true;
                Program.AcceptReport(DevFrame(dev, (1, 450, 410, true, true)));
                Check(!drag.IsButtonHeld && fake.UpCount == 2, "OnboardingPassiveMode erken dönüşü sol tuşu bırakmalı");

                // AcceptReport calls ForceRelease if drag is active while ThreeFingerDragActive is false
                Program.OnboardingPassiveMode = false;
                drag.Process(DevFrame(dev, (1, 400, 400, true, true), (2, 500, 400, true, true), (3, 600, 400, true, true)), 400);
                drag.Process(DevFrame(dev, (1, 440, 410, true, true), (2, 540, 410, true, true), (3, 640, 410, true, true)), 420);
                Check(drag.IsButtonHeld && fake.DownCount == 3 && fake.UpCount == 2, "Üçüncü sürükleme başlamalı");
                Check(!Program.ThreeFingerDragActive, "Başsız testte ThreeFingerDragActive false olmalı");
                Program.AcceptReport(DevFrame(dev, (1, 450, 410, true, true)));
                Check(!drag.IsButtonHeld && fake.UpCount == 3, "ThreeFingerDragActive düştüğünde AcceptReport sol tuşu bırakmalı");
            }
            finally
            {
                Program.OnboardingPassiveMode = prevPassive;
                Program.SetAutoEnableForTest(prevAutoEnable);
                Program.HybridEngine.Reset();
                Program.HandleDeviceRemovedForTest(dev);
                Program.ReplaceThreeFingerDragForTest(prevDrag);
            }
        });
        Case("p1_8_hold_armed_transition_clears_ptt_and_dispatched_state", () => {
            Check(Program.Mode != CalismaModu.Etkin, "Bu test Etkin modda dikte kısayolu göndermemeli");
            using var canvas = new CanvasForm(false);
            long t = 2000;
            canvas.InputClock = () => t;

            // Hold -> Drawing transition clears _pttHoldRegion and _holdDispatchedRegion
            canvas.ProcessExternalTouch(750, 450, true);
            canvas.SeedHoldStateForTest(6, 2);
            t += 20;
            canvas.ProcessExternalTouch(950, 450, true);
            Check(canvas.PttHoldRegionForTest == 0 && canvas.HoldDispatchedRegionForTest == 0,
                $"Drawing geçişi hold durumunu temizlemeli (ptt={canvas.PttHoldRegionForTest}, hold={canvas.HoldDispatchedRegionForTest})");
            t += 20;
            canvas.ProcessExternalTouch(950, 450, false);

            // Hold -> LeftEdge transition clears them too
            t += 50;
            canvas.ProcessExternalTouch(40, 500, true);
            canvas.SeedHoldStateForTest(1, 1);
            t += 20;
            canvas.ProcessExternalTouch(40, 430, true);
            Check(canvas.PttHoldRegionForTest == 0 && canvas.HoldDispatchedRegionForTest == 0,
                $"LeftEdge geçişi hold durumunu temizlemeli (ptt={canvas.PttHoldRegionForTest}, hold={canvas.HoldDispatchedRegionForTest})");
            t += 20;
            canvas.ProcessExternalTouch(40, 430, false);

            // CancelContact with no active contact clears stale hold state
            canvas.SeedHoldStateForTest(3, 3);
            canvas.CancelContact("test");
            Check(canvas.PttHoldRegionForTest == 0 && canvas.HoldDispatchedRegionForTest == 0,
                "CancelContact temas yokken de bayat hold durumunu temizlemeli");
        });
        Case("p1_22_failure_bundle_redacts_urls_and_secrets_in_report_and_uia", () => {
            string tempRoot = Path.Combine(Path.GetTempPath(), "ct_p1_22_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                const string sensitiveUrl = "https://admin:topsecret@example.com/login?token=abc123";
                const string dialogText = "(\"gizli diyalog\")";
                const string domErr = "DOM command failed: secret-body";
                byte[] pngBytes = { 137, 80, 78, 71, 9, 8, 7, 6 };

                var macro = new AutomationMacroDefinition
                {
                    Id = "p1_22_macro",
                    Name = $"Macro {sensitiveUrl}",
                    Target = new AutomationTarget(
                        AutomationTechnology.Windows,
                        new WindowsWindowTarget(10, 20, 30, @"C:\App\Demo.exe", "DemoClass", "Demo"))
                };
                var run = new AutomationRunResult(
                    AutomationStatus.Failed,
                    $"Hata {dialogText} {domErr}",
                    new[] { new AutomationStepResult(1, AutomationStatus.Failed, $"Adım {sensitiveUrl}", false) });
                var provider = new FakeFailureSnapshotProvider(
                    new FailureWindowInfo(111, $"Başlık {sensitiveUrl}", "DemoClass", 222, "Demo", @"C:\App\Demo.exe",
                        0, 0, 800, 600, false, false, 0, false, 111, 111, 0),
                    new[] { new FailureVisibleWindow(111, $"Görünür {dialogText}", "DemoClass", "Demo", 0, 0, 800, 600, false) },
                    $"Button | \"{sensitiveUrl} {dialogText} {domErr}\"",
                    pngBytes);

                var summary = MacroFailureBundle.CaptureCore(
                    tempRoot, macro, TriggerRef.Tap(1, 1), run, provider,
                    new DateTime(2026, 12, 27, 16, 0, 0, DateTimeKind.Utc),
                    maxRetained: 2, selfElevatedOverride: false);
                Check(summary != null, "Hata paketi oluşturulmalı");

                byte[] savedPng = File.ReadAllBytes(Path.Combine(summary!.FolderPath, "screen.png"));
                Check(savedPng.SequenceEqual(pngBytes), "screen.png baytları değiştirilmeden korunmalı");

                string reportJson = File.ReadAllText(Path.Combine(summary.FolderPath, "report.json"), System.Text.Encoding.UTF8);
                string uiaText = File.ReadAllText(Path.Combine(summary.FolderPath, "uia_summary.txt"), System.Text.Encoding.UTF8);

                foreach (string forbidden in new[] { "topsecret", "token=abc123", "gizli diyalog", "secret-body" })
                {
                    Check(!reportJson.Contains(forbidden, StringComparison.Ordinal),
                        $"report.json hassas veri içermemeli: {forbidden}");
                    Check(!uiaText.Contains(forbidden, StringComparison.Ordinal),
                        $"uia_summary.txt hassas veri içermemeli: {forbidden}");
                }
                Check(reportJson.Contains("https://example.com/login", StringComparison.Ordinal)
                    && uiaText.Contains("https://example.com/login", StringComparison.Ordinal),
                    "Temizlenmiş URL yolu korunmalı");
                Check(reportJson.Contains("[dialog text redacted]", StringComparison.Ordinal)
                    && uiaText.Contains("[dialog text redacted]", StringComparison.Ordinal),
                    "Diyalog metni redakte edilmeli");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        });
        Case("p1_12_winrt_ocr_matched_bounds_targets_word_span_not_full_line", () => {
            var line1 = new OcrWordBox[]
            {
                new("İptal", 10, 20, 60, 24),
                new("Sil", 200, 20, 40, 24)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(line1, "Sil", out double minX1, out _, out double maxX1, out _)
                && minX1 == 200 && maxX1 == 240,
                $"Sil yalnız kendi kelimesini hedeflemeli; gelen=[{minX1},{maxX1}]");

            var line2 = new OcrWordBox[]
            {
                new("Dosyayı", 10, 10, 70, 20),
                new("Kalıcı", 90, 10, 60, 20),
                new("Sil", 160, 10, 40, 20),
                new("İptal", 250, 10, 50, 20)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(line2, "Kalıcı Sil", out double minX2, out _, out double maxX2, out _)
                && minX2 == 90 && maxX2 == 200,
                $"Çok kelimeli eşleşme yalnız ilgili aralığı kapsamalı; gelen=[{minX2},{maxX2}]");

            var line3 = new OcrWordBox[]
            {
                new("İptal", 10, 10, 50, 20),
                new("Kay", 120, 10, 30, 20),
                new("det", 150, 10, 30, 20)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(line3, "Kaydet", out double minX3, out _, out double maxX3, out _)
                && minX3 == 120 && maxX3 == 180,
                $"Bölünmüş kelime eşleşmesi birleşik aralığı kapsamalı; gelen=[{minX3},{maxX3}]");
        });
        Case("p2_15_extended_virtual_keys_set_extended_flag", () => {
            ushort[] extended = { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E };
            foreach (ushort vk in extended)
            {
                uint downFlags = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(vk, 0, false, false));
                uint upFlags = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(vk, 0, false, true));
                Check(downFlags == 0x01u, $"VK 0x{vk:X2} down flag 0x01 olmalı; gelen=0x{downFlags:X2}");
                Check(upFlags == 0x03u, $"VK 0x{vk:X2} up flag 0x03 olmalı; gelen=0x{upFlags:X2}");
            }

            foreach (ushort vk in new ushort[] { 'A', 0x0D })
            {
                uint downFlags = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(vk, 0, false, false));
                uint upFlags = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(vk, 0, false, true));
                Check(downFlags == 0x00u, $"Normal VK 0x{vk:X2} down flag 0x00 olmalı; gelen=0x{downFlags:X2}");
                Check(upFlags == 0x02u, $"Normal VK 0x{vk:X2} up flag 0x02 olmalı; gelen=0x{upFlags:X2}");
            }

            uint uniDown = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(0, (ushort)'ş', true, false));
            uint uniUp = WindowsUiaDriver.BuildKeyboardInputFlags(new KeyboardStroke(0, (ushort)'ş', true, true));
            Check(uniDown == 0x04u && uniUp == 0x06u, $"Unicode flag 0x04/0x06 olmalı; gelen=0x{uniDown:X2}/0x{uniUp:X2}");
        });
        Case("p2_14_web_readiness_stop_button_matching_avoids_false_positives", () => {
            foreach (string positive in new[] { "Stop", "Durdur", "Stop loading this page", "Bu sayfayı yüklemeyi durdur" })
                Check(WebReadinessProbe.MatchesStopButtonName(positive), $"'{positive}' yükleme durdur butonu sayılmalı");

            foreach (string negative in new[] { "Stop recording", "Stop video", "Durdur ve kaydet", "Stop timer" })
                Check(!WebReadinessProbe.MatchesStopButtonName(negative), $"'{negative}' yanlış pozitif üretmemeli");
        });
        Case("p2_3_audio_edge_trailing_flush_and_failure_keeps_last_sent", () => {
            using var canvas = new CanvasForm(false);
            canvas.ResetAudioEdgeStateForTest();

            // Failed write must not update _lastSentAudioEdgeInt
            var failDone = new System.Threading.ManualResetEventSlim(false);
            var attempts = new System.Collections.Concurrent.ConcurrentQueue<int>();
            canvas.AudioEdgeWriterForTest = (_, _, _, pct) =>
            {
                attempts.Enqueue(pct);
                failDone.Set();
                return false;
            };
            canvas.FlushAudioEdgeWriteForTest(40, force: true);
            Check(failDone.Wait(2000), "Başarısız yazım denemesi çalışmalı");
            Check(System.Threading.SpinWait.SpinUntil(() => canvas.LastSentAudioEdgeIntForTest == -1, 200)
                && canvas.LastSentAudioEdgeIntForTest == -1,
                $"Başarısız yazım sonrası _lastSentAudioEdgeInt -1 kalmalı; gelen={canvas.LastSentAudioEdgeIntForTest}");

            // Trailing target received during an in-flight write must flush from queue
            canvas.ResetAudioEdgeStateForTest();
            var enteredFirst = new System.Threading.ManualResetEventSlim(false);
            var releaseFirst = new System.Threading.ManualResetEventSlim(false);
            var written = new System.Collections.Concurrent.ConcurrentQueue<int>();
            int callNo = 0;
            canvas.AudioEdgeWriterForTest = (_, _, _, pct) =>
            {
                int n = System.Threading.Interlocked.Increment(ref callNo);
                written.Enqueue(pct);
                if (n == 1)
                {
                    enteredFirst.Set();
                    releaseFirst.Wait(2000);
                }
                return true;
            };
            canvas.FlushAudioEdgeWriteForTest(30, force: true);
            Check(enteredFirst.Wait(2000), "İlk yazım worker içine girmeli");
            canvas.FlushAudioEdgeWriteForTest(75, force: true);
            releaseFirst.Set();
            Check(System.Threading.SpinWait.SpinUntil(() => canvas.LastSentAudioEdgeIntForTest == 75, 2000),
                $"Trailing flush sonrası LastSentAudioEdgeInt 75 olmalı; gelen={canvas.LastSentAudioEdgeIntForTest}");
            var arr = written.ToArray();
            Check(arr.Contains(30) && arr.Contains(75), $"Hem 30 hem 75 yazılmalı; gelen=[{string.Join(",", arr)}]");
        });
        Case("subwave_2b_audio_edge_target_switch_and_cancel_isolation_fix50", () => {
            using var canvas = new CanvasForm(false);
            canvas.ResetAudioEdgeStateForTest();

            // 1) Mic %30 in flight -> switch target to AppB %75: must write (Mic, 30) then (AppB, 75), NEVER (Mic, 75).
            var micEntered = new System.Threading.ManualResetEventSlim(false);
            var micRelease = new System.Threading.ManualResetEventSlim(false);
            var calls = new System.Collections.Concurrent.ConcurrentQueue<(bool SysMic, int Flow, string Proc, int Pct)>();
            int seq = 0;
            canvas.AudioEdgeWriterForTest = (sysMic, flow, proc, pct) =>
            {
                int n = System.Threading.Interlocked.Increment(ref seq);
                calls.Enqueue((sysMic, flow, proc, pct));
                if (n == 1)
                {
                    micEntered.Set();
                    micRelease.Wait(2000);
                }
                return true;
            };
            canvas.FlushAudioEdgeWriteForTest(30, force: true, sysMic: true, dataFlow: 1, proc: "");
            Check(micEntered.Wait(2000), "First mic write must enter worker.");
            canvas.FlushAudioEdgeWriteForTest(75, force: true, sysMic: false, dataFlow: 0, proc: "AppB");
            micRelease.Set();
            Check(System.Threading.SpinWait.SpinUntil(() => calls.Count == 2, 2000),
                $"Both mic(30) and AppB(75) must be written; count={calls.Count}.");
            var callArr = calls.ToArray();
            Check(callArr[0] == (true, 1, "", 30) && callArr[1] == (false, 0, "AppB", 75),
                $"Target switch must preserve per-target identity; got [{string.Join(", ", callArr)}].");

            // 2) Same percentage on a different target (AppB %30 -> AppA %30) must NOT be suppressed.
            canvas.ResetAudioEdgeStateForTest();
            var samePctCalls = new System.Collections.Concurrent.ConcurrentQueue<(string Proc, int Pct)>();
            canvas.AudioEdgeWriterForTest = (_, _, proc, pct) =>
            {
                samePctCalls.Enqueue((proc, pct));
                return true;
            };
            canvas.FlushAudioEdgeWriteForTest(30, force: true, sysMic: false, dataFlow: 0, proc: "AppB");
            Check(System.Threading.SpinWait.SpinUntil(() => samePctCalls.Count == 1, 2000), "AppB 30% must be written.");
            canvas.FlushAudioEdgeWriteForTest(30, force: true, sysMic: false, dataFlow: 0, proc: "AppA");
            Check(System.Threading.SpinWait.SpinUntil(() => samePctCalls.Count == 2, 2000), "AppA 30% must be written despite identical pct.");
            var spArr = samePctCalls.ToArray();
            Check(spArr[0] == ("AppB", 30) && spArr[1] == ("AppA", 30),
                $"Expected AppB(30) then AppA(30); got [{string.Join(", ", spArr)}].");

            // 3) Failure on first target + Reset must drop stale pending writes.
            canvas.ResetAudioEdgeStateForTest();
            var failEntered = new System.Threading.ManualResetEventSlim(false);
            var failRelease = new System.Threading.ManualResetEventSlim(false);
            var afterFail = new System.Collections.Concurrent.ConcurrentQueue<(string Proc, int Pct)>();
            int failSeq = 0;
            canvas.AudioEdgeWriterForTest = (_, _, proc, pct) =>
            {
                int n = System.Threading.Interlocked.Increment(ref failSeq);
                afterFail.Enqueue((proc, pct));
                if (n == 1)
                {
                    failEntered.Set();
                    failRelease.Wait(2000);
                    return false;
                }
                return true;
            };
            canvas.FlushAudioEdgeWriteForTest(20, force: true, sysMic: false, dataFlow: 0, proc: "AppX");
            Check(failEntered.Wait(2000), "Failing write must start.");
            canvas.FlushAudioEdgeWriteForTest(90, force: true, sysMic: false, dataFlow: 0, proc: "AppX");
            canvas.ResetAudioEdgeStateForTest();
            failRelease.Set();
            System.Threading.Thread.Sleep(120);
            Check(afterFail.Count == 1 && canvas.LastSentAudioEdgeIntForTest == -1,
                $"Reset must discard pending stale write; count={afterFail.Count}, lastSent={canvas.LastSentAudioEdgeIntForTest}.");
        });
        Case("subwave_2b_dynamic_bar_keyboard_gate_blocks_games_diagnostic_and_exit_fix52", () => {
            var gameCtx = new TriggerContext(100, 123, 1, @"C:\Program Files (x86)\Steam\steamapps\common\FakeGame\game.exe", "", IdentityReadState.Known, IdentityReadState.Absent);
            var appCtx = new TriggerContext(200, 456, 1, @"C:\Windows\System32\notepad.exe", "", IdentityReadState.Known, IdentityReadState.Absent);

            Check(Program.CheckDynamicBarKeyboardGate(
                CalismaModu.Etkin, false, false, false, true, gameCtx, (IntPtr)100,
                ctx => GameGuard.Evaluate(false, true, false, ctx.ExecutablePath)) != null,
                "Dynamic Bar keyboard gate must block fullscreen games when game guard is enabled.");
            Check(Program.CheckDynamicBarKeyboardGate(
                CalismaModu.Etkin, false, false, false, false, gameCtx, (IntPtr)100,
                ctx => GameGuard.Evaluate(true, true, false, ctx.ExecutablePath)) == null,
                "Dynamic Bar keyboard gate must respect gameGuardEnabled=false.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Tani, false, false, false, false, appCtx, (IntPtr)200) != null,
                "Dynamic Bar keyboard gate must block Diagnostic mode.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Duraklatildi, false, false, false, false, appCtx, (IntPtr)200) != null,
                "Dynamic Bar keyboard gate must block Paused mode.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Etkin, true, false, false, false, appCtx, (IntPtr)200) != null,
                "Dynamic Bar keyboard gate must block during app exit.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Etkin, false, false, true, false, appCtx, (IntPtr)200) != null,
                "Dynamic Bar keyboard gate must block while element picker is armed.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Etkin, false, false, false, false, appCtx, (IntPtr)999) != null,
                "Dynamic Bar keyboard gate must block when foreground window changed.");
            Check(Program.CheckDynamicBarKeyboardGate(CalismaModu.Etkin, false, false, false, true, appCtx, (IntPtr)200) == null,
                "Dynamic Bar keyboard gate must allow normal non-game app with matching foreground.");
        });
        Case("subwave_2d_uia_shadow_fallback_and_click_cancel_contract_fix34_35", () => {
            using var activeCts = new CancellationTokenSource();
            using var canceledCts = new CancellationTokenSource();
            canceledCts.Cancel();

            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new NullReferenceException("boom"), activeCts.Token),
                "NullReferenceException must never fall back to shadow visual click.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new InvalidOperationException("boom"), activeCts.Token),
                "InvalidOperationException must never fall back to shadow visual click.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new ArgumentException("boom"), activeCts.Token),
                "ArgumentException must never fall back to shadow visual click.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new OperationCanceledException(), canceledCts.Token),
                "Outer-canceled OperationCanceledException must never fall back to shadow visual click.");
            Check(WindowsUiaDriver.ShouldFallbackToShadowVisual(new OperationCanceledException(), activeCts.Token),
                "Inner uiaBudget OperationCanceledException with active outer token must allow shadow fallback.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("maybe sent", true) { ElementAbsent = true }, activeCts.Token),
                "MayHaveChangedApplication=true must block shadow fallback.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("wrong target") { ElementAbsent = true, IdentityMismatch = IdentityMismatch.Tab }, activeCts.Token),
                "IdentityMismatch must block shadow fallback.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("not absent") { ElementAbsent = false }, activeCts.Token),
                "ElementAbsent=false must block shadow fallback.");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("absent") { ElementAbsent = true }, canceledCts.Token),
                "Canceled outer token must block shadow fallback.");
            Check(WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("absent") { ElementAbsent = true }, activeCts.Token),
                "True ElementAbsent with no side-effect/mismatch and active token must allow shadow fallback.");

            var desktop = new Rectangle(0, 0, 1920, 1080);
            var origin = new Point(100, 100);
            var targetPt = new Point(500, 300);

            // Cancel during move -> 0 down, 0 up, cursor restored
            using (var cts = new CancellationTokenSource())
            {
                var moves = new List<Point>();
                int downs = 0, ups = 0;
                bool threw = false;
                try
                {
                    WindowsUiaDriver.ClickLeftAndRestoreCursorCore(
                        targetPt, desktop, cts.Token,
                        () => origin,
                        (pt, _) => { moves.Add(pt); if (moves.Count == 1) cts.Cancel(); },
                        (_, isDown) => { if (isDown) downs++; else ups++; },
                        prePressCheck: () => true,
                        postClickWait: _ => { });
                }
                catch (OperationCanceledException) { threw = true; }
                Check(threw && downs == 0 && ups == 0 && moves.Count == 2 && moves[^1] == origin,
                    $"Cancel during move must produce 0 presses and restore cursor; threw={threw}, downs={downs}, ups={ups}, moves={moves.Count}");
            }

            // Target obscured/changed during move -> 0 down, 0 up, cursor restored
            using (var cts = new CancellationTokenSource())
            {
                var moves = new List<Point>();
                int downs = 0, ups = 0;
                bool threw = false;
                try
                {
                    WindowsUiaDriver.ClickLeftAndRestoreCursorCore(
                        targetPt, desktop, cts.Token,
                        () => origin,
                        (pt, _) => moves.Add(pt),
                        (_, isDown) => { if (isDown) downs++; else ups++; },
                        prePressCheck: () => false,
                        postClickWait: _ => { });
                }
                catch (WindowsOperationException) { threw = true; }
                Check(threw && downs == 0 && ups == 0 && moves.Count == 2 && moves[^1] == origin,
                    $"Failed prePressCheck must produce 0 presses and restore cursor; threw={threw}, downs={downs}, ups={ups}, moves={moves.Count}");
            }

            // Cancel after down -> 1 down, 1 up, cursor restored
            using (var cts = new CancellationTokenSource())
            {
                var moves = new List<Point>();
                int downs = 0, ups = 0;
                WindowsUiaDriver.ClickLeftAndRestoreCursorCore(
                    targetPt, desktop, cts.Token,
                    () => origin,
                    (pt, _) => moves.Add(pt),
                    (_, isDown) =>
                    {
                        if (isDown) { downs++; cts.Cancel(); }
                        else ups++;
                    },
                    prePressCheck: () => true,
                    postClickWait: _ => { });
                Check(downs == 1 && ups == 1 && moves.Count == 2 && moves[^1] == origin,
                    $"Cancel after mouse-down must release button once and restore cursor; downs={downs}, ups={ups}, moves={moves.Count}");
            }
        });
        Case("subwave_3a_dynamic_bar_binding_dispatch_and_smtc_fallback_fix51_p1", () => {
            var trigger = TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Right);
            var appA = @"C:\Apps\Alpha\alpha.exe";
            var appB = @"C:\Apps\Beta\beta.exe";
            var ctxA = new TriggerContext(101, 1001, 1, appA, "", IdentityReadState.Known, IdentityReadState.Absent);
            var ctxB = new TriggerContext(102, 1002, 1, appB, "", IdentityReadState.Known, IdentityReadState.Absent);
            var ctxUnknown = new TriggerContext(103, 1003, 1, "", "", IdentityReadState.Unknown, IdentityReadState.Unknown);
            var emptyGestures = new HashSet<string>(StringComparer.Ordinal);
            var macroA = new ProfileMacroReference("mA", ProfileMacroKind.System, "storeA", "Macro A");
            var macroG = new ProfileMacroReference("mG", ProfileMacroKind.System, "storeG", "Macro Global");

            // App-A-specific binding: A -> RunBoundMacro, B -> RunDynamicBar (NoMatch), Unknown -> Suppress
            var docAppA = new ProfileDocument {
                MigrationComplete = true,
                Macros = new List<ProfileMacroReference> { macroA },
                Bindings = new List<BindingDefinition> {
                    new() {
                        Id = "bA",
                        TriggerRef = trigger,
                        MacroId = "mA",
                        Enabled = true,
                        ContextCondition = new ContextCondition(ContextKind.ForegroundApplication, new ApplicationIdentity(ApplicationIdentityKind.ExecutablePath, appA))
                    }
                }
            };
            var resA = ProfileResolver.Resolve(docAppA, trigger, ctxA, emptyGestures);
            Check(resA.Kind == BindingResolutionKind.Selected && CanvasForm.DecideDynamicBarDispatch(resA) == CanvasForm.DynamicBarDispatchDecision.RunBoundMacro,
                $"App A bağlamında özel bağ seçilmeli; got={resA.Kind}");
            var resB = ProfileResolver.Resolve(docAppA, trigger, ctxB, emptyGestures);
            Check(resB.Kind == BindingResolutionKind.NoMatch && CanvasForm.DecideDynamicBarDispatch(resB) == CanvasForm.DynamicBarDispatchDecision.RunDynamicBar,
                $"App B bağlamında NoMatch ile Dynamic Bar çalışmalı; got={resB.Kind}");
            var resUnknown = ProfileResolver.Resolve(docAppA, trigger, ctxUnknown, emptyGestures);
            Check(CanvasForm.DecideDynamicBarDispatch(resUnknown) == CanvasForm.DynamicBarDispatchDecision.Suppress,
                $"Bilinmeyen bağlamda Dynamic Bar bastırılmalı; got={resUnknown.Kind}");

            // Global binding -> RunBoundMacro
            var docGlobal = new ProfileDocument {
                MigrationComplete = true,
                Macros = new List<ProfileMacroReference> { macroG },
                Bindings = new List<BindingDefinition> {
                    new() {
                        Id = "bG",
                        TriggerRef = trigger,
                        MacroId = "mG",
                        Enabled = true,
                        ContextCondition = new ContextCondition(ContextKind.Global)
                    }
                }
            };
            var resG = ProfileResolver.Resolve(docGlobal, trigger, ctxB, emptyGestures);
            Check(resG.Kind == BindingResolutionKind.Selected && CanvasForm.DecideDynamicBarDispatch(resG) == CanvasForm.DynamicBarDispatchDecision.RunBoundMacro,
                $"Genel bağ seçilmeli; got={resG.Kind}");

            // Ambiguous / InvalidProfile / ContextUnknown -> Suppress
            Check(CanvasForm.DecideDynamicBarDispatch(new BindingResolution(BindingResolutionKind.Ambiguous, "conflict")) == CanvasForm.DynamicBarDispatchDecision.Suppress,
                "Ambiguous bastırılmalı.");
            Check(CanvasForm.DecideDynamicBarDispatch(new BindingResolution(BindingResolutionKind.InvalidProfile, "io error")) == CanvasForm.DynamicBarDispatchDecision.Suppress,
                "InvalidProfile bastırılmalı.");
            Check(CanvasForm.DecideDynamicBarDispatch(new BindingResolution(BindingResolutionKind.ContextUnknown, "unknown")) == CanvasForm.DynamicBarDispatchDecision.Suppress,
                "ContextUnknown bastırılmalı.");

            // DynamicBarResolver SMTC decisions and fallback key combos
            var chromeIdle = DynamicBarResolver.ResolveForExecutable(@"C:\Program Files\Google\Chrome\Application\chrome.exe", hasActivePlayingBrowserSession: false);
            Check(chromeIdle.Kind == DynamicBarActionKind.BrowserTab, $"Oynatım yokken Chrome BrowserTab olmalı; got={chromeIdle.Kind}");
            var chromeIdleR = DynamicBarResolver.ResolveFallbackKeyCombo(chromeIdle.Kind, "chrome.exe", SwipeDirection.Right);
            var chromeIdleL = DynamicBarResolver.ResolveFallbackKeyCombo(chromeIdle.Kind, "chrome.exe", SwipeDirection.Left);
            Check(chromeIdleR.Modifiers.SequenceEqual(new ushort[] { 0xA2 }) && chromeIdleR.MainKey == 0x09, "Chrome next tab Ctrl+Tab olmalı.");
            Check(chromeIdleL.Modifiers.SequenceEqual(new ushort[] { 0xA2, 0xA0 }) && chromeIdleL.MainKey == 0x09, "Chrome prev tab Ctrl+Shift+Tab olmalı.");

            var chromePlay = DynamicBarResolver.ResolveForExecutable(@"C:\Program Files\Google\Chrome\Application\chrome.exe", hasActivePlayingBrowserSession: true);
            Check(chromePlay.Kind == DynamicBarActionKind.MediaSeek, $"Aktif oynatım varken Chrome MediaSeek olmalı; got={chromePlay.Kind}");
            var chromePlayR = DynamicBarResolver.ResolveFallbackKeyCombo(chromePlay.Kind, "chrome.exe", SwipeDirection.Right);
            Check(chromePlayR.Modifiers.Length == 0 && chromePlayR.MainKey == 0x27, "Tarayıcı medya yedek Right ok olmalı.");

            var spotify = DynamicBarResolver.ResolveForExecutable(@"C:\Users\u\AppData\Roaming\Spotify\Spotify.exe");
            Check(spotify.Kind == DynamicBarActionKind.MediaSeek, "Spotify MediaSeek olmalı.");
            var spotifyR = DynamicBarResolver.ResolveFallbackKeyCombo(spotify.Kind, "spotify.exe", SwipeDirection.Right);
            var spotifyL = DynamicBarResolver.ResolveFallbackKeyCombo(spotify.Kind, "spotify.exe", SwipeDirection.Left);
            Check(spotifyR.Modifiers.SequenceEqual(new ushort[] { 0xA0 }) && spotifyR.MainKey == 0x27, "Spotify ileri yedek Shift+Right olmalı.");
            Check(spotifyL.Modifiers.SequenceEqual(new ushort[] { 0xA0 }) && spotifyL.MainKey == 0x25, "Spotify geri yedek Shift+Left olmalı.");

            var vlc = DynamicBarResolver.ResolveForExecutable(@"C:\Program Files\VideoLAN\VLC\vlc.exe");
            var vlcR = DynamicBarResolver.ResolveFallbackKeyCombo(vlc.Kind, "vlc.exe", SwipeDirection.Right);
            Check(vlc.Kind == DynamicBarActionKind.MediaSeek && vlcR.Modifiers.Length == 0 && vlcR.MainKey == 0x27, "VLC yedek Right ok olmalı.");

            var code = DynamicBarResolver.ResolveForExecutable(@"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\Code.exe");
            var codeR = DynamicBarResolver.ResolveFallbackKeyCombo(code.Kind, "code.exe", SwipeDirection.Right);
            var codeL = DynamicBarResolver.ResolveFallbackKeyCombo(code.Kind, "code.exe", SwipeDirection.Left);
            Check(code.Kind == DynamicBarActionKind.EditorTab
                && codeR.Modifiers.SequenceEqual(new ushort[] { 0xA2 }) && codeR.MainKey == 0x22
                && codeL.Modifiers.SequenceEqual(new ushort[] { 0xA2 }) && codeL.MainKey == 0x21,
                "VS Code EditorTab Ctrl+PageDown / Ctrl+PageUp olmalı.");
        });
        Case("dynamic_bar_media_seek_clutch_acceleration", () => {
            var (seekThresh, seekCd) = CanvasForm.ResolveDynamicBarTuning(DynamicBarActionKind.MediaSeek);
            var (tabThresh, tabCd) = CanvasForm.ResolveDynamicBarTuning(DynamicBarActionKind.BrowserTab);
            Check(seekThresh == 45.0 && seekCd == 75L, "MediaSeek eşiği 45 / 75 ms olmalı.");
            Check(tabThresh == 98.0 && tabCd == 190L, "BrowserTab eşiği 98 / 190 ms olmalı.");

            int g0 = CanvasForm.AdvanceMediaSeekGear(0, null, 0, SwipeDirection.Right, 1000, isNewStroke: true);
            Check(g0 == 0 && CanvasForm.MediaSeekMultipliers[g0] == 1, "İlk kaydırma 1x olmalı.");

            int g1 = CanvasForm.AdvanceMediaSeekGear(g0, SwipeDirection.Right, 1000, SwipeDirection.Right, 1400, isNewStroke: true);
            Check(g1 == 1 && CanvasForm.MediaSeekMultipliers[g1] == 2, "800 ms içinde aynı yön 2x olmalı.");

            int g2 = CanvasForm.AdvanceMediaSeekGear(g1, SwipeDirection.Right, 1400, SwipeDirection.Right, 1900, isNewStroke: true);
            Check(g2 == 2 && CanvasForm.MediaSeekMultipliers[g2] == 4, "3. hızlı çekiş 4x olmalı.");

            int g3 = CanvasForm.AdvanceMediaSeekGear(g2, SwipeDirection.Right, 1900, SwipeDirection.Right, 2500, isNewStroke: true);
            Check(g3 == 3 && CanvasForm.MediaSeekMultipliers[g3] == 6, "4. hızlı çekiş 6x olmalı.");

            int gCap = CanvasForm.AdvanceMediaSeekGear(g3, SwipeDirection.Right, 2500, SwipeDirection.Right, 2900, isNewStroke: true);
            Check(gCap == 3, "Vites 6x tavanında kalmalı.");

            int gRev = CanvasForm.AdvanceMediaSeekGear(gCap, SwipeDirection.Right, 2900, SwipeDirection.Left, 3100, isNewStroke: true);
            Check(gRev == 0, "Yön değişimi 1x'e sıfırlamalı.");

            int gMidRev = CanvasForm.AdvanceMediaSeekGear(g2, SwipeDirection.Right, 1900, SwipeDirection.Left, 1950, isNewStroke: false);
            Check(gMidRev == 0, "Hareket ortası yön değişimi 1x'e sıfırlamalı.");

            int gTimeout = CanvasForm.AdvanceMediaSeekGear(g2, SwipeDirection.Right, 1000, SwipeDirection.Right, 1900, isNewStroke: true);
            Check(gTimeout == 0, "800 ms sonrası yeniden çekiş 1x'e sıfırlamalı.");
        });
        Case("subwave_3a_edge_cooldown_drop_and_perceptual_audio_curve_p1", () => {
            // Distance must not accumulate during cooldown; clean trigger after cooldown expires
            double dist = 0;
            Check(!CanvasForm.StepEdgeDiscreteDistance(ref dist, 100, 1000, 0, 240, 140, out _), "100 < 140 tetiklememeli.");
            Check(CanvasForm.StepEdgeDiscreteDistance(ref dist, 45, 1050, 0, 240, 140, out int sign1) && sign1 == 1 && dist == 0,
                "145 >= 140 tetiklemeli ve mesafeyi sıfırlamalı.");
            long lastTick = 1050;
            Check(!CanvasForm.StepEdgeDiscreteDistance(ref dist, 300, 1150, lastTick, 240, 140, out _) && dist == 0,
                "Cooldown içinde gelen büyük delta birikmemeli.");
            Check(!CanvasForm.StepEdgeDiscreteDistance(ref dist, 20, 1300, lastTick, 240, 140, out _) && Math.Abs(dist - 20) < 0.001,
                "Cooldown sonrası küçük delta anında ikinci kez tetiklememeli.");
            Check(CanvasForm.StepEdgeDiscreteDistance(ref dist, 120, 1350, lastTick, 240, 140, out int sign2) && sign2 == 1 && dist == 0,
                "Cooldown sonrası yeni tam hareket tetiklemeli.");

            // Perceptual (quadratic) volume curve
            Check(Math.Abs(MediaSystemProvider.PerceptualPercentToScalar(0) - 0f) < 1e-6f, "0% -> 0.0");
            Check(Math.Abs(MediaSystemProvider.PerceptualPercentToScalar(20) - 0.04f) < 1e-6f, "20% -> 0.04");
            Check(Math.Abs(MediaSystemProvider.PerceptualPercentToScalar(50) - 0.25f) < 1e-6f, "50% -> 0.25");
            Check(Math.Abs(MediaSystemProvider.PerceptualPercentToScalar(100) - 1.0f) < 1e-6f, "100% -> 1.0");
            float prev = -1f;
            for (int pct = 0; pct <= 100; pct++)
            {
                float s = MediaSystemProvider.PerceptualPercentToScalar(pct);
                Check(s > prev, $"Eğri kesin monoton artmalı; pct={pct}, s={s}, prev={prev}");
                prev = s;
                double roundTrip = MediaSystemProvider.ScalarToPerceptualPercent(s);
                Check(Math.Abs(roundTrip - pct) <= 0.001, $"Ters dönüşüm hatası yüksek; pct={pct}, got={roundTrip}");
            }
        });
        Case("subwave_4a_hud_warm_theme_compact_card_and_symmetric_heartbeat", () => {
            var bounds = CanvasForm.ComputeHudCardBounds();
            Check(bounds.Width < 200 && bounds.Height < 200 && CanvasForm.HudBackgroundMaxAlpha < 190,
                $"HUD kartı daha kompakt ve yumuşak opaklıkta olmalı; bounds={bounds}, alpha={CanvasForm.HudBackgroundMaxAlpha}");

            foreach (int mode in new[] { 1, 2, 3 })
            {
                var c = CanvasForm.ResolveHudAccentColor(mode);
                Check(c.R > c.G && c.G > c.B, $"HUD mod {mode} sıcak kehribar-altın tonunda olmalı; got={c}");
            }

            var w0 = CanvasForm.ComputeHudHeartbeatWave(0f);
            var wMid = CanvasForm.ComputeHudHeartbeatWave(0.28f);
            var wEnd = CanvasForm.ComputeHudHeartbeatWave(0.58f);
            Check(wMid.PrimaryRadius > w0.PrimaryRadius && wEnd.PrimaryRadius > wMid.PrimaryRadius,
                "Birincil dalga halkası zamanla simetrik genişlemeli.");
            Check(w0.PrimaryAlphaRatio > wMid.PrimaryAlphaRatio && Math.Abs(wEnd.PrimaryAlphaRatio) < 1e-4f,
                "Birincil dalga halkası opaklığı sönümlenmeli.");

            var wEarly = CanvasForm.ComputeHudHeartbeatWave(0.05f);
            Check(wEarly.EchoAlphaRatio == 0f && wMid.EchoAlphaRatio > 0f,
                "İkincil yankı halkası gecikmeli başlamalı.");

            var wPeak = CanvasForm.ComputeHudHeartbeatWave(0.12f);
            var wSettled = CanvasForm.ComputeHudHeartbeatWave(0.24f);
            Check(wPeak.CoreRadius > w0.CoreRadius && Math.Abs(wSettled.CoreRadius - w0.CoreRadius) < 1e-4f,
                $"Merkez çekirdek nabız yapıp tabana dönmeli; r0={w0.CoreRadius}, peak={wPeak.CoreRadius}, settled={wSettled.CoreRadius}");
        });
        Case("p2_45_rontgen_layer_popup_scales_size_and_hittest_by_dpi", () => {
            var s100 = RontgenLayerPopupForm.ComputePopupSize(4, 1.0f);
            var s150 = RontgenLayerPopupForm.ComputePopupSize(4, 1.5f);
            var s200 = RontgenLayerPopupForm.ComputePopupSize(4, 2.0f);
            Check(s200.Width == s100.Width * 2 && s200.Height == s100.Height * 2,
                $"%200 DPI boyutu %100'ün 2 katı olmalı; s100={s100}, s200={s200}");
            Check(s150.Width > s100.Width && s150.Height > s100.Height && s150.Width < s200.Width,
                $"%150 DPI boyutu ara ölçekte olmalı; s150={s150}");

            // 150% DPI: Header=48, Row=69
            Check(RontgenLayerPopupForm.HitTestRowAt(20, 4, 0, 1.5f) == -1, "Başlık alanı -1 dönmeli");
            Check(RontgenLayerPopupForm.HitTestRowAt(48 + 10, 4, 0, 1.5f) == 0, "İlk satır içi 0 dönmeli");
            Check(RontgenLayerPopupForm.HitTestRowAt(48 + 69 + 10, 4, 0, 1.5f) == 1, "İkinci satır içi 1 dönmeli");

            var blindPane = new WindowsElementInfo("preview:0", null, 0, "", "Pane", new WindowsElementSelector("42.1", "", "Pane", "SALTMPSUBFRAME", ""), new Rectangle(0, 0, 220, 270), false, false, "");
            var namedPane = blindPane with { Name = "Sidebar" };
            var button = new WindowsElementInfo("preview:0", null, 0, "Help", "Button", new WindowsElementSelector("42.2", "", "Button", "", "Help"), new Rectangle(0, 0, 60, 24), true, false, "");
            Check(RontgenLayerPopupForm.IsBlindEmptySurface(new[] { blindPane }), "Unnamed single Pane must trigger blind banner");
            Check(!RontgenLayerPopupForm.IsBlindEmptySurface(new[] { namedPane }), "Named Pane must not trigger blind banner");
            Check(!RontgenLayerPopupForm.IsBlindEmptySurface(new[] { button }), "Button must not trigger blind banner");
            Check(!RontgenLayerPopupForm.IsBlindEmptySurface(new[] { blindPane, button }), "Multi-layer list must not trigger blind banner");
            Check(RontgenLayerPopupForm.ComputePopupSize(1, 1.0f, true).Height > RontgenLayerPopupForm.ComputePopupSize(1, 1.0f, false).Height, "Blind banner must increase popup height");

            Check(PickerMiniHudForm.TruncateMiddle("Short window") == "Short window", "Short title must stay unchanged");
            string longTitle = "Mikrobiyoloji s20) Subkutanöz Mikozlar - kopya2.docx — LibreOffice Writer";
            string truncated = PickerMiniHudForm.TruncateMiddle(longTitle, 30, 15);
            Check(truncated == longTitle[..30] + "..." + longTitle[^15..], $"Unexpected middle truncation: {truncated}");
        });
        Case("fake_invoke_detector_structural_masked_visual_and_provider_fallback", () => {
            var baseSnap = new InvokeStructuralSnapshot(true, "Bitti", false, false, 0, 0, false, "", (IntPtr)100, 10, 1);
            Check(!FakeInvokeDetector.DetectStructuralChange(baseSnap, baseSnap).Confirmed, "Değişmeyen snapshot false dönmeli");
            Check(FakeInvokeDetector.DetectStructuralChange(baseSnap, baseSnap with { Available = false }).Confirmed, "Available=false doğrulanmalı");
            Check(FakeInvokeDetector.DetectStructuralChange(baseSnap, baseSnap with { ClipboardSeq = 11 }).Confirmed, "ClipboardSeq değişimi doğrulanmalı");
            Check(FakeInvokeDetector.DetectStructuralChange(baseSnap, baseSnap with { VisibleWindowCount = 2 }).Confirmed, "VisibleWindowCount değişimi doğrulanmalı");
            Check(FakeInvokeDetector.DetectStructuralChange(baseSnap, baseSnap with { ToggleState = 1 }).Confirmed, "ToggleState değişimi doğrulanmalı");

            // 100 px: first 10 px move (pre0=20, pre1=60 -> |40|>12) and must be masked; same 10 px changing post-action stays Confirmed=false
            byte[] pre0 = Enumerable.Repeat((byte)50, 100).ToArray();
            byte[] pre1 = Enumerable.Repeat((byte)50, 100).ToArray();
            byte[] post = Enumerable.Repeat((byte)50, 100).ToArray();
            for (int i = 0; i < 10; i++) { pre1[i] = 90; post[i] = 200; }
            var maskedRes = FakeInvokeDetector.DetectMaskedVisualChange(pre0, pre1, post, 0.08);
            Check(!maskedRes.Confirmed, $"Hareketli bölge maskelenmeli; sonuç={maskedRes}");

            // Changing 10 px in the static area (10/90 = 11.1% >= 8%) yields Confirmed=true
            for (int i = 10; i < 20; i++) post[i] = 120;
            var visRes = FakeInvokeDetector.DetectMaskedVisualChange(pre0, pre1, post, 0.08);
            Check(visRes.Confirmed && visRes.ChangedRatio >= 0.08, $"Statik bölgedeki %10+ değişim doğrulanmalı; sonuç={visRes}");

            // Provider fallback integration
            var step = new WindowsMacroStep(WindowsStepKind.InvokeElement, new WindowsElementSelector("", "", "Button", "", "Bitti"), "");
            int invokeCount = 0, fallbackCount = 0;
            var safeProvider = new WindowsActionProvider
            {
                AllowSoftPinFallback = true,
                ExecuteWithFakeInvokeGuard = (m, send, ct) =>
                {
                    send();
                    var r = DestructiveGuard.Evaluate("Bitti", null, null, null, "Button", false, false);
                    if (DestructiveGuard.AllowsPhysicalFallback(r))
                    {
                        fallbackCount++;
                        return new WindowsActionResult(false, "fallback", true) { Method = WindowsActionMethod.ElementCenterClick };
                    }
                    return new WindowsActionResult(false, "dispatched", true) { Method = m };
                }
            };
            safeProvider.Send[WindowsActionMethod.Invoke] = () => invokeCount++;
            var safeRes = safeProvider.Execute(step, default);
            Check(invokeCount == 1 && fallbackCount == 1 && safeRes.Method == WindowsActionMethod.ElementCenterClick,
                "Safe hedefte sahte invoke sonrası ElementCenterClick fallback çalışmalı");

            int blockedInvoke = 0, blockedFallback = 0;
            var blockedProvider = new WindowsActionProvider
            {
                AllowSoftPinFallback = true,
                ExecuteWithFakeInvokeGuard = (m, send, ct) =>
                {
                    send();
                    var r = DestructiveGuard.Evaluate("Sil", null, null, null, "Button", false, false);
                    if (DestructiveGuard.AllowsPhysicalFallback(r))
                    {
                        blockedFallback++;
                        return new WindowsActionResult(false, "fallback", true) { Method = WindowsActionMethod.ElementCenterClick };
                    }
                    return new WindowsActionResult(false, "dispatched", true) { Method = m };
                }
            };
            blockedProvider.Send[WindowsActionMethod.Invoke] = () => blockedInvoke++;
            var blockedRes = blockedProvider.Execute(step, default);
            Check(blockedInvoke == 1 && blockedFallback == 0 && blockedRes.Method == WindowsActionMethod.Invoke,
                "Blocked hedefte fiziksel fallback çalışmamalı");
        });
        Case("adaptive_selector_bayesian_shrinkage_margin_and_cross_modal", () => {
            var toolBar = new WindowsSelectorPart("", "ToolBar", "", "Araçlar");

            // Bayesian ceiling for icon-only button (AutomationId="" and Name="" -> W_A=35, S_eff<=73.0)
            var iconExpected = new WindowsElementSelector("", "", "Button", "", "")
            {
                PreviousSiblingName = "Ara",
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var iconCandidate = new WindowsElementSelector("r1", "", "Button", "", "")
            {
                PreviousSiblingName = "Ara",
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var iconScore = AdaptiveSelectorScorer.ScoreCandidate(iconExpected, iconCandidate);
            Check(Math.Abs(iconScore.AvailableWeight - 35.0) < 0.01 && iconScore.EffectiveScore < 75.0 && iconScore.EffectiveScore >= 72.0,
                $"İkon-only buton tavanı ~72.9 olmalı; bulunan: W_A={iconScore.AvailableWeight}, S_eff={iconScore.EffectiveScore:F2}");

            var iconUiaOnly = AdaptiveSelectorScorer.SelectBestAdaptive(
                iconExpected,
                new[] { ("btn", iconCandidate, (NormalizedRect?)null) });
            Check(!iconUiaOnly.Accepted && iconUiaOnly.Reason == "below-threshold",
                $"İkon-only buton tek başına UIA ile reddedilmeli; bulunan: {iconUiaOnly}");

            // Cross-modality lock: accept NCC >= 0.88, reject 0.70
            var iconBoostedOk = AdaptiveSelectorScorer.SelectBestAdaptive(
                iconExpected,
                new[] { ("btn", iconCandidate, (NormalizedRect?)null) },
                verifyVisualNcc: _ => 0.92);
            Check(iconBoostedOk.Accepted && iconBoostedOk.Stage == "adaptive-cross-modal" && iconBoostedOk.Top1Score >= 80.0,
                $"NCC=0.92 ile çapraz-modalite kabul edilmeli; bulunan: {iconBoostedOk}");

            var iconBoostedLow = AdaptiveSelectorScorer.SelectBestAdaptive(
                iconExpected,
                new[] { ("btn", iconCandidate, (NormalizedRect?)null) },
                verifyVisualNcc: _ => 0.70);
            Check(!iconBoostedLow.Accepted, $"NCC=0.70 reddedilmeli; bulunan: {iconBoostedLow}");

            // Scale-independent margin gate (fail-closed): "Kaydet" vs "Farklı Kaydet"
            var saveExpected = new WindowsElementSelector("", "", "Button", "", "Kaydet")
            {
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var saveExact = new WindowsElementSelector("r1", "", "Button", "", "Kaydet")
            {
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var saveAs = new WindowsElementSelector("r2", "", "Button", "", "Farklı Kaydet")
            {
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var narrowResult = AdaptiveSelectorScorer.SelectBestAdaptive(
                saveExpected,
                new[]
                {
                    ("save", saveExact, (NormalizedRect?)null),
                    ("saveAs", saveAs, (NormalizedRect?)null)
                });
            Check(!narrowResult.Accepted && narrowResult.Reason == "margin-too-narrow",
                $"Benzer iki adayda marj kapısı durmalı; bulunan: {narrowResult}");

            // Skip-level ancestors + silent update recovery
            var playlistExpected = new WindowsElementSelector("", "", "Button", "", "Çalma listesine ekle")
            {
                Ancestors = new List<WindowsSelectorPart> { toolBar }
            };
            var playlistUpdated = new WindowsElementSelector("r9", "", "Button", "", "Çalma listesine ekle...")
            {
                Ancestors = new List<WindowsSelectorPart>
                {
                    toolBar,
                    new("", "Pane", "div", ""),
                    new("", "Group", "div", ""),
                    new("", "Custom", "div", "")
                }
            };
            var recovered = AdaptiveSelectorScorer.SelectBestAdaptive(
                playlistExpected,
                new[] { ("playlist", playlistUpdated, (NormalizedRect?)null) });
            Check(recovered.Accepted && recovered.Winner == "playlist" && recovered.Stage == "adaptive-bayesian" && recovered.Top1Score >= 75.0,
                $"Skip-level + hafif metin değişimi kurtarılmalı; bulunan: {recovered}");
        });
        Case("layer_peeling_hard_drop_iou_collapse_and_ordering", () => {
            var win = new Rectangle(0, 0, 1000, 800);
            var pt = new Point(150, 120);
            static CachedUiaSnapshot Snap(int pid, string type, string name, Rectangle bounds, bool offscreen = false, string rid = "")
                => new(pid, 1, type, name, "", "", "Chrome", bounds, offscreen, "", "", "", "", 0, rid);

            var candidates = new List<CachedUiaSnapshot>
            {
                Snap(10, "Button", "Gizli", new Rectangle(100, 100, 100, 40), offscreen: true, rid: "0"), // 0: offscreen filtered out
                Snap(10, "Group", "", new Rectangle(149, 119, 2, 2), rid: "1"), // 1: 4 px² micro element filtered out
                Snap(10, "Pane", "Viewport", new Rectangle(0, 0, 980, 760), rid: "2"), // 2: 90% fullscreen shell filtered out
                Snap(10, "Pane", "", new Rectangle(80, 80, 300, 200), rid: "3"), // 3: empty Pane filtered out
                Snap(10, "Group", "", new Rectangle(80, 80, 280, 180), rid: "4"), // 4: empty Group filtered out
                Snap(10, "Custom", "", new Rectangle(90, 90, 260, 160), rid: "5"), // 5: empty Custom filtered out
                Snap(10, "Group", "Sarmal1", new Rectangle(100, 100, 100, 40), rid: "6"), // 6: IoU>0.90 (Button wins)
                Snap(10, "Group", "Sarmal2", new Rectangle(101, 101, 99, 39), rid: "7"), // 7: IoU>0.90 (Button wins)
                Snap(10, "Button", "Gönder", new Rectangle(100, 100, 100, 40), rid: "8"), // 8: winner [0] Button
                Snap(10, "Text", "Gönder", new Rectangle(130, 110, 40, 20), rid: "9"), // 9: inner small Text (<70%) [1]
                Snap(10, "ListItem", "Satır", new Rectangle(60, 90, 350, 70), rid: "10"), // 10: structural unit [2]
                Snap(10, "ToolBar", "Araçlar", new Rectangle(20, 60, 500, 120), rid: "11"), // 11: semantic region [3]
            };

            var peeled = HitTestIouRetargeter.SelectPeeledLayerIndices(candidates, pt, win, expectedProcessId: 10, maxLayers: 5);
            Check(peeled.Count == 4, $"Tam 4 temiz katman kalmalı; bulunan: {peeled.Count} ({string.Join(",", peeled)})");
            Check(peeled[0] == 8 && peeled[1] == 9 && peeled[2] == 10 && peeled[3] == 11,
                $"Sıralama [8 Button, 9 Text, 10 ListItem, 11 ToolBar] olmalı; bulunan: {string.Join(",", peeled)}");
        });
        Case("builtin_touchpad_test_return_previous_and_radial_custom_shortcut", () => {
            // window.returnPrevious block catalog and MacroBlock5C support
            Check(MacroBlockCatalog.All.Any(b => b.Command == "window.returnPrevious"),
                "MacroBlockCatalog içinde window.returnPrevious bulunmalı");
            Check(MacroBlock5C.Handles("window.returnPrevious"),
                "MacroBlock5C.Handles('window.returnPrevious') true olmalı");

            // Built-in non-deletable Touchpad Test macro
            string tmpDir = Path.Combine(Path.GetTempPath(), "ct_builtin_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string storePath = Path.Combine(tmpDir, "ayarlar.json.windows.json");
                using var service = new WindowsMacroService(storePath, () => new FazS4FakeDriver(), () => false);
                service.EnsureBuiltInTouchpadTestMacro();
                service.EnsureBuiltInTouchpadTestMacro();
                var testMacro = service.AutomationDefinitions.SingleOrDefault(d => d.Id == WindowsMacroService.BuiltInTouchpadTestId);
                Check(testMacro != null && testMacro.Name == "Touchpad Test", "Touchpad Test makrosu oluşturulmalı");
                Check(testMacro!.Steps.Count == 1
                    && SystemCommandCall.TryParse(testMacro.Steps[0].Text, out var call, out _)
                    && call.Id == "overlay.show"
                    && call.Args.GetValueOrDefault("text") == "Test"
                    && call.Args.GetValueOrDefault("position") == "sağ alt",
                    "Touchpad Testi makrosu sağ alt 'Test' overlay.show adımı içermeli");

                bool blockedDelete = false;
                try { service.Delete(AutomationTechnology.System, WindowsMacroService.BuiltInTouchpadTestId); }
                catch (InvalidOperationException) { blockedDelete = true; }
                Check(blockedDelete && service.AutomationDefinitions.Any(d => d.Id == WindowsMacroService.BuiltInTouchpadTestId),
                    "Yerleşik Touchpad Testi makrosu silinememeli");

                var pauseMacro = service.AutomationDefinitions.SingleOrDefault(d => d.Id == WindowsMacroService.BuiltInAppTogglePauseId);
                Check(pauseMacro != null && pauseMacro.Name == "Pause / Resume CustomTouchpad",
                    "Pause / Resume CustomTouchpad makrosu oluşturulmalı");
                Check(pauseMacro!.Steps.Count == 1
                    && SystemCommandCall.TryParse(pauseMacro.Steps[0].Text, out var pauseCall, out _)
                    && pauseCall.Id == "app.pauseMode",
                    "Duraklat / Uyandır makrosu app.pauseMode adımı içermeli");
                bool blockedPauseDelete = false;
                try { service.Delete(AutomationTechnology.System, WindowsMacroService.BuiltInAppTogglePauseId); }
                catch (InvalidOperationException) { blockedPauseDelete = true; }
                Check(blockedPauseDelete && service.AutomationDefinitions.Any(d => d.Id == WindowsMacroService.BuiltInAppTogglePauseId),
                    "Yerleşik Duraklat / Uyandır makrosu silinememeli");

                // Wake-from-pause lookup must resolve ProfileMacroReference.Id -> StoreId (not raw StoreId only).
                string prevSettings = AyarlarYoneticisi.DosyaYolu;
                try
                {
                    AyarlarYoneticisi.Yapilandir(Path.Combine(tmpDir, "ayarlar.json"));
                    AyarlarYoneticisi.Yukle();
                    WindowsMacroRuntime.Shutdown();
                    var profile = WindowsMacroRuntime.Profile;
                    var pauseRef = profile.Snapshot().Macros.SingleOrDefault(m => m.StoreId == WindowsMacroService.BuiltInAppTogglePauseId);
                    Check(pauseRef != null, "Duraklat / Uyandır profil makro referansı oluşturulmalı");
                    Check(!string.Equals(pauseRef!.Id, pauseRef.StoreId, StringComparison.OrdinalIgnoreCase),
                        "Profil makro kimliği StoreId'den farklı olmalı (regresyon kontrolü)");
                    profile.SaveBinding(new BindingDefinition
                    {
                        Id = "wake-tap-1",
                        TriggerRef = TriggerRef.Tap(1, 1),
                        MacroId = pauseRef.Id,
                        Enabled = true
                    });
                    profile.SaveBinding(new BindingDefinition
                    {
                        Id = "wake-hold-6",
                        TriggerRef = TriggerRef.Hold(6),
                        MacroId = pauseRef.Id,
                        Enabled = true
                    });
                    Check(WindowsMacroRuntime.HasWakeBinding(), "HasWakeBinding profil kimliği üzerinden true dönmeli");
                    Check(WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Tap(1, 1)), "IsWakeTrigger RegionTap için true dönmeli");
                    Check(WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Hold(6)), "IsWakeTrigger Hold için true dönmeli");
                    Check(WindowsMacroRuntime.HasRegionTapWakeBinding(1), "HasRegionTapWakeBinding bölge 1 için true dönmeli");
                    Check(!WindowsMacroRuntime.HasRegionTapWakeBinding(2), "HasRegionTapWakeBinding bağlı olmayan bölge için false dönmeli");
                    Check(!WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Tap(2, 1)), "IsWakeTrigger bağlı olmayan tetikleyici için false dönmeli");

                    // Mode badge renderer check (green command icon + orange/dark X paused icon)
                    var activeRgba = EbruOverlayHost.RenderModeBadgeRgba(CalismaModu.Etkin);
                    var pausedRgba = EbruOverlayHost.RenderModeBadgeRgba(CalismaModu.Duraklatildi);
                    bool hasGreen = false, hasOrange = false, hasDarkX = false;
                    for (int i = 0; i < activeRgba.Length; i += 4)
                    {
                        if (activeRgba[i + 3] > 200 && activeRgba[i + 1] > activeRgba[i] + 30 && activeRgba[i + 1] > activeRgba[i + 2] + 20)
                            hasGreen = true;
                        if (pausedRgba[i + 3] > 200 && pausedRgba[i] > pausedRgba[i + 1] + 40 && pausedRgba[i] > pausedRgba[i + 2] + 100)
                            hasOrange = true;
                        if (pausedRgba[i + 3] > 200 && pausedRgba[i] < 50 && pausedRgba[i + 1] < 50 && pausedRgba[i + 2] < 50)
                            hasDarkX = true;
                    }
                    Check(hasGreen, "Aktif mod simgesi yeşil pikseller içermeli");
                    Check(hasOrange && hasDarkX, "Duraklatıldı mod simgesi turuncu zemin ve koyu X içermeli");

                    var pillRgba = EbruOverlayHost.RenderCornerPillRgba("Test", out _, out _, out int pillW, out int pillH);
                    bool pillDark = false, pillDot = false;
                    for (int i = 0; i < pillRgba.Length; i += 4)
                    {
                        if (pillRgba[i + 3] > 200 && pillRgba[i] < 45 && pillRgba[i + 1] < 45 && pillRgba[i + 2] < 45)
                            pillDark = true;
                        if (pillRgba[i + 3] > 200 && pillRgba[i + 1] > pillRgba[i] + 50 && pillRgba[i + 1] > pillRgba[i + 2] + 30)
                            pillDot = true;
                    }
                    Check(pillW >= 72 && pillH == 48 && pillDark && pillDot, "Sağ alt 'Test' rozeti koyu zemin ve yeşil nokta içermeli");

                    var failRgba = EbruOverlayHost.RenderMacroFailBadgeRgba();
                    bool failRed = false, failWhite = false;
                    for (int i = 0; i < failRgba.Length; i += 4)
                    {
                        if (failRgba[i + 3] > 200 && failRgba[i] > 150 && failRgba[i + 1] < 60 && failRgba[i + 2] < 60)
                            failRed = true;
                        if (failRgba[i + 3] > 200 && failRgba[i] > 230 && failRgba[i + 1] > 230 && failRgba[i + 2] > 225)
                            failWhite = true;
                    }
                    Check(failRed && failWhite, "Makro hata rozeti kırmızı daire ve beyaz ünlem içermeli");
                    const int fIn = EbruOverlayHost.FailBadgeFadeInMs;
                    const int fOut = EbruOverlayHost.FailBadgeFadeOutMs;
                    const int fTotal = fIn + EbruOverlayHost.FailBadgeHoldMs + fOut;
                    Check(EbruOverlayHost.ComputeBadgeAlpha(0, fIn, fTotal, fOut) == 0f, "Hata rozeti dt=0 iken görünmez olmalı");
                    Check(Math.Abs(EbruOverlayHost.ComputeBadgeAlpha(45, fIn, fTotal, fOut) - 0.5f) < 0.05f, "Hata rozeti fade-in ortasında ~0.5 olmalı");
                    Check(EbruOverlayHost.ComputeBadgeAlpha(90, fIn, fTotal, fOut) == 1f, "Hata rozeti 90ms sonunda tam görünür olmalı");
                    Check(EbruOverlayHost.ComputeBadgeAlpha(2090, fIn, fTotal, fOut) == 1f, "Hata rozeti 2sn boyunca tam görünür kalmalı");
                    Check(Math.Abs(EbruOverlayHost.ComputeBadgeAlpha(2340, fIn, fTotal, fOut) - 0.5f) < 0.05f, "Hata rozeti fade-out ortasında ~0.5 olmalı");
                    Check(EbruOverlayHost.ComputeBadgeAlpha(2590, fIn, fTotal, fOut) == 0f, "Hata rozeti sonunda tamamen sönmeli");

                    // Extended edge modes must persist without violating kopru.cs ValidMode.
                    var edgeModel = new JsonVeriModeli();
                    foreach (var ext in new[] { "AppAudio", "MicVolume", "AppSlider" })
                    {
                        EdgeModePolicy.ApplyLeftEdgeMode(edgeModel, ext);
                        EdgeModePolicy.ApplyBottomEdgeMode(edgeModel, ext);
                        Check(EdgeModePolicy.IsLegacyValid(edgeModel.sol_kenar_modu) && EdgeModePolicy.IsLegacyValid(edgeModel.alt_kenar_modu),
                            $"Genişletilmiş kenar modu ({ext}) kopru.cs uyumluluğunu korumalı");
                        Check(EdgeModePolicy.ResolveLeftEdgeMode(edgeModel) == ext && EdgeModePolicy.ResolveBottomEdgeMode(edgeModel) == ext,
                            $"Genişletilmiş kenar modu ({ext}) geri okunabilmeli");
                    }
                    EdgeModePolicy.ApplyLeftEdgeMode(edgeModel, "Volume");
                    EdgeModePolicy.ApplyBottomEdgeMode(edgeModel, "Brightness");
                    Check(EdgeModePolicy.ResolveLeftEdgeMode(edgeModel) == "Volume" && EdgeModePolicy.ResolveBottomEdgeMode(edgeModel) == "Brightness",
                        "Standart kenar modlarına dönüşte özel alan temizlenmeli");

                    // Gesture strictness policy and conflict threshold check
                    Check(Math.Abs(SablonUretici.CakismaEsigi - 0.80f) < 0.0001f, "Çakışma uyarısı eşiği 0.80 olmalı");
                    Check(GestureStrictnessPolicy.ResolvePercent(null) == 80, "Varsayılan jest sıkılığı 80 olmalı");
                    Check(GestureStrictnessPolicy.ResolvePercent(50) == 75 && GestureStrictnessPolicy.ResolvePercent(99) == 90,
                        "Jest sıkılığı 75..90 aralığına kırpılmalı");
                    Check(GestureStrictnessPolicy.NormalizeForStorage(80) == null && GestureStrictnessPolicy.NormalizeForStorage(88) == 88,
                        "Varsayılan jest sıkılığı null olarak saklanmalı");
                }
                finally
                {
                    WindowsMacroRuntime.Shutdown();
                    AyarlarYoneticisi.Yapilandir(prevSettings);
                }
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }

            // Radial menu custom shortcut parsing and preset compatibility
            Check(RadialMenuTriggerPolicy.ResolveTrigger("ctrl+q") == "Ctrl+Q", "ctrl+q -> Ctrl+Q");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("ctrl+q", out int vkQ, out bool cQ, out bool aQ, out bool sQ)
                && vkQ == 0x51 && cQ && !aQ && !sQ, "ctrl+q flags");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("ctrl+shift+m") == "Ctrl+Shift+M", "ctrl+shift+m -> Ctrl+Shift+M");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("alt+space") == "Alt+Space", "alt+space -> Alt+Space");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("f8") == "F8", "f8 -> F8");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("a") == RadialMenuTriggerPolicy.Off, "Yalın harf reddedilmeli");
            Check(RadialMenuTriggerPolicy.ResolveTrigger("Alt+Oem3") == "Alt+Oem3", "Alt+Oem3 preseti korunmalı");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("NumPad5", out int vkNp5, out bool cNp5, out bool aNp5, out bool sNp5)
                && vkNp5 == 0x65 && !cNp5 && !aNp5 && !sNp5, "NumPad5 flags");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("ctrl+numpadadd", out int vkAdd, out bool cAdd, out bool aAdd, out bool sAdd)
                && vkAdd == 0x6B && cAdd && !aAdd && !sAdd, "Ctrl+NumPadAdd flags");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("Up", out int vkUp, out bool cUp, out bool aUp, out bool sUp)
                && vkUp == 0x26 && !cUp && !aUp && !sUp, "Up arrow flags");
            Check(RadialMenuTriggerPolicy.TryGetKeyboardTrigger("alt+right", out int vkRt, out bool cRt, out bool aRt, out bool sRt)
                && vkRt == 0x27 && !cRt && aRt && !sRt, "Alt+Right flags");
            Check(RadialMenuTriggerPolicy.GetXButtonNumber("XButton1") == 1 && RadialMenuTriggerPolicy.GetXButtonNumber("XButton2") == 2,
                "XButton1/XButton2 numbers");

            // User-facing bottom-right error toast messages
            Check(StatusFormatter.FormatFriendlyError("beğen", new(AutomationStatus.Failed, "Öğe bulunamadı", Array.Empty<AutomationStepResult>()))
                .Contains("not found on screen"), "Öğe bulunamadı açıklaması");
            Check(StatusFormatter.FormatFriendlyError("beğen", new(AutomationStatus.Failed, "Seçici birden fazla öğeyle eşleşiyor.", Array.Empty<AutomationStepResult>()))
                .Contains("Multiple similar elements"), "Çakışan öğe açıklaması");
            Check(StatusFormatter.FormatFriendlyError("beğen", new(AutomationStatus.Failed, "", Array.Empty<AutomationStepResult>()) { IdentityMismatch = IdentityMismatch.WindowMissing })
                .Contains("not open"), "Eksik pencere açıklaması");
            Check(StatusFormatter.FormatFriendlyError("beğen", new(AutomationStatus.Busy, "", Array.Empty<AutomationStepResult>()))
                .Contains("currently running"), "Meşgul açıklaması");
        });
        Case("windows_draft_toggle_defaults_to_off_when_already_checked", () => {
            var target = new WindowsWindowTarget(301, 402, 0, @"C:\Program Files\Spotify\Spotify.exe", "Chrome_WidgetWin_1", "Spotify");
            var sel = new WindowsElementSelector("2.1", "fav", "CheckBox", "CheckBox", "Begenilenlere ekle");
            var check = new WindowsRecordCheck(target, sel, true, "ok");

            var onEl = new WindowsElementInfo("t1", null, 1, "Begenilenlere ekle", "CheckBox", sel, new Rectangle(10, 10, 24, 24), false, false, "toggle")
            {
                RecordCheck = check,
                IsToggledOn = true,
                Actions = new() { WindowsStepKind.ToggleOn, WindowsStepKind.ToggleOff, WindowsStepKind.InvokeElement }
            };
            var offEl = onEl with { IsToggledOn = false };
            var unknownEl = onEl with { IsToggledOn = null };

            var d = new WindowsDraft();
            d.Record(target, onEl);
            d.Record(target, offEl);
            d.Record(target, unknownEl);
            Check(d.Steps[0].Kind == WindowsStepKind.ToggleOff, "Checked toggle should default to ToggleOff");
            Check(d.Steps[1].Kind == WindowsStepKind.ToggleOn, "Unchecked toggle should default to ToggleOn");
            Check(d.Steps[2].Kind == WindowsStepKind.ToggleOn, "Unknown toggle state should default to ToggleOn");
            Check(WindowsDraft.ActionLabel(WindowsStepKind.ToggleOff, "CheckBox") == "Uncheck box", "CheckBox ToggleOff label mismatch");
            Check(WindowsDraft.ActionLabel(WindowsStepKind.ToggleOff, "Switch") == "Turn switch off", "Switch ToggleOff label mismatch");
        });
        Case("explorer_numeric_list_id_matches_by_name_not_row_index", () => {
            var expected = new WindowsElementSelector("1.0", "0", "ListItem", "UIItem", "Belgeler");
            Check(WindowsSelectorMatching.VolatileNumericListId(expected.ControlType, expected.AutomationId, expected.Name),
                "Numeric Explorer ListItem id should be volatile");
            Check(WindowsNameRule.UsesName(expected), "Named ListItem with numeric index must use Name");
            var query = WindowsScopedSearch.ElementQuery(expected);
            Check(query.AutomationId == "" && query.Name == "Belgeler",
                "Scoped query should drop row index id and query by Name");

            var movedSameFolder = new WindowsElementSelector("1.4", "4", "ListItem", "UIItem", "Belgeler");
            var otherFolderSameRow = new WindowsElementSelector("2.0", "0", "ListItem", "UIItem", "Indirilenler");
            Check(WindowsSelectorMatching.Element(expected, movedSameFolder),
                "ListItem should still match by Name when row index changes");
            Check(!WindowsSelectorMatching.Element(expected, otherFolderSameRow),
                "Different folder at same row index must not match");

            var btn = new WindowsElementSelector("3.1", "100", "Button", "Button", "Tamam");
            Check(!WindowsSelectorMatching.VolatileNumericListId(btn.ControlType, btn.AutomationId, btn.Name),
                "Non-list Button numeric AutomationId must remain identifying");
            Check(WindowsSelectorMatching.Element(btn, btn with { Name = "Farkli" }),
                "Non-list Button should still match by AutomationId");
        });
        Case("explorer_readonly_edit_cell_promotes_to_list_item", () => {
            static CellNode PromoteCell(CellNode leaf) => WindowsAncestorPromotion.PromoteReadOnlyCell(
                leaf, n => n.Parent, n => n.Type, n => n.Action, n => n.Scope, n => n.Root);

            var listItem = new CellNode("ListItem") { Action = true };
            var readonlyCell = new CellNode("Edit", listItem) { Action = false };
            var writableCell = new CellNode("Edit", listItem) { Action = true };
            var btn = new CellNode("Button") { Action = true };
            var editInBtn = new CellNode("Edit", btn) { Action = false };

            Check(PromoteCell(readonlyCell) == listItem, "Readonly Edit cell inside actionable ListItem must promote");
            Check(PromoteCell(writableCell) == writableCell, "Writable/actionable Edit must stay unpromoted");
            Check(PromoteCell(editInBtn) == editInBtn, "Edit inside non-list Button must stay unpromoted");
        });
        Case("target_keyboard_typetext_polls_delayed_readback", () => {
            var step = new WindowsMacroStep(WindowsStepKind.TypeText, new WindowsElementSelector("1.1", "", "Edit", "", "Prompt"), "merhaba gemini");
            var delayed = new DelayedReadbackKeyboardSession(read => read < 3 ? "" : "merhaba gemini");
            var okRes = TargetKeyboard.Execute(delayed, step, CancellationToken.None);
            Check(okRes.Verified && okRes.Sent && !okRes.Uncertain, "Delayed UIA readback should succeed once text flushes");

            var stale = new DelayedReadbackKeyboardSession(_ => "wrong");
            var badRes = TargetKeyboard.Execute(stale, step, CancellationToken.None);
            Check(!badRes.Verified && badRes.Sent && badRes.Uncertain, "Genuinely mismatched readback must remain Uncertain");
        });
        Case("unstable_web_id_catches_google_random_event_ids", () => {
            Check(WindowsSelectorMatching.UnstableWebId("pve_XSAfa-SiH_L8i-gPh_KeiQM_21"), "pve_ Google id must be unstable");
            Check(WindowsSelectorMatching.UnstableWebId("_XSAfa-SiH_L8i-gPh_KeiQM_84"), "_ Google id must be unstable");
            Check(WindowsSelectorMatching.UnstableWebId("XSAfa-SiH_L8i-gPh_KeiQM__11"), "multi-segment base64url Google id must be unstable");

            Check(!WindowsSelectorMatching.UnstableWebId("searchFormSubmitButton"), "camelCase semantic id must stay stable");
            Check(!WindowsSelectorMatching.UnstableWebId("xap-skip-link-target"), "kebab-case semantic id must stay stable");
            Check(!WindowsSelectorMatching.UnstableWebId("rso"), "short semantic id must stay stable");
            Check(!WindowsSelectorMatching.UnstableWebId("od4RecycleBinLeftNav"), "Pascal/camel nav id must stay stable");
        });
        Case("unified_target_hover_park_prefers_clean_unless_hover_only_vanished", () => {
            Check(UnifiedTargetRouter.ShouldPreferUnhoveredTemplate(68.0, 64.0),
                "Normal card visible without hover should prefer unhovered clean frame");
            Check(!UnifiedTargetRouter.ShouldPreferUnhoveredTemplate(42.0, 1.5),
                "Hover-only button that vanishes into solid background should keep hover frame");
        });
        Case("chromium_accessibility_wakes_non_chrome_host_with_render_child", () => {
            var fake = new FakeNonChromeRenderHostNative((IntPtr)99);
            Check(!ChromiumAccessibility.Applies("OneDriveAppWindowClass"), "Class-only Applies should stay false for non-Chrome window class");
            Check(ChromiumAccessibility.Applies((IntPtr)1, "OneDriveAppWindowClass", fake), "RenderChild-aware Applies must match WebView2 hosts");
            int docCalls = 0;
            ChromiumAccessibility.Wake((IntPtr)1, "OneDriveAppWindowClass", fake, _ => { docCalls++; return 1; }, CancellationToken.None, budgetMs: 250, allowEmbedded: true);
            Check(fake.RequestedChildren.SequenceEqual(new[] { (IntPtr)99 }) && docCalls >= 1,
                "Wake must request root on Chrome_RenderWidgetHostHWND even when outer class is non-Chrome");
        });
        Case("windows_draft_combobox_defaults_to_expand_over_focus", () => {
            var target = new WindowsWindowTarget(501, 602, 0, @"C:\Windows\System32\notepad.exe", "Notepad", "Not Defteri");
            var sel = new WindowsElementSelector("3.1", "cmb", "ComboBox", "ComboBox", "Kodlama");
            var check = new WindowsRecordCheck(target, sel, true, "ok");
            var withExpand = new WindowsElementInfo("c1", null, 1, "Kodlama", "ComboBox", sel, new Rectangle(10, 10, 120, 24), false, false, "expand")
            {
                RecordCheck = check,
                Actions = new() { WindowsStepKind.Expand, WindowsStepKind.FocusElement },
                Methods = new() { WindowsActionMethod.Expand, WindowsActionMethod.Focus }
            };
            var onlyFocus = withExpand with
            {
                Actions = new() { WindowsStepKind.FocusElement },
                Methods = new() { WindowsActionMethod.Focus }
            };
            var d = new WindowsDraft();
            d.Record(target, withExpand);
            d.Record(target, onlyFocus);
            Check(d.Steps[0].Kind == WindowsStepKind.Expand, "ComboBox with Expand+Focus must default to Expand");
            Check(d.Steps[1].Kind == WindowsStepKind.FocusElement, "ComboBox with Focus only must fall back to FocusElement");
        });
        Case("windows_methods_select_item_allows_element_center_click", () => {
            Check(WindowsMethods.Compatible(WindowsStepKind.SelectItem, WindowsActionMethod.Select), "SelectItem must accept Select");
            Check(WindowsMethods.Compatible(WindowsStepKind.SelectItem, WindowsActionMethod.ElementCenterClick), "SelectItem must accept ElementCenterClick");
            var provider = new WindowsActionProvider { AllowSoftPinFallback = true };
            provider.Send[WindowsActionMethod.Select] = () => { };
            provider.Send[WindowsActionMethod.ElementCenterClick] = () => { };
            var ordered = provider.AvailableOrderedMethods(WindowsStepKind.SelectItem);
            Check(ordered.SequenceEqual(new[] { WindowsActionMethod.Select, WindowsActionMethod.ElementCenterClick }),
                "AvailableOrderedMethods(SelectItem) must offer Select then ElementCenterClick");
            var autoStep = new WindowsMacroStep(WindowsStepKind.SelectItem, new("1.1", "t", "TabItem", "TabItem", "Sekme"), "Sekme");
            Check(provider.ResolveEffectiveMethod(autoStep, out _) == WindowsActionMethod.Select,
                "Auto SelectItem must preserve background-safe Select method");
        });
        Case("winrar_interactive_control_without_invoke_offers_center_click", () => {
            var rect = new Rectangle(10, 10, 48, 32);
            Check(WindowsUiaDriver.ShouldOfferCenterClickInvoke("Button", true, true, rect, Array.Empty<WindowsStepKind>()),
                "Actionless enabled Button with bounds must offer center click InvokeElement");
            Check(WindowsUiaDriver.ShouldOfferCenterClickInvoke("ListItem", true, true, rect, new[] { WindowsStepKind.FocusElement }),
                "ListItem with only FocusElement must offer center click InvokeElement");
            Check(!WindowsUiaDriver.ShouldOfferCenterClickInvoke("Text", true, true, rect, Array.Empty<WindowsStepKind>()),
                "Text must not offer center click InvokeElement");
            Check(!WindowsUiaDriver.ShouldOfferCenterClickInvoke("Custom", true, true, rect, Array.Empty<WindowsStepKind>()),
                "Custom must stay unsupported when actionless");
            Check(!WindowsUiaDriver.ShouldOfferCenterClickInvoke("Pane", true, true, rect, Array.Empty<WindowsStepKind>()),
                "Pane must not offer center click InvokeElement");
            Check(!WindowsUiaDriver.ShouldOfferCenterClickInvoke("Button", true, true, Rectangle.Empty, Array.Empty<WindowsStepKind>()),
                "Empty bounds Button must not offer center click InvokeElement");
            Check(!WindowsUiaDriver.ShouldOfferCenterClickInvoke("Button", true, true, rect, new[] { WindowsStepKind.InvokeElement }),
                "Already invokable Button must not duplicate");
        });
        Case("phase1_accesskit_defaults_and_electron_timeout_and_wake_delay", () => {
            Check(WindowsUiaDriver.EvaluateEnabled(() => throw new FlaUI.Core.Exceptions.PropertyNotSupportedException("IsEnabled not supported", null!)),
                "Unsupported IsEnabled must default to true for AccessKit controls");
            Check(!WindowsUiaDriver.EvaluateEnabled(() => false),
                "Explicitly disabled control must stay false");
            Check(WindowsUiaDriver.EvaluateEnabled(() => true),
                "Explicitly enabled control must stay true");
            Check(WindowsUiaDriver.EvaluateVisibilityWhenOffscreenUnsupported(IntPtr.Zero, new Rectangle(10, 10, 48, 24), false, false, false) == WindowsObservation.Visibility.Visible,
                "Windowless AccessKit element with valid bounds on non-iconic window must be Visible");
            Check(WindowsUiaDriver.EvaluateVisibilityWhenOffscreenUnsupported(IntPtr.Zero, Rectangle.Empty, false, false, false) == WindowsObservation.Visibility.Unknown,
                "Windowless element with empty bounds must stay Unknown");
            Check(WindowsUiaDriver.EvaluateVisibilityWhenOffscreenUnsupported(IntPtr.Zero, new Rectangle(10, 10, 48, 24), false, false, true) == WindowsObservation.Visibility.Unknown,
                "Windowless element on iconic target window must stay Unknown");
            Check(WindowsUiaDriver.EvaluateVisibilityWhenOffscreenUnsupported((IntPtr)123, new Rectangle(10, 10, 48, 24), false, false, false) == WindowsObservation.Visibility.Hidden,
                "Invalid or hidden native HWND must stay Hidden");
            Check(WindowsUiaDriver.DefaultConnectionTimeoutMs == 1000 && WindowsUiaDriver.DefaultTransactionTimeoutMs == 3000,
                "Default UIA timeouts must be 1000ms connection / 3000ms transaction");
            Check(WindowsRunWindowState.RestoreSettleDelayMs(true) == 550 && WindowsRunWindowState.RestoreSettleDelayMs(false) == 300,
                "Chromium/Electron restore settle delay must be 550ms while Win32 stays 300ms");
        });
        Case("phase1_5_unique_macro_name_and_loopback_origin_and_expand_shadow", () => {
            Check(MacroEditorAdapter.AllocateUniqueDraftName(Array.Empty<string>()) == "New Macro 1",
                "Empty library must allocate 'New Macro 1'");
            Check(MacroEditorAdapter.AllocateUniqueDraftName(new[] { "New Macro 1", "new macro 2", "Test" }) == "New Macro 3",
                "Case-insensitive collision must skip used numbers and allocate 'New Macro 3'");
            var localCurrent = new WindowsElementSelector("1", "btn", "MenuItem", "", "ANOVA") {
                Web = true, FrameworkId = "Chrome", WebHost = "http://127.0.0.1:62424"
            };
            Check(WindowsSelectorMatching.WebOriginMatches(localCurrent, "http://127.0.0.1:58312"),
                "CurrentDocument loopback origins with dynamic ports must match");
            var localListed = localCurrent with { TabGuard = new(WindowsWindowScope.OnlyListed, Array.Empty<WindowsExtraWindow>()) };
            Check(!WindowsSelectorMatching.WebOriginMatches(localListed, "http://127.0.0.1:58312"),
                "OnlyListed loopback origin mismatch must still be rejected");
            var remoteSel = localCurrent with { WebHost = "https://example.com" };
            Check(!WindowsSelectorMatching.WebOriginMatches(remoteSel, "https://other.com"),
                "External origins must never match across hosts");
            Check(WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.Expand),
                "Expand step must support unified visual fallback");
        });
        Case("window_resolver_allows_uwp_popup_to_hosted_application_frame_only", () => {
            IntPtr resolvedAllowed = WindowsWindowResolver.ResolveOwned(
                (IntPtr)2, 20,
                h => h == (IntPtr)1 ? "ApplicationFrameWindow" : "PopupHost",
                h => h == (IntPtr)2 ? (IntPtr)1 : IntPtr.Zero,
                h => h == (IntPtr)1 ? 10u : 20u,
                hostsProcess: (frame, childPid) => frame == (IntPtr)1 && childPid == 20u);
            Check(resolvedAllowed == (IntPtr)1, "Hosted UWP popup owned by ApplicationFrameWindow must resolve to frame");

            IntPtr resolvedNotHosted = WindowsWindowResolver.ResolveOwned(
                (IntPtr)2, 20,
                h => h == (IntPtr)1 ? "ApplicationFrameWindow" : "PopupHost",
                h => h == (IntPtr)2 ? (IntPtr)1 : IntPtr.Zero,
                h => h == (IntPtr)1 ? 10u : 20u,
                hostsProcess: (_, _) => false);
            Check(resolvedNotHosted == IntPtr.Zero, "Unrelated ApplicationFrameWindow must still reject cross-process owner");

            IntPtr resolvedForeign = WindowsWindowResolver.ResolveOwned(
                (IntPtr)2, 20,
                h => h == (IntPtr)1 ? "ForeignWindow" : "PopupHost",
                h => h == (IntPtr)2 ? (IntPtr)1 : IntPtr.Zero,
                h => h == (IntPtr)1 ? 10u : 20u,
                hostsProcess: (_, _) => true);
            Check(resolvedForeign == IntPtr.Zero, "Non-ApplicationFrameWindow class must always reject cross-process owner");
        });
        Case("repeated_pick_tracker_suggests_visual_on_third_retry", () => {
            var tracker = new MacroEditorAdapter.RepeatedPickTracker();
            var s1 = new WindowsElementSelector("1.1", "btnA", "Button", "Button", "Ekle");
            var s2 = new WindowsElementSelector("1.2", "btnB", "Button", "Button", "Diger");
            Check(!tracker.RecordPick(s1), "1st pick must not suggest");
            tracker.RecordDelete(s1);
            Check(!tracker.RecordPick(s1), "2nd pick (1st retry) must not suggest");
            tracker.RecordDelete(s1);
            Check(tracker.RecordPick(s1), "3rd pick (2nd consecutive retry) must suggest visual");
            Check(!tracker.RecordPick(s1), "Counter resets after suggestion");
            tracker.RecordDelete(s1);
            Check(!tracker.RecordPick(s2), "Picking different element resets retry streak");
        });
        Case("chromium_uia_background_capable_includes_electron_framework_id", () => {
            var webSel = new WindowsElementSelector("1", "b1", "Button", "", "Kaydet") { Web = true, FrameworkId = "Chrome" };
            var electronSel = new WindowsElementSelector("2", "b2", "Button", "", "Cal") { Web = false, FrameworkId = "Chrome" };
            var win32Sel = new WindowsElementSelector("3", "b3", "Button", "Button", "Tamam") { Web = false, FrameworkId = "Win32" };
            Check(WindowsUiaDriver.IsChromiumUiaBackgroundCapable(webSel, WindowsActionMethod.Invoke), "Web UIA must support background");
            Check(WindowsUiaDriver.IsChromiumUiaBackgroundCapable(electronSel, WindowsActionMethod.Invoke), "Electron UIA with FrameworkId=Chrome must support background");
            Check(!WindowsUiaDriver.IsChromiumUiaBackgroundCapable(electronSel, WindowsActionMethod.ElementCenterClick), "ElementCenterClick requires visible foreground window");
            Check(!WindowsUiaDriver.IsChromiumUiaBackgroundCapable(win32Sel, WindowsActionMethod.Invoke), "Win32 controls must keep normal scope usability rules");
        });
        Case("unified_direct_visual_covers_promoted_expand_menu_buttons", () => {
            Check(WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.InvokeElement), "InvokeElement must allow direct unified visual");
            Check(WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.SelectItem), "SelectItem must allow direct unified visual");
            Check(WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.Expand), "Expand must allow direct unified visual for Store overflow menus");
            Check(!WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.SetText), "SetText must not dispatch direct click");
            Check(!WindowsUiaDriver.SupportsUnifiedDirectVisual(WindowsStepKind.FocusWindow), "FocusWindow must not dispatch direct click");
        });
        Case("preflight_uipi_and_cloak_and_background_collapse_rules", () => {
            Check(!WindowsPreflight.IsBlockedByUipi(0x2000u, false, 0x2000u, false), "Medium to Medium must not be blocked");
            Check(WindowsPreflight.IsBlockedByUipi(0x2000u, false, 0x3000u, false), "Medium to High must be blocked by UIPI");
            Check(!WindowsPreflight.IsBlockedByUipi(0x2000u, true, 0x3000u, false), "uiAccess must bypass UIPI block");
            Check(WindowsPreflight.IsBlockedByUipi(0x2000u, false, 0u, true), "AccessDenied must be treated as UIPI blocked");
            Check(!WindowsPreflight.IsBlockedByUipi(0x3000u, false, 0x3000u, false), "High to High must not be blocked");

            Check(WindowsPreflight.CloakReason(0u, 0u) == null, "Uncloaked window must pass");
            Check(WindowsPreflight.CloakReason(2u, 0u) != null, "Outer cloaked window must return reason");
            Check(WindowsPreflight.CloakReason(0u, 2u) != null, "Hosted cloaked CoreWindow must return reason");

            var steamClass = new WindowsWindowTarget(1, 10, 1, @"C:\Program Files (x86)\Steam\other.exe", "SDL_app", "Steam");
            var steamExe = new WindowsWindowTarget(2, 11, 1, @"C:\Program Files (x86)\Steam\steam.exe", "Main", "Steam");
            var notepad = new WindowsWindowTarget(3, 12, 1, @"C:\Windows\System32\notepad.exe", "Notepad", "Not Defteri");
            Check(WindowsPreflight.CollapsesTreeInBackground(steamClass), "SDL_app must require foreground");
            Check(WindowsPreflight.CollapsesTreeInBackground(steamExe), "steam.exe must require foreground");
            Check(!WindowsPreflight.CollapsesTreeInBackground(notepad), "Notepad must not be flagged as background collapsing");
        });
        Case("window_resolver_ownerless_transient_popups_and_orphan_rejection", () => {
            Check(WindowsWindowResolver.IsTransientPopupClass("Qt6111QWindowPopupDropShadowSaveBits", 0L), "Qt popup must be transient");
            Check(WindowsWindowResolver.IsTransientPopupClass("ComboLBox", 0L), "ComboLBox must be transient");
            Check(WindowsWindowResolver.IsTransientPopupClass("SumatraWgDefaultWinClass", 0L), "Sumatra popup must be transient");
            Check(WindowsWindowResolver.IsTransientPopupClass("SALTMPSUBFRAME", 0L), "LibreOffice SALTMPSUBFRAME must be transient");
            Check(WindowsWindowResolver.IsTransientPopupClass("Chrome_WidgetWin_1", 0x80L), "Chrome toolwindow must be transient");
            Check(!WindowsWindowResolver.IsTransientPopupClass("Chrome_WidgetWin_1", 0L), "Main Chrome window must not be transient");
            Check(!WindowsWindowResolver.IsTransientPopupClass("Notepad", 0L), "Notepad must not be transient");

            var qtPopup = (IntPtr)20;
            var mainSamePid = (IntPtr)10;
            var otherPidMain = (IntPtr)30;
            var windows = new[] {
                (qtPopup, 100u, 5u, "Qt6111QWindowPopupDropShadowSaveBits", 0L, true),
                (otherPidMain, 200u, 9u, "Notepad", 0L, true),
                (mainSamePid, 100u, 5u, "Qt6111QWindowIcon", 0L, true)
            };
            Check(WindowsWindowResolver.ResolveOwnerlessPopupHost(qtPopup, 100u, 5u, IntPtr.Zero, otherPidMain, windows) == mainSamePid,
                "Ownerless Qt popup must bind to same-PID main window");
            Check(WindowsWindowResolver.ResolveOwnerlessPopupHost(qtPopup, 999u, 5u, IntPtr.Zero, otherPidMain, windows) == IntPtr.Zero,
                "Ownerless popup must never bind to a different PID");
            Check(WindowsWindowResolver.ResolveOwnerlessPopupHost(qtPopup, 100u, 5u, IntPtr.Zero, IntPtr.Zero,
                new[] { (qtPopup, 100u, 5u, "Qt6111QWindowPopupDropShadowSaveBits", 0L, true) }) == IntPtr.Zero,
                "Ownerless popup with no host must return zero");
            Check(WindowsWindowResolver.ResolveOwned(qtPopup, 100u, _ => "Qt6111QWindowPopupDropShadowSaveBits", _ => IntPtr.Zero, _ => 100u) == IntPtr.Zero,
                "Orphan transient popup must be rejected by ResolveOwned");
        });
        Case("walk_duplicate_runtime_id_keeps_tree_complete_but_cycle_marks_incomplete", () => {
            var dupChildren = new Dictionary<string, string[]> {
                ["root"] = new[] { "left", "right" },
                ["left"] = new[] { "dup" },
                ["right"] = new[] { "dup" },
                ["dup"] = Array.Empty<string>()
            };
            var dupResult = WindowsUiaDriver.WalkGraphIds("root", id => id, id => dupChildren[id]);
            Check(dupResult.Complete, "Duplicate RuntimeId across sibling branches must keep tree complete");
            Check(dupResult.Visited.Count(x => x == "dup") == 1, "Duplicate RuntimeId must be visited only once");

            var cycleChildren = new Dictionary<string, string[]> {
                ["A"] = new[] { "B" },
                ["B"] = new[] { "A" }
            };
            var cycleResult = WindowsUiaDriver.WalkGraphIds("A", id => id, id => cycleChildren[id]);
            Check(!cycleResult.Complete, "True ancestor cycle must mark tree incomplete");
        });
        Case("p1_select_item_legacy_order_modal_invoke_recovery_and_fake_invoke_filter", () => {
            Check(WindowsMethods.Compatible(WindowsStepKind.SelectItem, WindowsActionMethod.LegacyDefault),
                "SelectItem must accept LegacyDefault");
            var standard = new WindowsActionProvider { AllowSoftPinFallback = true };
            standard.Send[WindowsActionMethod.Select] = () => { };
            standard.Send[WindowsActionMethod.LegacyDefault] = () => { };
            standard.Send[WindowsActionMethod.ElementCenterClick] = () => { };
            Check(standard.AvailableOrderedMethods(WindowsStepKind.SelectItem)
                .SequenceEqual(new[] { WindowsActionMethod.Select, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ElementCenterClick }),
                "Default SelectItem order must be Select -> LegacyDefault -> ElementCenterClick");

            var qt = new WindowsActionProvider { AllowSoftPinFallback = true, PreferLegacySelect = true };
            qt.Send[WindowsActionMethod.Select] = () => { };
            qt.Send[WindowsActionMethod.LegacyDefault] = () => { };
            qt.Send[WindowsActionMethod.ElementCenterClick] = () => { };
            Check(qt.AvailableOrderedMethods(WindowsStepKind.SelectItem)
                .SequenceEqual(new[] { WindowsActionMethod.LegacyDefault, WindowsActionMethod.Select, WindowsActionMethod.ElementCenterClick }),
                "Qt/Win32 SelectItem order must prefer LegacyDefault");
            var selStep = new WindowsMacroStep(WindowsStepKind.SelectItem, new("1.1", "t", "TabItem", "QListWidget", "Ses"), "Ses");
            Check(qt.ResolveEffectiveMethod(selStep, out _) == WindowsActionMethod.LegacyDefault,
                "PreferLegacySelect auto step must choose LegacyDefault");

            var modal = new WindowsActionProvider { ModalWindowAppeared = () => true };
            modal.Send[WindowsActionMethod.Invoke] = () => throw new TimeoutException("COM timeout") { HResult = unchecked((int)0x80131505) };
            var invokeStep = new WindowsMacroStep(WindowsStepKind.InvokeElement, new("1.2", "add", "Button", "QPushButton", "Ekle"), "Ekle");
            var res = modal.Execute(invokeStep, default);
            Check(res.Sent && !res.Verified, "0x80131505 with modal window must recover as Dispatched");

            Check(WindowsAncestorPromotion.IsFakeInvokeAction("Qt", "Group"), "Qt Group fake invoke must be filtered");
            Check(WindowsAncestorPromotion.IsFakeInvokeAction("Qt", "Text"), "Qt Text fake invoke must be filtered");
            Check(WindowsAncestorPromotion.IsFakeInvokeAction("Qt", "Pane"), "Qt Pane fake invoke must be filtered");
            Check(WindowsAncestorPromotion.IsFakeInvokeAction("Chrome", "Separator"), "Separator must always be filtered");
            Check(!WindowsAncestorPromotion.IsFakeInvokeAction("Chrome", "Text"), "Chromium Text+Invoke (Steam top menu) must be preserved");
        });
        Case("p1_selector_ids_unicode_turkish_and_tabitem_collapse", () => {
            Check(WindowsSelectorMatching.UnstableWebId("list_id_10_0"), "VS Code list_id_N_N must be unstable");
            Check(WindowsSelectorMatching.UnstableWebId("«r3s»/settings/audio"), "React 19 guillemet id must be unstable");
            Check(WindowsSelectorMatching.UnstableWebId("dyn-toolbar-1"), "Edge dyn- id must be unstable");

            Check(WindowsSelectorMatching.NonIdentifyingId("base"), "SVG base id must be non-identifying");
            Check(WindowsSelectorMatching.NonIdentifyingId("Layer_2"), "SVG Layer_N id must be non-identifying");
            Check(WindowsSelectorMatching.NonIdentifyingId("arrowBase"), "arrowBase id must be non-identifying");
            Check(WindowsSelectorMatching.NonIdentifyingId("OBSApp.OBSBasic.menubar.QAction"), "Qt .QAction id must be non-identifying");
            Check(WindowsSelectorMatching.NonIdentifyingId("ContentTextBlock"), "WinUI3 ContentTextBlock must be non-identifying");

            Check(WindowsNameRule.NormalizeName("\u200BMicrosoft\u200B Edge\u200E") == "Microsoft Edge", "Invisible Unicode chars must be stripped");
            Check(WindowsNameRule.NormalizeName("\uea7f New File...") == "New File...", "Leading PUA icon glyph must be stripped");
            Check(WindowsSelectorMatching.TurkishContainsIgnoreCase("OMEGA.HAİ8038", "omega.hai8038"), "Turkish İ/i must match case-insensitively");
            Check(WindowsSelectorMatching.DynamicNameSuffixMatches("Explorer", "Explorer (Ctrl+Shift+E)"), "Desktop shortcut suffix must match");

            var chromeUnstable = new WindowsElementSelector("1", "list_id_10_0", "ListItem", "", "app.cs") { Web = false, FrameworkId = "Chrome" };
            Check(WindowsSelectorMatching.AppliesUnstableId(chromeUnstable), "AppliesUnstableId must cover FrameworkId=Chrome");
            Check(WindowsSelectorMatching.IdentifyingId(chromeUnstable) == "", "Chrome unstable id must not identify");

            var outer = new object();
            var inner = new object();
            var collapsed = WindowsUiaDriver.CollapseDuplicateTabItems(
                new[] { outer, inner },
                o => ("TabItem", "Ses", "settings/audio"),
                o => ReferenceEquals(o, inner) ? outer : null);
            Check(collapsed.Count == 1 && ReferenceEquals(collapsed[0], outer), "Duplicate parent-child TabItem must collapse to outer");
        });
        Case("p1_audit_fixes_chrome_unstable_id_in_part_and_desktop_findin_fallback", () => {
            var expected = new WindowsElementSelector("1", "list_id_10_0", "ListItem", "", "app.cs") { Web = false, FrameworkId = "Chrome" };
            var live = new WindowsElementSelector("2", "list_id_10_1", "ListItem", "", "app.cs") { Web = false, FrameworkId = "Chrome" };
            Check(WindowsSelectorMatching.Element(expected, live), "Chrome non-web Element() must ignore unstable list_id_N_N");
            Check(WindowsSelectorMatching.CoreElement(expected, live), "Chrome non-web CoreElement() must ignore unstable list_id_N_N");

            var ancExpected = new WindowsSelectorPart("", "Pane", "", "Microsoft Edge");
            var ancActual = new WindowsSelectorPart("", "Pane", "", "\u200BMicrosoft\u200B Edge\u200E");
            Check(WindowsSelectorMatching.Part(ancExpected, ancActual), "Ancestor Part() must normalize invisible Unicode chars");

            var calls = new List<WindowsScopedSearch.Query>();
            var desktopSel = new WindowsElementSelector("1", "", "Button", "", "Explorer") { Web = false, FrameworkId = "Chrome" };
            WindowsScopedSearch.Find(new object(), desktopSel, (_, q) => {
                calls.Add(q);
                return Array.Empty<object>();
            }, _ => "", default);
            Check(calls.Count == 2 && calls[0].Name == "Explorer" && calls[1].Name == "" && calls[1].ControlType == "Button",
                "Desktop FindIn must fall back to ControlType-only query when exact Name returns 0");
        });
        Case("p2_blind_surface_and_html_select_proactive_warnings", () => {
            var client = new WindowsVisualSize(1000, 800);
            var bigCanvas = new Rectangle(0, 0, 800, 600);
            var smallBtn = new Rectangle(10, 10, 80, 32);

            Check(WindowsUiaDriver.DetectBlindSurfaceWarning("ComboBox", "Chrome", true, smallBtn, client, false) != null,
                "HTML <select> must emit proactive warning");
            Check(WindowsUiaDriver.DetectBlindSurfaceWarning("Pane", "Win32", false, bigCanvas, client, false) != null,
                "Large leaf Pane canvas must emit proactive warning");
            Check(WindowsUiaDriver.DetectBlindSurfaceWarning("Image", "XAML", false, bigCanvas, client, false) != null,
                "Large leaf Image canvas must emit proactive warning");
            Check(WindowsUiaDriver.DetectBlindSurfaceWarning("Pane", "Win32", false, bigCanvas, client, true) == null,
                "Container Pane with children must not emit blind surface warning");
            Check(WindowsUiaDriver.DetectBlindSurfaceWarning("Button", "Win32", false, smallBtn, client, false) == null,
                "Small Button must not emit blind surface warning");
        });
        Case("live_bugfix_uncovered_ignores_clickthrough_overlay_and_cloaked_windows", () => {
            Check(!VisualNative.IsOccludingWindow(true, false, 0x800A8L, 0u), "Click-through NVIDIA overlay must not occlude");
            Check(!VisualNative.IsOccludingWindow(true, false, 0L, 2u), "Cloaked window must not occlude");
            Check(VisualNative.IsOccludingWindow(true, false, 0L, 0u), "Normal visible window must occlude");
            Check(VisualNative.IsOccludingWindow(true, false, 0x80000L, 0u), "Layered non-clickthrough window must still occlude");
        });
        Case("live_bugfix_disambiguate_duplicate_named_desktop_items", () => {
            var item1 = new WindowsElementSelector("10.1", "", "ListItem", "QListWidgetItem", "Arena_Multicam_SBS")
                { FrameworkId = "Qt", SiblingOrdinal = 1, NextSiblingName = "Arena_SingleCam_Phase3" };
            var item2 = new WindowsElementSelector("10.2", "", "ListItem", "QListWidgetItem", "Arena_Multicam_SBS")
                { FrameworkId = "Qt", SiblingOrdinal = 2, PreviousSiblingName = "Arena_SingleCam_Phase3" };
            var result = WindowsSelectorMatching.DisambiguateDuplicateNamed(item1, new[] { item1, item2 });
            Check(result.SiblingOrdinal == 1, "Duplicate-named Qt ListItem must be disambiguated by SiblingOrdinal");
            Check(WindowsSelectorMatching.Element(result, item1) && !WindowsSelectorMatching.Element(result, item2),
                "Disambiguated selector must match only the picked ListItem");
        });
        Case("hybrid_surface_policy_defaults_mirror_and_existing_profile", () => {
            var m = new JsonVeriModeli();
            Check(!HybridSurfacePolicy.IsHybrid(m), "Default surface must be TamYuzey");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "K1") == HybridZoneMode.Aktif, "K1 default must be Aktif");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "K3") == HybridZoneMode.FareAlani, "K3 default with bottom physical click must be FareAlani");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "SolKenar") == HybridZoneMode.Aktif, "Right-hand primary rail SolKenar must be Aktif");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "SagKenar") == HybridZoneMode.FareAlani, "Right-hand secondary rail SagKenar must be FareAlani");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "AltOrta") == HybridZoneMode.FareAlani, "AltOrta must be FareAlani");
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "UstOrta") == HybridZoneMode.FareAlani, "UstOrta must be FareAlani");
            Check(!HybridSurfacePolicy.HasExistingUserProfile(m, 0, 0, 0), "Empty model must not be existing profile");
            Check(HybridSurfacePolicy.HasExistingUserProfile(m, 1, 0, 0), "Model with macro must be existing profile");

            m.hibrit_alt_tik = false;
            Check(HybridSurfacePolicy.ResolveZoneMode(m, "K3") == HybridZoneMode.Aktif && HybridSurfacePolicy.ResolveZoneMode(m, "K4") == HybridZoneMode.Aktif,
                "Disabling bottom physical click must open K3/K4");

            m.hibrit_bolge_modlari = new Dictionary<string, string> { ["K1"] = "DevreDisi", ["SolKenar"] = "FareAlani" };
            HybridSurfacePolicy.ApplyHandednessMirror(m, "Sol");
            Check(m.hibrit_el == "Sol", "Handedness must switch to Sol");
            Check(m.hibrit_bolge_modlari["K2"] == "DevreDisi" && m.hibrit_bolge_modlari["SagKenar"] == "FareAlani",
                "Mirroring must swap left/right zone overrides without deleting them");
            Check(!m.hibrit_bolge_modlari.ContainsKey("K1") && !m.hibrit_bolge_modlari.ContainsKey("SolKenar"),
                "Old keys must be moved to mirrored counterparts");

            // ResolveEffectiveEdgeMode handedness & active-zone gate checks
            var hRight = new JsonVeriModeli { yuzey_modu = HybridSurfacePolicy.SurfaceHybrid, sol_kenar_modu = "Brightness" };
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hRight, TouchpadEdge.Left) == "Brightness", "Explicit Brightness on primary rail must be respected");
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hRight, TouchpadEdge.Right) == null, "Right-hand secondary rail must be blocked by default");
            var hLeft = new JsonVeriModeli { yuzey_modu = HybridSurfacePolicy.SurfaceHybrid, hibrit_el = "Sol" };
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hLeft, TouchpadEdge.Right) == "Volume", "Left-hand unset primary rail (Right) must fall back to Volume");
            hLeft.hibrit_birincil_ses = false;
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hLeft, TouchpadEdge.Right) == "CustomMacro", "Left-hand unset primary rail with primary volume disabled must be CustomMacro");
            Check(HybridSurfacePolicy.ResolveEffectiveEdgeMode(hLeft, TouchpadEdge.Left) == null, "Left-hand secondary rail (Left) must be blocked by default");
        });
        Case("starter_profile_seeder_fresh_and_existing_guard", () => {
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-seeder-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try {
                // 1) Fresh empty profile
                string freshPath = Path.Combine(tempDir, "fresh", "ayarlar.json");
                Directory.CreateDirectory(Path.GetDirectoryName(freshPath)!);
                AyarlarYoneticisi.Yapilandir(freshPath);
                AyarlarYoneticisi.Yukle();
                using (var svc = new WindowsMacroService(freshPath + ".windows.json", () => new WindowsUiaDriver(), () => false))
                {
                    var profile = new ProfileStore(freshPath);
                    bool seeded = StarterProfileSeeder.TrySeedFreshProfile(svc, profile);
                    Check(seeded, "Fresh profile must be seeded");
                    var doc = profile.Snapshot();
                    Check(doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind == TriggerKind.RegionHold) == 6,
                        $"Expected 6 Hold bindings, got {doc.Bindings.Count}");
                    Check(doc.Bindings.Any(b => b.TriggerRef == TriggerRef.Hold(4)), "Hold(4) Test/Tanı must exist");
                    Check(doc.Bindings.Any(b => b.TriggerRef == TriggerRef.Hold(5)), "Hold(5) Duraklat/Uyandır must exist");
                    var s = AyarlarYoneticisi.KopyaAl();
                    Check(s.baslangic_varsayilanlari_uygulandi && s.sag_kenar_modu == "Volume" && EdgeModePolicy.ResolveLeftEdgeMode(s) == "Brightness" && !s.bloke_jestleri,
                        "Starter edges and flags must be applied");
                    Check(!StarterProfileSeeder.TrySeedFreshProfile(svc, profile), "Second call must be a no-op");
                }

                // 2) Existing user profile must not be overwritten
                string existPath = Path.Combine(tempDir, "existing", "ayarlar.json");
                Directory.CreateDirectory(Path.GetDirectoryName(existPath)!);
                AyarlarYoneticisi.Yapilandir(existPath);
                AyarlarYoneticisi.Yukle();
                using (var svc2 = new WindowsMacroService(existPath + ".windows.json", () => new WindowsUiaDriver(), () => false))
                {
                    svc2.Save(new AutomationMacroDefinition
                    {
                        Id = "user-custom-1",
                        Name = "Kullanıcı Makrosu",
                        Target = new AutomationTarget(AutomationTechnology.System),
                        Steps = new() { new AutomationStep(WindowsStepKind.Delay, null, "500") }
                    });
                    var profile2 = new ProfileStore(existPath);
                    bool seeded2 = StarterProfileSeeder.TrySeedFreshProfile(svc2, profile2);
                    Check(!seeded2, "Existing user profile must not be seeded");
                    Check(profile2.Snapshot().Bindings.Count == 0, "Existing user profile bindings must remain untouched");
                    var s2 = AyarlarYoneticisi.KopyaAl();
                    Check(s2.baslangic_varsayilanlari_uygulandi && s2.giris_rehberi_kapatildi,
                        "Existing user profile must set both flags true");
                }
            }
            finally {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });
        Case("stage1_starter_seeder_profile_is_not_treated_as_existing_user", () => {
            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-stage1-profile-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try {
                string freshPath = Path.Combine(tempDir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(freshPath);
                AyarlarYoneticisi.Yukle();
                using var svc = new WindowsMacroService(freshPath + ".windows.json", () => new WindowsUiaDriver(), () => false);
                var profile = new ProfileStore(freshPath);
                Check(StarterProfileSeeder.TrySeedFreshProfile(svc, profile), "Fresh profile must be seeded");

                var seededSettings = AyarlarYoneticisi.KopyaAl();
                var seededMacros = svc.AutomationDefinitions;
                var seededBindings = profile.Snapshot().Bindings;

                Check(seededSettings.tik_engelleme && seededSettings.fiziksel_tik_engelleme == false && !ClickBlockPolicy.ResolvePhysicalClickBlock(seededSettings),
                    "Freshly seeded profile must enable tap-to-click block while explicitly keeping physical click unblocked");

                Check(!OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(seededSettings, seededMacros, seededBindings, 0),
                    "Freshly seeded starter profile must NOT be treated as an existing user profile");

                var customMacroList = seededMacros.Concat(new[] {
                    new AutomationMacroDefinition
                    {
                        Id = "user-custom-stage1",
                        Name = "User Macro",
                        Target = new AutomationTarget(AutomationTechnology.System),
                        Steps = new() { new AutomationStep(WindowsStepKind.Delay, null, "100") }
                    }
                }).ToList();
                Check(OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(seededSettings, customMacroList, seededBindings, 0),
                    "Adding a user macro must mark profile as existing");

                var customBindingList = seededBindings.Concat(new[] {
                    new BindingDefinition
                    {
                        Id = "user-binding-stage1",
                        TriggerRef = TriggerRef.Hold(1),
                        MacroId = "any",
                        ContextCondition = new ContextCondition(ContextKind.Global),
                        Enabled = true,
                        Priority = 0,
                        MigrationTrigger = ""
                    }
                }).ToList();
                Check(OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(seededSettings, seededMacros, customBindingList, 0),
                    "Adding a user binding must mark profile as existing");

                Check(OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(seededSettings, seededMacros, seededBindings, 1),
                    "Having a custom gesture must mark profile as existing");

                var customEdge = AyarlarYoneticisi.KopyaAl();
                customEdge.sag_kenar_modu = "Brightness";
                Check(OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(customEdge, seededMacros, seededBindings, 0),
                    "Customizing right edge beyond starter Volume must mark profile as existing");

                var disabledZone = AyarlarYoneticisi.KopyaAl();
                disabledZone.kapali_bolgeler = new[] { 1 };
                Check(OverviewAndSettingsAdapter.ComputeHasExistingUserProfile(disabledZone, seededMacros, seededBindings, 0),
                    "Having disabled zones must mark profile as existing");
            }
            finally {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });
        Case("stage1_web_settings_form_clamps_size_for_small_and_150dpi_screens", () => {
            var full = WebSettingsForm.ComputeClampedWindowSizes(new Rectangle(0, 0, 1920, 1040));
            Check(full.InitialSize == new Size(1160, 760) && full.MinSize == new Size(920, 620),
                $"1080p must keep default size, got {full}");

            var laptop = WebSettingsForm.ComputeClampedWindowSizes(new Rectangle(0, 0, 1366, 728));
            Check(laptop.InitialSize == new Size(1160, 704) && laptop.MinSize == new Size(920, 620),
                $"1366x728 must clamp height to 704, got {laptop}");

            var dpi150 = WebSettingsForm.ComputeClampedWindowSizes(new Rectangle(0, 0, 1280, 680));
            Check(dpi150.InitialSize == new Size(1160, 656) && dpi150.MinSize == new Size(920, 620),
                $"1080p @ 150% DPI must clamp height to 656, got {dpi150}");

            var tiny = WebSettingsForm.ComputeClampedWindowSizes(new Rectangle(0, 0, 800, 560));
            Check(tiny.InitialSize == new Size(776, 536) && tiny.MinSize == new Size(776, 536),
                $"Tiny screen must clamp both initial and min size, got {tiny}");

            var empty = WebSettingsForm.ComputeClampedWindowSizes(Rectangle.Empty);
            Check(empty.InitialSize == new Size(1160, 760) && empty.MinSize == new Size(920, 620),
                $"Empty working area must fall back to defaults, got {empty}");
        });
        Case("stage1_web_settings_form_detects_missing_wwwroot_index", () => {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-wwwroot-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try {
                bool missing = WebSettingsForm.HasValidWwwRoot(tempDir, out string ww, out string idx);
                Check(!missing && !Directory.Exists(ww),
                    "Missing wwwroot must return false without creating the directory");

                Directory.CreateDirectory(ww);
                Check(!WebSettingsForm.HasValidWwwRoot(tempDir, out _, out _),
                    "Empty wwwroot without index.html must return false");

                File.WriteAllText(idx, "<!doctype html>");
                Check(WebSettingsForm.HasValidWwwRoot(tempDir, out _, out _),
                    "wwwroot with index.html must return true");
            }
            finally {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });
        Case("stage2a_external_mouse_detector_filters_virtual_and_touchpad_names", () => {
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(null), "Null name must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(""), "Empty name must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#ELAN06FA&Col01#5&1234#"), "ELAN touchpad must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#SYNA30A2&Col01#5&1234#"), "Synaptics touchpad must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#VID_06CB&PID_CE26&Col01#5&1234#"), "Synaptics VID_06CB touchpad must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#VID_04F3&PID_311C&Col01#5&1234#"), "ELAN VID_04F3 touchpad must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\ACPI#MSFT0001#4&1234#"), "I2C/ACPI MSFT touchpad must be excluded");
            Check(!ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\Root#RDP_MOU#0000#"), "RDP virtual mouse must be excluded");
            Check(ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#VID_046D&PID_C53F&MI_00#7&1234#"), "USB Logitech mouse must be detected as external");
            Check(ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#SYNERGY_MOUSE_01#7&1234#"), "Device merely containing 'SYN' must not be falsely excluded");
            Check(ExternalMouseDetector.IsLikelyExternalMouseDeviceName(@"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d_PID&b025#"), "Bluetooth external mouse must be detected");
        });
        Case("stage2e_clipboard_practice_layout_fits_working_area", () => {
            var areas = new[] {
                new Rectangle(0, 0, 1920, 1040),
                new Rectangle(0, 0, 1366, 728),
                new Rectangle(0, 0, 1280, 680)
            };
            foreach (var area in areas) {
                var (source, targets) = ClipboardPracticeWindows.ComputePracticeLayout(area);
                Check(targets.Length == 3, "Must return 3 independent target windows");
                Check(area.Contains(source), $"Source {source} must fit inside {area}");
                for (int i = 0; i < targets.Length; i++) {
                    Check(area.Contains(targets[i]), $"Target[{i}] {targets[i]} must fit inside {area}");
                    Check(!source.IntersectsWith(targets[i]), $"Source {source} must not overlap Target[{i}] {targets[i]}");
                    for (int j = i + 1; j < targets.Length; j++) {
                        Check(!targets[i].IntersectsWith(targets[j]), $"Target[{i}] must not overlap Target[{j}]");
                    }
                }
            }
        });
        Case("subwave_4c_single_window_clipboard_practice_layout_and_dpi", () => {
            var areas = new[] {
                new Rectangle(0, 0, 1920, 1040),
                new Rectangle(0, 0, 1536, 824), // 125% DPI logical working area
                new Rectangle(0, 0, 1366, 728),
                new Rectangle(0, 0, 1280, 680)
            };
            foreach (var area in areas) {
                var win = ClipboardPracticeWindows.ComputeSingleWindowLayout(area);
                Check(area.Contains(win), $"Single practice window {win} must fit inside {area}");
                var (_, targets) = ClipboardPracticeWindows.ComputePracticeLayout(area);
                Check(targets.Length == 3, "Expected 3 staggered targets");
                for (int i = 0; i < targets.Length; i++) {
                    Check(win.Contains(targets[i]), $"Target[{i}] {targets[i]} must stay inside window {win}");
                    for (int j = i + 1; j < targets.Length; j++) {
                        Check(!targets[i].IntersectsWith(targets[j]), $"Target[{i}] must not overlap Target[{j}]");
                    }
                }
                int distinctX = targets.Select(t => t.Left).Distinct().Count();
                Check(distinctX >= 2, $"Expected staggered horizontal target positions on {area}, got {string.Join(",", targets.Select(t => t.Left))}");
            }

            int completedCalls = 0;
            using var form = ClipboardPracticeWindows.BuildPracticeForm(
                ClipboardPracticeWindows.ComputeSingleWindowLayout(new Rectangle(0, 0, 1536, 824)),
                () => completedCalls++);
            Check(form.AutoScaleMode == AutoScaleMode.Dpi, "Practice form must use AutoScaleMode.Dpi");

            var allBoxes = new List<TextBox>();
            void CollectBoxes(Control root) {
                foreach (Control c in root.Controls) {
                    if (c is TextBox tb) allBoxes.Add(tb);
                    if (c.HasChildren) CollectBoxes(c);
                }
            }
            CollectBoxes(form);

            var sources = allBoxes.Where(b => b.ReadOnly).OrderBy(b => b.Name).ToArray();
            var targetsBoxes = allBoxes.Where(b => !b.ReadOnly).OrderBy(b => b.Name).ToArray();
            Check(sources.Length == 3, $"Expected 3 read-only source boxes, got {sources.Length}");
            Check(targetsBoxes.Length == 3, $"Expected 3 writable target boxes, got {targetsBoxes.Length}");
            Check(sources.All(s => s.WordWrap && s.Multiline), "All source boxes must enable Multiline and WordWrap");
            Check(targetsBoxes.All(t => t.WordWrap && t.Multiline), "All target boxes must enable Multiline and WordWrap");

            targetsBoxes[0].Text = sources[0].Text;
            Check(completedCalls == 0, "Should not complete after 1 target");
            targetsBoxes[1].Text = sources[1].Text;
            Check(completedCalls == 0, "Should not complete after 2 targets");
            targetsBoxes[2].Text = sources[2].Text;
            Check(completedCalls == 1, $"Expected completion callback once, got {completedCalls}");
            // Changing text again must not re-fire completion
            targetsBoxes[2].Text = "";
            targetsBoxes[2].Text = sources[2].Text;
            Check(completedCalls == 1, $"Completion callback must fire only once, got {completedCalls}");
        });
        Case("subwave_4e_ui_language_policy_normalizes_and_omits_default", () => {
            Check(UiLanguagePolicy.Normalize(null) == "en", "null defaults to en");
            Check(UiLanguagePolicy.Normalize("") == "en", "empty defaults to en");
            Check(UiLanguagePolicy.Normalize("en") == "en", "en stays en");
            Check(UiLanguagePolicy.Normalize("en-US") == "en", "en-US normalizes to en");
            Check(UiLanguagePolicy.Normalize("fr") == "en", "unknown language falls back to en");
            Check(UiLanguagePolicy.Normalize("tr") == "tr", "tr stays tr");
            Check(UiLanguagePolicy.Normalize("TR") == "tr", "TR normalizes to tr");
            Check(UiLanguagePolicy.Normalize("tr-TR") == "tr", "tr-TR normalizes to tr");
            Check(UiLanguagePolicy.NormalizeForStorage("en") == null, "default en omitted from storage");
            Check(UiLanguagePolicy.NormalizeForStorage("fr") == null, "unknown omitted from storage");
            Check(UiLanguagePolicy.NormalizeForStorage("tr") == "tr", "tr stored as tr");
            Check(UiLanguagePolicy.NormalizeForStorage("tr-TR") == "tr", "tr-TR stored as tr");
        });
        Case("showcase_examples_no_delay_warnings", () => {
            string[] ids = { "ticket-watcher", "clipboard-cleaner", "vat-calculator", "progress-watcher", "tab-collector", "approval-auditor" };
            foreach (var id in ids) {
                var draft = new WindowsDraft();
                ShowcaseMacroExamples.Populate(id, draft);
                var warns = WindowsMacroWarnings.Evaluate(draft);
                var bad = warns.Where(w => w.Id is "long_fixed_delay" or "missing_delay_between_steps").ToArray();
                Check(bad.Length == 0, $"Showcase '{id}' produced delay warning: {string.Join(", ", bad.Select(b => b.Id + ":" + b.Title))}");
            }
        });
        Case("hybrid_engine_geometry_option_b", () => {
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(750, 450)) == HybridZoneId.Center, "Center point");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(40, 40)) == HybridZoneId.K1, "Top-left L corner K1");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1460, 40)) == HybridZoneId.K2, "Top-right L corner K2");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(40, 860)) == HybridZoneId.K3, "Bottom-left L corner K3");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1460, 860)) == HybridZoneId.K4, "Bottom-right L corner K4");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(40, 450)) == HybridZoneId.LeftRail, "Left rail middle");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1460, 450)) == HybridZoneId.RightRail, "Right rail middle");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(750, 30)) == HybridZoneId.TopCenter, "Top center");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(750, 870)) == HybridZoneId.BottomCenter, "Bottom center");
        });
        Case("edge_tap_trigger_ref_validation", () => {
            var single = TriggerRef.EdgeTap(TouchpadEdge.Right, 1);
            var dbl = TriggerRef.EdgeTap(TouchpadEdge.Left, 2);
            var triple = TriggerRef.EdgeTap(TouchpadEdge.Top, 3);
            var bad = TriggerRef.EdgeTap(TouchpadEdge.Top, 4);
            Check(single.IsValid && dbl.IsValid && triple.IsValid && !bad.IsValid, "EdgeTap count bounds (1..3)");
            Check(single.ToString().Contains("Right edge") && single.ToString().Contains("1 tap"), "EdgeTap label");
            Check(triple.ToString().Contains("Top edge") && triple.ToString().Contains("3 tap"), "EdgeTap 3x label");

            var hold = TriggerRef.EdgeHold(TouchpadEdge.Left);
            Check(hold.IsValid && hold.ToString().Contains("Left edge") && hold.ToString().Contains("hold"), "EdgeHold valid & label");
            var parsedTriple = BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"EdgeTap","edge":"Bottom","count":3}"""));
            Check(parsedTriple == TriggerRef.EdgeTap(TouchpadEdge.Bottom, 3), "BridgeJsonHelpers parses EdgeTap count=3");
            var parsedHold = BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"EdgeHold","edge":"Right"}"""));
            Check(parsedHold == TriggerRef.EdgeHold(TouchpadEdge.Right), "BridgeJsonHelpers parses EdgeHold");
            bool badThrown = false;
            try { BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"EdgeTap","edge":"Top","count":4}""")); }
            catch (InvalidOperationException) { badThrown = true; }
            Check(badThrown, "BridgeJsonHelpers rejects EdgeTap count=4");
        });
        Case("dilim1_needs_first_save_false_for_saved_system_macro", () => {
            string dir = Path.Combine(Path.GetTempPath(), "ct-d1-sys-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string settingsPath = Path.Combine(dir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                var sysMacro = new AutomationMacroDefinition
                {
                    Id = "sys-d1-play-pause",
                    Name = "Play / Pause",
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new()
                    {
                        new AutomationStep(WindowsStepKind.SystemCommand, null, new SystemCommandCall("media.playPause", new()).ToJson())
                        { Palette = true, AvailableActions = new[] { WindowsStepKind.SystemCommand } }
                    }
                };
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                File.WriteAllText(settingsPath + ".system.json",
                    JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { sysMacro } }, jsonOpts));
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var profile = new ProfileStore(settingsPath);
                profile.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                profile.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions);
                var editor = new MacroEditorAdapter(() => service, () => profile, (_, _) => { });
                editor.HandleAsync("macro.openDraft", JsonSerializer.Deserialize<JsonElement>("""{"id":"sys-d1-play-pause"}""")).GetAwaiter().GetResult();
                var draftField = typeof(MacroEditorAdapter).GetField("_draft", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var draft = (WindowsDraft)draftField.GetValue(editor)!;
                Check(!MacroBlockQuestions.NeedsFirstSave(service, draft), "Saved System macro must not require first save (false dirty flag).");
                var unsaved = new WindowsDraft();
                Check(MacroBlockQuestions.NeedsFirstSave(service, unsaved), "Truly new macro must still require first save.");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        Case("dilim1_full_surface_auto_blocks_two_finger_tap_hybrid_respects_toggle", () => {
            var fullDefault = new JsonVeriModeli { yuzey_modu = null, iki_parmak_tik_engelle = false };
            var fullKeys = TouchpadAyarlari.BuildKeysForSettings(fullDefault);
            Check(fullKeys.Contains("TwoFingerTapEnabled"), "Full Surface must auto-block Windows 2-finger tap.");

            var hybridOff = new JsonVeriModeli { yuzey_modu = HybridSurfacePolicy.SurfaceHybrid, iki_parmak_tik_engelle = false };
            var hybridOffKeys = TouchpadAyarlari.BuildKeysForSettings(hybridOff);
            Check(!hybridOffKeys.Contains("TwoFingerTapEnabled"), "Hybrid Frame must respect iki_parmak_tik_engelle=false.");

            var hybridOn = new JsonVeriModeli { yuzey_modu = HybridSurfacePolicy.SurfaceHybrid, iki_parmak_tik_engelle = true };
            var hybridOnKeys = TouchpadAyarlari.BuildKeysForSettings(hybridOn);
            Check(hybridOnKeys.Contains("TwoFingerTapEnabled"), "Hybrid Frame must include TwoFingerTapEnabled when toggle is true.");
        });
        Case("dilim1_hybrid_hold_never_dispatches_full_surface_region_hold_and_supports_edge_hold", () => {
            string canvasPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "src", "Core", "CanvasInput.cs");
            if (!File.Exists(canvasPath))
                canvasPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Core", "CanvasInput.cs");
            if (!File.Exists(canvasPath))
                canvasPath = Path.GetFullPath(Path.Combine("src", "Core", "CanvasInput.cs"));
            string src = File.ReadAllText(canvasPath);
            int holdIdx = src.IndexOf("_contacts.HoldArmed += point => {", StringComparison.Ordinal);
            Check(holdIdx >= 0, "HoldArmed handler must exist.");
            int hybridIdx = src.IndexOf("bool isHybrid = HybridSurfacePolicy.IsHybrid(", holdIdx, StringComparison.Ordinal);
            int pttIdx = src.IndexOf("_pttHoldRegion = r;", holdIdx, StringComparison.Ordinal);
            Check(hybridIdx > holdIdx && pttIdx > hybridIdx, "isHybrid guard must run before Full Surface _pttHoldRegion check.");
            int hybridEnd = src.IndexOf("int r = Dollar1.GetTouchpadRegion(", hybridIdx, StringComparison.Ordinal);
            Check(hybridEnd > hybridIdx, "Full Surface region lookup must come after Hybrid branch.");
            string hybridBody = src.Substring(hybridIdx, hybridEnd - hybridIdx);
            Check(!hybridBody.Contains("TriggerRef.Hold(r)") && !hybridBody.Contains("HoldWanted(r)"),
                "Hybrid hold branch must never dispatch Full Surface RegionHold.");
            Check(hybridBody.Contains("TriggerRef.EdgeHold("), "Hybrid hold branch must dispatch EdgeHold for edge zones.");
            Check(src.Contains("_pendingEdgeTapCount = 0;"), "CancelContact/ResetCanvas must clear _pendingEdgeTapCount.");
        });
        Case("dilim2_hybrid_draw_trigger_supports_off_and_default_corner_pull", () => {
            Check(HybridSurfacePolicy.ResolveDrawTrigger(null) == HybridSurfacePolicy.DrawCornerPull, "Default draw trigger must be KoseIceCek.");
            Check(HybridSurfacePolicy.ResolveDrawTrigger("Kapali") == HybridSurfacePolicy.DrawOff, "Kapali must resolve to DrawOff.");
            Check(HybridSurfacePolicy.NormalizeDrawTriggerForStorage("Kapali") == "Kapali", "Kapali must persist as Kapali.");
            Check(HybridSurfacePolicy.NormalizeDrawTriggerForStorage("KoseIceCek") == null, "Default KoseIceCek normalizes to null.");
        });
        Case("hybrid_frame_layout_policy_clamps_and_classifies", () => {
            var def = HybridFrameLayoutPolicy.Default();
            Check(HybridFrameLayoutPolicy.IsDefault(def), "Default layout detection");
            Check(HybridFrameLayoutPolicy.NormalizeForStorage(def) == null, "Default normalizes to null");
            var clamped = HybridFrameLayoutPolicy.Normalize(new HybridFrameLayout { LeftWidthPct = 35, RightWidthPct = 35, TopHeightPct = 40, K1HeightPct = 5 });
            Check(100.0 - clamped.LeftWidthPct - clamped.RightWidthPct >= 63.9, "Center corridor >= 64%");
            Check(clamped.TopHeightPct <= 25.0 && clamped.K1HeightPct >= clamped.TopHeightPct, "Top height and K1 sync");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(50, 80), def) == HybridZoneId.K1, "Layout K1");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1450, 80), def) == HybridZoneId.K2, "Layout K2");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(750, 50), def) == HybridZoneId.TopCenter, "Layout TopCenter");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(40, 360), def) == HybridZoneId.LeftRail, "Layout LeftRail upper 3/5");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(40, 760), def) == HybridZoneId.Center, "Layout bottom 2/5 open as Center");
            var lShape = new HybridFrameLayout { TopHeightPct = 14.5, RightWidthPct = 9.6, K2WidthPct = 22.0, K2HeightPct = 28.0, LeftWidthPct = 9.6, K1WidthPct = 20.0, K1HeightPct = 26.0 };
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1230, 100), lShape) == HybridZoneId.K2, "L-shape K2 horizontal arm");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1410, 220), lShape) == HybridZoneId.K2, "L-shape K2 vertical arm");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1260, 220), lShape) == HybridZoneId.Center, "L-shape K2 inner cutout is Center");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(1410, 350), lShape) == HybridZoneId.RightRail, "L-shape below K2 vertical arm is RightRail");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(210, 200), lShape) == HybridZoneId.Center, "L-shape K1 inner cutout is Center");
            Check(HybridFrameEngine.ClassifyPoint(new PointF2D(75, 200), lShape) == HybridZoneId.K1, "L-shape K1 vertical arm");
        });
        Case("hybrid_engine_birthpos_and_contactid_reuse_cleanup", () => {
            var eng = new HybridFrameEngine();
            Func<HybridZoneId, HybridZoneMode> modeOf = z => z is HybridZoneId.LeftRail or HybridZoneId.K1 ? HybridZoneMode.Aktif : HybridZoneMode.FareAlani;

            // Frame 1: contact id=1 lands on LeftRail with Confidence=0
            var r1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(40, 450), true, false) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(r1, modeOf, 100) == HybridSessionState.EdgePending, "Unconfident edge contact starts EdgePending");
            Check(eng.TryGetBirthPosition(1, out var bp1) && bp1.X == 40f, "birthPos must be recorded even when Confidence=0");

            // Frame 2: same id=1 drifts into center with Confidence=1 after 45 ms -> still locks from birthPos!
            var r2 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(600, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(r2, modeOf, 145) == HybridSessionState.EdgeLocked, "Must lock from birthPos once confident after 40ms");

            // Frame 3: id=1 lifts (TipSwitch=0) -> birthPos MUST be purged immediately!
            var r3 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(600, 450), false, true) }, 0, false, false, true, true);
            Check(eng.ObserveFrame(r3, modeOf, 160) == HybridSessionState.Idle, "Lift resets to Idle");
            Check(eng.BirthPositionCount == 0 && !eng.TryGetBirthPosition(1, out _), "birthPos MUST be cleared on TipSwitch=0");
            Check(eng.EdgeDrainUntilMs == 160 + HybridFrameEngine.PostLiftEdgeDrainMs, "Edge lift must arm 90ms post-lift drain");

            // Frame 4: firmware reuses ContactId=1 in Center -> must be MouseAllowed, NOT stale LeftRail!
            var r4 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(750, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(r4, modeOf, 300) == HybridSessionState.MouseAllowed, "Reused ContactId in center must be MouseAllowed");
        });
        Case("polish_hybrid_quick_edge_tap_arms_post_lift_drain_mouse_stays_open", () => {
            var eng = new HybridFrameEngine();
            Func<HybridZoneId, HybridZoneMode> modeOf = z => z is HybridZoneId.LeftRail or HybridZoneId.K1 ? HybridZoneMode.Aktif : HybridZoneMode.FareAlani;

            // Quick tap in K1 (stays in EdgePending, never hits 40ms lock)
            var downK1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(40, 40), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(downK1, modeOf, 100) == HybridSessionState.EdgePending, "Quick edge tap starts in EdgePending");
            var upK1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(40, 40), false, true) }, 0, false, false, true, true);
            Check(eng.ObserveFrame(upK1, modeOf, 120) == HybridSessionState.Idle, "Lift returns to Idle");
            Check(eng.EdgeDrainUntilMs == 120 + HybridFrameEngine.PostLiftEdgeDrainMs, "Quick lift from EdgePending must arm post-lift click drain");

            // Center mouse tap must leave EdgeDrainUntilMs == 0
            var downCenter = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(2, new PointF2D(750, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(downCenter, modeOf, 500) == HybridSessionState.MouseAllowed, "Center tap is MouseAllowed");
            var upCenter = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(2, new PointF2D(750, 450), false, true) }, 0, false, false, true, true);
            Check(eng.ObserveFrame(upCenter, modeOf, 520) == HybridSessionState.Idle, "Center lift returns to Idle");
            Check(eng.EdgeDrainUntilMs == 0, "Center mouse lift must NOT arm click drain");
        });
        Case("hybrid_engine_multitouch_taint_clutching_typing_and_oneshot", () => {
            var eng = new HybridFrameEngine();
            Func<HybridZoneId, HybridZoneMode> modeOf = z => z is HybridZoneId.LeftRail or HybridZoneId.K1 ? HybridZoneMode.Aktif : HybridZoneMode.FareAlani;

            // 2 -> 1 irreversible taint
            var two = new TouchpadReport((IntPtr)1, new List<TouchpadContact> {
                new(1, new PointF2D(40, 450), true, true),
                new(2, new PointF2D(750, 450), true, true)
            }, 2, false, false, true, true);
            Check(eng.ObserveFrame(two, modeOf, 100) == HybridSessionState.MouseAllowed && eng.MultiTouchTainted, "2 fingers taint session");
            var oneEdge = new TouchpadReport((IntPtr)1, new List<TouchpadContact> {
                new(1, new PointF2D(40, 450), true, true)
            }, 1, false, false, true, true);
            Check(eng.ObserveFrame(oneEdge, modeOf, 200) == HybridSessionState.MouseAllowed, "2->1 drop must stay MouseAllowed");

            // Full lift clears taint
            var lift = new TouchpadReport((IntPtr)1, new List<TouchpadContact>(), 0, false, false, true, true);
            Check(eng.ObserveFrame(lift, modeOf, 220) == HybridSessionState.Idle && !eng.MultiTouchTainted, "All up clears taint");

            // n=0 physical click while Idle stays Idle
            var zeroClick = new TouchpadReport((IntPtr)1, new List<TouchpadContact>(), 0, true, false, true, true);
            Check(eng.ObserveFrame(zeroClick, modeOf, 300) == HybridSessionState.Idle, "n=0 physical click stays Idle");
            eng.ObserveFrame(lift, modeOf, 320);

            // Typing guard suppresses edge lock for 200ms
            eng.NoteKeyboardActivity(500);
            Check(eng.ObserveFrame(oneEdge, modeOf, 600) == HybridSessionState.MouseAllowed, "Typing guard suppresses edge lock");
            eng.ObserveFrame(lift, modeOf, 620);

            // Conditional clutching: >=10mm drag arms 210ms suppression
            var c1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(500, 450), true, true) }, 1, false, false, true, true);
            var c2 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(1, new PointF2D(900, 450), true, true) }, 1, false, false, true, true);
            eng.ObserveFrame(c1, modeOf, 1000);
            eng.ObserveFrame(c2, modeOf, 1050);
            eng.ObserveFrame(lift, modeOf, 1080);
            Check(eng.IsClutchingGuarded(1150), "Drag >=10mm must arm clutching guard");
            Check(eng.ObserveFrame(oneEdge, modeOf, 1150) == HybridSessionState.MouseAllowed, "Clutching suppresses edge lock");
            eng.ObserveFrame(lift, modeOf, 1180);

            // One-Shot Draw arm allows center contact into EdgeLocked
            eng.ArmOneShotDraw(2000);
            Check(eng.IsOneShotDrawArmed(2100), "One-Shot Draw must be armed");
            Check(!eng.IsOneShotDrawArmed(5000), "One-Shot Draw must time out after 2500ms");
            var centerDown = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(5, new PointF2D(750, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(centerDown, modeOf, 2100) == HybridSessionState.EdgeLocked && eng.OneShotDrawSessionActive,
                "Armed One-Shot Draw locks center stroke for drawing");
            eng.ObserveFrame(lift, modeOf, 2200);
            Check(!eng.OneShotDrawSessionActive && !eng.IsOneShotDrawArmed(2210), "One-Shot Draw disarms after lift");

            // Edge movement classification
            Check(HybridFrameEngine.ClassifyEdgeMovement(HybridZoneId.LeftRail, new PointF2D(40, 450), new PointF2D(50, 460)) == HybridEdgeGesture.Tap, "Small move is Tap");
            Check(HybridFrameEngine.ClassifyEdgeMovement(HybridZoneId.LeftRail, new PointF2D(40, 450), new PointF2D(55, 250)) == HybridEdgeGesture.ParallelSlide, "Vertical rail move is ParallelSlide");
            Check(HybridFrameEngine.ClassifyEdgeMovement(HybridZoneId.LeftRail, new PointF2D(40, 450), new PointF2D(220, 450)) == HybridEdgeGesture.InwardPull, "Inward rail move is InwardPull");
            Check(HybridFrameEngine.ClassifyEdgeMovement(HybridZoneId.K1, new PointF2D(40, 40), new PointF2D(200, 200)) == HybridEdgeGesture.InwardPull, "Corner diagonal move is InwardPull");

            // ClickGuard hybrid pure rules
            Check(!TouchpadClickGuard.ShouldBlockHybridMove(true, true, (int)HybridSessionState.EdgeLocked, false, IntPtr.Zero, 100), "Passive onboarding never blocks move");
            Check(!TouchpadClickGuard.ShouldBlockHybridMove(true, false, (int)HybridSessionState.MouseAllowed, false, IntPtr.Zero, 100), "MouseAllowed never blocks move");
            Check(TouchpadClickGuard.ShouldBlockHybridMove(true, false, (int)HybridSessionState.EdgeLocked, false, IntPtr.Zero, 100), "EdgeLocked blocks move");
            Check(!TouchpadClickGuard.ShouldBlockHybridPress(true, true, (int)HybridSessionState.EdgeLocked, false, IntPtr.Zero, 500, 100), "Passive onboarding never blocks press");
            Check(!TouchpadClickGuard.ShouldBlockHybridPress(true, false, (int)HybridSessionState.Idle, false, IntPtr.Zero, 0, 100), "Idle n=0 press passes through");
            Check(TouchpadClickGuard.ShouldBlockHybridPress(true, false, (int)HybridSessionState.Idle, false, IntPtr.Zero, 190, 150), "Post-lift 90ms drain blocks phantom tap-to-click");
            Check(!TouchpadClickGuard.ShouldBlockHybridPress(true, false, (int)HybridSessionState.Idle, false, IntPtr.Zero, 190, 210), "After drain window Idle press passes");
        });
        Case("hybrid_engine_ptp_lift_with_nonzero_contactcount_resets_to_idle", () => {
            var eng = new HybridFrameEngine();
            Func<HybridZoneId, HybridZoneMode> modeOf = z => z is HybridZoneId.LeftRail or HybridZoneId.K1 ? HybridZoneMode.Aktif : HybridZoneMode.FareAlani;

            // 1. Center contact -> MouseAllowed
            var center = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(0, new PointF2D(750, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(center, modeOf, 100) == HybridSessionState.MouseAllowed, "Center contact must be MouseAllowed");

            // 2. Real Win11 PTP lift frame: TipSwitch=0 but ContactCount=1 (slot count) -> MUST reset to Idle!
            var ptpLift1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(0, new PointF2D(750, 450), false, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(ptpLift1, modeOf, 120) == HybridSessionState.Idle, "PTP lift with ContactCount=1 and TipSwitch=0 must reset to Idle");

            // 3. Subsequent LeftRail touch must lock cleanly (not stay stuck in MouseAllowed)
            var left1 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(0, new PointF2D(40, 450), true, true) }, 1, false, false, true, true);
            Check(eng.ObserveFrame(left1, modeOf, 200) == HybridSessionState.EdgePending, "LeftRail touch after PTP lift must enter EdgePending");
            Check(eng.ObserveFrame(left1, modeOf, 245) == HybridSessionState.EdgeLocked, "LeftRail touch after 45ms must enter EdgeLocked");
            eng.ObserveFrame(new TouchpadReport((IntPtr)1, new List<TouchpadContact> { new(0, new PointF2D(40, 450), false, true) }, 1, false, false, true, true), modeOf, 260);
            Check(eng.State == HybridSessionState.Idle, "Edge PTP lift with ContactCount=1 must reset to Idle");

            // 4. Two-finger PTP lift frame (ContactCount=2, both IsTouching=false) must NOT taint and MUST reset to Idle
            var ptpLift2 = new TouchpadReport((IntPtr)1, new List<TouchpadContact> {
                new(0, new PointF2D(700, 450), false, true),
                new(1, new PointF2D(800, 450), false, true)
            }, 2, false, false, true, true);
            Check(eng.ObserveFrame(ptpLift2, modeOf, 400) == HybridSessionState.Idle && !eng.MultiTouchTainted,
                "Two-finger PTP lift with ContactCount=2 and TipSwitch=0 must stay Idle and untainted");
        });
        Case("paket1_bugfix_regressions_return_previous_parse_trigger_readtext_and_guard", () => {
            // window.returnPrevious routing: exclude from MacroBlock4B.NeedsWindow, reject direct MacroBlock5C.Execute,
            // and invoke real ReturnFocus from the runner.
            Check(!MacroBlock4B.NeedsWindow("window.returnPrevious"), "window.returnPrevious MacroBlock4B.NeedsWindow dışında kalmalı");
            Check(MacroBlock5C.Handles("window.returnPrevious"), "MacroBlock5C.Handles('window.returnPrevious') true kalmalı");

            var retStep = new AutomationStep(
                WindowsStepKind.SystemCommand,
                null,
                new SystemCommandCall("window.returnPrevious", new()).ToJson());
            bool directThrew = false;
            try
            {
                SystemCommandCall.TryParse(retStep.Text, out var parsedRet, out _);
                MacroBlock5C.Execute(retStep, parsedRet, new MacroValues(() => ""), new DesktopMacroLocalHost(), null, default).GetAwaiter().GetResult();
            }
            catch (InvalidDataException)
            {
                directThrew = true;
            }
            Check(directThrew, "MacroBlock5C.Execute('window.returnPrevious') stub yerine InvalidDataException fırlatmalı");

            var retDef = new AutomationMacroDefinition
            {
                Id = "paket1-return-prev",
                Name = "Önceki pencere testi",
                Target = new AutomationTarget(AutomationTechnology.System),
                Steps = new() { retStep }
            };
            var fakeDriver = new Paket1FakeAutomationDriver();
            var fakeWithFg = new FakeGhostRunNative { Foreground = (IntPtr)0x4321 };
            var resWithFg = AutomationMacroRunner.ExecuteAsync(fakeDriver, retDef, () => true, _ => { }, CancellationToken.None, runNative: fakeWithFg).GetAwaiter().GetResult();
            Check(resWithFg.Status == AutomationStatus.Verified && fakeWithFg.Calls.Contains("returnFocus") && resWithFg.Steps[0].Message == "Returned to previous window.",
                $"Ön plan penceresi varken ReturnFocus çağrılmalı: status={resWithFg.Status}, msg={resWithFg.Steps[0].Message}, calls={string.Join(",", fakeWithFg.Calls)}");

            var fakeNoFg = new FakeGhostRunNative { Foreground = IntPtr.Zero };
            var resNoFg = AutomationMacroRunner.ExecuteAsync(fakeDriver, retDef, () => true, _ => { }, CancellationToken.None, runNative: fakeNoFg).GetAwaiter().GetResult();
            Check(resNoFg.Status == AutomationStatus.Verified && !fakeNoFg.Calls.Contains("returnFocus") && resNoFg.Steps[0].Message == "No previous window to return to.",
                $"Önceki pencere yokken ReturnFocus çağrılmamalı: status={resNoFg.Status}, msg={resNoFg.Steps[0].Message}");

            // Shared BridgeJsonHelpers.ParseTrigger and BlueprintAdapter trigger validation
            Check(BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"MultiPinch","fingers":3}""")) == TriggerRef.MultiPinch(3),
                "MultiPinch ayrıştırılmalı");
            Check(BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"MultiSpread","fingers":4}""")) == TriggerRef.MultiSpread(4),
                "MultiSpread ayrıştırılmalı");
            Check(BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"CornerPull","region":1}""")) == TriggerRef.CornerPull(1),
                "CornerPull ayrıştırılmalı");
            Check(BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>("""{"kind":"TipTap","direction":"Left"}""")) == TriggerRef.TipTap(SwipeDirection.Left),
                "TipTap ayrıştırılmalı");

            foreach (string badJson in new[]
            {
                """{"kind":"RegionTap","region":9,"count":1}""",
                """{"kind":"RegionTap","region":1}""",
                """{"kind":"MultiPinch","fingers":1}"""
            })
            {
                bool rejected = false;
                try { _ = BridgeJsonHelpers.ParseTrigger(JsonSerializer.Deserialize<JsonElement>(badJson)); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, $"Geçersiz tetikleyici reddedilmeli: {badJson}");
            }

            string prevSettings = AyarlarYoneticisi.DosyaYolu;
            string bpDir = Path.Combine(Path.GetTempPath(), "ct-paket1-bp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(bpDir);
            try
            {
                string settingsPath = Path.Combine(bpDir, "ayarlar.json");
                AyarlarYoneticisi.Yapilandir(settingsPath);
                AyarlarYoneticisi.Yukle();
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(AyarlarYoneticisi.KopyaAl(), service);
                var adapter = new BlueprintAdapter(() => store, () => service, AyarlarYoneticisi.KopyaAl);

                var instPinch = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.install",
                    JsonSerializer.Deserialize<JsonElement>("""{"blueprintId":"music.play_pause","trigger":{"kind":"MultiPinch","fingers":3}}""")).GetAwaiter().GetResult());
                Check(!instPinch.GetProperty("skipped").GetBoolean(), "BlueprintAdapter MultiPinch tetikleyiciyle kurulmalı");

                var instCorner = JsonSerializer.SerializeToElement(adapter.HandleAsync("blueprint.install",
                    JsonSerializer.Deserialize<JsonElement>("""{"blueprintId":"music.duck_toggle","trigger":{"kind":"CornerPull","region":1}}""")).GetAwaiter().GetResult());
                Check(!instCorner.GetProperty("skipped").GetBoolean(), "BlueprintAdapter CornerPull tetikleyiciyle kurulmalı");
            }
            finally
            {
                AyarlarYoneticisi.Yapilandir(prevSettings);
                try { Directory.Delete(bpDir, true); } catch { }
            }

            // file.readText must not swallow OperationCanceledException when a fallback exists
            var (fallbackText, usedFallback) = MacroBlock6C.ReadTextWithFallbackAsync(
                "olmayan.txt", "yedek", CancellationToken.None,
                (_, _, _) => Task.FromException<string>(new IOException("kilitli"))).GetAwaiter().GetResult();
            Check(usedFallback && fallbackText == "yedek", "IOException fallback değerini kullanmalı");

            bool cancelPropagated = false;
            try
            {
                _ = MacroBlock6C.ReadTextWithFallbackAsync(
                    "olmayan.txt", "yedek", CancellationToken.None,
                    (_, _, _) => Task.FromException<string>(new TaskCanceledException("iptal"))).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                cancelPropagated = true;
            }
            Check(cancelPropagated, "file.readText fallback varken OperationCanceledException yutmamalı");

            // DestructiveGuard fails closed on corrupt PNG bytes; null/empty stays 0.0
            Check(DestructiveGuard.ComputeSaturatedRedRatio(null) == 0.0, "null PNG için oran 0.0 kalmalı");
            Check(DestructiveGuard.ComputeSaturatedRedRatio(Array.Empty<byte>()) == 0.0, "boş PNG için oran 0.0 kalmalı");
            byte[] corruptPng = { 1, 2, 3, 4, 5 };
            Check(DestructiveGuard.ComputeSaturatedRedRatio(corruptPng) == 1.0, "Bozuk PNG için ComputeSaturatedRedRatio fail-closed 1.0 dönmeli");
            var corruptRisk = DestructiveGuard.Evaluate("İkon", null, null, null, "Button", false, false, corruptPng);
            Check(corruptRisk.Level == ActionRiskLevel.Blocked && !DestructiveGuard.AllowsPhysicalFallback(corruptRisk),
                $"Bozuk PNG güvenlik kapısında Blocked olmalı; bulunan={corruptRisk}");
        });
        Case("paket3_shadow_fallback_squirrel_caption_and_failure_bundle_diagnostics", () => {
            // WindowsUiaDriver.ShouldFallbackToShadowVisual
            using var canceledCts = new CancellationTokenSource();
            canceledCts.Cancel();
            Check(WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("yok") { ElementAbsent = true }, CancellationToken.None),
                "ElementAbsent + iptalsiz token ShadowVisual yedeğine düşmeli");
            Check(WindowsUiaDriver.ShouldFallbackToShadowVisual(new OperationCanceledException(), CancellationToken.None),
                "İç uiaBudget iptali (dış token iptalsiz) ShadowVisual yedeğine düşmeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new OperationCanceledException(), canceledCts.Token),
                "Dış token iptal edildiyse ShadowVisual yedeğine düşmemeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("Parola / korumalı alana işlem gönderilmedi."), CancellationToken.None),
                "Parola reddi ShadowVisual yedeğine düşmemeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("Seçici birden fazla öğeyle eşleşiyor."), CancellationToken.None),
                "Belirsizlik reddi ShadowVisual yedeğine düşmemeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("Sekme değişti") { IdentityMismatch = IdentityMismatch.Tab }, CancellationToken.None),
                "Kimlik uyuşmazlığı ShadowVisual yedeğine düşmemeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(new WindowsOperationException("Gönderilmiş olabilir", mayHaveChangedApplication: true), CancellationToken.None),
                "MayHaveChangedApplication ShadowVisual yedeğine düşmemeli");
            Check(WindowsUiaDriver.ShouldFallbackToShadowVisual(
                new WindowsOperationException("uiaBudget doldu", false, new OperationCanceledException()), CancellationToken.None),
                "Dış token aktifken sarılmış uiaBudget iptali ShadowVisual yedeğine düşmeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(
                new WindowsOperationException("uiaBudget doldu", false, new OperationCanceledException()), canceledCts.Token),
                "Dış token iptal edildiyse sarılmış OperationCanceledException ShadowVisual yedeğine düşmemeli");
            Check(!WindowsUiaDriver.ShouldFallbackToShadowVisual(
                new WindowsOperationException("uiaBudget doldu", true, new OperationCanceledException()), CancellationToken.None),
                "MayHaveChangedApplication true ise sarılmış OperationCanceledException ShadowVisual yedeğine düşmemeli");

            // WindowsWindowDiscovery.TryParseSquirrelAppFolder
            Check(WindowsWindowDiscovery.TryParseSquirrelAppFolder("app-1.0.9015", out var v1) && v1 == new Version(1, 0, 9015),
                "app-1.0.9015 Squirrel klasörü olarak tanınmalı");
            Check(WindowsWindowDiscovery.TryParseSquirrelAppFolder("app-2.1.0-beta", out var v2) && v2 == new Version(2, 1, 0),
                "app-2.1.0-beta Squirrel klasörü olarak tanınmalı");
            Check(!WindowsWindowDiscovery.TryParseSquirrelAppFolder("Application", out _),
                "Application Squirrel klasörü olmamalı");

            // MacroFailureBundle.CaptureCore appends capture error to diagnosticHints without reordering primaryHint
            string tempRoot = Path.Combine(Path.GetTempPath(), "ct-paket3-fb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                var macro = new AutomationMacroDefinition
                {
                    Id = "p3-fb",
                    Name = "Paket 3 Hata Testi",
                    Target = new AutomationTarget(AutomationTechnology.Windows,
                        new WindowsWindowTarget(101, 202, 123456, @"C:\App\Demo.exe", "DemoClass", "Demo")),
                    Steps = new List<AutomationStep>()
                };
                var run = new AutomationRunResult(
                    AutomationStatus.Failed,
                    "Öğe zaman aşımına uğradı.",
                    new[] { new AutomationStepResult(1, AutomationStatus.Failed, "Zaman aşımı", false) })
                {
                    IdentityMismatch = IdentityMismatch.WindowMissing
                };
                var provider = new ThrowingPngFailureSnapshotProvider(
                    new FailureWindowInfo(999, "Demo Updater", "#32770", 303, "Update", @"C:\App\Update.exe",
                        100, 100, 320, 260, false, false, 0, true, 999, 999, 0),
                    new[] { new FailureVisibleWindow(999, "Demo Updater", "#32770", "Update", 100, 100, 320, 260, false) },
                    "Window | \"Demo Updater\"");
                var t0 = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);
                var summary = MacroFailureBundle.CaptureCore(tempRoot, macro, TriggerRef.Tap(1, 1), run, provider, t0, maxRetained: 2, selfElevatedOverride: false);
                Check(summary != null && !summary.HasScreenshot && summary.HasUiaSummary, "PNG hatası paket yazımını engellememeli");
                Check(summary!.PrimaryHint.Contains("UIPI:", StringComparison.Ordinal),
                    $"AnalyzeHints primaryHint önceliği korunmalı; bulunan={summary.PrimaryHint}");
                string reportJson = File.ReadAllText(Path.Combine(summary.FolderPath, "report.json"));
                Check(reportJson.Contains("CaptureAnnotatedPng", StringComparison.Ordinal) && reportJson.Contains("InvalidOperationException", StringComparison.Ordinal),
                    "diagnosticHints içinde CaptureAnnotatedPng hatası yer almalı");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        });
        Case("rontgen_scorer_ranks_button_over_text_wrapper_and_offscreen", () => {
            var win = new Rectangle(0, 0, 1280, 720);
            static CachedUiaSnapshot Snap(string ct, string name, string autoId, string cls, Rectangle bounds, bool offscreen = false, string aria = "")
                => new(100, 50000, ct, name, autoId, cls, "Chrome", bounds, offscreen, aria, "", "", "", 0, "1.2");

            var btn = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                Snap("Button", "Clear Events", "clear-btn", "btn", new Rectangle(100, 100, 120, 36), aria: "button"),
                win, HasInvoke: true, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            var text = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                Snap("Text", "Clear Events", "", "", new Rectangle(108, 108, 100, 20)),
                win, HasInvoke: false, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: true, IsOpaqueOverlay: false));

            var wrapper = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                Snap("Pane", "", "", "", new Rectangle(0, 0, 1200, 680)),
                win, HasInvoke: false, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: true, IsOpaqueOverlay: false));

            var offscreen = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                Snap("Button", "Hidden", "", "", new Rectangle(0, 0, 0, 0), offscreen: true),
                win, HasInvoke: true, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            Check(btn.Bucket == RontgenLayerBucket.Functional && btn.Score >= 80, $"Button yüksek puan almalı: {btn.Score}");
            Check(btn.Score > text.Score && text.Score > wrapper.Score && wrapper.Score >= offscreen.Score,
                $"Sıra hatalı: btn={btn.Score}, text={text.Score}, wrapper={wrapper.Score}, off={offscreen.Score}");
            Check(offscreen.Bucket == RontgenLayerBucket.Infrastructure, $"Offscreen Infrastructure olmalı: {offscreen.Bucket}");
        });
        Case("rontgen_scorer_fake_invoke_never_beats_real_button", () => {
            var win = new Rectangle(0, 0, 1280, 720);
            var fakeGroup = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(100, 50026, "Group", "Save", "", "", "Chrome", new Rectangle(100, 100, 100, 36), false, "", "", "", "", 0, "1.3"),
                win, HasInvoke: true, IsFakeInvoke: true, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: true, IsOpaqueOverlay: false));

            var realBtn = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(100, 50000, "Button", "Save", "", "", "Chrome", new Rectangle(100, 100, 100, 36), false, "button", "", "", "", 0, "1.4"),
                win, HasInvoke: true, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            Check(fakeGroup.Badges.Contains("Fake Invoke"), "FakeInvoke rozeti olmalı.");
            Check(realBtn.Score > fakeGroup.Score, $"Gerçek Button FakeInvoke Group'u geçmeli: btn={realBtn.Score}, fake={fakeGroup.Score}");
        });
        Case("rontgen_scorer_richedit_document_is_functional_editor", () => {
            var win = new Rectangle(0, 0, 1280, 720);
            var doc = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(200, 50030, "Document", "Text editor", "", "RichEditD2DPT", "Win32", new Rectangle(20, 80, 600, 400), false, "", "", "", "", 0, "2.1"),
                win, HasInvoke: false, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: true, HasText: true, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            Check(doc.RoleLabel == "Editor" && doc.Score >= 60 && doc.Bucket == RontgenLayerBucket.Functional,
                $"RichEditD2DPT Editor >= 60 olmalı: score={doc.Score}, role={doc.RoleLabel}");
        });
        Case("rontgen_scorer_unstable_web_id_penalized_and_opaque_overlay_demoted", () => {
            var win = new Rectangle(0, 0, 1280, 720);
            var durable = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(100, 50000, "Button", "OK", "confirm-btn", "", "Chrome", new Rectangle(100, 100, 90, 34), false, "", "", "", "", 0, "3.1"),
                win, HasInvoke: true, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            var unstable = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(100, 50000, "Button", "OK", "react-aria-984312345", "", "Chrome", new Rectangle(100, 100, 90, 34), false, "", "", "", "", 0, "3.2"),
                win, HasInvoke: true, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: false, IsOpaqueOverlay: false));

            var overlay = RontgenLayerScorer.Score(new RontgenLayerScoreInput(
                new CachedUiaSnapshot(100, 50033, "Pane", "", "", "", "Chrome", new Rectangle(0, 0, 500, 400), false, "", "", "", "", 0, "3.3"),
                win, HasInvoke: false, IsFakeInvoke: false, HasToggle: false, HasRangeValue: false,
                HasValue: false, HasText: false, HasExpandCollapse: false, HasSelectionItem: false,
                IsReadOnly: true, IsOpaqueOverlay: true));

            Check(durable.Score > unstable.Score, $"Kalıcı ID kırılgan ID'yi geçmeli: durable={durable.Score}, unstable={unstable.Score}");
            Check(unstable.Badges.Contains("Fragile ID"), "Kırılgan ID rozeti olmalı.");
            Check(overlay.Bucket == RontgenLayerBucket.Infrastructure, $"Opak overlay Infrastructure olmalı: {overlay.Score}");
        });
        Case("paketB_missing_delay_warning_and_long_delay_hint", () => {
            var emptySel = new WindowsElementSelector("", "", "", "", "");
            var target = new WindowsWindowTarget(101, 202, 123456, @"C:\Windows\notepad.exe", "Notepad", "Not Defteri");
            var openStep = new WindowsMacroStep(WindowsStepKind.SystemCommand, emptySel,
                new SystemCommandCall("open.app", new Dictionary<string, string> { ["path"] = @"C:\Windows\notepad.exe" }).ToJson());
            var typeStep = new WindowsMacroStep(WindowsStepKind.TypeText, emptySel, "merhaba");

            var draft = new WindowsDraft();
            draft.Load(new WindowsMacroDefinition
            {
                Id = "pb-warn",
                Name = "Bekleme Testi",
                Target = target,
                Steps = new List<WindowsMacroStep> { openStep, typeStep }
            });

            var w1 = WindowsMacroWarnings.Evaluate(draft);
            Check(w1.Any(w => w.Id == "missing_delay_between_steps" && w.StepIndex == 0),
                "open.app -> TypeText arasında bekleme yok uyarısı üretilmeli.");

            draft.InsertPalette(new WindowsMacroStep(WindowsStepKind.Delay, emptySel, "400"), 1);
            var w2 = WindowsMacroWarnings.Evaluate(draft);
            Check(!w2.Any(w => w.Id == "missing_delay_between_steps"),
                "Araya Delay eklendiğinde bekleme yok uyarısı kalkmalı.");

            var draftLong = new WindowsDraft();
            draftLong.New();
            draftLong.SetName("Uzun Bekleme Testi");
            draftLong.InsertPalette(new WindowsMacroStep(WindowsStepKind.Delay, emptySel, "6000"), 0);
            var w3 = WindowsMacroWarnings.Evaluate(draftLong);
            Check(w3.Any(w => w.Id == "long_fixed_delay" && w.StepIndex == 0),
                "5 sn ve üzeri sabit bekleme için Görsel bekle önerisi üretilmeli.");
        });
        SliderVerification.Run(Case, Check);
        BridgeAndLifecycleVerification.Run(Case, Check);
        var report = new { captured_utc = DateTime.UtcNow, runtime = RuntimeInformation.FrameworkDescription, passed = Results.Count - _failures, failed = _failures, scope = "actual net8 application assembly; no windows, hooks, registry, real audio/brightness or key injection; temporary settings only", results = Results };
        string output = Path.GetFullPath(Path.Combine("audit", "runtime-verification-results.json"));
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{Results.Count - _failures}/{Results.Count} passed. {output}");
        return _failures == 0 ? 0 : 1;
    }

    public static int RunEbruBenchmark()
    {
        static void Report(string label, List<double> samplesMs, long allocBytes)
        {
            samplesMs.Sort();
            int n = samplesMs.Count;
            double avg = samplesMs.Average();
            double p95 = samplesMs[Math.Clamp((int)Math.Floor(n * 0.95), 0, n - 1)];
            double max = samplesMs[n - 1];
            double kbPerFrame = allocBytes / 1024.0 / Math.Max(1, n);
            Console.WriteLine($"{label,-26} | kare={n,3} | ort={avg,5:F2} ms | p95={p95,5:F2} ms | max={max,5:F2} ms | GC={kbPerFrame,5:F2} KB/kare");
        }

        var warmupG = new EbruGestureEngine();
        warmupG.BeginStroke(80, 70, 0, false);
        warmupG.MoveTo(220, 140, 16);
        warmupG.EndStroke(32);
        warmupG.TriggerClimax(true, 40);
        warmupG.Tick(80, out _, out _, out _, out _);
        warmupG.TriggerClimax(false, 200);
        warmupG.ClearAll();

        var warmupT = new EbruTapEngine();
        warmupT.TriggerTap(0);
        warmupT.Tick(30, out _, out _, out _, out _);
        warmupT.TriggerTap(100);
        warmupT.Tick(130, out _, out _, out _, out _);
        warmupT.TriggerClimax(true, 200);
        warmupT.Tick(240, out _, out _, out _, out _);
        warmupT.ClearAll();

        var g = new EbruGestureEngine();
        var drawSamples = new List<double>(60);
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        g.BeginStroke(60, 126, 0, false);
        for (int i = 1; i <= 60; i++)
        {
            long t = i * 16L;
            float px = 60 + i * 5.0f;
            float py = 126 + MathF.Sin(i * 0.22f) * 65f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            g.MoveTo(px, py, t);
            g.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            drawSamples.Add(sw.Elapsed.TotalMilliseconds);
        }
        g.EndStroke(980);
        long drawAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Gesture Draw (420x252)", drawSamples, drawAlloc);

        var gValidSamples = new List<double>(64);
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        g.TriggerClimax(true, 1000);
        for (long t = 1016; t <= 2200; t += 16)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool alive = g.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            gValidSamples.Add(sw.Elapsed.TotalMilliseconds);
            if (!alive) break;
        }
        long gValidAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Gesture Valid Climax", gValidSamples, gValidAlloc);

        g.BeginStroke(60, 126, 3000, false);
        for (int i = 1; i <= 20; i++) g.MoveTo(60 + i * 14f, 126 + MathF.Cos(i * 0.3f) * 55f, 3000 + i * 16L);
        g.EndStroke(3340);
        var gInvSamples = new List<double>(48);
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        g.TriggerClimax(false, 3360);
        for (long t = 3376; t <= 4500; t += 16)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool alive = g.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            gInvSamples.Add(sw.Elapsed.TotalMilliseconds);
            if (!alive) break;
        }
        long gInvAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Gesture Invalid Vortex", gInvSamples, gInvAlloc);

        var tap = new EbruTapEngine();
        var tapSplashSamples = new List<double>(30);
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 30; i++)
        {
            long t = i * 16L;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (i == 0 || i == 8 || i == 16) tap.TriggerTap(t);
            tap.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            tapSplashSamples.Add(sw.Elapsed.TotalMilliseconds);
        }
        long tapAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Tap 3x Splash (340x340)", tapSplashSamples, tapAlloc);

        var tapValidSamples = new List<double>(60);
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        tap.TriggerClimax(true, 500);
        for (long t = 516; t <= 1600; t += 16)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool alive = tap.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            tapValidSamples.Add(sw.Elapsed.TotalMilliseconds);
            if (!alive) break;
        }
        long tapValidAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Tap Valid Climax", tapValidSamples, tapValidAlloc);

        tap.TriggerTap(2000);
        tap.Tick(2040, out _, out _, out _, out _);
        var tapInvSamples = new List<double>(48);
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        tap.TriggerClimax(false, 2100);
        for (long t = 2116; t <= 3200; t += 16)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool alive = tap.Tick(t, out _, out _, out _, out _);
            sw.Stop();
            tapInvSamples.Add(sw.Elapsed.TotalMilliseconds);
            if (!alive) break;
        }
        long tapInvAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        Report("Tap Invalid Vortex", tapInvSamples, tapInvAlloc);

        double gestureMb = (EbruGestureEngine.CanvasWidth * EbruGestureEngine.CanvasHeight * 4 * 2) / (1024.0 * 1024.0);
        double tapMb = (EbruTapEngine.Size * EbruTapEngine.Size * 4 * 5) / (1024.0 * 1024.0);
        Console.WriteLine($"Sabit Bellek (RGBA+DIB): Gesture={gestureMb:F2} MB ({EbruGestureEngine.CanvasWidth}x{EbruGestureEngine.CanvasHeight}), Tap={tapMb:F2} MB ({EbruTapEngine.Size}x{EbruTapEngine.Size})");
        return 0;
    }

    public static int RunGestureV2Benchmark()
    {
        var templates = new List<GestureTemplate>();
        templates.AddRange(BuildTrainedTemplates("V", i => SynthV(tiltDeg: (i - 1) * 3f, leftRatio: 0.49f + i * 0.01f)));
        templates.AddRange(BuildTrainedTemplates("U", i => SynthU(tiltDeg: (i - 1) * 3f, scaleX: 1f + (i - 1) * 0.04f)));
        templates.AddRange(BuildTrainedTemplates("LOO", i => SynthLoo(tiltDeg: (i - 1) * 4f, openGap: 0.08f * i)));
        templates.AddRange(BuildTrainedTemplates("PLUS", i => SynthPlus2(offset: (i - 1) * 4f)));
        for (int c = 0; c < 11; c++)
        {
            float baseAng = 35f + c * 25f;
            templates.AddRange(BuildTrainedTemplates($"EXTRA_{c}", i => RotatePoints(SynthArc(1.0f + i * 0.04f), baseAng + (i - 1) * 3f)));
        }

        var compileSw = System.Diagnostics.Stopwatch.StartNew();
        var v2 = GestureRecognizerV2.Compile(templates);
        compileSw.Stop();

        _ = v2.Recognize(SynthV(0f, 0.5f));

        var positives = new (string Expected, List<PointF2D> Pts)[]
        {
            ("V", SynthV(3f, 0.50f)),
            ("V", SynthV(-14f, 0.48f)),
            ("V", SynthV(2f, 0.40f)),
            ("V", SynthV(-9f, 0.49f, addLiftOffHook: true)),
            ("U", SynthU(-4f, 1.04f)),
            ("U", SynthU(12f, 0.96f)),
            ("LOO", SynthLoo(5f, 0.10f)),
            ("PLUS", SynthPlus2(5f)),
        };

        int tp = 0;
        var latencies = new List<double>(64);
        foreach (var (exp, pts) in positives)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = v2.Recognize(pts);
            sw.Stop();
            latencies.Add(sw.Elapsed.TotalMilliseconds);
            bool ok = res.Accepted && res.Name == exp;
            if (ok) tp++;
            Console.WriteLine($"[POS] beklenen={exp,-4} -> sonuc={res.Name,-8} kabul={res.Accepted,-5} skor={res.Score:F2} ({sw.Elapsed.TotalMilliseconds:F2} ms) | {res.Reason}");
        }

        var impostors = new List<(string Label, List<PointF2D> Pts)>
        {
            ("Left-V (90d)", RotatePoints(SynthV(0f, 0.5f), 90f)),
            ("Right-V (-90d)", RotatePoints(SynthV(0f, 0.5f), -90f)),
            ("Up-V (180d)", RotatePoints(SynthV(0f, 0.5f), 180f)),
            ("S-Curve", SynthS(0f)),
            ("Reverse-S", SynthS(180f)),
            ("Wide-U", SynthU(0f, 1.30f)),
        };
        int idx = 0;
        foreach (var scr in BuildRandomScribbles(40))
            impostors.Add(($"Scribble_{++idx:D2}", scr));

        int fp = 0;
        foreach (var (label, pts) in impostors)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = v2.Recognize(pts);
            sw.Stop();
            latencies.Add(sw.Elapsed.TotalMilliseconds);
            if (res.Accepted)
            {
                fp++;
                Console.WriteLine($"[FP!] {label,-15} -> yanlis kabul={res.Name} skor={res.Score:F2}");
            }
        }

        latencies.Sort();
        double avgMs = latencies.Average();
        double p95Ms = latencies[Math.Clamp((int)Math.Floor(latencies.Count * 0.95), 0, latencies.Count - 1)];
        Console.WriteLine($"Derleme (15 sinif x 3 = 45 sablon): {compileSw.Elapsed.TotalMilliseconds:F1} ms");
        Console.WriteLine($"Dogru Kabul (Recall): {tp}/{positives.Length} ({100.0 * tp / positives.Length:F1}%)");
        Console.WriteLine($"Yanlis Kabul (OOD FP): {fp}/{impostors.Count} ({100.0 * fp / impostors.Count:F1}%)");
        Console.WriteLine($"Tanima Suresi: ort={avgMs:F2} ms | p95={p95Ms:F2} ms");
        return fp <= 2 && tp == positives.Length ? 0 : 1;
    }

    private static List<GestureTemplate> BuildTrainedTemplates(string name, Func<int, List<PointF2D>> generator)
    {
        var list = new List<GestureTemplate>(3);
        for (int i = 0; i < 3; i++)
            list.Add(new GestureTemplate(name, generator(i), isAlreadyNormalized: false, orientationSensitive: true));
        return list;
    }

    private static List<PointF2D> SynthV(float tiltDeg, float leftRatio, bool addLiftOffHook = false)
    {
        var pts = new List<PointF2D>(42);
        float apexX = 80f + 160f * leftRatio;
        var p0 = (80f, 60f);
        var p1 = (apexX, 230f);
        var p2 = (260f, 60f);
        for (int i = 0; i < 20; i++)
        {
            float t = i / 20f;
            pts.Add(new PointF2D(p0.Item1 + (p1.Item1 - p0.Item1) * t, p0.Item2 + (p1.Item2 - p0.Item2) * t, 0));
        }
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f;
            pts.Add(new PointF2D(p1.Item1 + (p2.Item1 - p1.Item1) * t, p1.Item2 + (p2.Item2 - p1.Item2) * t, 0));
        }
        if (addLiftOffHook)
            pts.Add(new PointF2D(246f, 68f, 0)); // Sharp >90 deg 3-4% lift-off hook
        return RotatePoints(pts, tiltDeg);
    }

    private static List<PointF2D> SynthU(float tiltDeg, float scaleX)
    {
        var pts = new List<PointF2D>(48);
        for (int i = 0; i < 48; i++)
        {
            float t = i / 47f;
            float x, y;
            if (t < 0.28f)
            {
                float u = t / 0.28f;
                x = 180f - 75f * scaleX;
                y = 60f + u * 85f;
            }
            else if (t <= 0.72f)
            {
                float u = (t - 0.28f) / 0.44f;
                float ang = MathF.PI * (1f - u);
                x = 180f + 75f * scaleX * MathF.Cos(ang);
                y = 145f + 80f * MathF.Sin(ang);
            }
            else
            {
                float u = (t - 0.72f) / 0.28f;
                x = 180f + 75f * scaleX;
                y = 145f - u * 85f;
            }
            pts.Add(new PointF2D(x, y, 0));
        }
        return RotatePoints(pts, tiltDeg);
    }

    private static List<PointF2D> SynthLoo(float tiltDeg, float openGap)
    {
        var pts = new List<PointF2D>(56);
        float maxSpan = 2f * MathF.PI * (1.02f - openGap);
        for (int i = 0; i < 56; i++)
        {
            float t = i / 55f;
            float ang = -MathF.PI * 0.45f + maxSpan * t;
            float r = 78f + 12f * t;
            pts.Add(new PointF2D(180f + r * MathF.Cos(ang), 145f + r * MathF.Sin(ang), 0));
        }
        return RotatePoints(pts, tiltDeg);
    }

    private static List<PointF2D> SynthS(float tiltDeg)
    {
        var pts = new List<PointF2D>(52);
        for (int i = 0; i < 52; i++)
        {
            float t = i / 51f;
            float x = 180f + 68f * MathF.Sin(2f * MathF.PI * t);
            float y = 55f + 185f * t;
            pts.Add(new PointF2D(x, y, 0));
        }
        return RotatePoints(pts, tiltDeg);
    }

    private static List<PointF2D> SynthArc(float stretch)
    {
        var pts = new List<PointF2D>(40);
        for (int i = 0; i < 40; i++)
        {
            float t = i / 39f;
            float x = 80f + 180f * t;
            float y = 160f - 85f * stretch * MathF.Sin(MathF.PI * t);
            pts.Add(new PointF2D(x, y, 0));
        }
        return pts;
    }

    private static List<PointF2D> SynthPlus2(float offset)
    {
        var pts = new List<PointF2D>(44);
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f;
            pts.Add(new PointF2D(80f + 180f * t, 145f + offset * 0.5f, 0));
        }
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f;
            pts.Add(new PointF2D(170f + offset * 0.5f, 55f + 180f * t, 1));
        }
        return pts;
    }

    private static List<PointF2D> RotatePoints(IReadOnlyList<PointF2D> src, float deg)
    {
        if (MathF.Abs(deg) <= 1e-4f) return src.ToList();
        double cx = src.Average(p => p.X), cy = src.Average(p => p.Y);
        double rad = deg * Math.PI / 180.0, cos = Math.Cos(rad), sin = Math.Sin(rad);
        return src.Select(p =>
        {
            double dx = p.X - cx, dy = p.Y - cy;
            return new PointF2D((float)(dx * cos - dy * sin + cx), (float)(dx * sin + dy * cos + cy), p.ID);
        }).ToList();
    }

    private static List<List<PointF2D>> BuildRandomScribbles(int count)
    {
        var result = new List<List<PointF2D>>(count);
        for (int s = 0; s < count; s++)
        {
            uint seed = (uint)(0xBADC0FFE + s * 65537);
            float NextU()
            {
                seed ^= seed << 13;
                seed ^= seed >> 17;
                seed ^= seed << 5;
                return (seed & 0xFFFF) / 32767.5f - 1f;
            }

            int ctrlCount = 5 + (s % 3);
            var ctrl = new (float X, float Y)[ctrlCount];
            for (int c = 0; c < ctrlCount; c++)
                ctrl[c] = (180f + NextU() * 120f, 150f + NextU() * 120f);

            var pts = new List<PointF2D>(54);
            int segs = ctrlCount - 1;
            for (int i = 0; i < 54; i++)
            {
                float u = i / 53f * segs;
                int idx = Math.Clamp((int)MathF.Floor(u), 0, segs - 1);
                float t = u - idx;
                var p0 = ctrl[Math.Max(0, idx - 1)];
                var p1 = ctrl[idx];
                var p2 = ctrl[idx + 1];
                var p3 = ctrl[Math.Min(segs, idx + 2)];
                float t2 = t * t, t3 = t2 * t;
                float x = 0.5f * ((2f * p1.X) + (-p0.X + p2.X) * t +
                    (2f * p0.X - 5f * p1.X + 4f * p2.X - p3.X) * t2 +
                    (-p0.X + 3f * p1.X - 3f * p2.X + p3.X) * t3);
                float y = 0.5f * ((2f * p1.Y) + (-p0.Y + p2.Y) * t +
                    (2f * p0.Y - 5f * p1.Y + 4f * p2.Y - p3.Y) * t2 +
                    (-p0.Y + 3f * p1.Y - 3f * p2.Y + p3.Y) * t3);
                pts.Add(new PointF2D(x, y, 0));
            }
            result.Add(pts);
        }
        return result;
    }

    private static long _replayTime;
    private static List<PointF2D> TrainingV() => new() {
        new(500, 200), new(525, 250), new(550, 300), new(575, 350), new(600, 400),
        new(625, 350), new(650, 300), new(675, 250), new(700, 200) };
    private static List<PointF2D> Rotate90(List<PointF2D> points)
    {
        float cx = points.Average(point => point.X), cy = points.Average(point => point.Y);
        return points.Select(point => new PointF2D(cx - (point.Y - cy), cy + (point.X - cx), point.ID)).ToList();
    }
    private static void Replay(TouchpadFrameRouter router, TouchpadReport report, long time) { _replayTime = time; router.Process(report, time); }

    private sealed class FakeBackend : IModulatorBackend
    {
        public bool HoldRead, Fail;
        public int Reads, Writes, LastValue;
        public readonly ManualResetEventSlim Entered = new(), Release = new(), Written = new();
        public ModulatorSonucu Oku(string mode) {
            Interlocked.Increment(ref Reads); Entered.Set(); if (HoldRead) Release.Wait(2000);
            return Fail ? ModulatorSonucu.Basarisiz("unsupported fake backend") : ModulatorSonucu.BasariliSonuc(35);
        }
        public ModulatorSonucu Yaz(string mode, int value) { LastValue = value; Interlocked.Increment(ref Writes); Written.Set(); return ModulatorSonucu.BasariliSonuc(value); }
        public void Dispose() { Release.Set(); }
    }

    public static int CaptureUi(string outputFolder)
    {
        Program.PreviewOnly = true;
        Results.Clear(); _failures = 0;
        Directory.CreateDirectory(outputFolder);
        AyarlarYoneticisi.Yapilandir(Path.Combine(Path.GetFullPath(outputFolder), "profiles", Guid.NewGuid().ToString("N"), "ayarlar.json"));
        AyarlarYoneticisi.Yukle();
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        using var canvas = new CanvasForm(false);
        long uiTime = 0;
        canvas.InputClock = () => uiTime;
        Program.Tuval = canvas;
        using var form = new AyarlarArayuzu();
        Program.KontrolMerkezi = form;
        var cursorBackend = new FakeCursorBackend();
        Program.ConfigureCursorCapture(cursorBackend);
        using var cursorCapture = Program.PointerCapture!;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-30000, -30000);
        form.Opacity = 0;
        form.Show();
        Application.DoEvents();
        form.PerformLayout();
        var tabs = FindControls(form).OfType<TabControl>().Single();
        // Training controls live on the "Jestler" page (index 1); PerformClick needs them visible.
        tabs.SelectedIndex = 1; Application.DoEvents(); form.PerformLayout();
        Control Find(string name) => FindControls(form).Single(control => control.Name == name);
        void FinishGesture() { uiTime += GestureComposition.CompletionDelayMs; canvas.TickInput(); }
        void DrawV(bool reverse = false, bool finish = true)
        {
            var points = TrainingV(); if (reverse) points.Reverse();
            foreach (var point in points) { uiTime += 10; canvas.ProcessExternalTouch((int)point.X, (int)point.Y, true); }
            uiTime += 10;
            canvas.ProcessExternalTouch((int)points[^1].X, (int)points[^1].Y, false);
            if (finish) FinishGesture();
        }
        Case("ui_training_cancel_reenables_controls", () => {
            ((TextBox)Find("gestureName")).Text = "UI_CANCEL";
            ((Button)Find("startTraining")).PerformClick();
            Check(canvas.EgitimModundaMi && !Find("startTraining").Enabled, "training not started");
            DrawV(); Check(canvas.IlkCizimOnayiBekleniyor, "not awaiting confirmation");
            ((Button)Find("cancelTraining")).PerformClick();
            Check(!canvas.EgitimModundaMi && Find("startTraining").Enabled && ((GesturePreview)Find("firstPreview")).PointCount == 0, "cancel did not recover");
        });
        Case("ui_first_preview_and_confirmation_gate", () => {
            ((TextBox)Find("gestureName")).Text = "UI_CONFIRM"; ((Button)Find("startTraining")).PerformClick(); DrawV();
            Check(canvas.IlkCizimOnayiBekleniyor && canvas.EgitimOrnekSayisi == 0 && ((GesturePreview)Find("firstPreview")).PointCount == 9 && Find("confirmFirstDrawing").Visible, "preview missing");
            Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height)) {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size)); preview.Save(Path.Combine(outputFolder, "training-confirmation.png"));
            }
            Size normalSize = form.Size;
            form.Size = form.MinimumSize; form.PerformLayout(); Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height)) {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size)); preview.Save(Path.Combine(outputFolder, "training-confirmation-minimum.png"));
            }
            form.Size = normalSize; form.PerformLayout(); Application.DoEvents();
            DrawV(); Check(canvas.EgitimOrnekSayisi == 0 && canvas.IlkCizimOnayiBekleniyor, "contact counted before confirmation");
            ((Button)Find("confirmFirstDrawing")).PerformClick();
            Check(!canvas.IlkCizimOnayiBekleniyor && canvas.EgitimOrnekSayisi == 1 && ((GesturePreview)Find("firstPreview")).PointCount == 9, "confirmed reference lost");
            ((Button)Find("cancelTraining")).PerformClick();
        });
        Case("ui_first_redraw_resets_only_pending_example", () => {
            ((TextBox)Find("gestureName")).Text = "UI_REDRAW"; ((Button)Find("startTraining")).PerformClick(); DrawV();
            ((Button)Find("retryFirstDrawing")).PerformClick();
            Check(!canvas.IlkCizimOnayiBekleniyor && canvas.EgitimOrnekSayisi == 0 && ((GesturePreview)Find("firstPreview")).PointCount == 0, "retry did not clear pending");
            DrawV(); Check(canvas.IlkCizimOnayiBekleniyor, "new first not collected");
            ((Button)Find("cancelTraining")).PerformClick();
        });
        Case("ui_mismatched_second_and_third_retry_in_place", () => {
            ((TextBox)Find("gestureName")).Text = "UI_RETRY"; ((Button)Find("startTraining")).PerformClick(); DrawV();
            ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV(true);
            Check(canvas.EgitimOrnekSayisi == 1 && Find("trainingStatus").Text.Contains("Tekrar", StringComparison.OrdinalIgnoreCase) && ((GesturePreview)Find("firstPreview")).PointCount == 9, "bad second did not retry");
            Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height)) {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size)); preview.Save(Path.Combine(outputFolder, "training-retry.png"));
            }
            DrawV(); Check(canvas.EgitimOrnekSayisi == 2, "valid second rejected");
            DrawV(true); Check(canvas.EgitimOrnekSayisi == 2, "bad third advanced");
            DrawV(); Check(!canvas.EgitimModundaMi && AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey("UI_RETRY"), "retry flow never saved");
        });
        Case("ui_training_three_real_up_strokes_save", () => {
            ((TextBox)Find("gestureName")).Text = "UI_V";
            ((Button)Find("startTraining")).PerformClick();
            DrawV(); ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV(); DrawV();
            // UI_RETRY is the same V: the save waits for an explicit decision.
            Check(canvas.CakismaOnayiBekleniyor && !AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey("UI_V"), "duplicate V saved without asking");
            ((Button)Find("saveDespiteConflict")).PerformClick();
            Check(!canvas.EgitimModundaMi && Find("startTraining").Enabled && AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey("UI_V"), "training failed");
        });
        Case("ui_training_save_failure_recovers", () => {
            ((TextBox)Find("gestureName")).Text = "UI_FAIL";
            ((Button)Find("startTraining")).PerformClick(); DrawV(); ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV();
            File.AppendAllText(AyarlarYoneticisi.DosyaYolu, " "); // external change; valid JSON remains protected
            DrawV();
            if (canvas.CakismaOnayiBekleniyor) ((Button)Find("saveDespiteConflict")).PerformClick();
            Check(!canvas.EgitimModundaMi && Find("startTraining").Enabled && !AyarlarYoneticisi.AktifAyarlar.ozel_sablonlar.ContainsKey("UI_FAIL"), "failed training locked/published");
            Check(AyarlarYoneticisi.Yukle().Basarili, "reload after conflict");
        });
        Case("ui_orientation_training_saves_profile_and_warns_conflict", () => {
            canvas.SablonlariYenidenYukle();
            var orientation = (CheckBox)Find("orientationSensitive"); orientation.Checked = true;
            ((TextBox)Find("gestureName")).Text = "UI_ORIENTED"; ((Button)Find("startTraining")).PerformClick();
            Check(!orientation.Enabled, "orientation option editable during training");
            DrawV(); ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV(); DrawV();
            // A V already exists, so the oriented V is held until the user decides.
            Check(canvas.EgitimModundaMi && canvas.CakismaOnayiBekleniyor && Find("saveDespiteConflict").Visible
                && Find("trainingStatus").Text.Contains("Uyarı") && Find("trainingStatus").Text.Contains("UI_")
                && !AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("UI_ORIENTED"), "conflict saved without asking");
            canvas.ProcessExternalTouch(500, 200, true);
            Check(!cursorCapture.IsCaptured, "conflict decision captured cursor");
            canvas.ProcessExternalTouch(500, 200, false);
            ((Button)Find("discardConflicting")).PerformClick();
            Check(!canvas.EgitimModundaMi && !Find("saveDespiteConflict").Visible && orientation.Enabled
                && !AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("UI_ORIENTED"), "discard saved or locked UI");
            ((TextBox)Find("gestureName")).Text = "UI_ORIENTED"; ((Button)Find("startTraining")).PerformClick();
            DrawV(); ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV(); DrawV();
            Check(canvas.CakismaOnayiBekleniyor, "second conflict not held");
            ((Button)Find("saveDespiteConflict")).PerformClick();
            var model = AyarlarYoneticisi.KopyaAl();
            Check(!canvas.EgitimModundaMi && orientation.Enabled && model.jest_profilleri.TryGetValue("UI_ORIENTED", out var profile) && profile.yon_duyarli && profile.ornekler.Count == 3, "oriented profile not saved");
            var gestureList = (ListBox)Find("gestureList");
            Check((gestureList.GetItemText("UI_ORIENTED") ?? "").Contains("yön duyarlı") && !(gestureList.GetItemText("UI_V") ?? "").Contains("yön duyarlı"), "list does not show orientation");
            orientation.Checked = false;
            gestureList.SelectedItem = "UI_ORIENTED"; ((Button)Find("deleteGesture")).PerformClick();
            Check(!AyarlarYoneticisi.KopyaAl().jest_profilleri.ContainsKey("UI_ORIENTED") && !AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("UI_ORIENTED"), "delete left profile");
        });
        Case("ui_retrain_existing_gesture_keeps_bindings", () => {
            Check(AyarlarYoneticisi.GuncelleVeKaydet(model => model.uygulamalar["retrain-app"] = new() {
                ["UI_V"] = new MakroHedefi { infaz_plani = new() { new InfazPlani { tus = "^r" } } } }).Basarili, "seed binding");
            form.EgitimDurumu("test", true);
            var oldTemplate = AyarlarYoneticisi.KopyaAl().ozel_sablonlar["UI_V"];
            var orientation = (CheckBox)Find("orientationSensitive"); orientation.Checked = true;
            var gestureList = (ListBox)Find("gestureList"); gestureList.SelectedItem = "UI_V";
            ((Button)Find("retrainGesture")).PerformClick();
            Check(canvas.EgitimModundaMi && canvas.EgitilenJestAdi == "UI_V", "retrain did not start");
            DrawV(); ((Button)Find("confirmFirstDrawing")).PerformClick(); DrawV(); DrawV();
            if (canvas.CakismaOnayiBekleniyor) ((Button)Find("saveDespiteConflict")).PerformClick(); // other V gestures exist
            var model = AyarlarYoneticisi.KopyaAl();
            Check(!canvas.EgitimModundaMi && model.jest_profilleri.TryGetValue("UI_V", out var profile) && profile.yon_duyarli
                && !model.ozel_sablonlar["UI_V"].SequenceEqual(oldTemplate), "retrain did not replace template/profile");
            Check(model.uygulamalar["retrain-app"]["UI_V"].infaz_plani[0].tus == "^r", "retrain lost app binding");
            orientation.Checked = false;
            AyarlarYoneticisi.GuncelleVeKaydet(m => m.uygulamalar.Remove("retrain-app"));
        });
        tabs.SelectedIndex = 1; Application.DoEvents();
        Case("ui_profile_rename_and_delete_preserve_binding_identity", () => {
            var result = AyarlarYoneticisi.GuncelleVeKaydet(m => m.ozel_sablonlar["UI_PROFILE"] = m.ozel_sablonlar["UI_V"].ToList());
            Check(result.Basarili, "seed profile gesture"); form.EgitimDurumu("test", true);
            var store = WindowsMacroRuntime.Profile;
            var gesture = store.Snapshot().Gestures.Single(g => g.Name == "UI_PROFILE");
            var binding = new BindingDefinition { TriggerRef = TriggerRef.Gesture(gesture.Id), MacroId = "unresolved-test-macro" };
            store.SaveBinding(binding);
            tabs.SelectedIndex = 1; var gestures = (ListBox)Find("gestureList"); gestures.SelectedItem = "UI_PROFILE";
            ((TextBox)Find("gestureName")).Text = "UI_PROFILE_RENAMED"; ((Button)Find("renameGesture")).PerformClick();
            Check(store.Snapshot().Gestures.Single(g => g.Id == gesture.Id).Name == "UI_PROFILE_RENAMED"
                && AyarlarYoneticisi.KopyaAl().ozel_sablonlar.ContainsKey("UI_PROFILE_RENAMED")
                && store.Snapshot().Bindings.Single(b => b.Id == binding.Id).TriggerRef.GestureId == gesture.Id, "UI rename broke identity");
            gestures.SelectedItem = "UI_PROFILE_RENAMED"; ((Button)Find("deleteGesture")).PerformClick();
            Check(store.Snapshot().Bindings.Any(b => b.Id == binding.Id) && !store.AvailableGestures(AyarlarYoneticisi.KopyaAl()).Contains(gesture.Id), "UI deletion silently deleted binding");
            store.DeleteBinding(binding.Id); tabs.SelectedIndex = 1;
        });
        Case("ui_cursor_training_confirmation_releases", () => {
            tabs.SelectedIndex = 0;
            canvas.EgitimModunuBaslat("UI_CURSOR");
            canvas.ProcessExternalTouch(500, 200, true);
            Check(cursorCapture.IsCaptured, "training contact did not capture");
            canvas.ProcessExternalTouch(525, 250, true); canvas.ProcessExternalTouch(575, 350, true);
            canvas.ProcessExternalTouch(600, 400, true); canvas.ProcessExternalTouch(650, 300, true);
            canvas.ProcessExternalTouch(700, 200, true); canvas.ProcessExternalTouch(700, 200, false);
            Check(canvas.HasPendingGesture && !cursorCapture.IsCaptured && !canvas.IlkCizimOnayiBekleniyor, "lift did not release immediately during cooldown");
            FinishGesture();
            Check(canvas.IlkCizimOnayiBekleniyor && !cursorCapture.IsCaptured && cursorBackend.Clip == cursorBackend.DesktopBounds, "confirmation kept cursor locked");
            canvas.ProcessExternalTouch(500, 200, true);
            Check(!cursorCapture.IsCaptured && canvas.EgitimOrnekSayisi == 0, "confirmation recaptured cursor");
            canvas.ProcessExternalTouch(500, 200, false);
            canvas.IlkCizimiOnayla(); canvas.ProcessExternalTouch(500, 200, true);
            Check(cursorCapture.IsCaptured, "approved next drawing did not capture");
            canvas.EgitimiIptalEt(); Check(!cursorCapture.IsCaptured, "cancel retained lock");
            canvas.ProcessExternalTouch(500, 200, false);
        });
        Case("ui_closed_circle_training_not_dropped_as_short_flick", () => {
            tabs.SelectedIndex = 0;
            canvas.EgitimModunuBaslat("UI_CIRCLE");
            const double cx = 1500, cy = 1000, rx = 450, ry = 350;
            for (int i = 0; i <= 24; i++)
            {
                double ang = i * (2.0 * Math.PI / 24.0);
                int x = (int)Math.Round(cx + rx * Math.Cos(ang));
                int y = (int)Math.Round(cy + ry * Math.Sin(ang));
                uiTime += 20;
                canvas.ProcessExternalTouch(x, y, true);
            }
            uiTime += 20;
            canvas.ProcessExternalTouch((int)Math.Round(cx + rx), (int)Math.Round(cy), false);
            Check(canvas.HasPendingGesture, "kapalı daire çizimi flick-unmatched-short olarak iptal edilmemeli");
            FinishGesture();
            Check(canvas.IlkCizimOnayiBekleniyor, "kapalı daire çizimi ilk çizim onay adımına ulaşmalı");
            canvas.EgitimiIptalEt();
            canvas.ProcessExternalTouch(0, 0, false);
        });
        Case("ui_cursor_disable_option_releases_and_persists", () => {
            tabs.SelectedIndex = tabs.TabPages.Count - 1; Application.DoEvents();
            var toggle = (CheckBox)Find("captureCursor");
            canvas.ProcessExternalTouch(500, 200, true); Check(cursorCapture.IsCaptured, "initial capture missing");
            toggle.Checked = false;
            Check(!cursorCapture.IsCaptured && !AyarlarYoneticisi.KopyaAl().imlec_yakalama, "setting did not release/persist");
            canvas.ProcessExternalTouch(500, 200, false); canvas.ProcessExternalTouch(500, 200, true);
            Check(!cursorCapture.IsCaptured, "disabled setting captured");
            canvas.ProcessExternalTouch(500, 200, false); toggle.Checked = true;
        });
        Case("ui_trace_first_touch_blank_and_initial_curve_has_no_chord", () => {
            canvas.EgitimiIptalEt(); canvas.ProcessExternalTouch(0, 0, false);
            uiTime += 10; canvas.ProcessExternalTouch(600, 180, true);
            using (var down = canvas.CopyTrace())
                Check(Enumerable.Range(0, 250).All(x => Enumerable.Range(0, 250).All(y => down.GetPixel(x, y).ToArgb() == Color.Black.ToArgb())), "touch-down drew an unsolicited line");
            foreach (var point in new[] { new Point(600, 210), new Point(630, 210), new Point(660, 210), new Point(690, 210), new Point(720, 210) })
            { uiTime += 10; canvas.ProcessExternalTouch(point.X, point.Y, true); }
            using (var trace = canvas.CopyTrace())
            {
                Check(trace.GetPixel(100, 55).G > 200 && trace.GetPixel(110, 58).G > 200, "initial actual path discarded");
                Check(trace.GetPixel(110, 53).ToArgb() == Color.Black.ToArgb(), "activation threshold created straight chord");
                trace.Save(Path.Combine(outputFolder, "initial-curve.png"));
            }
            canvas.CancelContact("ui-trace-cleanup"); canvas.ProcessExternalTouch(0, 0, false);
        });
        Case("ui_multistroke_cooldown_keeps_preview_without_air_bridge", () => {
            tabs.SelectedIndex = 0; canvas.EgitimModunuBaslat("UI_MULTI");
            foreach (int y in new[] { 200, 500 })
            {
                uiTime += 100;
                foreach (int x in new[] { 400, 500, 600, 700 }) { uiTime += 10; canvas.ProcessExternalTouch(x, y, true); }
                uiTime += 10; canvas.ProcessExternalTouch(700, y, false);
                Check(!cursorCapture.IsCaptured && canvas.HasPendingGesture && !canvas.IlkCizimOnayiBekleniyor, "cooldown captured cursor or prematurely approved");
            }
            using (var trace = canvas.CopyTrace())
            {
                Check(trace.GetPixel(90, 97).ToArgb() == Color.Black.ToArgb(), "pen-up drew a connector");
                Check(trace.GetPixel(83, 56).G > 150 && trace.GetPixel(83, 139).G > 150, "previous component disappeared");
                trace.Save(Path.Combine(outputFolder, "two-paths.png"));
            }
            FinishGesture();
            Check(canvas.IlkCizimOnayiBekleniyor && ((GesturePreview)Find("firstPreview")).PointCount == 8, "multiple contacts became different training examples");
            Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height)) {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size)); preview.Save(Path.Combine(outputFolder, "multistroke-confirmation.png"));
            }
            canvas.IlkCizimiOnayla(); DrawV();
            Check(canvas.EgitimOrnekSayisi == 1 && Find("trainingStatus").Text.Contains("parçası sayısı"), "different component count advanced training");
            canvas.EgitimiIptalEt(); canvas.ProcessExternalTouch(0, 0, false);
        });
        Case("ui_cancel_pending_gesture_does_not_later_submit", () => {
            tabs.SelectedIndex = 0; canvas.EgitimModunuBaslat("UI_PENDING_CANCEL");
            DrawV(finish: false); Check(canvas.HasPendingGesture && !canvas.IlkCizimOnayiBekleniyor, "not pending");
            canvas.CancelContact("external-mouse-priority"); FinishGesture();
            Check(!canvas.HasPendingGesture && !canvas.IlkCizimOnayiBekleniyor && canvas.EgitimOrnekSayisi == 0, "cancelled sample submitted later");
            canvas.EgitimiIptalEt(); canvas.ProcessExternalTouch(0, 0, false);
        });
        Case("ui_trace_density_does_not_accumulate_alpha", () => {
            using var sparse = new Bitmap(100, 40); using var dense = new Bitmap(100, 40);
            using var a = Graphics.FromImage(sparse); using var b = Graphics.FromImage(dense);
            a.Clear(Color.Black); b.Clear(Color.Black);
            using var pen = new Pen(Color.Cyan, 3) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            GestureTraceRenderer.Draw(a, new[] { new PointF2D(10, 20), new PointF2D(90, 20) }, pen, point => new PointF(point.X, point.Y));
            GestureTraceRenderer.Draw(b, Enumerable.Range(10, 81).Select(x => new PointF2D(x, 20)).ToArray(), pen, point => new PointF(point.X, point.Y));
            Check(Enumerable.Range(15, 70).All(x => sparse.GetPixel(x, 20) == dense.GetPixel(x, 20)), "sample density changes line darkness");
        });
        for (int index = 0; index < tabs.TabPages.Count; index++)
        {
            tabs.SelectedIndex = index;
            tabs.SelectedTab!.CreateControl();
            form.PerformLayout();
            Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            bitmap.Save(Path.Combine(outputFolder, $"settings-{index}.png"));
        }
        form.Size = form.MinimumSize; tabs.SelectedIndex = 2; Application.DoEvents(); form.PerformLayout();
        using (var small = new Bitmap(form.Width, form.Height)) {
            form.DrawToBitmap(small, new Rectangle(Point.Empty, small.Size));
            small.Save(Path.Combine(outputFolder, "settings-minimum.png"));
        }
        tabs.SelectedIndex = 3; Application.DoEvents(); form.PerformLayout();
        Check(((DataGridView)Find("profileBindings")).Height >= 120, "minimum window collapsed binding list");
        using (var bindings = new Bitmap(form.Width, form.Height)) {
            form.DrawToBitmap(bindings, new Rectangle(Point.Empty, bindings.Size)); bindings.Save(Path.Combine(outputFolder, "bindings-minimum.png"));
        }
        Case("ui_binding_minimum_scroll_keeps_save_accessible", () => {
            var page = (ProfileBindingsPage)Find("profileBindingsPage"); var save = Find("bindingSave");
            page.ScrollControlIntoView(save); Application.DoEvents();
            var rect = page.RectangleToClient(save.RectangleToScreen(save.ClientRectangle));
            Check(save.Visible && page.ClientRectangle.Contains(rect), "binding save is unreachable in minimum window");
            using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(outputFolder, "bindings-minimum-actions.png"));
        });
        File.WriteAllText(Path.Combine(outputFolder, "ui-verification-results.json"), JsonSerializer.Serialize(
            new { runtime = RuntimeInformation.FrameworkDescription, passed = Results.Count - _failures, failed = _failures,
                scope = "offscreen own UI and synthetic strokes; no hooks, native device input, registry, key injection or real sound/brightness", results = Results }, new JsonSerializerOptions { WriteIndented = true }));
        return _failures == 0 ? 0 : 1;
    }
    private static IEnumerable<Control> FindControls(Control root) { foreach (Control child in root.Controls) { yield return child; foreach (Control descendant in FindControls(child)) yield return descendant; } }

    public static int NativeInputSmoke(string outputPath)
    {
        string output = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        AyarlarYoneticisi.Yapilandir(Path.Combine(Path.GetDirectoryName(output)!, "native-smoke-profile", Guid.NewGuid().ToString("N"), "ayarlar.json"));
        AyarlarYoneticisi.Yukle();
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        int decoded = 0, mouseEvents = 0; bool hotkey = false; string? error = null;
        var statuses = new List<string>();
        try
        {
            using var canvas = new CanvasForm(false);
            using var input = new InputLayer(canvas.Handle, 0);
            hotkey = input.EmergencyHotkeyAvailable;
            input.ReportReceived += _ => decoded++;
            input.MouseActivity += _ => mouseEvents++;
            input.Status += status => { if (statuses.Count < 20) statuses.Add(status); };
            using var context = new ApplicationContext();
            using var timer = new System.Windows.Forms.Timer { Interval = 1200 };
            timer.Tick += (_, _) => { timer.Stop(); context.ExitThread(); };
            timer.Start();
            Application.Run(context);
        }
        catch (Exception ex) { error = ex.Message; }
        File.WriteAllText(output, JsonSerializer.Serialize(new {
            runtime = RuntimeInformation.FrameworkDescription, registration_and_clean_exit = error == null,
            emergency_hotkey_registered = hotkey, decoded_frames = decoded, raw_mouse_events = mouseEvents, error, statuses,
            descriptor_inspection = InspectRawDevices(),
            scope = "hidden own message window; temporary raw touchpad/hotkey registration then unregister; no command dispatch, cursor lock, registry or audio/brightness changes; physical gestures not generated"
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(File.ReadAllText(output));
        return error == null ? 0 : 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { public IntPtr Handle; public uint Type; }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(IntPtr devices, ref uint count, uint size);
    private static object InspectRawDevices()
    {
        var devices = new List<object>();
        try
        {
            uint count = 0, size = (uint)Marshal.SizeOf<RawDevice>();
            if (GetRawInputDeviceList(IntPtr.Zero, ref count, size) == uint.MaxValue || count > 1024)
                throw new InvalidOperationException("Ham aygıt listesi okunamadı.");
            if (count == 0) return new { total = 0, hid = devices, error = "" };
            uint allocated = count;
            IntPtr buffer = Marshal.AllocHGlobal(checked((int)(allocated * size)));
            try
            {
                uint actual = GetRawInputDeviceList(buffer, ref count, size);
                if (actual == uint.MaxValue || actual > allocated) throw new InvalidOperationException("Aygıt listesi değişti veya okunamadı.");
                var rawDevices = new List<RawDevice>();
                IntPtr touchpad = IntPtr.Zero;
                for (int index = 0; index < actual; index++)
                {
                    var device = Marshal.PtrToStructure<RawDevice>(IntPtr.Add(buffer, checked(index * (int)size)));
                    rawDevices.Add(device);
                    if (device.Type != 2) continue;
                    bool supported = TouchpadHidReader.TryInspectDevice(device.Handle, out string description, out string failure);
                    if (supported && touchpad == IntPtr.Zero) touchpad = device.Handle;
                    devices.Add(new { index, supported_descriptor = supported, description, failure });
                }
                var identities = new MouseDeviceIdentity();
                var mouseSources = rawDevices.Where(device => device.Type == 0).Select((device, index) => new {
                    index, container_resolved = identities.Get(device.Handle).ContainerId != Guid.Empty,
                    relation_to_touchpad = identities.Classify(device.Handle, touchpad).ToString() }).ToList();
                return new { total = actual, hid = devices, touchpad_container_resolved = identities.Get(touchpad).ContainerId != Guid.Empty, mouse_sources = mouseSources, error = "" };
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) { return new { total = -1, hid = devices, error = ex.Message }; }
    }

    private sealed class FixedFrameCaptureProvider : IScreenCaptureProvider
    {
        private readonly CapturedFrame _frame;
        public FixedFrameCaptureProvider(CapturedFrame frame) => _frame = frame;
        public string ProviderName => "Test.Fixed";
        public bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds) { bounds = _frame.Bounds; return hwnd != IntPtr.Zero; }
        public CapturedFrame CaptureWindow(IntPtr hwnd) => _frame;
        public CapturedFrame CaptureDesktopRegion(Rectangle bounds) => _frame;
        public CapturedFrame CaptureVirtualDesktop() => _frame;
    }

    private sealed class NoopImagePointerInput : IImagePointerInput
    {
        public void Click(Point screenPoint, Rectangle virtualDesktop, string clickType) { }
    }

    private sealed class FakeEmptyChromiumNative : IChromiumAccessibilityNative
    {
        public IReadOnlyList<IntPtr> RenderChildren(IntPtr window) => Array.Empty<IntPtr>();
        public bool RequestRoot(IntPtr child, int timeoutMs) => false;
    }

    private sealed class FakeNonChromeRenderHostNative(params IntPtr[] children) : IChromiumAccessibilityNative
    {
        public List<IntPtr> RequestedChildren { get; } = new();
        public IReadOnlyList<IntPtr> RenderChildren(IntPtr window) => children;
        public bool RequestRoot(IntPtr child, int timeoutMs) { RequestedChildren.Add(child); return true; }
    }

    private sealed record FazS4UiNode(string Type, bool HasId, bool HasAction, FazS4UiNode? Parent);

    private sealed class FazS4FakeDriver : IWindowsDriver
    {
        public List<(WindowsStepKind Kind, WindowsActionMethod Method)> Executed { get; } = new();
        public WindowsInspection Inspect(IntPtr window, CancellationToken token)
            => new(WindowsVerification.Plan().Target, Array.Empty<WindowsElementInfo>(), "s4-fake");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token)
            => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token)
            => new(target, Array.Empty<WindowsElementInfo>(), "s4-fake");
        public WindowsElementInfo DescribeAction(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
            => new("k", null, 0, "S4Buton", "Button", step.Element, new Rectangle(10, 10, 40, 20), false, false, "s4-fake")
            {
                Methods = new() { WindowsActionMethod.Invoke, WindowsActionMethod.Expand, WindowsActionMethod.ElementCenterClick },
                Actions = new() { WindowsStepKind.InvokeElement, WindowsStepKind.Expand }
            };
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token)
        {
            Executed.Add((step.Kind, step.Method));
            return new(true, "Ok") { Method = step.Method };
        }
        public void Dispose() { }
    }

    private sealed class FakeThreeFingerMouseOutput : IThreeFingerMouseOutput
    {
        public int DownCount { get; private set; }
        public int UpCount { get; private set; }
        public int TotalDx { get; private set; }
        public int TotalDy { get; private set; }
        public void LeftDown() => DownCount++;
        public void MoveBy(int dx, int dy) { TotalDx += dx; TotalDy += dy; }
        public void LeftUp() => UpCount++;
    }

    private sealed class FakePreferenceStore : IPreferenceStore
    {
        private readonly Dictionary<string, int> _values = new(StringComparer.Ordinal);
        public int? Read(string name) => _values.TryGetValue(name, out int v) ? v : null;
        public void Write(string name, int value) => _values[name] = value;
        public void Delete(string name) => _values.Remove(name);
    }

    private static TouchpadReport F(params (int id, float x, float y, bool touch, bool conf)[] c)
        => new TouchpadReport((IntPtr)1, c.Select(t => new TouchpadContact(t.id, new PointF2D(t.x, t.y), t.touch, t.conf)).ToList(), c.Length, false, false, false, true);

    private sealed class ThrowingPngFailureSnapshotProvider(
        FailureWindowInfo? fg,
        IReadOnlyList<FailureVisibleWindow> visible,
        string? uia) : IFailureSnapshotProvider
    {
        public FailureWindowInfo? CaptureForeground() => fg;
        public IReadOnlyList<FailureVisibleWindow> CaptureVisibleWindows(int maxCount) => visible;
        public string? CaptureUiaSummary(long hwnd, int maxNodes, int timeoutMs) => uia;
        public byte[]? CaptureAnnotatedPng(FailureWindowInfo? fgArg, string bannerText)
            => throw new InvalidOperationException("Ekran yakalama simüle hatası");
    }

    private sealed class FakeFailureSnapshotProvider(
        FailureWindowInfo? fg,
        IReadOnlyList<FailureVisibleWindow> visible,
        string? uia,
        byte[]? png) : IFailureSnapshotProvider
    {
        public FailureWindowInfo? CaptureForeground() => fg;
        public IReadOnlyList<FailureVisibleWindow> CaptureVisibleWindows(int maxCount) => visible;
        public string? CaptureUiaSummary(long hwnd, int maxNodes, int timeoutMs) => uia;
        public byte[]? CaptureAnnotatedPng(FailureWindowInfo? fgArg, string bannerText) => png;
    }

    private sealed class FakeMicroHandoffNative : IWindowsRunNative
    {
        public IntPtr Foreground { get; set; }
        public bool IsTargetMinimized { get; set; }
        public int DragChecksBeforeRelease { get; set; }
        public int CursorX { get; set; }
        public int CursorY { get; set; }
        public List<int> SleepCalls { get; } = new();
        public List<string> Events { get; } = new();
        public bool Valid(WindowsWindowTarget target) => true;
        public bool Iconic(IntPtr window) => IsTargetMinimized;
        public bool Related(IntPtr target, IntPtr foreground) => target == foreground;
        public void RestoreBehind(IntPtr window) { IsTargetMinimized = false; Events.Add("restoreBehind"); }
        public void Minimize(IntPtr window) { IsTargetMinimized = true; Events.Add("minimize"); }
        public bool ReturnFocus(IntPtr window, Func<bool> mayContinue) { Foreground = window; Events.Add("returnFocus"); return true; }
        public bool IsUserDragging()
        {
            if (DragChecksBeforeRelease <= 0) return false;
            DragChecksBeforeRelease--;
            return true;
        }
        public void Sleep(int ms) { SleepCalls.Add(ms); Events.Add("sleep:" + ms); }
        public bool TryGetCursorPos(out int x, out int y) { x = CursorX; y = CursorY; return true; }
        public void SetCursorPos(int x, int y) { CursorX = x; CursorY = y; Events.Add($"setCursor:{x},{y}"); }
    }

    private sealed class Paket1FakeAutomationDriver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.System;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, Point p, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token)
            => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "test", true));
    }

    private sealed class FakeGhostRunNative : IWindowsRunNative
    {
        public IntPtr Foreground { get; set; }
        public bool IsTargetMinimized { get; set; }
        public IntPtr PrevZOrder { get; set; }
        public List<string> Calls { get; } = new();
        public bool Valid(WindowsWindowTarget target) => true;
        public bool Iconic(IntPtr window) => IsTargetMinimized;
        public bool Related(IntPtr target, IntPtr foreground) => target == foreground;
        public void RestoreBehind(IntPtr window) { IsTargetMinimized = false; Calls.Add("restoreBehind"); }
        public void Minimize(IntPtr window) { IsTargetMinimized = true; Calls.Add("minimize"); }
        public bool ReturnFocus(IntPtr window, Func<bool> mayContinue) { Foreground = window; Calls.Add("returnFocus"); return true; }
        public bool TrySetGhostAlpha(IntPtr window, out GhostWindowSnapshot saved)
        {
            saved = new(true, false, 0, 255, 0);
            Calls.Add("setAlpha");
            return true;
        }
        public void RestoreGhostAlpha(IntPtr window, GhostWindowSnapshot saved) => Calls.Add("restoreAlpha");
        public IntPtr GetPreviousZOrderWindow(IntPtr window) => PrevZOrder;
        public void RestoreZOrderBehind(IntPtr window, IntPtr prevWindow) => Calls.Add("zorder:" + prevWindow.ToInt64());
    }
}
