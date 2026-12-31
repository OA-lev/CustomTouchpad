namespace CustomTouchpad;

// Only the element's own name uses this rule. Ancestors and window/tab identity stay exact.
internal static class WindowsNameRule
{
    internal static string Pattern(WindowsElementSelector selector) => string.IsNullOrEmpty(selector.NamePattern) ? selector.Name : selector.NamePattern;
    internal static string? Error(WindowsElementSelector selector)
    {
        if (!Enum.IsDefined(selector.NameMatch)) return "Ad eşleşmesi bilinmiyor; adımı düzenleyin.";
        if (selector.NameMatch == WindowsNameMatch.Exact) return null;
        string pattern = Pattern(selector);
        return string.IsNullOrWhiteSpace(pattern) || pattern.Length is < 2 or > 512 || pattern.Any(char.IsControl)
            ? "Ad deseni 2–512 karakter olmalı; boşluklardan oluşamaz veya denetim karakteri içeremez." : null;
    }
    internal static string NormalizeName(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\u200B' or '\u200E' or '\u200F' or '\uFEFF') continue;
            sb.Append(c);
        }
        int start = 0;
        while (start < sb.Length && (sb[start] is >= '\uE000' and <= '\uF8FF' || char.IsWhiteSpace(sb[start])))
            start++;
        return start == 0 ? sb.ToString().TrimEnd() : sb.ToString(start, sb.Length - start).TrimEnd();
    }

    internal static bool HasNormalizedDifference(string? value)
        => !string.Equals(value ?? "", NormalizeName(value), StringComparison.Ordinal);

    internal static bool Matches(WindowsElementSelector selector, string actual)
    {
        if (Error(selector) != null) return false;
        string pattern = NormalizeName(Pattern(selector));
        string candidate = NormalizeName(actual);
        return selector.NameMatch switch {
            WindowsNameMatch.Exact => string.Equals(pattern, candidate, StringComparison.Ordinal),
            WindowsNameMatch.Contains => candidate.Contains(pattern, StringComparison.Ordinal),
            WindowsNameMatch.StartsWith => candidate.StartsWith(pattern, StringComparison.Ordinal),
            _ => false
        };
    }
    internal static bool UsesName(WindowsElementSelector selector) => selector.Web
        ? selector.ControlType != "Document" && (selector.AutomationId.Length == 0 || WindowsSelectorMatching.UnstableWebId(selector.AutomationId))
        : WindowsSelectorMatching.IdentifyingId(selector).Length == 0 && selector.ClassName != "BrowserRootView"
            && !(selector.ScopeIsMain && selector.ControlType == "Window" && selector.Ancestors.Count == 0) && Pattern(selector).Length > 0;
    internal static string Label(WindowsElementSelector selector) => selector.NameMatch == WindowsNameMatch.Exact ? ""
        : " • ad " + (selector.NameMatch == WindowsNameMatch.Contains ? "içerir" : selector.NameMatch == WindowsNameMatch.StartsWith ? "ile başlar" : "kuralı bilinmiyor")
            + " \"" + Pattern(selector).Replace('\r', ' ').Replace('\n', ' ') + "\"";
}
