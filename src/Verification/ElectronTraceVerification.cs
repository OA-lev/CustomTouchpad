using System.Text.Json;

namespace CustomTouchpad.Electron;

internal static partial class ElectronMotorVerification
{
    private static async Task TraceSuiteAsync()
    {
        string folder = Path.Combine(Root, "sonuc", "trace");
        MacroTrace.Configure(folder);
        JsonElement[] Rows() {
            MacroTrace.Flush();
            return Directory.GetFiles(folder, "gunluk-*.jsonl").SelectMany(File.ReadLines).Select(line => {
                using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone();
            }).ToArray();
        }
        try {
            await using var page = await NewPage();
            try {
                await Test("Günlük: gerçek headless CDP bağımsız koşu ve gizli metin", async () => {
                    const string secret = "TRACE_CDP_SECRET_0642e31";
                    var result = await page.RunAsync(new[] { Step(StepKind.SetText, "#input", secret), Step(StepKind.WaitForText, "#input", secret) });
                    Status(result, RunStatus.Verified);
                    var rows = Rows(); long id = rows.Last(r => r.GetProperty("stage").GetString() == "run.begin").GetProperty("run").GetInt64();
                    Require(id != 0, "Bağımsız CDP runId yok.");
                    foreach (string stage in new[] { "run.begin", "step.begin", "step.end", "run.end" })
                        Require(rows.Any(r => r.GetProperty("stage").GetString() == stage && r.GetProperty("run").GetInt64() == id), "CDP korelasyonu eksik: " + stage);
                    Require(!string.Join("\n", rows.Select(r => r.GetRawText())).Contains(secret), "CDP yazılan metni kaydetti.");
                    return new { runId = id, result.Status, steps = result.Steps.Count };
                });
                await Test("Günlük: servis ve gerçek ElectronAdapter aynı koşu kimliğinde", async () => {
                    await using var service = new WindowsMacroService(Path.Combine(Root, "trace-profile.windows.json"),
                        () => throw new InvalidOperationException("Bu test UIA kullanmaz."), () => true);
                    var session = await service.AttachElectronAsync(Browser.Endpoint, Browser.Identity.Process, true);
                    var target = await service.BindElectronPageAsync(session, page.Page.TargetId);
                    const string secret = "TRACE_SERVICE_SECRET_937a31";
                    var macro = new AutomationMacroDefinition { Name = "Gerçek CDP günlük testi", Target = target, Steps = new() {
                        new(WindowsStepKind.SetText, new(AutomationTechnology.Electron, Electron: S("#input")), secret) { AvailableActions = new[] { WindowsStepKind.SetText } }
                    } };
                    long id = MacroTrace.NewRunId();
                    using (MacroTrace.RunScope(id)) {
                        var result = await service.RunAsync(macro); Require(result.Status == AutomationStatus.Verified, result.Message);
                    }
                    var rows = Rows();
                    foreach (string stage in new[] { "run.begin", "step.begin", "cdp.run.begin", "cdp.step.begin", "cdp.run.end", "step.end", "run.end" })
                        Require(rows.Any(r => r.GetProperty("stage").GetString() == stage && r.GetProperty("run").GetInt64() == id), "Servis/CDP runId kayboldu: " + stage);
                    Require(!string.Join("\n", rows.Select(r => r.GetRawText())).Contains(secret), "Servis/CDP metin sızdırdı.");
                    return new { runId = id, nestedStagesCorrelated = true };
                });
                await Test("Günlük: CDP hata kodu ve olay istisnası, evaluate gövdesi gizli", async () => {
                    long id = MacroTrace.NewRunId(); using var scope = MacroTrace.RunScope(id);
                    await using var session = await BrowserSession.AttachAsync(Browser.Endpoint, Browser.Identity.Process, true);
                    await using var adapter = await session.BindPageAsync(page.Page.TargetId);
                    int faults = 0;
                    Action<string, string?, JsonElement> handler = (_, _, _) => { Interlocked.Increment(ref faults); throw new InvalidOperationException("Yalıtılmış olay hatası."); };
                    session.Cdp.EventReceived += handler;
                    try { await session.Cdp.SendAsync("Runtime.enable", sessionId: adapter.SessionId); }
                    finally { session.Cdp.EventReceived -= handler; }
                    Require(faults > 0, "Olay işleyici sınırı denenemedi.");
                    bool rejected = false;
                    try { await session.Cdp.SendAsync("Trace.nonexistentMethod"); }
                    catch (MotorException) { rejected = true; }
                    Require(rejected, "Bilinmeyen CDP metodu reddedilmedi.");
                    await session.Cdp.SendAsync("Runtime.evaluate", new { expression = "'PRIVATE_PAGE_VALUE_8d0a77'", returnByValue = true }, adapter.SessionId);
                    var rows = Rows();
                    Require(rows.Any(r => r.GetProperty("stage").GetString() == "event-handler.fail" && r.GetProperty("lvl").GetString() == "warn"), "Yutulan olay istisnası kayıtsız.");
                    Require(rows.Any(r => r.GetProperty("stage").GetString() == "command.fail" && r.GetProperty("run").GetInt64() == id
                        && r.GetProperty("data").GetProperty("method").GetString() == "Trace.nonexistentMethod"
                        && !string.IsNullOrEmpty(r.GetProperty("data").GetProperty("code").GetString())), "CDP metot/kod/korelasyon eksik.");
                    Require(!string.Join("\n", rows.Select(r => r.GetRawText())).Contains("PRIVATE_PAGE_VALUE_8d0a77"), "Evaluate gövdesi günlüğe sızdı.");
                    return new { runId = id, faults, rejected, evaluatedBodyLogged = false };
                });
            } finally { await ClosePage(page); }
        } finally { MacroTrace.Shutdown(); }
    }
}
