#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

internal sealed record MacroWarningItem(
    string Id,
    string Severity,
    int? StepIndex,
    string Title,
    string Message);

/// <summary>
/// Makro taslağında çalışmayı bozabilecek veya kullanıcının unutmuş olabileceği durumları
/// engel çıkarmadan sade Türkçe "sarı ünlem" uyarıları olarak raporlar.
/// </summary>
internal static class WindowsMacroWarnings
{
    public static IReadOnlyList<MacroWarningItem> Evaluate(WindowsDraft draft)
    {
        var items = new List<MacroWarningItem>();
        var steps = draft.Steps;

        if (draft.Stale)
        {
            items.Add(new MacroWarningItem(
                "stale_window_session",
                "warn",
                null,
                "Target window may have changed",
                "The target window appears closed or changed. Use 'Change target' to pick the app again before running."));
        }

        if (draft.RecordedReordered)
        {
            items.Add(new MacroWarningItem(
                "recorded_reordered",
                "warn",
                null,
                "Recorded steps were reordered",
                "You changed the order of recorded steps. If a menu or screen now opens too late, the macro may stall—check the order and test it with 'Test Run'."));
        }

        if (steps.Count > 0)
        {
            string? flowErr = MacroFlow.Error(steps.Select(AutomationMapping.Step));
            string? winErr = draft.Target != null ? WindowsWindowFlow.Error(steps, draft.Target) : null;
            if (flowErr != null || winErr != null)
            {
                items.Add(new MacroWarningItem(
                    "flow_or_window_error",
                    "warn",
                    null,
                    "Macro flow issue detected",
                    "There is a mismatch in your macro flow or window sections (for example, a variable used before it is created or a step in the wrong window section). Check the flagged steps and variable names."));
            }
        }

        if (draft.Target != null
            && draft.WindowScope == WindowsWindowScope.OnlyListed
            && (steps.Any(s => !s.Skip && s.Element.Web) || draft.SuppressWindowRescue))
        {
            items.Add(new MacroWarningItem(
                "strict_title_on_dynamic_app",
                "info",
                null,
                "Matches exact window title only",
                "This macro is set to run only when the window title matches exactly. If a tab or page title changes, it may not be found. Enable 'Other windows' or 'Ask if missing' in Settings."));
        }

        bool seenFocusWindow = false;
        int missingDelayCount = 0;
        int firstMissingDelayIdx = -1;
        int firstMissingNextNo = -1;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            int stepNo = i + 1;

            if (step.Skip)
            {
                if (DoesSkipBreakLaterSteps(steps, i))
                {
                    items.Add(new MacroWarningItem(
                        "skipped_step_breaks_chain",
                        "warn",
                        i,
                        $"Step {stepNo} is skipped, but later steps depend on it",
                        $"Step {stepNo} is marked as skipped, yet later steps rely on the window, focus, or variable it produces. Re-enable it or adjust the dependent steps."));
                }
                continue;
            }

            if (step.Kind == WindowsStepKind.FocusWindow)
                seenFocusWindow = true;

            if (draft.Target == null && WindowsDraft.StepRequiresTarget(step))
            {
                items.Add(new MacroWarningItem(
                    "target_missing_for_ui_step",
                    "warn",
                    i,
                    $"Step {stepNo} has no target app",
                    $"Step {stepNo} requires an application window, but no target app is selected yet. Use Ctrl + Click to pick an element inside the target app."));
            }

            if (step.Kind == WindowsStepKind.Unsupported)
            {
                items.Add(new MacroWarningItem(
                    "unsupported_element",
                    "warn",
                    i,
                    $"Step {stepNo} cannot be run directly",
                    $"Step {stepNo} is not a directly actionable control. Pick its parent button or use a 'Click point' step instead."));
            }
            else if (!WindowsDraft.StepReady(step) || (step.Kind == WindowsStepKind.TypeText && string.IsNullOrEmpty(step.Text)))
            {
                items.Add(new MacroWarningItem(
                    "empty_required_param",
                    "warn",
                    i,
                    $"Step {stepNo} is missing a required setting",
                    $"Step {stepNo} is missing text, a shortcut, or a required option. Click the step to fill in the blank field."));
            }

            if (step.Kind == WindowsStepKind.Delay && step.Text == "0")
            {
                items.Add(new MacroWarningItem(
                    "zero_delay",
                    "info",
                    i,
                    $"Step {stepNo} has zero wait time",
                    $"Step {stepNo} is set to 0 seconds, so it continues immediately. Increase the duration if a pause is needed, or remove this step."));
            }
            else if (step.Kind == WindowsStepKind.Delay && int.TryParse(step.Text, out int delayMs) && delayMs >= 5000)
            {
                items.Add(new MacroWarningItem(
                    "long_fixed_delay",
                    "info",
                    i,
                    $"Step {stepNo} uses a long fixed wait",
                    $"Step {stepNo} waits a fixed {delayMs / 1000.0:0.#} s. Consider shorter ~4 s steps inside a loop or 'Wait for image' so you can cancel promptly."));
            }

            if (IsTransitionTriggerStep(step))
            {
                int nextIdx = NextActiveStepIndex(steps, i);
                if (nextIdx >= 0)
                {
                    var nextStep = steps[nextIdx];
                    if (!IsWaitStep(nextStep) && IsImmediateConsumerStep(nextStep))
                    {
                        if (missingDelayCount == 0)
                        {
                            firstMissingDelayIdx = i;
                            firstMissingNextNo = nextIdx + 1;
                        }
                        missingDelayCount++;
                    }
                }
            }

            if (step.Kind == WindowsStepKind.FocusElement)
            {
                var nextActive = NextActiveStep(steps, i);
                if (nextActive == null || !IsTypingOrEditFollowup(nextActive.Kind))
                {
                    items.Add(new MacroWarningItem(
                        "edit_without_type",
                        "warn",
                        i,
                        $"Step {stepNo} focuses without typing",
                        $"Step {stepNo} only clicks the text box without entering anything. Follow it with 'Type text' or 'Send shortcut'."));
                }
            }

            if (!draft.BringToFrontBeforeRun
                && MacroBlockQuestions.NeedsForeground(step)
                && !seenFocusWindow)
            {
                items.Add(new MacroWarningItem(
                    "foreground_without_bring_to_front",
                    "warn",
                    i,
                    $"Step {stepNo} may fail in the background",
                    $"Step {stepNo} (typing, shortcut, or point click) can miss if the target window is not in front. Enable 'Bring to front' in Settings or add 'Bring window to front' before this step."));
            }

            if (!step.Palette && step.Element.SiblingOrdinal is > 0)
            {
                items.Add(new MacroWarningItem(
                    "ambiguous_ordinal_selector",
                    "warn",
                    i,
                    $"Step {stepNo} matches by position",
                    $"Step {stepNo} was recorded using its position in a list (item #{step.Element.SiblingOrdinal}). If the layout changes it may click a different item; pick a more distinct element if possible."));
            }

            if (WindowsVisual.Kind(step.Kind) && step.Visual != null)
            {
                items.Add(new MacroWarningItem(
                    "visual_position_fragile",
                    "info",
                    i,
                    $"Step {stepNo} depends on screen position",
                    $"Step {stepNo} clicks based on visual position. Keep window size and zoom level similar to avoid missing the target."));
            }
        }

