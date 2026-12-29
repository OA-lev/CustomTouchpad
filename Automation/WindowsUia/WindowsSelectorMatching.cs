using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

// Pure matching rules shared by recording and execution; every result must be unique.
internal static class WindowsSelectorMatching
{
    internal static IReadOnlyList<string> Differences(WindowsElementSelector expected, WindowsSelectorPart actual)
    {
        var fields = new List<string>();
        if (expected.ControlType.Length > 0 && expected.ControlType != actual.ControlType) fields.Add("ControlType");
        if (expected.AutomationId.Length > 0
            && (!AppliesUnstableId(expected) || !UnstableWebId(expected.AutomationId))
            && (expected.Web || !VolatileNumericListId(expected.ControlType, expected.AutomationId, expected.Name))
            && expected.AutomationId != actual.AutomationId) fields.Add("AutomationId");
        if (expected.ClassName.Length > 0 && !ClassMatches(expected.ClassName, actual.ClassName)) fields.Add("ClassName");
        if (WindowsNameRule.UsesName(expected) && !WindowsNameRule.Matches(expected, actual.Name)) fields.Add("Name");
        return fields;
    }
    internal static IReadOnlyList<string> Differences(WindowsElementSelector expected, WindowsElementSelector actual)
    {
        var result = Differences(expected, new WindowsSelectorPart(actual.AutomationId, actual.ControlType, actual.ClassName, actual.Name)).ToList();
        if (expected.FrameworkId.Length > 0 && expected.FrameworkId != actual.FrameworkId) result.Add("FrameworkId");
        if (expected.NativeControlId != null && expected.NativeControlId != actual.NativeControlId) result.Add("NativeControlId");
        if (expected.SiblingOrdinal != null && expected.SiblingOrdinal != actual.SiblingOrdinal) result.Add("SiblingOrdinal");
        if (expected.PreviousSiblingName != null && expected.PreviousSiblingName != actual.PreviousSiblingName) result.Add("PreviousSiblingName");
        if (expected.NextSiblingName != null && expected.NextSiblingName != actual.NextSiblingName) result.Add("NextSiblingName");
        if (expected.ScopeIsMain != actual.ScopeIsMain) result.Add("ScopeIsMain");
        if (expected.ContentScope != actual.ContentScope) result.Add("ContentScope");
        if (expected.ScopeClassName.Length > 0 && !ClassMatches(expected.ScopeClassName, actual.ScopeClassName)) result.Add("ScopeClassName");
        if (!expected.ScopeIsMain && expected.ScopeName.Length > 0 && expected.ScopeName != actual.ScopeName) result.Add("ScopeName");
        if (!expected.Web && !Chain(expected.Ancestors, actual.Ancestors)) result.Add("Ancestors");
        if (expected.Web && !WebChain(expected.WebAnchors, actual.WebAnchors)) result.Add("WebAnchors");
        if (expected.Web && !WebOriginMatches(expected, actual.WebHost)) result.Add("WebHost");
        return result;
    }
    internal static bool HasDiscriminator(WindowsElementSelector s) => s.NativeControlId != null || s.SiblingOrdinal != null || s.PreviousSiblingName != null || s.NextSiblingName != null;

    internal static WindowsElementSelector Disambiguate(WindowsElementSelector selected, IReadOnlyList<WindowsElementSelector> candidates)
    {
        var basic = selected with { NativeControlId = null, SiblingOrdinal = null, PreviousSiblingName = null, NextSiblingName = null };
        if (basic.Web || basic.Name.Length > 0 || basic.AutomationId.Length > 0) return basic;
        var matches = candidates.Where(c => Element(basic, c)).ToArray();
        bool Unique(WindowsElementSelector rule) => matches.Count(c => Element(rule, c)) == 1
            && matches.Single(c => Element(rule, c)).RuntimeId == selected.RuntimeId;
        if (Unique(basic)) return basic;
        if (selected.NativeControlId != null) {
            var rule = basic with { NativeControlId = selected.NativeControlId };
            if (Unique(rule)) return rule;
        }
        if (selected.SiblingOrdinal != null) {
            var rule = basic with { SiblingOrdinal = selected.SiblingOrdinal };
            if (Unique(rule)) return rule;
        }
        var label = basic with { PreviousSiblingName = selected.PreviousSiblingName, NextSiblingName = selected.NextSiblingName };
        return Unique(label) ? label : basic;
    }

