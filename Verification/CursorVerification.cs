using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace CustomTouchpad;

internal static partial class CoreVerification
{
    private sealed class FakeCursorBackend : ICursorCaptureBackend
    {
        public Point Position = new(-200, 150);
        public Rectangle Clip = new(-1920, 0, 3840, 1080);
        public Rectangle DesktopBounds => new(-1920, 0, 3840, 1080);
        public bool IsInputDesktopCurrent { get; set; } = true;
        public bool FailCapture, FailRelease, FailRead;
        public int Writes;
        public bool TryGetPosition(out Point point) { point = Position; return !FailRead; }
        public bool TryGetClip(out Rectangle bounds) { bounds = Clip; return !FailRead; }
        public bool SetClip(Rectangle? bounds)
        {
            Writes++;
            if (bounds?.Width == 1 && FailCapture || (bounds == null || bounds?.Width != 1) && FailRelease) return false;
            Clip = bounds ?? DesktopBounds; return true;
        }
    }

    private static void VerifyCursorCapture()
    {
        Case("cursor_down_lift_restore_negative_monitor", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            Check(capture.Contact(true, 0) && backend.Clip == new Rectangle(-200, 150, 1, 1), "not captured at actual cursor");
            capture.Contact(true, 100); Check(backend.Writes == 1, "moved anchor");
            capture.Contact(false, 120); Check(!capture.IsCaptured && backend.Clip == backend.DesktopBounds, "lift did not restore");
        });
        Case("cursor_previous_restriction_restored", () => {
            var backend = new FakeCursorBackend { Clip = new Rectangle(-300, 100, 500, 500) }; var original = backend.Clip;
            using var capture = new CursorCaptureController(backend); capture.Contact(true, 0); capture.Cancel();
            Check(backend.Clip == original && !capture.IsCaptured, "previous owner state lost");
        });
        Case("cursor_disabled_never_captures", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0, false); Check(backend.Writes == 0 && !capture.IsCaptured, "disabled captured");
        });
        Case("cursor_capture_failure_is_visible_and_latched", () => {
            var backend = new FakeCursorBackend { FailCapture = true }; using var capture = new CursorCaptureController(backend);
            int notices = 0; capture.Notice += _ => notices++;
            Check(!capture.Contact(true, 0) && !capture.IsCaptured && capture.LastError.Length > 0, "false success");
            backend.FailCapture = false; capture.Contact(true, 100); Check(!capture.IsCaptured && notices == 1, "failed contact resumed without lift");
            capture.Contact(false, 120); Check(capture.Contact(true, 150), "fresh contact did not recover");
        });
        Case("cursor_read_failure_does_not_modify_system", () => {
            var backend = new FakeCursorBackend { FailRead = true }; using var capture = new CursorCaptureController(backend);
            Check(!capture.Contact(true, 0) && backend.Writes == 0, "captured without original state");
        });
        Case("cursor_external_mouse_yields_until_real_lift", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            int cancelled = 0; capture.Notice += notice => { if (notice.CancelContact) cancelled++; };
            capture.Contact(true, 0); capture.ExternalMouseActivity(false, true);
            Check(!capture.IsCaptured && backend.Clip == backend.DesktopBounds && cancelled == 1, "external mouse blocked");
            capture.Contact(true, 100); capture.ExternalMouseActivity(false, true); capture.Contact(true, 1000);
            Check(!capture.IsCaptured && cancelled == 1, "relocked under held finger");
            capture.Contact(false, 1010); Check(capture.Contact(true, 1020), "lift did not rearm");
        });
        Case("cursor_same_pad_mouse_does_not_release", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0); capture.ExternalMouseActivity(true, true); Check(capture.IsCaptured, "pad mistaken for escape mouse");
        });
        Case("cursor_unknown_nonzero_mouse_fails_open", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            string reason = ""; capture.Notice += notice => reason = notice.Reason;
            capture.Contact(true, 0); capture.ExternalMouseActivity(false, false);
            Check(!capture.IsCaptured && reason == "unknown-mouse-priority", "unknown mouse trapped");
        });
        Case("cursor_watchdog_without_ui_ticks", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0); capture.Tick(749); Check(capture.IsCaptured, "premature release");
            capture.Tick(750); Check(!capture.IsCaptured && backend.Clip == backend.DesktopBounds, "lost up trapped cursor");
        });
        Case("cursor_maximum_duration_with_continuous_reports", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend) { MaximumCaptureMs = 500 };
            capture.Contact(true, 0); capture.Contact(true, 400); capture.Tick(500); Check(!capture.IsCaptured, "held forever");
        });
        Case("cursor_watchdog_runs_independently_of_ui_thread", () => {
            var backend = new FakeCursorBackend(); using var released = new ManualResetEventSlim();
            using var capture = new CursorCaptureController(backend, true) { InactivityTimeoutMs = 40 };
            capture.Notice += _ => released.Set(); capture.Contact(true, Environment.TickCount64);
            Check(released.Wait(1500) && !capture.IsCaptured && backend.Clip == backend.DesktopBounds, "worker did not release while caller was blocked");
        });
        Case("cursor_other_owner_not_overwritten", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0); var other = new Rectangle(10, 10, 800, 600); backend.Clip = other;
            capture.Tick(20); capture.Cancel(); Check(backend.Clip == other && backend.Writes == 1 && !capture.IsCaptured, "overwrote new owner's restriction");
        });
        Case("cursor_desktop_change_releases", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0); backend.IsInputDesktopCurrent = false; capture.Tick(50);
            Check(!capture.IsCaptured && backend.Clip == backend.DesktopBounds, "secure desktop transition left lock");
        });
        Case("cursor_failed_release_retried_without_losing_prior_state", () => {
            var backend = new FakeCursorBackend { Clip = new Rectangle(0, 0, 500, 500) }; var original = backend.Clip;
            using var capture = new CursorCaptureController(backend); capture.Contact(true, 0);
            backend.FailRelease = true; capture.Cancel(); Check(capture.IsCaptured && capture.LastError.Length > 0, "release failure hidden");
            Check(!capture.Contact(true, 20), "new capture overwrote pending release");
            backend.FailRelease = false; capture.Cancel(); Check(!capture.IsCaptured && backend.Clip == original, "retry lost saved clip");
        });
        Case("cursor_dispose_releases_and_stays_disposed", () => {
            var backend = new FakeCursorBackend(); var capture = new CursorCaptureController(backend);
            capture.Contact(true, 0); capture.Dispose(); Check(!capture.IsCaptured && !capture.Contact(true, 10) && backend.Clip == backend.DesktopBounds, "dispose retained/restarted capture");
        });
        Case("cursor_notice_episode_identifies_stale_callbacks", () => {
            var backend = new FakeCursorBackend(); using var capture = new CursorCaptureController(backend); CursorCaptureNotice? stale = null;
            capture.Notice += notice => stale = notice; capture.Contact(true, 0); capture.Tick(1000);
            capture.Contact(false, 1010); capture.Contact(true, 1020); Check(stale != null && stale.Episode != capture.Episode, "stale cancellation can target new contact");
        });
        Case("mouse_identity_physical_container_and_ambiguous_sources", () => {
            var pad = new RawDeviceIdentity((IntPtr)1, "HID\\PAD", Guid.NewGuid());
            Check(MouseDeviceIdentity.Compare(new((IntPtr)2, "HID\\MOUSECOLLECTION", pad.ContainerId), pad) == MouseSourceKind.Touchpad, "same physical device split");
            Check(MouseDeviceIdentity.Compare(new((IntPtr)3, "HID\\EXTERNAL", Guid.NewGuid()), pad) == MouseSourceKind.External, "external not identified");
            Check(MouseDeviceIdentity.Compare(new(IntPtr.Zero, "", Guid.Empty), pad) == MouseSourceKind.Ambiguous, "zero handle claimed external");
            Check(MouseDeviceIdentity.Compare(new((IntPtr)4, "", Guid.Empty), pad) == MouseSourceKind.Unknown, "unresolved identity fabricated");
            Check(MouseDeviceIdentity.Compare(new((IntPtr)1, "", Guid.Empty), pad) == MouseSourceKind.Touchpad, "same handle rejected");
        });
        Case("cursor_router_external_mouse_cancels_no_false_gesture", () => {
            var router = new TouchpadFrameRouter(); var contact = new TouchContactEngine(); var backend = new FakeCursorBackend();
            using var capture = new CursorCaptureController(backend); int completed = 0;
            router.Touch += (point, down) => { contact.Process(point, down, _replayTime); capture.Contact(contact.HasContact, _replayTime); };
            router.Cancelled += reason => { contact.Cancel(reason); capture.Cancel(); };
            capture.Notice += notice => router.Cancel(notice.Reason);
            contact.Changed += change => { if (change.Phase == TouchContactPhase.Completed) completed++; };
            Replay(router, Frame(), 0); Check(capture.IsCaptured, "no initial capture");
            capture.ExternalMouseActivity(false, true); Replay(router, Frame(), 10);
            Check(router.IsSuppressed && !contact.HasContact && !capture.IsCaptured, "held finger recaptured after external mouse");
            Replay(router, Frame(down: false), 20); Check(completed == 0, "cancel became a gesture");
            Replay(router, Frame(), 30); Check(capture.IsCaptured, "new contact failed");
            Replay(router, Frame(down: false), 50); Check(completed == 1 && !capture.IsCaptured, "new lift failed");
        });
        Case("cursor_reasserts_desktop_reset_during_own_activity", () => {
            var backend = new FakeCursorBackend();
            using var capture = new CursorCaptureController(backend) { ReassertDuringOwnActivity = () => true };
            int notices = 0; capture.Notice += _ => notices++;
            capture.Contact(true, 0);
            backend.Clip = backend.DesktopBounds;
            capture.Tick(20);
            Check(capture.IsCaptured && backend.Clip == new Rectangle(-200, 150, 1, 1) && notices == 0, "tick did not reassert clip during own macro");
            backend.Clip = backend.DesktopBounds;
            capture.Contact(true, 40);
            Check(capture.IsCaptured && backend.Clip == new Rectangle(-200, 150, 1, 1) && notices == 0, "contact did not reassert clip during own macro");
        });
        Case("cursor_still_yields_to_other_app_clip_during_own_activity", () => {
            var backend = new FakeCursorBackend();
            using var capture = new CursorCaptureController(backend) { ReassertDuringOwnActivity = () => true };
            int notices = 0; capture.Notice += _ => notices++;
            capture.Contact(true, 0);
            var other = new Rectangle(10, 10, 800, 600);
            backend.Clip = other;
            capture.Tick(20);
            Check(!capture.IsCaptured && backend.Clip == other && notices == 1, "overwrote external app clip");
        });
    }

    public static int CursorSmoke(string outputPath)
    {
        string output = Path.GetFullPath(outputPath); Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var backend = new WindowsCursorCaptureBackend();
        bool read = backend.TryGetClip(out var before); bool captured = false, restricted = false, restored = false;
        string? error = null;
        using var capture = new CursorCaptureController(backend, true);
        try
        {
            if (!read) throw new InvalidOperationException("Initial cursor bounds unavailable.");
            captured = capture.Contact(true, Environment.TickCount64);
            restricted = backend.TryGetClip(out var during) && during.Width == 1 && during.Height == 1;
            Thread.Sleep(80);
        }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            capture.Cancel();
            restored = backend.TryGetClip(out var after) && after == before;
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new { runtime = RuntimeInformation.FrameworkDescription, captured, restricted, restored, error,
            scope = "80ms native cursor restriction and restoration; no injected movement/clicks, profile, registry or app commands; not a physical touchpad test" }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(File.ReadAllText(output));
        return captured && restricted && restored && error == null ? 0 : 1;
    }
}
