using System.Text;
using System.Text.Json;
namespace CustomTouchpad;

// blok-4 A: ekransız testler. Gerçek pano, gerçek saat ve gerçek bekleme yok; geçici dosyalar yalnız %TEMP% altında.
internal static class MacroBlock4Verification
{
    private sealed class FakeClipboard : IClipboardBackend
    {
        internal Dictionary<string, byte[]> Formats = new(StringComparer.OrdinalIgnoreCase); internal uint Seq = 1;
        public uint SequenceNumber => Seq;
        public IntPtr ForegroundWindow => IntPtr.Zero;
        public bool TryRead(out Dictionary<string, byte[]> formats, out string error) {
            formats = Formats.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
            error = formats.Count == 0 ? "Panoda desteklenen metin/görsel yok." : ""; return formats.Count > 0;
        }
        public bool TryWrite(IReadOnlyDictionary<string, byte[]> formats, out string error) { Formats = formats.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase); Seq += 2; error = ""; return true; }
        public bool SendCopy() => false;
        public bool SendPaste() => false;
        internal void SetText(string text) { Formats = new(StringComparer.OrdinalIgnoreCase) { ["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes(text + "\0") }; Seq += 2; }
        internal string? Text => Formats.TryGetValue("CF_UNICODETEXT", out var b) ? Encoding.Unicode.GetString(b).TrimEnd('\0') : null;
    }
    private sealed class FakeTimer : IDisposable
    {
        internal Action Callback = null!; internal bool Disposed;
        public void Dispose() => Disposed = true;
    }
    private sealed class Host : IMacroLocalHost, IMacroClipboardHost, IMacroTimerHost
    {
        internal readonly FakeClipboard Clipboard = new(); internal readonly List<string> Notices = new(); internal Action<string>? OnNotify; internal MacroTimerService? TimerService;
        public IClipboardBackend ClipboardBackend => Clipboard;
        public MacroTimerService Timers => TimerService ?? throw new InvalidOperationException("no timers");
        public string? ClipboardText() => Clipboard.Text;
        public void SetClipboard(string text) { if (text.Length == 0) { Clipboard.Formats.Clear(); Clipboard.Seq++; } else Clipboard.SetText(text); }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("cevap");
        public void Notify(string title, string text) { Notices.Add(text); OnNotify?.Invoke(text); }
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }
    private sealed class Driver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        internal int Calls;
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, System.Drawing.Point p, CancellationToken token) => throw new NotSupportedException();
        public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token) {
            Calls++;
            if (s.Kind == WindowsStepKind.Delay) await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return new AutomationActionResult(AutomationStatus.Verified, "test", true);
        }
    }
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static AutomationStep Local(string id, string? output = null, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Output = output };
    private static AutomationStep Notify(string text) => Local("notify.show", null, ("metin", text));
    private static AutomationStep Repeat(int n, string? output = null) => new(WindowsStepKind.LoopBegin, null, JsonSerializer.Serialize(new MacroLoopSpec("repeat", n))) { Output = output };
    private static AutomationStep Lines(string value, string? output = null) => new(WindowsStepKind.LoopBegin, null, JsonSerializer.Serialize(new MacroLoopSpec("forEach", source: "lines", value: value))) { Output = output };
    private static AutomationStep Files(string folder, string pattern, string? output = null) => new(WindowsStepKind.LoopBegin, null, JsonSerializer.Serialize(new MacroLoopSpec("forEach", source: "files", folder: folder, pattern: pattern))) { Output = output };
    private static AutomationStep Limit(int seconds) => new(WindowsStepKind.TimeLimitBegin, null, JsonSerializer.Serialize(new MacroTimeLimitSpec(seconds)));
    private static readonly AutomationStep EndLoop = new(WindowsStepKind.LoopEnd, null), EndLimit = new(WindowsStepKind.TimeLimitEnd, null);
    private static AutomationStep If(string kind, string name, string arg = "") => new(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition(kind, name, arg)));
    private static readonly AutomationStep EndIf = new(WindowsStepKind.EndIf, null);
    private static AutomationRunResult Run(Host host, IEnumerable<AutomationStep> steps, CancellationToken token = default, Driver? driver = null) {
        var p = AutomationMapping.FromWindows(WindowsVerification.Plan()); p.Steps = steps.ToList();
        return AutomationMacroRunner.ExecuteAsync(driver ?? new Driver(), p, () => true, _ => { }, token, p.Target.Windows, host).GetAwaiter().GetResult();
    }
    private static AutomationActionResult Exec(AutomationStep step, MacroValues values, Host host) => MacroLocalCommands.Execute(step, values, host, () => { }, () => { }, default).GetAwaiter().GetResult();

    internal static void RunCases(Action<string, Action> test) {
        string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-blok4-test", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try {
            test("block4_loop_repeat_three_rounds_values_defined_then_undefined", () => {
                var h = new Host(); var r = Run(h, new[] { Repeat(3), Notify("{{sıra}}/{{öğe}}"), EndLoop });
                Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "1/1", "2/2", "3/3" }), r.Message + string.Join("|", h.Notices));
                Check(r.Steps.Where(s => s.Message.StartsWith("loop ")).Select(s => s.Message).SequenceEqual(new[] { "loop 1/3", "loop 2/3", "loop 3/3" }), "round log");
                var after = Run(new Host(), new[] { Repeat(2), EndLoop, Notify("{{sıra}}") }); Check(after.Status == AutomationStatus.Failed, "value alive after group");
            });
            test("block4_loop_for_each_lines_skips_blank_item_and_order", () => {
                var h = new Host(); var r = Run(h, new[] { Local("text.template", "metin1", ("template", "a\n\n b \r\n   \nç")), Lines("metin1", "satır"), Notify("{{sıra}}:{{satır}}"), EndLoop });
                Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "1:a", "2: b ", "3:ç" }), r.Message + string.Join("|", h.Notices));
                var empty = new Host(); var none = Run(empty, new[] { Local("text.template", "metin1", ("template", "\n \n")), Lines("metin1"), Notify("x"), EndLoop, Notify("sonra") });
                Check(none.Status == AutomationStatus.Verified && empty.Notices.SequenceEqual(new[] { "sonra" }), "zero rounds");
            });
            test("block4_loop_for_each_files_start_listing_sorted_partial_excluded", () => {
                string dir = Path.Combine(root, "files"); Directory.CreateDirectory(dir);
                foreach (string name in new[] { "b.pdf", "A.pdf", "c.txt", "d.pdf.crdownload", "e.part", "f.tmp" }) File.WriteAllText(Path.Combine(dir, name), "x");
                File.WriteAllText(Path.Combine(dir, "empty.pdf"), "");
                var h = new Host(); h.OnNotify = text => { if (!File.Exists(Path.Combine(dir, "late.pdf"))) File.WriteAllText(Path.Combine(dir, "late.pdf"), "x"); };
                var r = Run(h, new[] { Files(dir, "*.pdf", "dosya"), Notify("{{sıra}}={{dosya}}"), EndLoop });
                Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "1=" + Path.Combine(dir, "A.pdf"), "2=" + Path.Combine(dir, "b.pdf") }), r.Message + string.Join("|", h.Notices));
                Check(MacroBlock4.ListFiles(dir, "*.pdf").Length == 3, "late file listed next time");
            });
            test("block4_loop_nesting_three_levels_four_rejected_and_crossing_rejected", () => {
                var h = new Host(); var steps = new[] { Repeat(2, "dış"), Repeat(2, "iç"), If("equals", "iç", "2"), Notify("{{dış}}{{iç}}"), EndIf, EndLoop, EndLoop };
                var r = Run(h, steps); Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "12", "22" }), r.Message + string.Join("|", h.Notices));
                Check(MacroFlow.Error(steps) == null, "three levels refused: " + MacroFlow.Error(steps));
                Check(MacroFlow.Error(new[] { Limit(5), Repeat(2), If("empty", "pano"), Repeat(2), EndLoop, EndIf, EndLoop, EndLimit }) != null, "four levels accepted");
                Check(MacroFlow.Error(new[] { If("empty", "pano"), Repeat(2), EndIf, EndLoop })!.Contains("çaprazlama"), "if/loop crossing");
                Check(MacroFlow.Error(new[] { Repeat(2), Limit(5), EndLoop, EndLimit }) != null, "loop/limit crossing");
                Check(MacroFlow.Error(new[] { Repeat(2), Notify("x") }) != null && MacroFlow.Error(new[] { EndLoop }) != null, "imbalance");
            });
            test("block4_loop_references_outside_group_rejected_inner_outputs_scoped", () => {
                Check(MacroFlow.Error(new[] { Repeat(2), EndLoop, Notify("{{öğe}}") })!.Contains("öğe"), "item outside");
                Check(MacroFlow.Error(new[] { Repeat(2), Notify("{{sıra}}"), EndLoop, Notify("{{sıra}}") })!.Contains("sıra"), "index outside");
                Check(MacroFlow.Error(new[] { Repeat(2), Notify("{{öğe}}{{sıra}}"), EndLoop }) == null, "inside refused");
                Check(MacroFlow.Error(new[] { Lines("yok"), EndLoop })!.Contains("yok"), "undefined source");
                Check(MacroFlow.Error(new[] { Local("text.template", "metin1", ("template", "a")), Repeat(2), Local("text.template", "yeni1", ("template", "b")), EndLoop, Notify("{{yeni1}}") })!.Contains("yeni1"), "loop output leaked");
                Check(MacroFlow.Error(new[] { Limit(5), Local("text.template", "yeni1", ("template", "b")), EndLimit, Notify("{{yeni1}}") }) == null, "time group is not a scope");
            });
            test("block4_loop_limits_500_rounds_and_5000_steps_before_sending", () => {
                var h = new Host(); string many = string.Join("\n", Enumerable.Range(0, 501).Select(i => "x" + i));
                var r = Run(h, new[] { Local("text.template", "metin1", ("template", many)), Lines("metin1"), Notify("{{öğe}}"), EndLoop });
                Check(r.Status == AutomationStatus.Failed && r.Message.Contains("max 500 iterations") && h.Notices.Count == 0, r.Message);
                var ok = Run(new Host(), new[] { Local("text.template", "metin1", ("template", string.Join("\n", Enumerable.Range(0, 500).Select(i => "x" + i)))), Lines("metin1"), EndLoop });
                Check(ok.Status == AutomationStatus.Verified, "500 refused: " + ok.Message);
                var big = new List<AutomationStep> { Repeat(100) }; big.AddRange(Enumerable.Range(0, 60).Select(i => Notify("x"))); big.Add(EndLoop);
                Check(MacroFlow.Error(big)!.Contains("too large"), "5000 steps");
                var hb = new Host(); var rb = Run(hb, big); Check(rb.Status == AutomationStatus.Failed && hb.Notices.Count == 0, "big loop started");
                Check(MacroFlow.Error(new[] { Repeat(0), EndLoop }) != null && MacroFlow.Error(new[] { Repeat(101), EndLoop }) != null && MacroFlow.Error(new[] { Limit(0), EndLimit }) != null && MacroFlow.Error(new[] { Limit(3601), EndLimit }) != null, "ranges");
            });
            test("block4_loop_with_if_inside_and_skipped_groups", () => {
                var h = new Host(); var r = Run(h, new[] { Repeat(4), If("equals", "sıra", "3"), Notify("üç"), EndIf, EndLoop });
                Check(r.Status == AutomationStatus.Verified && h.Notices.SequenceEqual(new[] { "üç" }), r.Message);
                var skipped = new Host(); var s = Run(skipped, new[] { Repeat(3) with { Skip = true }, Notify("x"), EndLoop, Limit(5) with { Skip = true }, Notify("y"), EndLimit, Notify("son") });
                Check(s.Status == AutomationStatus.Verified && skipped.Notices.SequenceEqual(new[] { "son" }), "skipped group ran: " + s.Message);
                var inactive = new Host(); var i = Run(inactive, new[] { Local("text.template", "metin1", ("template", "")), If("notEmpty", "metin1"), Repeat(2), Notify("x"), EndLoop, EndIf, Notify("son") });
                Check(i.Status == AutomationStatus.Verified && inactive.Notices.SequenceEqual(new[] { "son" }), "loop in inactive branch ran: " + i.Message);
            });
            test("block4_loop_cancel_stops_loop", () => {
                using var cancel = new CancellationTokenSource(); var h = new Host(); h.OnNotify = _ => { if (h.Notices.Count == 2) cancel.Cancel(); };
                var r = Run(h, new[] { Repeat(10), Notify("x"), EndLoop, Notify("sonra") }, cancel.Token);
                Check(r.Status == AutomationStatus.Cancelled && h.Notices.Count == 2, r.Status + " " + h.Notices.Count);
            });
            test("block4_time_limit_expiry_cancels_current_step_and_sends_nothing_after", () => {
                var h = new Host(); var driver = new Driver(); var watch = System.Diagnostics.Stopwatch.StartNew();
                var r = Run(h, new[] { Limit(1), Notify("önce"), new AutomationStep(WindowsStepKind.Delay, null, "20000"), Notify("sonra"), EndLimit, Notify("grup sonrası") }, default, driver);
                Check(r.Status == AutomationStatus.Stopped && r.Message.Contains("Time limit exceeded") && h.Notices.SequenceEqual(new[] { "önce" }) && watch.Elapsed.TotalSeconds < 10, r.Status + " " + r.Message + string.Join("|", h.Notices));
                var fine = new Host(); var ok = Run(fine, new[] { Limit(30), Notify("a"), EndLimit, Notify("b") }); Check(ok.Status == AutomationStatus.Verified && fine.Notices.Count == 2, "limit stopped fast group");
                using var cancel = new CancellationTokenSource(300); var user = Run(new Host(), new[] { Limit(30), new AutomationStep(WindowsStepKind.Delay, null, "20000"), EndLimit }, cancel.Token);
                Check(user.Status == AutomationStatus.Cancelled, "user cancel read as expiry: " + user.Status + user.Message);
            });
            test("block4_text_replace_turkish_case_and_flags", () => {
                Check(MacroBlock4.Replace("İstanbul", "i", "X", true, true) == "Xstanbul", "İ/i");
                Check(MacroBlock4.Replace("ISPARTA ıspanak", "ı", "X", true, true) == "XSPARTA Xspanak", "I/ı");
                Check(MacroBlock4.Replace("Iİ", "i", "X", true, true) == "IX", "I is not i");
                Check(MacroBlock4.Replace("Aa", "a", "X", false, true) == "AX", "case sensitive");
                Check(MacroBlock4.Replace("aaa", "a", "X", true, false) == "Xaa", "first only");
                Check(MacroBlock4.Replace("a.b.c", ".", "", true, true) == "abc" && MacroBlock4.Replace("a*b", "*", "+", true, true) == "a+b", "plain text, no regex");
                bool rejected = false; try { MacroBlock4.Replace("a", "", "b", true, true); } catch (InvalidDataException) { rejected = true; } Check(rejected, "empty find");
                var h = new Host(); var r = Run(h, new[] { Local("text.template", "metin1", ("template", "Işık İşçi")), Local("text.replace", "metin2", ("value", "{{metin1}}"), ("find", "ı"), ("replace", "-")), Notify("{{metin2}}") });
                Check(r.Status == AutomationStatus.Verified && h.Notices.Single() == "-ş-k İşçi", r.Message + string.Join("|", h.Notices));
            });
            test("block4_text_to_table_quotes_delimiters_header", () => {
                Check(MacroBlock4.ToTable("ad,not\n\"Ali, Veli\",5\n\"say \"\"x\"\"\",6\n", "otomatik", true) == "ad\tnot\nAli, Veli\t5\nsay \"x\"\t6", "csv quotes");
                Check(MacroBlock4.DetectDelimiter("a;b;c\n1;2;3\n4;5;6") == ';' && MacroBlock4.DetectDelimiter("a,b\n1,2") == ',' && MacroBlock4.DetectDelimiter("a\tb\n1\t2") == '\t', "auto");
                Check(MacroBlock4.DetectDelimiter("1,5;2\n3,5;4\n") == ';', "decimal comma kept");
                Check(MacroBlock4.ToTable("a b   c\nd e f", "boşluk", false) == "a\tb\tc\nd\te\tf", "space");
                Check(MacroBlock4.ToTable("a;b\n\n1", ";", true) == "a\tb\n1\t", "pad and blank lines");
                Check(MacroBlock4.ToTable("\"x\ty\nz\";2", ";", false) == "x y z\t2", "tab/newline inside field");
                Check(MacroBlock4.Preview("1\n2\n3\n4\n5") == "1\n2\n3", "preview");
                var h = new Host(); var r = Run(h, new[] { Local("text.template", "metin1", ("template", "a;b\n1;2")), Local("text.toTable", "tablo1", ("value", "{{metin1}}")), Notify("{{tablo1}}") });
                Check(r.Status == AutomationStatus.Verified && h.Notices.Single() == "a\tb\n1\t2", r.Message);
            });
            test("block4_time_format_turkish_names_add_days_and_gun_builtin", () => {
                var at = new DateTime(2026, 11, 28, 14, 30, 0);
                Check(MacroBlock4.FormatTime(at, "dd.MM.yyyy", 0) == "28.11.2026" && MacroBlock4.FormatTime(at, "yyyy-MM-dd", 0) == "2026-11-28" && MacroBlock4.FormatTime(at, "HH.mm", 0) == "14.30" && MacroBlock4.FormatTime(at, "yyyy-MM-dd_HHmm", 0) == "2026-11-28_1430", "presets");
                Check(MacroBlock4.FormatTime(at, "d MMMM yyyy dddd", 0) == "28 Kasım 2026 Cumartesi" && MacroBlock4.FormatTime(at, "d MMMM yyyy dddd", 3) == "1 Aralık 2026 Salı", "turkish names");
                Check(MacroBlock4.FormatTime(at, "MMMM", -300).Length > 0 && MacroBlock4.FormatTime(at, "d", 0) == "28", "single char and negative");
                var values = new MacroValues(() => ""); values.Clock = () => at;
                Check(values.Render("{{gün}} {{tarih}} {{saat}}") == "Cumartesi 28.11.2026 14:30" && MacroFlow.Error(new[] { Notify("{{gün}}") }) == null && !MacroValues.ValidName("gün"), "gün builtin");
                var h = new Host(); Exec(Local("time.format", "tarih1", ("format", "dddd"), ("addDays", "1")), values, h); Check(values.Get("tarih1") == "Pazar", "command");
                bool rejected = false; try { Exec(Local("time.format", "tarih2", ("format", "yyyy"), ("addDays", "400")), values, h); } catch (InvalidDataException) { rejected = true; } Check(rejected, "addDays range");
            });
            test("block4_clipboard_save_restore_with_fake_backend", () => {
                var h = new Host(); h.Clipboard.SetText("orijinal"); h.Clipboard.Formats["CF_HDROP"] = new byte[] { 1, 2, 3 };
                var r = Run(h, new[] { Local("clipboard.save"), Local("clipboard.setText", null, ("text", "geçici")), Local("clipboard.restore") });
                Check(r.Status == AutomationStatus.Verified && h.Clipboard.Text == "orijinal" && h.Clipboard.Formats["CF_HDROP"].SequenceEqual(new byte[] { 1, 2, 3 }), r.Message + h.Clipboard.Text);
                var changed = new Host(); changed.Clipboard.SetText("orijinal"); changed.OnNotify = _ => changed.Clipboard.SetText("dış");
                var c = Run(changed, new[] { Local("clipboard.save"), Local("clipboard.setText", null, ("text", "geçici")), Notify("x"), Local("clipboard.restore") });
                Check(c.Status == AutomationStatus.Verified && changed.Clipboard.Text == "dış" && c.Steps.Last().Message.Contains("Clipboard changed in the meantime; not restored"), "restored over outside change: " + changed.Clipboard.Text);
                var before = new Host(); before.Clipboard.SetText("orijinal"); before.OnNotify = _ => before.Clipboard.SetText("dış2");
                var b = Run(before, new[] { Local("clipboard.save"), Notify("x"), Local("clipboard.setText", null, ("text", "makro")), Local("clipboard.restore") });
                Check(before.Clipboard.Text == "makro" && b.Steps.Last().Message.Contains("changed"), "outside change before own write masked");
                var none = Run(new Host(), new[] { Local("clipboard.restore") }); Check(none.Status == AutomationStatus.Failed, "restore without save");
                var empty = Run(new Host(), new[] { Local("clipboard.save"), Local("clipboard.restore") }); Check(empty.Status == AutomationStatus.Verified, "empty clipboard save");
                var values = new MacroValues(() => ""); var host = new Host(); host.Clipboard.SetText("s"); Exec(Local("clipboard.save"), values, host); Check(values.Stash.Has, "not stored"); values.Stash.Dispose(); Check(!values.Stash.Has, "not wiped");
            });
            test("block4_wait_file_updated_with_temp_file", () => {
                string path = Path.Combine(root, "kayit.txt"); File.WriteAllText(path, "ilk");
                var h = new Host(); var late = Task.Run(async () => { await Task.Delay(300); File.AppendAllText(path, " ikinci"); });
                var r = Run(h, new[] { Local("wait.fileUpdated", null, ("path", path), ("seconds", "5")) }); late.GetAwaiter().GetResult();
                Check(r.Status == AutomationStatus.Verified, "saved file not seen: " + r.Message);
                var timeout = Run(new Host(), new[] { Local("wait.fileUpdated", null, ("path", path), ("seconds", "1")) });
                Check(timeout.Status == AutomationStatus.Failed && timeout.Message.Contains("not saved before timeout"), timeout.Message);
                string created = Path.Combine(root, "yeni.txt"); var make = Task.Run(async () => { await Task.Delay(300); File.WriteAllText(created, "x"); });
                var c = Run(new Host(), new[] { Local("wait.fileUpdated", null, ("path", created), ("seconds", "5")) }); make.GetAwaiter().GetResult();
                Check(c.Status == AutomationStatus.Verified, "created file not seen: " + c.Message);
                Check(SystemCommandRegistry.Validate(new("wait.fileUpdated", new() { ["path"] = path, ["seconds"] = "121" })) != null, "seconds range");
            });
            test("block4_timer_start_remaining_restart_cancel_fake_clock", () => {
                var now = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc); var timers = new List<FakeTimer>(); var fired = new List<string>();
                var service = new MacroTimerService(() => now, (due, callback) => { var t = new FakeTimer { Callback = callback }; timers.Add(t); return t; }, e => fired.Add(e.Name + ":" + e.Message + ":" + e.Sound));
                var h = new Host { TimerService = service }; var values = new MacroValues(() => "");
                Exec(Local("timer.start", null, ("name", "çay"), ("minutes", "25"), ("message", "Demlendi"), ("sound", "evet")), values, h);
                Exec(Local("timer.remaining", "kalan1", ("name", "çay")), values, h); Check(values.Get("kalan1") == "25", "remaining 25");
                now = now.AddMinutes(10); Exec(Local("timer.remaining", "kalan2", ("name", "çay")), values, h); Check(values.Get("kalan2") == "15", "remaining 15");
                Exec(Local("timer.start", null, ("name", "çay"), ("minutes", "5")), values, h);
                Check(timers[0].Disposed && !timers[1].Disposed && service.List().Count == 1, "restart kept old timer");
                timers[0].Callback(); Check(fired.Count == 0, "old timer fired");
                now = now.AddMinutes(5); timers[1].Callback();
                Check(fired.Single() == "çay:Timer finished: çay:False" && service.List().Count == 0, string.Join("|", fired));
                Exec(Local("timer.remaining", "kalan3", ("name", "çay")), values, h); Check(values.Get("kalan3") == "yok", "remaining after fire");
                Exec(Local("timer.start", null, ("name", "ödev"), ("minutes", "30"), ("sound", "evet")), values, h);
                var menu = MacroTimerMenu.Create(service, name => true); Check(menu.DropDownItems.Count == 1 && menu.DropDownItems[0].Text!.StartsWith("ödev — 30 min left"), "tray item: " + menu.DropDownItems[0].Text);
                ((ToolStripMenuItem)menu.DropDownItems[0]).PerformClick(); Check(service.List().Count == 0 && timers[2].Disposed, "tray cancel");
                Check(!service.Cancel("ödev"), "cancel twice");
                foreach (var bad in new[] { ("name", "x", "minutes", "0"), ("name", "x", "minutes", "1441") }) Check(SystemCommandRegistry.Validate(new("timer.start", new() { [bad.Item1] = bad.Item2, [bad.Item3] = bad.Item4 })) != null, "minutes range");
            });
            test("block4_commands_registered_and_repeat_rules", () => {
                foreach (var c in MacroBlock4.Commands) Check(MacroLocalCommands.Handles(new SystemCommandCall(c.Id, new()).ToJson()) && SystemCommandRegistry.Find(c.Id) != null, "not registered " + c.Id);
                foreach (string id in new[] { "clipboard.save", "clipboard.restore", "wait.fileUpdated", "timer.start", "timer.cancel", "timer.remaining" }) Check(StepRepetition.Error(WindowsStepKind.SystemCommand, WindowsRepeatable.Unknown, 2, new SystemCommandCall(id, new()).ToJson()) != null, "repeat permitted " + id);
            });
            test("block4_json_bytes_old_unchanged_new_only_when_used", () => {
                string path = Path.Combine(root, "old.json"); var plan = WindowsVerification.Plan(); var store = new WindowsMacroStore(path); store.Save(plan);
                byte[] before = File.ReadAllBytes(path); var next = new WindowsMacroStore(path); next.Save(next.Definitions.Single());
                Check(before.SequenceEqual(File.ReadAllBytes(path)), "old bytes changed");
                string text = Encoding.UTF8.GetString(before); Check(!text.Contains("LoopBegin") && !text.Contains("TimeLimit"), "new kinds written for old macro");
                var grouped = WindowsVerification.Plan(WindowsStepKind.SystemCommand); var element = grouped.Steps[0].Element;
                grouped.Steps = new() {
                    new(WindowsStepKind.LoopBegin, element, JsonSerializer.Serialize(new MacroLoopSpec("repeat", 2))),
                    new(WindowsStepKind.SystemCommand, element, new SystemCommandCall("notify.show", new() { ["metin"] = "{{sıra}}" }).ToJson()),
                    new(WindowsStepKind.LoopEnd, element, "") };
                string groupedPath = Path.Combine(root, "grouped.json"); var groupedStore = new WindowsMacroStore(groupedPath); groupedStore.Save(grouped);
                byte[] first = File.ReadAllBytes(groupedPath); var reloaded = new WindowsMacroStore(groupedPath); Check(reloaded.Error == null && reloaded.Definitions.Single().Steps.Count == 3 && reloaded.Definitions.Single().Steps[0].Kind == WindowsStepKind.LoopBegin, "grouped macro did not load: " + reloaded.Error);
                reloaded.Save(reloaded.Definitions.Single()); Check(first.SequenceEqual(File.ReadAllBytes(groupedPath)), "grouped bytes changed");
            });
        } finally {
            test("block4_temporary_cleanup", () => {
                for (int attempt = 1; ; attempt++) { try { Directory.Delete(root, true); return; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(250); } }
            });
        }
    }
}
