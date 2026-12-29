using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace CustomTouchpad;

/// <summary>
/// Integral Image O(1) varyans, Vector256 SIMD NCC, 2 kademeli piramit ve 5-bolge renk/kenar kapili gorsel eslestirici.
/// </summary>
public sealed class ImageTemplateMatcher
{
    private readonly record struct PreparedTemplate(
        int Width,
        int Height,
        float[] Luma,
        float[] ZeroMean,
        double SumSq,
        double StdDev,
        bool[]? Mask = null,
        int ValidCount = 0);

    private readonly record struct RawPeak(int LocalX, int LocalY, int Width, int Height, double Score);

    public MatchDiagnosticResult Find(
        CapturedFrame frame,
        ImageTemplate template,
        CapturedFrame buttonFrame,
        Point? lastKnownLocal = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(buttonFrame);

        var sw = Stopwatch.StartNew();
        var policy = template.Matching ?? new MatchingPolicy();
        var scopePolicy = template.SearchScope ?? new SearchScopePolicy();
        var disambiguation = template.Disambiguation ?? new DisambiguationPolicy();

        float[] baseTplLuma = ExtractLumaRegion(buttonFrame, new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height), policy.EnableClearTypeFilter);
        var prepared = PrepareTemplate(baseTplLuma, buttonFrame.Width, buttonFrame.Height, policy.IgnoreBadgeCorners);
        if (prepared.StdDev < policy.MinLumaStdDev)
        {
            sw.Stop();
            return new MatchDiagnosticResult(
                false,
                $"Düz veya düşük kontrastlı şablon reddedildi (StdDev={prepared.StdDev:F2} < {policy.MinLumaStdDev:F1}).",
                MatchStage.None,
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                0,
                null,
                Array.Empty<MatchCandidate>(),
                MatchOutcome.InvalidTemplate);
        }

        var scopeRect = ResolveSearchScope(frame, scopePolicy);
        if (scopeRect.IsEmpty)
        {
            sw.Stop();
            return new MatchDiagnosticResult(
                false,
                "Arama bölgesi geçersiz veya kare sınırları dışında.",
                MatchStage.None,
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                0,
                null,
                Array.Empty<MatchCandidate>(),
                MatchOutcome.InvalidScope);
        }

        if (scopeRect.Width < prepared.Width || scopeRect.Height < prepared.Height)
        {
            sw.Stop();
            return new MatchDiagnosticResult(
                false,
                "Arama bölgesi şablon boyutundan küçük.",
                MatchStage.None,
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                0,
                null,
                Array.Empty<MatchCandidate>(),
                MatchOutcome.InvalidScope);
        }

        var windowRect = new Rectangle(0, 0, frame.Width, frame.Height);
        Point anchorPredicted = template.Geometry.Anchor.PredictTopLeft(windowRect, prepared.Width, prepared.Height);
        bool allowFastStages = disambiguation.Mode is DisambiguationMode.NearestToAnchor or DisambiguationMode.HighestScore;

        MatchDiagnosticResult? lastRejected = null;

        if (allowFastStages)
        {
            if (lastKnownLocal is { } lk)
            {
                var roi = BuildCenteredRoi(lk, prepared.Width, prepared.Height, padX: 24, padY: 24, scopeRect);
                if (TrySearchRoiFullRes(frame, roi, prepared, template, anchorPredicted, policy, disambiguation, MatchStage.LastKnown, sw, out var hit, out var miss))
                    return hit;
                lastRejected ??= miss;
            }

            {
                var roi = BuildCenteredRoi(anchorPredicted, prepared.Width, prepared.Height, padX: 48, padY: 48, scopeRect);
                if (TrySearchRoiFullRes(frame, roi, prepared, template, anchorPredicted, policy, disambiguation, MatchStage.NearestEdgeAnchor, sw, out var hit, out var miss))
                    return hit;
                lastRejected ??= miss;
            }

            {
                var ratioRect = template.Geometry.WindowRatioRect.ToPixelRect(windowRect);
                var roi = BuildCenteredRoi(ratioRect.Location, prepared.Width, prepared.Height, padX: 64, padY: 64, scopeRect);
                if (TrySearchRoiFullRes(frame, roi, prepared, template, anchorPredicted, policy, disambiguation, MatchStage.WindowRatio, sw, out var hit, out var miss))
                    return hit;
                lastRejected ??= miss;
            }
        }

        {
            var peaks = SearchPyramid(frame, scopeRect, prepared, policy);
            var eval = EvaluatePeaks(frame, template, peaks, anchorPredicted, policy, disambiguation, MatchStage.PyramidCoarseToFine, sw);
            if (eval.Found)
                return eval;
            lastRejected = eval.Candidates.Count > 0 || eval.BestScore > (lastRejected?.BestScore ?? 0) ? eval : (lastRejected ?? eval);
        }

