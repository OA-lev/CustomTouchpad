namespace CustomTouchpad;

public sealed partial class WindowsDraft
{
    internal const string RecordedOrderNote = "Kayıtlı adımların sırası değişmez";
    internal void InsertPalette(WindowsMacroStep step, int index)
    {
        if (Target == null && StepRequiresTarget(step)) throw new InvalidOperationException("A target app must be set before running this action. Ctrl + Click the app's title bar or any element inside it to bind the target app.");
        if (_steps.Count >= 64) throw new InvalidOperationException("Bir makro en fazla 64 adım içerebilir.");
        index = Math.Clamp(index, 0, _steps.Count);
        var binding = _steps.Take(index).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.WindowBinding;
        var prefix = step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _) ? MacroLocalCommands.OutputPrefix(call.Id) : null;
        var next = step with { Palette = true, WindowBinding = binding, Output = step.Output ?? (prefix == null ? null : MacroFlow.NextOutput(_steps, prefix)) };
        StepRepetition.Validate(next.Kind, next.Repeatable, next.Repeat, next.Text);
        var candidate = _steps.ToList(); candidate.Insert(index, next);
        if (Target != null && WindowsWindowFlow.Error(candidate, Target) is { } error) throw new InvalidOperationException(error);
        if (MacroFlow.Error(candidate.Select(AutomationMapping.Step)) is { } flowError) throw new InvalidOperationException(flowError);
        _steps.Insert(index, next); SelectedIndex = index; Edit();
    }
    internal static bool GroupBegin(WindowsStepKind kind) => kind is WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin;
    internal static bool GroupEndKind(WindowsStepKind kind) => kind is WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd;
    // Else/end markers cannot be moved or deleted on their own.
    internal static bool GroupTail(WindowsStepKind kind) => kind == WindowsStepKind.Else || GroupEndKind(kind);
    internal int GroupEnd(int index) {
        int depth = 0;
        for (int i = index; i < _steps.Count; i++) {
            if (GroupBegin(_steps[i].Kind)) depth++;
            if (GroupEndKind(_steps[i].Kind) && --depth == 0) return i;
        }
        return index;
    }
    // Loop / duration group: header and end marker are added together as a unit (like If).
    internal void InsertLoopGroup(WindowsMacroStep header, int index) {
        if (header.Kind is not (WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin)) throw new InvalidOperationException("Grup başlığı bekleniyordu.");
        if (_steps.Count > 62) throw new InvalidOperationException("Bir makro en fazla 64 adım içerebilir.");
        index = Math.Clamp(index, 0, _steps.Count);
        var binding = _steps.Take(index).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.WindowBinding;
        var items = new[] { header with { Palette = true, WindowBinding = binding },
            header with { Kind = header.Kind == WindowsStepKind.LoopBegin ? WindowsStepKind.LoopEnd : WindowsStepKind.TimeLimitEnd, Text = "", Output = null, Palette = true, WindowBinding = binding } };
        var next = _steps.ToList(); next.InsertRange(index, items);
        if (MacroFlow.Error(next.Select(AutomationMapping.Step)) is { } error) throw new InvalidOperationException(error);
        _steps.Clear(); _steps.AddRange(next); SelectedIndex = index; Edit();
    }
    internal void InsertIfGroup(WindowsMacroStep header, int index) {
        if (_steps.Count > 61) throw new InvalidOperationException("Bir makro en fazla 64 adım içerebilir.");
        index = Math.Clamp(index, 0, _steps.Count);
        var binding = _steps.Take(index).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.WindowBinding;
        var items = new[] { header with { Kind = WindowsStepKind.IfBegin, Palette = true, WindowBinding = binding },
            header with { Kind = WindowsStepKind.Else, Text = "", Output = null, Palette = true, WindowBinding = binding },
            header with { Kind = WindowsStepKind.EndIf, Text = "", Output = null, Palette = true, WindowBinding = binding } };
        var next = _steps.ToList(); next.InsertRange(index, items);
        if (MacroFlow.Error(next.Select(AutomationMapping.Step)) is { } error) throw new InvalidOperationException(error);
        _steps.Clear(); _steps.AddRange(next); SelectedIndex = index; Edit();
    }
    internal void RemoveBlock(int index) {
        if (index < 0 || index >= _steps.Count || GroupTail(_steps[index].Kind)) return;
        int count = GroupBegin(_steps[index].Kind) ? GroupEnd(index) - index + 1 : 1;
        _steps.RemoveRange(index, count); SelectedIndex = Math.Min(index, _steps.Count - 1); ClearTargetIfEmpty(); Edit();
    }
    internal void RenameOutput(int index, string name) {
        if (!MacroValues.ValidName(name) || _steps.Where((_,i) => i != index).Any(s => s.Output == name)) throw new InvalidOperationException("Değer adı geçersiz veya kullanılıyor.");
        string old = _steps[index].Output ?? throw new InvalidOperationException("Bu adım değer üretmiyor.");
        bool pageInfo = MacroBlock4B.IsPageInfo(_steps[index]);
        string oldAddress = pageInfo ? MacroBlock4B.AddressName(old) : "", newAddress = pageInfo ? MacroBlock4B.AddressName(name) : "";
        if (pageInfo && (!MacroValues.ValidName(newAddress) || _steps.Where((_, i) => i != index).Any(s => s.Output == newAddress))) throw new InvalidOperationException("Değer adı geçersiz veya kullanılıyor.");
        var next = _steps.Select((s,i) => {
            string text = MacroValues.RenameReferences(s.Text, old, name);
            if (pageInfo) text = MacroValues.RenameReferences(text, oldAddress, newAddress);
            if (s.Kind == WindowsStepKind.IfBegin) { var c = MacroCondition.Parse(text); if (c.value == old) text = System.Text.Json.JsonSerializer.Serialize(c with { value = name }); }
            if (s.Kind == WindowsStepKind.LoopBegin) { var spec = MacroLoopSpec.Parse(text); if (spec.source == "lines" && spec.value == old) text = MacroBlock4B.ForEachLinesJson(name); }
            return s with { Text = text, Output = i == index ? name : s.Output };
        }).ToList();
        _steps.Clear(); _steps.AddRange(next); Edit();
    }
    internal bool CanMoveBlock(int from, int insertion, bool allowRecordedReorder = false)
        => TryComputeMove(from, insertion, allowRecordedReorder, out _, out _, out _);

    internal bool MoveBlock(int from, int insertion, bool allowRecordedReorder = false)
    {
        if (!TryComputeMove(from, insertion, allowRecordedReorder, out var next, out int destination, out bool recordedOrderChanged))
            return false;
        if (recordedOrderChanged)
            RecordedReordered = true;
        _steps.Clear(); _steps.AddRange(next); SelectedIndex = destination; Edit(); return true;
    }

    private bool TryComputeMove(int from, int insertion, bool allowRecordedReorder, out List<WindowsMacroStep> next, out int destination, out bool recordedOrderChanged)
    {
        next = null!;
        destination = 0;
        recordedOrderChanged = false;
        if (from < 0 || from >= _steps.Count || GroupTail(_steps[from].Kind)) return false;
        insertion = Math.Clamp(insertion, 0, _steps.Count);
        int count = GroupBegin(_steps[from].Kind) ? GroupEnd(from) - from + 1 : 1;
        if (insertion >= from && insertion <= from + count) return false;
        int Depth(int at) => _steps.Take(at).Sum(s => GroupBegin(s.Kind) ? 1 : GroupEndKind(s.Kind) ? -1 : 0);
        if (!allowRecordedReorder && !_steps[from].Palette && Depth(from) == Depth(insertion)) return false;
        var recordedBefore = _steps.Where(s => !s.Palette).ToArray();
        next = _steps.ToList(); var moved = next.GetRange(from, count); next.RemoveRange(from, count);
        destination = insertion > from ? insertion - count : insertion;
        var binding = next.Take(destination).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.WindowBinding;
        if (moved.Any(s => s.WindowBinding != binding)) return false;
        next.InsertRange(destination, moved);
        bool orderChanged = !recordedBefore.SequenceEqual(next.Where(s => !s.Palette));
        if ((!allowRecordedReorder && orderChanged)
            || (Target != null && WindowsWindowFlow.Error(next, Target) != null)
            || MacroFlow.Error(next.Select(AutomationMapping.Step)) != null) return false;
        recordedOrderChanged = orderChanged;
        return true;
    }
    // Only freshly captured steps can be placed at the requested insertion point. Existing captures never move.
    internal int PlaceNewRecording(int start, int insertion)
    {
        if (start < 0 || start >= _steps.Count) return _steps.Count;
        insertion = Math.Clamp(insertion, 0, start);
        var added = _steps.Skip(start).ToArray(); var next = _steps.Take(start).ToList();
        next.InsertRange(insertion, added);
        if (WindowsWindowFlow.Error(next, Target) is { } error) {
            _steps.RemoveRange(start, _steps.Count - start); SelectedIndex = Math.Min(start - 1, _steps.Count - 1); Edit();
            throw new InvalidOperationException(error);
        }
        _steps.Clear(); _steps.AddRange(next); SelectedIndex = insertion + added.Length - 1; Edit();
        return insertion + added.Length;
    }
}