        if (missingDelayCount > 0)
        {
            if (missingDelayCount == 1)
            {
                int firstStepNo = firstMissingDelayIdx + 1;
                items.Add(new MacroWarningItem(
                    "missing_delay_between_steps",
                    "info",
                    firstMissingDelayIdx,
                    $"No wait between steps {firstStepNo} and {firstMissingNextNo}",
                    $"Step {firstMissingNextNo} may run before the page, menu, or window finishes opening after step {firstStepNo}. Add a short delay (e.g. 0.4 s) or 'Wait for image'."));
            }
            else
            {
                items.Add(new MacroWarningItem(
                    "missing_delay_between_steps",
                    "info",
                    firstMissingDelayIdx,
                    $"{missingDelayCount} step transitions have no wait",
                    "Some steps may run before a page, menu, or window finishes opening. Add a short delay (e.g. 0.4 s) or 'Wait for image' where needed."));
            }
        }

        return items;
    }

    private static int NextActiveStepIndex(IReadOnlyList<WindowsMacroStep> steps, int fromIndex)
    {
        for (int j = fromIndex + 1; j < steps.Count; j++)
        {
            if (!steps[j].Skip && !MacroFlow.Marker(steps[j].Kind))
                return j;
        }
        return -1;
    }

    private static WindowsMacroStep? NextActiveStep(IReadOnlyList<WindowsMacroStep> steps, int fromIndex)
    {
        int idx = NextActiveStepIndex(steps, fromIndex);
        return idx >= 0 ? steps[idx] : null;
    }

    private static bool IsWaitStep(WindowsMacroStep step)
    {
        if (step.Kind is WindowsStepKind.Delay
            or WindowsStepKind.WaitForElement
            or WindowsStepKind.WaitForElementGone
            or WindowsStepKind.WaitForText
            or WindowsStepKind.WaitForNewWindow)
            return true;
        return step.Kind == WindowsStepKind.SystemCommand
            && SystemCommandCall.TryParse(step.Text, out var call, out _)
            && call.Id is "image.wait" or "wait.fileUpdated";
    }

    private static bool IsTransitionTriggerStep(WindowsMacroStep step)
    {
        if (step.Kind is WindowsStepKind.FocusWindow
            or WindowsStepKind.ContextMenu
            or WindowsStepKind.InvokeElement
            or WindowsStepKind.PointClick)
            return true;
        if (step.Kind == WindowsStepKind.SendShortcut)
        {
            string t = step.Text ?? "";
            return t.Contains("Enter", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Ctrl+T", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Ctrl+L", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Ctrl+N", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Ctrl+W", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Ctrl+Tab", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Alt+Tab", StringComparison.OrdinalIgnoreCase)
                || t.Contains("Win+", StringComparison.OrdinalIgnoreCase);
        }
        if (step.Kind == WindowsStepKind.SystemCommand
            && SystemCommandCall.TryParse(step.Text, out var call, out _))
        {
            return call.Id is "open.app" or "open.folder" or "web.search" or "file.open"
                or "window.arrange" or "window.returnPrevious" or "image.click";
        }
        return false;
    }

    private static bool IsImmediateConsumerStep(WindowsMacroStep step)
    {
        if (step.Kind is WindowsStepKind.TypeText
            or WindowsStepKind.SendShortcut
            or WindowsStepKind.ReplaceSelection
            or WindowsStepKind.ReadSelection
            or WindowsStepKind.PointClick
            or WindowsStepKind.PointDrag
            or WindowsStepKind.InvokeElement
            or WindowsStepKind.SetText
            or WindowsStepKind.FocusElement)
            return true;
        if (step.Kind == WindowsStepKind.SystemCommand
            && SystemCommandCall.TryParse(step.Text, out var call, out _))
        {
            return call.Id is "screen.readText" or "image.click" or "clipboard.read" or "web.pageInfo";
        }
        return false;
    }

    private static bool IsTypingOrEditFollowup(WindowsStepKind kind)
        => kind is WindowsStepKind.TypeText
            or WindowsStepKind.SendShortcut
            or WindowsStepKind.ReplaceSelection
            or WindowsStepKind.ReadSelection
            or WindowsStepKind.SetText
            or WindowsStepKind.AppendText
            or WindowsStepKind.ClearText;

    private static bool DoesSkipBreakLaterSteps(IReadOnlyList<WindowsMacroStep> steps, int skippedIndex)
    {
        var skipped = steps[skippedIndex];
        string? produced = !string.IsNullOrWhiteSpace(skipped.Output)
            ? skipped.Output
            : MacroBlock5.DefinedName(skipped);

        for (int j = skippedIndex + 1; j < steps.Count; j++)
        {
            var later = steps[j];
            if (later.Skip) continue;

            if (!string.IsNullOrEmpty(produced))
            {
                if (MacroValues.References(later.Text).Contains(produced, StringComparer.Ordinal))
                    return true;
                if (later.Kind == WindowsStepKind.IfBegin)
                {
                    try
                    {
                        if (string.Equals(MacroCondition.Parse(later.Text).value, produced, StringComparison.Ordinal))
                            return true;
                    }
                    catch { }
                }
                if (later.Kind == WindowsStepKind.LoopBegin)
                {
                    try
                    {
                        var loop = MacroLoopSpec.Parse(later.Text);
                        if (loop.source == "lines" && string.Equals(loop.value, produced, StringComparison.Ordinal))
                            return true;
                    }
                    catch { }
                }
            }

            if (skipped.Kind == WindowsStepKind.WaitForNewWindow
                && skipped.WindowBinding != null
                && later.WindowBinding == skipped.WindowBinding)
                return true;

            if (skipped.Kind == WindowsStepKind.FocusElement
                && later.Kind is WindowsStepKind.TypeText or WindowsStepKind.SendShortcut or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection)
                return true;

            if (skipped.Kind == WindowsStepKind.FocusWindow
                && MacroBlockQuestions.NeedsForegroundStep(later.Kind))
                return true;
        }

        return false;
    }
}
