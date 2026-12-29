#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace CustomTouchpad;

internal static class FuzzVerification
{
    private sealed class FuzzMouseOutput : IThreeFingerMouseOutput
    {
        public int NetHeld { get; private set; }
        public int DownCount { get; private set; }
        public int UpCount { get; private set; }
        public int MoveCount { get; private set; }

        public void LeftDown()
        {
            DownCount++;
            NetHeld++;
            if (NetHeld > 1)
                throw new InvalidOperationException($"LeftDown çift basıldı (NetHeld={NetHeld}).");
        }

        public void MoveBy(int dx, int dy) => MoveCount++;

        public void LeftUp()
        {
            UpCount++;
            NetHeld--;
            if (NetHeld < 0)
                throw new InvalidOperationException($"LeftUp basılı olmayan tuşa geldi (NetHeld={NetHeld}).");
        }
    }

    private sealed class FuzzCursorBackend : ICursorCaptureBackend
    {
        public Point Position { get; set; } = new(640, 360);
        public Rectangle? CurrentClip { get; private set; }
        public Rectangle DesktopBounds { get; } = new(0, 0, 1920, 1080);
        public bool IsInputDesktopCurrent { get; set; } = true;

        public bool TryGetPosition(out Point point)
        {
            point = Position;
            return true;
        }

        public bool TryGetClip(out Rectangle bounds)
        {
            bounds = CurrentClip ?? DesktopBounds;
            return true;
        }

        public bool SetClip(Rectangle? bounds)
        {
            CurrentClip = bounds == DesktopBounds ? null : bounds;
            return true;
        }
    }

    private sealed class SyntheticFinger
    {
        public int Id;
        public float X;
        public float Y;
        public bool Confident = true;
    }

    public static int Run(string[] args)
    {
        int sessions = ParseIntArg(args, "--sessions", 3000, 100, 100_000);
        int seed = ParseIntArg(args, "--seed", 20261208, int.MinValue, int.MaxValue);

        var sw = Stopwatch.StartNew();
        int totalSteps = 0;
        int totalEvents = 0;

        try
        {
            var rng = new Random(seed);
            for (int s = 0; s < sessions; s++)
            {
                int stepsRun = RunInputPipelineSession(s, rng, out int eventsInSession);
                totalSteps += stepsRun;
                totalEvents += eventsInSession;
            }

            int geomChecks = RunGeometryAndRecognizerFuzz(rng);
            sw.Stop();
            Console.WriteLine(
                $"FUZZ-TEST: {sessions} sessions ({totalSteps} steps, {totalEvents} gestures/taps, {geomChecks} geom/v2 cases, {sw.ElapsedMilliseconds} ms, seed={seed}) — PASS");
            return 0;
        }
        catch (Exception ex)
        {
            sw.Stop();
            Console.Error.WriteLine($"FUZZ-TEST FAIL (seed={seed}): {ex.Message}");
            return 1;
        }
    }

    private static int ParseIntArg(string[] args, string flag, int def, int min, int max)
    {
        int idx = Array.IndexOf(args, flag);
        if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
            return Math.Clamp(val, min, max);
        return def;
    }

