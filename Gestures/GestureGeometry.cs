#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

/// <summary>
/// İzotropik RMS ölçeklenmiş, yay uzunluğu bazlı yumuşatılmış ve diferansiyel öznitelikleri çıkarılmış jest tanımı.
/// </summary>
public sealed class GestureDescriptor
{
    public const int NumPoints = 64;
    private const int DenseResamplePoints = 128;
    private const int MaxStrokes = 8;
    private const float MinPathLength = 1e-4f;
    private const float MinRmsRadius = 1e-5f;

    public float[] X { get; }
    public float[] Y { get; }
    public float[] Tx { get; }
    public float[] Ty { get; }
    public float[] Kappa { get; }
    public int[] StrokeId { get; }
    public int StrokeCount { get; }
    public (int Start, int Count)[] Strokes { get; }
    public float[] JumpX { get; }
    public float[] JumpY { get; }
    public float ComplexityRatio { get; }
    public float LevyArea { get; }
    public float MaxSharpness { get; }
    public float CloseDistance { get; }

    private GestureDescriptor(
        float[] x,
        float[] y,
        float[] tx,
        float[] ty,
        float[] kappa,
        int[] strokeId,
        (int Start, int Count)[] strokes,
        float[] jumpX,
        float[] jumpY,
        float complexityRatio,
        float levyArea,
        float maxSharpness,
        float closeDistance)
    {
        X = x;
        Y = y;
        Tx = tx;
        Ty = ty;
        Kappa = kappa;
        StrokeId = strokeId;
        StrokeCount = strokes.Length;
        Strokes = strokes;
        JumpX = jumpX;
        JumpY = jumpY;
        ComplexityRatio = complexityRatio;
        LevyArea = levyArea;
        MaxSharpness = maxSharpness;
        CloseDistance = closeDistance;
    }

    public static GestureDescriptor CreateRotated(GestureDescriptor src, float angleRad)
    {
        if (MathF.Abs(angleRad) <= 1e-6f)
            return src;

        float cos = MathF.Cos(angleRad);
        float sin = MathF.Sin(angleRad);

        var x = new float[NumPoints];
        var y = new float[NumPoints];
        var tx = new float[NumPoints];
        var ty = new float[NumPoints];

        for (int i = 0; i < NumPoints; i++)
        {
            x[i] = src.X[i] * cos - src.Y[i] * sin;
            y[i] = src.X[i] * sin + src.Y[i] * cos;
            tx[i] = src.Tx[i] * cos - src.Ty[i] * sin;
            ty[i] = src.Tx[i] * sin + src.Ty[i] * cos;
        }

        var jumpX = new float[src.JumpX.Length];
        var jumpY = new float[src.JumpY.Length];
        for (int k = 0; k < src.JumpX.Length; k++)
        {
            jumpX[k] = src.JumpX[k] * cos - src.JumpY[k] * sin;
            jumpY[k] = src.JumpX[k] * sin + src.JumpY[k] * cos;
        }

        return new GestureDescriptor(
            x, y, tx, ty,
            (float[])src.Kappa.Clone(),
            (int[])src.StrokeId.Clone(),
            ((int, int)[])src.Strokes.Clone(),
            jumpX, jumpY,
            src.ComplexityRatio,
            src.LevyArea,
            src.MaxSharpness,
            src.CloseDistance);
    }

    public static bool TryExtract(IReadOnlyList<PointF2D>? rawPoints, bool trimHooks, out GestureDescriptor descriptor, out string error)
    {
        descriptor = null!;
        error = string.Empty;

        if (rawPoints == null || rawPoints.Count < 2 || rawPoints.Count > 65536)
        {
            error = "Çizim en az iki nokta içermeli ve nokta sınırını aşmamalı.";
            return false;
        }

        var cleanStrokes = new List<List<(float X, float Y)>>(MaxStrokes);
        var seenSourceIds = new HashSet<int>();
        int previousSourceId = rawPoints[0].ID;
        seenSourceIds.Add(previousSourceId);
        var currentStroke = new List<(float X, float Y)>(rawPoints.Count);

        for (int i = 0; i < rawPoints.Count; i++)
        {
            var pt = rawPoints[i];
            if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y))
            {
                error = "Çizimde geçersiz koordinat var.";
                return false;
            }

