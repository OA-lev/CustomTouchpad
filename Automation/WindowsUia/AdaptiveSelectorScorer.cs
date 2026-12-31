using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

internal readonly record struct AdaptiveScoreDetail(
    double EffectiveScore,
    double AvailableWeight,
    double RawWeightedSum,
    bool UsedVisualBoost);

internal readonly record struct AdaptiveSelectionResult<T>(
    bool Accepted,
    T? Winner,
    string Stage,
    double Top1Score,
    double Top2Score,
    string Reason);

internal static class AdaptiveSelectorScorer
{
    internal const double ShrinkageMass = 20.0;
    internal const double MinAcceptScore = 75.0;
    internal const double CrossModalMinScore = 55.0;
    internal const double MinVisualNcc = 0.88;
    internal const double VisualWeight = 30.0;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Regex MultiSpace = new(@"\s+", RegexOptions.Compiled);

    internal static bool CompatibleControlType(string expectedType, string actualType)
    {
        if (string.IsNullOrEmpty(expectedType) || string.Equals(expectedType, actualType, StringComparison.Ordinal))
            return true;
        if (expectedType is "Button" or "MenuItem" or "Hyperlink" or "SplitButton"
            && actualType is "Button" or "MenuItem" or "Hyperlink" or "SplitButton")
            return true;
        if (expectedType is "ListItem" or "TreeItem" or "DataItem"
            && actualType is "ListItem" or "TreeItem" or "DataItem")
            return true;
        return false;
    }

