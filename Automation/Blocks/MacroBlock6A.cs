#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

/// <summary>
/// Faz 1A: Dinamik ve uzun süreli bekleme yardımcıları.
/// Geriye dönük uyum için düz tamsayı metinler milisaniye (0–86.400.000 ms),
/// "s:" önekli metinler saniye ifadesi (ör. "s:{{kalan_sn}} + 5") olarak yorumlanır.
/// </summary>
internal static class MacroDelay
{
    internal const int MaxSeconds = 86_400; // 24 saat
    internal const int MaxMilliseconds = MaxSeconds * 1000;
    internal const int SliceMs = 250;

    internal static bool IsValidDefinition(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        if (trimmed.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
        {
            string expr = trimmed[2..].Trim();
            if (expr.Length is < 1 or > 256) return false;
            if (expr.Contains("{{", StringComparison.Ordinal)) return true;
            return TryEvaluateSeconds(expr, out double sec) && double.IsFinite(sec) && sec is >= 0 and <= MaxSeconds;
        }
        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
            && ms is >= 0 and <= MaxMilliseconds;
    }

    internal static bool TryParseMilliseconds(string? text, out int ms, out string error)
    {
        ms = 0;
        error = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Bekleme süresi boş.";
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
        {
            string expr = trimmed[2..].Trim();
            if (!TryEvaluateSeconds(expr, out double sec) || !double.IsFinite(sec) || sec < 0 || sec > MaxSeconds)
            {
                error = "Bekleme süresi geçersiz veya sınır dışı (0–86400 sn).";
                return false;
            }
            ms = (int)Math.Round(sec * 1000.0);
            return true;
        }

        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out ms)
            && ms is >= 0 and <= MaxMilliseconds)
            return true;

        ms = 0;
        error = "Bekleme süresi geçersiz (0–86400000 ms).";
        return false;
    }

    private static bool TryEvaluateSeconds(string expr, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(expr) || expr.Length > 256) return false;
        if (MacroBlock5.TryNumber(expr, out seconds)) return true;
        try
        {
            seconds = MacroBlock5.Eval(expr);
            return double.IsFinite(seconds);
        }
        catch
        {
            seconds = 0;
            return false;
        }
    }

    internal static string FormatTitle(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Wait";
        string trimmed = text.Trim();
        if (trimmed.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
            return "Wait " + trimmed[2..].Trim() + " s";
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
            return $"Wait {ms / 1000.0:0.###} s";
        return "Wait";
    }

    internal static string ToEditableSecondsText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "1";
        string trimmed = text.Trim();
        if (trimmed.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
            return trimmed[2..].Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
            return (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        return "1";
    }

    internal static string FromEditableSecondsText(string? raw)
    {
        string expr = (raw ?? "").Trim();
        if (expr.Length == 0) return "1000";
        if (expr.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
            expr = expr[2..].Trim();
        if (expr.Length == 0) return "1000";
        if (!expr.Contains("{{", StringComparison.Ordinal)
            && double.TryParse(expr.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)
            && double.IsFinite(sec)
            && sec is >= 0 and <= MaxSeconds)
        {
            int ms = (int)Math.Round(sec * 1000.0);
            return ms.ToString(CultureInfo.InvariantCulture);
        }
        return "s:" + expr;
    }

    internal static async Task WaitAsync(int ms, CancellationToken token)
    {
        if (ms <= 0)
        {
            token.ThrowIfCancellationRequested();
            return;
        }
        long startTicks = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / freq;
            double remainingMs = ms - elapsedMs;
            if (remainingMs <= 0) return;
            int slice = (int)Math.Min(SliceMs, Math.Ceiling(remainingMs));
            await Task.Delay(slice, token).ConfigureAwait(false);
        }
    }

    internal static void WaitBlocking(int ms, CancellationToken token)
    {
        if (ms <= 0)
        {
            token.ThrowIfCancellationRequested();
            return;
        }
        long startTicks = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / freq;
            double remainingMs = ms - elapsedMs;
            if (remainingMs <= 0) return;
            int slice = (int)Math.Min(SliceMs, Math.Ceiling(remainingMs));
            if (token.WaitHandle.WaitOne(slice))
                token.ThrowIfCancellationRequested();
        }
    }
}