    internal static WindowsElementSelector DisambiguateDuplicateNamed(WindowsElementSelector selected, IReadOnlyList<WindowsElementSelector> candidates)
    {
        var basic = selected with { NativeControlId = null, SiblingOrdinal = null, PreviousSiblingName = null, NextSiblingName = null };
        if (basic.Web) return basic;
        var matches = candidates.Where(c => Element(basic, c)).ToArray();
        if (matches.Length <= 1) return basic;
        bool Unique(WindowsElementSelector rule) => matches.Count(c => Element(rule, c)) == 1
            && matches.Single(c => Element(rule, c)).RuntimeId == selected.RuntimeId;
        if (selected.NativeControlId != null)
        {
            var rule = basic with { NativeControlId = selected.NativeControlId };
            if (Unique(rule)) return rule;
        }
        if (selected.SiblingOrdinal != null)
        {
            var rule = basic with { SiblingOrdinal = selected.SiblingOrdinal };
            if (Unique(rule)) return rule;
        }
        var label = basic with { PreviousSiblingName = selected.PreviousSiblingName, NextSiblingName = selected.NextSiblingName };
        if ((selected.PreviousSiblingName != null || selected.NextSiblingName != null) && Unique(label)) return label;
        var combined = basic with { SiblingOrdinal = selected.SiblingOrdinal, PreviousSiblingName = selected.PreviousSiblingName, NextSiblingName = selected.NextSiblingName };
        return Unique(combined) ? combined : basic;
    }

    private static readonly System.Globalization.CompareInfo TurkishCompare = System.Globalization.CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    internal static bool AppliesUnstableId(WindowsElementSelector selector)
        => selector.Web || string.Equals(selector.FrameworkId, "Chrome", StringComparison.OrdinalIgnoreCase);

    internal static bool TurkishStartsWithIgnoreCase(string text, string prefix)
        => TurkishCompare.IsPrefix(text, prefix, System.Globalization.CompareOptions.IgnoreCase);

    internal static bool TurkishContainsIgnoreCase(string text, string needle)
        => TurkishCompare.IndexOf(text, needle, System.Globalization.CompareOptions.IgnoreCase) >= 0;