            if (i > 0 && pt.ID != previousSourceId)
            {
                if (!seenSourceIds.Add(pt.ID) || cleanStrokes.Count + 1 >= MaxStrokes)
                {
                    error = "Çizgi sırası geçersiz veya sekiz parçadan fazla.";
                    return false;
                }
                cleanStrokes.Add(currentStroke);
                currentStroke = new List<(float X, float Y)>();
                previousSourceId = pt.ID;
            }

            if (currentStroke.Count == 0 ||
                currentStroke[^1].X != pt.X ||
                currentStroke[^1].Y != pt.Y)
            {
                currentStroke.Add((pt.X, pt.Y));
            }
        }
        cleanStrokes.Add(currentStroke);

        int strokeCount = cleanStrokes.Count;
        var strokeLengths = new float[strokeCount];
        float totalRawLength = 0f;

        for (int s = 0; s < strokeCount; s++)
        {
            var pts = cleanStrokes[s];
            if (trimHooks && pts.Count >= 6)
                pts = TrimLiftOffHooks(pts);
            cleanStrokes[s] = pts;

            if (pts.Count < 2)
            {
                error = "Her çizgi parçası en az iki farklı nokta içermeli.";
                return false;
            }

            float len = ComputePathLength(pts);
            if (!float.IsFinite(len) || len <= MinPathLength)
            {
                error = "Her çizgi parçası yeterli uzunlukta olmalı.";
                return false;
            }

            strokeLengths[s] = len;
            totalRawLength += len;
        }

        // Aşama 0a: Toplam 128 noktaya orantılı yeniden örnekleme + çizgi içi Gauss yumuşatma
        int[] denseCounts = AllocateCounts(strokeLengths, totalRawLength, DenseResamplePoints, 12);
        var smoothedLengths = new float[strokeCount];
        float totalSmoothedLength = 0f;
        var smoothedStrokes = new (float X, float Y)[strokeCount][];

        for (int s = 0; s < strokeCount; s++)
        {
            var dense = ResampleStroke(cleanStrokes[s], denseCounts[s]);
            var smoothed = SmoothStrokeGaussian(dense);
            smoothedStrokes[s] = smoothed;
            float len = ComputePathLength(smoothed);
            smoothedLengths[s] = MathF.Max(len, MinPathLength);
            totalSmoothedLength += smoothedLengths[s];
        }

        // Aşama 0b: Toplam 64 noktaya orantılı final örnekleme
        int[] finalCounts = AllocateCounts(smoothedLengths, totalSmoothedLength, NumPoints, 8);
        var x = new float[NumPoints];
        var y = new float[NumPoints];
        var strokeId = new int[NumPoints];
        var strokeSpans = new (int Start, int Count)[strokeCount];

        int writeIdx = 0;
        for (int s = 0; s < strokeCount; s++)
        {
            int count = finalCounts[s];
            strokeSpans[s] = (writeIdx, count);
            var resampled = ResampleStroke(smoothedStrokes[s], count);
            for (int k = 0; k < count; k++)
            {
                x[writeIdx] = resampled[k].X;
                y[writeIdx] = resampled[k].Y;
                strokeId[writeIdx] = s;
                writeIdx++;
            }
        }

        // Aşama 0c: İzotropik RMS ölçekleme (en-boy oranı korunur)
        float cx = 0f, cy = 0f;
        for (int i = 0; i < NumPoints; i++)
        {
            cx += x[i];
            cy += y[i];
        }
        cx /= NumPoints;
        cy /= NumPoints;

        float sumSq = 0f;
        for (int i = 0; i < NumPoints; i++)
        {
            float dx = x[i] - cx;
            float dy = y[i] - cy;
            sumSq += dx * dx + dy * dy;
        }
        float rms = MathF.Sqrt(sumSq / NumPoints);
        if (!float.IsFinite(rms) || rms <= MinRmsRadius)
        {
            error = "Çizimin geometrik boyutu geçersiz.";
            return false;
        }

        float invRms = 1f / rms;
        for (int i = 0; i < NumPoints; i++)
        {
            x[i] = (x[i] - cx) * invRms;
            y[i] = (y[i] - cy) * invRms;
        }

        // Aşama 0d: Birim teğet, işaretli ince eğrilik, Lévy alanı, karmaşıklık ve çizgi atlamaları
        var tx = new float[NumPoints];
        var ty = new float[NumPoints];
        var kappa = new float[NumPoints];

        float normArcLength = 0f;
        float levyArea = 0f;
        float maxSharpness = 0f;

        for (int s = 0; s < strokeCount; s++)
        {
            (int start, int count) = strokeSpans[s];
            int end = start + count - 1;

            for (int i = start; i <= end; i++)
            {
                float dx, dy;
                if (i == start)
                {
                    dx = x[start + 1] - x[start];
                    dy = y[start + 1] - y[start];
                }
                else if (i == end)
                {
                    dx = x[end] - x[end - 1];
                    dy = y[end] - y[end - 1];
                }
                else
                {
                    dx = x[i + 1] - x[i - 1];
                    dy = y[i + 1] - y[i - 1];
                }

                float mag = MathF.Sqrt(dx * dx + dy * dy);
                if (mag > 1e-6f)
                {
                    tx[i] = dx / mag;
                    ty[i] = dy / mag;
                }
                else if (i > start)
                {
                    tx[i] = tx[i - 1];
                    ty[i] = ty[i - 1];
                }
                else
                {
                    tx[i] = 1f;
                    ty[i] = 0f;
                }
            }

            for (int i = start; i < end; i++)
            {
                float sx = x[i + 1] - x[i];
                float sy = y[i + 1] - y[i];
                normArcLength += MathF.Sqrt(sx * sx + sy * sy);
                levyArea += 0.5f * (x[i] * y[i + 1] - y[i] * x[i + 1]);
            }

            for (int i = start + 2; i <= end - 2; i++)
            {
                float v1x = x[i] - x[i - 2];
                float v1y = y[i] - y[i - 2];
                float v2x = x[i + 2] - x[i];
                float v2y = y[i + 2] - y[i];
                float m1 = MathF.Sqrt(v1x * v1x + v1y * v1y);
                float m2 = MathF.Sqrt(v2x * v2x + v2y * v2y);
                if (m1 > 1e-5f && m2 > 1e-5f)
                {
                    float cross = v1x * v2y - v1y * v2x;
                    float dot = v1x * v2x + v1y * v2y;
                    float turnAngle = MathF.Atan2(cross, dot);
                    float k = MathF.Tanh(turnAngle / 0.85f);
                    kappa[i] = k;
                    float absK = MathF.Abs(k);
                    if (absK > maxSharpness) maxSharpness = absK;
                }
            }
        }

        var jumpX = new float[Math.Max(0, strokeCount - 1)];
        var jumpY = new float[Math.Max(0, strokeCount - 1)];
        for (int s = 0; s < strokeCount - 1; s++)
        {
            int prevEnd = strokeSpans[s].Start + strokeSpans[s].Count - 1;
            int nextStart = strokeSpans[s + 1].Start;
            jumpX[s] = x[nextStart] - x[prevEnd];
            jumpY[s] = y[nextStart] - y[prevEnd];
        }

        float closeDist = MathF.Sqrt((x[0] - x[NumPoints - 1]) * (x[0] - x[NumPoints - 1]) +
                                     (y[0] - y[NumPoints - 1]) * (y[0] - y[NumPoints - 1]));

        descriptor = new GestureDescriptor(
            x, y, tx, ty, kappa, strokeId, strokeSpans,
            jumpX, jumpY,
            normArcLength,
            levyArea,
            maxSharpness,
            closeDist);
        return true;
    }

    private static List<(float X, float Y)> TrimLiftOffHooks(List<(float X, float Y)> pts)
    {
        int m = pts.Count;
        var cum = new float[m];
        for (int i = 1; i < m; i++)
        {
            float dx = pts[i].X - pts[i - 1].X;
            float dy = pts[i].Y - pts[i - 1].Y;
            cum[i] = cum[i - 1] + MathF.Sqrt(dx * dx + dy * dy);
        }
        float total = cum[m - 1];
        if (total <= MinPathLength) return pts;

        const float cos75 = 0.258819f;
        int start = 0;
        int end = m - 1;

        // İlk %4 yay uzunluğu içinde 75 dereceden keskin kırılan kalkış/iniş çengelini buda
        for (int i = 0; i < m - 3 && end - i >= 3; i++)
        {
            if (cum[i + 1] > total * 0.04f) break;
            if (SegmentDot(pts[i], pts[i + 1], pts[i + 2]) < cos75)
                start = i + 1;
        }

        // Son %4 yay uzunluğu içinde 75 dereceden keskin kırılan çengeli buda
        for (int i = m - 1; i >= start + 3; i--)
        {
            if (total - cum[i - 1] > total * 0.04f) break;
            if (SegmentDot(pts[i - 2], pts[i - 1], pts[i]) < cos75)
                end = i - 1;
        }

        if (start == 0 && end == m - 1) return pts;
        if (end - start + 1 < 2) return pts;
        return pts.GetRange(start, end - start + 1);
    }

    private static float SegmentDot((float X, float Y) a, (float X, float Y) b, (float X, float Y) c)
    {
        float v1x = b.X - a.X, v1y = b.Y - a.Y;
        float v2x = c.X - b.X, v2y = c.Y - b.Y;
        float l1 = MathF.Sqrt(v1x * v1x + v1y * v1y);
        float l2 = MathF.Sqrt(v2x * v2x + v2y * v2y);
        if (l1 <= 1e-6f || l2 <= 1e-6f) return 1f;
        return (v1x * v2x + v1y * v2y) / (l1 * l2);
    }

    private static float ComputePathLength(IReadOnlyList<(float X, float Y)> pts)
    {
        float len = 0f;
        for (int i = 1; i < pts.Count; i++)
        {
            float dx = pts[i].X - pts[i - 1].X;
            float dy = pts[i].Y - pts[i - 1].Y;
            len += MathF.Sqrt(dx * dx + dy * dy);
        }
        return len;
    }

    private static int[] AllocateCounts(float[] lengths, float total, int targetTotal, int minPerStroke)
    {
        int n = lengths.Length;
        var counts = new int[n];
        int assigned = 0;
        for (int i = 0; i < n; i++)
        {
            int c = Math.Max(minPerStroke, (int)MathF.Round(targetTotal * (lengths[i] / total)));
            counts[i] = c;
            assigned += c;
        }

        while (assigned > targetTotal)
        {
            int best = -1;
            for (int i = 0; i < n; i++)
            {
                if (counts[i] > minPerStroke && (best < 0 || counts[i] > counts[best]))
                    best = i;
            }
            if (best < 0) break;
            counts[best]--;
            assigned--;
        }

        while (assigned < targetTotal)
        {
            int best = 0;
            for (int i = 1; i < n; i++)
            {
                if (lengths[i] > lengths[best]) best = i;
            }
            counts[best]++;
            assigned++;
        }

        return counts;
    }

    private static (float X, float Y)[] ResampleStroke(IReadOnlyList<(float X, float Y)> pts, int targetCount)
    {
        var result = new (float X, float Y)[targetCount];
        int m = pts.Count;
        var cum = new float[m];
        for (int i = 1; i < m; i++)
        {
            float dx = pts[i].X - pts[i - 1].X;
            float dy = pts[i].Y - pts[i - 1].Y;
            cum[i] = cum[i - 1] + MathF.Sqrt(dx * dx + dy * dy);
        }

        float total = cum[m - 1];
        result[0] = pts[0];
        result[targetCount - 1] = pts[m - 1];

        int seg = 1;
        for (int i = 1; i < targetCount - 1; i++)
        {
            float target = total * i / (targetCount - 1);
            while (seg < m - 1 && cum[seg] < target) seg++;
            float denom = cum[seg] - cum[seg - 1];
            float frac = denom > 1e-7f ? (target - cum[seg - 1]) / denom : 0f;
            frac = Math.Clamp(frac, 0f, 1f);
            var a = pts[seg - 1];
            var b = pts[seg];
            result[i] = (a.X + frac * (b.X - a.X), a.Y + frac * (b.Y - a.Y));
        }

        return result;
    }

    private static (float X, float Y)[] SmoothStrokeGaussian((float X, float Y)[] pts)
    {
        int m = pts.Length;
        if (m < 5) return pts;

        ReadOnlySpan<float> weights = [0.06f, 0.15f, 0.24f, 0.30f, 0.24f, 0.15f, 0.06f];
        var smoothed = new (float X, float Y)[m];
        smoothed[0] = pts[0];
        smoothed[m - 1] = pts[m - 1];

        for (int i = 1; i < m - 1; i++)
        {
            float sx = 0f, sy = 0f, wSum = 0f;
            for (int k = -3; k <= 3; k++)
            {
                int idx = Math.Clamp(i + k, 0, m - 1);
                float w = weights[k + 3];
                sx += pts[idx].X * w;
                sy += pts[idx].Y * w;
                wSum += w;
            }
            smoothed[i] = (sx / wSum, sy / wSum);
        }
        return smoothed;
    }
}