    internal static bool IsSemanticContainer(string controlType) => controlType is
        "Window" or "Dialog" or "ToolBar" or "Tab" or "Menu" or "MenuBar"
        or "NavigationView" or "List" or "Table" or "Tree" or "Document"
        or "Header" or "StatusBar" or "DataGrid";

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return MultiSpace.Replace(value.Trim().ToLower(Turkish), " ");
    }

    private static string NormalizeInvariant(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return MultiSpace.Replace(value.Trim().ToLowerInvariant(), " ");
    }

    internal static double TextSimilarity(string? expected, string? actual)
    {
        double tr = ComputeNormalizedSimilarity(Normalize(expected), Normalize(actual));
        if (tr >= 1.0) return 1.0;
        double inv = ComputeNormalizedSimilarity(NormalizeInvariant(expected), NormalizeInvariant(actual));
        return Math.Max(tr, inv);
    }

    private static double ComputeNormalizedSimilarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0.0;
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;

        int minLen = Math.Min(a.Length, b.Length);
        int maxLen = Math.Max(a.Length, b.Length);
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)
            || a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
        {
            return Math.Clamp(0.70 + 0.25 * (minLen / (double)maxLen), 0.0, 0.99);
        }

        // Token Jaccard (0.60)
        var tokensA = a.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var tokensB = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        int tokenInter = tokensA.Count(t => tokensB.Contains(t));
        int tokenUnion = tokensA.Count + tokensB.Count - tokenInter;
        double jaccard = tokenUnion > 0 ? (double)tokenInter / tokenUnion : 0.0;

        // Character Bigram Dice (0.40)
        double dice = 0.0;
        if (a.Length >= 2 && b.Length >= 2)
        {
            var bgA = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < a.Length - 1; i++)
            {
                string g = a.Substring(i, 2);
                bgA[g] = bgA.TryGetValue(g, out int c) ? c + 1 : 1;
            }
            int inter = 0;
            for (int i = 0; i < b.Length - 1; i++)
            {
                string g = b.Substring(i, 2);
                if (bgA.TryGetValue(g, out int c) && c > 0)
                {
                    inter++;
                    bgA[g] = c - 1;
                }
            }
            dice = (2.0 * inter) / ((a.Length - 1) + (b.Length - 1));
        }

        return Math.Clamp(0.60 * jaccard + 0.40 * dice, 0.0, 1.0);
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    internal static AdaptiveScoreDetail ScoreCandidate(
        WindowsElementSelector expected,
        WindowsElementSelector actual,
        NormalizedRect? expectedRel = null,
        NormalizedRect? actualRel = null,
        double? visualNcc = null)
    {
        double wAvail = 0.0;
        double weightedSum = 0.0;

        // Signal 1: stable AutomationId (35)
        string expId = WindowsSelectorMatching.IdentifyingId(expected);
        if (expId.Length > 0)
        {
            wAvail += 35.0;
            string actId = actual.AutomationId ?? "";
            double s = 0.0;
            if (string.Equals(expId, actId, StringComparison.Ordinal))
            {
                s = 1.0;
            }
            else
            {
                int pref = CommonPrefixLength(expId, actId);
                if (pref >= 4 && pref >= Math.Min(expId.Length, actId.Length) / 2)
                    s = 20.0 / 35.0;
            }
            weightedSum += 35.0 * s;
        }

        // Signal 2: semantic Name / HelpText (30)
        string expName = WindowsNameRule.Pattern(expected);
        bool hasName = !string.IsNullOrWhiteSpace(expName);
        bool hasHelp = !string.IsNullOrWhiteSpace(expected.HelpText);
        if (hasName || hasHelp)
        {
            wAvail += 30.0;
            double nameSim = hasName ? TextSimilarity(expName, actual.Name) : 0.0;
            double helpSim = hasHelp ? TextSimilarity(expected.HelpText, actual.HelpText) : 0.0;
            double s = hasName && hasHelp
                ? Math.Max(nameSim, 0.75 * nameSim + 0.25 * helpSim)
                : (hasName ? nameSim : helpSim);
            weightedSum += 30.0 * s;
        }

        // Signal 3: anchor / neighbor consistency (20)
        int anchorCount = 0;
        double anchorSum = 0.0;
        if (!string.IsNullOrWhiteSpace(expected.PreviousSiblingName))
        {
            anchorCount++;
            anchorSum += TextSimilarity(expected.PreviousSiblingName, actual.PreviousSiblingName);
        }
        if (!string.IsNullOrWhiteSpace(expected.NextSiblingName))
        {
            anchorCount++;
            anchorSum += TextSimilarity(expected.NextSiblingName, actual.NextSiblingName);
        }
        if (!string.IsNullOrWhiteSpace(expected.AriaRole))
        {
            anchorCount++;
            anchorSum += string.Equals(expected.AriaRole, actual.AriaRole, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.0;
        }
        if (expected.WebAnchors is { Count: > 0 })
        {
            var meaningful = expected.WebAnchors.Where(a => !string.IsNullOrWhiteSpace(a.Name) || !string.IsNullOrWhiteSpace(a.AutomationId)).ToArray();
            if (meaningful.Length > 0)
            {
                var actAnchors = actual.WebAnchors ?? new List<WindowsSelectorPart>();
                int matched = meaningful.Count(ea => actAnchors.Any(aa =>
                    string.Equals(ea.ControlType, aa.ControlType, StringComparison.Ordinal)
                    && ((ea.AutomationId.Length > 0 && string.Equals(ea.AutomationId, aa.AutomationId, StringComparison.Ordinal))
                        || (!string.IsNullOrWhiteSpace(ea.Name) && TextSimilarity(ea.Name, aa.Name) >= 0.7))));
                anchorCount++;
                anchorSum += (double)matched / meaningful.Length;
            }
        }
        if (anchorCount > 0)
        {
            wAvail += 20.0;
            weightedSum += 20.0 * (anchorSum / anchorCount);
        }

        // Signal 4: skip-level semantic ancestors + relative geometry (15)
        var expAnc = (expected.Ancestors ?? new List<WindowsSelectorPart>())
            .Where(a => IsSemanticContainer(a.ControlType)).ToArray();
        var actAnc = (actual.Ancestors ?? new List<WindowsSelectorPart>())
            .Where(a => IsSemanticContainer(a.ControlType)).ToArray();
        bool hasAnc = expAnc.Length > 0;
        bool hasGeo = expectedRel != null && actualRel != null;
        if (hasAnc || hasGeo)
        {
            wAvail += 15.0;
            double ancSim = 0.0;
            if (hasAnc)
            {
                int matched = expAnc.Count(ea => actAnc.Any(aa =>
                    string.Equals(ea.ControlType, aa.ControlType, StringComparison.Ordinal)
                    && (string.IsNullOrWhiteSpace(ea.Name) || TextSimilarity(ea.Name, aa.Name) >= 0.7)));
                ancSim = (double)matched / expAnc.Length;
            }
            double geoSim = 0.0;
            if (hasGeo)
            {
                double ecx = expectedRel!.X + expectedRel.Width * 0.5;
                double ecy = expectedRel.Y + expectedRel.Height * 0.5;
                double acx = actualRel!.X + actualRel.Width * 0.5;
                double acy = actualRel.Y + actualRel.Height * 0.5;
                double dist = Math.Sqrt((ecx - acx) * (ecx - acx) + (ecy - acy) * (ecy - acy));
                geoSim = Math.Clamp(1.0 - dist * 3.0, 0.0, 1.0);
            }
            double s = hasAnc && hasGeo ? (0.60 * ancSim + 0.40 * geoSim) : (hasAnc ? ancSim : geoSim);
            weightedSum += 15.0 * s;
        }

        // Cross-modal visual evidence (+30)
        bool usedVisual = false;
        if (visualNcc is { } ncc && ncc >= MinVisualNcc)
        {
            wAvail += VisualWeight;
            weightedSum += VisualWeight * Math.Clamp(ncc, 0.0, 1.0);
            usedVisual = true;
        }

        if (wAvail <= 0.0)
            return new(0.0, 0.0, 0.0, usedVisual);

        double denom = wAvail + ShrinkageMass * Math.Max(0.0, 1.0 - (wAvail / 100.0));
        double sEff = Math.Clamp(100.0 * (weightedSum / denom), 0.0, 100.0);
        return new(sEff, wAvail, weightedSum, usedVisual);
    }

    internal static bool PassesMarginGate(double top1, double top2, int candidateCount)
    {
        if (top1 < MinAcceptScore) return false;
        if (candidateCount <= 1 || top2 <= 0.0) return true;
        double reqDelta = Math.Max(10.0, 0.18 * top1);
        double ratio = top1 / Math.Max(top2, 1.0);
        return (top1 - top2) >= reqDelta && ratio >= 1.22;
    }

    internal static AdaptiveSelectionResult<T> SelectBestAdaptive<T>(
        WindowsElementSelector expected,
        IReadOnlyList<(T Item, WindowsElementSelector Actual, NormalizedRect? RelBounds)> candidates,
        NormalizedRect? expectedRel = null,
        Func<T, double?>? verifyVisualNcc = null)
    {
        if (candidates.Count == 0)
            return new(false, default, "adaptive-empty", 0.0, 0.0, "no-candidates");

        var scored = candidates
            .Select(c => (c.Item, c.Actual, c.RelBounds, Score: ScoreCandidate(expected, c.Actual, expectedRel, c.RelBounds)))
            .OrderByDescending(x => x.Score.EffectiveScore)
            .ToArray();

        var top1 = scored[0];
        double top2Score = scored.Length > 1 ? scored[1].Score.EffectiveScore : 0.0;

        if (PassesMarginGate(top1.Score.EffectiveScore, top2Score, scored.Length))
            return new(true, top1.Item, "adaptive-bayesian", top1.Score.EffectiveScore, top2Score, "accepted");

        if (top1.Score.EffectiveScore >= CrossModalMinScore
            && top1.Score.EffectiveScore < MinAcceptScore
            && verifyVisualNcc != null)
        {
            double? ncc = verifyVisualNcc(top1.Item);
            if (ncc is { } v && v >= MinVisualNcc)
            {
                var boosted = ScoreCandidate(expected, top1.Actual, expectedRel, top1.RelBounds, visualNcc: v);
                if (PassesMarginGate(boosted.EffectiveScore, top2Score, scored.Length))
                    return new(true, top1.Item, "adaptive-cross-modal", boosted.EffectiveScore, top2Score, "cross-modal-accepted");
            }
        }

        string reason = top1.Score.EffectiveScore < MinAcceptScore ? "below-threshold" : "margin-too-narrow";
        return new(false, default, "adaptive-rejected", top1.Score.EffectiveScore, top2Score, reason);
    }
}