    private static int RunInputPipelineSession(int sessionIdx, Random rng, out int recognizedEvents)
    {
        recognizedEvents = 0;
        var mouseOut = new FuzzMouseOutput();
        var cursorBackend = new FuzzCursorBackend();
        using var cursor = new CursorCaptureController(cursorBackend, startWatchdog: false);
        var clickGuard = new TouchpadClickGuard();
        var router = new TouchpadFrameRouter();
        var contacts = new TouchContactEngine();
        var multi = new MultiContactClassifier();
        var tipTap = new TipTapDetector();
        var drag = new ThreeFingerDragEngine(mouseOut);

        int? disabledRegion = rng.Next(4) == 0 ? rng.Next(1, 5) : null; // 5 (merkez) her zaman açık kalsın ki canlılık probu çalışsın
        contacts.IsRegionDisabled = r => disabledRegion == r;
        contacts.IsCornerPullWanted = _ => true;
        contacts.IsLongHoldAllowed = r => r == 6;

        bool captureEnabled = rng.Next(2) == 0;
        bool threeFingerDragActive = rng.Next(3) == 0;
        long now = 10_000;
        long maxSeenNow = now;
        bool tipTapFiredThisStep = false;
        bool multiFiredThisStep = false;
        string? multiRejectedThisStep = null;
        TouchContactKind? lastCompletedKind = null;
        int eventsThisSession = 0;
        int maxFingersSinceAllUp = 0;

        var trace = new Queue<string>(32);
        void Record(string line)
        {
            if (trace.Count >= 28) trace.Dequeue();
            trace.Enqueue(line);
        }

        string DumpFail(string reason)
            => $"[session={sessionIdx}] {reason}\nTrace:\n  " + string.Join("\n  ", trace);

        router.Touch += (pt, down) =>
        {
            contacts.Process(pt, down, now);
            cursor.Contact(contacts.HasContact, now, captureEnabled);
        };
        router.Cancelled += reason =>
        {
            contacts.Cancel(reason);
            cursor.Contact(false, now, captureEnabled);
        };
        contacts.Changed += ev =>
        {
            if (ev.Phase == TouchContactPhase.Completed)
            {
                eventsThisSession++;
                lastCompletedKind = ev.Kind;
            }
        };
        cursor.Notice += n =>
        {
            if (n.CancelContact) contacts.Cancel(n.Reason);
        };
        tipTap.Recognized += dir =>
        {
            multi.Cancel("tiptap");
            tipTapFiredThisStep = true;
            eventsThisSession++;
        };
        multi.Recognized += g =>
        {
            multiFiredThisStep = true;
            eventsThisSession++;
        };
        multi.Rejected += reason => multiRejectedThisStep = reason;

        var fingers = new List<SyntheticFinger>(5);
        int nextId = 1;
        bool prevLeftBtn = false, prevRightBtn = false;
        int steps = rng.Next(35, 95);

        for (int step = 0; step < steps; step++)
        {
            tipTapFiredThisStep = false;
            multiFiredThisStep = false;
            multiRejectedThisStep = null;

            // Zaman adımı (seyrek geri sıçrama da dahil)
            int rDt = rng.Next(100);
            int dt = rDt switch
            {
                < 5 => 0,
                < 55 => rng.Next(8, 36),
                < 82 => rng.Next(40, 220),
                < 94 => rng.Next(250, 950),
                < 98 => rng.Next(1200, 16000),
                _ => -10
            };
            now += dt;
            if (now < 0) now = 0;
            if (now > maxSeenNow) maxSeenNow = now;

            int actionRoll = rng.Next(100);

            // Rastgele harici fare müdahalesi
            if (actionRoll < 7)
            {
                Record($"t={now} EXT_MOUSE");
                clickGuard.NoteExternalMouse(now);
                cursor.ExternalMouseActivity(sourceIsTouchpad: false, sourceKnown: true);
                contacts.Cancel("external-mouse-priority");
                if (cursor.IsCaptured || cursorBackend.CurrentClip != null)
                    throw new InvalidOperationException(DumpFail("Harici fare sonrası imleç yakalama serbest kalmadı."));
            }
            // Rastgele UAC / kilit ekranı masaüstü değişimi
            else if (actionRoll < 10)
            {
                cursorBackend.IsInputDesktopCurrent = !cursorBackend.IsInputDesktopCurrent;
                Record($"t={now} DESKTOP_CUR={cursorBackend.IsInputDesktopCurrent}");
                cursor.Tick(now);
                drag.Tick(now);
                contacts.Tick(now);
            }
            // Rastgele mod aç/kapa veya 3-parmak sürükleme modu değiştirme
            else if (actionRoll < 14)
            {
                if (rng.Next(2) == 0)
                {
                    threeFingerDragActive = !threeFingerDragActive;
                    if (!threeFingerDragActive) drag.ForceRelease("mode-changed");
                    Record($"t={now} 3DRAG={threeFingerDragActive}");
                }
                else
                {
                    bool enable = !router.Enabled;
                    if (!enable)
                    {
                        drag.ForceRelease("application-mode-changed");
                        tipTap.Cancel("application-mode-changed");
                        multi.Cancel("application-mode-changed");
                    }
                    router.Enabled = enable;
                    contacts.Enabled = enable;
                    if (!enable) cursor.Contact(false, now, false);
                    Record($"t={now} ENABLED={enable}");
                }
            }

            // Parmak ekle/kaldır/oynat
            int fOp = rng.Next(100);
            if (fOp < 24 && fingers.Count < 5)
            {
                int id = (rng.Next(5) == 0 && nextId > 1) ? rng.Next(1, nextId) : nextId++;
                if (fingers.Any(f => f.Id == id)) id = nextId++;
                var zoneRoll = rng.Next(100);
                float x = zoneRoll < 20 ? rng.Next(0, 110) : zoneRoll < 40 ? rng.Next(1390, 1501) : rng.Next(120, 1380);
                float y = zoneRoll < 30 ? rng.Next(0, 95) : zoneRoll < 60 ? rng.Next(805, 901) : rng.Next(110, 790);
                fingers.Add(new SyntheticFinger { Id = id, X = x, Y = y, Confident = rng.Next(12) != 0 });
            }
            else if (fOp < 44 && fingers.Count > 0)
            {
                fingers.RemoveAt(rng.Next(fingers.Count));
            }
            else if (fOp < 50 && fingers.Count > 0)
            {
                fingers.Clear();
            }

            for (int i = 0; i < fingers.Count; i++)
            {
                var f = fingers[i];
                if (rng.Next(100) < 2)
                {
                    // Kasıtlı bozuk/sınır dışı koordinat testi
                    f.X = rng.Next(3) switch { 0 => float.NaN, 1 => -50f, _ => 2200f };
                }
                else
                {
                    f.X = Math.Clamp(f.X + (float)(rng.NextDouble() * 140 - 70), 0f, TouchContactEngine.Width);
                    f.Y = Math.Clamp(f.Y + (float)(rng.NextDouble() * 110 - 55), 0f, TouchContactEngine.Height);
                }
                if (rng.Next(25) == 0) f.Confident = !f.Confident;
            }

            bool isComplete = rng.Next(20) != 0; // %5 eksik devam paketi
            int reportedCount = fingers.Count;
            if (isComplete && rng.Next(40) == 0) reportedCount = Math.Max(0, fingers.Count + rng.Next(-1, 3)); // %2.5 uyumsuz count
            IntPtr dev = rng.Next(35) == 0 ? (IntPtr)2 : (IntPtr)1; // %3 ikinci harici touchpad cihazı

            bool hasBtn = rng.Next(5) == 0;
            bool leftBtn = hasBtn && rng.Next(3) == 0;
            bool rightBtn = hasBtn && !leftBtn && rng.Next(3) == 0;
            if (hasBtn) { prevLeftBtn = leftBtn; prevRightBtn = rightBtn; }

            var contactsPayload = fingers
                .Select(f => new TouchpadContact(f.Id, new PointF2D(f.X, f.Y), true, f.Confident))
                .ToList();
            if (rng.Next(15) == 0)
                contactsPayload.Add(new TouchpadContact(0, default, false, true)); // padding slot

            var frame = new TouchpadReport(dev, contactsPayload, reportedCount, prevLeftBtn, prevRightBtn, hasBtn, isComplete);
            Record($"t={now} dev={(long)dev} n={fingers.Count}({reportedCount}) cmp={isComplete} btn=({prevLeftBtn},{prevRightBtn})");

            if (dev == router.SelectedDevice && isComplete && fingers.Count > maxFingersSinceAllUp)
                maxFingersSinceAllUp = fingers.Count;

            // Seçili cihaz + üretim hattı sırası (AppRuntime.AcceptReport ile birebir)
            if (dev == router.SelectedDevice)
                clickGuard.Observe(frame, now);

            bool consumedByDrag = false;
            if (dev == router.SelectedDevice)
            {
                consumedByDrag = threeFingerDragActive && drag.Process(frame, now);
                if (consumedByDrag)
                {
                    multi.Cancel("three-finger-drag");
                    tipTap.Cancel("three-finger-drag");
                }
                else
                {
                    tipTap.Process(frame, now);
                    multi.Process(frame, now);
                }
            }
            router.Process(frame, now);

            if (rng.Next(4) == 0)
            {
                drag.Tick(now);
                cursor.Tick(now);
                contacts.Tick(now);
            }

            // ClickGuard karar metotları hiçbir zaman exception atmamalı
            _ = TouchpadClickGuard.ShouldBlockMove(true, false, IntPtr.Zero, fingers.Count == 1, prevLeftBtn || prevRightBtn,
                clickGuard.LastContactAt, now - 1000, now - 2000, now);
            _ = TouchpadClickGuard.ShouldBlockPress(true, false, IntPtr.Zero, clickGuard.LastContactAt, now);

            // ADIM SONU DEĞİŞMEZLERİ (INVARIANTS)
            if (drag.IsButtonHeld != (mouseOut.NetHeld == 1))
                throw new InvalidOperationException(DumpFail($"Sanal sol tuş uyumsuzluğu: drag.IsButtonHeld={drag.IsButtonHeld}, mouseOut.NetHeld={mouseOut.NetHeld}"));
            if (consumedByDrag && (multiFiredThisStep || tipTapFiredThisStep))
                throw new InvalidOperationException(DumpFail($"Karşılıklı dışlama ihlali: 3-parmak sürükleme sırasında multi={multiFiredThisStep}, tipTap={tipTapFiredThisStep}"));
            if (tipTapFiredThisStep && multiFiredThisStep)
                throw new InvalidOperationException(DumpFail("Karşılıklı dışlama ihlali: aynı adımda hem TipTap hem Multi tetiklendi."));
            if (multiRejectedThisStep != null && maxFingersSinceAllUp < 3)
                throw new InvalidOperationException(DumpFail($"2-parmak sessizlik ihlali: 3 parmak yokken Multi.Rejected='{multiRejectedThisStep}' tetiklendi."));
            if (dev == router.SelectedDevice && isComplete && fingers.Count == 0)
                maxFingersSinceAllUp = 0;
        }

        // OTURUM SONU TOPARLANMA & TAKILI DURUM YOKLAMASI (Zero Stuck State)
        cursorBackend.IsInputDesktopCurrent = true;
        router.Enabled = true;
        contacts.Enabled = true;
        now = Math.Max(now, maxSeenNow) + 50;

        IntPtr primaryDev = router.SelectedDevice != IntPtr.Zero ? router.SelectedDevice : (IntPtr)1;
        var cleanUp = new TouchpadReport(primaryDev, new List<TouchpadContact>(), 0, false, false, true, true);
        if (threeFingerDragActive) drag.Process(cleanUp, now);
        tipTap.Process(cleanUp, now);
        multi.Process(cleanUp, now);
        router.Process(cleanUp, now);

        now += 16_000;
        drag.Tick(now);
        cursor.Tick(now);
        contacts.Tick(now);
        cursor.Contact(false, now, captureEnabled);

        if (router.IsSuppressed)
            throw new InvalidOperationException(DumpFail("Oturum sonu takılı durum: router.IsSuppressed hala true."));
        if (contacts.HasContact)
            throw new InvalidOperationException(DumpFail("Oturum sonu takılı durum: contacts.HasContact hala true."));
        if (multi.IsTracking)
            throw new InvalidOperationException(DumpFail("Oturum sonu takılı durum: multi.IsTracking hala true."));
        if (tipTap.IsTracking)
            throw new InvalidOperationException(DumpFail("Oturum sonu takılı durum: tipTap.IsTracking hala true."));
        if (drag.IsActive || drag.IsButtonHeld || mouseOut.NetHeld != 0)
            throw new InvalidOperationException(DumpFail($"Oturum sonu takılı sürükleme: active={drag.IsActive}, held={drag.IsButtonHeld}, net={mouseOut.NetHeld}"));
        if (cursor.IsCaptured || cursorBackend.CurrentClip != null)
            throw new InvalidOperationException(DumpFail($"Oturum sonu kilitli imleç: captured={cursor.IsCaptured}, clip={cursorBackend.CurrentClip}"));

        // CANLILIK PROBU (Zombie Check): Temiz bir merkez tap kesinlikle geri algılanmalı
        lastCompletedKind = null;
        now += 100;
        var downProbe = new TouchpadReport(primaryDev, new List<TouchpadContact> { new(9999, new PointF2D(750, 450), true, true) }, 1, false, false, false, true);
        if (threeFingerDragActive) drag.Process(downProbe, now);
        tipTap.Process(downProbe, now);
        multi.Process(downProbe, now);
        router.Process(downProbe, now);

        now += 80;
        var upProbe = new TouchpadReport(primaryDev, new List<TouchpadContact>(), 0, false, false, false, true);
        if (threeFingerDragActive) drag.Process(upProbe, now);
        tipTap.Process(upProbe, now);
        multi.Process(upProbe, now);
        router.Process(upProbe, now);

        if (lastCompletedKind != TouchContactKind.Tap)
            throw new InvalidOperationException(DumpFail($"Canlılık probu başarısız: kaotik oturum sonrası temiz tap '{lastCompletedKind?.ToString() ?? "null"}' oldu."));

        recognizedEvents = eventsThisSession;
        return steps;
    }

