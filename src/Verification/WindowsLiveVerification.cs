using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CustomTouchpad;

internal static class WindowsLiveVerification
{
    public static int Run(string directory)
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        var results = new List<object>(); int failures = 0; var passedFixtures = new HashSet<string>();
        string wpfExecutable = Path.Combine(Environment.CurrentDirectory, "audit", "windows-wpf-fixture", "build", "WindowsWpfFixture.exe");
        if (!File.Exists(wpfExecutable)) {
            var directoryInfo = new DirectoryInfo(AppContext.BaseDirectory);
            for (int level = 0; directoryInfo != null && level < 8; level++, directoryInfo = directoryInfo.Parent) {
                if (!File.Exists(Path.Combine(directoryInfo.FullName, "CustomTouchpad.csproj"))) continue;
                wpfExecutable = Path.Combine(directoryInfo.FullName, "audit", "windows-wpf-fixture", "build", "WindowsWpfFixture.exe"); break;
            }
        }
        var fixtures = File.Exists(wpfExecutable) ? new[] { "forms", "native", "wpf" } : new[] { "forms", "native" };
        string filter = Environment.GetEnvironmentVariable("CUSTOM_TOUCHPAD_LIVE_FIXTURE") ?? "";
        if (filter.Length > 0) {
            fixtures = fixtures.Where(fixture => fixture == filter).ToArray();
            if (fixtures.Length == 0) throw new ArgumentException("Geçersiz canlı fixture filtresi.");
        }
        foreach (string fixture in fixtures)
        {
            string runFolder = Path.Combine(folder, fixture + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(runFolder);
            string activeFolder = runFolder;
            Process? process = null;
            try
            {
                string executable = fixture == "wpf" ? wpfExecutable : Path.ChangeExtension(typeof(WindowsLiveVerification).Assembly.Location, ".exe");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
                if (fixture != "wpf") start.ArgumentList.Add(fixture == "forms" ? "--windows-fixture" : "--windows-native-fixture");
                start.ArgumentList.Add(runFolder);
                process = Process.Start(start) ?? throw new InvalidOperationException("Deneme uygulaması açılamadı.");
                var watch = Stopwatch.StartNew(); string manifest = Path.Combine(runFolder, "fixture.json");
                while (!File.Exists(manifest) && watch.ElapsedMilliseconds < 12000 && !process.HasExited) Thread.Sleep(60);
                var target = JsonSerializer.Deserialize<WindowsWindowTarget>(File.ReadAllBytes(manifest))!;
                if (target.ProcessId != process.Id || !target.ExecutablePath.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Yalnız bu testin oluşturduğu uygulama doğrulanamadı.");
                using var service = new WindowsMacroService(Path.Combine(runFolder, "macros.json"), () => new WindowsUiaDriver(), () => true);
                var inspection = service.InspectAsync((IntPtr)target.Handle).GetAwaiter().GetResult();
                // Discovery can be partial while a newly started provider warms up; only repeat read-only inspection.
                // No macro has been sent yet. A missing required control still fails after this bounded readiness wait.
                var readiness = Stopwatch.StartNew();
                while ((!inspection.Elements.Any(e => e.Actions.Contains(WindowsStepKind.InvokeElement) && e.Name == (fixture == "native" ? "Apply" : "Güncelle"))
                    || !inspection.Elements.Any(e => e.ControlType == "CheckBox" && e.Actions.Contains(WindowsStepKind.ToggleOn))) && readiness.ElapsedMilliseconds < 10000) {
                    Thread.Sleep(100); inspection = service.InspectAsync((IntPtr)target.Handle).GetAwaiter().GetResult();
                }
                File.WriteAllText(Path.Combine(runFolder, "inspection.json"), JsonSerializer.Serialize(inspection, new JsonSerializerOptions { WriteIndented = true }));
                if (!inspection.Elements.Any(e => e.Actions.Contains(WindowsStepKind.InvokeElement) && e.Name == (fixture == "native" ? "Apply" : "Güncelle"))
                    || !inspection.Elements.Any(e => e.ControlType == "CheckBox" && e.Actions.Contains(WindowsStepKind.ToggleOn)))
                    throw new InvalidOperationException("Fixture'ın gerekli düğme/onay kutusu salt okunur keşifte bulunamadı; hiçbir makro gönderilmedi. " + inspection.Notice);
                WindowsElementInfo One(string type, string id, string? name = null) => inspection.Elements.Single(item => item.ControlType == type
                    && (item.Selector.AutomationId == id || name != null && item.Name == name));
                var input = fixture != "native" ? One("Edit", "fixtureInput", "Girdi")
                    : inspection.Elements.Single(item => item.ControlType is "Edit" or "Document" && item.Actions.Contains(WindowsStepKind.SetText));
                var click = inspection.Elements.Single(item => item.Name == (fixture == "native" ? "Apply" : "Güncelle") && item.Actions.Contains(WindowsStepKind.InvokeElement));
                var check = inspection.Elements.Single(item => item.ControlType == "CheckBox" && item.Actions.Contains(WindowsStepKind.ToggleOn));
                var root = inspection.Elements.First(item => item.ControlType == "Window" && item.Depth == 0);
                var steps = new List<WindowsMacroStep> {
                    new(WindowsStepKind.SetText, input.Selector, "türkçe ğüşİ ✓"),
                    new(WindowsStepKind.AppendText, input.Selector, "\nikinci satır"),
                    new(WindowsStepKind.WaitForText, input.Selector, "türkçe ğüşİ ✓"),
                    new(WindowsStepKind.ToggleOn, check.Selector, ""),
                    new(WindowsStepKind.ToggleOn, check.Selector, ""),
                    new(WindowsStepKind.ToggleOff, check.Selector, ""),
                    new(WindowsStepKind.InvokeElement, click.Selector, ""),
                    new(WindowsStepKind.WaitForElement, root.Selector, ""),
                };
                string expectedStatus = fixture == "native" ? "native-clicked" : "button-clicked";
                var status = inspection.Elements.FirstOrDefault(item => item.Selector.AutomationId == (fixture == "native" ? "200" : "fixtureStatus"));
                if (status != null) steps.Add(new(WindowsStepKind.WaitForText, status.Selector, expectedStatus));
                var beta = inspection.Elements.FirstOrDefault(item => item.Name == "beta" && item.Actions.Contains(WindowsStepKind.SelectItem));
                if (beta != null) steps.Add(new(WindowsStepKind.SelectItem, beta.Selector, ""));
                // Scroll bars also expose RangeValue (forms fixture's long list since scenario 1d); this check targets value controls.
                var range = inspection.Elements.FirstOrDefault(item => item.Actions.Contains(WindowsStepKind.SetRangeValue) && item.ControlType != "ScrollBar");
                if (range != null) steps.Add(new(WindowsStepKind.SetRangeValue, range.Selector, "42"));
                steps.Add(new(WindowsStepKind.ClearText, input.Selector, ""));
                steps.Add(new(WindowsStepKind.SetText, input.Selector, "son durum"));
                steps.Add(new(WindowsStepKind.WaitForElementGone, input.Selector with { RuntimeId = "", AutomationId = "fixture-absent-unique", Name = "" }, ""));
                var definition = new WindowsMacroDefinition { Name = "Genel windows canlı kontrolü", Target = inspection.Target, Steps = steps };
                service.Save(definition); var loaded = new WindowsMacroStore(service.StorePath).Definitions.Single();
                var outcome = service.RunAsync(loaded).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(runFolder, "run-result.json"), JsonSerializer.Serialize(outcome, new JsonSerializerOptions { WriteIndented = true }));
                if (outcome.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched)) throw new InvalidOperationException(outcome.Message);
                if (!outcome.Steps[3].Sent || outcome.Steps[4].Sent || outcome.Steps[2].Sent)
                    throw new InvalidOperationException("Windows gönderim bilgisi: gerçek toggle, aynı durum ve salt okunur bekleme ayrılmadı.");
                Thread.Sleep(250);
                using var state = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(runFolder, "state.json")));
                if (state.RootElement.GetProperty("text").GetString() != "son durum" || state.RootElement.GetProperty("status").GetString() != expectedStatus
                    || state.RootElement.GetProperty("check").GetBoolean()) throw new InvalidOperationException("Uygulamanın kendi durumu beklenen etkiyi doğrulamadı.");
                var stale = WindowsMacroStore.Clone(loaded); stale.Target = stale.Target with { ProcessStartTicks = stale.Target.ProcessStartTicks + 1 };
                if (service.RunAsync(stale).GetAwaiter().GetResult().Status != WindowsRunStatus.Failed) throw new InvalidOperationException("Yanlış süreç kimliği reddedilmedi.");
                if (!root.Actions.Contains(WindowsStepKind.FocusWindow)) throw new InvalidOperationException("Ana pencere uygun işlem sunmuyor.");
                var password = inspection.Elements.FirstOrDefault(item => item.IsPassword);
                if (fixture != "native" && (password == null || password.Actions.Count > 0)) throw new InvalidOperationException("Parola alanı ayrımı doğrulanamadı.");

