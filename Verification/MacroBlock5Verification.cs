using System.Text.Json;
namespace CustomTouchpad;

// blok-5 A: ekransız testler. Gerçek saat, güç/ağ durumu, pencere ve makro deposu yok; sahte sürücü ve sahte kütüphane.
internal static class MacroBlock5Verification
{
    private sealed class FakeInfo : ISystemInfo
    {
        internal string Pil = "85", Sarj = "hayır", Ag = "bağlı", On = "msedge";
        public string Battery() => Pil; public string Charging() => Sarj; public string Network() => Ag; public string Foreground() => On;
    }
    private sealed class Host : IMacroLocalHost, IMacroStopwatchHost, IMacroSystemInfoHost
    {
        internal DateTime Now = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
        internal readonly List<string> Notices = new(); internal readonly FakeInfo Info = new();
        internal readonly MacroStopwatchService Watches;
        public Host() => Watches = new(() => Now);
        public MacroStopwatchService Stopwatches => Watches;
        public ISystemInfo SystemInfo => Info;
        public string? ClipboardText() => "";
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("cevap");
        public void Notify(string title, string text) => Notices.Add(text);
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }
    // Delay metni sahte davranış seçer: "1" başarısız, "2" tamam, "3" iptal gelene kadar bekler.
    private sealed class Driver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        internal int Calls;
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, System.Drawing.Point p, CancellationToken token) => throw new NotSupportedException();
        public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token) {
            Calls++;
            if (s.Kind == WindowsStepKind.Delay && s.Text == "1") return new(AutomationStatus.Failed, "sahte hata");
            if (s.Kind == WindowsStepKind.Delay && s.Text == "3") await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return new AutomationActionResult(AutomationStatus.Verified, "test", true);
        }
    }
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static AutomationStep Local(string id, string? output = null, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Output = output };
    private static AutomationStep Notify(string text) => Local("notify.show", null, ("metin", text));
    private static AutomationStep Set(string name, string value) => Local("var.set", null, ("name", name), ("value", value));
    private static AutomationStep Add(string name, string amount = "") => Local("var.add", null, amount.Length == 0 ? new[] { ("name", name) } : new[] { ("name", name), ("amount", amount) });
    private static AutomationStep Calc(string expression, string output = "sonuç1") => Local("math.eval", output, ("expression", expression));
    private static AutomationStep Watch(string action, string output = "") => Local("stopwatch", output.Length == 0 ? null : output, ("name", "k"), ("action", action));
    private static AutomationStep Call(string id, string? output = null) => Local("macro.run", output, ("macroId", id));
    private static AutomationStep Wait(string text) => new(WindowsStepKind.Delay, null, text);
    private static AutomationStep If(string kind, string name, string arg = "") => new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition(kind, name, arg)));
    private static readonly AutomationStep EndIf = new(WindowsStepKind.EndIf, null);
    private static AutomationMacroDefinition Macro(string id, params AutomationStep[] steps) {
        var p = AutomationMapping.FromWindows(WindowsVerification.Plan()); p.Id = id; p.Name = "Makro " + id;
        // Windows depolarında her adımın bir seçicisi vardır; çağrılan makro kayıt doğrulamasından (Validate) geçer.
        var element = p.Steps[0].Element; p.Steps = steps.Select(s => s with { Element = s.Element ?? element }).ToList(); return p;
    }
    private static IMacroLibrary Library(params AutomationMacroDefinition[] macros) => new DelegateMacroLibrary(id => macros.FirstOrDefault(m => m.Id == id));
    private static AutomationRunResult Run(Host host, AutomationMacroDefinition macro, IMacroLibrary? library = null, CancellationToken token = default, Driver? driver = null)
        => AutomationMacroRunner.ExecuteAsync(driver ?? new Driver(), macro, () => true, _ => { }, token, macro.Target.Windows, host, library).GetAwaiter().GetResult();
    private static AutomationRunResult Run(Host host, params AutomationStep[] steps) => Run(host, Macro("kök", steps));
    private static AutomationActionResult Exec(AutomationStep step, MacroValues values, Host host) => MacroLocalCommands.Execute(step, values, host, () => { }, () => { }, default).GetAwaiter().GetResult();
    private static bool Throws(Action action, string part) { try { action(); return false; } catch (InvalidDataException ex) { return ex.Message.Contains(part, StringComparison.Ordinal); } }

    internal static void RunCases(Action<string, Action> test) {
        test("block5_var_set_and_add_undefined_negative_and_not_a_number", () => {
            var h = new Host(); var v = new MacroValues(() => "");
            Exec(Set("ad", "5"), v, h); Check(v.Get("ad") == "5", "set");
            Exec(Add("ad", "-2"), v, h); Check(v.Get("ad") == "3", "negative amount: " + v.Get("ad"));
            Exec(Add("yeni"), v, h); Check(v.Get("yeni") == "1", "undefined starts at 0, default 1");
            Exec(Add("yeni", "2,5"), v, h); Check(v.Get("yeni") == "3,5", "decimal comma: " + v.Get("yeni"));
            Exec(Set("metin", "abc"), v, h); Check(Throws(() => Exec(Add("metin"), v, h), "not a number"), "text counter");
            Check(Throws(() => Exec(Add("ad", "x"), v, h), "not a number"), "text amount");
            foreach (string bad in new[] { "tarih", "saat", "gün", "pano", "öğe", "sıra", "pil", "ağ" })
                Check(Throws(() => Exec(Set(bad, "1"), v, h), "Invalid"), "reserved " + bad);
        });
        test("block5_var_set_visible_to_following_steps_in_flow_and_run", () => {
            var steps = new[] { Set("x", "7"), Add("x"), Notify("{{x}}") };
            Check(MacroFlow.Error(steps) == null, MacroFlow.Error(steps) ?? "");
            Check(MacroFlow.Error(new[] { Notify("{{x}}"), Set("x", "1") }) != null, "used before set");
            Check(MacroFlow.Error(new[] { Set("tarih", "1") }) != null, "reserved name passes flow");
            var h = new Host(); var r = Run(h, steps); Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "8" }), r.Message);
        });
        test("block5_math_precedence_parentheses_unary_minus_and_turkish_comma", () => {
            string F(string e) => MacroBlock5.FormatNumber(MacroBlock5.Eval(e));
            Check(F("2+3*4") == "14", "precedence"); Check(F("(2+3)*4") == "20", "parentheses"); Check(F("-3+5") == "2", "unary");
            Check(F("3 - -2") == "5", "double minus"); Check(F("3,5*2") == "7", "comma"); Check(F("10/4") == "2,5", "output comma: " + F("10/4"));
            Check(F("7%4") == "3", "mod"); Check(F("0,1+0,2") == "0,3", "rounding: " + F("0,1+0,2")); Check(F("-(2+3)") == "-5", "unary paren"); Check(F("0*-1") == "0", "negative zero");
        });
        test("block5_turkish_thousands_and_decimal_numbers_bug3", () => {
            Check(MacroBlock5.TryNumber("1.250", out double n1) && Math.Abs(n1 - 1250.0) < 1e-9, "1.250 -> " + n1);
            Check(MacroBlock5.TryNumber("0.250", out double n2) && Math.Abs(n2 - 0.25) < 1e-9, "0.250 -> " + n2);
            Check(MacroBlock5.TryNumber("1.234,56", out double n3) && Math.Abs(n3 - 1234.56) < 1e-9, "1.234,56 -> " + n3);
            Check(MacroBlock5.TryNumber("1234.56", out double n4) && Math.Abs(n4 - 1234.56) < 1e-9, "1234.56 -> " + n4);
            Check(MacroBlock5.TryNumber("12,5", out double n5) && Math.Abs(n5 - 12.5) < 1e-9, "12,5 -> " + n5);
            Check(MacroBlock5.FormatNumber(MacroBlock5.Eval("1.250 + 12,5")) == "1262,5", "eval 1.250 + 12,5");
            Check(MacroBlock5.FormatNumber(MacroBlock5.Eval("1.250 * 2")) == "2500", "eval 1.250 * 2");
            Check(MacroBlock5.FormatNumber(MacroBlock5.Eval("1.234,56 * 2")) == "2469,12", "eval 1.234,56 * 2");
        });
        test("block5_system_macro_flow_markers_ready_bug2", () => {
            var sys = new AutomationMacroDefinition {
                Id = "sys-flow-markers", Name = "System Flow Markers",
                ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Target = new(AutomationTechnology.System),
                Steps = new() {
                    Set("x", "5"),
                    If("greater", "x", "2"),
                    new(WindowsStepKind.LoopBegin, null, "{\"kind\":\"repeat\",\"count\":2}"),
                    Set("y", "1"),
                    new(WindowsStepKind.LoopEnd, null),
                    new(WindowsStepKind.Else, null),
                    new(WindowsStepKind.TimeLimitBegin, null, "{\"seconds\":5}"),
                    Set("y", "0"),
                    new(WindowsStepKind.TimeLimitEnd, null),
                    EndIf
                }
            };
            AutomationMacroStore.Validate(sys);
            Check(sys.IsReady, "System macro with flow markers must be ready");
            var res = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), sys, () => true, _ => { }, CancellationToken.None, null, new Host()).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified, "System flow markers run failed: " + res.Message);
        });
        test("block5_submacro_inherits_caller_variables_bug8", () => {
            string path = Path.Combine(Path.GetTempPath(), "ct-submacro-" + Guid.NewGuid().ToString("N") + ".system.json");
            try {
                var caller = new AutomationMacroDefinition {
                    Id = "sys-caller", Name = "Caller",
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("paylasilan", "merhaba"), Call("sys-callee", "sonuc") }
                };
                var callee = new AutomationMacroDefinition {
                    Id = "sys-callee", Name = "Callee",
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Notify("{{paylasilan}}") }
                };
                var standaloneBad = new AutomationMacroDefinition {
                    Id = "sys-bad", Name = "Bad",
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Notify("{{bilinmeyen}}") }
                };
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                var json = System.Text.Json.JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { caller, callee } }, jsonOpts);
                File.WriteAllText(path, json);
                var store = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(store.Error == null, "Expected caller+callee to validate: " + store.Error);
                Check(store.Definitions.Single(d => d.Id == "sys-callee").IsReady, "Callee must be ready with inherited variable");
                bool rejected = false;
                try { AutomationMacroStore.Validate(standaloneBad); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Standalone macro with unknown variable must still be rejected");
            } finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
        });
        test("block5_store_delete_only_provider_rejected_preserves_disk_and_memory_fix19", () => {
            string path = Path.Combine(Path.GetTempPath(), "ct-fix19-only-" + Guid.NewGuid().ToString("N") + ".system.json");
            try {
                var caller = new AutomationMacroDefinition {
                    Id = "caller", Name = "Caller", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("shared", "deger"), Call("callee", "res") }
                };
                var callee = new AutomationMacroDefinition {
                    Id = "callee", Name = "Callee", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Notify("{{shared}}") }
                };
                var unrelated = new AutomationMacroDefinition {
                    Id = "unrelated", Name = "Unrelated", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("u", "1"), Notify("{{u}}") }
                };
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { caller, callee, unrelated } }, jsonOpts));
                byte[] beforeBytes = File.ReadAllBytes(path);
                var store = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(store.Error == null && store.Definitions.Count == 3, "Initial load failed: " + store.Error);
                string? error = null;
                try { store.Delete("caller"); } catch (InvalidDataException ex) { error = ex.Message; }
                Check(error != null && (error.Contains("callee", StringComparison.OrdinalIgnoreCase)) && error.Contains("shared", StringComparison.Ordinal),
                    "Expected delete rejection naming callee and shared, got: " + error);
                Check(beforeBytes.SequenceEqual(File.ReadAllBytes(path)), "Disk file must not change on rejected delete");
                Check(store.Definitions.Count == 3, "In-memory definitions must remain intact after rejected delete");
                var reopened = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(reopened.Error == null && reopened.Definitions.Count == 3, "Reopened store failed: " + reopened.Error);
            } finally { try { if (File.Exists(path)) File.Delete(path); if (File.Exists(path + ".lock")) File.Delete(path + ".lock"); } catch { } }
        });
        test("block5_store_delete_one_of_two_providers_succeeds_and_reopens_fix19", () => {
            string path = Path.Combine(Path.GetTempPath(), "ct-fix19-two-" + Guid.NewGuid().ToString("N") + ".system.json");
            try {
                var callerA = new AutomationMacroDefinition {
                    Id = "callerA", Name = "CallerA", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("shared", "a"), Call("callee", "resA") }
                };
                var callerB = new AutomationMacroDefinition {
                    Id = "callerB", Name = "CallerB", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("shared", "b"), Call("callee", "resB") }
                };
                var callee = new AutomationMacroDefinition {
                    Id = "callee", Name = "Callee", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Notify("{{shared}}") }
                };
                var unrelated = new AutomationMacroDefinition {
                    Id = "unrelated", Name = "Unrelated", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("u", "ok"), Notify("{{u}}") }
                };
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { callerA, callerB, callee, unrelated } }, jsonOpts));
                var store = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(store.Error == null && store.Definitions.Count == 4, "Initial load failed: " + store.Error);
                store.Delete("callerA");
                var reopened = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(reopened.Error == null && reopened.Definitions.Count == 3, "Reopen after deleting callerA failed: " + reopened.Error);
                Check(reopened.Definitions.Single(d => d.Id == "callee").IsReady, "Callee must stay ready while callerB provides shared");
                byte[] beforeSecondDelete = File.ReadAllBytes(path);
                string? error = null;
                try { reopened.Delete("callerB"); } catch (InvalidDataException ex) { error = ex.Message; }
                Check(error != null && error.Contains("callee", StringComparison.OrdinalIgnoreCase) && error.Contains("shared", StringComparison.Ordinal),
                    "Deleting last provider callerB must be rejected, got: " + error);
                Check(beforeSecondDelete.SequenceEqual(File.ReadAllBytes(path)), "Disk file must not change after rejected second delete");
                Check(reopened.Definitions.Count == 3, "Memory count must stay 3 after rejected second delete");
            } finally { try { if (File.Exists(path)) File.Delete(path); if (File.Exists(path + ".lock")) File.Delete(path + ".lock"); } catch { } }
        });
        test("block5_submacro_per_callsite_validation_rejects_missing_caller_fix21", () => {
            string path = Path.Combine(Path.GetTempPath(), "ct-fix21-" + Guid.NewGuid().ToString("N") + ".system.json");
            string path3 = Path.Combine(Path.GetTempPath(), "ct-fix21-3lvl-" + Guid.NewGuid().ToString("N") + ".system.json");
            try {
                var jsonOpts = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
                var callerA = new AutomationMacroDefinition {
                    Id = "callerA", Name = "CallerA", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("shared", "ok"), Call("callee", "resA") }
                };
                var callee = new AutomationMacroDefinition {
                    Id = "callee", Name = "Callee", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("local", "L"), Notify("{{shared}} {{local}}") }
                };
                File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { callerA, callee } }, jsonOpts));
                var store = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(store.Error == null && store.Definitions.Count == 2, "Initial callerA+callee failed: " + store.Error);

                var callerBBad = new AutomationMacroDefinition {
                    Id = "callerB", Name = "CallerB", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Call("callee", "resB") }
                };
                byte[] beforeBad = File.ReadAllBytes(path);
                string? badErr = null;
                try { store.Save(callerBBad); } catch (InvalidDataException ex) { badErr = ex.Message; }
                Check(badErr != null && badErr.Contains("callerB", StringComparison.Ordinal) && badErr.Contains("shared", StringComparison.Ordinal),
                    "Expected per-callsite error naming callerB and shared, got: " + badErr);
                Check(beforeBad.SequenceEqual(File.ReadAllBytes(path)) && store.Definitions.Count == 2, "Failed save must keep callerA+callee intact");

                var callerBGood = new AutomationMacroDefinition {
                    Id = "callerB", Name = "CallerB", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("shared", "ok2"), Call("callee", "resB") }
                };
                store.Save(callerBGood);
                var reopened = new AutomationMacroStore(path, AutomationTechnology.System);
                Check(reopened.Error == null && reopened.Definitions.Count == 3 && reopened.Definitions.Single(d => d.Id == "callee").IsReady,
                    "Save with fixed callerB must succeed and reopen cleanly: " + reopened.Error);

                // 3-level chain: rootGood -> mid -> leaf; adding rootBad without 'deep' must fail.
                var rootGood = new AutomationMacroDefinition {
                    Id = "rootGood", Name = "RootGood", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("deep", "D"), Call("mid", "r1") }
                };
                var mid = new AutomationMacroDefinition {
                    Id = "mid", Name = "Mid", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Set("midVal", "M"), Call("leaf", "r2") }
                };
                var leaf = new AutomationMacroDefinition {
                    Id = "leaf", Name = "Leaf", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Notify("{{deep}} {{midVal}}") }
                };
                File.WriteAllText(path3, System.Text.Json.JsonSerializer.Serialize(new { Version = 2, Technology = "System", Macros = new[] { rootGood, mid, leaf } }, jsonOpts));
                var store3 = new AutomationMacroStore(path3, AutomationTechnology.System);
                Check(store3.Error == null && store3.Definitions.Count == 3, "3-level valid chain failed: " + store3.Error);
                var rootBad = new AutomationMacroDefinition {
                    Id = "rootBad", Name = "RootBad", ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    Target = new(AutomationTechnology.System),
                    Steps = new() { Call("mid", "rBad") }
                };
                string? bad3Err = null;
                try { store3.Save(rootBad); } catch (InvalidDataException ex) { bad3Err = ex.Message; }
                Check(bad3Err != null && bad3Err.Contains("rootBad", StringComparison.Ordinal) && bad3Err.Contains("mid", StringComparison.Ordinal)
                    && bad3Err.Contains("leaf", StringComparison.Ordinal) && bad3Err.Contains("deep", StringComparison.Ordinal),
                    "Expected 3-level call-chain error, got: " + bad3Err);
            } finally {
                foreach (var f in new[] { path, path + ".lock", path3, path3 + ".lock" })
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
        });
        test("block5_math_division_by_zero_invalid_characters_and_non_number_slots", () => {
            Check(Throws(() => MacroBlock5.Eval("1/0"), "Division by zero"), "div"); Check(Throws(() => MacroBlock5.Eval("5%0"), "Division by zero"), "mod");
            foreach (string bad in new[] { "2+a", "2**3", "(1", "1)", "", "3 4", "Math.Abs(1)", "1;2", "2^3", "0x10", "1e3" }) Check(Throws(() => MacroBlock5.Eval(bad), ""), "accepted " + bad);
            var h = new Host(); var r = Run(h, Set("a", "abc"), Calc("{{a}}+1")); Check(r.Status == AutomationStatus.Failed, "slot not a number: " + r.Status);
            var ok = Run(h, Set("a", "3,5"), Calc("{{a}}+1"), Notify("{{sonuç1}}")); Check(ok.Status == AutomationStatus.Verified && h.Notices.Last() == "4,5", ok.Message);
        });
        test("block5_stopwatch_start_read_stop_resume_reset_with_fake_clock", () => {
            var h = new Host(); var v = new MacroValues(() => "");
            Exec(Watch("başlat"), v, h); h.Now += TimeSpan.FromSeconds(75);
            Exec(Watch("oku", "t"), v, h); Check(v.Get("t") == "01:15" && v.Get("t_sn") == "75", v.Get("t") + "/" + v.Get("t_sn"));
            Exec(Watch("durdur", "t"), v, h); h.Now += TimeSpan.FromSeconds(100);
            Exec(Watch("oku", "t"), v, h); Check(v.Get("t_sn") == "75", "stopped keeps time");
            Exec(Watch("başlat"), v, h); h.Now += TimeSpan.FromSeconds(10); Exec(Watch("oku", "t"), v, h); Check(v.Get("t") == "01:25", "resume: " + v.Get("t"));
            Exec(Watch("sıfırla"), v, h); Check(Throws(() => Exec(Watch("oku", "t"), v, h), "does not exist"), "read after reset");
            Check(h.Watches.Reset("k") == false, "reset twice");
        });
        test("block5_stopwatch_shared_between_macros_and_flow_knows_seconds_value", () => {
            var h = new Host();
            Check(Run(h, Watch("başlat")).Status == AutomationStatus.Verified, "start");
            h.Now += TimeSpan.FromSeconds(5);
            var steps = new[] { Watch("oku", "t"), Notify("{{t}}/{{t_sn}}") };
            Check(MacroFlow.Error(steps) == null, MacroFlow.Error(steps) ?? ""); Check(Run(h, steps).Status == AutomationStatus.Verified && h.Notices.Last() == "00:05/5", "other macro reads");
            Check(MacroFlow.Error(new[] { Watch("başlat", "t"), Notify("{{t_sn}}") }) != null, "seconds exists for start");
        });
        test("block5_system_info_values_from_fake_provider_and_not_valid_output_names", () => {
            var h = new Host(); var r = Run(h, Notify("{{pil}}|{{şarjda}}|{{ağ}}|{{öndeki}}"));
            Check(r.Status == AutomationStatus.Verified && h.Notices.Last() == "85|hayır|bağlı|msedge", r.Message + h.Notices.LastOrDefault());
            h.Info.Pil = "yok"; h.Info.Sarj = "evet"; h.Info.Ag = "bağlı değil"; Run(h, Notify("{{pil}}|{{şarjda}}|{{ağ}}")); Check(h.Notices.Last() == "yok|evet|bağlı değil", h.Notices.Last());
            Check(!MacroValues.ValidName("pil") && !MacroValues.ValidName("öndeki"), "reserved");
            var values = new MacroValues(() => ""); values.SystemInfo = new FakeInfo(); Check(!values.Snapshot().ContainsKey("pil"), "snapshot must not read system info");
        });
        test("block5_greater_less_numeric_and_unknown_when_not_a_number", () => {
            var h = new Host();
            var low = Run(h, If("less", "pil", "20"), Notify("düşük"), EndIf); Check(low.Status == AutomationStatus.Verified && h.Notices.Count == 0, "85 < 20 is no");
            h.Info.Pil = "19"; Run(h, If("less", "pil", "20"), Notify("düşük"), EndIf); Check(h.Notices.SequenceEqual(new[] { "düşük" }), "19 < 20");
            Run(h, Set("x", "3,5"), If("greater", "x", "3"), Notify("büyük"), EndIf); Check(h.Notices.Last() == "büyük", "3,5 > 3");
            h.Notices.Clear(); h.Info.Pil = "yok";
            var unknown = Run(h, If("less", "pil", "20"), Notify("evet"), new AutomationStep(WindowsStepKind.Else, null), Notify("hayır"), EndIf);
            Check(unknown.Status == AutomationStatus.Failed && h.Notices.Count == 0 && unknown.Message.Contains("Could not read condition"), "unknown must stop, not 'no': " + unknown.Status + unknown.Message);
            var badArg = Run(h, Set("x", "5"), If("greater", "x", "abc"), Notify("evet"), EndIf); Check(badArg.Status == AutomationStatus.Failed, "non-number argument");
            Check(MacroFlow.Error(new[] { If("greater", "yok", "1"), EndIf }) != null, "unknown value name"); Check(MacroFlow.Error(new[] { If("less", "pil", "1"), EndIf }) == null, "builtin name");
        });
        test("block5_macro_run_nested_three_levels_ok_four_rejected_before_start", () => {
            var h = new Host();
            var d = Macro("D", Notify("D")); var c = Macro("C", Call("D"), Notify("C")); var b = Macro("B", Call("C"), Notify("B")); var a = Macro("A", Call("B"), Notify("A"));
            var ok = Run(h, a, Library(a, b, c, d)); Check(ok.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "D", "C", "B", "A" }), ok.Message + string.Join("|", h.Notices));
            h.Notices.Clear(); var e = Macro("E", Notify("E")); d = Macro("D", Call("E"), Notify("D"));
            var deep = Run(h, a, Library(a, b, c, d, e)); Check(deep.Status == AutomationStatus.Failed && h.Notices.Count == 0 && deep.Message.Contains("3 levels"), "depth 4: " + deep.Message);
        });
        test("block5_macro_run_cycle_rejected_before_any_step", () => {
            var h = new Host(); var driver = new Driver();
            var a = Macro("A", Notify("A önce"), Call("B")); var b = Macro("B", Notify("B"), Call("A"));
            var r = Run(h, a, Library(a, b), driver: driver); Check(r.Status == AutomationStatus.Failed && r.Message.Contains("recursively") && h.Notices.Count == 0 && driver.Calls == 0, r.Message);
            var self = Macro("S", Call("S")); Check(Run(h, self, Library(self)).Message.Contains("recursively"), "self call");
            var skipped = Macro("K", Call("K")); skipped.Steps[0] = skipped.Steps[0] with { Skip = true }; skipped.Steps.Add(Notify("ok"));
            Check(Run(h, skipped, Library(skipped)).Status == AutomationStatus.Verified, "skipped step is not a call");
        });
        test("block5_macro_run_result_values_tamam_durdu_and_failure_stops_caller", () => {
            var h = new Host();
            var okMacro = Macro("ok", Notify("içerde")); var stopMacro = Macro("dur", Local("flow.stop", null, ("mesaj", "dur"))); var failMacro = Macro("hata", Wait("1"));
            var lib = Library(okMacro, stopMacro, failMacro);
            var r = Run(h, Macro("üst", Call("ok", "r1"), Call("dur", "r2"), Notify("{{r1}}/{{r2}}")), lib);
            Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "içerde", "tamam/durdu" }), r.Message + string.Join("|", h.Notices));
            h.Notices.Clear(); var failed = Run(h, Macro("üst2", Call("hata", "r3"), Notify("sürdü")), lib);
            Check(failed.Status == AutomationStatus.Failed && h.Notices.Count == 0 && failed.Message.Contains("failed"), "caller must stop: " + failed.Message);
            var values = new MacroValues(() => ""); var step = Call("hata", "r3");
            var direct = MacroBlock5.RunMacro(step, SystemCommandCall.TryParse(step.Text, out var call, out _) ? call : null!, values, new Driver(), h, lib, new(0, new[] { "kök" }, new Dictionary<string, string>()), () => true, _ => { }, default).GetAwaiter().GetResult();
            Check(direct.Status == AutomationStatus.Failed && values.Get("r3") == "başarısız", "result value is written before the caller stops");
            var missing = Run(h, Macro("üst3", Call("yok")), lib); Check(missing.Status == AutomationStatus.Failed, "missing macro");
        });
        test("block5_macro_run_values_copied_in_outputs_not_returned_and_log_lines", () => {
            var h = new Host(); var emitted = new List<string>();
            var callee = Macro("c", Notify("{{x}}"), Calc("2+2", "iç"));
            var withValue = AutomationMacroRunner.ExecuteAsync(new Driver(), callee, () => true, emitted.Add, default, callee.Target.Windows, h, null, new MacroCallContext(1, new[] { "kök", "c" }, new Dictionary<string, string> { ["x"] = "kopya" })).GetAwaiter().GetResult();
            Check(withValue.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "kopya" }), "values copied: " + withValue.Message);
            var pure = Macro("c", Calc("2+2", "iç")); var caller = Macro("k", Call("c"), Notify("{{iç}}")); caller.Steps.Insert(0, Set("x", "1"));
            emitted.Clear(); var lib = Library(caller, pure);
            var r = AutomationMacroRunner.ExecuteAsync(new Driver(), caller, () => true, emitted.Add, default, caller.Target.Windows, h, lib).GetAwaiter().GetResult();
            Check(r.Status == AutomationStatus.Failed, "callee output leaked to caller: " + r.Status);
            Check(emitted.Any(e => e.Contains("macro call: Makro c started")) && emitted.Any(e => e.Contains("macro call: Makro c finished")), string.Join("|", emitted));
        });
        test("block5_macro_run_cancellation_and_command_mode_close_propagate", () => {
            var h = new Host(); var blocker = Macro("b", Wait("3")); var caller = Macro("a", Call("b", "r"), Notify("sürdü"));
            using var cts = new CancellationTokenSource(); cts.CancelAfter(200);
            var r = Run(h, caller, Library(caller, blocker), cts.Token); Check(r.Status == AutomationStatus.Cancelled && h.Notices.Count == 0, "cancel: " + r.Status + r.Message);
            bool open = true; var lib = Library(caller, blocker);
            var task = Task.Run(() => AutomationMacroRunner.ExecuteAsync(new Driver(), caller, () => open, _ => { }, default, caller.Target.Windows, h, lib).GetAwaiter().GetResult());
            Thread.Sleep(150); open = false; Check(task.Wait(5000), "command mode close did not stop the pair");
            Check(task.Result.Status == AutomationStatus.Cancelled && h.Notices.Count == 0, "command mode: " + task.Result.Status);
        });
        test("block5_macro_run_same_technology_and_flow_validation", () => {
            Check(MacroFlow.Error(new[] { Call("x", "r"), Notify("{{r}}") }) == null, "output readable"); Check(Throws(() => { var c = new SystemCommandCall("macro.run", new() { ["macroId"] = "{{a}}" }); if (SystemCommandRegistry.Validate(c) is { } e) throw new InvalidDataException(e); }, "cannot be a variable"), "template id");
            Check(SystemCommandRegistry.Find("macro.run") != null && SystemCommandRegistry.Find("stopwatch") != null && SystemCommandRegistry.Find("math.eval") != null, "registry");
        });
        test("block5_repeat_rules_per_command", () => {
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, Add("n").Text) == null, "var.add repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 3, Calc("1+1").Text) == null, "math repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 2, Call("x").Text) != null, "macro.run not repeatable");
            Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.No, 2, Watch("durdur", "t").Text) != null, "stopwatch not repeatable");
        });
        test("subwave_3b_skipped_break_continue_and_nested_loop_5000_cap_fix11_12", () => {
            var h = new Host();
            var loopRep = (int n) => new AutomationStep(WindowsStepKind.LoopBegin, null, "{\"kind\":\"repeat\",\"count\":" + n + "}");
            var loopEnd = new AutomationStep(WindowsStepKind.LoopEnd, null);
            var brk = Local("flow.break");
            var cont = Local("flow.continue");

            // #11: Atlanmış Break ve Continue yan etki üretmemeli
            var mSkip = Macro("skip_bc",
                loopRep(3),
                    brk with { Skip = true },
                    cont with { Skip = true },
                    Add("sayac"),
                loopEnd);
            var rSkip = Run(h, mSkip);
            Check(rSkip.Status == AutomationStatus.Verified && rSkip.Steps.Count(s => s.Message.StartsWith("sayac = ", StringComparison.Ordinal)) == 3,
                $"Atlanan Break/Continue döngüyü kesmemeli; status={rSkip.Status}, msg={rSkip.Message}");

            // #11: İç içe döngüde etkin break yalnız iç döngüyü kesmeli, if içindeki yanlış dal break'i çalışmamalı
            var mNested = Macro("nested_bc",
                Set("d", "0"),
                loopRep(2),
                    Add("d"),
                    Set("ic", "0"),
                    loopRep(3),
                        new(WindowsStepKind.IfBegin, null, "{\"kind\":\"equals\",\"value\":\"d\",\"arg\":\"999\",\"not\":false}"),
                            brk,
                        EndIf,
                        Add("ic"),
                        new(WindowsStepKind.IfBegin, null, "{\"kind\":\"equals\",\"value\":\"ic\",\"arg\":\"2\",\"not\":false}"),
                            brk,
                        EndIf,
                        Add("sonra"),
                    loopEnd,
                loopEnd);
            var rNested = Run(h, mNested);
            Check(rNested.Status == AutomationStatus.Verified
                && rNested.Steps.Count(s => s.Message.StartsWith("ic = ", StringComparison.Ordinal)) == 4
                && rNested.Steps.Count(s => s.Message.StartsWith("sonra = ", StringComparison.Ordinal)) == 2,
                $"İç içe Break/If dalı tur sayıları hatalı; status={rNested.Status}, msg={rNested.Message}");

            // #12: İç içe repeat(100) x forEach(50) -> 100 * 50 = 5000 adım sınırı içinde geçer; 51 öğede 5001. adımda Failed
            var lines50 = string.Join("\n", Enumerable.Range(1, 50).Select(i => "x" + i));
            var lines51 = string.Join("\n", Enumerable.Range(1, 51).Select(i => "x" + i));
            var forEachItems = new AutomationStep(WindowsStepKind.LoopBegin, null, "{\"kind\":\"forEach\",\"source\":\"lines\",\"value\":\"liste\"}") { Output = "kalem" };
            var m5000 = Macro("cap_5000",
                Set("liste", lines50),
                loopRep(100),
                    forEachItems,
                        Set("son", "{{kalem}}"),
                    loopEnd,
                loopEnd);
            var r5000 = Run(h, m5000);
            Check(r5000.Status == AutomationStatus.Verified, $"Tam 5000 adım geçmeli; got={r5000.Status}: {r5000.Message}");

            var m5001 = Macro("cap_5001",
                Set("liste", lines51),
                loopRep(100),
                    forEachItems,
                        Set("son", "{{kalem}}"),
                    loopEnd,
                loopEnd);
            var r5001 = Run(h, m5001);
            Check(r5001.Status == AutomationStatus.Failed && r5001.Message.Contains("5000", StringComparison.Ordinal),
                $"5001. adımda Failed dönmeli; got={r5001.Status}: {r5001.Message}");

            // Boş liste + erken break + iki bağımsız ardışık döngü > 5000
            var mEmpty = Macro("cap_empty", Set("liste", ""), forEachItems, Set("son", "{{kalem}}"), loopEnd);
            Check(Run(h, mEmpty).Status == AutomationStatus.Verified, "Boş liste Verified olmalı.");
            var lines30 = string.Join("\n", Enumerable.Range(1, 30).Select(i => "y" + i));
            var mTwoSeq = Macro("cap_two_seq",
                Set("liste", lines30),
                loopRep(100), forEachItems, Set("a", "{{kalem}}"), loopEnd, loopEnd,
                loopRep(100), forEachItems, Set("b", "{{kalem}}"), loopEnd, loopEnd);
            var rTwoSeq = Run(h, mTwoSeq);
            Check(rTwoSeq.Status == AutomationStatus.Verified, "İki bağımsız döngü ortak kotaya takılmamalı: " + rTwoSeq.Message);
        });
        test("subwave_3b_skipped_timelimit_var_empty_while_and_keyboard_render_fix22_23_24", () => {
            var h = new Host();
            var tlBegin = new AutomationStep(WindowsStepKind.TimeLimitBegin, null, "{\"seconds\":30}");
            var tlEnd = new AutomationStep(WindowsStepKind.TimeLimitEnd, null);

            // #22: Atlanan süre grubunun yeni çıktısı sızmamalı; önceden tanımlı değişken korunmalı; etkin grup taşımalı
            var errSkippedNew = MacroFlow.Error(new[] { tlBegin with { Skip = true }, Set("yalnizIcerde", "1"), tlEnd, Notify("{{yalnizIcerde}}") });
            Check(errSkippedNew != null, "Atlanan süre grubundaki yeni değişken sonraki adımda reddedilmeli.");

            var errSkippedPre = MacroFlow.Error(new[] { Set("onceden", "A"), tlBegin with { Skip = true }, Set("onceden", "B"), tlEnd, Notify("{{onceden}}") });
            Check(errSkippedPre == null, "Atlanan süre grubundan önceki aynı adlı değişken korunmalı: " + errSkippedPre);

            var errActive = MacroFlow.Error(new[] { tlBegin, Set("icerden", "1"), tlEnd, Notify("{{icerden}}") });
            Check(errActive == null, "Etkin süre grubunun değişkeni sonraki adıma taşınmalı: " + errActive);

            // #23: flow.while boş/boşluk değişken adıyla reddedilmeli; geçerli değişken ve değişken gerektirmeyen koşullar geçmeli
            var whileEnd = Local("flow.endWhile");
            foreach (string kind in new[] { "equals", "empty", "greater" }) {
                var badW = new[] { Local("flow.while", null, ("conditionKind", kind), ("value", "   "), ("arg", "1")), whileEnd };
                Check(MacroFlow.Error(badW) != null, $"flow.while {kind} boş değişken adıyla reddedilmeli.");
            }
            var goodEmptyValW = new[] { Set("v", ""), Local("flow.while", null, ("conditionKind", "empty"), ("value", "v"), ("maxRounds", "2")), whileEnd };
            Check(MacroFlow.Error(goodEmptyValW) == null, "Değeri boş metin olan geçerli değişken adı kabul edilmeli.");
            var goodNoVarW = new[] { Local("flow.while", null, ("conditionKind", "foregroundApp"), ("arg", "notepad.exe"), ("maxRounds", "2")), whileEnd };
            Check(MacroFlow.Error(goodNoVarW) == null, "Değişken gerektirmeyen while koşulu kabul edilmeli.");

            // #24: TypeText içinde eksik değişken adım hata sınırında yakalanmalı (geçmiş korunur, tuş gönderilmez)
            var drv = new Driver();
            var mKb = Macro("kb_missing_var",
                Notify("ilk"),
                new(WindowsStepKind.TypeText, null, "selam {{olmayan}}"));
            var rKb = Run(h, mKb, driver: drv);
            Check(rKb.Status == AutomationStatus.Failed
                && rKb.Steps.Count == 2
                && rKb.Steps[0].Status == AutomationStatus.Verified
                && rKb.Steps[1].Status == AutomationStatus.Failed
                && drv.Calls == 0,
                $"#24: ilk adım Verified, ikinci adım Failed ve 0 sürücü çağrısı olmalı; status={rKb.Status}, steps={rKb.Steps.Count}, calls={drv.Calls}");
        });
        test("subwave_3b_run_budget_delay_and_submacro_stop_vs_timeout_fix20_25", () => {
            // #20: ComputeRunDeadlineMs bütçe kontrolü
            Check(WindowsMacroService.ComputeRunDeadlineMs(new[] { Wait("s:119") }, out var err119) == 120000 && err119 == null, "119s geçmeli: " + err119);
            WindowsMacroService.ComputeRunDeadlineMs(new[] { Wait("s:121") }, out var err121);
            Check(err121 != null && err121.Contains("120s", StringComparison.Ordinal), "121s reddedilmeli: " + err121);
            WindowsMacroService.ComputeRunDeadlineMs(new[] { Wait("s:900") }, out var err15m);
            Check(err15m != null, "15m (s:900) reddedilmeli.");
            var wrapped = new[] { new AutomationStep(WindowsStepKind.TimeLimitBegin, null, "{\"seconds\":60}"), Wait("s:900"), new AutomationStep(WindowsStepKind.TimeLimitEnd, null) };
            WindowsMacroService.ComputeRunDeadlineMs(wrapped, out var errWrap);
            Check(errWrap == null, "60s süre grubu içindeki 15m bekleme geçmeli: " + errWrap);
            var psCall = Local("script.powershell", null, ("timeoutSec", "60"));
            Check(WindowsMacroService.ComputeRunDeadlineMs(new[] { psCall }, out var errPs) == 185000 && errPs == null, "script.powershell özel bütçesi korunmalı.");

            // #25: Bilinçli durdurma üst makroyu durdurmaz; TimeLimitExpired üst makroyu Failed ile durdurur; Cancelled yayılır
            var h = new Host();
            var stopMacro = Macro("delib_stop", Local("flow.stop", null, ("mesaj", "bilincli")));
            var timeoutMacro = Macro("tl_expired",
                new(WindowsStepKind.TimeLimitBegin, null, "{\"seconds\":1}"),
                Wait("3"),
                new(WindowsStepKind.TimeLimitEnd, null));
            var lib = Library(stopMacro, timeoutMacro);

            var rDelib = Run(h, Macro("parent_delib", Call("delib_stop", "r"), Notify("devam={{r}}")), lib);
            Check(rDelib.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "devam=durdu" }),
                $"Bilinçli durdurmada üst makro devam etmeli; status={rDelib.Status}, notices={string.Join(",", h.Notices)}");

            h.Notices.Clear();
            var rTimeout = Run(h, Macro("parent_tl", Call("tl_expired", "r"), Notify("surmemeli")), lib);
            Check(rTimeout.Status == AutomationStatus.Failed && rTimeout.StopReason == MacroStopReason.TimeLimitExpired && h.Notices.Count == 0,
                $"Süre dolumunda üst makro Failed/TimeLimitExpired ile durmalı; status={rTimeout.Status}, reason={rTimeout.StopReason}, notices={h.Notices.Count}");
        });
    }
}
