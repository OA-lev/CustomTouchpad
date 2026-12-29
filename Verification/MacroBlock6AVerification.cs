#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal static class MacroBlock6AVerification
{
    private sealed class DummyHost : IMacroLocalHost
    {
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>(null);
        public void Notify(string title, string text) { }
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    private static AutomationStep Local(string id, string? output = null, params (string Key, string Value)[] args)
        => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Key, x => x.Value)).ToJson()) { Output = output };

    internal static void RunCases(Action<string, Action> test)
    {
        test("faz1a_delay_legacy_ms_and_long_seconds_expression", () =>
        {
            Check(MacroDelay.IsValidDefinition("1500"), "legacy 1500 ms valid");
            Check(MacroDelay.TryParseMilliseconds("1500", out int ms1, out _) && ms1 == 1500, "1500 ms parse");

            Check(MacroDelay.IsValidDefinition("s:900"), "900s valid");
            Check(MacroDelay.TryParseMilliseconds("s:900", out int ms2, out _) && ms2 == 900_000, "900s parse");

            Check(MacroDelay.IsValidDefinition("s:86400"), "24h limit valid");
            Check(!MacroDelay.IsValidDefinition("s:86401"), "over 24h rejected");
            Check(!MacroDelay.TryParseMilliseconds("s:86401", out int bad1, out _) && bad1 == 0, "over 24h parse rejected");
            Check(!MacroDelay.TryParseMilliseconds("s:-5", out int bad2, out _) && bad2 == 0, "negative rejected");
            Check(!MacroDelay.TryParseMilliseconds("s:abc", out int bad3, out _) && bad3 == 0, "invalid expr rejected");

            Check(MacroDelay.IsValidDefinition("s:{{kalan_sn}} + 5"), "var expression valid in definition");
            var values = new MacroValues(() => "");
            values.Set("kalan_sn", "120");
            string rendered = values.Render("s:{{kalan_sn}} + 5");
            Check(MacroDelay.TryParseMilliseconds(rendered, out int ms3, out _) && ms3 == 125_000, "rendered expression parse 125000 ms");

            Check(MacroDelay.FromEditableSecondsText("1.5") == "1500", "plain float saves as legacy ms");
            Check(MacroDelay.FromEditableSecondsText("{{sure}} + 5") == "s:{{sure}} + 5", "expr saves with s: prefix");
            Check(MacroDelay.ToEditableSecondsText("1500") == "1.5", "editable text from legacy ms");
            Check(MacroDelay.ToEditableSecondsText("s:{{sure}} + 5") == "{{sure}} + 5", "editable text from expr");
            Check(MacroDelay.FormatTitle("1500") == "Wait 1.5 s" || MacroDelay.FormatTitle("1500") == "Wait 1,5 s", "legacy title format preserved");
        });

        test("faz1a_delay_wait_async_and_blocking_cancellation", () =>
        {
            using var cts1 = new CancellationTokenSource(80);
            var sw1 = Stopwatch.StartNew();
            bool canceled1 = false;
            try { MacroDelay.WaitAsync(10_000, cts1.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { canceled1 = true; }
            sw1.Stop();
            Check(canceled1 && sw1.ElapsedMilliseconds < 450, $"WaitAsync cancel took {sw1.ElapsedMilliseconds}ms");

            using var cts2 = new CancellationTokenSource(80);
            var sw2 = Stopwatch.StartNew();
            bool canceled2 = false;
            try { MacroDelay.WaitBlocking(10_000, cts2.Token); }
            catch (OperationCanceledException) { canceled2 = true; }
            sw2.Stop();
            Check(canceled2 && sw2.ElapsedMilliseconds < 450, $"WaitBlocking cancel took {sw2.ElapsedMilliseconds}ms");
        });

        test("faz1a_text_parse_duration_modes", () =>
        {
            Check(MacroBlock6A.ParseText("04:12 / 18:40", MacroBlock6A.ModeDurationFirst, "", "", "") == "252", "first 04:12");
            Check(MacroBlock6A.ParseText("04:12 / 18:40", MacroBlock6A.ModeDurationLast, "", "", "") == "1120", "last 18:40");
            Check(MacroBlock6A.ParseText("04:12 / 18:40", MacroBlock6A.ModeDurationRemaining, "", "", "") == "868", "remaining 18:40-04:12");
            Check(MacroBlock6A.ParseText("1:02:05", MacroBlock6A.ModeDurationFirst, "", "", "") == "3725", "hh:mm:ss");
            Check(MacroBlock6A.ParseText("14 dk 20 sn", MacroBlock6A.ModeDurationFirst, "", "", "") == "860", "turkish text duration");
            Check(MacroBlock6A.ParseText("05:00", MacroBlock6A.ModeDurationRemaining, "", "", "") == "300", "single duration remaining");
        });

        test("faz1a_text_parse_number_regex_between_and_fallback", () =>
        {
            Check(MacroBlock6A.ParseText("Toplam: 1.250,50 TL", MacroBlock6A.ModeNumber, "", "", "") == "1250.5", "tr number");
            Check(MacroBlock6A.ParseText("USD 1,250.50", MacroBlock6A.ModeNumber, "", "", "") == "1250.5", "en number");
            Check(MacroBlock6A.ParseText("%99", MacroBlock6A.ModeNumber, "", "", "") == "99", "percent number");
            Check(MacroBlock6A.ParseText("Sıra: -12", MacroBlock6A.ModeNumber, "", "", "") == "-12", "negative number");
            Check(MacroBlock6A.ParseText("ID=ABC-42 bitiş", MacroBlock6A.ModeRegex, @"ID=([A-Z]+-\d+)", "", "") == "ABC-42", "regex group 1");
            Check(MacroBlock6A.ParseText("Durum: [Hazır] ok", MacroBlock6A.ModeBetween, "[", "]", "") == "Hazır", "between markers");
            Check(MacroBlock6A.ParseText("metinde süre yok", MacroBlock6A.ModeDurationFirst, "", "", "60") == "60", "fallback returned");

            bool threw = false;
            try { MacroBlock6A.ParseText("metinde süre yok", MacroBlock6A.ModeDurationFirst, "", "", ""); }
            catch (InvalidDataException) { threw = true; }
            Check(threw, "missing value without fallback throws");
        });

        test("faz1a_end_to_end_parse_then_dynamic_delay_runner", () =>
        {
            var def = new AutomationMacroDefinition
            {
                Id = "faz1a-e2e",
                Name = "Faz 1A E2E",
                Target = new(AutomationTechnology.System),
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new()
                {
                    Local("var.set", null, ("name", "ham_sure"), ("value", "00:01 / 00:03")),
                    Local("text.parse", "kalan_sn", ("input", "{{ham_sure}}"), ("mode", MacroBlock6A.ModeDurationRemaining)),
                    new(WindowsStepKind.Delay, null, "s:{{kalan_sn}} * 0.05")
                }
            };
            Check(MacroFlow.Error(def.Steps) == null, "flow valid: " + MacroFlow.Error(def.Steps));
            var driver = new SystemAutomationDriver();
            var result = AutomationMacroRunner.ExecuteAsync(driver, def, () => true, _ => { }, CancellationToken.None, null, new DummyHost()).GetAwaiter().GetResult();
            Check(result.Status == AutomationStatus.Verified, "runner status: " + result.Message);
            Check(result.Steps.Count == 3 && result.Steps.All(s => s.Status == AutomationStatus.Verified), "all 3 steps verified");
        });

        test("faz1a_editor_adapter_delay_expr_and_defined_variables", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-faz1a-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "ayarlar.json");
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(new JsonVeriModeli(), service);
                var adapter = new MacroEditorAdapter(() => service, () => store, (_, _) => { });

                adapter.HandleAsync("macro.newDraft", null).GetAwaiter().GetResult();
                var catalogJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.getCatalog", null).GetAwaiter().GetResult());
                int varSetIdx = -1, delayIdx = -1;
                foreach (var b in catalogJson.GetProperty("blocks").EnumerateArray())
                {
                    if (b.GetProperty("command").GetString() == "var.set") varSetIdx = b.GetProperty("index").GetInt32();
                    if (b.GetProperty("kind").GetString() == "Delay") delayIdx = b.GetProperty("index").GetInt32();
                }
                Check(varSetIdx >= 0 && delayIdx >= 0, "catalog contains var.set and Delay");

                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.SerializeToElement(new { op = "insertBlock", specIndex = varSetIdx })).GetAwaiter().GetResult();
                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.SerializeToElement(new
                {
                    op = "updateStep",
                    index = 0,
                    commandArgs = new Dictionary<string, string> { ["name"] = "sure", ["value"] = "12" }
                })).GetAwaiter().GetResult();

                adapter.HandleAsync("macro.mutateDraft", JsonSerializer.SerializeToElement(new { op = "insertBlock", specIndex = delayIdx })).GetAwaiter().GetResult();
                var draftJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.mutateDraft", JsonSerializer.SerializeToElement(new
                {
                    op = "updateStep",
                    index = 1,
                    delayExpr = "{{sure}} + 5"
                })).GetAwaiter().GetResult());

                var vars = draftJson.GetProperty("definedVariables").EnumerateArray().Select(e => e.GetString()).ToArray();
                Check(vars.Contains("sure"), "definedVariables contains 'sure'");
                var delayStep = draftJson.GetProperty("steps")[1];
                Check(delayStep.GetProperty("delayExpr").GetString() == "{{sure}} + 5", "delayExpr round-tripped");
                Check(delayStep.GetProperty("text").GetString() == "s:{{sure}} + 5", "stored delay text uses s: prefix");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        test("office_catalog_conditionally_hidden_when_uninstalled", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-office-hide-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var prevOverride = OfficeComProvider.AvailabilityOverride;
            try
            {
                string settingsPath = Path.Combine(tempDir, "ayarlar.json");
                using var service = new WindowsMacroService(settingsPath + ".windows.json", () => new WindowsUiaDriver(), () => true);
                var store = new ProfileStore(settingsPath);
                store.Initialize(new JsonVeriModeli(), service);
                var adapter = new MacroEditorAdapter(() => service, () => store, (_, _) => { });

                OfficeComProvider.AvailabilityOverride = _ => false;
                var hiddenJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.getCatalog", null).GetAwaiter().GetResult());
                var hiddenCats = hiddenJson.GetProperty("categories").EnumerateArray().Select(e => e.GetString()).ToArray();
                var hiddenBlocks = hiddenJson.GetProperty("blocks").EnumerateArray().ToArray();
                Check(!hiddenCats.Contains("Office"), "Office category must be hidden when uninstalled");
                Check(hiddenBlocks.All(b => !(b.GetProperty("command").GetString() ?? "").StartsWith("office.", StringComparison.OrdinalIgnoreCase)),
                    "No office.* commands should appear when uninstalled");
                foreach (var b in hiddenBlocks)
                {
                    int idx = b.GetProperty("index").GetInt32();
                    Check(MacroBlockCatalog.All[idx].Command == b.GetProperty("command").GetString(),
                        $"Catalog index {idx} drifted after filtering");
                }

                OfficeComProvider.AvailabilityOverride = _ => true;
                var shownJson = JsonSerializer.SerializeToElement(adapter.HandleAsync("macro.getCatalog", null).GetAwaiter().GetResult());
                var shownCats = shownJson.GetProperty("categories").EnumerateArray().Select(e => e.GetString()).ToArray();
                int shownOfficeCount = shownJson.GetProperty("blocks").EnumerateArray()
                    .Count(b => (b.GetProperty("command").GetString() ?? "").StartsWith("office.", StringComparison.OrdinalIgnoreCase));
                Check(shownCats.Contains("Office") && shownOfficeCount == 8,
                    $"Expected Office category and 8 office.* commands when installed, got count={shownOfficeCount}");
            }
            finally
            {
                OfficeComProvider.AvailabilityOverride = prevOverride;
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        test("faz1b_ocr_profile_cleanup_and_validation", () =>
        {
            var (clockNorm, clockOk) = ScreenOcrReader.ApplyProfile("04;12 / l8:4O", ScreenOcrReader.ProfileClockTime);
            Check(clockOk && clockNorm == "04:12 / 18:40", $"clock cleanup got '{clockNorm}' ok={clockOk}");

            var (clockBad, clockBadOk) = ScreenOcrReader.ApplyProfile("merhaba", ScreenOcrReader.ProfileClockTime);
            Check(!clockBadOk, $"invalid clock rejected: '{clockBad}'");

            var (pctNorm, pctOk) = ScreenOcrReader.ApplyProfile("99 %", ScreenOcrReader.ProfilePercentage);
            Check(pctOk && pctNorm == "99%", $"percent cleanup got '{pctNorm}' ok={pctOk}");

            var (numNorm, numOk) = ScreenOcrReader.ApplyProfile("lO5", ScreenOcrReader.ProfileNumeric);
            Check(numOk && numNorm == "105", $"numeric cleanup got '{numNorm}' ok={numOk}");
        });

        test("faz1b_ocr_3frame_consensus_and_monotonic_clock", () =>
        {
            int i1 = 0;
            string[] r1 = { "04:12", "04:99", "04:12" };
            var c1 = ScreenOcrReader.ReadWithConsensusAsync(
                _ => Task.FromResult(r1[i1++]), ScreenOcrReader.ProfileClockTime, 3, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult();
            Check(c1.Ok && c1.Text == "04:12" && c1.Status == "Ok" && c1.ConsensusCount == 2, $"majority failed: {c1}");

            int i2 = 0;
            string[] r2 = { "04:12", "04:13", "04:13" };
            var c2 = ScreenOcrReader.ReadWithConsensusAsync(
                _ => Task.FromResult(r2[i2++]), ScreenOcrReader.ProfileClockTime, 3, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult();
            Check(c2.Ok && c2.Text == "04:13", $"monotonic tick failed: {c2}");

            int i3 = 0;
            string[] r3 = { "04:12", "04:13", "04:14" };
            var c3 = ScreenOcrReader.ReadWithConsensusAsync(
                _ => Task.FromResult(r3[i3++]), ScreenOcrReader.ProfileClockTime, 3, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult();
            Check(c3.Ok && c3.Text == "04:14" && c3.Status == "ClockMonotonic", $"3-step monotonic tick failed: {c3}");

            int i4 = 0;
            string[] r4 = { "01:00", "08:30", "19:45" };
            var c4 = ScreenOcrReader.ReadWithConsensusAsync(
                _ => Task.FromResult(r4[i4++]), ScreenOcrReader.ProfileClockTime, 3, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult();
            Check(!c4.Ok && c4.Status == "Unstable", $"unstable reads must fail: {c4}");

            var c5 = ScreenOcrReader.ReadWithConsensusAsync(
                _ => Task.FromResult(""), ScreenOcrReader.ProfileClockTime, 3, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult();
            Check(!c5.Ok && c5.Status == "Empty", $"empty reads must return Empty: {c5}");
        });

        test("faz1b_roi_resolution_direct_dpi_and_visual_anchor_offset", () =>
        {
            var anchor = new TemplateAnchor("Left", 20, "Bottom", 10);
            var geom = new TemplateGeometry(100, 24, 0.5, 0.5, 800, 600, 1.0f, new NormalizedRect(0.025, 0.94, 0.125, 0.04), anchor);
            var tpl = new ImageTemplate
            {
                SchemaVersion = 1,
                Id = "tpl-roi",
                Name = "Süre",
                Geometry = geom,
                Context = new TemplateContext(false, null, null, 0, new ColorRegionSummary(Array.Empty<float>(), Array.Empty<float>(), 0)),
                Variants = new List<TemplateVariant>()
            };

            var px = new byte[1200 * 900 * 4];
            var frame150 = new CapturedFrame(1200, 900, new Rectangle(0, 0, 1200, 900), 1.5f, px, "Test");
            var direct = ScreenOcrReader.ResolveTemplateRoiLocal(frame150, tpl, MacroBlock6B.AnchorModeDirect, null, 0, 0, 0, 0);
            Check(direct == new Rectangle(30, 900 - 15 - 36, 150, 36), $"direct DPI 1.5x ROI mismatch: {direct}");

            // Görsel çapa 2x büyüdüğünde (height 24 → 48) ofset ve kutu genişliği de 2x ölçeklenmeli
            var matchRect = new Rectangle(100, 700, 48, 48);
            var match = new MatchCandidate(matchRect, matchRect, new Point(124, 724), 0.98, 2.0, 0, 0);
            var vis = ScreenOcrReader.ResolveTemplateRoiLocal(frame150, tpl, MacroBlock6B.AnchorModeVisualOffset, match, 10, 2, 120, 30);
            Check(vis == new Rectangle(168, 704, 240, 60), $"visual 2x offset ROI mismatch: {vis}");

            // Bug OCR DPI double-scaling regression: when frame.DpiScale == CaptureDpiScale (1.25f),
            // Anchor margins must NOT be multiplied by frame.Width / CaptureWindowWidth.
            var geom125 = new TemplateGeometry(
                ButtonWidth: 381,
                ButtonHeight: 57,
                ClickOffsetRatioX: 0.5,
                ClickOffsetRatioY: 0.5,
                CaptureWindowWidth: 1536,
                CaptureWindowHeight: 960,
                CaptureDpiScale: 1.25f,
                WindowRatioRect: new NormalizedRect(0.143, 0.241, 0.248, 0.059),
                Anchor: new TemplateAnchor("Left", 220, "Top", 232));
            var tpl125 = tpl with { Geometry = geom125 };
            var px1920 = new byte[1920 * 1200 * 4];
            var frame1920 = new CapturedFrame(1920, 1200, new Rectangle(0, 0, 1920, 1200), 1.25f, px1920, "Test");
            var roi125 = ScreenOcrReader.ResolveTemplateRoiLocal(frame1920, tpl125, MacroBlock6B.AnchorModeDirect, null, 0, 0, 0, 0);
            Check(roi125 == new Rectangle(220, 232, 381, 57), $"OCR ROI must not double-scale when DPI matches: {roi125}");

            // Bug OCR-DPI (Bottom-anchored VirtualDesktop template, e.g. tpl-r2-ocr-dw):
            // Must use WindowRatioRect * CaptureWindowSize * dpiRatio instead of Bottom margin from 1200px frame.
            var geomBottomVd = new TemplateGeometry(
                ButtonWidth: 688,
                ButtonHeight: 68,
                ClickOffsetRatioX: 0.5,
                ClickOffsetRatioY: 0.5,
                CaptureWindowWidth: 1536,
                CaptureWindowHeight: 960,
                CaptureDpiScale: 1.25f,
                WindowRatioRect: new NormalizedRect(0.13932291666666666, 0.5125, 0.4479166666666667, 0.07083333333333333),
                Anchor: new TemplateAnchor("Left", 214, "Bottom", 400));
            var tplBottomVd = tpl with
            {
                Geometry = geomBottomVd,
                SearchScope = new SearchScopePolicy { Mode = SearchScopeMode.VirtualDesktop }
            };
            var roiBottomVd = ScreenOcrReader.ResolveTemplateRoiLocal(frame1920, tplBottomVd, MacroBlock6B.AnchorModeDirect, null, 0, 0, 0, 0);
            Check(roiBottomVd == new Rectangle(214, 492, 688, 68), $"Bottom-anchored VirtualDesktop ROI mismatch (expected y=492, not 732): {roiBottomVd}");

            var (cyr, cyrOk) = ScreenOcrReader.ApplyProfile("Привет 123", ScreenOcrReader.ProfileGeneral);
            Check(cyrOk && cyr == "Привет 123", $"Cyrillic must be preserved: {cyr}");
            var (arb, arbOk) = ScreenOcrReader.ApplyProfile("مرحبا 123", ScreenOcrReader.ProfileGeneral);
            Check(arbOk && arb == "مرحبا 123", $"Arabic must be preserved: {arb}");

            Check(ScreenOcrReader.NormalizeLanguageTag("") == null, "empty lang -> null");
            Check(ScreenOcrReader.NormalizeLanguageTag("Otomatik") == null, "Otomatik -> null");
            Check(ScreenOcrReader.NormalizeLanguageTag("Auto") == null, "Auto -> null");
            Check(ScreenOcrReader.NormalizeLanguageTag("ru-RU") == "ru-RU", "ru-RU preserved");
            Check(ScreenOcrReader.NormalizeLanguageTag(" en-US ") == "en-US", "en-US trimmed");

            Check(SystemCommandRegistry.Validate(new SystemCommandCall("screen.readText", new()
            {
                ["templateId"] = "tpl-1", ["anchorMode"] = MacroBlock6B.AnchorModeDirect, ["profile"] = ScreenOcrReader.ProfileGeneral
            })) == null, "screen.readText valid without language");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("screen.readText", new()
            {
                ["templateId"] = "tpl-1", ["anchorMode"] = MacroBlock6B.AnchorModeDirect, ["profile"] = ScreenOcrReader.ProfileGeneral, ["language"] = "ru-RU"
            })) == null, "screen.readText valid with language ru-RU");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("screen.pickRegionOcr", new()
            {
                ["profile"] = ScreenOcrReader.ProfileGeneral
            })) == null, "screen.pickRegionOcr valid without language");
            Check(SystemCommandRegistry.Validate(new SystemCommandCall("screen.pickRegionOcr", new()
            {
                ["profile"] = ScreenOcrReader.ProfileGeneral, ["language"] = "ru-RU"
            })) == null, "screen.pickRegionOcr valid with language ru-RU");
        });

        test("faz1b_ocr_preprocess_dark_theme_inversion_and_upscale", () =>
        {
            int w = 40, h = 16;
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    bool bright = x >= 10 && x <= 30 && y >= 5 && y <= 10;
                    byte v = bright ? (byte)240 : (byte)20; // koyu zemin, açık yazı
                    pixels[o] = v; pixels[o + 1] = v; pixels[o + 2] = v; pixels[o + 3] = 255;
                }
            }
            var darkFrame = new CapturedFrame(w, h, new Rectangle(0, 0, w, h), 1.0f, pixels, "Test");
            using var bmp = ScreenOcrReader.PreprocessForOcr(darkFrame, binarize: false);
            Check(bmp.Width >= 64 && bmp.Height >= 64, $"preprocessed size too small: {bmp.Width}x{bmp.Height}");
            var corner = bmp.GetPixel(2, 2);
            Check(corner.R >= 250 && corner.G >= 250 && corner.B >= 250, $"white border missing: {corner}");
            // Ters çevrilen koyu zemin artık açık (>= 200) olmalı
            var bgInside = bmp.GetPixel(bmp.Width / 2 - 40, bmp.Height / 2);
            Check(bgInside.R >= 200, $"dark background was not inverted: {bgInside}");
        });

        test("faza_empty_clipboard_condition_does_not_throw", () =>
        {
            var nullClip = new MacroValues(() => null);
            Check(new MacroCondition("empty", "pano").Evaluate(nullClip) == true, "empty pano should be true when clipboard is null");
            Check(new MacroCondition("notEmpty", "pano").Evaluate(nullClip) == false, "notEmpty pano should be false when clipboard is null");
        });

        test("faza_foreground_app_condition_ignores_exe_suffix", () =>
        {
            var def = new AutomationMacroDefinition
            {
                Id = "faza-fg",
                Name = "Faz A FG",
                Target = new(AutomationTechnology.System),
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new()
                {
                    new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition("foregroundApp", "", "msedge"))),
                    Local("var.set", null, ("name", "sonuc"), ("value", "eslesti")),
                    new(WindowsStepKind.Else, null),
                    Local("var.set", null, ("name", "sonuc"), ("value", "hayir")),
                    new(WindowsStepKind.EndIf, null)
                }
            };
            var host = new FixedForegroundHost("msedge.exe");
            var res = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), def, () => true, _ => { }, CancellationToken.None, null, host).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified && res.Steps[0].Message == "Yes", $"expected msedge to match msedge.exe, got {res.Status} / {res.Steps[0].Message}");
        });

        test("faza_text_parse_number_single_comma_preserved_as_decimal", () =>
        {
            Check(MacroBlock6A.ParseText("12,345", MacroBlock6A.ModeNumber, "", "", "") == "12.345", "12,345 must stay decimal 12.345");
            Check(MacroBlock6A.ParseText("1.250,50", MacroBlock6A.ModeNumber, "", "", "") == "1250.5", "1.250,50 -> 1250.5");
            Check(MacroBlock6A.ParseText("1,250.5", MacroBlock6A.ModeNumber, "", "", "") == "1250.5", "1,250.5 -> 1250.5");
        });

        test("fazb_14_categories_and_15_restored_commands_in_catalog", () =>
        {
            Check(MacroBlockCatalog.Categories.Length == 15, $"expected 15 categories, got {MacroBlockCatalog.Categories.Length}");
            foreach (var cat in MacroBlockCatalog.Categories)
                Check(MacroBlockCatalog.All.Any(b => b.Category == cat), $"empty category: {cat}");
            Check(MacroBlockCatalog.All.All(b => MacroBlockCatalog.Categories.Contains(b.Category)), "unknown category found in catalog");
            Check(MacroBlockCatalog.Categories.Contains("Windows Clipboard") && MacroBlockCatalog.Categories.Contains("Multi-Clipboard (1–6)"), "Windows Clipboard and Multi-Clipboard (1–6) must be separate");
            var panoOrder = MacroBlockCatalog.All.Where(b => b.Category == "Windows Clipboard").Select(b => b.Command).ToList();
            Check(panoOrder.IndexOf("clipboard.setText") >= 0 && panoOrder.IndexOf("clipboard.clear") > panoOrder.IndexOf("clipboard.setText"),
                "clipboard.setText should appear before clipboard.clear in Windows Clipboard category");

            string[] restored = {
                "office.ppt.start", "office.ppt.next", "office.ppt.previous", "office.ppt.end",
                "office.excel.writeCell", "office.excel.runMacro", "office.word.insertText", "office.save",
                "desktop.switch", "audio.toggleAppMute",
                "clipboard.slotCopy", "clipboard.slotSetText", "clipboard.slotPaste", "clipboard.slotClear", "clipboard.clearAll", "clipboard.openLayer"
            };
            foreach (var id in restored)
                Check(MacroBlockCatalog.All.Count(b => b.Command == id) == 1, $"restored command missing or duplicated: {id}");
            var multiOrder = MacroBlockCatalog.All.Where(b => b.Category == "Multi-Clipboard (1–6)").Select(b => b.Command).ToList();
            Check(multiOrder.IndexOf("clipboard.slotSetText") == 1, $"clipboard.slotSetText should be second in Multi-Clipboard (1–6), got index {multiOrder.IndexOf("clipboard.slotSetText")}");
        });

        test("fazc_file_read_folder_create_info_and_csv_append", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-fazc-" + Guid.NewGuid().ToString("N"));
            try
            {
                string sub = Path.Combine(tempDir, "alt", "raporlar");
                string csvPath = Path.Combine(sub, "veri.csv");
                var def = new AutomationMacroDefinition
                {
                    Id = "fazc-files",
                    Name = "Faz C Files",
                    Target = new(AutomationTechnology.System),
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Steps = new()
                    {
                        Local("folder.create", "klasor1", ("path", sub)),
                        Local("file.appendText", null, ("path", csvPath), ("text", "ad;deger")),
                        Local("file.readText", "icerik1", ("path", csvPath)),
                        Local("file.info", "var1", ("path", csvPath), ("field", "var_mi")),
                        Local("file.info", "ad1", ("path", csvPath), ("field", "dosya_adi")),
                        Local("file.info", "uz1", ("path", csvPath), ("field", "uzanti"))
                    }
                };
                Check(MacroFlow.Error(def.Steps) == null, "file flow valid: " + MacroFlow.Error(def.Steps));
                var res = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), def, () => true, _ => { }, CancellationToken.None, null, new DummyHost()).GetAwaiter().GetResult();
                Check(res.Status == AutomationStatus.Verified, "file runner failed: " + res.Message);
                Check(res.Steps[2].Value?.Trim() == "ad;deger", $"file.readText got '{res.Steps[2].Value}'");
                Check(res.Steps[3].Value == "evet" && res.Steps[4].Value == "veri.csv" && res.Steps[5].Value == ".csv", "file.info values mismatch");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        test("fazc_flow_while_break_continue_and_scope", () =>
        {
            // Döngü dışında flow.break reddedilmeli
            Check(MacroFlow.Error(new[] { Local("flow.break") }) != null, "break outside loop must fail");
            Check(MacroFlow.Error(new[] { Local("flow.continue") }) != null, "continue outside loop must fail");

            var def = new AutomationMacroDefinition
            {
                Id = "fazc-while",
                Name = "Faz C While",
                Target = new(AutomationTechnology.System),
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new()
                {
                    Local("var.set", null, ("name", "n"), ("value", "0")),
                    Local("var.set", null, ("name", "toplam"), ("value", "0")),
                    Local("flow.while", null, ("conditionKind", "less"), ("value", "n"), ("arg", "10"), ("maxRounds", "20")),
                    Local("var.add", null, ("name", "n"), ("amount", "1")),
                    new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition("equals", "n", "2"))),
                    Local("flow.continue"),
                    new(WindowsStepKind.EndIf, null),
                    new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition("equals", "n", "5"))),
                    Local("flow.break"),
                    new(WindowsStepKind.EndIf, null),
                    Local("var.add", null, ("name", "toplam"), ("amount", "{{n}}")),
                    Local("flow.endWhile"),
                    Local("notify.show", null, ("başlık", "sonuc"), ("metin", "{{n}}|{{toplam}}"))
                }
            };
            Check(MacroFlow.Error(def.Steps) == null, "while flow valid: " + MacroFlow.Error(def.Steps));
            var notices = new List<string>();
            var host = new CaptureWebHost(_ => { }, notices);
            var res = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), def, () => true, _ => { }, CancellationToken.None, null, host).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified, "while runner failed: " + res.Message);
            // n=1 (+1), n=2 (continue), n=3 (+3), n=4 (+4), n=5 (break) => n=5, toplam=8
            Check(notices.LastOrDefault() == "5|8", $"expected 5|8, got '{notices.LastOrDefault()}'");
        });

        test("fazc_pick_region_ocr_and_web_open_url", () =>
        {
            var opened = new List<string>();
            var host = new CaptureWebHost(url => opened.Add(url));
            var openDef = new AutomationMacroDefinition
            {
                Id = "fazc-web",
                Name = "Faz C Web",
                Target = new(AutomationTechnology.System),
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new() { Local("web.openUrl", null, ("url", "https://example.com/ders")) }
            };
            var webRes = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), openDef, () => true, _ => { }, CancellationToken.None, null, host).GetAwaiter().GetResult();
            Check(webRes.Status == AutomationStatus.Verified && opened.SequenceEqual(new[] { "https://example.com/ders" }), "web.openUrl failed");

            var prev = MacroBlock6C.PickRegionOverride;
            try
            {
                MacroBlock6C.PickRegionOverride = _ => Task.FromResult<(bool, CapturedFrame?)>((false, null));
                var ocrDef = new AutomationMacroDefinition
                {
                    Id = "fazc-ocr",
                    Name = "Faz C Pick OCR",
                    Target = new(AutomationTechnology.System),
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Steps = new() { Local("screen.pickRegionOcr", "metin1", ("profile", ScreenOcrReader.ProfileGeneral), ("fallback", "YEDEK")) }
                };
                var ocrRes = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), ocrDef, () => true, _ => { }, CancellationToken.None, null, host).GetAwaiter().GetResult();
                Check(ocrRes.Status == AutomationStatus.Verified && ocrRes.Steps[0].Value == "YEDEK", "pickRegionOcr fallback failed");
            }
            finally
            {
                MacroBlock6C.PickRegionOverride = prev;
            }
        });
    }

    private sealed class CaptureWebHost(Action<string> onOpen, List<string>? notices = null) : IMacroLocalHost, IMacroWebHost
    {
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>(null);
        public void Notify(string title, string text) => notices?.Add(text);
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
        public void OpenUrl(string url) => onOpen(url);
        public string? WindowTitle(long handle) => null;
        public string? ReadAddress(long handle, string className, CancellationToken token) => null;
    }

    private sealed class FixedForegroundHost(string app) : IMacroLocalHost
    {
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>(null);
        public void Notify(string title, string text) { }
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => app;
    }
}
