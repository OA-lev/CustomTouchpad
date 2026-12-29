#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal static class SliderVerification
{
    public static void Run(Action<string, Action> addCase, Action<bool, string> check)
    {
        addCase("slider_store_crud_and_process_lookup", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SliderTargetStore(temp);
                var spec = new SliderTargetSpec(
                    Id: SliderTargetStore.AllocateId(),
                    Name: "Spotify Ses",
                    ProcessName: "Spotify.exe",
                    WindowClass: "Chrome_WidgetWin_1",
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.Auto,
                    Uia: null,
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomRight, -180, -30, -80, -30),
                    HoverWake: null);

                var saved = store.Save(spec);
                check(store.Get(saved.Id)?.Name == "Spotify Ses", "kaydedilen çubuk geri okunamadı");
                check(store.List().Count == 1, "liste sayısı 1 olmalı");
                check(store.FindBestForProcess(@"C:\Apps\spotify.exe")?.Id == saved.Id, "süreç adı eşleşmesi başarısız");

                var updated = store.UpdateWriteHealth(saved.Id, verified: false, broken: true);
                check(updated != null && updated.UiaWriteBroken && !updated.UiaWriteVerified, "sağlık durumu güncellenmedi");

                check(store.Delete(saved.Id), "silme true dönmeli");
                check(store.List().Count == 0, "silindikten sonra liste boş olmalı");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("slider_anchor_extractor_excludes_track_and_uses_dip", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-ext-" + Guid.NewGuid().ToString("N"));
            try
            {
                int w = 400, h = 200;
                var pixels = new byte[w * h * 4];
                // Arka plan: nötr koyu gri (30)
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = 30; pixels[i + 1] = 30; pixels[i + 2] = 30; pixels[i + 3] = 255;
                }
                // P0=(120,100) solunda yüksek kontrastlı statik ikon (x=86..106, y=88..112)
                for (int y = 88; y < 112; y++)
                {
                    for (int x = 86; x < 106; x++)
                    {
                        byte v = ((x + y) % 2 == 0) ? (byte)245 : (byte)20;
                        int idx = y * w * 4 + x * 4;
                        pixels[idx] = v; pixels[idx + 1] = v; pixels[idx + 2] = v;
                    }
                }
                var frame = new CapturedFrame(w, h, new Rectangle(0, 0, w, h), 1.5f, pixels, "Test");
                var capture = new SliderTrackCaptureResult(frame, new Point(120, 100), new Point(260, 100), "Test Bar", "DemoApp", IntPtr.Zero, 1.5, new Point(190, 160));
                var tplStore = new ImageTemplateStore(Path.Combine(temp, "tpl"));

                var spec = SliderAnchorExtractor.BuildSpecFromCapture(capture, tplStore, probeUia: false);
                check(spec.Orientation == SliderOrientation.Horizontal, "yatay yön algılanmalı");
                check(spec.VisualTrack != null, "otomatik çapa üretilmeli");
                check(spec.HoverWake != null, "uyandırma noktası kaydedilmeli");
                // DIP normalizasyonu: ray uzunluğu 140px / 1.5 = ~93.33 DIP
                double trackDip = spec.EdgeFallback.EndDxDip - spec.EdgeFallback.StartDxDip;
                check(Math.Abs(trackDip - (140.0 / 1.5)) < 0.2, $"DIP ray uzunluğu yanlış: {trackDip}");
                // Çapa start ofseti pozitif (çapa P0'ın solunda olduğu için)
                check(spec.VisualTrack!.StartOffsetXDip > 0, "çapa P0'ın solunda olmalı (bar içi dışlandı)");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("slider_execution_detects_silent_uia_swallow_and_falls_back", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-exec-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SliderTargetStore(temp);
                var spec = store.Save(new SliderTargetSpec(
                    Id: "cubuk-test1",
                    Name: "Electron Bar",
                    ProcessName: "Demo",
                    WindowClass: null,
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.UiaRangeValue,
                    Uia: new UiaSliderLocator("vol", "Volume", "Slider", false, 0, 0, 0, 0, ThumbInsetDip: 4),
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 100, -20, 200, -20),
                    HoverWake: null));

                var uia = new FakeSliderUia { Min = 0, Max = 100, Current = 20, SwallowWrites = true, Bounds = new Rectangle(100, 100, 200, 20) };
                var ptr = new FakeSliderPointer { Hwnd = (IntPtr)11, WindowBounds = new Rectangle(0, 0, 500, 300), PointVisible = true };
                var engine = new SliderExecutionEngine(uia, ptr, new FakeSliderAnchors(), () => store, (_, _) => Task.CompletedTask);

                var res = engine.ExecuteAsync(spec, SliderActionMode.SetAbsolute, 75, restoreCursor: true, allowBlindFallback: false, CancellationToken.None).GetAwaiter().GetResult();
                check(res.Success, "Kademe 2'ye düşerek başarılı olmalı: " + res.Message);
                check(res.UiaWriteMarkedBroken, "sessiz yutma işaretlenmeli");
                check(res.UsedPhysicalInput, "fiziksel tıklama kullanılmış olmalı");
                check(store.Get(spec.Id)?.UiaWriteBroken == true, "depoya UiaWriteBroken yazılmalı");
                check(ptr.Clicks.Count == 1, "tam 1 tıklama yapılmalı");

                // Örtülü pencerede kör tıklama yapmadan iptal etmeli
                ptr.PointVisible = false;
                ptr.Clicks.Clear();
                var blocked = engine.ExecuteAsync(store.Get(spec.Id)!, SliderActionMode.SetAbsolute, 30, true, allowBlindFallback: true, CancellationToken.None).GetAwaiter().GetResult();
                check(!blocked.Success && blocked.Message.Contains("BarBulunamadı"), "örtülü pencerede güvenli iptal bekleniyor");
                check(ptr.Clicks.Count == 0, "örtülü pencerede tıklama atılmamalı");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("slider_rail_session_coalesces_deadzone_and_watchdog", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-rail-" + Guid.NewGuid().ToString("N"));
            try
            {
                long now = 1000;
                var store = new SliderTargetStore(temp);
                var spec = store.Save(new SliderTargetSpec(
                    Id: "cubuk-rail1",
                    Name: "Canvas Bar",
                    ProcessName: "CanvasApp",
                    WindowClass: null,
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.PointerDrag,
                    Uia: new UiaSliderLocator("bar", "Bar", "Slider", false, 0, 0, 0, 0, ThumbInsetDip: 0),
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 0, 0, 100, 0),
                    HoverWake: null,
                    UiaWriteBroken: true));

                var uia = new FakeSliderUia { Min = 0, Max = 100, Current = 50, Bounds = new Rectangle(100, 100, 200, 10) };
                var ptr = new FakeSliderPointer { Hwnd = (IntPtr)22, WindowBounds = new Rectangle(0, 0, 500, 300), PointVisible = true };
                using var session = new SliderRailSession(uia, ptr, new FakeSliderAnchors(), () => store, () => now, () => false);

                check(session.Begin(spec, sensitivity: 1.0, restoreCursor: true, autoTimer: false), "oturum başlamalı");
                check(ptr.LeftDownCount == 1 && session.IsPointerDown, "Priming tek LeftDown yapmalı");

                // Ölü bölge testi (< 0.3%)
                int movesBefore = ptr.Moves.Count;
                session.PushDelta(0.1);
                session.Tick();
                check(ptr.Moves.Count == movesBefore, "ölü bölgedeki mikro delta gönderilmemeli");

                // Delta birleştirme testi: 3 paket -> tek Move
                session.PushDelta(5);
                session.PushDelta(5);
                session.PushDelta(10);
                session.Tick();
                check(ptr.Moves.Count == movesBefore + 1, "birleşen deltalar tek Move üretmeli");
                check(Math.Abs(session.CurrentPercent - 70.1) < 0.2, $"beklenen ~70.1%, gelen {session.CurrentPercent}");

                // 300 ms Watchdog zorunlu LeftUp bırakmalı
                now += 350;
                session.Tick();
                check(session.Phase == SliderRailPhase.Idle, "Watchdog oturumu kapatmalı");
                check(ptr.LeftUpCount == 1 && !session.IsPointerDown, "Watchdog sol tıkı serbest bırakmalı");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("slider_edge_policy_and_relative_range_parsing", () =>
        {
            check(EdgeModePolicy.IsValid("AppSlider"), "AppSlider geçerli kenar modu olmalı");
            check(EdgeModePolicy.IsValidHorizontal("AppSlider"), "AppSlider yatay kenarlarda da geçerli olmalı");
            check(WindowsUiaDriver.TryParseRelativeRangeDelta("+10", out double d1) && Math.Abs(d1 - 10) < 1e-9, "+10 göreli delta");
            check(WindowsUiaDriver.TryParseRelativeRangeDelta("-5.5%", out double d2) && Math.Abs(d2 - (-5.5)) < 1e-9, "-5.5% göreli delta");
            check(!WindowsUiaDriver.TryParseRelativeRangeDelta("50", out _), "50 mutlak sayı göreli sayılmamalı");
            check(SliderMacroProvider.TryParsePercent("42,5%", out double p1) && Math.Abs(p1 - 42.5) < 1e-9, "TR ondalık yüzde");
        });

        addCase("slider_covered_hover_wake_fails_without_click_or_move", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-wake-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SliderTargetStore(temp);
                var spec = store.Save(new SliderTargetSpec(
                    Id: "cubuk-wake1",
                    Name: "Covered Hover Bar",
                    ProcessName: "Demo",
                    WindowClass: null,
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.PointerDrag,
                    Uia: null,
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 100, -20, 200, -20),
                    HoverWake: new WakeHint(AnchorEdge.BottomLeft, 150, -20, 200)));

                var ptr = new FakeSliderPointer { Hwnd = (IntPtr)33, WindowBounds = new Rectangle(0, 0, 500, 300), PointVisible = false };
                var engine = new SliderExecutionEngine(new FakeSliderUia(), ptr, new FakeSliderAnchors(), () => store, (_, _) => Task.CompletedTask);

                var res = engine.ExecuteAsync(spec, SliderActionMode.SetAbsolute, 50, restoreCursor: true, allowBlindFallback: false, CancellationToken.None).GetAwaiter().GetResult();
                check(!res.Success && res.Message.Contains("BarBulunamadı"), "örtülü HoverWake başarısız dönmeli: " + res.Message);
                check(ptr.Clicks.Count == 0 && ptr.Moves.Count == 0, "örtülü HoverWake imleç oynatmamalı veya tıklamamalı");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("slider_store_preserves_corrupt_json_on_write", () =>
        {
            string temp = Path.Combine(Path.GetTempPath(), "ct-slider-corrupt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string path = Path.Combine(temp, "sliders.json");
                const string corrupt = "{ this is not valid json";
                File.WriteAllText(path, corrupt);

                var store = new SliderTargetStore(temp);
                var spec = new SliderTargetSpec(
                    Id: "cubuk-new",
                    Name: "New Bar",
                    ProcessName: "Demo",
                    WindowClass: null,
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.Auto,
                    Uia: null,
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 0, 0, 100, 0),
                    HoverWake: null);

                bool saveThrew = false;
                try { store.Save(spec); }
                catch (IOException) { saveThrew = true; }
                check(saveThrew, "bozuk sliders.json üzerinde Save IOException fırlatmalı");
                check(!string.IsNullOrWhiteSpace(store.LastError), "LastError doldurulmalı");

                bool deleteThrew = false;
                try { store.Delete("cubuk-new"); }
                catch (IOException) { deleteThrew = true; }
                check(deleteThrew, "bozuk sliders.json üzerinde Delete IOException fırlatmalı");

                check(store.UpdateWriteHealth("cubuk-new", verified: false, broken: true) == null,
                    "bozuk sliders.json üzerinde UpdateWriteHealth null dönmeli");
                check(File.ReadAllText(path) == corrupt, "bozuk sliders.json üzerine yazılmamalı");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        });

        addCase("p1_19_slider_wasapi_resolves_auto_active_and_known_media_names", () =>
        {
            var spotify = SliderExecutionEngine.ResolveWasapiProcessNamesAsync(
                "auto_active",
                CancellationToken.None,
                (_, _) => Task.FromResult<string?>("SpotifyAB.SpotifyMusic!Spotify")).GetAwaiter().GetResult();
            check(spotify.Length == 1 && spotify[0] == "Spotify",
                $"auto_active Spotify oturumu 'Spotify' olarak çözülmeli; gelen=[{string.Join(",", spotify)}]");

            var fallback = SliderExecutionEngine.ResolveWasapiProcessNamesAsync(
                "",
                CancellationToken.None,
                (_, _) => Task.FromResult<string?>(null)).GetAwaiter().GetResult();
            check(!Array.Exists(fallback, n => string.Equals(n, "auto_active", StringComparison.OrdinalIgnoreCase))
                && Array.Exists(fallback, n => n == "Spotify")
                && Array.Exists(fallback, n => n == "chrome"),
                $"Boş hedef bilinen medya süreçlerine çözülmeli; gelen=[{string.Join(",", fallback)}]");

            var syncAuto = SliderExecutionEngine.ResolveWasapiProcessNamesSync("auto_active");
            check(!Array.Exists(syncAuto, n => string.Equals(n, "auto_active", StringComparison.OrdinalIgnoreCase))
                && syncAuto.Length > 0,
                $"Senkron auto_active literal kalmamalı; gelen=[{string.Join(",", syncAuto)}]");

            var yt = SliderExecutionEngine.ResolveWasapiProcessNamesSync("ytmusic_pwa");
            check(Array.Exists(yt, n => n == "chrome"),
                $"ytmusic_pwa chrome içermeli; gelen=[{string.Join(",", yt)}]");

            var discord = SliderExecutionEngine.ResolveWasapiProcessNamesSync("Discord.exe");
            check(discord.Length == 1 && discord[0] == "Discord",
                $"Discord.exe -> ['Discord'] bekleniyordu; gelen=[{string.Join(",", discord)}]");
        });

        addCase("subwave_2c_slider_target_tolerance_anchors_zero_end_and_bounds_fix37_38_39_40_45_46", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-2c-slider-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new SliderTargetStore(Path.Combine(dir, "sliders.json"));

                // #45: Fixed process missing must NOT fall back to unrelated foreground window (99).
                var pinnedSpec = new SliderTargetSpec(
                    Id: "s-pinned", Name: "Pinned", ProcessName: "Spotify", WindowClass: null,
                    Orientation: SliderOrientation.Horizontal, PreferredBackend: SliderBackendHint.UiaRangeValue,
                    Uia: new UiaSliderLocator("1", "Vol", "Slider", false, 0, 0, 0, 0),
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 10, 10, 210, 10),
                    HoverWake: null);
                store.Save(pinnedSpec);
                var fgOnlyPtr = new FakeSliderPointer { Hwnd = (IntPtr)99, FindWindowOverride = _ => IntPtr.Zero, WindowBounds = new Rectangle(0, 0, 400, 300) };
                var uia45 = new FakeSliderUia { Min = 0, Max = 100, Current = 20, Bounds = new Rectangle(10, 10, 200, 20) };
                var eng45 = new SliderExecutionEngine(uia45, fgOnlyPtr, new FakeSliderAnchors(), () => store, (_, _) => Task.CompletedTask);
                var res45 = eng45.ExecuteAsync(pinnedSpec, SliderActionMode.SetAbsolute, 75, false, false, CancellationToken.None).GetAwaiter().GetResult();
                check(!res45.Success && Math.Abs(uia45.Current - 20) < 0.01, "#45: Missing pinned app must fail without writing foreground window.");
                using var sess45 = new SliderRailSession(uia45, fgOnlyPtr, new FakeSliderAnchors(), () => store, () => 0, () => false);
                check(!sess45.Begin(pinnedSpec, autoTimer: false) && Math.Abs(uia45.Current - 20) < 0.01, "#45: Rail Begin must refuse missing pinned app.");

                // Empty process name follows foreground intentionally.
                var autoSpec = pinnedSpec with { Id = "s-auto", ProcessName = "" };
                store.Save(autoSpec);
                var res45Auto = eng45.ExecuteAsync(autoSpec, SliderActionMode.SetAbsolute, 75, false, false, CancellationToken.None).GetAwaiter().GetResult();
                check(res45Auto.Success && Math.Abs(uia45.Current - 75) < 0.01, "#45: Foreground-following slider must still write foreground window.");

                // #37: Small range 0..1 stuck at 0.20 must NOT validate 0.60 with tolerance 0.02; verified write must still re-read.
                var smallSpec = autoSpec with { Id = "s-small" };
                store.Save(smallSpec);
                var uiaSmall = new FakeSliderUia { Min = 0, Max = 1, Current = 0.20, SwallowWrites = true, Bounds = new Rectangle(10, 10, 200, 20) };
                var ptrSmall = new FakeSliderPointer { Hwnd = (IntPtr)10, WindowBounds = new Rectangle(0, 0, 400, 300) };
                var engSmall = new SliderExecutionEngine(uiaSmall, ptrSmall, new FakeSliderAnchors(), () => store, (_, _) => Task.CompletedTask);
                _ = engSmall.ExecuteAsync(smallSpec, SliderActionMode.SetAbsolute, 60, false, false, CancellationToken.None).GetAwaiter().GetResult();
                var savedSmall = store.Get("s-small")!;
                check(savedSmall.UiaWriteBroken, "#37: 0..1 swallowed write at 0.20 vs 0.60 must mark UiaWriteBroken.");
                // Previously verified spec that starts swallowing must fail without physical click retry.
                var verifiedSpec = smallSpec with { Id = "s-ver", UiaWriteVerified = true, UiaWriteBroken = false };
                store.Save(verifiedSpec);
                ptrSmall.Clicks.Clear();
                var resVer = engSmall.ExecuteAsync(verifiedSpec, SliderActionMode.SetAbsolute, 100, false, false, CancellationToken.None).GetAwaiter().GetResult();
                check(!resVer.Success && ptrSmall.Clicks.Count == 0, "#37: Previously verified swallowed write must fail without physical click retry.");
                check(Math.Abs(SliderExecutionEngine.ComputeRangeTolerance(-50, 50) - 2.0) < 1e-6, "#37: Negative-start range tolerance must scale with span.");
                check(SliderExecutionEngine.ComputeRangeTolerance(0, 10, 1.0) > 0.5, "#37: Stepped slider smallChange tolerance must apply.");

                // #38: Two-anchor track missing second anchor must fail; single-anchor & reversed track still resolve.
                var twoAnchorSpec = new SliderTargetSpec(
                    Id: "s-2a", Name: "TwoAnchor", ProcessName: "", WindowClass: null,
                    Orientation: SliderOrientation.Horizontal, PreferredBackend: SliderBackendHint.PointerDrag,
                    Uia: null,
                    VisualTrack: new VisualTrackSpec("start-tpl", "end-tpl", 10, 0, -10, 0, 0.78),
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 0, 0, 100, 0),
                    HoverWake: null);
                var onlyStartAnchors = new FakeSliderAnchors { Map = { ["start-tpl"] = new Point(100, 100) } };
                var eng38 = new SliderExecutionEngine(uiaSmall, ptrSmall, onlyStartAnchors, () => store, (_, _) => Task.CompletedTask);
                check(!eng38.TryResolveEndpoints(twoAnchorSpec, (IntPtr)10, allowBlindFallback: false, out _, out _, out _),
                    "#38: Missing second anchor on two-anchor track must fail instead of reusing start anchor.");
                var singleReversed = twoAnchorSpec with { VisualTrack = new VisualTrackSpec("start-tpl", null, 80, 0, 0, 0, 0.78) };
                check(eng38.TryResolveEndpoints(singleReversed, (IntPtr)10, allowBlindFallback: false, out var rp0, out var rp1, out _) && rp0.X == 180 && rp1.X == 100,
                    "#38: Single-anchor reversed track must still resolve accurately.");

                // #40: Zero relative change emits zero pointer/wheel/move actions; absolute 0% still clicks.
                var ptr40 = new FakeSliderPointer { Hwnd = (IntPtr)10, WindowBounds = new Rectangle(0, 0, 400, 300) };
                var uia40 = new FakeSliderUia { Bounds = Rectangle.Empty };
                var eng40 = new SliderExecutionEngine(uia40, ptr40, onlyStartAnchors, () => store, (_, _) => Task.CompletedTask);
                var zeroRel = eng40.ExecuteAsync(singleReversed, SliderActionMode.AdjustRelative, 0.0, true, false, CancellationToken.None).GetAwaiter().GetResult();
                check(zeroRel.Success && ptr40.Clicks.Count == 0 && ptr40.Moves.Count == 0 && ptr40.WheelCount == 0,
                    "#40: AdjustRelative(0) must emit zero clicks, moves, and wheel events.");
                var absZero = eng40.ExecuteAsync(singleReversed, SliderActionMode.SetAbsolute, 0.0, false, false, CancellationToken.None).GetAwaiter().GetResult();
                check(absZero.Success && ptr40.Clicks.Count == 1, "#40: SetAbsolute(0) must still send click.");

                // #39: Normal End() flushes pending delta (+12 from 20 -> 32); ForceRelease() drops it (stays 20).
                var uia39 = new FakeSliderUia { Min = 0, Max = 100, Current = 20, Bounds = new Rectangle(10, 10, 200, 20) };
                var uiaSpec39 = autoSpec with { Id = "s-39", UiaWriteVerified = true, UiaWriteBroken = false };
                store.Save(uiaSpec39);
                using (var sess39 = new SliderRailSession(uia39, ptrSmall, onlyStartAnchors, () => store, () => 0, () => false))
                {
                    check(sess39.Begin(uiaSpec39, autoTimer: false), "#39: UIA session begins.");
                    sess39.PushDelta(12);
                    sess39.End();
                    check(Math.Abs(uia39.Current - 32) < 0.01, $"#39: Normal End() must flush UIA +12 to 32, got {uia39.Current}.");
                }
                uia39.Current = 20;
                using (var sess39Force = new SliderRailSession(uia39, ptrSmall, onlyStartAnchors, () => store, () => 0, () => false))
                {
                    check(sess39Force.Begin(uiaSpec39, autoTimer: false), "#39: ForceRelease session begins.");
                    sess39Force.PushDelta(12);
                    sess39Force.ForceRelease();
                    check(Math.Abs(uia39.Current - 20) < 0.01, $"#39: ForceRelease() must NOT flush pending delta, got {uia39.Current}.");
                }
                // PointerDrag normal End() flush check
                var dragSpec39 = singleReversed with { Id = "s-drag39", PreferredBackend = SliderBackendHint.PointerDrag, Uia = null };
                var dragPtr39 = new FakeSliderPointer { Hwnd = (IntPtr)10, WindowBounds = new Rectangle(0, 0, 400, 300) };
                using (var sessDrag39 = new SliderRailSession(uia39, dragPtr39, onlyStartAnchors, () => store, () => 0, () => false))
                {
                    check(sessDrag39.Begin(dragSpec39, autoTimer: false), "#39: PointerDrag session begins.");
                    sessDrag39.PushDelta(12);
                    sessDrag39.End();
                    check(Math.Abs(sessDrag39.CurrentPercent - 62) < 0.01, $"#39: PointerDrag End() must flush +12 (50 -> 62), got {sessDrag39.CurrentPercent}.");
                    sessDrag39.ForceRelease();
                }

                // #46: Covered start point rejects Begin (mid visible at X=200, startPt covered at X=140).
                var coveredPtr46 = new FakeSliderPointer
                {
                    Hwnd = (IntPtr)10,
                    WindowBounds = new Rectangle(0, 0, 400, 300),
                    IsPointVisibleOverride = pt => pt.X >= 180
                };
                var dragSpec46 = new SliderTargetSpec(
                    Id: "s-46", Name: "Drag46", ProcessName: "", WindowClass: null,
                    Orientation: SliderOrientation.Horizontal, PreferredBackend: SliderBackendHint.PointerDrag,
                    Uia: new UiaSliderLocator("1", "S", "Slider", true, 0, 0, 200, 0),
                    VisualTrack: new VisualTrackSpec("start-tpl", null, 0, 0, 200, 0, 0.78),
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 0, 0, 200, 0),
                    HoverWake: null);
                var roUia46 = new FakeSliderUia { Min = 0, Max = 100, Current = 20, Bounds = new Rectangle(100, 90, 200, 20) };
                using (var sessStartBlocked = new SliderRailSession(roUia46, coveredPtr46, onlyStartAnchors, () => store, () => 0, () => false))
                {
                    check(!sessStartBlocked.Begin(dragSpec46, autoTimer: false) && coveredPtr46.LeftDownCount == 0,
                        "#46: Covered start point must reject Begin without calling LeftDown.");
                }
                var ptrMove46 = new FakeSliderPointer { Hwnd = (IntPtr)10, WindowBounds = new Rectangle(0, 0, 400, 300) };
                using (var sessMove46 = new SliderRailSession(roUia46, ptrMove46, onlyStartAnchors, () => store, () => 0, () => false))
                {
                    check(sessMove46.Begin(dragSpec46, autoTimer: false) && ptrMove46.LeftDownCount == 1, "#46: Drag starts when visible.");
                    ptrMove46.WindowBounds = new Rectangle(50, 20, 400, 300); // window moved
                    sessMove46.Tick();
                    check(!sessMove46.IsPointerDown && ptrMove46.LeftUpCount == 1, "#46: Window move during drag must release LeftUp safely.");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });

        addCase("phase1_slider_rail_foreground_grace_and_immediate_alt_tab_release", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-p1-slider-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new SliderTargetStore(Path.Combine(dir, "sliders.json"));
                var spec = store.Save(new SliderTargetSpec(
                    Id: "cubuk-p1-grace",
                    Name: "Grace Bar",
                    ProcessName: "DemoApp",
                    WindowClass: null,
                    Orientation: SliderOrientation.Horizontal,
                    PreferredBackend: SliderBackendHint.PointerDrag,
                    Uia: new UiaSliderLocator("bar", "Bar", "Slider", false, 0, 0, 0, 0, ThumbInsetDip: 0),
                    VisualTrack: null,
                    EdgeFallback: new EdgeDockedFallback(AnchorEdge.BottomLeft, 0, 0, 100, 0),
                    HoverWake: null,
                    UiaWriteBroken: true));
                var uia = new FakeSliderUia { Min = 0, Max = 100, Current = 50, Bounds = new Rectangle(100, 100, 200, 10) };

                // Scenario 1: background window gets 200ms foreground grace, then releases safely if still unfocused.
                long now = 1000;
                IntPtr fg = (IntPtr)999;
                var ptr1 = new FakeSliderPointer
                {
                    Hwnd = (IntPtr)22,
                    WindowBounds = new Rectangle(0, 0, 500, 300),
                    PointVisible = true,
                    ForegroundOverride = () => fg
                };
                using (var sess1 = new SliderRailSession(uia, ptr1, new FakeSliderAnchors(), () => store, () => now, () => false))
                {
                    check(sess1.Begin(spec, autoTimer: false), "Scenario 1: session must start");
                    now += 16;
                    sess1.Tick();
                    check(sess1.IsPointerDown && ptr1.LeftUpCount == 0, "Scenario 1: must stay active at 16ms during foreground grace");
                    now += 130;
                    sess1.Tick();
                    check(sess1.IsPointerDown && ptr1.LeftUpCount == 0, "Scenario 1: must stay active at 146ms during foreground grace");
                    now += 70; // 216ms >= 200ms
                    sess1.Tick();
                    check(sess1.Phase == SliderRailPhase.Idle && !sess1.IsPointerDown && ptr1.LeftUpCount == 1,
                        "Scenario 1: must release safely once foreground grace expires");
                }

                // Scenario 2: once target gains foreground, switching away releases immediately.
                now = 2000;
                fg = (IntPtr)999;
                var ptr2 = new FakeSliderPointer
                {
                    Hwnd = (IntPtr)22,
                    WindowBounds = new Rectangle(0, 0, 500, 300),
                    PointVisible = true,
                    ForegroundOverride = () => fg
                };
                using (var sess2 = new SliderRailSession(uia, ptr2, new FakeSliderAnchors(), () => store, () => now, () => false))
                {
                    check(sess2.Begin(spec, autoTimer: false), "Scenario 2: session must start");
                    now += 30;
                    fg = (IntPtr)22;
                    sess2.Tick();
                    check(sess2.IsPointerDown && ptr2.LeftUpCount == 0, "Scenario 2: must stay active when target acquires foreground");
                    now += 16;
                    fg = (IntPtr)888;
                    sess2.Tick();
                    check(sess2.Phase == SliderRailPhase.Idle && !sess2.IsPointerDown && ptr2.LeftUpCount == 1,
                        "Scenario 2: must release immediately on Alt+Tab after target was foreground");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
    }

    private sealed class FakeSliderUia : ISliderUiaBridge
    {
        public double Min { get; set; }
        public double Max { get; set; } = 100;
        public double Current { get; set; } = 50;
        public bool SwallowWrites { get; set; }
        public Rectangle Bounds { get; set; }

        public bool TryReadRange(SliderTargetSpec spec, IntPtr hwnd, out double min, out double max, out double current, out Rectangle bounds)
        {
            min = Min; max = Max; current = Current; bounds = Bounds;
            return true;
        }

        public bool TryWriteRange(SliderTargetSpec spec, IntPtr hwnd, double value)
        {
            if (!SwallowWrites) Current = Math.Clamp(value, Min, Max);
            return true;
        }

        public bool TryGetBounds(SliderTargetSpec spec, IntPtr hwnd, out Rectangle bounds)
        {
            bounds = Bounds;
            return Bounds.Width >= 8;
        }
    }

    private sealed class FakeSliderPointer : ISliderPointerBridge
    {
        public IntPtr Hwnd { get; set; }
        public Rectangle WindowBounds { get; set; }
        public bool PointVisible { get; set; } = true;
        public Point CursorPos { get; set; } = new(10, 10);
        public List<Point> Moves { get; } = new();
        public List<Point> Clicks { get; } = new();
        public int LeftDownCount { get; private set; }
        public int LeftUpCount { get; private set; }
        public int WheelCount { get; private set; }
        public Func<Point, bool>? IsPointVisibleOverride { get; set; }
        public Func<string, IntPtr>? FindWindowOverride { get; set; }
        public Func<IntPtr>? ForegroundOverride { get; set; }

        public Point GetCursor() => CursorPos;
        public void Move(Point pt, Rectangle desktop) { CursorPos = pt; Moves.Add(pt); }
        public void LeftDown() => LeftDownCount++;
        public void LeftUp() => LeftUpCount++;
        public void Click(Point pt, Rectangle desktop) { CursorPos = pt; Clicks.Add(pt); }
        public void Wheel(Point pt, Rectangle desktop, bool horizontal, int delta) { CursorPos = pt; WheelCount++; }
        public Rectangle GetVirtualDesktop() => new(0, 0, 1920, 1080);
        public bool GetWindowBounds(IntPtr hwnd, out Rectangle bounds) { bounds = WindowBounds; return true; }
        public double GetWindowDpiScale(IntPtr hwnd) => 1.0;
        public bool IsPointOnWindow(Point pt, IntPtr hwnd) => IsPointVisibleOverride != null ? IsPointVisibleOverride(pt) : PointVisible;
        public IntPtr GetForegroundWindow() => ForegroundOverride != null ? ForegroundOverride() : Hwnd;
        public IntPtr FindWindowForProcess(string processName) => FindWindowOverride != null ? FindWindowOverride(processName) : Hwnd;
    }

    private sealed class FakeSliderAnchors : ISliderAnchorFinder
    {
        public Dictionary<string, Point> Map { get; } = new(StringComparer.Ordinal);
        public bool TryFindTemplateCenter(string templateId, IntPtr hwnd, double minScore, out Point screenCenter)
        {
            if (Map.TryGetValue(templateId, out screenCenter))
                return true;
            screenCenter = Point.Empty;
            return false;
        }
    }
}
