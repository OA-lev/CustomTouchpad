using System.Windows.Forms;

namespace CustomTouchpad;

// Created and awaited only on the WinForms UI thread. Provider work stays in the existing MTA service.
internal sealed class WindowsRescueUi : IWindowsRescueHost, IDisposable
{
    internal static event Action<string, string?>? PresentationChanged;
    private readonly WindowsMacroService _service;
    private readonly AutomationMacroDefinition _source;
    private readonly Func<AutomationMacroDefinition, bool>? _allow;
    private readonly CancellationTokenSource _cancellation;
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 100 };
    private AltGrWindowPicker? _picker;
    private WindowsWindowTarget? _selected;
    internal WindowsRescueUi(WindowsMacroService service, AutomationMacroDefinition source,
        Func<AutomationMacroDefinition, bool>? allow, CancellationTokenSource cancellation)
    {
        _service = service; _source = source; _allow = allow; _cancellation = cancellation;
        _watch.Tick += (_, _) => { if (!CanContinue) _cancellation.Cancel(); }; _watch.Start();
    }
    public bool CanContinue => Program.Mode == CalismaModu.Etkin && !Program.Exiting
        && Program.Tuval?.EgitimModundaMi != true && !WindowsRescueActivity.TrialOpen
        && (!AltGrWindowPicker.IsAnyArmed || _picker != null);
    public Task<int> AskAsync(string question, string[] answers, CancellationToken token)
    {
        PublishPresentation(question);
        return WindowsTrialQuestion.AskAsync(question, answers, token, "Pencere seçimi");
    }
    public async Task<IntPtr> PickAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var picker = new AltGrWindowPicker(); _picker = picker;
        var selected = new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.Selected += hwnd => { picker.Cancel(); selected.TrySetResult(hwnd); };
        picker.Notice += Program.SetStatus;
        picker.TestWindowValidation = async (window, cancellation) => {
            var inspection = await _service.ReadWindowContextAsync(window, _source.Target.Windows!, cancellation);
            WindowsScopeRules.Capture(_source.Target.Windows!, inspection);
        };
        using var poll = new System.Windows.Forms.Timer { Interval = 40 };
        poll.Tick += (_, _) => { if (!picker.IsArmed && !selected.Task.IsCompleted) selected.TrySetCanceled(); };
        try {
            picker.Arm(windowOnly: true); poll.Start();
            IntPtr handle = await selected.Task.WaitAsync(token);
            picker.Cancel();
            // Cancel drains the selected mouse-up before removing its hook. The admission gate counts hooks,
            // so wait for full removal, not merely IsArmed=false, before reading or running.
            long deadline = Environment.TickCount64 + 3000;
            while (AltGrWindowPicker.IsAnyArmed) {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 >= deadline) throw new OperationCanceledException("AltGr seçimi tamamen kapanmadı.");
                await Task.Delay(20, token);
            }
            return handle;
        }
        finally { poll.Stop(); picker.Cancel(); _picker = null; }
    }
    public async Task<WindowsInspection> ReadAsync(IntPtr window, WindowsWindowTarget expected, CancellationToken token)
    {
        var inspection = await _service.ReadWindowContextAsync(window, expected, token);
        WindowsScopeRules.Capture(expected, inspection);
        _selected = inspection.Target;
        return inspection;
    }
    private bool RunGate()
    {
        if (!CanContinue || Program.MacroRequestBlockReason(Program.Mode, Program.Exiting,
            Program.Tuval?.EgitimModundaMi == true, AltGrWindowPicker.IsAnyArmed) != null || _allow?.Invoke(_source) == false) return false;
        if (AyarlarYoneticisi.AktifAyarlar.oyun_korumasi && GameGuard.Check(ForegroundContextReader.Capture()).Blocked) return false;
        return true;
    }
    public Task<AutomationRunResult> RunAsync(AutomationMacroDefinition temporary, WindowsWindowTarget selected, CancellationToken token)
    {
        var current = _service.AutomationDefinitions.SingleOrDefault(m => m.Id == _source.Id && m.Target.Technology == AutomationTechnology.Windows);
        if (current == null || !System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(current).SequenceEqual(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(_source)))
            return Task.FromResult(new AutomationRunResult(AutomationStatus.Cancelled, "Makro soru açıkken değişti veya silindi; gönderilmedi.", Array.Empty<AutomationStepResult>()));
        return _service.RunSelectedAsync(temporary, selected, RunGate, token);
    }
    public void Save(AutomationMacroDefinition source, WindowsExtraWindow? extra, bool suppress = false)
        => _service.SaveRescue(source, extra, suppress, _selected);
    public void Notify(string message) => Program.SetStatus(message);
    private void PublishPresentation(string? question)
    {
        if (PresentationChanged is { } observers) foreach (Action<string, string?> observer in observers.GetInvocationList()) {
            try { observer(_source.Id, question); } catch { }
        }
    }
    public void Dispose() { PublishPresentation(null); _watch.Stop(); _watch.Dispose(); _picker?.Cancel(); }
}
