#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

/// <summary>
/// Faz 1B yerel komutu: screen.readText (Ekran Hedefi veya görsel çapa + ofset bölgesinden Windows OCR).
/// </summary>
internal static class MacroBlock6B
{
    internal const string AnchorModeDirect = "Doğrudan hedef bölgesi";
    internal const string AnchorModeVisualOffset = "Görsel çapa + ofset";

    internal static readonly string[] AnchorModes =
    {
        AnchorModeDirect,
        AnchorModeVisualOffset
    };

    internal static readonly SystemCommandInfo[] Commands =
    {
        new(
            "screen.readText",
            "Screen & Vision",
            "Read text from screen",
            "Reads text using Windows OCR from an image target or a region offset from a visual anchor.",
            new[]
            {
                new SystemCommandParam("templateId", "Screen target", "text", true),
                new SystemCommandParam("anchorMode", "Position method", "choice", true, AnchorModes),
                new SystemCommandParam("profile", "Reading profile", "choice", true, ScreenOcrReader.Profiles),
                new SystemCommandParam("offsetX", "Horizontal offset (px)", "text", false),
                new SystemCommandParam("offsetY", "Vertical offset (px)", "text", false),
                new SystemCommandParam("boxWidth", "Box width (px)", "text", false),
                new SystemCommandParam("boxHeight", "Box height (px)", "text", false),
                new SystemCommandParam("fallback", "Default if unreadable", "text", false),
                new SystemCommandParam("language", "OCR language", "choice", false, ScreenOcrReader.Languages)
            })
    };

    internal static bool Handles(string id) => id == "screen.readText";
    internal static string? OutputPrefix(string id) => id == "screen.readText" ? "metin" : null;

    internal static async Task<AutomationActionResult> Execute(
        AutomationStep step,
        SystemCommandCall call,
        MacroValues values,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(step.Output))
            throw new InvalidDataException("Çıktı adı eksik.");

        string templateId = call.Args.GetValueOrDefault("templateId", "").Trim();
        string anchorMode = call.Args.GetValueOrDefault("anchorMode", AnchorModeDirect);
        string profile = call.Args.GetValueOrDefault("profile", ScreenOcrReader.ProfileClockTime);
        int offsetX = ParseOptionalInt(call.Args.GetValueOrDefault("offsetX", ""), 0);
        int offsetY = ParseOptionalInt(call.Args.GetValueOrDefault("offsetY", ""), 0);
        int boxWidth = ParseOptionalInt(call.Args.GetValueOrDefault("boxWidth", ""), 0);
        int boxHeight = ParseOptionalInt(call.Args.GetValueOrDefault("boxHeight", ""), 0);
        string fallback = call.Args.GetValueOrDefault("fallback", "");
        string? language = ScreenOcrReader.NormalizeLanguageTag(call.Args.GetValueOrDefault("language", ""));

        var engine = ImageMacroEngine.Current;
        var store = engine.GetStore();
        var template = store.Get(templateId);
        if (template == null)
        {
            if (!string.IsNullOrEmpty(fallback))
            {
                values.Set(step.Output, fallback);
                return new AutomationActionResult(AutomationStatus.Verified, "Hedef bulunamadı, varsayılan kullanıldı.") { Value = fallback };
            }
            throw new InvalidDataException("Ekran hedefi bulunamadı: " + templateId);
        }

        MatchCandidate? anchorMatch = null;
        if (string.Equals(anchorMode, AnchorModeVisualOffset, StringComparison.OrdinalIgnoreCase))
        {
            var found = engine.FindOnce(templateId, fallbackToVirtualDesktop: true);
            if (!found.Found || found.Match == null)
            {
                if (!string.IsNullOrEmpty(fallback))
                {
                    values.Set(step.Output, fallback);
                    return new AutomationActionResult(AutomationStatus.Verified, "Görsel çapa bulunamadı, varsayılan kullanıldı.") { Value = fallback };
                }
                throw new InvalidDataException("Görsel çapa ekranda bulunamadı: " + found.Reason);
            }
            anchorMatch = found.Match;
        }

        int frames = profile == ScreenOcrReader.ProfileGeneral ? 1 : 3;
        var result = await ScreenOcrReader.ReadWithConsensusAsync(
            t =>
            {
                var frame = engine.CaptureForTemplate(template);
                var roi = ScreenOcrReader.ResolveTemplateRoiLocal(
                    frame, template, anchorMode, anchorMatch, offsetX, offsetY, boxWidth, boxHeight);
                if (roi.Width < 4 || roi.Height < 4)
                    return Task.FromResult("");
                var cropped = frame.Crop(roi);
                return Task.FromResult(ScreenOcrReader.ReadSingleFrame(cropped, profile, t, language));
            },
            profile,
            frames,
            null,
            token).ConfigureAwait(false);

        if (result.Ok)
        {
            values.Set(step.Output, result.Text);
            return new AutomationActionResult(
                AutomationStatus.Verified,
                $"OCR okundu ({result.Status}, {result.ConsensusCount}/{result.Attempts}): {result.Text}")
            {
                Value = result.Text
            };
        }

        if (!string.IsNullOrEmpty(fallback))
        {
            values.Set(step.Output, fallback);
            return new AutomationActionResult(AutomationStatus.Verified, $"OCR okunamadı ({result.Status}), varsayılan kullanıldı.") { Value = fallback };
        }

        throw new InvalidDataException($"Ekrandan metin okunamadı ({result.Status}).");
    }

    private static int ParseOptionalInt(string raw, int defaultValue)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 0) return defaultValue;
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : defaultValue;
    }
}
