#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed partial class MacroEditorAdapter
{
    internal static string AllocateUniqueDraftName(IEnumerable<string?> existingNames, string baseName = "New Macro")
    {
        var used = new HashSet<string>(
            existingNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()),
            StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < 10000; i++)
        {
            string candidate = $"{baseName} {i}";
            if (!used.Contains(candidate)) return candidate;
        }
        return $"{baseName} {Guid.NewGuid().ToString("N")[..6]}";
    }

    internal static bool HasDuplicateMacroName(WindowsMacroService service, string currentId, string? candidateName)
    {
        string trimmed = (candidateName ?? "").Trim();
        if (trimmed.Length == 0) return false;
        return service.Definitions.Any(m => !string.Equals(m.Id, currentId, StringComparison.Ordinal)
                && string.Equals((m.Name ?? "").Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            || service.AutomationDefinitions.Any(m => !string.Equals(m.Id, currentId, StringComparison.Ordinal)
                && string.Equals((m.Name ?? "").Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private object NewDraft()
    {
        CancelPickerInternal();
        _pendingAmbiguousPick = null;
        _applyingStepIndex = null;
        _stepTrials.Clear();
        _pickTracker.Reset();
        _pickerStatusText = null;
        _pickerStatusError = false;
        ClearPendingCapturedArea();
        _draft.New();
        var svc = _serviceFactory();
        var existingNames = svc.Definitions.Select(m => m.Name)
            .Concat(svc.AutomationDefinitions.Select(m => m.Name));
        _draft.SetInitialName(AllocateUniqueDraftName(existingNames));
        _draftScope = new(ContextKind.Global);
        _draftScopeDirty = false;
        _draftScopeApplyToBindings = false;
        _draftOrigin = null;
        _dirtyAfterMutation = false;
        if (PickerMiniHudForm.IsActive) SyncPickerHud();
        return BuildDraftDto();
    }

    private object OpenDraft(JsonElement payload)
    {
        string id = RequireString(payload, "id");
        if (WindowsMacroService.IsBuiltInProtected(id))
            throw new InvalidOperationException("The built-in Touchpad Test macro cannot be deleted.");
        var service = _serviceFactory();
        var def = service.FindDefinition(id);
        if (def == null)
        {
            var auto = service.AutomationDefinitions.FirstOrDefault(m => m.Id == id);
            if (auto != null)
            {
                if (auto.Target.Technology == AutomationTechnology.System)
                {
                    CancelPickerInternal();
                    _stepTrials.Clear();
                    _pickTracker.Reset();
                    _pickerStatusText = null;
                    _pickerStatusError = false;
                    ClearPendingCapturedArea();
                    _draft.LoadSystem(auto);
                    _draftScope = LoadDraftScope(auto.Id);
                    _draftScopeDirty = false;
                    _draftScopeApplyToBindings = false;
                    _draftOrigin = (AutomationTechnology.System, auto.Id);
                    _dirtyAfterMutation = false;
                    if (PickerMiniHudForm.IsActive) SyncPickerHud();
                    return BuildDraftDto();
                }
                throw new InvalidOperationException($"{TechnologyLabel(auto.Target.Technology)} macros cannot be edited in the block editor.");
            }
            throw new InvalidOperationException("Macro not found.");
        }

        CancelPickerInternal();
        _pendingAmbiguousPick = null;
        _applyingStepIndex = null;
        _stepTrials.Clear();
        _pickTracker.Reset();
        _pickerStatusText = null;
        _pickerStatusError = false;
        ClearPendingCapturedArea();
        _draft.Load(def);
        _draftScope = LoadDraftScope(def.Id);
        _draftScopeDirty = false;
        _draftScopeApplyToBindings = false;
        _draftOrigin = (AutomationTechnology.Windows, def.Id);
        _dirtyAfterMutation = false;
        if (PickerMiniHudForm.IsActive) SyncPickerHud();
        return BuildDraftDto();
    }

    private async Task<object> SaveDraftAsync()
    {
        if (_draft.Steps.Count == 0)
            throw new InvalidOperationException("Add at least one step before saving.");
        if (string.IsNullOrWhiteSpace(_draft.Name))
            throw new InvalidOperationException("Macro name cannot be empty.");

        CancelPickerInternal();
        var service = _serviceFactory();
        if (HasDuplicateMacroName(service, _draft.Id, _draft.Name))
            throw new InvalidOperationException($"A macro named '{_draft.Name.Trim()}' already exists. Choose a different name.");

        if (_draft.Target == null)
        {
            if (_draft.Steps.Any(WindowsDraft.StepRequiresTarget))
                throw new InvalidOperationException("A target app must be set for this step. Ctrl + Click the app's title bar or any element inside it to bind the target app.");

            var sysDef = _draft.SystemDefinition();
            MacroTrace.Protect(sysDef);
            bool convertingFromWindows = _draftOrigin is { Tech: AutomationTechnology.Windows } origWin
                && string.Equals(origWin.Id, sysDef.Id, StringComparison.Ordinal);
            var previousWindows = convertingFromWindows ? service.FindDefinition(sysDef.Id) : null;
            var previousSystem = service.AutomationDefinitions
                .FirstOrDefault(a => a.Target.Technology == AutomationTechnology.System && string.Equals(a.Id, sysDef.Id, StringComparison.Ordinal));
            service.Save(sysDef);
            try
            {
                if (convertingFromWindows && previousWindows != null)
                {
                    service.Delete(AutomationTechnology.Windows, sysDef.Id);
                    _storeFactory().MigrateMacroReference(ProfileMacroKind.Windows, sysDef.Id, ProfileMacroKind.System, sysDef.Id, sysDef.Name);
                }
                PersistDraftScope(sysDef.Id);
            }
            catch
            {
                try
                {
                    if (previousSystem != null) service.Save(previousSystem);
                    else service.Delete(AutomationTechnology.System, sysDef.Id);
                }
                catch { }
                try
                {
                    if (convertingFromWindows && previousWindows != null && service.FindDefinition(sysDef.Id) == null)
                        service.Save(previousWindows);
                }
                catch { }
                throw;
            }
            _draftOrigin = (AutomationTechnology.System, sysDef.Id);
            _draft.AcceptSavedSystem(sysDef);
            _dirtyAfterMutation = false;
            var sysDto = BuildDraftDto("System macro saved.");
            string sysProfileMacroId = _storeFactory().Snapshot().Macros
                .FirstOrDefault(m => m.Kind == ProfileMacroKind.System && string.Equals(m.StoreId, sysDef.Id, StringComparison.Ordinal))?.Id ?? sysDef.Id;
            _emitEvent("macro.saved", new { id = sysDef.Id, name = sysDef.Name });
            return new { saved = true, id = sysDef.Id, profileMacroId = sysProfileMacroId, draft = sysDto };
        }

        bool autoBrought = EnsureAutoBringToFront();
        var def = _draft.Definition();
        MacroTrace.Protect(AutomationMapping.FromWindows(def));
        bool convertingFromSystem = _draftOrigin is { Tech: AutomationTechnology.System } origSys
            && string.Equals(origSys.Id, def.Id, StringComparison.Ordinal);
        var previousWinForRollback = service.FindDefinition(def.Id);
        var previousSysForRollback = service.AutomationDefinitions
            .FirstOrDefault(a => a.Target.Technology == AutomationTechnology.System && string.Equals(a.Id, def.Id, StringComparison.Ordinal));
        var saved = await service.SaveEditedAsync(def, _draft.EditBase, CancellationToken.None);
        bool hadSystemEntry = previousSysForRollback != null && string.Equals(saved.Id, previousSysForRollback.Id, StringComparison.Ordinal);
        try
        {
            if (hadSystemEntry)
            {
                service.Delete(AutomationTechnology.System, saved.Id);
                if (convertingFromSystem)
                    _storeFactory().MigrateMacroReference(ProfileMacroKind.System, saved.Id, ProfileMacroKind.Windows, saved.Id, saved.Name);
            }
            PersistDraftScope(saved.Id);
        }
        catch
        {
            try
            {
                if (previousWinForRollback != null) service.Save(previousWinForRollback);
                else service.Delete(AutomationTechnology.Windows, saved.Id);
            }
            catch { }
            try
            {
                if (hadSystemEntry && !service.AutomationDefinitions.Any(a => a.Target.Technology == AutomationTechnology.System && a.Id == saved.Id))
                    service.Save(previousSysForRollback!);
            }
            catch { }
            throw;
        }
        _draftOrigin = (AutomationTechnology.Windows, saved.Id);
        _draft.AcceptSaved(saved);
        _dirtyAfterMutation = false;
        string saveNotice = autoBrought
            ? "'Bring to front' was enabled automatically because a step needs foreground focus, and the macro was saved."
            : "Macro saved.";
        var dto = BuildDraftDto(saveNotice);
        string profileMacroId = _storeFactory().Snapshot().Macros
            .FirstOrDefault(m => m.Kind == ProfileMacroKind.Windows && string.Equals(m.StoreId, saved.Id, StringComparison.Ordinal))?.Id ?? saved.Id;
        _emitEvent("macro.saved", new { id = saved.Id, name = saved.Name });
        return new { saved = true, id = saved.Id, profileMacroId, draft = dto };
    }

    private object PreviewShowcaseExample(JsonElement payload)
    {
        string id = RequireString(payload, "id");
        var previewDraft = new WindowsDraft();
        previewDraft.New();
        ShowcaseMacroExamples.Populate(id, previewDraft);
        return BuildDraftDtoFor(previewDraft, notice: null, isActiveEditorDraft: false);
    }

    private object LoadShowcaseExample(JsonElement payload)
    {
        string id = RequireString(payload, "id");
        NewDraft();
        string notice = ShowcaseMacroExamples.Populate(id, _draft);
        _dirtyAfterMutation = true;
        EnsureAutoBringToFront();
        return new
        {
            draft = BuildDraftDto(notice),
            notice
        };
    }

    private object DeleteMacro(JsonElement payload)
    {
        string id = RequireString(payload, "id");
        if (WindowsMacroService.IsBuiltInProtected(id))
            throw new InvalidOperationException("The built-in Touchpad Test macro cannot be deleted.");
        var service = _serviceFactory();
        var auto = service.AutomationDefinitions.FirstOrDefault(m => m.Id == id)
            ?? throw new InvalidOperationException("Macro to delete was not found.");

        service.Delete(auto.Target.Technology, id);
        if (string.Equals(_draft.Id, id, StringComparison.Ordinal))
        {
            _draft.New();
            _draftScopeDirty = false;
            _draftScopeApplyToBindings = false;
            _draftOrigin = null;
            _dirtyAfterMutation = false;
        }
        _emitEvent("macro.deleted", new { id });
        return new { deleted = true, id };
    }

    private async Task<object> RunAsync(JsonElement payload)
    {
        var service = _serviceFactory();
        string? id = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString()
            : null;

        if (!string.IsNullOrWhiteSpace(id))
        {
            var auto = service.AutomationDefinitions.FirstOrDefault(m => m.Id == id)
                ?? throw new InvalidOperationException("Macro to run was not found.");
            var autoResult = await service.RunInteractiveAsync(auto, CancellationToken.None);
            return new
            {
                status = autoResult.Status.ToString(),
                message = autoResult.Message,
                stepCount = autoResult.Steps.Count
            };
        }

        if (_draft.Steps.Count == 0)
            throw new InvalidOperationException("Add at least one step before running.");
        if (!_draft.Ready)
            throw new InvalidOperationException("Draft has missing or incomplete steps.");

        if (_draft.Target == null)
        {
            var sysResult = await service.RunInteractiveAsync(_draft.SystemDefinition(), CancellationToken.None);
            return new
            {
                status = sysResult.Status.ToString(),
                message = sysResult.Message,
                stepCount = sysResult.Steps.Count
            };
        }

        if (EnsureAutoBringToFront())
        {
            const string runNotice = "'Bring to front' was enabled automatically for a step that needs foreground focus.";
            _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(runNotice), source = "run", notice = runNotice });
        }

        var winResult = await service.RunInteractiveAsync(_draft.Definition(), CancellationToken.None);
        return new
        {
            status = winResult.Status.ToString(),
            message = winResult.Message,
            stepCount = winResult.Steps.Count
        };
    }

    private async Task<object> MutateDraftAsync(JsonElement payload)
    {
        string op = RequireString(payload, "op");
        string? notice = null;

        switch (op)
        {
            case "setName":
                _draft.SetName(GetString(payload, "name") ?? "");
                break;

            case "selectStep":
                _draft.Select(GetInt(payload, "index"));
                break;

            case "setSetting":
            {
                int index = GetInt(payload, "index");
                if (index is < 0 or > 3)
                    throw new InvalidOperationException("Invalid setting index.");
                bool yes = payload.TryGetProperty("yes", out var yEl) && yEl.ValueKind == JsonValueKind.True;
                string launchArgs = GetString(payload, "launchArguments") ?? _draft.LaunchArguments;
                int launchTimeout = payload.TryGetProperty("launchTimeoutMs", out var ltEl) && ltEl.ValueKind == JsonValueKind.Number
                    ? ltEl.GetInt32()
                    : _draft.LaunchTimeoutMs;
                MacroBlockQuestions.Apply(_draft, index, yes, launchArgs, launchTimeout);
                break;
            }

            case "insertBlock":
            {
                var spec = ResolveBlockSpec(payload);
                int insertion = ResolveInsertion(payload);
                if (WindowsVisual.Kind(spec.Kind) || spec.Kind is WindowsStepKind.Unsupported or WindowsStepKind.WaitForNewWindow)
                {
                    string mode = spec.Kind == WindowsStepKind.WaitForNewWindow ? "newWindow"
                        : WindowsVisual.Kind(spec.Kind) ? "visual" : "element";
                    StartPickerInternal(mode, insertion, null);
                    return new
                    {
                        requiresPicker = true,
                        pickerMode = mode,
                        insertion,
                        draft = BuildDraftDto(PickerNoticeFor(mode))
                    };
                }

                if (_draft.Steps.Count > 0 && insertion > 0)
                    _draft.Select(Math.Min(insertion - 1, _draft.Steps.Count - 1));
                var step = MacroBlockCatalog.Create(_draft, spec);
                if (step.Kind == WindowsStepKind.Delay
                    && payload.TryGetProperty("delayMs", out var dmEl)
                    && dmEl.ValueKind == JsonValueKind.Number
                    && dmEl.TryGetInt32(out int customMs) && customMs > 0)
                {
                    step = step with { Text = customMs.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                }
                if (step.Kind == WindowsStepKind.IfBegin) _draft.InsertIfGroup(step, insertion);
                else if (step.Kind is WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin) _draft.InsertLoopGroup(step, insertion);
                else if (spec.Command == "flow.while")
                {
                    _draft.InsertPalette(step, insertion);
                    var endSpec = MacroBlockCatalog.All.FirstOrDefault(s => s.Command == "flow.endWhile");
                    if (endSpec != null)
                        _draft.InsertPalette(MacroBlockCatalog.Create(_draft, endSpec), insertion + 1);
                }
                else _draft.InsertPalette(step, insertion);

                if (EnsureAutoBringToFront())
                {
                    notice = "'Bring to front' was enabled automatically because this step needs foreground focus.";
                }
                _dirtyAfterMutation = true;
                break;
            }

            case "insertExample":
            {
                string exampleId = RequireString(payload, "exampleId");
                int insertion = ResolveInsertion(payload);
                MacroBlockExamples.Insert(_draft, exampleId, insertion);
                _dirtyAfterMutation = true;
                notice = EnsureAutoBringToFront()
                    ? "Example flow added. 'Bring to front' was enabled automatically for a step that needs foreground focus."
                    : "Example flow added.";
                break;
            }

            case "updateStep":
            {
                int index = GetInt(payload, "index");
                if (index < 0 || index >= _draft.Steps.Count)
                    throw new InvalidOperationException("Step not found.");
                _draft.Select(index);
                var step = _draft.Selected!;

                if (payload.TryGetProperty("skip", out var skipEl) && (skipEl.ValueKind == JsonValueKind.True || skipEl.ValueKind == JsonValueKind.False))
                    _draft.SetSkip(skipEl.GetBoolean());

                if (payload.TryGetProperty("output", out var outEl) && outEl.ValueKind == JsonValueKind.String)
                {
                    string nextOut = (outEl.GetString() ?? "").Trim();
                    string curOut = _draft.Selected!.Output ?? "";
                    if (!string.Equals(nextOut, curOut, StringComparison.Ordinal))
                        _draft.RenameOutput(index, nextOut);
                }

                if (payload.TryGetProperty("repeat", out var repEl) && repEl.ValueKind == JsonValueKind.Number)
                {
                    int repeat = repEl.GetInt32();
                    StepRepetition.Validate(step.Kind, step.Repeatable, repeat, step.Text);
                    _draft.SetRepeat(repeat);
                }

                if (payload.TryGetProperty("kind", out var kindEl) && kindEl.ValueKind == JsonValueKind.String
                    && Enum.TryParse<WindowsStepKind>(kindEl.GetString(), out var newKind))
                    _draft.SetKind(newKind);

                if (payload.TryGetProperty("relaxedVisual", out var visEl) && (visEl.ValueKind == JsonValueKind.True || visEl.ValueKind == JsonValueKind.False)
                    && _draft.Selected is { Visual: { } visual } visStep)
                    _draft.UpdateSelected(visStep with { Visual = visual with { RelaxedVisual = visEl.GetBoolean() } });

                step = _draft.Selected!;
                if (payload.TryGetProperty("condition", out var condEl) && condEl.ValueKind == JsonValueKind.Object && step.Kind == WindowsStepKind.IfBegin)
                {
                    string cKind = GetString(condEl, "kind") ?? "empty";
                    string cVal = GetString(condEl, "value") ?? "";
                    string cArg = GetString(condEl, "arg") ?? "";
                    bool cIgnore = !condEl.TryGetProperty("ignoreCase", out var icEl) || icEl.ValueKind != JsonValueKind.False;
                    var cond = new MacroCondition(cKind, cVal, cArg, cIgnore);
                    string json = JsonSerializer.Serialize(cond);
                    _draft.UpdateSelected(step with { Text = json });
                }
                else if (payload.TryGetProperty("loop", out var loopEl) && loopEl.ValueKind == JsonValueKind.Object && step.Kind == WindowsStepKind.LoopBegin)
                {
                    string lKind = GetString(loopEl, "kind") ?? "repeat";
                    string json = lKind == "repeat"
                        ? MacroBlock4B.RepeatJson(Math.Clamp(GetInt(loopEl, "count", 3), 1, 100))
                        : (GetString(loopEl, "source") == "lines"
                            ? MacroBlock4B.ForEachLinesJson(GetString(loopEl, "value") ?? "")
                            : MacroBlock4B.ForEachFilesJson(GetString(loopEl, "folder") ?? "", (GetString(loopEl, "pattern") ?? "*").Trim()));
                    if (MacroLoopSpec.Parse(json).Error() is { } loopError)
                        throw new InvalidOperationException(loopError);
                    _draft.UpdateSelected(step with { Text = json });
                }
                else if (payload.TryGetProperty("timeLimitSeconds", out var tlEl) && tlEl.ValueKind == JsonValueKind.Number && step.Kind == WindowsStepKind.TimeLimitBegin)
                {
                    int sec = tlEl.GetInt32();
                    string json = MacroBlock4B.TimeLimitJson(sec);
                    if (MacroTimeLimitSpec.Parse(json).Error() is { } tlError)
                        throw new InvalidOperationException(tlError);
                    _draft.UpdateSelected(step with { Text = json });
                }
                else if (payload.TryGetProperty("delayExpr", out var deEl) && deEl.ValueKind == JsonValueKind.String && step.Kind == WindowsStepKind.Delay)
                {
                    string normalized = MacroDelay.FromEditableSecondsText(deEl.GetString());
                    if (!MacroDelay.IsValidDefinition(normalized))
                        throw new InvalidOperationException("Invalid or out-of-range wait duration (0–86400 s).");
                    _draft.UpdateSelected(step with { Text = normalized });
                }
                else if (payload.TryGetProperty("delaySeconds", out var dsEl) && dsEl.ValueKind == JsonValueKind.Number && step.Kind == WindowsStepKind.Delay)
                {
                    int ms = Math.Clamp((int)Math.Round(dsEl.GetDouble() * 1000.0), 0, MacroDelay.MaxMilliseconds);
                    _draft.UpdateSelected(step with { Text = ms.ToString(CultureInfo.InvariantCulture) });
                }
                else if (payload.TryGetProperty("commandArgs", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object && step.Kind == WindowsStepKind.SystemCommand
                    && SystemCommandCall.TryParse(step.Text, out var existingCall, out _))
                {
                    var args = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var prop in argsEl.EnumerateObject())
                        args[prop.Name] = prop.Value.ValueKind == JsonValueKind.String ? (prop.Value.GetString() ?? "") : prop.Value.ToString();

                    if (existingCall.Id is "window.arrange" or "window.state" or "window.close")
                    {
                        var sectionMap = BlockParameterForm.SectionOptions(_draft).ToDictionary(s => s.Value, s => s.Label, StringComparer.Ordinal);
                        foreach (string wKey in new[] { "window1", "window2", "window" })
                        {
                            if (args.TryGetValue(wKey, out var wVal) && !string.IsNullOrEmpty(wVal) && sectionMap.TryGetValue(wVal, out var wLabel))
                                args[wKey + "Name"] = wLabel.Length > 24 ? wLabel[..24] : wLabel;
                        }
                    }

                    var updatedCall = new SystemCommandCall(existingCall.Id, args);
                    if (SystemCommandRegistry.Validate(updatedCall) is { } cmdError)
                        throw new InvalidOperationException(cmdError);
                    _draft.UpdateSelected(step with { Text = updatedCall.ToJson() });
                }
                else if (payload.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String)
                {
                    string text = txtEl.GetString() ?? "";
                    if (step.Kind == WindowsStepKind.SendShortcut && !TargetShortcut.TryParse(text, out _, out var shortcutError))
                        throw new InvalidOperationException(shortcutError);
                    _draft.UpdateSelected(step with { Text = text });
                }

                if (EnsureAutoBringToFront())
                    notice = "'Bring to front' was enabled automatically because this step needs foreground focus.";
                _dirtyAfterMutation = true;
                _stepTrials.Remove(index);
                break;
            }

            case "moveBlock":
            {
                int index = GetInt(payload, "index");
                int target = payload.TryGetProperty("toIndex", out var tiEl) && tiEl.ValueKind == JsonValueKind.Number
                    ? tiEl.GetInt32()
                    : (string.Equals(GetString(payload, "direction"), "up", StringComparison.OrdinalIgnoreCase) ? index - 1 : index + 2);
                if (!_draft.MoveBlock(index, target, allowRecordedReorder: true))
                    throw new InvalidOperationException("This step cannot be moved outside its group or window section.");
                _dirtyAfterMutation = true;
                _stepTrials.Clear();
                break;
            }

            case "removeBlock":
            {
                int index = GetInt(payload, "index");
                if (index >= 0 && index < _draft.Steps.Count)
                    _pickTracker.RecordDelete(_draft.Steps[index].Element);
                _draft.RemoveBlock(index);
                _dirtyAfterMutation = true;
                _stepTrials.Clear();
                break;
            }

            case "restorePrevious":
                _draft.RestorePrevious();
                _stepTrials.Clear();
                break;

            case "revertBaseline":
                _draft.RevertToBaseline();
                _dirtyAfterMutation = false;
                _stepTrials.Clear();
                break;

            case "applyStep":
            {
                int index = GetInt(payload, "index");
                var trial = await ExecuteStepTrialAsync(index, cycleNext: false);
                notice = trial?.Message;
                break;
            }

            case "tryNextMethod":
            {
                int index = GetInt(payload, "index");
                var trial = await ExecuteStepTrialAsync(index, cycleNext: true);
                notice = trial?.Message;
                break;
            }

            case "confirmStepMethod":
            {
                int index = GetInt(payload, "index");
                string? rawMethod = GetString(payload, "method");
                WindowsActionMethod? explicitMethod = !string.IsNullOrWhiteSpace(rawMethod)
                    && Enum.TryParse<WindowsActionMethod>(rawMethod, out var parsedMethod)
                    && parsedMethod != WindowsActionMethod.Auto
                    ? parsedMethod
                    : null;
                notice = await ConfirmStepMethodAsync(index, explicitMethod);
                break;
            }

            case "resetStepMethod":
            {
                int index = GetInt(payload, "index");
                if (index < 0 || index >= _draft.Steps.Count)
                    throw new InvalidOperationException("Step not found.");
                _draft.Select(index);
                var current = _draft.Selected!;
                var resetKind = current.Kind is WindowsStepKind.Expand or WindowsStepKind.SelectItem
                    && current.AvailableActions.Contains(WindowsStepKind.InvokeElement)
                    ? WindowsStepKind.InvokeElement
                    : current.Kind;
                _draft.UpdateSelected(current with
                {
                    Kind = resetKind,
                    Method = WindowsActionMethod.Auto,
                    Calibration = WindowsCalibrationState.None
                });
                _stepTrials.Remove(index);
                _dirtyAfterMutation = true;
                notice = "Step method reset to automatic selection.";
                break;
            }

            case "locateStep":
            {
                int index = GetInt(payload, "index");
                if (_draft.Target == null)
                    throw new InvalidOperationException("Pick an element from the target window first.");
                var service = _serviceFactory();
                var result = await service.LocateAsync(_draft.Definition(), index, CancellationToken.None);
                return new
                {
                    locate = new
                    {
                        status = result.Status.ToString(),
                        count = result.Count,
                        message = result.Message,
                        minimized = result.Minimized
                    },
                    draft = BuildDraftDto(result.Message)
                };
            }

            case "startElementPick":
            {
                string mode = GetString(payload, "mode") ?? "element";
                int insertion = payload.TryGetProperty("insertion", out var insEl) && insEl.ValueKind == JsonValueKind.Number
                    ? Math.Clamp(insEl.GetInt32(), 0, _draft.Steps.Count)
                    : _draft.Steps.Count;
                int? replaceIndex = payload.TryGetProperty("replaceIndex", out var rEl) && rEl.ValueKind == JsonValueKind.Number
                    ? rEl.GetInt32()
                    : null;
                string? launchDemoApp = GetString(payload, "launchDemoApp");
                StartPickerInternal(mode, insertion, replaceIndex, launchDemoApp);
                notice = PickerNoticeFor(mode);
                break;
            }

            case "cancelElementPick":
                CancelPickerInternal();
                notice = "Element picking stopped.";
                break;

            case "confirmAmbiguousPick":
            {
                var pending = _pendingAmbiguousPick
                    ?? throw new InvalidOperationException("No pending element selection to confirm.");
                _pendingAmbiguousPick = null;
                notice = RecordElementWithMode(pending.Target, pending.Candidate, pending.Mode, pending.Insertion);
                _dirtyAfterMutation = true;
                break;
            }

            case "discardAmbiguousPick":
                _pendingAmbiguousPick = null;
                notice = "Ambiguous element was not added.";
                break;

            case "setScope":
            {
                _draftScope = ParseDraftScope(payload);
                _draftScopeDirty = true;
                _draftScopeApplyToBindings = !payload.TryGetProperty("applyToBindings", out var atbEl)
                    || atbEl.ValueKind != JsonValueKind.False;
                _dirtyAfterMutation = true;
                break;
            }

            default:
                throw new InvalidOperationException("Unknown draft action: " + op);
        }

        if (PickerMiniHudForm.IsActive)
            SyncPickerHud(notice);
        return BuildDraftDto(notice);
    }

    private bool EnsureAutoBringToFront()
    {
        if (_draft.Target == null || _draft.BringToFrontBeforeRun) return false;
        if (!MacroBlockQuestions.NeedsBringToFrontBeforeRun(_draft)) return false;
        _draft.SetBringToFront(true);
        return true;
    }

    private ContextCondition LoadDraftScope(string macroId)
    {
        try
        {
            var doc = _storeFactory().Snapshot();
            var m = doc.Macros.FirstOrDefault(x => x.StoreId == macroId);
            if (m?.DefaultCondition != null) return m.DefaultCondition;
            if (m != null)
            {
                var firstNonGlobal = doc.Bindings.FirstOrDefault(b => b.MacroId == m.Id && b.ContextCondition.Kind != ContextKind.Global);
                if (firstNonGlobal != null) return firstNonGlobal.ContextCondition;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("bridge", "draft.load-scope", "Could not read draft scope; defaulted to Global.", new { macroId }, ex);
        }
        return new(ContextKind.Global);
    }

    private void PersistDraftScope(string macroId)
    {
        try
        {
            var store = _storeFactory();
            store.Synchronize(AyarlarYoneticisi.KopyaAl(), _serviceFactory().AutomationDefinitions);
            if (_draftScopeDirty)
            {
                store.SetMacroCondition(macroId, _draftScope, _draftScopeApplyToBindings);
                _draftScopeDirty = false;
                _draftScopeApplyToBindings = false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Error("bridge", "draft.persist-scope", "Could not save draft scope.", new { macroId }, ex);
        }
    }

    private ContextCondition ParseDraftScope(JsonElement payload)
    {
        string? kindRaw = GetString(payload, "kind");
        if (!Enum.TryParse<ContextKind>(kindRaw, ignoreCase: true, out var kind))
            throw new InvalidOperationException("Invalid run condition: " + (kindRaw ?? ""));

        if (kind == ContextKind.Global)
            return new ContextCondition(ContextKind.Global);

        if (kind == ContextKind.ForegroundApplication)
        {
            if (payload.TryGetProperty("application", out var appEl) && appEl.ValueKind == JsonValueKind.Object)
            {
                string? appKindRaw = GetString(appEl, "kind");
                string appVal = (GetString(appEl, "value") ?? "").Trim();
                if (Enum.TryParse<ApplicationIdentityKind>(appKindRaw, ignoreCase: true, out var appKind))
                {
                    var id = new ApplicationIdentity(appKind, appVal);
                    if (id.IsValid)
                        return new ContextCondition(ContextKind.ForegroundApplication, id);
                }
            }
            return new ContextCondition(ContextKind.Global);
        }

        if (kind == ContextKind.ForegroundApplicationClass)
        {
            string classId = GetString(payload, "classId") ?? "";
            var doc = _storeFactory().Snapshot();
            if (!string.IsNullOrWhiteSpace(classId) && doc.Classes.Any(c => c.Id == classId))
                return new ContextCondition(ContextKind.ForegroundApplicationClass, null, classId);
            var fallback = doc.Classes.FirstOrDefault();
            return fallback != null
                ? new ContextCondition(ContextKind.ForegroundApplicationClass, null, fallback.Id)
                : new ContextCondition(ContextKind.Global);
        }

        return new ContextCondition(ContextKind.Global);
    }

    private BlockSpec ResolveBlockSpec(JsonElement payload)
    {
        if (payload.TryGetProperty("specIndex", out var idxEl) && idxEl.ValueKind == JsonValueKind.Number)
        {
            int idx = idxEl.GetInt32();
            if (idx >= 0 && idx < MacroBlockCatalog.All.Length)
                return MacroBlockCatalog.All[idx];
        }
        string? command = GetString(payload, "command");
        string? kindStr = GetString(payload, "kind");
        BlockSpec? found = null;
        if (!string.IsNullOrEmpty(command))
            found = MacroBlockCatalog.All.FirstOrDefault(b => string.Equals(b.Command, command, StringComparison.Ordinal));
        if (found == null && !string.IsNullOrEmpty(kindStr) && Enum.TryParse<WindowsStepKind>(kindStr, out var kind))
            found = MacroBlockCatalog.All.FirstOrDefault(b => b.Kind == kind);
        return found ?? throw new InvalidOperationException("Block type to add was not found.");
    }

    private int ResolveInsertion(JsonElement payload)
    {
        if (payload.TryGetProperty("insertion", out var insEl) && insEl.ValueKind == JsonValueKind.Number)
            return Math.Clamp(insEl.GetInt32(), 0, _draft.Steps.Count);
        return _draft.SelectedIndex >= 0 ? Math.Clamp(_draft.SelectedIndex + 1, 0, _draft.Steps.Count) : _draft.Steps.Count;
    }
}