        if (policy.EnableMultiScale)
        {
            ReadOnlySpan<float> scales = [0.80f, 0.90f, 1.10f, 1.25f];
            foreach (float scale in scales)
            {
                int swW = Math.Max(4, (int)Math.Round(prepared.Width * scale));
                int swH = Math.Max(4, (int)Math.Round(prepared.Height * scale));
                if (swW > scopeRect.Width || swH > scopeRect.Height)
                    continue;

                float[] scaledLuma = ResizeBilinear(prepared.Luma, prepared.Width, prepared.Height, swW, swH);
                var scaledTpl = PrepareTemplate(scaledLuma, swW, swH, policy.IgnoreBadgeCorners);
                if (scaledTpl.StdDev < policy.MinLumaStdDev * 0.75)
                    continue;

                var peaks = SearchPyramid(frame, scopeRect, scaledTpl, policy);
                var eval = EvaluatePeaks(frame, template, peaks, anchorPredicted, policy, disambiguation, MatchStage.MultiScale, sw);
                if (eval.Found)
                    return eval;
                if (eval.BestScore > (lastRejected?.BestScore ?? 0))
                    lastRejected = eval;
            }
        }

        sw.Stop();
        if (lastRejected != null)
            return lastRejected with { ElapsedMs = sw.Elapsed.TotalMilliseconds };

