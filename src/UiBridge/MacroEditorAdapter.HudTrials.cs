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
    private void SyncPickerHud(string? status = null, bool isError = false)
    {
        if (status != null)
        {
            _pickerStatusText = status;
            _pickerStatusError = isError;
        }
        if (!PickerMiniHudForm.IsActive) return;
        PickerMiniHudForm.UpdateActive(BuildPickerHudState(_pickerStatusText, _pickerStatusError), BuildPickerHudActions());
    }

    private PickerHudState BuildPickerHudState(string? status, bool isError)
    {
        var service = _serviceFactory();
        var prevLookup = MacroBlockCatalog.MacroNameLookup;
        MacroBlockCatalog.MacroNameLookup = id =>
            service.FindDefinition(id)?.Name
            ?? service.AutomationDefinitions.FirstOrDefault(m => m.Id == id)?.Name;
        try
        {
            var steps = new PickerHudStep[_draft.Steps.Count];
            for (int i = 0; i < _draft.Steps.Count; i++)
            {
                var step = _draft.Steps[i];
                string elName = string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name;
                if (string.IsNullOrWhiteSpace(elName))
                    elName = MacroBlockCatalog.Text(step);

                _stepTrials.TryGetValue(i, out var tr);
                bool methodConfirmed = step.Calibration == WindowsCalibrationState.Confirmed && step.Method != WindowsActionMethod.Auto;
                string methodLabel = step.Method == WindowsActionMethod.Auto ? "" : WindowsMethods.Name(step.Method);
                bool canConfirm = tr != null
                    && tr.UsedMethod != WindowsActionMethod.Auto
                    && (!methodConfirmed || step.Method != tr.UsedMethod);
                bool canTryNext = tr != null && tr.CandidateMethods.Count > 1;

                steps[i] = new PickerHudStep(
                    Index: i,
                    Title: MacroBlockCatalog.Text(step),
                    ActionLabel: WindowsDraft.ActionLabel(step.Kind, step.Element.ControlType),
                    ElementName: elName,
                    ControlType: step.Element.ControlType,
                    SelectorSummary: BuildSelectorSummary(step),
                    WindowTitle: step.NewWindow?.Title ?? _draft.Target?.Title ?? "",
                    CanDelete: !WindowsDraft.GroupTail(step.Kind),
                    CanApply: CanStepApply(step),
                    LastApplyOk: tr?.Ok,
                    IsApplying: _applyingStepIndex == i,
                    MethodLabel: methodLabel,
                    IsMethodConfirmed: methodConfirmed,
                    TrialMethodLabel: tr != null && tr.UsedMethod != WindowsActionMethod.Auto ? tr.UsedMethodLabel : null,
                    CanTryNextMethod: canTryNext,
                    CanConfirmMethod: canConfirm);
            }

            string? targetSummary = null;
            if (_guideCalcPickActive)
            {
                bool isTr = string.Equals(AyarlarYoneticisi.AktifAyarlar.dil, "tr", StringComparison.OrdinalIgnoreCase);
                targetSummary = isTr
                    ? "Rehber: Sırayla Ctrl+Tıkla → 5 | + | 9 | = · Bitince Esc"
                    : "Guide: Ctrl+Click in order → 5 | + | 9 | = · Press Esc when done";
            }

            string hudTitle = _pickerMode switch
            {
                "newWindow" => "Target Mode (New Window)",
                "rebind" => "Target Mode (Change App)",
                "visual" => "Target Mode (Screen Region)",
                _ => "Target Mode (Ctrl + Click)"
            };

            int selIdx = _draft.SelectedIndex >= 0 && _draft.SelectedIndex < steps.Length
                ? _draft.SelectedIndex
                : steps.Length - 1;

            PickerHudAmbiguous? amb = _pendingAmbiguousPick is { } p
                ? new PickerHudAmbiguous(p.Label, p.Ordinal)
                : null;

            return new PickerHudState(
                hudTitle,
                targetSummary,
                steps,
                selIdx,
                status,
                isError,
                amb,
                _picker?.LatchedPick ?? false,
                _pendingCapturedTemplateId,
                _pendingCapturedTemplateName,
                IsBusy: _isPickingElement || _applyingStepIndex != null);
        }
        finally
        {
            MacroBlockCatalog.MacroNameLookup = prevLookup;
        }
    }

    private PickerHudActions BuildPickerHudActions()
    {
        return new PickerHudActions(
            OnSelectStep: idx => RunOnUiThread(() =>
            {
                if (idx < 0 || idx >= _draft.Steps.Count) return;
                _draft.Select(idx);
                SyncPickerHud();
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(), source = "hud" });
            }),
            OnDeleteStep: idx => RunOnUiThread(() =>
            {
                if (idx < 0 || idx >= _draft.Steps.Count) return;
                if (WindowsDraft.GroupTail(_draft.Steps[idx].Kind)) return;
                _pickTracker.RecordDelete(_draft.Steps[idx].Element);
                _draft.RemoveBlock(idx);
                _pickerInsertion = Math.Clamp(_pickerInsertion, 0, _draft.Steps.Count);
                _dirtyAfterMutation = true;
                _stepTrials.Clear();
                const string msg = "Step deleted from HUD.";
                SyncPickerHud(msg);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            }),
            OnApplyStep: idx => _ = ApplyStepFromHudAsync(idx),
            OnTryNextMethod: idx => _ = ExecuteStepTrialAsync(idx, cycleNext: true),
            OnConfirmMethod: idx => _ = ConfirmMethodFromHudAsync(idx),
            OnAddQuickBlock: (kind, value, andApply) => AddQuickBlockFromHud(kind, value, andApply),
            OnInputFocusChanged: focused => RunOnUiThread(() => _picker?.SetPaused(focused)),
            OnConfirmAmbiguous: () => RunOnUiThread(() =>
            {
                if (_pendingAmbiguousPick is not { } pending) return;
                _pendingAmbiguousPick = null;
                string msg = RecordElementWithMode(pending.Target, pending.Candidate, pending.Mode, pending.Insertion);
                _dirtyAfterMutation = true;
                SyncPickerHud(msg);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            }),
            OnDiscardAmbiguous: () => RunOnUiThread(() =>
            {
                _pendingAmbiguousPick = null;
                const string msg = "Ambiguous element was not added.";
                SyncPickerHud(msg);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            }),
            OnFinish: () => RunOnUiThread(() =>
            {
                CancelPickerInternal();
                const string msg = "Element selection finished.";
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            }),
            OnTogglePickLatch: () => RunOnUiThread(() =>
            {
                if (_picker is { IsArmed: true })
                {
                    _picker.SetLatchedPick(!_picker.LatchedPick);
                    SyncPickerHud();
                }
            }),
            OnCaptureScreenArea: () => _ = CaptureScreenAreaFromHudAsync(),
            OnCommitCapturedAreaAction: (tplId, actionKind) => _ = CommitCapturedAreaActionFromHudAsync(tplId, actionKind),
            OnDismissCapturedArea: () => RunOnUiThread(() =>
            {
                ClearPendingCapturedArea();
                SyncPickerHud("Selected screen region closed without adding a step.");
            }),
            OnCaptureSliderTrack: () => _ = CaptureSliderTrackFromHudAsync());
    }

    private static string BuildSelectorSummary(WindowsMacroStep step)
    {
        var sel = step.Element;
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(sel.AutomationId))
            parts.Add("Id=" + sel.AutomationId);
        if (!string.IsNullOrWhiteSpace(sel.Name))
            parts.Add("Name=\"" + sel.Name + "\"");
        if (!string.IsNullOrWhiteSpace(sel.ClassName))
            parts.Add("Class=" + sel.ClassName);
        if (sel.SiblingOrdinal is { } ord && ord > 0)
            parts.Add($"Index=#{ord}");
        if (parts.Count == 0)
        {
            string param = MacroBlockCatalog.ParameterText(step);
            if (!string.IsNullOrWhiteSpace(param))
                parts.Add(param);
        }
        return string.Join(" · ", parts);
    }

    private static bool CanStepApply(WindowsMacroStep step)
        => !MacroFlow.Marker(step.Kind)
            && step.Kind != WindowsStepKind.Unsupported
            && step.Kind != WindowsStepKind.WaitForNewWindow
            && WindowsDraft.StepReady(step)
            && (step.Kind != WindowsStepKind.TypeText || !string.IsNullOrEmpty(step.Text));

    private void AddQuickBlockFromHud(string kindName, string value, bool andApply)
    {
        RunOnUiThread(() =>
        {
            WindowsStepKind stepKind;
            BlockSpec? spec;
            bool isScrollCommand = string.Equals(kindName, "input.scroll", StringComparison.Ordinal);

            if (isScrollCommand)
            {
                stepKind = WindowsStepKind.SystemCommand;
                spec = MacroBlockCatalog.All.FirstOrDefault(b => b.Kind == WindowsStepKind.SystemCommand && b.Command == "input.scroll");
            }
            else
            {
                if (!Enum.TryParse<WindowsStepKind>(kindName, out stepKind))
                {
                    SyncPickerHud("Unknown quick block type.", isError: true);
                    return;
                }

                if (stepKind == WindowsStepKind.TypeText && string.IsNullOrEmpty(value))
                {
                    SyncPickerHud("Enter the text to type first.", isError: true);
                    return;
                }

                if (stepKind == WindowsStepKind.SendShortcut)
                {
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        SyncPickerHud("Shortcut cannot be empty (e.g. Ctrl+L).", isError: true);
                        return;
                    }
                    if (!TargetShortcut.TryParse(value, out _, out var shortcutError))
                    {
                        SyncPickerHud(shortcutError, isError: true);
                        return;
                    }
                }

                spec = MacroBlockCatalog.All.FirstOrDefault(b => b.Kind == stepKind && string.IsNullOrEmpty(b.Command));
            }

            if (spec == null)
            {
                SyncPickerHud("This step was not found in the block catalog.", isError: true);
                return;
            }

            try
            {
                int insertion = _draft.SelectedIndex >= 0 && _draft.SelectedIndex < _draft.Steps.Count
                    ? _draft.SelectedIndex + 1
                    : Math.Clamp(_pickerInsertion, 0, _draft.Steps.Count);

                var step = MacroBlockCatalog.Create(_draft, spec);
                if (isScrollCommand)
                {
                    string dir = string.IsNullOrWhiteSpace(value) ? "Aşağı" : value.Trim();
                    step = step with
                    {
                        Text = new SystemCommandCall("input.scroll", new Dictionary<string, string>
                        {
                            ["direction"] = dir,
                            ["amount"] = "5",
                            ["delayMs"] = "80"
                        }).ToJson()
                    };
                }
                else if (stepKind is WindowsStepKind.TypeText or WindowsStepKind.SendShortcut or WindowsStepKind.Delay)
                {
                    step = step with { Text = value };
                }

                _draft.InsertPalette(step, insertion);
                _pickerInsertion = insertion + 1;
                EnsureAutoBringToFront();
                _dirtyAfterMutation = true;
                _stepTrials.Clear();

                string msg = $"Quick block added: {MacroBlockCatalog.Text(step)}.";
                SyncPickerHud(msg);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });

                if (andApply)
                    _ = ApplyStepFromHudAsync(insertion);
            }
            catch (Exception ex)
            {
                SyncPickerHud(ex.Message, isError: true);
            }
        });
    }

    private bool SupportsMethodLearning(WindowsMacroStep step)
        => _draft.Target != null
            && !step.Palette
            && !WindowsVisual.Kind(step.Kind)
            && step.Kind is WindowsStepKind.InvokeElement
                or WindowsStepKind.Expand
                or WindowsStepKind.SelectItem
                or WindowsStepKind.SetText
                or WindowsStepKind.AppendText
                or WindowsStepKind.ClearText;

    private static IReadOnlyList<WindowsActionMethod> OrderCandidateMethods(
        WindowsStepKind kind,
        IReadOnlyList<WindowsActionMethod>? inspected)
    {
        if (kind is WindowsStepKind.SetText or WindowsStepKind.AppendText or WindowsStepKind.ClearText)
        {
            var writeOrder = new[] { WindowsActionMethod.NativeText, WindowsActionMethod.Value };
            if (inspected is { Count: > 0 })
            {
                var filtered = writeOrder.Where(m => inspected.Contains(m)).ToList();
                return filtered.Count > 0 ? filtered : new[] { WindowsActionMethod.Value };
            }
            return new[] { WindowsActionMethod.Value };
        }

        if (kind is WindowsStepKind.InvokeElement or WindowsStepKind.Expand or WindowsStepKind.SelectItem)
        {
            bool hasNativeButton = inspected?.Contains(WindowsActionMethod.NativeButtonClick) == true;
            var baseOrder = WindowsMethods.OptimalInvokeOrder(hasNativeButton, includeExtended: true);
            if (inspected is { Count: > 0 })
            {
                var result = new List<WindowsActionMethod>(baseOrder.Count + 2);
                foreach (var m in baseOrder)
                {
                    if (inspected.Contains(m) && !result.Contains(m))
                        result.Add(m);
                }
                foreach (var m in inspected)
                {
                    if (m != WindowsActionMethod.Auto && !result.Contains(m) && WindowsMethods.Compatible(WindowsStepKind.InvokeElement, m))
                        result.Add(m);
                }
                if (!result.Contains(WindowsActionMethod.ElementCenterClick))
                    result.Add(WindowsActionMethod.ElementCenterClick);
                return result;
            }
            return new[]
            {
                WindowsActionMethod.Invoke,
                WindowsActionMethod.Expand,
                WindowsActionMethod.Select,
                WindowsActionMethod.LegacyDefault,
                WindowsActionMethod.ElementCenterClick
            };
        }

        return Array.Empty<WindowsActionMethod>();
    }

    private Task ApplyStepFromHudAsync(int stepIndex) => ExecuteStepTrialAsync(stepIndex, cycleNext: false);

    private async Task ConfirmMethodFromHudAsync(int stepIndex)
    {
        try
        {
            string msg = await ConfirmStepMethodAsync(stepIndex);
            RunOnUiThread(() =>
            {
                SyncPickerHud(msg, isError: false);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => SyncPickerHud(ex.Message, isError: true));
        }
    }

    private async Task<StepTrialState?> ExecuteStepTrialAsync(int stepIndex, bool cycleNext)
    {
        if (_applyingStepIndex != null) return null;
        if (stepIndex < 0 || stepIndex >= _draft.Steps.Count) return null;

        var step = _draft.Steps[stepIndex];
        if (!CanStepApply(step))
        {
            RunOnUiThread(() => SyncPickerHud("This step cannot be tested alone (missing setting or flow marker).", isError: true));
            return null;
        }

        _applyingStepIndex = stepIndex;
        _draft.Select(stepIndex);
        RunOnUiThread(() =>
        {
            _picker?.SetPaused(true);
            SyncPickerHud(cycleNext ? $"Trying next method for step {stepIndex + 1}..." : $"Running step {stepIndex + 1}...");
        });

        var sw = Stopwatch.StartNew();
        bool ok = false;
        string msg = "";
        var actualMethod = WindowsActionMethod.Auto;
        var candidates = Array.Empty<WindowsActionMethod>() as IReadOnlyList<WindowsActionMethod>;
        var tried = new List<WindowsActionMethod>();

        try
        {
            var service = _serviceFactory();
            string draftName = string.IsNullOrWhiteSpace(_draft.Name) ? "Single step" : _draft.Name.Trim();

            if (_draft.Target == null)
            {
                var sysStep = AutomationMapping.Step(step) with
                {
                    Element = null,
                    TimeoutMs = Math.Clamp(step.TimeoutMs, 100, 30000),
                    Palette = true,
                    Repeat = Math.Max(1, step.Repeat),
                    Skip = false,
                    AvailableActions = new[] { step.Kind }
                };
                var singleSys = new AutomationMacroDefinition
                {
                    Id = _draft.Id,
                    Name = draftName,
                    ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                    BringToFrontBeforeRun = false,
                    WindowScope = WindowsWindowScope.OnlyListed,
                    Target = new AutomationTarget(AutomationTechnology.System),
                    Steps = new List<AutomationStep> { sysStep }
                };
                var sysRes = await service.RunInteractiveAsync(singleSys, CancellationToken.None);
                ok = sysRes.Status is AutomationStatus.Verified or AutomationStatus.Dispatched;
                msg = ok
                    ? $"✓ Step {stepIndex + 1} applied ({sw.ElapsedMilliseconds} ms)"
                    : $"⚠ Step {stepIndex + 1}: {sysRes.Message}";
            }
            else
            {
                var fullDef = _draft.Definition();
                var effectiveTarget = WindowsLocate.HasElement(step)
                    ? WindowsLocate.Target(fullDef, stepIndex)
                    : (WindowsCalibration.Section(fullDef, stepIndex)?.NewWindow ?? fullDef.Target);
                if (SupportsMethodLearning(step))
                {
                    IReadOnlyList<WindowsActionMethod>? inspected = null;
                    try
                    {
                        using var inspectCts = new CancellationTokenSource(3500);
                        var liveInfo = await service.InspectStepAsync(effectiveTarget, step, inspectCts.Token);
                        inspected = liveInfo.Methods;
                    }
                    catch
                    {
                        // Fall back to default candidate order if live discovery times out.
                    }
                    candidates = OrderCandidateMethods(step.Kind, inspected);
                }

                var chosenMethod = step.Method;
                if (candidates.Count > 0)
                {
                    if (!cycleNext)
                    {
                        chosenMethod = step.Method != WindowsActionMethod.Auto && candidates.Contains(step.Method)
                            ? step.Method
                            : candidates[0];
                    }
                    else
                    {
                        if (_stepTrials.TryGetValue(stepIndex, out var prevTrial))
                            tried.AddRange(prevTrial.TriedMethods);

                        int nextIdx = -1;
                        for (int c = 0; c < candidates.Count; c++)
                        {
                            if (!tried.Contains(candidates[c]))
                            {
                                nextIdx = c;
                                break;
                            }
                        }

                        if (nextIdx >= 0)
                        {
                            chosenMethod = candidates[nextIdx];
                        }
                        else
                        {
                            tried.Clear();
                            chosenMethod = candidates[0];
                        }
                    }
                }

                WindowsStepKind attemptKind = step.Kind;
                if (step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.Expand or WindowsStepKind.SelectItem
                    && chosenMethod != WindowsActionMethod.Auto)
                {
                    attemptKind = chosenMethod switch
                    {
                        WindowsActionMethod.Expand => WindowsStepKind.Expand,
                        WindowsActionMethod.Select => WindowsStepKind.SelectItem,
                        _ => WindowsStepKind.InvokeElement
                    };
                }

                var tempActions = step.AvailableActions.Count > 0 && !step.AvailableActions.Contains(attemptKind)
                    ? step.AvailableActions.Append(attemptKind).ToList()
                    : step.AvailableActions.ToList();

                var trialStep = step with
                {
                    Kind = attemptKind,
                    Method = chosenMethod,
                    Calibration = chosenMethod != WindowsActionMethod.Auto ? WindowsCalibrationState.Confirmed : step.Calibration,
                    AvailableActions = tempActions,
                    Skip = false,
                    WindowBinding = null
                };

                bool needsFg = _draft.BringToFrontBeforeRun || MacroBlockQuestions.NeedsForeground(trialStep);
                IntPtr fg = Win32SharedNative.GetForegroundWindow();
                bool alreadyFg = fg != IntPtr.Zero && WindowsWindowResolver.Resolve(fg) == (IntPtr)effectiveTarget.Handle;
                bool bringToFront = needsFg && !WindowsLocate.MenuScoped(trialStep.Element) && !alreadyFg;
                var singleWin = new WindowsMacroDefinition
                {
                    Id = _draft.Id,
                    Name = draftName,
                    ExecutionPolicy = needsFg ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden,
                    BringToFrontBeforeRun = bringToFront,
                    WindowScope = _draft.WindowScope,
                    ExtraWindows = _draft.ExtraWindows.ToList(),
                    SuppressWindowRescue = _draft.SuppressWindowRescue,
                    Target = effectiveTarget,
                    Steps = new List<WindowsMacroStep> { trialStep }
                };

                var winRes = await service.RunInteractiveAsync(singleWin, CancellationToken.None);
                ok = winRes.Status is WindowsRunStatus.Verified or WindowsRunStatus.Dispatched;
                var rep = winRes.Steps.FirstOrDefault();
                actualMethod = rep != null && rep.Method != WindowsActionMethod.Auto ? rep.Method : chosenMethod;

                if (chosenMethod != WindowsActionMethod.Auto && !tried.Contains(chosenMethod))
                    tried.Add(chosenMethod);
                if (actualMethod != WindowsActionMethod.Auto && !tried.Contains(actualMethod))
                    tried.Add(actualMethod);

                string methodTag = actualMethod != WindowsActionMethod.Auto ? $" [{WindowsMethods.Name(actualMethod)}]" : "";
                msg = ok
                    ? $"✓ Step {stepIndex + 1} tested{methodTag} ({sw.ElapsedMilliseconds} ms)"
                    : $"⚠ Step {stepIndex + 1}{methodTag}: {winRes.Message}";
            }
        }
        catch (Exception ex)
        {
            ok = false;
            msg = $"⚠ Step {stepIndex + 1}: {ex.Message}";
        }
        finally
        {
            _applyingStepIndex = null;
        }

        string actualLabel = actualMethod == WindowsActionMethod.Auto ? "" : WindowsMethods.Name(actualMethod);
        var state = new StepTrialState(ok, actualMethod, actualLabel, tried.ToArray(), candidates, msg);
        _stepTrials[stepIndex] = state;
        _pickerStatusText = msg;
        _pickerStatusError = !ok;

        RunOnUiThread(() =>
        {
            if (_pickerActive)
                _picker?.SetPaused(false);
            SyncPickerHud(msg, isError: !ok);
            _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "trial", notice = msg });
        });

        return state;
    }

    private async Task<string> ConfirmStepMethodAsync(int stepIndex, WindowsActionMethod? explicitMethod = null)
    {
        if (stepIndex < 0 || stepIndex >= _draft.Steps.Count)
            throw new InvalidOperationException("Step not found.");

        var step = _draft.Steps[stepIndex];
        var method = explicitMethod ?? (_stepTrials.TryGetValue(stepIndex, out var tr) ? tr.UsedMethod : step.Method);
        if (method == WindowsActionMethod.Auto)
            throw new InvalidOperationException("No concrete method has been tested yet to pin.");

        WindowsStepKind nextKind = step.Kind is WindowsStepKind.InvokeElement or WindowsStepKind.Expand or WindowsStepKind.SelectItem
            ? method switch
            {
                WindowsActionMethod.Expand => WindowsStepKind.Expand,
                WindowsActionMethod.Select => WindowsStepKind.SelectItem,
                _ => WindowsStepKind.InvokeElement
            }
            : step.Kind;

        var nextActions = step.AvailableActions.Count > 0 && !step.AvailableActions.Contains(nextKind)
            ? step.AvailableActions.Append(nextKind).ToList()
            : step.AvailableActions.ToList();

        _draft.Select(stepIndex);
        _draft.UpdateSelected(step with
        {
            Kind = nextKind,
            Method = method,
            Calibration = WindowsCalibrationState.Confirmed,
            AvailableActions = nextActions
        });

        string methodLabel = WindowsMethods.Name(method);
        bool pickerOpen;
        lock (_pickerGate)
            pickerOpen = _pickerActive;

        var service = _serviceFactory();
        string notice;
        if (!MacroBlockQuestions.NeedsFirstSave(service, _draft) && _draft.Ready && !pickerOpen && _draft.EditBase != null)
        {
            var saved = await service.SaveEditedAsync(_draft.Definition(), _draft.EditBase, CancellationToken.None);
            _draft.AcceptSaved(saved);
            _dirtyAfterMutation = false;
            _emitEvent("macro.saved", new { id = saved.Id, name = saved.Name });
            notice = $"✓ '{methodLabel}' method confirmed and saved to the macro.";
        }
        else
        {
            _dirtyAfterMutation = true;
            notice = $"✓ '{methodLabel}' method pinned to this step (saved with the macro).";
        }

        if (_stepTrials.TryGetValue(stepIndex, out var prevTr))
        {
            _stepTrials[stepIndex] = prevTr with
            {
                UsedMethod = method,
                UsedMethodLabel = methodLabel,
                Message = notice
            };
        }
        _pickerStatusText = notice;
        _pickerStatusError = false;
        return notice;
    }

    private async Task CaptureScreenAreaFromHudAsync()
    {
        IntPtr hwnd = IntPtr.Zero;
        if (_draft.Target != null && IsWindow((IntPtr)_draft.Target.Handle))
        {
            hwnd = (IntPtr)_draft.Target.Handle;
        }
        else
        {
            IntPtr fg = Win32SharedNative.GetForegroundWindow();
            if (fg != IntPtr.Zero && IsWindow(fg))
            {
                GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid != 0 && fgPid != Environment.ProcessId)
                    hwnd = fg;
            }
        }

        if (hwnd == IntPtr.Zero)
        {
            RunOnUiThread(() => SyncPickerHud("A target app must be set first. Open the target app and Ctrl + Click its title bar or any element inside it.", isError: true));
            return;
        }

        RunOnUiThread(() =>
        {
            _picker?.SetPaused(true);
            PickerMiniHudForm.CurrentForm?.Hide();
        });

        FreezeCaptureResult? result = null;
        try
        {
            await Task.Delay(80);
            var tcs = new TaskCompletionSource<FreezeCaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
            RunOnUiThread(() =>
            {
                try
                {
                    var capture = ImageMacroEngine.Current.CaptureProvider;
                    tcs.SetResult(FreezeCaptureOverlayForm.CaptureAndSelect(capture, hwnd, null));
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            result = await tcs.Task;
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => SyncPickerHud("Could not select screen region: " + ex.Message, isError: true));
            return;
        }
        finally
        {
            RunOnUiThread(() =>
            {
                PickerMiniHudForm.CurrentForm?.Show();
                _picker?.SetPaused(false);
            });
        }

        if (result == null)
        {
            RunOnUiThread(() => SyncPickerHud("Screen region selection canceled."));
            return;
        }

        try
        {
            var saved = ImageMacroEngine.Current.GetStore().CreateFromCapture(
                result.Frame,
                result.LocalButtonRect,
                result.Name,
                censored: result.Censored,
                appHint: result.AppHint,
                recordedWindowState: result.WindowState);

            RunOnUiThread(() =>
            {
                _pendingCapturedTemplateId = saved.Id;
                _pendingCapturedTemplateName = saved.Name;
                _pendingCapturedFrame = result.Frame;
                _pendingCapturedRect = result.LocalButtonRect;
                SyncPickerHud($"\"{saved.Name}\" selected. Choose an action from the right panel.");
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => SyncPickerHud("Could not save screen region: " + ex.Message, isError: true));
        }
    }

    private async Task CommitCapturedAreaActionFromHudAsync(string templateId, string actionKind)
    {
        if (actionKind == "click")
        {
            CapturedFrame? frame = null;
            System.Drawing.Rectangle anchorRect = System.Drawing.Rectangle.Empty;
            string? tplName = null;
            RunOnUiThread(() =>
            {
                if (string.Equals(_pendingCapturedTemplateId, templateId, StringComparison.Ordinal))
                {
                    frame = _pendingCapturedFrame;
                    anchorRect = _pendingCapturedRect;
                    tplName = _pendingCapturedTemplateName;
                }
            });

            if (frame != null && anchorRect.Width >= 4 && anchorRect.Height >= 4)
            {
                RunOnUiThread(() =>
                {
                    _picker?.SetPaused(true);
                    PickerMiniHudForm.CurrentForm?.Hide();
                });

                System.Drawing.PointF? offset = null;
                try
                {
                    await Task.Delay(60);
                    var tcs = new TaskCompletionSource<System.Drawing.PointF?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    RunOnUiThread(() =>
                    {
                        try
                        {
                            tcs.SetResult(FreezeCaptureOverlayForm.PickClickPoint(frame, anchorRect, tplName));
                        }
                        catch (Exception ex)
                        {
                            tcs.SetException(ex);
                        }
                    });
                    offset = await tcs.Task;
                }
                catch (Exception ex)
                {
                    RunOnUiThread(() => SyncPickerHud("Could not pick click point: " + ex.Message, isError: true));
                    return;
                }
                finally
                {
                    RunOnUiThread(() =>
                    {
                        PickerMiniHudForm.CurrentForm?.Show();
                        _picker?.SetPaused(false);
                    });
                }

                if (!offset.HasValue)
                {
                    RunOnUiThread(() => SyncPickerHud("Click point selection canceled."));
                    return;
                }

                try
                {
                    ImageMacroEngine.Current.GetStore().UpdateClickOffset(templateId, offset.Value.X, offset.Value.Y);
                }
                catch (Exception ex)
                {
                    RunOnUiThread(() => SyncPickerHud("Could not save click point: " + ex.Message, isError: true));
                    return;
                }
            }
        }

        CommitCapturedAreaActionFromHud(templateId, actionKind);
    }

    private void CommitCapturedAreaActionFromHud(string templateId, string actionKind)
    {
        RunOnUiThread(() =>
        {
            string commandId;
            Dictionary<string, string> args;
            string? output = null;
            string actionSummary;

            switch (actionKind)
            {
                case "readText":
                    commandId = "screen.readText";
                    output = MacroFlow.NextOutput(_draft.Steps, "metin");
                    args = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["templateId"] = templateId,
                        ["anchorMode"] = MacroBlock6B.AnchorModeDirect,
                        ["profile"] = ScreenOcrReader.ProfileGeneral,
                        ["fallback"] = ""
                    };
                    actionSummary = "Read text";
                    break;
                case "click":
                    commandId = "image.click";
                    args = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["templateId"] = templateId,
                        ["button"] = "Sol",
                        ["timeoutMs"] = "5000",
                        ["ifNotFound"] = "hata ver",
                        ["recovery"] = "Sadece pencereyi büyüt"
                    };
                    actionSummary = "Click it";
                    break;
                case "wait":
                    commandId = "image.wait";
                    args = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["templateId"] = templateId,
                        ["mode"] = "Görünene kadar",
                        ["timeoutMs"] = "15000",
                        ["recovery"] = "Kapalı"
                    };
                    actionSummary = "Wait until visible";
                    break;
                default:
                    SyncPickerHud("Unknown screen region action.", isError: true);
                    return;
            }

            var spec = MacroBlockCatalog.All.FirstOrDefault(b => b.Kind == WindowsStepKind.SystemCommand && b.Command == commandId);
            if (spec == null)
            {
                SyncPickerHud("This step was not found in the block catalog.", isError: true);
                return;
            }

            try
            {
                int insertion = _draft.SelectedIndex >= 0 && _draft.SelectedIndex < _draft.Steps.Count
                    ? _draft.SelectedIndex + 1
                    : Math.Clamp(_pickerInsertion, 0, _draft.Steps.Count);

                var baseStep = MacroBlockCatalog.Create(_draft, spec);
                var step = baseStep with
                {
                    Text = new SystemCommandCall(commandId, args).ToJson(),
                    Output = output
                };

                _draft.InsertPalette(step, insertion);
                _pickerInsertion = insertion + 1;
                ClearPendingCapturedArea();
                EnsureAutoBringToFront();
                _dirtyAfterMutation = true;
                _stepTrials.Clear();

                string msg = $"Screen region step added: {actionSummary}.";
                SyncPickerHud(msg);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
            }
            catch (Exception ex)
            {
                SyncPickerHud(ex.Message, isError: true);
            }
        });
    }

    private async Task CaptureSliderTrackFromHudAsync()
    {
        IntPtr hwnd = IntPtr.Zero;
        if (_draft.Target != null && IsWindow((IntPtr)_draft.Target.Handle))
        {
            hwnd = (IntPtr)_draft.Target.Handle;
        }
        else
        {
            IntPtr fg = Win32SharedNative.GetForegroundWindow();
            if (fg != IntPtr.Zero && IsWindow(fg))
            {
                GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid != 0 && fgPid != Environment.ProcessId)
                    hwnd = fg;
            }
        }

        RunOnUiThread(() =>
        {
            _picker?.SetPaused(true);
            PickerMiniHudForm.CurrentForm?.Hide();
        });

        SliderTrackCaptureResult? result = null;
        try
        {
            await Task.Delay(80);
            var tcs = new TaskCompletionSource<SliderTrackCaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
            RunOnUiThread(() =>
            {
                try
                {
                    var capture = ImageMacroEngine.Current.CaptureProvider;
                    tcs.SetResult(FreezeCaptureOverlayForm.CaptureSliderTrack(capture, hwnd == IntPtr.Zero ? null : hwnd, "Slider"));
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            result = await tcs.Task;
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => SyncPickerHud("Could not capture slider: " + ex.Message, isError: true));
            return;
        }
        finally
        {
            RunOnUiThread(() =>
            {
                PickerMiniHudForm.CurrentForm?.Show();
                _picker?.SetPaused(false);
            });
        }

        if (result == null)
        {
            RunOnUiThread(() => SyncPickerHud("Slider capture canceled."));
            return;
        }

        try
        {
            var spec = SliderAnchorExtractor.BuildSpecFromCapture(result, ImageMacroEngine.Current.GetStore(), probeUia: true);
            var saved = SliderTargetStore.DefaultStore().Save(spec);

            RunOnUiThread(() =>
            {
                var blockSpec = MacroBlockCatalog.All.FirstOrDefault(b => b.Kind == WindowsStepKind.SystemCommand && b.Command == "slider.set");
                if (blockSpec == null)
                {
                    SyncPickerHud("'Set slider position' was not found in the block catalog.", isError: true);
                    return;
                }

                try
                {
                    int insertion = _draft.SelectedIndex >= 0 && _draft.SelectedIndex < _draft.Steps.Count
                        ? _draft.SelectedIndex + 1
                        : Math.Clamp(_pickerInsertion, 0, _draft.Steps.Count);

                    var args = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["sliderId"] = saved.Id,
                        ["mode"] = "Yüzdeye getir",
                        ["value"] = "50",
                        ["restoreCursor"] = "Evet",
                        ["allowBlindFallback"] = "Hayır"
                    };

                    var baseStep = MacroBlockCatalog.Create(_draft, blockSpec);
                    var step = baseStep with
                    {
                        Text = new SystemCommandCall("slider.set", args).ToJson()
                    };

                    _draft.InsertPalette(step, insertion);
                    _pickerInsertion = insertion + 1;
                    EnsureAutoBringToFront();
                    _dirtyAfterMutation = true;
                    _stepTrials.Clear();

                    string msg = $"Slider step added: {saved.Name} (50%).";
                    SyncPickerHud(msg);
                    _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(msg), source = "hud", notice = msg });
                }
                catch (Exception ex)
                {
                    SyncPickerHud(ex.Message, isError: true);
                }
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => SyncPickerHud("Could not save slider: " + ex.Message, isError: true));
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
