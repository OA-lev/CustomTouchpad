using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace CustomTouchpad;

/// <summary>Isolated verification suite for the image template store and SIMD/pyramid matcher (--image-self-test).</summary>
internal static class ImageTemplateVerification
{
    public static int Run()
    {
        var results = RunCases(writeStdout: true);
        int failed = results.Count(r => !r.Passed);
        Console.WriteLine($"{results.Count - failed}/{results.Count} image tests passed.");
        return failed == 0 ? 0 : 1;
    }

    public static void RunEmbedded()
    {
        var results = RunCases(writeStdout: false);
        var firstFail = results.FirstOrDefault(r => !r.Passed);
        if (firstFail.Name != null)
            throw new InvalidOperationException($"{firstFail.Name}: {firstFail.Error}");
    }

    private static List<(string Name, bool Passed, string Error)> RunCases(bool writeStdout)
    {
        var list = new List<(string Name, bool Passed, string Error)>();
        void Case(string name, Action action)
        {
            try
            {
                action();
                list.Add((name, true, ""));
                if (writeStdout)
                    Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                list.Add((name, false, ex.Message));
                if (writeStdout)
                    Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        Case("g1_store_roundtrip_censored_never_writes_context_png", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(320, 200, Color.FromArgb(255, 24, 28, 36));
            DrawButton(win, new Rectangle(200, 20, 80, 32), Color.FromArgb(255, 35, 134, 54), seed: 11);

            var censored = store.CreateFromCapture(win, new Rectangle(200, 20, 80, 32), "Onayla (Gizli)", censored: true, appHint: "DemoApp");
            string tplDir = Path.Combine(temp.Path, censored.Id);
            Check(File.Exists(Path.Combine(tplDir, "template.json")), "template.json olusturulmali");
            Check(File.Exists(Path.Combine(tplDir, "button.png")), "button.png olusturulmali");
            Check(File.Exists(Path.Combine(tplDir, "preview.png")), "preview.png olusturulmali");
            Check(!File.Exists(Path.Combine(tplDir, "context.png")) && censored.Context.ContextPngFile == null,
                "sansurlu sablonda ham context.png kesinlikle diske yazilmamali");
            Check(censored.Context.StructuralEdgeHash8x8 != 0, "yapisal kenar ozeti uretilmeli");

            // Corrupt folder must not crash List()
            string brokenDir = Path.Combine(temp.Path, "tpl_corrupt_dir");
            Directory.CreateDirectory(brokenDir);
            File.WriteAllText(Path.Combine(brokenDir, "template.json"), "{ invalid json");

            var uncensored = store.CreateFromCapture(win, new Rectangle(200, 20, 80, 32), "Onayla (Acik)", censored: false);
            Check(File.Exists(Path.Combine(temp.Path, uncensored.Id, "context.png")) && uncensored.Context.ContextPngFile == "context.png",
                "sansursuz sablonda context.png saklanmali");

            var items = store.List();
            Check(items.Count == 2 && store.Get(censored.Id)?.Name == "Onayla (Gizli)", "List/Get gecerli sablonlari donmeli");
            Check(store.ReadPreviewPng(censored.Id)?.Length > 64, "preview PNG byte dizisi okunmali");
            Check(store.LoadButtonFrame(censored.Id).Width == 80, "button PNG geri yuklenmeli");

            Check(store.Delete(uncensored.Id) && store.Get(uncensored.Id) == null, "Delete sablonu silmeli");
        });

        Case("g1_matcher_shift_and_window_resize_anchor_and_ratio", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            // 800x600 window: button anchored 20 px from right, 24 px from top (x=700, y=24, w=80, h=28)
            var capWin = MakeCanvas(800, 600, Color.FromArgb(255, 22, 26, 34));
            DrawButton(capWin, new Rectangle(700, 24, 80, 28), Color.FromArgb(255, 50, 120, 210), seed: 23);
            var tpl = store.CreateFromCapture(capWin, new Rectangle(700, 24, 80, 28), "SagUstKaydet");
            var btn = store.LoadButtonFrame(tpl.Id);

            // Resized 1280x900 window: button stays anchored 20 px from right, 24 px from top (x=1180, y=24)
            var resizedWin = MakeCanvas(1280, 900, Color.FromArgb(255, 22, 26, 34));
            DrawButton(resizedWin, new Rectangle(1180, 24, 80, 28), Color.FromArgb(255, 50, 120, 210), seed: 23);
            var resAnchor = matcher.Find(resizedWin, tpl, btn);
            Check(resAnchor.Found && resAnchor.Stage == MatchStage.NearestEdgeAnchor,
                $"yeniden boyutlanmis pencerede en yakin kenar ankraji bulmali (stage={resAnchor.Stage}, reason={resAnchor.Reason})");
            Check(resAnchor.Match!.LocalBounds == new Rectangle(1180, 24, 80, 28), "ankraj konumu birebir tutmali");

            // Proportional position: button centered in 800x600 is found proportionally in 1000x750
            var capMid = MakeCanvas(800, 600, Color.FromArgb(255, 28, 30, 38));
            DrawButton(capMid, new Rectangle(360, 280, 80, 28), Color.FromArgb(255, 90, 140, 200), seed: 41);
            var midTpl = store.CreateFromCapture(capMid, new Rectangle(360, 280, 80, 28), "OrtaButon");
            var midBtn = store.LoadButtonFrame(midTpl.Id);

            var scaledMid = MakeCanvas(1000, 750, Color.FromArgb(255, 28, 30, 38));
            DrawButton(scaledMid, new Rectangle(452, 352, 80, 28), Color.FromArgb(255, 90, 140, 200), seed: 41);
            var resRatio = matcher.Find(scaledMid, midTpl, midBtn);
            Check(resRatio.Found && resRatio.Stage == MatchStage.WindowRatio,
                $"oransal kaymada WindowRatio asamasinda bulunmali (stage={resRatio.Stage}, reason={resRatio.Reason})");
        });

        Case("g1_matcher_duplicate_buttons_disambiguation_modes", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            var win = MakeCanvas(800, 600, Color.FromArgb(255, 24, 24, 30));
            var topRight = new Rectangle(680, 30, 64, 28);
            var bottomLeft = new Rectangle(40, 420, 64, 28);
            DrawButton(win, topRight, Color.FromArgb(255, 45, 135, 215), seed: 77);
            DrawButton(win, bottomLeft, Color.FromArgb(255, 45, 135, 215), seed: 77);

            var baseTpl = store.CreateFromCapture(win, topRight, "KopyaButon");
            var btn = store.LoadButtonFrame(baseTpl.Id);

            var rNearest = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.NearestToAnchor } }, btn);
            Check(rNearest.Found && rNearest.Match!.LocalBounds == topRight, "NearestToAnchor kayitli sag-ust butonu secmeli");

            var rFail = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.FailOnAmbiguous } }, btn);
            Check(!rFail.Found && rFail.Reason.Contains("FailOnAmbiguous"), "FailOnAmbiguous duplicate durumunda durmali");

            var rTop = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.TopMost } }, btn);
            Check(rTop.Found && rTop.Match!.LocalBounds == topRight, "TopMost ustteki butonu secmeli");

            var rBottom = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.BottomMost } }, btn);
            Check(rBottom.Found && rBottom.Match!.LocalBounds == bottomLeft, "BottomMost alttaki butonu secmeli");

            var rLeft = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.LeftMost } }, btn);
            Check(rLeft.Found && rLeft.Match!.LocalBounds == bottomLeft, "LeftMost soldaki butonu secmeli");

            var rRight = matcher.Find(win, baseTpl with { Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.RightMost } }, btn);
            Check(rRight.Found && rRight.Match!.LocalBounds == topRight, "RightMost sagdaki butonu secmeli");

            var rQuad = matcher.Find(win, baseTpl with
            {
                SearchScope = new SearchScopePolicy { Mode = SearchScopeMode.Quadrant, Quadrant = "BottomLeft" },
                Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.FailOnAmbiguous }
            }, btn);
            Check(rQuad.Found && rQuad.Match!.LocalBounds == bottomLeft, "Quadrant kapsam kisiti tek adayi birakip bulmali");
        });

        Case("g1_matcher_color_gate_separates_red_and_green_buttons", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            // Two identical buttons with equal luma (~118.6 vs ~118.2) but opposite Cb/Cr chroma
            var greenColor = Color.FromArgb(255, 40, 170, 60);
            var redColor = Color.FromArgb(255, 235, 70, 60);

            var cap = MakeCanvas(400, 240, Color.FromArgb(255, 25, 25, 30));
            DrawButton(cap, new Rectangle(60, 80, 80, 32), greenColor, seed: 55);
            var greenTpl = store.CreateFromCapture(cap, new Rectangle(60, 80, 80, 32), "YesilOnayla");
            var btn = store.LoadButtonFrame(greenTpl.Id);

            // Scene containing only the red button
            var redOnly = MakeCanvas(400, 240, Color.FromArgb(255, 25, 25, 30));
            DrawButton(redOnly, new Rectangle(60, 80, 80, 32), redColor, seed: 55);

            var blocked = matcher.Find(redOnly, greenTpl with { Matching = new MatchingPolicy { EnableColorGate = true } }, btn);
            Check(!blocked.Found && blocked.Reason.Contains("Renk kapısı"), $"ColorGate kirmiziyi reddetmeli (reason={blocked.Reason})");

            var allowedWithoutGate = matcher.Find(redOnly, greenTpl with { Matching = new MatchingPolicy { EnableColorGate = false } }, btn);
            Check(allowedWithoutGate.Found, "ColorGate kapatildiginda luma NCC eslesebilmeli");

            // With both buttons present, ColorGate must pick only the green one
            var both = MakeCanvas(400, 240, Color.FromArgb(255, 25, 25, 30));
            DrawButton(both, new Rectangle(60, 80, 80, 32), redColor, seed: 55);
            DrawButton(both, new Rectangle(240, 80, 80, 32), greenColor, seed: 55);
            var pickedGreen = matcher.Find(both, greenTpl with
            {
                Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.FailOnAmbiguous },
                Matching = new MatchingPolicy { EnableColorGate = true }
            }, btn);
            Check(pickedGreen.Found && pickedGreen.Match!.LocalBounds.X == 240, "ColorGate kirmiziyi eleyip yalnizca yesili secmeli");
        });

        Case("g1_matcher_flat_template_rejected", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            var flatWin = MakeCanvas(200, 120, Color.FromArgb(255, 60, 60, 65));
            var flatTpl = store.CreateFromCapture(flatWin, new Rectangle(40, 40, 48, 24), "DuzAlan");
            var flatBtn = store.LoadButtonFrame(flatTpl.Id);

            var res = matcher.Find(flatWin, flatTpl, flatBtn);
            Check(!res.Found && res.Reason.Contains("StdDev"), $"duz sablon reddedilmeli (reason={res.Reason})");
        });

        Case("g1_matcher_cleartype_and_theme_invariant", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            var dark = MakeCanvas(320, 180, Color.FromArgb(255, 24, 24, 28));
            DrawMonoIconButton(dark, new Rectangle(100, 60, 48, 28), fg: Color.FromArgb(255, 235, 235, 240), bg: Color.FromArgb(255, 42, 46, 56));
            var darkTpl = store.CreateFromCapture(dark, new Rectangle(100, 60, 48, 28), "TemaButon");
            var btn = store.LoadButtonFrame(darkTpl.Id);

            // Inverted light theme
            var light = MakeCanvas(320, 180, Color.FromArgb(255, 240, 242, 246));
            DrawMonoIconButton(light, new Rectangle(100, 60, 48, 28), fg: Color.FromArgb(255, 20, 22, 26), bg: Color.FromArgb(255, 213, 209, 199));

            var normal = matcher.Find(light, darkTpl with { Matching = new MatchingPolicy { ThemeInvariant = false, EnableColorGate = false } }, btn);
            Check(!normal.Found, "ters temada ThemeInvariant=false iken pozitif NCC reddedilmeli");

            var inv = matcher.Find(light, darkTpl with { Matching = new MatchingPolicy { ThemeInvariant = true, EnableColorGate = false } }, btn);
            Check(inv.Found && inv.BestScore >= 0.86, $"ThemeInvariant=true iken ters tema eslesmeli (score={inv.BestScore:F3})");

            // ClearType 1 px horizontal sub-pixel shift
            var shifted = MakeCanvas(320, 180, Color.FromArgb(255, 24, 24, 28));
            DrawMonoIconButton(shifted, new Rectangle(100, 60, 48, 28), fg: Color.FromArgb(255, 235, 235, 240), bg: Color.FromArgb(255, 42, 46, 56), subpixelShift: true);
            var ct = matcher.Find(shifted, darkTpl with { Matching = new MatchingPolicy { EnableClearTypeFilter = true, EnableColorGate = false, MinScore = 0.80 } }, btn);
            Check(ct.Found, $"ClearType 1D filtre alt-piksel sacaklanmasinda eslesmeli (reason={ct.Reason}, score={ct.BestScore:F3})");
        });

        Case("g1_matcher_1080p_latency_budget", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var matcher = new ImageTemplateMatcher();

            var frame1080 = MakeTextured1080pCanvas();
            var anchorRect = new Rectangle(1720, 980, 96, 32);
            DrawButton(frame1080, anchorRect, Color.FromArgb(255, 38, 128, 210), seed: 99);
            var tpl = store.CreateFromCapture(frame1080, anchorRect, "FullHdButon");
            var btn = store.LoadButtonFrame(tpl.Id);

            _ = matcher.Find(frame1080, tpl, btn, anchorRect.Location);

            // Fast path (LastKnown / NearestEdgeAnchor)
            var fast = matcher.Find(frame1080, tpl, btn, anchorRect.Location);
            Check(fast.Found && fast.Stage is MatchStage.LastKnown or MatchStage.NearestEdgeAnchor, "1080p hizli yol bulunmali");
            Check(fast.ElapsedMs < 15.0, $"1080p hizli yol suresi butceyi asti: {fast.ElapsedMs:F2} ms");

            // Full-screen pyramid scan when button moves to an unexpected location
            var moved1080 = MakeTextured1080pCanvas();
            var unexpectedRect = new Rectangle(317, 742, 96, 32);
            DrawButton(moved1080, unexpectedRect, Color.FromArgb(255, 38, 128, 210), seed: 99);
            _ = matcher.Find(moved1080, tpl, btn);
            var fullScan = matcher.Find(moved1080, tpl, btn);
            Check(fullScan.Found && fullScan.Stage == MatchStage.PyramidCoarseToFine && fullScan.Match!.LocalBounds == unexpectedRect,
                $"1080p tam piramit taramasi uzak hedefi bulmali (stage={fullScan.Stage}, reason={fullScan.Reason})");
            Check(fullScan.ElapsedMs < 60.0, $"1080p tam ekran piramit taramasi 60 ms butcesini asti: {fullScan.ElapsedMs:F2} ms");

            if (writeStdout)
                Console.WriteLine($"  [Perf 1080p] Fast={fast.ElapsedMs:F2} ms | FullPyramid={fullScan.ElapsedMs:F2} ms");
        });

        Case("g2_image_click_requires_two_stable_frames_and_clicks_target", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var seedWin = MakeCanvas(400, 260, Color.FromArgb(255, 24, 24, 30), origin: new Point(-1920, 0));
            DrawButton(seedWin, new Rectangle(100, 100, 64, 28), Color.FromArgb(255, 50, 130, 220), seed: 19);
            var tpl = store.CreateFromCapture(seedWin, new Rectangle(100, 100, 64, 28), "StabilButon");

            // Frame 1: (100, 100)
            var frame1 = seedWin;
            // Frame 2: (160, 100) - sudden jump, unstable on a single frame
            var frame2 = MakeCanvas(400, 260, Color.FromArgb(255, 24, 24, 30), origin: new Point(-1920, 0));
            DrawButton(frame2, new Rectangle(160, 100, 64, 28), Color.FromArgb(255, 50, 130, 220), seed: 19);
            // Frame 3: (161, 100) - within <= 2 px of previous frame, 2-frame stable
            var frame3 = MakeCanvas(400, 260, Color.FromArgb(255, 24, 24, 30), origin: new Point(-1920, 0));
            DrawButton(frame3, new Rectangle(161, 100, 64, 28), Color.FromArgb(255, 50, 130, 220), seed: 19);

            var fakeCap = new SequenceCaptureProvider(frame1, frame2, frame3);
            var fakeInput = new FakePointerInput();
            var engine = new ImageMacroEngine(
                fakeCap,
                () => store,
                fakeInput,
                getForegroundWindow: () => (IntPtr)1234,
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(-1920, 0, 3840, 1080));

            var res = engine.ClickImageAsync(tpl.Id, "Çift", 3000, CancellationToken.None).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified && fakeCap.CaptureCalls == 3,
                $"2 ardisik kararli karede 3. yakalamada tiklamali (calls={fakeCap.CaptureCalls}, status={res.Status}, msg={res.Message})");
            Check(fakeInput.Clicks.Count == 1 && fakeInput.Clicks[0].ClickType == "Çift", "tek cift-tiklama kaydedilmeli");
            var clicked = fakeInput.Clicks[0].ScreenPoint;
            Check(clicked.X >= -1920 + 161 && clicked.X < -1920 + 161 + 64 && clicked.Y >= 100 && clicked.Y < 128,
                $"negatif monitor tiklama konumu son kararli buton icinde olmali (gelen={clicked})");
        });

        Case("g2_image_wait_appear_and_disappear", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var empty = MakeCanvas(320, 200, Color.FromArgb(255, 22, 24, 28));
            var withBtn = MakeCanvas(320, 200, Color.FromArgb(255, 22, 24, 28));
            DrawButton(withBtn, new Rectangle(120, 80, 64, 28), Color.FromArgb(255, 45, 145, 90), seed: 31);
            var tpl = store.CreateFromCapture(withBtn, new Rectangle(120, 80, 64, 28), "BekleButon");

            var fakeCapAppear = new SequenceCaptureProvider(empty, empty, withBtn, withBtn);
            var engineAppear = new ImageMacroEngine(
                fakeCapAppear,
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => (IntPtr)1,
                delayAsync: (_, _) => Task.CompletedTask);
            var providerAppear = new ImageMacroProvider(() => engineAppear);
            var rAppear = providerAppear.ExecuteAsync(
                new SystemCommandCall("image.wait", new() { ["templateId"] = tpl.Id, ["mode"] = "Görünene kadar", ["timeoutMs"] = "3000" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(rAppear.Status == AutomationStatus.Verified && fakeCapAppear.CaptureCalls == 4,
                $"Gorunene kadar 4. karede (2 kararli) basarili olmali (calls={fakeCapAppear.CaptureCalls}, msg={rAppear.Message})");

            var fakeCapGone = new SequenceCaptureProvider(withBtn, empty, empty);
            var engineGone = new ImageMacroEngine(
                fakeCapGone,
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => (IntPtr)1,
                delayAsync: (_, _) => Task.CompletedTask);
            var providerGone = new ImageMacroProvider(() => engineGone);
            var rGone = providerGone.ExecuteAsync(
                new SystemCommandCall("image.wait", new() { ["templateId"] = tpl.Id, ["mode"] = "Kaybolana kadar", ["timeoutMs"] = "3000" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(rGone.Status == AutomationStatus.Verified && fakeCapGone.CaptureCalls == 3,
                $"Kaybolana kadar 3. karede basarili olmali (calls={fakeCapGone.CaptureCalls}, msg={rGone.Message})");
        });

        Case("g2_targetless_system_macro_and_windows_macro_with_image_visible_and_click", () =>
        {
            try { SystemCommandRegistry.Register(new ImageMacroProvider()); } catch (InvalidOperationException) { }

            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var empty = MakeCanvas(320, 200, Color.FromArgb(255, 22, 24, 28));
            var withBtn = MakeCanvas(320, 200, Color.FromArgb(255, 22, 24, 28));
            DrawButton(withBtn, new Rectangle(90, 70, 64, 28), Color.FromArgb(255, 45, 130, 215), seed: 61);
            var tpl = store.CreateFromCapture(withBtn, new Rectangle(90, 70, 64, 28), "KosulluButon");

            string ifJson = System.Text.Json.JsonSerializer.Serialize(new MacroCondition("imageVisible", "", tpl.Id));
            string clickJson = new SystemCommandCall("image.click", new() { ["templateId"] = tpl.Id, ["button"] = "Sol", ["timeoutMs"] = "2000" }).ToJson();

            var sysMacro = new AutomationMacroDefinition
            {
                Id = "sys_img_branch",
                Name = "Hedefsiz Görsel Makro",
                Target = new AutomationTarget(AutomationTechnology.System),
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new()
                {
                    new AutomationStep(WindowsStepKind.IfBegin, null, ifJson),
                    new AutomationStep(WindowsStepKind.SystemCommand, null, clickJson),
                    new AutomationStep(WindowsStepKind.Else, null),
                    new AutomationStep(WindowsStepKind.Delay, null, "1"),
                    new AutomationStep(WindowsStepKind.EndIf, null)
                }
            };
            AutomationMacroStore.Validate(sysMacro);

            var fakeInput = new FakePointerInput();
            var visibleEngine = new ImageMacroEngine(
                new SequenceCaptureProvider(withBtn),
                () => store,
                fakeInput,
                getForegroundWindow: () => (IntPtr)1,
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));

            using (ImageMacroEngine.UseForTests(visibleEngine))
            {
                var runYes = AutomationMacroRunner.ExecuteAsync(
                    new SystemAutomationDriver(), sysMacro, () => true, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
                Check(runYes.Status == AutomationStatus.Verified && fakeInput.Clicks.Count == 1,
                    $"gorunur dalda image.click calismali (status={runYes.Status}, msg={runYes.Message})");
            }

            var hiddenInput = new FakePointerInput();
            var hiddenEngine = new ImageMacroEngine(
                new SequenceCaptureProvider(empty),
                () => store,
                hiddenInput,
                getForegroundWindow: () => (IntPtr)1,
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));

            using (ImageMacroEngine.UseForTests(hiddenEngine))
            {
                var runNo = AutomationMacroRunner.ExecuteAsync(
                    new SystemAutomationDriver(), sysMacro, () => true, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
                Check(runNo.Status == AutomationStatus.Verified && hiddenInput.Clicks.Count == 0,
                    $"gorunmez dalda Else calisip tiklama atlanmali (status={runNo.Status}, clicks={hiddenInput.Clicks.Count})");
            }

            // SystemCommand(image.click) inside a targeted Windows macro
            var winInput = new FakePointerInput();
            var winEngine = new ImageMacroEngine(
                new SequenceCaptureProvider(withBtn),
                () => store,
                winInput,
                getForegroundWindow: () => (IntPtr)1,
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));
            var winDef = AutomationMapping.FromWindows(WindowsVerification.Plan());
            winDef.Steps = new() { new AutomationStep(WindowsStepKind.SystemCommand, null, clickJson) };
            using (ImageMacroEngine.UseForTests(winEngine))
            {
                var winRun = AutomationMacroRunner.ExecuteAsync(
                    new FakeWindowsDriver(), winDef, () => true, _ => { }, CancellationToken.None, winDef.Target.Windows).GetAwaiter().GetResult();
                Check(winRun.Status == AutomationStatus.Verified && winInput.Clicks.Count == 1,
                    $"Windows makrosu icindeki image.click adimi da calismali (status={winRun.Status}, msg={winRun.Message})");
            }
        });

        Case("g2_freeze_capture_overlay_selection_and_censor_state", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(360, 220, Color.FromArgb(255, 25, 28, 36));
            DrawButton(win, new Rectangle(140, 80, 72, 28), Color.FromArgb(255, 40, 145, 220), seed: 88);

            using var overlay = new FreezeCaptureOverlayForm(win, "TestOnayla");
            Check(!overlay.TryConfirmSelection(new Rectangle(10, 10, 2, 2), "Kucuk", false, out string err) && err.Contains("4×4"),
                "4x4 altindaki secim reddedilmeli");
            Check(overlay.TryConfirmSelection(new Rectangle(140, 80, 72, 28), "TestOnayla", censored: true, out string okErr) && string.IsNullOrEmpty(okErr),
                "gecerli secim onaylanmali");
            Check(overlay.Result != null && overlay.Result.Censored && overlay.Result.LocalButtonRect == new Rectangle(140, 80, 72, 28),
                "overlay sonucu sansur bayragini ve kutuyu tasimali");

            var saved = store.CreateFromCapture(overlay.Result!.Frame, overlay.Result.LocalButtonRect, overlay.Result.Name, overlay.Result.Censored);
            Check(saved.Context.Censored && !File.Exists(Path.Combine(temp.Path, saved.Id, "context.png")),
                "overlay sansurlu kayitta context.png olusturulmamali");

            // Custom click-point offset calculation + persistence (e.g. wide anchor clicking right-edge dropdown arrow)
            var anchor = new Rectangle(100, 50, 101, 41);
            var center = FreezeCaptureOverlayForm.ComputeClickOffsetRatio(anchor, new Point(150, 70));
            Check(Math.Abs(center.X - 0.5f) < 0.001f && Math.Abs(center.Y - 0.5f) < 0.001f, "click offset center mismatch");
            var rightArrow = FreezeCaptureOverlayForm.ComputeClickOffsetRatio(anchor, new Point(195, 70));
            Check(Math.Abs(rightArrow.X - 0.95f) < 0.001f && Math.Abs(rightArrow.Y - 0.5f) < 0.001f, "click offset right-edge mismatch");
            var clamped = FreezeCaptureOverlayForm.ComputeClickOffsetRatio(anchor, new Point(500, -10));
            Check(clamped.X == 1f && clamped.Y == 0f, "click offset clamping failed");

            var updated = store.UpdateClickOffset(saved.Id, rightArrow.X, rightArrow.Y);
            var reloaded = store.Get(saved.Id)!;
            Check(Math.Abs(reloaded.Geometry.ClickOffsetRatioX - 0.95) < 0.001 && Math.Abs(reloaded.Geometry.ClickOffsetRatioY - 0.5) < 0.001,
                "UpdateClickOffset did not persist");
            var targetPt = updated.Geometry.ComputeClickPoint(anchor);
            Check(targetPt == new Point(195, 70), $"ComputeClickPoint mismatch: got {targetPt}");
        });

        Case("g1_replace_from_capture_and_virtual_desktop_fallback", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);

            var win1 = MakeCanvas(400, 260, Color.FromArgb(255, 24, 28, 36));
            DrawButton(win1, new Rectangle(100, 60, 72, 28), Color.FromArgb(255, 45, 130, 220), seed: 19);
            var original = store.CreateFromCapture(
                win1,
                new Rectangle(100, 60, 72, 28),
                "IlkHedef",
                censored: false,
                appHint: "notepad",
                matching: new MatchingPolicy { MinScore = 0.91 },
                searchScope: new SearchScopePolicy { Mode = SearchScopeMode.ActiveWindow },
                disambiguation: new DisambiguationPolicy { Mode = DisambiguationMode.HighestScore });

            var win2 = MakeCanvas(400, 260, Color.FromArgb(255, 28, 30, 38));
            DrawButton(win2, new Rectangle(140, 100, 96, 32), Color.FromArgb(255, 50, 165, 110), seed: 55);
            var replaced = store.ReplaceFromCapture(
                original.Id,
                win2,
                new Rectangle(140, 100, 96, 32),
                nameOverride: null,
                censoredOverride: true,
                appHintOverride: "chrome");

            Check(replaced.Id == original.Id, "ReplaceFromCapture ayni kimligi korumali");
            Check(replaced.Name == "IlkHedef", "bos nameOverride mevcut adi korumali");
            Check(replaced.AppHint == "chrome", "appHintOverride guncellenmeli");
            Check(replaced.Matching.MinScore == 0.91, "Matching politikasi korunmali");
            Check(replaced.SearchScope.Mode == SearchScopeMode.ActiveWindow, "SearchScope korunmali");
            Check(replaced.Disambiguation.Mode == DisambiguationMode.HighestScore, "Disambiguation korunmali");
            Check(replaced.Geometry.ButtonWidth == 96 && replaced.Geometry.ButtonHeight == 32, "Geometri guncellenmeli");
            Check(replaced.Context.Censored && !File.Exists(Path.Combine(temp.Path, replaced.Id, "context.png")),
                "sansurlu guncellemede eski context.png silinmeli");
            Check(store.LoadButtonFrame(replaced.Id).Width == 96, "button.png yeni boyuta guncellenmeli");

            var emptyWin = MakeCanvas(400, 260, Color.FromArgb(255, 18, 20, 24));
            var capture = new WindowVsDesktopCaptureProvider(emptyWin, win2);
            var engine = new ImageMacroEngine(capture, () => store, new FakePointerInput(), getForegroundWindow: () => new IntPtr(1));
            var miss = engine.FindOnce(replaced.Id, fallbackToVirtualDesktop: false);
            Check(!miss.Found, "yedek tarama kapaliyken bos pencerede bulunmamali");
            var hit = engine.FindOnce(replaced.Id, fallbackToVirtualDesktop: true);
            Check(hit.Found && hit.Match != null && hit.Match.LocalBounds == new Rectangle(140, 100, 96, 32),
                "fallbackToVirtualDesktop acikken masaustu karesinden bulunmali");
        });

        Case("faz1b_mouse_hover_region_center_and_visual_match", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(320, 200, Color.FromArgb(255, 22, 26, 34));
            var btnRect = new Rectangle(120, 60, 80, 40);
            DrawButton(win, btnRect, Color.FromArgb(255, 40, 120, 200), seed: 19);
            var tpl = store.CreateFromCapture(win, btnRect, "Video Alanı", censored: false);

            var blankWin = MakeCanvas(320, 200, Color.FromArgb(255, 10, 10, 10));
            var pointer1 = new FakePointerInput();
            var engine1 = new ImageMacroEngine(
                new SequenceCaptureProvider(blankWin),
                () => store,
                pointer1,
                getForegroundWindow: () => new IntPtr(101),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));

            var provider1 = new ImageMacroProvider(() => engine1);
            var rCenter = provider1.ExecuteAsync(
                new SystemCommandCall("mouse.hover", new()
                {
                    ["templateId"] = tpl.Id,
                    ["mode"] = "Hedef konumu (bölge merkezi)",
                    ["restoreCursor"] = "Evet"
                }),
                CancellationToken.None).GetAwaiter().GetResult();

            Check(rCenter.Status == AutomationStatus.Verified && pointer1.Hovers.Count == 1, $"region hover failed: {rCenter.Message}");
            Check(pointer1.Hovers[0].ScreenPoint == new Point(160, 80) && pointer1.Hovers[0].JigglePx == 5 && pointer1.Hovers[0].RestoreCursor,
                $"region hover coords/flags wrong: {pointer1.Hovers[0]}");

            var pointer2 = new FakePointerInput();
            var engine2 = new ImageMacroEngine(
                new SequenceCaptureProvider(win),
                () => store,
                pointer2,
                getForegroundWindow: () => new IntPtr(101),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));
            var provider2 = new ImageMacroProvider(() => engine2);
            var rVisual = provider2.ExecuteAsync(
                new SystemCommandCall("mouse.hover", new()
                {
                    ["templateId"] = tpl.Id,
                    ["mode"] = "Görseli bul ve üzerine gel",
                    ["timeoutMs"] = "2000"
                }),
                CancellationToken.None).GetAwaiter().GetResult();

            Check(rVisual.Status == AutomationStatus.Verified && pointer2.Hovers.Count == 1 && !pointer2.Hovers[0].RestoreCursor,
                $"visual hover failed: {rVisual.Message}");
        });

        Case("faz1c_image_wait_adaptive_polling_and_long_timeout_expr", () =>
        {
            Check(ImageMacroEngine.ComputeAdaptivePollDelayMs(0, 5000) == 60, "short timeout stays 60ms");
            Check(ImageMacroEngine.ComputeAdaptivePollDelayMs(500, 120_000) == 100, "long burst 100ms");
            Check(ImageMacroEngine.ComputeAdaptivePollDelayMs(5_000, 120_000) == 350, "long active 350ms");
            Check(ImageMacroEngine.ComputeAdaptivePollDelayMs(60_000, 300_000) == 750, "long wait 750ms");
            Check(ImageMacroEngine.ComputeAdaptivePollDelayMs(240_000, 600_000) == 1200, "deep watch 1200ms");

            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(240, 160, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(60, 40, 70, 28);
            DrawButton(win, btnRect, Color.FromArgb(255, 45, 145, 80), seed: 23);
            var tpl = store.CreateFromCapture(win, btnRect, "Sonraki", censored: false);

            var delays = new List<int>();
            var engine = new ImageMacroEngine(
                new SequenceCaptureProvider(win, win),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(102),
                delayAsync: (ms, _) => { delays.Add(ms); return Task.CompletedTask; });
            var provider = new ImageMacroProvider(() => engine);
            var r = provider.ExecuteAsync(
                new SystemCommandCall("image.wait", new() { ["templateId"] = tpl.Id, ["mode"] = "Görünene kadar", ["timeoutMs"] = "s:120" }),
                CancellationToken.None).GetAwaiter().GetResult();

            Check(r.Status == AutomationStatus.Verified && delays.Count >= 1 && delays[0] == 100,
                $"expected adaptive 100ms delay for s:120 timeout (status={r.Status}, delays={string.Join(",", delays)})");

            var bad = provider.ExecuteAsync(
                new SystemCommandCall("image.wait", new() { ["templateId"] = tpl.Id, ["mode"] = "Görünene kadar", ["timeoutMs"] = "s:-5" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(bad.Status == AutomationStatus.Unsupported, $"negative timeout expression must be rejected: {bad.Status}");
        });

        Case("faz1c_image_wait_gone_ignores_obstructed_window", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(240, 160, Color.FromArgb(255, 20, 24, 30));
            var gone = MakeCanvas(240, 160, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(60, 40, 70, 28);
            DrawButton(win, btnRect, Color.FromArgb(255, 190, 75, 45), seed: 29);
            var tpl = store.CreateFromCapture(win, btnRect, "Yükleniyor", censored: false);

            int polls = 0;
            bool obstructed = true;
            var cap = new SequenceCaptureProvider(gone, gone, gone);
            var engine = new ImageMacroEngine(
                cap,
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(103),
                delayAsync: (_, _) =>
                {
                    polls++;
                    if (polls >= 3) obstructed = false;
                    return Task.CompletedTask;
                },
                isWindowObstructed: _ => obstructed);

            var (satisfied, last) = engine.WaitForImageAsync(tpl.Id, waitUntilGone: true, timeoutMs: 4000, stableFramesRequired: 2, CancellationToken.None)
                .GetAwaiter().GetResult();

            Check(satisfied && polls >= 4 && cap.CaptureCalls == 2,
                $"obstructed frames must not trigger gone (sat={satisfied}, polls={polls}, captures={cap.CaptureCalls}, reason={last.Reason})");
        });

        Case("image_wait_timeout_parsing_accepts_flexible_units", () =>
        {
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("5000", out int ms1, out _) && ms1 == 5000, $"expected 5000, got {ms1}");
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("5000ms", out int ms2, out _) && ms2 == 5000, $"expected 5000ms->5000, got {ms2}");
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("30sn", out int ms3, out _) && ms3 == 30_000, $"expected 30sn->30000, got {ms3}");
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("10 + 5", out int ms4, out _) && ms4 == 15_000, $"expected 10+5->15000, got {ms4}");
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("s:20 + 5", out int ms5, out _) && ms5 == 25_000, $"expected s:20+5->25000, got {ms5}");
            Check(ImageMacroProvider.TryParseWaitTimeoutMs("1.5", out int ms6, out _) && ms6 == 1500, $"expected 1.5->1500, got {ms6}");
            Check(!ImageMacroProvider.TryParseWaitTimeoutMs("abc", out _, out _), "expected invalid text to fail");
        });

        Case("fazc_image_click_optional_skip_and_output", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(240, 160, Color.FromArgb(255, 20, 24, 30));
            var blank = MakeCanvas(240, 160, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(60, 40, 70, 28);
            DrawButton(win, btnRect, Color.FromArgb(255, 45, 145, 80), seed: 31);
            var tpl = store.CreateFromCapture(win, btnRect, "Cerez", censored: false);

            var engineMissing = new ImageMacroEngine(
                new SequenceCaptureProvider(blank, blank),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(201),
                delayAsync: (_, _) => Task.CompletedTask);
            var providerMissing = new ImageMacroProvider(() => engineMissing);
            var skipped = providerMissing.ExecuteAsync(
                new SystemCommandCall("image.click", new() { ["templateId"] = tpl.Id, ["button"] = "Sol", ["timeoutMs"] = "500", ["ifNotFound"] = "atla" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(skipped.Status == AutomationStatus.Verified && skipped.Value == "hayır", $"expected skipped/hayır, got {skipped.Status}/{skipped.Value}");

            var engineFound = new ImageMacroEngine(
                new SequenceCaptureProvider(win, win),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(202),
                delayAsync: (_, _) => Task.CompletedTask);
            var providerFound = new ImageMacroProvider(() => engineFound);
            var clicked = providerFound.ExecuteAsync(
                new SystemCommandCall("image.click", new() { ["templateId"] = tpl.Id, ["button"] = "Sol", ["timeoutMs"] = "1000", ["ifNotFound"] = "atla" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(clicked.Status == AutomationStatus.Verified && clicked.Value == "evet", $"expected clicked/evet, got {clicked.Status}/{clicked.Value}");
        });

        Case("scroll_motion_analyzer_detects_vertical_shift_and_ignores_corner_noise", () =>
        {
            var before = MakeCanvas(320, 240, Color.FromArgb(255, 22, 26, 34));
            var after = MakeCanvas(320, 240, Color.FromArgb(255, 22, 26, 34));
            for (int row = 0; row < 5; row++)
            {
                DrawButton(before, new Rectangle(50, 30 + row * 40, 200, 24), Color.FromArgb(255, 50, 120, 190), seed: row * 7 + 1);
                DrawButton(after, new Rectangle(50, 10 + row * 40, 200, 24), Color.FromArgb(255, 50, 120, 190), seed: row * 7 + 1);
            }
            var m = ScrollMotionAnalyzer.Measure(before, after);
            Check(m.ChangedTileRatio > 0.35 && m.EstimatedVerticalShiftPx < -10,
                $"expected upward content shift (downward scroll), got ratio={m.ChangedTileRatio:F2}, dy={m.EstimatedVerticalShiftPx}");

            var noisy = MakeCanvas(320, 240, Color.FromArgb(255, 22, 26, 34));
            for (int row = 0; row < 5; row++)
                DrawButton(noisy, new Rectangle(50, 30 + row * 40, 200, 24), Color.FromArgb(255, 50, 120, 190), seed: row * 7 + 1);
            DrawButton(noisy, new Rectangle(290, 210, 24, 24), Color.FromArgb(255, 240, 180, 60), seed: 99);
            var nm = ScrollMotionAnalyzer.Measure(before, noisy);
            Check(ScrollMotionAnalyzer.IsStagnant(nm), $"corner noise must be treated as stagnant, got ratio={nm.ChangedTileRatio:F2}, dy={nm.EstimatedVerticalShiftPx}");
        });

        Case("scroll_motion_analyzer_detects_stagnation_on_identical_frames", () =>
        {
            var f = MakeCanvas(320, 240, Color.FromArgb(255, 24, 28, 36));
            DrawButton(f, new Rectangle(60, 80, 180, 30), Color.FromArgb(255, 60, 140, 100), seed: 12);
            var m = ScrollMotionAnalyzer.Measure(f, f);
            Check(m.ChangedTileRatio == 0 && m.EstimatedVerticalShiftPx == 0 && ScrollMotionAnalyzer.IsStagnant(m) && ScrollMotionAnalyzer.IsSettled(f, f),
                $"identical frames must be settled & stagnant, got ratio={m.ChangedTileRatio}, dy={m.EstimatedVerticalShiftPx}");
        });

        Case("input_scroll_command_executes_and_validates_direction", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var pointer = new FakePointerInput();
            var engine = new ImageMacroEngine(
                new SequenceCaptureProvider(win),
                () => store,
                pointer,
                getForegroundWindow: () => new IntPtr(301),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080));
            var provider = new ImageMacroProvider(() => engine);

            var ok = provider.ExecuteAsync(
                new SystemCommandCall("input.scroll", new() { ["direction"] = "Aşağı", ["amount"] = "5", ["delayMs"] = "0" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(ok.Status == AutomationStatus.Verified && pointer.Scrolls.Sum(s => s.WheelDelta) == -600,
                $"expected -600 wheel delta for 5 down notches, got {ok.Status} / {pointer.Scrolls.Sum(s => s.WheelDelta)}");

            var bad = provider.ExecuteAsync(
                new SystemCommandCall("input.scroll", new() { ["direction"] = "Çapraz", ["amount"] = "3" }),
                CancellationToken.None).GetAwaiter().GetResult();
            Check(bad.Status == AutomationStatus.Unsupported, $"invalid direction must be rejected, got {bad.Status}");
        });

        Case("input_scroll_skips_covered_center_and_fails_when_fully_covered", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var win = MakeCanvas(1000, 1000, Color.FromArgb(255, 20, 24, 30));

            var partialPointer = new FakePointerInput();
            var partialEngine = new ImageMacroEngine(
                new SequenceCaptureProvider(win),
                () => store,
                partialPointer,
                getForegroundWindow: () => new IntPtr(302),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (pt, _) => pt.Y > 520);
            var partialRes = partialEngine.ScrollActiveWindowAsync("Aşağı", 5, 0, CancellationToken.None)
                .GetAwaiter().GetResult();
            Check(partialRes.Status == AutomationStatus.Verified && partialPointer.Scrolls.Count > 0,
                $"expected scroll to succeed at uncovered lower point, got {partialRes.Status} / {partialRes.Message}");
            Check(partialPointer.Scrolls.All(s => s.ScreenPoint.HasValue && s.ScreenPoint.Value.Y > 520),
                "scroll must target an uncovered lower point when center is covered");

            var coveredPointer = new FakePointerInput();
            var coveredEngine = new ImageMacroEngine(
                new SequenceCaptureProvider(win),
                () => store,
                coveredPointer,
                getForegroundWindow: () => new IntPtr(303),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => false);
            var coveredRes = coveredEngine.ScrollActiveWindowAsync("Aşağı", 5, 0, CancellationToken.None)
                .GetAwaiter().GetResult();
            Check(coveredRes.Status == AutomationStatus.Failed && coveredPointer.Scrolls.Count == 0,
                $"expected Failed with 0 scrolls when fully covered, got {coveredRes.Status} / {coveredPointer.Scrolls.Count}");
        });

        Case("image_click_recovery_scrolls_until_button_appears_then_clicks", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var winWithBtn = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var blank = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(90, 90, 110, 32);
            DrawButton(winWithBtn, btnRect, Color.FromArgb(255, 45, 145, 80), seed: 44);
            var tpl = store.CreateFromCapture(winWithBtn, btnRect, "Kaydet", censored: false, recordedWindowState: AppWindowState.Maximized);
            Check(store.Get(tpl.Id)?.RecordedWindowState == AppWindowState.Maximized, "RecordedWindowState should persist");

            var pointer = new FakePointerInput();
            var cap = new ScrollAwareCaptureProvider(blank, winWithBtn, threshold: 2, pointer);
            var engine = new ImageMacroEngine(
                cap,
                () => store,
                pointer,
                getForegroundWindow: () => new IntPtr(401),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                windowRecovery: (_, _) => (false, ""));
            var provider = new ImageMacroProvider(() => engine);

            var res = provider.ExecuteAsync(
                new SystemCommandCall("image.click", new()
                {
                    ["templateId"] = tpl.Id,
                    ["button"] = "Sol",
                    ["timeoutMs"] = "5000",
                    ["ifNotFound"] = "hata ver",
                    ["recovery"] = "Otomatik (büyüt + kaydır)"
                }),
                CancellationToken.None).GetAwaiter().GetResult();

            Check(res.Status == AutomationStatus.Verified && pointer.Scrolls.Count >= 2 && pointer.Clicks.Count == 1,
                $"expected scroll recovery then click (status={res.Status}, scrolls={pointer.Scrolls.Count}, clicks={pointer.Clicks.Count}, msg={res.Message})");
        });

        Case("virtual_desktop_recovery_uses_full_timeout_bug_r3_3", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var winWithBtn = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var blank = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(90, 90, 110, 32);
            DrawButton(winWithBtn, btnRect, Color.FromArgb(255, 45, 145, 80), seed: 44);
            var tpl = store.CreateFromCapture(winWithBtn, btnRect, "VdBtn", censored: false);
            store.Save(tpl with { SearchScope = new SearchScopePolicy { Mode = SearchScopeMode.VirtualDesktop } });

            var pointer = new FakePointerInput();
            var cap = new SequenceCaptureProvider(blank);
            var engine = new ImageMacroEngine(
                cap,
                () => store,
                pointer,
                getForegroundWindow: () => new IntPtr(401),
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                windowRecovery: (_, _) => (false, ""));

            var (ok, last) = engine.FindWithRecoveryAsync(tpl.Id, timeoutMs: 2500, stableFramesRequired: 1, recoveryMode: "Otomatik (büyüt + kaydır)", CancellationToken.None).GetAwaiter().GetResult();
            Check(!ok && last.Reason.Contains("2500 ms"), $"Expected full 2500 ms timeout on VirtualDesktop template, got ok={ok}, reason={last.Reason}");
        });

        Case("p0_4_click_image_enforces_occlusion_and_game_guard", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var winWithBtn = MakeCanvas(320, 240, Color.FromArgb(255, 20, 24, 30));
            var btnRect = new Rectangle(90, 90, 64, 28);
            DrawButton(winWithBtn, btnRect, Color.FromArgb(255, 45, 145, 80), seed: 55);
            var tpl = store.CreateFromCapture(winWithBtn, btnRect, "GuardBtn", censored: false);

            // Occluded window rejected
            var inputOcc = new FakePointerInput();
            var engOcc = new ImageMacroEngine(
                new SequenceCaptureProvider(winWithBtn, winWithBtn),
                () => store,
                inputOcc,
                getForegroundWindow: () => new IntPtr(501),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => false,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var resOcc = engOcc.ClickImageAsync(tpl.Id, "Sol", 1000, CancellationToken.None).GetAwaiter().GetResult();
            Check(resOcc.Status == AutomationStatus.Failed && inputOcc.Clicks.Count == 0,
                $"Örtülü pencerede tıklama Failed ve 0 click olmalı; status={resOcc.Status}, clicks={inputOcc.Clicks.Count}");

            // GameGuard rejected
            var inputGg = new FakePointerInput();
            var engGg = new ImageMacroEngine(
                new SequenceCaptureProvider(winWithBtn, winWithBtn),
                () => store,
                inputGg,
                getForegroundWindow: () => new IntPtr(501),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => true,
                gameGuardCheck: _ => new GameGuardDecision(true, "Fullscreen game/app detected"));
            var resGg = engGg.ClickImageAsync(tpl.Id, "Sol", 1000, CancellationToken.None).GetAwaiter().GetResult();
            Check(resGg.Status == AutomationStatus.Failed && inputGg.Clicks.Count == 0,
                $"GameGuard engelinde tıklama Failed ve 0 click olmalı; status={resGg.Status}, clicks={inputGg.Clicks.Count}");

            // VirtualDesktop template clicks Verified when GameGuard allows
            store.Save(tpl with { SearchScope = new SearchScopePolicy { Mode = SearchScopeMode.VirtualDesktop } });
            var inputVd = new FakePointerInput();
            var engVd = new ImageMacroEngine(
                new SequenceCaptureProvider(winWithBtn, winWithBtn),
                () => store,
                inputVd,
                getForegroundWindow: () => new IntPtr(501),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => false,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var resVd = engVd.ClickImageAsync(tpl.Id, "Sol", 1000, CancellationToken.None).GetAwaiter().GetResult();
            Check(resVd.Status == AutomationStatus.Verified && inputVd.Clicks.Count == 1,
                $"VirtualDesktop şablonunda GameGuard serbestken tıklama Verified olmalı; status={resVd.Status}, clicks={inputVd.Clicks.Count}, msg={resVd.Message}");
        });

        Case("subwave_2d_ambiguity_and_invalid_scope_not_counted_as_gone_fix36_43", () =>
        {
            using var temp = TempDir.Create();
            var store = new ImageTemplateStore(temp.Path);
            var emptyFrame = MakeCanvas(800, 600, Color.FromArgb(255, 22, 24, 30));
            var ambigFrame = MakeCanvas(800, 600, Color.FromArgb(255, 22, 24, 30));
            var btn1 = new Rectangle(120, 120, 64, 28);
            var btn2 = new Rectangle(420, 120, 64, 28);
            DrawButton(ambigFrame, btn1, Color.FromArgb(255, 45, 145, 80), seed: 77);
            DrawButton(ambigFrame, btn2, Color.FromArgb(255, 45, 145, 80), seed: 77);

            var tpl = store.CreateFromCapture(ambigFrame, btn1, "AmbigBtn", censored: false);
            tpl = tpl with
            {
                Disambiguation = new DisambiguationPolicy { Mode = DisambiguationMode.FailOnAmbiguous, TieMargin = 0.04 }
            };
            store.Save(tpl);

            // Two ambiguous frames -> waitUntilGone fails with Outcome == Ambiguous
            var engAmbig = new ImageMacroEngine(
                new SequenceCaptureProvider(ambigFrame, ambigFrame),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(701),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => true,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var (okAmbig, lastAmbig) = engAmbig.WaitForImageAsync(tpl.Id, waitUntilGone: true, timeoutMs: 100, stableFramesRequired: 2, CancellationToken.None).GetAwaiter().GetResult();
            Check(!okAmbig && lastAmbig.Outcome == MatchOutcome.Ambiguous,
                $"Belirsiz iki kare kaybolma sayılmamalı; ok={okAmbig}, outcome={lastAmbig.Outcome}, reason={lastAmbig.Reason}");

            // [empty, ambiguous, empty] breaks the consecutive empty run
            var engBroken = new ImageMacroEngine(
                new SequenceCaptureProvider(emptyFrame, ambigFrame, emptyFrame, ambigFrame),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(701),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => true,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var (okBroken, lastBroken) = engBroken.WaitForImageAsync(tpl.Id, waitUntilGone: true, timeoutMs: 100, stableFramesRequired: 2, CancellationToken.None).GetAwaiter().GetResult();
            Check(!okBroken,
                $"Araya belirsiz kare girince ardışıklık kesilmeli; ok={okBroken}, outcome={lastBroken.Outcome}");

            // Two real empty frames -> waitUntilGone succeeds
            var engGone = new ImageMacroEngine(
                new SequenceCaptureProvider(emptyFrame, emptyFrame),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(701),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => true,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var (okGone, lastGone) = engGone.WaitForImageAsync(tpl.Id, waitUntilGone: true, timeoutMs: 1000, stableFramesRequired: 2, CancellationToken.None).GetAwaiter().GetResult();
            Check(okGone && lastGone.Outcome == MatchOutcome.NotFound,
                $"İki gerçek boş karede kaybolma başarılı olmalı; ok={okGone}, outcome={lastGone.Outcome}");

            // Out-of-bounds container/ratio region must not expand to the full frame
            var outOfBoundsScope = new SearchScopePolicy
            {
                Mode = SearchScopeMode.UiaContainerRoi,
                ContainerPixelRect = new Rectangle(850, 0, 100, 100)
            };
            var resolvedOob = ImageTemplateMatcher.ResolveSearchScope(emptyFrame, outOfBoundsScope);
            Check(resolvedOob.IsEmpty, $"Sınır dışı UiaContainerRoi boş olmalı; got={resolvedOob}");

            var outOfBoundsRatio = new SearchScopePolicy
            {
                Mode = SearchScopeMode.CustomRatioRect,
                CustomRatioRect = new NormalizedRect(1.2, 0.0, 0.2, 0.2)
            };
            var resolvedRatioOob = ImageTemplateMatcher.ResolveSearchScope(emptyFrame, outOfBoundsRatio);
            Check(resolvedRatioOob.IsEmpty, $"Sınır dışı CustomRatioRect boş olmalı; got={resolvedRatioOob}");

            var partialScope = new SearchScopePolicy
            {
                Mode = SearchScopeMode.UiaContainerRoi,
                ContainerPixelRect = new Rectangle(700, -20, 200, 120)
            };
            var resolvedPartial = ImageTemplateMatcher.ResolveSearchScope(emptyFrame, partialScope);
            Check(resolvedPartial == new Rectangle(700, 0, 100, 100),
                $"Kısmi kesişim yalnız geçerli bölgeyi döndürmeli; got={resolvedPartial}");

            // Invalid scope: Find() -> Outcome == InvalidScope and WaitForImageAsync(waitUntilGone: true) -> false
            var tplBadScope = tpl with { SearchScope = outOfBoundsScope };
            store.Save(tplBadScope);
            var btnCrop = store.LoadButtonFrame(tplBadScope.Id);
            var findBadScope = new ImageTemplateMatcher().Find(ambigFrame, tplBadScope, btnCrop);
            Check(!findBadScope.Found && findBadScope.Outcome == MatchOutcome.InvalidScope,
                $"Geçersiz kapsam InvalidScope dönmeli; outcome={findBadScope.Outcome}");

            var engBadScope = new ImageMacroEngine(
                new SequenceCaptureProvider(ambigFrame, ambigFrame),
                () => store,
                new FakePointerInput(),
                getForegroundWindow: () => new IntPtr(701),
                delayAsync: (_, _) => Task.CompletedTask,
                getVirtualDesktop: () => new Rectangle(0, 0, 1920, 1080),
                isPointOnTargetWindow: (_, _) => true,
                gameGuardCheck: _ => new GameGuardDecision(false, ""));
            var (okBadScope, lastBadScope) = engBadScope.WaitForImageAsync(tplBadScope.Id, waitUntilGone: true, timeoutMs: 100, stableFramesRequired: 2, CancellationToken.None).GetAwaiter().GetResult();
            Check(!okBadScope && lastBadScope.Outcome == MatchOutcome.InvalidScope,
                $"Geçersiz kapsam kaybolma sayılmamalı; ok={okBadScope}, outcome={lastBadScope.Outcome}");
        });

        Case("subwave_2d_ocr_exact_word_priority_and_roi_coord_conversion_fix41_42", () =>
        {
            // Whole-word match for "Play" inside "Replay Play" must pick the second box
            var replayPlay = new[]
            {
                new OcrWordBox("Replay", 10, 10, 60, 20),
                new OcrWordBox("Play", 90, 10, 40, 20)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(replayPlay, "Play", out double x0, out double y0, out double x1, out double y1, out bool exact)
                && exact && Math.Abs(x0 - 90) < 0.01 && Math.Abs(x1 - 130) < 0.01,
                $"Replay Play içinde Play ikinci kutuyu seçmeli; got=({x0},{y0})-({x1},{y1}), exact={exact}");

            // Two exact matches are ambiguous -> false
            var dupPlay = new[]
            {
                new OcrWordBox("Play", 10, 10, 40, 20),
                new OcrWordBox("Play", 90, 10, 40, 20)
            };
            Check(!WinRtOcrFallback.TryComputeMatchedBounds(dupPlay, "Play", out _, out _, out _, out _, out _),
                "İki tam sözcük eşleşmesinde belirsizlik nedeniyle false dönmeli");

            // Turkish dotted/dotless I + punctuation whole-word match
            var trWords = new[]
            {
                new OcrWordBox("Tamam", 10, 10, 50, 20),
                new OcrWordBox("iptal.", 80, 10, 45, 20)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(trWords, "İptal", out x0, out _, out x1, out _, out exact)
                && exact && Math.Abs(x0 - 80) < 0.01 && Math.Abs(x1 - 125) < 0.01,
                $"Türkçe İ/i ve noktalama tam eşleşmeli; got=({x0}-{x1}), exact={exact}");

            // Multi-word exact match
            var multiWords = new[]
            {
                new OcrWordBox("Lütfen", 0, 0, 50, 20),
                new OcrWordBox("Kaydet", 60, 0, 55, 20),
                new OcrWordBox("ve", 125, 0, 20, 20),
                new OcrWordBox("Çık", 155, 0, 30, 20)
            };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(multiWords, "kaydet ve çık", out x0, out _, out x1, out _, out exact)
                && exact && Math.Abs(x0 - 60) < 0.01 && Math.Abs(x1 - 185) < 0.01,
                $"Çok kelimeli tam eşleşme doğru aralığı seçmeli; got=({x0}-{x1}), exact={exact}");

            // Intentional substring fallback still works when no whole-word match exists
            var subWords = new[] { new OcrWordBox("Oynatıcı", 20, 10, 80, 20) };
            Check(WinRtOcrFallback.TryComputeMatchedBounds(subWords, "Oynat", out x0, out _, out x1, out _, out exact)
                && !exact && Math.Abs(x0 - 20) < 0.01 && Math.Abs(x1 - 100) < 0.01,
                $"Bilinçli içerir araması çalışmalı; got=({x0}-{x1}), exact={exact}");

            // Translate desktop/window coordinates exactly once
            var tpl = new ImageTemplate
            {
                Id = "ocr_anchor_test",
                Name = "Anchor",
                Geometry = new TemplateGeometry(
                    ButtonWidth: 64,
                    ButtonHeight: 24,
                    ClickOffsetRatioX: 0.5,
                    ClickOffsetRatioY: 0.5,
                    CaptureWindowWidth: 800,
                    CaptureWindowHeight: 600,
                    CaptureDpiScale: 1.0f,
                    WindowRatioRect: new NormalizedRect(0.6, 0.03, 0.08, 0.04),
                    Anchor: new TemplateAnchor("Left", 480, "Top", 20)),
                Context = new TemplateContext(false, null, null, 0, new ColorRegionSummary(new float[5], new float[5], 0f))
            };

            var winFrame = MakeCanvas(800, 600, Color.Black, origin: new Point(200, 10));
            // Desktop anchor: ScreenBounds = (680, 30, 64, 24) translates once even if LocalBounds holds desktop coords
            var desktopAnchor = new MatchCandidate(new Rectangle(680, 30, 64, 24), new Rectangle(680, 30, 64, 24), new Point(712, 42), 0.99, 0, 0, 0);
            var roiFromDesktop = ScreenOcrReader.ResolveTemplateRoiLocal(winFrame, tpl, MacroBlock6B.AnchorModeVisualOffset, desktopAnchor, 0, 0, 50, 24);
            Check(roiFromDesktop.X == 544 && roiFromDesktop.Y == 20 && roiFromDesktop.Width == 50 && roiFromDesktop.Height == 24,
                $"Masaüstü çapası tek seferde yerel (544,20) olmalı (ekran 744,30); got={roiFromDesktop}");

            // Normal window-local anchor gives the same result (no double offset)
            var localAnchor = new MatchCandidate(new Rectangle(480, 20, 64, 24), new Rectangle(680, 30, 64, 24), new Point(712, 42), 0.99, 0, 0, 0);
            var roiFromLocal = ScreenOcrReader.ResolveTemplateRoiLocal(winFrame, tpl, MacroBlock6B.AnchorModeVisualOffset, localAnchor, 0, 0, 50, 24);
            Check(roiFromLocal == roiFromDesktop,
                $"Normal pencere içi çapa aynı ROI üretmeli; desktop={roiFromDesktop}, local={roiFromLocal}");

            // Negative monitor origin (-1920, 0)
            var negFrame = MakeCanvas(1920, 1080, Color.Black, origin: new Point(-1920, 0));
            var negAnchor = new MatchCandidate(new Rectangle(-1200, 50, 64, 24), new Rectangle(-1200, 50, 64, 24), new Point(-1168, 62), 0.99, 0, 0, 0);
            var roiNeg = ScreenOcrReader.ResolveTemplateRoiLocal(negFrame, tpl, MacroBlock6B.AnchorModeVisualOffset, negAnchor, 0, 0, 80, 24);
            Check(roiNeg.X == 784 && roiNeg.Y == 50 && roiNeg.Width == 80,
                $"Negatif monitör başlangıcında ROI (784,50) olmalı; got={roiNeg}");

            // Out-of-scope anchor must be rejected
            var outAnchor = new MatchCandidate(new Rectangle(1200, 50, 64, 24), new Rectangle(1200, 50, 64, 24), new Point(1232, 62), 0.99, 0, 0, 0);
            var roiOut = ScreenOcrReader.ResolveTemplateRoiLocal(winFrame, tpl, MacroBlock6B.AnchorModeVisualOffset, outAnchor, 0, 0, 60, 24);
            Check(roiOut.IsEmpty, $"Kare dışı çapa boş ROI döndürmeli; got={roiOut}");

            // 1.5x scaled anchor scales offset and size
            var scaledAnchor = new MatchCandidate(new Rectangle(480, 20, 96, 36), new Rectangle(680, 30, 96, 36), new Point(728, 48), 0.99, 0, 0, 0);
            var roiScaled = ScreenOcrReader.ResolveTemplateRoiLocal(winFrame, tpl, MacroBlock6B.AnchorModeVisualOffset, scaledAnchor, 10, 4, 60, 20);
            Check(roiScaled.X == 591 && roiScaled.Y == 26 && roiScaled.Width == 90 && roiScaled.Height == 30,
                $"1.5x ölçekli çapa ROI'yi ölçeklemeli; got={roiScaled}");
        });

        return list;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static CapturedFrame MakeCanvas(int width, int height, Color bg, Point? origin = null)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(bg);
        var loc = origin ?? Point.Empty;
        return CapturedFrame.FromBitmap(bmp, new Rectangle(loc.X, loc.Y, width, height), 1.0f, "Test.Synthetic");
    }

    private static CapturedFrame MakeTextured1080pCanvas()
    {
        int w = 1920, h = 1080;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x * 4;
                // Non-flat, low-amplitude UI texture
                byte tone = (byte)(24 + ((x / 16 + y / 16) % 2) * 4 + ((x + y) & 3));
                pixels[idx] = (byte)(tone + 4);
                pixels[idx + 1] = tone;
                pixels[idx + 2] = tone;
                pixels[idx + 3] = 255;
            }
        }
        return new CapturedFrame(w, h, new Rectangle(0, 0, w, h), 1.0f, pixels, "Test.1080p");
    }

    private static void DrawButton(CapturedFrame frame, Rectangle rect, Color fill, int seed)
    {
        for (int y = rect.Top; y < rect.Bottom; y++)
        {
            int ly = y - rect.Top;
            int rowOffset = y * frame.Stride;
            for (int x = rect.Left; x < rect.Right; x++)
            {
                int lx = x - rect.Left;
                bool border = lx == 0 || ly == 0 || lx == rect.Width - 1 || ly == rect.Height - 1;
                bool glyph = ((lx >= 10 && lx <= 22 && (ly == 8 || ly == rect.Height - 9 || lx == 16))
                    || (lx >= 28 && lx <= rect.Width - 12 && ((lx + ly * 3 + seed) % 7 < 3)));

                Color c = border
                    ? Color.FromArgb(255, Math.Min(255, fill.R + 40), Math.Min(255, fill.G + 40), Math.Min(255, fill.B + 40))
                    : glyph
                        ? Color.FromArgb(255, 245, 248, 252)
                        : fill;

                int idx = rowOffset + x * 4;
                frame.BgraPixels[idx] = c.B;
                frame.BgraPixels[idx + 1] = c.G;
                frame.BgraPixels[idx + 2] = c.R;
                frame.BgraPixels[idx + 3] = 255;
            }
        }
    }

    private static void DrawMonoIconButton(CapturedFrame frame, Rectangle rect, Color fg, Color bg, bool subpixelShift = false)
    {
        for (int y = rect.Top; y < rect.Bottom; y++)
        {
            int ly = y - rect.Top;
            int rowOffset = y * frame.Stride;
            for (int x = rect.Left; x < rect.Right; x++)
            {
                int lx = x - rect.Left;
                bool border = lx <= 1 || ly <= 1 || lx >= rect.Width - 2 || ly >= rect.Height - 2;
                bool bar = lx >= 12 && lx <= rect.Width - 12 && (ly >= 8 && ly <= 11 || ly >= 16 && ly <= 19);
                Color c = border || bar ? fg : bg;

                if (subpixelShift && bar && lx == 12)
                    c = Color.FromArgb(255, fg.R, (byte)((fg.G + bg.G) / 2), bg.B);

                int idx = rowOffset + x * 4;
                frame.BgraPixels[idx] = c.B;
                frame.BgraPixels[idx + 1] = c.G;
                frame.BgraPixels[idx + 2] = c.R;
                frame.BgraPixels[idx + 3] = 255;
            }
        }
    }

    private sealed class WindowVsDesktopCaptureProvider : IScreenCaptureProvider
    {
        private readonly CapturedFrame _windowFrame;
        private readonly CapturedFrame _desktopFrame;

        public WindowVsDesktopCaptureProvider(CapturedFrame windowFrame, CapturedFrame desktopFrame)
        {
            _windowFrame = windowFrame;
            _desktopFrame = desktopFrame;
        }

        public string ProviderName => "Test.WindowVsDesktop";
        public bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds)
        {
            bounds = _windowFrame.Bounds;
            return hwnd != IntPtr.Zero;
        }

        public CapturedFrame CaptureWindow(IntPtr hwnd) => _windowFrame;
        public CapturedFrame CaptureDesktopRegion(Rectangle bounds) => _desktopFrame;
        public CapturedFrame CaptureVirtualDesktop() => _desktopFrame;
    }

    private sealed class SequenceCaptureProvider : IScreenCaptureProvider
    {
        private readonly CapturedFrame[] _frames;
        private int _index;

        public SequenceCaptureProvider(params CapturedFrame[] frames) => _frames = frames;
        public int CaptureCalls { get; private set; }
        public string ProviderName => "Test.Sequence";

        public bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds)
        {
            bounds = _frames[0].Bounds;
            return hwnd != IntPtr.Zero;
        }

        public CapturedFrame CaptureWindow(IntPtr hwnd) => NextFrame();
        public CapturedFrame CaptureDesktopRegion(Rectangle bounds) => NextFrame();
        public CapturedFrame CaptureVirtualDesktop() => NextFrame();

        private CapturedFrame NextFrame()
        {
            CaptureCalls++;
            int idx = Math.Min(_index, _frames.Length - 1);
            _index++;
            return _frames[idx];
        }
    }

    private sealed class ScrollAwareCaptureProvider : IScreenCaptureProvider
    {
        private readonly CapturedFrame _before;
        private readonly CapturedFrame _after;
        private readonly int _threshold;
        private readonly FakePointerInput _pointer;

        public ScrollAwareCaptureProvider(CapturedFrame before, CapturedFrame after, int threshold, FakePointerInput pointer)
        {
            _before = before;
            _after = after;
            _threshold = threshold;
            _pointer = pointer;
        }

        public string ProviderName => "Test.ScrollAware";
        public bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds)
        {
            bounds = _before.Bounds;
            return hwnd != IntPtr.Zero;
        }

        public CapturedFrame CaptureWindow(IntPtr hwnd) => _pointer.Scrolls.Count >= _threshold ? _after : _before;
        public CapturedFrame CaptureDesktopRegion(Rectangle bounds) => CaptureWindow(IntPtr.Zero);
        public CapturedFrame CaptureVirtualDesktop() => CaptureWindow(IntPtr.Zero);
    }

    private sealed class FakePointerInput : IImagePointerInput
    {
        public List<(Point ScreenPoint, Rectangle VirtualDesktop, string ClickType)> Clicks { get; } = new();
        public List<(Point ScreenPoint, Rectangle VirtualDesktop, int JigglePx, bool RestoreCursor)> Hovers { get; } = new();
        public List<(Point? ScreenPoint, Rectangle VirtualDesktop, bool Horizontal, int WheelDelta)> Scrolls { get; } = new();
        public void Click(Point screenPoint, Rectangle virtualDesktop, string clickType)
            => Clicks.Add((screenPoint, virtualDesktop, clickType));
        public void Hover(Point screenPoint, Rectangle virtualDesktop, int jigglePx, bool restoreCursor)
            => Hovers.Add((screenPoint, virtualDesktop, jigglePx, restoreCursor));
        public void Scroll(Point? screenPoint, Rectangle virtualDesktop, bool horizontal, int wheelDelta)
            => Scrolls.Add((screenPoint, virtualDesktop, horizontal, wheelDelta));
    }

    private sealed class FakeWindowsDriver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities { get; } = Enum.GetValues<WindowsStepKind>();
        public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token)
            => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "test", true));
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; }
        private TempDir(string path) => Path = path;
        public static TempDir Create()
        {
            string p = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ct_img_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(p);
            return new TempDir(p);
        }
        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
