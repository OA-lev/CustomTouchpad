using System.Globalization;

namespace CustomTouchpad;

// Technology-neutral draft; Windows edits/rebinding still use the original WindowsDraft rules.
public sealed class AutomationDraft
{
    private AutomationMacroDefinition _definition = new();
    private (AutomationMacroDefinition Definition, int Index, bool Dirty, bool Stale)? _previous;
    public event Action? Changed;
    public AutomationTarget? Target => _definition.Target;
    public IReadOnlyList<AutomationStep> Steps => _definition.Steps.AsReadOnly();
    public string Name => _definition.Name;
    public string Id => _definition.Id;
    public int SelectedIndex { get; private set; } = -1;
    public AutomationStep? Selected => SelectedIndex >= 0 && SelectedIndex < Steps.Count ? Steps[SelectedIndex] : null;
    public bool Dirty { get; private set; }
    public bool Stale { get; private set; }
    public bool Ready => Target != null && !Stale && _definition.IsReady;
    public bool CanRestorePrevious => _previous != null;
    public void New(AutomationTechnology technology)
    {
        Preserve(); _definition = new() { Name = technology == AutomationTechnology.Windows ? "Windows makrosu" : "Electron makrosu" };
        SelectedIndex = -1; Dirty = Stale = false; Changed?.Invoke();
    }
    public void Load(AutomationMacroDefinition definition)
    {
        AutomationMacroStore.Validate(definition); Preserve(); _definition = AutomationMapping.Copy(definition);
        SelectedIndex = 0; Dirty = false;
        // A profile only remembers history. Electron binding is always explicit after loading.
        Stale = definition.Target.Technology == AutomationTechnology.Electron; Changed?.Invoke();
    }
    public void Record(AutomationTarget target, AutomationElementInfo element)
    {
        if (Target != null && Target != target) throw new InvalidOperationException("Hedef farklı; yeni taslak açın veya hedefi açıkça yeniden bağlayın.");
        if (element.Selector.Technology != target.Technology) throw new InvalidOperationException("Hedef ve seçici teknolojisi farklı.");
        if (element.Ambiguous) throw new InvalidOperationException("Seçici tekil değil; adım eklenmedi.");
        if (Steps.Count >= 64) throw new InvalidOperationException("Bir makro en fazla 64 adım içerebilir.");
        _definition.Target = AutomationMapping.Copy(target);
        // A DOM name can come from aria-label; it is never silently used as visible text.
        var kind = element.Actions.Contains(WindowsStepKind.WaitForElement) ? WindowsStepKind.WaitForElement : WindowsStepKind.Unsupported;
        _definition.Steps.Add(new(kind, AutomationMapping.Copy(element.Selector)) { AvailableActions = element.Actions.ToArray() });
        SelectedIndex = Steps.Count - 1; Stale = false; Edit();
    }
    public void Rebind(AutomationTarget target)
    {
        if (Target == null || Steps.Count == 0 || Target.Technology != target.Technology) throw new InvalidOperationException("Yeniden bağlama aynı teknolojiyi gerektirir.");
        if (target.Technology == AutomationTechnology.Windows) {
            var draft = new WindowsDraft(); draft.Load(AutomationMapping.ToWindows(_definition)); draft.Rebind(target.Windows!);
            _definition = AutomationMapping.FromWindows(draft.Definition());
        } else {
            var old = Target.Electron!; var next = target.Electron ?? throw new InvalidOperationException("Electron hedefi eksik.");
            if (!old.Process.ExecutablePath.Equals(next.Process.ExecutablePath, StringComparison.OrdinalIgnoreCase) || old.Page.Origin != next.Page.Origin)
                throw new InvalidOperationException("Aynı exe ve origin açıkça seçilmeli; adımlar korundu.");
            _definition.Target = AutomationMapping.Copy(target);
        }
        Stale = false; Edit();
    }
    public void Select(int index) { if (index < -1 || index >= Steps.Count) return; SelectedIndex = index; Changed?.Invoke(); }
    public bool SuppressWindowRescue => _definition.SuppressWindowRescue;
    public void SetSuppressWindowRescue(bool value) { _definition.SuppressWindowRescue = value; Edit(); }
    public WindowsWindowScope WindowScope => _definition.WindowScope;
    public IReadOnlyList<WindowsExtraWindow> ExtraWindows => AutomationMapping.Copy(_definition.ExtraWindows).AsReadOnly();
    public void SetWindowScope(WindowsWindowScope value)
    {
        WindowsScopeRules.Validate(value, _definition.ExtraWindows);
        if (Target?.Technology != AutomationTechnology.Windows) throw new InvalidOperationException("Pencere kapsamı Windows hedefi gerektirir.");
        _definition.WindowScope = value; Edit();
        MacroTrace.Info("editor", "windowScope.changed", "Pencere kapsamı değişti.", new { windowScope = value.ToString() });
    }
    public void AddExtraWindow(WindowsExtraWindow extra)
    {
        if (Target?.Technology != AutomationTechnology.Windows) throw new InvalidOperationException("Ek pencere Windows hedefi gerektirir.");
        WindowsScopeRules.Validate(WindowScope, _definition.ExtraWindows.Append(extra).ToArray());
        _definition.ExtraWindows.Add(AutomationMapping.Copy(extra)); Edit();
        MacroTrace.Info("editor", "window.added", "Ek pencere taslağa eklendi.", new { title = extra.Title, tabs = extra.SelectedTabs.Select(t => t.Name).ToArray() });
    }
    public void RemoveExtraWindow(int index)
    {
        if (index < 0 || index >= _definition.ExtraWindows.Count) return;
        _definition.ExtraWindows.RemoveAt(index); Edit();
        MacroTrace.Info("editor", "window.removed", "Ek pencere taslaktan kaldırıldı.", new { index });
    }
    public void SetName(string value) { _definition.Name = value; Edit(); }
    public void SetText(string value) { if (Selected is { } s) { MacroTrace.ProtectStep(s.Kind, value); _definition.Steps[SelectedIndex] = s with { Text = value }; Edit(); } }
    public void SetKind(WindowsStepKind kind)
    {
        if (Selected is not { } s) return;
        if (!s.AvailableActions.Contains(kind)) throw new InvalidOperationException("Öğe bu işlemi sunmuyor.");
        StepRepetition.Validate(kind, s.Repeatable, s.Repeat);
        _definition.Steps[SelectedIndex] = s with { Kind = kind }; Edit();
    }
    public void SetRepeat(int value)
    {
        if (Selected is not { } step) return;
        StepRepetition.Validate(step.Kind, step.Repeatable, value, step.Text);
        _definition.Steps[SelectedIndex] = step with { Repeat = value }; Edit();
    }
    public void SetSkip(bool value)
    {
        if (Selected is not { } step) return;
        _definition.Steps[SelectedIndex] = step with { Skip = value }; Edit();
    }
    public void SetTimeout(int ms)
    {
        if (ms is < 100 or > 30000) throw new ArgumentOutOfRangeException(nameof(ms));
        if (Selected is { } s) { _definition.Steps[SelectedIndex] = s with { TimeoutMs = ms }; Edit(); }
    }
    public void MoveSelected(int delta)
    {
        int next = SelectedIndex + delta;
        if (Selected == null || next < 0 || next >= Steps.Count) return;
        (_definition.Steps[next], _definition.Steps[SelectedIndex]) = (_definition.Steps[SelectedIndex], _definition.Steps[next]); SelectedIndex = next; Edit();
    }
    public void RemoveSelected() { if (Selected == null) return; _definition.Steps.RemoveAt(SelectedIndex); SelectedIndex = Math.Min(SelectedIndex, Steps.Count - 1); Edit(); }
    public void AddDelay(int ms = 500)
    {
        if (Target == null || Steps.Count == 0 || Steps.Count >= 64 || ms is < 0 or > 30000) throw new InvalidOperationException("Bekleme eklenemedi.");
        _definition.Steps.Add(new(WindowsStepKind.Delay, Selected?.Element ?? Steps[^1].Element, ms.ToString(CultureInfo.InvariantCulture), Math.Min(30000, Math.Max(3000, ms + 100))) {
            AvailableActions = new[] { WindowsStepKind.Delay } }); SelectedIndex = Steps.Count - 1; Edit();
    }
    public void AddDialog(AutomationTarget target, bool accept)
    {
        if (target.Technology != AutomationTechnology.Electron || Target != null && Target != target || Steps.Count >= 64)
            throw new InvalidOperationException("Diyalog adımı aynı bağlı Electron sayfasını gerektirir.");
        _definition.Target = AutomationMapping.Copy(target);
        _definition.Steps.Add(new(accept ? WindowsStepKind.AcceptDialog : WindowsStepKind.DismissDialog, null) {
            AvailableActions = new[] { WindowsStepKind.AcceptDialog, WindowsStepKind.DismissDialog } });
        SelectedIndex = Steps.Count - 1; Stale = false; Edit();
    }
    public void MarkStale(bool value = true) { Stale = value; Changed?.Invoke(); }
    public void MarkSaved() { Dirty = false; Changed?.Invoke(); }
    public void RestorePrevious()
    {
        if (_previous is not { } previous) return;
        var current = (Definition(), SelectedIndex, Dirty, Stale); _previous = Dirty ? current : null;
        _definition = previous.Definition; SelectedIndex = previous.Index; Dirty = previous.Dirty; Stale = previous.Stale; Changed?.Invoke();
    }
    public AutomationMacroDefinition Definition() {
        var copy = AutomationMapping.Copy(_definition);
        copy.ExecutionPolicy = copy.Steps.Any(s => s.Kind is WindowsStepKind.FocusWindow or WindowsStepKind.FocusElement or WindowsStepKind.SendShortcut or WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection or WindowsStepKind.PointClick or WindowsStepKind.PointDrag or WindowsStepKind.ContextMenu) ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden;
        return copy;
    }
    public static bool StepReady(AutomationStep step)
    {
        if (step == null || StepRepetition.Error(step.Kind, step.Repeatable, step.Repeat, step.Text) != null || step.Element?.Windows is { } ws && WindowsNameRule.Error(ws) != null || !WindowsMethods.Compatible(step.Kind, step.Method) || !Enum.IsDefined(step.Kind) || step.Kind == WindowsStepKind.Unsupported || step.Text == null || step.TimeoutMs is < 100 or > 30000) return false;
        if (!AutomationMapping.IsPageStep(step.Kind) && step.Element == null) return false;
        if (WindowsVisual.Kind(step.Kind)) return WindowsVisual.Valid(step.Visual, step.Kind);
        if (step.Visual != null) return false;
        if (step.Kind == WindowsStepKind.SendShortcut) return TargetShortcut.TryParse(step.Text, out _, out _);
        if (step.Kind == WindowsStepKind.ReadSelection) return !string.IsNullOrEmpty(step.Output);
        if (step.Kind == WindowsStepKind.ReplaceSelection) return step.Text.Length > 0;
        if (step.Kind is WindowsStepKind.AppendText or WindowsStepKind.SetText or WindowsStepKind.WaitForText) return step.Text.Length > 0;
        if (step.Kind == WindowsStepKind.Delay) return MacroDelay.IsValidDefinition(step.Text);
        if (step.Kind == WindowsStepKind.SystemCommand) return (step.Element == null || step.Element.Technology == AutomationTechnology.Windows) && SystemCommandCall.TryParse(step.Text, out var call, out _) && SystemCommandRegistry.Validate(call) == null;
        if (step.Kind == WindowsStepKind.SetRangeValue) return double.TryParse(step.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value);
        return true;
    }
    private void Preserve() { if (Dirty) _previous = (Definition(), SelectedIndex, Dirty, Stale); }
    private void Edit() { Dirty = true; Changed?.Invoke(); }
}
