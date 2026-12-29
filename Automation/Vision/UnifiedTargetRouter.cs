using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;

namespace CustomTouchpad;

public enum UnifiedTargetMode
{
    UiaPrimaryWithShadow = 1,
    ContainerScopedVisual = 2,
    WindowRelativeFallback = 3
}

/// <summary>
/// Tek tıkla kayıt ve kendiliğinden iyileşen hibrit hedef paketi.
/// Mod 1: Tekil UIA + sessiz ShadowVisual yedeği (SPA kayması kurtarma).
/// Mod 2: Benzersiz UIA Kapsayıcı ROI + Köşe-Maskeli LockBits mikro-şablon (Discord isimsiz Group).
/// Mod 3: Pencereye oransal ROI + LockBits + yerleşik WinRT OCR son çare.
/// </summary>
public sealed record UnifiedTargetPacket
{
    public UnifiedTargetMode Mode { get; init; } = UnifiedTargetMode.UiaPrimaryWithShadow;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsElementSelector? ScopeContainerUia { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImageTemplate? VisualMicroTemplate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte[]? TemplatePngBytes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<WindowsElementSelector> AlternateUiaSignatures { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public NormalizedRect? WindowRelativeRoi { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? OcrFallbackText { get; init; }
}

internal readonly record struct UnifiedVisualDiag(
    string CaptureApi,
    Rectangle FrameBounds,
    float FrameDpi,
    double FrameMeanLuma,
    double FrameStdDev,
    bool FrameBlank,
    Rectangle? ContainerBounds,
    string ScopeMode,
    Rectangle? ScopePixelRect,
    string TemplateSize,
    double TemplateMeanLuma,
    double TemplateStdDev,
    double BestScore,
    double SecondBestScore,
    double SecondBestMargin,
    double ColorDelta,
    int EdgeHashHamming,
    string Stage,
    double ElapsedMs,
    string MatcherReason,
    Rectangle? BestCandidateBounds,
    bool OcrTried,
    string? OcrMatchedText,
    string? DebugDumpDir);

internal readonly record struct UnifiedVisualHit(
    bool Found,
    Point ClickPoint,
    Rectangle ScreenBounds,
    double Score,
    string Source,
    string Reason,
    UnifiedVisualDiag? Diag = null);

internal static class UnifiedTargetRouter
{
    internal const int MinMicroTemplateSize = 32;
    internal const int PreferredMicroTemplateSize = 44;
    internal const int MaxAlternateSignatures = 4;

    /// <summary>
    /// Hedef nokta etrafında kapsayıcıya/pencereye kırpılmış >= 32x32 (tercihen 44x44)
    /// rozet-bağışıklı (IgnoreBadgeCorners=true) mikro-şablon üretir.
    /// </summary>
    internal static (ImageTemplate Template, byte[] PngBytes)? TryBuildMicroTemplate(
        CapturedFrame windowFrame,
        Rectangle targetScreenBounds,
        Point clickScreenPoint,
        Rectangle? containerScreenBounds = null,
        string name = "Hibrit hedef")
    {
        if (windowFrame == null || windowFrame.Width < MinMicroTemplateSize || windowFrame.Height < MinMicroTemplateSize)
            return null;

        var fullLocal = new Rectangle(0, 0, windowFrame.Width, windowFrame.Height);
        var clampLocal = fullLocal;
        if (containerScreenBounds is { Width: >= MinMicroTemplateSize, Height: >= MinMicroTemplateSize } cb)
        {
            var cLocal = new Rectangle(cb.X - windowFrame.Bounds.X, cb.Y - windowFrame.Bounds.Y, cb.Width, cb.Height);
            cLocal = Rectangle.Intersect(cLocal, fullLocal);
            if (cLocal.Width >= MinMicroTemplateSize && cLocal.Height >= MinMicroTemplateSize)
                clampLocal = cLocal;
        }

        int desiredW = Math.Clamp(targetScreenBounds.Width, MinMicroTemplateSize, Math.Min(96, clampLocal.Width));
        int desiredH = Math.Clamp(targetScreenBounds.Height, MinMicroTemplateSize, Math.Min(96, clampLocal.Height));
        if (targetScreenBounds.Width < MinMicroTemplateSize)
            desiredW = Math.Min(PreferredMicroTemplateSize, clampLocal.Width);
        if (targetScreenBounds.Height < MinMicroTemplateSize)
            desiredH = Math.Min(PreferredMicroTemplateSize, clampLocal.Height);

        int localClickX = clickScreenPoint.X - windowFrame.Bounds.X;
        int localClickY = clickScreenPoint.Y - windowFrame.Bounds.Y;
        bool useTargetCenter = targetScreenBounds.Width is >= MinMicroTemplateSize and <= 96
            && targetScreenBounds.Height is >= MinMicroTemplateSize and <= 96;
        int anchorCenterX = useTargetCenter
            ? (targetScreenBounds.Left + targetScreenBounds.Width / 2) - windowFrame.Bounds.X
            : localClickX;
        int anchorCenterY = useTargetCenter
            ? (targetScreenBounds.Top + targetScreenBounds.Height / 2) - windowFrame.Bounds.Y
            : localClickY;
        int cropX = Math.Clamp(anchorCenterX - desiredW / 2, clampLocal.Left, Math.Max(clampLocal.Left, clampLocal.Right - desiredW));
        int cropY = Math.Clamp(anchorCenterY - desiredH / 2, clampLocal.Top, Math.Max(clampLocal.Top, clampLocal.Bottom - desiredH));
        var cropLocal = new Rectangle(cropX, cropY, desiredW, desiredH);
        cropLocal = Rectangle.Intersect(cropLocal, fullLocal);
        if (cropLocal.Width < 16 || cropLocal.Height < 16)
            return null;

        var buttonFrame = windowFrame.Crop(cropLocal);
        byte[] pngBytes = buttonFrame.EncodePng();

        double offsetRatioX = Math.Clamp((localClickX - cropLocal.Left) / (double)Math.Max(1, cropLocal.Width - 1), 0.1, 0.9);
        double offsetRatioY = Math.Clamp((localClickY - cropLocal.Top) / (double)Math.Max(1, cropLocal.Height - 1), 0.1, 0.9);

        var geometry = new TemplateGeometry(
            cropLocal.Width,
            cropLocal.Height,
            offsetRatioX,
            offsetRatioY,
            windowFrame.Width,
            windowFrame.Height,
            windowFrame.DpiScale,
            NormalizedRect.FromPixelRect(cropLocal, windowFrame.Width, windowFrame.Height),
            TemplateAnchor.FromLocalRect(cropLocal, windowFrame.Width, windowFrame.Height));

        var context = new TemplateContext(
            Censored: false,
            ContextPngFile: null,
            PreviewPngFile: null,
            StructuralEdgeHash8x8: ImageTemplateStore.ComputeStructuralEdgeHash8x8(buttonFrame, new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height)),
            ColorRegions5: ImageTemplateStore.ComputeColorRegions5(buttonFrame, new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height)));

        var template = new ImageTemplate
        {
            SchemaVersion = 1,
            Id = "unified-" + Guid.NewGuid().ToString("N")[..8],
            Name = name,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
            Geometry = geometry,
            Context = context,
            Matching = new MatchingPolicy
            {
                MinScore = 0.84,
                MinLumaStdDev = 6.0,
                MinSecondBestMargin = 0.05,
                EnableColorGate = false,
                MaxColorDelta = 28.0,
                IgnoreBadgeCorners = true
            },
            SearchScope = new SearchScopePolicy
            {
                Mode = containerScreenBounds.HasValue ? SearchScopeMode.UiaContainerRoi : SearchScopeMode.ActiveWindow
            },
            Disambiguation = new DisambiguationPolicy
            {
                Mode = DisambiguationMode.NearestToAnchor,
                TieMargin = 0.04
            }
        };

        return (template, pngBytes);
    }

    internal static (double MeanLuma, double StdDev, bool IsBlank) ComputeFrameLumaStats(CapturedFrame frame)
    {
        var bytes = frame.BgraPixels;
        int pixelCount = frame.Width * frame.Height;
        if (pixelCount <= 0 || bytes.Length < 4) return (0, 0, true);
        int stridePx = Math.Max(1, pixelCount / 1024);
        if (stridePx > 1 && (stridePx & 1) == 0) stridePx++;
        double sum = 0, sum2 = 0;
        int n = 0;
        bool anyNonZero = false;
        for (int p = 0; p < pixelCount; p += stridePx)
        {
            int idx = p * 4;
            if (idx + 2 >= bytes.Length) break;
            byte b = bytes[idx], g = bytes[idx + 1], r = bytes[idx + 2];
            if ((b | g | r) != 0) anyNonZero = true;
            double y = 0.299 * r + 0.587 * g + 0.114 * b;
            sum += y;
            sum2 += y * y;
            n++;
        }
        if (n == 0) return (0, 0, true);
        double mean = sum / n;
        double variance = Math.Max(0, sum2 / n - mean * mean);
        return (Math.Round(mean, 2), Math.Round(Math.Sqrt(variance), 2), !anyNonZero);
    }

    internal static double ComputeRegionLumaStdDev(CapturedFrame frame, Rectangle screenRect)
    {
        var bytes = frame.BgraPixels;
        if (frame.Width <= 0 || frame.Height <= 0 || bytes.Length < frame.Width * frame.Height * 4)
            return 0;
        var local = Rectangle.Intersect(
            new Rectangle(screenRect.X - frame.Bounds.X, screenRect.Y - frame.Bounds.Y, screenRect.Width, screenRect.Height),
            new Rectangle(0, 0, frame.Width, frame.Height));
        if (local.Width <= 0 || local.Height <= 0) return 0;

        int stepX = Math.Max(1, local.Width / 48);
        int stepY = Math.Max(1, local.Height / 48);
        double sum = 0, sum2 = 0;
        int n = 0;
        for (int y = local.Top; y < local.Bottom; y += stepY)
        {
            int rowOffset = y * frame.Width;
            for (int x = local.Left; x < local.Right; x += stepX)
            {
                int idx = (rowOffset + x) * 4;
                double luma = 0.299 * bytes[idx + 2] + 0.587 * bytes[idx + 1] + 0.114 * bytes[idx];
                sum += luma;
                sum2 += luma * luma;
                n++;
            }
        }
        if (n == 0) return 0;
        double mean = sum / n;
        return Math.Round(Math.Sqrt(Math.Max(0, sum2 / n - mean * mean)), 2);
    }

    internal static bool ShouldPreferUnhoveredTemplate(double hoverStdDev, double cleanStdDev)
        => cleanStdDev >= 8.0 || hoverStdDev < 14.0 || cleanStdDev >= hoverStdDev * 0.45;

    internal static string ResolveDebugDumpDirectory()
    {
        if (!string.IsNullOrWhiteSpace(MacroTrace.Folder))
            return Path.Combine(MacroTrace.Folder, "unified-debug");
        string? baseDir = !string.IsNullOrWhiteSpace(AyarlarYoneticisi.DosyaYolu)
            ? Path.GetDirectoryName(AyarlarYoneticisi.DosyaYolu)
            : null;
        baseDir ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CustomTouchpad");
        return Path.Combine(baseDir, "gunluk", "unified-debug");
    }

    internal static string? TryDumpFailureArtifacts(CapturedFrame searchFrame, CapturedFrame? buttonFrame, UnifiedVisualDiag diag)
    {
        try
        {
            string dir = ResolveDebugDumpDirectory();
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "last-search-roi.png"), searchFrame.EncodePng());
            if (buttonFrame != null)
                File.WriteAllBytes(Path.Combine(dir, "last-template.png"), buttonFrame.EncodePng());
            File.WriteAllText(
                Path.Combine(dir, "last-diag.json"),
                System.Text.Json.JsonSerializer.Serialize(diag, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return dir;
        }
        catch
        {
            return null;
        }
    }

    internal static UnifiedVisualHit TryFindVisualTarget(
        CapturedFrame searchFrame,
        UnifiedTargetPacket packet,
        Rectangle? liveContainerScreenBounds,
        CancellationToken token,
        bool dumpOnFailure = false)
    {
        token.ThrowIfCancellationRequested();
        var frameStats = ComputeFrameLumaStats(searchFrame);
        CapturedFrame? buttonFrame = null;
        MatchDiagnosticResult? diag = null;
        SearchScopePolicy scopePolicy = new();
        Rectangle? resolvedScopeRect = null;
        (double MeanLuma, double StdDev, bool IsBlank) tplStats = (0, 0, true);

        if (packet.VisualMicroTemplate != null && packet.TemplatePngBytes is { Length: > 0 })
        {
            using var ms = new MemoryStream(packet.TemplatePngBytes);
            using var bmp = new Bitmap(ms);
            buttonFrame = CapturedFrame.FromBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), searchFrame.DpiScale, "UnifiedTemplate");
            tplStats = ComputeFrameLumaStats(buttonFrame);

            if (liveContainerScreenBounds is { Width: > 0, Height: > 0 } liveContainer)
            {
                var localContainer = new Rectangle(
                    liveContainer.X - searchFrame.Bounds.X,
                    liveContainer.Y - searchFrame.Bounds.Y,
                    liveContainer.Width,
                    liveContainer.Height);
                localContainer = Rectangle.Intersect(localContainer, new Rectangle(0, 0, searchFrame.Width, searchFrame.Height));
                scopePolicy = new SearchScopePolicy
                {
                    Mode = SearchScopeMode.UiaContainerRoi,
                    ContainerPixelRect = localContainer
                };
            }
            else if (packet.WindowRelativeRoi != null)
            {
                scopePolicy = new SearchScopePolicy
                {
                    Mode = SearchScopeMode.CustomRatioRect,
                    CustomRatioRect = packet.WindowRelativeRoi
                };
            }
            else
            {
                scopePolicy = new SearchScopePolicy { Mode = SearchScopeMode.ActiveWindow };
            }

            resolvedScopeRect = ImageTemplateMatcher.ResolveSearchScope(searchFrame, scopePolicy);
            var effectivePolicy = (packet.VisualMicroTemplate.Matching ?? new MatchingPolicy()) with { EnableColorGate = false, IgnoreBadgeCorners = true };
            var effectiveTemplate = packet.VisualMicroTemplate with { SearchScope = scopePolicy, Matching = effectivePolicy };
            var matcher = new ImageTemplateMatcher();
            diag = matcher.Find(searchFrame, effectiveTemplate, buttonFrame);
            var topCandidate = diag.Match ?? (diag.Candidates.Count > 0 ? diag.Candidates[0] : null);
            var visualDiag = new UnifiedVisualDiag(
                searchFrame.CaptureApi,
                searchFrame.Bounds,
                searchFrame.DpiScale,
                frameStats.MeanLuma,
                frameStats.StdDev,
                frameStats.IsBlank,
                liveContainerScreenBounds,
                scopePolicy.Mode.ToString(),
                resolvedScopeRect,
                $"{buttonFrame.Width}x{buttonFrame.Height}",
                tplStats.MeanLuma,
                tplStats.StdDev,
                Math.Round(diag.BestScore, 4),
                Math.Round(diag.SecondBestScore, 4),
                Math.Round(diag.SecondBestMargin, 4),
                topCandidate != null ? Math.Round(topCandidate.ColorDelta, 2) : -1,
                topCandidate?.EdgeHashHamming ?? -1,
                diag.Stage.ToString(),
                Math.Round(diag.ElapsedMs, 2),
                diag.Reason,
                topCandidate?.ScreenBounds,
                false,
                null,
                null);

            if (diag.Found && diag.Match != null)
            {
                return new UnifiedVisualHit(
                    true,
                    diag.Match.ClickPoint,
                    diag.Match.ScreenBounds,
                    diag.BestScore,
                    packet.Mode == UnifiedTargetMode.ContainerScopedVisual ? "container-roi-ncc" : "shadow-visual-ncc",
                    diag.Reason,
                    visualDiag);
            }

            // Görsel eşleşme başarısız → OCR son çare
            bool ocrTried = false;
            string? ocrMatched = null;
            if (!string.IsNullOrWhiteSpace(packet.OcrFallbackText))
            {
                var ocrFrame = searchFrame;
                bool scopeAllowsOcr = true;
                if (liveContainerScreenBounds is { Width: >= 16, Height: >= 16 } c)
                {
                    var local = Rectangle.Intersect(
                        new Rectangle(c.X - searchFrame.Bounds.X, c.Y - searchFrame.Bounds.Y, c.Width, c.Height),
                        new Rectangle(0, 0, searchFrame.Width, searchFrame.Height));
                    if (local.Width >= 16 && local.Height >= 16)
                        ocrFrame = searchFrame.Crop(local);
                    else
                        scopeAllowsOcr = false;
                }
                if (scopeAllowsOcr)
                {
                    ocrTried = true;
                    var ocr = WinRtOcrFallback.TryFindTextInFrame(ocrFrame, packet.OcrFallbackText!, token);
                    if (ocr.Found)
                    {
                        ocrMatched = ocr.MatchedText;
                        return new UnifiedVisualHit(
                            true, ocr.ClickPoint, ocr.ScreenBounds, 1.0, "winrt-ocr-fallback",
                            "OCR ile bulundu: " + ocr.MatchedText,
                            visualDiag with { OcrTried = true, OcrMatchedText = ocrMatched });
                    }
                }
            }

            var failDiag = visualDiag with { OcrTried = ocrTried, OcrMatchedText = ocrMatched };
            string? dumpDir = dumpOnFailure ? TryDumpFailureArtifacts(searchFrame, buttonFrame, failDiag) : null;
            failDiag = failDiag with { DebugDumpDir = dumpDir };
            return new UnifiedVisualHit(false, Point.Empty, Rectangle.Empty, diag.BestScore, "none", diag.Reason, failDiag);
        }