    private static int RunGeometryAndRecognizerFuzz(Random rng)
    {
        // Basit bir V şablonu ile GestureRecognizerV2 + TouchpadExtras'ı uç/bozuk girdilerle sına
        var vPoints = new List<PointF2D>();
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f;
            float x = 300f + t * 400f;
            float y = t < 0.5f ? 200f + (t * 2f) * 450f : 650f - ((t - 0.5f) * 2f) * 450f;
            vPoints.Add(new PointF2D(x, y, 0));
        }
        var templates = new[]
        {
            new GestureTemplate("V", vPoints, false, false),
            new GestureTemplate("V", vPoints.Select(p => new PointF2D(p.X + 12f, p.Y + 6f, 0)).ToList(), false, false),
            new GestureTemplate("V", vPoints.Select(p => new PointF2D(p.X - 10f, p.Y - 8f, 0)).ToList(), false, false)
        };
        var v2 = GestureRecognizerV2.Compile(templates);

        int checks = 500;
        for (int i = 0; i < checks; i++)
        {
            int count = rng.Next(0, 60);
            var pts = new List<PointF2D>(count);
            for (int k = 0; k < count; k++)
            {
                int mode = rng.Next(20);
                float x = mode == 0 ? float.NaN : mode == 1 ? float.PositiveInfinity : (float)(rng.NextDouble() * 4000 - 1000);
                float y = mode == 2 ? float.NaN : mode == 3 ? float.NegativeInfinity : (float)(rng.NextDouble() * 4000 - 1000);
                int strokeId = rng.Next(0, 3);
                pts.Add(new PointF2D(x, y, strokeId));
            }

            long dur = rng.Next(-100, 3000);
            _ = TouchpadExtras.TryFlick(pts, dur, out _);
            if (pts.Count >= 2)
                _ = TouchpadExtras.TryCornerPull(pts[0], pts[^1], dur, out _);
            else
                _ = TouchpadExtras.TryCornerPull(new PointF2D(float.NaN, 0), new PointF2D(500, 500), dur, out _);

            var res = v2.Recognize(pts);
            if (!float.IsFinite(res.Score) || !float.IsFinite(res.SecondScore))
                throw new InvalidOperationException($"GestureRecognizerV2 sonlu olmayan puan döndürdü (case={i}, score={res.Score}, second={res.SecondScore}).");
        }
        return checks;
    }
}
