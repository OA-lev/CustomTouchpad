using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CustomTouchpad;

internal static class MacroTraceVerification
{
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    private sealed class Driver : IWindowsDriver
    {
        internal long RunId;
        internal ApartmentState Apartment;
        internal int Calls;
        internal bool Fail;
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => new(WindowsVerification.Plan().Target, Array.Empty<WindowsElementInfo>(), "test");
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => Inspect(window, token);
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => Inspect((IntPtr)target.Handle, token);
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) {
            RunId = MacroTrace.CurrentRunId; Apartment = Thread.CurrentThread.GetApartmentState(); Calls++;
            MacroTrace.Stage(Fail ? "verify-read" : "set-value");
            if (Fail && Calls == 2) {
                try { throw new COMException("Yalıtılmış sağlayıcı hatası.", unchecked((int)0x80040201)); }
                catch (Exception ex) { throw new WindowsOperationException("Geri okuma başarısız.", false, ex); }
            }
            // Intentionally echo sensitive text in the fake result: the logger still must remove it.
            return new(true, "Taklit sürücü: " + step.Text, true);
        }
        public void Dispose() { }
    }
    private sealed class ElectronDriver : IAutomationDriver
    {
        internal long RunId;
        public AutomationTechnology Technology => AutomationTechnology.Electron;
        public IReadOnlyList<WindowsStepKind> Capabilities => new[] { WindowsStepKind.SetText };
        public Task<AutomationInspection> InspectAsync(AutomationTarget target, CancellationToken token = default) => Task.FromResult(new AutomationInspection(target, Array.Empty<AutomationElementInfo>(), "test"));
        public Task<AutomationInspection> InspectPointAsync(AutomationTarget target, Point point, CancellationToken token = default) => InspectAsync(target, token);
        public async Task<AutomationActionResult> ExecuteAsync(AutomationTarget target, AutomationStep step, CancellationToken token = default) {
            await Task.Yield(); RunId = MacroTrace.CurrentRunId;
            MacroTrace.Info("driver", "electron.fake", "Taklit Electron sürücüsü."); return new(AutomationStatus.Verified, "Taklit sonuç.", true);
        }
    }
    private sealed class Provider : ISystemCommandProvider
    {
        internal long RunId;
        public IReadOnlyList<SystemCommandInfo> Commands { get; } = new[] { new SystemCommandInfo("trace.test.echo", "Test", "Test", "Yalıtılmış", Array.Empty<SystemCommandParam>()) };
        public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token) {
            await Task.Yield(); RunId = MacroTrace.CurrentRunId; return new(AutomationStatus.Verified, "Yalıtılmış sistem komutu.", true);
        }
    }
    private sealed class BrokenData { public string Value => throw new InvalidOperationException("serialization failure"); }
    internal static void RunCases(Action<string, Action> Case, string evidenceFolder)
    {
        string root = Path.Combine(Path.GetTempPath(), "CustomTouchpad-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        AyarlarYoneticisi.Yapilandir(Path.Combine(root, "settings", "ayarlar.json"));
        int index = 0;
        string Fresh() => Path.Combine(root, (++index).ToString());
        string ReadLog() { MacroTrace.Flush(); return string.Join("\n", Directory.GetFiles(MacroTrace.Folder!, "gunluk-*.jsonl").OrderBy(p => p).Select(File.ReadAllText)); }
        JsonElement[] Records() => ReadLog().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => { using var doc = JsonDocument.Parse(s); return doc.RootElement.Clone(); }).ToArray();
        Case("trace_unconfigured_noop", () => {
            Check(!MacroTrace.Enabled && MacroTrace.Folder == null, "test process configured production logging");
            MacroTrace.Info("run", "run.begin", "disabled"); MacroTrace.Flush();
            Check(MacroTrace.CurrentFile == null && Directory.GetFiles(root).Length == 0, "unconfigured logger wrote a file");
        });
        Case("device_trace_restart_and_existing_owner", () => {
            string folder = Fresh(); DeviceTrace.StartCore(folder, false);
            string first = DeviceTrace.FilePath!;
            try {
                bool rejected = false;
                try { DeviceTrace.StartCore(folder, false); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected && DeviceTrace.Enabled && DeviceTrace.FilePath == first, "second start replaced active recorder");
                DeviceTrace.Event("status", new { length = 7 });
            } finally { DeviceTrace.Stop(); }
            Check(!DeviceTrace.Enabled && File.ReadAllText(first).Contains("\"stop\""), "first recorder did not stop");
            DeviceTrace.StartCore(folder, false); string second = DeviceTrace.FilePath!;
            try { DeviceTrace.Event("probe"); } finally { DeviceTrace.Stop(); }
            Check(first != second && File.Exists(first) && File.ReadAllText(second).Contains("\"probe\""), "restart overwrote first recording");
        });
        Case("trace_jsonl_bomless_schema_start_and_exception", () => {
            MacroTrace.Configure(Fresh());
            Exception error; try { throw new COMException("Taklit COM hatası.", unchecked((int)0x80040201)); } catch (Exception ex) { error = ex; }
            MacroTrace.Error("driver", "invoke", "Taklit çağrı.", new { title = new string('x', 200) }, error);
            var records = Records(); Check(records.Length == 2 && records[0].GetProperty("stage").GetString() == "app.start", "startup order");
            var row = records[1]; var err = row.GetProperty("err");
            Check(err.GetProperty("hr").GetString() == "0x80040201" && !string.IsNullOrEmpty(err.GetProperty("stack").GetString()), "exception evidence missing");
            Check(row.GetProperty("data").GetProperty("title").GetString()!.Length == 160, "metadata not truncated");
            Check(!File.ReadAllBytes(MacroTrace.CurrentFile!).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }), "UTF8 BOM present");
            foreach (var key in new[] { "t", "seq", "pid", "th", "run", "area", "stage", "lvl", "msg", "data", "err" }) Check(row.TryGetProperty(key, out _), "schema: " + key);
        });
        Case("trace_rotation_and_reopen_append", () => {
            MacroTrace.Shutdown(); MacroTrace.TestLimits(rotation: 2200);
            string path = Fresh(); MacroTrace.Configure(path);
            for (int n = 0; n < 20; n++) MacroTrace.Info("app", "rotation", new string('r', 500));
            MacroTrace.Flush(); var files = Directory.GetFiles(path, "gunluk-*.jsonl");
            Check(files.Length >= 2 && files.Any(f => f.EndsWith("-2.jsonl")), "no rotation");
            Check(files.All(f => new FileInfo(f).Length <= 2200), "rotation exceeded test threshold");
            int before = Records().Length; MacroTrace.Configure(path); MacroTrace.Info("app", "reopened", "Dosya yeniden açıldı.");
            Check(Records().Length == before + 2, "reconfigure truncated old log");
            MacroTrace.Shutdown(); MacroTrace.TestLimits();
        });
        Case("trace_retention_age_size_and_own_pattern", () => {
            MacroTrace.Shutdown(); string path = Fresh(); Directory.CreateDirectory(path);
            string old = Path.Combine(path, "gunluk-20000101.jsonl"); File.WriteAllText(old, new string('x', 100)); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-15));
            string oldest = Path.Combine(path, "gunluk-recent-a.jsonl"); File.WriteAllText(oldest, new string('a', 700)); File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddHours(-2));
            string newest = Path.Combine(path, "gunluk-recent-b.jsonl"); File.WriteAllText(newest, new string('b', 700)); File.SetLastWriteTimeUtc(newest, DateTime.UtcNow.AddHours(-1));
            string other = Path.Combine(path, "kullanici.jsonl"); File.WriteAllText(other, "koru"); File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-100));
            string txt = Path.Combine(path, "gunluk-old.txt"); File.WriteAllText(txt, "koru");
            MacroTrace.TestLimits(retention: 1000); MacroTrace.Configure(path);
            Check(!File.Exists(old) && !File.Exists(oldest) && File.Exists(newest), "age/size cleanup incorrect");
            Check(File.Exists(other) && File.Exists(txt), "unrelated file deleted"); MacroTrace.Shutdown(); MacroTrace.TestLimits();
        });
        Case("trace_queue_drops_oldest_nonblocking_and_reports_count", () => {
            MacroTrace.TestLimits(capacity: 5);
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            MacroTrace.BeforeDrainForTest = () => { entered.Set(); release.Wait(); };
            try {
                MacroTrace.Configure(Fresh()); Check(entered.Wait(2000), "writer not paused");
                var timer = System.Diagnostics.Stopwatch.StartNew();
                for (int n = 0; n < 15; n++) MacroTrace.Info("app", "queue", "Kuyruk testi.", new { number = n });
                Check(timer.ElapsedMilliseconds < 1000, "producer waited for writer");
                release.Set(); var records = Records();
                Check(records.Single(r => r.GetProperty("stage").GetString() == "dropped").GetProperty("data").GetProperty("count").GetInt32() == 10, "wrong dropped count");
                Check(records.Where(r => r.GetProperty("stage").GetString() == "queue").Select(r => r.GetProperty("data").GetProperty("number").GetInt32()).SequenceEqual(Enumerable.Range(10, 5)), "did not drop oldest");
                var seq = records.Select(r => r.GetProperty("seq").GetInt64()).ToArray(); Check(seq.Zip(seq.Skip(1)).All(p => p.First < p.Second), "sequence not monotonic");
            } finally { release.Set(); MacroTrace.BeforeDrainForTest = null; MacroTrace.Shutdown(); MacroTrace.TestLimits(); }
        });
        Case("trace_windows_mta_correlation_privacy_failure_and_summary", () => {
            MacroTrace.Configure(Fresh());
            var fake = new Driver { Fail = true };
            using var service = new WindowsMacroService(Path.Combine(Fresh(), "test.windows.json"), () => fake, () => true);
            var plan = WindowsVerification.Plan(WindowsStepKind.SetText, WindowsStepKind.WaitForText);
            const string secret = "SECRET_settext_f2d7907";
            plan.Steps[0] = plan.Steps[0] with { Text = secret };
            long id = MacroTrace.NewRunId(); WindowsRunResult result;
            using (MacroTrace.RunScope(id)) result = Wait(service.RunAsync(plan));
            MacroTrace.Info("status", "message", "Gizli değer: " + secret + " https://example.test/path?auth=URL_QUERY_SECRET#URL_FRAGMENT_SECRET");
            Check(result.Status == WindowsRunStatus.Failed && fake.Calls == 2 && fake.RunId == id && fake.Apartment == ApartmentState.MTA, "run changed or MTA correlation lost");
            var records = Records(); var run = records.Where(r => r.GetProperty("run").GetInt64() == id).ToArray();
            foreach (string stage in new[] { "run.begin", "step.begin", "step.end", "step.fail", "run.end" }) Check(run.Any(r => r.GetProperty("stage").GetString() == stage), "missing correlated " + stage);
            Check(records.Where(r => r.GetProperty("area").GetString() is "run" or "step" or "driver").All(r => r.GetProperty("run").GetInt64() == id), "records escaped run");
            Check(run.Single(r => r.GetProperty("stage").GetString() == "step.fail").GetProperty("data").GetProperty("stage").GetString() == "verify-read", "inner failure stage missing");
            Check(run.Single(r => r.GetProperty("stage").GetString() == "run.end").GetProperty("data").GetProperty("stage").GetString() == "verify-read", "MTA stage did not return to admission context");
            string log = ReadLog(); Check(!log.Contains(secret) && !log.Contains("URL_QUERY_SECRET") && !log.Contains("URL_FRAGMENT_SECRET") && log.Contains("https://example.test/path"), "secret or query leaked");
            Check(run.First(r => r.GetProperty("stage").GetString() == "step.begin").GetProperty("data").GetProperty("text").GetProperty("len").GetInt32() == secret.Length, "text length missing");
            string summary = MacroTrace.Summarize(id);
            Check(summary.Contains("Aborted step: 2") && summary.Contains("verify-read") && summary.Contains("Geri okuma başarısız") && summary.Contains("COMException") && summary.Contains(plan.Name), "summary incomplete");
            string evidence = Path.Combine(evidenceFolder, "trace-sample"); Directory.CreateDirectory(evidence);
            File.Copy(MacroTrace.CurrentFile!, Path.Combine(evidence, "ornek.jsonl"), true);
            File.WriteAllText(Path.Combine(evidence, "ozet.txt"), summary, new UTF8Encoding(false));
        });
        Case("trace_automation_overload_electron_async_correlation", () => {
            MacroTrace.Configure(Fresh()); var fake = new ElectronDriver();
            using var service = new WindowsMacroService(Path.Combine(Fresh(), "test.windows.json"), () => new Driver(), () => true);
            var target = AutomationVerification.Target(); service.RegisterDriverForTest(target, fake);
            long id = MacroTrace.NewRunId();
            using (MacroTrace.RunScope(id)) {
                var result = Wait(service.RunAsync(AutomationVerification.Plan(target, WindowsStepKind.SetText)));
                Check(result.Status == AutomationStatus.Verified && fake.RunId == id, "Electron correlation/result changed");
            }
            Check(Records().Where(r => r.GetProperty("area").GetString() is "run" or "step" or "driver").All(r => r.GetProperty("run").GetInt64() == id), "Electron run records mismatch");
        });
        Case("trace_system_async_correlation", () => {
            MacroTrace.Configure(Fresh()); var provider = new Provider(); SystemCommandRegistry.Register(provider);
            try {
                using var service = new WindowsMacroService(Path.Combine(Fresh(), "test.windows.json"), () => new Driver(), () => true);
                var plan = new AutomationMacroDefinition { Name = "Yalıtılmış sistem", Target = new(AutomationTechnology.System), Steps = new() {
                    new(WindowsStepKind.SystemCommand, null, new SystemCommandCall("trace.test.echo", new()).ToJson()) { AvailableActions = new[] { WindowsStepKind.SystemCommand } }
                } };
                long id = MacroTrace.NewRunId(); using (MacroTrace.RunScope(id)) Check(Wait(service.RunAsync(plan)).Status == AutomationStatus.Verified, "system result changed");
                Check(provider.RunId == id && Records().Where(r => r.GetProperty("area").GetString() is "run" or "step" or "driver").All(r => r.GetProperty("run").GetInt64() == id), "System correlation lost");
            } finally { SystemCommandRegistry.ClearForTest(); }
        });
        Case("trace_unwritable_config_and_midrun_io_failure_do_not_change_macro", () => {
            MacroTrace.Shutdown(); string path = Fresh(); File.WriteAllText(path, "folder is a file"); MacroTrace.Configure(path);
            Check(!MacroTrace.Enabled, "bad folder was enabled"); MacroTrace.Info("run", "noop", "test"); MacroTrace.Flush();
            var fake = new Driver(); using var service = new WindowsMacroService(Path.Combine(Fresh(), "test.windows.json"), () => fake, () => true);
            Check(Wait(service.RunAsync(WindowsVerification.Plan(WindowsStepKind.SetText))).Status == WindowsRunStatus.Verified, "failed logger blocked macro");
            path = Fresh(); MacroTrace.Configure(path); MacroTrace.Flush();
            foreach (var file in Directory.GetFiles(path)) File.Delete(file); Directory.Delete(path); File.WriteAllText(path, "no directory");
            Check(Wait(service.RunAsync(WindowsVerification.Plan(WindowsStepKind.SetText))).Status == WindowsRunStatus.Verified, "midrun I/O failure changed outcome"); MacroTrace.Flush();
        });
        Case("trace_bad_data_does_not_kill_writer", () => {
            MacroTrace.Configure(Fresh()); MacroTrace.Info("app", "bad", "serialization test", new BrokenData()); MacroTrace.Info("app", "after-bad", "yazıcı sürüyor");
            Check(Records().Any(r => r.GetProperty("stage").GetString() == "after-bad"), "writer died");
        });
        Case("trace_subscriber_sanitized_bounded_and_unsubscribed", () => {
            MacroTrace.Configure(Fresh());
            using var sub = MacroTrace.Subscribe();
            MacroTrace.Info("app", "private", "gizli veri", new { text = "trace-secret-value" });
            MacroTrace.Flush(); var initial = sub.Take();
            Check(initial.Any(s => s.Contains("private")) && initial.All(s => !s.Contains("trace-secret-value")), "live stream exposed text");
            for (int i = 0; i < 5050; i++) { MacroTrace.Info("app", "live", "test"); if (i % 100 == 0) MacroTrace.Flush(); }
            MacroTrace.Flush(); Check(sub.Take().Length == 5000 && sub.Dropped == 50, "subscriber bound or count incorrect");
            sub.Dispose(); MacroTrace.Info("app", "after-unsubscribe", "test"); MacroTrace.Flush();
            Check(sub.Take().Length == 0, "disposed subscription received a record");
        });
        Case("trace_attempt_scope_reaches_worker", () => {
            MacroTrace.Configure(Fresh()); var fake = new Driver();
            using var service = new WindowsMacroService(Path.Combine(Fresh(), "test.windows.json"), () => fake, () => true);
            long attempt; using (MacroTrace.EnsureAttempt()) {
                attempt = MacroTrace.CurrentAttemptId;
                MacroTrace.Info("trigger", "request", "test");
                Check(Wait(service.RunAsync(WindowsVerification.Plan(WindowsStepKind.SetText))).Status == WindowsRunStatus.Verified, "run failed");
            }
            var rows = Records().Where(r => r.TryGetProperty("attempt", out var a) && a.GetInt64() == attempt).ToArray();
            Check(attempt > 0 && rows.Any(r => r.GetProperty("stage").GetString() == "run.begin") && rows.Any(r => r.GetProperty("stage").GetString() == "step.begin"), "attempt lost across worker");
            Check(MacroTrace.CurrentAttemptId == 0, "attempt scope leaked");
        });
        Case("trace_live_view_filter_pause_clear_and_bound", () => {
            MacroTrace.Configure(Fresh()); using var sub = MacroTrace.Subscribe(); var view = new TraceViewModel();
            using (MacroTrace.EnsureAttempt()) {
                MacroTrace.Info("trigger", "request", "istek"); MacroTrace.Warn("run", "warning", "uyarı");
                MacroTrace.Flush(); view.Add(sub.Take());
            }
            Check(view.Rows.Count == 2 && view.Filter(new[] { true, true, true, true, false, true }, false).Count() == 1, "view filter failed");
            Check(view.Filter(new[] { true, true, true, true, true, true }, true).Count() == 1, "warning filter failed");
            string group = view.Rows[0].Group; Check(TraceViewModel.ForGroup(MacroTrace.RecentLines(), group).Length == 2, "recent group missing");
            view.Paused = true; MacroTrace.Info("app", "paused", "test"); MacroTrace.Flush(); view.Add(sub.Take()); Check(view.Rows.Count == 2, "pause changed view");
            view.Rows.Clear(); view.Paused = false; MacroTrace.Info("app", "after-clear", "test"); MacroTrace.Flush(); view.Add(sub.Take()); Check(view.Rows.Count == 1, "clear detached subscription");
            view.Add(Enumerable.Repeat(view.Rows[0].Json, 2001)); Check(view.Rows.Count == 2000, "view bound failed");
        });
        Case("trace_crash_flush_and_scope_restore", () => {
            MacroTrace.Configure(Fresh()); long outer = MacroTrace.NewRunId();
            using (MacroTrace.RunScope(outer)) {
                using (MacroTrace.RunScope(MacroTrace.NewRunId())) MacroTrace.Info("app", "inner", "iç kapsam");
                Check(MacroTrace.CurrentRunId == outer, "scope did not restore");
                MacroTrace.Crash("fatal-unhandled", new InvalidOperationException("Yalıtılmış çökme."));
                Check(File.ReadAllText(MacroTrace.CurrentFile!).Contains("fatal-unhandled"), "crash did not synchronously persist");
            }
            Check(MacroTrace.CurrentRunId == 0, "scope leaked");
        });
        Case("trace_report_file_runs_errors_and_truncated_line", () => {
            MacroTrace.Configure(Fresh()); long id = MacroTrace.NewRunId();
            using (MacroTrace.RunScope(id)) { MacroTrace.Info("run", "run.begin", "örnek koşu", new { name = "CLI örneği", technology = "Windows" }); MacroTrace.Error("step", "step.fail", "örnek ret", new { number = 1, stage = "find-element" }); MacroTrace.Info("run", "run.end", "tamamlandı", new { status = "Failed", elapsedMs = 1 }); }
            string path = MacroTrace.CurrentFile!; MacroTrace.Flush(); var sampleRows = Records(); File.AppendAllText(path, "{truncated");
            var previous = Console.Out; using var output = new StringWriter();
            try { Console.SetOut(output); Check(MacroTrace.Report(path, 5) == 0, "CLI exit code"); } finally { Console.SetOut(previous); }
            Check(output.ToString().Contains("CLI örneği") && output.ToString().Contains("Last 20") && output.ToString().Contains("find-element"), "CLI omitted run/errors");
            string partial = Path.Combine(MacroTrace.Folder!, "partial.jsonl");
            File.WriteAllLines(partial, sampleRows.Where(r => r.GetProperty("stage").GetString() is "step.fail" or "run.end").Select(r => r.GetRawText()));
            using var partialOutput = new StringWriter();
            try { Console.SetOut(partialOutput); MacroTrace.Report(partial); } finally { Console.SetOut(previous); }
            Check(partialOutput.ToString().Contains("Missing start record") && partialOutput.ToString().Contains("Aborted step: 1"), "CLI hid a run that began in another shard");
        });
        Case("trace_summary_survives_reconfiguration_and_rotation", () => {
            MacroTrace.Shutdown(); MacroTrace.TestLimits(rotation: 1500); string path = Fresh(); MacroTrace.Configure(path);
            long id = MacroTrace.NewRunId(); using (MacroTrace.RunScope(id)) {
                MacroTrace.Info("run", "run.begin", "Koşu başladı.", new { name = "Kalıcı özet", technology = "Windows" });
                for (int n = 0; n < 8; n++) MacroTrace.Info("driver", "probe", new string('p', 400));
                MacroTrace.Error("step", "step.fail", "Kalıcı ret.", new { number = 3, stage = "find-element" });
                MacroTrace.Info("run", "run.end", "Koşu bitti.", new { status = "Failed", elapsedMs = 2 });
            }
            MacroTrace.Configure(path); string summary = MacroTrace.Summarize();
            Check(summary.Contains("Kalıcı özet") && summary.Contains("Aborted step: 3") && summary.Contains("Kalıcı ret"), "persistent summary lost after restart/rotation");
            MacroTrace.Shutdown(); MacroTrace.TestLimits();
        });
        MacroTrace.Shutdown(); MacroTrace.TestLimits();
    }
}
