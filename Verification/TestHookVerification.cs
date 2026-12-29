using System.Drawing;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class TestHookVerification
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (Exception ex) when (ex is InvalidDataException or JsonException) { return; } throw new InvalidOperationException("Expected refusal."); }
    private static T Await<T>(Task<T> task)
    {
        long deadline = Environment.TickCount64 + 8000;
        while (!task.IsCompleted && Environment.TickCount64 < deadline) { Application.DoEvents(); Thread.Sleep(2); }
        Check(task.IsCompleted, "Fixture timed out."); return task.GetAwaiter().GetResult();
    }
    private sealed class Driver : IWindowsDriver
    {
        internal int Executions, Inspections;
        internal bool Password, Complete = true;
        internal IdentityMismatch Mismatch;
        internal WindowsInspection Inspection {
            get {
                var target = WindowsVerification.Plan().Target;
                var selector = new WindowsElementSelector("button-1", "send", "Button", "BUTTON", "Örnek düğme") { ScopeClassName = target.ClassName };
                var element = new WindowsElementInfo("button-1", null, 1, "Örnek düğme", "Button", selector, new Rectangle(10, 10, 40, 40), false, false, "fixture") {
                    IsPassword = Password, CanInvoke = true, Actions = new() { WindowsStepKind.InvokeElement, WindowsStepKind.WaitForElement } };
                var root = new WindowsElementInfo("root", null, 0, target.Title, "Window", selector with { ControlType = "Window", RuntimeId = "root" }, new Rectangle(0, 0, 200, 200), false, false, "fixture");
                return new(target, new[] { root, element }, "fixture") { PointElement = element, Complete = Complete };
            }
        }
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) { token.ThrowIfCancellationRequested(); Inspections++; return Inspection; }
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) { token.ThrowIfCancellationRequested(); if (Mismatch != IdentityMismatch.None) throw new WindowsOperationException("fixture mismatch") { IdentityMismatch = Mismatch }; Executions++; return new(true, "fixture", true) { Method = WindowsActionMethod.Invoke }; }
        public void Dispose() { }
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string _old = AyarlarYoneticisi.DosyaYolu;
        internal readonly Driver Driver = new();
        internal readonly string Settings;
        internal readonly WindowsMacroService Service;
        internal readonly ProfileStore Profile;
        internal Fixture(string folder)
        {
            Settings = Path.Combine(folder, "testhook", Guid.NewGuid().ToString("N"), "ayarlar.json");
            AyarlarYoneticisi.Yapilandir(Settings); Check(AyarlarYoneticisi.Yukle().Basarili && AyarlarYoneticisi.Kaydet().Basarili, "Settings failed.");
            Service = new(Settings + ".windows.json", () => Driver, () => true);
            Service.Save(WindowsVerification.Plan()); Profile = new(Settings); Profile.Initialize(AyarlarYoneticisi.KopyaAl(), Service);
        }
        internal TestHookCommands Commands() => new(Service, () => Profile) { RuntimeActive = () => false, LocatePoint = (_, _, _) => Task.FromResult(new Point(20, 20)) };
        internal TestHookResponse Send(TestHookCommands commands, string cmd, params string[] args) => Await(commands.ExecuteAsync(new(cmd, args), CancellationToken.None));
        public void Dispose() { Service.Dispose(); AyarlarYoneticisi.Yapilandir(_old); }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad", "ayarlar.json");
        test("testhook_startup_requires_explicit_settings", () => {
            foreach (var args in new[] { new[] { "--test-hook" }, new[] { "--test-hook", "--settings" }, new[] { "--test-hook", "--settings", "--no-input" }, new[] { "--test-hook", "--settings", "a", "--settings", "b" } })
                Check(!TestHookProtocol.ValidateStartup(args, out _, out string error) && error.Length > 0, "Accepted missing/duplicate settings.");
        });
        test("testhook_startup_rejects_real_profile_aliases_without_opening", () => {
            foreach (string path in new[] { real, real.ToUpperInvariant(), Path.Combine(Path.GetDirectoryName(real)!, "..", "CustomTouchpad", "ayarlar.json"), real + ":alias", real + "." })
                Check(!TestHookProtocol.ValidateStartup(new[] { "--test-hook", "--settings", path }, out _, out _), "Accepted protected path.");
        });
        test("testhook_startup_accepts_isolated_and_session_pipe_name", () => {
            string path = Path.Combine(folder, "hook-startup", "ayarlar.json");
            Check(TestHookProtocol.ValidateStartup(new[] { "--test-hook", "--settings", path }, out string? actual, out _) && actual == Path.GetFullPath(path), "Isolated path rejected.");
            Check(TestHookProtocol.PipeName == "CustomTouchpad.TestHook." + System.Diagnostics.Process.GetCurrentProcess().SessionId, "Wrong pipe name.");
        });
        test("testhook_startup_rejects_hardlinked_settings_family", () => {
            string directory = Path.Combine(folder, "testhook-hardlink"); Directory.CreateDirectory(directory);
            string source = Path.Combine(folder, "testhook-external-source.json"), settings = Path.Combine(directory, "ayarlar.json");
            File.WriteAllText(source, "{}", new UTF8Encoding(false));
            Check(CreateHardLink(settings + ".windows.json", source, IntPtr.Zero), "Fixture hardlink unavailable: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            Check(!TestHookProtocol.ValidateStartup(new[] { "--test-hook", "--settings", settings }, out _, out _), "Hardlinked sidecar accepted.");
        });
        test("testhook_only_device_gate_bypassed", () => {
            Check(Program.CommandDeviceMissing(false, false, IntPtr.Zero) && Program.CommandDeviceMissing(false, true, IntPtr.Zero), "Normal device gate lost.");
            Check(!Program.CommandDeviceMissing(false, true, (IntPtr)1) && !Program.CommandDeviceMissing(true, false, IntPtr.Zero), "Device gate wrong.");
            Check(Program.MacroRequestBlockReason(CalismaModu.Etkin, false, true, false) != null && Program.MacroRequestBlockReason(CalismaModu.Etkin, false, false, true) != null, "Training/pick gates lost.");
        });
        test("testhook_acl_current_user_only", () => {
            var security = TestHookProtocol.Security(); var sid = WindowsIdentity.GetCurrent().User!;
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
            Check(security.AreAccessRulesProtected && sid.Equals(security.GetOwner(typeof(SecurityIdentifier))), "Owner/inheritance changed.");
            Check(rules.Length == 1 && rules[0].IdentityReference.Equals(sid) && rules[0].AccessControlType == AccessControlType.Allow && rules[0].PipeAccessRights == PipeAccessRights.FullControl, "Broad ACL.");
        });
        test("testhook_protocol_invalid_json_command_and_arity", () => {
            foreach (string line in new[] { "{", "null", "{}", "{\"cmd\":\"unknown\",\"args\":[]}", "{\"cmd\":\"trigger\",\"args\":[]}", "{\"cmd\":\"ping\",\"args\":[\"extra\"]}", "{\"cmd\":\"mark\",\"args\":[null]}" }) Reject(() => TestHookProtocol.Parse(line));
        });
        test("testhook_protocol_utf8_and_size", () => {
            var request = TestHookProtocol.Parse("{\"cmd\":\"mark\",\"args\":[\"Türkçe işaret\"]}");
            Check(request.Args.Single() == "Türkçe işaret", "Unicode changed.");
            Reject(() => TestHookProtocol.Parse(new string('a', TestHookProtocol.MaxLine + 1)));
            using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("Türkçe\n")), Encoding.UTF8);
            Check(Await(TestHookProtocol.ReadLineAsync(reader, CancellationToken.None)) == "Türkçe", "UTF-8 framing failed.");
        });
        test("testhook_transport_sequential_recovery_acl_and_shutdown_reply", () => {
            string name = "CustomTouchpad.TestHook.fixture." + Guid.NewGuid().ToString("N"); int calls = 0; bool shutdown = false;
            using var server = new TestHookServer((request, _) => { Interlocked.Increment(ref calls); return Task.FromResult(TestHookResponse.Success(request.Args.FirstOrDefault() ?? request.Cmd)); }, () => shutdown = true, name);
            server.Start();
            TestHookResponse RoundTrip(string line) {
                using var timeout = new CancellationTokenSource(5000);
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                pipe.Connect(2000);
                Check(pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Count == 1, "Real pipe ACL broadened.");
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
                writer.WriteLine(line);
                return JsonSerializer.Deserialize<TestHookResponse>(Await(TestHookProtocol.ReadLineAsync(reader, timeout.Token)), TestHookProtocol.Json)!;
            }
            Check(!RoundTrip("{").Ok && !RoundTrip("{\"cmd\":\"unknown\",\"args\":[]}").Ok, "Malformed request accepted.");
            Check(RoundTrip("{\"cmd\":\"mark\",\"args\":[\"Türkçe\"]}").Message == "Türkçe", "Transport Unicode lost.");
            Check(RoundTrip("{\"cmd\":\"shutdown\",\"args\":[]}").Ok, "Shutdown reply lost.");
            Await(server.Completion.ContinueWith(_ => true)); Check(calls == 2 && shutdown, "Bad requests reached host or shutdown missing.");
        });
        test("testhook_client_exit_codes_single_json_line", () => {
            string name = "CustomTouchpad.TestHook.fixture." + Guid.NewGuid().ToString("N");
            using var server = new TestHookServer((r, _) => Task.FromResult(r.Cmd == "ping" ? TestHookResponse.Success("Türkçe") : TestHookResponse.Error("fixture error")), () => { }, name); server.Start();
            TextWriter original = Console.Out; using var output = new StringWriter();
            try {
                Console.SetOut(output);
                Check(Await(TestHookProtocol.SendAsync(new[] { "ping" }, name)) == 0, "Success exit wrong.");
                Check(Await(TestHookProtocol.SendAsync(new[] { "mark", "fixture" }, name)) == 1, "Error exit wrong.");
                Check(Await(TestHookProtocol.SendAsync(new[] { "ping" }, name + ".missing")) == 3, "No-channel exit wrong.");
            }
            finally { Console.SetOut(original); }
            var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Check(lines.Length == 3 && lines.All(line => JsonDocument.Parse(line).RootElement.TryGetProperty("ok", out _)), "Client output not single-line JSON.");
        });
        test("testhook_pipe_collision_refused_and_listener_cancellable", () => {
            string name = "CustomTouchpad.TestHook.fixture." + Guid.NewGuid().ToString("N");
            using var first = new TestHookServer((_, _) => Task.FromResult(TestHookResponse.Success("fixture")), () => { }, name); first.Start();
            using var other = new TestHookServer((_, _) => Task.FromResult(TestHookResponse.Success("fixture")), () => { }, name);
            bool refused = false; try { other.Start(); } catch (IOException) { refused = true; }
            Check(refused, "Second server acquired existing pipe."); first.Dispose(); Await(first.Completion.ContinueWith(_ => true));
        });
        test("testhook_ui_dispatch_runs_on_ui_without_blocking", () => {
            using var ui = new Control(); _ = ui.Handle; int expectedThread = Environment.CurrentManagedThreadId;
            var release = new TaskCompletionSource<int>(); int actualThread = 0;
            var task = Task.Run(() => TestHookCommands.OnUiAsync(ui, async () => { actualThread = Environment.CurrentManagedThreadId; return await release.Task; }, CancellationToken.None));
            long deadline = Environment.TickCount64 + 2000;
            while (actualThread == 0 && Environment.TickCount64 < deadline) { Application.DoEvents(); Thread.Sleep(2); }
            Check(actualThread == expectedThread && !task.IsCompleted, "Wrong dispatcher or UI blocked.");
            release.SetResult(7); Check(Await(task) == 7, "Result lost.");
        });
        test("testhook_ui_cancelled_queue_never_executes", () => {
            using var ui = new Control(); _ = ui.Handle; using var cancel = new CancellationTokenSource(); cancel.Cancel(); bool ran = false;
            var task = TestHookCommands.OnUiAsync(ui, () => { ran = true; return Task.FromResult(true); }, cancel.Token);
            Application.DoEvents(); Check(task.IsCanceled && !ran, "Cancelled command ran.");
        });
        test("testhook_trigger_and_region_forward_once", () => {
            using var f = new Fixture(folder); string? gesture = null; TriggerRef? region = null; int calls = 0;
            var commands = new TestHookCommands(f.Service, () => f.Profile) { RequestGesture = name => { gesture = name; calls++; }, RequestRegion = trigger => { region = trigger; calls++; } };
            Check(f.Send(commands, "trigger", "Örnek").Ok && f.Send(commands, "trigger-region", "2", "3").Ok, "Request failed.");
            Check(calls == 2 && gesture == "Örnek" && region == TriggerRef.Tap(2, 3) && f.Driver.Executions == 0, "New execution path.");
            Check(!f.Send(commands, "trigger-region", "0", "3").Ok && calls == 2, "Invalid region dispatched.");
        });
        test("testhook_diagnostic_uses_program_request_without_send", () => {
            using var f = new Fixture(folder); Check(Program.Mode == CalismaModu.Tani, "Expected diagnostic baseline.");
            var c = f.Commands(); Check(f.Send(c, "trigger", "Tanı jesti").Ok && f.Send(c, "trigger-region", "1", "1").Ok, "Request not forwarded.");
            Check(Program.Status.Contains("no command sent") && f.Driver.Executions == 0, "Diagnostic sent.");
        });
        test("testhook_questions_topmost_text_index_and_cleanup", () => {
            int first = -1, second = -1;
            using var one = TestHookQuestions.Register("ilk", new[] { "Evet", "Hayır" }, i => first = i);
            using (TestHookQuestions.Register("üst", new[] { "Ekle", "Ekleme" }, i => second = i)) {
                Check(TestHookQuestions.Snapshot().Length == 2 && TestHookQuestions.Answer("Ekleme").Ok && second == 1 && first == -1, "Wrong question/button.");
                Check(!TestHookQuestions.Answer("0").Ok && !TestHookQuestions.Answer("eksik").Ok, "Invalid answer accepted.");
            }
            Check(TestHookQuestions.Answer("1").Ok && first == 0, "1-based answer failed.");
        });
        test("testhook_questions_empty_and_duplicate_label_refused", () => {
            Check(!TestHookQuestions.IsOpen && !TestHookQuestions.Answer("1").Ok, "Stale question.");
            using var q = TestHookQuestions.Register("fixture", new[] { "aynı", "aynı" }, _ => throw new Exception("Must not click"));
            Check(!TestHookQuestions.Answer("aynı").Ok, "Ambiguous button clicked.");
        });
        test("testhook_pick_reuses_scope_identity_rejection", () => {
            using var f = new Fixture(folder); var expected = f.Driver.Inspection.Target; bool accepted = false;
            var c = new TestHookCommands(f.Service, () => f.Profile) { PickWindow = (_, _) => {
                var wrong = f.Driver.Inspection with { Target = expected with { ExecutablePath = @"C:\Other\Other.exe" } };
                WindowsScopeRules.Capture(expected, wrong); accepted = true; return Task.FromResult(TestHookResponse.Success("unexpected"));
            } };
            Check(!f.Send(c, "pick-window", "0x123").Ok && !accepted && f.Driver.Executions == 0, "Other application admitted.");
            Check(!f.Send(c, "pick-window", "bad").Ok, "Bad HWND accepted.");
        });
        test("testhook_setup_persists_valid_template_idempotently", () => {
            using var f = new Fixture(folder); var c = f.Commands(); Check(f.Send(c, "setup-test-gesture", "Kanca jesti").Ok, "Setup failed.");
            byte[] before = File.ReadAllBytes(f.Settings); Check(f.Send(c, "setup-test-gesture", "Kanca jesti").Ok, "Repeat failed.");
            Check(before.SequenceEqual(File.ReadAllBytes(f.Settings)) && f.Profile.Snapshot().Gestures.Count(g => g.Name == "Kanca jesti") == 1, "Recreated template.");
            Check(Dollar1.IsValidTemplate(AyarlarYoneticisi.KopyaAl().ozel_sablonlar["Kanca jesti"]), "Invalid 64-point template.");
        });
        test("testhook_bind_updates_global_and_preserves_other_bindings", () => {
            using var f = new Fixture(folder); var c = f.Commands(); f.Send(c, "setup-test-gesture", "bir"); f.Send(c, "setup-test-gesture", "iki");
            Check(f.Send(c, "bind", "bir", "Örnek windows makrosu").Ok && f.Send(c, "bind", "iki", "Örnek windows makrosu").Ok, "Bind failed.");
            var before = f.Profile.Snapshot(); string retained = before.Bindings.Single(b => b.TriggerRef.GestureId == before.Gestures.Single(g => g.Name == "iki").Id).Id;
            Check(f.Send(c, "bind", "bir", "Örnek windows makrosu").Ok, "Update failed.");
            var loaded = new ProfileStore(f.Settings).Snapshot(); Check(loaded.Bindings.Count == 2 && loaded.Bindings.Any(b => b.Id == retained), "Other binding removed or duplicate inserted.");
            Check(!f.Send(c, "bind", "yok", "Örnek windows makrosu").Ok, "Missing gesture accepted.");
        });
        test("testhook_scope_persistence_and_invalid_scope_no_write", () => {
            using var f = new Fixture(folder); var c = f.Commands();
            Check(f.Send(c, "set-scope", "Örnek windows makrosu", "current").Ok, "Scope failed.");
            Check(new WindowsMacroStore(f.Settings + ".windows.json").Definitions.Single().WindowScope == WindowsWindowScope.CurrentDocument, "Scope not saved.");
            byte[] before = File.ReadAllBytes(f.Settings + ".windows.json");
            Check(!f.Send(c, "set-scope", "Örnek windows makrosu", "invalid").Ok && before.SequenceEqual(File.ReadAllBytes(f.Settings + ".windows.json")), "Invalid scope mutated store.");
        });
        test("testhook_macros_ping_and_last_run_contract", () => {
            using var f = new Fixture(folder); var c = f.Commands();
            Check(JsonSerializer.Serialize(f.Send(c, "ping").Data).Contains(f.Settings.Replace("\\", "\\\\")), "Ping settings missing.");
            Check(JsonSerializer.Serialize(f.Send(c, "macros").Data).Contains("stepCount"), "Catalog missing.");
            Await(f.Service.RunAsync(WindowsVerification.Plan(WindowsStepKind.InvokeElement)));
            string json = JsonSerializer.Serialize(f.Send(c, "last-run").Data);
            Check(json.Contains("macroName") && json.Contains("Verified") && json.Contains("Sent") && json.Contains("method") && json.Contains("identityMismatch"), "Run contract missing.");
        });
        test("testhook_wait_idle_covers_runtime_and_questions", () => {
            using var f = new Fixture(folder); var c = new TestHookCommands(f.Service, () => f.Profile) { RuntimeActive = () => true };
            Check(!f.Send(c, "wait-idle", "0").Ok, "Active dispatch reported idle.");
            var idle = f.Commands(); using (TestHookQuestions.Register("fixture", new[] { "ok" }, _ => { })) Check(!f.Send(idle, "wait-idle", "0").Ok, "Question reported idle.");
            Check(f.Send(idle, "wait-idle", "0").Ok && !f.Send(idle, "wait-idle", "60001").Ok, "Idle/limit wrong.");
        });
        test("testhook_last_run_preserves_identity_mismatch", () => {
            using var f = new Fixture(folder); var c = f.Commands(); f.Driver.Mismatch = IdentityMismatch.Tab;
            Await(f.Service.RunAsync(WindowsVerification.Plan(WindowsStepKind.InvokeElement)));
            string json = JsonSerializer.Serialize(f.Send(c, "last-run").Data);
            Check(json.Contains("Tab") && json.Contains("Failed") && f.Driver.Executions == 0, "Mismatch dropped or sent.");
        });
        test("testhook_wait_idle_covers_extra_window_read", () => {
            using var f = new Fixture(folder); var c = f.Commands();
            using (TestHookActivity.EnterSelection()) Check(!f.Send(c, "wait-idle", "0").Ok, "Pending selection reported idle.");
            Check(f.Send(c, "wait-idle", "0").Ok, "Selection remained busy.");
        });
        test("testhook_record_shared_inspect_draft_store_and_scope", () => {
            using var f = new Fixture(folder); var c = f.Commands(); string path = Path.Combine(Path.GetDirectoryName(f.Settings)!, "script.json");
            File.WriteAllText(path, "{\"hwnd\":\"7B\",\"macroName\":\"Kayıt\",\"scope\":\"current\",\"steps\":[{\"type\":\"Button\",\"name\":\"Örnek\",\"perform\":false}]}", new UTF8Encoding(false));
            var reply = f.Send(c, "record", path); Check(reply.Ok, reply.Message);
            var saved = new WindowsMacroStore(f.Settings + ".windows.json").Definitions.Single(m => m.Name == "Kayıt");
            Check(saved.WindowScope == WindowsWindowScope.CurrentDocument && saved.Steps.Single().Element.AutomationId == "send" && f.Driver.Inspections > 0 && f.Driver.Executions == 0, "Record bypassed inspection/draft or sent input.");
        });
        test("testhook_record_invalid_scope_refused_before_inspection", () => {
            using var f = new Fixture(folder); string path = Path.Combine(Path.GetDirectoryName(f.Settings)!, "script.json");
            File.WriteAllText(path, "{\"hwnd\":\"7B\",\"macroName\":\"Geçersiz\",\"scope\":\"bad\",\"steps\":[{\"type\":\"Button\"}]}", new UTF8Encoding(false));
            Check(!f.Send(f.Commands(), "record", path).Ok && f.Driver.Inspections == 0 && f.Service.Definitions.Count == 1, "Invalid scope recorded.");
        });
        test("testhook_mark_privacy_filter_and_visible_marker", () => {
            using var f = new Fixture(folder); MacroTrace.Configure(Path.Combine(Path.GetDirectoryName(f.Settings)!, "logs"));
            try {
                MacroTrace.Protect("private-secret"); Check(f.Send(f.Commands(), "mark", "kanca-oturum-721cb private-secret https://example.test/path?secret=x").Ok, "Mark failed.");
                MacroTrace.Flush(); string log = File.ReadAllText(MacroTrace.CurrentFile!);
                Check(log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement.GetProperty("area").GetString()).Contains("testhook") && log.Contains("mark") && log.Contains("kanca-oturum-721cb") && !log.Contains("private-secret") && !log.Contains("secret=x"), "Marker leaked or disappeared.");
            }
            finally { MacroTrace.Shutdown(); }
        });
        test("testhook_record_password_never_becomes_ready", () => {
            using var f = new Fixture(folder); var c = f.Commands(); f.Driver.Password = true; string path = Path.Combine(Path.GetDirectoryName(f.Settings)!, "script.json");
            File.WriteAllText(path, "{\"hwnd\":\"7B\",\"macroName\":\"Parola\",\"steps\":[{\"type\":\"Button\",\"perform\":false}]}", new UTF8Encoding(false));
            var reply = f.Send(c, "record", path);
            Check(!reply.Ok || !f.Service.Definitions.Single(m => m.Name == "Parola").IsReady, "Password action became ready.");
            Check(f.Driver.Executions == 0, "Password sent.");
        });
        test("testhook_protocol_accepts_new_5_commands_and_enforces_arity", () => {
            Check(TestHookProtocol.Parse("{\"cmd\":\"input-state\",\"args\":[]}").Cmd == "input-state", "input-state");
            Check(TestHookProtocol.Parse("{\"cmd\":\"trigger-emergency\",\"args\":[]}").Cmd == "trigger-emergency", "trigger-emergency");
            Check(TestHookProtocol.Parse("{\"cmd\":\"inject-touch-seq\",\"args\":[\"{}\"]}").Cmd == "inject-touch-seq", "inject-touch-seq");
            Check(TestHookProtocol.Parse("{\"cmd\":\"rail-control\",\"args\":[\"state\"]}").Cmd == "rail-control", "rail-control 1 arg");
            Check(TestHookProtocol.Parse("{\"cmd\":\"rail-control\",\"args\":[\"delta\",\"10\"]}").Cmd == "rail-control", "rail-control 2 args");
            Check(TestHookProtocol.Parse("{\"cmd\":\"set-setting\",\"args\":[\"oyun_korumasi\",\"false\"]}").Cmd == "set-setting", "set-setting");
            foreach (var bad in new[] {
                "{\"cmd\":\"input-state\",\"args\":[\"x\"]}",
                "{\"cmd\":\"trigger-emergency\",\"args\":[\"x\"]}",
                "{\"cmd\":\"inject-touch-seq\",\"args\":[]}",
                "{\"cmd\":\"rail-control\",\"args\":[]}",
                "{\"cmd\":\"rail-control\",\"args\":[\"delta\",\"1\",\"extra\"]}",
                "{\"cmd\":\"set-setting\",\"args\":[\"oyun_korumasi\"]}"
            }) Reject(() => TestHookProtocol.Parse(bad));
        });
        test("testhook_inject_touch_seq_bounds_and_validation", () => {
            using var f = new Fixture(folder); var c = f.Commands();
            // 0 steps
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[]}").Ok, "0 steps rejected");
            // 65 steps
            string manySteps = "{\"steps\":[" + string.Join(",", Enumerable.Repeat("{\"delayMs\":0,\"frame\":{\"device\":1,\"contacts\":[]}}", 65)) + "]}";
            Check(!f.Send(c, "inject-touch-seq", manySteps).Ok, "65 steps rejected");
            // delayMs out of bounds
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[{\"delayMs\":-1,\"frame\":{\"device\":1,\"contacts\":[]}}]}").Ok, "negative delay rejected");
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[{\"delayMs\":1001,\"frame\":{\"device\":1,\"contacts\":[]}}]}").Ok, ">1000ms delay rejected");
            // total delay > 5000ms
            string overTotal = "{\"steps\":[" + string.Join(",", Enumerable.Repeat("{\"delayMs\":1000,\"frame\":{\"device\":1,\"contacts\":[]}}", 6)) + "]}";
            Check(!f.Send(c, "inject-touch-seq", overTotal).Ok, ">5000ms total delay rejected");
            // coordinates out of [0..1], device <= 0, contacts > 10
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[{\"delayMs\":0,\"frame\":{\"device\":1,\"contacts\":[{\"id\":0,\"x\":1.5,\"y\":0.5,\"touching\":true,\"confident\":true}]}}]}").Ok, "x>1 rejected");
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[{\"delayMs\":0,\"frame\":{\"device\":1,\"contacts\":[{\"id\":0,\"x\":0.5,\"y\":-0.1,\"touching\":true,\"confident\":true}]}}]}").Ok, "y<0 rejected");
            Check(!f.Send(c, "inject-touch-seq", "{\"steps\":[{\"delayMs\":0,\"frame\":{\"device\":0,\"contacts\":[]}}]}").Ok, "device=0 rejected");
            string eleven = "{\"steps\":[{\"delayMs\":0,\"frame\":{\"device\":1,\"contacts\":[" + string.Join(",", Enumerable.Range(0, 11).Select(i => $"{{\"id\":{i},\"x\":0.1,\"y\":0.1}}")) + "]}}]}";
            Check(!f.Send(c, "inject-touch-seq", eleven).Ok, "11 contacts rejected");
            // Valid 2-frame down/up sequence
            string valid = "{\"steps\":[{\"delayMs\":0,\"frame\":{\"device\":99,\"contacts\":[{\"id\":0,\"x\":0.4,\"y\":0.5,\"touching\":true,\"confident\":true}],\"complete\":true}},{\"delayMs\":0,\"frame\":{\"device\":99,\"contacts\":[],\"complete\":true}}]}";
            var res = f.Send(c, "inject-touch-seq", valid);
            Check(res.Ok && !Program.ThreeFingerDrag.IsActive, "Valid 2-frame sequence failed or left drag active: " + res.Message);
        });
        test("testhook_set_setting_whitelist_and_session_marker_isolated", () => {
            using var f = new Fixture(folder); var c = f.Commands();
            string marker = f.Settings + ".touchpad-session.json";
            Check(!f.Send(c, "set-setting", "tema", "koyu").Ok, "non-whitelisted key rejected");
            Check(!f.Send(c, "set-setting", "imlec_yakalama", "true").Ok, "imlec_yakalama rejected");
            Check(!f.Send(c, "set-setting", "uc_parmak_modu", "Invalid").Ok, "invalid three finger mode rejected");
            Check(!f.Send(c, "set-setting", "bloke_jestleri", "maybe").Ok, "invalid bool rejected");
            Check(!f.Send(c, "set-setting", "baslangic_modu", "Bogus").Ok, "invalid startup mode rejected");
            Check(f.Send(c, "set-setting", "bloke_jestleri", "true").Ok && File.Exists(marker), "session marker created on ownership flag");
            Check(f.Send(c, "set-setting", "bloke_jestleri", "false").Ok && !File.Exists(marker), "session marker removed when flags cleared");
            Check(f.Send(c, "set-setting", "uc_parmak_modu", "ThreeFingerDrag").Ok && AyarlarYoneticisi.AktifAyarlar.uc_parmak_modu == "ThreeFingerDrag", "uc_parmak_modu updated");
            Check(f.Send(c, "set-setting", "baslangic_modu", "IlkDokunustaEtkin").Ok && AyarlarYoneticisi.AktifAyarlar.baslangic_modu == "IlkDokunustaEtkin", "baslangic_modu updated");
            Check(f.Send(c, "set-setting", "oyun_korumasi", "false").Ok && !AyarlarYoneticisi.AktifAyarlar.oyun_korumasi, "oyun_korumasi updated");
        });
        test("testhook_rail_control_bounds_and_emergency_and_shutdown_release", () => {
            using var f = new Fixture(folder);
            using var rail = new SliderRailSession();
            bool emergencyCalled = false;
            var c = new TestHookCommands(f.Service, () => f.Profile) {
                RuntimeActive = () => false,
                RailProvider = () => rail,
                TriggerEmergency = () => emergencyCalled = true
            };
            Check(!f.Send(c, "rail-control", "delta", "101").Ok, "delta 101 rejected");
            Check(!f.Send(c, "rail-control", "delta", "-101").Ok, "delta -101 rejected");
            Check(!f.Send(c, "rail-control", "bogus").Ok, "unknown rail subcommand rejected");
            Check(f.Send(c, "rail-control", "state").Ok, "rail state ok");
            Check(f.Send(c, "rail-control", "cancel").Ok && rail.Phase == SliderRailPhase.Idle && !rail.IsPointerDown, "rail cancel releases");
            Check(f.Send(c, "trigger-emergency").Ok && emergencyCalled, "trigger-emergency invokes handler");
            var state = f.Send(c, "input-state");
            string stateJson = JsonSerializer.Serialize(state.Data);
            foreach (string prop in new[] { "mode", "threeFingerMode", "multiFingerOwned", "twoFingerPinchOwned", "twoFingerScrollOwned", "twoFingerTapOwned", "threeFingerDragActive", "tipTapTracking", "clipboardLayerOpen", "clickGuardArmed", "railPhase", "railPercent", "railPointerDown", "soundboardPlaying", "lastTriggeredEvent", "status" })
                Check(stateJson.Contains("\"" + prop + "\""), "input-state missing property: " + prop);
            Check(f.Send(c, "shutdown").Ok && !Program.ThreeFingerDrag.IsActive && !rail.IsPointerDown, "shutdown cleanly releases drag/rail");
        });
    }
}