                // A stored macro must survive an explicit, observable application restart/rebinding.
                File.WriteAllText(Path.Combine(activeFolder, "close.signal"), "restart own fixture");
                if (!process.WaitForExit(4000)) throw new InvalidOperationException("Deneme uygulaması normal kapanmadı.");
                process.Dispose(); process = null;
                if (service.RunAsync(loaded).GetAwaiter().GetResult().Status != WindowsRunStatus.Failed)
                    throw new InvalidOperationException("Kapanmış eski uygulamaya ait makro reddedilmedi.");
                activeFolder = Path.Combine(runFolder, "rebound"); Directory.CreateDirectory(activeFolder);
                var restart = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
                if (fixture != "wpf") restart.ArgumentList.Add(fixture == "forms" ? "--windows-fixture" : "--windows-native-fixture");
                restart.ArgumentList.Add(activeFolder);
                process = Process.Start(restart) ?? throw new InvalidOperationException("Deneme yeniden açılamadı.");
                watch.Restart(); manifest = Path.Combine(activeFolder, "fixture.json");
                while (!File.Exists(manifest) && watch.ElapsedMilliseconds < 12000 && !process.HasExited) Thread.Sleep(60);
                var newTarget = JsonSerializer.Deserialize<WindowsWindowTarget>(File.ReadAllBytes(manifest))!;
                if (newTarget.ProcessId != process.Id || !newTarget.ExecutablePath.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Yeniden açılan kendi uygulamamız doğrulanamadı.");
                var newInspection = service.InspectAsync((IntPtr)newTarget.Handle).GetAwaiter().GetResult();
                var draft = new WindowsDraft(); draft.Load(loaded);
                draft.Rebind(newInspection.Target, newInspection.Elements.First(item => item.Depth == 0).Selector);
                var rebound = service.RunAsync(draft.Definition()).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(activeFolder, "run-result.json"), JsonSerializer.Serialize(rebound, new JsonSerializerOptions { WriteIndented = true }));
                if (rebound.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched))
                    throw new InvalidOperationException("Yeniden bağlanan kayıt çalışmadı: " + rebound.Message);
                Thread.Sleep(250);
                using var reboundState = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(activeFolder, "state.json")));
                if (reboundState.RootElement.GetProperty("text").GetString() != "son durum" || reboundState.RootElement.GetProperty("status").GetString() != expectedStatus)
                    throw new InvalidOperationException("Yeniden bağlama sonrası gerçek etki doğrulanamadı.");
                results.Add(new { fixture, passed = true, runFolder, stepCount = steps.Count, outcome.Status, selectionTested = beta != null,
                    rangeTested = range != null, passwordProtected = password != null, staleTargetRejected = true, explicitRestartRebindTested = true });
                passedFixtures.Add(fixture);
            }
            catch (Exception ex) { failures++; results.Add(new { fixture, passed = false, runFolder, error = ex.ToString() }); Console.Error.WriteLine(fixture + ": " + ex.Message); }
            finally
            {
                File.WriteAllText(Path.Combine(activeFolder, "close.signal"), "owned fixture complete");
                if (process != null) {
                    if (!process.WaitForExit(4000)) { failures++; passedFixtures.Remove(fixture); results.Add(new { fixture, passed = false, error = "Kendi fixture süreci kapanmadı; öldürülmedi.", runFolder }); }
                    process.Dispose();
                }
            }
        }
        File.WriteAllText(Path.Combine(folder, "live-results.json"), JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), failures, passed = passedFixtures.Count, total = fixtures.Length, results,
            physicalAltGrTested = false, scope = "only child test applications owned by this test; real settings and user documents untouched" }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Windows live fixtures: {passedFixtures.Count}/{fixtures.Length}; hata olayı {failures}; {folder}"); return failures == 0 ? 0 : 1;
    }
}
