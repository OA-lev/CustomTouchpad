namespace CustomTouchpad;

internal static class WindowsRescueActivity
{
    private static int _trials;
    internal static bool TrialOpen => Volatile.Read(ref _trials) > 0;
    internal static IDisposable EnterTrial() { Interlocked.Increment(ref _trials); return new Trial(); }
    private sealed class Trial : IDisposable { public void Dispose() => Interlocked.Decrement(ref _trials); }
}
internal interface IWindowsRescueHost
{
    bool CanContinue { get; }
    Task<int> AskAsync(string question, string[] answers, CancellationToken token);
    Task<IntPtr> PickAsync(CancellationToken token);
    Task<WindowsInspection> ReadAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token);
    Task<AutomationRunResult> RunAsync(AutomationMacroDefinition temporary, WindowsWindowTarget selected, CancellationToken token);
    void Save(AutomationMacroDefinition source, WindowsExtraWindow? extra, bool suppress = false);
    void Notify(string message);
}

// Explicit choices; no dependency on a window, hook or real profile.
internal static class WindowsRescueFlow
{
    internal static async Task RunAsync(AutomationMacroDefinition source, IdentityMismatch reason, IWindowsRescueHost host, CancellationToken token, int timeoutMs = WindowsRescuePolicy.TimeoutMs)
    {
        using var attempt = MacroTrace.EnsureAttempt();
        void Log(string stage, object? data = null) => MacroTrace.Info("rescue", stage, "Pencere kurtarma: " + stage, data);
        void Check() { token.ThrowIfCancellationRequested(); if (!host.CanContinue) throw new OperationCanceledException("Kurtarma kapısı kapandı."); }
        async Task<int> Ask(string question, string[] answers) {
            Check(); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(timeoutMs);
            int answer = await host.AskAsync(question, answers, timeout.Token).WaitAsync(timeout.Token); Check(); return answer;
        }
        try {
            Check(); Log("asked", new { source.Id, reason = reason.ToString() });
            int answer = await Ask(WindowsRescuePolicy.Question(reason, source.Name), new[] { "Evet", "Hayır", "Bu makro için bir daha sorma" });
            Log("answer", new { answer });
            if (answer == 2) {
                Log("persist.answer", new { suppress = true });
                try { host.Save(source, null, suppress: true); Log("persist.saved", new { suppress = true }); }
                catch (Exception ex) { Log("persist.failed", new { reason = ex.Message }); throw; }
                return;
            }
            if (answer != 0) return;
            answer = await Ask("Makroyu yeni pencereye uygulamak için pencereyi AltGr ile gösterin.", new[] { "Pencere seç", "Vazgeç" });
            Log("answer", new { step = "select", answer }); if (answer != 0) return;
            WindowsInspection inspection;
            Log("pick.begin");
            try {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(timeoutMs);
                var handle = await host.PickAsync(timeout.Token).WaitAsync(timeout.Token); Check();
                inspection = await host.ReadAsync(handle, source.Target.Windows!, timeout.Token).WaitAsync(timeout.Token); Check();
                Log("pick.end", new { selected = true, title = inspection.Target.Title });
            }
            catch { Log("pick.end", new { selected = false }); throw; }
            var extra = WindowsScopeRules.Capture(source.Target.Windows!, inspection);
            var temporary = AutomationMapping.Copy(source); temporary.ExtraWindows.Add(extra);
            WindowsScopeRules.Validate(temporary.WindowScope, temporary.ExtraWindows);
            Log("temp.added", new { title = extra.Title, tabs = extra.SelectedTabs.Select(t => t.Name).ToArray() });
            Check();
            var result = await host.RunAsync(temporary, inspection.Target, token);
            Log("run", new { status = result.Status.ToString(), result.Message });
            host.Notify(result.Status + " • " + result.Message);
            string brief = result.Message.Replace('\r', ' ').Replace('\n', ' ');
            if (brief.Length > 180) brief = brief[..177] + "…";
            string outcome = result.Status == AutomationStatus.Verified ? "doğrulandı" : result.Status == AutomationStatus.Dispatched ? "gönderildi" : "başarısız: " + brief;
            answer = await Ask($"Sonuç: {outcome}. Bu pencere ‘{source.Name}’ makrosuna kalıcı olarak eklensin mi?", new[] { "Ekle", "Ekleme" });
            Log("persist.answer", new { answer });
            if (answer == 0) {
                try { host.Save(source, extra); Log("persist.saved"); host.Notify("Pencere makroya kalıcı eklendi."); }
                catch (Exception ex) { Log("persist.failed", new { reason = ex.Message }); throw; }
            }
        }
        catch (OperationCanceledException) { Log("answer", new { cancelled = true }); host.Notify("Pencere kurtarma iptal edildi veya 30 saniyelik soru/seçim süresi doldu; geçici kayıt atıldı."); }
        catch (Exception ex) { host.Notify("Pencere kurtarma durdu: " + ex.Message); }
    }
}