        return new MatchDiagnosticResult(
            false,
            "Eşleşen görsel bulunamadı.",
            MatchStage.None,
            sw.Elapsed.TotalMilliseconds,
            0,
            0,
            0,
            null,
            Array.Empty<MatchCandidate>());
    }

    public static Rectangle ResolveSearchScope(CapturedFrame frame, SearchScopePolicy scope)
    {
        var full = new Rectangle(0, 0, frame.Width, frame.Height);
        if (scope == null || scope.Mode is SearchScopeMode.ActiveWindow or SearchScopeMode.VirtualDesktop)
            return full;

        if (scope.Mode == SearchScopeMode.UiaContainerRoi)
        {
            if (scope.ContainerPixelRect is not { Width: > 0, Height: > 0 } cRect)
                return Rectangle.Empty;
            var clipped = Rectangle.Intersect(cRect, full);
            return clipped.Width > 0 && clipped.Height > 0 ? clipped : Rectangle.Empty;
        }

        if (scope.Mode == SearchScopeMode.CustomRatioRect)
        {
            if (scope.CustomRatioRect == null)
                return Rectangle.Empty;
            var custom = scope.CustomRatioRect.ToPixelRect(full);
            var clipped = Rectangle.Intersect(custom, full);
            return clipped.Width > 0 && clipped.Height > 0 ? clipped : Rectangle.Empty;
        }

        if (scope.Mode == SearchScopeMode.Quadrant)
        {
            int hw = Math.Max(1, frame.Width / 2);
            int hh = Math.Max(1, frame.Height / 2);
            string q = (scope.Quadrant ?? "").Trim();
            return q switch
            {
                "TopLeft" => new Rectangle(0, 0, hw, hh),
                "TopRight" => new Rectangle(hw, 0, frame.Width - hw, hh),
                "BottomLeft" => new Rectangle(0, hh, hw, frame.Height - hh),
                "BottomRight" => new Rectangle(hw, hh, frame.Width - hw, frame.Height - hh),
                "LeftHalf" => new Rectangle(0, 0, hw, frame.Height),
                "RightHalf" => new Rectangle(hw, 0, frame.Width - hw, frame.Height),
                "TopHalf" => new Rectangle(0, 0, frame.Width, hh),
                "BottomHalf" => new Rectangle(0, hh, frame.Width, frame.Height - hh),
                _ => Rectangle.Empty
            };
        }

        return Rectangle.Empty;
    }

    private static Rectangle BuildCenteredRoi(Point topLeft, int tplW, int tplH, int padX, int padY, Rectangle clampTo)
    {
        var desired = new Rectangle(topLeft.X - padX, topLeft.Y - padY, tplW + padX * 2, tplH + padY * 2);
        return Rectangle.Intersect(desired, clampTo);
    }

    private static bool TrySearchRoiFullRes(
        CapturedFrame frame,
        Rectangle roi,
        PreparedTemplate tpl,
        ImageTemplate template,
        Point anchorPredicted,
        MatchingPolicy policy,
        DisambiguationPolicy disambiguation,
        MatchStage stage,
        Stopwatch sw,
        out MatchDiagnosticResult hit,
        out MatchDiagnosticResult? miss)
    {
        hit = null!;
        miss = null;
        if (roi.Width < tpl.Width || roi.Height < tpl.Height)
            return false;

        float[] roiLuma = ExtractLumaRegion(frame, roi, policy.EnableClearTypeFilter);
        double minSearchScore = Math.Max(0.35, policy.MinScore - 0.15);
        var rawPeaks = ScanRegionNcc(roiLuma, roi.Width, roi.Height, roi.X, roi.Y, tpl, minSearchScore, policy.MinLumaStdDev, policy.ThemeInvariant, maxPeaks: 16);
        if (rawPeaks.Count == 0)
            return false;

        var nms = NonMaxSuppression(rawPeaks, Math.Max(2, tpl.Width / 2), Math.Max(2, tpl.Height / 2));
        var evaluated = EvaluatePeaks(frame, template, nms, anchorPredicted, policy, disambiguation, stage, sw);
        if (evaluated.Found)
        {
            hit = evaluated;
            return true;
        }

        miss = evaluated;
        return false;
    }

    private static List<RawPeak> SearchPyramid(
        CapturedFrame frame,
        Rectangle scopeRect,
        PreparedTemplate tpl,
        MatchingPolicy policy)
    {
        float[] scopeLuma = ExtractLumaRegion(frame, scopeRect, policy.EnableClearTypeFilter);
        double minFineThreshold = Math.Max(0.35, policy.MinScore - 0.15);

        int scale = tpl.Width >= 16 && tpl.Height >= 16 ? 4
            : tpl.Width >= 8 && tpl.Height >= 8 ? 2
            : 1;

        if (scale == 1 || scopeRect.Width / scale < 4 || scopeRect.Height / scale < 4
            || (tpl.Mask != null && (long)scopeRect.Width * scopeRect.Height <= 250_000))
        {
            var direct = ScanRegionNcc(scopeLuma, scopeRect.Width, scopeRect.Height, scopeRect.X, scopeRect.Y, tpl, minFineThreshold, policy.MinLumaStdDev, policy.ThemeInvariant, maxPeaks: 64);
            return NonMaxSuppression(direct, Math.Max(2, tpl.Width / 2), Math.Max(2, tpl.Height / 2));
        }

        int cwTplW = tpl.Width / scale;
        int cwTplH = tpl.Height / scale;
        int cwImgW = scopeRect.Width / scale;
        int cwImgH = scopeRect.Height / scale;
        if (cwTplW < 2 || cwTplH < 2 || cwImgW < cwTplW || cwImgH < cwTplH)
        {
            var fallback = ScanRegionNcc(scopeLuma, scopeRect.Width, scopeRect.Height, scopeRect.X, scopeRect.Y, tpl, minFineThreshold, policy.MinLumaStdDev, policy.ThemeInvariant, maxPeaks: 64);
            return NonMaxSuppression(fallback, Math.Max(2, tpl.Width / 2), Math.Max(2, tpl.Height / 2));
        }

        float[] coarseTplLuma = DownsampleBox(tpl.Luma, tpl.Width, tpl.Height, scale, cwTplW, cwTplH);
        var coarseTpl = PrepareTemplate(coarseTplLuma, cwTplW, cwTplH);
        if (coarseTpl.StdDev < 1.5)
        {
            var fallback = ScanRegionNcc(scopeLuma, scopeRect.Width, scopeRect.Height, scopeRect.X, scopeRect.Y, tpl, minFineThreshold, policy.MinLumaStdDev, policy.ThemeInvariant, maxPeaks: 64);
            return NonMaxSuppression(fallback, Math.Max(2, tpl.Width / 2), Math.Max(2, tpl.Height / 2));
        }

        float[] coarseImgLuma = DownsampleBox(scopeLuma, scopeRect.Width, scopeRect.Height, scale, cwImgW, cwImgH);
        double coarseMinScore = Math.Max(0.42, policy.MinScore - 0.30);
        double coarseMinStd = Math.Max(1.5, policy.MinLumaStdDev * 0.35);

        var blockMax = ScanCoarseBlockMax(coarseImgLuma, cwImgW, cwImgH, coarseTpl, coarseMinScore, coarseMinStd, policy.ThemeInvariant, blockSize: 8, maxBlocks: 32);
        if (blockMax.Count == 0)
            return new List<RawPeak>();

        var finePeaks = new List<RawPeak>(blockMax.Count * 2);
        int refinePad = scale + 4;
        foreach (var candidate in blockMax)
        {
            int approxX = candidate.LocalX * scale;
            int approxY = candidate.LocalY * scale;
            int rx0 = Math.Max(0, approxX - refinePad);
            int ry0 = Math.Max(0, approxY - refinePad);
            int rx1 = Math.Min(scopeRect.Width, approxX + tpl.Width + refinePad);
            int ry1 = Math.Min(scopeRect.Height, approxY + tpl.Height + refinePad);
            int rw = rx1 - rx0;
            int rh = ry1 - ry0;
            if (rw < tpl.Width || rh < tpl.Height)
                continue;

            float[] subLuma = SliceSubLuma(scopeLuma, scopeRect.Width, rx0, ry0, rw, rh);
            var localHits = ScanRegionNcc(subLuma, rw, rh, scopeRect.X + rx0, scopeRect.Y + ry0, tpl, minFineThreshold, policy.MinLumaStdDev, policy.ThemeInvariant, maxPeaks: 8);
            finePeaks.AddRange(localHits);
        }

        return NonMaxSuppression(finePeaks, Math.Max(2, tpl.Width / 2), Math.Max(2, tpl.Height / 2));
    }

    private static MatchDiagnosticResult EvaluatePeaks(
        CapturedFrame frame,
        ImageTemplate template,
        List<RawPeak> peaks,
        Point anchorPredicted,
        MatchingPolicy policy,
        DisambiguationPolicy disambiguation,
        MatchStage stage,
        Stopwatch sw)
    {
        if (peaks.Count == 0)
        {
            return new MatchDiagnosticResult(
                false,
                "Eşik değerini geçen eşleşme bulunamadı.",
                stage,
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                0,
                null,
                Array.Empty<MatchCandidate>());
        }

        peaks.Sort((a, b) => b.Score.CompareTo(a.Score));
        int inspectCount = Math.Min(20, peaks.Count);
        var evaluated = new List<(MatchCandidate Candidate, bool ColorOk)>(inspectCount);

        bool checkColor = policy.EnableColorGate && template.Context.ColorRegions5.MeanChroma >= 8f;
        for (int i = 0; i < inspectCount; i++)
        {
            var p = peaks[i];
            var localBounds = new Rectangle(p.LocalX, p.LocalY, p.Width, p.Height);
            var screenBounds = new Rectangle(frame.Bounds.X + p.LocalX, frame.Bounds.Y + p.LocalY, p.Width, p.Height);
            var clickPoint = template.Geometry.ComputeClickPoint(screenBounds);

            var regionColor = ImageTemplateStore.ComputeColorRegions5(frame, localBounds);
            double colorDelta = policy.IgnoreBadgeCorners
                ? ComputeBadgeSafeColorDelta(template.Context.ColorRegions5, regionColor)
                : ImageTemplateStore.ComputeColorDelta(template.Context.ColorRegions5, regionColor);
            bool colorOk = !checkColor || colorDelta <= policy.MaxColorDelta;

            double dx = p.LocalX - anchorPredicted.X;
            double dy = p.LocalY - anchorPredicted.Y;
            double anchorDist = Math.Sqrt(dx * dx + dy * dy);

            ulong liveHash = ImageTemplateStore.ComputeStructuralEdgeHash8x8(frame, localBounds);
            int hamming = BitOperations.PopCount(liveHash ^ template.Context.StructuralEdgeHash8x8);

            evaluated.Add((new MatchCandidate(localBounds, screenBounds, clickPoint, p.Score, colorDelta, anchorDist, hamming), colorOk));
        }

        var allCandidates = evaluated.Select(e => e.Candidate).ToList();
        var passing = evaluated.Where(e => e.ColorOk && e.Candidate.Score >= policy.MinScore).Select(e => e.Candidate).ToList();

        if (passing.Count == 0)
        {
            double bestRaw = evaluated[0].Candidate.Score;
            bool hadHighScoreRejectedByColor = evaluated.Any(e => !e.ColorOk && e.Candidate.Score >= policy.MinScore);
            string reason = hadHighScoreRejectedByColor
                ? $"Renk kapısı eşleşmeyi reddetti (ColorDelta > {policy.MaxColorDelta:F1})."
                : $"En yüksek skor eşik altında (Best={bestRaw:F3} < {policy.MinScore:F2}).";

            return new MatchDiagnosticResult(
                false,
                reason,
                stage,
                sw.Elapsed.TotalMilliseconds,
                bestRaw,
                evaluated.Count > 1 ? evaluated[1].Candidate.Score : 0,
                evaluated.Count > 1 ? bestRaw - evaluated[1].Candidate.Score : bestRaw,
                null,
                allCandidates);
        }

        double bestScore = passing.Max(c => c.Score);
        double secondScore = passing.Count > 1 ? passing.OrderByDescending(c => c.Score).Skip(1).First().Score : 0;
        double margin = passing.Count > 1 ? bestScore - secondScore : bestScore;

        double tieMargin = Math.Max(0, disambiguation.TieMargin);
        var strong = passing.Where(c => bestScore - c.Score <= tieMargin).ToList();

        if (strong.Count == 1)
        {
            double highestRival = evaluated
                .Where(e => e.ColorOk && e.Candidate != strong[0])
                .Select(e => e.Candidate.Score)
                .DefaultIfEmpty(0)
                .Max();
            double psrMargin = strong[0].Score - highestRival;
            if (highestRival > 0 && psrMargin < policy.MinSecondBestMargin)
            {
                return new MatchDiagnosticResult(
                    false,
                    $"İkinci en iyi aday marjı yetersiz (PSR={psrMargin:F3} < {policy.MinSecondBestMargin:F2}).",
                    stage,
                    sw.Elapsed.TotalMilliseconds,
                    strong[0].Score,
                    highestRival,
                    psrMargin,
                    null,
                    allCandidates,
                    MatchOutcome.Ambiguous);
            }

            sw.Stop();
            return new MatchDiagnosticResult(
                true,
                "Eşleşme bulundu.",
                stage,
                sw.Elapsed.TotalMilliseconds,
                strong[0].Score,
                highestRival,
                highestRival > 0 ? psrMargin : strong[0].Score,
                strong[0],
                allCandidates,
                MatchOutcome.Found);
        }

        if (disambiguation.Mode == DisambiguationMode.FailOnAmbiguous)
        {
            sw.Stop();
            return new MatchDiagnosticResult(
                false,
                $"Birden fazla eşleşen buton bulundu ({strong.Count} adet, FailOnAmbiguous).",
                stage,
                sw.Elapsed.TotalMilliseconds,
                bestScore,
                secondScore,
                margin,
                null,
                allCandidates,
                MatchOutcome.Ambiguous);
        }

        MatchCandidate chosen = disambiguation.Mode switch
        {
            DisambiguationMode.NearestToAnchor => strong
                .OrderBy(c => c.AnchorDistancePx)
                .ThenBy(c => c.EdgeHashHamming)
                .ThenByDescending(c => c.Score)
                .First(),
            DisambiguationMode.HighestScore => strong
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.AnchorDistancePx)
                .First(),
            DisambiguationMode.TopMost => strong
                .OrderBy(c => c.LocalBounds.Y)
                .ThenBy(c => c.LocalBounds.X)
                .First(),
            DisambiguationMode.BottomMost => strong
                .OrderByDescending(c => c.LocalBounds.Y)
                .ThenBy(c => c.LocalBounds.X)
                .First(),
            DisambiguationMode.LeftMost => strong
                .OrderBy(c => c.LocalBounds.X)
                .ThenBy(c => c.LocalBounds.Y)
                .First(),
            DisambiguationMode.RightMost => strong
                .OrderByDescending(c => c.LocalBounds.X)
                .ThenBy(c => c.LocalBounds.Y)
                .First(),
            _ => strong[0]
        };

        sw.Stop();
        return new MatchDiagnosticResult(
            true,
            $"Çoklu aday arasından '{disambiguation.Mode}' kuralıyla seçildi.",
            stage,
            sw.Elapsed.TotalMilliseconds,
            chosen.Score,
            secondScore,
            margin,
            chosen,
            allCandidates,
            MatchOutcome.Found);
    }

    private static List<RawPeak> ScanRegionNcc(
        float[] img,
        int imgW,
        int imgH,
        int originX,
        int originY,
        PreparedTemplate tpl,
        double minScore,
        double minStdDev,
        bool themeInvariant,
        int maxPeaks)
    {
        if (tpl.Mask != null)
            return ScanRegionMaskedNcc(img, imgW, imgH, originX, originY, tpl, minScore, minStdDev, themeInvariant, maxPeaks);

        int outW = imgW - tpl.Width + 1;
        int outH = imgH - tpl.Height + 1;
        if (outW <= 0 || outH <= 0)
            return new List<RawPeak>();

        BuildIntegralImages(img, imgW, imgH, out double[] s1, out double[] s2);
        int stride = imgW + 1;
        double n = (double)tpl.Width * tpl.Height;
        double minVar = n * minStdDev * minStdDev;
        var peaks = new List<RawPeak>();

        ref float imgRef = ref MemoryMarshal.GetArrayDataReference(img);
        ref float tplRef = ref MemoryMarshal.GetArrayDataReference(tpl.ZeroMean);

        for (int y = 0; y < outH; y++)
        {
            int rowA = y * stride;
            int rowB = (y + tpl.Height) * stride;

            for (int x = 0; x < outW; x++)
            {
                double sumI = s1[rowB + x + tpl.Width] - s1[rowA + x + tpl.Width] - s1[rowB + x] + s1[rowA + x];
                double sumI2 = s2[rowB + x + tpl.Width] - s2[rowA + x + tpl.Width] - s2[rowB + x] + s2[rowA + x];
                double varI = sumI2 - (sumI * sumI) / n;
                if (varI < minVar || varI <= 1e-6)
                    continue;

                double dot = 0;
                int tplIdx = 0;
                int imgRowBase = y * imgW + x;
                for (int ty = 0; ty < tpl.Height; ty++)
                {
                    dot += DotSimd(
                        ref Unsafe.Add(ref imgRef, imgRowBase + ty * imgW),
                        ref Unsafe.Add(ref tplRef, tplIdx),
                        tpl.Width);
                    tplIdx += tpl.Width;
                }

                double score = dot / Math.Sqrt(varI * tpl.SumSq);
                if (themeInvariant)
                    score = Math.Abs(score);

                if (score >= minScore)
                    peaks.Add(new RawPeak(originX + x, originY + y, tpl.Width, tpl.Height, score));
            }
        }

        if (peaks.Count > maxPeaks)
        {
            peaks.Sort((a, b) => b.Score.CompareTo(a.Score));
            peaks.RemoveRange(maxPeaks, peaks.Count - maxPeaks);
        }

        return peaks;
    }

    private static List<RawPeak> ScanCoarseBlockMax(
        float[] img,
        int imgW,
        int imgH,
        PreparedTemplate tpl,
        double minScore,
        double minStdDev,
        bool themeInvariant,
        int blockSize,
        int maxBlocks)
    {
        int outW = imgW - tpl.Width + 1;
        int outH = imgH - tpl.Height + 1;
        if (outW <= 0 || outH <= 0)
            return new List<RawPeak>();

        BuildIntegralImages(img, imgW, imgH, out double[] s1, out double[] s2);
        int stride = imgW + 1;
        double n = (double)tpl.Width * tpl.Height;
        double minVar = n * minStdDev * minStdDev;

        int blocksX = (outW + blockSize - 1) / blockSize;
        int blocksY = (outH + blockSize - 1) / blockSize;
        var blockBest = new RawPeak[blocksX * blocksY];
        var blockHasValue = new bool[blocksX * blocksY];

        ref float imgRef = ref MemoryMarshal.GetArrayDataReference(img);
        ref float tplRef = ref MemoryMarshal.GetArrayDataReference(tpl.ZeroMean);

        for (int y = 0; y < outH; y++)
        {
            int rowA = y * stride;
            int rowB = (y + tpl.Height) * stride;
            int by = y / blockSize;

            for (int x = 0; x < outW; x++)
            {
                double sumI = s1[rowB + x + tpl.Width] - s1[rowA + x + tpl.Width] - s1[rowB + x] + s1[rowA + x];
                double sumI2 = s2[rowB + x + tpl.Width] - s2[rowA + x + tpl.Width] - s2[rowB + x] + s2[rowA + x];
                double varI = sumI2 - (sumI * sumI) / n;
                if (varI < minVar || varI <= 1e-6)
                    continue;

                double dot = 0;
                int tplIdx = 0;
                int imgRowBase = y * imgW + x;
                for (int ty = 0; ty < tpl.Height; ty++)
                {
                    dot += DotSimd(
                        ref Unsafe.Add(ref imgRef, imgRowBase + ty * imgW),
                        ref Unsafe.Add(ref tplRef, tplIdx),
                        tpl.Width);
                    tplIdx += tpl.Width;
                }

                double score = dot / Math.Sqrt(varI * tpl.SumSq);
                if (themeInvariant)
                    score = Math.Abs(score);

                if (score < minScore)
                    continue;

                int bIdx = by * blocksX + (x / blockSize);
                if (!blockHasValue[bIdx] || score > blockBest[bIdx].Score)
                {
                    blockHasValue[bIdx] = true;
                    blockBest[bIdx] = new RawPeak(x, y, tpl.Width, tpl.Height, score);
                }
            }
        }

        var result = new List<RawPeak>();
        for (int i = 0; i < blockBest.Length; i++)
        {
            if (blockHasValue[i])
                result.Add(blockBest[i]);
        }

        result.Sort((a, b) => b.Score.CompareTo(a.Score));
        if (result.Count > maxBlocks)
            result.RemoveRange(maxBlocks, result.Count - maxBlocks);

        return result;
    }

    private static List<RawPeak> NonMaxSuppression(List<RawPeak> peaks, int radiusX, int radiusY)
    {
        if (peaks.Count <= 1)
            return peaks;

        peaks.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<RawPeak>(Math.Min(peaks.Count, 32));

        foreach (var p in peaks)
        {
            bool overlaps = false;
            foreach (var k in kept)
            {
                if (Math.Abs(p.LocalX - k.LocalX) <= radiusX && Math.Abs(p.LocalY - k.LocalY) <= radiusY)
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps)
                kept.Add(p);
        }

        return kept;
    }

    private static float DotSimd(ref float aRef, ref float bRef, int length)
    {
        float sum = 0;
        int i = 0;

        if (Vector256.IsHardwareAccelerated && length >= Vector256<float>.Count)
        {
            var acc = Vector256<float>.Zero;
            int limit = length - Vector256<float>.Count;
            for (; i <= limit; i += Vector256<float>.Count)
            {
                var va = Vector256.LoadUnsafe(ref aRef, (nuint)i);
                var vb = Vector256.LoadUnsafe(ref bRef, (nuint)i);
                acc += va * vb;
            }
            sum += Vector256.Sum(acc);
        }

        for (; i < length; i++)
            sum += Unsafe.Add(ref aRef, i) * Unsafe.Add(ref bRef, i);

        return sum;
    }

    private static void BuildIntegralImages(float[] img, int w, int h, out double[] s1, out double[] s2)
    {
        int stride = w + 1;
        s1 = new double[(h + 1) * stride];
        s2 = new double[(h + 1) * stride];

        for (int y = 0; y < h; y++)
        {
            double rowSum1 = 0;
            double rowSum2 = 0;
            int imgRow = y * w;
            int curRow = (y + 1) * stride;
            int prevRow = y * stride;

            for (int x = 0; x < w; x++)
            {
                double v = img[imgRow + x];
                rowSum1 += v;
                rowSum2 += v * v;
                s1[curRow + x + 1] = s1[prevRow + x + 1] + rowSum1;
                s2[curRow + x + 1] = s2[prevRow + x + 1] + rowSum2;
            }
        }
    }

    private static PreparedTemplate PrepareTemplate(float[] luma, int width, int height, bool ignoreBadgeCorners = false)
    {
        int n = width * height;
        bool[]? mask = null;
        int validCount = n;
        if (ignoreBadgeCorners && width >= 16 && height >= 16)
        {
            mask = BuildBadgeCornerMask(width, height, out validCount);
            if (validCount < 16) { mask = null; validCount = n; }
        }

        double sum = 0;
        for (int i = 0; i < n; i++)
            if (mask == null || mask[i]) sum += luma[i];
        double mean = sum / validCount;

        var zeroMean = new float[n];
        double sumSq = 0;
        for (int i = 0; i < n; i++)
        {
            if (mask != null && !mask[i]) { zeroMean[i] = 0f; continue; }
            float d = (float)(luma[i] - mean);
            zeroMean[i] = d;
            sumSq += d * (double)d;
        }

        double stdDev = Math.Sqrt(sumSq / validCount);
        return new PreparedTemplate(width, height, luma, zeroMean, sumSq, stdDev, mask, validCount);
    }

    /// <summary>
    /// Discord/Slack/Teams kırmızı bildirim rozeti bölgelerini (sağ-üst ve sağ-alt %36 köşe)
    /// maskeler; böylece rozet geldiğinde yanlış ikon seçimi engellenir.
    /// </summary>
    internal static bool[] BuildBadgeCornerMask(int width, int height, out int validCount)
    {
        var mask = new bool[width * height];
        int rightCutX = (int)Math.Floor(width * 0.64);
        int topCutY = (int)Math.Ceiling(height * 0.36);
        int botCutY = (int)Math.Floor(height * 0.64);
        int count = 0;
        for (int y = 0; y < height; y++)
        {
            bool badgeY = y < topCutY || y >= botCutY;
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                bool keep = !(badgeY && x >= rightCutX);
                mask[row + x] = keep;
                if (keep) count++;
            }
        }
        validCount = count;
        return mask;
    }

    private static List<RawPeak> ScanRegionMaskedNcc(
        float[] img,
        int imgW,
        int imgH,
        int originX,
        int originY,
        PreparedTemplate tpl,
        double minScore,
        double minStdDev,
        bool themeInvariant,
        int maxPeaks)
    {
        int outW = imgW - tpl.Width + 1;
        int outH = imgH - tpl.Height + 1;
        if (outW <= 0 || outH <= 0 || tpl.Mask == null || tpl.ValidCount <= 0)
            return new List<RawPeak>();

        var mask = tpl.Mask;
        var tplZm = tpl.ZeroMean;
        double n = tpl.ValidCount;
        double minVar = n * minStdDev * minStdDev;
        var peaks = new List<RawPeak>();

        for (int y = 0; y < outH; y++)
        {
            for (int x = 0; x < outW; x++)
            {
                double sumI = 0, sumI2 = 0, dot = 0;
                int tplIdx = 0;
                int imgRowBase = y * imgW + x;
                for (int ty = 0; ty < tpl.Height; ty++)
                {
                    int imgIdx = imgRowBase + ty * imgW;
                    for (int tx = 0; tx < tpl.Width; tx++, tplIdx++, imgIdx++)
                    {
                        if (!mask[tplIdx]) continue;
                        float v = img[imgIdx];
                        sumI += v;
                        sumI2 += v * (double)v;
                        dot += v * (double)tplZm[tplIdx];
                    }
                }
                double varI = sumI2 - (sumI * sumI) / n;
                if (varI < minVar || varI <= 1e-6) continue;
                double score = dot / Math.Sqrt(varI * tpl.SumSq);
                if (themeInvariant) score = Math.Abs(score);
                if (score >= minScore)
                    peaks.Add(new RawPeak(originX + x, originY + y, tpl.Width, tpl.Height, score));
            }
        }

        if (peaks.Count > maxPeaks)
        {
            peaks.Sort((a, b) => b.Score.CompareTo(a.Score));
            peaks.RemoveRange(maxPeaks, peaks.Count - maxPeaks);
        }
        return peaks;
    }

    private static double ComputeBadgeSafeColorDelta(ColorRegionSummary a, ColorRegionSummary b)
    {
        // Yalnız sol-üst (0), sol-alt (2) ve merkez (4) bölgelerini karşılaştır; sağ köşe rozetlerini yok say.
        ReadOnlySpan<int> safeRegions = [0, 2, 4];
        double total = 0;
        int count = 0;
        foreach (int idx in safeRegions)
        {
            if (idx >= a.Cb.Length || idx >= b.Cb.Length || idx >= a.Cr.Length || idx >= b.Cr.Length) continue;
            double dCb = a.Cb[idx] - b.Cb[idx];
            double dCr = a.Cr[idx] - b.Cr[idx];
            total += Math.Sqrt(dCb * dCb + dCr * dCr);
            count++;
        }
        return count > 0 ? total / count : 0;
    }

    private static float[] ExtractLumaRegion(CapturedFrame frame, Rectangle roi, bool clearTypeFilter)
    {
        var luma = new float[checked(roi.Width * roi.Height)];
        for (int y = 0; y < roi.Height; y++)
        {
            var row = frame.GetRowSpan(roi.Y + y);
            int dstBase = y * roi.Width;
            int srcX = roi.X * 4;
            for (int x = 0; x < roi.Width; x++)
            {
                float b = row[srcX];
                float g = row[srcX + 1];
                float r = row[srcX + 2];
                luma[dstBase + x] = 0.299f * r + 0.587f * g + 0.114f * b;
                srcX += 4;
            }
        }

        if (clearTypeFilter && roi.Width >= 3)
            ApplyHorizontalClearTypeFilter(luma, roi.Width, roi.Height);

        return luma;
    }

    private static void ApplyHorizontalClearTypeFilter(float[] luma, int width, int height)
    {
        var temp = new float[width];
        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width;
            temp[0] = 0.75f * luma[rowBase] + 0.25f * luma[rowBase + 1];
            for (int x = 1; x < width - 1; x++)
                temp[x] = 0.25f * luma[rowBase + x - 1] + 0.50f * luma[rowBase + x] + 0.25f * luma[rowBase + x + 1];
            temp[width - 1] = 0.25f * luma[rowBase + width - 2] + 0.75f * luma[rowBase + width - 1];
            Array.Copy(temp, 0, luma, rowBase, width);
        }
    }

    private static float[] DownsampleBox(float[] src, int srcW, int srcH, int scale, int dstW, int dstH)
    {
        var dst = new float[dstW * dstH];
        float invArea = 1.0f / (scale * scale);

        for (int dy = 0; dy < dstH; dy++)
        {
            int sy0 = dy * scale;
            for (int dx = 0; dx < dstW; dx++)
            {
                int sx0 = dx * scale;
                float sum = 0;
                for (int ky = 0; ky < scale; ky++)
                {
                    int rowOffset = (sy0 + ky) * srcW + sx0;
                    for (int kx = 0; kx < scale; kx++)
                        sum += src[rowOffset + kx];
                }
                dst[dy * dstW + dx] = sum * invArea;
            }
        }
        return dst;
    }

    private static float[] SliceSubLuma(float[] src, int srcW, int x0, int y0, int w, int h)
    {
        var dst = new float[w * h];
        for (int y = 0; y < h; y++)
            Array.Copy(src, (y0 + y) * srcW + x0, dst, y * w, w);
        return dst;
    }

    private static float[] ResizeBilinear(float[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new float[dstW * dstH];
        float scaleX = srcW > 1 && dstW > 1 ? (srcW - 1) / (float)(dstW - 1) : 1f;
        float scaleY = srcH > 1 && dstH > 1 ? (srcH - 1) / (float)(dstH - 1) : 1f;

        for (int dy = 0; dy < dstH; dy++)
        {
            float sy = Math.Clamp(dy * scaleY, 0, srcH - 1);
            int y0 = (int)sy;
            int y1 = Math.Min(srcH - 1, y0 + 1);
            float fy = sy - y0;

            for (int dx = 0; dx < dstW; dx++)
            {
                float sx = Math.Clamp(dx * scaleX, 0, srcW - 1);
                int x0 = (int)sx;
                int x1 = Math.Min(srcW - 1, x0 + 1);
                float fx = sx - x0;

                float p00 = src[y0 * srcW + x0];
                float p10 = src[y0 * srcW + x1];
                float p01 = src[y1 * srcW + x0];
                float p11 = src[y1 * srcW + x1];

                float top = p00 + (p10 - p00) * fx;
                float bot = p01 + (p11 - p01) * fx;
                dst[dy * dstW + dx] = top + (bot - top) * fy;
            }
        }
        return dst;
    }
}
