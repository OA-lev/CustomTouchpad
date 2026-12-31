using System.Drawing;
using System.Text.Json;
namespace CustomTouchpad;
internal static class MacroValuesVerification
{
    private sealed class Host : IMacroLocalHost {
        internal string? Pano = "pano", Answer = "cevap"; internal List<string> Notices = new();
        public string? ClipboardText() => Pano;
        public void SetClipboard(string text) => Pano = text;
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult(Answer);
        public void Notify(string title, string text) => Notices.Add(text);
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }
    private sealed class Driver : IAutomationDriver {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        internal int Calls;
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, Point p, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token) { Calls++; return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "test", true)); }
    }
    internal static void RunCases(Action<string, Action> test, string folder) {
        void Check(bool b, string m) { if (!b) throw new InvalidOperationException(m); }
        AutomationStep Local(string id, string? output = null, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Output = output };
        AutomationStep If(string kind = "empty", string name = "metin1", string arg = "") => new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition(kind, name, arg)));
        var otherwise = new AutomationStep(WindowsStepKind.Else, null); var end = new AutomationStep(WindowsStepKind.EndIf, null);
        AutomationRunResult Run(Host host, params AutomationStep[] steps) {
            var p = AutomationMapping.FromWindows(WindowsVerification.Plan()); p.Steps = steps.ToList();
            return AutomationMacroRunner.ExecuteAsync(new Driver(), p, () => true, _ => { }, default, p.Target.Windows, host).GetAwaiter().GetResult();
        }
        test("values_render_defined_escape_and_turkish", () => {
            var v = new MacroValues(() => "p"); v.Set("metin1", "şğıİöçü");
            Check(v.Render("{{metin1}} {{{{x}} {{pano}}") == "şğıİöçü {{x}} p", "render");
            Check(v.Render("{{tarih}}").Length == 10 && v.Render("{{saat}}").Length == 5, "builtins");
        });
        test("values_undefined_draft_and_run_zero_send", () => {
            var s = Local("notify.show", null, ("metin", "{{yok}}"));
            Check(MacroFlow.Error(new[] { s })!.Contains("'yok'"), "draft allowed");
            var h = new Host(); var r = Run(h, s); Check(r.Status == AutomationStatus.Failed && h.Notices.Count == 0, "sent");
        });
        test("values_render_json_quotes_newlines", () => {
            var h = new Host(); var r = Run(h, Local("text.template", "metin1", ("template", "a\"b\nç")), Local("notify.show", null, ("metin", "{{metin1}}")));
            Check(r.Status == AutomationStatus.Verified && h.Notices.Single() == "a\"b\nç", r.Message);
        });
        foreach (bool empty in new[] { true, false }) test("flow_branch_" + empty, () => {
            var h = new Host(); var r = Run(h, Local("text.template", "metin1", ("template", empty ? "" : "a")), If(), Local("notify.show", null, ("metin", "evet")), otherwise, Local("notify.show", null, ("metin", "hayır")), end);
            Check(r.Status == AutomationStatus.Verified && h.Notices.Single() == (empty ? "evet" : "hayır") && r.Steps.Any(s => s.Message == "outside branch" && !s.Sent), r.Message);
        });
        test("flow_unknown_stops_not_else", () => {
            var h = new Host(); var r = Run(h, If("foregroundApp"), otherwise, Local("notify.show", null, ("metin", "yanlış")), end);
            Check(r.Status == AutomationStatus.Failed && r.Message.Contains("Could not read condition") && h.Notices.Count == 0, r.Message);
        });
        test("flow_three_levels_and_imbalance", () => {
            var source = new[] { Local("text.template", "metin1", ("template", "")), If(), If(), If(), end, end, end };
            Check(MacroFlow.Error(source) == null && MacroFlow.Error(source.Prepend(If())) != null && MacroFlow.Error(new[] { otherwise }) != null, "nesting");
        });
        test("flow_sibling_output_not_in_scope", () => {
            var s = new[] { Local("text.template", "metin1", ("template", "")), If(), Local("text.template", "yanıt1", ("template", "x")), otherwise, Local("notify.show", null, ("metin", "{{yanıt1}}")), end };
            Check(MacroFlow.Error(s)!.Contains("yanıt1"), "sibling leaked");
        });
        test("flow_skipped_if_whole_group", () => {
            var h = new Host(); var r = Run(h, If() with { Skip = true }, Local("notify.show", null, ("metin", "evet")), otherwise, Local("notify.show", null, ("metin", "hayır")), end);
            Check(r.Status == AutomationStatus.Verified && h.Notices.Count == 0, r.Message);
        });
        test("condition_turkish_case", () => { var v = new MacroValues(() => null); v.Set("metin1", "İSTANBUL"); Check(new MacroCondition("equals", "metin1", "istanbul").Evaluate(v) == true, "culture"); });
        test("clean_paragraph_hyphen_turkish", () => Check(MacroLocalCommands.Clean("Türk-\nçe  yazı\nsonu\n\nparagraf", "hepsi") == "Türkçe yazı sonu\n\nparagraf", "clean"));
        test("local_ask_answer_cancel_and_deadline", () => {
            var h = new Host(); var v = new MacroValues(h.ClipboardText); int pause = 0, resume = 0;
            var s = Local("ask.text", "yanıt1");
            var r = MacroLocalCommands.Execute(s, v, h, () => pause++, () => resume++, default).GetAwaiter().GetResult();
            Check(v.Get("yanıt1") == "cevap" && pause == 1 && resume == 1, "answer/deadline");
            h.Answer = null; Check(Run(h, s).Status == AutomationStatus.Stopped, "cancel failed");
        });
        test("local_file_append_isolated_utf8", () => {
            string dir = Path.GetFullPath(Path.Combine("audit", "test-alani", "blok-2-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "not.md"); var h = new Host();
            try { var r = Run(h, Local("file.appendText", null, ("path", path), ("text", "şğİ"))); Check(r.Status == AutomationStatus.Verified && File.ReadAllText(path) == "şğİ" + Environment.NewLine && !File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239,187,191 }), r.Message); }
            finally { File.Delete(path); Directory.Delete(dir); }
        });
        test("local_file_reject_relative_and_extension", () => { var h = new Host(); foreach (string path in new[] { "a.txt", @"C:\test.exe" }) Check(Run(h, Local("file.appendText", null, ("path", path))).Status == AutomationStatus.Failed, "bad path"); });
        test("values_local_long_paragraph_not_limited_to_1024", () => {
            string text = new string('ş', 5000); var h = new Host(); var r = Run(h, Local("text.template", "metin1", ("template", text)), Local("text.clean", "metin2", ("value", "{{metin1}}"), ("mode", "hepsi")), Local("notify.show", null, ("metin", "{{metin2}}")));
            Check(r.Status == AutomationStatus.Verified && h.Notices.Single() == text, r.Message);
        });
        test("values_system_store_rejects_undefined_reference", () => {
            var p = new AutomationMacroDefinition { Name="test", Target=new(AutomationTechnology.System), Steps=new(){Local("notify.show",null,("metin","{{yok}}"))} };bool rejected=false;
            try { AutomationMacroStore.Validate(p); } catch(InvalidDataException) { rejected=true; }Check(rejected,"undefined saved");
        });
        test("local_side_effect_marked_sent_prevents_rescue_replay", () => {
            var h=new Host();var r=Run(h,Local("notify.show",null,("metin","x")));Check(r.Steps.Single().Sent,"side effect can be replayed");
        });
        test("values_output_json_roundtrip_mapping", () => {
            var p=WindowsVerification.Plan(WindowsStepKind.SystemCommand);p.Steps[0]=p.Steps[0] with { Text=new SystemCommandCall("text.template",new(){["template"]="şğ"}).ToJson(),Output="metin1" };
            string path=Path.Combine(folder,"value-output.json");var store=new WindowsMacroStore(path);store.Save(p);var loaded=new WindowsMacroStore(path);Check(loaded.Error==null&&loaded.Definitions.Single().Steps.Single().Output=="metin1"&&AutomationMapping.ToWindows(AutomationMapping.FromWindows(loaded.Definitions.Single())).Steps.Single().Output=="metin1","output lost");
        });
        test("values_old_forbidden_repeat_retained_but_not_ready", () => {
            var p=WindowsVerification.Plan(WindowsStepKind.SystemCommand);p.Steps[0]=p.Steps[0] with { Text=new SystemCommandCall("media.playPause",new()).ToJson(),Repeat=3 };
            string path=Path.Combine(folder,"value-old-repeat.json");var store=new WindowsMacroStore(path);store.Save(p);var loaded=new WindowsMacroStore(path);Check(loaded.Error==null&&loaded.Definitions.Single().Steps.Single().Repeat==3&&!loaded.Definitions.Single().IsReady,"legacy repeat broke load or became executable");
        });
        test("clean_preserves_whitespace_and_multiple_blank_paragraphs",()=>Check(MacroLocalCommands.Clean("a\nb\n \nc\n\n\nd","hepsi")=="a b\n \nc\n\n\nd","paragraph lost"));
        foreach (string id in new[] { "text.template", "notify.show", "file.appendText", "clipboard.setText", "audio.setSystemVolume", "media.next" }) test("repeat_command_yes_" + id, () => Check(StepRepetition.CommandAllowed(new SystemCommandCall(id, new()).ToJson()), id));
        foreach (string id in new[] { "ask.text", "open.app", "flow.stop", "media.playPause", "audio.toggleSystemMute", "power.keepAwake", "system.lock" }) test("repeat_command_no_" + id, () => Check(!StepRepetition.CommandAllowed(new SystemCommandCall(id, new()).ToJson()), id));
    }
}