/// <summary>
/// Faz 1A yerel komutu: text.parse (süre/saniye, sayı, regex, iki metin arası).
/// </summary>
internal static class MacroBlock6A
{
    internal const string ModeDurationRemaining = "Süre → kalan saniye";
    internal const string ModeDurationFirst = "Süre → saniye (ilk)";
    internal const string ModeDurationLast = "Süre → saniye (son)";
    internal const string ModeNumber = "Sayı";
    internal const string ModeRegex = "Regex";
    internal const string ModeBetween = "İki metin arası";

    internal static readonly string[] Modes =
    {
        ModeDurationRemaining,
        ModeDurationFirst,
        ModeDurationLast,
        ModeNumber,
        ModeRegex,
        ModeBetween
    };

    internal static readonly SystemCommandInfo[] Commands =
    {
        new(
            "text.parse",
            "Text",
            "Extract data from text",
            "Extracts a duration (seconds), number, regex match, or text between two markers.",
            new[]
            {
                new SystemCommandParam("input", "Text", "text", true),
                new SystemCommandParam("mode", "Mode", "choice", true, Modes),
                new SystemCommandParam("pattern", "Pattern / start marker", "text", false),
                new SystemCommandParam("endPattern", "End marker", "text", false),
                new SystemCommandParam("fallback", "Default if not found", "text", false)
            })
    };

