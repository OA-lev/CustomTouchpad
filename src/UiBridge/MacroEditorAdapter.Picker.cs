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
    private bool _guideCalcPickActive;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void EnsureCalculatorVisibleForGuide()
    {
        try
        {
            foreach (string procName in new[] { "CalculatorApp", "Calculator" })
            {
                var procs = Process.GetProcessesByName(procName);
                try
                {
                    foreach (var p in procs)
                    {
                        IntPtr handle = p.MainWindowHandle;
                        if (handle != IntPtr.Zero && Win32SharedNative.IsWindow(handle))
                        {
                            Win32SharedNative.ShowWindow(handle, 9);
                            SetForegroundWindow(handle);
                            return;
                        }
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }
            }
            Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("pick", "guide-launch-calc", "Could not open Calculator for guided pick.", error: ex);
        }
    }

    private void StartPickerInternal(string mode, int insertion, int? replaceIndex, string? launchDemoApp = null)
    {
        lock (_pickerGate)
        {
            _pickerMode = mode;
            _pickerInsertion = Math.Clamp(insertion, 0, _draft.Steps.Count);
            _pickerReplace = replaceIndex;
            _pickerActive = true;
            _guideCalcPickActive = string.Equals(launchDemoApp, "calc", StringComparison.OrdinalIgnoreCase);
        }
        _pendingAmbiguousPick = null;
        _applyingStepIndex = null;
        _stepTrials.Clear();
        _pickTracker.Reset();
        _pickerStatusText = null;
        _pickerStatusError = false;
        ClearPendingCapturedArea();
        ClearPreviewState();

        RunOnUiThread(() =>
        {
            var picker = EnsurePicker();
            Program.SettingsHost?.SuspendForElementPicker(true);
            if (string.Equals(launchDemoApp, "calc", StringComparison.OrdinalIgnoreCase))
                EnsureCalculatorVisibleForGuide();
            SyncPickerHud(PickerNoticeFor(mode));
            picker.Arm(
                windowOnly: false,
                continuous: mode == "element",
                visual: mode == "visual");
        });
    }

    private void CancelPickerInternal()
    {
        _pendingAmbiguousPick = null;
        _isPickingElement = false;
        ClearPendingCapturedArea();
        if (_draft.Steps.Count == 0 && _draft.Target != null)
        {
            _draft.ClearTargetIfEmpty();
            _stepTrials.Clear();
            _pickTracker.Reset();
        }
        bool shouldResume;
        lock (_pickerGate)
        {
            shouldResume = _pickerActive || (_picker?.IsArmed ?? false);
            _pickerActive = false;
            _guideCalcPickActive = false;
        }
        ClearPreviewState();
        if (!shouldResume) return;

        RunOnUiThread(() =>
        {
            _picker?.Cancel();
            Program.SettingsHost?.SuspendForElementPicker(false);
        });
    }

    private AltGrWindowPicker EnsurePicker()
    {
        if (_picker != null)
            return _picker;

        var picker = new AltGrWindowPicker();
        picker.LatchedPickChanged += _ => RunOnUiThread(() => SyncPickerHud());
        picker.PointSelected += (window, point) => _ = HandlePointPickedAsync(window, point);
        picker.PointPreviewRequested += HandlePointPreviewRequested;
        picker.LayerStepRequested += delta =>
        {
            if (_frozenInspection == null && _hoverInspection?.Elements.Count > 0)
            {
                _frozenInspection = _hoverInspection;
                _frozenPoint = _hoverLayerPoint;
                _frozenWindow = (IntPtr)_hoverInspection.Target.Handle;
            }
            var activeInsp = _frozenInspection ?? _hoverInspection;
            var layers = activeInsp?.Elements;
            if (layers == null || layers.Count == 0) return;
            _hoverLayerIndex = (_hoverLayerIndex + delta + layers.Count) % layers.Count;
            if (_frozenInspection != null && _frozenPoint.HasValue)
            {
                var pt = _frozenPoint.Value;
                var win = _frozenWindow;
                int selIdx = _hoverLayerIndex;
                RunOnUiThread(() =>
                {
                    _rontgenPopup ??= new RontgenLayerPopupForm();
                    _rontgenPopup.ShowLayers(
                        pt,
                        layers,
                        selIdx,
                        pickedIdx =>
                        {
                            _hoverLayerIndex = pickedIdx;
                            _ = HandlePointPickedAsync(win, pt);
                        },
                        () => UnfreezeRontgen());
                });
            }
        };
        picker.PreviewEnded += ResetMenuPreview;
        picker.ElementPreview = (window, point) =>
        {
            var inspection = _frozenInspection
                ?? (_hoverInspection?.Target.Handle == window.ToInt64() ? _hoverInspection : null);
            var layers = inspection?.Elements;
            if (layers != null && layers.Count > 0)
            {
                int idx = Math.Clamp(_hoverLayerIndex, 0, layers.Count - 1);
                var element = layers[idx];
                if (_frozenInspection != null || element.Bounds.Contains(point))
                {
                    string nameOrType = string.IsNullOrWhiteSpace(element.Name) ? element.ControlType : element.Name;
                    string modePrefix = _frozenInspection != null ? "Locked" : (picker.LatchedPick ? "Pick" : "Ctrl");
                    string label = layers.Count > 1 || _frozenInspection != null
                        ? $"{modePrefix} • {idx + 1}/{layers.Count} • {nameOrType} · {element.Bounds.Width}×{element.Bounds.Height}"
                        : (_pickerMode == "rebind" ? $"{modePrefix} • rebind target" : $"{modePrefix} • add to macro: " + nameOrType);
                    return (element.Bounds, label);
                }
            }
            var fallback = inspection?.PointElement?.Bounds.Contains(point) == true
                ? inspection.PointElement
                : inspection?.Elements.Where(item => item.Bounds.Contains(point)).OrderByDescending(item => item.Depth).FirstOrDefault();
            if (fallback == null) return null;
            string fbPrefix = picker.LatchedPick ? "Pick" : "Ctrl";
            string fbLabel = _pickerMode == "rebind"
                ? $"{fbPrefix} • rebind target"
                : $"{fbPrefix} • add to macro: " + (string.IsNullOrWhiteSpace(fallback.Name) ? fallback.ControlType : fallback.Name);
            return (fallback.Bounds, fbLabel);
        };
        picker.VisualSelected += capture => _ = HandleVisualPickedAsync(capture);
        picker.Notice += message => HandlePickerNotice(message);
        _picker = picker;
        return picker;
    }

    private void UnfreezeRontgen()
    {
        _frozenInspection = null;
        _frozenPoint = null;
        _frozenWindow = IntPtr.Zero;
        RunOnUiThread(() => _rontgenPopup?.HidePopup());
    }

    private void ResetMenuPreview()
    {
        _menuHoverInspection = null;
        _hoverLayerIndex = 0;
        UnfreezeRontgen();
    }

    private WindowsInspection? MenuPreviewAt(IntPtr window, Point point)
    {
        if (_menuHoverInspection?.Target.Handle != window.ToInt64()
            || _menuHoverInspection.PointElement?.Bounds.Contains(point) != true)
            ResetMenuPreview();
        return _menuHoverInspection;
    }

    private void CancelHoverOperation()
    {
        var op = Interlocked.Exchange(ref _hoverOperation, null);
        if (op != null)
        {
            try { op.Cancel(); } catch { }
        }
    }

    private void ClearPreviewState()
    {
        CancelHoverOperation();
        _hoverInspection = null;
        _menuHoverInspection = null;
        _hoverLayerIndex = 0;
        UnfreezeRontgen();
    }

    private async void HandlePointPreviewRequested(IntPtr window, Point point)
    {
        if (_frozenInspection != null) return;
        MenuPreviewAt(window, point);
        if (!_pickerActive || _pickerMode == "visual") return;
        var service = _serviceFactory();
        if (service.IsBusy || service.IsPicking || _hoverOperation != null || Environment.TickCount64 - _hoverTime < 250) return;

        _hoverTime = Environment.TickCount64;
        var cts = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _hoverOperation, cts, null) != null)
        {
            cts.Dispose();
            return;
        }

        try
        {
            var snapshot = await service.InspectPointPreviewAsync(window, point, cts.Token);
            if (!cts.IsCancellationRequested && _pickerActive)
            {
                MenuPreviewAt((IntPtr)snapshot.Target.Handle, point);
                if (_hoverLayerPoint != point)
                {
                    _hoverLayerPoint = point;
                    _hoverLayerIndex = 0;
                }
                _hoverInspection = snapshot;
                if (snapshot.PointElement is { } elem && elem.Bounds.Contains(point) && WindowsLocate.MenuScoped(elem.Selector))
                    _menuHoverInspection = snapshot;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch
        {
            // Preview failure must not block the pick.
        }
        finally
        {
            Interlocked.CompareExchange(ref _hoverOperation, null, cts);
            cts.Dispose();
        }
    }

    private async Task HandlePointPickedAsync(IntPtr window, Point point)
    {
        string mode;
        int insertion;
        lock (_pickerGate)
        {
            if (!_pickerActive || _pickerMode == "visual") return;
            mode = _pickerMode;
            insertion = _pickerInsertion;
            if (mode != "element")
                _pickerActive = false;
        }

        CancelHoverOperation();

        try
        {
            var service = _serviceFactory();
            IntPtr pickWindow = window;
            Point pickPoint = point;
            if (_frozenInspection != null && _frozenPoint.HasValue && _frozenInspection.Elements.Count > 0)
            {
                pickWindow = _frozenWindow;
                pickPoint = _frozenPoint.Value;
                int pickIdx = Math.Clamp(_hoverLayerIndex, 0, _frozenInspection.Elements.Count - 1);
                string? pickRid = _frozenInspection.Elements[pickIdx].Selector.RuntimeId;
                UnfreezeRontgen();
                WindowsUiaDriver.SetPendingPickLayer(pickIdx, pickRid);
            }
            else if (_hoverLayerIndex > 0 && _hoverInspection != null && _hoverLayerIndex < _hoverInspection.Elements.Count)
            {
                string? pickRid = _hoverInspection.Elements[_hoverLayerIndex].Selector.RuntimeId;
                WindowsUiaDriver.SetPendingPickLayer(_hoverLayerIndex, pickRid);
            }
            else
            {
                WindowsUiaDriver.SetPendingPickLayer(-1, null);
            }
            _hoverLayerIndex = 0;
            _isPickingElement = true;
            RunOnUiThread(() => SyncPickerHud("Picking element..."));
            WindowsInspection inspection;
            try
            {
                inspection = await service.InspectPointAsync(pickWindow, pickPoint, CancellationToken.None);
            }
            finally
            {
                _isPickingElement = false;
            }
            var element = inspection.PointElement
                ?? inspection.Elements.Where(e => e.Bounds.Contains(pickPoint)).OrderByDescending(e => e.Depth).FirstOrDefault()
                ?? throw new InvalidOperationException("No selectable element found at this point.");

            RunOnUiThread(() =>
            {
                try
                {
                    if (element.RecordCheck is { Unique: false } rc
                        && (rc.Message.Contains("multiple elements", StringComparison.OrdinalIgnoreCase) || rc.Message.Contains("birden fazla öğeyle", StringComparison.OrdinalIgnoreCase))
                        && inspection.OrdinalCandidate is { RecordCheck.Unique: true } ordCand)
                    {
                        string lbl = string.IsNullOrWhiteSpace(ordCand.Name) ? ordCand.ControlType : ordCand.Name;
                        int ord = ordCand.Selector.SiblingOrdinal ?? 1;
                        _pendingAmbiguousPick = (inspection.Target, ordCand, mode, insertion, lbl, ord);

                        string ambNotice = $"Multiple elements match this selector ({lbl} · #{ord}); waiting for your confirmation.";
                        if (mode == "element" && PickerMiniHudForm.IsActive)
                        {
                            SyncPickerHud(ambNotice, isError: true);
                        }
                        else
                        {
                            lock (_pickerGate) { _pickerActive = false; }
                            ClearPreviewState();
                            _picker?.Cancel();
                            Program.SettingsHost?.SuspendForElementPicker(false);
                        }

                        _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(ambNotice), source = "picker", notice = ambNotice });
                        return;
                    }

                    _pendingAmbiguousPick = null;
                    string notice = RecordElementWithMode(inspection.Target, element, mode, insertion);
                    _dirtyAfterMutation = true;

                    if (mode == "element")
                    {
                        SyncPickerHud(notice);
                    }
                    else
                    {
                        ClearPreviewState();
                        Program.SettingsHost?.SuspendForElementPicker(false);
                    }

                    _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(notice), source = "picker", notice });
                }
                catch (Exception ex)
                {
                    if (mode == "element")
                    {
                        SyncPickerHud(ex.Message, isError: true);
                    }
                    else
                    {
                        lock (_pickerGate) { _pickerActive = false; }
                        ClearPreviewState();
                        _picker?.Cancel();
                        Program.SettingsHost?.SuspendForElementPicker(false);
                    }
                    _emitEvent("macro.pickerError", new { mode, error = ex.Message });
                }
            });
        }
        catch (Exception ex)
        {
            string errMsg = ex is OperationCanceledException
                ? "Element inspection timed out; try again."
                : ex.Message;
            RunOnUiThread(() =>
            {
                if (mode == "element")
                {
                    SyncPickerHud(errMsg, isError: true);
                }
                else
                {
                    ClearPreviewState();
                    Program.SettingsHost?.SuspendForElementPicker(false);
                }
                _emitEvent("macro.pickerError", new { mode, error = errMsg });
            });
        }
    }

    private string RecordElementWithMode(WindowsWindowTarget target, WindowsElementInfo element, string mode, int insertion)
    {
        if (mode == "rebind")
        {
            var context = new WindowsElementSelector("", "", "Window", target.ClassName, target.Title);
            _draft.Rebind(target, element.Selector.ScopeIsMain && element.ControlType == "Window" ? element.Selector : context);
            return "Target window rebound.";
        }
        if (mode == "newWindow")
        {
            bool added = _draft.RecordNewWindow(target, element);
            return added ? "New window switch and element added." : "This window is already in the macro; step added.";
        }

        if (_draft.Target is { } existingTarget
            && _draft.Steps.Count > 0
            && ReferenceEquals(_draft.RecordingTarget, existingTarget)
            && !WindowsDraft.SameTarget(existingTarget, target)
            && existingTarget.ExecutablePath.Equals(target.ExecutablePath, StringComparison.OrdinalIgnoreCase)
            && WindowsSelectorMatching.ClassMatches(existingTarget.ClassName, target.ClassName)
            && IsWindow((IntPtr)target.Handle)
            && !IsWindow((IntPtr)existingTarget.Handle))
        {
            var context = new WindowsElementSelector("", "", "Window", target.ClassName, target.Title);
            try { _draft.Rebind(target, context); } catch { }
        }

        int recordedStart = _draft.Steps.Count;
        _draft.Record(target, element);
        if (insertion < recordedStart)
            _pickerInsertion = _draft.PlaceNewRecording(recordedStart, insertion);
        else
            _pickerInsertion = _draft.Steps.Count;
        bool autoBrought = EnsureAutoBringToFront();
        bool suggestVisual = _pickTracker.RecordPick(element.Selector);
        string message = $"Step added: {(string.IsNullOrWhiteSpace(element.Name) ? element.ControlType : element.Name)}.";
        if (autoBrought)
            message += " 'Bring to front' was enabled automatically for foreground focus.";
        if (suggestVisual)
            message += " Tip: You deleted and re-added this element a few times — try Image Target mode if UI Automation is unreliable.";
        return message;
    }

    private async Task HandleVisualPickedAsync(WindowsVisualCapture capture)
    {
        int insertion;
        int? replace;
        lock (_pickerGate)
        {
            if (!_pickerActive || _pickerMode != "visual") return;
            _pickerActive = false;
            insertion = _pickerInsertion;
            replace = _pickerReplace;
        }

        RunOnUiThread(() => Program.SettingsHost?.SuspendForElementPicker(false));

        try
        {
            var service = _serviceFactory();
            var recording = await service.CaptureVisualAsync(capture, CancellationToken.None);
            RunOnUiThread(() =>
            {
                try
                {
                    _draft.RecordVisual(recording, insertion, replace);
                    if (_draft.Selected is { Visual: { } vis } visStep)
                        _draft.UpdateSelected(visStep with { Visual = vis with { RelaxedVisual = true } });
                    if (!_draft.BringToFrontBeforeRun)
                        _draft.SetBringToFront(true);
                    _dirtyAfterMutation = true;
                    const string notice = "Image step saved; 'Bring to front' was enabled automatically.";
                    _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(notice), source = "picker", notice });
                }
                catch (Exception ex)
                {
                    _emitEvent("macro.pickerError", new { mode = "visual", error = ex.Message });
                }
            });
        }
        catch (Exception ex)
        {
            _emitEvent("macro.pickerError", new { mode = "visual", error = ex.Message });
        }
    }

    private void HandlePickerNotice(string message)
    {
        bool stillArmed = _picker?.IsArmed == true;
        if (!stillArmed)
        {
            lock (_pickerGate)
            {
                if (!_pickerActive) return;
                _pickerActive = false;
                _guideCalcPickActive = false;
            }
            ClearPreviewState();
            RunOnUiThread(() =>
            {
                Program.SettingsHost?.SuspendForElementPicker(false);
                _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(message), source = "pickerNotice", notice = message });
            });
            return;
        }

        RunOnUiThread(() =>
        {
            if (PickerMiniHudForm.IsActive)
                SyncPickerHud(message);
            _emitEvent("macro.draftChanged", new { draft = BuildDraftDto(message), source = "pickerNotice", notice = message });
        });
    }

    private static string PickerNoticeFor(string mode) => mode switch
    {
        "newWindow" => "Pick the first element in the newly opened window with Ctrl + click or Pick.",
        "rebind" => "Hold Ctrl (or use Pick) and click the new target window.",
        "visual" => AltGrWindowPicker.VisualHint,
        _ => "Hold Ctrl (or use Pick) and click an element; Esc stops picking."
    };

    internal sealed class RepeatedPickTracker
    {
        private string? _lastDeletedSignature;
        private int _consecutiveRetries;

        internal static string Signature(WindowsElementSelector selector)
            => $"{selector.ControlType}|{(selector.Name ?? "").Trim()}|{(selector.AutomationId ?? "").Trim()}";

        internal void RecordDelete(WindowsElementSelector selector)
            => _lastDeletedSignature = Signature(selector);

        internal bool RecordPick(WindowsElementSelector selector)
        {
            string sig = Signature(selector);
            if (_lastDeletedSignature == sig)
            {
                _consecutiveRetries++;
                _lastDeletedSignature = null;
            }
            else
            {
                _consecutiveRetries = 0;
                _lastDeletedSignature = null;
            }
            if (_consecutiveRetries >= 2)
            {
                _consecutiveRetries = 0;
                return true;
            }
            return false;
        }

        internal void Reset()
        {
            _lastDeletedSignature = null;
            _consecutiveRetries = 0;
        }
    }
}
