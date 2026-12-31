#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace CustomTouchpad;

internal enum RontgenLayerBucket
{
    Functional,
    InfoContainer,
    Infrastructure
}

internal readonly record struct RontgenLayerScoreInput(
    CachedUiaSnapshot Snapshot,
    Rectangle WindowBounds,
    bool HasInvoke,
    bool IsFakeInvoke,
    bool HasToggle,
    bool HasRangeValue,
    bool HasValue,
    bool HasText,
    bool HasExpandCollapse,
    bool HasSelectionItem,
    bool IsReadOnly,
    bool IsOpaqueOverlay,
    string? IntentHint = null);

internal sealed record RontgenLayerScoreResult(
    int Score,
    RontgenLayerBucket Bucket,
    string RoleLabel,
    IReadOnlyList<string> Badges);

/// <summary>
/// Deterministic, zero-IPC scorer that ranks UIA hit-test layers by real interactivity,
/// selector durability, geometry, and optional editor intent.
/// </summary>
internal static class RontgenLayerScorer
{
    private static readonly HashSet<string> FunctionalAriaRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "button", "link", "tab", "menuitem", "checkbox", "radio", "slider", "combobox", "textbox"
    };

    private static readonly HashSet<string> SemanticContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ToolBar", "Menu", "Tab", "List", "Tree", "Table", "Header", "StatusBar", "Dialog", "NavigationView"
    };

    private static readonly HashSet<string> InfrastructureTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Window", "Document", "TitleBar", "Separator", "ScrollBar"
    };

    public static RontgenLayerScoreResult Score(in RontgenLayerScoreInput input)
    {
        var s = input.Snapshot;
        var badges = new List<string>(6);
        int raw = 0;
        string role = s.ControlType;

        bool isRichEditDoc = string.Equals(s.ClassName, "RichEditD2DPT", StringComparison.OrdinalIgnoreCase);
        bool isEditableDocument = isRichEditDoc
            || (string.Equals(s.ControlType, "Document", StringComparison.OrdinalIgnoreCase)
                && input.HasText && !input.IsReadOnly);
        bool isAppBarButton = string.Equals(s.ClassName, "AppBarButton", StringComparison.OrdinalIgnoreCase);
        bool realInvoke = input.HasInvoke && !input.IsFakeInvoke;

        // 1) Base interaction score (-15 .. +50)
        if (isEditableDocument)
        {
            raw += 48;
            role = "Editor";
            badges.Add("Text");
        }
        else if (s.ControlType is "Button" or "SplitButton" or "Hyperlink")
        {
            if (realInvoke || isAppBarButton)
            {
                raw += 50;
                role = string.Equals(s.ControlType, "Hyperlink", StringComparison.OrdinalIgnoreCase) ? "Link" : "Button";
                badges.Add("Clickable");
            }
            else
            {
                raw += 44;
                role = string.Equals(s.ControlType, "Hyperlink", StringComparison.OrdinalIgnoreCase) ? "Link" : "Button";
            }
        }
        else if (s.ControlType is "CheckBox" or "RadioButton" or "ToggleSwitch")
        {
            raw += 50;
            role = "Toggle";
            badges.Add("Toggle");
        }
        else if (s.ControlType is "Slider" or "Spinner")
        {
            raw += 48;
            role = "Slider";
            badges.Add("Slider");
        }
        else if (string.Equals(s.ControlType, "Edit", StringComparison.OrdinalIgnoreCase))
        {
            raw += 48;
            role = "Input";
            badges.Add("Text");
        }
        else if (s.ControlType is "ComboBox" or "TabItem" or "MenuItem" or "ListItem" or "TreeItem")
        {
            raw += 44;
            role = s.ControlType switch
            {
                "ComboBox" => "ComboBox",
                "TabItem" => "Tab",
                "MenuItem" => "Menu Item",
                "ListItem" => "List Item",
                "TreeItem" => "Tree Item",
                _ => s.ControlType
            };
            if (input.HasExpandCollapse) badges.Add("Expandable");
            else if (input.HasSelectionItem) badges.Add("Selectable");
        }
        else if (s.ControlType is "Custom" or "Group"
                 && (input.HasToggle || input.HasRangeValue || input.HasValue)
                 && !input.IsFakeInvoke)
        {
            raw += 38;
            role = "Custom Control";
            if (input.HasToggle) badges.Add("Toggle");
            else if (input.HasRangeValue) badges.Add("Slider");
            else badges.Add("Value");
        }
        else if (string.Equals(s.ControlType, "Thumb", StringComparison.OrdinalIgnoreCase))
        {
            raw += 25;
            role = "Thumb";
        }
        else if (s.ControlType is "Text" or "Image" && !string.IsNullOrWhiteSpace(s.Name))
        {
            raw += 15;
            role = string.Equals(s.ControlType, "Image", StringComparison.OrdinalIgnoreCase) ? "Image" : "Label";
        }
        else if (SemanticContainers.Contains(s.ControlType))
        {
            raw += 10;
            role = "Container";
        }
        else if (s.ControlType is "Group" or "Pane" or "Custom")
        {
            raw += 2;
            role = "Wrapper";
        }
        else if (InfrastructureTypes.Contains(s.ControlType))
        {
            raw -= 15;
            role = "Window / Chrome";
        }

        if (input.IsFakeInvoke)
            badges.Add("Fake Invoke");

        // 2) Identity & durability bonus (-6 .. +25)
        if (!string.IsNullOrWhiteSpace(s.AutomationId))
        {
            if (WindowsSelectorMatching.UnstableWebId(s.AutomationId))
            {
                raw -= 6;
                badges.Add("Fragile ID");
            }
            else
            {
                raw += 12;
                badges.Add("Durable ID");
            }
        }

        if (!string.IsNullOrWhiteSpace(s.Name))
        {
            int len = s.Name.Trim().Length;
            if (len is >= 1 and <= 80) raw += 8;
            else if (len > 80) raw += 3;
        }

        if (!string.IsNullOrWhiteSpace(s.AriaRole) && FunctionalAriaRoles.Contains(s.AriaRole.Trim()))
            raw += 7;

        if (!string.IsNullOrWhiteSpace(s.HelpText) || !string.IsNullOrWhiteSpace(s.FullDescription))
            raw += 4;

        // 3) Geometry & visibility (-35 .. +10)
        long elArea = (long)Math.Max(0, s.Bounds.Width) * Math.Max(0, s.Bounds.Height);
        long winArea = (long)Math.Max(0, input.WindowBounds.Width) * Math.Max(0, input.WindowBounds.Height);
        if (s.IsOffscreen || s.Bounds.Width <= 2 || s.Bounds.Height <= 2)
        {
            badges.Add("Offscreen");
            return new RontgenLayerScoreResult(0, RontgenLayerBucket.Infrastructure, role, badges);
        }
        else if (input.IsOpaqueOverlay)
        {
            raw -= 25;
        }
        else if (s.ControlType is "Pane" or "Group" or "Document" or "Window"
                 && winArea > 0 && (double)elArea / winArea >= 0.70)
        {
            raw -= 22;
        }
        else if (s.Bounds.Width is >= 16 and <= 450 && s.Bounds.Height is >= 16 and <= 120)
        {
            raw += 10;
        }
        else if (winArea > 0 && (double)elArea / winArea <= 0.40)
        {
            raw += 4;
        }

        // 4) Optional intent bonus (0 .. +15)
        if (!string.IsNullOrWhiteSpace(input.IntentHint))
        {
            string intent = input.IntentHint.Trim();
            if ((intent.Equals("TypeText", StringComparison.OrdinalIgnoreCase)
                 || intent.Equals("SetText", StringComparison.OrdinalIgnoreCase))
                && (string.Equals(s.ControlType, "Edit", StringComparison.OrdinalIgnoreCase) || isEditableDocument))
            {
                raw += 15;
            }
            else if (intent.Equals("Toggle", StringComparison.OrdinalIgnoreCase)
                     && (s.ControlType is "CheckBox" or "RadioButton" or "ToggleSwitch" || input.HasToggle))
            {
                raw += 15;
            }
            else if (intent.Equals("Slider", StringComparison.OrdinalIgnoreCase)
                     && (s.ControlType is "Slider" or "Spinner" || input.HasRangeValue))
            {
                raw += 15;
            }
            else if ((intent.Equals("Select", StringComparison.OrdinalIgnoreCase)
                      || intent.Equals("Expand", StringComparison.OrdinalIgnoreCase))
                     && s.ControlType is "ComboBox" or "TabItem" or "ListItem" or "TreeItem")
            {
                raw += 15;
            }
            else if (intent.Equals("Invoke", StringComparison.OrdinalIgnoreCase) && realInvoke)
            {
                raw += 12;
            }
        }

        int finalScore = Math.Clamp(raw, 0, 100);
        var bucket = finalScore >= 55
            ? RontgenLayerBucket.Functional
            : finalScore >= 25
                ? RontgenLayerBucket.InfoContainer
                : RontgenLayerBucket.Infrastructure;

        return new RontgenLayerScoreResult(finalScore, bucket, role, badges);
    }

    public static string FormatPreviewHint(RontgenLayerScoreResult r, in CachedUiaSnapshot snap)
    {
        string badgePart = r.Badges.Count > 0 ? " · " + string.Join(" · ", r.Badges.Take(3)) : "";
        return $"[{r.Score}] {r.RoleLabel}{badgePart}";
    }

    public static int ParseScore(string? previewHint, int fallback = 0)
    {
        if (string.IsNullOrEmpty(previewHint) || previewHint[0] != '[') return fallback;
        int end = previewHint.IndexOf(']');
        if (end <= 1) return fallback;
        return int.TryParse(previewHint.AsSpan(1, end - 1), out int val) ? Math.Clamp(val, 0, 100) : fallback;
    }
}
