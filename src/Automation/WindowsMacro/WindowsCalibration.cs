using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

internal enum WindowsTrialPhase { Repeatability, Initial, Outcome, Effect, Reset, Done }
internal enum WindowsTrialAnswer { Worked, Failed, Unsure }
internal enum WindowsExpectedEffect { Unknown, Menu, NewPage, Selection, Caret, Action }

// No service, window, clock or UI calls. Only explicit answers move the machine to a new dispatch.
internal sealed class WindowsCalibration
{
    internal WindowsMacroStep Step { get; private set; }
    internal WindowsTrialPhase Phase { get; private set; }
    internal WindowsActionMethod Pending { get; private set; }
    internal string Message { get; private set; } = "";
    private readonly HashSet<WindowsActionMethod> _tried = new();
    private WindowsExpectedEffect _effect;
    private WindowsStepResult? _result;
    private WindowsMacroStep? _attempt;
    private bool _inFlight, _sent;
    internal WindowsCalibration(WindowsMacroStep step)
    {
        Step = step;
        Phase = step.Kind == WindowsStepKind.InvokeElement && !step.RepeatabilityAsked ? WindowsTrialPhase.Repeatability : WindowsTrialPhase.Initial;
    }
    internal void Repeatability(WindowsRepeatable answer)
    {
        Require(WindowsTrialPhase.Repeatability);
        if (!Enum.IsDefined(answer)) throw new ArgumentException("Geçersiz cevap.");
        Step = Step with { Repeatable = answer, RepeatabilityAsked = true }; Phase = WindowsTrialPhase.Initial;
    }
    internal WindowsMacroStep BeginAttempt(bool resetApproved, IReadOnlyCollection<WindowsActionMethod> currentMethods)
    {
        if (_inFlight) throw new InvalidOperationException("Önceki deneme tamamlanmadı.");
        if (Phase == WindowsTrialPhase.Initial) _attempt = Step with { Calibration = WindowsCalibrationState.None };
        else {
            Require(WindowsTrialPhase.Reset);
            if (!resetApproved) { Stop(WindowsCalibrationState.Unconfirmed, "Deneme iptal edildi; başka yöntem gönderilmedi."); throw new OperationCanceledException(Message); }
            if (!currentMethods.Contains(Pending)) throw new InvalidOperationException("Yöntem artık sunulmuyor; gönderilmedi.");
            _attempt = Step with { Kind = WindowsMethods.Kind(Pending), Method = Pending, Calibration = WindowsCalibrationState.None };
        }
        _inFlight = true; return _attempt;
    }
    internal void Observe(WindowsStepResult result)
    {
        if (!_inFlight || _attempt == null) throw new InvalidOperationException("Başlatılmış deneme yok.");
        _inFlight = false; _result = result; _sent |= result.Sent;
        if (result.Method != WindowsActionMethod.Auto) _tried.Add(result.Method);
        if (result.Status is WindowsRunStatus.Cancelled or WindowsRunStatus.Busy || !result.Sent && !result.AlreadySatisfied) {
            Stop(Step.Calibration, result.Message); return;
        }
        if (result.Status == WindowsRunStatus.Verified && !result.AlreadySatisfied && result.Sent && result.Method != WindowsActionMethod.Auto) Confirm();
        else { Phase = WindowsTrialPhase.Outcome; Message = result.Message; }
    }
    internal void Answer(WindowsTrialAnswer answer)
    {
        Require(WindowsTrialPhase.Outcome);
        if (_result is { Sent: false }) {
            Stop(Step.Calibration, "İşlem gönderilmedi; önceki kalibrasyon korundu."); return;
        }
        if (answer == WindowsTrialAnswer.Worked) {
            if (_result is { Sent: true, AlreadySatisfied: false, Method: not WindowsActionMethod.Auto }) Confirm();
            else Stop(Step.Calibration, "Zaten istenen durumdaydı veya işlem gönderilmedi; önceki kalibrasyon korundu.");
        }
        else if (answer == WindowsTrialAnswer.Unsure) Stop(WindowsCalibrationState.Unconfirmed, "Sonuç doğrulanmadı; başka yöntem gönderilmedi.");
        else if (Step.Kind == WindowsStepKind.InvokeElement && Step.Repeatable != WindowsRepeatable.Yes)
            Stop(WindowsCalibrationState.Failed, "Tek deneme tamamlandı; tekrar niteliği nedeniyle başka yöntem gönderilmedi.");
        else Phase = WindowsTrialPhase.Effect;
    }
    internal void Choose(WindowsExpectedEffect effect, IReadOnlyCollection<WindowsActionMethod> currentMethods)
    {
        Require(WindowsTrialPhase.Effect); _effect = effect;
        if (effect == WindowsExpectedEffect.Unknown) { Stop(WindowsCalibrationState.Failed, "Beklenen etki bilinmiyor; deneme yok. Sunulan yöntemler: " + (currentMethods.Count == 0 ? "yok" : string.Join(", ", currentMethods.Select(WindowsMethods.Name))) + ". Üst öğeyi seçin."); return; }
        var next = Candidates(effect, currentMethods).FirstOrDefault(m => !_tried.Contains(m));
        if (next == WindowsActionMethod.Auto) { Stop(WindowsCalibrationState.Failed, "Uygun başka yöntem yok; adım çalıştırılamadı. Üst öğeyi seçin."); return; }
        Pending = next; Phase = WindowsTrialPhase.Reset;
    }
    internal void Next(IReadOnlyCollection<WindowsActionMethod> currentMethods) => Choose(_effect, currentMethods);
    internal void Cancel() => Stop(_sent ? WindowsCalibrationState.Unconfirmed : Step.Calibration, "Dene durduruldu; başka yöntem gönderilmedi.");
    private void Confirm()
    {
        Step = Step with { Kind = _attempt!.Kind, Method = _result!.Method, AvailableActions = Step.AvailableActions.Append(_attempt.Kind).Distinct().ToList(), Calibration = WindowsCalibrationState.Confirmed };
        Phase = WindowsTrialPhase.Done; Message = "Yöntem bu adıma kaydedildi • onaylandı";
    }
    private void Stop(WindowsCalibrationState state, string message) { Step = Step with { Calibration = state }; Phase = WindowsTrialPhase.Done; Message = message; }
    private void Require(WindowsTrialPhase phase) { if (Phase != phase) throw new InvalidOperationException("Dene sorusunun sırası geçersiz."); }
    internal static IReadOnlyList<WindowsActionMethod> Candidates(WindowsExpectedEffect effect, IReadOnlyCollection<WindowsActionMethod> methods)
    {
        var ordered = effect switch {
            WindowsExpectedEffect.Menu => new[] { WindowsActionMethod.Expand, WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ElementCenterClick },
            WindowsExpectedEffect.NewPage => new[] { WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault, WindowsActionMethod.NativeButtonClick, WindowsActionMethod.ElementCenterClick },
            WindowsExpectedEffect.Selection => new[] { WindowsActionMethod.Select, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ToggleOn, WindowsActionMethod.Invoke, WindowsActionMethod.ElementCenterClick },
            WindowsExpectedEffect.Caret => new[] { WindowsActionMethod.Focus },
            WindowsExpectedEffect.Action => new[] { WindowsActionMethod.NativeButtonClick, WindowsActionMethod.Invoke, WindowsActionMethod.LegacyDefault, WindowsActionMethod.ElementCenterClick },
            _ => Array.Empty<WindowsActionMethod>(),
        };
        var result = ordered.Where(methods.Contains).ToList();
        // The capability only exists after NativeButton's full proof. Reorder only candidates belonging to this effect class.
        if (result.Contains(WindowsActionMethod.NativeButtonClick) && result.Contains(WindowsActionMethod.Invoke)) {
            result.Remove(WindowsActionMethod.NativeButtonClick);
            result.Insert(result.IndexOf(WindowsActionMethod.Invoke), WindowsActionMethod.NativeButtonClick);
        }
        return result;
    }
    internal static WindowsMacroStep? Section(WindowsMacroDefinition source, int index)
    {
        if (index < 0 || index >= source.Steps.Count || WindowsWindowFlow.Error(source.Steps, source.Target) != null)
            throw new InvalidOperationException("Önce adımın bölüm / pencere geçiş sırasını düzeltin; hedef çözülemedi.");
        var step = source.Steps[index];
        if (step.WindowBinding == null) return null;
        var marker = source.Steps.Take(index).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow && s.WindowBinding == step.WindowBinding);
        if (marker?.WindowSection != true) throw new InvalidOperationException("Önceki yeni pencere geçişi tek adımda doğrulanamaz; pencereyi yeniden seçerek uygulama bölümü oluşturun. Hedef çözülemedi.");
        return marker;
    }
    internal static WindowsMacroDefinition Single(WindowsMacroDefinition source, int index, WindowsMacroStep attempt)
    {
        var marker = Section(source, index);
        if (attempt.Kind is WindowsStepKind.WaitForNewWindow or WindowsStepKind.Unsupported or WindowsStepKind.Delay)
            throw new InvalidOperationException("Bu adım tek başına denenemez; uygulamadan işlem sunan öğeyi seçin.");
        var steps = new List<WindowsMacroStep>();
        if (marker != null) steps.Add(marker);
        steps.Add(attempt);
        return new WindowsMacroDefinition { Id = source.Id, Name = source.Name, Target = source.Target, Steps = steps,
            BringToFrontBeforeRun = source.BringToFrontBeforeRun, WindowScope = source.WindowScope, ExtraWindows = AutomationMapping.Copy(source.ExtraWindows),
            ExecutionPolicy = source.BringToFrontBeforeRun || attempt.Kind is WindowsStepKind.FocusWindow or WindowsStepKind.FocusElement
                ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden };
    }
}