        var emptyDiag = new UnifiedVisualDiag(
            searchFrame.CaptureApi, searchFrame.Bounds, searchFrame.DpiScale,
            frameStats.MeanLuma, frameStats.StdDev, frameStats.IsBlank,
            liveContainerScreenBounds, scopePolicy.Mode.ToString(), resolvedScopeRect,
            "none", 0, 0, 0, 0, 0, -1, -1, "None", 0, "Şablon yok.", null, false, null, null);
        return new UnifiedVisualHit(false, Point.Empty, Rectangle.Empty, 0, "none", "Hibrit görsel veya OCR hedefi bulunamadı.", emptyDiag);
    }

    internal static UnifiedTargetPacket RecordSelfHealedSignature(UnifiedTargetPacket packet, WindowsElementSelector newSignature)
    {
        var clean = newSignature with { UnifiedTarget = null };
        var existing = packet.AlternateUiaSignatures ?? new List<WindowsElementSelector>();
        bool duplicate = existing.Any(s =>
            s.ControlType == clean.ControlType
            && string.Equals(s.Name, clean.Name, StringComparison.Ordinal)
            && string.Equals(s.AutomationId, clean.AutomationId, StringComparison.Ordinal));
        if (duplicate) return packet;

        var updated = new List<WindowsElementSelector>(existing.Count + 1);
        updated.AddRange(existing);
        if (updated.Count >= MaxAlternateSignatures)
            updated.RemoveAt(0);
        updated.Add(clean);
        return packet with { AlternateUiaSignatures = updated };
    }
}