    internal static bool UnstableWebId(string id)
    {
        if (id.Contains(':') || Guid.TryParse(id, out _)) return true;
        if (id.StartsWith("_-", StringComparison.Ordinal) || id.StartsWith("pve_", StringComparison.Ordinal)) return true;
        if (id.Contains('«') && id.Contains('»')) return true; // React 19 useId()
        if (Regex.IsMatch(id, @"^list_id_\d+_\d+$", RegexOptions.CultureInvariant)) return true; // VS Code dynamic list rows
        if (Regex.IsMatch(id, @"^dyn[-_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true; // Edge dynamic IDs
        if (Regex.IsMatch(id, @"^(radix|headlessui|mui|mantine|chakra|arco|el-id|rc-tabs|react-select)[-_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
        if (Regex.IsMatch(id, @"\d{5,}$", RegexOptions.CultureInvariant)) return true;
        string alnum = new string(id.Where(char.IsLetterOrDigit).ToArray());
        if (id.Length >= 16 && alnum.Length >= 14 && alnum.Any(char.IsLower) && HasRandomCasePattern(alnum)) return true;
        // Generated hashes (hex or base64url/nanoid) can also occur after a readable prefix (button-a91f23bc).
        return Regex.Split(id, @"[-_]").Any(piece =>
        {
            if (piece.Length >= 8 && piece.Count(Uri.IsHexDigit) * 4 >= piece.Length * 3) return true;
            if (piece.Length >= 10 && piece.Count(char.IsDigit) >= 2 && piece.Any(char.IsUpper) && piece.Any(char.IsLower)) return true;
            if (piece.Length >= 10 && piece.Count(char.IsDigit) >= 3 && piece.Any(char.IsLetter)) return true;
            return piece.Length >= 12 && piece.Any(char.IsLower) && HasRandomCasePattern(piece);
        });
    }

    private static bool HasRandomCasePattern(string piece)
    {
        int consecutiveUpper = 0, lowerToUpper = 0;
        for (int i = 1; i < piece.Length; i++)
        {
            if (char.IsUpper(piece[i - 1]) && char.IsUpper(piece[i])) consecutiveUpper++;
            if (char.IsLower(piece[i - 1]) && char.IsUpper(piece[i])) lowerToUpper++;
        }
        return consecutiveUpper >= 2 && lowerToUpper >= 2;
    }

    internal static string WebOrigin(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        if (uri.IsFile) return "file://";
        if (uri.Host.Length == 0) return "";
        // UriBuilder drops user info, path, query and fragment; Uri normalizes casing/default ports.
        return new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port).Uri.GetLeftPart(UriPartial.Authority);
    }

    internal static bool IsLoopbackOrigin(string? origin)
        => !string.IsNullOrEmpty(origin)
           && Uri.TryCreate(origin, UriKind.Absolute, out var uri)
           && uri.IsLoopback;

    internal static bool WebOriginMatches(WindowsElementSelector expected, string? actualOrigin)
    {
        if (string.IsNullOrEmpty(expected.WebHost)) return true;
        if (string.Equals(expected.WebHost, actualOrigin, StringComparison.Ordinal)) return true;
        if (expected.TabGuard?.Scope != WindowsWindowScope.OnlyListed
            && IsLoopbackOrigin(expected.WebHost)
            && IsLoopbackOrigin(actualOrigin)
            && Uri.TryCreate(expected.WebHost, UriKind.Absolute, out var expUri)
            && Uri.TryCreate(actualOrigin, UriKind.Absolute, out var actUri)
            && string.Equals(expUri.Scheme, actUri.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    internal static string? WebDocumentFingerprint(string? url)
    {
        // System.Uri treats a literal '?' in a file URI as part of the path on Windows.
        // Strip query/fragment before parsing; escaped %3F/%23 remain part of the path.
        int suffix = url?.IndexOfAny(new[] { '?', '#' }) ?? -1;
        if (suffix >= 0) url = url![..suffix];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.IsFile && uri.Host.Length == 0) return null;
        // Uri normalizes scheme/host, default ports, dot segments and escaping. Keep path case.
        string path = uri.AbsolutePath;
        if (uri.IsFile && path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]))
            path = "/" + char.ToUpperInvariant(path[0]) + path[1..];
        else if (uri.IsFile && path.Length >= 3 && path[0] == '/' && path[2] == ':' && char.IsAsciiLetter(path[1]))
            path = "/" + char.ToUpperInvariant(path[1]) + path[2..];
        string identity = uri.IsFile ? "file://" + uri.IdnHost.ToLowerInvariant() + path
            : new UriBuilder(uri.Scheme, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port).Uri.GetLeftPart(UriPartial.Authority) + path;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..16];
    }

    internal static bool ValidWebDocument(string? value) => value == null || value.Length == 16 && value.All(Uri.IsHexDigit);

    internal static bool MeaningfulWebAnchor(WindowsSelectorPart part)
        => part.ControlType != "Document" && (part.AutomationId.Length > 0 && !UnstableWebId(part.AutomationId)
            || !string.IsNullOrWhiteSpace(part.Name) && part.ControlType is "List" or "Table" or "DataGrid" or "Tree" or "Tab" or "Group" or "Form" or "Pane");

    internal static bool WebPart(WindowsSelectorPart expected, WindowsSelectorPart actual, WindowsElementSelector? rule = null)
    {
        if (expected.ControlType.Length > 0 && expected.ControlType != actual.ControlType) return false;
        if (expected.AutomationId.Length > 0 && !UnstableWebId(expected.AutomationId))
            return expected.AutomationId == actual.AutomationId;
        if (expected.ControlType != "Document" && string.IsNullOrWhiteSpace(expected.Name))
            return rule != null && string.IsNullOrWhiteSpace(actual.Name)
                && rule.SiblingOrdinal is > 0 && rule.WebAnchors is { Count: > 0 } && rule.WebAnchors.Any(MeaningfulWebAnchor);
        return expected.ControlType != "Document" && !string.IsNullOrWhiteSpace(expected.Name) && (rule == null ? expected.Name == actual.Name : WindowsNameRule.Matches(rule, actual.Name));
    }

    internal static bool WebChain(IReadOnlyList<WindowsSelectorPart>? expected, IReadOnlyList<WindowsSelectorPart>? actual)
    {
        if (expected == null || expected.Count == 0) return true;
        var meaningful = expected.Where(MeaningfulWebAnchor).ToArray();
        if (meaningful.Length == 0) return true;
        int index = 0;
        foreach (var part in actual ?? Array.Empty<WindowsSelectorPart>())
            if (WebPart(meaningful[index], part) && ++index == meaningful.Length) return true;
        return false;
    }

    private static bool WebElement(WindowsElementSelector expected, WindowsElementSelector actual)
        => actual.Web && actual.FrameworkId == "Chrome"
            && (WebOriginMatches(expected, actual.WebHost) || WindowsTabContext.WebDocumentDecision(expected, actual.WebDocument) == "matched-extra")
            && expected.ScopeIsMain == actual.ScopeIsMain && expected.ContentScope == actual.ContentScope
            && (expected.ScopeClassName.Length == 0 || ClassMatches(expected.ScopeClassName, actual.ScopeClassName))
            && (expected.ScopeIsMain || expected.ScopeName.Length == 0 || expected.ScopeName == actual.ScopeName)
            && WebPart(new(expected.AutomationId, expected.ControlType, "", expected.Name), new(actual.AutomationId, actual.ControlType, "", actual.Name), expected)
            && WebChain(expected.WebAnchors, actual.WebAnchors)
            && (expected.SiblingOrdinal == null || expected.SiblingOrdinal == actual.SiblingOrdinal);

    internal static bool DynamicNameSuffixMatches(string expected, string actual)
    {
        expected = WindowsNameRule.NormalizeName(expected);
        actual = WindowsNameRule.NormalizeName(actual);
        if (expected.Length < 2 || !TurkishStartsWithIgnoreCase(actual, expected)) return false;
        if (actual.Length == expected.Length) return true;
        var rest = actual.AsSpan(expected.Length).TrimStart();
        return rest.Length > 0
            && (rest[0] is ',' or '(' or '[' or '-' or '–' or '—' or '·' or '•' or ':' or '|' || char.IsDigit(rest[0]));
    }

    internal static bool CoreElement(WindowsElementSelector expected, WindowsElementSelector actual)
    {
        if (WindowsNameRule.Error(expected) != null) return false;
        if (expected.Web)
        {
            bool common = actual.Web && actual.FrameworkId == "Chrome"
                && (WebOriginMatches(expected, actual.WebHost) || WindowsTabContext.WebDocumentDecision(expected, actual.WebDocument) == "matched-extra")
                && expected.ScopeIsMain == actual.ScopeIsMain && expected.ContentScope == actual.ContentScope
                && (expected.ScopeClassName.Length == 0 || ClassMatches(expected.ScopeClassName, actual.ScopeClassName))
                && (expected.ScopeIsMain || expected.ScopeName.Length == 0 || expected.ScopeName == actual.ScopeName);
            if (!common) return false;
            if (WebPart(new(expected.AutomationId, expected.ControlType, "", expected.Name), new(actual.AutomationId, actual.ControlType, "", actual.Name), expected))
                return expected.SiblingOrdinal == null || expected.SiblingOrdinal == actual.SiblingOrdinal;
            return expected.NameMatch == WindowsNameMatch.Exact
                && expected.Name.Trim().Length >= 2
                && (expected.AutomationId.Length == 0 || UnstableWebId(expected.AutomationId))
                && actual.ControlType == expected.ControlType
                && DynamicNameSuffixMatches(expected.Name, actual.Name);
        }
        bool hasCore = IdentifyingId(expected).Length > 0
            || (WindowsNameRule.UsesName(expected) && !string.IsNullOrWhiteSpace(WindowsNameRule.Pattern(expected)));
        if (!hasCore) return false;
        string expectedClass = IdentifyingId(expected).Length > 0 ? "" : expected.ClassName;
        string expectedName = expected.ScopeIsMain && expected.ControlType == "Window" && expected.Ancestors.Count == 0 ? "" : expected.Name;
        if (Part(new(expected.AutomationId, expected.ControlType, expectedClass, expectedName),
                new(actual.AutomationId, actual.ControlType, actual.ClassName, actual.Name), expected)
            && (expected.FrameworkId.Length == 0 || expected.FrameworkId == actual.FrameworkId)
            && expected.ScopeIsMain == actual.ScopeIsMain
            && expected.ContentScope == actual.ContentScope
            && (expected.ScopeClassName.Length == 0 || ClassMatches(expected.ScopeClassName, actual.ScopeClassName))
            && (expected.ScopeIsMain || expected.ScopeName.Length == 0 || expected.ScopeName == actual.ScopeName))
            return true;
        return expected.FrameworkId == "Chrome"
            && expected.NameMatch == WindowsNameMatch.Exact
            && expected.Name.Trim().Length >= 2
            && (expected.AutomationId.Length == 0 || UnstableWebId(expected.AutomationId))
            && actual.ControlType == expected.ControlType
            && actual.FrameworkId == expected.FrameworkId
            && expected.ScopeIsMain == actual.ScopeIsMain
            && expected.ContentScope == actual.ContentScope
            && DynamicNameSuffixMatches(expected.Name, actual.Name);
    }

    internal static int ContextScore(WindowsElementSelector expected, WindowsElementSelector actual)
    {
        int score = 0;
        if (expected.Web)
        {
            var anchors = (expected.WebAnchors ?? Array.Empty<WindowsSelectorPart>()).Where(MeaningfulWebAnchor).ToArray();
            var actualAnchors = actual.WebAnchors ?? Array.Empty<WindowsSelectorPart>();
            int ordered = 0;
            if (anchors.Length > 0 && actualAnchors.Count > 0)
            {
                foreach (var a in actualAnchors)
                {
                    if (ordered < anchors.Length && WebPart(anchors[ordered], a)) ordered++;
                }
                score += ordered * 10;
                int unordered = anchors.Count(e => actualAnchors.Any(a => WebPart(e, a)));
                score += unordered * 3;
            }
            if (expected.PreviousSiblingName != null && expected.PreviousSiblingName == actual.PreviousSiblingName) score += 6;
            if (expected.NextSiblingName != null && expected.NextSiblingName == actual.NextSiblingName) score += 6;
            if (expected.SiblingOrdinal != null && expected.SiblingOrdinal == actual.SiblingOrdinal) score += 5;
            if (!string.IsNullOrWhiteSpace(expected.AriaRole) && string.Equals(expected.AriaRole, actual.AriaRole, StringComparison.OrdinalIgnoreCase)) score += 4;
            if (!string.IsNullOrWhiteSpace(expected.HelpText) && string.Equals(expected.HelpText, actual.HelpText, StringComparison.Ordinal)) score += 8;
            if (!string.IsNullOrWhiteSpace(expected.FullDescription) && string.Equals(expected.FullDescription, actual.FullDescription, StringComparison.Ordinal)) score += 8;
            if (expected.LandmarkType is > 0 && expected.LandmarkType == actual.LandmarkType) score += 4;
            return score;
        }
        if (expected.Ancestors.Count > 0 && actual.Ancestors.Count > 0)
        {
            int ordered = 0;
            foreach (var a in actual.Ancestors)
            {
                if (ordered < expected.Ancestors.Count && Part(expected.Ancestors[ordered], a)) ordered++;
            }
            score += ordered * 10;
        }
        if (expected.ClassName.Length > 0 && ClassMatches(expected.ClassName, actual.ClassName)) score += 4;
        if (expected.NativeControlId != null && expected.NativeControlId == actual.NativeControlId) score += 20;
        if (expected.PreviousSiblingName != null && expected.PreviousSiblingName == actual.PreviousSiblingName) score += 8;
        if (expected.NextSiblingName != null && expected.NextSiblingName == actual.NextSiblingName) score += 8;
        if (expected.SiblingOrdinal != null && expected.SiblingOrdinal == actual.SiblingOrdinal) score += 5;
        return score;
    }

    internal static IReadOnlyList<T> SelectByFunnel<T>(WindowsElementSelector expected,
        IReadOnlyList<(T Item, WindowsElementSelector Actual)> strictMatches,
        IReadOnlyList<(T Item, WindowsElementSelector Actual)> coreMatches, out string stage)
    {
        if (strictMatches.Count >= 1)
        {
            stage = "strict";
            return strictMatches.Select(x => x.Item).ToArray();
        }
        if (coreMatches.Count == 0)
        {
            stage = "absent";
            return Array.Empty<T>();
        }
        if (coreMatches.Count == 1)
        {
            stage = "core-unique";
            return new[] { coreMatches[0].Item };
        }
        var scored = coreMatches.Select(x => (x.Item, Score: ContextScore(expected, x.Actual))).ToArray();
        int maxScore = scored.Max(x => x.Score);
        if (maxScore > 0)
        {
            var winners = scored.Where(x => x.Score == maxScore).ToArray();
            if (winners.Length == 1)
            {
                stage = "tie-breaker";
                return new[] { winners[0].Item };
            }
        }
        stage = "ambiguous";
        return coreMatches.Select(x => x.Item).ToArray();
    }

    internal static bool Part(WindowsSelectorPart expected, WindowsSelectorPart actual, WindowsElementSelector? rule = null)
    {
        if (expected.ControlType.Length > 0 && !string.Equals(expected.ControlType, actual.ControlType, StringComparison.Ordinal)) return false;
        if (expected.ClassName.Length > 0 && !ClassMatches(expected.ClassName, actual.ClassName)) return false;
        bool unstable = rule != null && AppliesUnstableId(rule) && UnstableWebId(expected.AutomationId);
        if (!unstable && IdentifyingId(expected.AutomationId, expected.ControlType, expected.Name).Length > 0)
            return string.Equals(expected.AutomationId, actual.AutomationId, StringComparison.Ordinal);
        if (expected.AutomationId.Length > 0
            && !unstable
            && !VolatileNumericListId(expected.ControlType, expected.AutomationId, expected.Name)
            && !string.Equals(expected.AutomationId, actual.AutomationId, StringComparison.Ordinal)) return false;
        // Chromium's root view is named after the current page title ("YouTube - Ses çalınıyor - Microsoft Edge"),
        // which changes while the page plays or navigates; like the main window title it is not identity.
        if (expected.ClassName == "BrowserRootView") return true;
        return rule == null ? expected.Name.Length == 0 || string.Equals(WindowsNameRule.NormalizeName(expected.Name), WindowsNameRule.NormalizeName(actual.Name), StringComparison.Ordinal)
            : !WindowsNameRule.UsesName(rule) || WindowsNameRule.Matches(rule, actual.Name);
    }

    // Chromium/Edge browser UI exposes its views class id ("view_1044") as AutomationId; every bookmark button
    // shares one. Such an id still has to match, but it does not identify the element: the name must decide.
    internal static bool ChromiumViewId(string id) => Regex.IsMatch(id, @"^view_\d+$", RegexOptions.CultureInvariant);

    internal static bool NonIdentifyingId(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (ChromiumViewId(id)) return true;
        if (id is "base" or "arrowBase" or "ContentTextBlock" or "InternalExpander" or "SettingsButton") return true;
        if (Regex.IsMatch(id, @"^Layer_\d+$", RegexOptions.CultureInvariant)) return true;
        if (id.EndsWith(".QAction", StringComparison.Ordinal)
            || id.EndsWith(".QToolButton", StringComparison.Ordinal)
            || id.EndsWith(".QPushButton", StringComparison.Ordinal))
            return true;
        return false;
    }

    // File Explorer (DirectUI UIItem) and virtualized lists expose row index ("0", "1", "2") as AutomationId.
    // When a list/tree/data item has a pure-numeric AutomationId AND a meaningful Name, match by Name instead.
    internal static bool VolatileNumericListId(string controlType, string automationId, string name)
        => controlType is "ListItem" or "TreeItem" or "DataItem"
            && automationId.Length > 0
            && !string.IsNullOrWhiteSpace(name)
            && automationId.All(char.IsAsciiDigit);

    internal static string IdentifyingId(string id) => NonIdentifyingId(id) ? "" : id;
    internal static string IdentifyingId(string id, string controlType, string name)
        => NonIdentifyingId(id) || VolatileNumericListId(controlType, id, name) ? "" : id;
    internal static string IdentifyingId(WindowsElementSelector selector)
        => (AppliesUnstableId(selector) && UnstableWebId(selector.AutomationId))
            ? ""
            : IdentifyingId(selector.AutomationId, selector.ControlType, WindowsNameRule.Pattern(selector));

    // These framework window-class suffixes contain per-domain/per-window generated ids.
    // Normalization is only semantic matching *inside an independently pinned target*;
    // native root identity validation remains exact in WindowsUiaDriver.ValidateTarget.
    internal static bool ClassMatches(string expected, string actual)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal)) return true;
        static string Family(string value) {
            if (value.StartsWith("WindowsForms10.", StringComparison.Ordinal)) {
                int separator = value.IndexOf(".app.", StringComparison.Ordinal);
                if (separator > 0) return value[..separator];
            }
            if (value.StartsWith("HwndWrapper[", StringComparison.Ordinal) && value.EndsWith(']')) {
                int separator = value.LastIndexOf(';');
                if (separator > 0 && Guid.TryParse(value[(separator + 1)..^1], out _)) return value[..separator];
            }
            return value;
        }
        return Family(expected) == Family(actual);
    }

    internal static bool Chain(IReadOnlyList<WindowsSelectorPart> expected, IReadOnlyList<WindowsSelectorPart> actual)
    {
        if (expected.Count != actual.Count) return false;
        for (int i = 0; i < expected.Count; i++) if (!Part(expected[i], actual[i])) return false;
        return true;
    }

    internal static bool Element(WindowsElementSelector expected, WindowsElementSelector actual)
        => WindowsNameRule.Error(expected) == null && (expected.Web ? WebElement(expected, actual) : Part(new(expected.AutomationId, expected.ControlType, expected.ClassName,
                    expected.ScopeIsMain && expected.ControlType == "Window" && expected.Ancestors.Count == 0 ? "" : expected.Name),
                new(actual.AutomationId, actual.ControlType, actual.ClassName, actual.Name), expected)
            && (expected.FrameworkId.Length == 0 || expected.FrameworkId == actual.FrameworkId)
            && expected.ScopeIsMain == actual.ScopeIsMain
            && expected.ContentScope == actual.ContentScope
            && (expected.ScopeClassName.Length == 0 || ClassMatches(expected.ScopeClassName, actual.ScopeClassName))
            && (expected.ScopeIsMain || expected.ScopeName.Length == 0 || expected.ScopeName == actual.ScopeName)
            && Chain(expected.Ancestors, actual.Ancestors)
            && (expected.NativeControlId == null || expected.NativeControlId == actual.NativeControlId)
            && (expected.SiblingOrdinal == null || expected.SiblingOrdinal == actual.SiblingOrdinal)
            && (expected.PreviousSiblingName == null || expected.PreviousSiblingName == actual.PreviousSiblingName)
            && (expected.NextSiblingName == null || expected.NextSiblingName == actual.NextSiblingName));
}
