using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
namespace CustomTouchpad;

// blok-4 B: ekransız testler. Gerçek pencere taşıma, gerçek tarayıcı, gerçek ekran görüntüsü, gerçek SendInput yok; geçici dosyalar yalnız %TEMP% altında.
internal static class MacroBlock4BVerification
{
    private sealed class FakePlacement : IWindowPlacement
    {
        internal readonly Dictionary<long, Rectangle> Bounds = new(); internal readonly HashSet<long> Minimized = new(), Maximized = new(), Missing = new();
        internal readonly Dictionary<long, Rectangle> Work = new(); internal readonly List<string> Calls = new();
        internal Func<long, Rectangle, Rectangle>? Accept; // uygulamanın yerleşimi nasıl kabul ettiği
        public bool Exists(long h) => !Missing.Contains(h);
        public bool IsMinimized(long h) => Minimized.Contains(h);
        public bool IsMaximized(long h) => Maximized.Contains(h);
        public void Restore(long h) { Calls.Add("restore " + h); Minimized.Remove(h); Maximized.Remove(h); }
        public Rectangle WorkArea(long h) => Work.TryGetValue(h, out var w) ? w : new Rectangle(0, 0, 1920, 1040);
        public Rectangle GetVisible(long h) => Bounds.TryGetValue(h, out var b) ? b : Rectangle.Empty;
        public void SetVisible(long h, Rectangle r) { Calls.Add("set " + h); Bounds[h] = Accept?.Invoke(h, r) ?? r; }
    }
    private sealed class Host : IMacroLocalHost, IMacroWebHost, IMacroScreenHost, IMacroPlacementHost
    {
        internal readonly FakePlacement Fake = new(); internal readonly List<string> Opened = new(); internal readonly List<long?> Shots = new(); internal readonly List<string> Notices = new();
        internal string? Title = "Sayfa - Microsoft\u200b Edge", Address = "https://ornek.com/yol?x=1"; internal bool ThrowOpen;
        public IWindowPlacement Placement => Fake;
        public void OpenUrl(string url) { if (ThrowOpen) throw new InvalidOperationException("no browser"); Opened.Add(url); }
        public string? WindowTitle(long handle) => Title;
        public string? ReadAddress(long handle, string className, CancellationToken token) => Address;
        public byte[] CapturePng(long? windowHandle) { Shots.Add(windowHandle); return new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 }; }
        public string? ClipboardText() => null;
        public void SetClipboard(string text) { }
        public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>("x");
        public void Notify(string title, string text) => Notices.Add(text);
        public void Open(string path, string args) => throw new InvalidOperationException("Test başlatmaz.");
        public string? ForegroundApp() => null;
    }
    private sealed class Driver : IAutomationDriver
    {
        public AutomationTechnology Technology => AutomationTechnology.Windows;
        public IReadOnlyList<WindowsStepKind> Capabilities => Enum.GetValues<WindowsStepKind>();
        public Task<AutomationInspection> InspectAsync(AutomationTarget t, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget t, Point p, CancellationToken token) => throw new NotSupportedException();
        public Task<AutomationActionResult> ExecuteAsync(AutomationTarget t, AutomationStep s, CancellationToken token) => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "test", true));
    }
    private sealed class Keyboard : ITargetKeyboardSession
    {
        internal KeyboardChecks Checks = new(); internal int Sends; internal bool SelectionReadable = true; internal string Selection = "eski";
        internal readonly List<KeyboardStroke> Strokes = new();
        public KeyboardChecks Check(bool focus, CancellationToken t) => Checks;
        public int Send(IReadOnlyList<KeyboardStroke> s) { Sends++; Strokes.AddRange(s); return s.Count; }
        public string? ExpectedText(string text) => text;
        public string? ReadText() => "yeni";
        public bool TrySelection(out string text) { text = Selection; return SelectionReadable; }
        public KeyboardClipboardSnapshot CaptureClipboard() => throw new InvalidOperationException("pano kullanılmamalı");
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken t) => throw new InvalidOperationException("pano kullanılmamalı");
        public bool RestoreClipboard(KeyboardClipboardSnapshot saved, uint expected) => true;
    }
    private static void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    private static AutomationStep Local(string id, string? output = null, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Output = output };
    private static WindowsMacroStep WLocal(string id, string? output = null, params (string, string)[] args) => new(WindowsStepKind.SystemCommand, WindowsVerification.Plan().Steps[0].Element, new SystemCommandCall(id, args.ToDictionary(x => x.Item1, x => x.Item2)).ToJson()) { Output = output, Palette = true };
    private static WindowsMacroStep Begin(WindowsStepKind kind, string text, string? output = null) => new(kind, WindowsVerification.Plan().Steps[0].Element, text) { Output = output, Palette = true };
    private static AutomationRunResult Run(Host host, IEnumerable<AutomationStep> steps) {
        var p = AutomationMapping.FromWindows(WindowsVerification.Plan()); p.Steps = steps.ToList();
        return AutomationMacroRunner.ExecuteAsync(new Driver(), p, () => true, _ => { }, default, p.Target.Windows, host).GetAwaiter().GetResult();
    }
    private static AutomationActionResult Exec(AutomationStep step, MacroValues values, Host host, MacroWindowContext? context = null) {
        SystemCommandCall.TryParse(step.Text, out var call, out _);
        return MacroBlock4B.Execute(step, call, values, host, context, default).GetAwaiter().GetResult();
    }
    private static MacroValues Values() => new(() => null) { Clock = () => new DateTime(2026, 11, 28, 14, 30, 0) };
    private static WindowsDraft Draft() { var d = new WindowsDraft(); d.Load(WindowsVerification.Plan()); return d; }
    private static WindowsWindowTarget Edge(string exe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe") => new(0x1234, 10, 11, exe, "Chrome_WidgetWin_1", "Sayfa - Microsoft\u200b Edge");

    internal static void RunCases(Action<string, Action> test) {
        string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-blok4-test", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try {
            test("block4b_arrange_ratio_rectangles_multi_monitor_negative_dpi", () => {
                var a = MacroBlock4B.Layout(new Rectangle(0, 0, 1920, 1040), "iki pencere", 50);
                Check(a[0] == new Rectangle(0, 0, 960, 1040) && a[1] == new Rectangle(960, 0, 960, 1040), "50/50");
                var b = MacroBlock4B.Layout(new Rectangle(-2560, 120, 2560, 1400), "iki pencere", 30);
                Check(b[0] == new Rectangle(-2560, 120, 768, 1400) && b[1] == new Rectangle(-1792, 120, 1792, 1400) && b[0].Right == b[1].Left && b[1].Right == 0, "negative origin 30/70");
                var c = MacroBlock4B.Layout(new Rectangle(1920, -300, 2400, 1300), "iki pencere", 70); // %125 ölçekli ikinci monitör (fiziksel piksel)
                Check(c[0].Width == 1680 && c[1].Width == 720 && c[0].Right == c[1].Left && c[1].Right == 4320, "125% 70/30");
                var d = MacroBlock4B.Layout(new Rectangle(0, 0, 2880, 1560), "iki pencere", 45); // %150
                Check(d[0].Width == 1296 && d[0].Width + d[1].Width == 2880, "150% 45");
                var work = new Rectangle(-1920, 0, 1920, 1040);
                Check(MacroBlock4B.Layout(work, "sol yarı", 50).Single() == new Rectangle(-1920, 0, 960, 1040) && MacroBlock4B.Layout(work, "sağ yarı", 50).Single() == new Rectangle(-960, 0, 960, 1040), "halves");
                Check(MacroBlock4B.Layout(work, "tam ekran", 50).Single() == work, "full");
                Check(MacroBlock4B.Layout(work, "ortada %70", 50).Single() == new Rectangle(-1920 + 288, 156, 1344, 728), "centered 70%");
                foreach (int bad in new[] { 29, 71, 0 }) { bool refused = false; try { MacroBlock4B.Layout(work, "iki pencere", bad); } catch (InvalidDataException) { refused = true; } Check(refused, "ratio " + bad); }
            });
            test("block4b_arrange_restores_minimized_and_maximized_then_places_and_reads_back", () => {
                var host = new Host(); var f = host.Fake; f.Minimized.Add(1); f.Maximized.Add(2);
                f.Work[1] = new Rectangle(-1920, 0, 1920, 1040); f.Work[2] = new Rectangle(0, 0, 3840, 2000); // hedef monitör pencere1'inkidir
                f.Accept = (h, r) => new Rectangle(r.X + 3, r.Y, r.Width - 5, r.Height + 2); // ±8 içinde
                var r = MacroBlock4B.Arrange(f, new long[] { 1, 2 }, "iki pencere", 50, default);
                Check(r.Status == AutomationStatus.Verified && r.Sent, r.Message);
                Check(f.Calls.IndexOf("restore 1") < f.Calls.IndexOf("set 1") && f.Calls.IndexOf("restore 2") < f.Calls.IndexOf("set 2") && !f.Minimized.Contains(1) && !f.Maximized.Contains(2), string.Join(",", f.Calls));
                Check(f.Bounds[1].X == -1917 && f.Bounds[2].Left > -1920 && f.Bounds[2].X == -960 + 3, "pencere 1 monitörü: " + f.Bounds[2]);
            });
            test("block4b_arrange_app_rejects_placement_is_uncertain_not_verified", () => {
                var f = new FakePlacement { Accept = (h, r) => new Rectangle(r.X, r.Y, Math.Max(r.Width, 1400), r.Height) };
                var r = MacroBlock4B.Arrange(f, new long[] { 5, 6 }, "iki pencere", 30, default);
                Check(r.Status == AutomationStatus.Uncertain && r.Message == "App did not accept the requested window layout." && r.Sent, r.Status + r.Message);
                var edge = new FakePlacement { Accept = (h, r) => new Rectangle(r.X + 8, r.Y - 8, r.Width + 8, r.Height - 8) };
                Check(MacroBlock4B.Arrange(edge, new long[] { 5 }, "sol yarı", 50, default).Status == AutomationStatus.Verified, "tolerance 8 inclusive");
                var over = new FakePlacement { Accept = (h, r) => new Rectangle(r.X + 9, r.Y, r.Width, r.Height) };
                Check(MacroBlock4B.Arrange(over, new long[] { 5 }, "sol yarı", 50, default).Status == AutomationStatus.Uncertain, "tolerance 9 refused");
                var gone = new FakePlacement(); gone.Missing.Add(6); bool failed = false;
                try { MacroBlock4B.Arrange(gone, new long[] { 5, 6 }, "iki pencere", 50, default); } catch (WindowsOperationException) { failed = true; }
                Check(failed && gone.Calls.Count == 0, "missing window must move nothing");
                bool same = false; try { MacroBlock4B.Arrange(new FakePlacement(), new long[] { 5, 5 }, "iki pencere", 50, default); } catch (InvalidDataException) { same = true; }
                Check(same, "same window twice");
            });
            test("block4b_arrange_validation_and_runner_dispatch_with_fake_placement", () => {
                SystemCommandCall.TryParse(Local("window.arrange", null, ("mode", "iki pencere"), ("window1", "ana"), ("window2", "ana")).Text, out var same, out _);
                Check(MacroBlock4B.Validation(same) == "Select two different windows.", "same windows");
                SystemCommandCall.TryParse(Local("window.arrange", null, ("mode", "iki pencere"), ("window1", "ana")).Text, out var noSecond, out _);
                Check(MacroBlock4B.Validation(noSecond) != null && SystemCommandRegistry.Validate(noSecond) != null, "second window required");
                SystemCommandCall.TryParse(Local("window.arrange", null, ("mode", "sol yarı"), ("window1", "ana")).Text, out var single, out _);
                Check(SystemCommandRegistry.Validate(single) == null, "single window ok");
                var host = new Host();
                var r = Run(host, new[] { Local("window.arrange", null, ("mode", "sağ yarı"), ("window1", "ana")) });
                Check(r.Status == AutomationStatus.Verified && host.Fake.Calls.Count(c => c.StartsWith("set")) == 1, r.Message);
                var missing = Run(new Host(), new[] { Local("window.arrange", null, ("mode", "iki pencere"), ("window1", "ana"), ("window2", "yok-bolum")) });
                Check(missing.Status == AutomationStatus.Failed && missing.Message.Contains("Window section not found"), missing.Message);
            });
            test("block4b_replace_selection_empty_or_unreadable_sends_nothing_and_preconditions_hold", () => {
                var step = WindowsVerification.Plan().Steps[0] with { Kind = WindowsStepKind.ReplaceSelection, Text = "yeni" };
                foreach (var (selection, readable) in new[] { ("", true), ("kayıp", false) }) {
                    var k = new Keyboard { Selection = selection, SelectionReadable = readable }; bool refused = false;
                    try { TargetKeyboard.Execute(k, step, default); } catch (WindowsOperationException ex) { refused = !ex.MayHaveChangedApplication && (readable ? ex.Message.Contains("Seçili metin yok") : ex.Message.Contains("okunamadı")); }
                    Check(refused && k.Sends == 0, "empty/unreadable selection must not send: " + readable);
                }
                var checks = new[] { new KeyboardChecks(Identity: false), new(Foreground: false), new(Focus: false), new(Modifiers: true), new(Modal: true), new(Password: true) };
                foreach (var blocked in checks) { var k = new Keyboard { Checks = blocked }; bool refused = false; try { TargetKeyboard.Execute(k, step, default); } catch (WindowsOperationException) { refused = true; } Check(refused && k.Sends == 0, "precondition"); }
                var good = new Keyboard(); var result = TargetKeyboard.Execute(good, step, default);
                Check(result.Verified && result.Sent && good.Sends > 0 && good.Strokes.All(s => s.Unicode || s.Key == 0), "types over a real selection, no clipboard");
                Check(TargetKeyboard.Kind(WindowsStepKind.ReplaceSelection) && WindowsDraft.StepReady(step) && !WindowsDraft.StepReady(step with { Text = "" }), "ready rules");
                var p = WindowsVerification.Plan(); p.Steps = new() { step }; var d = new WindowsDraft(); d.Load(p);
                Check(d.Definition().ExecutionPolicy == ExecutionPolicy.ForegroundAllowedExplicitly, "replace selection needs explicit foreground policy");
            });
            test("block4b_web_search_url_encoding_and_custom_scheme_rejected", () => {
                Check(MacroBlock4B.SearchUrl("Google", "", "çay & şeker=1") == "https://www.google.com/search?q=%C3%A7ay%20%26%20%C5%9Feker%3D1", MacroBlock4B.SearchUrl("Google", "", "çay & şeker=1"));
                Check(MacroBlock4B.SearchUrl("Google Akademik", "", "İ ı") == "https://scholar.google.com/scholar?q=%C4%B0%20%C4%B1", "scholar");
                Check(MacroBlock4B.SearchUrl("Vikipedi (tr)", "", "Ankara").StartsWith("https://tr.wikipedia.org/") && MacroBlock4B.SearchUrl("TDK Sözlük", "", "gül").StartsWith("https://sozluk.gov.tr/"), "sites");
                Check(MacroBlock4B.SearchUrl("özel adres", "https://ornek.com/ara?s={q}&dil=tr", "a b") == "https://ornek.com/ara?s=a%20b&dil=tr", "custom");
                foreach (string bad in new[] { "javascript:alert({q})", "file:///c:/x/{q}", "ftp://ornek.com/{q}", "data:text/html,{q}", "https://ornek.com/ara", "http://", "//ornek.com/{q}", "  ", "https://", "vbscript:{q}" }) {
                    bool refused = false; try { MacroBlock4B.SearchUrl("özel adres", bad, "x"); } catch (InvalidDataException) { refused = true; }
                    Check(refused && MacroBlock4B.CustomUrlError(bad) != null, "scheme must be refused: " + bad);
                }
                Check(MacroBlock4B.CustomUrlError("HTTP://ornek.com/{q}") == null, "scheme case");
                var host = new Host();
                var ok = Exec(Local("web.search", null, ("text", "merhaba dünya"), ("site", "Google")), Values(), host);
                Check(ok.Status == AutomationStatus.Verified && host.Opened.SequenceEqual(new[] { "https://www.google.com/search?q=merhaba%20d%C3%BCnya" }), "opened");
                var broken = new Host { ThrowOpen = true }; bool unsure = false;
                try { Exec(Local("web.search", null, ("text", "x"), ("site", "Google")), Values(), broken); } catch (WindowsOperationException ex) { unsure = ex.MayHaveChangedApplication; }
                Check(unsure && broken.Opened.Count == 0, "browser start failure is reported, not retried");
                foreach (string empty in new[] { "", "   ", "\n" }) {
                    var h = new Host(); bool refused = false;
                    try { Exec(Local("web.search", null, ("text", empty), ("site", "Google")), Values(), h); } catch (InvalidDataException) { refused = true; }
                    Check(refused && h.Opened.Count == 0, "empty text must open nothing");
                }
                var js = new Host(); bool jsRefused = false;
                try { Exec(Local("web.search", null, ("text", "x"), ("site", "özel adres"), ("customUrl", "javascript:alert(1)//{q}")), Values(), js); } catch (InvalidDataException) { jsRefused = true; }
                Check(jsRefused && js.Opened.Count == 0 && SystemCommandRegistry.Validate(new SystemCommandCall("web.search", new() { ["site"] = "özel adres", ["customUrl"] = "file:///{q}" })) != null, "draft validation");
            });
            test("block4b_page_info_title_suffix_trim_two_values_address_failure_no_guess", () => {
                foreach (var (raw, want) in new[] {
                    ("Sayfa - Microsoft\u200b Edge", "Sayfa"), ("Haber - Gündem - Microsoft\u200b Edge", "Haber - Gündem"), ("Sayfa - [InPrivate] - Microsoft\u200b Edge", "Sayfa"),
                    ("Sayfa - Google Chrome", "Sayfa"), ("Sayfa — Mozilla Firefox", "Sayfa"), ("Sayfa — Mozilla Firefox Private Browsing", "Sayfa"), ("Sadece başlık", "Sadece başlık") })
                    Check(MacroBlock4B.TrimBrowserTitle(raw) == want, raw + " -> " + MacroBlock4B.TrimBrowserTitle(raw));
                var host = new Host(); var values = Values();
                var r = Exec(Local("web.pageInfo", "başlık1"), values, host, new MacroWindowContext(Edge(), (_, _) => Task.FromResult(Edge())));
                Check(r.Status == AutomationStatus.Verified && values.Get("başlık1") == "Sayfa" && values.Get("adres1") == "https://ornek.com/yol?x=1", "two values");
                Check(!r.Message.Contains("ornek.com"), "address must not be in the result message");
                var named = new MacroValues(() => null); Exec(Local("web.pageInfo", "sayfa"), named, host, new MacroWindowContext(Edge(@"C:\x\chrome.exe"), (_, _) => Task.FromResult(Edge())));
                Check(named.Get("sayfa_adres") == "https://ornek.com/yol?x=1", "renamed address value");
                foreach (string? bad in new string?[] { null, "", "adres değil", "ornek.com/yol" }) {
                    var h = new Host { Address = bad }; var v = Values(); bool failed = false;
                    try { Exec(Local("web.pageInfo", "başlık1"), v, h, new MacroWindowContext(Edge(), (_, _) => Task.FromResult(Edge()))); } catch (WindowsOperationException) { failed = true; }
                    Check(failed && !v.TryGetValue("başlık1", out _) && !v.TryGetValue("adres1", out _), "unreadable address must fail, not guess: " + bad);
                }
                bool notBrowser = false; try { Exec(Local("web.pageInfo", "başlık1"), Values(), host, new MacroWindowContext(Edge(@"C:\Windows\notepad.exe"), (_, _) => Task.FromResult(Edge()))); } catch (InvalidDataException) { notBrowser = true; }
                Check(notBrowser, "browser required");
                // Akış: ikinci değer de tanımlı; çıktı çakışması reddedilir.
                var steps = new[] { Local("web.pageInfo", "başlık1"), Local("notify.show", null, ("metin", "{{başlık1}} {{adres1}}")) };
                Check(MacroFlow.Error(steps) == null, "both names defined: " + MacroFlow.Error(steps));
                Check(MacroFlow.Error(new[] { Local("web.pageInfo", "başlık1"), Local("text.template", "adres1", ("template", "x")) }) != null, "address name clash");
                Check(MacroFlow.Error(new[] { Local("notify.show", null, ("metin", "{{adres1}}")), Local("web.pageInfo", "başlık1") }) != null, "used before defined");
            });
            test("block4b_page_info_draft_rename_moves_address_references_and_next_output_skips_taken", () => {
                var d = Draft(); d.InsertPalette(WLocal("web.pageInfo", "başlık1"), 1);
                d.InsertPalette(WLocal("notify.show", null, ("metin", "{{başlık1}}|{{adres1}}")), 2);
                Check(MacroFlow.NextOutput(d.Steps, "başlık") == "başlık2" && MacroFlow.NextOutput(d.Steps, "adres") == "adres2", "next names");
                d.RenameOutput(1, "sayfa");
                Check(d.Steps[2].Text.Contains("{{sayfa}}") && d.Steps[2].Text.Contains("{{sayfa_adres}}") && !d.Steps[2].Text.Contains("adres1"), d.Steps[2].Text);
                Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) == null, "still valid");
                Check(MacroFlow.AvailableAt(d.Steps, 3).Contains("sayfa_adres"), "available");
            });
            test("block4b_screenshot_name_template_collision_protected_folder_and_window_target", () => {
                Check(MacroBlock4B.ShotName("a:b*c?d\"e<f>g|h") == "a-b-c-d-e-f-g-h" && MacroBlock4B.ShotName("28.11.2026_14:30") == "28.11.2026_14-30", "invalid chars");
                Check(MacroBlock4B.ShotName("görüntü.png") == "görüntü" && MacroBlock4B.ShotName("CON") == "CON_" && MacroBlock4B.ShotName("x. ") == "x", "png suffix / reserved / dots");
                bool empty = false; try { MacroBlock4B.ShotName("  "); } catch (InvalidDataException) { empty = true; } Check(empty, "empty name");
                string folder = Path.Combine(root, "shots"); Directory.CreateDirectory(folder);
                var host = new Host(); var values = Values();
                var step = Local("screenshot.save", "görüntü1", ("target", "pencere"), ("folder", folder));
                var context = new MacroWindowContext(Edge(), (_, _) => Task.FromResult(Edge()));
                var first = Exec(step, values, host, context);
                string name1 = Path.Combine(folder, "28.11.2026_14-30.png"), name2 = Path.Combine(folder, "28.11.2026_14-30 (2).png"), name3 = Path.Combine(folder, "28.11.2026_14-30 (3).png");
                Check(first.Value == name1 && File.Exists(name1) && values.Get("görüntü1") == name1 && host.Shots.SequenceEqual(new long?[] { 0x1234 }), "default template: " + first.Value);
                Check(Exec(step, values, host, context).Value == name2 && Exec(step, values, host, context).Value == name3 && File.ReadAllBytes(name2).Length == 7, "collision (2) (3)");
                var all = Exec(Local("screenshot.save", "görüntü2", ("target", "tüm ekran"), ("folder", folder), ("name", "ders: 28.11.2026")), Values(), host);
                Check(all.Value == Path.Combine(folder, "ders- 28.11.2026.png") && host.Shots[^1] == null, "full screen, custom name: " + all.Value);
                bool noWindow = false; try { Exec(step, Values(), host, new MacroWindowContext(null, (_, _) => Task.FromResult(Edge()))); } catch (InvalidDataException) { noWindow = true; } Check(noWindow, "window target needs window");
                foreach (string protectedFolder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"), AppContext.BaseDirectory.TrimEnd('\\') }) {
                    var h = new Host(); bool refused = false;
                    try { Exec(Local("screenshot.save", "görüntü1", ("target", "tüm ekran"), ("folder", protectedFolder)), Values(), h); } catch (InvalidDataException ex) { refused = ex.Message.Contains("protected"); }
                    Check(refused && h.Shots.Count == 0 && SystemCommandRegistry.Validate(new SystemCommandCall("screenshot.save", new() { ["folder"] = protectedFolder })) != null, "protected path: " + protectedFolder);
                }
                bool missing = false; try { Exec(Local("screenshot.save", "görüntü1", ("target", "tüm ekran"), ("folder", Path.Combine(root, "yok"))), Values(), host); } catch (DirectoryNotFoundException) { missing = true; } Check(missing, "missing folder");
            });
            test("block4b_group_palette_insert_take_in_out_and_crossing_refused", () => {
                var d = Draft(); int n = d.Steps.Count;
                d.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.RepeatJson(3)), n);
                Check(d.Steps[n].Kind == WindowsStepKind.LoopBegin && d.Steps[n + 1].Kind == WindowsStepKind.LoopEnd && d.GroupEnd(n) == n + 1, "begin+end together");
                d.InsertPalette(WLocal("notify.show", null, ("metin", "a")), n + 1);
                Check(d.GroupEnd(n) == n + 2, "inserted inside");
                d.InsertPalette(WLocal("notify.show", null, ("metin", "dışarı")), n + 3);
                Check(d.MoveBlock(n + 3, n + 1) && d.Steps[n + 1].Text.Contains("dışarı") && d.GroupEnd(n) == n + 3, "take in");
                Check(d.MoveBlock(n + 1, n + 4) && d.GroupEnd(n) == n + 2 && d.Steps[^1].Text.Contains("dışarı"), "take out");
                Check(!d.MoveBlock(n + 2, n) && !d.MoveBlock(n + 2, 0), "end marker never moves alone");
                // Başlık taşınınca bütün grup gider; kendi içine bırakılamaz.
                Check(!d.MoveBlock(n, n + 1) && d.MoveBlock(n, 0) && d.Steps[0].Kind == WindowsStepKind.LoopBegin && d.Steps[2].Kind == WindowsStepKind.LoopEnd, "group moves whole");
                d.Select(0); d.RemoveBlock(2); Check(d.Steps.Count == n + 4, "end marker alone is not removable");
                d.RemoveBlock(0); Check(d.Steps.All(s => s.Kind is not (WindowsStepKind.LoopBegin or WindowsStepKind.LoopEnd)) && d.Steps.Count == n + 1, "group removed together");
                // iç içe: Eğer içine döngü, döngü içine süre; dördüncü düzey reddedilir.
                var e = Draft(); int m = e.Steps.Count;
                e.InsertIfGroup(Begin(WindowsStepKind.IfBegin, JsonSerializer.Serialize(new MacroCondition("empty", "pano"))), m);
                e.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.RepeatJson(2)), m + 1);
                e.InsertLoopGroup(Begin(WindowsStepKind.TimeLimitBegin, MacroBlock4B.TimeLimitJson(10)), m + 2);
                bool fourth = false; try { e.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.RepeatJson(2)), m + 3); } catch (InvalidOperationException) { fourth = true; }
                Check(fourth, "fourth level accepted");
                Check(MacroFlow.Error(e.Steps.Select(AutomationMapping.Step)) == null, "nested valid");
                Check(MacroFlow.Error(new[] { new AutomationStep(WindowsStepKind.IfBegin, null, JsonSerializer.Serialize(new MacroCondition("empty", "pano"))), new AutomationStep(WindowsStepKind.LoopBegin, null, MacroBlock4B.RepeatJson(2)), new AutomationStep(WindowsStepKind.EndIf, null), new AutomationStep(WindowsStepKind.LoopEnd, null) })!.Contains("çaprazlama"), "crossing close refused");
                Check(WindowsDraft.GroupTail(WindowsStepKind.LoopEnd) && WindowsDraft.GroupTail(WindowsStepKind.TimeLimitEnd) && WindowsDraft.GroupTail(WindowsStepKind.Else) && !WindowsDraft.GroupTail(WindowsStepKind.LoopBegin), "tail helper");
            });
            test("block4b_item_and_index_values_offered_only_inside_group", () => {
                var d = Draft(); int n = d.Steps.Count;
                d.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.ForEachFilesJson(root, "*.pdf"), "dosya"), n);
                d.InsertPalette(WLocal("notify.show", null, ("metin", "x")), n + 1);
                var outside = MacroFlow.AvailableAt(d.Steps, n); var inside = MacroFlow.AvailableAt(d.Steps, n + 2); var after = MacroFlow.AvailableAt(d.Steps, d.Steps.Count);
                Check(!outside.Contains("dosya") && !outside.Contains("sıra") && !outside.Contains("öğe"), "before group");
                Check(inside.Contains("dosya") && inside.Contains("sıra"), "inside group");
                Check(!after.Contains("dosya") && !after.Contains("sıra"), "after group");
                var lines = Draft(); lines.InsertPalette(WLocal("text.template", "metin1", ("template", "a")), 1);
                lines.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.ForEachLinesJson("metin1"), "öğe"), 2);
                lines.RenameOutput(2, "satır"); Check(lines.Steps[2].Output == "satır" && MacroFlow.Error(lines.Steps.Select(AutomationMapping.Step)) == null, "renamed item name");
                lines.RenameOutput(1, "yeni"); Check(MacroLoopSpec.Parse(lines.Steps[2].Text).value == "yeni" && MacroFlow.Error(lines.Steps.Select(AutomationMapping.Step)) == null, "lines source follows rename");
            });
            test("block4b_palette_categories_titles_and_card_texts", () => {
                var cats = MacroBlockCatalog.Categories.ToList();
                Check(cats.Contains("Web") && cats.Contains("Timing") && cats.Contains("Office"), "Web, Timing, Office categories present");
                (string Cat, string Title)[] want = {
                    ("Flow", "Repeat N times"), ("Flow", "For each item"), ("Flow", "Time limit group"), ("Text", "Find and replace"), ("Text", "Convert text to table"), ("Timing", "Format date / time"),
                    ("Windows Clipboard", "Save Windows Clipboard"), ("Windows Clipboard", "Restore Windows Clipboard"), ("Timing", "Wait until file saved"), ("Windows", "Arrange windows"), ("Keyboard", "Replace selected text"),
                    ("Timing", "Start timer"), ("Timing", "Cancel timer"), ("Timing", "Timer remaining (min)"), ("Web", "Search the web"), ("Web", "Get page title and URL"), ("Screen & Vision", "Save screenshot") };
                foreach (var (cat, title) in want) Check(MacroBlockCatalog.All.Count(s => s.Category == cat && s.Title == title) == 1, "palette entry: " + cat + "/" + title);
                Check(MacroBlockCatalog.All.All(s => cats.Contains(s.Category)), "unknown palette category");
                Check(MacroBlockCatalog.All.Select(s => s.Command.Length > 0 ? s.Command : s.Kind.ToString()).GroupBy(x => x).All(g => g.Count() == 1 || g.Key is "SendShortcut"), "duplicate palette control names");
                var d = Draft();
                var repeat = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "group.repeat")); var files = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "group.forEach")); var limit = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "group.timeLimit"));
                Check(repeat.Kind == WindowsStepKind.LoopBegin && MacroLoopSpec.Parse(repeat.Text) is { kind: "repeat", count: 3 } && repeat.Text == "{\"kind\":\"repeat\",\"count\":3}" && repeat.Output == null, "repeat default json " + repeat.Text);
                Check(files.Output == "öğe" && MacroLoopSpec.Parse(files.Text).source == "files" && limit.Text == "{\"seconds\":30}", "forEach / limit defaults");
                Check(MacroBlockCatalog.Text(repeat) == "Repeat N times" && MacroBlockCatalog.ParameterText(repeat) == "3 times" && MacroBlockCatalog.ParameterText(limit) == "30 s" && MacroBlockCatalog.HasParameters(repeat) && MacroBlockCatalog.HasParameters(limit), "card texts");
                Check(MacroBlockCatalog.Text(files) == "For each file" && MacroBlockCatalog.ParameterText(files).Contains("*.pdf"), "file loop text");
                var lines = repeat with { Text = MacroBlock4B.ForEachLinesJson("metin1") };
                Check(MacroBlockCatalog.Text(lines) == "For each line" && MacroBlockCatalog.ParameterText(lines) == "lines of {{metin1}}", "lines loop text");
                var arrange = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "window.arrange"));
                Check(MacroBlockCatalog.ParameterText(arrange) == "main left half" && SystemCommandRegistry.Validate(SystemCommandCall.TryParse(arrange.Text, out var ac, out _) ? ac : null!) == null, "arrange default without section: " + MacroBlockCatalog.ParameterText(arrange));
                var two = WLocal("window.arrange", null, ("mode", "iki pencere"), ("window1", "ana"), ("window2", "abc"), ("ratio", "40"), ("window1Name", "Word"), ("window2Name", "Chrome"));
                Check(MacroBlockCatalog.ParameterText(two) == "Word left 40% · Chrome right", MacroBlockCatalog.ParameterText(two));
                var shot = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "screenshot.save")); var timer = MacroBlockCatalog.Create(d, MacroBlockCatalog.All.Single(s => s.Command == "timer.start"));
                Check(shot.Output == "görüntü1" && SystemCommandCall.TryParse(shot.Text, out var sc, out _) && sc.Args["folder"].Length > 0 && SystemCommandCall.TryParse(timer.Text, out var tc, out _) && tc.Args["minutes"] == "25", "command defaults");
            });
            test("block4b_loop_note_for_toggle_and_one_shot_steps_in_loops", () => {
                foreach (string id in new[] { "audio.toggleSystemMute", "media.playPause", "power.shutdown", "power.keepAwake", "ask.text", "ask.choice", "flow.stop", "open.folder", "open.app" })
                    Check(MacroBlock4B.RepeatsEachRound(WLocal(id)), "note expected: " + id);
                foreach (string id in new[] { "notify.show", "text.replace", "file.copy", "audio.setSystemVolume", "clipboard.setText" }) Check(!MacroBlock4B.RepeatsEachRound(WLocal(id)), "no note: " + id);
                Check(MacroBlock4B.RepeatsEachRound(Begin(WindowsStepKind.ToggleOn, "")) && MacroBlock4B.RepeatsEachRound(Begin(WindowsStepKind.ToggleOff, "")) && !MacroBlock4B.RepeatsEachRound(Begin(WindowsStepKind.InvokeElement, "")), "toggle kinds");
                var d = Draft(); int n = d.Steps.Count;
                d.InsertLoopGroup(Begin(WindowsStepKind.LoopBegin, MacroBlock4B.RepeatJson(2)), n); d.InsertPalette(WLocal("media.playPause"), n + 1);
                using var sequence = new MacroBlockSequence(d); sequence.Sync();
                Check(sequence.Cards[n + 1].LoopNote && !sequence.Cards[0].LoopNote && !sequence.Cards[n].LoopNote, "inside-loop flag");
                Check(sequence.Cards[n + 2].Visible && sequence.Cards[n + 2].Step.Kind == WindowsStepKind.LoopEnd && sequence.Cards[n + 1].Left > sequence.Cards[n].Left, "indented child, visible footer");
                // Reddedilmez: çalıştırma doğrulaması geçer.
                Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) == null, "not refused");
            });
            test("block4b_examples_three_new_ready_and_valid", () => {
                foreach (string id in new[] { "pdfEach", "saveCopy", "pomodoro" }) {
                    var d = Draft(); int n = d.Steps.Count; MacroBlockExamples.Insert(d, id, n);
                    Check(MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)) == null && d.Steps.Skip(n).All(s => WindowsDraft.StepReady(s)), id + ": " + MacroFlow.Error(d.Steps.Select(AutomationMapping.Step)));
                }
                var each = Draft(); int c = each.Steps.Count; MacroBlockExamples.Insert(each, "pdfEach", c);
                Check(each.Steps.Skip(c).Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.SystemCommand, WindowsStepKind.LoopBegin, WindowsStepKind.SystemCommand, WindowsStepKind.LoopEnd, WindowsStepKind.SystemCommand }) && each.Steps[c + 2].Text.Contains("{{öğe}}"), "pdfEach shape");
                var save = Draft(); c = save.Steps.Count; MacroBlockExamples.Insert(save, "saveCopy", c);
                var ids = save.Steps.Skip(c).Select(s => s.Kind == WindowsStepKind.SendShortcut ? "shortcut" : SystemCommandCall.TryParse(s.Text, out var call, out _) ? call.Id : "?").ToArray();
                Check(ids.SequenceEqual(new[] { "shortcut", "wait.fileUpdated", "time.format", "folder.create", "file.copy", "notify.show" }) && save.Steps[c].Text == "Ctrl+S", string.Join(",", ids));
                Check(MacroBlockExamples.All.Count(e => e.Id is "pdfEach" or "saveCopy" or "pomodoro") == 3 && MacroBlockExamples.All.Any(e => e.Title == "25-minute focus timer"), "listed");
                var full = Draft(); for (int i = full.Steps.Count; i < 62; i++) full.InsertPalette(WLocal("notify.show", null, ("metin", "x")), full.Steps.Count);
                bool refused = false; try { MacroBlockExamples.Insert(full, "pdfEach", full.Steps.Count); } catch (InvalidOperationException) { refused = true; } Check(refused, "64 step limit");
            });
            test("block4b_new_step_kind_appended_and_serialization_unchanged", () => {
                Check((int)WindowsStepKind.ReplaceSelection == (int)WindowsStepKind.TimeLimitEnd + 1 && (int)WindowsStepKind.SendShortcut == 25, "enum drift");
                var old = WindowsVerification.Plan().Steps[0]; string json = JsonSerializer.Serialize(old);
                Check(!json.Contains("Replace") && !json.Contains("Output\":null"), "old step json grew new fields");
                var replace = old with { Kind = WindowsStepKind.ReplaceSelection, Text = "ş" }; var back = JsonSerializer.Deserialize<WindowsMacroStep>(JsonSerializer.Serialize(replace))!;
                Check(back.Kind == WindowsStepKind.ReplaceSelection && back.Text == "ş" && JsonSerializer.Serialize(back) == JsonSerializer.Serialize(replace), "round trip");
            });
            test("block4b_bitmap_120dpi_group_and_zaman_web_palette", () => {
                string bitmapRoot = Path.Combine(root, "bitmap"); Directory.CreateDirectory(bitmapRoot);
                var info = new ProcessStartInfo(Path.ChangeExtension(typeof(MacroBlock4BVerification).Assembly.Location, ".exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("--block4-bitmap-test"); info.ArgumentList.Add(bitmapRoot);
                using var p = Process.Start(info) ?? throw new IOException("Bitmap işçisi başlamadı."); var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(90000)) { p.Kill(true); throw new TimeoutException("blok-4 DrawToBitmap süre aşımı"); }
                string log = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult(); Console.Write(log); Check(p.ExitCode == 0, log);
            });
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    // DrawToBitmap: 120 DPI, 1100x720, görünmeden; en çok 3 PNG audit/blok-4/ekran altında.
    internal static int BitmapWorker(string root) {
        try {
            Check(Path.GetFullPath(root).StartsWith(Path.Combine(Path.GetTempPath(), "CustomTouchpad-blok4-test") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "isolated folder required");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
            SystemCommandRegistry.Register(new MediaSystemProvider()); SystemCommandRegistry.Register(new OsSystemProvider());
            using var service = new WindowsMacroService(Path.Combine(root, "settings.windows.json"), () => new NoDesktop(), () => true);
            using var editor = new WindowsMacroPage(service, () => Array.Empty<string>());
            var plan = WindowsVerification.Plan(); plan.Steps.Clear(); editor.DraftModel.Load(plan);
            using var form = new MacroBlockForm(editor, service, () => { }, () => { });
            void Prepare(Form f, Size size) {
                f.StartPosition = FormStartPosition.Manual; f.Location = new(-25000, -25000); f.ShowInTaskbar = false; f.FormBorderStyle = FormBorderStyle.None; _ = f.Handle; f.ClientSize = size;
                void Layout(Control c) { _ = c.Handle; c.PerformLayout(); foreach (Control child in c.Controls) Layout(child); }
                Layout(f); f.PerformLayout(); Application.DoEvents();
                Check(f.DeviceDpi >= 96, "Geçersiz DPI: " + f.DeviceDpi); Check(!f.Visible, "Pencere gösterildi.");
            }
            string output = Path.GetFullPath("audit/blok-4/ekran"); Directory.CreateDirectory(output);
            void Save(string name) {
                using var bitmap = new Bitmap(1100, 720); bitmap.SetResolution(120, 120); form.DrawToBitmap(bitmap, new Rectangle(0, 0, 1100, 720)); bitmap.Save(Path.Combine(output, name));
            }
            form.AddExample("pdfEach"); form.SetPaletteSearch(""); Prepare(form, new(1100, 720));
            var draft = editor.DraftModel;
            Check(draft.Steps.Select(s => s.Kind).SequenceEqual(new[] { WindowsStepKind.SystemCommand, WindowsStepKind.LoopBegin, WindowsStepKind.SystemCommand, WindowsStepKind.LoopEnd, WindowsStepKind.SystemCommand }), "pdfEach steps");
            var palette = (ScrollableControl)form.Controls.Find("blockPalette", true).Single();
            form.SetPaletteSearch("For each"); Application.DoEvents(); Check(palette.Controls.OfType<Button>().Any(b => b.AccessibleName == "For each item"), "palette search");
            form.SetPaletteSearch(""); Application.DoEvents();
            form.Sequence.Sync(); Prepare(form, new(1100, 720)); Save("her-pdfyi-tasi-120.png");
            // 2: ödevi kaydet örneği (yeni taslak)
            plan = WindowsVerification.Plan(); plan.Steps.Clear(); draft.Load(plan); form.AddExample("saveCopy"); form.Sequence.Sync(); Prepare(form, new(1100, 720)); Save("odevi-kaydet-120.png");
            // 3: palet Zaman ve Web açık
            form.SetPaletteSearch(""); foreach (string category in new[] { "Flow", "Screen & Vision", "Windows", "Keyboard", "Variables", "Text", "Prompts & Alerts", "Windows Clipboard", "Multi-Clipboard (1–6)", "Files", "Office", "Audio & Media", "System & Power" }) form.ToggleCategory(category);
            plan = WindowsVerification.Plan(); plan.Steps.Clear(); draft.Load(plan); form.Sequence.Sync();
            Application.DoEvents(); Prepare(form, new(1100, 720));
            foreach (string name in new[] { "Timing", "Web" }) Check(palette.Controls.OfType<Button>().Any(b => b.AccessibleName == name && b.Text.StartsWith("▾")), name + " açık değil");
            // Web paletin üstünde, Zamanlama aşağıda: iki kaydırma konumu aynı resimde yan yana (sol: Zamanlama, sağ: Web).
            using(var top = new Bitmap(1100, 720)) using(var low = new Bitmap(1100, 720)) {
                top.SetResolution(120, 120); low.SetResolution(120, 120);
                form.DrawToBitmap(top, new Rectangle(0, 0, 1100, 720));
                var zaman = palette.Controls.OfType<Button>().Single(b => b.AccessibleName == "Timing");
                palette.ScrollControlIntoView(palette.Controls.OfType<Button>().Single(b => b.AccessibleName == "Timer remaining (min)")); Application.DoEvents();
                form.DrawToBitmap(low, new Rectangle(0, 0, 1100, 720));
                palette.AutoScrollPosition = Point.Empty;
                var strip = palette.RectangleToScreen(palette.ClientRectangle); var origin = form.PointToScreen(Point.Empty);
                var area = new Rectangle(strip.X - origin.X, strip.Y - origin.Y, strip.Width, strip.Height);
                area.Intersect(new Rectangle(0, 0, 1100, 720));
                using(var g = Graphics.FromImage(top)) g.DrawImage(low, new Rectangle(area.Right + 30, area.Y, area.Width, area.Height), area, GraphicsUnit.Pixel);
                top.Save(Path.Combine(output, "palet-zaman-web-120.png"));
            }
            foreach (string category in new[] { "Flow", "Screen & Vision", "Windows", "Keyboard", "Variables", "Text", "Prompts & Alerts", "Windows Clipboard", "Multi-Clipboard (1–6)", "Files", "Office", "Audio & Media", "System & Power" }) form.ToggleCategory(category);
            Check(Directory.GetFiles(output, "*.png").Length <= 3, "En fazla 3 PNG"); Console.WriteLine("BLOCK4_BITMAP three 1100x720 dpi=120; hidden DrawToBitmap"); return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private sealed class NoDesktop : IWindowsDriver
    {
        public WindowsInspection Inspect(IntPtr h, CancellationToken t) => throw new InvalidOperationException("Ekransız test masaüstünü okumaz.");
        public WindowsInspection InspectPoint(IntPtr h, Point p, CancellationToken t) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget w, CancellationToken t) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget w, WindowsMacroStep s, CancellationToken t) => throw new InvalidOperationException("Ekransız test göndermez.");
        public void Dispose() { }
    }
}
