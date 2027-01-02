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
    private object BuildListSnapshot()
    {
        var service = _serviceFactory();
        var store = _storeFactory();
        try { store.Synchronize(AyarlarYoneticisi.KopyaAl(), service.AutomationDefinitions); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "macro-list.sync-failed", "Could not sync profile macro list.", error: ex);
        }
        var doc = store.Snapshot();

        var bindingCounts = doc.Bindings
            .GroupBy(b => b.MacroId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var profileMacroMap = doc.Macros.ToDictionary(
            m => (m.Kind, m.StoreId),
            m => m.Id);

        var macros = service.AutomationDefinitions.Select(def =>
        {
            var win = service.FindDefinition(def.Id);
            var kind = MacroKindMapping.KindOf(def.Target.Technology);
            int bindings = 0;
            if (profileMacroMap.TryGetValue((kind, def.Id), out var pmId) && bindingCounts.TryGetValue(pmId, out var c))
                bindings = c;

            var appNames = new List<string>();
            void AddApp(string? rawPath)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) return;
                string name = Path.GetFileNameWithoutExtension(rawPath.Trim().Trim('"'));
                if (string.IsNullOrWhiteSpace(name)) return;
                if (!appNames.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                    appNames.Add(name);
            }

            AddApp(win?.Target?.HostedContent?.ExecutablePath
                ?? win?.Target?.ExecutablePath
                ?? def.Target.Windows?.ExecutablePath
                ?? def.Target.Electron?.Process.ExecutablePath);

            void ScanStepText(WindowsStepKind sKind, string? text)
            {
                if (sKind == WindowsStepKind.SystemCommand && !string.IsNullOrWhiteSpace(text) && text.TrimStart().StartsWith('{'))
                {
                    try
                    {
                        using var sdoc = JsonDocument.Parse(text);
                        if (sdoc.RootElement.TryGetProperty("Parameters", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in paramsEl.EnumerateObject())
                            {
                                if (prop.Value.ValueKind == JsonValueKind.String)
                                {
                                    string? val = prop.Value.GetString();
                                    if (!string.IsNullOrWhiteSpace(val) && val.Trim().Trim('"').EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                        AddApp(val);
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("bridge", "macro-list.step-scan", "Could not scan step parameter JSON.", error: ex);
                    }
                }
            }

            if (win?.Steps != null)
            {
                foreach (var st in win.Steps) ScanStepText(st.Kind, st.Text);
            }
            else
            {
                foreach (var st in def.Steps) ScanStepText(st.Kind, st.Text);
            }

            string appName = appNames.Count > 0
                ? string.Join(", ", appNames)
                : TechnologyLabel(def.Target.Technology);
            string targetTitle = win?.Target?.Title
                ?? def.Target.Windows?.Title
                ?? def.Target.Electron?.Page.Origin
                ?? "";

            bool isBuiltIn = WindowsMacroService.IsBuiltInProtected(def.Id);
            return new
            {
                id = def.Id,
                name = def.Name,
                technology = def.Target.Technology.ToString(),
                technologyLabel = TechnologyLabel(def.Target.Technology),
                editableInBlockEditor = !isBuiltIn && (win != null || def.Target.Technology == AutomationTechnology.System),
                isBuiltIn,
                stepCount = win?.Steps.Count ?? def.Steps.Count,
                ready = win?.IsReady ?? (def.Steps.Count > 0),
                targetApp = appName,
                targetTitle,
                bringToFront = win?.BringToFrontBeforeRun ?? false,
                bindingCount = bindings
            };
        }).OrderByDescending(m => m.isBuiltIn).ToArray();

        return new
        {
            macros,
            isBusy = service.IsBusy,
            loadError = service.LoadError
        };
    }

    private object BuildCatalogDto()
    {
        var service = _serviceFactory();
        IReadOnlyList<string> devices;
        try { devices = RealAudioControl.Instance.OutputDevices(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("bridge", "macro-catalog.audio-devices", "Could not read audio output devices.", error: ex);
            devices = Array.Empty<string>();
        }

        var blocks = MacroBlockCatalog.All
            .Select((spec, index) => (spec, index))
            .Where(x => OfficeComProvider.IsCommandAvailable(x.spec.Command))
            .Select(x =>
            {
                var spec = x.spec;
                var index = x.index;
                var info = spec.Kind == WindowsStepKind.SystemCommand && !string.IsNullOrEmpty(spec.Command)
                    ? SystemCommandRegistry.Find(spec.Command)
                    : null;
                return new
                {
                    index,
                    category = spec.Category,
                    icon = spec.Icon,
                    title = spec.Title,
                    description = !string.IsNullOrWhiteSpace(info?.Description) ? info.Description : DescribeStepKind(spec.Kind, spec.Command),
                    kind = spec.Kind.ToString(),
                    command = spec.Command,
                    requiresTarget = MacroBlockCatalog.SpecRequiresTarget(spec),
                    requiresSelectedStep = spec.Kind is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText or WindowsStepKind.ContextMenu,
                    requiresPicker = WindowsVisual.Kind(spec.Kind) || spec.Kind is WindowsStepKind.Unsupported or WindowsStepKind.WaitForNewWindow,
                    @params = (info?.Params ?? Array.Empty<SystemCommandParam>()).Select(p => new
                    {
                        name = p.Name,
                        title = p.Title,
                        kind = p.Kind,
                        required = p.Required,
                        choices = p.Choices ?? Array.Empty<string>(),
                        min = p.Min,
                        max = p.Max
                    }).ToArray()
                };
            }).ToArray();

        var conditionKinds = BlockParameterForm.ConditionKinds.Select((kind, i) => new
        {
            kind,
            title = BlockParameterForm.ConditionTitles[i],
            usesValue = BlockParameterForm.ConditionUsesValue(kind),
            usesArg = kind is not ("empty" or "notEmpty" or "elementVisible" or "elementEnabled")
        }).ToArray();

        var questions = MacroBlockQuestions.All.Select((q, i) => new
        {
            index = i,
            shortTitle = q.ShortTitle,
            title = q.Title,
            yes = q.Yes,
            no = q.No,
            help = q.Help
        }).ToArray();

        var examples = MacroBlockExamples.All.Select(e => new
        {
            id = e.Id,
            title = e.Title,
            description = e.Description,
            requiresTarget = e.RequiresTarget
        }).ToArray();

        var availableMacros = service.AutomationDefinitions
            .Select(m => new { id = m.Id, name = m.Name })
            .ToArray();

        var visibleCategories = new HashSet<string>(blocks.Select(b => b.category), StringComparer.Ordinal);
        return new
        {
            categories = MacroBlockCatalog.Categories.Where(visibleCategories.Contains).ToArray(),
            blocks,
            examples,
            questions,
            conditionKinds,
            availableMacros,
            audioDevices = devices
        };
    }

    private object BuildDraftDto(string? notice = null)
        => BuildDraftDtoFor(_draft, notice, isActiveEditorDraft: true);

    private object BuildDraftDtoFor(WindowsDraft draft, string? notice = null, bool isActiveEditorDraft = true)
    {
        var service = _serviceFactory();
        var prevLookup = MacroBlockCatalog.MacroNameLookup;
        MacroBlockCatalog.MacroNameLookup = id =>
            service.FindDefinition(id)?.Name
            ?? service.AutomationDefinitions.FirstOrDefault(m => m.Id == id)?.Name;

        try
        {
            var steps = new List<object>(draft.Steps.Count);
            int depth = 0;

            for (int i = 0; i < draft.Steps.Count; i++)
            {
                var step = draft.Steps[i];
                if (step.Kind is WindowsStepKind.Else or WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd)
                    depth = Math.Max(0, depth - 1);

                int stepDepth = depth;
                string? groupRole = step.Kind switch
                {
                    WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin => "begin",
                    WindowsStepKind.Else => "middle",
                    WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd => "end",
                    _ => null
                };

                var stepColor = MacroBlockCatalog.ColorFor(step);
                string accentHex = $"#{stepColor.R:X2}{stepColor.G:X2}{stepColor.B:X2}";
                string? commandId = null;
                IReadOnlyList<object> commandParams = Array.Empty<object>();
                Dictionary<string, string>? commandArgs = null;

                if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _))
                {
                    commandId = call.Id;
                    commandArgs = new Dictionary<string, string>(call.Args, StringComparer.Ordinal);
                    var cmdInfo = SystemCommandRegistry.Find(call.Id);
                    if (cmdInfo != null)
                    {
                        commandParams = cmdInfo.Params.Select(p => new
                        {
                            name = p.Name,
                            title = p.Title,
                            kind = p.Kind,
                            required = p.Required,
                            choices = p.Choices ?? Array.Empty<string>(),
                            min = p.Min,
                            max = p.Max
                        }).ToArray<object>();
                    }
                }

                object? conditionDto = null;
                if (step.Kind == WindowsStepKind.IfBegin)
                {
                    try
                    {
                        var c = MacroCondition.Parse(step.Text);
                        conditionDto = new { kind = c.kind, value = c.value, arg = c.arg, ignoreCase = c.ignoreCase };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("bridge", "draft.condition-parse", "Could not parse If block condition.", error: ex);
                    }
                }

                object? loopDto = null;
                if (step.Kind == WindowsStepKind.LoopBegin)
                {
                    try
                    {
                        var spec = MacroLoopSpec.Parse(step.Text);
                        loopDto = new { kind = spec.kind, count = spec.count, source = spec.source, value = spec.value, folder = spec.folder, pattern = spec.pattern };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("bridge", "draft.loop-parse", "Could not parse Loop block.", error: ex);
                    }
                }

                int? timeLimitSeconds = null;
                if (step.Kind == WindowsStepKind.TimeLimitBegin)
                {
                    try { timeLimitSeconds = MacroTimeLimitSpec.Parse(step.Text).seconds; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("bridge", "draft.timelimit-parse", "Could not parse time limit block.", error: ex);
                    }
                }

                double? delaySeconds = null;
                string? delayExpr = null;
                if (step.Kind == WindowsStepKind.Delay)
                {
                    if (int.TryParse(step.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                        delaySeconds = ms / 1000.0;
                    delayExpr = MacroDelay.ToEditableSecondsText(step.Text);
                }

                var availableValues = MacroFlow.AvailableAt(draft.Steps, i);
                bool canDelete = !WindowsDraft.GroupTail(step.Kind);
                bool canLocate = WindowsLocate.HasElement(step) && draft.Target != null && !step.Palette;
                bool canRepeat = StepRepetition.Error(step.Kind, step.Repeatable, 2, step.Text) == null;
                string[] availableKinds = step.AvailableActions
                    .Distinct()
                    .Select(k => k.ToString())
                    .ToArray();

                string stepDescription = step.Kind == WindowsStepKind.SystemCommand && !string.IsNullOrEmpty(commandId)
                    ? (!string.IsNullOrWhiteSpace(SystemCommandRegistry.Find(commandId)?.Description)
                        ? SystemCommandRegistry.Find(commandId)!.Description
                        : DescribeStepKind(step.Kind, commandId))
                    : step.Kind == WindowsStepKind.LoopBegin
                        ? DescribeLoopStep(step.Text)
                        : DescribeStepKind(step.Kind, commandId);
                string stepOutputHint = DescribeOutputHint(step.Kind, commandId);
                string[] extraOutputs = BuildExtraOutputs(step, commandId, commandArgs);

                steps.Add(new
                {
                    index = i,
                    kind = step.Kind.ToString(),
                    kindLabel = WindowsDraft.ActionLabel(step.Kind, step.Element.ControlType),
                    icon = MacroBlockCatalog.Icon(step),
                    title = MacroBlockCatalog.Text(step),
                    description = stepDescription,
                    outputHint = stepOutputHint,
                    extraOutputs,
                    parameterText = MacroBlockCatalog.ParameterText(step),
                    hasParameters = MacroBlockCatalog.HasParameters(step),
                    isMarker = MacroFlow.Marker(step.Kind),
                    palette = step.Palette,
                    depth = stepDepth,
                    groupRole,
                    accentHex,
                    output = step.Output ?? "",
                    repeat = Math.Max(1, step.Repeat),
                    canRepeat,
                    skip = step.Skip,
                    text = step.Text,
                    commandId,
                    commandArgs,
                    commandParams,
                    condition = conditionDto,
                    loop = loopDto,
                    timeLimitSeconds,
                    delaySeconds,
                    delayExpr,
                    isVisual = WindowsVisual.Kind(step.Kind),
                    relaxedVisual = step.Visual?.RelaxedVisual ?? false,
                    canDelete,
                    canLocate,
                    supportReason = step.SupportReason,
                    availableValues,
                    availableKinds,
                    ready = WindowsDraft.StepReady(step),
                    elementName = string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name,
                    elementControlType = step.Element.ControlType,
                    newWindowTitle = step.NewWindow?.Title,
                    method = step.Method.ToString(),
                    methodLabel = step.Method == WindowsActionMethod.Auto ? "Auto" : WindowsMethods.Name(step.Method),
                    calibration = step.Calibration.ToString(),
                    canApply = isActiveEditorDraft && CanStepApply(step),
                    canCycleMethod = isActiveEditorDraft && SupportsMethodLearning(step),
                    isApplying = isActiveEditorDraft && _applyingStepIndex == i,
                    trial = isActiveEditorDraft && _stepTrials.TryGetValue(i, out var tr)
                        ? new
                        {
                            ok = tr.Ok,
                            usedMethod = tr.UsedMethod.ToString(),
                            usedMethodLabel = tr.UsedMethodLabel,
                            triedCount = tr.TriedMethods.Count,
                            candidateCount = tr.CandidateMethods.Count,
                            canTryNext = tr.CandidateMethods.Count > 1,
                            canConfirm = tr.UsedMethod != WindowsActionMethod.Auto
                                && (step.Calibration != WindowsCalibrationState.Confirmed || step.Method != tr.UsedMethod),
                            message = tr.Message
                        }
                        : null
                });

                if (step.Kind is WindowsStepKind.IfBegin or WindowsStepKind.Else or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin)
                    depth++;
            }

            string? flowError = draft.Steps.Count > 0
                ? MacroFlow.Error(draft.Steps.Select(AutomationMapping.Step))
                : null;

            var settings = new[]
            {
                MacroBlockQuestions.Value(draft, 0),
                MacroBlockQuestions.Value(draft, 1),
                MacroBlockQuestions.Value(draft, 2),
                MacroBlockQuestions.Value(draft, 3),
                false
            };

            var sections = BlockParameterForm.SectionOptions(draft)
                .Select(s => new { value = s.Value, label = s.Label })
                .ToArray();

            var layoutOptions = BlockParameterForm.LayoutOptions(draft)
                .Select(s => new { value = s.Value, label = s.Label })
                .ToArray();

            var store = _storeFactory();
            var profileDoc = store.Snapshot();
            int bindingCount = isActiveEditorDraft
                ? profileDoc.Bindings.Count(b => profileDoc.Macros.Any(m => m.Id == b.MacroId && m.StoreId == draft.Id))
                : 0;
            object scopeDto = isActiveEditorDraft
                ? (object)new
                {
                    kind = _draftScope.Kind.ToString(),
                    application = _draftScope.Application == null
                        ? null
                        : new
                        {
                            kind = _draftScope.Application.Kind.ToString(),
                            value = _draftScope.Application.Value
                        },
                    classId = _draftScope.ClassId
                }
                : new
                {
                    kind = ContextKind.Global.ToString(),
                    application = (object?)null,
                    classId = (string?)null
                };
            var classDtos = profileDoc.Classes
                .Select(c => new { id = c.Id, name = c.Name })
                .ToArray();

            bool isNew = isActiveEditorDraft && MacroBlockQuestions.NeedsFirstSave(service, draft);
            bool pickerActive = false;
            string pickerMode = "element";
            if (isActiveEditorDraft)
            {
                lock (_pickerGate)
                {
                    pickerActive = _pickerActive;
                    pickerMode = _pickerMode;
                }
            }

            var warnings = isActiveEditorDraft
                ? WindowsMacroWarnings.Evaluate(draft)
                    .Select(w => new
                    {
                        id = w.Id,
                        severity = w.Severity,
                        stepIndex = w.StepIndex,
                        title = w.Title,
                        message = w.Message
                    })
                    .ToArray<object>()
                : Array.Empty<object>();

            string[] definedVariables = MacroFlow.AvailableAt(draft.Steps, draft.Steps.Count)
                .Where(v => !MacroValues.Builtins.Contains(v, StringComparer.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            return new
            {
                id = draft.Id,
                name = draft.Name,
                ready = draft.Ready,
                dirty = isActiveEditorDraft && (draft.Dirty || _dirtyAfterMutation || _draftScopeDirty),
                isNew,
                isSystemOnly = draft.IsSystemOnly,
                stale = isActiveEditorDraft && draft.Stale,
                stateText = draft.StateText,
                selectedIndex = draft.SelectedIndex,
                definedVariables,
                canRestorePrevious = isActiveEditorDraft && draft.CanRestorePrevious,
                canRevertToBaseline = isActiveEditorDraft && draft.CanRevertToBaseline,
                bringToFront = draft.BringToFrontBeforeRun,
                launchIfNotRunning = draft.LaunchIfNotRunning,
                launchArguments = draft.LaunchArguments,
                launchTimeoutMs = draft.LaunchTimeoutMs,
                windowScope = draft.WindowScope.ToString(),
                scope = scopeDto,
                classes = classDtos,
                bindingCount,
                settings,
                flowError,
                warnings,
                target = draft.Target == null ? null : new
                {
                    title = draft.Target.Title,
                    app = Path.GetFileName(draft.Target.HostedContent?.ExecutablePath ?? draft.Target.ExecutablePath),
                    executablePath = draft.Target.ExecutablePath,
                    className = draft.Target.ClassName
                },
                sections,
                layoutOptions,
                steps,
                pickerActive,
                pickerMode,
                pendingAmbiguousPick = isActiveEditorDraft && _pendingAmbiguousPick is { } amb
                    ? new { label = amb.Label, ordinal = amb.Ordinal, mode = amb.Mode }
                    : null,
                notice
            };
        }
        finally
        {
            MacroBlockCatalog.MacroNameLookup = prevLookup;
        }
    }

    private static string DescribeLoopStep(string rawText)
    {
        try
        {
            var spec = MacroLoopSpec.Parse(rawText);
            if (spec.kind == "repeat")
                return "Repeats the nested steps the specified number of times. Use {{sıra}} inside the loop for the index.";
            if (spec.source == "lines")
                return "Runs the nested steps for each line of a text variable. Current line is {{öğe}}, index is {{sıra}}.";
            return "Runs the nested steps for each matching file in a folder. File path is {{öğe}}, index is {{sıra}}.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DescribeStepKind(WindowsStepKind.LoopBegin, null);
        }
    }

    private static string DescribeStepKind(WindowsStepKind kind, string? commandId) => kind switch
    {
        WindowsStepKind.IfBegin => "Runs the nested steps when the condition is true; otherwise skips (or runs the 'Else' branch).",
        WindowsStepKind.Else => "Marks the start of alternative steps when the matching 'If' condition is false.",
        WindowsStepKind.EndIf => "Closes the matching 'If' condition block.",
        WindowsStepKind.LoopBegin => "Repeats the nested steps by count, lines of text, or files in a folder.",
        WindowsStepKind.LoopEnd => "Closes the matching loop block. {{öğe}} and {{sıra}} are no longer available after this step.",
        WindowsStepKind.TimeLimitBegin => "Stops the nested group with a timeout if it does not finish within the limit.",
        WindowsStepKind.TimeLimitEnd => "Closes the matching time limit group.",
        WindowsStepKind.Delay => "Pauses the macro for the given seconds (or a {{variable}} expression).",
        WindowsStepKind.TypeText => "Types text or a {{variable}} into the active field.",
        WindowsStepKind.SendShortcut => "Sends a keyboard shortcut to the target window (e.g. Ctrl+S, Ctrl+V, Enter).",
        WindowsStepKind.ReadSelection => "Reads the currently selected text in the target app into a variable.",
        WindowsStepKind.ReplaceSelection => "Replaces the selected text in the target app with new text or a {{variable}}.",
        WindowsStepKind.PointClick => "Clicks the saved screen position.",
        WindowsStepKind.PointDrag => "Drags from the saved start point to the end point.",
        WindowsStepKind.WaitForElement => "Waits until the selected app element appears.",
        WindowsStepKind.WaitForElementGone => "Waits until the selected app element disappears.",
        WindowsStepKind.WaitForText => "Waits until the expected text appears on the selected element.",
        WindowsStepKind.WaitForNewWindow => "Waits for a new window to open after the previous step.",
        WindowsStepKind.FocusWindow => "Brings the target window for subsequent steps to the front.",
        WindowsStepKind.ContextMenu => "Opens the right-click context menu on the target element.",
        WindowsStepKind.InvokeElement => "Invokes the selected app button or control.",
        WindowsStepKind.SetText => "Sets the text of the selected input box directly.",
        WindowsStepKind.AppendText => "Appends text to the end of the selected input box.",
        WindowsStepKind.ClearText => "Clears the selected input box.",
        WindowsStepKind.SetRangeValue => "Sets the selected slider or numeric control to a value.",
        WindowsStepKind.FocusElement => "Moves keyboard focus to the selected app element.",
        WindowsStepKind.Unsupported => "Used to capture a button, input, or menu from a target app with Ctrl + click.",
        _ => string.IsNullOrWhiteSpace(commandId) ? "" : "Runs a system or automation command."
    };

    private static readonly Dictionary<string, string> CommandOutputHints = new(StringComparer.Ordinal)
    {
        ["timer.remaining"] = "Minutes remaining ('yok' if no timer is running).",
        ["web.pageInfo"] = "Title of the active tab.",
        ["stopwatch"] = "Elapsed time (mm:ss).",
        ["macro.run"] = "Sub-macro outcome: 'tamam', 'durdu', or 'başarısız'.",
        ["file.newest"] = "Full path of the resulting file.",
        ["file.copy"] = "Full path of the resulting file.",
        ["file.move"] = "Full path of the resulting file.",
        ["file.rename"] = "Full path of the resulting file.",
        ["folder.create"] = "Full path of the created folder.",
        ["file.readText"] = "Text read from the source.",
        ["screen.readText"] = "Text read from the source.",
        ["screen.pickRegionOcr"] = "Text read from the source.",
        ["clipboard.read"] = "Text read from the source.",
        ["file.info"] = "Requested file property (exists, size MB, name, extension, or parent folder).",
        ["screenshot.save"] = "Full path of the saved PNG screenshot.",
        ["math.eval"] = "Calculated numeric result.",
        ["text.template"] = "Generated or modified text.",
        ["text.clean"] = "Generated or modified text.",
        ["text.replace"] = "Generated or modified text.",
        ["text.toTable"] = "Tab-separated table text ready to paste into Excel.",
        ["text.parse"] = "Number, duration (seconds), or extracted text fragment.",
        ["time.format"] = "Formatted date/time string.",
        ["ask.text"] = "Value entered or selected by the user.",
        ["ask.choice"] = "Value entered or selected by the user.",
        ["script.powershell"] = "Standard output produced by the PowerShell script.",
        ["image.click"] = "'evet' if the image was found and clicked, otherwise 'hayır'."
    };

    private static string DescribeOutputHint(WindowsStepKind kind, string? commandId)
    {
        if (kind == WindowsStepKind.LoopBegin) return "Current file path or text line in each iteration.";
        if (kind == WindowsStepKind.ReadSelection) return "Text read from the current selection.";
        return commandId != null && CommandOutputHints.TryGetValue(commandId, out string? hint) ? hint : "";
    }

    private static string[] BuildExtraOutputs(WindowsMacroStep step, string? commandId, Dictionary<string, string>? commandArgs)
    {
        if (step.Kind == WindowsStepKind.LoopBegin)
            return new[] { "sıra" };
        if (string.IsNullOrWhiteSpace(step.Output))
            return Array.Empty<string>();
        if (commandId == "web.pageInfo")
            return new[] { MacroBlock4B.AddressName(step.Output) };
        if (commandId == "stopwatch")
        {
            string action = commandArgs?.GetValueOrDefault("action", "") ?? "";
            if (action is "oku" or "durdur")
                return new[] { step.Output + "_sn" };
        }
        return Array.Empty<string>();
    }
}