    private static readonly Regex DurationRegex = new(
        @"(?<hms>\b\d{1,2}:\d{2}:\d{2}\b)|(?<ms>\b\d{1,3}:\d{2}\b)|(?<txt>(?:\b\d+\s*(?:saat|sa|hr|h)\b\s*)+(?:\b\d+\s*(?:dakika|dak|dk|min|m)\b\s*)?(?:\b\d+\s*(?:saniye|san|sn|sec|s)\b)?|(?:\b\d+\s*(?:dakika|dak|dk|min|m)\b\s*)(?:\b\d+\s*(?:saniye|san|sn|sec|s)\b)?|\b\d+\s*(?:saniye|san|sn|sec|s)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex HourPart = new(@"\b(\d+)\s*(?:saat|sa|hr|h)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex MinPart = new(@"\b(\d+)\s*(?:dakika|dak|dk|min|m)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SecPart = new(@"\b(\d+)\s*(?:saniye|san|sn|sec|s)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NumberRegex = new(
        @"-?\d{1,3}(?:[.,]\d{3})+(?:[.,]\d+)?|-?\d+(?:[.,]\d+)?",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    internal static bool Handles(string id) => id == "text.parse";
    internal static string? OutputPrefix(string id) => id == "text.parse" ? "değer" : null;

    internal static Task<AutomationActionResult> Execute(
        AutomationStep step,
        SystemCommandCall call,
        MacroValues values,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string input = call.Args.GetValueOrDefault("input", "");
        string mode = call.Args.GetValueOrDefault("mode", ModeDurationRemaining);
        string pattern = call.Args.GetValueOrDefault("pattern", "");
        string endPattern = call.Args.GetValueOrDefault("endPattern", "");
        string fallback = call.Args.GetValueOrDefault("fallback", "");

        if (string.IsNullOrEmpty(step.Output))
            throw new InvalidDataException("Missing output variable name.");

        string parsed = ParseText(input, mode, pattern, endPattern, fallback);
        values.Set(step.Output, parsed);
        return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "Parsed text: " + parsed)
        {
            Value = parsed
        });
    }

    internal static string ParseText(string input, string mode, string pattern, string endPattern, string fallback)
    {
        string text = input ?? "";
        string? found = mode switch
        {
            ModeDurationRemaining or ModeDurationFirst or ModeDurationLast => ParseDuration(text, mode),
            ModeNumber => ParseNumber(text),
            ModeRegex => ParseRegex(text, pattern),
            ModeBetween => ParseBetween(text, pattern, endPattern),
            _ => throw new InvalidDataException("Unsupported parse mode: " + mode)
        };

        if (found != null) return found;
        if (!string.IsNullOrEmpty(fallback)) return fallback;
        throw new InvalidDataException("Could not extract expected value from text.");
    }

    private static string? ParseDuration(string input, string mode)
    {
        var durations = new List<long>();
        foreach (Match m in DurationRegex.Matches(input))
        {
            if (m.Groups["hms"].Success)
            {
                var parts = m.Value.Split(':');
                if (parts.Length == 3
                    && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long h)
                    && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long min)
                    && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long s))
                {
                    durations.Add(h * 3600 + min * 60 + s);
                }
            }
            else if (m.Groups["ms"].Success)
            {
                var parts = m.Value.Split(':');
                if (parts.Length == 2
                    && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long min)
                    && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long s))
                {
                    durations.Add(min * 60 + s);
                }
            }
            else if (m.Groups["txt"].Success)
            {
                long total = 0;
                bool any = false;
                var hm = HourPart.Match(m.Value);
                if (hm.Success && long.TryParse(hm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long h))
                {
                    total += h * 3600;
                    any = true;
                }
                var mm = MinPart.Match(m.Value);
                if (mm.Success && long.TryParse(mm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long min))
                {
                    total += min * 60;
                    any = true;
                }
                var sm = SecPart.Match(m.Value);
                if (sm.Success && long.TryParse(sm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long s))
                {
                    total += s;
                    any = true;
                }
                if (any) durations.Add(total);
            }
        }

        if (durations.Count == 0) return null;
        long result = mode switch
        {
            ModeDurationFirst => durations[0],
            ModeDurationLast => durations[^1],
            ModeDurationRemaining => durations.Count >= 2 ? Math.Max(0, durations[^1] - durations[0]) : durations[0],
            _ => durations[0]
        };
        return result.ToString(CultureInfo.InvariantCulture);
    }

    private static string? ParseNumber(string input)
    {
        var m = NumberRegex.Match(input);
        if (!m.Success) return null;
        string raw = m.Value;
        bool negative = raw.StartsWith('-');
        if (negative) raw = raw[1..];

        int lastDot = raw.LastIndexOf('.');
        int lastComma = raw.LastIndexOf(',');
        string normalized;

        if (lastDot >= 0 && lastComma >= 0)
        {
            // İki ayırıcı da varsa en sondaki ondalık ayırıcıdır.
            if (lastComma > lastDot)
                normalized = raw.Replace(".", "").Replace(',', '.');
            else
                normalized = raw.Replace(",", "");
        }
        else if (lastComma >= 0)
        {
            int count = CountChar(raw, ',');
            normalized = count > 1 ? raw.Replace(",", "") : raw.Replace(',', '.');
        }
        else if (lastDot >= 0)
        {
            int count = CountChar(raw, '.');
            if (count > 1)
                normalized = raw.Replace(".", "");
            else
            {
                int digitsAfter = raw.Length - lastDot - 1;
                normalized = digitsAfter == 3 && raw.Length >= 5 && !raw.StartsWith("0.", StringComparison.Ordinal)
                    ? raw.Replace(".", "")
                    : raw;
            }
        }
        else
        {
            normalized = raw;
        }

        if (negative) normalized = "-" + normalized;
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            return null;
        value = Math.Round(value, 10);
        if (value == 0) value = 0;
        return value.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static int CountChar(string s, char c)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
            if (s[i] == c) n++;
        return n;
    }

    private static string? ParseRegex(string input, string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            throw new InvalidDataException("Regex pattern cannot be empty.");
        var m = Regex.Match(input, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        if (!m.Success) return null;
        return m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
    }

    private static string? ParseBetween(string input, string startMarker, string endMarker)
    {
        if (string.IsNullOrEmpty(startMarker))
            throw new InvalidDataException("Start marker cannot be empty.");
        int startIdx = input.IndexOf(startMarker, StringComparison.Ordinal);
        if (startIdx < 0) return null;
        int from = startIdx + startMarker.Length;
        if (string.IsNullOrEmpty(endMarker))
            return input[from..].Trim();
        int endIdx = input.IndexOf(endMarker, from, StringComparison.Ordinal);
        if (endIdx < 0) return null;
        return input[from..endIdx].Trim();
    }
}
